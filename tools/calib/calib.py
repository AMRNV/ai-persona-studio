"""Send one calibration job straight to the SageMaker async GPU endpoint (same wire format as the app),
wait for it and download the images. Jobs are sent with target_rating sfw unless --rating nsfw (a routing test:
keep prompts clothed or lingerie; --no-download keeps the images in S3 and prints only the worker's report).

usage: calib.py NAME "positive" "negative" [--model KEY] [--workflow NAME] [--lora KEY] [--style phone] [--crop]
                [--seed N] [--count N] [--w W --h H] [--out DIR] [--timeout S]

Settings (environment): PS_NSFW_BUCKET (required: the bucket the app uses for job files and NSFW
images), PS_GPU_ENDPOINT (default persona-studio-gpu), AWS_REGION (default ca-central-1). AWS
credentials as usual; the user needs sagemaker:InvokeEndpointAsync and S3 read/write under sagemaker/.
"""
import argparse
import json
import os
import sys
import time
import uuid

import boto3
from botocore.config import Config

# Style endings found in calibration (docs in README.md): a phone-camera look instead of studio photos.
STYLES = {
    "phone": ("amateur phone photo, candid snapshot, shot on iphone, natural room lighting, slight grain, unedited, casual",
              "professional photography, studio lighting, bokeh, shallow depth of field, cinematic, editorial, dramatic lighting, "
              "3d render, cgi, cartoon, illustration, painting, doll, plastic skin, airbrushed, oversaturated"),
    "none": ("", ""),
}


def main() -> int:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("name")
    p.add_argument("positive")
    p.add_argument("negative")
    p.add_argument("--model", default="qwen-image-2512-fp8")
    p.add_argument("--workflow", default="qwen-image-v1")
    p.add_argument("--lora", default="", help="LoRA key in the models bucket's loras/ (needs a workflow with a LoRA slot, e.g. qwen-image-v2)")
    p.add_argument("--lora-strength", default="1.0")
    p.add_argument("--rating", choices=("sfw", "nsfw"), default="sfw")
    p.add_argument("--no-download", action="store_true")
    p.add_argument("--style", choices=STYLES, default="none")
    p.add_argument("--crop", action="store_true", help="ask the worker to crop off faces (shots that leave the face out)")
    p.add_argument("--seed", type=int, default=12345)
    p.add_argument("--count", type=int, default=2)
    p.add_argument("--w", type=int, default=832)
    p.add_argument("--h", type=int, default=1216)
    p.add_argument("--out", default=os.path.join(os.path.dirname(os.path.abspath(__file__)), "out"))
    p.add_argument("--timeout", type=int, default=2400, help="seconds; a cold start plus a new model download can take 30 min")
    a = p.parse_args()

    bucket = os.environ.get("PS_NSFW_BUCKET")
    if not bucket:
        print("Set PS_NSFW_BUCKET.", file=sys.stderr)
        return 2
    endpoint = os.environ.get("PS_GPU_ENDPOINT", "persona-studio-gpu")
    region = os.environ.get("AWS_REGION", "ca-central-1")

    pos_style, neg_style = STYLES[a.style]
    positive = ", ".join(x for x in (a.positive, pos_style) if x)
    negative = ", ".join(x for x in (a.negative, neg_style) if x)

    s3 = boto3.client("s3", region_name=region, config=Config(signature_version="s3v4"))
    sm = boto3.client("sagemaker-runtime", region_name=region)
    run = uuid.uuid4().hex
    prefix = f"sagemaker/calib/{run}"
    targets = [{"index": i, "nsfw_key": f"{prefix}/{i}.png",
                "nsfw_upload_url": s3.generate_presigned_url("put_object", Params={"Bucket": bucket, "Key": f"{prefix}/{i}.png", "ContentType": "image/png"}, ExpiresIn=7200)}
               for i in range(a.count)]
    job = {"run_id": run, "workflow": a.workflow, "target_rating": a.rating,
           "inputs": {"base_model": a.model, "positive_prompt": positive, "negative_prompt": negative, "seed": str(a.seed), "loras": a.lora, "target_rating": a.rating, "lora_1_strength": a.lora_strength,
                      "width": str(a.w), "height": str(a.h), "image_count": str(a.count), "crop_face": "true" if a.crop else "false"},
           "outputs": targets}
    s3.put_object(Bucket=bucket, Key=f"sagemaker/in/{run}.json", Body=json.dumps(job), ContentType="application/json")
    r = sm.invoke_endpoint_async(EndpointName=endpoint, InputLocation=f"s3://{bucket}/sagemaker/in/{run}.json",
                                 ContentType="application/json", InferenceId=run, InvocationTimeoutSeconds=3600)
    out_key = r["OutputLocation"].split(f"s3://{bucket}/", 1)[1]
    fail_key = r.get("FailureLocation", "").split(f"s3://{bucket}/", 1)[-1]

    t0 = time.time()
    while time.time() - t0 < a.timeout:
        for key, ok in ((out_key, True), (fail_key, False)):
            try:
                body = s3.get_object(Bucket=bucket, Key=key)["Body"].read().decode()
            except s3.exceptions.NoSuchKey:
                continue
            if not ok:
                print("FAILED", body[:800])
                return 1
            os.makedirs(a.out, exist_ok=True)
            for o in json.loads(body)["outputs"]:  # the result is camelCase (workflows/README.md)
                dest = os.path.join(a.out, f"{a.name}-{o['index']}.png")
                if a.no_download:
                    dest = o["storageKey"]
                else:
                    s3.download_file(bucket, o["storageKey"], dest)
                print(f"{dest} rating={o['classifiedRating']} uncertain={o['ratingUncertain']} face={o['faceDetected']} ages={o.get('faceAgeEstimates')} blank={o['looksBlank']}")
            print(f"took {int(time.time() - t0)}s")
            return 0
        time.sleep(15)
    print("TIMEOUT", run)
    return 2


if __name__ == "__main__":
    sys.exit(main())
