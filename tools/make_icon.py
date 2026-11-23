"""Zeichnet assets/icon.ico: zwei Leitungen laufen zu einer zusammen (wie auf der Skizze)."""
from pathlib import Path
from PIL import Image, ImageDraw

S = 1024
img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
d = ImageDraw.Draw(img)
d.rounded_rectangle((32, 32, S - 32, S - 32), 220, fill=(22, 25, 34, 255))


def bez(p0, p1, p2, p3, n=200):
    for i in range(n + 1):
        t = i / n
        u = 1 - t
        yield (u**3 * p0[0] + 3 * u * u * t * p1[0] + 3 * u * t * t * p2[0] + t**3 * p3[0],
               u**3 * p0[1] + 3 * u * u * t * p1[1] + 3 * u * t * t * p2[1] + t**3 * p3[1])


def stroke(pts, w, col):
    for x, y in pts:
        d.ellipse((x - w, y - w, x + w, y + w), fill=col)


CORAL, GREEN = (255, 122, 77, 255), (52, 211, 153, 255)
stroke(bez((230, 310), (470, 310), (430, 512), (640, 512)), 46, GREEN)
stroke(bez((230, 714), (470, 714), (430, 512), (640, 512)), 46, CORAL)
stroke([(x, 512) for x in range(620, 800, 2)], 46, CORAL)
for x, y, c in ((230, 310, GREEN), (230, 714, CORAL), (800, 512, CORAL)):
    d.ellipse((x - 92, y - 92, x + 92, y + 92), fill=c)
    d.ellipse((x - 46, y - 46, x + 46, y + 46), fill=(22, 25, 34, 255))

out = Path(__file__).resolve().parent.parent / "assets" / "icon.ico"
img.resize((256, 256), Image.LANCZOS).save(out, sizes=[(s, s) for s in (16, 20, 24, 32, 40, 48, 64, 128, 256)])
print(out)
