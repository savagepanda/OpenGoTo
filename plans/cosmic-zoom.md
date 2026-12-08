# Zooming out: the telescope's beam seen from Earth orbit, the solar system, the galaxy and beyond

## Context
The Sky view puts you in a field behind the telescope, looking up. You want to keep zooming out past
that: to the Earth, the solar system, the stars around the Sun, the Milky Way and the galaxies
beyond it, and see the telescope's beam from outside at each step. Then you can see where the
telescope points from far away: that Jupiter is out past the asteroid belt, that M13 is above the
galaxy's disc, that the light from M31 left 2.5 million years ago.

The beam ties the levels together. The mount points along one direction (RA/Dec). Every level draws
that same ray, from where the telescope is at that scale, and shows more of what lies around it.

Constraints found:
- `sky.js` is hand-written WebGL and 2D canvas, with no libraries. The new views are written the
  same way, with no packages.
- The wheel zoom in `sky.js` stops at a 120° field of view (`sky.js:1292`). That is where zooming out
  would leave the field.
- `/sky/bodies` (`SkyData.Bodies`) sends only RA/Dec, magnitude and phase. `SolarSystem.cs` already
  works out heliocentric ecliptic positions (`PlanetHeliocentric`, `Sun`, `MoonGeocentric`), but
  they are private. Their low precision (about an arcminute) is plenty here.
- `/sky/movers` sends satellites as alt/az paths seen from the site. `Sgp4.Propagate` gives the
  position in km, which the Earth view needs.
- **The catalogue has no distances.** `catalog.csv` is `Id;Name;Kind;RaHours;DecDeg;Mag;Const;
  Aliases;SizeArcmin`. The raw Bright Star Catalogue download (`data/raw/bsc_full`) has only HR,
  Name, RA, Dec and Vmag, and OpenNGC has no distances. `ObjectInfo.DistanceFromParallax` already has
  the rule for when a parallax is good enough (over 0.2 mas, error under 20%); the catalogue build
  uses the same rule.
- `/sky/catalog` rows are positional arrays (`[id, name, kind, ra, dec, mag, messier, starName]`). New
  fields go on the end so nothing that reads them by index breaks.
- The demo (`docs/demo`) gets `sky.js` copied by `tools/demo/build.py` and its data recorded by
  `tools/demo/record.py`. Any new endpoint needs a recording, or the demo shows nothing.
- Data licences: Hipparcos is free to use with credit. Distances taken from the literature are facts,
  credited in `THIRD_PARTY_NOTICES.md`. Don't add anything non-commercial beyond the light-pollution
  atlas that is already there.
- The phone remote isn't part of this plan (see Later).

## Design

### 1. The levels
| Level | Centre | Units | Shows | Range |
|---|---|---|---|---|
| Field | The telescope | m | The current Sky view, unchanged | — |
| Earth | Earth's centre | Earth radii | Globe with coastlines and day/night, the site pinned on it, satellites on their orbits | 1–30 R⊕ |
| Solar system | The Sun | AU | Sun, planets on their orbits, the Moon around the Earth | 0.5–60 AU |
| Stars | The Sun | light-years | Naked-eye stars in 3D, the constellation figures in 3D | 5–2,000 ly |
| Milky Way | The galactic centre | thousand ly | The galaxy's disc, bar and arms; clusters and nebulae; globular clusters in the halo | 1–150 kly |
| Galaxies | The Milky Way | million ly | The Magellanic Clouds, the Local Group, nearby groups, the Virgo cluster | 0.1–100 Mly |

At every level:
- **The telescope's beam** (orange, yellow while slewing, as in `sky.js`) leaves from where the
  telescope is: the site on the globe, the Earth, or the Sun when the Earth is too small to see. It
  ends at the target when its distance is known. Otherwise it runs to the edge of the view, dashed
  past the last thing it could reach, labelled "distance unknown".
- **The telescope's field of view** goes around the beam: what the eyepiece or camera takes in, from
  the telescope out to the target (§3).
- **The selected object** gets the green dashed line, as in the Sky view.
- **Light-travel time** labels the beam's end: "1.3 light-seconds", "43 light-minutes",
  "2.5 million years ago".
- **The time slider** drives everything: the Earth turns under a beam that stays on its star (which
  is what tracking does), and the planets move along their orbits.
- **Sizes are exaggerated** by default: bodies get a minimum size on screen, and the Moon's orbit is
  drawn larger. A "True scale" toggle turns that off, which is a lesson of its own.

