"use strict";
// The Camera page: the live stack's picture, its buttons and settings, and which camera to use.
// Uses desk.js's helpers ($, api, command, setValues, S...). Copes with S.camera missing (the demo has no server).

const cameraPage = (() => {
  let shownSeq = -1, devices = null, finding = false, binKey = "", driverKey = "", foundKey = "";

  const frameUrl = seq => `api/desk/camera/frame?k=${encodeURIComponent(KEY)}&seq=${seq}`;
  const fitsUrl = () => `api/desk/camera/stack.fits?k=${encodeURIComponent(KEY)}`;
  const isOpen = () => openPage === "camera";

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

  function render() {
    const c = S && S.camera;
    sky.setCameraFrame(c && c.connected && c.fieldWidthDeg ? { widthDeg: c.fieldWidthDeg, heightDeg: c.fieldHeightDeg } : null);
    $("camOff").hidden = !!c;
    $("camOn").hidden = !c;
    if (!c || !isOpen()) return;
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
    setText("camEmpty", !c.connected ? "No picture yet. Choose a camera below and connect it, then press Start."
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

    // Camera
    setVal($("camKind"), c.kind);
    const ascom = c.kind === "AscomDriver", alpaca = c.kind === "Alpaca";
    document.querySelectorAll("#camOn .cam-ascom").forEach(el => el.classList.toggle("cam-hide", !ascom));
    document.querySelectorAll("#camOn .cam-alpaca").forEach(el => el.classList.toggle("cam-hide", !alpaca));
    if ((ascom || alpaca) && !devices && !finding) findDevices();
    const drivers = (devices ? devices.ascom : []).map(d => [d.progId, d.name]);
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
    setVal($("camReducer"), st.reducer);
    setVal($("camPixel"), st.pixelSizeUm > 0 ? st.pixelSizeUm : "");
    $("camPixel").placeholder = c.driverPixelUm != null ? String(c.driverPixelUm) : c.connected ? "not given" : "";
    setText("camPixelNote", c.connected && c.driverPixelUm == null && !(st.pixelSizeUm > 0)
      ? "µm: the driver doesn't say. Look up the sensor (e.g. 2.9 for an IMX585) and enter it here."
      : "µm; only if the driver's is wrong or missing");
    setText("camDesc", c.connected ? c.description : "");
    $("camConnect").disabled = c.kind === "None" || busy;
    setText("camConnect", c.connected ? "Reconnect" : "Connect camera");
    $("camDisconnect").disabled = !c.connected;
    setText("camLayout", !c.connected ? "" : c.cameraMadeColour
      ? `Colour made by the camera (${c.layout}). It stacks, but the picture is noisier than from a raw camera, and darks help less.`
      : `Sensor: ${c.layout}.`);
    $("camError").hidden = !c.error;
    setText("camError", c.error);
  }

  async function findDevices() {
    finding = true;
    render();
    try { devices = await api("desk/camera/devices"); }
    catch (e) { fail(e); devices = { ascom: [], alpaca: [] }; }
    finally { finding = false; render(); }
  }

  function load() {
    shownSeq = -1;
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
  $("camFound").onchange = () => {
    const a = devices && devices.alpaca[+$("camFound").value];
    if (a) setValues({ cameraHost: a.host, cameraPort: a.port, cameraDevice: a.device });
  };

  return { render, load };
})();
