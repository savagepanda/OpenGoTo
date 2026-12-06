# Camera + live stacking in OpenGoTo

## Context
You want to see what the telescope sees, on screen, including faint galaxies from a light-polluted
site (planned camera: ZWO ASI585MC on the C8 Evolution, alt-az). That means **live stacking (EAA)**:
take short exposures, line each frame up with the stack (correcting **shift and field rotation**,
since the mount is alt-az), average them, remove the light-pollution gradient, stretch, and show the
result in the browser page. Agreed scope: **ASCOM/Alpaca cameras + a simulated camera** in the first
version (no native vendor SDK). The server box (Windows laptop or Pi) isn't decided, so nothing may be
Windows-only except the ASCOM COM driver route, which already is.

Constraints found:
- No image library in the repo. Self-contained single-file publish for linux-arm64/x64, osx-arm64 and
  win-x64; CI on Windows + Linux. → Everything is hand-written C#, no new packages (keeps
  THIRD_PARTY_NOTICES unchanged).
- `DarkSky/CameraSkyMeter.cs` already does background/noise estimation and star finding
  (`Picture`, `FindSpots`), a least-squares similarity fit (`FitSimilarity`) and a nearest-point grid
  (`PointGrid`), but all private. Reuse them rather than write new ones.
- The session runs on one `SessionContext` thread. State reaches the page as JSON over SSE
  (`DeskApi.StreamAsync`), and anything big is fetched separately with a "seq" counter (like `LogSeq`).
- There is no "GoTo finished" event. Motion is visible as `IsSlewing` and `_movingAxes`.
- Not every ASCOM camera sends a raw mosaic. Cheap eyepiece cameras whose ASCOM driver sits on top of
  their USB video (UVC) output, such as the FIBONAX Nova8M considered as a cheap first test camera,
  send frames that are already in colour (`SensorType.Color`, `ImageArray` as int[x, y, 3]). These
  are usually 8-bit (MaxADU 255) and already processed by the camera (gamma, noise reduction, maybe
  JPEG). The pipeline must take these too.

## Design

### 1. Shared imaging code: `src/OpenGoTo.Core/Imaging/` (new)
Move these out of `CameraSkyMeter` and make them `public`/`internal`. `CameraSkyMeter` then calls the
shared copies, and its existing tests must stay green.
- `StarSpots`: background and noise per 32 px block (median/MAD), plus spot finding, from `Picture`
  and `FindSpots`.
- `Similarity.Fit` (from `FitSimilarity`) and `PointGrid`.

New code in the same folder:
- `RgbImage` (float planes R, G, B, plus W and H) and `RawFrame` (ushort[], W, H, a `PixelLayout`,
  `BayerPattern`, MaxAdu, start time (UTC), exposure, gain, bin). `PixelLayout` is `Mosaic` (one
  plane with a Bayer pattern), `Mono` (one plane) or `Rgb` (three planes, one after another: colour
  done by the camera).
- `Debayer.SuperPixel`: each 2×2 cell becomes one RGB pixel. This halves the resolution, which is
  right at 1280–2032 mm: 2.9 µm pixels become about 0.93″/px with the reducer. `Rgb` frames skip
  debayering.
- `SoftBin.Average(image, n)`: n×n mean, for n = 2, 3 or 4, dropping the right/bottom edge pixels
  that don't fill a block. The bin setting is the size of one output pixel in sensor pixels, and the
  pipeline reaches it like this:
  - `Mosaic`: bin 2 = `SuperPixel`; bin 4 = `SuperPixel`, then `SoftBin` 2. Bins 1 and 3 aren't
    offered, because they would need a real debayer.
  - `Mono`: the camera's own binning when `MaxBinX` allows it, otherwise `SoftBin`.
  - `Rgb`: always `SoftBin`, at 1–4. UVC-bridge drivers rarely bin, and when they do it is often a
    resize. This is what makes small-pixel cameras usable on a C8: 2.0 µm pixels at 2032 mm are
    0.20″/px, far finer than the seeing, so bin 3–4 gives a cleaner image and less work per frame.
