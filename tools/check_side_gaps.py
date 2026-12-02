#!/usr/bin/env python3
"""Fails when a rendered page leaves a wide empty strip on its left or right side (owner rule of 2026-12-01: "I forbid ever making such empty spaces on the sides, it looks very bad").
Usage: check_side_gaps.py DIR [--max 0.14] [--skip dlg-,tour-]     (needs Pillow; any python with it, for example /root/scene-lab/.venv/bin/python)

It works on the pictures the real app draws (tools/win10_app_shots.ps1): for each page it takes the page area (right of the navigation pane when the pane is in the picture, from y=100 down to the bottom), finds the colour of its
empty background, and measures how far the first and the last column that holds anything (text, a card, a control) are from the two edges. A strip wider than `--max` of the page width on either side is a defect: content must
fill the width of the window (stretch, or lay out in columns), never sit as a narrow column in the middle or hug one side."""
import sys, os, glob
from PIL import Image

def analyse(path, y0=100):
    im = Image.open(path).convert("RGB"); W, H = im.size; px = im.load()
    def bg_at(x, y): return px[x, y]
    # the background of the page: the colour that most of the four margins of the page area share (a card that runs to an edge must not be taken for the background)
    def far(a, b, tol=6): return abs(a[0] - b[0]) > tol or abs(a[1] - b[1]) > tol or abs(a[2] - b[2]) > tol
    # the left edge of the page area: the navigation pane has its own colour at the bottom of the picture; where the bottom row first matches the page background for a while the pane ends
    bg = px[W - 14, H - 4]; x_start = 0; run = 0
    for x in range(0, W // 3):
        if not far(px[x, H - 8], bg, 3): run += 1
        else: run = 0
        if run >= 10: x_start = x - 9; break
    if x_start < 40: x_start = 0
    corners = [px[min(W - 1, x_start + 3), y0 + 3], px[W - 14, y0 + 3], px[min(W - 1, x_start + 3), H - 4], px[W - 14, H - 4]]
    bg = max(corners, key=corners.count)
    cols = []
    for x in range(x_start, W - 12):
        n = 0
        for y in range(y0, H - 6, 2):
            if far(px[x, y], bg): n += 1
        cols.append(n)
    need = max(2, int((H - y0) / 2 * 0.012))
    held = [i for i, n in enumerate(cols) if n >= need]
    if not held: return W, x_start, 0.0, 0.0
    width = W - 12 - x_start; return W, x_start, held[0] / width, (len(cols) - 1 - held[-1]) / width

if __name__ == "__main__":
    args = [a for a in sys.argv[1:] if not a.startswith("--")]; d = args[0]
    limit = float(sys.argv[sys.argv.index("--max") + 1]) if "--max" in sys.argv else 0.14
    skip = tuple((sys.argv[sys.argv.index("--skip") + 1] if "--skip" in sys.argv else "dlg-,tour-").split(","))
    bad = 0; seen = 0
    for f in sorted(glob.glob(os.path.join(d, "*.png"))):
        name = os.path.basename(f)
        if any(s and s in name for s in skip): continue
        W, x0, left, right = analyse(f); seen += 1
        if left > limit or right > limit: bad += 1; print(f"GAP  {name}: left {left:.0%}, right {right:.0%} of the page width ({W} px picture)")
    print(f"{seen} pictures checked, {bad} with a side gap above {limit:.0%}"); sys.exit(1 if bad else 0)
