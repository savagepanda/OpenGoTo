"""Builds src/OpenGoTo.Server/Pages/textures, the maps wrapped round the Sun, the Moon and the planets.

Input (data/raw/textures): the 2k maps from Solar System Scope (https://www.solarsystemscope.com/textures/),
licensed under CC BY 4.0, downloaded from https://www.solarsystemscope.com/textures/download/<name>:
  2k_sun.jpg 2k_moon.jpg 2k_mercury.jpg 2k_venus_atmosphere.jpg 2k_earth_daymap.jpg 2k_earth_nightmap.jpg
  2k_mars.jpg 2k_jupiter.jpg 2k_saturn.jpg 2k_saturn_ring_alpha.png 2k_uranus.jpg 2k_neptune.jpg

Output: equirectangular JPEGs (longitude 0 in the middle, north at the top), smaller where the body shows little
detail, and Saturn's rings as a strip from the inner edge (left) to the outer (right), alpha the rings' opacity.

Needs Pillow. Run:  python tools/build_textures.py
"""
from __future__ import annotations

import pathlib

from PIL import Image

ROOT = pathlib.Path(__file__).resolve().parent.parent
SRC = ROOT / "data" / "raw" / "textures"
OUT = ROOT / "src" / "OpenGoTo.Server" / "Pages" / "textures"

# source, output, width (height is half)
MAPS = [
    ("2k_sun.jpg", "sun.jpg", 1024),
    ("2k_moon.jpg", "moon.jpg", 2048),
    ("2k_mercury.jpg", "mercury.jpg", 1024),
    ("2k_venus_atmosphere.jpg", "venus.jpg", 1024),
    ("2k_earth_daymap.jpg", "earth.jpg", 2048),
    ("2k_earth_nightmap.jpg", "earth-night.jpg", 1024),
    ("2k_mars.jpg", "mars.jpg", 1024),
    ("2k_jupiter.jpg", "jupiter.jpg", 2048),
    ("2k_saturn.jpg", "saturn.jpg", 1024),
    ("2k_uranus.jpg", "uranus.jpg", 512),
    ("2k_neptune.jpg", "neptune.jpg", 512),
]


def main() -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    for src, out, width in MAPS:
        im = Image.open(SRC / src).convert("RGB")
        if im.width != width:
            im = im.resize((width, width // 2), Image.LANCZOS)
        im.save(OUT / out, "JPEG", quality=84, optimize=True, progressive=True)
    # The rings vary only with distance from Saturn: average the strip's rows into one, kept 4 high.
    ring = Image.open(SRC / "2k_saturn_ring_alpha.png").convert("RGBA")
    ring = ring.resize((1024, 1), Image.BOX).resize((1024, 4), Image.NEAREST)
    ring.save(OUT / "saturn-ring.png", "PNG", optimize=True)
    for f in sorted(OUT.iterdir()):
        print(f"{f.name:18} {f.stat().st_size // 1024:5} KB")


if __name__ == "__main__":
    main()
