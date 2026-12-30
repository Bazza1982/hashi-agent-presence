"use strict";
const fs = require("fs");
const vm = require("vm");
const assert = require("assert");

class MediaMock {
  constructor(id) {
    Object.assign(this, {
      id,
      tagName: id.startsWith("audio-") ? "AUDIO" : "VIDEO",
      dataset: {},
      style: { display: "none" },
      listeners: {},
      frames: [],
      readyState: 4,
      currentTime: 0,
      duration: 8,
      videoWidth: 1280,
      videoHeight: 720,
      paused: true,
      ended: false,
      muted: true,
      volume: 1,
      loop: false,
      plays: 0,
      pauses: 0,
    });
  }
  play() {
    this.paused = false;
    this.ended = false;
    this.plays++;
    this.dispatch("play");
    return Promise.resolve();
  }
  pause() {
    const wasPlaying = !this.paused;
    this.paused = true;
    this.pauses++;
    if (wasPlaying) this.dispatch("pause");
  }
  load() {}
  removeAttribute(k) {
    delete this[k];
  }
  addEventListener(k, f) {
    (this.listeners[k] ||= []).push(f);
  }
  removeEventListener(k, f) {
    this.listeners[k] = (this.listeners[k] || []).filter((x) => x !== f);
  }
  requestVideoFrameCallback(f) {
    this.frames.push(f);
    return this.frames.length;
  }
  dispatch(k) {
    if (typeof this["on" + k] === "function") this["on" + k]();
    for (const f of [...(this.listeners[k] || [])]) f();
  }
  present(t = 0.2) {
    this.currentTime = t;
    for (const f of this.frames.splice(0)) f(0, { mediaTime: t });
  }
}

const param = () => ({
  value: 1,
  setTargetAtTime(v) { this.value = v; },
  cancelScheduledValues() {},
  setValueAtTime(v) { this.value = v; },
  linearRampToValueAtTime(v) { this.value = v; },
});

function harness(htmlPath = "src/Hashiko/Pipeline/player.html") {
  const html = fs.readFileSync(htmlPath, "utf8");
  const videos = {};
  const audios = [];
  const draws = [];
  const messages = [];
  const nodes = {};

  for (const id of ["b0", "b1", "b2", "b3", "e0", "e1", "eh", "g0", "g1", "sp0", "sp1", "sp2", "cv0", "cv1", "cv2"]) {
    videos[id] = new MediaMock(id);
  }

  function makeCanvas(id) {
    const ctx = {
      drawImage(v, x, y, w, h) {
        draws.push({ canvas: id, video: v && v.id, w, h });
      },
      clearRect() {},
      fillText() {},
      save() {},
      restore() {},
      getImageData: () => ({ data: new Uint8ClampedArray(640 * 360 * 4) }),
    };
    return {
      id,
      width: 0,
      height: 0,
      style: { display: "none" },
      getContext: () => ctx,
    };
  }
  nodes["stage-under"] = makeCanvas("stage-under");
  nodes["stage-call"] = makeCanvas("stage-call");
  nodes["rain"] = makeCanvas("rain");

  let acInstance = null;
  class AC {
    constructor() {
      this.state = "running";
      this.currentTime = 0;
      this.destination = {};
      this.attached = [];
      this.suspends = 0;
      this.resumes = 0;
      this.bufferSources = [];
      acInstance = this;
    }
    createGain() { return { gain: param(), connect() {}, disconnect() {} }; }
    createMediaElementSource(el) {
      this.attached.push(el);
      return { connect() {}, disconnect() {} };
    }
    createDynamicsCompressor() {
      return { threshold: param(), knee: param(), ratio: param(), attack: param(), release: param(), connect() {} };
    }
    createAnalyser() { return { fftSize: 32, connect() {}, getFloatTimeDomainData() {} }; }
    createBufferSource() {
      const node = {
        buffer: null,
        started: false,
        stopped: false,
        onended: null,
        connect() {},
        disconnect() {},
        start() { this.started = true; },
        stop() { this.stopped = true; },
      };
      this.bufferSources.push(node);
      return node;
    }
    decodeAudioData() { return Promise.resolve({ duration: 1.5 }); }
    resume() { this.state = "running"; this.resumes++; if (this.onstatechange) this.onstatechange(); return Promise.resolve(); }
    suspend() { this.state = "suspended"; this.suspends++; if (this.onstatechange) this.onstatechange(); return Promise.resolve(); }
  }

  const sandbox = {
    innerWidth: 1280,
    innerHeight: 720,
    performance: { now: () => 30000 },
    requestAnimationFrame() {},
    setTimeout() { return 1; },
    clearTimeout() {},
    setInterval() { return 1; },
    clearInterval() {},
    navigator: { mediaDevices: { enumerateDevices: () => Promise.resolve([]), addEventListener() {} } },
    fetch: () => Promise.resolve({ ok: true, status: 200, arrayBuffer: () => Promise.resolve(new ArrayBuffer(16)) }),
    window: {
      AudioContext: AC,
      addEventListener() {},
      removeEventListener() {},
      chrome: { webview: { postMessage: (s) => messages.push(JSON.parse(s)) } },
    },
    document: {
      body: { style: {}, setAttribute() {}, appendChild(el) { videos[el.id] = el; } },
      addEventListener() {},
      removeEventListener() {},
      querySelectorAll(sel) { return sel === "video" ? Object.values(videos) : []; },
      createElement(t) {
        if (t === "canvas") return makeCanvas("offscreen");
        if (t === "audio") {
          const a = new MediaMock("audio-pending-" + audios.length);
          a.tagName = "AUDIO";
          a.muted = false;
          audios.push(a);
          return a;
        }
        return new MediaMock("dynamic-" + t);
      },
      getElementById(id) {
        if (id === "cv-1") return null;
        return videos[id] || (nodes[id] ||= { id, dataset: {}, style: {}, addEventListener() {}, removeEventListener() {}, getContext: () => ({}) });
      },
    },
    Float32Array, Uint8ClampedArray, Uint8Array, ArrayBuffer, JSON, Math, Number, Object, Promise, String, isFinite,
  };

  vm.runInNewContext(html.match(/<script>([\s\S]*)<\/script>/)[1], sandbox);
  return {
    html,
    api: sandbox.window.hashiko,
    v: videos,
    audios,
    nodes,
    draws,
    messages,
    ac: () => acInstance,
    audioById: (id) => audios.find((a) => a.id === "audio-" + id),
  };
}

