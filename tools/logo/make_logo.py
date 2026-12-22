"""Draws the Exile logo: a grid of apps, one of them leaving. Same family as Wander and Terminus (rounded tile, plain shapes).
Writes resources/app.ico and resources/exile.png (256 px). Needs Pillow: python tools/logo/make_logo.py resources"""
import os
import sys

from PIL import Image, ImageChops, ImageDraw, ImageFilter

S, K = 1024, 2                                   # drawing size, supersampling
N = S * K
TOP, BOTTOM = (52, 211, 190), (38, 92, 214)      # tile gradient, teal to blue
CORAL_A, CORAL_B = (255, 150, 160), (240, 78, 104)
SHADOW = (8, 30, 90)


def gradient(a, b):
    """Diagonal gradient, computed small then enlarged."""
    n = 256
    g = Image.new("RGB", (n, n))
    g.putdata([tuple(int(a[i] + (b[i] - a[i]) * (x + y) / (2 * n - 2)) for i in range(3)) for y in range(n) for x in range(n)])
    return g.resize((N, N), Image.BICUBIC).convert("RGBA")


def rounded(box, radius, angle=0):
    """Mask of a rounded square, turned around its own center."""
    m = Image.new("L", (N, N), 0)
    ImageDraw.Draw(m).rounded_rectangle([v * K for v in box], radius * K, fill=255)
    if angle:
        cx, cy = (box[0] + box[2]) / 2 * K, (box[1] + box[3]) / 2 * K
        m = m.rotate(angle, Image.BICUBIC, center=(cx, cy))
    return m


def paint(img, mask, fill, shadow=0, blur=0, dy=0):
    if shadow:
        soft = ImageChops.offset(mask, 0, dy * K).filter(ImageFilter.GaussianBlur(blur * K)).point(lambda v: v * shadow // 255)
        dark = Image.new("RGBA", (N, N), SHADOW + (0,))
        dark.putalpha(soft)
        img = Image.alpha_composite(img, dark)
    top = fill.copy() if isinstance(fill, Image.Image) else Image.new("RGBA", (N, N), fill)
    top.putalpha(ImageChops.multiply(top.getchannel("A"), mask))
    return Image.alpha_composite(img, top)


def build(small=False):
    """small: the 16 to 24 px icons, with bigger shapes, wider gaps and no shadow."""
    tile = rounded((40, 40, 984, 984), 232)
    img = paint(Image.new("RGBA", (N, N), (0, 0, 0, 0)), tile, gradient(TOP, BOTTOM))
    if small:
        a, size, gap, radius = 190, 285, 60, 70
        out, turn = (585, 130, 895, 440), -14
    else:
        a, size, gap, radius = 232, 248, 52, 66
        out, turn = (566, 176, 826, 436), -16
        # the place it has left: a faint outline
        hole = rounded((a + size + gap, a + 48, a + 2 * size + gap, a + 48 + size), radius)
        inner = rounded((a + size + gap + 16, a + 64, a + 2 * size + gap - 16, a + 32 + size), radius - 14)
        img = paint(img, ImageChops.subtract(hole, inner), (255, 255, 255, 95))
    top = a if small else a + 48
    for col, row in ((0, 0), (0, 1), (1, 1)):
        x, y = a + col * (size + gap), top + row * (size + gap)
        img = paint(img, rounded((x, y, x + size, y + size), radius), (255, 255, 255, 255), 0 if small else 70, 20, 14)
    if not small:
        out = (out[0] + 62, out[1] - 26, out[2] + 62, out[3] - 26)
    img = paint(img, rounded(out, radius + 4, turn), gradient(CORAL_A, CORAL_B), 0 if small else 120, 22, 18)
    img.putalpha(ImageChops.multiply(img.getchannel("A"), tile))
    return img.resize((S, S), Image.LANCZOS)


if __name__ == "__main__":
    out = sys.argv[1] if len(sys.argv) > 1 else "."
    os.makedirs(out, exist_ok=True)
    big, tiny = build(), build(small=True)
    big.resize((256, 256), Image.LANCZOS).save(os.path.join(out, "exile.png"))
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    frames = [(tiny if s <= 24 else big).resize((s, s), Image.LANCZOS) for s in sizes]
    frames[-1].save(os.path.join(out, "app.ico"), sizes=[(s, s) for s in sizes], append_images=frames[:-1])
