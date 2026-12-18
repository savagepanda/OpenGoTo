# Planetary video in OpenGoTo

## Context
You want to image Jupiter and Saturn without switching to SharpCap. Planets need **lucky imaging**:
record video at 30–60 fps with 5–20 ms exposures for 1–2 minutes, keep the sharpest few percent of
the frames, align them on the planet's disc, average them and sharpen. The deep-sky plan
(`camera-live-stacking.md`) can't do this: ASCOM delivers one still frame at a time (a few fps at
best through a bridge driver), and its aligner needs stars.

The first camera is a cheap USB eyepiece camera (FIBONAX Nova8M: probably an IMX678-class 1/1.8"
sensor, 3840×2160, 2.0 µm pixels, MJPG/YUY2 only, 60 fps at 1080p over USB 2). It is a standard USB
video (UVC) camera, so OpenGoTo can read its video stream directly, the way any webcam app does. On
the C8 at 2032 mm that is about 0.20″/px, close to right for planets without a Barlow.

Constraints found:
- Same as the deep-sky plan: no new packages, single-file self-contained publish for linux-arm64/x64,
  osx-arm64 and win-x64, CI on Windows and Linux. Native video APIs are reached with hand-written
  `[LibraryImport]` and `[GeneratedComInterface]` interop (source-generated, so it stays
  trim/single-file friendly). `OpenGoTo.Core` needs `AllowUnsafeBlocks` for that.
- Windows-only and Linux-only code is guarded with `OperatingSystem.IsWindows()` /
  `IsLinux()`, as `AscomMount` and `Transports` already do. macOS gets "not supported yet".
