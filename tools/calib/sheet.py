"""Contact sheet of calibration images: sheet.py OUT.png PATTERN [PATTERN ...] [--dir out] [--cols 4]

Patterns are globs in --dir, e.g. "b3-m_*" "b4-m_*" to put two batches side by side.
"""
import argparse
import glob
import os

from PIL import Image, ImageDraw

p = argparse.ArgumentParser()
p.add_argument("out")
p.add_argument("patterns", nargs="+")
p.add_argument("--dir", default=os.path.join(os.path.dirname(os.path.abspath(__file__)), "out"))
p.add_argument("--cols", type=int, default=4)
a = p.parse_args()

files = [f for pat in a.patterns for f in sorted(glob.glob(os.path.join(a.dir, pat)))]
if not files:
    raise SystemExit("No images match.")
W, H, LABEL = 300, 438, 22
rows = (len(files) + a.cols - 1) // a.cols
sheet = Image.new("RGB", (a.cols * W, rows * (H + LABEL)), "white")
draw = ImageDraw.Draw(sheet)
for i, f in enumerate(files):
    x, y = (i % a.cols) * W, (i // a.cols) * (H + LABEL)
    sheet.paste(Image.open(f).convert("RGB").resize((W, H)), (x, y + LABEL))
    draw.text((x + 4, y + 4), os.path.splitext(os.path.basename(f))[0], fill="black")
sheet.save(a.out)
print(a.out)
