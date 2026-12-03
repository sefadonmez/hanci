"""
Hancı logosu: turkuaz daire, krem servis kubbesi (kloş) ve kehribar buhar.
Çalıştırma:  python assets/logo/olustur.py   (Pillow gerekir: pip install pillow)

Üretilenler (bu klasöre):
  hanci-logo.png      1024 px, ayrıntılı (README, web)
  hanci-logo-256.png  programın içinde kullanılan logo
  hanci.ico           program ve kurulum simgesi (16–256 px; küçük boylarda sade çizim)
"""
import math
import os
from PIL import Image, ImageDraw

OUT = os.path.dirname(os.path.abspath(__file__))
TEAL, AMBER_LIGHT, CREAM = "#0F766E", "#FBBF24", "#FFF7E6"
S = 1024  # her şey 1024 px'de çizilir, küçültülerek kenarlar yumuşatılır


def detailed() -> Image.Image:
    im = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    d.ellipse([0, 0, S - 1, S - 1], fill=TEAL)
    for x in (400, 512, 624):  # buhar
        pts = [(x + 28 * math.sin(i / 10 * math.pi * 2), 180 + i * 13) for i in range(11)]
        d.line(pts, fill=AMBER_LIGHT, width=34, joint="curve")
    d.pieslice([200, 380, 824, 1000], 180, 360, fill=CREAM)      # kubbe
    d.ellipse([472, 330, 552, 410], fill=CREAM)                  # tutamak
    d.rounded_rectangle([150, 680, 874, 750], radius=35, fill=CREAM)  # tabak
    return im


def simple() -> Image.Image:
    """Görev çubuğu boyları (≤ 48 px): buhar yok, kubbe daha büyük ve kalın."""
    im = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    d.ellipse([0, 0, S - 1, S - 1], fill=TEAL)
    d.pieslice([150, 270, 874, 994], 180, 360, fill=CREAM)
    d.ellipse([452, 180, 572, 300], fill=CREAM)
    d.rounded_rectangle([110, 620, 914, 720], radius=50, fill=CREAM)
    return im


def scaled(im: Image.Image, size: int) -> Image.Image:
    return im.resize((size, size), Image.LANCZOS)


if __name__ == "__main__":
    big, small = detailed(), simple()
    big.save(os.path.join(OUT, "hanci-logo.png"))
    scaled(big, 256).save(os.path.join(OUT, "hanci-logo-256.png"))
    sizes = [16, 24, 32, 48, 64, 128, 256]
    frames = [scaled(small if s <= 48 else big, s) for s in sizes]
    frames[-1].save(os.path.join(OUT, "hanci.ico"), format="ICO", sizes=[(s, s) for s in sizes], append_images=frames[:-1])
    print("Logo dosyaları üretildi:", OUT)
