"use strict";
// The Sun, the Moon and the planets as globes wrapped in their maps (tools/build_textures.py), lit by the Sun,
// turned the way they turn, Jupiter and Saturn squashed at the poles and Saturn in its rings, with the rings'
// shadow on the globe and the globe's on the rings. Drawn with WebGL2 on a canvas of its own, then copied
// onto the 2D canvas of the view that asked, so the sky view and the zoomed-out view share it.
//
// Each pixel casts its ray from the view's pinhole camera at the body, so a globe is right however close
// the camera comes and wherever it is on the screen. Globes.draw returns null when it can't draw yet (no
// WebGL2, or the map still loading): the caller then draws its plain disc.

(() => {
const D2R = Math.PI / 180;
const dot = (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
const cross = (a, b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
const add = (a, b) => [a[0] + b[0], a[1] + b[1], a[2] + b[2]];
const sub = (a, b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
const mul = (a, k) => [a[0] * k, a[1] * k, a[2] * k];
const len = a => Math.hypot(a[0], a[1], a[2]);
const unit = a => { const l = len(a) || 1; return [a[0] / l, a[1] / l, a[2] / l]; };
const eqVector = (raDeg, decDeg) => [Math.cos(decDeg * D2R) * Math.cos(raDeg * D2R), Math.cos(decDeg * D2R) * Math.sin(raDeg * D2R), Math.sin(decDeg * D2R)];

// Where each body's north pole points (RA, Dec, J2000) and how far its prime meridian has turned (W, degrees,
// d days from J2000), from the IAU's report on cartographic coordinates (Archinal et al. 2018), without the
// small periodic terms. Flattening as Core's SolarSystem.Flattening.
const BODIES = {
  Sun: { map: "sun.jpg", ra: 286.13, dec: 63.87, w: d => 84.176 + 14.1844 * d, glow: true },
  Moon: { map: "moon.jpg", ra: 269.9949, dec: 66.5392, w: d => 38.3213 + 13.17635815 * d, dusty: true },
  Mercury: { map: "mercury.jpg", ra: 281.0103, dec: 61.4155, w: d => 329.5988 + 6.1385108 * d, dusty: true },
  Venus: { map: "venus.jpg", ra: 272.76, dec: 67.16, w: d => 160.2 - 1.4813688 * d },
  Earth: { map: "earth.jpg", night: "earth-night.jpg", ra: 0, dec: 90, w: d => 190.147 + 360.9856235 * d },
  Mars: { map: "mars.jpg", ra: 317.269, dec: 54.433, w: d => 176.63 + 350.89198226 * d },
  Jupiter: { map: "jupiter.jpg", ra: 268.057, dec: 64.495, w: d => 284.95 + 870.536 * d, flat: .0649 },
  Saturn: { map: "saturn.jpg", ra: 40.589, dec: 83.537, w: d => 38.9 + 810.7939024 * d, flat: .098, ring: [74500 / 60268, 140220 / 60268] },
  Uranus: { map: "uranus.jpg", ra: 257.311, dec: -15.175, w: d => 203.81 - 501.1600928 * d, flat: .023 },
  Neptune: { map: "neptune.jpg", ra: 299.36, dec: 43.46, w: d => 249.978 + 541.1397757 * d, flat: .017 },
};

// The made-up detail each body gets close up (see uDetail in the shader).
const DETAIL = { Earth: 1, Moon: 2, Mercury: 2, Mars: 3, Jupiter: 4, Saturn: 4, Uranus: 4, Neptune: 4, Venus: 6, Sun: 5 };

// Places named on each globe once it is big enough on screen: [name, latitude, east longitude, rank], rank 1 shown
// first (its radius PLACE_RADIUS[1] pixels on screen), 2 and 3 as it grows; on the planets and the Moon sooner than on
// the Earth, as even at the sky view's highest power Mars is seldom more than 40 pixels across its radius. Longitudes are the maps' own
// (all east-positive, 0 in the middle): Jupiter's Red Spot is where its map has it, as the real one drifts. A null
// longitude is a band round the body, named where it faces the camera. The Earth's are its largest and best-known
// cities, spread round the world.
const PLACE_RADIUS = [0, 40, 110, 260], EARTH_PLACE_RADIUS = [0, 60, 160, 380];
const PLACES = {
  Earth: [
    ["Tokyo", 35.68, 139.69, 1], ["Delhi", 28.61, 77.21, 1], ["Shanghai", 31.23, 121.47, 1], ["Beijing", 39.9, 116.4, 1],
    ["Mumbai", 19.08, 72.88, 1], ["Cairo", 30.04, 31.24, 1], ["Moscow", 55.76, 37.62, 1], ["Istanbul", 41.01, 28.98, 1],
    ["London", 51.51, -.13, 1], ["Paris", 48.86, 2.35, 1], ["New York", 40.71, -74.01, 1], ["Los Angeles", 34.05, -118.24, 1],
    ["Mexico City", 19.43, -99.13, 1], ["São Paulo", -23.55, -46.63, 1], ["Buenos Aires", -34.6, -58.38, 1], ["Lagos", 6.52, 3.38, 1],
    ["Jakarta", -6.21, 106.85, 1], ["Sydney", -33.87, 151.21, 1], ["Seoul", 37.57, 126.98, 1], ["Bangkok", 13.76, 100.5, 1],
    ["Lima", -12.05, -77.04, 1], ["Johannesburg", -26.2, 28.05, 1], ["Toronto", 43.65, -79.38, 1], ["Singapore", 1.35, 103.82, 1],
    ["Chicago", 41.88, -87.63, 2], ["Houston", 29.76, -95.37, 2], ["Vancouver", 49.28, -123.12, 2], ["San Francisco", 37.77, -122.42, 2],
    ["Montreal", 45.5, -73.57, 2], ["Miami", 25.76, -80.19, 2], ["Bogotá", 4.71, -74.07, 2], ["Rio de Janeiro", -22.91, -43.17, 2],
    ["Santiago", -33.45, -70.67, 2], ["Madrid", 40.42, -3.7, 2], ["Rome", 41.9, 12.5, 2], ["Berlin", 52.52, 13.4, 2],
    ["Tehran", 35.69, 51.39, 2], ["Riyadh", 24.71, 46.68, 2], ["Dubai", 25.2, 55.27, 2], ["Karachi", 24.86, 67.01, 2],
    ["Dhaka", 23.81, 90.41, 2], ["Kolkata", 22.57, 88.36, 2], ["Hong Kong", 22.32, 114.17, 2], ["Manila", 14.6, 120.98, 2],
    ["Kinshasa", -4.44, 15.27, 2], ["Nairobi", -1.29, 36.82, 2], ["Cape Town", -33.92, 18.42, 2], ["Perth", -31.95, 115.86, 2],
    ["Auckland", -36.85, 174.76, 2], ["Honolulu", 21.31, -157.86, 2], ["Reykjavík", 64.15, -21.94, 2],
    ["Washington", 38.91, -77.04, 3], ["Ottawa", 45.42, -75.7, 3], ["Seattle", 47.61, -122.33, 3], ["Denver", 39.74, -104.99, 3],
    ["Atlanta", 33.75, -84.39, 3], ["Anchorage", 61.22, -149.9, 3], ["Havana", 23.11, -82.37, 3], ["Caracas", 10.48, -66.9, 3],
    ["Quito", -.18, -78.47, 3], ["La Paz", -16.49, -68.12, 3], ["Brasília", -15.79, -47.88, 3], ["Dakar", 14.72, -17.47, 3],
    ["Casablanca", 33.57, -7.59, 3], ["Lisbon", 38.72, -9.14, 3], ["Dublin", 53.35, -6.26, 3], ["Amsterdam", 52.37, 4.9, 3],
    ["Stockholm", 59.33, 18.07, 3], ["Warsaw", 52.23, 21.01, 3], ["Athens", 37.98, 23.73, 3], ["Kyiv", 50.45, 30.52, 3],
    ["Addis Ababa", 9.03, 38.74, 3], ["Luanda", -8.84, 13.23, 3], ["Accra", 5.6, -.19, 3], ["Baghdad", 33.31, 44.36, 3],
    ["Tashkent", 41.3, 69.24, 3], ["Novosibirsk", 55.01, 82.93, 3], ["Chennai", 13.08, 80.27, 3], ["Bengaluru", 12.97, 77.59, 3],
    ["Ho Chi Minh City", 10.82, 106.63, 3], ["Kuala Lumpur", 3.14, 101.69, 3], ["Taipei", 25.03, 121.57, 3], ["Osaka", 34.69, 135.5, 3],
    ["Vladivostok", 43.12, 131.89, 3], ["Melbourne", -37.81, 144.96, 3], ["Brisbane", -27.47, 153.03, 3], ["Antananarivo", -18.88, 47.51, 3],
  ],
  Moon: [
    ["Mare Imbrium", 32.8, -15.6, 1], ["Mare Serenitatis", 28, 17.5, 1], ["Mare Tranquillitatis", 8.5, 31.4, 1], ["Mare Crisium", 17, 59.1, 1],
    ["Mare Fecunditatis", -7.8, 51.3, 1], ["Mare Nectaris", -15.2, 35.5, 1], ["Mare Nubium", -21.3, -16.6, 1], ["Oceanus Procellarum", 18.4, -57.4, 1],
    ["Mare Frigoris", 56, 1.4, 1], ["Mare Humorum", -24.4, -38.6, 1], ["Tycho", -43.3, -11.4, 1], ["Copernicus", 9.6, -20.1, 1],
    ["Kepler", 8.1, -38, 2], ["Aristarchus", 23.7, -47.5, 2], ["Plato", 51.6, -9.4, 2], ["Clavius", -58.4, -14.4, 2],
    ["Grimaldi", -5.2, -68.6, 2], ["Langrenus", -8.9, 61, 2], ["Petavius", -25.1, 60.4, 2], ["Theophilus", -11.4, 26.4, 2],
    ["Ptolemaeus", -9.2, -1.8, 2], ["Archimedes", 29.7, -4, 2], ["Mare Vaporum", 13.3, 3.6, 2], ["Mare Orientale", -19.4, -92.8, 2],
    ["Apollo 11", .67, 23.47, 2], ["Mare Moscoviense", 27.3, 147.9, 2], ["South Pole–Aitken basin", -53, -169, 2],
    ["Eratosthenes", 14.5, -11.3, 3], ["Gassendi", -17.6, -40.1, 3], ["Schickard", -44.4, -54.6, 3], ["Posidonius", 31.8, 29.9, 3],
    ["Endymion", 53.6, 56.5, 3], ["Alphonsus", -13.4, -2.8, 3], ["Arzachel", -18.2, -1.9, 3], ["Proclus", 16.1, 46.8, 3],
    ["Sinus Iridum", 44.1, -31.5, 3], ["Montes Apenninus", 18.9, -3.7, 3], ["Rupes Recta", -22.1, -7.8, 3],
    ["Apollo 12", -3.01, -23.42, 3], ["Apollo 14", -3.65, -17.47, 3], ["Apollo 15", 26.13, 3.63, 3], ["Apollo 16", -8.97, 15.5, 3],
    ["Apollo 17", 20.19, 30.77, 3], ["Chang'e 3", 44.12, -19.51, 3], ["Chang'e 4", -45.44, 177.6, 3], ["Tsiolkovskiy", -20.4, 129.1, 3],
  ],
  Mercury: [
    ["Caloris Planitia", 31.5, 162.7, 1],
    ["Kuiper", -11.4, -31.5, 2], ["Debussy", -33.9, 12.5, 2], ["Hokusai", 57.8, 16.8, 2], ["Rembrandt", -32.9, 87.9, 2],
    ["Beethoven", -20.8, -123.6, 2], ["Rachmaninoff", 27.6, 57.6, 2],
    ["Tolstoj", -16.3, -164.7, 3], ["Raditladi", 27.3, 119.1, 3], ["Bach", -69.1, -103.4, 3],
  ],
  Mars: [
    ["Olympus Mons", 18.65, -133.8, 1], ["Valles Marineris", -13.9, -59.2, 1], ["Hellas Planitia", -42.4, 70.5, 1], ["Syrtis Major", 8.4, 69.5, 1],
    ["Tharsis", 1, -100, 1], ["North polar cap", 88, 0, 1], ["South polar cap", -87, 0, 1],
    ["Argyre Planitia", -49.7, -43.4, 2], ["Utopia Planitia", 46.7, 117.5, 2], ["Elysium Mons", 25, 147.2, 2], ["Acidalia Planitia", 49.8, -20.3, 2],
    ["Chryse Planitia", 28.4, -40, 2], ["Isidis Planitia", 12.9, 87, 2], ["Arabia Terra", 21, 5, 2], ["Meridiani Planum", .2, -2.5, 2],
    ["Ascraeus Mons", 11.8, -104.5, 3], ["Pavonis Mons", 1.5, -112.8, 3], ["Arsia Mons", -8.3, -120.1, 3],
    ["Curiosity (Gale)", -4.59, 137.44, 3], ["Perseverance (Jezero)", 18.44, 77.45, 3], ["Viking 1", 22.27, -47.95, 3], ["Viking 2", 47.64, 134.29, 3],
    ["Pathfinder", 19.13, -33.22, 3], ["Opportunity", -1.95, -5.53, 3], ["Spirit", -14.57, 175.47, 3], ["Zhurong", 25.07, 109.93, 3], ["InSight", 4.5, 135.62, 3],
  ],
  Jupiter: [
    ["Great Red Spot", -19.5, -48.2, 1],
    ["North Equatorial Belt", 14, null, 2], ["South Equatorial Belt", -12, null, 2], ["Equatorial Zone", 2, null, 3],
  ],
  Saturn: [
    ["North polar hexagon", 78, 0, 1], ["Equatorial Zone", 0, null, 2],
  ],
};

/**
 * The body's own axes in the equator's frame (J2000) at time ms: x to its prime meridian, z to its north pole.
 * For the Earth, `gmstDeg` (if given) puts the meridian of Greenwich where the view's coastlines have it.
 */
function bodyAxes(name, ms, gmstDeg) {
  const b = BODIES[name], d = ms / 86400000 + 2440587.5 - 2451545;
  const z = eqVector(b.ra, b.dec);
  const n = cross([0, 0, 1], z);                                 // where its equator crosses the Earth's, going north
  const node = len(n) < 1e-9 ? [0, 1, 0] : unit(n);
  const w = (name === "Earth" && gmstDeg != null ? gmstDeg - 90 : b.w(d)) * D2R;
  const x = add(mul(node, Math.cos(w)), mul(cross(z, node), Math.sin(w)));
  return [x, cross(z, x), z];
}

const VERT = `#version 300 es
in vec2 aPos;
in vec3 aRay;
out vec3 vRay;
void main() { vRay = aRay; gl_Position = vec4(aPos, 0., 1.); }`;

// The view frame: x right, y up, z towards the camera, the body's centre at the origin and the camera at (0, 0, L)
// in body radii. Worked so nothing large is subtracted from anything large: L can be a million.
const FRAG = `#version 300 es
precision highp float;
in vec3 vRay;
out vec4 outColor;
uniform float uL;          // the camera's distance, in the body's equatorial radii
uniform vec3 uPole;        // the body's north pole (view frame)
uniform float uK;          // 1/(1 - flattening) - 1: how much to stretch along the pole to make the globe round
uniform mat3 uBody;        // view frame -> the body's own frame (rows: its x, y, z)
uniform vec3 uSun;         // towards the Sun (view frame)
uniform int uMode;         // 0 lit by the Sun, 1 shining (the Sun), 2 lit without shadow
uniform float uAmbient;    // how much of the night side shows
uniform bool uDusty;       // airless and dusty (the Moon, Mercury): as bright at the limb as in the middle at full
uniform sampler2D uMap;
uniform bool uHasNight;
// Once the map's pixels show, it is sharpened and given made-up detail of the body's kind: 1 the Earth (terrain on
// land), 2 the Moon and Mercury (craters), 3 Mars (terrain and a few craters), 4 the gas giants and Venus (swirls and
// streaks along the bands), 5 the Sun (granulation), 6 Venus (as 4, but softer: its cloud deck is near featureless).
// 0: none.
uniform int uDetail;
uniform sampler2D uNight;  // the Earth's lights at night
uniform bool uHasRing;
uniform sampler2D uRing;
uniform vec2 uRingR;       // the rings' inner and outer radii
uniform bool uHasClouds;
uniform sampler2D uCloudA; // the Earth's cloud cover (one byte a point, 0-250), on the model's grid (0.5°, 0° east first)
uniform sampler2D uCloudB; // and at the next step
uniform float uCloudMix;   // how far from A to B
uniform vec2 uCloudGrid;   // its width and height

vec3 S(vec3 a) { return a + uK * dot(a, uPole) * uPole; }
vec3 Sinv(vec3 a) { return a - uK / (1. + uK) * dot(a, uPole) * uPole; }

// Where p (on the unit sphere of the stretched frame) is on a map: longitude 0 in the middle, north at the top.
vec2 mapAt(vec3 p) {
  vec3 b = uBody * p;
  float lon = atan(b.y, b.x) / 6.2831853, lat = asin(clamp(b.z, -1., 1.)) / 3.1415927;
  // Two longitudes, one with its seam at 180°, one at 0°: take the one that doesn't jump in this pixel.
  float u1 = fract(lon + .5), u2 = fract(lon) - .5;
  return vec2(fwidth(u1) <= fwidth(u2) + 1e-6 ? u1 : u2, .5 - lat);
}

// Smooth noise in [0, 1] (value noise, a few octaves), for the clouds' fine texture.
float hash(vec3 p) { p = fract(p * .3183099 + .1); p *= 17.; return fract(p.x * p.y * p.z * (p.x + p.y + p.z)); }
float vnoise(vec3 x) {
  vec3 i = floor(x), f = fract(x), u = f * f * (3. - 2. * f);
  return mix(mix(mix(hash(i), hash(i + vec3(1, 0, 0)), u.x), mix(hash(i + vec3(0, 1, 0)), hash(i + vec3(1, 1, 0)), u.x), u.y),
             mix(mix(hash(i + vec3(0, 0, 1)), hash(i + vec3(1, 0, 1)), u.x), mix(hash(i + vec3(0, 1, 1)), hash(i + vec3(1, 1, 1)), u.x), u.y), u.z);
}
float fbm(vec3 x) { float v = 0., a = .5; for (int i = 0; i < 5; i++) { v += a * vnoise(x); x = x * 2.03 + 7.1; a *= .5; } return v / .97; }

// Made-up terrain, -.5 to .5 or so: noise of cells from 13 km down to under 1 km, each size only once it is a few
// pixels across (pix: a pixel's width in radians), so it never shimmers; ridged, so it reads as hills and valleys.
float terrain(vec3 b, float pix) {
  float v = 0., a = .5, f = 500.;
  for (int i = 0; i < 5; i++) {
    float w = 1. - smoothstep(.3, .55, f * pix);
    if (w <= 0.) break;
    float n = vnoise(b * f + float(i) * 7.13);
    v += a * w * (mix(n, 1. - abs(2. * n - 1.), .5) - .5);
    f *= 2.17; a *= .6;
  }
  return v;
}

// How far the map is drawn larger than it is: 0 while a pixel of it covers a screen pixel or so, 1 once it covers 4.
// pix: a screen pixel's width, in radians on the body (b: the point in the body's own frame). Also sets gSmooth: 0
// until a map pixel covers 3 screen pixels, 1 from 6 (see sharpMap).
float gSmooth = 0.;
float magnified(vec3 b, out float pix) {
  pix = max(length(fwidth(b)), 1e-7);
  float m = 6.2831853 / float(textureSize(uMap, 0).x) / pix;   // screen pixels to a map pixel
  gSmooth = smoothstep(3., 6., m);
  return smoothstep(1.5, 4., m);
}

// The map through a cubic B-spline rather than straight lines between its pixels: smooth, with no trace of the
// pixels' grid (nor of the blocks the JPEG was saved in), from four of the GPU's linear samples placed to weigh up
// the sixteen pixels round the point.
vec3 smoothMap(vec2 uv) {
  vec2 size = vec2(textureSize(uMap, 0)), t = uv * size - .5, f = fract(t);
  t -= f;
  vec2 f2 = f * f, f3 = f2 * f;
  vec2 w0 = (1. - 3. * f + 3. * f2 - f3) / 6., w1 = (4. - 6. * f2 + 3. * f3) / 6.;
  vec2 w2 = (1. + 3. * f + 3. * f2 - 3. * f3) / 6., w3 = f3 / 6.;
  vec2 s0 = w0 + w1, s1 = w2 + w3;
  vec2 p0 = (t - .5 + w1 / s0) / size, p1 = (t + 1.5 + w3 / s1) / size;
  vec2 a = s0 / (s0 + s1);
  // The full-size map (level 0): drawn this large it is the right one, and the sample points jump a pixel at each of
  // the map's pixels, which would fool the GPU into a smaller one along those lines.
  return mix(mix(textureLod(uMap, vec2(p1.x, p1.y), 0.).rgb, textureLod(uMap, vec2(p0.x, p1.y), 0.).rgb, a.x),
             mix(textureLod(uMap, vec2(p1.x, p0.y), 0.).rgb, textureLod(uMap, vec2(p0.x, p0.y), 0.).rgb, a.x), a.y);
}

// The map sharpened by k (the map less a blur of it), so that, drawn large, its edges stay crisp. Drawn larger still
// (gSmooth), sharpening only brings out the map's pixels and the JPEG's blocks: there it is the smooth map instead,
// and the made-up detail does the rest.
vec3 sharpMap(vec2 uv, float k) {
  vec3 c = texture(uMap, uv).rgb;
  if (k <= 0.) return c;
  if (gSmooth >= 1.) return smoothMap(uv);
  vec2 d = 1. / vec2(textureSize(uMap, 0));
  vec3 blur = (texture(uMap, uv + vec2(d.x, 0.)).rgb + texture(uMap, uv - vec2(d.x, 0.)).rgb
             + texture(uMap, uv + vec2(0., d.y)).rgb + texture(uMap, uv - vec2(0., d.y)).rgb) * .25;
  c = max(c + 1.5 * k * (c - blur), 0.);
  return gSmooth > 0. ? mix(c, smoothMap(uv), gSmooth) : c;
}

// The Earth's land, given made-up terrain (not the sea, nor ice), fixed to the ground.
vec3 earthTerrain(vec3 c, vec3 b, float pix, float k) {
  // Land: greener or redder than blue (the sea is blue); not ice, which is whitish with as much blue as red.
  float land = smoothstep(-.01, .05, (c.r + c.g) * .5 - c.b) * (1. - smoothstep(.55, .8, c.b) * smoothstep(-.06, 0., c.b - c.r));
  return c * (1. + k * land * 2.2 * terrain(b, pix));
}

// Towns: a lattice of cells, each lit (a town at a random spot in it) with probability p, each town a soft dot of
// random size and brightness, bigger where the land is denser (n) so a city's dots run together. Divided by what it
// averages to with every cell at chance n (K·n·g³, K = E[brightness]·π^1.5·E[size³]): it scatters the map's light
// without changing its total, and p a little under n leaves the faintest glow out rather than making it a few
// blinding towns.
vec3 hash3(vec3 p) {
  p = fract(p * vec3(.1031, .1030, .0973));
  p += dot(p, p.yxz + 33.33);
  return fract((p.xxy + p.yxx) * p.zyx);
}
float towns(vec3 x, float p, float n) {
  vec3 i = floor(x), f = fract(x);
  float g = .7 + .6 * n, s = 0.;
  for (int dz = -1; dz <= 1; dz++) for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++) {
    vec3 c = vec3(dx, dy, dz), h = hash3(i + c);
    if (hash(i + c + 17.31) > p) continue;
    vec3 d = c + h - f;
    float size = mix(.12, .3, h.x * h.x) * g;
    s += (.4 + 1.6 * h.y) * exp(-dot(d, d) / (size * size));
  }
  return s / max(.05 * n * g * g * g, 1e-4);
}

// The night side's lights: the map (squared, so towns stand out of the glow round them), and, where it is drawn so
// large that its pixels show, towns made up inside it: as finely as the screen shows, with no more data. Two
// sizes of town (cells of 18 and 6 km), each fading in once its cells are a few pixels across. b: as for cloudAt.
vec3 nightLights(vec2 uv, vec3 b) {
  vec3 map = texture(uNight, uv).rgb;
  vec3 lights = map * map * 1.8;
  vec3 q1 = b * 350., q2 = b * 1100.;
  float k1 = 1. - smoothstep(.2, .4, length(fwidth(q1))), k2 = 1. - smoothstep(.2, .4, length(fwidth(q2)));
  float l = dot(map, vec3(.3, .59, .11));
  float n = clamp(l * 3., 0., 1.), p = clamp((l - .04) * 3.5, 0., 1.);   // (the map's faint tint over the sea seeds none)
  if (p <= 0. || k1 + k2 <= 0.) return lights;
  float t = mix(1., towns(q1, p, n), k1) * (k2 > 0. ? mix(1., towns(q2, sqrt(p), sqrt(n)), k2) : 1.);
  return mix(lights, vec3(l * l * 1.8 * t), k1);   // (the towns take the map's brightness, not its tint)
}

// Craters: a lattice of cells, a share p of them with a crater at a random spot, of random size (mostly small); each a
// bowl as deep as a fifth of its width, with a raised rim. Returns the slope of the ground there (the gradient of its
// height, in the cells' units), to tilt the surface's normal so the Sun lights the craters: shadowed on its side, lit
// on the far wall.
vec3 craterSlope(vec3 x, float p) {
  vec3 i = floor(x), f = fract(x), g = vec3(0.);
  for (int dz = -1; dz <= 1; dz++) for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++) {
    vec3 c = vec3(dx, dy, dz);
    if (hash(i + c + 2.93) > p) continue;
    vec3 h = hash3(i + c + 5.31), dd = f - (c + h);
    float R = mix(.07, .45, h.x * h.x * h.x), L = length(dd), r = L / R;
    if (r >= 1.6 || L < 1e-5) continue;
    // Height R·P(r): the bowl .4(r² - 1) inside, a rim .12·exp(-(r - 1)²/.06) round it. Its slope is P'(r).
    float e = exp(-(r - 1.) * (r - 1.) / .06);
    float slope = (r < 1. ? .8 * r : 0.) - 4. * (r - 1.) * e;
    g += .7 * slope * dd / L;
  }
  return g;
}

// The Moon's surface normal n (view frame) tilted by made-up craters in cells of 13 km, 4 km, 1.4 km and 450 m, each
// size only once its cells are a good few pixels across, so they never shimmer, and all only as the map is drawn
// larger than it is (k). Many more on the bright highlands than on the dark, younger maria (l: the map's brightness).
// b: the point in the body's own frame.
vec3 craterNormal(vec3 n, vec3 b, float pix, float k, float l) {
  if (k <= 0.) return n;
  vec3 g = vec3(0.);
  float f = 130., p = mix(.07, .32, smoothstep(.28, .5, l));
  for (int o = 0; o < 4; o++) {
    float w = 1. - smoothstep(.12, .25, f * pix);
    if (w <= 0.) break;
    g += w * craterSlope(b * f + float(o) * 11.7, p);
    f *= 3.1;
  }
  vec3 gv = transpose(uBody) * (g * k);                  // to the view frame
  gv -= n * dot(gv, n);                                  // along the ground
  return normalize(n - gv);
}

// Clouds in bands (the gas giants, Venus): the map pulled about a little by eddies, along the bands more than across
// them, and fine streaks along the bands (stretch times as long as wide, amp strong), each size once it can be drawn
// without shimmer. b: the point in the body's own frame (z its pole); k: how far the map is drawn larger than it is.
vec3 bandDetail(vec2 uv, vec3 b, float pix, float k, float stretch, float amp) {
  vec2 size = vec2(textureSize(uMap, 0));
  vec3 e = b * 60.;
  vec2 warp = vec2(fbm(e) - .5, fbm(e + 17.3) - .5) * vec2(5., 1.5) / size * k;
  vec3 c = sharpMap(uv + warp, k);
  float v = 0., a = .5, f = 150.;
  for (int i = 0; i < 4; i++) {
    float w = 1. - smoothstep(.15, .35, f * pix);
    if (w <= 0.) break;
    v += a * w * (vnoise(vec3(b.xy * f, b.z * f * stretch) + float(i) * 5.3) - .5);
    f *= 2.6; a *= .7;
  }
  return c * (1. + k * amp * v);
}

// The Sun's granulation: cells of hot gas about 1000 km across (700 to the radius), brightest in the middle, fading to
// soft darker lanes between (where the nearest two cells' centres are about as near), each a little brighter or
// darker, their edges roughened; and larger, fainter cells round them. As a factor on the Sun's brightness (a fifth
// or so either way, as it is), 1 where it can't be drawn without shimmer.
float granules(vec3 x) {
  x += (vec3(vnoise(x * 2.1), vnoise(x * 2.1 + 9.2), vnoise(x * 2.1 + 4.7)) - .5) * .5;
  vec3 i = floor(x), f = fract(x);
  float d1 = 9., d2 = 9., lum = 0.;
  for (int dz = -1; dz <= 1; dz++) for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++) {
    vec3 c = vec3(dx, dy, dz), h = hash3(i + c);
    float d = length(f - c - h);
    if (d < d1) { d2 = d1; d1 = d; lum = h.x; } else if (d < d2) d2 = d;
  }
  return smoothstep(0., .5, d2 - d1) * (1. - .35 * d1) * (.85 + .3 * lum);
}
float granulation(vec3 b, float pix) {
  float g = 1., f = 700.;
  for (int i = 0; i < 2; i++) {
    float w = 1. - smoothstep(.12, .3, f * pix);
    if (w > 0.) g *= mix(1., .78 + .4 * granules(b * f + float(i) * 3.7), w * (i == 0 ? 1. : .35));
    f *= .3;
  }
  return g;
}

// The slope of value noise at x, averaged with that of a second lattice turned against the first, so that the hills
// don't sit in the rows of one lattice.
vec3 hillSlope(vec3 x) {
  const mat3 T = mat3(.6, 0., .8, 0., 1., 0., -.8, 0., .6) * mat3(1., 0., 0., 0., .6, .8, 0., -.8, .6);
  vec3 z = T * x + 2.7;
  float h = vnoise(x), hz = vnoise(z);
  vec3 dx = vec3(vnoise(x + vec3(.2, 0., 0.)), vnoise(x + vec3(0., .2, 0.)), vnoise(x + vec3(0., 0., .2))) - h;
  vec3 dz = vec3(vnoise(z + vec3(.2, 0., 0.)), vnoise(z + vec3(0., .2, 0.)), vnoise(z + vec3(0., 0., .2))) - hz;
  return (dx + transpose(T) * dz) / .4;
}

// Mars's surface normal n (view frame) tilted by made-up rolling hills (value noise as height, its slope found from
// steps a fifth of a cell each way), in cells of 17 km down to 600 m, each size once its cells are a good few pixels
// across: relief the Sun lights, as darkening the colour with noise reads as stains on so even a map. Each size's
// lattice is turned (R) so that their slopes, which line up with it, don't all line up the same way.
vec3 hillNormal(vec3 n, vec3 b, float pix, float k) {
  if (k <= 0.) return n;
  const mat3 R = mat3(.36, .48, -.8, -.8, .6, 0., .48, .64, .6);
  vec3 g = vec3(0.), y = b;
  mat3 M = mat3(1.);
  float f = 200., a = .16;
  for (int o = 0; o < 4; o++) {
    float w = 1. - smoothstep(.12, .25, f * pix);
    if (w <= 0.) break;
    vec3 x = y * f + float(o) * 4.3;
    g += w * a * (transpose(M) * hillSlope(x));         // back to the body's frame
    y = R * y; M = R * M; f *= 2.9; a *= .75;
  }
  vec3 gv = transpose(uBody) * (g * k);
  gv -= n * dot(gv, n);
  return normalize(n - gv);
}

// How much of the pixel the clouds cover: the model's cover where uv is (mapAt), broken up by noise so a part cover
// shows as patches, as cloud does, rather than as a haze. b: the point in the body's own frame.
float cloudAt(vec2 uv, vec3 b) {
  vec2 g = vec2(uv.x + .5 + .5 / uCloudGrid.x, uv.y * (uCloudGrid.y - 1.) / uCloudGrid.y + .5 / uCloudGrid.y);
  float c = clamp(mix(texture(uCloudA, g).r, texture(uCloudB, g).r, uCloudMix) * 1.02, 0., 1.);
  float n = fbm(b * 9.);
  float patches = smoothstep(n - .2, n + .2, c * 1.1 - .05);
  return mix(c, patches, .55) * smoothstep(0., .08, c);
}

// The rings' opacity and colour where a ray from p (view frame) towards the Sun crosses their plane.
float ringShadow(vec3 p) {
  float dp = dot(uSun, uPole);
  if (!uHasRing || abs(dp) < 1e-5) return 0.;
  float t = -dot(p, uPole) / dp;
  if (t <= 0.) return 0.;
  float r = length(p + t * uSun);
  if (r < uRingR.x || r > uRingR.y) return 0.;
  return texture(uRing, vec2((r - uRingR.x) / (uRingR.y - uRingR.x), .5)).a;
}

void main() {
  vec3 d = normalize(vRay);
  vec3 oxd = uL * vec3(-d.y, d.x, 0.);                  // o × d, o = (0, 0, L)
  vec3 dp = S(d);
  float dl = length(dp);
  vec3 dh = dp / dl;
  vec3 m = (1. + uK) * Sinv(oxd) / dl;                  // o' × d̂' in the stretched frame, where the globe is round
  float h2 = dot(m, m);
  vec4 globe = vec4(0.);
  float globeDepth = 1e30;
  vec3 pS = cross(dh, m) - sqrt(max(1. - h2, 0.)) * dh;  // where the ray meets the globe (stretched frame)
  vec3 p = Sinv(pS);                                    // and in the view frame
  if (h2 < 1. && dot(p, d) > uL * d.z) {                // (and in front of the camera)
    globeDepth = dot(p, d);
    vec2 uv = mapAt(pS);
    vec3 n = normalize(S(pS)), n0 = n, bp = uBody * pS;
    float pix, k = magnified(bp, pix);
    vec3 col = uDetail == 4 && k > 0. ? bandDetail(uv, bp, pix, k, 6., .55) : uDetail == 6 && k > 0. ? bandDetail(uv, bp, pix, k, 1.6, .18)
      : uDetail > 0 ? sharpMap(uv, k) : texture(uMap, uv).rgb;
    if (uDetail == 1 && k > 0.) col = earthTerrain(col, bp, pix, k);
    if (uDetail == 2) n = craterNormal(n, bp, pix, k, dot(col, vec3(.3, .59, .11)));
    if (uDetail == 3) n = hillNormal(craterNormal(n, bp, pix, k, .3), bp, pix, k);   // Mars: hills, and a few craters as on the Moon's seas
    float mu = max(dot(n, -d), 0.);
    if (uMode == 1) {
      // A warm white with a little of the map's granulation, darker towards the limb as it looks.
      float l = dot(col, vec3(.3, .59, .11));
      col = vec3(1., .86, .56) * (1. + .3 * (l - .5)) * (.55 + .5 * pow(mu, .45)) * 1.15;
      if (uDetail == 5) col *= granulation(bp, pix);
    } else if (uMode == 0) {
      float mu0 = dot(n, uSun);
      float light = uDusty ? 2. * max(mu0, 0.) / (max(mu0, 0.) + mu + 1e-4) : max(mu0, 0.) * 1.1 + .05 * smoothstep(-.1, .1, mu0);
      // Night falls with the body's own surface, not a crater wall's: past the terminator the rest of the globe shades it.
      light *= smoothstep(-.06, .08, mu0) * smoothstep(-.04, .03, dot(n0, uSun));
      light *= 1. - .85 * ringShadow(p);
      col = max(col * light, col * uAmbient + .14 * pow(1. - mu, 4.));   // (a faint rim, so a night side still shows)
      if (uHasNight) {
        col += nightLights(uv, uBody * pS) * vec3(1., .85, .6) * (1. - smoothstep(-.12, .05, mu0));
      }
      if (uHasClouds) {
        // White where the Sun lights them, a dim grey-blue on the night side, so the night's clouds still show.
        float a = cloudAt(uv, uBody * pS);
        float day = max(mu0, 0.) * 1.05 + .04 * smoothstep(-.1, .1, mu0);
        vec3 cloud = max(vec3(.96, .97, 1.) * day * smoothstep(-.06, .08, mu0), vec3(.15, .17, .23) + .1 * pow(1. - mu, 3.));
        col = mix(col, cloud, a * .92);
      }
    }
    // Soft at the limb: cover by how far inside it the pixel is.
    float cover = clamp((1. - h2) / max(fwidth(h2), 1e-6), 0., 1.);
    globe = vec4(col * cover, cover);
  }
  outColor = globe;
  if (uHasRing) {
    float dn = dot(d, uPole);
    if (abs(dn) > 1e-6 && -uL * uPole.z / dn > 0.) {
      vec3 x = cross(uPole, oxd) / dn;                  // where the ray crosses the rings' plane
      float r = length(x);
      if (r > uRingR.x && r < uRingR.y) {
        vec4 ring = texture(uRing, vec2((r - uRingR.x) / (uRingR.y - uRingR.x), .5));
        // In the globe's shadow? (A ray from there towards the Sun meets the globe.)
        vec3 o2 = S(x), d2 = S(uSun);
        float a = dot(d2, d2), b = dot(o2, d2), c = dot(o2, o2) - 1.;
        bool shadow = b < 0. && b * b - a * c > 0.;
        float lit = dot(uSun, uPole) * dot(-d, uPole) > 0. ? 1. : .35;   // the side the Sun lights, or seen through
        vec3 rc = ring.rgb * 1.6 * lit * (shadow ? .06 : 1.);
        if (uMode == 2) rc = ring.rgb;
        vec4 rp = vec4(rc * ring.a, ring.a);
        outColor = dot(x, d) < globeDepth ? rp + globe * (1. - rp.a) : globe + rp * (1. - globe.a);
      }
    }
  }
}`;

class GlobeRenderer {
  constructor() {
    this.canvas = document.createElement("canvas");
    this.canvas.width = this.canvas.height = 1;
    const gl = this.gl = this.canvas.getContext("webgl2", { alpha: true, premultipliedAlpha: true, antialias: false });
    this.textures = new Map();
    this.clouds = new Map();
    this.listeners = [];
    if (!gl) return;
    const sh = (type, src) => {
      const s = gl.createShader(type); gl.shaderSource(s, src); gl.compileShader(s);
      if (!gl.getShaderParameter(s, gl.COMPILE_STATUS)) throw new Error(gl.getShaderInfoLog(s));
      return s;
    };
    const prog = this.prog = gl.createProgram();
    gl.attachShader(prog, sh(gl.VERTEX_SHADER, VERT)); gl.attachShader(prog, sh(gl.FRAGMENT_SHADER, FRAG));
    gl.linkProgram(prog);
    if (!gl.getProgramParameter(prog, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(prog));
    this.u = {};
    for (const n of ["uL", "uPole", "uK", "uBody", "uSun", "uMode", "uAmbient", "uDusty", "uMap", "uHasNight", "uDetail", "uNight", "uHasRing", "uRing", "uRingR", "uHasClouds", "uCloudA", "uCloudB", "uCloudMix", "uCloudGrid"])
      this.u[n] = gl.getUniformLocation(prog, n);
    this.buf = gl.createBuffer();
    this.aPos = gl.getAttribLocation(prog, "aPos"); this.aRay = gl.getAttribLocation(prog, "aRay");
    this.canvas.addEventListener("webglcontextlost", e => { e.preventDefault(); this.lost = true; });
  }

  get ok() { return !!this.gl && !this.lost; }

  /** Calls fn when a map arrives, so a view can draw again with it. */
  onLoad(fn) { this.listeners.push(fn); }

  /**
   * A texture for the Earth's cloud cover (one byte a point, w × h), kept under `key`; `bytes` the first time,
   * after which it is reused. Returns null if there is none under that key.
   */
  cloudTexture(key, w, h, bytes) {
    let t = this.clouds.get(key);
    if (t || !bytes || !this.ok) return t || null;
    const gl = this.gl;
    t = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, t);
    gl.pixelStorei(gl.UNPACK_ALIGNMENT, 1);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.R8, w, h, 0, gl.RED, gl.UNSIGNED_BYTE, bytes);
    gl.pixelStorei(gl.UNPACK_ALIGNMENT, 4);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.REPEAT);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
    this.clouds.set(key, t);
    // Keep the last dozen or so: the time slider spans eight or nine steps.
    if (this.clouds.size > 14) { const [k, old] = this.clouds.entries().next().value; gl.deleteTexture(old); this.clouds.delete(k); }
    return t;
  }

  /** The texture for a file, loading it the first time; null until it has loaded. */
  texture(file) {
    let t = this.textures.get(file);
    if (!t) {
      t = { tex: null };
      this.textures.set(file, t);
      const img = new Image();
      img.onload = () => {
        const gl = this.gl, tex = gl.createTexture();
        gl.bindTexture(gl.TEXTURE_2D, tex);
        gl.pixelStorei(gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL, false);
        gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, img);
        gl.generateMipmap(gl.TEXTURE_2D);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR_MIPMAP_LINEAR);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, file.includes("ring") ? gl.CLAMP_TO_EDGE : gl.REPEAT);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
        const aniso = gl.getExtension("EXT_texture_filter_anisotropic");
        if (aniso) gl.texParameterf(gl.TEXTURE_2D, aniso.TEXTURE_MAX_ANISOTROPY_EXT, 4);
        t.tex = tex;
        for (const fn of this.listeners) fn();
      };
      img.src = Globes.base + file;
    }
    return t.tex;
  }

  /**
   * Draws the body `name` (centre c, equatorial radius r, in the camera's world units) onto ctx as the
   * camera sees it. cam: { pos, right, up, fwd, f, cx, cy } as the views' cameras (screen y down); ctx's
   * transform is a plain scale from those pixels to the canvas's.
   * opts: toWorld (a vector in the equator's frame to the camera's world), ms (the time, for how far it has
   * turned), sun (towards the Sun from the body, world; null for the Sun), gmst (the Earth's turn, to match
   * the view's coastlines), ambient (how much of the night side shows), mode ("lit", "shine" or "flat").
   * Returns { x, y, r } (its centre and radius on screen) or null if it can't.
   */
  draw(ctx, cam, c, r, name, opts) {
    const b = BODIES[name];
    if (!b || !this.ok) return null;
    const map = this.texture(b.map), night = b.night ? this.texture(b.night) : null, ring = b.ring ? this.texture("saturn-ring.png") : null;
    if (!map || (b.night && !night) || (b.ring && !ring)) return null;

    const toCam = sub(cam.pos, c), D = len(toCam);
    if (D <= r * 1.0001) return null;
    const Z = mul(toCam, 1 / D);
    const X = unit(sub(cam.right, mul(Z, dot(cam.right, Z)))), Y = cross(Z, X);
    const view = v => [dot(v, X), dot(v, Y), dot(v, Z)];

    // On screen: the outline of a sphere round all of it (the rings too), as the camera projects it.
    const q = projectPoint(cam, c);
    if (!q) return null;
    const extent = b.ring ? b.ring[1] * 1.02 : 1.02, R = r * extent;
    const tr = ctx.getTransform().a || 1, W = ctx.canvas.width, H = ctx.canvas.height;
    let x0, y0, x1, y1;
    if (D <= R * 1.05) { x0 = 0; y0 = 0; x1 = W / tr; y1 = H / tr; }
    else {
      const sc = add(c, mul(Z, R * R / D)), rs = R * Math.sqrt(1 - R * R / (D * D));
      x0 = y0 = Infinity; x1 = y1 = -Infinity;
      for (let i = 0; i < 24; i++) {
        const a = i / 24 * Math.PI * 2, p = projectPoint(cam, add(sc, add(mul(X, rs * Math.cos(a) * 1.05), mul(Y, rs * Math.sin(a) * 1.05))));
        if (!p) { x0 = 0; y0 = 0; x1 = W / tr; y1 = H / tr; break; }
        x0 = Math.min(x0, p[0]); x1 = Math.max(x1, p[0]); y0 = Math.min(y0, p[1]); y1 = Math.max(y1, p[1]);
      }
    }
    const screenR = r * cam.f / Math.max(dot(sub(c, cam.pos), cam.fwd), 1e-9);
    if (screenR < 1.5) return null;
    // Whole device pixels, inside the canvas.
    const X0 = Math.max(0, Math.floor(x0 * tr)), Y0 = Math.max(0, Math.floor(y0 * tr));
    const X1 = Math.min(W, Math.ceil(x1 * tr)), Y1 = Math.min(H, Math.ceil(y1 * tr));
    const bw = X1 - X0, bh = Y1 - Y0;
    if (bw <= 0 || bh <= 0) return { x: q[0], y: q[1], r: screenR };

    const gl = this.gl, cv = this.canvas;
    if (cv.width < bw || cv.height < bh) { cv.width = Math.max(cv.width, bw); cv.height = Math.max(cv.height, bh); }
    // The rays through the box's corners (in the view frame); they interpolate exactly across it.
    const ray = (sx, sy) => view(add(cam.fwd, add(mul(cam.right, (sx / tr - cam.cx) / cam.f), mul(cam.up, (cam.cy - sy / tr) / cam.f))));
    const corners = [[-1, -1, X0, Y1], [1, -1, X1, Y1], [-1, 1, X0, Y0], [1, 1, X1, Y0]];
    const data = new Float32Array(corners.flatMap(([px, py, sx, sy]) => [px, py, ...ray(sx, sy)]));

    gl.viewport(0, 0, bw, bh);
    gl.disable(gl.SCISSOR_TEST);
    gl.clearColor(0, 0, 0, 0); gl.clear(gl.COLOR_BUFFER_BIT);
    gl.useProgram(this.prog);
    gl.bindBuffer(gl.ARRAY_BUFFER, this.buf);
    gl.bufferData(gl.ARRAY_BUFFER, data, gl.STREAM_DRAW);
    gl.enableVertexAttribArray(this.aPos); gl.vertexAttribPointer(this.aPos, 2, gl.FLOAT, false, 20, 0);
    gl.enableVertexAttribArray(this.aRay); gl.vertexAttribPointer(this.aRay, 3, gl.FLOAT, false, 20, 8);

    const toWorld = opts.toWorld || (v => v), axes = bodyAxes(name, opts.ms ?? Date.now(), opts.gmst).map(a => view(toWorld(a)));
    const u = this.u, flat = b.flat || 0;
    gl.uniform1f(u.uL, D / r);
    gl.uniform3fv(u.uPole, axes[2]);
    gl.uniform1f(u.uK, 1 / (1 - flat) - 1);
    // uBody takes view -> body: its rows are the body's axes. WebGL fills column by column, so transpose.
    gl.uniformMatrix3fv(u.uBody, false, [axes[0][0], axes[1][0], axes[2][0], axes[0][1], axes[1][1], axes[2][1], axes[0][2], axes[1][2], axes[2][2]]);
    const mode = opts.mode === "flat" ? 2 : b.glow || opts.mode === "shine" ? 1 : 0;
    gl.uniform3fv(u.uSun, opts.sun ? unit(view(opts.sun)) : [0, 0, 1]);
    gl.uniform1i(u.uMode, opts.sun || mode !== 0 ? mode : 2);
    gl.uniform1f(u.uAmbient, opts.ambient ?? .06);
    gl.uniform1i(u.uDusty, b.dusty ? 1 : 0);
    gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, map); gl.uniform1i(u.uMap, 0);
    gl.uniform1i(u.uHasNight, night && opts.lights !== false ? 1 : 0);
    gl.uniform1i(u.uDetail, DETAIL[name] || 0);
    gl.activeTexture(gl.TEXTURE1); gl.bindTexture(gl.TEXTURE_2D, night || map); gl.uniform1i(u.uNight, 1);
    gl.uniform1i(u.uHasRing, ring ? 1 : 0);
    gl.activeTexture(gl.TEXTURE2); gl.bindTexture(gl.TEXTURE_2D, ring || map); gl.uniform1i(u.uRing, 2);
    gl.uniform2fv(u.uRingR, b.ring || [0, 0]);
    // The Earth's clouds: opts.clouds = { a, b (cloud textures' keys), mix, w, h }.
    const cl = opts.clouds, ca = cl && this.clouds.get(cl.a), cb = cl && (this.clouds.get(cl.b) || ca);
    gl.uniform1i(u.uHasClouds, ca ? 1 : 0);
    gl.activeTexture(gl.TEXTURE3); gl.bindTexture(gl.TEXTURE_2D, ca || map); gl.uniform1i(u.uCloudA, 3);
    gl.activeTexture(gl.TEXTURE4); gl.bindTexture(gl.TEXTURE_2D, cb || map); gl.uniform1i(u.uCloudB, 4);
    gl.uniform1f(u.uCloudMix, ca && cb !== ca ? cl.mix : 0);
    gl.uniform2fv(u.uCloudGrid, cl ? [cl.w, cl.h] : [1, 1]);
    gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);

    ctx.save();
    ctx.setTransform(1, 0, 0, 1, 0, 0);
    ctx.drawImage(cv, 0, cv.height - bh, bw, bh, X0, Y0, bw, bh);
    ctx.restore();
    return { x: q[0], y: q[1], r: screenR };
  }
}

