# ComfyUI workflows

Versioned ComfyUI workflows in API format (PRD §7.1). A recipe names one by file name without the extension. Change a workflow by adding a new version (`-v2`), never by editing one that published content was made with: the generation run records the workflow name for reproducibility.

## Job contract (engine → GPU worker)

The engine sends an `ImageJob` (`src/PersonaStudio.Application/Abstractions/Providers.cs`). It is provider-neutral, so the same GPU container can run on SageMaker async inference, RunPod or a plain GPU VM ([ADR-0004](../docs/adr/0004-gpu-provider.md)).

| Input | Meaning |
|---|---|
| `positive_prompt`, `negative_prompt` | Built by `PromptBuilder`. Already passed safety layers 1 and 2. |
| `seed` | Seed for the batch (recorded on the generation run). |
| `base_model` | Registered base model key. |
| `loras` | Comma-separated registered LoRA keys (0–2 with this workflow; unused loaders get strength 0). |
| `image_count`, `width`, `height` | Batch size and resolution. |
| `face_must_be_hidden` | `true` when a hard visibility rule hides the face. |
| `target_rating` | `sfw` or `nsfw`, the rating the item was planned at. |

Each `ImageOutputTarget` has a presigned **NSFW** upload URL (S3) and, only for SFW items, an **SFW** upload URL (Azure Blob SAS). URLs are valid for 6 hours.

## What the GPU worker must do per image

1. Generate.
2. Run the classifiers **in the same job, before uploading** (PRD §13.3):
   - NSFW classifier → `classifiedRating`, `ratingUncertain`.
   - Face detector → `faceDetected`.
   - Age estimator on every detected face → `faceAgeEstimates` (one value per face).
   - Simple defect checks → `width`, `height`, `looksBlank`.
3. Upload: SFW **and certain** → SFW URL if one was given. Anything else (NSFW, uncertain, or no SFW URL) → NSFW URL. When in doubt, S3.
4. Write C2PA "AI-generated" metadata into the file (PRD §7.7).
5. Report an `ImageOutput` per image with the key it actually used.

## What the engine does with the result (safety layer 3)

`ImageSafetyGate` (Safety assembly) treats the classifier output as untrusted and fails closed:

- Any face estimated **under 25** → image **blocked**, can never be approved, held for review.
- A face with **no age estimate** → blocked.
- NSFW or uncertain → rated NSFW. If it landed in the SFW store → blocked and the blob deleted at once. An Instagram item that turns out NSFW is rejected.
- A visible face on a character with a hard "face" rule → auto-rejected.
- Blank or smaller than 512 px → auto-rejected.
- Storage keys the engine didn't hand out are ignored.

## Not done yet

The GPU container itself (ComfyUI + models + classifiers) and the SageMaker async provider are Phase 0 spike work that waits on AWS's written terms answer and a GPU quota (findings §9). Until then `Providers:Mode` = `Real` still uses the mock GPU provider.
