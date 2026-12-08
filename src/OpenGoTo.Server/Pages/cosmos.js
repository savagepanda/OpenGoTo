"use strict";
// The zoomed-out views: wheel out of the Sky view past its widest and you leave the field for the Earth,
// then the solar system, and see the telescope's beam from outside, with its field of view round it.
// Each level is its own scene in its own units (Earth radii, AU), drawn on one 2D canvas over the sky:
//   Earth        - the globe turning with the time slider, the site on it, the beam leaving it, the Moon and
//                  the satellites' orbits; frame: equator of date (z north), so the stars stay put.
//   Solar system - the Sun, the planets on their orbits, the Moon round the Earth; frame: ecliptic (z north).
// The background is the real sky at infinity, so the beam runs to the star the telescope points at.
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
const EARTH_KM = 6371, AU_KM = 149597870.7, C_KM_S = 299792.458, EARTH_RADII_PER_AU = AU_KM / EARTH_KM;
const MOON_KM = 1737.4;

const COLORS = {
  scope: "rgb(255,159,67)", scopeSlewing: "rgb(255,205,100)", sel: "rgb(80,230,140)", hud: "rgb(200,210,225)", hudBg: "rgba(10,14,22,.75)",
  orbit: "rgba(120,150,200,.45)", satOrbit: "rgba(120,170,230,.16)", sat: "rgb(170,200,255)", grid: "rgba(150,190,230,.16)",
  ocean: "rgb(38,86,128)", night: "rgba(4,8,18,.82)", label: "rgb(210,215,225)", dim: "rgb(140,150,170)",
};
const FONT = '"Segoe UI", -apple-system, Roboto, sans-serif';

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

/** Circles round a target point; z is up in every level's frame. */
class OrbitCamera {
  constructor() { this.target = [0, 0, 0]; this.dist = 5; this.yaw = 0; this.pitch = 20; this.fov = 50; }
  update(w, h) {
    const cp = cosD(this.pitch);
    this.dir = [cp * cosD(this.yaw), cp * sinD(this.yaw), sinD(this.pitch)];
    this.pos = add(this.target, mul(this.dir, this.dist));
    this.fwd = mul(this.dir, -1);
    this.right = unit(cross(this.fwd, [0, 0, 1]));
    this.up = cross(this.right, this.fwd);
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
  /** Looks from the side `from` points to (a direction from the target), keeping the distance. */
  lookFrom(from) {
    const u = unit(from);
    this.yaw = Math.atan2(u[1], u[0]) * R2D;
    this.pitch = clamp(Math.asin(clamp(u[2], -1, 1)) * R2D, -85, 85);
  }
}

// --- the levels -------------------------------------------------------------------------------------------
// min/max: how near and far the camera may be (in the level's units); past them the next level takes over.
const LEVELS = [
  { id: "earth", name: "Earth", min: 1.5, max: 120, start: 6 },
  { id: "system", name: "Solar system", min: .02, max: 90, start: 3.2 },
];

class CosmosView {
  constructor({ sky, canvas, crumbs, area, api, onSelect, onActive }) {
    Object.assign(this, { sky, canvas, crumbs, area, api, onSelect, onActive });
    this.ctx = canvas.getContext("2d");
    this.cam = new OrbitCamera();
    this.level = -1; // the field (the Sky view)
    this.opts = {};
    this.system = null; this.systemMs = 0; this.systemPending = false;
    this.orbits = null; this.orbitsAt = 0; this.orbitsPending = false;
    this.hits = [];
    this.fade = null; // { image, until } while one level gives way to another
    this.dirty = true;
    this.lastDraw = 0; this.lastDrawnMs = 0;
    new ResizeObserver(() => this.resize()).observe(area);
    this.wire();
    this.resize();
  }

  get active() { return this.level >= 0; }
  setOptions(o) { this.opts = { ...o }; if (o.cosmos === false && this.active) this.exit(); this.dirty = true; }

