"""Train character LoRAs on a Runpod pod instead of SageMaker, with no AWS key on Runpod.

  python tools/lora/runpod.py start --char vex-v1="vxrwn woman" --char maya-v1="myxbr woman"
  python tools/lora/runpod.py status <pod id>      # pod state plus the tail of the pod's log
  python tools/lora/runpod.py stop <pod id>        # terminate (stops all billing)

The pod gets presigned S3 URLs only (7 days, one per object): GET for the weights, images and runner, PUT for its
log and each LoRA file. It installs the pinned musubi-tuner, runs gpu/train/train.py once per character (bf16, the
same settings as the SageMaker job), uploads each result to s3://<nsfw>/sagemaker/out/training/<name>/ as soon as
it's done, then stops itself. Runpod's GraphQL API is used (POST api.runpod.io/graphql, Bearer key in RUNPOD_API_KEY).
"""

from __future__ import annotations

import argparse
import json
import os
import sys
import time
import urllib.request
from pathlib import Path

import boto3

REGION = os.environ.get("AWS_REGION", "ca-central-1")
NSFW = os.environ.get("PS_NSFW_BUCKET", "persona-studio-nsfw-c0fa5407")
MODELS = os.environ.get("PS_MODELS_BUCKET", "persona-studio-gpu-modelsbucket-mftktr8q2t90")
WEIGHTS = {"dit": "training/dit/qwen-image-2512-bf16.safetensors",
           "text_encoder": "training/text_encoder/qwen-2.5-vl-7b-bf16.safetensors",
           "vae": "vae/qwen-image-vae.safetensors"}
MUSUBI_COMMIT = "f8a1b03794a49239a3539015075f5123d6c07d66"  # same pin as gpu/train/build.sh
TTL = 7 * 24 * 3600
ROOT = Path(__file__).resolve().parents[2]

