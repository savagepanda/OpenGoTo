"""Builds src/OpenGoTo.Server/Pages/data/galaxies.bin, the galaxies the Galaxies level draws as the cosmic web.

Input (data/raw):
  2mrs/j_apjs_199_26_table3.tsv - the 2MASS Redshift Survey (Huchra et al. 2012, ApJS 199, 26; VizieR
                                  J/ApJS/199/26): 44,599 galaxies over the whole sky, brighter than Ks 11.75,
                                  with their positions and redshifts.

Each galaxy's distance is where it is now (comoving), from its redshift, in a flat ΛCDM universe with
Planck 2018's H0 67.7 km/s/Mpc and Ωm 0.31: the same as the Galaxies level's rings, so the two agree.
Redshift distances put a cluster's galaxies along the line of sight as their orbits move them (the
"fingers of God"); that is how the survey sees them. Galaxies under 300 km/s are left out: that near,
their own motions outweigh the expansion, and the catalogue has the Local Group's members at their
measured distances.

Output, little-endian: "GXY1", a uint32 count, then for each galaxy 7 bytes:
  uint16 RA (0-65535 for 0-360°), int16 Dec (±32767 for ±90°), uint16 distance (0.1 million ly),
  uint8 Ks magnitude (0.05 mag steps).

Run:  python -I tools/build_galaxies.py
"""
from __future__ import annotations

import math
import pathlib
import struct

ROOT = pathlib.Path(__file__).resolve().parent.parent
RAW = ROOT / "data" / "raw" / "2mrs" / "j_apjs_199_26_table3.tsv"
OUT = ROOT / "src" / "OpenGoTo.Server" / "Pages" / "data" / "galaxies.bin"

C_KM_S = 299792.458
H0, OM, OR = 67.7, 0.31, 9.1e-5
OL = 1 - OM - OR
MLY_PER_MPC = 3.26156
MIN_CZ = 300


def comoving_mly(z: float, steps: int = 200) -> float:
    """The distance now to what we see at redshift z (million light-years)."""
    e = lambda zz: math.sqrt(OM * (1 + zz) ** 3 + OR * (1 + zz) ** 4 + OL)
    h = z / steps
    s = 0.5 * (1 / e(0) + 1 / e(z)) + sum(1 / e(i * h) for i in range(1, steps))
    return C_KM_S / H0 * h * s * MLY_PER_MPC


def rows():
    header = None
    for line in RAW.read_text(encoding="utf-8").splitlines():
        if not line.strip() or line.startswith("#"):
            continue
        cells = [c.strip() for c in line.split("\t")]
        if header is None:
            header = cells
            continue
        if cells[0].startswith("-") or not cells[0][:1].isdigit():
            continue  # the units and dashes under the header
        yield dict(zip(header, cells))


def main() -> None:
    out = bytearray()
    n = kept = 0
    for r in rows():
        n += 1
        if not r.get("cz"):
            continue
        cz = float(r["cz"])
        if cz < MIN_CZ:
            continue
        ra, dec, k = float(r["RAJ2000"]), float(r["DEJ2000"]), float(r["Kcmag"])
        d = comoving_mly(cz / C_KM_S)
        out += struct.pack("<HhHB", round(ra / 360 * 65535) % 65536, round(dec / 90 * 32767),
                           min(65535, round(d * 10)), max(0, min(255, round(k * 20))))
        kept += 1
    OUT.parent.mkdir(parents=True, exist_ok=True)
    OUT.write_bytes(b"GXY1" + struct.pack("<I", kept) + out)
    print(f"{kept} of {n} galaxies -> {OUT.relative_to(ROOT)} ({OUT.stat().st_size:,} bytes)")


if __name__ == "__main__":
    main()
