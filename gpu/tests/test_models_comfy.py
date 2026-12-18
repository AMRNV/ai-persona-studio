import pytest

from worker.comfy import ComfyClient, ComfyError
from worker.job import JobError
from worker.models import ModelCache


class FakeS3:
    def __init__(self, objects):
        self.objects, self.downloads = objects, []

    def download_file(self, bucket, key, path):
        if key not in self.objects:
            raise Exception("An error occurred (404) when calling the HeadObject operation: Not Found")
        self.downloads.append(key)
        with open(path, "wb") as f:
            f.write(self.objects[key])

    def get_paginator(self, name):
        objects = self.objects

        class P:
            def paginate(self, Bucket, Prefix):  # noqa: N803
                yield {"Contents": [{"Key": k, "Size": len(v)} for k, v in objects.items() if k.startswith(Prefix)]}

        return P()


def test_models_download_once_into_comfy_folders(tmp_path):
    s3 = FakeS3({"m/loras/june-v1.safetensors": b"x"})
    cache = ModelCache(s3, "b", "m", tmp_path / "models", tmp_path / "cls")
    path = cache.ensure("loras", "june-v1")
    cache.ensure("loras", "june-v1")
    assert path == tmp_path / "models" / "loras" / "june-v1.safetensors"
    assert s3.downloads == ["m/loras/june-v1.safetensors"]


def test_missing_model_is_a_job_error_and_leaves_no_partial_file(tmp_path):
    cache = ModelCache(FakeS3({}), "b", "", tmp_path / "models", tmp_path / "cls")
    with pytest.raises(JobError, match="isn't in the models bucket"):
        cache.ensure("checkpoints", "nope")
    assert not any((tmp_path / "models" / "checkpoints").iterdir())


@pytest.mark.parametrize("kind,key", [("checkpoints", "../x"), ("vae", "ok")])
def test_invalid_references_are_refused(tmp_path, kind, key):
    with pytest.raises(JobError):
        ModelCache(FakeS3({}), "b", "", tmp_path, tmp_path).ensure(kind, key)


def test_classifiers_sync(tmp_path):
    s3 = FakeS3({"classifiers/face/yunet.onnx": b"onnx", "classifiers/nsfw/config.json": b"{}", "loras/x.safetensors": b"x"})
    ModelCache(s3, "b", "", tmp_path / "models", tmp_path / "cls").sync_classifiers()
    assert (tmp_path / "cls" / "face" / "yunet.onnx").read_bytes() == b"onnx"
    assert (tmp_path / "cls" / "nsfw" / "config.json").exists()
    assert "loras/x.safetensors" not in s3.downloads


class Resp:
    def __init__(self, status=200, body=None, content=b""):
        self.status_code, self._body, self.content, self.text = status, body, content, str(body)

    def json(self):
        return self._body


class FakeSession:
    def __init__(self, history):
        self.history = history

    def post(self, url, json, timeout):
        return Resp(body={"prompt_id": "p1"})

    def get(self, url, params=None, timeout=None):
        if "/history/" in url:
            return Resp(body=self.history.pop(0) if len(self.history) > 1 else self.history[0])
        return Resp(content=params["filename"].encode())


def test_comfy_waits_for_completion_and_returns_images_in_order():
    done = {"p1": {"status": {"completed": True, "status_str": "success"},
                   "outputs": {"9": {"images": [{"filename": "a.png", "type": "output"}, {"filename": "b.png", "type": "output"},
                                                {"filename": "t.png", "type": "temp"}]}}}}
    client = ComfyClient(FakeSession([{}, done]), poll_seconds=0)
    assert client.run({}) == [b"a.png", b"b.png"]


def test_comfy_errors_surface():
    failed = {"p1": {"status": {"status_str": "error", "messages": [["execution_error", {"node_type": "CheckpointLoaderSimple", "exception_message": "file missing"}]]}}}
    with pytest.raises(ComfyError, match="CheckpointLoaderSimple: file missing"):
        ComfyClient(FakeSession([failed]), poll_seconds=0).run({})
