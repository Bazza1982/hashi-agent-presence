# -*- coding: utf-8 -*-
"""Clean keyboard clicks out of Hashiko DC event clips and re-anchor loudness.

Why: the generated event videos carry keyboard typing transients in their own
audio tracks even though the visual action is not typing (the user hears typing
while Hashiko does something else). Base scenes keep their typing (it is the
room bed the user chose as the loudness baseline: mastered to a -41 dB mean).

Method per event clip:
  1. locate clicks = short (< 45 ms) broadband transients above the 1.2 kHz
     high-pass envelope floor,
  2. surgically replace each click window with real room bed copied from a
     click-free stretch of the SAME clip (cosine crossfade at the edges) so
     the spectral character and level stay untouched,
  3. near-silent clips (smile / neck stretch) get the de-clicked room bed of
     the day scene instead of their own (near-empty) track,
  4. recompute audio_gain so the cleaned clip lands on the -41 dB baseline,
  5. all events now duck the base audio (duck_base=true): no typing overlap.

Usage:
  python clean_event_audio.py          # check only; never changes pack files
  python clean_event_audio.py --apply  # back up originals and apply cleanup
"""
import argparse
import subprocess, os, sys, json, tempfile
import shutil
import numpy as np
from scipy.signal import butter, sosfilt

FFMPEG = os.environ.get("FFMPEG") or shutil.which("ffmpeg") or "ffmpeg"
SR = 48000
TARGET_DB = -41.0          # keyboard-bed loudness baseline (base scenes master)
MAX_GAIN = 4.0             # playback gain cap in the player (+12 dB)
REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
EVENTS = os.path.join(REPO, "packs", "hashiko", "events")
NORM = os.path.join(REPO, "packs", "hashiko", "scenes")
BACKUP = os.path.join(EVENTS, ".originals")

def decode(path):
    p = subprocess.run([FFMPEG, "-v", "error", "-i", path, "-map", "0:a:0",
                        "-ac", "1", "-ar", str(SR), "-f", "s16le", "-"],
                       capture_output=True)
    if p.returncode != 0 or len(p.stdout) < 2:
        raise RuntimeError("decode failed: " + path)
    return np.frombuffer(p.stdout, dtype="<i2").astype(np.float64) / 32768.0

def write_wav(path, x):
    xi = np.clip(x, -1.0, 1.0)
    pcm = (xi * 32767.0).astype("<i2")
    p = subprocess.run([FFMPEG, "-v", "error", "-y",
                        "-f", "s16le", "-ar", str(SR), "-ac", "1", "-i", "-",
                        "-c:a", "pcm_s16le", path],
                       input=pcm.tobytes())
    if p.returncode != 0:
        raise RuntimeError("wav write failed: " + path)

def detect_clicks(x, floor_mult=6.0, max_dur_ms=45.0, min_gap_s=0.035):
    sos = butter(4, 1200, "hp", fs=SR, output="sos")
    y = sosfilt(sos, x)
    hop = 160
    nw = len(x) // hop
    e = np.zeros(nw)
    for i in range(nw):
        seg = y[i * hop:(i + 1) * hop]
        e[i] = np.sqrt(np.mean(seg ** 2))
    floor = float(np.median(e))
    thresh = max(floor_mult * floor, 10 ** (-62 / 20))
    above = e > thresh
    peaks = []
    i = 0
    while i < nw:
        if not above[i]:
            i += 1
            continue
        j = i
        while j + 1 < nw and above[j + 1]:
            j += 1
        k = int(i + np.argmax(e[i:j + 1]))
        half = e[k] / 2.0
        a = k
        while a > 0 and e[a] > half:
            a -= 1
        b = k
        while b < nw - 1 and e[b] > half:
            b += 1
        dur_ms = (b - a) * hop / SR * 1000
        if dur_ms < max_dur_ms:
            peaks.append((k * hop / SR, e[k], dur_ms))
        i = j + 1
    merged = []
    for t, v, d in peaks:
        if merged and t - merged[-1][0] < min_gap_s:
            if v > merged[-1][1]:
                merged[-1] = (t, v, d)
        else:
            merged.append((t, v, d))
    return merged, float(floor)

def _click_intervals(clicks, margin_s=0.12):
    """Click-free sample ranges (as a boolean mask) of the track."""
    return margin_s

