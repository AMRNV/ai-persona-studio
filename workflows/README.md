# ComfyUI workflows

Versioned ComfyUI workflows (`qwen-image-v2`, the default, see below; `sdxl-character-v2` adds a 1.5× refine pass for hands and feet; `qwen-image-v1` runs Qwen-Image, whose text encoder and VAE are listed in the workflow's `_meta.models` and fetched from the models bucket like checkpoints; `qwen-image-v2` adds one character LoRA slot) in API format (PRD §7.1). A recipe names one by file name without the extension. Change a workflow by adding a new version (`-v2`), never by editing one that published content was made with: the generation run records the workflow name for reproducibility.

## Job contract (engine → GPU worker)

The engine sends an `ImageJob` (`src/PersonaStudio.Application/Abstractions/Providers.cs`). It is provider-neutral, so the same GPU container can run on SageMaker async inference, RunPod or a plain GPU VM ([ADR-0004](../docs/adr/0004-gpu-provider.md)).

| Input | Meaning |
|---|---|
| `positive_prompt`, `negative_prompt` | Built by `PromptBuilder`. Already passed safety layers 1 and 2. |
| `seed` | Seed for the batch (recorded on the generation run). |
| `base_model` | Registered base model key. |
| `loras` | Comma-separated registered LoRA keys (0–2 with the SDXL workflows, 0–1 with `qwen-image-v2`, none with `qwen-image-v1`; unused loaders are removed). |
| `image_count`, `width`, `height` | Batch size and resolution. |
| `face_must_be_hidden` | `true` when a hard visibility rule hides the face. |
| `crop_face` | `true` when the shot leaves the face out (framing or a hard rule). The worker crops off any face SDXL drew anyway, from just below the lowest face, if that keeps at least 55% of the image; the cropped image still goes through the face check. |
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

## How the GPU worker runs a workflow

The worker (`gpu/worker/`, [ADR-0011](../docs/adr/0011-gpu-worker-on-sagemaker-async.md)) fills every `{{name}}` placeholder from the job. A placeholder that is a whole value becomes a number when it looks like one; one inside a longer string is substituted as text. Unused LoRA slots are removed from the graph and their consumers rewired, so a strength of 0 never loads a file. Node 9 is `SaveImage` with prefix `{{run_id}}`: the worker reads the images back through ComfyUI's `/history` and `/view`.

On the wire the job is snake_case JSON (`SageMakerImageProvider`); the result is `{"run_id", "outputs": [...]}` with one entry per image, in the camelCase fields above. `gpu/tests/fixtures/result.json` is the shared example both test suites check, so a change on one side fails the other's tests.

Model files: `checkpoints/<base_model>.safetensors` and `loras/<key>.safetensors` in the GPU models bucket, copied to the container on first use.
