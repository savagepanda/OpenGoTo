"use strict";
// The zoomed-out views: wheel out of the Sky view past its widest and you leave the field for the Earth,
// then the solar system, and see the telescope's beam from outside, with its field of view round it.
// Each level is its own scene in its own units (Earth radii, AU), drawn on one 2D canvas over the sky:
//   Earth        - the globe turning with the time slider, the site on it, the beam leaving it, the Moon and
//                  the satellites' orbits; frame: equator of date (z north), so the stars stay put.
//   Solar system - the Sun, the planets on their orbits, the Moon round the Earth; frame: ecliptic (z north).
//   Stars        - the naked-eye stars round the Sun at their Hipparcos distances (light-years), with the
//                  constellation figures in 3D; frame: equator of date (z north).
//   Milky Way    - a model of the galaxy (thousand light-years) with the clusters, nebulae and Magellanic
//                  Clouds at their catalogue distances; frame: galactic, the centre at the origin.
//   Galaxies     - the galaxies with a known distance round ours (million light-years), and further out the
//                  observable universe round us, for its scale; frame: supergalactic.
// In the first two the background is the real sky at infinity, so the beam runs to the star it points at.
// Equator of date stands in for J2000 here: they differ by 0.4°, too little to see at these scales.

(() => {
const M = window.SkyMath;
const D2R = Math.PI / 180, R2D = 180 / Math.PI;
const sinD = d => Math.sin(d * D2R), cosD = d => Math.cos(d * D2R);
const clamp = (x, lo, hi) => Math.max(lo, Math.min(hi, x));
const dot = (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
const cross = (a, b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
const add = (a, b) => [a[0] + b[0], a[1] + b[1], a[2] + b[2]];
const sub = (a, b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
const mul = (a, k) => [a[0] * k, a[1] * k, a[2] * k];
const len = a => Math.hypot(a[0], a[1], a[2]);
const unit = a => { const l = len(a) || 1; return [a[0] / l, a[1] / l, a[2] / l]; };
const rows = (m, v) => [dot(m[0], v), dot(m[1], v), dot(m[2], v)];
const transpose = m => [[m[0][0], m[1][0], m[2][0]], [m[0][1], m[1][1], m[2][1]], [m[0][2], m[1][2], m[2][2]]];
const sepDeg = (a, b) => Math.acos(clamp(dot(unit(a), unit(b)), -1, 1)) * R2D;
/** Two unit vectors square to n and to each other. */
function basis(n) {
  const a = unit(cross(n, Math.abs(n[2]) < .9 ? [0, 0, 1] : [1, 0, 0]));
  return [a, cross(n, a)];
}

// --- frames and units (as Core's SkyFrames and SolarSystem) ---------------------------------------------
const OBLIQUITY = 23.4392911;
const EQ_TO_ECL = [[1, 0, 0], [0, cosD(OBLIQUITY), sinD(OBLIQUITY)], [0, -sinD(OBLIQUITY), cosD(OBLIQUITY)]];
const ECL_TO_EQ = transpose(EQ_TO_ECL);
// Galactic (x towards the centre, z the north galactic pole) and supergalactic, as Core's SkyFrames.
const EQ_TO_GAL = [[-0.0548755604, -0.8734370902, -0.4838350155], [0.4941094279, -0.4448296300, 0.7469822445],
  [-0.8676661490, -0.1980763734, 0.4559837762]];
const GAL_TO_SG = [[-0.7357425748, 0.6772612964, 0], [-0.0745537783, -0.0809914713, 0.9939225904],
  [0.6731453021, 0.7312711658, 0.1100812622]];
const EQ_TO_SG = EQ_TO_GAL.map((_, i) => [0, 1, 2].map(j => GAL_TO_SG[i][0] * EQ_TO_GAL[0][j] + GAL_TO_SG[i][1] * EQ_TO_GAL[1][j] + GAL_TO_SG[i][2] * EQ_TO_GAL[2][j]));
/** The Sun in the Milky Way (thousand light-years from the centre; a little north of the plane). */
const SUN_GAL = [-26.7, 0, .065];
const CLOUD_STEP = 3 * 3.6e6; // the cloud forecast's step (ms)
const PUSH_IN = 400; // how far to keep scrolling in at the Earth's nearest to go back to the field (as the sky's PUSH_OUT)
const SIDEREAL_DEG_PER_MS = 360.98564736629 / 86400000; // how fast the Earth turns
const EARTH_KM = 6371, AU_KM = 149597870.7, C_KM_S = 299792.458, EARTH_RADII_PER_AU = AU_KM / EARTH_KM;
const MOON_KM = 1737.4;

const COLORS = {
  scope: "rgb(255,159,67)", scopeSlewing: "rgb(255,205,100)", sel: "rgb(80,230,140)", hud: "rgb(200,210,225)", hudBg: "rgba(10,14,22,.75)",
  orbit: "rgba(120,150,200,.45)", satOrbit: "rgba(120,170,230,.16)", sat: "rgb(170,200,255)", grid: "rgba(150,190,230,.16)",
  horizon: "90,210,150", ocean: "rgb(38,86,128)", night: "rgba(4,8,18,.82)", label: "rgb(210,215,225)", dim: "rgb(140,150,170)",
};
const FONT = '"Segoe UI", -apple-system, Roboto, sans-serif';

/** How thick a galaxy's disc is for its width: the axis ratio of one seen edge on. */
const GALAXY_THICKNESS = .2;
/**
 * A galaxy's light across its disc, out to the catalogued size (the 25 mag/arcsec² isophote) in a unit circle:
 * a bright yellowish core, then a bluer disc that fades slowly, so it stays visible to the edge.
 */
function galaxyGlow(ctx) {
  const g = ctx.createRadialGradient(0, 0, 0, 0, 0, 1);
  for (const [at, rgb, alpha] of [[0, "255,240,215", .95], [.05, "255,232,200", .75], [.14, "240,228,245", .5], [.32, "215,215,255", .36],
    [.6, "200,205,255", .27], [.85, "190,200,255", .18], [.95, "190,200,255", .08], [1, "190,200,255", 0]]) g.addColorStop(at, `rgba(${rgb},${alpha})`);
  return g;
}

/**
 * A deep-sky object's axes on the sky, from the catalogue: its direction n (equator of date), the major axis
 * along the position angle (from north through east) and the minor square to it, and their ratio q (1 if unknown).
 */
function skyAxes(o) {
  const n = o.v, east = unit(cross([0, 0, 1], n)), north = cross(n, east), pa = (o.posAngle || 0) * D2R;
  return {
    n, major: add(mul(north, Math.cos(pa)), mul(east, Math.sin(pa))), across: add(mul(north, -Math.sin(pa)), mul(east, Math.cos(pa))),
    q: o.minorArcmin > 0 ? clamp(o.minorArcmin / o.sizeArcmin, 0, 1) : 1,
  };
}

/** "4.2", "43", "1,300". */
function fmt(x) { return x < 10 ? x.toFixed(1) : Math.round(x).toLocaleString("en-US"); }
/** "1.3 light-seconds" for a distance in km. */
function lightTime(km) {
  const s = km / C_KM_S;
  return s < 90 ? `${fmt(s)} light-seconds` : s < 5400 ? `${fmt(s / 60)} light-minutes` : `${fmt(s / 3600)} light-hours`;
}
/** "384,400 km", "5.2 AU" for a distance in km. */
function distanceText(km) { return km < 3e7 ? `${fmt(km)} km` : `${fmt(km / AU_KM)} AU`; }

// --- camera -----------------------------------------------------------------------------------------------

/**
 * Circles round a target point, free to turn any way: `dir` (from the target to the camera) and `upv` (up on the
 * screen) hold its orientation, which nothing pulls back to a level's north, so it tumbles over the poles and keeps
 * the screen as it was from level to level.
 */
class OrbitCamera {
  constructor() {
    this.target = [0, 0, 0]; this.dist = 5; this.fov = 50;
    this.dir = [cosD(20), 0, sinD(20)]; this.upv = [-sinD(20), 0, cosD(20)];
  }
  update(w, h) {
    // Kept square and of unit length, against rounding as the turns add up.
    const d = unit(this.dir);
    let u = sub(this.upv, mul(d, dot(this.upv, d)));
    if (len(u) < 1e-9) u = cross(d, Math.abs(d[2]) < .9 ? [0, 0, 1] : [1, 0, 0]); // up lost along the view: any square to it
    u = unit(u);
    this.dir = d; this.upv = u;
    this.pos = add(this.target, mul(d, this.dist));
    this.fwd = mul(d, -1);
    this.up = u;
    this.right = cross(this.fwd, u);
    this.f = h / 2 / Math.tan(this.fov / 2 * D2R);
    this.cx = w / 2; this.cy = h / 2;
    this.near = this.dist * 1e-5;
  }
  /** Screen position and depth of a point, or null if it is behind the camera. */
  project(p) {
    const d = sub(p, this.pos), z = dot(d, this.fwd);
    return z <= this.near ? null : [this.cx + this.f * dot(d, this.right) / z, this.cy - this.f * dot(d, this.up) / z, z];
  }
  /** Screen position of a direction at infinity (a star), or null if it is behind. */
  projectDir(v) {
    const z = dot(v, this.fwd);
    return z <= 1e-6 ? null : [this.cx + this.f * dot(v, this.right) / z, this.cy - this.f * dot(v, this.up) / z];
  }
  /** Looks from the side `from` points to (a direction from the target), keeping the distance, with the level's north (z) up. */
  lookFrom(from) {
    const d = unit(from), z = [0, 0, 1];
    this.dir = d;
    this.upv = Math.abs(dot(d, z)) < .999 ? sub(z, mul(d, dot(z, d))) : sub(this.upv, mul(d, dot(this.upv, d)));
  }
  /**
   * A drag: across the screen turns the view round the screen's up, and up or down round its right, so the
   * scene follows the hand whichever way up it is.
   */
  turn(dxDeg, dyDeg) {
    const d = this.dir, u = this.upv, r = cross(mul(d, -1), u);
    const a = dxDeg * D2R, b = dyDeg * D2R;
    let nd = sub(mul(d, Math.cos(a)), mul(r, Math.sin(a)));
    const nu = sub(mul(u, Math.cos(b)), mul(nd, Math.sin(b)));
    nd = add(mul(nd, Math.cos(b)), mul(u, Math.sin(b)));
    this.dir = nd; this.upv = nu;
  }
  /** Turns the screen round the line of sight, clockwise for a positive angle (the scene turns the other way). */
  roll(deg) {
    const d = this.dir, u = this.upv, r = cross(mul(d, -1), u);
    this.upv = add(mul(u, cosD(deg)), mul(r, sinD(deg)));
  }
  /**
   * How far to roll (degrees) to put the level's north (z) straight up on the screen, keeping the way it looks;
   * 0 when looking along the axis, where there is no north to put up.
   */
  northUpRoll() {
    const d = unit(this.dir), z = [0, 0, 1], t = sub(z, mul(d, dot(z, d)));
    if (len(t) < 1e-6) return 0;
    const u = this.upv, r = cross(mul(d, -1), u);
    return Math.atan2(dot(t, r), dot(t, u)) * R2D;
  }
  /** Turns the camera round the level's z axis (the Earth turning under it). */
  spin(deg) {
    const c = cosD(deg), s = sinD(deg), rz = v => [v[0] * c - v[1] * s, v[0] * s + v[1] * c, v[2]];
    this.dir = rz(this.dir); this.upv = rz(this.upv);
  }
}

// --- the levels -------------------------------------------------------------------------------------------
// min/max: how near and far the camera may be (in the level's units); past them the next level takes over.
const LEVELS = [
  { id: "earth", name: "Earth", min: 1.5, max: 120, start: 6 },
  { id: "system", name: "Solar system", min: .02, max: 90, start: 3.2 },
  { id: "stars", name: "Stars", min: 1, max: 4000, start: 22 },
  { id: "galaxy", name: "Milky Way", min: .3, max: 700, start: 40 },     // thousand light-years
  { id: "galaxies", name: "Galaxies", min: .15, max: 250000, start: 6 }, // million light-years, out past the observable universe
];
/** Each level's frame, from the equator of date (null: the equator itself). */
const FRAME_M = { earth: null, system: EQ_TO_ECL, stars: null, galaxy: EQ_TO_GAL, galaxies: EQ_TO_SG };
/** Where a deep level's objects are: its frame (from the equator), where the beam starts, and its unit in light-years. */
const DEEP = {
  stars: { m: null, origin: [0, 0, 0], unit: 1 },
  galaxy: { m: EQ_TO_GAL, origin: SUN_GAL, unit: 1e3 },
  galaxies: { m: EQ_TO_SG, origin: [0, 0, 0], unit: 1e6 },
};
const KIND_COLORS = {
  GlobularCluster: [255, 214, 140], OpenCluster: [150, 200, 255], ClusterNebula: [255, 150, 190], Nebula: [255, 140, 180],
  PlanetaryNebula: [120, 230, 210], SupernovaRemnant: [255, 170, 120], DarkNebula: [150, 150, 160], Galaxy: [230, 220, 255],
};
// Named groups of galaxies, labelled at one of their members.
const GROUPS = [["M81 group", "M 81"], ["Sculptor group", "C 65"], ["Leo triplet", "M 66"], ["Local Group", "M 31"]];
/**
 * The large-scale structure round us, for the Galaxies level: [kind, name, RA (hours), Dec (°), distance (million ly),
 * size (million ly: across, or a wall's length), a wall's width]. Rounded from the literature: the clusters' centres
 * from the Abell catalogue and the brightest galaxies, the near ones' distances measured and the far ones' from their
 * redshifts (as the universe's rings: where they are now); Laniakea as Tully et al. (2014) drew it, round the Great
 * Attractor. They are named at their centres; the survey's galaxies (galaxies.bin) show their shapes.
 */
const STRUCTURES = [
  ["supercluster", "Laniakea Supercluster, our home", 13.39, -53.3, 250, 520],
  ["supercluster", "Virgo Supercluster", 12.51, 12.4, 54, 110],
  ["supercluster", "Perseus–Pisces Supercluster", 2, 35, 250, 300],
  ["supercluster", "Coma Supercluster", 12.3, 24, 320, 300],
  ["supercluster", "Hercules Supercluster", 16.1, 18, 520, 330],
  ["supercluster", "Shapley Supercluster", 13.42, -31.5, 685, 400],
  ["supercluster", "Horologium–Reticulum Supercluster", 3.32, -50, 900, 550],
  ["void", "Local Void", 18.63, 18, 75, 150],
  ["void", "Boötes Void", 14.83, 46, 740, 330],
  ["wall", "CfA2 Great Wall", 12.5, 29, 330, 500, 300],
  ["wall", "Sloan Great Wall", 12.5, 3, 1040, 1370, 300],
  ["wall", "Huge-LQG, 73 quasars in a clump", 10.8, 14, 13100, 4000, 2000],
  ["wall", "Hercules–Corona Borealis Great Wall", 16, 30, 16300, 10000, 7000],
  ["cluster", "Virgo cluster", 12.51, 12.39, 54, 15],
  ["cluster", "Fornax cluster", 3.64, -35.45, 62, 5],
  ["cluster", "Centaurus cluster", 12.81, -41.3, 164, 10],
  ["cluster", "Hydra cluster", 10.61, -27.52, 181, 10],
  ["cluster", "Norma cluster", 16.25, -60.9, 235, 10],
  ["cluster", "Perseus cluster", 3.33, 41.5, 257, 15],
  ["cluster", "Leo cluster", 11.73, 19.83, 316, 10],
  ["cluster", "Coma cluster", 13, 27.98, 332, 20],
  ["cluster", "Hercules cluster", 16.09, 17.73, 524, 10],
  ["cluster", "Abell 3558, the Shapley Supercluster's core", 13.47, -31.5, 685, 15],
  ["cluster", "Bullet Cluster, two clusters colliding", 6.98, -55.95, 3970, 10],
  ["cluster", "El Gordo, the biggest cluster seen far off", 1.05, -49.25, 9980, 15],
  ["far", "Great Attractor", 13.39, -53.3, 250],
  ["far", "3C 273, the brightest quasar (magnitude 12.9)", 12.485, 2.05, 2200],
  ["far", "GN-z11", 12.607, 62.24, 31860],
  ["far", "JADES-GS-z14-0, one of the farthest galaxies known", 3.539, -27.86, 33830],
];
/** How many brightness steps the survey's galaxies are drawn in (by luminosity). */
const GALAXY_LEVELS = 6;
const STRUCTURE_COLORS = { supercluster: "140,160,255", void: "150,160,180", wall: "190,160,255", cluster: "235,215,255", far: "255,200,140" };
const LY_AU = 63241.08, PC_LY = 3.26156, SUN_ABS_MAG = 4.83;
/** The faintest the eye sees on a dark, moonless night: the horizon dome reaches out to the farthest thing this bright. */
const EYE_LIMIT_MAG = 6;
/** Smaller domes nested inside the horizon dome, at landmark distances from you, as a scale: [light-years, label]. */
const KM_LY = 1 / (LY_AU * AU_KM);
const DISTANCE_DOMES = [
  [35786 * KM_LY, "36,000 km: the geostationary satellites"],
  [384400 * KM_LY, "384,000 km: the Moon, 1.3 light-seconds"],
  [1 / LY_AU, "1 AU: the Sun, 8.3 light-minutes"],
  [30 / LY_AU, "30 AU: Neptune, 4 light-hours"],
  [4.24, "4.2 ly: the nearest star, Proxima Centauri"],
  [100, "100 ly"],
  [1000, "1,000 ly: most of the stars you see by eye are nearer"],
  [26700, "26,700 ly: the centre of the Milky Way"],
  [100000, "100,000 ly: as far as the Milky Way is wide"],
];
// The observable universe round us, in million light-years to where things are now (comoving distance, in a flat
// ΛCDM universe with Planck 2018's H0 67.7 km/s/Mpc and Ωm 0.31, 13.8 billion years old): its edge, the particle
// horizon, as far as light has had time to come from; the cosmic microwave background, the glow of the hot young
// universe, just inside it; and shells whose light left [billion years ago, distance now, note].
const EDGE_MLY = 46200, CMB_MLY = 45300;
const LOOKBACK = [["1", 1040, ""], ["4.6", 5480, ", as the Sun and Earth formed"], ["8", 11200, ""], ["12", 22700, ""],
  ["13.5", 33800, ": the farthest galaxies seen"]];

/** A star's colour from its B−V colour index: blue-white to red. */
const BV_COLORS = [[-.4, [155, 176, 255]], [0, [202, 215, 255]], [.4, [248, 247, 255]], [.6, [255, 244, 234]],
  [.8, [255, 230, 200]], [1.2, [255, 210, 161]], [1.6, [255, 190, 130]], [2.0, [255, 170, 110]]];
function starColor(bv) {
  if (bv == null) return [235, 238, 255];
  const x = clamp(bv, -.4, 2);
  for (let i = 1; i < BV_COLORS.length; i++) {
    const [b1, c1] = BV_COLORS[i], [b0, c0] = BV_COLORS[i - 1];
    if (x <= b1) { const k = (x - b0) / (b1 - b0); return c0.map((c, j) => Math.round(c + (c1[j] - c) * k)); }
  }
  return BV_COLORS[BV_COLORS.length - 1][1];
}
/** "25 ly", "1,300 ly", or in AU when under a twentieth of a light-year. */
function lyText(ly) {
  return ly < .05 ? `${fmt(ly * LY_AU)} AU` : ly < 1e6 ? `${fmt(sig3(ly))} ly` : ly < 1e9 ? `${fmt(sig3(ly / 1e6))} million ly`
    : `${fmt(sig3(ly / 1e9))} billion ly`;
}
/** Three significant figures past a thousand: distances aren't known better ("23,200", not "23,157"). */
function sig3(x) { if (x < 1000) return x; const k = Math.pow(10, Math.floor(Math.log10(x)) - 2); return Math.round(x / k) * k; }
/** When the light now arriving left: "in 2001", "1,300 years ago", "2.5 million years ago". */
function lightLeft(ly) {
  const year = new Date().getFullYear() - Math.round(ly);
  return ly < 1 ? `${fmt(ly * 365.25)} days ago` : ly < 2000 ? `in ${year}` : ly < 1e6 ? `${fmt(sig3(ly))} years ago`
    : ly < 1e9 ? `${fmt(sig3(ly / 1e6))} million years ago` : `${fmt(sig3(ly / 1e9))} billion years ago`;
}
/** A small seeded random number generator, so the model galaxy is the same every time. */
function seeded(seed) {
  return () => { seed = (seed + 0x6D2B79F5) | 0; let t = Math.imul(seed ^ (seed >>> 15), 1 | seed); t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t; return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
}

class CosmosView {
  constructor({ sky, canvas, crumbs, area, api, fetchBytes, onSelect, onActive, onZoomInPastNearest }) {
    Object.assign(this, { sky, canvas, crumbs, area, api, fetchBytes, onSelect, onActive, onZoomInPastNearest });
    this.ctx = canvas.getContext("2d");
    this.cam = new OrbitCamera();
    this.level = -1; // the field (the Sky view)
    this.opts = {};
    this.system = null; this.systemMs = 0; this.systemPending = false;
    this.orbits = null; this.orbitsAt = 0; this.orbitsPending = false;
    this.coast = null; this.coastPending = false;
    this.clouds = new Map(); // 3-hour step (ms) -> { state: "pending" | "ok" | "none", at, key, run, w, h }
    this.stars3d = null; // the stars with distances, and the figures through them, built once
    this.hits = [];
    this.fade = null; // { image, until } while one level gives way to another
    this.dirty = true;
    this.lastDraw = 0; this.lastDrawnMs = 0;
    if (window.Globes) Globes.onLoad(() => { this.dirty = true; }); // draw the globes once their maps arrive
    new ResizeObserver(() => this.resize()).observe(area);
    this.wire();
    this.resize();
  }

  get active() { return this.level >= 0; }
  setOptions(o) { this.opts = { ...o }; if (o.cosmos === false && this.active) this.exit(); this.dirty = true; }

  /** Opens a level (0 Earth, 1 solar system); `fromBelow` starts zoomed in, as if arriving from the level before. */
  enter(level, fromBelow = true, dist = 0) {
    if (!this.sky.site) return;
    const first = !this.active, kept = !first && level !== this.level ? this.viewInSky() : null;
    if (!first) this.snapshot();
    this.level = level;
    const L = LEVELS[level];
    this.cam.target = [0, 0, 0]; this.pinned = false; this.pinnedR = 0; this.pinnedId = null;
    this.cam.dist = fromBelow ? L.start : L.max * .7;
    this.startView();
    if (dist) this.cam.dist = clamp(dist, L.min * 2, L.max * .9); // arriving from the level above at the same scale
    if (kept) this.keepView(kept);
    if (first) {
      this.canvas.hidden = false; this.crumbs.hidden = false;
      this.sky.covered = true;
      this.onActive && this.onActive(true);
      requestAnimationFrame(t => this.frame(t));
    }
    this.renderCrumbs();
    this.dirty = true;
  }
  exit() {
    if (!this.active) return;
    this.level = -1;
    this.canvas.hidden = true; this.crumbs.hidden = true;
    this.sky.covered = false;
    this.sky.invalidate();
    this.onActive && this.onActive(false);
  }
  /** Which way the camera looks, and which way is up on the screen, on the sky (equator of date). */
  viewInSky() {
    const m = FRAME_M[LEVELS[this.level].id], toSky = v => m ? rows(transpose(m), v) : v;
    return { dir: toSky(this.cam.dir), up: toSky(this.cam.up) };
  }
  /**
   * Turns the camera of a level just entered to look the same way on the sky as in the level before, so that
   * going from level to level keeps your bearings, and the screen keeps its tilt: nothing on it turns.
   */
  keepView({ dir, up }) {
    const m = FRAME_M[LEVELS[this.level].id], from = v => m ? rows(m, v) : v;
    this.cam.dir = from(dir); this.cam.upv = from(up);
  }

  /** Back to the level's own starting view. */
  reset() { if (this.active) this.enter(this.level, true); }
  /**
   * Rolls the view, keeping the way it looks, until the level's north is straight up: the Earth's axis round the
   * Earth and among the stars, the ecliptic's pole among the planets, the galactic and supergalactic poles further out.
   */
  northUp() {
    if (!this.active) return;
    const deg = this.cam.northUpRoll();
    if (Math.abs(deg) < .01) return;
    this.northTurn = { deg, t0: performance.now(), done: 0 };
    this.dirty = true;
  }

  /** Where the camera starts: behind and above the beam's start, looking along the beam. */
  startView() {
    const b = this.beam(), up = [0, 0, 1];
    if (LEVELS[this.level].id === "earth") {
      const site = this.sitePos(this.sky.chartMs);
      const dir = b ? b.eq : site;
      this.cam.lookFrom(add(add(site, mul(dir, -.7)), mul(up, .35)));
    } else if (DEEP[LEVELS[this.level].id]) {
      // From the side of the beam, so its length shows; far enough out to take in what it is on. The
      // Milky Way from higher up, to see its disc.
      const id = LEVELS[this.level].id, f = DEEP[id], L = LEVELS[this.level];
      const dir = b ? (f.m ? rows(f.m, b.eq) : b.eq) : [1, 0, 0], side = unit(cross(dir, up)), t = b && this.target(b);
      this.cam.lookFrom(add(add(side, mul(dir, -.45)), mul(up, id === "galaxy" ? 1 : .4)));
      this.cam.target = f.origin;
      const d = t && t.distLy / f.unit;
      if (d && d < L.max * .6 && d * 1.4 > L.min) {
        this.cam.target = add(f.origin, mul(dir, d / 2));
        this.cam.dist = clamp(d * 1.4, this.cam.dist, L.max * .8);
      }
    } else {
      const sys = this.system, earth = sys ? sys.earth : [1, 0, 0], dir = b ? rows(EQ_TO_ECL, b.eq) : [0, 1, 0];
      this.cam.lookFrom(add(add(unit(earth), mul(dir, -.8)), mul(up, .9)));
      // Far enough out to take in the planet the telescope is on, else the selected one.
      const sel = this.sky.selected, want = b && b.on && b.on.body || sel && sel.id;
      const on = want && sys && sys.bodies.find(x => x.body === want);
      if (on && this.cam.dist < LEVELS[this.level].max) this.cam.dist = clamp(2.2 * len(on.xyz), this.cam.dist, LEVELS[this.level].max * .8);
    }
  }

  resize() {
    const r = this.area.getBoundingClientRect(), dpr = devicePixelRatio || 1;
    this.w = Math.max(1, r.width); this.h = Math.max(1, r.height); this.dpr = dpr;
    this.canvas.width = Math.round(this.w * dpr); this.canvas.height = Math.round(this.h * dpr);
    this.dirty = true;
  }

  renderCrumbs() {
    this.crumbs.replaceChildren(...[{ name: "Field", i: -1 }, ...LEVELS.map((l, i) => ({ name: l.name, i }))].flatMap(({ name, i }, k) => {
      const b = document.createElement("button");
      b.textContent = name;
      b.className = i === this.level ? "on" : "";
      b.title = i < 0 ? "Back to the sky from the field (Esc)" : `Zoom out to ${name === "Earth" ? "the Earth" : "the " + name.toLowerCase()}`;
      b.onclick = () => i < 0 ? this.exit() : this.enter(i, i > this.level);
      if (!k) return [b];
      const s = document.createElement("span"); s.textContent = "›";
      return [s, b];
    }));
  }

  /** Keeps the outgoing level's picture, to fade it out over the new one. */
  snapshot() {
    const c = document.createElement("canvas");
    c.width = this.canvas.width; c.height = this.canvas.height;
    c.getContext("2d").drawImage(this.canvas, 0, 0);
    this.fade = { image: c, start: performance.now(), ms: 450 };
  }

  // --- data ---------------------------------------------------------------------------------------------

  /**
   * The solar system at ms, and how fast the Earth, the Moon and each planet move (from the fetch before, or one
   * 10 minutes on), so that between fetches they glide (systemAt) rather than jump at each.
   */
  async fetchSystem(ms) {
    if (this.systemPending) return;
    this.systemPending = true;
    const get = t => this.api("desk/sky/system?utc=" + encodeURIComponent(new Date(t).toISOString()));
    try {
      const sys = await get(ms);
      const prev = this.system && this.systemMs !== ms && Math.abs(ms - this.systemMs) < 3.6e6 ? { sys: this.system, ms: this.systemMs } : null;
      const other = prev || { sys: await get(ms + 600000), ms: ms + 600000 };
      const k = 1 / (other.ms - ms), vel = (a, b) => b ? mul(sub(b, a), k) : [0, 0, 0];
      this.systemVel = {
        earth: vel(sys.earth, other.sys.earth), moon: vel(sys.moon, other.sys.moon),
        bodies: new Map(sys.bodies.map(b => [b.body, vel(b.xyz, (other.sys.bodies.find(x => x.body === b.body) || {}).xyz)])),
      };
      this.system = sys;
      this.systemMs = ms;
      this.systemCache = null;
      this.dirty = true;
    } catch (e) { /* try again on a later frame */ }
    finally { this.systemPending = false; }
  }
  /** The solar system at ms: the last fetch, with the Earth, Moon and planets moved on at their speeds then. */
  systemAt(ms) {
    const sys = this.system, v = this.systemVel;
    if (!sys || !v) return sys;
    const dt = ms - this.systemMs;
    if (!dt || Math.abs(dt) > 7 * 3.6e6) return sys;
    if (this.systemCache && this.systemCache.ms === ms && this.systemCache.of === sys) return this.systemCache.sys;
    const on = (p, u) => add(p, mul(u, dt));
    const at = { ...sys, earth: on(sys.earth, v.earth), moon: on(sys.moon, v.moon),
      bodies: sys.bodies.map(b => ({ ...b, xyz: on(b.xyz, v.bodies.get(b.body) || [0, 0, 0]) })) };
    this.systemCache = { ms, of: sys, sys: at };
    return at;
  }
  /** Where the Moon is from the Earth at ms (AU, ecliptic), gliding on from the last fetch rather than jumping at each. */
  moonAt(ms) {
    const sys = this.systemAt(ms);
    return sys ? sys.moon : null;
  }
  /** Where a body is in the solar-system level at ms (AU, ecliptic, from the Sun), as drawn there. */
  systemPos(id, ms) {
    const sys = this.systemAt(ms);
    if (!sys) return null;
    if (id === "Earth") return sys.earth;
    if (id === "Moon") return add(sys.earth, mul(sys.moon, this.opts.trueScale ? 1 : 40));
    const b = sys.bodies.find(x => x.body === id);
    return b ? b.xyz : id === "Sun" ? [0, 0, 0] : null;
  }
  async fetchOrbits() {
    if (this.orbitsPending) return;
    this.orbitsPending = true;
    try {
      const r = await this.api("desk/sky/orbits");
      this.orbits = { clock: r.now - Date.now(), list: r.satellites };
      this.orbitsAt = Date.now();
      this.dirty = true;
    } catch (e) { this.orbitsAt = Date.now(); }
    finally { this.orbitsPending = false; }
  }
  async fetchCoast() {
    if (this.coastPending) return;
    this.coastPending = true;
    try {
      this.coast = (await this.api("desk/sky/coastlines")).lines;
      this.dirty = true;
    } catch (e) { this.coast = []; } // an older server or no answer: the globe keeps its grid
    finally { this.coastPending = false; }
  }

  // --- what the telescope points at ---------------------------------------------------------------------

  /** Where the site is on the globe at a time (equator of date, Earth radii). */
  sitePos(ms) {
    const s = this.sky.site, lst = M.gmstDeg(ms) + s.longitudeDeg;
    return [cosD(s.latitudeDeg) * cosD(lst), cosD(s.latitudeDeg) * sinD(lst), sinD(s.latitudeDeg)];
  }
  /** A direction on the site's sky (alt, az) as a vector among the stars (equator of date), as it is now. */
  eqDir(alt, az) { const s = this.sky.site; return M.applyT(M.eqToHz(s.latitudeDeg, s.longitudeDeg, Date.now()), M.hzVector(alt, az)); }

  /**
   * The telescope's beam: its direction among the stars (as the mount points now; the time slider turns the
   * Earth under it, as tracking does), the field round it, and what it is on: a planet, the Moon or the Sun
   * within its field or a degree, else the selected object if it is that close. Null with no telescope.
   */
  beam() {
    const sky = this.sky;
    if (!sky.telescope) return null;
    // Where the mount is now, not the Sky view's eased drawing of it, which stands still while the sky is covered.
    const now = sky.predicted ? sky.predicted(sky.telescope, performance.now()) : sky.telescope;
    const eq = this.eqDir(now.alt, now.az);
    const field = sky.cameraFrame && this.opts.cameraFrame !== false ? Math.max(sky.cameraFrame.widthDeg, sky.cameraFrame.heightDeg)
      : sky.eyepiece ? sky.eyepiece.fieldDeg : null;
    const near = Math.max(1, field || 0);
    let on = null;
    for (const b of sky.bodies || []) {
      const d = sepDeg(eq, b.v);
      if (d < near && (!on || d < on.sep)) on = { id: b.id, name: b.name, body: b.body, sep: d };
    }
    const sel = sky.selected;
    if (!on && sel && sel.ra != null && sepDeg(eq, M.eqVector(sel.ra, sel.dec)) < near) on = { id: sel.id, name: sel.title, sep: 0 };
    return { eq, field, on, slewing: !!sky.telescope.slewing };
  }

  // --- the frame loop -----------------------------------------------------------------------------------

  frame(t) {
    if (!this.active) return;
    requestAnimationFrame(tt => this.frame(tt));
    const ms = this.sky.chartMs, id = LEVELS[this.level].id;
    // Every 10 minutes of the time shown round the Earth or close to a body, else every 6 hours among the planets.
    if ((id === "earth" || id === "system") && (!this.system || Math.abs(ms - this.systemMs) > (id === "earth" || this.pinnedR ? 6e5 : 6 * 3.6e6))) this.fetchSystem(ms);
    if (id === "earth" && this.opts.satellites !== false && Date.now() - this.orbitsAt > 10 * 60e3) this.fetchOrbits();
    if (id === "earth" && !this.coast) this.fetchCoast();
    if (id === "earth" && this.opts.weather !== false) this.fetchClouds(ms);
    // Round the Earth, the camera turns with it as the time changes: the ground stays put and day and night sweep
    // across it (sunrise comes to you), rather than the continents sliding past a terminator that stays put.
    if (id === "earth" && this.turnMs != null && ms !== this.turnMs && len(this.cam.target) === 0) {
      this.cam.spin(SIDEREAL_DEG_PER_MS * (ms - this.turnMs));
      this.dirty = true;
    }
    this.turnMs = id === "earth" ? ms : null;
    // Turning to north up: the rest of the roll, eased over a third of a second.
    if (this.northTurn) {
      const k = Math.min((t - this.northTurn.t0) / 350, 1), e = k * k * (3 - 2 * k);
      this.cam.roll(this.northTurn.deg * (e - this.northTurn.done));
      this.northTurn.done = e;
      if (k >= 1) this.northTurn = null;
      this.dirty = true;
    }
    // Centred on a body (the Moon round the Earth; a planet, the Moon or the Sun among the planets): the camera goes
    // with it as it moves.
    if (this.pinnedR && this.system && ms !== this.pinnedMs) {
      const p = id === "earth" ? mul(rows(ECL_TO_EQ, this.moonAt(ms)), EARTH_RADII_PER_AU) : this.systemPos(this.pinnedId, ms);
      if (p) { this.cam.target = p; this.dirty = true; }
      this.pinnedMs = ms;
    }
    // The Earth turns, the Moon and satellites move, the beam eases: draw a few times a second, more while dragging.
    if (this.fade || this.dirty || t - this.lastDraw > 250 || Math.abs(ms - this.lastDrawnMs) > 6e4) {
      this.dirty = false; this.lastDraw = t; this.lastDrawnMs = ms;
      this.draw(ms, t);
    }
  }

  draw(ms, t) {
    const ctx = this.ctx, w = this.w, h = this.h, cam = this.cam;
    ctx.setTransform(this.dpr, 0, 0, this.dpr, 0, 0);
    ctx.fillStyle = "#02040a"; ctx.fillRect(0, 0, w, h);
    cam.update(w, h);
    this.hits = []; this.labels = [];
    this.hzM = this.sky.site ? M.eqToHz(this.sky.site.latitudeDeg, this.sky.site.longitudeDeg, ms) : null;
    const level = LEVELS[this.level].id, frameM = level === "earth" ? null : EQ_TO_ECL;
    // The horizon dome reaches as far as the eye can see: far past the Earth and the planets, round the sky behind
    // them (so the sky that is up is shaded first, under everything); its edge only comes into view among the galaxies.
    const reach = this.eyeReach();
    const dome = level === "earth" ? { m: null, apex: this.sitePos(ms), R: reach.ly * LY_AU * EARTH_RADII_PER_AU, hidden: p => hides(cam, [0, 0, 0], 1, p) }
      : level === "system" && this.system ? { m: EQ_TO_ECL, apex: this.systemAt(ms).earth, R: reach.ly * LY_AU }
      : DEEP[level] ? { m: DEEP[level].m, apex: DEEP[level].origin, R: reach.ly / DEEP[level].unit } : null;
    if (dome) this.drawDomeSky(dome);
    if (level === "earth" || level === "system") this.drawStars(frameM);
    // The galaxies beyond the level, on the sky behind it (the Galaxies level has them all in place).
    if (level === "galaxy") this.drawSkyGalaxies(EQ_TO_GAL, o => o.distLy >= 1e6);
    else if (level === "earth") this.drawSkyGalaxies(null, undefined, v => hides(cam, [0, 0, 0], 1, add(cam.pos, mul(v, 1e6))));
    // Close round a body, not the galaxies behind it.
    else if (level === "system" && this.pinnedR) this.drawSkyGalaxies(frameM, undefined, v => hides(cam, cam.target, this.pinnedR, add(cam.pos, mul(v, 1e6))));
    else if (level !== "galaxies") this.drawSkyGalaxies(level === "stars" ? null : frameM);
    const info = level === "earth" ? this.drawEarthLevel(ms) : level === "system" ? this.drawSystemLevel(ms)
      : level === "stars" ? this.drawStarsLevel() : level === "galaxy" ? this.drawGalaxyLevel() : this.drawGalaxiesLevel();
    if (dome) this.drawHorizon(dome, info, reach);
    this.drawLabels();
    this.drawHud(info);
    if (this.fade) {
      const k = (t - this.fade.start) / this.fade.ms;
      if (k >= 1) this.fade = null;
      else { ctx.save(); ctx.setTransform(1, 0, 0, 1, 0, 0); ctx.globalAlpha = 1 - k; ctx.drawImage(this.fade.image, 0, 0); ctx.restore(); }
    }
  }

  /** The real stars, at infinity, turned into the level's frame (null: equator of date). */
  drawStars(frameM) {
    const ctx = this.ctx, cam = this.cam;
    for (const o of this.sky.objects || []) {
      if (!o.isStar || o.sortMag > 5.8) continue;
      const p = cam.projectDir(frameM ? rows(frameM, o.v) : o.v);
      if (!p || p[0] < 0 || p[1] < 0 || p[0] > this.w || p[1] > this.h) continue;
      const r = clamp(1.9 - .3 * o.sortMag, .45, 2.6);
      ctx.fillStyle = `rgba(225,232,255,${clamp(1.05 - o.sortMag * .13, .25, 1)})`;
      ctx.fillRect(p[0] - r / 2, p[1] - r / 2, r, r);
    }
  }

  // --- the Earth ------------------------------------------------------------------------------------------

  drawEarthLevel(ms) {
    const ctx = this.ctx, cam = this.cam, sky = this.sky, sun = sky.body("Sun");
    const sunDir = sun ? sun.v : null, site = this.sitePos(ms), b = this.beam();
    const moonEcl = this.moonAt(ms), moon = moonEcl ? mul(rows(ECL_TO_EQ, moonEcl), EARTH_RADII_PER_AU) : null;
    const moonR = MOON_KM / EARTH_KM;
    const earthHides = p => hides(cam, [0, 0, 0], 1, p);

    // The Moon first when it is further from the camera than the Earth, so the Earth covers it.
    const drawMoon = () => {
      if (!moon) return;
      const r = this.shown(moon, moonR, 3), up = this.isUp(sub(moon, site));
      if (!up) { ctx.save(); ctx.globalAlpha *= .35; }
      const mo = { ms, sun: sunDir, hidden: moonFar ? earthHides : null }, mapped = globe(ctx, cam, moon, r, "Moon", mo);
      if (mapped) this.marks(cam, moon, r, "Moon", mo);
      const s = mapped || drawSphere(ctx, cam, moon, r, sunDir, "rgb(190,186,175)", "rgba(10,10,14,.92)");
      if (!up) ctx.restore();
      if (s) this.hit(s, { id: "Moon", name: "Moon" }, 15, up ? "The Moon" : "The Moon (below the horizon)", up ? COLORS.label : COLORS.dim);
    };
    const moonFar = moon && len(sub(moon, cam.pos)) > len(cam.pos);
    if (moonFar) drawMoon();

    // Satellite orbits behind the Earth, then the globe, then what is in front of it.
    const sats = this.satellites(ms);
    this.strokeOrbits(sats, earthHides, true);
    this.drawGlobe(ms, sunDir, moon && !moonFar ? p => hides(cam, moon, this.shown(moon, moonR, 3), p) : null);
    this.strokeOrbits(sats, earthHides, false);
    if (!moonFar) drawMoon();

    // The site.
    const sp = cam.project(site);
    if (sp && dot(site, sub(cam.pos, site)) > 0) {
      ctx.fillStyle = COLORS.scope; ctx.beginPath(); ctx.arc(sp[0], sp[1], 3.5, 0, Math.PI * 2); ctx.fill();
      ctx.strokeStyle = "rgba(0,0,0,.6)"; ctx.lineWidth = 1; ctx.stroke();
      this.labels.push({ text: "You", x: sp[0], y: sp[1], offset: 7, color: COLORS.scope, size: 12, priority: 90 });
    }

    // Other telescopes at a star party stand at the same place: their beams in their colours.
    for (const o of sky.others || []) {
      if (o.shownAlt == null) continue;
      this.drawRay(add(site, mul(site, .002)), this.eqDir(o.shownAlt, o.shownAz), 400, earthHides, `rgba(${o.color.join(",")},.8)`, 1.5);
    }

    // The selected object, if the beam isn't on it.
    const sel = sky.selected;
    if (sel && sel.ra != null && !(b && b.on && b.on.id === sel.id)) {
      const dir = M.eqVector(sel.ra, sel.dec), end = sel.id === "Moon" && moon ? len(sub(moon, site)) - moonR : 400;
      this.drawRay(site, dir, end, earthHides, COLORS.sel, 1.4, [6, 5]);
    }

    let info = { title: "Earth", lines: [] };
    if (b) {
      const onMoon = b.on && b.on.body === "Moon" && moon;
      const length = onMoon ? len(sub(moon, site)) - moonR : 400;
      this.drawBeam(site, b, length, earthHides);
      if (onMoon) {
        const km = len(sub(moon, site)) * EARTH_KM;
        info.lines.push(`Telescope on the Moon, ${fmt(km)} km away: ${lightTime(km)}`);
        if (b.field) {
          const across = 2 * km * Math.tan(b.field / 2 * D2R);
          this.drawFootprint(add(site, mul(b.eq, length + moonR)), b.eq, across / 2 / EARTH_KM, earthHides);
          info.lines.push(`Field ${M.fieldText(b.field)}: ${fmt(across)} km across at the Moon, which is ${fmt(2 * MOON_KM)} km wide`);
        }
      } else info.lines.push(this.onText(b));
      // A satellite in the field: it lights up.
      for (const s of sats) if (s.now && b.field && sepDeg(b.eq, sub(s.now, site)) <= b.field / 2) { s.inField = true; info.lines.push(`${s.name} is in the field now`); }
    } else info.lines.push("Connect the telescope to see where it points.");
    this.drawSatellites(sats, earthHides, site);
    if (this.cloudLine) info.lines.push(this.cloudLine);
    info.title = `Earth · seen from ${fmt((len(cam.pos) - 1) * EARTH_KM)} km above it`;
    return info;
  }

  // --- the Earth's clouds ---------------------------------------------------------------------------------

  /**
   * The cloud cover on the steps either side of the time shown, from the server (NOAA's GFS model, every 3 hours),
   * then, one at a time, the rest of the time slider's 12 hours either way, so dragging it finds them there.
   */
  fetchClouds(ms) {
    if (!this.fetchBytes || !window.Globes) return;
    const a = Math.floor(ms / CLOUD_STEP) * CLOUD_STEP, now = Date.now();
    const wanted = [a, a + CLOUD_STEP];
    for (let t = Math.floor((now - 12 * 3.6e6) / CLOUD_STEP) * CLOUD_STEP; t <= now + 15 * 3.6e6; t += CLOUD_STEP) wanted.push(t);
    if ([...this.clouds.values()].some(c => c.pending)) return;
    for (const t of wanted) {
      const c = this.clouds.get(t);
      // Again after a while: a newer model run may have come out, or the internet come back.
      if (c && now - c.at < (c.state === "ok" ? 3 * 3.6e6 : 5 * 60e3)) continue;
      this.loadCloudStep(t, c);
      return;
    }
  }

  async loadCloudStep(t, old) {
    this.clouds.set(t, { ...old, state: old && old.state === "ok" ? "ok" : "pending", pending: true, at: Date.now() });
    let c = { state: "none", at: Date.now() };
    try {
      const r = await this.fetchBytes("desk/sky/clouds?utc=" + encodeURIComponent(new Date(t).toISOString()));
      if (r.ok) {
        const [w, h] = (r.headers.get("X-Grid") || "").split("x").map(Number), run = r.headers.get("X-Run") || "";
        const bytes = new Uint8Array(await r.arrayBuffer());
        const key = `clouds:${t}:${run}`;
        if (w > 0 && h > 0 && bytes.length === w * h && Globes.cloudTexture(key, w, h, bytes))
          c = { state: "ok", at: Date.now(), key, run: Date.parse(run), w, h };
      }
    } catch (e) { /* no clouds for now: asked again in a few minutes */ }
    if (c.state !== "ok" && old && old.state === "ok") c = { ...old, at: Date.now() }; // keep what we had
    this.clouds.set(t, c);
    this.dirty = true;
  }

  /** The clouds to draw at ms (Globes.draw's opts.clouds), and a line saying where they come from. */
  cloudsAt(ms) {
    if (this.opts.weather === false || !this.fetchBytes) return { clouds: null, line: null };
    const a = Math.floor(ms / CLOUD_STEP) * CLOUD_STEP, ca = this.clouds.get(a), cb = this.clouds.get(a + CLOUD_STEP);
    const okA = ca && ca.state === "ok" && ca.key, okB = cb && cb.state === "ok" && cb.key;
    if (!okA && !okB) {
      const loading = !ca || !cb || ca.pending || cb.pending;
      return { clouds: null, line: loading ? "Clouds: loading the forecast…" : "No cloud map for this time: it needs the internet (and weather downloads on in Settings)" };
    }
    const first = okA ? ca : cb, second = okB ? cb : ca;
    const hm = d => `${String(d.getUTCHours()).padStart(2, "0")} UTC`, runs = new Set([first.run, second.run].filter(Boolean));
    const from = [...runs].sort().map(r => `${new Date(r).toISOString().slice(5, 10)} ${hm(new Date(r))}`).join(" and ");
    return {
      clouds: { a: first.key, b: second.key, mix: okA && okB ? (ms - a) / CLOUD_STEP : 0, w: first.w, h: first.h },
      line: `Clouds: NOAA GFS forecast${from ? `, run of ${from}` : ""} (3-hourly, blended between)`,
    };
  }

  /** The globe: oceans, the grid of latitude and longitude, the night side and a thin atmosphere. */
  drawGlobe(ms, sunDir, hidden) {
    const ctx = this.ctx, cam = this.cam, gmst = M.gmstDeg(ms);
    // Its map, lit by the Sun with the cities' lights on the night side and the clouds over it; else a plain ocean, darkened below.
    const { clouds, line } = this.cloudsAt(ms);
    this.cloudLine = line;
    const mapped = globe(ctx, cam, [0, 0, 0], 1, "Earth", { ms, gmst, sun: sunDir, ambient: .1, clouds });
    const disc = mapped || drawSphere(ctx, cam, [0, 0, 0], 1, null, COLORS.ocean, null);
    if (!disc) return;
    const ll = (lat, lon) => [cosD(lat) * cosD(lon + gmst), cosD(lat) * sinD(lon + gmst), sinD(lat)];
    const front = p => dot(p, sub(cam.pos, p)) > 0;
    ctx.strokeStyle = COLORS.grid; ctx.lineWidth = 1;
    for (let lon = 0; lon < 360; lon += 30) this.polyline(Array.from({ length: 37 }, (_, i) => ll(-90 + i * 5, lon)), front);
    for (let lat = -60; lat <= 60; lat += 30) {
      ctx.strokeStyle = lat === 0 ? "rgba(150,190,230,.3)" : COLORS.grid;
      this.polyline(Array.from({ length: 73 }, (_, i) => ll(lat, i * 5)), front);
    }
    // The coastlines (Natural Earth).
    ctx.strokeStyle = mapped ? "rgba(230,240,220,.35)" : "rgba(200,225,180,.8)"; ctx.lineWidth = mapped ? .8 : 1.1;
    for (const flat of this.coast || []) {
      const pts = [];
      for (let i = 0; i < flat.length; i += 2) pts.push(ll(flat[i + 1], flat[i]));
      this.polyline(pts, front);
    }
    if (sunDir && !mapped) drawSphere(ctx, cam, [0, 0, 0], 1, sunDir, null, COLORS.night); // (the map is lit already)
    // A thin glow of air round the edge.
    drawAir(ctx, cam, [0, 0, 0], 1);
    // The major cities, once the globe is big enough (more as it grows), but not where the Moon is in front.
    this.marks(cam, [0, 0, 0], 1, "Earth", { ms, gmst, sun: sunDir, hidden });
  }

  /** Satellites from the server's orbits: each orbit in Earth radii and, at the time shown now, where it is. */
  satellites(ms) {
    if (!this.orbits || this.opts.satellites === false) return [];
    const now = Date.now() + this.orbits.clock, showsNow = Math.abs(ms - Date.now()) < 120e3;
    const keep = new Set(["sat:25544", this.sky.followId, this.sky.moverSel]);
    return this.orbits.list.map(o => {
      const pts = [];
      for (let i = 0; i < o.km.length; i += 3) pts.push([o.km[i] / EARTH_KM, o.km[i + 1] / EARTH_KM, o.km[i + 2] / EARTH_KM]);
      let p = null;
      if (showsNow) {
        const x = (now - o.startMs) / 1000 / o.stepSec, i = Math.floor(x);
        if (i >= 0 && i < pts.length - 1) p = add(mul(pts[i], 1 - (x - i)), mul(pts[i + 1], x - i));
      }
      return { id: o.id, name: o.name, pts, now: p, named: keep.has(o.id) };
    });
  }
  strokeOrbits(sats, earthHides, behind) {
    const ctx = this.ctx;
    // Only the ISS's orbit, and the one followed or picked: all 160 would hide the globe.
    for (const s of sats) {
      if (!s.named) continue;
      ctx.strokeStyle = behind ? COLORS.satOrbit : "rgba(150,190,240,.45)"; ctx.lineWidth = 1;
      this.polyline(s.pts, p => earthHides(p) === behind);
    }
  }
  drawSatellites(sats, earthHides, site) {
    const ctx = this.ctx, cam = this.cam;
    for (const s of sats) {
      if (!s.now || earthHides(s.now)) continue;
      const p = cam.project(s.now);
      if (!p) continue;
      const r = s.inField ? 4 : s.named ? 3 : 1.3, up = this.isUp(sub(s.now, site));
      ctx.fillStyle = s.inField ? COLORS.scope : s.named ? COLORS.sat : "rgba(170,200,255,.55)";
      if (!up) { ctx.save(); ctx.globalAlpha *= .3; }
      ctx.beginPath(); ctx.arc(p[0], p[1], r, 0, Math.PI * 2); ctx.fill();
      if (!up) ctx.restore();
      this.hits.push({ x: p[0], y: p[1], r: 8, id: s.id, name: s.name });
      if (s.named || s.inField) this.labels.push({ text: s.name, x: p[0], y: p[1], offset: 6, color: s.inField ? COLORS.scope : up ? COLORS.sat : COLORS.dim, size: 11, priority: up ? 50 : 40 });
    }
  }

  // --- the solar system -------------------------------------------------------------------------------------

  drawSystemLevel(ms) {
    const ctx = this.ctx, cam = this.cam, sys = this.systemAt(ms);
    const info = { title: "Solar system", lines: [] };
    if (!sys) { info.lines.push("Loading the planets…"); return info; }
    const earth = sys.earth, bodies = new Map(sys.bodies.map(b => [b.body, b]));
    const moonScale = this.opts.trueScale ? 1 : 40;
    const pos = name => name === "Moon" ? add(earth, mul(sys.moon, moonScale)) : bodies.get(name).xyz;

    // Orbits.
    ctx.lineWidth = 1;
    for (const [name, flat] of Object.entries(sys.orbits)) {
      ctx.strokeStyle = name === "Earth" ? "rgba(110,170,255,.55)" : COLORS.orbit;
      const pts = [];
      for (let i = 0; i < flat.length; i += 3) pts.push([flat[i], flat[i + 1], flat[i + 2]]);
      this.polyline(pts, () => true);
    }

    // The bodies, furthest first.
    const minPx = { Sun: 9, Jupiter: 5, Saturn: 5, Uranus: 4, Neptune: 4, Moon: 3 };
    const list = [...sys.bodies.map(b => ({ name: b.body, label: b.name, p: pos(b.body), r: b.radiusKm / AU_KM })),
      { name: "Earth", label: "Earth", p: earth, r: EARTH_KM / AU_KM }];
    list.sort((a, b) => len(sub(b.p, cam.pos)) - len(sub(a.p, cam.pos)));
    const colors = M.bodyColors, earthColor = [90, 150, 230];
    for (const o of list) {
      // Close round a body: the others behind it are hidden, labels and all.
      if (this.pinnedId && o.name !== this.pinnedId && hides(cam, cam.target, this.pinnedR, o.p)) continue;
      const r = this.shown(o.p, o.r, minPx[o.name] || 3.5), c = o.name === "Earth" ? earthColor : colors[o.name] || [200, 200, 200];
      let s;
      // Dimmed below the horizon, but not the body the camera is close round, which would look see-through.
      const fromEarth = o.name === "Earth" ? null : (this.sky.body && this.sky.body(o.name) || {}).v, up = !fromEarth || o.name === this.pinnedId || this.isUp(fromEarth);
      if (!up) { ctx.save(); ctx.globalAlpha *= .35; }
      if (o.name === "Sun") s = drawSun(ctx, cam, o.p, r);
      else {
        const go = { ms, toWorld: eqToEcl, sun: unit(mul(o.p, -1)), gmst: o.name === "Earth" ? M.gmstDeg(ms) : null };
        s = globe(ctx, cam, o.p, r, o.name, go);
        if (s) this.marks(cam, o.p, r, o.name, go);
        else s = drawSphere(ctx, cam, o.p, r, unit(mul(o.p, -1)), `rgb(${c.join(",")})`, "rgba(6,8,14,.9)");
      }
      if (!up) ctx.restore();
      if (!s) continue;
      this.hit(s, { id: o.name, name: o.label }, o.name === "Earth" ? 60 : o.name === "Sun" ? 70 : 40 - (up ? 0 : 10), o.label, o.name === "Earth" ? "rgb(140,190,255)" : up ? COLORS.label : COLORS.dim);
    }

    // The beam from the Earth.
    const b = this.beam(), sel = this.sky.selected, none = () => false;
    if (sel && sel.ra != null && !(b && b.on && b.on.id === sel.id)) {
      const target = bodies.has(sel.id) || sel.id === "Moon" ? pos(sel.id) : null;
      const dir = target ? unit(sub(target, earth)) : rows(EQ_TO_ECL, M.eqVector(sel.ra, sel.dec));
      this.drawRay(earth, dir, target ? len(sub(target, earth)) : 300, none, COLORS.sel, 1.4, [6, 5]);
    }
    if (b) {
      const onBody = b.on && (bodies.has(b.on.body) || b.on.body === "Moon") ? b.on.body : null;
      const target = onBody ? pos(onBody) : null;
      const dir = target ? unit(sub(target, earth)) : rows(EQ_TO_ECL, b.eq);
      const length = target ? len(sub(target, earth)) : 300;
      this.drawBeam(earth, { ...b, eq: dir }, length, none);
      if (onBody) {
        const trueKm = onBody === "Moon" ? len(sys.moon) * AU_KM : length * AU_KM;
        info.lines.push(`Telescope on ${onBody === "Moon" ? "the Moon" : onBody}, ${distanceText(trueKm)} away: ${lightTime(trueKm)}`);
        if (b.field) {
          const across = 2 * trueKm * Math.tan(b.field / 2 * D2R), wide = 2 * bodies.get(onBody).radiusKm;
          this.drawFootprint(target, dir, across / 2 / AU_KM * (onBody === "Moon" ? moonScale : 1), none);
          info.lines.push(`Field ${M.fieldText(b.field)}: ${distanceText(across)} across there; ${onBody === "Moon" ? "the Moon" : onBody} is ${fmt(wide)} km wide`);
        }
      } else info.lines.push(this.onText(b));
    } else info.lines.push("Connect the telescope to see where it points.");
    if (!this.opts.trueScale) info.lines.push("Sizes enlarged to be seen, and the Moon's orbit 40× (View ▸ True scale)");
    // Close to a body, how high above it, in km.
    const pinned = this.pinnedId && list.find(o => o.name === this.pinnedId);
    info.title = pinned ? `${pinned.label} · seen from ${fmt((len(sub(cam.pos, pinned.p)) - pinned.r) * AU_KM)} km above it`
      : `Solar system · seen from ${fmt(len(sub(cam.pos, cam.target)))} AU`;
    return info;
  }

  // --- the stars round the Sun ----------------------------------------------------------------------------

  /**
   * The stars with a distance, placed in light-years (equator of date, the Sun at the centre), with their
   * brightness as absolute magnitude; and the constellation figures through them, each point matched to
   * the catalogue star within 0.1° of it. Built once.
   */
  starsInSpace() {
    if (this.stars3d) return this.stars3d;
    const sky = this.sky, list = [];
    for (const o of sky.objects || []) {
      if (!o.isStar || !(o.distLy > 0) || o.mag == null) continue;
      list.push({ o, p: mul(o.v, o.distLy), abs: o.mag - 5 * Math.log10(o.distLy / PC_LY / 10), rgb: starColor(o.bv) });
    }
    if (!list.length) return null;
    const near = Math.cos(.1 * D2R), at = v => {
      let best = null, bd = near;
      for (const s of list) { const d = dot(s.o.v, v); if (d > bd) { bd = d; best = s; } }
      return best;
    };
    const figures = (sky.figures || []).map(flat => {
      const pts = [], ids = [];
      for (let i = 0; i < flat.length; i += 2) {
        const s = at(M.eqVector(flat[i], flat[i + 1]));
        pts.push(s ? s.p : null);
        if (s) ids.push(s.o.id);
      }
      return { pts, ids, group: 0 };
    });
    // Strips that share a star belong to one figure: a constellation, so it can be picked out as a whole.
    const parent = figures.map((_, i) => i), root = i => parent[i] === i ? i : (parent[i] = root(parent[i]));
    const firstWith = new Map();
    figures.forEach((f, i) => f.ids.forEach(id => {
      if (firstWith.has(id)) parent[root(i)] = root(firstWith.get(id)); else firstWith.set(id, i);
    }));
    figures.forEach((f, i) => { f.group = root(i); });
    return this.stars3d = { list, figures };
  }

  /** Every catalogue object with a known distance: stars, and the Messier and Caldwell objects. */
  withDistance() {
    if (this.distFrom !== this.sky.objects) { this.distFrom = this.sky.objects; this.distList = (this.sky.objects || []).filter(o => o.distLy > 0); }
    return this.distList;
  }
  /** Where an object with a distance is in a deep level's frame and units. */
  place(id, o) { const f = DEEP[id]; return add(f.origin, mul(f.m ? rows(f.m, o.v) : o.v, o.distLy / f.unit)); }

  /**
   * What the beam is on, if its distance is known: what it is on, else the brightest object with a
   * distance in its field or that the beam falls within. Null for a planet, or for something whose
   * distance isn't known.
   */
  target(b) {
    const byId = this.sky.byId, on = b.on && byId && byId.get(b.on.id);
    if (on && on.distLy > 0) return on;
    if (b.on && (this.inSolarSystem(b.on) || !(on && on.isStar))) return null;
    // In the field, or the beam within the object's own extent (it may be inside a big galaxy or nebula).
    const half = Math.max((b.field || 0) / 2, .1);
    let best = null;
    for (const o of this.withDistance()) {
      if (sepDeg(b.eq, o.v) <= Math.max(half, (o.sizeArcmin || 0) / 120) && (!best || (o.mag ?? 99) < (best.mag ?? 99))) best = o;
    }
    return best;
  }

  /**
   * A deep level's beam from the Sun (or the Milky Way) to what it is on, with the field's footprint there,
   * and the selected object's dashed line; says how far and how wide in `info`.
   */
  deepBeam(id, info, b, t) {
    const f = DEEP[id], none = () => false, cam = this.cam, sky = this.sky, sel = sky.selected;
    // With no distance the beam runs out of the view, but no further than the edge of the observable universe.
    const dirOf = v => f.m ? rows(f.m, v) : v;
    const far = Math.min(Math.max(len(sub(cam.pos, f.origin)) * 3, LEVELS[this.level].min * 100), EDGE_MLY * 1e6 / f.unit);
    const selObj = sel && sky.byId && sky.byId.get(sel.id);
    if (sel && sel.ra != null && !(t && t.id === sel.id) && !(b && b.on && b.on.id === sel.id)) {
      const known = selObj && selObj.distLy > 0;
      this.drawRay(f.origin, dirOf(M.eqVector(sel.ra, sel.dec)), known ? selObj.distLy / f.unit : far, none, COLORS.sel, 1.4, [6, 5]);
    }
    if (!b) { info.lines.push("Connect the telescope to see where it points."); return; }
    const dir = dirOf(b.eq);
    this.drawBeam(f.origin, { ...b, eq: dir }, t ? t.distLy / f.unit : far, none);
    if (!t) {
      info.lines.push(!b.on ? "Telescope pointing where nothing with a known distance is in its field"
        : `Telescope on ${b.on.name}: ${this.inSolarSystem(b.on) ? "in the solar system, far too close to tell apart from the Sun here" : "its distance isn't in the catalogue, so the beam runs on"}`);
      return;
    }
    const end = add(f.origin, mul(dir, t.distLy / f.unit));
    if (id !== "stars" || !t.isStar) { // the Stars level rings its own stars
      const q = cam.project(end);
      if (q) {
        this.ctx.strokeStyle = COLORS.scope; this.ctx.lineWidth = 1.3;
        this.ctx.beginPath(); this.ctx.arc(q[0], q[1], 6, 0, Math.PI * 2); this.ctx.stroke();
        this.labels.push({ text: `${t.messier || t.name} · ${lyText(t.distLy)}`, x: q[0], y: q[1], offset: 9, color: COLORS.scope, size: 12, priority: 95 });
      }
    }
    info.lines.push(`Telescope on ${t.name}, ${lyText(t.distLy)} away: the light you see left it ${lightLeft(t.distLy)}`);
    if (b.field) {
      const across = 2 * t.distLy * Math.tan(b.field / 2 * D2R);
      this.drawFootprint(end, dir, across / 2 / f.unit, none);
      const size = t.sizeArcmin > 0 ? `; ${t.name} is about ${lyText(2 * t.distLy * Math.tan(t.sizeArcmin / 120 * D2R))} across` : "";
      info.lines.push(`Field ${M.fieldText(b.field)}: ${lyText(across)} across at ${t.name}'s distance${size}`);
    }
  }

  /** The objects with a distance that `keep` takes, as dots (galaxies at their true size, at least a dot), labelled and pickable. */
  drawPlaced(id, t, keep) {
    const ctx = this.ctx, cam = this.cam, f = DEEP[id], sel = this.sky.selected;
    for (const o of this.withDistance()) {
      if (!keep(o)) continue;
      const q = cam.project(this.place(id, o));
      if (!q || q[0] < -40 || q[1] < -40 || q[0] > this.w + 40 || q[1] > this.h + 40) continue;
      const c = KIND_COLORS[o.kind] || [200, 200, 210], mine = t && t.id === o.id, isSel = sel && sel.id === o.id, up = this.isUp(o.v);
      if (!up) { ctx.save(); ctx.globalAlpha *= .28; }
      let r = o.messier ? 2.2 : 1.6, dot = 1;
      if (o.kind === "Galaxy" && o.sizeArcmin > 0) {
        const px = o.distLy * Math.tan(o.sizeArcmin / 120 * D2R) / f.unit * cam.f / q[2];
        if (px > 2.5) this.drawGalaxyDisc(id, o, q);
        r = Math.max(r, Math.min(px * .25, 4));
        dot = clamp((6 - px) / 3, 0, 1); // past a few pixels across the disc's own core shows where it is
      }
      if (dot > 0) {
        ctx.save(); ctx.globalAlpha *= dot;
        ctx.fillStyle = `rgb(${c.join(",")})`; ctx.beginPath(); ctx.arc(q[0], q[1], r, 0, Math.PI * 2); ctx.fill();
        ctx.restore();
      }
      if (isSel && !mine) { ctx.strokeStyle = COLORS.sel; ctx.lineWidth = 1.2; ctx.beginPath(); ctx.arc(q[0], q[1], r + 4, 0, Math.PI * 2); ctx.stroke(); }
      if (!up) ctx.restore();
      this.hits.push({ x: q[0], y: q[1], r: Math.max(5, r), id: o.id, name: o.name });
      if (!mine) this.labels.push({ text: isSel ? `${o.messier || o.name} · ${lyText(o.distLy)}${up ? "" : " (below the horizon)"}` : o.messier || o.name, x: q[0], y: q[1], offset: r + 4,
        color: isSel ? COLORS.sel : up ? COLORS.dim : "rgba(140,150,170,.45)", size: isSel ? 12 : 10.5, priority: isSel ? 90 : (o.messier ? 30 : 20) - (o.mag ?? 12) - (up ? 0 : 15) });
    }
  }

  /**
   * A galaxy's disc in a level's frame: its centre and two radii square to each other, the major axis along
   * the catalogue's position angle and the minor tilted out of the sky by the inclination its axis ratio
   * gives (a disc GALAXY_THICKNESS as thick as it is wide; its far side is the one the minor axis's PA + 90°
   * points to). Without a known shape, a face-on disc.
   */
  galaxyDisc(id, o) {
    const key = `${id} ${o.id}`, known = (this.discs ||= new Map()).get(key);
    if (known) return known;
    const f = DEEP[id], n = o.v, radius = o.distLy * Math.tan(o.sizeArcmin / 120 * D2R) / f.unit;
    const { major, across, q } = skyAxes(o), q0 = GALAXY_THICKNESS;
    const cosI = Math.sqrt(Math.max(0, (q * q - q0 * q0) / (1 - q0 * q0))), sinI = Math.sqrt(1 - cosI * cosI);
    const m = v => f.m ? rows(f.m, v) : v;
    const disc = { c: this.place(id, o), u: mul(m(major), radius), w: mul(m(add(mul(across, cosI), mul(n, sinI))), radius) };
    this.discs.set(key, disc);
    return disc;
  }

  /**
   * A galaxy at its true size and shape: its disc projected (as the ellipse round its centre that the two radii
   * span, thickened to the disc's own thickness seen edge on), bright in the middle and seen out to the edge.
   */
  drawGalaxyDisc(id, o, q) {
    const cam = this.cam, d = this.galaxyDisc(id, o);
    this.drawGlow(q, [add(d.c, d.u), sub(d.c, d.u), add(d.c, d.w), sub(d.c, d.w)].map(p => cam.project(p)), true);
  }

  /**
   * A galaxy's light (galaxyGlow) over the ellipse round screen point q whose axes end at the projected points
   * `ends` [+u, −u, +w, −w]; `thick`: no thinner than a disc GALAXY_THICKNESS thick seen edge on.
   */
  drawGlow(q, ends, thick) {
    const ctx = this.ctx;
    if (!ends.every(Boolean)) return;
    const a = (ends[0][0] - ends[1][0]) / 2, c = (ends[0][1] - ends[1][1]) / 2, b = (ends[2][0] - ends[3][0]) / 2, e = (ends[2][1] - ends[3][1]) / 2;
    // The ellipse [a b; c e] makes of the unit circle: its semi-axes and the angle of the longer.
    const p = a * a + b * b, s = c * c + e * e, t = a * c + b * e, h = Math.hypot((p - s) / 2, t);
    const long = Math.sqrt((p + s) / 2 + h), short = Math.sqrt(Math.max(0, (p + s) / 2 - h));
    const q0 = GALAXY_THICKNESS, minor = thick ? Math.sqrt(short * short + q0 * q0 * (long * long - short * short)) : short;
    if (long > 4 * Math.hypot(this.w, this.h)) return; // the camera is inside it
    ctx.save(); ctx.globalCompositeOperation = "lighter";
    ctx.translate(q[0], q[1]); ctx.rotate(Math.atan2(2 * t, p - s) / 2); ctx.scale(long, Math.max(minor, .5));
    ctx.fillStyle = this.glow ||= galaxyGlow(ctx);
    ctx.beginPath(); ctx.arc(0, 0, 1, 0, Math.PI * 2); ctx.fill();
    ctx.restore();
  }

  /**
   * The galaxies beyond the level, on the sky at infinity turned into its frame (null: equator of date), as
   * the real sky shows them from here: at their apparent size and shape, a dot when smaller than a few pixels,
   * dimmed below the horizon, labelled once they show as more than a dot, and pickable. `keep` picks which;
   * `hidden` says whether something in front (the Earth) hides a direction.
   */
  drawSkyGalaxies(frameM, keep = () => true, hidden = () => false) {
    const ctx = this.ctx, cam = this.cam, sel = this.sky.selected, b = this.beam(), t = b && this.target(b);
    const turn = v => frameM ? rows(frameM, v) : v;
    for (const o of this.withDistance()) {
      if (o.kind !== "Galaxy" || !keep(o)) continue;
      const n = turn(o.v), q = cam.projectDir(n);
      if (!q || hidden(n) || q[0] < -40 || q[1] < -40 || q[0] > this.w + 40 || q[1] > this.h + 40) continue;
      const isSel = sel && sel.id === o.id, mine = t && t.id === o.id, up = this.isUp(o.v);
      if (!up) { ctx.save(); ctx.globalAlpha *= .28; }
      let px = 0;
      if (o.sizeArcmin > 0) {
        const { major, across, q: ratio } = skyAxes(o), k = Math.tan(o.sizeArcmin / 120 * D2R);
        const u = turn(mul(major, k)), w = turn(mul(across, k * ratio));
        const ends = [add(n, u), sub(n, u), add(n, w), sub(n, w)].map(v => cam.projectDir(v));
        if (ends.every(Boolean)) px = Math.hypot(ends[0][0] - ends[1][0], ends[0][1] - ends[1][1]) / 2;
        if (px > 2.5) this.drawGlow(q, ends, false);
      }
      const r = 1.4, dot = clamp((6 - px) / 3, 0, 1);
      if (dot > 0) {
        ctx.save(); ctx.globalAlpha *= dot * .8;
        ctx.fillStyle = `rgb(${KIND_COLORS.Galaxy.join(",")})`; ctx.beginPath(); ctx.arc(q[0], q[1], r, 0, Math.PI * 2); ctx.fill();
        ctx.restore();
      }
      if (isSel && !mine) { ctx.strokeStyle = COLORS.sel; ctx.lineWidth = 1.2; ctx.beginPath(); ctx.arc(q[0], q[1], r + 4, 0, Math.PI * 2); ctx.stroke(); }
      if (!up) ctx.restore();
      this.hits.push({ x: q[0], y: q[1], r: Math.max(5, Math.min(px * .5, 12)), id: o.id, name: o.name });
      if (isSel || mine || px > 6) this.labels.push({ text: isSel || mine ? `${o.messier || o.name} · ${lyText(o.distLy)}` : o.messier || o.name, x: q[0], y: q[1],
        offset: Math.max(r, Math.min(px * .3, 10)) + 4, color: isSel ? COLORS.sel : mine ? COLORS.scope : up ? COLORS.dim : "rgba(140,150,170,.45)",
        size: isSel || mine ? 12 : 10.5, priority: isSel ? 90 : mine ? 80 : 15 - (o.mag ?? 12) - (up ? 0 : 15) });
    }
  }

  // --- the Milky Way ----------------------------------------------------------------------------------------

  /**
   * A model of the galaxy (thousand light-years, galactic frame, its centre at the origin): four trailing
   * log-spiral arms with a 12° pitch, the Sun between two of them, a smooth disc, the bar (27° from the
   * Sun's line to the centre) and the bulge. Seeded, so it is the same every time.
   */
  galaxyModel() {
    if (this.galaxyPts) return this.galaxyPts;
    const rnd = seeded(20261208), gauss = () => { let u = 0; for (let i = 0; i < 4; i++) u += rnd(); return (u - 2) * 1.73; };
    const pts = [], pitch = Math.tan(12 * D2R), r0 = 22.6; // an arm crosses the Sun's side at 22.6 kly, the next out at 31.6
    const put = (x, y, z, c, a) => pts.push({ p: [x, y, z], c: `rgba(${c.join(",")},${a})` });
    for (let i = 0; i < 16000; i++) {
      const k = i % 4, r = 4 + 46 * Math.pow(rnd(), .8);
      const psi = Math.PI + k * Math.PI / 2 + Math.log(r / r0) / pitch + gauss() * .1, rr = r + gauss() * 1.1;
      put(rr * Math.cos(psi), rr * Math.sin(psi), gauss() * .35, rnd() < .12 ? [255, 160, 195] : [165, 190, 255], .3);
    }
    for (let i = 0; i < 7000; i++) {
      const r = -11 * Math.log(1 - rnd() * .985), a = rnd() * Math.PI * 2;
      put(r * Math.cos(a), r * Math.sin(a), gauss() * .6, [225, 215, 200], .2);
    }
    const bar = [-Math.cos(27 * D2R), Math.sin(27 * D2R)]; // its near end towards positive longitude
    for (let i = 0; i < 3000; i++) {
      const t = (rnd() * 2 - 1) * 15, w = gauss() * 2;
      put(bar[0] * t - bar[1] * w, bar[1] * t + bar[0] * w, gauss() * .9, [255, 215, 160], .3);
    }
    for (let i = 0; i < 3000; i++) put(gauss() * 3, gauss() * 3, gauss() * 2.2, [255, 225, 170], .3);
    return this.galaxyPts = pts;
  }

  drawGalaxyLevel() {
    const ctx = this.ctx, cam = this.cam, info = { title: "Milky Way", lines: [] };
    ctx.save(); ctx.globalCompositeOperation = "lighter";
    for (const s of this.galaxyModel()) {
      const q = cam.project(s.p);
      if (!q || q[0] < 0 || q[1] < 0 || q[0] > this.w || q[1] > this.h) continue;
      const r = clamp(70 / q[2], 1.2, 2.6);
      ctx.fillStyle = s.c; ctx.fillRect(q[0] - r / 2, q[1] - r / 2, r, r);
    }
    ctx.restore();
    const mark = (p, text, color, priority) => {
      const q = cam.project(p);
      if (!q) return;
      ctx.fillStyle = color; ctx.beginPath(); ctx.arc(q[0], q[1], 3, 0, Math.PI * 2); ctx.fill();
      this.labels.push({ text, x: q[0], y: q[1], offset: 6, color, size: 12, priority });
    };
    mark([0, 0, 0], "Centre (Sagittarius A*)", "rgb(255,225,170)", 85);
    mark(SUN_GAL, "The Sun (and you)", "rgb(255,220,140)", 100);
    const b = this.beam(), t = b && this.target(b);
    this.drawPlaced("galaxy", t, o => !o.isStar && o.distLy >= 300 && o.distLy < 1e6); // the galaxies beyond are the next level
    this.deepBeam("galaxy", info, b, t);
    if (t && t.distLy > 300 && t.distLy < 3e5) {
      const p = this.place("galaxy", t), z = p[2] * 1e3;
      info.lines.push(`${t.messier || t.name} is ${lyText(Math.abs(z))} ${z >= 0 ? "north" : "south"} of the galaxy's plane, ${lyText(len(p) * 1e3)} from its centre`);
    }
    info.lines.push("The arms are a model, not a map; clusters, nebulae and the Magellanic Clouds are at their catalogue distances");
    info.title = `The Milky Way · seen from ${lyText(len(cam.pos) * 1e3)} from its centre`;
    return info;
  }

  // --- the galaxies round ours -----------------------------------------------------------------------------

  /** The Milky Way's model in the Galaxies level's frame (supergalactic, million light-years, the Sun at 0). */
  milkyWayInGalaxies() {
    if (this.mwSg) return this.mwSg;
    const to = p => mul(rows(GAL_TO_SG, sub(p, SUN_GAL)), 1e-3);
    const pts = this.galaxyModel().filter((_, i) => i % 2 === 0).map(s => ({ p: to(s.p), c: s.c }));
    return this.mwSg = { pts, centre: to([0, 0, 0]) };
  }

  /**
   * A sphere of radius R round the Sun (the origin) as it looks: the outline where the lines of sight graze it, as
   * screen points; null if the camera is inside it or the outline reaches behind the camera.
   */
  shellOutline(R, n = 120) {
    const cam = this.cam, d = len(cam.pos);
    if (d <= R * 1.001) return null;
    const u = mul(cam.pos, 1 / d), k = R / d, c = mul(u, R * k), r = R * Math.sqrt(1 - k * k);
    const e1 = unit(cross(u, Math.abs(u[2]) < .9 ? [0, 0, 1] : [1, 0, 0])), e2 = cross(u, e1), pts = [];
    for (let i = 0; i < n; i++) {
      const a = i / n * Math.PI * 2, q = cam.project(add(c, add(mul(e1, r * Math.cos(a)), mul(e2, r * Math.sin(a)))));
      if (!q) return null;
      pts.push(q);
    }
    return pts;
  }

  /**
   * The observable universe round us, for its scale: the shells whose light left 1 to 13.5 billion years ago, at
   * the distances where what sent it is now, and the edge, with the cosmic microwave background's glow just inside.
   * Drawn behind the galaxies, which all crowd into its middle.
   */
  drawUniverse(info) {
    const ctx = this.ctx, cam = this.cam, d = len(cam.pos);
    if (d < 800) return;
    const path = pts => { ctx.beginPath(); pts.forEach((q, i) => i ? ctx.lineTo(q[0], q[1]) : ctx.moveTo(q[0], q[1])); ctx.closePath(); };
    const top = pts => pts.reduce((a, q) => q[1] < a[1] ? q : a);
    const label = (text, q, color, size, priority, below = false) => {
      ctx.font = `${size}px ${FONT}`;
      this.labels.push({ text, x: q[0] - ctx.measureText(text).width / 2, y: q[1] + (below ? size + 4 : -5), offset: 0, color, size, priority });
    };
    const o = cam.project([0, 0, 0]);
    for (const [ago, mly, note] of LOOKBACK) {
      const pts = this.shellOutline(mly);
      if (!pts) continue;
      const rp = o ? pts.reduce((s, q) => s + Math.hypot(q[0] - o[0], q[1] - o[1]), 0) / pts.length : 100;
      const a = clamp((rp - 30) / 60, 0, 1);
      if (!a) continue;
      path(pts); ctx.setLineDash([5, 6]); ctx.strokeStyle = `rgba(150,170,220,${.4 * a})`; ctx.lineWidth = 1; ctx.stroke(); ctx.setLineDash([]);
      // At the ring's lower right, so the rings' labels fan out away from the read-out and from each other.
      const at = pts.reduce((m, q) => q[0] + q[1] > m[0] + m[1] ? q : m);
      if (a > .5) this.labels.push({ text: `Light left ${ago} billion years ago${note} · now ${lyText(mly * 1e6)} away`, x: at[0] + 4, y: at[1] + 4,
        offset: 0, color: "rgba(170,185,220,.85)", size: 12, priority: 40 });
    }
    const edge = this.shellOutline(EDGE_MLY);
    if (edge) {
      if (o) {
        const R = edge.reduce((s, q) => s + Math.hypot(q[0] - o[0], q[1] - o[1]), 0) / edge.length, cmb = CMB_MLY / EDGE_MLY;
        const g = ctx.createRadialGradient(o[0], o[1], 0, o[0], o[1], R);
        g.addColorStop(0, "rgba(30,40,80,0)"); g.addColorStop(.6, "rgba(40,50,95,.12)"); g.addColorStop(cmb - .08, "rgba(110,70,70,.2)");
        g.addColorStop(cmb, "rgba(255,140,80,.55)"); g.addColorStop(1, "rgba(255,120,70,.25)");
        path(edge); ctx.fillStyle = g; ctx.fill();
      }
      path(edge); ctx.strokeStyle = "rgba(255,170,110,.85)"; ctx.lineWidth = 1.2; ctx.stroke();
      label(`The edge of the observable universe · ${lyText(EDGE_MLY * 1e6)} away`, top(edge), "rgb(255,190,140)", 13, 90);
      label("The cosmic microwave background: light that left 13.8 billion years ago", edge.reduce((a, q) => q[1] > a[1] ? q : a),
        "rgb(255,170,120)", 12, 85, true);
    }
    if (d > 3000) {
      info.lines.push(`The observable universe: ${lyText(EDGE_MLY * 1e6)} in every direction, as far as light has had 13.8 billion years to come from`);
      info.lines.push("Out here distances are to where things are now: space has grown while their light was on its way (the rings say when it left)");
    }
  }

  /**
   * The galaxies of the 2MASS Redshift Survey (assets/data/galaxies.bin, from tools/build_galaxies.py), in the
   * Galaxies level's frame: their places (million ly) and how bright each is drawn, the brighter the more luminous.
   */
  async fetchGalaxies() {
    if (this.gxy || this.gxyPending) return;
    this.gxyPending = true;
    try {
      const r = await fetch("assets/data/galaxies.bin");
      if (!r.ok) throw new Error(`HTTP ${r.status}`);
      const b = new DataView(await r.arrayBuffer()), n = b.getUint32(4, true);
      const xyz = new Float32Array(n * 3), level = new Uint8Array(n);
      for (let i = 0, o = 8; i < n; i++, o += 7) {
        const ra = b.getUint16(o, true) / 65535 * 24, dec = b.getInt16(o + 2, true) / 32767 * 90;
        const d = b.getUint16(o + 4, true) / 10, k = b.getUint8(o + 6) / 20, p = rows(EQ_TO_SG, M.eqVector(ra, dec));
        xyz[i * 3] = p[0] * d; xyz[i * 3 + 1] = p[1] * d; xyz[i * 3 + 2] = p[2] * d;
        const absK = k - 5 * Math.log10(d * 1e6 / PC_LY) + 5; // about -20 (faint) to -26 (the giants in the clusters' cores)
        level[i] = clamp(Math.round((-absK - 21.5) * 1.2), 0, GALAXY_LEVELS - 1);
      }
      this.gxy = { n, xyz, level };
    } catch (e) { this.gxy = { n: 0 }; } // an older server: the labels alone
    finally { this.gxyPending = false; this.dirty = true; }
  }
  /**
   * The cosmic web: the survey's galaxies as faint points added together, so they build up where they crowd
   * (clusters, filaments, walls) and leave the voids dark. Out where the survey ends, a billion light-years or so,
   * the points stop; behind the Milky Way's dusty disc there is a gap (the zone of avoidance).
   */
  drawGalaxyCloud(info) {
    const g = this.gxy;
    if (!g) { this.fetchGalaxies(); return; }
    if (!g.n) return;
    const ctx = this.ctx, cam = this.cam, [px, py, pz] = cam.pos, R = cam.right, U = cam.up, F = cam.fwd;
    const f = cam.f, cx = cam.cx, cy = cam.cy, near = cam.near, w = this.w, h = this.h, xyz = g.xyz;
    // Fainter as they crowd into the middle from far out, so the whole survey doesn't burn into one white blot.
    const fade = clamp(2500 / len(cam.pos), .2, 1), paths = Array.from({ length: GALAXY_LEVELS }, () => new Path2D());
    for (let i = 0; i < g.n; i++) {
      const dx = xyz[i * 3] - px, dy = xyz[i * 3 + 1] - py, dz = xyz[i * 3 + 2] - pz;
      const z = dx * F[0] + dy * F[1] + dz * F[2];
      if (z <= near) continue;
      const x = cx + f * (dx * R[0] + dy * R[1] + dz * R[2]) / z, y = cy - f * (dx * U[0] + dy * U[1] + dz * U[2]) / z;
      if (x < 0 || y < 0 || x > w || y > h) continue;
      paths[g.level[i]].rect(x - .7, y - .7, 1.4, 1.4);
    }
    ctx.save(); ctx.globalCompositeOperation = "lighter";
    paths.forEach((path, k) => { ctx.fillStyle = `rgba(185,200,255,${((.16 + k * .11) * fade).toFixed(3)})`; ctx.fill(path); });
    ctx.restore();
    info.lines.push(`${fmt(g.n)} galaxies of the 2MASS Redshift Survey at their redshift distances: the cosmic web; the gaps behind the Milky Way's disc are hidden by its dust`);
  }

  /**
   * The names of the clusters, superclusters, walls and voids round us (STRUCTURES), at their centres: the survey's
   * galaxies show their shapes. Each comes in as it grows big enough on the screen to be worth naming, and goes
   * once the camera is inside it; the far quasar and galaxies, single objects, get a dot.
   */
  drawStructures(info) {
    const ctx = this.ctx, cam = this.cam, short = Math.min(this.w, this.h);
    let shown = 0;
    for (const [kind, name, ra, dec, dist, size = 0] of STRUCTURES) {
      const p = mul(rows(EQ_TO_SG, M.eqVector(ra, dec)), dist), q = cam.project(p);
      if (!q || q[0] < 0 || q[1] < 0 || q[0] > this.w || q[1] > this.h) continue;
      const c = STRUCTURE_COLORS[kind], rpx = size / 2 * cam.f / q[2];
      if (kind === "far") {
        ctx.fillStyle = `rgb(${c})`; ctx.beginPath(); ctx.arc(q[0], q[1], 2.2, 0, Math.PI * 2); ctx.fill();
        this.labels.push({ text: `${name} · ${lyText(dist * 1e6)}`, x: q[0], y: q[1], offset: 5, color: `rgba(${c},.9)`, size: 11, priority: 52 });
        shown++; continue;
      }
      // A cluster from a few pixels across; the big ones once they span a few dozen, until they fill the screen.
      const a = len(sub(cam.pos, p)) < size / 2 ? 0 : kind === "cluster" ? clamp((rpx - 1) / 4, 0, 1)
        : clamp((rpx - 25) / 30, 0, 1) * clamp((2 * short - rpx) / short, 0, 1);
      if (!a) continue;
      const text = kind === "cluster" ? `${name} · ${lyText(dist * 1e6)}` : kind === "void" ? `${name} · ${lyText(size * 1e6)} across, nearly empty`
        : kind === "wall" ? `${name} · ${lyText(size * 1e6)} long` : `${name} · ${lyText(size * 1e6)} across`;
      const size11 = kind === "cluster" ? 11 : 12;
      ctx.font = `${size11}px ${FONT}`;
      this.labels.push({ text, x: kind === "cluster" ? q[0] : q[0] - ctx.measureText(text).width / 2, y: kind === "cluster" ? q[1] : q[1] + 4,
        offset: kind === "cluster" ? 4 : 0, color: `rgba(${c},${.95 * a})`, size: size11, priority: kind === "cluster" ? 55 : 48 });
      shown++;
    }
    if (shown) info.lines.push("Clusters, superclusters, great walls and voids named at their centres, rounded from the literature");
  }

  drawGalaxiesLevel() {
    const ctx = this.ctx, cam = this.cam, sky = this.sky, info = { title: "Galaxies", lines: [] };
    this.drawUniverse(info);
    this.drawGalaxyCloud(info);
    this.drawStructures(info);
    // The Milky Way: its disc, 100,000 light-years across, in its own plane, round its centre 26,700
    // light-years from the Sun. Near, the Milky Way level's model of its arms; far, a plain disc.
    const mw = this.milkyWayInGalaxies(), centre = cam.project([0, 0, 0]);
    const ring = [];
    for (let i = 0; i < 48; i++) { const a = i / 48 * Math.PI * 2; ring.push(cam.project(add(mw.centre, rows(GAL_TO_SG, [Math.cos(a) * .05, Math.sin(a) * .05, 0])))); }
    const xs = ring.filter(Boolean).map(q => q[0]), ys = ring.filter(Boolean).map(q => q[1]);
    const wide = xs.length ? Math.max(Math.max(...xs) - Math.min(...xs), Math.max(...ys) - Math.min(...ys)) : 0;
    if (wide > 80 || !ring.every(Boolean)) {
      ctx.save(); ctx.globalCompositeOperation = "lighter";
      for (const s of mw.pts) {
        const q = cam.project(s.p);
        if (!q || q[0] < 0 || q[1] < 0 || q[0] > this.w || q[1] > this.h) continue;
        ctx.fillStyle = s.c; ctx.fillRect(q[0] - .8, q[1] - .8, 1.6, 1.6);
      }
      ctx.restore();
    } else {
      ctx.fillStyle = "rgba(200,190,255,.35)"; ctx.beginPath();
      ring.forEach((q, i) => i ? ctx.lineTo(q[0], q[1]) : ctx.moveTo(q[0], q[1])); ctx.closePath(); ctx.fill();
    }
    if (centre) {
      ctx.fillStyle = "rgb(255,236,190)"; ctx.beginPath(); ctx.arc(centre[0], centre[1], 2.5, 0, Math.PI * 2); ctx.fill();
      this.labels.push({ text: wide > 80 ? "The Sun (and you)" : "The Milky Way (you)", x: centre[0], y: centre[1], offset: 6, color: "rgb(255,220,140)", size: 12, priority: 100 });
    }
    const b = this.beam(), t = b && this.target(b);
    this.drawPlaced("galaxies", t, o => o.kind === "Galaxy");
    for (const [name, id] of GROUPS) {
      const o = sky.byId && sky.byId.get(id);
      const q = o && o.distLy > 0 && cam.project(this.place("galaxies", o));
      if (q) this.labels.push({ text: name, x: q[0], y: q[1] + 16, offset: 0, color: "rgba(170,185,220,.85)", size: 13, priority: 50 });
    }
    this.deepBeam("galaxies", info, b, t);
    info.lines.push(`${this.withDistance().filter(o => o.kind === "Galaxy").length} galaxies with a known distance (the Messier and Caldwell ones), at their true size and shape or at least a dot`);
    info.title = `${len(cam.pos) > 3000 ? "The observable universe" : "Galaxies round the Milky Way"} · seen from ${lyText(len(cam.pos) * 1e6)} away`;
    return info;
  }

  drawStarsLevel() {
    const ctx = this.ctx, cam = this.cam, sky = this.sky;
    const info = { title: "Stars", lines: [] };
    const space = this.starsInSpace();
    if (!space) { info.lines.push("The catalogue has no star distances: update the OpenGoTo server."); return info; }
    const b = this.beam(), target = b && this.target(b);
    const inField = new Set();
    if (b && b.field) for (const s of space.list) if (sepDeg(b.eq, s.o.v) <= b.field / 2) inField.add(s.o.id);

    // The figures first, so the stars sit on top of them: seen from outside they come apart into long
    // spokes, so all are faint but the one the beam or the selected star is in.
    const litIds = new Set();
    if (this.opts.constellations !== false) {
      const sel = sky.selected, mark = new Set([target && target.id, sel && sel.id].filter(Boolean));
      const lit = new Set(space.figures.filter(f => f.ids.some(id => mark.has(id))).map(f => f.group));
      for (const f of space.figures) if (lit.has(f.group)) f.ids.forEach(id => litIds.add(id));
      for (const { pts, group } of space.figures) {
        ctx.strokeStyle = lit.has(group) ? "rgba(130,175,240,.7)" : "rgba(110,150,210,.11)";
        ctx.lineWidth = lit.has(group) ? 1.3 : 1;
        ctx.beginPath();
        let open = false;
        for (const p of pts) {
          const q = p && cam.project(p);
          if (!q) { open = false; continue; }
          if (open) ctx.lineTo(q[0], q[1]); else { ctx.moveTo(q[0], q[1]); open = true; }
        }
        ctx.stroke();
      }
    }

    // The stars, as bright as they would look from where the camera is: faint far ones first.
    const drawn = [];
    for (const s of space.list) {
      const q = cam.project(s.p);
      if (!q || q[0] < -5 || q[1] < -5 || q[0] > this.w + 5 || q[1] > this.h + 5) continue;
      const ly = Math.max(len(sub(s.p, cam.pos)), .05), mag = s.abs + 5 * Math.log10(ly / PC_LY / 10);
      drawn.push({ s, q, mag });
    }
    drawn.sort((a, b) => b.mag - a.mag);
    const sel = sky.selected;
    for (const d of drawn) {
      const up = this.isUp(d.s.o.v), r = clamp(2.1 - .3 * d.mag, .6, 4.5), a = clamp(1.15 - d.mag * .11, .3, 1) * (up ? 1 : .28);
      ctx.fillStyle = `rgba(${d.s.rgb.join(",")},${a})`;
      ctx.beginPath(); ctx.arc(d.q[0], d.q[1], r, 0, Math.PI * 2); ctx.fill();
      const o = d.s.o, mine = target && target.id === o.id, isSel = sel && sel.id === o.id, field = inField.has(o.id);
      if (field || mine) { ctx.strokeStyle = COLORS.scope; ctx.lineWidth = 1.2; ctx.beginPath(); ctx.arc(d.q[0], d.q[1], r + 3.5, 0, Math.PI * 2); ctx.stroke(); }
      if (isSel && !mine) { ctx.strokeStyle = COLORS.sel; ctx.lineWidth = 1.2; ctx.beginPath(); ctx.arc(d.q[0], d.q[1], r + 3.5, 0, Math.PI * 2); ctx.stroke(); }
      this.hits.push({ x: d.q[0], y: d.q[1], r: Math.max(4, r), id: o.id, name: o.name });
      const figure = litIds.has(o.id), named = o.starName || mine || isSel || field || figure;
      if (named && (d.mag < 2.6 || mine || isSel || field || figure)) {
        const text = mine || isSel || field || figure ? `${o.name} · ${lyText(o.distLy)}${isSel && !up ? " (below the horizon)" : ""}` : o.name;
        this.labels.push({ text, x: d.q[0], y: d.q[1], offset: r + 4, color: mine || field ? COLORS.scope : isSel ? COLORS.sel : up ? COLORS.label : COLORS.dim,
          size: mine || isSel ? 12 : 11, priority: mine ? 95 : isSel ? 90 : field ? 80 : figure ? 60 - d.mag : 40 - d.mag });
      }
    }

    // The Sun, which the Earth is too close to to tell apart at this scale.
    const sunP = cam.project([0, 0, 0]);
    if (sunP) {
      const ly = Math.max(len(cam.pos), .05), mag = SUN_ABS_MAG + 5 * Math.log10(ly / PC_LY / 10), r = clamp(2.1 - .3 * mag, 1.6, 4.5);
      ctx.fillStyle = "rgb(255,236,170)"; ctx.beginPath(); ctx.arc(sunP[0], sunP[1], r, 0, Math.PI * 2); ctx.fill();
      this.hits.push({ x: sunP[0], y: sunP[1], r: 8, id: "Sun", name: "Sun" });
      this.labels.push({ text: "The Sun (and you)", x: sunP[0], y: sunP[1], offset: r + 4, color: "rgb(255,220,140)", size: 12, priority: 100 });
    }

    // The beam, and the selected object's line if the beam isn't on it.
    this.deepBeam("stars", info, b, target);
    if (b && inField.size > (target && inField.has(target.id) ? 1 : 0)) {
      const list = space.list.filter(s => inField.has(s.o.id)).sort((a, c) => a.o.distLy - c.o.distLy).slice(0, 5);
      info.lines.push("In the field: " + list.map(s => `${s.o.name} ${lyText(s.o.distLy)}`).join(" · "));
    }
    info.lines.push(`${fmt(space.list.length)} naked-eye stars at their Hipparcos distances; brightness as seen from here`);
    info.title = `Stars round the Sun · seen from ${lyText(len(cam.pos))} away`;
    return info;
  }
  inSolarSystem(on) { return !!on.body || (this.sky.body && !!this.sky.body(on.id)); }

  /** "Telescope on Vega, beyond the solar system" for what the beam is on, outside this level. */
  onText(b) {
    const name = b.on ? b.on.name : null, o = b.on && this.sky.byId && this.sky.byId.get(b.on.id);
    if (o && o.distLy > 0) return `Telescope on ${name}, ${lyText(o.distLy)} away: far beyond this view, along the beam`;
    return name ? `Telescope on ${name}: far beyond this view, along the beam` : "Telescope pointing out among the stars";
  }

  // --- the horizon ---------------------------------------------------------------------------------------

  /** The skyline's altitude at an azimuth (View ▸ Skyline, if one is set), else the horizon's 0°. */
  skylineAt(az) {
    const hz = this.opts.skyline !== false && this.sky.horizon;
    if (!hz) return 0;
    az = ((az % 360) + 360) % 360;
    const i = Math.floor(az) % 360, j = (i + 1) % 360, t = az - Math.floor(az), a = hz[i], b = hz[j];
    return Math.max(0, a != null && b != null ? a + (b - a) * t : a ?? b ?? 0);
  }
  /** The farthest object with a distance that the eye can see on a dark night, and how far it is (light-years). */
  eyeReach() {
    const list = this.withDistance();
    if (this.reachFrom !== list) {
      this.reachFrom = list;
      let o = null;
      for (const x of list) if (x.mag != null && x.mag <= EYE_LIMIT_MAG && (!o || x.distLy > o.distLy)) o = x;
      this.reach = { o, ly: o ? o.distLy : 2.7e6 };
    }
    return this.reach;
  }
  /** Whether a direction among the stars is above the site's horizon (and skyline) at the time shown: what the telescope can reach. */
  isUp(v) {
    if (!this.hzM || this.opts.horizonDome === false) return true;
    const h = unit(M.apply(this.hzM, v)), alt = Math.asin(clamp(h[2], -1, 1)) / D2R;
    return alt > this.skylineAt(Math.atan2(h[0], h[1]) / D2R);
  }
  /** A point on the horizon dome (frame, apex, radius R) at an altitude and azimuth. */
  domePoint(frameM, apex, R) {
    return (alt, az) => { const e = M.applyT(this.hzM, M.hzVector(alt, az)); return add(apex, mul(frameM ? rows(frameM, e) : e, R)); };
  }
  /**
   * From inside the horizon dome, the sky it covers, the part that is up, shaded faintly: one path of small
   * patches (5° by 5°) of the dome in front of the camera, filled at once so they don't show seams.
   */
  drawDomeSky({ m, apex, R }) {
    if (!this.hzM || this.opts.horizonDome === false || len(sub(this.cam.pos, apex)) > R) return;
    const ctx = this.ctx, cam = this.cam, at = this.domePoint(m, apex, R), lim = (this.w + this.h) * 4;
    const grid = [];
    for (let az = 0; az <= 360; az += 5) {
      const lo = this.skylineAt(az);
      grid.push(Array.from({ length: 19 }, (_, i) => cam.project(at(lo + (90 - lo) * i / 18, az))));
    }
    ctx.beginPath();
    const ok = q => q && Math.abs(q[0]) < lim && Math.abs(q[1]) < lim;
    for (let j = 0; j + 1 < grid.length; j++) for (let i = 0; i < 18; i++) {
      const quad = [grid[j][i], grid[j + 1][i], grid[j + 1][i + 1], grid[j][i + 1]];
      if (!quad.every(ok)) continue;
      quad.forEach((q, k) => k ? ctx.lineTo(q[0], q[1]) : ctx.moveTo(q[0], q[1])); ctx.closePath();
    }
    ctx.fillStyle = `rgba(${COLORS.horizon},.07)`; ctx.fill("nonzero");
  }
  /**
   * The sky above the site's horizon at the time shown, as a dome over `apex` (the Earth, or the Sun when
   * the Earth is too close to it to tell apart): its rim follows the horizon or the skyline, with the
   * compass points on it and the zenith above. Everything inside it is up; its radius R (in the level's units)
   * is `reach`, as far as the eye can see, so near the Earth it spans the sky round the camera, and only among
   * the galaxies does the camera get out of it and see it whole, shaded.
   */
  drawHorizon({ m: frameM, apex, R, hidden = () => false }, info, reach) {
    if (!this.hzM || this.opts.horizonDome === false) return;
    const ctx = this.ctx, cam = this.cam, c = COLORS.horizon, shown = p => !hidden(p);
    const d = len(sub(cam.pos, apex)), outside = d > R, at = this.domePoint(frameM, apex, R);
    // Nested inside it, smaller domes at landmark distances from you, each seen once the camera is out past it and
    // it is big enough on the screen: a scale to read distances by, labelled up the line to the zenith.
    let nested = 0;
    for (const [ly, text] of DISTANCE_DOMES) {
      const r = ly * R / reach.ly, a = clamp((r * cam.f / d - 8) / 25, 0, 1);
      if (r >= R * .8 || d < r * 1.05 || !a) continue;
      this.drawShell(frameM, apex, r, hidden, text, a); nested++;
    }
    const rim = [];
    for (let az = 0; az <= 360; az += 4) rim.push(at(this.skylineAt(az), az));
    ctx.save();
    // Stacked rings, the rim and then every 15° up, shaded so that the dome brightens towards the zenith.
    const ring = k => Array.from({ length: 91 }, (_, i) => { const az = i * 4, lo = this.skylineAt(az); return at(lo + (90 - lo) * k, az); });
    for (let k = 0; k < 1 && outside; k += 1 / 6) { // from inside, it is all round: no shading
      const pts = ring(k), qs = pts.map(p => cam.project(p));
      if (qs.some(q => !q) || pts.some(hidden)) continue;
      ctx.fillStyle = `rgba(${c},.045)`; ctx.beginPath();
      qs.forEach((q, i) => i ? ctx.lineTo(q[0], q[1]) : ctx.moveTo(q[0], q[1])); ctx.closePath(); ctx.fill();
    }
    ctx.lineWidth = 1;
    ctx.strokeStyle = `rgba(${c},${outside ? .24 : .14})`;
    for (const k of [1 / 3, 2 / 3]) this.polyline(ring(k), shown);
    for (let az = 0; az < 360; az += 30) this.polyline(Array.from({ length: 31 }, (_, i) => at(this.skylineAt(az) + (90 - this.skylineAt(az)) * i / 30, az)), shown);
    ctx.strokeStyle = `rgba(${c},.6)`; ctx.lineWidth = 1.4;
    this.polyline(rim, shown);
    ctx.setLineDash([3, 4]); ctx.strokeStyle = `rgba(${c},.5)`;
    this.polyline(Array.from({ length: 21 }, (_, i) => at(90, 0).map((x, j) => apex[j] + (x - apex[j]) * i / 20)), shown);
    ctx.restore();
    for (const [name, az] of [["N", 0], ["E", 90], ["S", 180], ["W", 270]]) {
      const p = at(this.skylineAt(az), az), q = !hidden(p) && cam.project(p);
      if (q) this.labels.push({ text: name, x: q[0], y: q[1], offset: 3, color: `rgb(${c})`, size: 11, priority: 75 });
    }
    const z = !hidden(at(90, 0)) && cam.project(at(90, 0));
    if (z) this.labels.push({ text: "Your zenith", x: z[0], y: z[1], offset: 4, color: `rgb(${c})`, size: 11, priority: 74 });
    const far = reach.o ? `${reach.o.messier || reach.o.name}, ${lyText(reach.ly)} away` : lyText(reach.ly);
    info.lines.push(`Green dome: your sky ${this.sky.horizon && this.opts.skyline !== false ? "above your skyline" : "above the horizon"} at the time shown; what is below it is dimmed`);
    info.lines.push(outside ? `The dome reaches as far as the eye can see on a dark night (${far}); past it, only a telescope shows them`
      : `It reaches as far as the eye can see on a dark night, out to ${far}: zoom out to the galaxies to see its edge`);
    if (nested) info.lines.push("The smaller domes inside it mark distances from you");
  }
  /** One of the nested distance domes: faintly shaded, its rim and a few meridians, and its distance at its zenith. */
  drawShell(frameM, apex, R, hidden, text, a) {
    const ctx = this.ctx, cam = this.cam, c = COLORS.horizon, at = this.domePoint(frameM, apex, R), shown = p => !hidden(p);
    const ring = k => Array.from({ length: 91 }, (_, i) => { const az = i * 4, lo = this.skylineAt(az); return at(lo + (90 - lo) * k, az); });
    ctx.save();
    for (const k of [0, 1 / 3, 2 / 3]) {
      const pts = ring(k), qs = pts.map(p => cam.project(p));
      if (qs.some(q => !q) || pts.some(hidden)) continue;
      ctx.fillStyle = `rgba(${c},${.035 * a})`; ctx.beginPath();
      qs.forEach((q, i) => i ? ctx.lineTo(q[0], q[1]) : ctx.moveTo(q[0], q[1])); ctx.closePath(); ctx.fill();
    }
    ctx.lineWidth = 1; ctx.strokeStyle = `rgba(${c},${.16 * a})`;
    for (let az = 0; az < 360; az += 45) this.polyline(Array.from({ length: 31 }, (_, i) => at(this.skylineAt(az) + (90 - this.skylineAt(az)) * i / 30, az)), shown);
    ctx.lineWidth = 1.2; ctx.strokeStyle = `rgba(${c},${.5 * a})`;
    this.polyline(ring(0), shown);
    ctx.restore();
    const z = at(90, 0), q = !hidden(z) && cam.project(z);
    if (q) this.labels.push({ text, x: q[0], y: q[1], offset: 5, color: `rgba(${c},${.95 * a})`, size: 11, priority: 60 });
  }

  // --- drawing helpers ----------------------------------------------------------------------------------

  /** A body's radius as drawn: at least `minPx` on screen, unless View ▸ True scale is on. */
  shown(p, r, minPx) {
    if (this.opts.trueScale) return r;
    const q = this.cam.project(p);
    return q ? Math.max(r, minPx * q[2] / this.cam.f) : r;
  }
  /** The named places on a globe just drawn (globe.js): cities on the Earth, landmarks on the Moon and planets. */
  marks(cam, c, r, name, opts) { if (window.Globes) Globes.markPlaces(this.ctx, cam, c, r, name, opts, this.labels); }
  hit(s, o, priority, text, color = COLORS.label) {
    this.hits.push({ x: s.x, y: s.y, r: Math.max(8, s.r), id: o.id, name: o.name });
    this.labels.push({ text, x: s.x, y: s.y, offset: s.r + 4, color, size: 12, priority });
  }

  /** A line through 3D points, broken where `visible` says no or the point is behind the camera. */
  polyline(pts, visible) {
    const ctx = this.ctx, cam = this.cam, lim = (this.w + this.h) * 4;
    ctx.beginPath();
    let open = false;
    for (const p of pts) {
      const q = visible(p) ? cam.project(p) : null;
      if (!q || Math.abs(q[0]) > lim || Math.abs(q[1]) > lim) { open = false; continue; }
      if (open) ctx.lineTo(q[0], q[1]); else { ctx.moveTo(q[0], q[1]); open = true; }
    }
    ctx.stroke();
  }
  /** A straight ray from `from` along `dir` for `length`, in points so that it is cut where it is hidden. */
  drawRay(from, dir, length, hidden, color, width, dash) {
    const ctx = this.ctx, pts = [];
    // Closer points near the start, where it may leave the globe's shadow.
    for (let i = 0; i <= 120; i++) pts.push(add(from, mul(dir, length * Math.pow(i / 120, 3))));
    ctx.save();
    ctx.strokeStyle = color; ctx.lineWidth = width;
    if (dash) ctx.setLineDash(dash);
    this.polyline(pts, p => !hidden(p));
    ctx.restore();
  }
  /**
   * The telescope's beam with its field: a faint cone, opened up to a few pixels if it would be too thin
   * to see (unless True scale is on), and the bright beam along its middle.
   */
  drawBeam(from, b, length, hidden) {
    const ctx = this.ctx, cam = this.cam, color = b.slewing ? COLORS.scopeSlewing : COLORS.scope;
    const end = add(from, mul(b.eq, length)), pe = cam.project(end);
    if (b.field) {
      let half = b.field / 2 * D2R;
      if (pe && !this.opts.trueScale) half = Math.max(half, 5 * pe[2] / cam.f / length);
      const side = unit(cross(b.eq, sub(cam.pos, end)));
      const a = cam.project(from), e1 = cam.project(add(end, mul(side, length * Math.tan(half)))), e2 = cam.project(add(end, mul(side, -length * Math.tan(half))));
      if (a && e1 && e2 && !hidden(end)) {
        ctx.fillStyle = "rgba(255,159,67,.14)";
        ctx.beginPath(); ctx.moveTo(a[0], a[1]); ctx.lineTo(e1[0], e1[1]); ctx.lineTo(e2[0], e2[1]); ctx.closePath(); ctx.fill();
      }
    }
    ctx.save();
    ctx.shadowColor = color; ctx.shadowBlur = 8;
    this.drawRay(from, b.eq, length, hidden, color, 2.2);
    ctx.restore();
  }
  /** The field's outline across the beam at the target, at its true size. */
  drawFootprint(centre, dir, radius, hidden) {
    const [u, v] = basis(dir), pts = [];
    for (let i = 0; i <= 72; i++) { const a = i / 72 * Math.PI * 2; pts.push(add(centre, add(mul(u, radius * Math.cos(a)), mul(v, radius * Math.sin(a))))); }
    const ctx = this.ctx;
    ctx.save(); ctx.strokeStyle = COLORS.scope; ctx.lineWidth = 1.5; ctx.setLineDash([5, 4]);
    this.polyline(pts, p => !hidden(p));
    ctx.restore();
  }

  /** Labels, most important first, leaving out any that would overlap one already placed. */
  drawLabels() {
    const ctx = this.ctx, placed = [];
    this.labels.sort((a, b) => b.priority - a.priority);
    for (const l of this.labels) {
      ctx.font = `${l.size}px ${FONT}`;
      const tw = ctx.measureText(l.text).width, x = l.x + l.offset, y = l.y - l.offset * .4;
      const box = [x - 2, y - l.size, x + tw + 2, y + 3];
      if (x > this.w || y < 0 || x + tw < 0 || y > this.h + l.size) continue;
      if (placed.some(p => box[0] < p[2] && box[2] > p[0] && box[1] < p[3] && box[3] > p[1])) continue;
      placed.push(box);
      ctx.fillStyle = "rgba(0,0,0,.6)"; ctx.fillText(l.text, x + 1, y + 1);
      ctx.fillStyle = l.color; ctx.fillText(l.text, x, y);
    }
  }
  /** What this level shows, top left, as the Sky view's read-out. */
  drawHud(info) {
    const ctx = this.ctx, lines = [info.title, ...info.lines, "Drag to turn · Shift- or wheel-drag to roll · N for north up · wheel to zoom · Esc for the sky"];
    ctx.font = `12px ${FONT}`;
    const w = Math.max(...lines.map(l => ctx.measureText(l).width)) + 16, h = lines.length * 16 + 8;
    ctx.fillStyle = COLORS.hudBg; ctx.fillRect(8, 8, w, h);
    lines.forEach((l, i) => {
      ctx.font = `${i === 0 ? "600 " : ""}12px ${FONT}`;
      ctx.fillStyle = i === lines.length - 1 ? COLORS.dim : COLORS.hud;
      ctx.fillText(l, 16, 24 + i * 16);
    });
  }

  // --- the mouse ----------------------------------------------------------------------------------------

  wire() {
    const el = this.canvas, pos = e => { const r = el.getBoundingClientRect(); return [e.clientX - r.left, e.clientY - r.top]; };
    let drag = null;
    // The left button turns the view; the middle one (the wheel pressed), like Shift with the left, rolls it.
    el.addEventListener("pointerdown", e => {
      if (e.button !== 0 && e.button !== 1) return;
      if (e.button === 1) e.preventDefault(); // not the browser's own scrolling with the wheel held down
      drag = { at: pos(e), moved: false, roll: e.button === 1 }; el.setPointerCapture(e.pointerId); this.northTurn = null;
    });
    el.addEventListener("mousedown", e => { if (e.button === 1) e.preventDefault(); });
    el.addEventListener("auxclick", e => { if (e.button === 1) e.preventDefault(); });
    el.addEventListener("pointermove", e => {
      if (!drag) return;
      const p = pos(e), dx = p[0] - drag.at[0], dy = p[1] - drag.at[1];
      if (!drag.moved && Math.hypot(dx, dy) < 3) return;
      drag.moved = true; drag.at = p;
      // With Shift or the middle button, the drag rolls the view round its middle instead: the angle the pointer
      // sweeps round the centre.
      if (e.shiftKey || drag.roll) {
        const c = [this.w / 2, this.h / 2], a0 = Math.atan2(p[1] - dy - c[1], p[0] - dx - c[0]), a1 = Math.atan2(p[1] - c[1], p[0] - c[0]);
        let da = (a1 - a0) * R2D;
        da = ((da + 540) % 360) - 180;
        this.cam.roll(-da);
      } else this.cam.turn(dx * .3, dy * .3);
      this.dirty = true;
    });
    el.addEventListener("pointerup", e => {
      if (drag && !drag.moved && !drag.roll) {
        const hit = this.nearest(pos(e));
        if (hit && this.onSelect) this.onSelect(hit.id);
      }
      drag = null;
    });
    el.addEventListener("dblclick", e => {
      const hit = this.nearest(pos(e));
      if (hit) this.centreOn(hit.id);
    });
    el.addEventListener("wheel", e => {
      e.preventDefault();
      const L = LEVELS[this.level], out = e.deltaY > 0;
      const k = L.id === "galaxies" && this.cam.dist > 1000 ? 1.3 : 1.15; // bigger steps out to the edge of the universe
      const d = this.cam.dist * (out ? k : 1 / k);
      if (out && d > L.max) { if (this.level + 1 < LEVELS.length) this.enter(this.level + 1, true); return; }
      if (out) this.push = 0;
      if (!out && this.pinnedR && d < this.pinnedR * 1.12) { this.cam.dist = this.pinnedR * 1.12; this.dirty = true; return; }
      if (!out && d < L.min && !this.pinnedR) {
        if (this.level <= 0) {
          // As near as it goes: first all the way in, then keep scrolling in, a few notches' worth, to go back to
          // the field (as the sky asks before it gives way to the Earth), so one turn too many doesn't leave.
          if (this.cam.dist > L.min * 1.001) { this.cam.dist = L.min; this.push = 0; this.dirty = true; return; }
          const step = Math.min(Math.abs(e.deltaY) * (e.deltaMode === 1 ? 33 : e.deltaMode === 2 ? 800 : 1), 150);
          const push = performance.now() - (this.pushAt || 0) < 700 ? (this.push || 0) + step : step;
          this.pushAt = performance.now();
          this.push = push >= PUSH_IN ? 0 : push;
          if (this.onZoomInPastNearest) this.onZoomInPastNearest(Math.min(push / PUSH_IN, 1));
          else if (push >= PUSH_IN) this.exit();
          return;
        }
        // Between the deep levels, keep the scale: the same distance in the next level's units.
        const now = DEEP[L.id], next = DEEP[LEVELS[this.level - 1].id];
        this.enter(this.level - 1, false, now && next ? d * now.unit / next.unit : 0);
        return;
      }
      this.cam.dist = d;
      // Zooming in heads for where you are (the Earth, or the Sun beyond the solar system), so that it ends at
      // the level below; unless something was double-clicked to circle round instead.
      const home = !out && !this.pinned && this.home();
      if (home) this.cam.target = add(this.cam.target, mul(sub(home, this.cam.target), .22));
      this.dirty = true;
    }, { passive: false });
    el.addEventListener("contextmenu", e => e.preventDefault());
  }
  /** Where you are in the level: the Earth among the planets, the Sun further out (null in the Earth level, which circles the Earth). */
  home() {
    const id = LEVELS[this.level].id;
    return id === "system" ? this.system && this.system.earth : DEEP[id] ? DEEP[id].origin : null;
  }
  nearest(p) {
    let best = null, bd = 1e9;
    for (const h of this.hits) { const d = Math.hypot(h.x - p[0], h.y - p[1]); if (d <= h.r + 6 && d < bd) { best = h; bd = d; } }
    return best;
  }
  /** Turns the camera round a body instead of the level's centre (double-click); the Sun or Earth's centre to go back. */
  centreOn(id) {
    const sys = this.systemAt(this.sky.chartMs), level = LEVELS[this.level].id;
    let p = null;
    if (level === "system" && sys) p = this.systemPos(id, this.sky.chartMs);
    else if (level === "earth" && id === "Moon" && sys) p = mul(rows(ECL_TO_EQ, this.moonAt(this.sky.chartMs)), EARTH_RADII_PER_AU);
    else if (DEEP[level]) {
      const o = id === "Sun" ? null : this.sky.byId && this.sky.byId.get(id);
      p = id === "Sun" ? DEEP[level].origin : o && o.distLy > 0 ? this.place(level, o) : null;
    }
    if (!p) return;
    const keep = this.cam.pos;
    this.cam.target = p; this.pinned = !(id === "Sun" && DEEP[level]) && !(id === "Earth" && level === "system");
    // Round the Moon (round the Earth), or a planet, the Moon or the Sun (among the planets), the camera may come down
    // to just above it, to look at it close (globe.js adds detail there). Not the Earth: closer in is its own level.
    const b = level === "system" && sys && sys.bodies.find(x => x.body === id);
    this.pinnedR = level === "earth" && id === "Moon" ? MOON_KM / EARTH_KM
      : level === "system" && id === "Moon" ? MOON_KM / AU_KM
      : b && b.radiusKm > 0 ? b.radiusKm / AU_KM : 0;
    this.pinnedId = this.pinnedR ? id : null; this.pinnedMs = null;
    this.cam.dist = Math.max(LEVELS[this.level].min * 2, Math.min(this.cam.dist, len(sub(keep, p))));
    this.dirty = true;
  }
}

// --- spheres ----------------------------------------------------------------------------------------------

/** Whether the sphere (centre c, radius r) hides point p from the camera. */
function hides(cam, c, r, p) {
  const d = sub(p, cam.pos), L = len(d), u = mul(d, 1 / L), oc = sub(cam.pos, c);
  const b = dot(oc, u), disc = b * b - (dot(oc, oc) - r * r);
  if (disc <= 0) return false;
  const t = -b - Math.sqrt(disc);
  return t > 0 && t < L - r * 1e-4;
}

/**
 * A sphere as the camera sees it: `day` fills its outline; with a Sun direction, `night` fills the dark
 * side, bounded by the part of the terminator in view and the dark part of the outline. Worked out on the
 * sphere and projected, so it stays right close up. Returns its screen centre and radius, or null.
 */
/**
 * A glow of air round a globe's edge: rings between the outlines of shells round it, from .9 to 1.06 of its radius,
 * brightest just inside the edge. Each outline is where the lines of sight graze its shell, so the glow follows the
 * edge as drawn: close in, that is further out than the centre's distance alone would put it, and off the middle of
 * the view it is an oval. A shell the camera is inside, or one reaching behind it, is left out.
 */
function drawAir(ctx, cam, c, r) {
  const toCam = sub(cam.pos, c), D = len(toCam), e = mul(toCam, 1 / D), [u, v] = basis(e), N = 120;
  const outline = k => {
    const R = r * k;
    if (R >= D * .999) return null;
    const sc = add(c, mul(e, R * R / D)), rs = R * Math.sqrt(1 - R * R / (D * D)), pts = [];
    for (let i = 0; i < N; i++) {
      const a = i / N * Math.PI * 2, q = cam.project(add(sc, add(mul(u, rs * Math.cos(a)), mul(v, rs * Math.sin(a)))));
      if (!q) return null;
      pts.push(q);
    }
    return pts;
  };
  // How bright the air is at k radii: nothing at .9, most at .997, nothing again at 1.06.
  const glow = k => k < .997 ? (k - .9) / .097 : (1.06 - k) / .063;
  const steps = 32, ks = Array.from({ length: steps + 1 }, (_, i) => .9 + .16 * i / steps), rings = ks.map(outline);
  ctx.save();
  for (let i = 0; i < steps; i++) {
    const inner = rings[i], outer = rings[i + 1];
    if (!inner || !outer) continue;
    ctx.beginPath();
    outer.forEach((q, j) => j ? ctx.lineTo(q[0], q[1]) : ctx.moveTo(q[0], q[1])); ctx.closePath();
    inner.forEach((q, j) => j ? ctx.lineTo(q[0], q[1]) : ctx.moveTo(q[0], q[1])); ctx.closePath();
    ctx.fillStyle = `rgba(120,180,255,${(.35 * Math.max(0, glow((ks[i] + ks[i + 1]) / 2))).toFixed(3)})`;
    ctx.fill("evenodd");
  }
  ctx.restore();
}

function drawSphere(ctx, cam, c, r, sun, day, night) {
  const q = cam.project(c);
  if (!q) return null;
  const toCam = sub(cam.pos, c), D = len(toCam);
  if (D <= r * 1.001) return null;
  const e = mul(toCam, 1 / D), [u, v] = basis(e), N = 96;
  // The outline: the circle where the lines of sight touch the sphere.
  const sc = add(c, mul(e, r * r / D)), rs = r * Math.sqrt(1 - r * r / (D * D));
  const limb = [];
  for (let i = 0; i < N; i++) { const a = i / N * Math.PI * 2; limb.push(add(sc, add(mul(u, rs * Math.cos(a)), mul(v, rs * Math.sin(a))))); }
  const limbPx = limb.map(p => cam.project(p));
  if (limbPx.some(p => !p)) return null;
  const screenR = Math.max(.5, Math.hypot(limbPx[0][0] - q[0], limbPx[0][1] - q[1]));
  const fillPoly = (pts, style) => { ctx.fillStyle = style; ctx.beginPath(); pts.forEach((p, i) => i ? ctx.lineTo(p[0], p[1]) : ctx.moveTo(p[0], p[1])); ctx.closePath(); ctx.fill(); };
  if (screenR < 1.2) {
    if (day) { ctx.fillStyle = day; ctx.fillRect(q[0] - .8, q[1] - .8, 1.6, 1.6); }
    return { x: q[0], y: q[1], r: screenR };
  }
  if (day) {
    fillPoly(limbPx, day);
    // A faint rim, so a body seen from its dark side still shows.
    ctx.strokeStyle = "rgba(255,255,255,.18)"; ctx.lineWidth = 1; ctx.stroke();
  }
  if (sun && night) {
    const [a, b] = basis(sun), term = [], seen = [];
    for (let i = 0; i < N; i++) {
      const t = i / N * Math.PI * 2, p = add(c, add(mul(a, r * Math.cos(t)), mul(b, r * Math.sin(t))));
      term.push(p); seen.push(dot(sub(p, c), sub(cam.pos, p)) > 0);
    }
    const dark = limb.map(p => dot(sub(p, c), sun) < 0);
    if (!seen.some(x => x)) { if (dot(e, sun) < 0) fillPoly(limbPx, night); }
    else if (dark.some(x => x)) {
      const arc = run(term, seen), side = run(limbPx, dark).slice();
      const arcPx = arc.map(p => cam.project(p)).filter(p => p);
      if (arcPx.length && side.length) {
        const last = arcPx[arcPx.length - 1], d0 = Math.hypot(side[0][0] - last[0], side[0][1] - last[1]);
        const d1 = Math.hypot(side[side.length - 1][0] - last[0], side[side.length - 1][1] - last[1]);
        if (d1 < d0) side.reverse();
        fillPoly([...arcPx, ...side], night);
      }
    }
  }
  return { x: q[0], y: q[1], r: screenR };
}
/** The points of a closed loop where `flags` is set, in order, as one run (the flags form one arc). */
function run(pts, flags) {
  const n = pts.length;
  if (flags.every(f => f)) return pts.slice();
  let start = flags.findIndex((f, i) => f && !flags[(i - 1 + n) % n]);
  if (start < 0) return [];
  const out = [];
  for (let k = 0; k < n && flags[(start + k) % n]; k++) out.push(pts[(start + k) % n]);
  return out;
}
/** A body as a globe in its map (globe.js), or null (the caller then draws a plain disc). */
function globe(ctx, cam, c, r, name, opts) { return window.Globes ? Globes.draw(ctx, cam, c, r, name, opts) : null; }
const eqToEcl = v => rows(EQ_TO_ECL, v);
/** The Sun: its globe (or a bright disc) with a glow. */
function drawSun(ctx, cam, c, r) {
  const q = cam.project(c);
  if (!q) return null;
  const R = Math.max(1.5, r * cam.f / q[2]);
  const g = ctx.createRadialGradient(q[0], q[1], R * .5, q[0], q[1], R * 3.2);
  g.addColorStop(0, "rgba(255,230,140,.55)"); g.addColorStop(1, "rgba(255,200,80,0)");
  ctx.fillStyle = g; ctx.beginPath(); ctx.arc(q[0], q[1], R * 3.2, 0, Math.PI * 2); ctx.fill();
  if (!globe(ctx, cam, c, r, "Sun", { toWorld: eqToEcl })) { ctx.fillStyle = "rgb(255,240,190)"; ctx.beginPath(); ctx.arc(q[0], q[1], R, 0, Math.PI * 2); ctx.fill(); }
  return { x: q[0], y: q[1], r: R };
}

window.CosmosView = CosmosView;
})();
