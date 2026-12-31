"""Package hand-picked calibration images as a LoRA training set and upload it for the trainer.

Each image keeps the scene from the prompt that made it, with the character's fixed traits taken out and the
trigger put in front: the LoRA then ties the traits to the trigger instead of to the words.

  python tools/lora/dataset.py --character vex --trigger "vxrwn woman" --images out/v2-*.png out/t3-v_*.png \
      --prompts scratch/promptgen/v2 scratch/promptgen/t3 --name vex-v1

Image names follow calib.py: <batch>-<shot>-<n>.png, made from the prompt file <shot>.txt.
Uploads to s3://$PS_NSFW_BUCKET/sagemaker/in/training/<name>/, where the GPU role can read.
"""

from __future__ import annotations

import argparse
import json
import os
import re
import sys
from pathlib import Path

import boto3

CHARACTERS = Path(__file__).resolve().parents[1] / "calib" / "promptgen" / "characters.json"
SHOT = re.compile(r"^[a-z0-9]+-(?P<shot>.+)-\d+$")


def caption(positive: str, traits: list[str], trigger: str) -> str:
    parts = [p.strip() for p in re.split(r",(?![^()]*\))", positive) if p.strip()]
    drop = {t.lower() for t in traits}
    kept = [p for p in parts if p.strip("()").split(":")[0].lower() not in drop]
    # The opening subject phrase carries age and skin ("27 year old adult woman with pale skin ..."): the trigger
    # replaces it, so "the woman" in the scene refers to the trigger.
    if kept and re.match(r"^(\d+ year old )?adult woman", kept[0]):
        kept = kept[1:]
    return ", ".join([trigger, *kept])


def main() -> int:
    p = argparse.ArgumentParser()
    p.add_argument("--character", required=True)
    p.add_argument("--trigger", required=True)
    p.add_argument("--name", required=True)
    p.add_argument("--images", nargs="+", required=True, type=Path)
    p.add_argument("--prompts", nargs="+", required=True, type=Path, help="promptgen output folders")
    p.add_argument("--dry-run", action="store_true")
    a = p.parse_args()

    character = json.loads(CHARACTERS.read_text(encoding="utf-8"))[a.character]
    # Style dimensions ("grunge goth", "curvy") go too: they're part of who the trigger is.
    traits = character["fixedTraits"] + [v for k, v in character["dimensions"].items() if k.lower() != "age band"]
    prompts = {f.stem: f for d in a.prompts for f in d.glob("*.txt")}
    bucket = os.environ["PS_NSFW_BUCKET"]
    prefix = f"sagemaker/in/training/{a.name}/"
    s3 = None if a.dry_run else boto3.client("s3", region_name=os.environ.get("AWS_REGION", "ca-central-1"))
    for i, img in enumerate(sorted(a.images)):
        m = SHOT.match(img.stem)
        if not m or m["shot"] not in prompts:
            print(f"no prompt file for {img.name}", file=sys.stderr)
            return 1
        text = caption(prompts[m["shot"]].read_text(encoding="utf-8").splitlines()[0], traits, a.trigger)
        print(f"{i:03d}{img.suffix}  {text}")
        if s3:
            s3.upload_file(str(img), bucket, f"{prefix}{i:03d}{img.suffix}")
            s3.put_object(Bucket=bucket, Key=f"{prefix}{i:03d}.txt", Body=text.encode("utf-8"))
    print(f"{len(a.images)} images -> s3://{bucket}/{prefix}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
