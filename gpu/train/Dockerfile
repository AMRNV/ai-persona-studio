# syntax=docker/dockerfile:1.7
# LoRA trainer for character consistency (Qwen-Image): musubi-tuner (Apache-2.0) on top of the GPU worker image,
# so torch and CUDA match what generation runs on. Runs as a SageMaker training job; see gpu/train/README.md.
# Build with gpu/train/build.sh (it pins musubi-tuner and passes it in as the "musubi" build context).
ARG BASE_IMAGE
FROM ${BASE_IMAGE}

COPY --from=musubi . /opt/musubi/

# Own venv: musubi pins transformers/diffusers versions the worker doesn't use. Torch comes from the base image.
# The optional "ca" secret is a proxy CA bundle for builds behind a TLS-inspecting proxy; CI doesn't need it.
RUN --mount=type=secret,id=ca,required=false sh -ec ' \
    if [ -s /run/secrets/ca ]; then export PIP_CERT=/run/secrets/ca SSL_CERT_FILE=/run/secrets/ca REQUESTS_CA_BUNDLE=/run/secrets/ca; fi; \
    python -m venv --system-site-packages /opt/musubi-venv; \
    /opt/musubi-venv/bin/pip install --no-cache-dir -e /opt/musubi; \
    /opt/musubi-venv/bin/pip uninstall -y opencv-python bitsandbytes'

# Qwen-Image's tokenizer, as a Hugging Face cache (build.sh downloads it), so the job runs offline.
COPY --from=hf . /opt/hf-cache/

COPY gpu/train/train.py /opt/train/train.py

# The tokenizer is baked in; the job has no reason to reach Hugging Face.
ENV HF_HUB_CACHE=/opt/hf-cache \
    HF_HUB_OFFLINE=1 \
    MUSUBI_DIR=/opt/musubi \
    MUSUBI_PYTHON=/opt/musubi-venv/bin/python

WORKDIR /opt/train
# SageMaker starts training containers with the argument "train"; it's ignored.
ENTRYPOINT ["python", "/opt/train/train.py"]
