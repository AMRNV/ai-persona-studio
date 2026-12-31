# ADR-0011: GPU worker — one ComfyUI container on SageMaker async, with classifiers in the job

- **Status:** Proposed (needs AWS's written answer on adult content, a GPU quota, and the age-model licence)
- **Date:** 2026-12-18
- **Builds on:** ADR-0004 (GPU provider), ADR-0005 (models), ADR-0010 (safety layers)

## Context
Phase 2 runs on a mock GPU. ADR-0004 picked SageMaker asynchronous inference as the primary candidate: same vendor as the NSFW bucket, scales to zero, results land in S3. The image gate (ADR-0010, layer 3) needs the NSFW rating, faces and face ages from the GPU side, computed **before** upload so NSFW bytes never reach Azure.

## Decision

**One container** (`gpu/`): ComfyUI pinned to a release tag, plus a small Python server that speaks the SageMaker contract (`GET /ping`, `POST /invocations` on 8080). The same image runs on any GPU host that can POST a job to it.

**Job flow.** `SageMakerImageProvider` writes the job JSON to `s3://<nsfw-bucket>/sagemaker/in/<run>.json` and calls `InvokeEndpointAsync`. The worker fills the workflow template, fetches any missing model from the private models bucket, runs ComfyUI, then per image: classifies, picks the store (certain SFW with an SFW target → Azure Blob; anything else → S3), strips ComfyUI's embedded prompt, adds the IPTC "AI-generated" XMP tag and uploads to the presigned URL. SageMaker writes the result (or the error) under `sagemaker/out/` or `sagemaker/failures/`; the worker loop polls those. Job objects expire after 7 days.

**Models** live in a private models bucket (`checkpoints/`, `loras/`, `classifiers/`), not in the image: the image stays the same when a LoRA is added, and only registered models are put there.

**Classifiers** (all on the GPU, all must be licensed for commercial use):

| Check | Model | Licence | Required |
|---|---|---|---|
| NSFW rating | `Falconsai/nsfw_image_detection` (ViT) | Apache-2.0 | Yes: no start without it |
| Face detection | OpenCV YuNet | MIT | Yes: no start without it |
| Face age | `dima806/fairface_age_image_detection` (ViT, trained on FairFace), staged December 2026 | Apache-2.0 (FairFace data: CC BY 4.0, attribution) | No: without it every image with a face is blocked |

Rating: P(nsfw) < 0.15 is certain SFW, > 0.85 certain NSFW, anything between is "uncertain" and is treated as NSFW. Age: bucket classifiers can't tell 22 from 28, so the estimate is the expected age across buckets, forced down to 16 whenever 15% or more of the probability sits in buckets ending below 20. The engine blocks anything under 25.

**Scaling.** Min 0, max 1 instance: `ml.g5.xlarge` (24 GB), falling back to `ml.g6.xlarge` then `ml.g6e.xlarge` when AWS is out of capacity (instance pools). A CloudWatch alarm on `HasBacklogWithoutCapacity` wakes the endpoint; target tracking on backlog per instance scales it back to zero after about 15 idle minutes. The infrastructure is `infra/aws/gpu.yaml`.

## Consequences
- Cold start per batch: instance start plus the first model download (minutes). Batching per character per week (ADR-0004) keeps this to a few starts a month.
- No face-age model is installed by default: characters whose faces are shown get no output until one is licensed and staged. That's the fail-closed choice; hard-rule "face hidden" characters work from day one.
- The worker's numbers are still untrusted: the engine re-checks every field and refuses results with a missing safety field.
- Full C2PA signing is left to Phase 3 (publishing); the XMP tag is the interim AI label.
- Still open: AWS's written answer on adult content (findings §9), the SageMaker GPU quota, and measured cost and cold-start time.