function projectPoint(cam, p) {
  const d = sub(p, cam.pos), z = dot(d, cam.fwd);
  return z <= 1e-12 * len(d) ? null : [cam.cx + cam.f * dot(d, cam.right) / z, cam.cy - cam.f * dot(d, cam.up) / z];
}

/**
 * The named places (PLACES) on the body `name` that face the camera, as many as its size on screen allows, given as
 * for GlobeRenderer.draw (cam, c, r, name, and opts' toWorld, ms, gmst and sun; opts.hidden(p), if given, leaves out
 * a point p of the world that something else covers). Needs no WebGL. Returns [{ name, x, y, rank, lit, band }].
 */
function places(cam, c, r, name, opts = {}) {
  const list = PLACES[name], b = BODIES[name];
  if (!list || !b) return [];
  const screenR = r * cam.f / Math.max(dot(sub(c, cam.pos), cam.fwd), 1e-9);
  const minR = name === "Earth" ? EARTH_PLACE_RADIUS : PLACE_RADIUS;
  if (screenR < minR[1]) return [];
  const toWorld = opts.toWorld || (v => v), [X, Y, Z] = bodyAxes(name, opts.ms ?? Date.now(), opts.gmst).map(toWorld);
  const squash = 1 - (b.flat || 0), toCam = sub(cam.pos, c);
  const midLon = Math.atan2(dot(toCam, Y), dot(toCam, X)) / D2R;  // where a band is named: facing the camera
  const out = [];
  for (const [label, lat, lon0, rank] of list) {
    if (screenR < minR[rank]) continue;
    const lon = lon0 ?? midLon, cl = Math.cos(lat * D2R);
    const n = add(add(mul(X, cl * Math.cos(lon * D2R)), mul(Y, cl * Math.sin(lon * D2R))), mul(Z, Math.sin(lat * D2R)));
    const p = add(c, mul(add(add(mul(X, dot(n, X)), mul(Y, dot(n, Y))), mul(Z, dot(n, Z) * squash)), r));
    // Facing the camera, and not so near the limb that the names would pile up there.
    if (dot(n, unit(sub(cam.pos, p))) < .15 || (opts.hidden && opts.hidden(p))) continue;
    const q = projectPoint(cam, p);
    if (!q) continue;
    out.push({ name: label, x: q[0], y: q[1], rank, lit: !opts.sun || dot(n, opts.sun) > 0, band: lon0 == null });
  }
  return out;
}

