"""The job contract (workflows/README.md) and workflow templating. Pure Python, no GPU needed."""

from __future__ import annotations

import copy
import json
import re
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

# Model and workflow keys end up in file paths and S3 keys: plain identifiers only.
KEY_PATTERN = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$")
PLACEHOLDER = re.compile(r"\{\{([a-z0-9_]+)\}\}")
MAX_IMAGES = 12


class JobError(ValueError):
    """The job is malformed. The worker fails it; the engine records the error."""


@dataclass(frozen=True)
class OutputTarget:
    index: int
    nsfw_key: str
    nsfw_upload_url: str
    sfw_key: str | None = None
    sfw_upload_url: str | None = None


@dataclass(frozen=True)
class Job:
    run_id: str
    workflow: str
    target_rating: str
    inputs: dict[str, str]
    outputs: list[OutputTarget] = field(default_factory=list)

    @property
    def base_model(self) -> str:
        return self.inputs["base_model"]

    @property
    def loras(self) -> list[str]:
        return [k.strip() for k in self.inputs.get("loras", "").split(",") if k.strip()]

    @property
    def image_count(self) -> int:
        return int(self.inputs["image_count"])


def parse_job(raw: bytes | str) -> Job:
    try:
        data = json.loads(raw)
    except (json.JSONDecodeError, UnicodeDecodeError) as e:
        raise JobError(f"Job is not valid JSON: {e}") from e
    if not isinstance(data, dict):
        raise JobError("Job must be a JSON object.")

    def text(name: str) -> str:
        value = data.get(name)
        if not isinstance(value, str) or not value:
            raise JobError(f"Job field '{name}' is missing.")
        return value

    inputs = data.get("inputs")
    if not isinstance(inputs, dict) or not all(isinstance(k, str) and isinstance(v, str) for k, v in inputs.items()):
        raise JobError("Job 'inputs' must be an object of strings.")

    targets = []
    for t in data.get("outputs") or []:
        if not isinstance(t, dict) or not isinstance(t.get("index"), int) or not t.get("nsfw_key") or not t.get("nsfw_upload_url"):
            raise JobError("Each output target needs index, nsfw_key and nsfw_upload_url.")
        if bool(t.get("sfw_key")) != bool(t.get("sfw_upload_url")):
            raise JobError("An SFW target needs both a key and an upload URL.")
        targets.append(OutputTarget(t["index"], t["nsfw_key"], t["nsfw_upload_url"], t.get("sfw_key"), t.get("sfw_upload_url")))

    job = Job(text("run_id"), text("workflow"), text("target_rating").lower(), dict(inputs), targets)

    if job.target_rating not in ("sfw", "nsfw"):
        raise JobError("target_rating must be 'sfw' or 'nsfw'.")
    if job.target_rating == "nsfw" and any(t.sfw_upload_url for t in targets):
        raise JobError("NSFW jobs never get an SFW upload target.")
    for key in [job.workflow, job.base_model if "base_model" in inputs else "", *job.loras]:
        if not KEY_PATTERN.fullmatch(key):
            raise JobError(f"'{key}' is not a valid workflow or model key.")
    try:
        count = job.image_count
    except (KeyError, ValueError) as e:
        raise JobError("image_count must be a whole number.") from e
    if not 1 <= count <= MAX_IMAGES:
        raise JobError(f"image_count must be between 1 and {MAX_IMAGES}.")
    if sorted(t.index for t in targets) != list(range(count)):
        raise JobError("There must be exactly one output target per image, indexed from 0.")
    return job


def load_workflow(directory: Path, name: str) -> dict[str, Any]:
    if not KEY_PATTERN.fullmatch(name):
        raise JobError(f"'{name}' is not a valid workflow name.")
    path = directory / f"{name}.json"
    if not path.is_file():
        raise JobError(f"Workflow '{name}' isn't installed on this worker.")
    return json.loads(path.read_text(encoding="utf-8"))


def _typed(value: str) -> Any:
    if re.fullmatch(r"-?\d+", value):
        return int(value)
    if re.fullmatch(r"-?\d+\.\d+", value):
        return float(value)
    return value


def build_prompt(workflow: dict[str, Any], job: Job) -> dict[str, Any]:
    """Fills {{placeholders}}, removes LoRA loaders with no LoRA, and returns a ComfyUI API prompt."""
    graph = {k: copy.deepcopy(v) for k, v in workflow.items() if not k.startswith("_")}

    values = dict(job.inputs)
    values["run_id"] = job.run_id
    loras = job.loras
    names = {m for node in graph.values() for m in PLACEHOLDER.findall(json.dumps(node))}
    slots = sorted(m for m in names if re.fullmatch(r"lora_\d+", m))
    for name in names:  # lora_<n>_strength: optional, full strength when the job doesn't set it
        if re.fullmatch(r"lora_\d+_strength", name):
            values.setdefault(name, "1.0")
    if len(loras) > len(slots):
        raise JobError(f"Workflow '{job.workflow}' takes at most {len(slots)} LoRAs; the job has {len(loras)}.")
    for i, slot in enumerate(slots):
        if i < len(loras):
            values[slot] = loras[i]
        else:
            _bypass_lora(graph, slot)

    def fill(value: Any) -> Any:
        if isinstance(value, str):
            whole = PLACEHOLDER.fullmatch(value)
            if whole:
                name = whole.group(1)
                if name not in values:
                    raise JobError(f"Workflow needs input '{name}', which the job doesn't have.")
                return _typed(values[name])

            def sub(m: re.Match[str]) -> str:
                if m.group(1) not in values:
                    raise JobError(f"Workflow needs input '{m.group(1)}', which the job doesn't have.")
                return values[m.group(1)]

            return PLACEHOLDER.sub(sub, value)
        if isinstance(value, list):
            return [fill(v) for v in value]
        if isinstance(value, dict):
            return {k: fill(v) for k, v in value.items()}
        return value

    return {node_id: fill(node) for node_id, node in graph.items()}


def _bypass_lora(graph: dict[str, Any], slot: str) -> None:
    """Removes the LoRA loader that uses {{slot}} and wires its consumers to the loader's own inputs."""
    marker = "{{" + slot + "}}"
    for node_id, node in list(graph.items()):
        if node.get("class_type") in ("LoraLoader", "LoraLoaderModelOnly") and marker in str(node["inputs"].get("lora_name", "")):
            model_in, clip_in = node["inputs"]["model"], node["inputs"].get("clip")
            del graph[node_id]
            for other in graph.values():
                for name, value in other["inputs"].items():
                    if isinstance(value, list) and len(value) == 2 and value[0] == node_id:
                        other["inputs"][name] = list(model_in) if value[1] == 0 else list(clip_in)
            return
    raise JobError(f"Workflow has no LoraLoader for {marker}.")
