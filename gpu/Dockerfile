# syntax=docker/dockerfile:1.7
# Persona Studio GPU worker: ComfyUI + safety classifiers behind the SageMaker async contract (ADR-0011).
# Build from the repository root: docker build -f gpu/Dockerfile -t persona-studio-gpu .
# Models are not baked in: they're pulled from the private models bucket at start-up / on first use.
FROM python:3.12-slim

ARG COMFYUI_VERSION=v0.49.2

# ComfyUI pinned to a release tag (source tarball, no git needed). torch from PyPI ships its own CUDA
# runtime; constraints.txt pins it to the CUDA version the SageMaker host driver supports.
# The optional "ca" secret is a proxy CA bundle for builds behind a TLS-inspecting proxy (as in gpu/train/Dockerfile).
RUN --mount=type=secret,id=ca,required=false sh -ec 'if [ -s /run/secrets/ca ]; then export SSL_CERT_FILE=/run/secrets/ca; fi; exec "$@"' sh \
    python -c "import io, tarfile, urllib.request; tarfile.open(fileobj=io.BytesIO(urllib.request.urlopen('https://codeload.github.com/comfyanonymous/ComfyUI/tar.gz/refs/tags/${COMFYUI_VERSION}').read())).extractall('/opt', filter='data')" \
 && mv /opt/ComfyUI-* /opt/ComfyUI

COPY gpu/constraints.txt gpu/requirements.txt /opt/gpu/
RUN --mount=type=secret,id=ca,required=false sh -ec 'if [ -s /run/secrets/ca ]; then export PIP_CERT=/run/secrets/ca SSL_CERT_FILE=/run/secrets/ca; fi; exec "$@"' sh \
    pip install --no-cache-dir -c /opt/gpu/constraints.txt -r /opt/ComfyUI/requirements.txt -r /opt/gpu/requirements.txt

COPY workflows/ /opt/workflows/
COPY gpu/worker/ /opt/gpu/worker/

ENV COMFY_DIR=/opt/ComfyUI \
    WORKFLOWS_DIR=/opt/workflows \
    CLASSIFIERS_DIR=/opt/classifiers \
    PYTHONUNBUFFERED=1 \
    # The slim image has no C compiler; torch's Triton kernels (and ComfyUI's compiler) need one to start.
    TORCH_DISABLE_NATIVE_JIT=1 \
    HF_HUB_OFFLINE=1 \
    TRANSFORMERS_OFFLINE=1

WORKDIR /opt/gpu
EXPOSE 8080
# SageMaker starts the container with the argument "serve"; it's ignored.
ENTRYPOINT ["python", "-m", "worker.server"]