- The server can run as a Windows service or a systemd service:
  - On Linux the service user must be in the `video` group to open `/dev/video*`. Map the
    permission error to a clear message, as `Transports` does for serial ports and `dialout`.
  - Under a Windows service (session 0), check whether Windows' camera privacy setting blocks
    Media Foundation. If it does, say so in the error and in the help ("run OpenGoTo as an app for
    planetary video, or allow desktop apps to use the camera").
- One app at a time owns a UVC camera. The deep-sky path for this camera goes through FIBONAX's
  ASCOM bridge, which opens the same device, so the two modes can't be connected at once.
- `SolarSystem.Compute` gives `DistanceAu` for each planet, so the planet's apparent diameter is known.
- This plan **builds on `camera-live-stacking.md`**. It needs that plan's `JpegEncoder` and `FitsWriter`
  from step 2, and the Camera page, `CameraApi`, `DeskCamera` and motion
  handling from steps 4–5. Do it after that plan, or move those pieces forward first.
- ZWO cameras such as the ASI585MC aren't UVC. Planetary video with them needs ZWO's SDK: since added
  as `ZwoSource` (raw 8-bit video through ASICamera2, loaded from ZWO's ASCOM driver on Windows or
  libASICamera2 on Linux, not shipped), with RAW8 Bayer and mono formats debayered in `VideoPixels`.

## Design

### 1. Video capture: `src/OpenGoTo.Core/Camera/Video/` (new)
- `IVideoSource : IAsyncDisposable`:
  - `Description`, `Modes` (`VideoMode`: W, H, `VideoFormat` (Mjpg, Yuy2, Nv12), fps)
  - `Controls` (`VideoControls`: exposure range in ms, gain range, whether auto exposure, auto gain
    and auto white balance can be turned off)
  - `StartAsync(mode)`, `StopAsync()`, `SetExposure(ms)`, `SetGain(value)`
  - `FrameArrived` gives a `VideoFrame` (payload bytes from a pool, format, W, H, sequence number,
    UTC timestamp). The source never blocks on its consumer: if processing falls behind, frames are
    dropped and counted.
  - `ConnectionLost`
  - Starting a source turns off auto exposure, auto gain and auto white balance where the camera
    allows it, because changing brightness between frames ruins frame grading.
- `VideoDevices.List()`: devices with a stable id (symbolic link on Windows, `/dev/v4l/by-id/...` on
  Linux), so the setting survives replugging into another port.
- `MediaFoundationSource` (Windows):
  - `MFStartup`, `MFEnumDeviceSources` with the video-capture source type, then `IMFSourceReader`
    on its own thread, reading with `ReadSample` in a loop.
  - Pick the camera's **native** media type, so MJPG arrives compressed and Media Foundation does no
    decoding.
  - Exposure and gain through `IAMCameraControl` / `IAMVideoProcAmp`, queried from the media source.
    Exposure there is in log2 seconds: map ms to the nearest step and report the real value back.
- `V4l2Source` (Linux):
  - `open`, `VIDIOC_QUERYCAP`, `VIDIOC_ENUM_FMT` / `ENUM_FRAMESIZES` / `ENUM_FRAMEINTERVALS`,
    `VIDIOC_S_FMT`, `VIDIOC_S_PARM` for fps, `VIDIOC_REQBUFS` with 4 mmap buffers, `VIDIOC_QBUF`,
    `VIDIOC_STREAMON`, then `poll` + `VIDIOC_DQBUF` on its own thread.
  - Controls with `VIDIOC_S_CTRL`: `V4L2_CID_EXPOSURE_AUTO` = manual, `V4L2_CID_EXPOSURE_ABSOLUTE`
    (100 µs units), `V4L2_CID_GAIN`, `V4L2_CID_AUTO_WHITE_BALANCE` off.
  - Struct layouts and ioctl numbers are for 64-bit Linux only (both publish targets are 64-bit).
    A test pins the struct sizes, because a wrong size gives a wrong ioctl number and an `EINVAL`
    that is hard to trace.
- `SimulatedVideoSource`: renders a planet for tests and for trying the feature without a camera.
  - Jupiter as a limb-darkened oblate disc with belts and a moon or two; Saturn with rings; size from
    the planet's real apparent diameter and the effective focal length.
  - Seeing: each frame gets a random shift (tip/tilt) and a random blur, with a few sharp frames among
    many soft ones, plus shot noise. The sharpness of each frame is known, so tests can check grading.
  - Emits MJPG through `JpegEncoder`, so the decoder is exercised end to end, at a `TimeScale`-able
    fps.

### 2. Decoding: `src/OpenGoTo.Core/Imaging/`
- `JpegDecoder`: baseline only, which is all UVC cameras send.
  - Huffman decoding, 4:2:2 and 4:2:0 chroma, restart markers.
  - Many UVC MJPG frames leave out the Huffman tables (the "AVI1" MJPEG convention): use the
    standard tables when a frame has no DHT.
  - `DecodeRegion(bytes, rect)`: the Huffman pass runs over the whole frame, because baseline JPEG
    can't skip, but the IDCT and colour conversion run only for blocks inside `rect`. Grading and
    stacking need only the box around the planet, which is most of the saving on a Pi.
  - A fast path that decodes only the luma DC coefficients gives a 1/8-scale grey thumbnail, used to
    find the disc in a 4K frame cheaply.
- `Yuy2` / `Nv12` to RGB conversion, for the same rect.

### 3. Planetary processing: `src/OpenGoTo.Core/Imaging/Planetary/` (new)
- `DiscFinder`: on the 1/8-scale thumbnail, threshold at background + half the range to the peak,
  take the largest blob, and give its centroid and radius in full-resolution pixels. A frame with no
  disc, or a disc touching the edge, is skipped and counted (clouds, drift).
- `FrameGrader`: on the crop around the disc, the mean squared Laplacian over the disc,
  divided by the disc's mean brightness, so thin cloud doesn't score as "sharp".
- `BestFrames`: a min-heap of the best N crops seen so far, so the clip never has to be held in
  memory. N = keep % × expected frames, capped by a memory budget (256 MB by default). A crop is a
  square of about 1.5× the disc diameter, stored as 8-bit RGB; Jupiter at 0.2″/px is about 340 px
  square, roughly 350 KB, so the budget holds about 750 frames.
- `Fft2D`: radix-2 complex FFT, sizes 64–1024, for phase correlation. Hand-written, about 150 lines.
- `PlanetStacker`, run when the recording ends:
  - Reference: the best 10 frames, aligned on their disc centroids and averaged.
  - Each kept frame: phase correlation against the reference (Hann-windowed), with a parabolic fit
    at the peak for sub-pixel shift; frames whose correlation peak is weak are dropped.
  - Shift with bicubic interpolation and average in float.
  - Field rotation is ignored: on an alt-az mount it is at most about 0.4° over 90 s, under a pixel at
    Jupiter's edge. That limits clips to about 2 minutes, which planet rotation already does.
- `Dispersion`: aligns R and B to G on the stack by phase correlation. This corrects the colour
  fringing a planet low in the sky shows, cheaply.
- `WaveletSharpen`: à trous B3-spline wavelets with 6 layers, a gain per layer and a noise threshold
  on the finest layer, like RegiStax. The page shows one "Sharpen" slider plus "Fine / Medium /
  Coarse" detail controls. Changing them re-renders the stack without recapturing.
- `PngWriter`: 16-bit RGB PNG with `ZLibStream` (in .NET, no package), for the saved result.
- `SerWriter` (optional "Save the clip" setting): SER v3 (178-byte header, ColorID 100 = RGB, 8 bits,
  frames, then the UTC timestamp trailer), of the cropped box, not the full frame. 90 s at 60 fps of a
  340 px box is about 1.9 GB, so the page shows the size before you record. It is for anyone who
  wants to run AutoStakkert as well.

### 4. Session: `TelescopeSession.Camera.cs` (extends the deep-sky partial)
- A camera **mode** on the Camera page: Deep sky (stacking) or Planets (video). Switching mode stops
  and disconnects the other mode's camera first.
- Settings, appended in `AppSettings.cs`:
  - `VideoDevice` (stable id), `VideoMode` (W×H, format, fps), `VideoExposureMs` (10),
    `VideoGain`
  - `PlanetClipSec` (60), `PlanetKeepPercent` (15), `PlanetMemoryMb` (256), `PlanetSaveClip`
    (false), `CorrectDispersion` (true)
  - `SharpenAmount`, `SharpenFine`, `SharpenMedium`, `SharpenCoarse`
- `[RelayCommand]`s: `StartVideo`, `StopVideo`, `RecordPlanet`, `CancelRecording`, `SavePlanet`.
- Pipeline on the thread pool, as in the deep-sky plan, with stats posted back with `_context.Post`:
  - **Always**: keep the latest raw frame for the live view, find the disc on 1 frame in 4, and
    report fps achieved, frames dropped, the disc's peak brightness (%) and its diameter in px.
  - **While recording**: decode the region of every frame, grade it, and offer it to `BestFrames`.
    Progress and "frames graded / kept" go to the page. At the end, stack, correct dispersion,
    sharpen, encode JPEG, and keep the linear stack for re-sharpening.
- Image scale check: the session knows which planet is selected and its apparent diameter
  (`SolarSystem.Compute` → `DistanceAu`; add `SolarSystem.ApparentDiameterArcsec`). From the measured
  disc diameter it works out the real ″/px. If that is much coarser than the sensor and focal length
  predict, the camera mode is **scaling the picture down instead of cropping**, and the page says
  "This mode shrinks the picture by about ×N: use a larger resolution." That catches the main
  unknown about cheap UVC cameras without needing a spec.
- Motion: a recording is cancelled (with a log line) if the mount slews; the live view keeps going.
  The disc may drift while recording (alt-az tracking); the crop follows the disc, so drift only
  matters if the disc reaches the frame edge.

### 5. Server
- `CameraApi` additions:
  - `GET camera/live`: an MJPEG stream (`multipart/x-mixed-replace`), which an `<img>` shows with no
    script. MJPG frames are passed through untouched; YUY2/NV12 frames are converted and encoded with
    `JpegEncoder`. Capped at 15 fps, one frame in flight per client, so a slow phone gets fewer
    frames instead of building a backlog. Needs the key like `camera/frame`.
  - `GET camera/live?crop=1`: the same, cropped to a box around the disc, for a zoomed view at full
    resolution without sending 4K frames.
  - `GET camera/video-devices`: devices and their modes.
  - `GET camera/planet` (latest result, JPEG) and `GET camera/planet.png` (16-bit).
  - Declare return types (ASP0016).
- `DeskCamera` gains a `Video` part: mode, device, live fps, dropped frames, peak %, disc diameter
  (px), measured ″/px and the scaling warning, recording progress, frames graded/kept, `PlanetSeq`,
  and the clip size estimate.

### 6. Page
- Camera page: a "Deep sky / Planets" switch at the top.
- Planets view:
  - live view (`<img src="…/camera/live">`) with a 1× / zoomed toggle (the zoomed one uses
    `crop=1`), and a full-screen button
  - device and mode pickers, exposure (ms) and gain sliders, and a "Peak 74%" readout with a hint to
    aim for 60–80%
  - fps achieved, with a warning when it is well below the mode's fps (exposure longer than the
    frame interval, or USB too slow)
  - Record button with clip length (30 / 60 / 90 / 120 s) and keep %, then a progress bar
  - the result, with the sharpen controls and Save (PNG)
