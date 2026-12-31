# Calibration tools

For tuning recipes and prompts against the real GPU endpoint without going through the console. **SFW only**: every job is sent with `target_rating: sfw`, and the images land in the NSFW bucket under `sagemaker/calib/` (the worker's routing still applies).

| Tool | What it does |
|---|---|
| `promptgen/` | Builds the prompt the app would send, with the real `PromptBuilder`, for a test character in `characters.json` (Maya, Vex, June) and a recipe from the command line. Prints positive, negative and `crop_face`. |
| `calib.py` | Sends one job straight to the SageMaker async endpoint in the app's wire format, waits, downloads the images to `out/` and prints the worker's classifier report. |
| `sheet.py` | Contact sheet of images in `out/`, for side-by-side comparisons. |

## Setup

```bash
pip install -r tools/calib/requirements.txt
dotnet build tools/calib/promptgen
export PS_NSFW_BUCKET=<the app's NSFW bucket>   # PS_GPU_ENDPOINT, AWS_REGION have defaults
```

The AWS user needs `sagemaker:InvokeEndpointAsync` on the endpoint and S3 read/write under `sagemaker/` in that bucket.

## Example

```bash
cd tools/calib
P=$(dotnet run --no-build --project promptgen -- june "{character}'s bare feet on white bed sheets, toes relaxed, morning sun" "close up of feet, no face, shot from above")
python calib.py j_bed "$(sed -n 1p <<<"$P")" "$(sed -n 2p <<<"$P")" --style phone --crop
python sheet.py compare.png "j_bed*"
```

Run several `calib.py` at once (`&` then `wait`) so they share one GPU start: a cold start takes 5 to 10 minutes, and the first job with a new model also downloads it.

## What calibration found (December 2026)

- **Base model:** RealVisXL V5.0 is far better than SDXL base for skin, lighting and anatomy. Qwen-Image (`qwen-image-v1`, 928x1664) is being tested for hands and text.
- **Style:** `--style phone` gives the candid phone-camera look; the earlier "35mm photo, shallow depth of field" read as studio photography.
- **Poses:** hands resting flat or relaxed, feet flat side by side or crossed at the ankles, arms resting on a surface. Gripping, holding objects and spread fingers or toes break anatomy most often.
- **Framing that works:** `close-up of hands`, `close up of feet`, `from behind, back view`, `waist-up, phone selfie`, `full body mirror selfie, phone covering face`. SDXL ignores "head out of frame": neck-down shots rely on the worker's face cropping (`--crop`, sent by the app when the shot leaves the face out).
- **Fine details** (a thin tattoo, a toe ring, lettering) don't render reliably from text on any SDXL model; character LoRAs are the fix.
- The refine pass (`sdxl-character-v2`) sharpens detail but doesn't fix a malformed hand.
