"""Builds src/OpenGoTo.Core/Data/catalog.csv from the raw catalog downloads.

Inputs (data/raw):
  NGC.csv, addendum.csv       - OpenNGC (https://github.com/mattiaverga/OpenNGC), CC-BY-SA-4.0
  bsc_full/bsc5_full.tsv      - Yale Bright Star Catalogue 5th ed. (VizieR V/50), to magnitude 6.6
  constbounds/vi42.tsv        - IAU constellation boundaries (Roman 1987, VizieR VI/42)
  abell/v84_main.tsv, v84_pospn.tsv, v84_diam.tsv
                              - Strasbourg-ESO Catalogue of Galactic Planetary Nebulae (Acker et al. 1992,
                                VizieR V/84): positions, names and diameters, for the Abell PNe
  sharpless/vii20.tsv         - Sharpless (1959) catalogue of HII regions (VizieR VII/20)
  bsc_hd/v50_hd_bv.tsv        - the BSC's HD numbers and B-V colours (VizieR V/50)
  hipparcos/i239_hip_main.tsv - HIP to HD numbers, from the original Hipparcos catalogue (ESA 1997, VizieR I/239)
  hipparcos/i311_hip2.tsv     - parallaxes from the Hipparcos new reduction (van Leeuwen 2007, VizieR I/311)
and data/distances.csv, the hand-compiled distances to the Messier and Caldwell objects.

Output columns (semicolon separated, J2000 coordinates):
  Id;Name;Kind;RaHours;DecDeg;Mag;Const;Aliases;SizeArcmin;DistLy;BV;MinorArcmin;PosAngle
Aliases is a '|' separated list of extra searchable names. SizeArcmin is the deep-sky object's
major axis (OpenNGC MajAx), empty when unknown and for stars; MinorArcmin is its minor axis (MinAx)
and PosAngle the major axis's position angle in degrees, north through east (PosAng), each empty when
unknown, and left off the rows that have neither. DistLy is a star's distance in
light-years from its Hipparcos parallax, empty when the parallax is too small or too uncertain to
give one (under 0.2 mas, or an error over 20% of it), and a deep-sky object's from data/distances.csv. BV is a star's B-V colour index.

Stars: every BSC star down to magnitude 6.5 (the naked-eye limit under a dark sky). Their
constellation comes from the Bayer or Flamsteed name, or for the stars that have neither, from the
IAU boundaries. Deep-sky objects get their Caldwell number (OpenNGC Identifiers) as an alias.
The Abell planetary nebulae and the Sharpless HII regions are added as "Abell 39" and "Sh2-155", or as aliases
of the NGC/IC object they are the same as.

Run:  python -I tools/build_catalog.py
"""
from __future__ import annotations

import csv
import math
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
RAW = ROOT / "data" / "raw"
OUT = ROOT / "src" / "OpenGoTo.Core" / "Data" / "catalog.csv"

STAR_MAG_LIMIT = 6.5
BSC = RAW / "bsc_full" / "bsc5_full.tsv"
BOUNDARIES = RAW / "constbounds" / "vi42.tsv"
PN_DIR = RAW / "abell"
SHARPLESS = RAW / "sharpless" / "vii20.tsv"
BSC_HD = RAW / "bsc_hd" / "v50_hd_bv.tsv"
HIP_MAIN = RAW / "hipparcos" / "i239_hip_main.tsv"
HIP2 = RAW / "hipparcos" / "i311_hip2.tsv"
DISTANCES = ROOT / "data" / "distances.csv"  # hand-compiled, tracked in git
LY_PER = {"ly": 1.0, "kly": 1e3, "Mly": 1e6, "kpc": 3261.56}

ABELL_NAMES = {21: "Medusa Nebula"}

# Sharpless regions known by a name and not the same as an NGC/IC object.
SHARPLESS_NAMES = {
    101: "Tulip Nebula", 129: "Flying Bat Nebula", 240: "Spaghetti Nebula", 264: "Lambda Orionis Ring",
    276: "Barnard's Loop", 308: "Dolphin Head Nebula",
}
# Sharpless listed every HII region it saw; Simeis 147 is the remains of a supernova.
SHARPLESS_KINDS = {240: "SupernovaRemnant"}

