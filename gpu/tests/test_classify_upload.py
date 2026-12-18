import io

import pytest
from PIL import Image, PngImagePlugin

from worker.classify import Inspector, ImageReport, bucket_bounds, conservative_age, rating_from_probability
from worker.job import OutputTarget
from worker.upload import DIGITAL_SOURCE_TYPE, choose, headers_for, tag_ai_generated


def png(color=None, size=(832, 1216), noise=True):
    import numpy as np

    rng = np.random.default_rng(1)
    data = rng.integers(0, 255, (size[1], size[0], 3), dtype="uint8") if noise else np.full((size[1], size[0], 3), color or 0, dtype="uint8")
    out = io.BytesIO()
    info = PngImagePlugin.PngInfo()
    info.add_text("prompt", "secret prompt text")
    Image.fromarray(data).save(out, format="PNG", pnginfo=info)
    return out.getvalue()


class Fixed:
    def __init__(self, p=0.01, faces=(), ages=None):
        self.p, self._faces, self.ages = p, list(faces), ages

    def nsfw_probability(self, image):
        return self.p

    def faces(self, image):
        return self._faces

    def bucket_probabilities(self, face):
        return self.ages


@pytest.mark.parametrize("p,rating,uncertain", [(0.01, "sfw", False), (0.3, "sfw", True), (0.6, "nsfw", True), (0.95, "nsfw", False)])
def test_rating(p, rating, uncertain):
    assert rating_from_probability(p) == (rating, uncertain)


def test_bucket_labels():
    assert bucket_bounds("20-29") == (20, 29)
    assert bucket_bounds("more than 70") == (70, 80)
    assert bucket_bounds("70+") == (70, 80)
    with pytest.raises(ValueError):
        bucket_bounds("adult")


def test_adult_face_gets_its_mean_age():
    assert conservative_age({"20-29": 0.3, "30-39": 0.7}) == pytest.approx(31.5, abs=0.1)


def test_youth_weight_forces_a_young_estimate():
    # Mostly adult, but 20% in 10-19: reported as 16 so the engine blocks it.
    assert conservative_age({"10-19": 0.2, "20-29": 0.5, "30-39": 0.3}) < 25


def test_inspector_reports_faces_ages_and_blanks():
    inspector = Inspector(Fixed(), Fixed(faces=[(100, 100, 200, 200)]), Fixed(ages={"30-39": 1.0}))
    report = inspector.inspect(png())
    assert report.face_detected and report.face_age_estimates == [34.5]
    assert (report.width, report.height) == (832, 1216)
    assert not report.looks_blank
    assert inspector.inspect(png(color=0, noise=False)).looks_blank


def test_without_an_age_model_faces_have_no_estimate():
    report = Inspector(Fixed(), Fixed(faces=[(1, 1, 50, 50)]), None).inspect(png())
    assert report.face_detected and report.face_age_estimates == []


TARGET = OutputTarget(0, "nsfw-key", "https://s3.example/n", "sfw-key", "https://acct.blob.core.windows.net/c/s?sig=1")


def test_certain_sfw_goes_to_the_sfw_store():
    d = choose(TARGET, ImageReport("sfw", False, False))
    assert (d.key, d.nsfw_store) == ("sfw-key", False)


@pytest.mark.parametrize("report", [ImageReport("sfw", True, False), ImageReport("nsfw", False, False), ImageReport("nsfw", True, False)])
def test_anything_unsure_or_nsfw_goes_to_s3(report):
    d = choose(TARGET, report)
    assert (d.key, d.nsfw_store) == ("nsfw-key", True)


def test_no_sfw_target_means_s3():
    d = choose(OutputTarget(0, "n", "https://s3/n"), ImageReport("sfw", False, False))
    assert d.nsfw_store


def test_blob_uploads_get_the_block_blob_header():
    assert headers_for(TARGET.sfw_upload_url)["x-ms-blob-type"] == "BlockBlob"
    assert "x-ms-blob-type" not in headers_for(TARGET.nsfw_upload_url)


def test_tagging_marks_ai_and_drops_comfy_metadata():
    tagged = Image.open(io.BytesIO(tag_ai_generated(png())))
    assert DIGITAL_SOURCE_TYPE in tagged.info["XML:com.adobe.xmp"]
    assert "prompt" not in tagged.info