let checks = 0;
const check = (cond, msg) => { assert(cond, msg); checks++; };
const flush = () => new Promise((r) => setImmediate(r));

(async () => {
  const htmlPath = process.argv[2] || "src/Hashiko/Pipeline/player.html";
  const rawHtml = fs.readFileSync(htmlPath, "utf8");

  // 1. Static CSS & DOM invariants preventing Blink VideoWakeLock
  check(/video\.base,\s*video\.event,\s*video\.speak,\s*#cv0,\s*#cv1\s*\{[^}]*clip-path:\s*inset\(100%\)/i.test(rawHtml),
    "wallpaper/event/speak/call-idle video elements are clipped with clip-path: inset(100%) without clipping #cv2 or #live-surface-media");
  check(!/video:not\(#cv2\)\s*\{[^}]*clip-path/i.test(rawHtml),
    "clip rule does not accidentally hide #live-surface-media");
  check(/<video id="e0"[^>]*\bmuted\b/.test(rawHtml) && /<video id="e1"[^>]*\bmuted\b/.test(rawHtml),
    "event video elements start muted");
  check(/<canvas id="stage-under"/.test(rawHtml) && /<canvas id="stage-call"/.test(rawHtml),
    "stage compositor canvases exist");
  check(/body\[data-viewport="half"\][^\{]*#stage-under[^\{]*\{\s*object-position:\s*right center;?\s*\}/.test(rawHtml),
    "half viewport object-position applies to #stage-under");

  // 2. Base wallpaper playback keeps <video> muted, paints #stage-under, routes paired <audio>
  {
    const h = harness(htmlPath);
    // Finish boot via stopAll then playPhase (simulates post-boot live loop)
    h.api.stopAll();
    h.api.setVolume(0.5);
    h.api.setScene(0, "https://assets.local/scenes/simple.mp4");
    h.api.playPhase(0, true, "t-base");
    await flush();

    check(h.v.b0.muted === true, "base video b0 stays muted so Chromium never acquires Video Wake Lock");
    check(!h.v.b0.paused && h.v.b0.style.display === "block", "base video b0 decodes with display:block");
    check(h.nodes["stage-under"].style.display === "block", "stage-under canvas reveals live wallpaper frame");
    check(h.draws.some((d) => d.canvas === "stage-under" && d.video === "b0"), "stage-under paints b0 frame");

    const a0 = h.audioById("b0");
    check(!!a0 && !a0.paused && a0.src === "https://assets.local/scenes/simple.mp4",
      "paired audio element plays ambient scene audio when volume > 0");
    check(h.ac().attached.includes(a0) && !h.ac().attached.includes(h.v.b0),
      "AudioContext routes paired <audio> rather than <video>");
    check(h.ac().state === "running", "AudioContext stays running while ambient audio is active");

    // Muting volume=0 pauses paired audio and suspends AudioContext (no EXECUTION lock)
    h.api.setVolume(0);
    await flush();
    check(a0.paused, "setVolume(0) pauses paired ambient audio");
    check(h.ac().state === "suspended", "setVolume(0) suspends idle AudioContext to drop Playing audio lock");
    check(!h.v.b0.paused && h.v.b0.muted === true, "muted wallpaper video continues animating cleanly");

    // Restoring volume resumes paired audio and AudioContext
    h.api.setVolume(0.35);
    await flush();
    check(!a0.paused && h.ac().state === "running", "restoring volume resumes paired audio and AudioContext");

    // Event clip keeps e0 muted and routes audio via paired <audio>
    h.api.playEvent("https://assets.local/events/greet.mp4", false, "ev-1", 1.0, true, false, 0, null);
    await flush();
    check(h.v.e0.muted === true, "event video e0 stays muted");
    const ae0 = h.audioById("e0");
    check(!!ae0 && !ae0.paused, "event clip plays through paired audio element");
    check(h.draws.at(-1).video === "e0", "stage-under promotes active event clip above base");
    h.v.e0.dispatch("ended");
    await flush();
    check(ae0.paused, "event completion pauses paired event audio");

    // Display-off / presentationHidden pauses all wallpaper video & audio and suspends AudioContext
    h.api.setPresentationVisible(false);
    await flush();
    check(h.v.b0.paused && a0.paused, "presentation hidden pauses wallpaper video and paired audio");
    check(h.nodes["stage-under"].style.display === "none", "presentation hidden hides stage canvas");
    check(h.ac().state === "suspended", "presentation hidden suspends AudioContext when no voice is speaking");

    // Headless voice reply still resumes AudioContext while display is off, then suspends back on end
    h.api.beginAudioOnly("https://assets.local/__voice/reply.wav", "voice-1");
    await flush(); await flush(); await flush();
    check(h.ac().state === "running", "headless voice reply resumes AudioContext while display is off");
    h.api.stopSpeak();
    await flush();
    check(h.ac().state === "suspended", "stopping headless voice re-suspends AudioContext while hidden");

    // Display-on restores presentation & paired audio
    h.api.setPresentationVisible(true);
    await flush();
    check(!h.v.b0.paused && h.v.b0.muted === true && !a0.paused && h.ac().state === "running",
      "restoring visibility resumes wallpaper animation and paired audio");

    // User-paused state stays paused across hide/show cycle
    h.api.pauseBase(true);
    await flush();
    check(h.v.b0.paused && a0.paused && h.ac().state === "suspended", "pauseBase(true) pauses video, audio, and AudioContext");
    h.api.setPresentationVisible(false);
    h.api.setPresentationVisible(true);
    await flush();
    check(h.v.b0.paused && a0.paused, "visibility restore never unpauses a user-paused wallpaper");

    // Real beginSpeak() mid-speech hide: AudioContext must stay running until speech completes, then suspend
    h.api.pauseBase(false);
    await flush();
    h.api.beginSpeak(
      "https://assets.local/voice/intro.mp4",
      "https://assets.local/voice/loop.mp4",
      "https://assets.local/voice/outro.mp4",
      "https://assets.local/__voice/reply.wav",
      60,
      "speak-mid-hide",
      0
    );
    await flush(); await flush(); await flush();
    h.v.sp0.dispatch("ended");
    await flush();
    h.v.sp1.present(0.1);
    await flush();
    const voiceSrc = h.ac().bufferSources.at(-1);
    check(!!voiceSrc && voiceSrc.started && h.ac().state === "running",
      "beginSpeak() starts real voice audio with running AudioContext");
    h.api.setPresentationVisible(false);
    await flush();
    check(h.ac().state === "running",
      "hiding presentation mid-speech keeps AudioContext running for headless voice continuation");
    check(h.api.presentationState().audioOnly === true,
      "hiding presentation mid-speech switches active speech into audio-only mode");
    check(a0.paused && h.v.sp1.paused,
      "hiding presentation mid-speech still pauses ambient audio and speak visuals");
    voiceSrc.onended();
    await flush();
    check(h.messages.some((m) => m.type === "voiceended" && m.token === "speak-mid-hide"),
      "headless continuation emits voiceended when audio finishes");
    check(h.ac().state === "suspended",
      "AudioContext suspends once mid-hide speech completes");

    // Display-off during outro animation (after voice audio naturally ended) must finish immediately & suspend AudioContext
    h.api.setPresentationVisible(true);
    await flush();
    h.api.beginSpeak(
      "https://assets.local/voice/intro.mp4",
      "https://assets.local/voice/loop.mp4",
      "https://assets.local/voice/outro.mp4",
      "https://assets.local/__voice/reply2.wav",
      60,
      "speak-outro-hide",
      0
    );
    await flush(); await flush(); await flush();
    h.v.sp0.dispatch("ended");
    await flush();
    h.v.sp1.present(0.1);
    await flush();
    const outroVoiceSrc = h.ac().bufferSources.at(-1);
    outroVoiceSrc.onended(); // voice finished; now in outro animation (sp2)
    await flush();
    check(h.v.sp2.style.display === "block" && !h.v.sp2.paused,
      "natural voice end enters outro animation on sp2");
    h.api.setPresentationVisible(false);
    await flush();
    const outroEnds = h.messages.filter((m) => m.type === "voiceended" && m.token === "speak-outro-hide");
    check(outroEnds.length === 1,
      "hiding during outro finishes speech cleanly once instead of hanging forever");
    check(h.api.presentationState().audioOnly === false,
      "outro hide clears audioOnly state");
    check(h.ac().state === "suspended",
      "outro hide releases AudioContext to suspended");

    // Silent visual dry-run previewSpeak() with volume=0 must not hold AudioContext running
    h.api.setPresentationVisible(true);
    h.api.setVolume(0);
    await flush();
    h.api.previewSpeak(
      "https://assets.local/voice/intro.mp4",
      "https://assets.local/voice/loop.mp4",
      "https://assets.local/voice/outro.mp4",
      2,
      "preview-silent"
    );
    await flush();
    check(h.ac().state === "suspended",
      "previewSpeak() visual dry-run stays silent and does not keep AudioContext running");
    h.api.stopSpeak();
  }

  // 3. stopAll() clears stale event-induced pauseBase(true) so subsequent playPhase() resumes wallpaper and audio
  {
    const h = harness(htmlPath);
    h.api.stopAll();
    h.api.setVolume(0.5);
    h.api.setScene(0, "https://assets.local/scenes/simple.mp4");
    h.api.playPhase(0, true, "t-before-stop");
    await flush();
    const a0 = h.audioById("b0");
    check(!h.v.b0.paused && !!a0 && !a0.paused && h.ac().state === "running",
      "base wallpaper and paired audio start normally before event");

    h.api.playEvent("https://assets.local/events/greet.mp4", false, "ev-before-stop", 1.0, true, false, 0, null);
    h.api.pauseBase(true);
    h.api.setPresentationVisible(false);
    h.api.stopAll();
    await flush();

    h.api.setPresentationVisible(true);
    h.api.playPhase(0, true, "t-after-stop");
    await flush();
    check(!h.v.b0.paused && h.v.b0.muted === true && h.v.b0.style.display === "block",
      "stopAll() clears boot.pendingPaused so playPhase() resumes base video playback");
    check(!a0.paused,
      "stopAll() followed by playPhase() resumes paired ambient audio");
    check(h.ac().state === "running",
      "stopAll() followed by playPhase() restores running AudioContext");
    check(h.nodes["stage-under"].style.display === "block",
      "stopAll() followed by playPhase() repaints #stage-under");
  }

  console.log("Wallpaper wake-lock contract: " + checks + " assertions passed.");
})().catch((err) => {
  console.error(err);
  process.exit(1);
});