- All pixel values are scaled by the frame's MaxAdu to 0..1 on entry, so 8-bit and 16-bit cameras
  share one set of thresholds (star finding, rejection, stretch).
- `DarkLibrary`: master dark = per-pixel median of N frames, keyed by sensor size, layout, exposure,
  gain and bin, saved as FITS in `<rig>/camera-darks/`. With no dark, hot pixels are removed instead (a
  pixel more than kσ above its same-colour neighbours is replaced; for `Rgb` frames, within each
  plane). The help article says darks help less on `Rgb` cameras, because their own processing
  changes the dark signal from frame to frame.
- `FrameAligner`: finds stars on the green channel and keeps the brightest ~40. It matches them to the
  reference frame with triangle invariants (which don't change with rotation) and voting, then refines
  with `PointGrid` + `Similarity.Fit` and outlier rejection. A frame is rejected if it has fewer than
  6 matches, a scale more than 1% from 1, or a residual over 1.5 px.
- `Warp`: bilinear resampling into the reference frame's pixel grid, plus a coverage weight, because
  rotated frames leave the corners uncovered.
- `LiveStack`: per-pixel running mean/variance (Welford) and weight. From frame 5 on, samples more
  than κσ from the mean are rejected, which removes satellites, planes and hot pixels. Provides
  `Add`, `Reset`, `Snapshot` and stats (frames, rejected, total exposure, star count, median FWHM).
- `Background`: a tile grid with stars masked out, fitted per channel with a degree-1 to degree-3 2D
  polynomial and subtracted. Also neutralises the background colour and white-balances on the stars.
- `Stretch`: an automatic midtones stretch. The black point is at median − c·MAD, and the midtone
  value is chosen so the background sits at a target level. Channels can be stretched linked or
  separately. The user controls brightness (target background), black clip and saturation.
- `JpegEncoder`: baseline JPEG, 4:2:0, standard Huffman tables, adjustable quality. About 250 lines;
  1920×1080 comes out around 300 KB.
- `FitsWriter`: writes 32-bit float FITS (NAXIS3 = 3 for colour) of the linear stack. Header:
  EXPTIME, DATE-OBS, OBJECT, RA, DEC, FOCALLEN, XPIXSZ (the effective pixel size × bin, so a
  pixel-size override reaches Siril's plate solver too), STACKCNT. Padded to
  2880-byte blocks. Saved to `<rig>/camera-stacks/` for Siril.

### 2. Cameras: `src/OpenGoTo.Core/Camera/` (new)
- `ICamera : IAsyncDisposable`:
  - `Description`, `Info` (`CameraInfo`: W, H, pixel µm (null if the driver doesn't say),
    `PixelLayout`, `BayerPattern`, MaxAdu, gain range/default, max hardware bin, exposure range)
  - `ConnectAsync`
  - `ExposeAsync(seconds, gain, hardwareBin, ct) → RawFrame`. This starts the exposure, waits for the
    image, reads it, and aborts if cancelled. The session passes a hardware bin only when it is
    using the camera's own binning (see `SoftBin`); otherwise it passes 1.
  - `ConnectionLost`
- `AscomCamera`, modelled on `Mount/AscomMount.cs`:
  - `ForDriver(progId)` uses `ASCOM.Com.DriverAccess.Camera`. `ForAlpaca(host, port, device)` uses
    `AlpacaCamera`.
  - `InstalledDrivers()` and `DiscoverAlpacaAsync()` for `DeviceTypes.Camera`.
  - Pull the private nested `DriverThread` out of `AscomMount` into a shared internal
    `Mount/AscomDriverThread.cs` that both classes use. `Translate` (the exception mapping) moves
    with it.
  - Read `SensorType` (with `BayerOffsetX/Y`) and `MaxADU` at connect time and map them to
    `PixelLayout` + `BayerPattern`: `Monochrome` → `Mono`; `RGGB` → `Mosaic`; `Color` → `Rgb`.
    Refuse the other types (CMYG and the like) with a clear message.
  - Convert `ImageArray` to row-major ushort: int[x, y] for `Mono`/`Mosaic`, int[x, y, 3] for `Rgb`.
    A `Mosaic` camera with `Color` set as its type would show up as a 2-D array, so check the
    array's rank rather than trust `SensorType` alone.
  - Read `ExposureMin`/`ExposureMax` and clamp the exposure setting to them. The page shows the
    limit, because some UVC-bridge drivers stop well short of what they advertise.
  - For Alpaca, use the library's ImageBytes transfer if it offers it. Check this when implementing,
    because 8 MP as JSON is far too slow.
- `SimulatedCamera`: renders frames for wherever the session says the scope points.
  - Inputs: pointing (RA/Dec of date) and UTC from the session, the effective focal length, and the
    site. For an alt-az mount, the field rotates by the parallactic angle (add
    `Transforms.ParallacticAngleDeg`). An equatorial mount gives no rotation.
  - Content:
    - stars from `StarField.All` (V ≤ 6.5) plus deterministic faint stars down to about V 15, seeded
      by a hash of the sky cell, so the same field always looks the same
    - galaxies and nebulae from `ObjectCatalog` as elliptical glows sized by `SizeArcmin` and `Mag`
    - sky background with a gradient, shot and read noise, hot pixels, a slight drift, and an RGGB
      mosaic
  - Defaults to an IMX585-like sensor (3840×2160, 2.9 µm). A `TimeScale` setting lets tests run fast.
  - With no mount connected, it points at the selected object, or at a default field.
- `Simulation/AlpacaCameraSimulator`: a tiny loopback Alpaca camera (64×48, JSON ImageArray). It is
  used only to test `AscomCamera`'s protocol path, in the same style as `AlpacaSimulator`. It has a
  RGGB mode and an 8-bit `Color` mode (int[x, y, 3], MaxADU 255, short `ExposureMax`).
- `Optics/SensorField.cs`: field width/height in degrees and ″/px from `CameraInfo`, the effective
  pixel size, the bin, and focal length × reducer. Uses `EyepieceView.FieldText` to format the field
  size. The effective pixel size is `CameraPixelSizeUm` when it is set, otherwise the driver's value.
  If neither exists, it shows "Set the pixel size" in place of the field, and the sky view draws no
  camera frame.

### 3. Session: `src/OpenGoTo.Core/Session/TelescopeSession.Camera.cs` (new partial)
- Settings, added in `AppSettings.cs`: `CameraConnection` (a new `CameraKind`: None, Simulator,
  AscomDriver, Alpaca; numbered, append-only), the driver ProgID, the Alpaca host/port/device,
  `CameraExposureSec` (5), `CameraGain`, `CameraBin` (2; clamped on connect to a bin the camera's
  layout allows), `CameraPixelSizeUm` (0 = use the driver's value; reset to 0 when a different camera
  is chosen), `ReducerFactor` (1.0), `RejectOutliers`, `RemoveGradient`, `StretchBrightness`,
  `StretchBlackClip`, `StretchSaturation` and `ResetStackOnSlew` (true).
- `[RelayCommand]`s: `ConnectCamera`, `DisconnectCamera`, `StartStacking`, `PauseStacking`,
  `ResetStack`, `SaveStack` and `TakeDarks`. `TakeDarks` asks you to cover the telescope through the
  existing `IUserPrompt`.
- The capture loop runs on the thread pool, not the session thread. The next exposure runs while the
  previous frame is processed, through a channel of capacity 1.
  - Steps: dark subtraction → debayer → align → stack → background → stretch → JPEG. The result is
    kept as `LatestFrameJpeg`.
  - Stats and `CameraFrameSeq` go back to the session with `_context.Post`. The SSE then pushes, and
    the page fetches the new image.
  - Changing the stretch settings re-renders the current stack without waiting for a new frame.
- Motion handling:
  - Implement `partial void OnIsSlewingChanged` and watch `_movingAxes`.
  - Frames whose exposure overlapped motion are dropped. When motion ends, the stack resets if
    `ResetStackOnSlew` is on, after a 1 s settle.
  - Three alignment failures in a row also reset the stack, with the log line "The view changed:
    starting a new stack." This catches moves made from the hand controller.
- `ShutdownAsync` and `CleanupMountAsync` leave the camera alone. The camera can run without the
  mount, and the rig's `DisposeAsync` stops it.

### 4. Server
- `src/OpenGoTo.Server/CameraApi.cs`, attached in `DeskApi.Map` next to `MoversApi.Map(desk)`:
  - `GET camera/frame` returns the latest JPEG (`Results.File(bytes, "image/jpeg")`), or 404.
  - `GET camera/devices` lists ASCOM camera drivers and Alpaca cameras found on the network.
  - `GET camera/stack.fits` downloads the current stack.
  - Declare return types to avoid ASP0016.
- `DeskModels.cs`: a new `DeskCamera` record added to `DeskState`, filled in `DeskApi.Build`:
  - whether it's connected, plus the description and kind
  - `State` ("Exposing 5 s", "Paused while the telescope moves", …)
  - `FrameSeq`, frames, rejected, total exposure, star count, FWHM (″)
  - the field text ("0.50° × 0.28°, 0.93″/px") and field size in degrees, for the sky overlay
  - whether a dark exists, the last error, and the current settings
  - the camera's exposure range, and whether it sends raw or camera-processed colour
  - the bins this camera allows, the driver's pixel size (or none), and the effective pixel size
- Add the new keys to `DeskApi.Setters` and the new commands to `DeskApi.Commands`.

### 5. Page (`src/OpenGoTo.Server/Pages`)
- `desk.html`: a new `data-page="camera"` page and a **Camera** header button next to Tonight. It
  contains:
  - the image, with a full-screen button
  - a status line (frames, total exposure, FWHM, field)
  - Start, Pause, Reset, Save (FITS) and Take darks buttons
  - exposure, gain and bin controls (the bin list shows only the bins the camera allows, each with
    its ″/px, so it's easy to pick one near a third of the seeing), plus stretch sliders and a
    "Remove light-pollution glow" checkbox
  - connection settings: kind, device list, Connect, reducer, and a "Pixel size (µm)" box that shows
    the driver's value as its placeholder, for drivers that report a wrong or missing size
- A new `camera.js` (embedded automatically) holds the page's code:
  - on a new `S.camera.frameSeq`, fetch `api/desk/camera/frame?k=…&seq=…`
  - add an entry to `showPage`'s per-page loader table, and `helpArticles.camera = "camera"`
- `sky.js`: while the camera is connected, draw the camera frame around the telescope's aim. The
  corners are offset in alt/az, because a camera fixed to an alt-az tube keeps its horizon
  orientation, then drawn with `sceneAltAz` + `curve`. Add a View-menu option "Camera frame".
- Demo: add `camera.js` to `tools/demo/build.py`'s copy list. The code must cope with `S.camera` being
  missing, and the demo shows "Needs the server".

### 6. Docs
- Add a help article `id="camera"` in `docs/help/index.html` covering: connecting the camera; taking
  darks; the reducer; exposure guidance for alt-az mounts (4–15 s); light pollution (no strong filter
  for galaxies; use a UV/IR-cut filter); saving FITS for Siril; and what to expect from cheap
  eyepiece cameras that send finished 8-bit colour (they stack, but the result is noisier and darks
  help less); choosing a bin (aim for about a third of the seeing, e.g. 0.7–1″/px); and when to
  set the pixel size by hand (look up the sensor; the driver's value may be a placeholder).
  `HelpTests` checks the links.
- In `README.md`: a **Camera (live stacking)** bullet under What it does, `Camera/` and `Imaging/` in
  Project layout, and "simulator only" in Status.

## Order of work (each its own commit)
1. Extract `StarSpots`, `Similarity` and `PointGrid` into `Imaging/`. `CameraSkyMeter` uses them, and
   its tests stay green.
2. Add the pipeline pieces (debayer, darks, aligner, warp, stack, background, stretch, JPEG, FITS),
   with unit tests.
3. Add `ICamera`, `SimulatedCamera`, `AscomCamera`, the shared driver thread and
   `AlpacaCameraSimulator`, with tests.
4. Add the session partial, settings and motion handling.
5. Add `CameraApi`, the Camera page, the sky frame overlay and the demo guard.
6. Write the help article and README updates.

## Tests (xUnit, `tests/OpenGoTo.Tests`)
- **Imaging:**
  - `SuperPixel` on a known mosaic.
  - `SoftBin.Average` at 2, 3 and 4 on a known image, including odd sizes that leave edge pixels
    over; and bin 4 on a mosaic equals `SuperPixel` followed by `SoftBin` 2.
  - `SensorField` uses `CameraPixelSizeUm` over the driver's value, and reports "Set the pixel
    size" when neither exists. `FitsWriter`'s XPIXSZ follows the override × bin.
  - `FrameAligner` recovers a known rotation (0.7°) and shift (12.3, −5.1 px) to within 0.1 px, on
    frames from a shared synthetic renderer (moved out of `CameraSkyMeterTests.Render`).
  - Stack noise falls roughly as 1/√N.
  - Outlier rejection erases a synthetic satellite trail.
  - `Background` removes a linear gradient.
  - `Stretch` puts the median at the target level.
  - `FitsWriter` blocks and header are correct.
  - `JpegEncoder` writes valid markers and the right dimensions.
- **Camera:**
  - `SimulatedCamera` is deterministic for a given pointing, and its rotation follows the parallactic
    angle.
  - `AscomCamera` round trip against `AlpacaCameraSimulator`, including image orientation, in both
    the RGGB and the 8-bit `Color` modes. The `Color` frame arrives as `Rgb` with the right plane
    order, and the exposure setting is clamped to `ExposureMax`.
  - An 8-bit `Rgb` frame and the 16-bit mosaic of the same synthetic field align and stack to the
    same shift and rotation.
- **Session:** with `SimulatorAux` and a fast `SimulatedCamera`, the stack grows, then resets after a
  GoTo.
- **Server** (`ServerEndpointTests` style): `camera/frame` needs the key, and returns `image/jpeg`
  after a frame.
- The existing `CameraSkyMeterTests` and `HelpTests` still pass.

## Verification
- `dotnet build OpenGoTo.slnx -c Release` and `dotnet test tests/OpenGoTo.Tests -c Release`.
- Run the server and open the page in the browser pane:
  1. Connect the SimulatorAux mount and the simulated camera.
  2. GoTo M51: frames should stack, and the noise and stats should improve.
  3. Slew: the stack should reset after the move.
  4. The sky view should show the camera frame.
  5. Save a FITS and check its header.
- Check the demo build (`tools/demo/build.py`) still runs and the demo page loads.
- Real hardware later: first a cheap `Color` camera (the FIBONAX Nova8M through its ASCOM driver)
  on bright targets, to prove the real-camera path. Check it in N.I.N.A. first: that it connects
  through ASCOM and takes 10–15 s exposures. Then the ASI585MC through ZWO's ASCOM driver on Windows,
  for image quality.

## Later (not in this plan)
Plate solving from the camera to sync the mount; ZWO's native SDK for USB on the Pi; a camera view on
the phone page; "fits the camera frame?" advice in the object card; focuser support; pan and zoom on
the image; saving raw frames.
