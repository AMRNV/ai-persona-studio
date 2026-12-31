"""SageMaker inference contract: GET /ping and POST /invocations on port 8080.

The same container runs on any GPU host that can POST a job to it (ADR-0004). Start-up downloads the
classifiers, loads them, and starts ComfyUI; /ping answers 200 only once all of that has worked.
"""

from __future__ import annotations

import json
import logging
import os
import subprocess
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

log = logging.getLogger("persona-gpu")


class State:
    handler = None
    error: str | None = None
    lock = threading.Lock()


def start_up() -> None:
    try:
        import boto3
        import requests
        import torch

        from .classify import HfAgeModel, HfNsfwModel, Inspector, YuNetFaceModel
        from .comfy import ComfyClient
        from .handler import Handler
        from .models import ModelCache

        comfy_dir = Path(os.environ.get("COMFY_DIR", "/opt/ComfyUI"))
        classifiers = Path(os.environ.get("CLASSIFIERS_DIR", "/opt/classifiers"))
        cache = ModelCache(
            boto3.client("s3"),
            os.environ["MODELS_BUCKET"],
            os.environ.get("MODELS_PREFIX", ""),
            comfy_dir / "models",
            classifiers,
        )
        cache.sync_classifiers()

        device = 0 if torch.cuda.is_available() else -1
        if device < 0 and os.environ.get("ALLOW_CPU") != "1":
            raise RuntimeError("No GPU found.")
        age_dir = classifiers / "age"
        if not age_dir.is_dir():
            log.warning("No age model installed: every image with a face will be blocked by the engine.")
        inspector = Inspector(
            HfNsfwModel(classifiers / "nsfw", device),
            YuNetFaceModel(classifiers / "face" / "yunet.onnx"),
            HfAgeModel(age_dir, device) if age_dir.is_dir() else None,
        )

        subprocess.Popen(
            # --disable-comfy-compiler: the image has no C compiler, and ComfyUI's model compiler (Triton) needs
            # one; without the flag Qwen-Image fails at text encoding ("Failed to find C compiler").
            [sys.executable, "main.py", "--listen", "127.0.0.1", "--port", "8188", "--disable-auto-launch",
             "--disable-comfy-compiler", *os.environ.get("COMFY_ARGS", "").split()],
            cwd=comfy_dir,
        )
        session = requests.Session()
        comfy = ComfyClient(session)
        deadline = time.monotonic() + 600
        while not comfy.ready():
            if time.monotonic() > deadline:
                raise RuntimeError("ComfyUI didn't start.")
            time.sleep(2)

        State.handler = Handler(Path(os.environ.get("WORKFLOWS_DIR", "/opt/workflows")), comfy, cache, inspector, session)
        log.info("Worker ready.")
    except Exception as e:  # noqa: BLE001 - reported through /ping
        log.exception("Start-up failed.")
        State.error = str(e)


class Http(BaseHTTPRequestHandler):
    def do_GET(self) -> None:  # noqa: N802
        if self.path != "/ping":
            return self._send(404, {"error": "not found"})
        if State.handler:
            return self._send(200, {"status": "ready"})
        return self._send(500 if State.error else 503, {"status": "failed" if State.error else "starting", "error": State.error})

    def do_POST(self) -> None:  # noqa: N802
        if self.path != "/invocations":
            return self._send(404, {"error": "not found"})
        if not State.handler:
            return self._send(503, {"error": "worker not ready"})
        body = self.rfile.read(int(self.headers.get("Content-Length", "0")))
        with State.lock:  # one job at a time per GPU
            try:
                result = State.handler.handle(body)
            except Exception as e:  # noqa: BLE001 - becomes the async failure object the engine reads
                log.exception("Job failed.")
                return self._send(500, {"error": f"{type(e).__name__}: {e}"[:1000]})
        return self._send(200, result)

    def _send(self, status: int, payload: dict) -> None:
        data = json.dumps(payload).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def log_message(self, fmt: str, *args) -> None:
        if self.path != "/ping":
            log.info(fmt, *args)


def main() -> None:
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(message)s")
    threading.Thread(target=start_up, daemon=True).start()
    ThreadingHTTPServer(("0.0.0.0", int(os.environ.get("PORT", "8080"))), Http).serve_forever()


if __name__ == "__main__":
    main()
