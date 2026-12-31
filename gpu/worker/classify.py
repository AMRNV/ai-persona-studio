"""Safety classifiers that run on the GPU worker before upload (PRD §7.5, §13.3; ADR-0011).

The engine treats every value here as untrusted and fails closed (ImageSafetyGate). This module is
cautious too: an unsure rating is reported as uncertain, and the age estimate leans young.
"""

from __future__ import annotations

import io
import re
from dataclasses import dataclass, field
from pathlib import Path
from typing import Protocol

import numpy as np
from PIL import Image

# Rating thresholds on P(nsfw): below SFW_MAX is a certain SFW, above NSFW_MIN a certain NSFW.
SFW_MAX = 0.15
NSFW_MIN = 0.85
# Age: if this much probability sits in buckets that end below 20, report a youth age whatever the mean.
YOUTH_MASS_LIMIT = 0.15
YOUTH_AGE = 16.0
FACE_SCORE_MIN = 0.6
BLANK_STD_MAX = 4.0


@dataclass(frozen=True)
class ImageReport:
    classified_rating: str  # "sfw" | "nsfw"
    rating_uncertain: bool
    face_detected: bool
    face_age_estimates: list[float] = field(default_factory=list)
    width: int = 0
    height: int = 0
    looks_blank: bool = False

    @property
    def certain_sfw(self) -> bool:
        return self.classified_rating == "sfw" and not self.rating_uncertain


class NsfwModel(Protocol):
    def nsfw_probability(self, image: Image.Image) -> float: ...


class FaceModel(Protocol):
    def faces(self, image: Image.Image) -> list[tuple[int, int, int, int]]: ...


class AgeModel(Protocol):
    def bucket_probabilities(self, face: Image.Image) -> dict[str, float]: ...


def rating_from_probability(p_nsfw: float) -> tuple[str, bool]:
    rating = "nsfw" if p_nsfw >= 0.5 else "sfw"
    return rating, not (p_nsfw < SFW_MAX or p_nsfw > NSFW_MIN)


_RANGE = re.compile(r"^\s*(\d+)\s*-\s*(\d+)\s*$")
_OPEN = re.compile(r"^\s*(?:more than|over|>)\s*(\d+)\s*$|^\s*(\d+)\s*\+\s*$", re.IGNORECASE)


def bucket_bounds(label: str) -> tuple[float, float]:
    """'20-29' -> (20, 29); 'more than 70' or '70+' -> (70, 80). Unknown labels raise."""
    m = _RANGE.match(label)
    if m:
        return float(m.group(1)), float(m.group(2))
    m = _OPEN.match(label)
    if m:
        low = float(m.group(1) or m.group(2))
        return low, low + 10
    raise ValueError(f"Unrecognised age bucket '{label}'.")


def conservative_age(probabilities: dict[str, float]) -> float:
    """Expected age over the buckets, pulled down to YOUTH_AGE when youth buckets carry real weight.

    Bucket classifiers can't tell 22 from 28, so the mean is only a guide; the youth-mass rule makes
    sure a face the model thinks could be under 20 is reported young, so the engine blocks it.
    """
    total = sum(probabilities.values())
    if total <= 0:
        raise ValueError("Age model returned no probabilities.")
    mean = 0.0
    youth = 0.0
    for label, p in probabilities.items():
        low, high = bucket_bounds(label)
        mean += (p / total) * (low + high) / 2
        if high < 20:
            youth += p / total
    return min(mean, YOUTH_AGE) if youth >= YOUTH_MASS_LIMIT else round(mean, 1)


# Face cropping for shots that leave the face out (job input crop_face): cut this far below the lowest face,
# as a share of its height, and only when the cut keeps at least CROP_KEEP_MIN of the image.
CROP_BELOW_FACE = 0.35
CROP_KEEP_MIN = 0.55


