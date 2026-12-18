"""Minimal ComfyUI HTTP client: queue a prompt, wait for it, fetch the saved images."""

from __future__ import annotations

import time
import uuid


class ComfyError(RuntimeError):
    pass


class ComfyClient:
    def __init__(self, session, base_url: str = "http://127.0.0.1:8188", poll_seconds: float = 1.0, timeout_seconds: float = 1800):
        self._s, self._base = session, base_url.rstrip("/")
        self._poll, self._timeout = poll_seconds, timeout_seconds

    def ready(self) -> bool:
        try:
            return self._s.get(f"{self._base}/system_stats", timeout=5).status_code == 200
        except Exception:  # noqa: BLE001 - any connection failure means "not yet"
            return False

    def run(self, prompt: dict) -> list[bytes]:
        """Runs the prompt and returns every image from its SaveImage nodes, in order."""
        response = self._s.post(f"{self._base}/prompt", json={"prompt": prompt, "client_id": uuid.uuid4().hex}, timeout=30)
        if response.status_code != 200:
            raise ComfyError(f"ComfyUI rejected the workflow: {response.text[:500]}")
        prompt_id = response.json()["prompt_id"]

        deadline = time.monotonic() + self._timeout
        while True:
            history = self._s.get(f"{self._base}/history/{prompt_id}", timeout=30).json()
            entry = history.get(prompt_id)
            if entry:
                status = entry.get("status", {})
                if status.get("status_str") == "error":
                    raise ComfyError(f"ComfyUI failed: {_error_text(status)}")
                if status.get("completed"):
                    return self._images(entry)
            if time.monotonic() > deadline:
                raise ComfyError("ComfyUI timed out.")
            time.sleep(self._poll)

    def _images(self, entry: dict) -> list[bytes]:
        images = []
        for node_id in sorted(entry.get("outputs", {}), key=str):
            for image in entry["outputs"][node_id].get("images", []):
                if image.get("type") != "output":
                    continue
                params = {"filename": image["filename"], "subfolder": image.get("subfolder", ""), "type": "output"}
                response = self._s.get(f"{self._base}/view", params=params, timeout=60)
                if response.status_code != 200:
                    raise ComfyError(f"Couldn't fetch {image['filename']} from ComfyUI.")
                images.append(response.content)
        return images


def _error_text(status: dict) -> str:
    for kind, data in status.get("messages", []):
        if kind == "execution_error":
            return f"{data.get('node_type')}: {data.get('exception_message', '').strip()[:300]}"
    return "unknown error"