# Runs on the pod (any CUDA 12.8+ PyTorch image). CFG is prepended as JSON.
POD = r'''
import json, os, subprocess, sys, tarfile, threading, time, urllib.request
from concurrent.futures import ThreadPoolExecutor
W = "/work"; LOG = W + "/log.txt"; os.makedirs(W, exist_ok=True)
def log(m):
    with open(LOG, "a") as f: f.write(time.strftime("%H:%M:%S ") + m + "\n")
    print(m, flush=True)
def put(url, path):
    with open(path, "rb") as f:
        r = urllib.request.Request(url, data=f, method="PUT", headers={"Content-Length": str(os.path.getsize(path))})
        urllib.request.urlopen(r, timeout=600).read()
def push_log():
    while True:
        try: put(CFG["log"], LOG)
        except Exception as e: print("log upload failed", e, flush=True)
        time.sleep(60)
def get(url, path, parts=16):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    size = int(urllib.request.urlopen(urllib.request.Request(url, headers={"Range": "bytes=0-0"})).headers["Content-Range"].split("/")[1])
    with open(path, "wb") as f: f.truncate(size)
    step = -(-size // parts)
    def part(i):
        a, b = i * step, min(size, (i + 1) * step) - 1
        for attempt in range(5):
            try:
                r = urllib.request.urlopen(urllib.request.Request(url, headers={"Range": f"bytes={a}-{b}"}), timeout=120)
                with open(path, "r+b") as f:
                    f.seek(a)
                    while chunk := r.read(8 << 20): f.write(chunk)
                return
            except Exception as e:
                log(f"retry {path} part {i}: {e}"); time.sleep(5)
        raise RuntimeError(f"download failed: {path}")
    with ThreadPoolExecutor(parts) as ex: list(ex.map(part, range(parts)))
def run(cmd, **kw):
    log("+ " + " ".join(cmd)); subprocess.run(cmd, check=True, **kw)
def stop():
    log("stopping pod")
    pod = os.environ.get("RUNPOD_POD_ID")
    try: put(CFG["log"], LOG)
    except Exception: pass
    key = os.environ.get("RUNPOD_API_KEY")
    if pod and key:  # Runpod gives each pod a key scoped to itself
        q = json.dumps({"query": 'mutation { podStop(input: {podId: "%s"}) { id } }' % pod}).encode()
        try: urllib.request.urlopen(urllib.request.Request("https://api.runpod.io/graphql", data=q, headers={"Content-Type": "application/json", "Authorization": "Bearer " + key}), timeout=60).read()
        except Exception as e: log(f"self-stop failed: {e}")
    time.sleep(3600)
open(LOG, "a").close(); threading.Thread(target=push_log, daemon=True).start()
try:
    log("pod up: " + subprocess.run(["nvidia-smi", "--query-gpu=name,memory.total", "--format=csv,noheader"], capture_output=True, text=True).stdout.strip())
    def install():
        urllib.request.urlretrieve(f"https://codeload.github.com/kohya-ss/musubi-tuner/tar.gz/{CFG['musubi']}", W + "/m.tgz")
        tarfile.open(W + "/m.tgz").extractall(W, filter="data")
        src = next(p for p in os.listdir(W) if p.startswith("musubi-tuner-"))
        os.rename(f"{W}/{src}", W + "/musubi")
        run([sys.executable, "-m", "pip", "install", "-q", "-e", W + "/musubi"])
        run([sys.executable, "-m", "pip", "uninstall", "-y", "-q", "opencv-python", "bitsandbytes"])
        urllib.request.urlretrieve(CFG["train_py"], W + "/train.py")
    t0 = time.time()
    with ThreadPoolExecutor(4) as ex:
        jobs = [ex.submit(install)] + [ex.submit(get, u, f"{W}/weights/{c}/{c}.safetensors") for c, u in CFG["weights"].items()]
        for j in jobs: j.result()
    log(f"setup done in {time.time() - t0:.0f}s")
    for ch in CFG["chars"]:
        ml = f"{W}/ml-{ch['name']}"; data = ml + "/input/data"
        os.makedirs(data + "/images", exist_ok=True); os.makedirs(ml + "/input/config", exist_ok=True)
        for c in CFG["weights"]: os.symlink(f"{W}/weights/{c}", f"{data}/{c}")
        with ThreadPoolExecutor(8) as ex:
            list(ex.map(lambda kv: urllib.request.urlretrieve(kv[1], f"{data}/images/{kv[0]}"), ch["images"].items()))
        with open(ml + "/input/config/hyperparameters.json", "w") as f: json.dump(ch["hp"], f)
        log(f"training {ch['name']} on {len(ch['images']) // 2} images")
        t = time.time()
        env = dict(os.environ, SM_ML_ROOT=ml, MUSUBI_DIR=W + "/musubi", MUSUBI_PYTHON=sys.executable, PYTHONUNBUFFERED="1")
        with open(LOG, "a") as lf:
            rc = subprocess.run([sys.executable, W + "/train.py"], env=env, stdout=lf, stderr=subprocess.STDOUT).returncode
        if rc:
            fail = ml + "/output/failure"
            log(f"FAILED {ch['name']}: " + (open(fail).read() if os.path.exists(fail) else f"exit {rc}")); continue
        log(f"trained {ch['name']} in {(time.time() - t) / 60:.0f} min")
        for fn, url in ch["out"].items():
            p = f"{ml}/model/{fn}"
            if os.path.exists(p): put(url, p); log(f"uploaded {fn}")
    log("ALL DONE")
except Exception as e:
    log(f"FATAL {type(e).__name__}: {e}")
stop()
'''


def gql(query: str, variables: dict | None = None) -> dict:
    req = urllib.request.Request("https://api.runpod.io/graphql", data=json.dumps({"query": query, "variables": variables or {}}).encode(),
                                 headers={"Content-Type": "application/json", "Authorization": f"Bearer {os.environ.get('RUNPOD_API_KEY', 'dummy')}",
                                          "User-Agent": "persona-studio-lora"})
    out = json.loads(urllib.request.urlopen(req, timeout=60).read())
    if out.get("errors"):
        raise RuntimeError(out["errors"])
    return out["data"]