/**
 * Marks the named places on a globe just drawn (arguments as for places()): a dot on ctx for each, and its name pushed
 * onto `labels` in the views' form ({ text, x, y, offset, color, size, priority }). Cities in gold, other places in
 * pale blue; those on the night side dimmed, save the Earth's cities, lit up there.
 */
function markPlaces(ctx, cam, c, r, name, opts, labels) {
  const city = name === "Earth";
  for (const p of places(cam, c, r, name, opts)) {
    const a = p.lit || city ? 1 : .5, rgb = city ? "255,212,120" : "160,215,255";
    if (!p.band) {
      ctx.beginPath(); ctx.arc(p.x, p.y, p.rank === 1 ? 2.6 : 2, 0, Math.PI * 2);
      ctx.fillStyle = `rgba(${rgb},${.95 * a})`; ctx.fill();
      ctx.strokeStyle = `rgba(0,0,0,${.6 * a})`; ctx.lineWidth = 1; ctx.stroke();
    }
    labels.push({ text: p.name, x: p.x, y: p.y, offset: p.band ? 0 : 5, color: `rgba(${rgb},${a})`,
      size: p.rank === 1 ? 11.5 : 10.5, priority: 14 - p.rank * 3 }); // under the bodies' own names
  }
}

let renderer = null;
const Globes = {
  /** Where the maps are: the page's assets/textures/. */
  base: "assets/textures/",
  bodies: BODIES,
  bodyAxes,
  places,
  markPlaces,
  renderer() {
    if (renderer === null) {
      try { renderer = new GlobeRenderer(); } catch (e) { console.warn("Globes:", e); renderer = false; }
    }
    return renderer || null;
  },
  /** See GlobeRenderer.draw. */
  draw(ctx, cam, c, r, name, opts = {}) {
    const g = Globes.renderer();
    return g ? g.draw(ctx, cam, c, r, name, opts) : null;
  },
  onLoad(fn) { const g = Globes.renderer(); if (g) g.onLoad(fn); },
  /** See GlobeRenderer.cloudTexture: true once there is a texture under `key`. */
  cloudTexture(key, w, h, bytes) { const g = Globes.renderer(); return !!(g && g.cloudTexture(key, w, h, bytes)); },
};
window.Globes = Globes;
})();
