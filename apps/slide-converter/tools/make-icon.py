#!/usr/bin/env python3
"""Draws the converter's icon (app.png and app.ico): "iPath" above a converter symbol (two arrows) above "WSI".

Needs Pillow and two bold fonts (DejaVu Sans Bold or Liberation Sans Bold). Run from apps/slide-converter:
    python3 tools/make-icon.py
The small sizes (up to 32 px) drop the word "iPath" and the arrows and keep "WSI", which is all that can be read there.
"""
from PIL import Image, ImageDraw, ImageFont
import os

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "..", "src", "SlideConverter.App")
FONTS = ["/usr/share/fonts/truetype/liberation/LiberationSans-Bold.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf"]
TOP, BOTTOM = (74, 130, 234), (36, 92, 196)    # the blue of the web UI's logo, darker below


def font(size):
    for f in FONTS:
        if os.path.exists(f):
            return ImageFont.truetype(f, size)
    raise SystemExit("no bold font found")


def centred(d, text, y_centre, fnt, width, fill="white"):
    box = d.textbbox((0, 0), text, font=fnt)
    d.text(((width - (box[2] - box[0])) / 2 - box[0], y_centre - (box[1] + box[3]) / 2), text, font=fnt, fill=fill)


def arrows(d, cx, cy, half, thick):
    """Two arrows, one to the right above one to the left: the 'convert' symbol."""
    gap = thick * 2.2
    for sign, dy in ((1, -gap), (-1, gap)):
        y = cy + dy
        x0, x1 = cx - half * sign, cx + half * sign
        d.line([(x0, y), (x1 - sign * thick * 1.2, y)], fill="white", width=int(thick))
        head = thick * 2.0
        d.polygon([(x1, y), (x1 - sign * head, y - head * 0.9), (x1 - sign * head, y + head * 0.9)], fill="white")


def draw(size, simple):
    scale = 4                                   # draw large, shrink: smooth edges
    s = size * scale
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    grad = Image.new("RGBA", (s, s))
    gd = ImageDraw.Draw(grad)
    for y in range(s):
        t = y / (s - 1)
        gd.line([(0, y), (s, y)], fill=tuple(int(TOP[i] + (BOTTOM[i] - TOP[i]) * t) for i in range(3)) + (255,))
    mask = Image.new("L", (s, s), 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, s - 1, s - 1], radius=int(s * 0.22), fill=255)
    img.paste(grad, (0, 0), mask)
    d = ImageDraw.Draw(img)
    if simple:
        centred(d, "WSI", s * 0.52, font(int(s * 0.46)), s)
    else:
        centred(d, "iPath", s * 0.25, font(int(s * 0.27)), s)
        arrows(d, s / 2, s * 0.50, s * 0.17, s * 0.024)
        centred(d, "WSI", s * 0.745, font(int(s * 0.36)), s)
    return img.resize((size, size), Image.LANCZOS)


big = draw(256, simple=False)
big.save(os.path.join(OUT, "app.png"))
frames = [draw(n, simple=n <= 32) for n in (16, 24, 32, 48, 64, 128, 256)]
frames[-1].save(os.path.join(OUT, "app.ico"), format="ICO", sizes=[(f.width, f.height) for f in frames], append_images=frames[:-1])
print("app.png and app.ico written")