### 2. Frames and the beam's direction (`cosmos.js`, mirrored in Core for tests)
- The beam's direction is the inverse of the horizon matrix `sky.js` already builds (`matrix(ms)`):
  alt/az → equatorial of date, precessed back to J2000.
- Each level rotates that one J2000 vector into its own frame, all fixed rotations:
  - Earth: equatorial of date, turned by GMST so the globe spins with the time slider.
  - Solar system: ecliptic (obliquity 23.4393°).
  - Stars: equatorial J2000, with the celestial pole up, so the stars sit where the sky shows them.
  - Milky Way: galactic (the IAU J2000 matrix: north galactic pole at RA 192.85948°, Dec 27.12825°;
    the north celestial pole at l = 122.93192°). The Sun is 26,700 ly from the centre.
  - Galaxies: supergalactic (de Vaucouleurs: pole at l = 47.37°, b = 6.32°; zero point at
    l = 137.37°, b = 0°).
- Core gets `Transforms.ToGalactic`, `ToSupergalactic` and `ToEcliptic`, with tests (§ Tests), and
  `cosmos.js` copies them, as `sky.js` already copies `Transforms`.

### 3. The telescope's field of view
The field is under 2° wide, so its cone is a thin line at every level. The interesting part is what
falls inside it, and how wide it is at the target's distance.
- **Which field:**
  - With a camera connected, its frame (`widthDeg` × `heightDeg`, which `sky.js` already gets through
    `setCameraFrame`). It is a rectangle, square to alt/az on an alt-az mount.
  - Otherwise the eyepiece in use, a circle of `EyepieceView.TrueFieldDeg`. Nothing records which
    eyepiece is in yet. Add an **Eyepiece in use** choice: a drop-down of the eyepieces from Settings
    on the telescope panel, and on the object card next to the suggestion, with a **Use this** button.
    It defaults to the suggested eyepiece, or the widest one with nothing selected, and is
    remembered (`AppSettings.EyepieceInUse`, the eyepiece's label).
  - With no eyepieces set up and no camera, there is no field to draw; the beam stays a line.
- **Field level:** the Sky view draws the eyepiece circle around where the telescope points, as it
  already draws the camera frame (`drawCameraFrame`), with the eyepiece's name and power next to it.
  The View menu's "Camera frame" check becomes **Field of view** and covers both.
- **Other levels:**
  - The cone, drawn faintly from the telescope along the beam. With True scale off, it is widened to
    a minimum few pixels on screen so it can be seen, and the label says the angle.
  - **The field's footprint at the target:** its circle or rectangle across the beam at the
    target's distance, at its true width (2 · d · tan(field / 2)). It is labelled: "Your field at
    M31's distance: 44,000 light-years across". The target is drawn at its real size next to it (from
    `SizeArcmin` and its distance), so you can see whether the field takes in the whole galaxy or
    only its core. With no target distance, the footprint follows the camera's depth along the beam.
  - **What is in the field:** stars, clusters and galaxies inside the cone are highlighted and listed
    ("In the eyepiece now: Vega 25 ly · a field star 1,200 ly · M57 2,300 ly"). At the Stars level
    this shows that stars side by side in the eyepiece are at very different distances. At the Earth
    level, a satellite being followed lights up while it is inside the cone.
- The field's maths (footprint width; whether a direction is inside a circle or a rotated rectangle)
  goes in Core as `FieldOfView`, with tests, and is copied into `cosmos.js`.

### 4. Data
- **Stars:** `tools/build_catalog.py` adds `DistLy` and `BV` (colour) columns.
  - Download the Bright Star Catalogue again (VizieR V/50) with its HD and B−V columns.
  - Take parallaxes from the Hipparcos new reduction (van Leeuwen 2007, VizieR I/311). Match its stars
    to the catalogue through the HIP↔HD table of the original Hipparcos catalogue (I/239 `hip_main`).
  - A star gets a distance only by the `DistanceFromParallax` rule. Of the 8,400 stars, most within
    about 1,500 ly qualify.
  - The constellation figures are RA/Dec points. Each point matches the catalogue star within 0.1°,
    which gives it a distance, so the figures can be drawn in 3D.
- **Deep sky:** a new hand-curated `data/distances.csv` (`Id;DistLy;Source`), tracked in git (unlike
  `data/raw/`), for the Messier and Caldwell objects (about 210). Sources: Harris (2010 edition) for
  globular clusters, Cantat-Gaudin et al. 2020 for open clusters, NED-D or the Tip of the Red Giant
  Branch for galaxies, the literature for nebulae. `build_catalog.py` merges it into `DistLy`.
- **Coastlines:** Natural Earth 1:110m coastlines (public domain), simplified into
  `src/OpenGoTo.Core/Data/coastlines.txt` (a few tens of KB) by a new `tools/build_coastlines.py`.