- The demo: `S.camera.video` may be missing; show "Needs the server".

### 7. Docs
Help article section "Planets" under the camera article:
- what lucky imaging is, in two sentences
- setup: no reducer, let the C8 cool 30–60 min, check collimation on a star, image the planet when
  it is highest
- settings: 5–15 ms, gain up until peak is 60–80%, clip length by planet (Jupiter 60–90 s on a C8
  because it rotates fast; Saturn and Mars up to 3 min)
- if the scaling warning shows, pick a larger mode
- Linux `video` group and the Windows service camera note
- saving the clip as SER for AutoStakkert

README: extend the Camera bullet with "and planetary video (lucky imaging) from USB video cameras".

## Order of work (each its own commit)
1. `JpegDecoder` (with the missing-DHT case, `DecodeRegion` and the DC thumbnail), `Yuy2`/`Nv12`
   conversion, and `SimulatedVideoSource`, with tests.
2. Planetary processing: `DiscFinder`, `FrameGrader`, `BestFrames`, `Fft2D`, `PlanetStacker`,
   `Dispersion`, `WaveletSharpen`, `PngWriter`, `SerWriter`, with tests on simulated clips.
3. `IVideoSource`, `VideoDevices` and `V4l2Source`. Linux first, because it is the Pi path and has the
   simpler API.
