# -*- coding: utf-8 -*-
"""Prepare the voice-reply speak clips (day/night) for the DC speak pipeline.

The two generated clips show Hashiko picking up her phone, holding it in
front of her mouth (mouth hidden -> loopable), and putting it down again.
At runtime the video's own audio track is MUTED: the real voice audio is
sent by the agentic system (HASHI) and played through the Web Audio chain.
So the clip's track is replaced by silence (self-consistent, stray-audio-proof).

Keyframe pinning: the runtime loops by seeking between loop_from and
loop_to. mp4 GOPs are sparse, and seeks snap to the preceding keyframe
(observed: snapping to frame 0 tripled loop length and broke the closing
jump). The video is therefore re-encoded with keyframes forced exactly on
the loop seam frames, then muxed twice (AAC 44.1 kHz stereo) like every
event clip (WebView2 rejects one-pass raw-PCM-derived outputs).

Loop points (frame-similarity search, mouth hidden, seam PSNR > 30 dB):
  day   X=5.75  -> Y=10.25
  night X=3.75  -> Y=9.0
These live in voice.json (ap-voice/1.1 speak section), not here.

Sources: the raw originals kept in voice/.originals (git-ignored).

Usage: python prepare_voice_clips.py
"""
import subprocess, os, sys, json, shutil

FFMPEG = os.environ.get("FFMPEG") or shutil.which("ffmpeg") or "ffmpeg"
FFPROBE = os.environ.get("FFPROBE") or shutil.which("ffprobe") or "ffprobe"
REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ORIGINALS = os.path.join(REPO, "packs", "hashiko", "voice", ".originals")
CLIPS = os.path.join(REPO, "packs", "hashiko", "voice", "clips")

JOBS = [
    {
        "src": os.path.join(ORIGINALS, "回复语音，白天.mp4"),
        "out": os.path.join(CLIPS, "hashiko_speak_day.mp4"),
        "loop_from": 5.75,
        "loop_to": 10.25,
    },
    {
        "src": os.path.join(ORIGINALS, "语音回复，夜晚.mp4"),
        "out": os.path.join(CLIPS, "hashiko_speak_night.mp4"),
        "loop_from": 3.75,
        "loop_to": 9.0,
    },
]


def probe(path):
    p = subprocess.run(
        [FFPROBE, "-v", "error", "-show_entries",
         "format=duration:stream=codec_type,width,height,r_frame_rate,codec_name",
         "-of", "json", path],
        capture_output=True, text=True)
    if p.returncode != 0:
        raise RuntimeError("probe failed: " + path)
    return json.loads(p.stdout)


def run(args):
    p = subprocess.run(args)
    if p.returncode != 0:
        raise RuntimeError("command failed: " + " ".join(args))


def mux_silent(src, out, loop_from, loop_to):
    tmp = out + ".pass1.mp4"
    # video re-encoded with keyframes pinned on the loop seam frames
    # (runtime seeks must land exactly there), audio replaced by silence
    run([FFMPEG, "-v", "error", "-y",
         "-i", src,
         "-f", "lavfi", "-i", "anullsrc=r=44100:cl=stereo",
         "-map", "0:v:0", "-map", "1:a:0",
         "-c:v", "libx264", "-crf", "16", "-preset", "medium",
         "-force_key_frames", "{0},{1}".format(loop_from, loop_to),
         "-c:a", "aac", "-b:a", "160k",
         "-ar", "44100", "-ac", "2", "-shortest",
         tmp])
    # second pass from the mp4 itself (WebView2 compatibility, see SOP)
    run([FFMPEG, "-v", "error", "-y",
         "-i", tmp,
         "-map", "0:v:0", "-map", "0:a:0",
         "-c:v", "copy", "-c:a", "aac", "-b:a", "160k",
         "-ar", "44100", "-ac", "2",
         tmp + ".pass2.mp4"])
    os.replace(tmp + ".pass2.mp4", out)
    try:
        os.remove(tmp)
    except OSError:
        pass


def volumedetect(path):
    p = subprocess.run(
        [FFMPEG, "-v", "info", "-i", path, "-map", "0:a:0",
         "-af", "volumedetect", "-f", "null", "-"],
        capture_output=True, text=True)
    out_txt = p.stderr or ""
    mean = None
    for line in out_txt.splitlines():
        if "mean_volume" in line:
            mean = line.split("mean_volume:")[-1].strip().split()[0]
    return mean


