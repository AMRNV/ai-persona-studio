#!/usr/bin/env bash
# Build and push the LoRA trainer image. Usage: gpu/train/build.sh <worker-image-uri> <trainer-tag>
#   e.g. gpu/train/build.sh 123456789012.dkr.ecr.ca-central-1.amazonaws.com/persona-studio-gpu:abc1234 train-abc1234
# Set PROXY_CA=/path/to/ca.pem when building behind a TLS-inspecting proxy.
set -euo pipefail
BASE="${1:?worker image uri}"; TAG="${2:?trainer tag}"
MUSUBI_COMMIT=f8a1b03794a49239a3539015075f5123d6c07d66   # musubi-tuner 0.3.6, Apache-2.0
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
WORK="$(mktemp -d)"; trap 'rm -rf "$WORK"' EXIT
git -C "$WORK" init -q musubi && git -C "$WORK/musubi" fetch -q --depth 1 https://github.com/kohya-ss/musubi-tuner "$MUSUBI_COMMIT" \
  && git -C "$WORK/musubi" checkout -q FETCH_HEAD && rm -rf "$WORK/musubi/.git"
python3 -m venv "$WORK/venv" && "$WORK/venv/bin/pip" install -q --disable-pip-version-check "huggingface_hub>=0.34"
"$WORK/venv/bin/python" -c "from huggingface_hub import snapshot_download as d; d('Qwen/Qwen-Image', allow_patterns=['tokenizer/*'], cache_dir='$WORK/hf')"
SECRET=(); [[ -n "${PROXY_CA:-}" ]] && SECRET=(--secret "id=ca,src=$PROXY_CA")
IMAGE="${BASE%:*}:$TAG"
# SageMaker needs Docker v2 manifests: no provenance/SBOM attestations, no OCI media types.
docker buildx build -f "$ROOT/gpu/train/Dockerfile" --build-arg "BASE_IMAGE=$BASE" --build-context "musubi=$WORK/musubi" --build-context "hf=$WORK/hf" \
  "${SECRET[@]}" --provenance=false --sbom=false --output "type=image,name=$IMAGE,push=true,oci-mediatypes=false" "$ROOT"
echo "$IMAGE"