# Sharpless regions that are the same as an NGC/IC object, which gets "Sh2-n" as an alias instead of a second
# entry. Only the usual identifications; a big region with several NGC objects in it and no clear match keeps
# its own entry (Sh2-185 around IC 59 and IC 63, Sh2-277 around IC 434 and the Flame Nebula).
SHARPLESS_SAME = {
    8: "NGC 6334", 11: "NGC 6357", 25: "M 8", 30: "M 20", 44: "IC 4701", 45: "M 17", 49: "M 16", 86: "NGC 6823",
    100: "NGC 6857", 103: "NGC 6960", 105: "NGC 6888", 117: "NGC 7000", 125: "IC 5146", 131: "IC 1396",
    142: "NGC 7380", 156: "IC 1470", 158: "NGC 7538", 162: "NGC 7635", 171: "NGC 7822", 184: "NGC 281",
    190: "IC 1805", 199: "IC 1848", 206: "NGC 1491", 212: "NGC 1624", 220: "NGC 1499", 222: "NGC 1579",
    229: "IC 405", 234: "IC 417", 236: "IC 410", 237: "NGC 1931", 238: "NGC 1555", 244: "M 1", 248: "IC 443",
    252: "NGC 2174", 255: "IC 2162", 273: "NGC 2264", 275: "NGC 2238", 279: "NGC 1977", 281: "M 42",
    288: "IC 466", 292: "IC 2177", 298: "NGC 2359", 311: "NGC 2467",
}

GREEK = {
    "Alp": "α", "Bet": "β", "Gam": "γ", "Del": "δ", "Eps": "ε", "Zet": "ζ", "Eta": "η", "The": "θ",
    "Iot": "ι", "Kap": "κ", "Lam": "λ", "Mu": "μ", "Nu": "ν", "Xi": "ξ", "Omi": "ο", "Pi": "π",
    "Rho": "ρ", "Sig": "σ", "Tau": "τ", "Ups": "υ", "Phi": "φ", "Chi": "χ", "Psi": "ψ", "Ome": "ω",
}
GREEK_FULL = {
    "Alp": "alpha", "Bet": "beta", "Gam": "gamma", "Del": "delta", "Eps": "epsilon", "Zet": "zeta",
    "Eta": "eta", "The": "theta", "Iot": "iota", "Kap": "kappa", "Lam": "lambda", "Mu": "mu", "Nu": "nu",
    "Xi": "xi", "Omi": "omicron", "Pi": "pi", "Rho": "rho", "Sig": "sigma", "Tau": "tau",
    "Ups": "upsilon", "Phi": "phi", "Chi": "chi", "Psi": "psi", "Ome": "omega",
}

