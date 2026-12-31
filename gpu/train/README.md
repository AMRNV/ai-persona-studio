# LoRA trainer

Trains one character LoRA for Qwen-Image so a persona's face, body and tattoos stay the same across shots.
[musubi-tuner](https://github.com/kohya-ss/musubi-tuner) (Apache-2.0, pinned in `build.sh`) runs on top of the GPU
worker image, as a SageMaker training job that stops (and stops billing) when it's done.

## One-off setup

- **Full-precision weights.** musubi-tuner can't train on the fp8 files generation uses. The models bucket holds the
  bf16 DiT under `training/dit/` and the bf16 text encoder under `training/text_encoder/` (from
  `Comfy-Org/Qwen-Image`, Apache-2.0); the VAE is shared with generation (`vae/qwen-image-vae.safetensors`).
- **Image.** `gpu/train/build.sh <worker image uri> train-<n>` builds and pushes `persona-studio-gpu:train-<n>`.
- **Quota.** One `ml.g7e.2xlarge` for training job usage (96 GB GPU: bf16 training, no quantization).

## Training a character

1. Generate 30 to 40 images with `tools/calib`, then keep the 20 to 25 that match the profile best: correct tattoo
   placement matters more than pose variety. Mix framings (face, waist-up, full body, close-ups).
2. `python tools/lora/dataset.py --character vex --trigger "vxrwn woman" --name vex-v1 --images ... --prompts ...`
   writes captions (trigger plus scene, traits removed) and uploads the set.
3. `python tools/lora/train.py --name vex-v1 --trigger "vxrwn woman" --image <trainer image uri>` starts the job,
   waits, and copies the LoRA to `loras/vex-v1.safetensors` (plus checkpoints every 600 steps).
4. Test the LoRA and the checkpoints with calib before registering one on the Models page (kind LoRA, base model
   `qwen-image-2512-fp8`), then add the trigger to the character's appearance.

Defaults: 1800 steps, rank 16, learning rate 1e-4, 1024 px buckets. About 1 to 2 hours on the g7e.

**On Runpod instead** (when SageMaker has no g7e capacity): `python tools/lora/runpod.py start --char vex-v1="vxrwn woman" ...`
trains each character in turn on one RTX PRO 6000 96 GB pod (same bf16 settings) and uploads each LoRA to
`sagemaker/out/training/<name>/`. The pod gets presigned S3 URLs only, no AWS key. December 2026: 1.3 s a step, about
40 minutes per character plus 15 minutes of setup; three characters cost about $6 on secure cloud ($2.69/h).

## What the first LoRAs showed (December 2026)

Tested with `tools/calib/lora_sheet.sh` on `qwen-image-v2` (one LoRA slot, optional `lora_1_strength`).

- Identity holds from step 600; step 1200 and the final file are the most consistent (hair, makeup, piercings,
  tattoos, build). Without the LoRA the same prompt gives a different woman.
- **Body size is baked in.** Captions left body traits out, so the trigger learned them: at strength 1.0 and 0.8,
  "small" to "huge", macromastia and implant prompts all give the character's training size; at 0.6 size still
  doesn't follow the prompt and the face starts to drift. That's fine for a character whose size never changes.
- For a character whose size must vary (appearance versions, augmentation), write the size into every caption and
  include training images at other sizes, or use a separate body LoRA.
- **Extreme sizes** (macromastia and beyond) don't come from text on base Qwen-Image even without a LoRA: "huge",
  "gigantic" and "bigger than her head" all stop at realistic large. A character like that needs training images at
  that size.

## Job contract

| Path | Content |
|---|---|
| `/opt/ml/input/config/hyperparameters.json` | `name`, `trigger`, optional `steps`, `rank`, `learning_rate`, `resolution`, `save_every`, `repeats`, `seed`, `blocks_to_swap` (16 on 24 GB GPUs such as ml.g6.4xlarge: fp8 DiT plus block swap) |
| `/opt/ml/input/data/images/` | `<n>.png` and `<n>.txt`; every caption starts with the trigger; at least 8 images |
| `/opt/ml/input/data/{dit,text_encoder,vae}/` | one `.safetensors` each |
| `/opt/ml/model/` | `<name>.safetensors` and `<name>-step<n>.safetensors` |
| `/opt/ml/output/failure` | the failure reason |

Training images are read from, and results written to, the NSFW bucket's `sagemaker/in/` and `sagemaker/out/`
prefixes: the paths the GPU role can already reach, and where risqué training images belong.
