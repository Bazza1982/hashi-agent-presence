#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
validate_pack.py — Agent Presence 角色包一键校验器 (SPEC-AgentPresence.md §3.8)

用法:
    python validate_pack.py <pack目录>

校验项:
  1. pack.json 存在、schema=ap-pack/1、id 合法、kind 合法、extension 必须 extends
  2. 场景四件套齐全 (scenes/{day,night,sunset}.mp4 + .png；扩展包跳过)
  3. 事件表 (events/manifest.json, ap-events/1.x)：每个事件 phase/kind/clips 合法、
     片段文件存在、路径不逃逸包目录
  4. 包内无任何可执行文件/脚本
  5. ffprobe 抽查：可解码、H.264；分辨率/帧率/音频规格偏差记 WARN
  6. 键盘瞬态启发式检查 (事件片段不应含打字声，参考 docs/SOP-EventAssets.md)

退出码: 0 = 无 FAIL (WARN 允许)，1 = 有 FAIL 或用法错误。
"""
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile

BANNED_EXT = {".exe", ".dll", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".jse",
              ".msi", ".com", ".scr", ".pif", ".py", ".sh", ".reg"}
ID_RE = re.compile(r"^[a-z0-9][a-z0-9-]{1,63}$")
EVENT_ID_RE = re.compile(r"^[a-z0-9_]+$")
SCENES = ("day", "night", "sunset")

failures = 0
warnings = 0


def line(level, msg):
    global failures, warnings
    if level == "FAIL":
        failures += 1
    elif level == "WARN":
        warnings += 1
    print(f"{level:4} {msg}")


def find_ffprobe():
    cand = shutil.which("ffprobe")
    if cand:
        return cand
    base = os.path.expandvars(
        r"%LOCALAPPDATA%\Microsoft\WinGet\Packages")
    for root, _dirs, files in os.walk(base):
        if "ffprobe.exe" in files:
            return os.path.join(root, "ffprobe.exe")
    return None


def ffprobe_json(path):
    fp = find_ffprobe()
    if not fp:
        return None
    try:
        out = subprocess.run(
            [fp, "-v", "error", "-print_format", "json",
             "-show_streams", "-show_format", path],
            capture_output=True, text=True, timeout=60)
        if out.returncode != 0:
            return {"error": out.stderr.strip()}
        return json.loads(out.stdout)
    except Exception as e:  # noqa: BLE001
        return {"error": str(e)}


def probe_media(rel, path, require_audio=True):
    info = ffprobe_json(path)
    if info is None:
        line("WARN", f"{rel}: ffprobe 不可用，跳过规格抽查")
        return
    if "error" in info:
        line("FAIL", f"{rel}: 无法解码 ({info['error'][:120]})")
        return
    streams = info.get("streams", [])
    v = next((s for s in streams if s.get("codec_type") == "video"), None)
    a = next((s for s in streams if s.get("codec_type") == "audio"), None)
    if v is None:
        line("FAIL", f"{rel}: 没有视频流")
        return
    if v.get("codec_name") not in ("h264", "avc1"):
        line("WARN", f"{rel}: 视频编码 {v.get('codec_name')} (规范: H.264)")
    w, h = v.get("width"), v.get("height")
    if (w, h) != (1280, 720):
        line("WARN", f"{rel}: 分辨率 {w}x{h} (规范: 1280x720)")
    fps = v.get("avg_frame_rate", "0/1")
    try:
        num, den = fps.split("/")
        fps_v = float(num) / float(den) if float(den) else 0
        if fps_v and abs(fps_v - 24) > 1.5:
            line("WARN", f"{rel}: 帧率 {fps_v:.2f} (规范: 24fps)")
    except ValueError:
        pass
    dur = float(info.get("format", {}).get("duration", 0) or 0)
    if dur <= 0:
        line("FAIL", f"{rel}: 时长不可读")
    if require_audio:
        if a is None:
            line("WARN", f"{rel}: 无音轨")
        else:
            if a.get("codec_name") not in ("aac", "mp3", "opus"):
                line("WARN", f"{rel}: 音频编码 {a.get('codec_name')} (规范: AAC)")
            if a.get("sample_rate") != "44100":
                line("WARN", f"{rel}: 采样率 {a.get('sample_rate')} (规范: 44100)")
            if a.get("channels") != 2:
                line("WARN", f"{rel}: 声道数 {a.get('channels')} (规范: 立体声)")


def detect_keyboard_clicks(rel, path):
    """启发式键盘瞬态检测：高通包络上找 <45ms 的短促宽带瞬态。
    参考 scripts/clean_event_audio.py 的门限思路；命中只记 WARN，交由
    SOP 工具链做最终清洗。"""
    try:
        import numpy as np  # noqa: PLC0415
    except ImportError:
        return
    fp = find_ffprobe()
    ffm = fp.replace("ffprobe.exe", "ffmpeg.exe") if fp else None
    if not ffm:
        return
    with tempfile.TemporaryDirectory() as td:
        wav = os.path.join(td, "probe.wav")
        r = subprocess.run(
            [ffm, "-v", "error", "-i", path, "-map", "0:a:0", "-ac", "1",
             "-ar", "44100", "-f", "f32le", wav],
            capture_output=True, timeout=120)
        if r.returncode != 0 or not os.path.exists(wav):
            return  # 无音轨或不支持，跳过
        x = np.fromfile(wav, dtype=np.float32)
        if x.size < 44100:
            return
        # 1.2kHz 高通：打字点击是短促宽带脉冲，去掉低频房间音更容易看到
        from scipy.signal import butter, filtfilt  # noqa: PLC0415
        b, a = butter(4, 1200 / 22050, btype="high")
        y = filtfilt(b, a, x)
        env = np.abs(y)
        win = int(0.010 * 44100)
        env = np.convolve(env, np.ones(win) / win, mode="same")
        noise = np.median(env)
        thr = max(noise * 12.0, np.percentile(env, 99.9) * 0.8)
        hits = 0
        above = env > thr
        i = 0
        while i < len(above):
            if above[i]:
                j = i
                while j < len(above) and above[j]:
                    j += 1
                dur = (j - i) / 44100
                if dur < 0.045:
                    hits += 1
                i = j
            else:
                i += 1
        if hits > 3:
            line("WARN", f"{rel}: 检出约 {hits} 个疑似键盘瞬态 (先用 "
                         f"scripts/clean_event_audio.py 复核；确认后加 --apply 清洗)")


def validate_call_assets(pack_dir, expected_phases=None, subdir="call"):
    """Optional prepared call-idle library; this is not a runtime binding."""
    import hashlib
    from pathlib import Path
    call_root = (Path(pack_dir) / subdir).resolve()
    manifest = call_root / "manifest.json"
    if not manifest.is_file():
        return
    try:
        catalog = json.loads(manifest.read_text(encoding="utf-8"))
        if (catalog.get("catalogue_version") != 1 or
                catalog.get("purpose") != "call_idle_asset_library" or
                catalog.get("status") != "prepared_only" or
                catalog.get("runtime_binding") != "pending"):
            line("FAIL", "call assets: invalid prepared-library declaration")
            return
        phases = catalog.get("phases", {})
        if not isinstance(phases, dict) or set(phases) != set(expected_phases or ("day", "night")):
            line("FAIL", "call assets: phases must match the character mode")
            return
        for phase, entry in phases.items():
            if (entry.get("phase") != phase or entry.get("id") != "call.idle." + phase or
                    entry.get("loop") is not True or entry.get("muted") is not True):
                line("FAIL", f"call assets/{phase}: expected muted, phase-matched idle loop")
            for key, hashkey in (("path", "sha256"), ("poster", "poster_sha256"),
                                 ("videotts_reference", "reference_sha256")):
                relative = entry.get(key, "")
                if (not isinstance(relative, str) or not relative or
                        not relative.isascii() or any(c.isspace() for c in relative)):
                    line("FAIL", f"call assets/{phase}: invalid {key}")
                    continue
                path = (call_root / relative).resolve()
                if not path.is_relative_to(call_root) or not path.is_file():
                    line("FAIL", f"call assets/{phase}: missing or escaped {key}")
                    continue
                if hashlib.sha256(path.read_bytes()).hexdigest() != entry.get(hashkey):
                    line("FAIL", f"call assets/{phase}: {key} hash mismatch")
                if key == "path":
                    probe_media(f"call/{phase}", str(path))
                elif key == "videotts_reference":
                    streams = ffprobe_json(str(path)).get("streams", [])
                    image = next((s for s in streams if s.get("codec_type") == "video"), {})
                    if (image.get("width"), image.get("height")) != (512, 288):
                        line("FAIL", f"call assets/{phase}: expected 512x288 reference")
        line("INFO", "Call idle assets: " + "/".join(phases) + " validated for runtime binding")
    except (ValueError, TypeError, AttributeError, KeyError, OSError) as exc:
        line("FAIL", f"call assets catalogue: {exc}")


def validate_call_transitions(pack_dir, expected_phases=None, subdir="call"):
    """Optional, prepared enter/exit media; no Call runtime adoption is implied."""
    import hashlib
    from pathlib import Path
    call_root = (Path(pack_dir) / subdir).resolve()
    manifest = call_root / "transitions.json"
    if not manifest.is_file():
        return
    try:
        catalog = json.loads(manifest.read_text(encoding="utf-8"))
        if (catalog.get("catalogue_version") != 1 or
                catalog.get("purpose") != "call_transition_asset_library" or
                catalog.get("status") != "prepared_only" or
                catalog.get("runtime_binding") != "pending"):
            line("FAIL", "call transitions: invalid prepared-library declaration")
            return
        phases = catalog.get("phases", {})
        if not isinstance(phases, dict) or not phases or not set(phases) <= set(expected_phases or ("day", "night")):
            line("FAIL", "call transitions: invalid phases")
            return
        for phase, actions in phases.items():
            if not isinstance(actions, dict) or set(actions) != {"enter", "exit"}:
                line("FAIL", f"call transitions/{phase}: expected enter and exit")
                continue
            for action, entry in actions.items():
                label = f"call transitions/{phase}/{action}"
                if (entry.get("id") != f"call.{action}.{phase}" or entry.get("phase") != phase or
                        entry.get("action") != action or entry.get("loop") is not False or
                        entry.get("muted") is not True):
                    line("FAIL", label + ": expected muted, non-looping, phase-matched transition")
                for key in ("path", "poster", "end_poster"):
                    relative = entry.get(key, "")
                    if (not isinstance(relative, str) or not relative or
                            not relative.isascii() or any(c.isspace() for c in relative)):
                        line("FAIL", label + f": invalid {key}")
                        continue
                    path = (call_root / relative).resolve()
                    if not path.is_relative_to(call_root) or not path.is_file():
                        line("FAIL", label + f": missing or escaped {key}")
                        continue
                    hashkey = "sha256" if key == "path" else key + "_sha256"
                    if hashlib.sha256(path.read_bytes()).hexdigest() != entry.get(hashkey):
                        line("FAIL", label + f": {key} hash mismatch")
                    if key == "path":
                        probe_media(label, str(path))
                        media = ffprobe_json(str(path))
                        video = next((s for s in media.get("streams", []) if s.get("codec_type") == "video"), {})
                        if (int(video.get("nb_frames", 0)) != entry.get("video_frames") or
                                abs(float(video.get("duration", 0)) - entry.get("duration_seconds", 0)) > .001):
                            line("FAIL", label + ": frame count or duration differs from catalogue")
        line("INFO", "Call transitions: " + "/".join(phases) + " validated for runtime binding")
    except (ValueError, TypeError, AttributeError, KeyError, OSError) as exc:
        line("FAIL", f"call transitions catalogue: {exc}")


def validate_pack(pack_dir):
    pack_dir = os.path.abspath(pack_dir)
    line("INFO", f"校验角色包: {pack_dir}")

    # 1. pack.json
    pj = os.path.join(pack_dir, "pack.json")
    if not os.path.isfile(pj):
        line("FAIL", "缺少 pack.json")
        return
    try:
        with open(pj, "r", encoding="utf-8") as f:
            pack = json.load(f)
    except (json.JSONDecodeError, UnicodeDecodeError) as e:
        line("FAIL", f"pack.json 不可解析: {e}")
        return

    private_marker = os.path.join(pack_dir, ".private")
    if os.path.lexists(private_marker) and (not os.path.isfile(private_marker) or os.path.islink(private_marker)):
        line("FAIL", ".private 必须是普通文件")
    line("INFO", "visibility=" + ("private" if os.path.isfile(private_marker) else "public"))

    schema = pack.get("schema", "")
    media_mode = pack.get("media_mode", "video")
    images = media_mode == "image_sequence"
    if media_mode not in ("video", "image_sequence"):
        line("FAIL", f"media_mode 不兼容: '{media_mode}'")
    if not (schema == "ap-pack/2" if images else str(schema).startswith("ap-pack/1")):
        line("FAIL", f"schema 不兼容: '{schema}' (video=ap-pack/1, image_sequence=ap-pack/2)")
    pid = str(pack.get("id", ""))
    if not ID_RE.match(pid):
        line("FAIL", f"id 非法: '{pid}'")
    kind = pack.get("kind", "")
    if kind not in ("full", "simple", "extension"):
        line("FAIL", f"kind 非法: '{kind}'")
    extends = pack.get("extends")
    if kind == "extension" and not extends:
        line("FAIL", "扩展包必须声明 extends")
    if kind == "simple" and extends:
        line("FAIL", "简化包不能继承另一人物身份")
    allowed_phases = {"simple"} if kind == "simple" else {"day", "night"}
    if kind == "extension": allowed_phases.add("simple")
    if kind == "full" and extends:
        line("WARN", "完整包声明了 extends（会被忽略）")
    location = pack.get("location")
    if location is not None and not isinstance(location, str):
        line("FAIL", "location 必须为字符串或 null")
    elif not location or not location.strip():
        line("INFO", "未声明地点；独立角色回落 PLANET_EARTH，事件扩展包继承基础角色地点")
    else:
        line("INFO", f"location={location.strip()}")
    name = pack.get("name")
    if not isinstance(name, dict) or not any(
            str(v).strip() for v in name.values()):
        line("FAIL", "缺少三语 name")
    if not pack.get("version") or not pack.get("ap_version_min"):
        line("WARN", "缺少 version / ap_version_min (仅审计用途)")
    line("INFO", f"pack id={pid} kind={kind} version={pack.get('version', '?')}")

    # 2. 可执行内容
    for root, _dirs, files in os.walk(pack_dir):
        for f in files:
            ext = os.path.splitext(f)[1].lower()
            if ext in BANNED_EXT:
                line("FAIL", f"包内含可执行内容: {os.path.relpath(os.path.join(root, f), pack_dir)}")

    if images:
        from validate_frame_pack import validate_frames
        validate_frames(pack_dir, pack, line)
        return

    # 3. 场景四件套 (仅完整包)
    if kind in ("full", "simple"):
        scene_slots = ("simple",) if kind == "simple" else SCENES
        for s in scene_slots:
            for ext in (".mp4", ".png"):
                p = os.path.join(pack_dir, "scenes", s + ext)
                if not os.path.isfile(p):
                    line("FAIL", f"缺少场景文件 scenes/{s}{ext}")
        for s in scene_slots:
            mp4 = os.path.join(pack_dir, "scenes", s + ".mp4")
            if os.path.isfile(mp4):
                probe_media(f"scenes/{s}.mp4", mp4, require_audio=True)

    # 4. 事件表
    mf = os.path.join(pack_dir, "events", "manifest.json")
    if kind in ("full", "simple") and not os.path.isfile(mf):
        line("FAIL", "缺少 events/manifest.json")
    if os.path.isfile(mf):
        try:
            with open(mf, "r", encoding="utf-8") as f:
                manifest = json.load(f)
        except (json.JSONDecodeError, UnicodeDecodeError) as e:
            line("FAIL", f"events/manifest.json 不可解析: {e}")
            manifest = None
        if manifest is not None:
            mver = manifest.get("schema_version", "")
            if not str(mver).startswith("ap-events/1"):
                if str(mver).startswith("hashiko-events/"):
                    line("WARN", f"旧版事件 schema '{mver}' (升级为 ap-events/1.0)")
                else:
                    line("FAIL", f"事件 schema 不兼容: '{mver}' (需要 ap-events/1.x)")
            events = manifest.get("events", [])
            line("INFO", f"事件数: {len(events)}")
            ids = set()
            for ev in events:
                eid = str(ev.get("id", ""))
                if not EVENT_ID_RE.match(eid):
                    line("FAIL", f"事件 id 非法: '{eid}'")
                if eid in ids:
                    line("FAIL", f"事件 id 重复: {eid}")
                ids.add(eid)
                if ev.get("phase") not in allowed_phases:
                    line("FAIL", f"事件 {eid}: phase 与人物模式不符 ({sorted(allowed_phases)})")
                if ev.get("kind") not in ("periodic", "conditional"):
                    line("FAIL", f"事件 {eid}: kind 非法 (periodic|conditional)")
                if ev.get("kind") == "conditional" and not ev.get("condition"):
                    line("FAIL", f"事件 {eid}: conditional 必须声明 condition")
                clips = ev.get("clips") or []
                if not clips:
                    line("FAIL", f"事件 {eid}: 没有片段")
                for c in clips:
                    hold_loop = c.get("hold_loop")
                    if hold_loop is not None:
                        if not c.get("end_hold") or c.get("loop"):
                            line("FAIL", f"事件 {eid}: hold_loop 必须配合单次离场和 end_hold")
                        if not isinstance(hold_loop,str) or not hold_loop.strip():
                            line("FAIL", f"事件 {eid}: hold_loop 路径必须为非空文字")
                        else:
                            loop_full=os.path.abspath(os.path.join(os.path.dirname(mf),hold_loop))
                            if not os.path.normcase(loop_full).startswith(os.path.normcase(pack_dir)+os.sep):
                                line("FAIL", f"事件 {eid}: hold_loop 路径逃逸包目录")
                            elif not os.path.isfile(loop_full):
                                line("FAIL", f"事件 {eid}: hold_loop 片段缺失")
                            else:
                                probe_media(f"events/{eid}/hold_loop",loop_full,require_audio=True)
                    cpath = str(c.get("path", ""))
                    full = os.path.abspath(os.path.join(
                        os.path.dirname(mf), cpath))
                    pack_norm = os.path.normcase(pack_dir)
                    if not os.path.normcase(full).startswith(pack_norm + os.sep):
                        line("FAIL", f"事件 {eid}: 片段路径逃逸包目录: {cpath}")
                    elif not os.path.isfile(full):
                        line("FAIL", f"事件 {eid}: 片段缺失: {cpath}")
                    else:
                        # 抽查每个事件的第一个片段
                        if c is clips[0]:
                            probe_media(f"events/{eid}", full, require_audio=True)
                            if ev.get("kind") != "conditional":
                                detect_keyboard_clicks(f"events/{eid}", full)

    # Fixed entry animations are optional phase-matched, single-shot event references.
    boot = pack.get("boot") or {}
    if not isinstance(boot, dict):
        line("FAIL", "boot 必须为对象")
    elif boot:
        event_defs = manifest.get("events", []) if os.path.isfile(mf) and manifest else []
        for key, event_id in boot.items():
            phase = key.removeprefix("greeting_")
            declaration = next((e for e in event_defs if e.get("id") == event_id), None)
            clips = declaration.get("clips", []) if declaration else []
            if (key not in {"greeting_day", "greeting_night", "greeting_simple"} or phase not in allowed_phases or
                    not declaration or declaration.get("kind") != "periodic" or declaration.get("phase") != phase or
                    len(clips) != 1 or clips[0].get("loop") or clips[0].get("end_hold")):
                line("FAIL", f"boot/{key}: 需要同场景的单次随机动作引用")
            else:
                line("INFO", f"boot/{key}={event_id}")

    # 5. voice (可选)
    vp = os.path.join(pack_dir, "voice", "voice.json")
    if os.path.isfile(vp):
        try:
            with open(vp, "r", encoding="utf-8") as f:
                voice = json.load(f)
            if not str(voice.get("schema", "")).startswith("ap-voice/1"):
                line("FAIL", f"voice schema 不兼容: '{voice.get('schema')}'")
            from pathlib import Path
            for phase, decl in (voice.get("speak") or {}).items():
                if phase not in allowed_phases:
                    line("FAIL", f"speak/{phase}: phase 与人物模式不符")
                main = (Path(vp).parent / decl.get("clip", "")).resolve()
                if not main.is_relative_to(Path(pack_dir).resolve()) or not main.is_file():
                    line("FAIL", f"speak/{phase}: 缺少或逃逸主片")
                    continue
                durations = {}
                for part in ("intro", "loop", "outro"):
                    path = main.with_stem(main.stem + "_" + part)
                    if not path.is_file():
                        line("FAIL", f"speak/{phase}: 缺少 {part} 分段")
                        continue
                    media = ffprobe_json(str(path)) or {}
                    video = next((x for x in media.get("streams", []) if x.get("codec_type") == "video"), {})
                    durations[part] = float(video.get("duration", 0))
                    probe_media(f"speak/{phase}/{part}", str(path))
                if kind == "simple" and len(durations) == 3:
                    if (abs(durations["intro"] - float(decl.get("loop_from", -1))) > .05 or
                        abs(durations["loop"] - float(decl.get("loop_to", 0)) + float(decl.get("loop_from", 0))) > .05):
                        line("FAIL", f"speak/{phase}: 时间声明与预切片不符")
            if not voice.get("voices"):
                line("WARN", "voice.json 没有 voice 定义")
        except (json.JSONDecodeError, UnicodeDecodeError) as e:
            line("FAIL", f"voice.json 不可解析: {e}")

    # 6. i18n (可选)
    ip = os.path.join(pack_dir, "i18n", "strings.json")
    if os.path.isfile(ip):
        try:
            with open(ip, "r", encoding="utf-8") as f:
                json.load(f)
        except (json.JSONDecodeError, UnicodeDecodeError) as e:
            line("FAIL", f"i18n/strings.json 不可解析: {e}")

    # 7. Prepared call media (optional; separate from runtime Call).
    validate_call_assets(pack_dir, allowed_phases)
    validate_call_transitions(pack_dir, allowed_phases)
    validate_call_assets(pack_dir, allowed_phases, "call/away")
    validate_call_transitions(pack_dir, allowed_phases, "call/away")


def main():
    if len(sys.argv) != 2:
        print("用法: python validate_pack.py <pack目录>")
        return 2
    pack_dir = sys.argv[1]
    if not os.path.isdir(pack_dir):
        print(f"FAIL 目录不存在: {pack_dir}")
        return 1
    validate_pack(pack_dir)
    print("-" * 60)
    print(f"结果: {failures} FAIL, {warnings} WARN")
    return 0 if failures == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