# Bayer designation (as normalised from the BSC "Name" column) -> proper name.
PROPER_NAMES = {
    "Alp And": "Alpheratz", "Bet Cas": "Caph", "Gam Peg": "Algenib", "Alp Cas": "Schedar",
    "Bet Cet": "Diphda", "Gam Cas": "Navi", "Bet And": "Mirach", "Alp UMi": "Polaris",
    "Alp Eri": "Achernar", "Gam1And": "Almach", "Gam And": "Almach", "Alp Ari": "Hamal",
    "Bet Ari": "Sheratan", "Alp Cet": "Menkar", "Bet Per": "Algol", "Alp Per": "Mirfak",
    "Eta Tau": "Alcyone", "Alp Tau": "Aldebaran", "Bet Ori": "Rigel", "Alp Aur": "Capella",
    "Gam Ori": "Bellatrix", "Bet Tau": "Elnath", "Del Ori": "Mintaka", "Eps Ori": "Alnilam",
    "Zet Ori": "Alnitak", "Kap Ori": "Saiph", "Alp Ori": "Betelgeuse", "Alp Col": "Phact",
    "Bet Aur": "Menkalinan", "Bet CMa": "Mirzam", "Alp Car": "Canopus", "Gam Gem": "Alhena",
    "Alp CMa": "Sirius", "Eps CMa": "Adhara", "Del CMa": "Wezen", "Eta CMa": "Aludra",
    "Alp Gem": "Castor", "Alp CMi": "Procyon", "Bet Gem": "Pollux", "Zet Pup": "Naos",
    "Eps Car": "Avior", "Lam Vel": "Suhail", "Bet Car": "Miaplacidus", "Alp Hya": "Alphard",
    "Alp Leo": "Regulus", "Gam1Leo": "Algieba", "Gam Leo": "Algieba", "Bet UMa": "Merak",
    "Alp UMa": "Dubhe", "Del Leo": "Zosma", "Bet Leo": "Denebola", "Gam UMa": "Phecda",
    "Del UMa": "Megrez", "Gam Crv": "Gienah", "Alp1Cru": "Acrux", "Alp Cru": "Acrux",
    "Gam Cru": "Gacrux", "Bet Cru": "Mimosa", "Eps UMa": "Alioth", "Alp2CVn": "Cor Caroli",
    "Alp CVn": "Cor Caroli", "Zet UMa": "Mizar", "Alp Vir": "Spica", "Eta UMa": "Alkaid",
    "Bet Cen": "Hadar", "The Cen": "Menkent", "Alp Boo": "Arcturus", "Alp1Cen": "Rigil Kentaurus",
    "Alp Cen": "Rigil Kentaurus", "Alp2Lib": "Zubenelgenubi", "Bet UMi": "Kochab",
    "Gam UMi": "Pherkad", "Bet Lib": "Zubeneschamali", "Alp CrB": "Alphecca",
    "Alp Ser": "Unukalhai", "Del Sco": "Dschubba", "Bet1Sco": "Acrab", "Bet Sco": "Acrab",
    "Alp Sco": "Antares", "Alp TrA": "Atria", "Eta Oph": "Sabik", "Bet Dra": "Rastaban",
    "Alp1Her": "Rasalgethi", "Alp Her": "Rasalgethi", "Lam Sco": "Shaula", "Alp Oph": "Rasalhague",
    "The Sco": "Sargas", "Gam Dra": "Eltanin", "Eps Sgr": "Kaus Australis", "Del Sgr": "Kaus Media",
    "Lam Sgr": "Kaus Borealis", "Alp Lyr": "Vega", "Sig Sgr": "Nunki", "Zet Sgr": "Ascella",
    "Bet1Cyg": "Albireo", "Bet Cyg": "Albireo", "Alp Aql": "Altair", "Gam Aql": "Tarazed",
    "Alp Pav": "Peacock", "Gam Cyg": "Sadr", "Alp Cyg": "Deneb", "Eps Cyg": "Aljanah",
    "Alp Cep": "Alderamin", "Eps Peg": "Enif", "Alp Gru": "Alnair", "Alp PsA": "Fomalhaut",
    "Bet Peg": "Scheat", "Alp Peg": "Markab", "Eps Boo": "Izar", "Alp Lep": "Arneb",
    "Bet Eri": "Cursa", "Bet Lyr": "Sheliak", "Gam Lyr": "Sulafat", "Alp Lyn": "Alsciaukat",
    # Fainter or less bright stars that observers look for by name (IAU names).
    "Alp Dra": "Thuban", "Omi Cet": "Mira", "Del Crv": "Algorab", "Eps Vir": "Vindemiatrix",
    "Gam Vir": "Porrima", "Gam1Vir": "Porrima", "Bet Vir": "Zavijava", "Alp Aqr": "Sadalmelik",
    "Bet Aqr": "Sadalsuud", "Bet Aql": "Alshain", "Alp Del": "Sualocin", "Bet Del": "Rotanev",
    "Gam Cep": "Errai", "Bet Cep": "Alfirk", "Alp Cnc": "Acubens", "Del Cnc": "Asellus Australis",
    "Gam Cnc": "Asellus Borealis", "Gam Boo": "Seginus", "Bet Boo": "Nekkar", "Eta Boo": "Muphrid",
    "Bet Her": "Kornephoros", "Lam Ori": "Meissa", "Gam Eri": "Zaurak", "Del Gem": "Wasat",
    "Mu Gem": "Tejat", "Eta Gem": "Propus", "Eps Gem": "Mebsuta", "Bet CMi": "Gomeisa",
    "Zet Peg": "Homam", "Eta Peg": "Matar", "Alp Psc": "Alrescha", "Alp1Psc": "Alrescha",
    "Bet Cap": "Dabih", "Bet1Cap": "Dabih", "Del Cap": "Deneb Algedi", "Bet Lep": "Nihal",
    # Flamsteed number only: Alcor and the Pleiades.
    "80 UMa": "Alcor", "16 Tau": "Celaeno", "17 Tau": "Electra", "19 Tau": "Taygeta", "20 Tau": "Maia",
    "21 Tau": "Asterope", "23 Tau": "Merope", "27 Tau": "Atlas", "28 Tau": "Pleione",
}

# OpenNGC splits Serpens into its two halves; use the IAU abbreviation for both.
CONSTELLATION_FIXES = {"Se1": "Ser", "Se2": "Ser"}

# HR 5958 is T Coronae Borealis, a recurrent nova: the BSC gives its 1946 outburst magnitude (2.0),
# but it normally sits near magnitude 10, so it is not a bright star.
EXCLUDED_STARS = {"5958"}

# OpenNGC type code -> app object kind.
NGC_KINDS = {
    "G": "Galaxy", "GPair": "Galaxy", "GTrpl": "Galaxy", "GGroup": "Galaxy",
    "OCl": "OpenCluster", "GCl": "GlobularCluster", "Cl+N": "ClusterNebula",
    "PN": "PlanetaryNebula", "HII": "Nebula", "EmN": "Nebula", "RfN": "Nebula", "Neb": "Nebula",
    "SNR": "SupernovaRemnant", "DrkN": "DarkNebula", "*Ass": "StarCloud",
    "*": "Star", "**": "DoubleStar", "Nova": "Star", "Other": "Other",
}


