"""Fetches registered models from the private models bucket into ComfyUI's folders, on demand.

Layout in S3 (see infra/aws/README.md):
  {prefix}checkpoints/{key}.safetensors   base models
  {prefix}loras/{key}.safetensors         character LoRAs
  {prefix}diffusion_models/{key}.safetensors, text_encoders/..., vae/...
                                          split models (e.g. Qwen-Image), named by the workflow's _meta
  {prefix}classifiers/nsfw/...            NSFW classifier (Hugging Face folder)
  {prefix}classifiers/face/yunet.onnx     face detector
  {prefix}classifiers/age/...             age classifier (optional)
"""

from __future__ import annotations

import os
from pathlib import Path

from .job import KEY_PATTERN, JobError


FOLDERS = ("checkpoints", "loras", "diffusion_models", "text_encoders", "vae")


class ModelCache:
    def __init__(self, s3, bucket: str, prefix: str, comfy_models: Path, classifiers: Path):
        self._s3, self._bucket = s3, bucket
        self._prefix = prefix if not prefix or prefix.endswith("/") else prefix + "/"
        self._comfy, self._classifiers = comfy_models, classifiers

    def ensure(self, kind: str, key: str) -> Path:
        """kind: one of FOLDERS (ComfyUI's model folders). Downloads once; later jobs reuse the local copy."""
        if kind not in FOLDERS or not KEY_PATTERN.fullmatch(key):
            raise JobError(f"Invalid model reference {kind}/{key}.")
        path = self._comfy / kind / f"{key}.safetensors"
        if not path.exists():
            self._download(f"{self._prefix}{kind}/{key}.safetensors", path, missing=f"Model '{key}' isn't in the models bucket ({kind}).")
        return path

    def sync_classifiers(self) -> Path:
        """Copies everything under classifiers/ to local disk (at start-up)."""
        prefix = f"{self._prefix}classifiers/"
        paginator = self._s3.get_paginator("list_objects_v2")
        for page in paginator.paginate(Bucket=self._bucket, Prefix=prefix):
            for obj in page.get("Contents", []):
                relative = obj["Key"][len(prefix):]
                if relative and not relative.endswith("/"):
                    target = self._classifiers / relative
                    if not target.exists() or target.stat().st_size != obj["Size"]:
                        self._download(obj["Key"], target, missing=obj["Key"])
        return self._classifiers

    def _download(self, key: str, path: Path, missing: str) -> None:
        path.parent.mkdir(parents=True, exist_ok=True)
        partial = path.with_suffix(path.suffix + ".part")
        try:
            self._s3.download_file(self._bucket, key, str(partial))
        except Exception as e:  # noqa: BLE001 - botocore raises ClientError; keep the import optional
            partial.unlink(missing_ok=True)
            if "404" in str(e) or "Not Found" in str(e) or "NoSuchKey" in str(e):
                raise JobError(missing) from e
            raise
        os.replace(partial, path)
