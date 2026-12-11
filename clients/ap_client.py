# -*- coding: utf-8 -*-
"""AgentPresence official Python client (reference implementation).

Local control plane + signal plane wrapper for the Agent Presence desktop
companion. HASHI FC or any compatible agentic system can import this file
directly. Zero third-party dependencies (stdlib only), Python 3.8+.

Protocol highlights (SPEC-AgentPresence.md §4):

- HTTP control plane:  http://127.0.0.1:7740, every request carries the
  `X-AP-Token` header. Token lives at ``%APPDATA%\\AgentPresence\\ap-token``.
- WebSocket signal plane: ``ws://127.0.0.1:7740/v1/ws?token=...``. The server
  sends a ``hello`` right after connect, then a ``{"type":"ping"}`` text
  message every 30 seconds; the client must answer with the literal text
  ``pong`` (this class does that automatically) or the socket is dropped.
- Error model: error bodies are ``{"error": {"code", "message"}}``. HTTP 401
  means a wrong token. Connection refused / port closed / missing token file
  are all raised as :class:`ApUnavailable` so integrations can fail open.

Quick start::

    from ap_client import AgentPresence, ApError, ApUnavailable, ApAuthError

    ap = AgentPresence()                    # reads %APPDATA%\\AgentPresence\\ap-token
    ap.ready()                              # {'ready': True, 'phase': 'night', ...}
    ap.call_incoming()                      # video call arrives -> she leaves, seat freezes
    ap.call_ended()                         # call hangs up  -> she walks back
    receipt = ap.speak(audio_path=r"C:\\tmp\\reply.mp3")   # voice reply, visuals loop-fitted

    with ap.websocket() as ws:              # subscribe to the signal plane
        msg = ws.wait_for("event.ended", timeout=20)
"""

from __future__ import annotations

import base64
import json
import os
import socket
import struct
import threading
import time
import urllib.error
import urllib.parse
import urllib.request

__all__ = ["AgentPresence", "ApWebSocket", "ApError", "ApUnavailable", "ApAuthError"]

DEFAULT_BASE_URL = os.environ.get("AP_BASE_URL", "http://127.0.0.1:7740")


class ApError(Exception):
    """An API-level error the server reported (HTTP status + error code)."""

    def __init__(self, status, code=None, message=""):
        self.status = status
        self.code = code or "unknown"
        self.message = message or ""
        super().__init__("AgentPresence error %s (%s): %s" % (status, self.code, self.message))


class ApAuthError(ApError):
    """HTTP 401: the token is missing or wrong."""


class ApUnavailable(ApError):
    """AgentPresence is not reachable (not running, port closed, token file
    missing, ...). Integrations should treat this as fail-open: log it and
    continue with their normal behavior."""


def _decode(raw: bytes):
    if not raw:
        return None
    try:
        return json.loads(raw.decode("utf-8"))
    except (ValueError, UnicodeDecodeError):
        return raw.decode("utf-8", "replace")


