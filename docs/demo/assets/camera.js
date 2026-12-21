"use strict";
// The Camera page: deep sky (the live stack's picture, its buttons and settings, and which camera to use) and
// planets (the live video, recording, and the stacked, sharpened result), and daytime (the live video, set by itself).
// Uses desk.js's helpers ($, api, command, setValues, S...). Copes with S.camera missing (the demo has no server).

const cameraPage = (() => {
  let shownSeq = -1, devices = null, finding = false, binKey = "", driverKey = "", foundKey = "", otherOpened = false;
  let liveUrl = "", zoom = false, planetShown = -1, videoDevices = null, findingVideo = false, videoDeviceKey = "", videoModeKey = "";

  const frameUrl = seq => `api/desk/camera/frame?k=${encodeURIComponent(KEY)}&seq=${seq}`;
  const fitsUrl = () => `api/desk/camera/stack.fits?k=${encodeURIComponent(KEY)}`;
  const isOpen = () => openPage === "camera";
  const liveSrc = () => `api/desk/camera/live?k=${encodeURIComponent(KEY)}${zoom ? "&crop=1" : ""}`;
  const planetUrl = seq => `api/desk/camera/planet?k=${encodeURIComponent(KEY)}&seq=${seq}`;
  const pngUrl = () => `api/desk/camera/planet.png?k=${encodeURIComponent(KEY)}`;
  const pictureUrl = () => `api/desk/camera/picture.jpg?k=${encodeURIComponent(KEY)}`;

  function duration(sec) {
    sec = Math.round(sec);
    if (sec < 60) return sec + " s";
    if (sec < 3600) return Math.floor(sec / 60) + " min" + (sec % 60 ? " " + (sec % 60) + " s" : "");
    return Math.floor(sec / 3600) + " h " + String(Math.floor(sec % 3600 / 60)).padStart(2, "0") + " min";
  }

  function statusLine(c) {
    if (!c.connected) return c.state;
    const parts = [c.state];
    if (c.frames) parts.push(`${c.frames} frame${c.frames === 1 ? "" : "s"}, ${duration(c.totalExposureSec)}`);
    if (c.rejected) parts.push(`${c.rejected} left out`);
    if (c.stars) parts.push(`${c.stars} stars`);
    if (c.fwhmArcsec != null) parts.push(`stars ${c.fwhmArcsec.toFixed(1)}″ across`);
    parts.push(c.fieldText || "set the pixel size to see the field");
    return parts.join(" · ");
  }

  function fillSelect(sel, items, value) {
    sel.innerHTML = items.map(([v, text]) => `<option value="${esc(v)}">${esc(text)}</option>`).join("");
    sel.value = value;
  }

  // A number box whose spinner the mouse is holding down. The panel stands still until it is let go: a warning
  // coming or going above the box would move it under the mouse, and the held "up" would become "down".
  let held = null;
  document.addEventListener("pointerdown", e => {
    if (e.button === 0 && e.target instanceof HTMLInputElement && e.target.type === "number" && e.target.closest("#camOn")) held = e.target;
  }, true);
  const letGo = () => { if (held) { held = null; render(); } };
  window.addEventListener("pointerup", letGo, true);
  window.addEventListener("pointercancel", letGo, true);
  window.addEventListener("blur", letGo);

  function render() {
    if (held) return;
    const c = S && S.camera;
    sky.setCameraFrame(c && c.connected && c.fieldWidthDeg ? { widthDeg: c.fieldWidthDeg, heightDeg: c.fieldHeightDeg } : null);
    $("camOff").hidden = !!c;
    $("camOn").hidden = !c;
    // Planets and Daytime both show the video; Deep sky the stack.
    const v = c && c.video, day = !!v && c.mode === "Daytime", video = !!v && (c.mode === "Planets" || day);
    // The live video streams only while it is on screen.
    setLive(video && isOpen() && v.connected);
    if (!c || !isOpen()) return;
    renderCamera(c);
    $("camModeDeep").classList.toggle("on", !video);
    $("camModePlanets").classList.toggle("on", video && !day);
    $("camModeDay").classList.toggle("on", day);
    $("camModePlanets").hidden = !v;
    $("camModeDay").hidden = !v;
    $("camDeep").hidden = video;
    $("camPlanets").hidden = !video;
    if (video) { renderPlanets(c, v, day); return; }
    const st = c.settings, busy = c.stacking || c.takingDarks;

    // The picture: fetched again when the server has a new one.
    if (c.frameSeq !== shownSeq) {
      shownSeq = c.frameSeq;
      const noPicture = () => { $("camImg").hidden = true; $("camEmpty").hidden = false; };
      if (!c.hasPicture) noPicture();
      else {
        const img = new Image();
        img.onload = () => { $("camImg").src = img.src; $("camImg").hidden = false; $("camEmpty").hidden = true; };
        img.onerror = noPicture;
        img.src = frameUrl(c.frameSeq);
      }
    }
    setText("camEmpty", c.busy ? "Connecting the camera…" : !c.connected ? "No picture yet. Connect the camera above, then press Start."
      : c.stacking ? "Waiting for the first frame…" : "No picture yet. Press Start.");
    setText("camStatus", statusLine(c));
    $("camProblem").hidden = !c.problem;
    setText("camProblem", c.problem);

    $("camStart").disabled = !c.connected || busy;
    $("camPause").disabled = !busy;
    $("camReset").disabled = !c.frames;
    $("camSave").disabled = !c.frames;
    $("camDownload").classList.toggle("disabled", !c.frames);
    $("camDownload").href = c.frames ? fitsUrl() : "#";
    $("camDarks").disabled = !c.connected || busy;
    setText("camDarks", c.hasDark ? "Take darks again" : "Take darks");
    $("camDarks").title = c.hasDark ? "Darks for these settings are in use. Take them again if the night got much warmer or colder."
      : "No darks for this exposure, gain and bin yet: hot pixels are removed instead. Cover the telescope and take darks.";

    // Exposure
    setVal($("camExposure"), st.exposureSec);
    setText("camExposureNote", c.exposureMaxSec != null
      ? `seconds per frame (this camera: ${+c.exposureMinSec.toPrecision(2)}-${+c.exposureMaxSec.toPrecision(3)} s); 4-15 s on an alt-az mount`
      : "seconds per frame; 4-15 s on an alt-az mount");
    setVal($("camGain"), st.gain < 0 ? "" : st.gain);
    $("camGain").placeholder = c.gainDefault != null ? String(c.gainDefault) : "";
    setText("camGainNote", c.gainMax != null ? `${c.gainMin}-${c.gainMax}; blank for the camera's own (${c.gainDefault})` : "blank for the camera's own");
    const bins = c.bins.map(b => [b.bin, `${b.bin}×${b.bin}` + (b.arcsecPerPx != null ? ` (${b.arcsecPerPx.toFixed(2)}″/px)` : "")]);
    const key = JSON.stringify(bins);
    if (key !== binKey && document.activeElement !== $("camBin")) { binKey = key; fillSelect($("camBin"), bins, st.bin); }
    else setVal($("camBin"), st.bin);
    setCheck($("camReject"), st.rejectOutliers);
    setCheck($("camResetOnSlew"), st.resetOnSlew);

    // Picture
    setCheck($("camGradient"), st.removeGradient);
    setVal($("camBright"), st.stretchBrightness);
    setVal($("camBlack"), st.stretchBlackClip);
    setVal($("camSat"), st.stretchSaturation);

    // Field
    setVal($("camReducer"), st.reducer);
    setVal($("camPixel"), st.pixelSizeUm > 0 ? st.pixelSizeUm : "");
    $("camPixel").placeholder = c.driverPixelUm != null ? String(c.driverPixelUm) : c.connected ? "not given" : "";
    const pixelMissing = c.connected && c.driverPixelUm == null && !(st.pixelSizeUm > 0);
    setText("camPixelNote", pixelMissing
      ? "µm: the camera doesn't say. Look up the sensor (e.g. 2.9 for an IMX585) and enter it here."
      : "µm; only if the camera's is wrong");
    // The pixel size only matters when the camera doesn't give it (or one was typed in to fix it).
    document.querySelectorAll("#camOn .cam-pixel").forEach(el => el.classList.toggle("cam-hide", !pixelMissing && !(st.pixelSizeUm > 0)));
    setText("camLayout", !c.connected ? "" : c.cameraMadeColour
      ? `Colour made by the camera (${c.layout}). It stacks, but the picture is noisier than from a raw camera, and darks help less.`
      : `Sensor: ${c.layout}.`);
  }

  // --- the camera, for every mode ---

  function renderCamera(c) {
    const st = c.settings, busy = c.busy || c.stacking || c.takingDarks;
    setText("camDesc", c.busy ? "Connecting…" : c.on ? c.name : "");
    $("camConnect").disabled = busy || (c.video && c.video.recording);
    setText("camConnect", c.on ? "Reconnect" : "Connect camera");
    $("camDisconnect").disabled = !c.on || c.busy;
    $("camError").hidden = !c.error;
    setText("camError", c.error);

    // Connect finds it; the other kinds wait under "Other cameras" (open when one of them is chosen).
    const kind = c.kind === "None" ? "Auto" : c.kind;
    setVal($("camKind"), kind);
    if (kind !== "Auto" && !otherOpened) { otherOpened = true; $("camOther").open = true; }
    setText("camKindNote", kind === "Auto" ? "Connect looks for a ZWO camera, then an Alpaca camera on the network" : "");
    const ascom = kind === "AscomDriver", alpaca = kind === "Alpaca", usb = kind === "Video";
    document.querySelectorAll("#camOn .cam-ascom").forEach(el => el.classList.toggle("cam-hide", !ascom));
    document.querySelectorAll("#camOn .cam-alpaca").forEach(el => el.classList.toggle("cam-hide", !alpaca));
    document.querySelectorAll("#camOn .cam-video").forEach(el => el.classList.toggle("cam-hide", !usb));
    if ((ascom || alpaca) && !devices && !finding) findDevices();
    if (usb) renderVideoDevices(c.video);
    const drivers = (devices ? devices.ascom : []).map(d => [d.progId, d.name + (d.cantRun ? " (can't run here)" : "")]);
    if (st.ascomDriver && !drivers.some(d => d[0] === st.ascomDriver)) drivers.unshift([st.ascomDriver, st.ascomDriver]);
    if (!drivers.length) drivers.push(["", finding ? "Looking…" : "No ASCOM camera drivers found"]);
    const dk = JSON.stringify(drivers);
    if (dk !== driverKey) { driverKey = dk; fillSelect($("camDriver"), drivers, st.ascomDriver); }
    else setVal($("camDriver"), st.ascomDriver);
    setText("camAscomNote", !c.ascomAvailable ? "ASCOM drivers need Windows: use Alpaca" : devices && devices.ascomNote || "its Settings button is in the ASCOM chooser");
    const found = (devices ? devices.alpaca : []).map((a, i) => [i, `${a.name} (${a.host}:${a.port}, device ${a.device})`]);
    found.unshift(["", finding ? "Looking…" : found.length ? "Pick one…" : "None found: enter the address"]);
    const fk = JSON.stringify(found);
    if (fk !== foundKey) { foundKey = fk; fillSelect($("camFound"), found, ""); }
    $("camFind").disabled = finding;
    setVal($("camHost"), st.host);
    setVal($("camPort"), st.port);
    setVal($("camDevice"), st.device);
  }

  /** The USB video cameras, under Other cameras. */
  function renderVideoDevices(v) {
    if (!v) return;
    if (!videoDevices && !findingVideo) findVideoDevices();
    const devs = (videoDevices ? videoDevices.devices : []).map(d => [d.id, d.name]);
    if (v.device && !devs.some(d => d[0] === v.device)) devs.push([v.device, findingVideo ? "Looking…" : "Not plugged in: " + v.device]);
    if (!v.device) devs.unshift(["", findingVideo ? "Looking…" : "Choose…"]);
    const dk = JSON.stringify(devs);
    if (dk !== videoDeviceKey && document.activeElement !== $("vidDevice")) { videoDeviceKey = dk; fillSelect($("vidDevice"), devs, v.device); }
    else setVal($("vidDevice"), v.device);
    $("vidDevice").disabled = v.recording;
    $("vidFind").disabled = findingVideo;
  }

  // --- planets ---

  function setLive(on) {
    const url = on ? liveSrc() : "";
    if (url === liveUrl) return;
    liveUrl = url;
    // A new address ends the old stream (a blank picture when there is none to show).
    $("vidImg").src = url || "data:image/gif;base64,R0lGODlhAQABAAAAACw=";
  }

  // --- moving the telescope from the picture ---
  // Drag the live video: what is under the mouse goes where it is let go, and the telescope turns to make it so.
  // The picture follows the mouse until then. A double-click brings a spot to the middle. Escape lets go without moving.
  let canMove = false, pull = null;
  const vid = $("vidImg");
  vid.draggable = false;

  /** Camera pixels per pixel on screen (in full screen the picture may not fill its box). */
  function cameraPx() {
    const r = vid.getBoundingClientRect();
    return vid.naturalWidth && r.width && r.height ? Math.max(vid.naturalWidth / r.width, vid.naturalHeight / r.height) : 0;
  }

  function moveBy(dx, dy) {
    const k = cameraPx();
    if (!k || (!dx && !dy)) return;
    // An error shows in red; a note (the first move before aligning) as an ordinary message.
    api("desk/camera/move", { dx: dx * k, dy: dy * k }).then(r => { report(r); if (r && r.ok && r.message) toast(r.message); }).catch(fail);
  }

  function endPull(send) {
    if (!pull) return;
    const p = pull;
    pull = null;
    vid.style.transform = "";
    $("vidView").classList.remove("pulling");
    if (send && p.moved) moveBy(p.dx, p.dy);
  }

  vid.addEventListener("pointerdown", e => {
    if (!canMove || e.button !== 0) return;
    e.preventDefault();
    pull = { id: e.pointerId, x: e.clientX, y: e.clientY, dx: 0, dy: 0, moved: false };
    vid.setPointerCapture(e.pointerId);
  });
  vid.addEventListener("pointermove", e => {
    if (!pull || e.pointerId !== pull.id) return;
    pull.dx = e.clientX - pull.x;
    pull.dy = e.clientY - pull.y;
    if (!pull.moved && Math.hypot(pull.dx, pull.dy) < 5) return;
    pull.moved = true;
    $("vidView").classList.add("pulling");
    vid.style.transform = `translate(${pull.dx}px, ${pull.dy}px)`;
  });
  vid.addEventListener("pointerup", e => { if (pull && e.pointerId === pull.id) endPull(true); });
  vid.addEventListener("pointercancel", () => endPull(false));
  vid.addEventListener("lostpointercapture", () => endPull(false));
  document.addEventListener("keydown", e => { if (e.key === "Escape" && pull) { e.preventDefault(); endPull(false); } });
  vid.addEventListener("dblclick", e => {
    if (!canMove) return;
    const r = vid.getBoundingClientRect();
    moveBy(r.left + r.width / 2 - e.clientX, r.top + r.height / 2 - e.clientY);
  });

  function bytes(n) {
    return n >= 1e9 ? (n / 1e9).toFixed(1) + " GB" : Math.max(1, Math.round(n / 1e6)) + " MB";
  }

  function videoLine(v, day) {
    if (!v.connected) return v.state;
    const parts = [v.state, `${Math.round(v.fps)} fps` + (v.modeFps ? ` of ${Math.round(v.modeFps)}` : "")];
    if (day) {
      if (v.dayExposureMs != null) parts.push(`set by itself: ${exposureText(v.dayExposureMs)}` + (v.dayGain != null ? `, gain ${v.dayGain}` : ""));
      if (v.dropped) parts.push(`${v.dropped} dropped`);
      return parts.join(" · ");
    }
    if (v.recording) parts.push(`${v.graded} graded, ${v.kept} kept` + (v.skipped ? `, ${v.skipped} without the planet` : ""));
    if (v.discPx != null) parts.push(`${v.planet || "Planet"} ${Math.round(v.discPx)} px across`);
    else if (!v.recording) parts.push("no planet in view");
    if (v.peakPercent != null) parts.push(`Peak ${v.peakPercent}%`);
    if (v.arcsecPerPx != null) parts.push(`${v.arcsecPerPx.toFixed(2)}″/px`);
    if (v.dropped) parts.push(`${v.dropped} dropped`);
    return parts.join(" · ");
  }

  const exposureText = ms => ms >= 100 ? `${Math.round(ms)} ms` : ms >= 1 ? `${+ms.toFixed(1)} ms` : `${+(ms * 1000).toFixed(0)} µs`;

  function videoWarnings(v) {
    const w = [];
    if (!v.connected) return w;
    if (v.scaleWarning) w.push(v.scaleWarning);
    if (v.peakPercent != null && v.peakPercent >= 98) w.push(`The planet is overexposed (Peak ${v.peakPercent}%): lower the gain or the exposure.`);
    else if (v.peakPercent != null && v.peakPercent < 35) w.push(`The planet is dim (Peak ${v.peakPercent}%): raise the gain until Peak reads 60-80%.`);
    if (v.modeFps && v.fps > 0 && v.fps < v.modeFps * 0.8)
      w.push(`The camera sends ${Math.round(v.fps)} fps of ${Math.round(v.modeFps)}: ` + (v.exposureMs > 1000 / v.modeFps
        ? "the exposure is longer than a frame lasts."
        : "USB or this computer can't keep up; a smaller mode" + (/-(Yuy2|Nv12)-/.test(v.modeNow || "") ? " or an MJPG one" : "") + " helps."));
    return w;
  }

  function renderPlanets(c, v, day) {
    $("vidImg").hidden = !v.connected;
    $("vidEmpty").hidden = v.connected;
    canMove = v.connected && !v.recording;
    if (!canMove) endPull(false);
    $("vidView").classList.toggle("movable", canMove);
    vid.title = canMove ? "Drag the picture to move the telescope: what you grab goes where you let go. Double-click to bring a spot to the middle.\n"
      + "It takes the picture's top as up in the sky: if the telescope goes the wrong way, set Turn and Mirror so the picture looks as the eye sees it." : "";
    setText("vidEmpty", c.busy ? "Connecting the camera…" : c.on ? "Starting the video…" : "Connect the camera above.");
    $("vidZoom").classList.toggle("on", zoom);
    $("vidZoom").disabled = !v.connected;
    $("vidZoom").title = day ? "Show the middle of the picture at twice the size" : "Show just the planet, at the camera's full resolution";
    setText("vidStatus", videoLine(v, day));
    // What belongs to one mode only.
    document.querySelectorAll("#camPlanets .vid-day").forEach(el => el.hidden = !day);
    document.querySelectorAll("#camPlanets .vid-planet").forEach(el => el.hidden = day);
    document.querySelectorAll("#camPlanets .vid-planet-row").forEach(el => el.classList.toggle("cam-hide", day));
    const warnings = day ? [] : videoWarnings(v);
    $("vidWarn").hidden = !warnings.length;
    setText("vidWarn", warnings.join(" "));

    // The focus meter: the bar against the best so far (the line); green when back at the best.
    const focusOn = v.connected && !v.recording;
    $("vidFocusRow").hidden = !focusOn;
    if (focusOn) {
      const f = v.focus, best = v.focusBest;
      const scale = Math.max(best || 0, f || 0, 0.5) * 1.25;
      $("vidFocusBar").style.width = f != null ? `${Math.min(100, f / scale * 100)}%` : "0";
      $("vidFocusBar").classList.toggle("peak", f != null && best != null && f >= best * 0.95);
      $("vidFocusBest").hidden = best == null;
      if (best != null) $("vidFocusBest").style.left = `calc(${best / scale * 100}% - 1px)`;
      setText("vidFocusText", f == null ? "–" : `${f.toFixed(1)} · best ${best.toFixed(1)}`);
    }
    const noDetail = focusOn && v.focusBest != null && v.focusBest < 1;
    $("vidFocusHint").hidden = !noDetail;
    setText("vidFocusHint", noDetail ? "No detail in the picture: it is far out of focus. Aim at something far away with clear edges, "
      + "then turn the focuser steadily in whole turns, one way and then the other, until shapes appear." : "");

    // Daytime: the picture to keep.
    $("daySave").disabled = !v.connected;
    $("dayDownload").classList.toggle("disabled", !v.connected);
    $("dayDownload").href = v.connected ? pictureUrl() : "#";

    $("vidRecord").disabled = !v.connected || v.recording || v.discPx == null;
    $("vidCancel").disabled = !v.recording;
    $("vidProgress").hidden = !v.recording;
    $("vidProgress").value = v.progress;
    setVal($("vidClip"), String(v.clipSec));
    setVal($("vidKeep"), v.keepPercent);
    setCheck($("vidSaveClip"), v.saveClip);
    setText("vidClipSize", v.clipBytes != null ? `(about ${bytes(v.clipBytes)} for this length)` : "");
    setCheck($("vidDispersion"), v.correctDispersion);

    // The result: fetched again when the server has a new one.
    if (v.planetSeq !== planetShown) {
      planetShown = v.planetSeq;
      const none = () => { $("planetImg").hidden = true; $("planetEmpty").hidden = false; };
      if (!v.hasPlanet) none();
      else {
        const img = new Image();
        img.onload = () => { $("planetImg").src = img.src; $("planetImg").hidden = false; $("planetEmpty").hidden = true; };
        img.onerror = none;
        img.src = planetUrl(v.planetSeq);
      }
    }
    setText("planetSummary", v.planetSummary);
    setVal($("shAmount"), v.sharpenAmount);
    setVal($("shFine"), v.sharpenFine);
    setVal($("shMedium"), v.sharpenMedium);
    setVal($("shCoarse"), v.sharpenCoarse);
    $("planetSave").disabled = !v.hasPlanet;
    $("planetDownload").classList.toggle("disabled", !v.hasPlanet);
    $("planetDownload").href = v.hasPlanet ? pngUrl() : "#";

    // The video's settings: in Daytime the exposure and gain are set by themselves, and only shown.
    const modes = v.modes.map(m => [m.key, m.text]);
    if (!modes.length) modes.push(["", "Connect the camera to see its modes"]);
    const mk = JSON.stringify(modes);
    if (mk !== videoModeKey && document.activeElement !== $("vidMode")) { videoModeKey = mk; fillSelect($("vidMode"), modes, v.modeNow || ""); }
    else setVal($("vidMode"), v.modeNow || "");
    $("vidMode").disabled = !v.connected || v.recording;
    setVal($("vidRotate"), String(v.rotation));
    setCheck($("vidMirror"), v.mirror);
    $("vidTurn").disabled = !v.connected;
    setText("vidModeNote", !v.connected ? "" : day ? "a smaller size cut from the middle magnifies more"
      : "the largest size the camera sends at 30 fps or more is usually best");
    $("vidExposure").disabled = day;
    $("vidGain").disabled = day;
    if (day) {
      setVal($("vidExposure"), v.dayExposureMs != null ? v.dayExposureMs : "");
      setVal($("vidGain"), v.dayGain != null ? v.dayGain : "");
      setText("vidExposureNote", "ms; set by itself in Daytime");
      setText("vidGainNote", "set by itself in Daytime");
    } else {
      setVal($("vidExposure"), v.exposureMs);
      setText("vidExposureNote", v.exposureMaxMs != null
        ? `ms; 5-15 for planets (this camera: ${+v.exposureMinMs.toPrecision(2)}-${+v.exposureMaxMs.toPrecision(3)})` : "ms; 5-15 for planets");
      setVal($("vidGain"), v.gain < 0 ? "" : v.gain);
      $("vidGain").placeholder = v.gainDefault != null ? String(v.gainDefault) : "";
      setText("vidGainNote", (v.gainMax != null ? `${v.gainMin}-${v.gainMax}; ` : "") + "raise it until Peak reads 60-80%");
    }
    // The pixel size gives the scale, for dragging the picture (and the planet's scale check). A ZWO camera says its own.
    setVal($("vidPixel"), v.pixelSizeUm > 0 ? v.pixelSizeUm : "");
    $("vidPixel").placeholder = v.cameraPixelUm != null ? String(v.cameraPixelUm) : "";
    setText("vidPixelNote", v.cameraPixelUm != null ? "µm; only if the camera's is wrong" : "µm: look up the sensor (e.g. 2.9 for an IMX585); for dragging the picture");
    setText("vidDesc", v.connected ? v.description
      : !v.supported ? "Video works on Windows and Linux; macOS isn't supported yet. The simulated camera works anywhere." : "");
    $("vidError").hidden = !v.error || !!c.error;
    setText("vidError", v.error);
  }

  async function findVideoDevices() {
    findingVideo = true;
    try { videoDevices = await api("desk/camera/video-devices"); }
    catch (e) { fail(e); videoDevices = { devices: [] }; }
    finally { findingVideo = false; render(); }
    if (videoDevices.note) setText("vidDesc", videoDevices.note);
  }

  async function findDevices() {
    finding = true;
    render();
    try { devices = await api("desk/camera/devices"); }
    catch (e) { fail(e); devices = { ascom: [], alpaca: [] }; }
    finally { finding = false; render(); }
  }

  // Expanded: the drawer covers the sky view (not the telescope panel), the settings beside the picture.
  // Remembered; it applies only while the Camera page is open.
  let wide = localStorage.getItem("cmCameraWide") === "1";
  function layout() {
    const on = wide && isOpen(), d = $("drawer");
    const changed = d.classList.contains("wide") !== on;
    d.classList.toggle("wide", on);
    d.style.left = on ? ($("left").classList.contains("collapsed") ? 0 : $("left").offsetWidth) + "px" : "";
    $("camWide").classList.toggle("on", on);
    setText("camWide", on ? "⇥ Collapse" : "⇤ Expand");
    $("drawerWide").hidden = !isOpen();
    setText("drawerWide", on ? "›" : "‹");
    $("drawerWide").title = on ? "Back to the narrow panel beside the sky view" : "Spread the camera over the sky view: the settings beside the picture";
    $("camWide").title = on ? "Back to the narrow panel beside the sky view" : "Spread the camera over the sky view: the settings beside the picture, no scrolling";
    if (changed) sky.resize();
  }
  $("camWide").onclick = $("drawerWide").onclick = () => { wide = !wide; localStorage.setItem("cmCameraWide", wide ? "1" : "0"); layout(); };

  function load() {
    layout();
    shownSeq = -1;
    planetShown = -1;
    render();
  }

  const num = el => el.value.trim() === "" ? null : +el.value;
  const onSet = (id, key, value) => $(id).onchange = () => { const v = value($(id)); if (v !== null && !Number.isNaN(v)) setValues({ [key]: v }); };

  $("camStart").onclick = () => command("startStacking");
  $("camPause").onclick = () => command("pauseStacking");
  $("camReset").onclick = () => command("resetStack");
  $("camSave").onclick = () => command("saveStack");
  $("camDarks").onclick = () => command("takeDarks");
  $("camConnect").onclick = () => command("connectCamera");
  $("camDisconnect").onclick = () => command("disconnectCamera");
  $("camFind").onclick = findDevices;
  $("camFull").onclick = () => {
    if (document.fullscreenElement) document.exitFullscreen();
    else if ($("camView").requestFullscreen) $("camView").requestFullscreen().catch(() => {});
  };
  onSet("camExposure", "cameraExposureSec", num);
  $("camGain").onchange = () => setValues({ cameraGain: num($("camGain")) ?? -1 });
  onSet("camBin", "cameraBin", el => +el.value);
  onSet("camReject", "cameraRejectOutliers", el => el.checked);
  onSet("camResetOnSlew", "resetStackOnSlew", el => el.checked);
  onSet("camGradient", "cameraRemoveGradient", el => el.checked);
  // The sliders redraw the stack as they move (the server keeps up with the last one).
  for (const [id, key] of [["camBright", "stretchBrightness"], ["camBlack", "stretchBlackClip"], ["camSat", "stretchSaturation"]]) {
    let timer = 0;
    $(id).oninput = () => { clearTimeout(timer); timer = setTimeout(() => setValues({ [key]: +$(id).value }), 120); };
  }
  onSet("camKind", "cameraKind", el => el.value);
  onSet("camDriver", "cameraAscomDriver", el => el.value);
  onSet("camHost", "cameraHost", el => el.value.trim());
  onSet("camPort", "cameraPort", num);
  onSet("camDevice", "cameraDevice", num);
  onSet("camReducer", "reducerFactor", num);
  $("camPixel").onchange = () => setValues({ cameraPixelSizeUm: num($("camPixel")) ?? 0 });
  const fullScreen = id => () => {
    if (document.fullscreenElement) document.exitFullscreen();
    else if ($(id).requestFullscreen) $(id).requestFullscreen().catch(() => {});
  };

  $("camModeDeep").onclick = () => setValues({ cameraMode: "DeepSky" });
  $("camModePlanets").onclick = () => setValues({ cameraMode: "Planets" });
  $("camModeDay").onclick = () => setValues({ cameraMode: "Daytime" });
  $("daySave").onclick = () => command("savePicture");
  $("vidFocusReset").onclick = () => command("resetFocus");
  $("vidTurn").onclick = () => { const v = S.camera && S.camera.video; if (v) setValues({ videoRotation: (v.rotation + 90) % 360 }); };
  onSet("vidRotate", "videoRotation", el => +el.value);
  onSet("vidMirror", "videoMirror", el => el.checked);
  $("vidZoom").onclick = () => { zoom = !zoom; render(); };
  $("vidFull").onclick = fullScreen("vidView");
  $("vidRecord").onclick = () => command("recordPlanet");
  $("vidCancel").onclick = () => command("cancelRecording");
  onSet("vidClip", "planetClipSec", el => +el.value);
  onSet("vidKeep", "planetKeepPercent", num);
  onSet("vidSaveClip", "planetSaveClip", el => el.checked);
  onSet("vidDispersion", "correctDispersion", el => el.checked);
  // The sharpen sliders redraw the result as they move, without recording again.
  for (const [id, key] of [["shAmount", "sharpenAmount"], ["shFine", "sharpenFine"], ["shMedium", "sharpenMedium"], ["shCoarse", "sharpenCoarse"]]) {
    let timer = 0;
    $(id).oninput = () => { clearTimeout(timer); timer = setTimeout(() => setValues({ [key]: +$(id).value }), 120); };
  }
  $("planetSave").onclick = () => command("savePlanet");
  onSet("vidDevice", "videoDevice", el => el.value);
  $("vidFind").onclick = findVideoDevices;
  onSet("vidMode", "videoMode", el => el.value);
  onSet("vidExposure", "videoExposureMs", num);
  $("vidGain").onchange = () => setValues({ videoGain: num($("vidGain")) ?? -1 });
  $("vidPixel").onchange = () => setValues({ videoPixelSizeUm: num($("vidPixel")) ?? 0 });

  $("camFound").onchange = () => {
    const a = devices && devices.alpaca[+$("camFound").value];
    if (a) setValues({ cameraHost: a.host, cameraPort: a.port, cameraDevice: a.device });
  };

  return { render, load, layout };
})();