IAU_CONSTELLATIONS = set(
    "And Ant Aps Aqr Aql Ara Ari Aur Boo Cae Cam Cnc CVn CMa CMi Cap Car Cas Cen Cep Cet Cha Cir Col Com "
    "CrA CrB Crv Crt Cru Cyg Del Dor Dra Equ Eri For Gem Gru Her Hor Hya Hyi Ind Lac Leo LMi Lep Lib Lup "
    "Lyn Lyr Men Mic Mon Mus Nor Oct Oph Ori Pav Peg Per Phe Pic Psc PsA Pup Pyx Ret Sge Sgr Sco Scl Sct "
    "Ser Sex Tau Tel Tri TrA Tuc UMa UMi Vel Vir Vol Vul".split())


def sexa_to_float(text: str, sep: str) -> float:
    text = text.strip()
    sign = -1.0 if text.startswith("-") else 1.0
    parts = [float(p) for p in text.lstrip("+-").split(sep)]
    while len(parts) < 3:
        parts.append(0.0)
    return sign * (parts[0] + parts[1] / 60.0 + parts[2] / 3600.0)


def read_boundaries():
    """Roman (1987) table rows (RA low h, RA up h, Dec low deg, constellation), in table order."""
    lines = [l for l in BOUNDARIES.read_text(encoding="utf-8").splitlines() if l.strip() and not l.startswith("#")]
    header = lines[0].split("\t")
    rows = []
    for line in lines[3:]:
        c = dict(zip(header, (x.strip() for x in line.split("\t"))))
        rows.append((float(c["RA_low"]), float(c["RA_up"]), float(c["DE_low"]), c["const"]))
    if len(rows) != 357:
        raise SystemExit(f"{BOUNDARIES}: expected 357 boundary rows, read {len(rows)}")
    return rows


B1875_JD = 2405889.258550475


def precess_from_j2000(ra_h: float, dec_d: float, jd: float) -> tuple[float, float]:
    """IAU 1976 precession of a J2000 position to the equinox of jd."""
    t = (jd - 2451545.0) / 36525.0
    arcsec = math.pi / 180 / 3600
    zeta = (2306.2181 * t + 0.30188 * t * t + 0.017998 * t ** 3) * arcsec
    z = (2306.2181 * t + 1.09468 * t * t + 0.018203 * t ** 3) * arcsec
    theta = (2004.3109 * t - 0.42665 * t * t - 0.041833 * t ** 3) * arcsec
    ra, dec = math.radians(ra_h * 15), math.radians(dec_d)
    a = math.cos(dec) * math.sin(ra + zeta)
    b = math.cos(theta) * math.cos(dec) * math.cos(ra + zeta) - math.sin(theta) * math.sin(dec)
    c = math.sin(theta) * math.cos(dec) * math.cos(ra + zeta) + math.cos(theta) * math.sin(dec)
    ra2 = (math.degrees(math.atan2(a, b) + z) / 15) % 24
    return ra2, math.degrees(math.asin(max(-1.0, min(1.0, c))))


def constellation_at(boundaries, ra_h: float, dec_d: float) -> str:
    """The IAU constellation holding a J2000 position (Roman 1987: precess to B1875, take the first row that holds it)."""
    ra, dec = precess_from_j2000(ra_h, dec_d, B1875_JD)
    for ra_low, ra_up, de_low, const in boundaries:
        if dec >= de_low and ra_low <= ra < ra_up:
            return const
    raise ValueError(f"no constellation at {ra_h} {dec_d}")


def fmt(x: float, digits: int) -> str:
    return f"{x:.{digits}f}"


def read_ngc(path: pathlib.Path):
    with path.open(encoding="utf-8", newline="") as f:
        yield from csv.DictReader(f, delimiter=";")


def strip_zeros(designation: str) -> str:
    # NGC0224 -> NGC 224, IC0001 -> IC 1, NGC0224A -> NGC 224A, C009 -> C 9 (the Caldwell objects in neither)
    m = re.fullmatch(r"(NGC|IC|C)0*(\d+)(.*)", designation)
    if m:
        return f"{m.group(1)} {m.group(2)}{m.group(3)}"
    return designation


