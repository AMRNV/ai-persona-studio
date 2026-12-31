import json
from pathlib import Path

import pytest

from worker.classify import Inspector
from worker.handler import Handler
from worker.job import JobError
from tests.test_classify_upload import Fixed, png
from tests.test_job import job

WORKFLOWS = Path(__file__).resolve().parents[2] / "workflows"


class FakeComfy:
    def __init__(self, n):
        self.n, self.prompt = n, None

    def run(self, prompt):
        self.prompt = prompt
        return [png() for _ in range(self.n)]


class FakeModels:
    def __init__(self):
        self.ensured = []

    def ensure(self, kind, key):
        self.ensured.append((kind, key))


class FakeHttp:
    def __init__(self):
        self.puts = []

    def put(self, url, data, headers, timeout):
        self.puts.append(url)

        class R:
            status_code = 201

        return R()


def make(n=2, p=0.01, faces=(), ages=None):
    models, http, comfy = FakeModels(), FakeHttp(), FakeComfy(n)
    handler = Handler(WORKFLOWS, comfy, models, Inspector(Fixed(p), Fixed(faces=faces), Fixed(ages=ages) if ages else None), http)
    return handler, models, http, comfy


def test_sfw_job_uploads_to_blob_and_reports_in_the_engine_format():
    handler, models, http, _ = make()
    result = handler.handle(job().encode())
    assert models.ensured == [("checkpoints", "sdxl-base-1.0"), ("loras", "june-v1")]
    assert http.puts == ["https://blob/s0", "https://blob/s1"]
    first = result["outputs"][0]
    assert first == {
        "index": 0, "storedInNsfwStore": False, "storageKey": "s0", "classifiedRating": "sfw", "ratingUncertain": False,
        "faceDetected": False, "faceAgeEstimates": [], "width": 832, "height": 1216, "looksBlank": False,
    }
    json.dumps(result)


def test_nsfw_output_of_an_sfw_job_is_sent_to_s3():
    handler, _, http, _ = make(p=0.9)
    result = handler.handle(job().encode())
    assert http.puts == ["https://s3/n0", "https://s3/n1"]
    assert all(o["storedInNsfwStore"] for o in result["outputs"])


def test_wrong_image_count_fails_before_any_upload():
    handler, _, http, _ = make(n=3)
    with pytest.raises(JobError):
        handler.handle(job().encode())
    assert http.puts == []


def test_crop_face_cuts_off_a_face_near_the_top():
    handler, *_ = make(n=1, faces=[(300, 100, 200, 200)])
    result = handler.handle(_one(crop_face="true"))
    out = result["outputs"][0]
    assert out["height"] == 1216 - (100 + 200 + 70)
    assert out["width"] == 832


def test_crop_face_leaves_the_image_when_the_face_is_low():
    handler, *_ = make(n=1, faces=[(300, 700, 200, 200)])
    out = handler.handle(_one(crop_face="true"))["outputs"][0]
    assert out["height"] == 1216


def test_no_crop_without_the_input():
    handler, *_ = make(n=1, faces=[(300, 100, 200, 200)])
    assert handler.handle(_one())["outputs"][0]["height"] == 1216


def test_v2_workflow_refines_before_saving():
    handler, _, _, comfy = make()
    handler.handle(job(workflow="sdxl-character-v2").encode())
    assert comfy.prompt["9"]["inputs"]["images"] == ["15", 0]
    assert comfy.prompt["14"]["inputs"]["denoise"] == 0.4
    assert comfy.prompt["14"]["inputs"]["model"] == ["10", 0]  # the unused second LoRA slot is rewired to the first


def _one(**inputs):
    data = json.loads(job(image_count="1", **inputs))
    data["outputs"] = data["outputs"][:1]
    return json.dumps(data).encode()


def test_split_model_workflow_fetches_its_parts():
    handler, models, _, comfy = make()
    handler.handle(job(workflow="qwen-image-v1", base_model="qwen-image-fp8", loras="").encode())
    assert models.ensured == [("diffusion_models", "qwen-image-fp8"), ("text_encoders", "qwen-2.5-vl-7b-fp8"), ("vae", "qwen-image-vae")]
    assert comfy.prompt["37"]["inputs"]["unet_name"] == "qwen-image-fp8.safetensors"
