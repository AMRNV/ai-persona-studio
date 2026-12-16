# ADR-0004: GPU provider — pluggable; AWS SageMaker async inference as primary candidate

- **Status:** Proposed (needs written confirmation from AWS and/or RunPod)
- **Date:** 2026-12-16
- **Changes:** PRD §7.1 (was "RunPod Serverless")

## Context
The PRD chose RunPod Serverless. A third-party tracker quotes RunPod's Terms of Service as listing "pornography or graphic adult content" as unauthorized; another source says the terms are unclear (phase-0 findings §1). Building the business on a provider that forbids its content risks a sudden ban and loss of work.

## Options
| Option | Pros | Cons |
|---|---|---|
| **AWS SageMaker async inference** running a ComfyUI container | Same vendor as NSFW storage (one terms question, one bill for NSFW); scales to zero; outputs straight to S3 | Higher hourly price than RunPod; cold starts of minutes; new accounts usually need a GPU quota increase; more setup |
| RunPod Serverless | Cheapest, simplest, ComfyUI templates exist | Terms appear to prohibit adult content |
| NSFW-friendly GPU/API vendors (e.g. deAPI) | Explicitly allow adult output | Smaller vendors, less control, model choice limited |

## Decision
- Keep `IImageGenerationProvider` with a provider-neutral job format: ComfyUI workflow JSON + inputs + output upload URL.
- Package ComfyUI + models + classifiers as **one container image** usable on SageMaker async, RunPod, or a plain GPU VM.
- **Primary candidate: SageMaker async inference** (scale-to-zero). RunPod is used **only** if RunPod confirms in writing that lawful adult content is allowed.
- Generation is **batched per character per week** so a cold start is paid once per batch.

## Consequences
- Estimated GPU cost rises somewhat (ml.g5-class on-demand pricing, a few minutes of cold start per batch) but stays in the low tens of dollars per month at v1 volume — to be measured in the Phase 0 spike.
- The operator must request an AWS GPU quota early; approval can take days.
