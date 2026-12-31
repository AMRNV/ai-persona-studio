import json
from pathlib import Path

import pytest

from worker.job import JobError, build_prompt, load_workflow, parse_job

WORKFLOWS = Path(__file__).resolve().parents[2] / "workflows"


def job(**overrides):
    data = {
        "run_id": "run1",
        "workflow": "sdxl-character-v1",
        "target_rating": "sfw",
        "inputs": {
            "positive_prompt": 'adult woman, "quoted" words, {braces}',
            "negative_prompt": "child, blurry",
            "seed": "42",
            "base_model": "sdxl-base-1.0",
            "loras": "june-v1",
            "image_count": "2",
            "width": "832",
            "height": "1216",
            "face_must_be_hidden": "true",
            "target_rating": "sfw",
        },
        "outputs": [
            {"index": i, "nsfw_key": f"n{i}", "nsfw_upload_url": f"https://s3/n{i}", "sfw_key": f"s{i}", "sfw_upload_url": f"https://blob/s{i}"}
            for i in range(2)
        ],
    }
    for k, v in overrides.items():
        if k in data and k != "inputs":
            data[k] = v
        else:
            data["inputs"][k] = v
    return json.dumps(data)


def graph(raw):
    return build_prompt(load_workflow(WORKFLOWS, "sdxl-character-v1"), parse_job(raw))


def test_placeholders_are_filled_with_types():
    g = graph(job())
    assert g["3"]["inputs"]["seed"] == 42
    assert g["5"]["inputs"]["batch_size"] == 2
    assert g["6"]["inputs"]["text"].startswith('adult woman, "quoted" words')
    assert g["4"]["inputs"]["ckpt_name"] == "sdxl-base-1.0.safetensors"
    assert g["10"]["inputs"]["lora_name"] == "june-v1.safetensors"
    assert g["9"]["inputs"]["filename_prefix"] == "run1"
    assert "_meta" not in g
    assert "{{" not in json.dumps(g)


def test_unused_lora_loader_is_removed_and_rewired():
    g = graph(job())
    assert "11" not in g
    assert g["3"]["inputs"]["model"] == ["10", 0]
    assert g["6"]["inputs"]["clip"] == ["10", 1]


def test_no_loras_wires_straight_to_the_checkpoint():
    g = graph(job(loras=""))
    assert "10" not in g and "11" not in g
    assert g["3"]["inputs"]["model"] == ["4", 0]
    assert g["7"]["inputs"]["clip"] == ["4", 1]


def test_too_many_loras_fail():
    with pytest.raises(JobError):
        graph(job(loras="a,b,c"))


@pytest.mark.parametrize("bad", ["../x", "a/b", "", "x y"])
def test_model_keys_must_be_plain(bad):
    with pytest.raises(JobError):
        parse_job(job(base_model=bad))


@pytest.mark.parametrize("bad", ["../etc", "a/b"])
def test_workflow_name_must_be_plain(bad):
    with pytest.raises(JobError):
        parse_job(job(workflow=bad))


def test_targets_must_match_image_count():
    with pytest.raises(JobError):
        parse_job(job(image_count="3"))


def test_nsfw_jobs_never_get_an_sfw_target():
    with pytest.raises(JobError):
        parse_job(job(target_rating="nsfw"))


def test_malformed_json_fails():
    with pytest.raises(JobError):
        parse_job(b"{not json")


def qwen(raw):
    return build_prompt(load_workflow(WORKFLOWS, "qwen-image-v2"), parse_job(raw))


def test_qwen_v2_loads_the_lora_on_the_dit():
    g = qwen(job(workflow="qwen-image-v2", base_model="qwen-image-2512-fp8", loras="vex-v1"))
    assert g["40"]["inputs"]["lora_name"] == "vex-v1.safetensors"
    assert g["40"]["inputs"]["model"] == ["37", 0]
    assert g["66"]["inputs"]["model"] == ["40", 0]


def test_qwen_v2_without_a_lora_is_v1():
    v2 = qwen(job(workflow="qwen-image-v2", base_model="qwen-image-2512-fp8", loras=""))
    v1 = build_prompt(load_workflow(WORKFLOWS, "qwen-image-v1"), parse_job(job(workflow="qwen-image-v1", base_model="qwen-image-2512-fp8", loras="")))
    assert v2 == v1


def test_qwen_v2_lora_strength_defaults_to_full_and_can_be_set():
    base = dict(workflow="qwen-image-v2", base_model="qwen-image-2512-fp8", loras="vex-v1")
    assert qwen(job(**base))["40"]["inputs"]["strength_model"] == 1.0
    assert qwen(job(**base, lora_1_strength="0.7"))["40"]["inputs"]["strength_model"] == 0.7
