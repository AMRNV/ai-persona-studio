# AWS GPU worker

`gpu.yaml` is the CloudFormation stack for the GPU worker ([ADR-0011](../../docs/adr/0011-gpu-worker-on-sagemaker-async.md)): a models bucket, the ECR repository `persona-studio-gpu`, the SageMaker execution role, and an async endpoint that scales to zero. All in `ca-central-1`. Deploy it with an admin login (it creates IAM roles and policies).

## Before you start

1. **GPU quota.** Service Quotas → Amazon SageMaker → "ml.g5.xlarge for endpoint usage" in ca-central-1 → ask for 1. New accounts start at 0, and the endpoint can't start without it.
2. **AWS's written answer on the terms** (findings §9). Don't send NSFW jobs until it's in.

## Deploy

1. **Stack without the endpoint.** CloudFormation → Create stack → upload `gpu.yaml`, name `persona-studio-gpu`, leave `ImageUri` empty, tick the IAM acknowledgement. This creates the bucket, the repository and the role. Note the outputs `ModelsBucket` and `RepositoryUri`.
2. **Stage the models** (CloudShell is fine: it has the AWS CLI and enough bandwidth):

   ```bash
   ./gpu/scripts/stage-models.sh <ModelsBucket>
   ```

   This copies SDXL base, the NSFW classifier and the YuNet face detector. Set `AGE_MODEL=<hugging face repo>` once an age model with a usable licence is chosen. **Without an age model every image with a face is blocked** (safety layer 3 fails closed), so only faceless images get through until then.
3. **Build and push the image** (about 13 GB; needs Docker and 40 GB free disk):

   ```bash
   REPO=<RepositoryUri>; TAG=$(git rev-parse --short HEAD)
   aws ecr get-login-password --region ca-central-1 | docker login --username AWS --password-stdin ${REPO%%/*}
   docker buildx build --provenance=false --sbom=false -f gpu/Dockerfile --output type=image,name=$REPO:$TAG,oci-mediatypes=false,push=true .
   ```

   Tags are immutable: each push needs a new tag. SageMaker accepts only a single Docker-format manifest: `--provenance=false --sbom=false` stops buildx wrapping the image in an index, and `oci-mediatypes=false` stops it writing OCI media types (otherwise CloudFormation fails with "Unsupported manifest media type").
4. **Update the stack** with `ImageUri=<RepositoryUri>:<tag>`. This creates the model, the endpoint (one instance at first; the first start takes up to 30 minutes) and the app user's permission to invoke it.
5. **Point the app at it.** `infra/main.bicep` sets `Gpu__Provider=SageMaker` and `Gpu__EndpointName` on both container apps from the `gpuEndpointName` parameter (default `persona-studio-gpu`; empty keeps the mock), so redeploy the Azure template. For a local run, set those two settings yourself. The app reuses its S3 keys for the job files under `sagemaker/` in the NSFW bucket; its IAM policy needs `s3:ListBucket` on that bucket (a missing result file must read as "not found", not "access denied"). Register `sdxl-base-1.0` on the Models page if it isn't there (only demo mode seeds it).
6. **Test** one SFW run from the Generate page. Logs are in CloudWatch under `/aws/sagemaker/Endpoints/persona-studio-gpu`.

## Out of GPU capacity

`InsufficientInstanceCapacity` means AWS has no free machines of a type in the region right now. With `CapacityFallback=true` (the default) the endpoint tries `ml.g5.xlarge`, then `ml.g6.xlarge` (L4, cheaper, a bit slower), then `ml.g6e.xlarge` (L40S, dearer), for up to 30 minutes, at the first start and at every wake from zero. If all three are short, the stack update fails and rolls back: retry later. Each type needs its own quota. `CapacityFallback=false` uses `InstanceType` alone.

## Text models (Amazon Bedrock)

The same stack gives the app's IAM user permission to call Bedrock models in Canadian regions only (`AppBedrockPolicy`). The models are set in `infra/main.bicep` (`safetyModel`, `draftingModel`). Anthropic models ask for a one-time use-case form before first use: if the app's first safety review fails with an access error, open Bedrock → Model catalog → the model, and submit the form.

## Cost and scaling

`ml.g5.xlarge` bills per second while an instance runs. The endpoint wakes on the first job (a few minutes from zero) and scales back to zero after about 15 idle minutes. Raise `MaxInstances` only after raising the quota. To stop all GPU cost at once, set the scalable target's max to 0 or delete the endpoint (update the stack with `ImageUri` empty); the bucket and repository are kept.

## Upgrading the image

`gpu/constraints.txt` pins torch to a CUDA 13.0 build, matching the endpoint's `InferenceAmiVersion` (driver 580). Change both together.