class ApWebSocket:
    """Minimal stdlib WebSocket client tuned to the /v1/ws signal plane.

    Auto-answers the server's ``{"type":"ping"}`` keepalive with the text
    ``pong`` (the server checks this text and drops idle sockets after 60s).
    Every JSON message received is appended to :attr:`seen`, so assertions
    are order-agnostic: ``wait_for`` scans history first, then live frames.
    """

    def __init__(self, url, token=None, timeout=5.0, debug=False):
        parts = urllib.parse.urlsplit(url)
        if parts.scheme not in ("ws", "wss"):
            raise ValueError("ws:// or wss:// URL required")
        self.url = url
        self.timeout = timeout
        self.debug = debug
        self.pings = 0            # server keepalive pings answered
        self.closed = False
        self.seen = []            # every received JSON message, in order
        self._buffer = b""
        self._lock = threading.Lock()

        use_ssl = parts.scheme == "wss"
        host = parts.hostname
        port = parts.port or (443 if use_ssl else 80)
        sock = socket.create_connection((host, port), timeout=timeout)
        if use_ssl:
            import ssl
            sock = ssl.create_default_context().wrap_socket(sock, server_hostname=host)
        self._sock = sock

        query = parts.query
        if token and "token=" not in query:
            query = ("&" if query else "") + "token=" + urllib.parse.quote(token)
        path = parts.path or "/"
        if query:
            path += "?" + query

        key = base64.b64encode(os.urandom(16)).decode("ascii")
        headers = {
            "Host": "%s:%d" % (host, port),
            "Upgrade": "websocket",
            "Connection": "Upgrade",
            "Sec-WebSocket-Key": key,
            "Sec-WebSocket-Version": "13",
        }
        request = "GET %s HTTP/1.1\r\n" % path
        request += "".join("%s: %s\r\n" % (k, v) for k, v in headers.items())
        request += "\r\n"
        self._sock.sendall(request.encode("utf-8"))

        head = self._read_until(b"\r\n\r\n")
        status_line = head.split(b"\r\n", 1)[0].decode("latin-1", "replace")
        if " 101" not in status_line:
            self._sock.close()
            if " 401" in status_line:
                raise ApAuthError(401, "unauthorized", "websocket token rejected")
            raise ApError(0, "ws_handshake_failed", status_line.strip())

    # ---- frame plumbing (client frames are always masked) ----

    def _read_exact(self, n: int) -> bytes:
        while len(self._buffer) < n:
            chunk = self._sock.recv(max(8192, n - len(self._buffer)))
            if not chunk:
                raise ApUnavailable(0, "ws_closed", "socket closed mid-frame")
            self._buffer += chunk
        data, self._buffer = self._buffer[:n], self._buffer[n:]
        return data

    def _read_until(self, marker: bytes) -> bytes:
        while marker not in self._buffer:
            chunk = self._sock.recv(8192)
            if not chunk:
                raise ApUnavailable(0, "ws_closed", "socket closed during handshake")
            self._buffer += chunk
        data, self._buffer = self._buffer.split(marker, 1)
        return data + marker

    def _read_frame(self):
        with self._lock:
            b1, b2 = self._read_exact(2)
            opcode = b1 & 0x0F
            masked = bool(b2 & 0x80)
            length = b2 & 0x7F
            if length == 126:
                length = struct.unpack(">H", self._read_exact(2))[0]
            elif length == 127:
                length = struct.unpack(">Q", self._read_exact(8))[0]
            mask = self._read_exact(4) if masked else b""
            payload = self._read_exact(length) if length else b""
            if masked:
                payload = bytes(c ^ mask[i % 4] for i, c in enumerate(payload))
            return opcode, payload

    def _send_frame(self, opcode: int, payload: bytes):
        mask = os.urandom(4)
        length = len(payload)
        if length < 126:
            header = bytes([0x80 | opcode, 0x80 | length])
        elif length < 65536:
            header = bytes([0x80 | opcode, 0x80 | 126]) + struct.pack(">H", length)
        else:
            header = bytes([0x80 | opcode, 0x80 | 127]) + struct.pack(">Q", length)
        masked = bytes(c ^ mask[i % 4] for i, c in enumerate(payload))
        with self._lock:
            self._sock.sendall(header + mask + masked)

    # ---- public surface ----

    def send(self, text_or_obj):
        """Send text. dict/list objects are JSON-encoded; the literal string
        ``"pong"`` (keepalive answer) is sent raw as the server expects."""
        if isinstance(text_or_obj, (dict, list)):
            text = json.dumps(text_or_obj, ensure_ascii=False)
        else:
            text = str(text_or_obj)
        self._send_frame(0x1, text.encode("utf-8"))

    def recv(self, timeout=None):
        """Return the next JSON message dict, or None on timeout/close.

        Keepalive pings are consumed and answered internally and never
        returned to the caller."""
        deadline = None if timeout is None else time.monotonic() + timeout
        while True:
            remaining = None
            if deadline is not None:
                remaining = max(0.0, deadline - time.monotonic())
                if remaining <= 0:
                    return None
            self._sock.settimeout(remaining if remaining is not None else self.timeout)
            try:
                opcode, payload = self._read_frame()
            except (socket.timeout, TimeoutError):
                return None
            if opcode == 0x8:      # close
                self.closed = True
                return None
            if opcode == 0x9:      # protocol ping -> pong
                self.pings += 1
                self._send_frame(0xA, payload)
                continue
            if opcode == 0xA:      # protocol pong
                continue
            if opcode in (0x1, 0x2):   # text / binary
                text = payload.decode("utf-8", "replace")
                try:
                    msg = json.loads(text)
                except ValueError:
                    msg = {"type": "_raw", "text": text}
                # server keepalive is a TEXT message {"type":"ping"}; answer
                # with the literal text "pong" (not a JSON document).
                if isinstance(msg, dict) and msg.get("type") == "ping":
                    self.pings += 1
                    self._send_frame(0x1, b"pong")
                    continue
                self.seen.append(msg)
                if self.debug:
                    print("[ws] %s" % text[:240])
                return msg

    def wait_for(self, event_types, timeout=10.0, predicate=None):
        """Return the first message (seen or new) whose ``type`` is in
        ``event_types`` and that satisfies the optional ``predicate(msg)``,
        or None if the deadline passes."""
        if isinstance(event_types, str):
            event_types = [event_types]
        deadline = time.monotonic() + timeout
        for msg in self.seen:
            if msg.get("type") in event_types and (predicate is None or predicate(msg)):
                return msg
        while True:
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                return None
            msg = self.recv(timeout=remaining)
            if msg is None:
                continue
            if msg.get("type") in event_types and (predicate is None or predicate(msg)):
                return msg

    def close(self):
        try:
            self._send_frame(0x8, struct.pack(">H", 1000))
        except Exception:
            pass
        try:
            self._sock.close()
        except Exception:
            pass
        self.closed = True

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.close()
        return False


