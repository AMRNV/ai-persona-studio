#!/usr/bin/env bash
# Compare a character LoRA's checkpoints against no LoRA: same prompts and seed, one image each.
#   tools/calib/lora_sheet.sh vex-v1 "vxrwn woman, waist-up, ..." ["prompt 2" ...]
# CROP=1 for neck-down shots; TAG=x names the images x-... instead of <name>-... (to keep several sheets per LoRA).
# Writes out/<name>-<variant>-p<n>-0.png and a contact sheet <name>.png (rows: prompts; columns: none, 600, 1200, final).
set -euo pipefail
cd "$(dirname "$0")"
NAME="$1"; shift
OUT="${TAG:-$NAME}"
NEG="${NEG:-child, teen, deformed hands, extra fingers, blurry, nude}"
i=0
for P in "$@"; do
  i=$((i + 1))
  python calib.py "$OUT-none-p$i" "$P" "$NEG" --workflow qwen-image-v2 --style phone --count 1 --timeout 7200 ${CROP:+--crop} &
  for v in step00000600 step00001200 final; do
    key="$NAME-$v"; [[ $v == final ]] && key="$NAME"
    python calib.py "$OUT-$v-p$i" "$P" "$NEG" --workflow qwen-image-v2 --lora "$key" --style phone --count 1 --timeout 7200 ${CROP:+--crop} &
  done
done
wait
pats=(); for j in $(seq 1 "$i"); do for v in none step00000600 step00001200 final; do pats+=("$OUT-$v-p$j-*"); done; done
python sheet.py "$OUT.png" "${pats[@]}"
