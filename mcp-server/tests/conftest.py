import json
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

import pytest


class FakeRevit:
    """Stands in for the KH Elec. Revit add-in's /call endpoint."""

    def __init__(self):
        self.calls, self.tokens = [], []
        self.reply = None
        self.queue = []  # scripted replies, used in order before `reply`
        self.delay = 0.0  # seconds before answering (a slow Revit)


@pytest.fixture
def fake_revit(tmp_path, monkeypatch):
    state = FakeRevit()

    class Handler(BaseHTTPRequestHandler):
        def do_POST(self):
            body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
            state.calls.append(body)
            state.tokens.append(self.headers.get("X-KH-Token"))
            if state.delay:
                time.sleep(state.delay)
            reply = (state.queue.pop(0) if state.queue else None) or state.reply or {"ok": True, "result": {"echo": body["command"]}}
            data = json.dumps(reply).encode()
            self.send_response(200 if reply.get("ok") else 400)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)

        def log_message(self, *a):
            pass

    server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    (tmp_path / "revit-1234.json").write_text(json.dumps({
        "product": "revit", "pid": 1234, "version": "2024", "url": f"http://127.0.0.1:{server.server_port}", "token": "secret-token"}))
    monkeypatch.setenv("KH_INSTANCES_DIR", str(tmp_path))
    yield state
    server.shutdown()


@pytest.fixture(autouse=True)
def library_dir(tmp_path_factory, monkeypatch):
    """Never touch the real user library in tests."""
    d = tmp_path_factory.mktemp("library")
    monkeypatch.setenv("KH_LIBRARY_DIR", str(d))
    return d