def deep_sky_rows():
    rows = []
    seen_messier = set()
    for path in (RAW / "NGC.csv", RAW / "addendum.csv"):
        for r in read_ngc(path):
            kind = NGC_KINDS.get(r["Type"])
            if kind is None or not r["RA"] or not r["Dec"]:
                continue  # Dup, NonEx, or missing coordinates
            ra = sexa_to_float(r["RA"], ":")
            dec = sexa_to_float(r["Dec"], ":")
            mag_text = r["V-Mag"] or r["B-Mag"]
            mag = fmt(float(mag_text), 2) if mag_text else ""
            designation = strip_zeros(r["Name"])
            aliases = [designation]
            messier = r["M"].strip()
            if r["Name"] == "NGC5866" and not messier:
                messier = "102"  # M 102 is not flagged by OpenNGC; NGC 5866 is the usual identification
            if messier:
                mid = f"M {int(messier)}"
                if mid in seen_messier:
                    continue
                seen_messier.add(mid)
                aliases.insert(0, mid)
            for ident in (s.strip() for s in r["Identifiers"].split(",")):
                if m := re.fullmatch(r"C (\d{3})", ident):
                    aliases.append(f"C {int(m.group(1))}")
            for col in ("NGC", "IC"):
                for other in filter(None, (s.strip() for s in r[col].split(","))):
                    aliases.append(f"{col} {other.lstrip('0')}")
            common = [c.strip() for c in r["Common names"].split(",") if c.strip()]
            ident = aliases[0]
            name = common[0] if common else ident
            all_aliases = []
            for a in aliases + common:
                if a not in all_aliases:
                    all_aliases.append(a)
            const = CONSTELLATION_FIXES.get(r["Const"], r["Const"])
            size = fmt(float(r["MajAx"]), 2) if r["MajAx"].strip() else ""
            minor = fmt(float(r["MinAx"]), 2) if size and r["MinAx"].strip() else ""
            angle = fmt(float(r["PosAng"]), 0) if size and r["PosAng"].strip() else ""
            # DistLy and BV (columns 9 and 10) stay empty here: apply_distances fills in the distances.
            rows.append([ident, name, kind, fmt(ra, 6), fmt(dec, 5), mag, const, "|".join(all_aliases), size, "", "", minor, angle])
    return rows, seen_messier


def star_rows(boundaries):
    star_extras = star_distances_and_colours()
    rows = []
    used_names = set()
    disagree = []
    named_keys = set()
    used_aliases = set()
    lines = [l.rstrip() for l in BSC.read_text(encoding="utf-8").splitlines() if l.strip() and not l.startswith("#")]
    header = lines[0].split("\t")
    def vmag_of(line: str) -> float:
        try:
            return float(dict(zip(header, line.split("\t"))).get("Vmag", ""))
        except ValueError:
            return 99.0

    # Brightest first, so the brighter component of a multiple star gets the plain proper name.
    for line in sorted(lines[3:], key=vmag_of):
        cols = dict(zip(header, line.split("\t")))
        try:
            vmag = float(cols.get("Vmag", ""))
        except ValueError:
            continue
        if vmag > STAR_MAG_LIMIT or not cols.get("RAJ2000", "").strip():
            continue
        hr = cols["HR"].strip()
        if hr in EXCLUDED_STARS:
            continue
        # The BSC Name column is a Flamsteed number, then a Bayer letter and component digit, then the
        # constellation, in fixed columns: " 21Alp And", " 33    Psc", "   Kap1Scl", or blank.
        raw_name = re.sub(r"\s+", " ", cols["Name"].strip())
        fm = re.match(r"(\d+)\s*", raw_name)
        flamsteed_number = fm.group(1) if fm else None
        bayer = raw_name[fm.end():] if fm else raw_name  # drop Flamsteed number
        ra = sexa_to_float(cols["RAJ2000"], " ")
        dec = sexa_to_float(cols["DEJ2000"], " ")
        at = constellation_at(boundaries, ra, dec)
        const = bayer[-3:] if len(bayer) >= 3 else at
        if const != at:
            disagree.append(f"HR {hr} {raw_name}: {at}")
        flamsteed = f"{flamsteed_number} {const}" if flamsteed_number else None
        if bayer == const:
            bayer = ""  # Flamsteed number only
        proper = PROPER_NAMES.get(bayer) or PROPER_NAMES.get(flamsteed)
        if proper:
            named_keys.add(bayer if bayer in PROPER_NAMES else flamsteed)
        m = re.match(r"([A-Z][a-z]{1,2})\s*(\d?)\s*([A-Z][A-Za-z]{2})$", bayer)
        pretty = None
        full = None
        if m and m.group(1) in GREEK:
            sup = m.group(2)
            pretty = f"{GREEK[m.group(1)]}{sup} {m.group(3)}"
            full = f"{GREEK_FULL[m.group(1)]} {m.group(3)}"
        name = proper or pretty or flamsteed or f"HR {hr}"
        # The BSC lists some double stars as one entry per component under one name (Castor, Mizar):
        # brightest first, so the fainter one is "Castor B", "ζ UMa B", and the shared names stay with
        # the brighter.
        base, letter, component = name, "B", ""
        while name in used_names:
            component = f" {letter}"
            name = base + component
            letter = chr(ord(letter) + 1)
        used_names.add(name)
        aliases = [f"HR {hr}"]
        for a in (pretty, full, bayer, flamsteed):
            if a and component:
                a += component
            if a and a not in aliases and a != name and a not in used_aliases:
                aliases.append(a)
        used_aliases.update(aliases + [name])
        dist, bv = star_extras.get(hr, ("", ""))
        rows.append([f"HR {hr}", name, "Star", fmt(ra, 6), fmt(dec, 5), fmt(vmag, 2), const, "|".join(aliases), "",
                     dist, bv])
    rows.sort(key=lambda r: float(r[3]))
    # Each name's spelling for the star it belongs to; a pair like "Gam Vir" / "Gam1Vir" needs one hit.
    unused = sorted(k for k, v in PROPER_NAMES.items() if k not in named_keys
                    and not any(PROPER_NAMES.get(n) == v for n in named_keys))
    if unused:
        print("WARNING: proper names matching no star:", ", ".join(unused))
    return rows, disagree


