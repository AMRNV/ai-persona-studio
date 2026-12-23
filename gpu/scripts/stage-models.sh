#!/usr/bin/env bash
# Copies the base model and the classifiers into the private models bucket (run once, from a machine
# with internet access and AWS credentials that can write to the bucket, e.g. AWS CloudShell). The 7 GB
# base model is streamed straight to S3, so little local disk is needed.
#   ./stage-models.sh <models-bucket>
# Check each licence before running (ADR-0005, ADR-0011). The age classifier is optional and off by
# default until its licence is confirmed: set AGE_MODEL=<huggingface repo> to include one.
set -euo pipefail
BUCKET="${1:?usage: stage-models.sh <models-bucket>}"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
python3 -m venv "$WORK/venv"
"$WORK/venv/bin/pip" install --quiet --disable-pip-version-check "huggingface_hub>=0.34"
export PATH="$WORK/venv/bin:$PATH"

# Base model: SDXL 1.0 base, CreativeML Open RAIL++-M.
curl -fsSL https://huggingface.co/stabilityai/stable-diffusion-xl-base-1.0/resolve/main/sd_xl_base_1.0.safetensors \
  | aws s3 cp - "s3://$BUCKET/checkpoints/sdxl-base-1.0.safetensors" --expected-size 7000000000

# NSFW classifier: Falconsai/nsfw_image_detection, Apache-2.0.
hf download Falconsai/nsfw_image_detection --local-dir "$WORK/nsfw" --exclude "*.msgpack" "*.h5" "*.ot"
aws s3 sync "$WORK/nsfw" "s3://$BUCKET/classifiers/nsfw/" --exclude ".cache/*"

# Face detector: OpenCV YuNet, MIT (opencv_zoo).
curl -fsSL https://github.com/opencv/opencv_zoo/raw/main/models/face_detection_yunet/face_detection_yunet_2023mar.onnx \
  | aws s3 cp - "s3://$BUCKET/classifiers/face/yunet.onnx"

if [[ -n "${AGE_MODEL:-}" ]]; then
  hf download "$AGE_MODEL" --local-dir "$WORK/age" --exclude "*.msgpack" "*.h5" "*.ot"
  aws s3 sync "$WORK/age" "s3://$BUCKET/classifiers/age/" --exclude ".cache/*"
else
  echo "No AGE_MODEL set: every image with a face will be blocked until one is installed (ADR-0011)."
fi
echo "Done. Register sdxl-base-1.0 under Models in the console if it isn't there yet."