  /** Opens a level (0 Earth, 1 solar system); `fromBelow` starts zoomed in, as if arriving from the level before. */
  enter(level, fromBelow = true) {
    if (!this.sky.site) return;
    const first = !this.active;
    if (!first) this.snapshot();
    this.level = level;
    const L = LEVELS[level];
    this.cam.target = [0, 0, 0];
    this.cam.dist = fromBelow ? L.start : L.max * .7;
    this.startView();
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
  /** Back to the level's own starting view. */
  reset() { if (this.active) this.enter(this.level, true); }

  /** Where the camera starts: behind and above the beam's start, looking along the beam. */
  startView() {
    const b = this.beam(), up = [0, 0, 1];
    if (LEVELS[this.level].id === "earth") {
      const site = this.sitePos(this.sky.chartMs);
      const dir = b ? b.eq : site;
      this.cam.lookFrom(add(add(site, mul(dir, -.7)), mul(up, .35)));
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

  async fetchSystem(ms) {
    if (this.systemPending) return;
    this.systemPending = true;
    try {
      this.system = await this.api("desk/sky/system?utc=" + encodeURIComponent(new Date(ms).toISOString()));
      this.systemMs = ms;
      this.dirty = true;
    } catch (e) { /* try again on a later frame */ }
    finally { this.systemPending = false; }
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
    const eq = this.eqDir(sky.shownAlt, sky.shownAz);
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
    if (!this.system || Math.abs(ms - this.systemMs) > (id === "earth" ? 6e5 : 6 * 3.6e6)) this.fetchSystem(ms);
    if (id === "earth" && this.opts.satellites !== false && Date.now() - this.orbitsAt > 10 * 60e3) this.fetchOrbits();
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
    const level = LEVELS[this.level].id, frameM = level === "earth" ? null : EQ_TO_ECL;
    this.drawStars(frameM);
    const info = level === "earth" ? this.drawEarthLevel(ms) : this.drawSystemLevel(ms);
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
    const moon = this.system ? mul(rows(ECL_TO_EQ, this.system.moon), EARTH_RADII_PER_AU) : null;
    const moonR = MOON_KM / EARTH_KM;
    const earthHides = p => hides(cam, [0, 0, 0], 1, p);

    // The Moon first when it is further from the camera than the Earth, so the Earth covers it.
    const drawMoon = () => {
      if (!moon) return;
      const r = this.shown(moon, moonR, 3);
      const s = drawSphere(ctx, cam, moon, r, sunDir, "rgb(190,186,175)", "rgba(10,10,14,.92)");
      if (s) this.hit(s, { id: "Moon", name: "Moon" }, 15, "The Moon");
    };
    const moonFar = moon && len(sub(moon, cam.pos)) > len(cam.pos);
    if (moonFar) drawMoon();

    // Satellite orbits behind the Earth, then the globe, then what is in front of it.
    const sats = this.satellites(ms);
    this.strokeOrbits(sats, earthHides, true);
    this.drawGlobe(ms, sunDir);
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
    this.drawSatellites(sats, earthHides);
    info.title = `Earth · seen from ${fmt((len(cam.pos) - 1) * EARTH_KM)} km above it`;
    return info;
  }

  /** The globe: oceans, the grid of latitude and longitude, the night side and a thin atmosphere. */
  drawGlobe(ms, sunDir) {
    const ctx = this.ctx, cam = this.cam, gmst = M.gmstDeg(ms);
    const disc = drawSphere(ctx, cam, [0, 0, 0], 1, null, COLORS.ocean, null);
    if (!disc) return;
    const ll = (lat, lon) => [cosD(lat) * cosD(lon + gmst), cosD(lat) * sinD(lon + gmst), sinD(lat)];
    const front = p => dot(p, sub(cam.pos, p)) > 0;
    ctx.strokeStyle = COLORS.grid; ctx.lineWidth = 1;
    for (let lon = 0; lon < 360; lon += 30) this.polyline(Array.from({ length: 37 }, (_, i) => ll(-90 + i * 5, lon)), front);
    for (let lat = -60; lat <= 60; lat += 30) {
      ctx.strokeStyle = lat === 0 ? "rgba(150,190,230,.3)" : COLORS.grid;
      this.polyline(Array.from({ length: 73 }, (_, i) => ll(lat, i * 5)), front);
    }
    if (sunDir) drawSphere(ctx, cam, [0, 0, 0], 1, sunDir, null, COLORS.night);
    // A thin glow of air round the edge.
    // (Clear inside: a radial gradient fills within its inner circle with its first colour.)
    const g = ctx.createRadialGradient(disc.x, disc.y, disc.r * .9, disc.x, disc.y, disc.r * 1.06);
    g.addColorStop(0, "rgba(120,180,255,0)"); g.addColorStop(.62, "rgba(120,180,255,.35)"); g.addColorStop(1, "rgba(120,180,255,0)");
    ctx.fillStyle = g; ctx.beginPath(); ctx.arc(disc.x, disc.y, disc.r * 1.06, 0, Math.PI * 2); ctx.fill();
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
  drawSatellites(sats, earthHides) {
    const ctx = this.ctx, cam = this.cam;
    for (const s of sats) {
      if (!s.now || earthHides(s.now)) continue;
      const p = cam.project(s.now);
      if (!p) continue;
      const r = s.inField ? 4 : s.named ? 3 : 1.3;
      ctx.fillStyle = s.inField ? COLORS.scope : s.named ? COLORS.sat : "rgba(170,200,255,.55)";
      ctx.beginPath(); ctx.arc(p[0], p[1], r, 0, Math.PI * 2); ctx.fill();
      this.hits.push({ x: p[0], y: p[1], r: 8, id: s.id, name: s.name });
      if (s.named || s.inField) this.labels.push({ text: s.name, x: p[0], y: p[1], offset: 6, color: s.inField ? COLORS.scope : COLORS.sat, size: 11, priority: 50 });
    }
  }

  // --- the solar system -------------------------------------------------------------------------------------

  drawSystemLevel(ms) {
    const ctx = this.ctx, cam = this.cam, sys = this.system;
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
      const r = this.shown(o.p, o.r, minPx[o.name] || 3.5), c = o.name === "Earth" ? earthColor : colors[o.name] || [200, 200, 200];
      let s;
      if (o.name === "Sun") s = drawSun(ctx, cam, o.p, r);
      else s = drawSphere(ctx, cam, o.p, r, unit(mul(o.p, -1)), `rgb(${c.join(",")})`, "rgba(6,8,14,.9)");
      if (!s) continue;
      this.hit(s, { id: o.name, name: o.label }, o.name === "Earth" ? 60 : o.name === "Sun" ? 70 : 40, o.label, o.name === "Earth" ? "rgb(140,190,255)" : COLORS.label);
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
    info.title = `Solar system · seen from ${fmt(len(sub(cam.pos, cam.target)))} AU`;
    return info;
  }

  /** "Telescope on Vega, beyond the solar system" for what the beam is on, outside this level. */
  onText(b) {
    const name = b.on ? b.on.name : null;
    return name ? `Telescope on ${name}: far beyond this view, along the beam` : "Telescope pointing out among the stars";
  }

  // --- drawing helpers ----------------------------------------------------------------------------------

  /** A body's radius as drawn: at least `minPx` on screen, unless View ▸ True scale is on. */
  shown(p, r, minPx) {
    if (this.opts.trueScale) return r;
    const q = this.cam.project(p);
    return q ? Math.max(r, minPx * q[2] / this.cam.f) : r;
  }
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
    const ctx = this.ctx, lines = [info.title, ...info.lines, "Drag to turn · wheel to zoom · Esc for the sky"];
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
    el.addEventListener("pointerdown", e => { if (e.button === 0) { drag = { at: pos(e), moved: false }; el.setPointerCapture(e.pointerId); } });
    el.addEventListener("pointermove", e => {
      if (!drag) return;
      const p = pos(e), dx = p[0] - drag.at[0], dy = p[1] - drag.at[1];
      if (!drag.moved && Math.hypot(dx, dy) < 3) return;
      drag.moved = true; drag.at = p;
      this.cam.yaw -= dx * .3; this.cam.pitch = clamp(this.cam.pitch + dy * .3, -85, 85);
      this.dirty = true;
    });
    el.addEventListener("pointerup", e => {
      if (drag && !drag.moved) {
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
      const d = this.cam.dist * (out ? 1.15 : 1 / 1.15);
      if (out && d > L.max) { if (this.level + 1 < LEVELS.length) this.enter(this.level + 1, true); return; }
      if (!out && d < L.min) { if (this.level > 0) this.enter(this.level - 1, false); else this.exit(); return; }
      this.cam.dist = d;
      this.dirty = true;
    }, { passive: false });
    el.addEventListener("contextmenu", e => e.preventDefault());
  }
  nearest(p) {
    let best = null, bd = 1e9;
    for (const h of this.hits) { const d = Math.hypot(h.x - p[0], h.y - p[1]); if (d <= h.r + 6 && d < bd) { best = h; bd = d; } }
    return best;
  }
  /** Turns the camera round a body instead of the level's centre (double-click); the Sun or Earth's centre to go back. */
  centreOn(id) {
    const sys = this.system, level = LEVELS[this.level].id;
    let p = null;
    if (level === "system" && sys) {
      if (id === "Earth") p = sys.earth;
      else if (id === "Moon") p = add(sys.earth, mul(sys.moon, this.opts.trueScale ? 1 : 40));
      else { const b = sys.bodies.find(x => x.body === id); if (b) p = b.xyz; }
    } else if (level === "earth" && id === "Moon" && sys) p = mul(rows(ECL_TO_EQ, sys.moon), EARTH_RADII_PER_AU);
    if (!p) return;
    const keep = this.cam.pos;
    this.cam.target = p;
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
/** The Sun: a bright disc with a glow. */
function drawSun(ctx, cam, c, r) {
  const q = cam.project(c);
  if (!q) return null;
  const R = Math.max(1.5, r * cam.f / q[2]);
  const g = ctx.createRadialGradient(q[0], q[1], R * .5, q[0], q[1], R * 3.2);
  g.addColorStop(0, "rgba(255,230,140,.55)"); g.addColorStop(1, "rgba(255,200,80,0)");
  ctx.fillStyle = g; ctx.beginPath(); ctx.arc(q[0], q[1], R * 3.2, 0, Math.PI * 2); ctx.fill();
  ctx.fillStyle = "rgb(255,240,190)"; ctx.beginPath(); ctx.arc(q[0], q[1], R, 0, Math.PI * 2); ctx.fill();
  return { x: q[0], y: q[1], r: R };
}

window.CosmosView = CosmosView;
})();