def light_years(plx_mas: float, error_mas: float | None) -> str:
    """A distance from a parallax, by the rule ObjectInfo.DistanceFromParallax uses; empty if it isn't good enough."""
    if plx_mas <= 0.2 or (error_mas is not None and error_mas > plx_mas * 0.2):
        return ""
    ly = 1000.0 / plx_mas * 3.26156
    return f"{ly:.2f}" if ly < 100 else f"{ly:.0f}"


def star_distances_and_colours() -> dict[str, tuple[str, str]]:
    """HR number -> (light-years, B-V): the BSC's HD number, the HD star's HIP number, its Hipparcos parallax."""
    hd_to_hip: dict[str, str] = {}
    for r in sorted(read_vizier(HIP_MAIN), key=lambda r: float(r["Vmag"] or 99)):
        if r["HD"] and r["HD"] not in hd_to_hip:  # the brighter of a pair that shares an HD number
            hd_to_hip[r["HD"]] = r["HIP"]
    parallax = {r["HIP"]: (float(r["Plx"]), float(r["e_Plx"]) if r["e_Plx"] else None)
                for r in read_vizier(HIP2) if r["Plx"]}
    out, matched, far = {}, 0, 0
    for r in read_vizier(BSC_HD):
        plx = parallax.get(hd_to_hip.get(r["HD"], ""))
        dist = light_years(*plx) if plx else ""
        matched += plx is not None
        far += bool(plx) and not dist
        out[r["HR"]] = (dist, r["B-V"])
    print(f"Hipparcos parallaxes for {matched} of {len(out)} BSC stars; {far} too small or uncertain for a distance.")
    return out


def apply_distances(rows) -> int:
    """Fills DistLy for the deep-sky objects in data/distances.csv, found by their id or any of their names."""
    by_name: dict[str, list] = {}
    for row in rows:
        for n in {row[0], row[1], *row[7].split("|")}:
            if n:
                by_name.setdefault(n, []).append(row)
    done = 0
    for line in DISTANCES.read_text(encoding="utf-8").splitlines()[1:]:
        if not line.strip() or line.startswith("#") or line.startswith("Id;"):
            continue
        ident, value, unit, _source = line.split(";")
        matches = {id(r): r for r in by_name.get(ident, [])}
        if len(matches) != 1:
            print(f"WARNING: distances.csv: {ident} matches {len(matches)} objects")
            continue
        row = next(iter(matches.values()))
        row += [""] * (11 - len(row))
        ly = float(value) * LY_PER[unit]
        row[9] = f"{ly:.2f}" if ly < 100 else f"{ly:.0f}"
        done += 1
    return done


def read_vizier(path: pathlib.Path):
    """Rows of a VizieR tab-separated download as dicts: a header line, a units line and a dashes line, then data."""
    lines = [l.rstrip("\n") for l in path.read_text(encoding="utf-8").splitlines() if l.strip() and not l.startswith("#")]
    header = lines[0].split("\t")
    return [dict(zip(header, (x.strip() for x in line.split("\t")))) for line in lines[3:]]


def separation_arcmin(ra1_h: float, dec1: float, ra2_h: float, dec2: float) -> float:
    a1, d1, a2, d2 = math.radians(ra1_h * 15), math.radians(dec1), math.radians(ra2_h * 15), math.radians(dec2)
    c = math.sin(d1) * math.sin(d2) + math.cos(d1) * math.cos(d2) * math.cos(a1 - a2)
    return math.degrees(math.acos(max(-1.0, min(1.0, c)))) * 60


def by_designation(dso):
    """Every deep-sky row by its Id and aliases, to add names to it."""
    index = {}
    for r in dso:
        for a in [r[0]] + r[7].split("|"):
            index.setdefault(a, r)
    return index


def add_alias(row, alias: str) -> None:
    aliases = row[7].split("|")
    if alias not in aliases:
        row[7] = "|".join(aliases + [alias])


