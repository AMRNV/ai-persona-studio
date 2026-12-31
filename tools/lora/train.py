"""Start a LoRA training job on SageMaker, wait for it, and put the LoRA in the models bucket.

  python tools/lora/train.py --name vex-v1 --trigger "vxrwn woman" --image <trainer image uri>

Reads the training set that dataset.py uploaded. The LoRA lands at s3://<models bucket>/loras/<name>.safetensors,
with the intermediate checkpoints next to it as <name>-step<n>.safetensors, ready to register on the Models page.
"""

from __future__ import annotations

import argparse
import io
import os
import sys
import tarfile
import time

import boto3

REGION = os.environ.get("AWS_REGION", "ca-central-1")
STACK = os.environ.get("PS_GPU_STACK", "persona-studio-gpu")


def stack_resource(cfn, logical_id: str) -> str:
    return cfn.describe_stack_resource(StackName=STACK, LogicalResourceId=logical_id)["StackResourceDetail"]["PhysicalResourceId"]


def main() -> int:
    p = argparse.ArgumentParser()
    p.add_argument("--name", required=True)
    p.add_argument("--trigger", required=True)
    p.add_argument("--image", required=True, help="trainer image uri (gpu/train/build.sh)")
    p.add_argument("--instance", default="ml.g7e.2xlarge")
    p.add_argument("--steps", default="1800")
    p.add_argument("--rank", default="16")
    p.add_argument("--learning-rate", default="1e-4")
    p.add_argument("--blocks-to-swap", default="0", help="16 for 24 GB GPUs such as ml.g6.4xlarge")
    p.add_argument("--max-hours", type=float, default=4)
    p.add_argument("--no-wait", action="store_true")
    a = p.parse_args()

    nsfw = os.environ["PS_NSFW_BUCKET"]
    cfn, sm, iam, s3 = (boto3.client(c, region_name=REGION) for c in ("cloudformation", "sagemaker", "iam", "s3"))
    models = stack_resource(cfn, "ModelsBucket")
    role = iam.get_role(RoleName=stack_resource(cfn, "ExecutionRole"))["Role"]["Arn"]
    job = f"persona-{a.name}-{time.strftime('%Y%m%d-%H%M%S')}"

    def channel(name: str, uri: str) -> dict:
        return {"ChannelName": name, "DataSource": {"S3DataSource": {
            "S3DataType": "S3Prefix", "S3Uri": uri, "S3DataDistributionType": "FullyReplicated"}}}

    sm.create_training_job(
        TrainingJobName=job,
        RoleArn=role,
        AlgorithmSpecification={"TrainingImage": a.image, "TrainingInputMode": "File"},
        HyperParameters={"name": a.name, "trigger": a.trigger, "steps": a.steps, "rank": a.rank, "learning_rate": a.learning_rate, "blocks_to_swap": a.blocks_to_swap},
        InputDataConfig=[
            channel("images", f"s3://{nsfw}/sagemaker/in/training/{a.name}/"),
            channel("dit", f"s3://{models}/training/dit/"),
            channel("text_encoder", f"s3://{models}/training/text_encoder/"),
            channel("vae", f"s3://{models}/vae/qwen-image-vae.safetensors"),
        ],
        OutputDataConfig={"S3OutputPath": f"s3://{nsfw}/sagemaker/out/training/"},
        ResourceConfig={"InstanceType": a.instance, "InstanceCount": 1, "VolumeSizeInGB": 150},
        StoppingCondition={"MaxRuntimeInSeconds": int(a.max_hours * 3600)},
    )
    print(f"started {job} on {a.instance}", flush=True)
    if a.no_wait:
        return 0

    last = ""
    while True:
        d = sm.describe_training_job(TrainingJobName=job)
        state = f"{d['TrainingJobStatus']} / {d.get('SecondaryStatus', '')}"
        if state != last:
            print(time.strftime("%H:%M"), state, flush=True)
            last = state
        if d["TrainingJobStatus"] in ("Completed", "Failed", "Stopped"):
            break
        time.sleep(60)
    if d["TrainingJobStatus"] != "Completed":
        print("FAILED:", d.get("FailureReason", "?"), file=sys.stderr)
        return 1

    artifact = d["ModelArtifacts"]["S3ModelArtifacts"].removeprefix(f"s3://{nsfw}/")
    body = s3.get_object(Bucket=nsfw, Key=artifact)["Body"].read()
    with tarfile.open(fileobj=io.BytesIO(body)) as tar:
        for member in tar.getmembers():
            if member.isfile() and member.name.endswith(".safetensors") and "/" not in member.name.lstrip("./"):
                key = f"loras/{os.path.basename(member.name)}"
                s3.put_object(Bucket=models, Key=key, Body=tar.extractfile(member).read())
                print(f"s3://{models}/{key}")
    print(f"took {d['TrainingTimeInSeconds'] // 60} min, billed {d.get('BillableTimeInSeconds', 0) // 60} min")
    return 0


if __name__ == "__main__":
    sys.exit(main())
