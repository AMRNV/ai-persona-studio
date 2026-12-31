"""SageMaker training entry point: trains one character LoRA for Qwen-Image with musubi-tuner.

SageMaker mounts the job's inputs and reads its outputs at fixed paths:
  /opt/ml/input/config/hyperparameters.json   name, trigger and training settings (all values are strings)
  /opt/ml/input/data/images/                   the training set: <n>.png plus <n>.txt caption per image
  /opt/ml/input/data/{dit,text_encoder,vae}/   one .safetensors each (bf16 DiT and text encoder: musubi can't
                                               train on the fp8 files that generation uses)
  /opt/ml/model/                               LoRA files written here are uploaded as model.tar.gz
  /opt/ml/output/failure                       the reason, when the job fails
"""

from __future__ import annotations

import json
import os
import re
import subprocess
import sys
from dataclasses import dataclass
from pathlib import Path

ML = Path(os.environ.get("SM_ML_ROOT", "/opt/ml"))
MUSUBI = Path(os.environ.get("MUSUBI_DIR", "/opt/musubi"))
PYTHON = os.environ.get("MUSUBI_PYTHON", sys.executable)
IMAGE_SUFFIXES = (".png", ".jpg", ".jpeg", ".webp")


@dataclass(frozen=True)
class Settings:
    name: str
    trigger: str
    steps: int = 1800
    rank: int = 16
    learning_rate: float = 1e-4
    resolution: int = 1024
    save_every: int = 600
    repeats: int = 1
    seed: int = 42
    blocks_to_swap: int = 0

    @staticmethod
    def parse(raw: dict[str, str]) -> Settings:
        name = raw.get("name", "")
        if not re.fullmatch(r"[a-z0-9][a-z0-9-]{1,62}", name):
            raise ValueError("name must be 2-63 lowercase letters, digits or hyphens: it becomes the LoRA file name")
        trigger = raw.get("trigger", "").strip()
        if not trigger:
            raise ValueError("trigger is required: the word captions start with and recipes use to call the LoRA")
        s = Settings(
            name=name,
            trigger=trigger,
            steps=int(raw.get("steps", Settings.steps)),
            rank=int(raw.get("rank", Settings.rank)),
            learning_rate=float(raw.get("learning_rate", Settings.learning_rate)),
            resolution=int(raw.get("resolution", Settings.resolution)),
            save_every=int(raw.get("save_every", Settings.save_every)),
            repeats=int(raw.get("repeats", Settings.repeats)),
            seed=int(raw.get("seed", Settings.seed)),
            blocks_to_swap=int(raw.get("blocks_to_swap", Settings.blocks_to_swap)),
        )
        if not (100 <= s.steps <= 10000 and 4 <= s.rank <= 128 and 0 < s.learning_rate < 1e-2 and 512 <= s.resolution <= 1536 and 0 <= s.blocks_to_swap <= 45):
            raise ValueError(f"settings out of range: {s}")
        return s


def single_file(channel: Path) -> Path:
    files = sorted(channel.rglob("*.safetensors"))
    if len(files) != 1:
        raise ValueError(f"channel {channel.name} must hold exactly one .safetensors file, found {len(files)}")
    return files[0]


def check_images(images: Path, trigger: str) -> int:
    pictures = [p for p in sorted(images.iterdir()) if p.suffix.lower() in IMAGE_SUFFIXES]
    if len(pictures) < 8:
        raise ValueError(f"need at least 8 training images, found {len(pictures)}")
    for p in pictures:
        caption = p.with_suffix(".txt")
        if not caption.is_file():
            raise ValueError(f"{p.name} has no caption file")
        if not caption.read_text(encoding="utf-8").strip().startswith(trigger):
            raise ValueError(f"{caption.name} does not start with the trigger {trigger!r}")
    return len(pictures)