def inpaint_splice(x, clicks, pre_s=0.008, post_s=0.042, fade_s=0.005,
                   protected_ranges=()):
    """Replace clicks using complete, quiet donor windows, never action audio."""
    n = len(x)
    margin = int(0.12 * SR)
    mask = np.ones(n, dtype=bool)
    for t, _, _ in clicks:
        c = int(t * SR)
        mask[max(0, c - margin):min(n, c + margin)] = False
    for start, end in protected_ranges:
        mask[max(0, int(start * SR)):min(n, int(end * SR))] = False
    y = x.copy()
    if np.count_nonzero(mask) < SR:
        return y, False  # no usable bed: never invent audio
    fade_n = int(fade_s * SR)
    rng = np.random.default_rng(20261020)
    invalid = np.r_[0, np.cumsum(~mask, dtype=np.int64)]
    energy = np.r_[0.0, np.cumsum(np.asarray(x, dtype=np.float64) ** 2)]
    donors = {}
    replaced = False
    for t, _, _ in clicks:
        c = int(t * SR)
        a = max(0, c - int(pre_s * SR))
        b = min(n, c + int(post_s * SR))
        L = b - a
        if L <= 0 or any(a < end * SR and b > start * SR
                         for start, end in protected_ranges):
            continue
        # A random non-click position can contain a yawn or speech. Check
        # every sample of a donor and reject energy above quiet ambience.
        if L not in donors:
            starts = np.arange(0, n - L + 1, max(1, int(0.005 * SR)))
            starts = starts[invalid[starts + L] == invalid[starts]]
            if len(starts):
                power = (energy[starts + L] - energy[starts]) / L
                ceiling = max(float(np.median(power)) * 2.0, 1e-20)
                starts = starts[power <= ceiling]
            donors[L] = starts
        if not len(donors[L]):
            continue
        s = int(rng.choice(donors[L]))
        seg = x[s:s + L].copy()
        f = min(fade_n, L // 3)
        if f > 0 and a > 0:
            for i in range(f):
                w = i / f
                seg[i] = w * seg[i] + (1.0 - w) * y[a + i]
        if f > 0 and b < n:
            for i in range(f):
                w = i / f
                j = L - 1 - i
                seg[j] = w * seg[j] + (1.0 - w) * y[b - 1 - i]
        y[a:b] = seg
        replaced = True
    return y, replaced

def clean(x, max_passes=5, protected_ranges=()):
    total = 0
    for _ in range(max_passes):
        clicks, _ = detect_clicks(x)
        clicks = [(t, v, d) for t, v, d in clicks
                  if not any(t - 0.008 < end and t + 0.042 > start
                             for start, end in protected_ranges)]
        if not clicks:
            break
        x, ok = inpaint_splice(x, clicks, protected_ranges=protected_ranges)
        if not ok:
            break
        total += len(clicks)
    return x, total

def measure_from_array(x):
    rms = float(np.sqrt(np.mean(x ** 2)))
    return 20.0 * np.log10(rms + 1e-12)

def mux(video_src, wav_path, out_path):
    p = subprocess.run([FFMPEG, "-v", "error", "-y",
                        "-i", video_src, "-i", wav_path,
                        "-map", "0:v:0", "-map", "1:a:0",
                        "-c:v", "copy", "-c:a", "aac", "-b:a", "160k",
                        "-ar", "44100", "-ac", "2",
                        "-af", "pan=stereo|c0=c0|c1=c0",
                        out_path])
    if p.returncode != 0:
        raise RuntimeError("mux failed: " + out_path)
    # Second pass from the mp4 itself. A one-pass wav->mp4 output is
    # rejected by this machine's WebView2 media stack with
    # "no supported source" (the embedded demuxer trips on the AAC
    # priming/edit metadata produced from a raw PCM input); re-muxing from
    # the mp4 normalises it and plays everywhere.
    tmp2 = out_path + ".pass2.mp4"
    p2 = subprocess.run([FFMPEG, "-v", "error", "-y",
                         "-i", out_path,
                         "-map", "0:v:0", "-map", "0:a:0",
                         "-c:v", "copy", "-c:a", "aac", "-b:a", "160k",
                         "-ar", "44100", "-ac", "2",
                         "-af", "pan=stereo|c0=c0|c1=c0",
                         tmp2])
    if p2.returncode != 0:
        raise RuntimeError("mux pass2 failed: " + out_path)
    os.replace(tmp2, out_path)

def main(*, apply=False):
    if apply:
        os.makedirs(BACKUP, exist_ok=True)
    tmp = tempfile.mkdtemp(prefix="clean_events_")
    print("mode:", "APPLY" if apply else "CHECK ONLY (no pack files will change)")

    # 1) room bed from the day scene (de-clicked) for near-silent clips
    day_src = os.path.join(NORM, "day.mp4")
    dx = decode(day_src)
    tone, tone_removed = clean(dx)
    tone_db = measure_from_array(tone)
    tone_clicks, _ = detect_clicks(tone)
    if tone_clicks or tone_db < -44.0 or tone_db > -38.0:
        raise RuntimeError(f"roomtone sanity failed: clicks={len(tone_clicks)} mean={tone_db:.2f}")
    tone_wav = os.path.join(tmp, "roomtone_day.wav")
    write_wav(tone_wav, tone)
    print(f"roomtone day: removed {tone_removed} clicks, mean {tone_db:.2f} dB (sanity ok)")

    results = {}   # file stem -> info

    for name in sorted(os.listdir(EVENTS)):
        if not name.lower().endswith(".mp4"):
            continue
        src = os.path.join(EVENTS, name)
        stem = name[:-4]
        backup = os.path.join(BACKUP, name)
        if apply and not os.path.exists(backup):
            shutil.copyfile(src, backup)

        x = decode(src)
        clicks0, _ = detect_clicks(x)
        if stem in ("hashiko_event_smile_at_viewer", "hashiko_event_neck_stretch"):
            wav = tone_wav
            used_tone = True
            n_removed = len(clicks0)
        else:
            # Preserve the real yawn/breath and shy smile as action audio.
            # These windows must never become donors for keyboard repairs.
            protected = {
                "hashiko_event_yawn_shy_smile": ((3.15, 7.9), (10.0, 11.75)),
                "hashiko_event_shy_night": ((3.0, 11.2),),
                "hashiko_event_smile_at_viewer_night": ((3.0, 11.2),),
                "hashiko_event_wink_night": ((3.0, 11.2),),
                "hashiko_event_look_in_mirror_night": ((1.8, 11.5),),
            }.get(stem, ())
            y, n_removed = clean(x, protected_ranges=protected)
            wav = os.path.join(tmp, stem + ".wav")
            write_wav(wav, y)
            used_tone = False

        out = os.path.join(tmp, name)
        mux(src, wav, out)
        vx = decode(out)
        vclicks, _ = detect_clicks(vx)
        mean_after = measure_from_array(vx)
        gain_db = TARGET_DB - mean_after
        gain = float(np.clip(10 ** (gain_db / 20.0), 0.1, MAX_GAIN))
        gain = round(gain, 2)
        results[stem] = {
            "gain": gain,
            "mean_after_db": round(mean_after, 2),
            "clicks_removed": n_removed,
            "clicks_remaining": len(vclicks),
            "roomtone": used_tone,
        }
        print(f"{stem}: removed={n_removed} left={len(vclicks)} "
              f"mean={mean_after:.2f}dB gain={gain} tone={used_tone}")
        if apply:
            os.replace(out, src)

    # 2) manifest update
    mpath = os.path.join(EVENTS, "manifest.json")
    with open(mpath, encoding="utf-8") as fh:
        manifest = json.load(fh)
    for ev in manifest["events"]:
        for clip in ev["clips"]:
            stem = os.path.basename(clip["path"])[:-4]
            if stem in results:
                clip["audio_gain"] = results[stem]["gain"]
            clip["duck_base"] = True
    if apply:
        with open(mpath, "w", encoding="utf-8") as fh:
            json.dump(manifest, fh, ensure_ascii=False, indent=2)
            fh.write("\n")

    summary = os.path.join(tmp, "summary.json")
    with open(summary, "w", encoding="utf-8") as fh:
        json.dump(results, fh, ensure_ascii=False, indent=2)
    print("manifest updated:" if apply else "manifest checked:", mpath)
    print("summary:", summary)
    if apply:
        print("BACKUP dir:", BACKUP)
    else:
        print("CHECK ONLY complete: no pack files changed; rerun with --apply to commit the proposed cleanup")

if __name__ == "__main__":
    parser = argparse.ArgumentParser(
        description="Check or apply Hashiko event-audio click cleanup."
    )
    parser.add_argument(
        "--apply",
        action="store_true",
        help="back up originals, replace event media, and update the manifest",
    )
    main(apply=parser.parse_args().apply)