class AgentPresence:
    """HTTP control plane client for the local AgentPresence API."""

    def __init__(self, base_url=DEFAULT_BASE_URL, token=None, timeout=5.0):
        self.base_url = base_url.rstrip("/")
        self.timeout = timeout
        self._token = self._resolve_token(token)

    # ---- token resolution ----

    @staticmethod
    def token_file_path():
        env = os.environ.get("AP_TOKEN_FILE")
        if env:
            return env
        appdata = os.environ.get("APPDATA", "")
        return os.path.join(appdata, "AgentPresence", "ap-token")

    @staticmethod
    def _resolve_token(token):
        if token:
            return token.strip()
        env = os.environ.get("AP_TOKEN")
        if env:
            return env.strip()
        path = AgentPresence.token_file_path()
        try:
            with open(path, "r", encoding="utf-8") as f:
                value = f.read().strip()
            if value:
                return value
        except OSError:
            pass
        raise ApUnavailable(
            0, "token_not_found",
            "no API token at %s; start AgentPresence once to generate it" % path)

    # ---- HTTP core ----

    def _request(self, method, path, json_body=None, raw_body=None, content_type=None):
        url = self.base_url + path
        headers = {"X-AP-Token": self._token, "Accept": "application/json"}
        data = None
        if json_body is not None:
            data = json.dumps(json_body, ensure_ascii=False).encode("utf-8")
            headers["Content-Type"] = "application/json; charset=utf-8"
        elif raw_body is not None:
            data = raw_body
            headers["Content-Type"] = content_type or "application/octet-stream"
        request = urllib.request.Request(url, data=data, headers=headers, method=method)
        try:
            with urllib.request.urlopen(request, timeout=self.timeout) as resp:
                return resp.status, _decode(resp.read())
        except urllib.error.HTTPError as e:
            raw = b""
            try:
                raw = e.read()
            except Exception:
                pass
            payload = _decode(raw)
            code, message = None, None
            if isinstance(payload, dict) and isinstance(payload.get("error"), dict):
                code = payload["error"].get("code")
                message = payload["error"].get("message")
            if e.code == 401:
                raise ApAuthError(e.code, code or "unauthorized",
                                  message or "missing or wrong X-AP-Token") from None
            raise ApError(e.code, code or "http_error",
                          message or "HTTP %s" % e.code) from None
        except (urllib.error.URLError, socket.timeout, TimeoutError,
                ConnectionError, OSError) as e:
            raise ApUnavailable(
                0, "unavailable",
                "AgentPresence not reachable at %s: %s" % (self.base_url, e)) from None

    # ---- convenience ----

    def available(self):
        """Fail-open probe: True only when AP is up and the token is valid."""
        try:
            return bool(self.ready().get("ready"))
        except ApError:
            return False

    # ---- API endpoints (SPEC §4) ----

    def ready(self):
        _, body = self._request("GET", "/v1/ready")
        return body

    def status(self):
        _, body = self._request("GET", "/v1/status")
        return body

    def capabilities(self):
        _, body = self._request("GET", "/v1/capabilities")
        return body

    def agent(self):
        _, body = self._request("GET", "/v1/agent")
        return body

    def packs(self):
        _, body = self._request("GET", "/v1/agent/packs")
        return body

    def activate_pack(self, pack_id):
        _, body = self._request("POST", "/v1/agent/activate",
                                json_body={"pack_id": pack_id})
        return body

    def hashi_instance_binding(self):
        """Return the singular HASHI instance selected by AP."""
        _, body = self._request("GET", "/v1/hashi")
        return body

    def set_hashi_instance_binding(self, instance_id, base_url):
        """Bind AP ingress to one loopback HASHI Backend API."""
        _, body = self._request("PUT", "/v1/hashi", json_body={
            "instance_id": str(instance_id),
            "base_url": str(base_url),
        })
        return body

    def clear_hashi_instance_binding(self):
        """Remove AP's HASHI instance; text and PTT then fail closed."""
        return self.set_hashi_instance_binding("", "")

    def clips(self):
        _, body = self._request("GET", "/v1/clips")
        return body

    def events(self):
        _, body = self._request("GET", "/v1/events")
        return body

    def presence(self):
        _, body = self._request("GET", "/v1/presence")
        return body

    def update_presence(self, form=None, display=None, paused=None, volume=None,
                        audio_output_mode=None, companion_visible=None):
        body = {}
        if form is not None:
            body["form"] = form
        if display is not None:
            body["display"] = display
        if paused is not None:
            body["paused"] = bool(paused)
        if volume is not None:
            body["volume"] = int(volume)
        if audio_output_mode is not None:
            body["audio_output_mode"] = audio_output_mode
        if companion_visible is not None:
            body["companion_visible"] = bool(companion_visible)
        _, payload = self._request("PUT", "/v1/presence", json_body=body)
        return payload

    def schedule(self):
        _, body = self._request("GET", "/v1/presence/schedule")
        return body

    def update_schedule(self, day_start, night_start, sunset_duration_seconds):
        _, body = self._request("PUT", "/v1/presence/schedule", json_body={
            "day_start": day_start,
            "night_start": night_start,
            "sunset_duration_seconds": int(sunset_duration_seconds),
        })
        return body

    def frequency(self):
        _, body = self._request("GET", "/v1/events/frequency")
        return body

    def update_frequency(self, preset=None, probability=None, mean_interval_minutes=None):
        body = {}
        if preset is not None:
            body["preset"] = preset
        if probability is not None:
            body["probability"] = float(probability)
        if mean_interval_minutes is not None:
            body["mean_interval_minutes"] = float(mean_interval_minutes)
        _, payload = self._request("PUT", "/v1/events/frequency", json_body=body)
        return payload

    def trigger_event(self, event_id, reason=None):
        body = {"reason": reason} if reason else {}
        _, payload = self._request("POST", "/v1/events/%s/trigger" % event_id,
                                   json_body=body)
        return payload

    def preview_event(self, event_id):
        _, payload = self._request("POST", "/v1/events/preview",
                                   json_body={"event_id": event_id})
        return payload

    def release_hold(self):
        _, payload = self._request("POST", "/v1/events/hold/release")
        return payload

    def voice(self):
        _, body = self._request("GET", "/v1/voice")
        return body

    def update_voice(self, voice_id=None, enabled=None):
        body = {}
        if voice_id is not None:
            body["voice_id"] = voice_id
        if enabled is not None:
            body["enabled"] = bool(enabled)
        _, payload = self._request("PUT", "/v1/voice", json_body=body)
        return payload

    def speak(self, audio_path=None, data=None, content_type=None):
        """Queue an agent voice reply. Either point at a local audio file
        (mp3/wav/m4a/ogg/webm/flac) or hand over raw audio bytes with an
        audio/* content type. Returns the receipt:
        {speak_id, clip, duration_seconds, loop_from, loop_to, loop_count, playing}."""
        if audio_path:
            _, payload = self._request("POST", "/v1/voice/speak",
                                       json_body={"audio_path": str(audio_path)})
            return payload
        if data is None:
            raise ApError(400, "bad_request", "audio_path or data is required")
        _, payload = self._request("POST", "/v1/voice/speak", raw_body=data,
                                   content_type=content_type or "audio/wav")
        return payload

    def call_incoming(self):
        """Semantic video-call start: the active pack's answer event for the
        current phase takes the stage (she leaves, the seat freezes).
        Returns {accepted, event_id, phase}. 409 call_in_progress if busy."""
        _, payload = self._request("POST", "/v1/call/incoming")
        return payload

    def call_ended(self):
        """Semantic video-call end. Idempotent, always 200:
        {call_ended, action} with action in released | deferred | none."""
        _, payload = self._request("POST", "/v1/call/ended")
        return payload

    def websocket(self, events=None, timeout=5.0, debug=False):
        """Open the WS signal plane. ``events`` is an optional iterable of
        glob patterns (e.g. ['call.*', 'voice.*']); None subscribes to all."""
        query = ""
        if events:
            if isinstance(events, str):
                events = [events]
            query = "?events=" + ",".join(events)
        url = (self.base_url
               .replace("http://", "ws://")
               .replace("https://", "wss://")
               + "/v1/ws" + query)
        return ApWebSocket(url, token=self._token, timeout=timeout, debug=debug)
