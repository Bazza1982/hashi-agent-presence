/* Native image timelines; no video decoding, interpolation or fixed-frame-rate loop. */
(function (root, factory) {
  var api = factory();
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.FrameSequences = api;
})(typeof globalThis !== "undefined" ? globalThis : this, function () {
  "use strict";
  var MAX_BYTES = 96 * 1024 * 1024;

  function position(spec, elapsed) {
    var total = spec.frames.reduce(function (sum, f) { return sum + f.hold_ms; }, 0);
    var end = elapsed >= total && spec.playback !== "loop";
    var t = end ? total - 0.001 : Math.max(0, elapsed) % total;
    var cursor = 0, index = 0;
    for (; index < spec.frames.length - 1; index++) {
      cursor += spec.frames[index].hold_ms;
      if (t < cursor) break;
    }
    var before = spec.frames.slice(0, index).reduce(function (n, f) { return n + f.hold_ms; }, 0);
    return { index: index, cycle: Math.floor(elapsed / total), ended: end,
      remaining: end ? 0 : before + spec.frames[index].hold_ms - t, total: total };
  }

  function validate(spec) {
    if (!spec || !Array.isArray(spec.frames) || !spec.frames.length || spec.frames.length > 128 ||
        ["once", "loop", "hold"].indexOf(spec.playback) < 0) throw new Error("invalid image timeline");
    if (!Number.isInteger(spec.width) || !Number.isInteger(spec.height) ||
        spec.width < 1 || spec.height < 1 || spec.width > 4096 || spec.height > 4096 ||
        spec.width * spec.height > 8388608) throw new Error("invalid frame dimensions");
    spec.frames.forEach(function (f) {
      if (!f.url || !Number.isInteger(f.hold_ms) || f.hold_ms < 20 || f.hold_ms > 60000)
        throw new Error("invalid frame hold_ms");
    });
    if (spec.frames.reduce(function (n, f) { return n + f.hold_ms; }, 0) > 300000)
      throw new Error("image timeline exceeds five minutes");
  }

  // Renderer-wide, reference-counted decoded-image cache. A late load cannot
  // repopulate it after release, and shared anchors are decoded only once.
  function ImageCache(env) {
    this.env = env; this.items = new Map(); this.bytes = 0;
  }
  ImageCache.prototype.acquire = function (spec) {
    var self = this, urls = Array.from(new Set(spec.frames.map(function (f) { return f.url; }).concat([spec.anchor])));
    var add = urls.filter(function (u) { return !self.items.has(u); }).length * spec.width * spec.height * 4;
    if (self.bytes + add > MAX_BYTES) throw new Error("decoded image cache exceeds 96 MiB");
    urls.forEach(function (url) {
      var item = self.items.get(url);
      if (item) { item.refs++; return; }
      item = { refs: 1, bytes: spec.width * spec.height * 4, image: null };
      self.items.set(url, item); self.bytes += item.bytes;
      item.promise = self.env.load(url, spec.width, spec.height).then(function (im) {
        if (self.items.get(url) === item) item.image = im;
        return im;
      });
    });
    return { urls: urls, ready: Promise.all(urls.map(function (u) { return self.items.get(u).promise; })) };
  };
  ImageCache.prototype.release = function (lease) {
    var self = this;
    if (!lease) return;
    lease.urls.forEach(function (u) {
      var item = self.items.get(u);
      if (item && --item.refs === 0) {
        self.items.delete(u); self.bytes -= item.bytes; item.image = null;
      }
    });
  };

  function Track(env, cache, view, report, finish) {
    this.env = env; this.cache = cache; this.view = view;
    this.report = report; this.finish = finish; this.epoch = 0;
    this.spec = null; this.lease = null; this.timer = null; this.ready = false;
    this.visible = true; this.paused = false; this.elapsed = 0; this.origin = 0;
    this.index = -1; this.cycle = -1; this.ended = false; this.ticks = 0;
  }
  Track.prototype.time = function () {
    return this.elapsed + (this.ready && !this.paused && !this.ended ? this.env.now() - this.origin : 0);
  };
  Track.prototype.cancelTimer = function () {
    if (this.timer !== null) this.env.cancel(this.timer);
    this.timer = null;
  };
  Track.prototype.start = function (spec, token) {
    this.stop();
    validate(spec);
    var self = this, epoch = ++this.epoch;
    this.spec = spec; this.token = token || ""; this.elapsed = 0; this.index = -1; this.cycle = -1; this.ended = false;
    this.report("loading", this);
    try { this.lease = this.cache.acquire(spec); }
    catch (error) { this.failed(error, epoch); return Promise.resolve(false); }
    return this.lease.ready.then(function () {
      if (epoch !== self.epoch) return false;
      self.ready = true; self.origin = self.env.now();
      self.report("started", self); self.tick();
      return true;
    }).catch(function (error) { self.failed(error, epoch); return false; });
  };
  Track.prototype.failed = function (error, epoch) {
    if (epoch !== this.epoch) return;
    this.cancelTimer(); this.ended = true; this.ready = false;
    this.report("failed", this, String(error && error.message || error));
    this.cache.release(this.lease); this.lease = null;
    this.finish("failed", this);
  };
  Track.prototype.tick = function () {
    this.cancelTimer();
    if (!this.ready || !this.spec) return;
    this.ticks++;
    var self = this, p = position(this.spec, this.time());
    if (this.visible && (this.index !== p.index || this.cycle !== p.cycle)) {
      this.index = p.index; this.cycle = p.cycle;
      this.view.draw(this.cache.items.get(this.spec.frames[p.index].url).image, this.spec, p.index);
      this.report("frame", this);
    }
    if (p.ended && !this.ended) {
      this.elapsed = p.total; this.ended = true;
      this.report(this.spec.playback === "hold" ? "hold" : "completed", this);
      this.finish(this.spec.playback === "hold" ? "hold" : "completed", this);
      return;
    }
    if (this.paused || this.ended) return;
    // Hidden base loops have no timers or paint work. Finite hidden actions
    // retain one deadline so their actual owner receives completion/hold.
    if (!this.visible && this.spec.playback === "loop") return;
    var delay = this.visible ? p.remaining : p.total - this.time();
    this.timer = this.env.schedule(function () { self.tick(); }, Math.max(1, delay));
  };
  Track.prototype.pause = function (value) {
    if (this.paused === value) return;
    this.elapsed = this.time(); this.origin = this.env.now(); this.paused = value;
    this.tick();
  };
  Track.prototype.show = function (value) {
    this.visible = value; this.view.show(value && this.ready);
    if (value) { this.index = -1; this.cycle = -1; }
    this.tick();
  };
  Track.prototype.rewind = function () {
    this.elapsed = 0; this.origin = this.env.now(); this.index = -1; this.cycle = -1;
    this.tick();
  };
  Track.prototype.stop = function () {
    ++this.epoch; this.cancelTimer(); this.view.clear();
    this.cache.release(this.lease); this.lease = null;
    this.spec = null; this.ready = false; this.ended = false; this.index = -1;
  };
  Track.prototype.state = function () {
    return { id: this.spec && this.spec.id, token: this.token, ready: this.ready, index: this.index,
      cycle: this.cycle, elapsed_ms: Math.round(this.time()), paused: this.paused, visible: this.visible,
      timer: this.timer !== null, ended: this.ended, ticks: this.ticks };
  };

  function createStage(hooks) {
    var env = {
      now: function () { return performance.now(); },
      schedule: function (fn, ms) { return setTimeout(fn, ms); },
      cancel: function (timer) { clearTimeout(timer); },
      load: function (url, width, height) {
        return new Promise(function (resolve, reject) {
          var im = new Image(), timer = setTimeout(function () { done(new Error("PNG decode timeout")); }, 8000);
          var settled = false;
          function done(error) {
            if (settled) return; settled = true;
            clearTimeout(timer); im.onload = im.onerror = null;
            if (error) reject(error); else resolve(im);
          }
          im.onerror = function () { done(new Error("PNG load failed")); };
          im.onload = function () {
            Promise.resolve(im.decode ? im.decode() : null).then(function () {
              if (im.naturalWidth !== width || im.naturalHeight !== height) done(new Error("PNG dimensions changed"));
              else done();
            }).catch(done);
          };
          im.src = url;
        });
      }
    };
    var cache = new ImageCache(env), visible = true, paused = false, enabled = false;
    var sceneSpec = null, speechSpec = null, eventActive = false, voiceActive = false, greetingActive = false;
    var ambient = null, sound = null, externalDuck = false, eventDucks = true;
    function canvasView(id, z) {
      var canvas = document.createElement("canvas"), last = null, revision = 0;
      canvas.id = id; canvas.className = "image-sequence-layer";
      canvas.style.cssText = "position:absolute;inset:0;width:100%;height:100%;object-fit:contain;pointer-events:none;display:none;background:#050805;z-index:" + z;
      document.body.appendChild(canvas);
      var g = canvas.getContext("2d", { alpha: false });
      return {
        draw: function (im, spec, index) {
          if (!im) return;
          var prior = last, current = ++revision;
          if (canvas.width !== spec.width || canvas.height !== spec.height) {
            canvas.width = spec.width; canvas.height = spec.height; prior = null;
          }
          canvas.dataset.sequence = spec.id; canvas.dataset.frame = String(index);
          canvas.style.display = "block";
          function paint(alpha) {
            g.globalAlpha = 1;
            if (prior && alpha < 1) g.drawImage(prior, 0, 0, canvas.width, canvas.height);
            g.globalAlpha = prior ? alpha : 1;
            g.drawImage(im, 0, 0, canvas.width, canvas.height); g.globalAlpha = 1;
          }
          if (spec.transition === "crossfade" && prior && spec.transition_ms > 0) {
            var from = performance.now();
            function blend() {
              if (current !== revision) return;
              var a = Math.min(1, (performance.now() - from) / spec.transition_ms);
              paint(a); if (a < 1) requestAnimationFrame(blend);
            }
            blend();
          } else paint(1);
          last = im;
        },
        show: function (on) { canvas.style.display = on ? "block" : "none"; if (!on) revision++; },
        clear: function () { revision++; last = null; canvas.style.display = "none"; canvas.width = canvas.height = 1; }
      };
    }
    function report(status, track, detail) {
      hooks.post("imagesequence", track.token, JSON.stringify({ status: status, id: track.spec && track.spec.id,
        frame: track.index, cycle: track.cycle, elapsed_ms: Math.round(track.time()), detail: detail || "" }));
    }
    function stopAudio(item) {
      if (!item) return;
      item.cancelled = true;
      if (item.abort) item.abort.abort();
      if (item.source) { try { item.source.stop(); item.source.disconnect(); } catch (_) {} }
      if (item.gain) item.gain.disconnect();
    }
    function startAudio(spec, loop, gain, bus) {
      if (!spec || !spec.audio) return null;
      var audio = hooks.audio();
      if (!audio) { hooks.post("imageaudio", "", bus + " unavailable"); return null; }
      var item = { cancelled: false, source: null, gain: audio.ctx.createGain(), abort: new AbortController(), level: spec.audio.gain * gain };
      item.gain.gain.value = item.level; item.gain.connect(audio.master);
      var timer = setTimeout(function () { item.abort.abort(); }, 8000);
      fetch(spec.audio.url, { signal: item.abort.signal }).then(function (r) {
        if (!r.ok) throw new Error("sound " + r.status); return r.arrayBuffer();
      }).then(function (bytes) { return audio.ctx.decodeAudioData(bytes); }).then(function (buffer) {
        clearTimeout(timer);
        if (item.cancelled) return;
        item.source = audio.ctx.createBufferSource(); item.source.buffer = buffer;
        item.source.loop = loop; item.source.connect(item.gain); item.source.start();
        hooks.post("imageaudio", "", bus + " started");
      }).catch(function (error) {
        clearTimeout(timer);
        if (!item.cancelled) hooks.post("imageaudio", "", bus + " failed: " + error.message);
      });
      return item;
    }
    function applyDucking() {
      var yes = externalDuck || voiceActive || (eventActive && eventDucks);
      if (!ambient || !ambient.gain) return;
      var audio = hooks.audio(); if (!audio) return;
      ambient.gain.gain.cancelScheduledValues(audio.ctx.currentTime);
      ambient.gain.gain.setTargetAtTime(paused ? 0 : ambient.level * (yes ? 0.08 : 1), audio.ctx.currentTime, 0.08);
    }
    var base = new Track(env, cache, canvasView("image-scene", 1), report, function (reason, track) {
      if (reason !== "failed") return;
      hooks.post("imageerror", "", "scene unavailable; using own anchor");
      if (sceneSpec && track.spec && track.spec.id !== "scene.fallback") {
        base.start(Object.assign({}, sceneSpec, {
          id: "scene.fallback", frames: [{ url: sceneSpec.anchor, hold_ms: 60000 }], transition: "cut", audio: null
        }), "scene");
      }
    });
    var action = new Track(env, cache, canvasView("image-event", 2), report, function (reason, track) {
      stopAudio(sound); sound = null;
      if (greetingActive) {
        greetingActive = false; eventActive = false;
        action.stop(); applyDucking();
        hooks.greetingEnded(reason);
      } else if (reason === "hold") {
        hooks.post("hold", track.token, "image_sequence");
      } else {
        var token = track.token;
        eventActive = false; action.stop(); base.rewind(); applyDucking();
        hooks.post(reason === "failed" ? "failed" : "ended", token, "image_sequence");
      }
    });
    var voice = new Track(env, cache, canvasView("image-speech", 3), report, function () {});
    function refresh() {
      base.show(visible && !voiceActive);
      action.show(visible && eventActive);
      voice.show(visible && voiceActive);
      applyDucking();
    }
    return {
      enabled: function () { return enabled; },
      configure: function (scene, speech) {
        this.stop(); enabled = true; sceneSpec = scene; speechSpec = speech || null;
        document.body.setAttribute("data-media-mode", "image_sequence");
        base.visible = visible; base.paused = true;
        return base.start(scene, "scene");
      },
      start: function () {
        base.pause(paused);
        if (!ambient) ambient = startAudio(sceneSpec, true, 1, "ambient");
        refresh();
      },
      event: function (spec, token, gain, shouldDuck, isGreeting) {
        if (eventActive) {
          var old = action.token; action.stop();
          if (!greetingActive && old) hooks.post("ended", old, "displaced");
        }
        stopAudio(sound); sound = null;
        eventActive = true; greetingActive = !!isGreeting; eventDucks = shouldDuck !== false;
        action.visible = visible; action.paused = false;
        action.start(spec, token).then(function (ok) {
          if (ok && eventActive && action.token === token)
            sound = startAudio(spec, spec.playback === "loop", gain, "event");
        });
        applyDucking();
      },
      stopEvent: function () {
        eventActive = false; greetingActive = false;
        action.stop(); base.rewind(); stopAudio(sound); sound = null; applyDucking();
      },
      voice: function (on) {
        if (!enabled) return;
        voiceActive = on; voice.stop();
        if (!on) base.rewind();
        if (on) {
          this.stopEvent();
          var spec = speechSpec || Object.assign({}, sceneSpec, {
            id: "voice.anchor", frames: [{ url: sceneSpec.anchor, hold_ms: 60000 }], audio: null, transition: "cut"
          });
          voice.visible = visible; voice.paused = false; voice.start(spec, "voice");
        }
        refresh();
      },
      visible: function (on) { visible = on; refresh(); },
      pause: function (on) {
        paused = on; base.pause(on);
        // PauseBase is also used by an event to pause only its background.
        // Ordinary action timing/audio must continue; boot greeting is special.
        if (greetingActive) action.pause(on);
        (greetingActive ? [ambient, sound] : [ambient]).forEach(function (item) {
          if (item && item.gain) {
            var audio = hooks.audio();
            if (audio) item.gain.gain.setTargetAtTime(on ? 0 : item.level,
              audio.ctx.currentTime, 0.05);
          }
        });
        refresh();
      },
      duck: function (yes) { externalDuck = !!yes; applyDucking(); },
      state: function () { return { enabled: enabled, visible: visible, paused: paused,
        voice: voiceActive, event: eventActive, cache_bytes: cache.bytes,
        audio: { ambient: !!(ambient && ambient.source), event: !!(sound && sound.source),
          ambient_gain: ambient && ambient.gain ? ambient.gain.gain.value : 0 },
        base: base.state(), action: action.state(), speech: voice.state() }; },
      stop: function () {
        enabled = false; base.stop(); action.stop(); voice.stop();
        eventActive = voiceActive = greetingActive = externalDuck = false;
        stopAudio(ambient); stopAudio(sound); ambient = sound = null;
      }
    };
  }
  return { position: position, validate: validate, Track: Track, ImageCache: ImageCache, createStage: createStage };
});
