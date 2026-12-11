"""Run AP/HASHI Safe Voice over a real loopback HTTP boundary with synthetic input.

Use the HASHI checkout's Python environment and pass its checkout root:
  python tests/HashiIngressTests/cross_stack.py --hashi-root <HASHI checkout> --dotnet <dotnet executable>
No real Agent, microphone, provider, or user data is used.
"""
from __future__ import annotations

import argparse
import asyncio
import importlib.util
import sys
import tempfile
from pathlib import Path
from unittest.mock import AsyncMock

from aiohttp import web
from aiohttp.test_utils import TestServer


async def run(hashi_root: Path, dotnet: str) -> None:
    sys.path.insert(0, str(hashi_root))
    from orchestrator.session_store import SessionStore
    from orchestrator.voice_confirmation_transport import register_pending_voice_confirmation

    spec = importlib.util.spec_from_file_location(
        "ap_ingress_fixture", hashi_root / "tests" / "test_agentpresence_ingress.py"
    )
    if spec is None or spec.loader is None:
        raise RuntimeError("HASHI Agent Presence fixture was not found")
    fixture = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(fixture)
    project = Path(__file__).with_name("HashiIngressTests.csproj")

    with tempfile.TemporaryDirectory(prefix="hap-cross-stack-") as tmp:
        server, runtime = fixture._server(Path(tmp))
        runtime.global_config = server.global_config
        runtime.session_store = server.session_store
        runtime.workspace_dir = Path(tmp)
        runtime.startup_success = True
        runtime._safevoice_enabled = True
        runtime._should_redirect_after_transfer = lambda: False
        runtime._primary_chat_id = lambda: 7
        runtime._is_authorized_user = lambda actor: actor == 7
        runtime.enqueue_request = AsyncMock(return_value="not-expected")
        owner = SessionStore.owner_id_for(server.global_config)
        first = server.session_store.create_session(owner_id=owner, agent_id="agent1", title="first")
        second = server.session_store.create_session(owner_id=owner, agent_id="agent1", title="second")

        def bind(session):
            server.session_store.bind_primary_session(
                owner_id=owner, agent_id="agent1", session_id=session["session_id"]
            )

        bind(first)
        metadata = {
            "owner_id": owner, "session_id": first["session_id"],
            "session_surface": "agentpresence", "session_channel_key": "default",
            "session_context_generation": first["context_generation"],
        }
        pending = register_pending_voice_confirmation(
            runtime, transcript="synthetic transcript", prompt="synthetic transcript",
            audio_digest="test-digest", source="agentpresence", summary="test",
            deliver_to_telegram=False, request_metadata=metadata,
            idempotency_key="cross-stack:0", session=first,
        )

        async def switch(_request):
            bind(second)
            return web.json_response({"ok": True})

        async def restore(_request):
            bind(first)
            return web.json_response({"ok": True})

        server.app.router.add_post("/fixture/switch", switch)
        server.app.router.add_post("/fixture/restore", restore)
        try:
            async with TestServer(server.app, host="127.0.0.1") as live:
                base = str(live.make_url("/")).rstrip("/")
                proc = await asyncio.create_subprocess_exec(
                    dotnet, "run", "--project", str(project), "-c", "Release", "--",
                    "--cross-stack", base, pending["pending_id"],
                    first["session_id"], str(first["context_generation"]),
                    stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.PIPE,
                )
                try:
                    stdout, stderr = await asyncio.wait_for(proc.communicate(), timeout=90)
                except asyncio.TimeoutError:
                    proc.kill()
                    await proc.communicate()
                    raise
                print(stdout.decode("utf-8", errors="replace").strip())
                if stderr:
                    print(stderr.decode("utf-8", errors="replace").strip())
                if proc.returncode:
                    raise RuntimeError(f"AP client exited with {proc.returncode}")
                assert pending["state"] == "draft"
                runtime.enqueue_request.assert_not_awaited()
                runtime.enqueue_api_text.assert_awaited_once()
                print("HASHI loopback: one explicit text admission; keep admitted no Run: PASS")
        finally:
            server.bridge_router.store._conn.close()
            server.transfer_store.close()


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--hashi-root", type=Path, required=True)
    parser.add_argument("--dotnet", default="dotnet")
    args = parser.parse_args()
    asyncio.run(run(args.hashi_root.resolve(), args.dotnet))


if __name__ == "__main__":
    main()
# HASHI-Fingerprint: hfp_c0f8bef49cea45b0b6453e6836e6fd00
