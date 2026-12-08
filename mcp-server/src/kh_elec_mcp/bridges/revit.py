"""Client for the KH Elec. Revit add-in (revit-addin/KH.Revit).

Each running Revit writes %LOCALAPPDATA%/KH-Elec/instances/revit-<pid>.json
with its localhost URL and a random token. This client reads those files, so
there is nothing to configure: open Revit and the AI can reach it.
"""

from __future__ import annotations

import json
import os
from pathlib import Path
from typing import Any

import httpx


class RevitBridgeError(RuntimeError):
    pass


NOT_RUNNING = (
    "Cannot reach Revit. Make sure Revit is open with the KH Elec. add-in "
    "(its panels are on the 'KH Elec.' tab, or on 'KH BIM Tools' if you have that add-in). Check 'AI > Claude Connection' there."
)


def instances_dir() -> Path:
    if os.environ.get("KH_INSTANCES_DIR"):
        return Path(os.environ["KH_INSTANCES_DIR"])
    base = os.environ.get("LOCALAPPDATA") or Path.home() / "AppData" / "Local"
    return Path(base) / "KH-Elec" / "instances"


def find_instances(product: str = "revit") -> list[dict[str, Any]]:
    """Instance files, newest first."""
    folder = instances_dir()
    if not folder.is_dir():
        return []
    found = []
    for f in sorted(folder.glob(f"{product}-*.json"), key=lambda p: p.stat().st_mtime, reverse=True):
        try:
            info = json.loads(f.read_text("utf-8-sig"))
        except (OSError, ValueError):
            continue
        if info.get("url") and info.get("token"):
            found.append(info)
    return found


class RevitBridge:
    def __init__(self, timeout: float = 900.0):
        # Long read timeout: the user may be reading a confirmation dialog,
        # or a sync with central may take minutes.
        self.timeout = httpx.Timeout(timeout, connect=3.0)

    async def call(self, command: str, args: dict[str, Any] | None = None) -> Any:
        instances = find_instances()
        if not instances:
            raise RevitBridgeError(NOT_RUNNING)
        last_error: Exception | None = None
        async with httpx.AsyncClient(timeout=self.timeout) as client:
            for inst in instances:  # stale files from a crashed Revit are skipped
                try:
                    resp = await client.post(
                        f"{inst['url'].rstrip('/')}/call",
                        json={"command": command, "args": args or {}},
                        headers={"X-KH-Token": inst["token"]},
                    )
                except httpx.ConnectError as e:
                    last_error = e
                    continue
                except httpx.HTTPError as e:
                    raise RevitBridgeError(f"Revit did not answer: {e.__class__.__name__}") from e
                try:
                    body = resp.json()
                except ValueError:
                    raise RevitBridgeError(f"Unexpected reply from Revit ({resp.status_code}).")
                if not body.get("ok"):
                    raise RevitBridgeError(body.get("error") or f"Revit returned {resp.status_code}")
                return body.get("result")
        raise RevitBridgeError(NOT_RUNNING) from last_error