def start(a, s3) -> None:
    sign = lambda op, b, k: s3.generate_presigned_url(op, Params={"Bucket": b, "Key": k}, ExpiresIn=TTL)  # noqa: E731
    run_id = time.strftime("%Y%m%d-%H%M%S")
    base = f"sagemaker/in/training/runpod/{run_id}"
    s3.upload_file(str(ROOT / "gpu/train/train.py"), NSFW, f"{base}/train.py")
    chars = []
    for spec in a.char:
        name, trigger = spec.split("=", 1)
        keys = [o["Key"] for o in s3.list_objects_v2(Bucket=NSFW, Prefix=f"sagemaker/in/training/{name}/")["Contents"]]
        steps, every = int(a.steps), int(a.save_every)
        outs = [f"{name}.safetensors"] + [f"{name}-step{n:08d}.safetensors" for n in range(every, steps, every)]
        chars.append({"name": name,
                      "hp": {"name": name, "trigger": trigger, "steps": steps, "save_every": every, "rank": int(a.rank),
                             "learning_rate": float(a.learning_rate), "blocks_to_swap": int(a.blocks_to_swap)},
                      "images": {k.rsplit("/", 1)[1]: sign("get_object", NSFW, k) for k in keys if k.endswith((".png", ".txt"))},
                      "out": {f: sign("put_object", NSFW, f"sagemaker/out/training/{name}/{f}") for f in outs}})
    cfg = {"musubi": MUSUBI_COMMIT, "train_py": sign("get_object", NSFW, f"{base}/train.py"),
           "log": sign("put_object", NSFW, f"{base}/log.txt"),
           "weights": {c: sign("get_object", MODELS, k) for c, k in WEIGHTS.items()}, "chars": chars}
    s3.put_object(Bucket=NSFW, Key=f"{base}/run.py", Body=("CFG = " + json.dumps(cfg) + "\n" + POD).encode())
    run_url = sign("get_object", NSFW, f"{base}/run.py")
    pod = gql("""mutation($i: PodFindAndDeployOnDemandInput) { podFindAndDeployOnDemand(input: $i) { id costPerHr machine { gpuDisplayName } } }""",
              {"i": {"name": f"persona-lora-{run_id}", "imageName": a.image, "gpuTypeId": a.gpu, "gpuCount": 1,
                     "cloudType": a.cloud, "containerDiskInGb": 160, "volumeInGb": 0, "minVcpuCount": 8, "minMemoryInGb": 60,
                     "supportPublicIp": False, "startSsh": False,
                     "dockerArgs": "python -c \"import os,urllib.request as u;exec(u.urlopen(os.environ['RUN_URL']).read())\"",
                     "env": [{"key": "RUN_URL", "value": run_url}]}})["podFindAndDeployOnDemand"]
    print(json.dumps({"pod": pod, "log": f"s3://{NSFW}/{base}/log.txt"}, indent=1))


def status(a, s3) -> None:
    pod = gql("query($i: PodFilter) { pod(input: $i) { id desiredStatus costPerHr uptimeSeconds: runtime { uptimeInSeconds } } }",
              {"i": {"podId": a.pod}})["pod"]
    print(json.dumps(pod))
    runs = sorted(o["Key"] for o in s3.list_objects_v2(Bucket=NSFW, Prefix="sagemaker/in/training/runpod/").get("Contents", []) if o["Key"].endswith("log.txt"))
    if runs:
        text = s3.get_object(Bucket=NSFW, Key=runs[-1])["Body"].read().decode(errors="replace").replace("\r", "\n")
        print("\n".join(text.splitlines()[-a.lines:]))


def stop(a, _s3) -> None:
    print(gql("mutation($i: PodTerminateInput!) { podTerminate(input: $i) }", {"i": {"podId": a.pod}}))


def main() -> int:
    p = argparse.ArgumentParser()
    sub = p.add_subparsers(dest="cmd", required=True)
    s = sub.add_parser("start")
    s.add_argument("--char", action="append", required=True, help='name="trigger", e.g. vex-v1="vxrwn woman"; repeat, trained in order')
    s.add_argument("--gpu", default="NVIDIA RTX PRO 6000 Blackwell Server Edition")
    s.add_argument("--cloud", default="ALL")
    s.add_argument("--image", default="pytorch/pytorch:2.9.1-cuda12.8-cudnn9-devel")
    s.add_argument("--steps", default="1800")
    s.add_argument("--save-every", default="600")
    s.add_argument("--rank", default="16")
    s.add_argument("--learning-rate", default="1e-4")
    s.add_argument("--blocks-to-swap", default="0")
    for name in ("status", "stop"):
        q = sub.add_parser(name)
        q.add_argument("pod")
        q.add_argument("--lines", type=int, default=15)
    a = p.parse_args()
    {"start": start, "status": status, "stop": stop}[a.cmd](a, boto3.client("s3", region_name=REGION))
    return 0


if __name__ == "__main__":
    sys.exit(main())
