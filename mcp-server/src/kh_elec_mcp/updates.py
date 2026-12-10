"""On-demand update check against the project's GitHub Releases.

Runs only when the check_for_updates tool is called (never in the background), sends
nothing about the user or the model, and never installs anything: it returns the link
to the newer Setup.exe for the user to download.
"""

from __future__ import annotations

import os
import re
from typing import Any

import httpx

REPO = "ayman20683-ai/KH-Elec.-System-Designer"
SETUP_ASSET = re.compile(r"^KHElec_(\d+(?:\.\d+){1,3})_Setup\.exe$", re.I)


def installed_version() -> str:
    """Version of the installed build: set by the release build (_build.py), else the package version."""
    try:
        from ._build import VERSION  # written by the CI build

        return VERSION
    except ImportError:
        pass
    try:
        from importlib.metadata import version

        return version("kh-elec-mcp")
    except Exception:
        return "0.0.0"


def _key(v: str) -> tuple[int, ...]:
    parts = [int(p) for p in re.findall(r"\d+", v)[:4]]
    return tuple(parts + [0] * (4 - len(parts)))


async def check(timeout: float = 10.0) -> dict[str, Any]:
    current = installed_version()
    if os.environ.get("KH_NO_UPDATE_CHECK", "").strip() in ("1", "true", "yes"):
        return {"installed": current, "checked": False, "message": "Update checks are turned off (KH_NO_UPDATE_CHECK)."}
    repo = os.environ.get("KH_UPDATE_REPO", REPO)
    url = f"https://api.github.com/repos/{repo}/releases?per_page=30"
    try:
        async with httpx.AsyncClient(timeout=timeout, headers={"Accept": "application/vnd.github+json"}) as client:
            resp = await client.get(url)
            resp.raise_for_status()
            releases = resp.json()
    except (httpx.HTTPError, ValueError) as e:
        return {"installed": current, "checked": False, "message": f"Could not reach GitHub ({e.__class__.__name__})."}
    best: dict[str, Any] | None = None
    for rel in releases:
        if rel.get("draft") or rel.get("prerelease"):
            continue
        for asset in rel.get("assets") or []:
            m = SETUP_ASSET.match(asset.get("name", ""))
            if m and (best is None or _key(m.group(1)) > _key(best["version"])):
                best = {"version": m.group(1), "download": asset.get("browser_download_url"),
                        "release": rel.get("html_url"), "published": rel.get("published_at"),
                        "notes": (rel.get("body") or "")[:1500]}
    if best is None:
        return {"installed": current, "checked": True, "update_available": False, "message": "No installer published yet."}
    newer = _key(best["version"]) > _key(current)
    return {"installed": current, "checked": True, "update_available": newer, "latest": best,
            "message": ("A newer version is available: download the Setup.exe, quit Revit and the AI apps, and run it."
                        if newer else "You have the latest version.")}