- `ObjectCatalog` reads the new columns, and `FixedObject` gains `DistanceLy` and `ColorIndex`
  (both nullable). `/sky/catalog` rows get `distLy` and `bv` on the end (indices 8 and 9).
- `THIRD_PARTY_NOTICES.md`: Hipparcos, Natural Earth, and the distance sources.

### 5. Server (`SkyData.cs`, `MoversApi.cs`)
- `SolarSystem.Heliocentric(body, utc)`: public, J2000 ecliptic XYZ in AU for the planets and the
  Earth (the negated Sun vector), plus the Moon's geocentric vector.
- `GET /sky/system?utc=`: those positions, plus each planet's orbit as a 180-point polyline. The
  orbits are worked out from the elements at `utc` and cached for a day.
- `GET /sky/orbits`: for each satellite in the current list, its position (km, true equator of date)
  every 30 s over one orbit from now. That is about 200 points for the ISS, and a few hundred KB for
  the whole list. Asked for only when the Earth level opens.

### 6. Page: `src/OpenGoTo.Server/Pages/cosmos.js` (new)
- A `Cosmos` class with its own WebGL canvas, over the sky and hidden while the level is Field. It
  takes the time, pointing, selection and night mode from the `Sky` instance, which gets small hooks
  for these rather than being restructured.
- **Getting there:**
  - **View → Zoom out into space** (`data-opt="cosmos"`, on by default) turns it on. With it off, the
    wheel stops at 120° as before and the breadcrumb is hidden.
  - Wheel out past 120° in the Sky view to go to the Earth level.
  - Inside, zooming out past a level's range cross-fades to the next level, and zooming in goes back
    down, as far as the field.
  - A breadcrumb at the top of the sky (Field › Earth › Solar system › Stars › Milky Way › Galaxies)
    jumps straight to a level. Esc goes back to Field (it still stops the mount too).
- **Camera:** an orbit camera. Drag to circle, wheel to change distance, double-click an object to
  centre on it, **Reset** to go back to the level's starting view (looking along the beam, a little
  above it).
- **Precision:** each level is its own scene in its own units, with positions relative to the
  camera's centre worked out in doubles before going into the GPU's float buffers. No scene spans
  more than about 10⁵, so a float's precision is enough.
