"use strict";
// The 3D part of the Sky view (sky.js): the grass field you stand in and the model of the telescope, turned to
// where the mount points, with its beam. Plain WebGL 1, no libraries. Everything is built here: the telescope
// from turned and extruded shapes, the grass from one patch of blades that repeats round the camera.
//
// Each drawing goes: the shadow map (only when the telescope or the light has moved), the ground, the telescopes,
// their lettering, the grass, the guide line, the beams. Colours are worked out in linear light.
// Scene axes: +X east, +Y up, -Z north; metres.

(() => {
const D2R = Math.PI / 180;
const sinD = d => Math.sin(d * D2R), cosD = d => Math.cos(d * D2R), tanD = d => Math.tan(d * D2R);
const clamp = (x, lo, hi) => Math.max(lo, Math.min(hi, x));
const smooth = (e0, e1, x) => { const t = clamp((x - e0) / (e1 - e0), 0, 1); return t * t * (3 - 2 * t); };
const dot = (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
const cross = (a, b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
const add = (a, b) => [a[0] + b[0], a[1] + b[1], a[2] + b[2]];
const sub = (a, b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
const mul = (a, k) => [a[0] * k, a[1] * k, a[2] * k];
const mix = (a, b, t) => add(mul(a, 1 - t), mul(b, t));
const unit = a => { const l = Math.hypot(a[0], a[1], a[2]) || 1; return [a[0] / l, a[1] / l, a[2] / l]; };
/** A screen colour (0-255) in linear light. */
const linear = c => c.map(x => Math.pow(x / 255, 2.2));
const X = [1, 0, 0], Y = [0, 1, 0], Z = [0, 0, 1];

/** Where the altitude axis is: the point the tube turns about. */
const PIVOT_Y = 1.5, PIVOT = [0, PIVOT_Y, 0];
/** Telescopes drawn at once at most: this one and six others. */
const MAX_SCOPES = 7;

// --- shapes ---------------------------------------------------------------------------------------------------
/** Corners sharper than this stay sharp; gentler ones are shaded round. */
const CREASE = Math.cos(38 * D2R);

class Mesh {
  constructor() { this.data = []; this.i = []; }
  get count() { return this.data.length / 8; }
  vertex(p, n, u = 0, v = 0) { this.data.push(p[0], p[1], p[2], n[0], n[1], n[2], u, v); return this.count - 1; }
  quad(a, b, c, d) { this.i.push(a, b, c, a, c, d); }
  static perp(axis) {
    const u = unit(cross(axis, Math.abs(axis[1]) < .9 ? Y : X));
    return [u, unit(cross(axis, u))];
  }

  /**
   * A shape turned on a lathe: profile is [[along the axis, radius], ...] from o. Going along the axis the outside
   * faces out; going back along it the surface faces in (the inside of a ring).
   */
  lathe(o, axis, profile, seg = 32) {
    axis = unit(axis);
    const [u, v] = Mesh.perp(axis), normals = [];
    for (let k = 0; k + 1 < profile.length; k++) {
      const dh = profile[k + 1][0] - profile[k][0], dr = profile[k + 1][1] - profile[k][1], l = Math.hypot(dh, dr) || 1;
      normals.push([-dr / l, dh / l]);
    }
    const join = (a, b) => b && a[0] * b[0] + a[1] * b[1] > CREASE ? [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2] : a;
    normals.forEach((n, k) => {
      const ends = [join(n, normals[k - 1]), join(n, normals[k + 1])], start = this.count;
      for (let i = 0; i <= seg; i++) {
        const t = 2 * Math.PI * i / seg, d = add(mul(u, Math.cos(t)), mul(v, Math.sin(t)));
        for (let e = 0; e < 2; e++) {
          const [h, r] = profile[k + e];
          this.vertex(add(o, add(mul(axis, h), mul(d, r))), unit(add(mul(axis, ends[e][0]), mul(d, ends[e][1]))), i / seg, e);
        }
      }
      for (let i = 0; i < seg; i++) { const b = start + 2 * i; this.quad(b, b + 2, b + 3, b + 1); }
    });
    return this;
  }
  /** A round bar with flat ends. */
  rod(p0, p1, r, seg = 16) { const l = Math.hypot(...sub(p1, p0)); return this.lathe(p0, sub(p1, p0), [[0, 0], [0, r], [l, r], [l, 0]], seg); }
  /** A bolt's head. */
  bolt(p, n, r = .006) { return this.lathe(p, n, [[0, r], [r * .7, r], [r, r * .75], [r, r * .4], [r * .6, r * .35], [r * .6, 0]], 10); }

  /**
   * An outline [[a, b], ...] (anticlockwise, seen from the end) in the plane of A and B at o, carried along N from
   * t0 to t1, its edges rounded over by `bevel`.
   */
  extrude(outline, o, A, B, N, t0, t1, bevel = .004) {
    const n = outline.length, at = (a, b, t) => add(o, add(add(mul(A, a), mul(B, b)), mul(N, t)));
    const edges = outline.map((p, i) => { const q = outline[(i + 1) % n], dx = q[0] - p[0], dy = q[1] - p[1], l = Math.hypot(dx, dy) || 1; return [dy / l, -dx / l]; });
    const mitre = outline.map((_, i) => { const e = edges[(i + n - 1) % n], f = edges[i], k = 1 + e[0] * f[0] + e[1] * f[1]; return [(e[0] + f[0]) / Math.max(k, .4), (e[1] + f[1]) / Math.max(k, .4)]; });
    const inner = outline.map((p, i) => [p[0] - mitre[i][0] * bevel, p[1] - mitre[i][1] * bevel]);
    const dir = e => unit(add(mul(A, e[0]), mul(B, e[1])));
    for (let i = 0; i < n; i++) {
      const j = (i + 1) % n, e = edges[i], prev = edges[(i + n - 1) % n], next = edges[j];
      const ni = dir(e[0] * prev[0] + e[1] * prev[1] > CREASE ? [e[0] + prev[0], e[1] + prev[1]] : e);
      const nj = dir(e[0] * next[0] + e[1] * next[1] > CREASE ? [e[0] + next[0], e[1] + next[1]] : e);
      // From one face, over its rounded edge, along the side and over the other edge.
      const rows = [[inner, t0, mul(N, -1)], [outline, t0 + bevel, null], [outline, t1 - bevel, null], [inner, t1, N]];
      for (let k = 0; k < 3; k++) {
        const v = [[k, i, ni], [k, j, nj], [k + 1, j, nj], [k + 1, i, ni]].map(([r, c, side]) => this.vertex(at(rows[r][0][c][0], rows[r][0][c][1], rows[r][1]), rows[r][2] || side));
        this.quad(...v);
      }
    }
    const mid = inner.reduce((s, p) => [s[0] + p[0] / n, s[1] + p[1] / n], [0, 0]);
    for (const [t, face] of [[t0, mul(N, -1)], [t1, N]]) {
      const c = this.vertex(at(mid[0], mid[1], t), face), first = this.count;
      inner.forEach(p => this.vertex(at(p[0], p[1], t), face));
      for (let i = 0; i < n; i++) this.i.push(c, first + i, first + (i + 1) % n);
    }
    return this;
  }
  static roundRect(w, h, r) {
    const pts = [];
    for (const [cx, cy, a0] of [[w / 2 - r, h / 2 - r, 0], [r - w / 2, h / 2 - r, 90], [r - w / 2, r - h / 2, 180], [w / 2 - r, r - h / 2, 270]])
      for (let k = 0; k <= 4; k++) pts.push([cx + r * cosD(a0 + k * 22.5), cy + r * sinD(a0 + k * 22.5)]);
    return pts;
  }
  /** A box with rounded edges, along the axes. */
  box(min, max, bevel = .004) {
    const c = mul(add(min, max), .5), w = max[0] - min[0], h = max[1] - min[1], d = max[2] - min[2];
    return this.extrude(Mesh.roundRect(w, h, Math.min(bevel * 1.6, w * .45, h * .45)), c, X, Y, Z, -d / 2, d / 2, bevel);
  }
  /** A flat bar from p0 to p1, w wide (level) and h high. */
  bar(p0, p1, w, h, bevel = .002) {
    const N = unit(sub(p1, p0)), A = unit(cross(Math.abs(N[1]) > .95 ? Z : Y, N)), B = cross(N, A);
    return this.extrude(Mesh.roundRect(w, h, Math.min(w, h) * .3), p0, A, B, N, 0, Math.hypot(...sub(p1, p0)), bevel);
  }
  /** A bent tube (a cable, a handle) running smoothly through the points. */
  tube(points, r, seg = 10, steps = 8) {
    const path = [], P = i => points[clamp(i, 0, points.length - 1)];
    for (let i = 0; i + 1 < points.length; i++) for (let k = 0; k < steps; k++) {
      const t = k / steps, [a, b, c, d] = [P(i - 1), P(i), P(i + 1), P(i + 2)]; // Catmull-Rom
      path.push([0, 1, 2].map(x => .5 * (2 * b[x] + (c[x] - a[x]) * t + (2 * a[x] - 5 * b[x] + 4 * c[x] - d[x]) * t * t + (3 * b[x] - a[x] - 3 * c[x] + d[x]) * t * t * t)));
    }
    path.push(P(points.length - 1));
    const start = this.count;
    let u = null;
    path.forEach((p, i) => {
      const t = unit(sub(path[Math.min(i + 1, path.length - 1)], path[Math.max(i - 1, 0)]));
      u = u ? unit(sub(u, mul(t, dot(u, t)))) : Mesh.perp(t)[0];
      const v = cross(t, u);
      for (let s = 0; s <= seg; s++) { const a = 2 * Math.PI * s / seg, d = add(mul(u, Math.cos(a)), mul(v, Math.sin(a))); this.vertex(add(p, mul(d, r)), d); }
    });
    for (let i = 0; i + 1 < path.length; i++) for (let s = 0; s < seg; s++) { const a = start + i * (seg + 1) + s; this.quad(a, a + 1, a + seg + 2, a + seg + 1); }
    return this;
  }
}

const M4 = {
  mul(a, b) { const o = new Float32Array(16); for (let c = 0; c < 4; c++) for (let r = 0; r < 4; r++) { let s = 0; for (let k = 0; k < 4; k++) s += a[k * 4 + r] * b[c * 4 + k]; o[c * 4 + r] = s; } return o; },
  ident() { const o = new Float32Array(16); o[0] = o[5] = o[10] = o[15] = 1; return o; },
  rotY(deg) { const c = cosD(deg), s = sinD(deg), o = M4.ident(); o[0] = c; o[8] = s; o[2] = -s; o[10] = c; return o; },
  rotX(deg) { const c = cosD(deg), s = sinD(deg), o = M4.ident(); o[5] = c; o[9] = -s; o[6] = s; o[10] = c; return o; },
  trans(x, y, z) { const o = M4.ident(); o[12] = x; o[13] = y; o[14] = z; return o; },
  perspective(fovH, aspect, near, far) {
    const fx = 1 / tanD(fovH / 2), fy = fx * aspect, o = new Float32Array(16);
    o[0] = fx; o[5] = fy; o[10] = (far + near) / (near - far); o[11] = -1; o[14] = 2 * far * near / (near - far); return o;
  },
  ortho(half, near, far) { const o = M4.ident(); o[0] = o[5] = 1 / half; o[10] = -2 / (far - near); o[14] = -(far + near) / (far - near); return o; },
  lookAt(eye, fwd) {
    const z = mul(unit(fwd), -1), x = unit(cross(Y, z)), y = cross(z, x), o = M4.ident();
    o[0] = x[0]; o[4] = x[1]; o[8] = x[2]; o[1] = y[0]; o[5] = y[1]; o[9] = y[2]; o[2] = z[0]; o[6] = z[1]; o[10] = z[2];
    o[12] = -dot(x, eye); o[13] = -dot(y, eye); o[14] = -dot(z, eye); return o;
  },
};

// --- shaders --------------------------------------------------------------------------------------------------
const PRECISION = `
#ifdef GL_FRAGMENT_PRECISION_HIGH
precision highp float;
#else
precision mediump float;
#endif
`;
/** The light on everything: one lamp that casts shadows (the Moon, the Sun or starlight), the sky above and the ground's glow. */
const LIGHT = `
uniform vec3 uCam, uKeyDir, uKey, uSky, uEarth; uniform sampler2D uShadow; uniform float uTexel;
varying vec3 vS;
float depthAt(vec2 p) { return dot(texture2D(uShadow, p), vec4(1.0, 1.0 / 255.0, 1.0 / 65025.0, 1.0 / 16581375.0)); }
/** How much of the lamp reaches a point: 4 x 4 samples of the shadow map, blended so the edge is even. */
float lamp() {
  if (vS.x < 0.01 || vS.y < 0.01 || vS.x > 0.99 || vS.y > 0.99) return 1.0;
  float size = 1.0 / uTexel; vec2 q = vS.xy * size - 0.5, f = fract(q), b = (floor(q) + 0.5) * uTexel; float sum = 0.0;
  for (int y = -1; y <= 2; y++) for (int x = -1; x <= 2; x++) {
    float wx = x == -1 ? 1.0 - f.x : x == 2 ? f.x : 1.0, wy = y == -1 ? 1.0 - f.y : y == 2 ? f.y : 1.0;
    sum += wx * wy * step(vS.z, depthAt(b + vec2(float(x), float(y)) * uTexel));
  }
  return sum / 9.0;
}
vec4 screen(vec3 c) { return vec4(pow(c / (1.0 + 0.18 * c), vec3(1.0 / 2.2)), 1.0); }
`;
const NOISE = `
float hash(vec2 p) { vec3 q = fract(vec3(p.xyx) * 0.1031); q += dot(q, q.yzx + 33.33); return fract((q.x + q.y) * q.z); }
float noise(vec2 p) {
  vec2 i = floor(p), f = fract(p); f = f * f * (3.0 - 2.0 * f);
  return mix(mix(hash(i), hash(i + vec2(1, 0)), f.x), mix(hash(i + vec2(0, 1)), hash(i + vec2(1, 1)), f.x), f.y);
}
/** How lush the grass is at a place: the ground's shade and the blades' height both follow it. */
float lush(vec2 p) { return 0.45 * noise(p * 0.23) + 0.35 * noise(p * 0.9 + 7.0) + 0.2 * noise(p * 2.7 + 3.0); }
`;

const SOLID_VERT = `
attribute vec3 aPos, aNrm; attribute vec2 aUV; uniform mat4 uModel, uViewProj, uShadowM; uniform float uLift;
varying vec3 vN, vW, vS; varying vec2 vUV;
void main() {
  vec4 w = uModel * vec4(aPos, 1.0); vW = w.xyz; vN = mat3(uModel) * aNrm; vUV = aUV;
  vS = (uShadowM * vec4(vW + normalize(vN) * uLift, 1.0)).xyz * 0.5 + 0.5; gl_Position = uViewProj * w;
}`;
const SOLID_FRAG = PRECISION + LIGHT + `
uniform vec3 uColor, uFillDir, uFill; uniform float uRough, uMetal, uGlow, uCoat; uniform bool uInk; uniform sampler2D uInkMap;
varying vec3 vN, vW; varying vec2 vUV;
vec3 shine(vec3 n, vec3 v, vec3 l, vec3 col, vec3 dif, vec3 f0) {
  float nl = max(dot(n, l), 0.0); vec3 h = normalize(l + v); float nh = max(dot(n, h), 0.0), lh = max(dot(l, h), 0.1);
  float a = uRough * uRough, a2 = a * a, d = nh * nh * (a2 - 1.0) + 1.0;
  return col * nl * (dif + f0 * min(a2 / (d * d) * 0.25 / (lh * lh * (0.5 + a)), 12.0));
}
void main() {
  vec3 v = normalize(uCam - vW), n = normalize(vN); float nv = dot(n, v);
  if (nv < -0.3) n = -n; else if (nv < 0.0) n = normalize(n - v * nv); // seen from inside, or just past the edge
  nv = clamp(dot(n, v), 0.0, 1.0);
  vec3 dif = uColor * (1.0 - uMetal), f0 = mix(vec3(0.04 + uCoat), uColor, uMetal), r = reflect(-v, n);
  float lit = lamp();
  vec3 c = dif * mix(uEarth, uSky, n.y * 0.5 + 0.5) + shine(n, v, uKeyDir, uKey * lit, dif, f0) + shine(n, v, uFillDir, uFill, dif, f0);
  // What it mirrors: the sky, brighter towards the horizon and round the lamp, over the dark ground.
  vec3 around = mix(uEarth, uSky * (1.0 + 1.6 * exp(-5.0 * abs(r.y))), smoothstep(-0.12, 0.12, r.y)) + uKey * 0.35 * pow(max(dot(r, uKeyDir), 0.0), mix(40.0, 3.0, uRough)) * (0.3 + 0.7 * lit);
  c += around * (f0 + (max(vec3(1.0 - uRough), f0) - f0) * pow(1.0 - nv, 5.0));
  c += uColor * uGlow;
  gl_FragColor = screen(c);
  if (uInk) gl_FragColor *= texture2D(uInkMap, vUV).a;
}`;

const DEPTH_VERT = `attribute vec3 aPos; uniform mat4 uModel, uShadowM; void main() { gl_Position = uShadowM * uModel * vec4(aPos, 1.0); }`;
const DEPTH_FRAG = PRECISION + `
void main() { vec4 e = fract(vec4(1.0, 255.0, 65025.0, 16581375.0) * gl_FragCoord.z); gl_FragColor = e - e.yzww * vec4(1.0 / 255.0, 1.0 / 255.0, 1.0 / 255.0, 0.0); }`;

const GROUND_VERT = `
attribute vec3 aPos; uniform mat4 uViewProj, uShadowM; varying vec3 vW, vS;
void main() { vW = aPos; vS = (uShadowM * vec4(aPos, 1.0)).xyz * 0.5 + 0.5; gl_Position = uViewProj * vec4(aPos, 1.0); }`;
/** The earth and grass colours (linear), shared by the ground and the blades' feet. */
const SOIL = "const vec3 SOIL = vec3(0.0155, 0.0265, 0.0145);\n";
const GROUND_FRAG = PRECISION + LIGHT + NOISE + SOIL + `
uniform vec3 uSpots[${MAX_SCOPES}], uHaze; uniform float uPx; varying vec3 vW;
void main() {
  vec3 v = uCam - vW; float d = length(v), fp = d * d / (uPx * max(v.y, 0.01)); vec2 p = vW.xz; // fp: a pixel's length on the ground
  // Finer and finer tufts, each left out once a pixel is too big to show them.
  float n = lush(p), f = 6.0, k = 0.34;
  for (int i = 0; i < 4; i++) { n += k * (noise(p * f + float(i) * 11.0) - 0.5) * (1.0 - smoothstep(0.2, 0.8, f * fp)); f *= 2.9; k *= 0.92; }
  vec3 c = SOIL * mix(vec3(0.75, 0.7, 0.75), vec3(1.75, 1.9, 1.6), clamp(n, 0.0, 1.3));
  // A short red line in the grass points north.
  float line = (1.0 - smoothstep(0.008, 0.008 + fp + 0.004, abs(p.x))) * smoothstep(0.0, 0.05, -p.y - 0.95) * smoothstep(0.0, 0.05, 2.4 + p.y);
  c = mix(c, vec3(0.26, 0.035, 0.025), 0.7 * line);
  float open = 1.0;
  for (int i = 0; i < ${MAX_SCOPES}; i++) { vec2 q = p - uSpots[i].xy; open *= 1.0 - 0.45 * exp(-dot(q, q) * 5.0); } // less sky under a tripod
  c *= uSky * 1.5 * open + uKey * uKeyDir.y * lamp();
  gl_FragColor = screen(mix(c, uHaze, 0.75 * (1.0 - exp(-d * 0.006))));
}`;

// A patch of blades repeats round the camera (mod), so there is grass wherever it goes and each blade stays put.
const GRASS_VERT = NOISE + SOIL + `
attribute vec2 aBase, aBlade; attribute vec4 aRnd;
uniform mat4 uViewProj, uShadowM; uniform vec3 uCam, uKeyDir, uKey, uSky, uSpots[${MAX_SCOPES}]; uniform float uTile, uPx;
varying vec3 vS, vShade, vSun;
void main() {
  vec2 rel = mod(aBase * uTile - uCam.xz + 0.5 * uTile, uTile) - 0.5 * uTile, g = uCam.xz + rel;
  float d = length(vec3(rel, uCam.y)), t = aBlade.y, rich = lush(g), pale = step(0.7, aRnd.w);
  float h = mix(0.04, 0.115, aRnd.x * aRnd.x) * (0.5 + rich) * (1.0 + 0.35 * pale) * (1.0 - smoothstep(0.38, 0.5, length(rel) / uTile));
  for (int i = 0; i < ${MAX_SCOPES}; i++) h *= mix(0.45, 1.0, smoothstep(0.3, 1.0, distance(g, uSpots[i].xy))); // trodden down
  float a = aRnd.y * 6.2832, bend = 0.12 + 0.6 * aRnd.z * aRnd.z; vec2 lean = vec2(cos(a), sin(a)), face = normalize(vec2(-rel.y, rel.x) + 1e-5), side = vec2(-lean.y, lean.x);
  side = normalize(face + 0.6 * side * (dot(side, face) < 0.0 ? -1.0 : 1.0));
  // Never thinner than about a pixel, which would flicker: fainter instead.
  float w = mix(0.0016, 0.0034, fract(aRnd.w * 17.0)), wide = max(w, 0.55 * d / uPx), solid = w / wide;
  vec3 p = vec3(g.x, 0.0, g.y); p.xz += lean * h * bend * t * t + side * aBlade.x * wide; p.y += h * (t - 0.35 * bend * t * t);
  vec3 tip = mix(vec3(0.046, 0.08, 0.035) * (0.7 + 0.7 * aRnd.z), mix(vec3(0.25, 0.33, 0.18), vec3(0.37, 0.35, 0.21), aRnd.z), pale);
  vec3 c = mix(SOIL * 1.4, mix(SOIL * 1.7, tip, pow(solid, 0.75)), t);
  float through = 0.5 * pow(max(dot(normalize(p - uCam), uKeyDir), 0.0), 3.0); // light shining through the blades
  vShade = c * uSky * (0.9 + 0.6 * t); vSun = c * uKey * (0.35 + 0.45 * uKeyDir.y + 0.35 * abs(dot(side, uKeyDir.xz)) + through);
  vS = (uShadowM * vec4(p, 1.0)).xyz * 0.5 + 0.5; gl_Position = uViewProj * vec4(p, 1.0);
}`;
const GRASS_FRAG = PRECISION + LIGHT + `
varying vec3 vShade, vSun;
void main() {
  bool off = vS.x < 0.01 || vS.y < 0.01 || vS.x > 0.99 || vS.y > 0.99;
  gl_FragColor = screen(vShade + vSun * (off ? 1.0 : step(vS.z, depthAt(vS.xy))));
}`;

const PLAIN_VERT = `attribute vec3 aPos, aNrm; attribute vec2 aUV; uniform mat4 uModel, uViewProj; varying vec3 vN, vW; varying float vV;
void main() { vec4 w = uModel * vec4(aPos, 1.0); vW = w.xyz; vN = mat3(uModel) * aNrm; vV = aUV.y; gl_Position = uViewProj * w; }`;
// The beam: a shaft as wide as the tube, fullest along its middle, fading with distance; it only adds light, so the stars show through.
const PLAIN_FRAG = PRECISION + `uniform vec3 uColor, uCam, uAxis; uniform bool uBeam; varying vec3 vN, vW; varying float vV;
void main() {
  if (!uBeam) { gl_FragColor = vec4(uColor, 1.0); return; }
  vec3 v = uCam - vW; v = normalize(v - uAxis * dot(v, uAxis));
  float k = pow(abs(dot(normalize(vN), v)), 1.4) * (0.07 * exp(-vV * 60.0) + 0.085 * (1.0 - vV));
  gl_FragColor = vec4(uColor * k, 0.0);
}`;

// --- the scene ------------------------------------------------------------------------------------------------
/** What things are made of: colour, how rough, how metallic; coat: extra shine (glass); glow: gives light. */
const MATERIALS = {
  white: { color: [222, 221, 215], rough: .42 },
  tube: { color: [27, 30, 37], rough: .33, tint: true },
  black: { color: [30, 31, 35], rough: .46 },
  rubber: { color: [19, 19, 21], rough: .85 },
  steel: { color: [196, 199, 205], rough: .3, metal: 1 },
  orange: { color: [232, 112, 34], rough: .36, metal: .35 },
  glass: { color: [8, 18, 28], rough: .06, coat: .1 },
  keys: { color: [150, 152, 156], rough: .6 },
  screen: { color: [255, 70, 40], rough: .4, glow: .55 },
  lamp: { color: [255, 140, 40], rough: .4, glow: 1.6 },
  ink: { color: [235, 235, 230], rough: .5, ink: true },
};
const GRASS_BLADES = 42000;
/** The grass is drawn as this patch at three sizes (m): thick near the camera, thinner further out. */
const GRASS_TILES = [16, 40, 110];
const SHADOW_SIZE = 2048;
/** Where the light comes from with neither the Sun nor a bright Moon up. */
const STARLIGHT = unit([.5, 1, .6]);

class Scene {
  constructor(canvas) {
    const gl = this.gl = canvas.getContext("webgl", { alpha: true, antialias: true, premultipliedAlpha: true });
    if (!gl) return;
    gl.getExtension("OES_element_index_uint");
    this.solid = this.program(SOLID_VERT, SOLID_FRAG); this.depth = this.program(DEPTH_VERT, DEPTH_FRAG);
    this.ground = this.program(GROUND_VERT, GROUND_FRAG); this.plain = this.program(PLAIN_VERT, PLAIN_FRAG);
    this.grass = this.program(GRASS_VERT, GRASS_FRAG);
    this.items = [];
    this.buildTelescope();
    this.field = this.upload(new Mesh().lathe([0, 0, 0], Y, [[0, 0], [0, 60], [0, 3000]], 128));
    this.beam = this.upload(new Mesh().lathe(PIVOT, [0, 0, -1], [[.3, .1], [120, .34]], 40));
    this.blades = this.buildGrass();
    this.guide = null;
    this.buildShadowMap();
    this.inkMap = this.buildLettering();
  }

  program(vert, frag) {
    const gl = this.gl, prog = gl.createProgram();
    for (const [type, src] of [[gl.VERTEX_SHADER, vert], [gl.FRAGMENT_SHADER, frag]]) {
      const s = gl.createShader(type); gl.shaderSource(s, src); gl.compileShader(s);
      if (!gl.getShaderParameter(s, gl.COMPILE_STATUS)) throw new Error(gl.getShaderInfoLog(s));
      gl.attachShader(prog, s);
    }
    ["aPos", "aNrm", "aUV"].forEach((a, i) => gl.bindAttribLocation(prog, i, a));
    ["aBase", "aBlade", "aRnd"].forEach((a, i) => gl.bindAttribLocation(prog, i, a));
    gl.linkProgram(prog);
    if (!gl.getProgramParameter(prog, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(prog));
    const uni = {};
    for (let i = 0; i < gl.getProgramParameter(prog, gl.ACTIVE_UNIFORMS); i++) {
      const name = gl.getActiveUniform(prog, i).name.replace("[0]", "");
      uni[name] = gl.getUniformLocation(prog, name);
    }
    return { prog, uni };
  }
  upload(mesh) {
    const gl = this.gl, vb = gl.createBuffer(), ib = gl.createBuffer(), wide = mesh.count > 65535;
    gl.bindBuffer(gl.ARRAY_BUFFER, vb); gl.bufferData(gl.ARRAY_BUFFER, new Float32Array(mesh.data), gl.STATIC_DRAW);
    gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, ib); gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, wide ? new Uint32Array(mesh.i) : new Uint16Array(mesh.i), gl.STATIC_DRAW);
    return { vb, ib, count: mesh.i.length, type: wide ? gl.UNSIGNED_INT : gl.UNSIGNED_SHORT };
  }

  /**
   * A Schmidt-Cassegrain on a single-arm fork and a tripod, in white castings with a black tube. Three parts: "world"
   * stands still, "az" turns with the azimuth, "alt" tilts with the tube, which at altitude 0 and azimuth 0 points
   * north (-Z). The arm is on the east side (+X).
   */
  buildTelescope() {
    const meshes = new Map();
    const M = (part, material) => { const key = part + " " + material; if (!meshes.has(key)) meshes.set(key, new Mesh()); return meshes.get(key); };
    const y = PIVOT_Y, up = (h, r) => [h, r];

    // The tripod: steel legs that slide in one another, a clamp on each, and a tray holding them apart.
    M("world", "black").lathe([0, 0, 0], Y, [up(.9, 0), up(.9, .092), up(.912, .108), up(.95, .114), up(.962, .162), up(.968, .167), up(.983, .167), up(.988, .162), up(.988, 0)], 48);
    for (let i = 0; i < 3; i++) {
      const a = i * 120 + 30, out = [sinD(a), 0, -cosD(a)], across = [cosD(a), 0, sinD(a)];
      const top = add(mul(out, .118), [0, .925, 0]), foot = add(mul(out, .72), [0, .012, 0]), at = t => mix(top, foot, t), down = unit(sub(foot, top)), face = unit(cross(across, down));
      M("world", "black").rod(add(top, mul(across, -.042)), add(top, mul(across, .042)), .032, 24);
      for (const s of [-1, 1]) M("world", "steel").bolt(add(top, mul(across, .042 * s)), mul(across, s), .011);
      M("world", "steel").rod(at(.02), at(.56), .0255, 24).rod(at(.5), at(.965), .0195, 20);
      M("world", "black").lathe(at(.535), down, [up(0, .0255), up(0, .031), up(.006, .034), up(.05, .034), up(.056, .030), up(.056, .0195)], 24);
      M("world", "black").rod(add(at(.565), mul(face, .03)), add(at(.565), mul(face, .052)), .006, 10).lathe(add(at(.565), mul(face, .05)), face, [up(0, 0), up(0, .015), up(.003, .018), up(.012, .018), up(.015, .015), up(.015, 0)], 14);
      M("world", "rubber").lathe(at(.95), down, [up(0, .0195), up(.002, .027), up(.04, .029), up(.055, .02), up(.058, 0)], 20);
      M("world", "black").bar(add(mul(out, .1), [0, .462, 0]), add(mul(out, .405), [0, .462, 0]), .034, .012);
      M("world", "orange").bolt(add(mul(out, .37), [0, .468, 0]), Y, .007);
    }
    M("world", "black").lathe([0, 0, 0], Y, [up(.455, 0), up(.455, .126), up(.458, .13), up(.474, .13), up(.477, .126), up(.477, .118), up(.469, .114), up(.469, 0)], 40)
      .lathe([0, 0, 0], Y, [up(.4, 0), up(.4, .022), up(.404, .026), up(.43, .026), up(.436, .014), up(.455, .012)], 16);
    M("world", "steel").rod([0, .43, 0], [0, .92, 0], .0065, 10);
    // Two spare eyepieces in the tray.
    for (const [x, z, r, h] of [[.062, .036, .02, .062], [-.05, .055, .016, .046]]) {
      M("world", "black").lathe([x, .469, z], Y, [up(0, r), up(h * .7, r), up(h * .8, r * .86), up(h, r * .86), up(h, 0)], 18);
      M("world", "steel").lathe([x, .469, z], Y, [up(h * .3, r), up(h * .3, r + .0012), up(h * .42, r + .0012), up(h * .42, r)], 18);
    }

    // The base: the azimuth drive, with its sockets and lamp, and the turntable on it.
    M("world", "white").lathe([0, 0, 0], Y, [up(.988, .148), up(.994, .155), up(1.066, .155), up(1.073, .148), up(1.073, 0)], 56);
    M("world", "black").box([-.05, 1.004, .148], [.05, 1.056, .161], .003);
    for (const x of [-.026, 0]) M("world", "steel").lathe([x, 1.03, .161], Z, [up(0, .0085), up(.002, .0085), up(.002, .006), up(-.001, .005), up(-.001, 0)], 14);
    M("world", "lamp").lathe([.03, 1.03, .161], Z, [up(0, .004), up(.002, .003), up(.002, 0)], 10);
    for (let i = 0; i < 6; i++) { const a = i * 60 + 30, d = [sinD(a), 0, cosD(a)]; M("world", "orange").bolt(add(mul(d, .167), [0, .9755, 0]), d, .0065); }
    M("az", "rubber").lathe([0, 0, 0], Y, [up(1.07, .145), up(1.084, .145)], 48);
    M("az", "white").lathe([0, 0, 0], Y, [up(1.08, .148), up(1.086, .158), up(1.112, .158), up(1.124, .15), up(1.129, .138), up(1.129, 0)], 56);
    M("az", "black").lathe([0, 0, 0], Y, [up(1.129, .112), up(1.132, .109), up(1.132, 0)], 40);
    for (let i = 0; i < 4; i++) M("az", "steel").bolt([.086 * sinD(i * 90 + 45), 1.132, .086 * cosD(i * 90 + 45)], Y, .006);

    // The fork arm: broad at the foot, round at the altitude axis.
    const arm = [[-.122, 1.1], [.122, 1.1], [.126, 1.15], [.115, 1.2], [.096, 1.27], [.087, 1.34], [.085, 1.42]];
    for (let a = -30; a <= 210; a += 12) arm.push([.092 * cosD(a), y + .092 * sinD(a)]);
    arm.push([-.085, 1.42], [-.087, 1.34], [-.096, 1.27], [-.115, 1.2], [-.126, 1.15]);
    // Seen from the east the arm's outline runs from south to north: along -Z, so that it is anticlockwise round +X.
    M("az", "white").extrude(arm.map(([a, b]) => [-a, b]).reverse(), [0, 0, 0], [0, 0, -1], Y, X, .144, .23, .013);
    M("az", "white").box([.02, 1.088, -.126], [.234, 1.162, .126], .012);
    const inset = [[-.06, 1.19], [.06, 1.19], [.068, 1.2], [.052, 1.29], [.05, 1.386], [.042, 1.396], [-.042, 1.396], [-.05, 1.386], [-.052, 1.29], [-.068, 1.2]];
    M("az", "black").extrude(inset, [0, 0, 0], [0, 0, -1], Y, X, .226, .2335, .002);
    for (const z of [-.085, 0, .085]) for (const h of [1.112, 1.138]) M("az", "black").bolt([.2335, h, z], X, .0075);
    M("az", "black").lathe([0, y, 0], X, [up(.128, 0), up(.128, .062), up(.132, .068), up(.146, .068)], 36);
    // The altitude clutch: a knob with grips round it.
    M("az", "orange").lathe([.229, y, 0], X, [up(0, .076), up(.004, .076), up(.006, .073), up(.006, .05)], 40);
    M("az", "black").lathe([.234, y, 0], X, [up(0, .068), up(.007, .068), up(.011, .062), up(.013, .05), up(.036, .046), up(.042, .04), up(.042, .02), up(.039, .018), up(.039, 0)], 36);
    for (let a = 0; a < 360; a += 30) M("az", "black").rod([.246, y + .046 * sinD(a), .046 * cosD(a)], [.273, y + .043 * sinD(a), .043 * cosD(a)], .0065, 8);
    // A handle on the back of the arm, and the hand control in its holder with its cable.
    M("az", "rubber").tube([[.187, 1.205, .1], [.187, 1.215, .15], [.187, 1.29, .158], [.187, 1.37, .142], [.187, 1.385, .078]], .0105, 12);
    M("az", "rubber").box([.232, 1.2, -.032], [.256, 1.378, .032], .007);
    M("az", "screen").box([.255, 1.335, -.024], [.2568, 1.364, .024], .0006);
    for (let r = 0; r < 5; r++) for (let c = -1; c <= 1; c++) M("az", "keys").lathe([.2555, 1.225 + r * .021, c * .0175], X, [up(0, .0062), up(.0022, .0056), up(.0028, 0)], 10);
    M("az", "rubber").tube([[.246, 1.205, .01], [.252, 1.168, .03], [.262, 1.1, .075], [.235, 1.055, .1], [.17, 1.06, .1], [.13, 1.105, .075]], .0042, 8, 10);

    // The tube, along Z about the pivot.
    const T = (material, profile, seg = 56) => M("alt", material).lathe(PIVOT, Z, profile, seg);
    const round = (a, r, z) => [r * cosD(a), y + r * sinD(a), z], outward = a => [cosD(a), sinD(a), 0];
    T("tube", [[-.232, .1155], [.166, .1155]], 72);
    // Front: the cell, the corrector plate in it, and the secondary mirror's holder in the middle of that.
    T("white", [[-.266, .104], [-.29, .104], [-.295, .108], [-.295, .119], [-.289, .1245], [-.24, .1245], [-.232, .1165], [-.232, .115]], 72);
    T("orange", [[-.2325, .1155], [-.2325, .1172], [-.2275, .1172], [-.2275, .1155]], 72);
    T("glass", [[-.27, 0], [-.27, .105]]);
    T("black", [[-.286, 0], [-.286, .031], [-.283, .035], [-.27, .037]], 36);
    T("orange", [[-.2868, .0215], [-.2868, .025]], 36);
    for (let i = 0; i < 3; i++) M("alt", "steel").bolt(round(i * 120 + 90, .012, -.286), [0, 0, -1], .003);
    for (let i = 0; i < 8; i++) M("alt", "black").bolt(round(i * 45 + 22.5, .124, -.264), outward(i * 45 + 22.5), .005);
    // Back: the mirror's cell with its vents, the focuser's knob, and the star diagonal with an eyepiece in it.
    T("white", [[.158, .115], [.158, .1165], [.166, .1235], [.198, .1235], [.206, .121], [.228, .096], [.236, .08], [.24, .066], [.24, 0]], 72);
    for (const mid of [90, 210, 330]) for (let k = -3; k <= 3; k++) { const a = mid + k * 7.5; M("alt", "rubber").bar(round(a, .1195, .2085), round(a, .101, .2245), .0055, .004, .001); }
    for (let i = 0; i < 6; i++) M("alt", "black").bolt(round(i * 60 + 60, .123, .182), outward(i * 60 + 60), .005);
    T("steel", [[.24, .034], [.256, .034], [.258, .032], [.258, .02]], 32);
    T("black", [[.258, .03], [.262, .031], [.274, .031], [.276, .029], [.276, 0]], 32);
    M("alt", "orange").lathe([-.056, y - .034, .236], Z, [[0, .02], [.006, .02], [.007, .016]], 24);
    M("alt", "rubber").lathe([-.056, y - .034, .236], Z, [[.006, .017], [.034, .0155], [.037, .013], [.037, 0]], 24);
    M("alt", "black").extrude([[-.274, -.03], [-.3, -.03], [-.33, 0], [-.33, .032], [-.274, .032]].map(([a, b]) => [a, b]).reverse(), PIVOT, [0, 0, -1], Y, X, -.0275, .0275, .004);
    M("alt", "steel").lathe([0, y + .03, .302], Y, [[0, .02], [.002, .022], [.015, .022], [.016, .02]], 24);
    M("alt", "black").lathe([0, y + .045, .302], Y, [[0, .02], [.012, .0265], [.05, .0265], [.052, .025], [.058, .025]], 28);
    M("alt", "orange").lathe([0, y + .045, .302], Y, [[.02, .0265], [.02, .0272], [.024, .0272], [.024, .0265]], 28);
    M("alt", "rubber").lathe([0, y + .1, .302], Y, [[0, .026], [.004, .028], [.018, .0295], [.02, .028], [.02, .023], [.008, .016]], 28);
    M("alt", "glass").lathe([0, y + .108, .302], Y, [[0, .017], [.003, 0]], 20);
    M("alt", "steel").rod([.02, y + .038, .302], [.038, y + .038, .302], .003, 8);
    // The dovetail bar that holds the tube to the arm, a handle, and the finder on its two feet.
    M("alt", "orange").box([.108, y - .03, -.19], [.129, y + .03, .158], .004);
    M("alt", "rubber").tube([round(118, .12, .182), round(114, .148, .182), round(90, .158, .182), round(66, .148, .182), round(62, .12, .182)], .0075, 10);
    const fx = -.066, fy = y + .148;
    M("alt", "black").lathe([fx, fy, 0], Z, [[-.165, .023], [-.17, .0245], [-.17, .028], [-.167, .0295], [-.115, .0295], [-.108, .027], [-.09, .0185], [.045, .0185], [.05, .021], [.068, .021], [.072, .0165], [.105, .0155], [.108, .013], [.104, .011]], 32);
    M("alt", "glass").lathe([fx, fy, -.163], Z, [[0, 0], [0, .024]], 28).lathe([fx, fy, .104], Z, [[0, .012], [.001, 0]], 16);
    for (const z of [-.062, .022]) {
      M("alt", "white").lathe([fx, fy, z], Z, [[-.008, .0185], [-.008, .024], [-.006, .026], [.006, .026], [.008, .024], [.008, .0185]], 28).bar([fx, y + .088, z], [fx, fy - .02, z], .022, .014);
      M("alt", "steel").bolt([fx - .026, fy, z], [-1, 0, 0], .005);
    }
    // The name on the side away from the arm, reading from the front of the tube to its back.
    const ink = M("alt", "ink"), turns = 8, half = .027 / .116 / D2R;
    for (let k = 0; k <= turns; k++) {
      const a = 180 + half - 2 * half * k / turns, n = outward(a);
      ink.vertex(round(a, .1161, -.165), n, 0, k / turns); ink.vertex(round(a, .1161, .051), n, 1, k / turns);
      if (k) { const b = 2 * k - 2; ink.quad(b, b + 1, b + 3, b + 2); }
    }

    for (const [key, mesh] of meshes) {
      const [part, name] = key.split(" "), m = MATERIALS[name];
      this.items.push({ g: this.upload(mesh), part, ...m, color: linear(m.color) });
    }
  }

  /** The lettering, white on clear. */
  buildLettering() {
    const c = document.createElement("canvas"); c.width = 512; c.height = 128;
    const ctx = c.getContext("2d");
    ctx.fillStyle = "#fff"; ctx.textAlign = "center"; ctx.textBaseline = "middle"; ctx.font = '600 92px "Segoe UI", -apple-system, Roboto, sans-serif';
    ctx.fillText("OpenGoTo", 256, 62, 496);
    const gl = this.gl, t = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, t);
    gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, true);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, c);
    gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, false);
    gl.generateMipmap(gl.TEXTURE_2D);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR_MIPMAP_LINEAR);
    for (const w of [gl.TEXTURE_WRAP_S, gl.TEXTURE_WRAP_T]) gl.texParameteri(gl.TEXTURE_2D, w, gl.CLAMP_TO_EDGE);
    return t;
  }

  /** One square patch of blades, each a strip of three triangles: where it stands (0-1), its edge and height, and what makes it differ. */
  buildGrass() {
    const gl = this.gl, data = new Float32Array(GRASS_BLADES * 5 * 8), index = new Uint32Array(GRASS_BLADES * 9);
    let seed = 12345, o = 0, q = 0;
    const rnd = () => { seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0; return seed / 4294967296; };
    for (let b = 0; b < GRASS_BLADES; b++) {
      const it = [rnd(), rnd()], r = [rnd(), rnd(), rnd(), rnd()];
      for (const v of [[-1, 0], [1, 0], [-.75, .5], [.75, .5], [0, 1]]) { data.set([...it, ...v, ...r], o); o += 8; }
      const s = b * 5;
      index.set([s, s + 1, s + 3, s, s + 3, s + 2, s + 2, s + 3, s + 4], q); q += 9;
    }
    const vb = gl.createBuffer(), ib = gl.createBuffer();
    gl.bindBuffer(gl.ARRAY_BUFFER, vb); gl.bufferData(gl.ARRAY_BUFFER, data, gl.STATIC_DRAW);
    gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, ib); gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, index, gl.STATIC_DRAW);
    return { vb, ib, count: index.length };
  }

  /** The shadow map: how far the lamp's light gets, packed into a plain colour texture (which every WebGL can draw to). */
  buildShadowMap() {
    const gl = this.gl, size = this.shadowSize = Math.min(SHADOW_SIZE, gl.getParameter(gl.MAX_TEXTURE_SIZE), gl.getParameter(gl.MAX_RENDERBUFFER_SIZE));
    const texture = gl.createTexture(), buffer = gl.createFramebuffer(), depth = gl.createRenderbuffer();
    gl.bindTexture(gl.TEXTURE_2D, texture);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, size, size, 0, gl.RGBA, gl.UNSIGNED_BYTE, null);
    for (const f of [gl.TEXTURE_MIN_FILTER, gl.TEXTURE_MAG_FILTER]) gl.texParameteri(gl.TEXTURE_2D, f, gl.NEAREST);
    for (const w of [gl.TEXTURE_WRAP_S, gl.TEXTURE_WRAP_T]) gl.texParameteri(gl.TEXTURE_2D, w, gl.CLAMP_TO_EDGE);
    gl.bindRenderbuffer(gl.RENDERBUFFER, depth); gl.renderbufferStorage(gl.RENDERBUFFER, gl.DEPTH_COMPONENT16, size, size);
    gl.bindFramebuffer(gl.FRAMEBUFFER, buffer);
    gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, texture, 0);
    gl.framebufferRenderbuffer(gl.FRAMEBUFFER, gl.DEPTH_ATTACHMENT, gl.RENDERBUFFER, depth);
    gl.bindFramebuffer(gl.FRAMEBUFFER, null);
    this.shadow = { texture, buffer, key: "" };
  }

  /** The dashed green line from the telescope towards the selected object (a scene direction), or none. */
  setGuide(dir) {
    const gl = this.gl;
    if (!gl) return;
    if (this.guide) { gl.deleteBuffer(this.guide.vb); gl.deleteBuffer(this.guide.ib); this.guide = null; }
    if (!dir) return;
    const m = new Mesh();
    // Run it out as far as the beam (120). Dashes, gaps and thickness grow with distance so it keeps looking
    // dashed in perspective, instead of turning into a dense hairline far away.
    for (let t = .4; t < 120;) {
      const step = .3 + .12 * t;
      m.rod(add(PIVOT, mul(dir, t)), add(PIVOT, mul(dir, t + step / 2)), .007 + .0025 * t, 6);
      t += step;
    }
    this.guide = this.upload(m);
  }

  /**
   * The light at a time: from the Sun by day, the Moon when it is up and bright, else from the stars, so to speak.
   * sky: { sun, moon (scene directions, or null), sunAlt, moonLight (0-1), cover (cloud, 0-1), color (0-255) }.
   */
  lightFrom({ sun, moon, sunAlt = -90, moonLight = 0, cover = 0, color = [4, 6, 13] } = {}) {
    const day = sun ? smooth(-4, 6, sunAlt) : 0, byMoon = moon ? smooth(0, .4, moonLight) * (1 - day) : 0;
    let dir = STARLIGHT;
    if (byMoon) dir = unit(mix(dir, moon, byMoon));
    if (day) dir = unit(mix(dir, sun, day));
    // Not so low that the shadows run away, nor straight overhead.
    const flat = Math.hypot(dir[0], dir[2]) || 1e-6, alt = clamp(Math.atan2(dir[1], flat), 28 * D2R, 78 * D2R), k = Math.cos(alt) / flat;
    dir = unit([dir[0] * k + 1e-6, Math.sin(alt), dir[2] * k]);
    const key = mul(mix([.92, .97, 1.12], [2.1, 2, 1.8], day), (1 + .35 * byMoon * moonLight) * (1 - .35 * cover));
    const above = mul(mix([.1, .125, .18], [.5, .62, .85], day), 1 + .25 * cover), back = linear(color);
    return { dir, key, sky: above, earth: mul(mix([.03, .04, .036], [.16, .2, .13], day), 1), fill: mul([.15, .17, .23], 1 + 1.5 * day),
      haze: add(mul(back, .55), mul([.024, .036, .026], .6 + 2 * day)) };
  }

  bind(g, stride = 32, layout = [[3, 0], [3, 12], [2, 24]]) {
    const gl = this.gl;
    gl.bindBuffer(gl.ARRAY_BUFFER, g.vb); gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, g.ib);
    layout.forEach(([size, offset], i) => { gl.enableVertexAttribArray(i); gl.vertexAttribPointer(i, size, gl.FLOAT, false, stride, offset); });
  }
  draw(g) { this.bind(g); this.gl.drawElements(this.gl.TRIANGLES, g.count, g.type, 0); }

  /** Draws the shadow map, if the telescopes or the light have moved since it was last drawn. Returns its matrix. */
  drawShadows(scopes, dir) {
    const gl = this.gl, s = this.shadow, key = [...dir, ...scopes.flatMap(x => [...x.pos, x.az, x.alt])].map(v => v.toFixed(3)).join();
    if (key === s.key) return s;
    s.key = key;
    // Just big enough for the telescopes: a ball round each.
    const mid = mul(scopes.reduce((a, x) => add(a, x.pos), [0, 0, 0]), 1 / scopes.length), half = Math.max(...scopes.map(x => Math.hypot(...sub(x.pos, mid)))) + 1.2;
    const centre = add(mid, [0, .98, 0]);
    s.matrix = M4.mul(M4.ortho(half, 1, 60), M4.lookAt(add(centre, mul(dir, 30)), mul(dir, -1)));
    s.lift = 2 * half / this.shadowSize * 2.2;
    gl.bindFramebuffer(gl.FRAMEBUFFER, s.buffer); gl.viewport(0, 0, this.shadowSize, this.shadowSize);
    gl.clearColor(1, 1, 1, 1); gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT);
    gl.useProgram(this.depth.prog); gl.uniformMatrix4fv(this.depth.uni.uShadowM, false, s.matrix);
    for (const x of scopes) for (const it of this.items) if (!it.ink) { gl.uniformMatrix4fv(this.depth.uni.uModel, false, x.models[it.part]); this.draw(it.g); }
    gl.bindFramebuffer(gl.FRAMEBUFFER, null);
    return s;
  }

  /**
   * others: the other telescopes, [{ pos (on the ground), alt, az, color (0-255), beam }], drawn as this one
   * with their tubes in their colours. sky: what lights the field, see lightFrom.
   */
  render(cam, w, h, dpr, az, alt, beam, others = [], sky = {}) {
    const gl = this.gl;
    if (!gl) return;
    const W = Math.round(w * dpr), H = Math.round(h * dpr);
    if (gl.canvas.width !== W || gl.canvas.height !== H) { gl.canvas.width = W; gl.canvas.height = H; }
    const scopes = [{ pos: [0, 0, 0], az, alt, beam }, ...others.slice(0, MAX_SCOPES - 1).map(o => ({ ...o, tube: linear(o.color.map(c => c * .62)), beam: o.beam ? o.color.map(c => c * .8) : null }))];
    for (const s of scopes) {
      const base = M4.trans(...s.pos), azM = M4.mul(base, M4.rotY(-s.az)), tilt = M4.mul(M4.trans(0, PIVOT_Y, 0), M4.mul(M4.rotX(s.alt), M4.trans(0, -PIVOT_Y, 0)));
      s.models = { world: base, az: azM, alt: M4.mul(azM, tilt) };
    }
    const light = this.lightFrom(sky), viewProj = M4.mul(M4.perspective(cam.fov, w / h, .05, 8000), M4.lookAt(cam.pos, cam.fwd)), focal = W / 2 / tanD(cam.fov / 2);
    const spots = new Float32Array(MAX_SCOPES * 3).fill(1e4);
    scopes.forEach((s, i) => spots.set([s.pos[0], s.pos[2], 0], i * 3));

    gl.enable(gl.DEPTH_TEST); gl.disable(gl.CULL_FACE); gl.disable(gl.BLEND); gl.depthMask(true);
    // Nothing of the field in view (looking up, zoomed in): only the lines and beams, if even those.
    const halfDiag = Math.atan(Math.hypot(1, h / w) * tanD(cam.fov / 2)), field = Math.asin(clamp(cam.fwd[1], -1, 1)) - halfDiag < .02;
    const shadow = this.drawShadows(scopes, light.dir);
    gl.viewport(0, 0, W, H); gl.clearColor(0, 0, 0, 0); gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT);
    gl.activeTexture(gl.TEXTURE1); gl.bindTexture(gl.TEXTURE_2D, this.inkMap);
    gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, shadow.texture);
    const use = p => {
      const u = p.uni;
      gl.useProgram(p.prog);
      gl.uniformMatrix4fv(u.uViewProj, false, viewProj); gl.uniformMatrix4fv(u.uShadowM, false, shadow.matrix);
      gl.uniform3fv(u.uCam, cam.pos); gl.uniform3fv(u.uKeyDir, light.dir); gl.uniform3fv(u.uKey, light.key); gl.uniform3fv(u.uSky, light.sky); gl.uniform3fv(u.uEarth, light.earth);
      gl.uniform1i(u.uShadow, 0); gl.uniform1f(u.uTexel, 1 / this.shadowSize); gl.uniform1f(u.uPx, focal); gl.uniform3fv(u.uSpots, spots);
      return u;
    };

    let u;
    if (field) { u = use(this.ground); gl.uniform3fv(u.uHaze, light.haze); this.draw(this.field); }

    u = use(this.solid);
    gl.uniform1f(u.uLift, shadow.lift); gl.uniform1i(u.uInkMap, 1);
    gl.uniform3fv(u.uFillDir, unit(add(add(mul(cam.fwd, -1), mul(cam.right, -.8)), [0, .5, 0]))); gl.uniform3fv(u.uFill, light.fill);
    for (const ink of [false, true]) {
      if (ink) { gl.enable(gl.BLEND); gl.blendFunc(gl.ONE, gl.ONE_MINUS_SRC_ALPHA); }
      for (const it of this.items) {
        if (!!it.ink !== ink) continue;
        gl.uniform1f(u.uRough, it.rough); gl.uniform1f(u.uMetal, it.metal || 0); gl.uniform1f(u.uGlow, it.glow || 0); gl.uniform1f(u.uCoat, it.coat || 0); gl.uniform1i(u.uInk, ink ? 1 : 0);
        this.bind(it.g);
        for (const s of scopes) {
          gl.uniform3fv(u.uColor, it.tint && s.tube || it.color); gl.uniformMatrix4fv(u.uModel, false, s.models[it.part]);
          gl.drawElements(gl.TRIANGLES, it.g.count, it.g.type, 0);
        }
      }
    }
    gl.disable(gl.BLEND);

    if (field) {
      u = use(this.grass);
      this.bind(this.blades, 32, [[2, 0], [2, 8], [4, 16]]);
      for (const tile of GRASS_TILES) { gl.uniform1f(u.uTile, tile); gl.drawElements(gl.TRIANGLES, this.blades.count, gl.UNSIGNED_INT, 0); }
    }

    u = use(this.plain);
    gl.uniform1i(u.uBeam, 0);
    if (this.guide) { gl.uniform3fv(u.uColor, [70 / 255, 210 / 255, 125 / 255]); gl.uniformMatrix4fv(u.uModel, false, M4.ident()); this.draw(this.guide); }
    gl.uniform1i(u.uBeam, 1);
    gl.enable(gl.BLEND); gl.blendFunc(gl.ONE, gl.ONE); gl.depthMask(false);
    for (const s of scopes) {
      if (!s.beam) continue;
      const m = s.models.alt;
      gl.uniform3fv(u.uColor, s.beam.map(c => c / 255)); gl.uniform3fv(u.uAxis, [-m[8], -m[9], -m[10]]); gl.uniformMatrix4fv(u.uModel, false, m);
      this.draw(this.beam);
    }
    gl.depthMask(true); gl.disable(gl.BLEND);
  }
}

window.FieldScene = { Scene, PIVOT };
})();