def abell_rows(dso, boundaries):
    """
    The Abell (1966) planetary nebulae, from the Strasbourg-ESO catalogue: its true PNe (accurate positions) and
    possible PNe (positions to about 1'). The objects of Abell's list found not to be PNe (A 11, 17, 32, 76: a
    galaxy, a reflection nebula, plate faults; A 85: a supernova remnant) are not in it and are left out.
    One that is an NGC or IC object (Abell 37 is IC 972) gets the Abell number as an alias instead of its own row.
    Returns the new rows and the Sharpless numbers the catalogue gives its PNe, as Sharpless number -> row.
    """
    index = by_designation(dso)
    diam = {r["PNG"]: float(r["oDiam"]) for r in read_vizier(PN_DIR / "v84_diam.tsv") if r["oDiam"]}
    entries = []  # (abell number, ra h, dec, diameter arcmin or None, other names, Sharpless numbers)
    seen = set()
    for r in read_vizier(PN_DIR / "v84_main.tsv"):
        names = [re.sub(r"\s+", " ", n.strip()) for n in [r["Name"]] + r["Idents"].split(",") if n.strip()]
        sharpless = [int(m.group(1)) for n in names if (m := re.fullmatch(r"Sh ?2- ?(\d+)", n))]
        abell = [int(m.group(1)) for n in names if (m := re.fullmatch(r"A (\d+)", n))]
        ra, dec = float(r["_RAJ2000"]) / 15, float(r["_DEJ2000"])
        main = strip_zeros(re.sub(r"(NGC|IC) ", r"\1", names[0]))  # "IC 972"
        if not abell:
            if sharpless and main in index:  # a PN known by its NGC/IC number: its Sharpless number goes there
                entries.append((None, ra, dec, None, [main], sharpless))
            elif sharpless:
                entries.append((None, ra, dec, diam.get(r["PNG"]), [], sharpless))
            continue
        if abell[0] in seen:
            continue  # listed twice (Abell 21)
        seen.add(abell[0])
        entries.append((abell[0], ra, dec, diam.get(r["PNG"]), [main] if main in index else [], sharpless))
    for r in read_vizier(PN_DIR / "v84_pospn.tsv"):
        if (m := re.fullmatch(r"A\s*(\d+)", r["Name"])) and int(m.group(1)) not in seen:
            seen.add(int(m.group(1)))
            entries.append((int(m.group(1)), float(r["_RAJ2000"]) / 15, float(r["_DEJ2000"]), None, [], []))

    rows, sharpless_pn = [], {}
    pn_rows = [r for r in dso if r[2] == "PlanetaryNebula"]
    for number, ra, dec, size, known, sharpless in entries:
        row = index[known[0]] if known else None
        if row is None and number is not None:
            # An Abell PN that OpenNGC has under another number, not named in the Strasbourg-ESO catalogue.
            near = [r for r in pn_rows if separation_arcmin(ra, dec, float(r[3]), float(r[4])) < 1.0]
            row = near[0] if near else None
        if row is None:
            ident = f"Abell {number}" if number is not None else f"Sh2-{sharpless[0]}"
            name = ABELL_NAMES.get(number, ident) if number is not None else SHARPLESS_NAMES.get(sharpless[0], ident)
            aliases = [ident] + ([f"PN A66 {number}"] if number is not None else [])
            if name != ident:
                aliases.append(name)
            row = [ident, name, "PlanetaryNebula", fmt(ra, 6), fmt(dec, 5), "", constellation_at(boundaries, ra, dec),
                   "|".join(aliases), fmt(size / 60, 2) if size else ""]
            rows.append(row)
        elif number is not None:
            add_alias(row, f"Abell {number}")
            add_alias(row, f"PN A66 {number}")
        for n in sharpless:
            sharpless_pn[n] = row
    return rows, sharpless_pn


def sharpless_rows(dso, sharpless_pn, boundaries):
    """
    The Sharpless (1959) HII regions. One that is an NGC/IC object (SHARPLESS_SAME, OpenNGC's own identifiers) or a
    planetary nebula from abell_rows gets "Sh2-n" as an alias; the rest get rows of their own.
    """
    index = by_designation(dso)
    same = {}
    for path in (RAW / "NGC.csv", RAW / "addendum.csv"):  # OpenNGC's own cross-identifications ("SH 2-155")
        for r in read_ngc(path):
            for ident in r["Identifiers"].split(","):
                if m := re.fullmatch(r"SH 2-(\d+)", ident.strip()):
                    designation = strip_zeros(r["Name"])
                    if designation in index:
                        same[int(m.group(1))] = index[designation]
    for n, designation in SHARPLESS_SAME.items():
        same[n] = index[designation]
    same.update(sharpless_pn)

    rows, far, rejected = [], [], []
    for r in read_vizier(SHARPLESS):
        n = int(r["Sh2"])
        ra, dec = float(r["_RAJ2000"]) / 15, float(r["_DEJ2000"])
        size = float(r["Diam"]) if r["Diam"] else None
        if n in same:
            row = same[n]
            # Sharpless's positions are to 0.1 minute of RA and 1' of Dec, for the middle of a big region: up to
            # about 20' off. Farther than that, or than the region's size, the identification is wrong.
            d = separation_arcmin(ra, dec, float(row[3]), float(row[4]))
            if d > max(30.0, size or 0):
                rejected.append(f"Sh2-{n} / {row[0]}: {d:.0f}'")
                if row[0] == f"Sh2-{n}":
                    row[3], row[4] = fmt(ra, 6), fmt(dec, 5)
                    continue
            else:
                if d > max(15.0, 0.5 * (size or 0)):
                    far.append(f"Sh2-{n} / {row[0]}: {d:.0f}'")
                add_alias(row, f"Sh2-{n}")
                continue
        ident = f"Sh2-{n}"
        name = SHARPLESS_NAMES.get(n, ident)
        rows.append([ident, name, SHARPLESS_KINDS.get(n, "Nebula"), fmt(ra, 6), fmt(dec, 5), "",
                     constellation_at(boundaries, ra, dec), "|".join([ident] + ([name] if name != ident else [])),
                     fmt(size, 2) if size else ""])
    if far:
        print("NOTE: Sharpless regions 15-30' from the object they are the same as:", "; ".join(far))
    if rejected:
        print("NOTE: identifications rejected, too far apart:", "; ".join(rejected))
    return rows, len(same) - len(rejected)