def dataset_toml(s: Settings, images: Path, cache: Path) -> str:
    return (
        "[general]\n"
        f"resolution = [{s.resolution}, {s.resolution}]\n"
        'caption_extension = ".txt"\n'
        "batch_size = 1\n"
        "enable_bucket = true\n"
        "bucket_no_upscale = false\n\n"
        "[[datasets]]\n"
        f'image_directory = "{images}"\n'
        f'cache_directory = "{cache}"\n'
        f"num_repeats = {s.repeats}\n"
    )


def commands(s: Settings, toml: Path, dit: Path, text_encoder: Path, vae: Path, out: Path) -> list[list[str]]:
    script = lambda name: str(MUSUBI / "src" / "musubi_tuner" / name)  # noqa: E731
    # 24 GB GPUs: fp8 DiT plus block swap (16 blocks fits 24 GB; needs about 64 GB of RAM).
    low_vram = ["--fp8_base", "--fp8_scaled", "--blocks_to_swap", str(s.blocks_to_swap)] if s.blocks_to_swap else []
    return [
        [PYTHON, script("qwen_image_cache_latents.py"), "--dataset_config", str(toml), "--vae", str(vae)],
        [PYTHON, script("qwen_image_cache_text_encoder_outputs.py"), "--dataset_config", str(toml),
         "--text_encoder", str(text_encoder), "--batch_size", "1", *(["--fp8_vl"] if s.blocks_to_swap else [])],
        [PYTHON, "-m", "accelerate.commands.launch", "--num_cpu_threads_per_process", "1", "--mixed_precision", "bf16",
         script("qwen_image_train_network.py"),
         "--dit", str(dit), "--vae", str(vae), "--text_encoder", str(text_encoder),
         "--dataset_config", str(toml), "--sdpa", "--mixed_precision", "bf16",
         "--timestep_sampling", "shift", "--weighting_scheme", "none", "--discrete_flow_shift", "2.2",
         # Plain AdamW: the GPU has room for it, and bitsandbytes isn't installed.
         "--optimizer_type", "adamw", "--learning_rate", str(s.learning_rate), "--gradient_checkpointing",
         "--max_data_loader_n_workers", "2", "--persistent_data_loader_workers",
         "--network_module", "networks.lora_qwen_image", "--network_dim", str(s.rank), "--network_alpha", str(s.rank),
         "--max_train_steps", str(s.steps), "--save_every_n_steps", str(s.save_every), "--seed", str(s.seed),
         "--output_dir", str(out), "--output_name", s.name, *low_vram],
    ]


def main() -> int:
    try:
        raw = json.loads((ML / "input/config/hyperparameters.json").read_text(encoding="utf-8"))
        s = Settings.parse(raw)
        data = ML / "input/data"
        images = data / "images"
        count = check_images(images, s.trigger)
        dit, text_encoder, vae = (single_file(data / c) for c in ("dit", "text_encoder", "vae"))
        work = Path("/tmp/lora")
        (work / "cache").mkdir(parents=True, exist_ok=True)
        toml = work / "dataset.toml"
        toml.write_text(dataset_toml(s, images, work / "cache"), encoding="utf-8")
        out = ML / "model"
        out.mkdir(parents=True, exist_ok=True)
        print(f"training {s.name} on {count} images: {s}", flush=True)
        for cmd in commands(s, toml, dit, text_encoder, vae, out):
            print("+", " ".join(cmd), flush=True)
            subprocess.run(cmd, check=True, cwd=MUSUBI / "src" / "musubi_tuner")
        if not (out / f"{s.name}.safetensors").is_file():
            raise RuntimeError("training finished without writing the final LoRA")
        return 0
    except Exception as e:  # SageMaker shows this file's text as the job's failure reason.
        (ML / "output").mkdir(parents=True, exist_ok=True)
        (ML / "output/failure").write_text(f"{type(e).__name__}: {e}"[:1000], encoding="utf-8")
        print(f"FAILED: {e}", file=sys.stderr, flush=True)
        return 1


if __name__ == "__main__":
    sys.exit(main())