def frame_psnr(path, t1, t2):
    import tempfile
    d = tempfile.mkdtemp(prefix="vc_psnr_")
    a = os.path.join(d, "a.png")
    b = os.path.join(d, "b.png")
    run([FFMPEG, "-v", "error", "-y", "-ss", str(t1), "-i", path,
         "-frames:v", "1", a])
    run([FFMPEG, "-v", "error", "-y", "-ss", str(t2), "-i", path,
         "-frames:v", "1", b])
    p = subprocess.run(
        [FFMPEG, "-v", "info", "-i", a, "-i", b,
         "-lavfi", "psnr", "-f", "null", "-"],
        capture_output=True, text=True)
    out_txt = p.stderr or ""
    psnr = None
    for line in out_txt.splitlines():
        if "average:" in line and "psnr" in line.lower():
            psnr = line.split("average:")[-1].strip().split()[0]
    shutil.rmtree(d, ignore_errors=True)
    return psnr


def keyframes_at(path, times):
    """Verify the re-encode pinned keyframes on the loop seam frames."""
    out = {}
    for t in times:
        p = subprocess.run(
            [FFPROBE, "-v", "error", "-skip_frame", "nokey",
             "-select_streams", "v:0", "-show_entries", "frame=pts_time",
             "-of", "csv=p=0", path],
            capture_output=True, text=True)
        keys = []
        for line in p.stdout.splitlines():
            tok = line.split(',')[0].strip()
            if tok:
                try:
                    keys.append(float(tok))
                except ValueError:
                    pass
        out[t] = any(abs(k - t) < 0.06 for k in keys)
    return out


def split_parts(out, loop_from, loop_to):
    """Zero-seek playback parts: intro (0..loop_from), loop (loop_from..loop_to,
    played with native element looping), outro (loop_to..end). The runtime
    swaps three preloaded <video> elements instead of seeking, because this
    machine's media stack stalls ~4 s on every seek."""
    stem = out[:-4]
    # input-side -ss (before -i) with -c copy lands exactly on the keyframes
    # pinned at the loop points; -t gives each part its precise length
    parts = {
        "intro": (stem + "_intro.mp4", "0", loop_from),
        "loop": (stem + "_loop.mp4", loop_from, loop_to - loop_from),
        "outro": (stem + "_outro.mp4", loop_to, None),
    }
    for key, (path, start, length) in parts.items():
        args = [FFMPEG, "-v", "error", "-y",
                "-ss", str(start), "-i", out,
                "-map", "0:v:0", "-map", "0:a:0", "-c", "copy"]
        if length is not None:
            args += ["-t", str(length)]
        args += [path]
        run(args)
    return {k: v[0] for k, v in parts.items()}


def main():
    os.makedirs(CLIPS, exist_ok=True)
    for job in JOBS:
        src = job["src"]
        if not os.path.exists(src):
            print("SKIP (missing source):", src)
            continue
        out = job["out"]
        info = probe(src)
        fmt = info.get("format", {})
        streams = info.get("streams", [])
        v = next((s for s in streams if s["codec_type"] == "video"), None)
        dur = float(fmt.get("duration", 0))
        print("--- {} ---".format(os.path.basename(src)))
        print("  spec: {}x{} fps={} dur={:.3f}s".format(
            v["width"], v["height"], v["r_frame_rate"], dur))

        mux_silent(src, out, job["loop_from"], job["loop_to"])
        out_info = probe(out)
        out_dur = float(out_info.get("format", {}).get("duration", 0))
        mean = volumedetect(out)
        psnr = frame_psnr(out, job["loop_from"], job["loop_to"])
        keys = keyframes_at(out, [job["loop_from"], job["loop_to"]])
        ok = (out_dur > 0 and abs(out_dur - dur) < 0.2 and mean is not None
              and float(mean) < -60 and psnr is not None and float(psnr) > 30
              and all(keys.values()))
        print("  output: dur={:.3f}s audio_mean={} dB loop_seam_psnr={} dB keyframes={} -> {}".format(
            out_dur, mean, psnr, keys, "OK" if ok else "CHECK!"))
        if not ok:
            sys.exit(1)

        parts = split_parts(out, job["loop_from"], job["loop_to"])
        part_durs = {}
        for k, pth in parts.items():
            part_durs[k] = float(probe(pth).get("format", {}).get("duration", 0))
        print("  parts: intro={:.3f}s loop={:.3f}s outro={:.3f}s".format(
            part_durs["intro"], part_durs["loop"], part_durs["outro"]))
        expect = {
            "intro": job["loop_from"],
            "loop": job["loop_to"] - job["loop_from"],
        }
        if abs(part_durs["intro"] - expect["intro"]) > 0.15 or            abs(part_durs["loop"] - expect["loop"]) > 0.15:
            print("  part durations off: expected intro={:.3f} loop={:.3f}".format(
                expect["intro"], expect["loop"]))
            sys.exit(1)

    print("voice clips ready")


if __name__ == "__main__":
    main()