def main() -> int:
    dso, messier = deep_sky_rows()
    boundaries = read_boundaries()
    stars, disagree = star_rows(boundaries)
    abell, sharpless_pn = abell_rows(dso, boundaries)
    sharpless, sharpless_merged = sharpless_rows(dso + abell, sharpless_pn, boundaries)
    abell_count = sum(1 for r in dso + abell if any(a.startswith("Abell ") for a in r[7].split("|")))
    abell_new = sum(1 for r in abell if r[0].startswith("Abell "))
    sharpless_count = sum(1 for r in dso + abell + sharpless if any(a.startswith("Sh2-") for a in r[7].split("|")))
    dso += abell + sharpless
    with_distance = apply_distances(dso)
    if disagree:  # a name's constellation against the boundaries: stars right on a boundary
        print(f"NOTE: {len(disagree)} named stars lie across the boundary of their name's constellation:", "; ".join(disagree))
    caldwell = {a for r in dso for a in r[7].split("|") if re.fullmatch(r"C \d+", a)}
    if len(caldwell) != 109:
        print(f"WARNING: {len(caldwell)} Caldwell objects, not 109")
    unknown = sorted({r[6] for r in stars + dso} - IAU_CONSTELLATIONS)
    if unknown:
        print("WARNING: non-IAU constellation codes:", unknown)
    missing = sorted(set(f"M {i}" for i in range(1, 111)) - messier, key=lambda s: int(s[2:]))
    if missing:
        print("WARNING: Messier objects missing:", ", ".join(missing))
    named = sum(1 for s in stars if not s[1].startswith(("HR", *GREEK.values())) and not s[1][0].isdigit())
    OUT.parent.mkdir(parents=True, exist_ok=True)
    with OUT.open("w", encoding="utf-8", newline="") as f:
        f.write("# Generated by tools/build_catalog.py. J2000 coordinates.\n")
        f.write("# Deep-sky data: OpenNGC by Mattia Verga, CC-BY-SA-4.0 (https://github.com/mattiaverga/OpenNGC)\n")
        f.write("# Star data: Yale Bright Star Catalogue, 5th rev. ed. (Hoffleit & Warren 1991), via VizieR V/50\n")
        f.write("# Constellations of unnamed stars: IAU boundaries, Roman (1987), via VizieR VI/42\n")
        f.write("# Abell planetary nebulae: Strasbourg-ESO Catalogue of Galactic PNe (Acker et al. 1992), via VizieR V/84\n")
        f.write("# Sharpless HII regions: Sharpless (1959), via VizieR VII/20\n")
        f.write("# Star distances: Hipparcos, the new reduction (van Leeuwen 2007), via VizieR I/311 and I/239\n")
        f.write("Id;Name;Kind;RaHours;DecDeg;Mag;Const;Aliases;SizeArcmin;DistLy;BV;MinorArcmin;PosAngle\n")
        for row in stars + dso:
            row = row + [""] * (11 - len(row))
            if not any(row[11:]):
                row = row[:11]  # no shape: the row as before the shape columns
            f.write(";".join(c.replace(";", ",") for c in row) + "\n")
    print(f"Wrote {OUT.relative_to(ROOT)}: {len(stars)} stars ({named} with proper names), "
          f"{len(dso)} deep-sky objects, {len(messier)} Messier, {len(caldwell)} Caldwell, "
          f"{abell_count} Abell PNe ({abell_new} new), {sharpless_count} Sharpless ({len(sharpless)} new, "
          f"{sharpless_merged} the same as other objects), {with_distance} deep-sky distances.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
