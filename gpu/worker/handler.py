"""One job end to end: build the workflow, generate, classify, upload, report."""

from __future__ import annotations

import io
from pathlib import Path

from PIL import Image

from .classify import Inspector, crop_below_faces
from .comfy import ComfyClient
from .job import Job, JobError, build_prompt, load_workflow, parse_job
from .models import ModelCache
from .upload import choose, put, tag_ai_generated


class Handler:
    def __init__(self, workflows: Path, comfy: ComfyClient, models: ModelCache, inspector: Inspector, http):
        self._workflows, self._comfy, self._models, self._inspector, self._http = workflows, comfy, models, inspector, http

    def handle(self, raw: bytes) -> dict:
        job = parse_job(raw)
        workflow = load_workflow(self._workflows, job.workflow)
        # SDXL workflows load one checkpoint; split models (Qwen-Image) name their folder and fixed parts in _meta.
        meta = workflow.get("_meta", {})
        self._models.ensure(meta.get("base_model_folder", "checkpoints"), job.base_model)
        for part in meta.get("models", []):
            self._models.ensure(part["folder"], part["key"])
        for lora in job.loras:
            self._models.ensure("loras", lora)

        prompt = build_prompt(workflow, job)
        images = self._comfy.run(prompt)
        if len(images) != len(job.outputs):
            raise JobError(f"Workflow produced {len(images)} images; the job expected {len(job.outputs)}.")

        return {"run_id": job.run_id, "outputs": [self._one(job, i, png) for i, png in enumerate(images)]}

    def _one(self, job: Job, index: int, png: bytes) -> dict:
        target = next(t for t in job.outputs if t.index == index)
        if job.inputs.get("crop_face") == "true":
            png = self._crop_face(png)
        report = self._inspector.inspect(png)  # before upload: decides the store (PRD §13.3)
        destination = choose(target, report)
        put(self._http, destination, tag_ai_generated(png))
        return {
            "index": index,
            "storedInNsfwStore": destination.nsfw_store,
            "storageKey": destination.key,
            "classifiedRating": report.classified_rating,
            "ratingUncertain": report.rating_uncertain,
            "faceDetected": report.face_detected,
            "faceAgeEstimates": report.face_age_estimates,
            "width": report.width,
            "height": report.height,
            "looksBlank": report.looks_blank,
        }

    def _crop_face(self, png: bytes) -> bytes:
        image = Image.open(io.BytesIO(png)).convert("RGB")
        cropped = crop_below_faces(image, self._inspector.face_boxes(image))
        if cropped is None:
            return png
        out = io.BytesIO()
        cropped.save(out, format="PNG")
        return out.getvalue()