4. `MediaFoundationSource`.
5. Session: the mode switch, settings, the pipeline, the scale check and motion handling.
6. Server endpoints, the Planets view and the demo guard.
7. Help and README.

## Tests (xUnit, `tests/OpenGoTo.Tests`)
- **Decoding:**
  - `JpegDecoder` round trip against `JpegEncoder` at 4:2:0 and 4:2:2, to within a small error.
  - A frame with its DHT removed decodes the same with the standard tables.
  - `DecodeRegion` equals the same rect cut from a full decode; the DC thumbnail equals an 8×8 block
    average to within rounding.
  - YUY2 and NV12 conversion of known colours.
- **Planetary:**
  - `DiscFinder` finds a simulated disc's centre to within 0.5 px and its radius to within 2%, and
    skips frames with the disc at the edge or missing.
  - `FrameGrader` ranks simulated frames in the order of their known blur.
  - `BestFrames` keeps exactly the top N of a shuffled stream and stays under its memory budget.
  - `Fft2D` matches a direct DFT on small sizes; phase correlation recovers a known shift (7.3, −2.6)
    to within 0.1 px.
  - `PlanetStacker` on a simulated clip is sharper (higher grade) than its best single frame, and
    noise falls with the frames kept.
  - `Dispersion` removes a known R/B offset.
  - `PngWriter` output has valid chunks and CRCs and reads back with the right size and depth;
    `SerWriter` header fields, frame count and trailer are right.
- **Capture:**
  - V4L2 struct sizes and ioctl numbers equal the kernel's 64-bit values.
  - `SimulatedVideoSource` drops frames instead of blocking when the consumer is slow.
- **Session:** with `SimulatedVideoSource`, a recording grades frames, produces a result and bumps
  `PlanetSeq`; a slew cancels it; a simulated "scaled" mode raises the scaling warning.
- **Server:** `camera/live` needs the key and answers `multipart/x-mixed-replace` with JPEG parts;
  `camera/planet` returns `image/jpeg` after a recording.

## Verification
- `dotnet build OpenGoTo.slnx -c Release` and `dotnet test tests/OpenGoTo.Tests -c Release`.
- Run the server and open the page in the browser pane:
  1. Choose Planets with the simulated video source and select Jupiter.
  2. The live view runs and the peak, fps and disc readouts update.
  3. Record 30 s: the progress bar runs, then a sharper result appears; the sharpen sliders change
     it without recording again.
  4. Save the PNG and, with "Save the clip" on, a SER; check both open (Siril reads both).
  5. Slew during a recording: it is cancelled.
- Check the demo build (`tools/demo/build.py`) still runs and the demo page loads.
- Real hardware:
  1. Plug the FIBONAX in on Windows and on the Pi. Check the modes it lists, that auto exposure
     really turns off, and the fps it really reaches in MJPG and YUY2.
  2. Indoors on a distant target, compare a 1080p mode with 4K: the scale check shows whether the
     smaller mode crops or shrinks.
  3. Jupiter on a steady night, compared with the same clip saved as SER and run through
     AutoStakkert + RegiStax.
  4. On the Pi, check CPU use at 60 fps with the crop decode. If it can't keep up, grade every
     second frame and say so on the page.

## Later (not in this plan)
- Multi-point alignment (local shifts per tile, like AutoStakkert's alignment points), for large
  steady discs and the Moon.
- Lunar and solar-disc mosaics.
- Derotation (WinJUPOS-style) for clips longer than Jupiter's rotation allows.
- Nudging the mount to keep the planet centred during a recording, from the disc position.
- ZWO's SDK for planetary video with ZWO cameras; macOS capture through AVFoundation; an `ffmpeg`
  source as a fallback for unusual cameras.
- Using `V4l2Source`/`MediaFoundationSource` as a deep-sky `ICamera` too, when the camera allows
  exposures of a second or more. That would make the FIBONAX work for live stacking on the Pi, where
  its ASCOM driver can't run.
