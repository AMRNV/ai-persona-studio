import importlib.util
import sys
from pathlib import Path

import pytest

_spec = importlib.util.spec_from_file_location("train", Path(__file__).resolve().parents[1] / "train" / "train.py")
train = importlib.util.module_from_spec(_spec)
sys.modules["train"] = train  # dataclasses look the module up while the class is built
_spec.loader.exec_module(train)


def test_settings_defaults_and_overrides():
    s = train.Settings.parse({"name": "vex-v1", "trigger": "vxrwn woman", "steps": "1200", "rank": "32"})
    assert (s.steps, s.rank, s.learning_rate, s.save_every) == (1200, 32, 1e-4, 600)


@pytest.mark.parametrize("raw", [
    {"name": "Vex V1", "trigger": "x"},          # not a safe file name
    {"name": "vex", "trigger": " "},             # no trigger
    {"name": "vex", "trigger": "x", "steps": "50"},
    {"name": "vex", "trigger": "x", "learning_rate": "0.5"},
])
def test_settings_refused(raw):
    with pytest.raises(ValueError):
        train.Settings.parse(raw)


def _images(tmp_path, n, caption="vxrwn woman sitting on a bed"):
    d = tmp_path / "images"
    d.mkdir()
    for i in range(n):
        (d / f"{i}.png").write_bytes(b"png")
        (d / f"{i}.txt").write_text(caption)
    return d


def test_images_need_captions_that_start_with_the_trigger(tmp_path):
    assert train.check_images(_images(tmp_path, 10), "vxrwn woman") == 10
    with pytest.raises(ValueError, match="trigger"):
        train.check_images(tmp_path / "images", "someone else")


def test_too_few_images_refused(tmp_path):
    with pytest.raises(ValueError, match="at least 8"):
        train.check_images(_images(tmp_path, 5), "vxrwn woman")


def test_missing_caption_refused(tmp_path):
    d = _images(tmp_path, 9)
    (d / "3.txt").unlink()
    with pytest.raises(ValueError, match="3.png"):
        train.check_images(d, "vxrwn woman")


def test_channel_must_hold_one_model(tmp_path):
    (tmp_path / "a.safetensors").write_bytes(b"")
    assert train.single_file(tmp_path).name == "a.safetensors"
    (tmp_path / "b.safetensors").write_bytes(b"")
    with pytest.raises(ValueError, match="exactly one"):
        train.single_file(tmp_path)


def test_commands_cache_then_train_with_the_settings(tmp_path):
    s = train.Settings.parse({"name": "vex-v1", "trigger": "vxrwn woman", "steps": "900", "rank": "8"})
    toml = train.dataset_toml(s, tmp_path / "images", tmp_path / "cache")
    assert "resolution = [1024, 1024]" in toml and f'image_directory = "{tmp_path / "images"}"' in toml
    cache_latents, cache_text, fit = train.commands(s, tmp_path / "d.toml", Path("dit"), Path("te"), Path("vae"), tmp_path)
    assert cache_latents[1].endswith("qwen_image_cache_latents.py") and "--vae" in cache_latents
    assert cache_text[1].endswith("qwen_image_cache_text_encoder_outputs.py")
    args = dict(zip(fit, fit[1:]))
    assert (args["--max_train_steps"], args["--network_dim"], args["--output_name"]) == ("900", "8", "vex-v1")
    assert args["--network_module"] == "networks.lora_qwen_image"


def test_main_writes_the_failure_reason(tmp_path, monkeypatch):
    monkeypatch.setattr(train, "ML", tmp_path)
    (tmp_path / "input/config").mkdir(parents=True)
    (tmp_path / "input/config/hyperparameters.json").write_text('{"name": "vex-v1"}')
    assert train.main() == 1
    assert "trigger is required" in (tmp_path / "output/failure").read_text()


def test_block_swap_adds_fp8_options():
    s = train.Settings.parse({"name": "vex-v1", "trigger": "vxrwn woman", "blocks_to_swap": "16"})
    cmds = train.commands(s, Path("d.toml"), Path("dit"), Path("te"), Path("vae"), Path("out"))
    assert "--fp8_vl" in cmds[1]
    assert cmds[2][-4:] == ["--fp8_base", "--fp8_scaled", "--blocks_to_swap", "16"]
    plain = train.commands(train.Settings.parse({"name": "vex-v1", "trigger": "t"}), Path("d"), Path("a"), Path("b"), Path("c"), Path("o"))
    assert "--fp8_base" not in plain[2] and "--fp8_vl" not in plain[1]