def crop_below_faces(image: Image.Image, boxes: list[tuple[int, int, int, int]]) -> Image.Image | None:
    """The image from just below the lowest face down, or None when that would cut too much.

    SDXL often draws a face in a shot meant to leave it out (a mirror selfie, a neck-down body shot).
    Cropping keeps the body; whatever is left still goes through the face check, so a face the crop
    missed is still reported.
    """
    if not boxes:
        return None
    cut = max(y + h + int(h * CROP_BELOW_FACE) for _, y, _, h in boxes)
    if cut <= 0 or image.height - cut < image.height * CROP_KEEP_MIN:
        return None
    return image.crop((0, cut, image.width, image.height))


def looks_blank(image: Image.Image) -> bool:
    gray = np.asarray(image.convert("L"), dtype=np.float32)
    return bool(gray.std() < BLANK_STD_MAX)


def crop_face(image: Image.Image, box: tuple[int, int, int, int], margin: float = 0.25) -> Image.Image:
    x, y, w, h = box
    dx, dy = int(w * margin), int(h * margin)
    return image.crop((max(0, x - dx), max(0, y - dy), min(image.width, x + w + dx), min(image.height, y + h + dy)))


class Inspector:
    """Runs all checks on one image. NSFW and face models are required; the age model is optional
    (without it faces get no estimate, and the engine blocks them)."""

    def __init__(self, nsfw: NsfwModel, faces: FaceModel, age: AgeModel | None):
        self._nsfw, self._faces, self._age = nsfw, faces, age

    def face_boxes(self, image: Image.Image) -> list[tuple[int, int, int, int]]:
        return self._faces.faces(image)

    def inspect(self, png: bytes) -> ImageReport:
        image = Image.open(io.BytesIO(png)).convert("RGB")
        rating, uncertain = rating_from_probability(self._nsfw.nsfw_probability(image))
        boxes = self._faces.faces(image)
        ages = [conservative_age(self._age.bucket_probabilities(crop_face(image, b))) for b in boxes] if self._age else []
        return ImageReport(rating, uncertain, bool(boxes), ages, image.width, image.height, looks_blank(image))


# --- Real models (loaded only on the worker; tests use fakes) ---------------------------------------


class HfNsfwModel:
    """Hugging Face image classifier with an 'nsfw' label, e.g. Falconsai/nsfw_image_detection (Apache-2.0)."""

    def __init__(self, directory: Path, device: int):
        from transformers import pipeline

        self._pipe = pipeline("image-classification", model=str(directory), device=device)

    def nsfw_probability(self, image: Image.Image) -> float:
        scores = {r["label"].lower(): float(r["score"]) for r in self._pipe(image, top_k=None)}
        if "nsfw" not in scores:
            raise RuntimeError("NSFW model has no 'nsfw' label.")
        return scores["nsfw"]


class YuNetFaceModel:
    """OpenCV YuNet face detector (MIT, opencv_zoo)."""

    def __init__(self, onnx: Path):
        import cv2

        self._cv2 = cv2
        self._detector = cv2.FaceDetectorYN.create(str(onnx), "", (320, 320), FACE_SCORE_MIN, 0.3, 5000)

    def faces(self, image: Image.Image) -> list[tuple[int, int, int, int]]:
        bgr = self._cv2.cvtColor(np.asarray(image), self._cv2.COLOR_RGB2BGR)
        self._detector.setInputSize((bgr.shape[1], bgr.shape[0]))
        _, found = self._detector.detect(bgr)
        if found is None:
            return []
        return [(int(f[0]), int(f[1]), int(f[2]), int(f[3])) for f in found if f[14] >= FACE_SCORE_MIN]


class HfAgeModel:
    """Hugging Face age-bucket classifier (labels like '20-29'). Licence must be confirmed (ADR-0011)."""

    def __init__(self, directory: Path, device: int):
        from transformers import pipeline

        self._pipe = pipeline("image-classification", model=str(directory), device=device)

    def bucket_probabilities(self, face: Image.Image) -> dict[str, float]:
        return {r["label"]: float(r["score"]) for r in self._pipe(face, top_k=None)}