- **Drawing:**
  - Spheres for the Earth and planets (a latitude/longitude mesh, lit by the Sun's direction).
  - Points for stars, coloured by B−V, and for the galaxy's particles: about 60,000, generated with
    the seeded `rng` from `sky.js`, a bar and four log-spiral arms with a 12° pitch.
  - Lines for orbits, figures, coastlines and the beam.
  - Labels on a 2D canvas on top, in the Sky view's colours and night-mode red.
- **Picking:** click an object to select it, which opens the same card with GoTo and Align as in the
  Sky view. Objects that are only directions, with no distance, can be picked on the beam's dashed
  part.
- **Star party:** other telescopes are at the same place on every level except Field, so their beams
  are drawn in their colours from the same point.

### 7. View menu and docs
- `desk.html`: in the View flyout, a **Zoom out into space** check (`data-opt="cosmos"`, on by
  default), a **Zoom out** button (goes to the Earth level) and a **True scale** check
  (`data-opt="trueScale"`). "Camera frame" becomes **Field of view** (§3); it keeps
  `data-opt="cameraFrame"` so saved view options still apply. Load `cosmos.js` after `sky.js`.
- `docs/help`: a "Zooming out" section, with a screenshot of each level.
- `README.md`: a line under Sky view.
- `tools/demo/record.py`: record `/sky/system` and `/sky/orbits`. `tools/demo/build.py`: copy
  `cosmos.js`.

## Order of work (each its own commit)
1. **Eyepiece in use** and the eyepiece circle in the Sky view, with `FieldOfView` in Core and its
   tests. This is useful on its own, before any of the zooming out.
2. Frames in Core (`ToEcliptic`, `ToGalactic`, `ToSupergalactic`) with tests.
3. `SolarSystem.Heliocentric` and `/sky/system`; `/sky/orbits`; tests.
4. Coastlines data and its build script.
5. `cosmos.js` skeleton: canvas, orbit camera, levels, cross-fade, breadcrumb, the beam and its field
   cone; the Earth level.
6. The Solar system level.
7. Star distances and colours in the catalogue; the Stars level with 3D figures, the field's footprint
   and what is in the field.
8. `data/distances.csv` for Messier and Caldwell objects; the Milky Way level.
9. The Galaxies level.
10. View menu options, demo recording, help, README, third-party notices.

The first six need no new catalogue data and are useful on their own: the eyepiece's field in the
sky, tracking, and the planets and satellites seen from outside. They can ship before the rest.

## Tests (xUnit, `tests/OpenGoTo.Tests`)
- **Frames:**
  - The north galactic pole goes to b = +90°. Sgr A* (RA 17h45m40s, Dec −29°00′28″) goes to l ≈ 359.94°,
    b ≈ −0.05°.
  - The supergalactic pole goes to SGB = +90°. `ToEcliptic` of the vernal equinox is λ = 0°.
  - Each rotation is orthonormal (its transpose undoes it).
- **Field of view:**
  - A 1° field is 43,600 ± 100 ly across at 2.5 Mly.
  - A direction 0.49° from the centre is inside a 1° circle, and one 0.51° away isn't.
  - A rotated rectangle's corners are inside it and points just past its edges are not.
  - `EyepieceInUse` falls back to the suggested eyepiece when its label is no longer among the
    eyepieces.
- **Solar system:**
  - `Heliocentric` gives the Earth at 0.983–1.017 AU.
  - For each planet, heliocentric planet minus heliocentric Earth, turned to equatorial, gives the same
    RA/Dec as `Compute` to within 1″.
  - The orbit polylines close on themselves.
- **Catalogue:**
  - New columns parse, and an empty value is null.
  - Sirius is 8.6 ± 0.1 ly, Vega 25 ± 0.5 ly, Polaris 430 ± 30 ly.
  - A star with a poor parallax has no distance. M31 is 2.5 ± 0.1 Mly; M13 is 22–26 kly.
- **Server:**
  - `/sky/system` has every body and orbit.
  - `/sky/orbits` for the simulated satellite list gives the ISS at 6,700–6,800 km from the Earth's
    centre.
  - `/sky/catalog` rows have 10 fields.

## Verification
- `dotnet build OpenGoTo.slnx -c Release` and `dotnet test tests/OpenGoTo.Tests -c Release`.
- Run the server with the simulated Evolution and open the page in the browser pane:
  1. Set up two eyepieces and pick one as in use: the Sky view draws its circle around the
     telescope's pointing, and switching eyepieces changes its size. Connect the simulated camera:
     the frame replaces the circle.
  2. Wheel out past 120°: the Earth level fades in, with the site on the right place on the globe and
     the beam leaving it where the telescope points.
  3. GoTo Vega, then drag the time slider: the Earth turns and the beam stays on Vega.
  4. Zoom out to the solar system and GoTo Jupiter: the beam ends at Jupiter, labelled in
     light-minutes. Check the planets against a planetarium for the same date.
  5. Stars level: Orion's figure, seen from the side, spreads out in depth. Select Betelgeuse: its
     card is the usual one. GoTo M57: the stars in the field are listed with their distances.
  6. Milky Way level: the beam to M13 leaves the disc. With the time slider, the beam towards
     Sagittarius passes near the galactic centre.
  7. Galaxies level: the beam to M31 is labelled 2.5 million years. The field's footprint is drawn
     across M31 at the right width for the eyepiece, and changes with the eyepiece.
  8. Turn on True scale, Night mode, and a second telescope (star party); zoom back to the field.
  9. Click a small or unknown-distance object on the dashed beam: it is selected.
- Check that the demo build (`tools/demo/build.py`) runs and the demo page loads every level.
- Check frame rate on a tablet and a phone-sized window (the browser does the drawing, not the
  server). If the galaxy's points are too slow, halve them below a frame-time budget.

## Later (not in this plan)
- Replace the hand-compiled `data/distances.csv` values with catalogue ones where a catalogue exists:
  Harris (VizieR VII/202) for the globular clusters, Cantat-Gaudin et al. 2020 (J/A+A/640/A1) for the
  open clusters, NED-D for the galaxies. The levels draw whatever DistLy holds, so only the build changes.
- The demo's catalogue was recorded before every naked-eye star was added, so its Stars level has only
  the ~290 bright stars; re-recording the whole demo brings in the rest.
- Zooming out on the phone remote.
- Distances for the rest of the NGC/IC galaxies, from redshift (the rough rule `ObjectInfo.Velocity`
  already uses), marked as rough.
- A sketch of the cosmic web and the edge of the observable universe past the Galaxies level,
  clearly labelled as an illustration.
- Right-click GoTo from these views.
- Stars moving with their proper motions along the time slider over thousands of years
  ("the Big Dipper in 50,000 years").
- Gaia DR3 distances for fainter stars at the Stars level.
