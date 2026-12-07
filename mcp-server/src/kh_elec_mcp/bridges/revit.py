"""HTTP client for the KH Elec. Revit bridge (pyRevit Routes).

Revit's API can only be called from inside Revit, so a small pyRevit
extension (see ../../../revit-bridge) exposes a local HTTP API and this
module talks to it. Default: http://127.0.0.1:48884/kh-elec
"""

from __future__ import annotations

import os
from typing import Any

import httpx

DEFAULT_URL = "http://127.0.0.1:48884/kh-elec"


class RevitBridgeError(RuntimeError):
    pass


class RevitBridge:
    def __init__(self, base_url: str | None = None, timeout: float = 30.0):
        self.base_url = (base_url or os.environ.get("KH_REVIT_URL") or DEFAULT_URL).rstrip("/")
        self.timeout = timeout

    async def _request(self, method: str, path: str, **kw: Any) -> Any:
        url = f"{self.base_url}/{path.lstrip('/')}"
        try:
            async with httpx.AsyncClient(timeout=self.timeout) as client:
                resp = await client.request(method, url, **kw)
        except httpx.HTTPError as e:
            raise RevitBridgeError(
                f"Cannot reach Revit at {self.base_url}. Is Revit open with the KH Elec. "
                f"pyRevit extension loaded and Routes enabled? ({e.__class__.__name__})"
            ) from e
        if resp.status_code >= 400:
            raise RevitBridgeError(f"Revit returned {resp.status_code}: {resp.text[:500]}")
        return resp.json()

    async def status(self) -> Any:
        return await self._request("GET", "/status")

    async def list_containment(self, category: str, level: str | None = None) -> Any:
        params = {"level": level} if level else {}
        return await self._request("GET", f"/containment/{category}", params=params)

    async def set_parameter(self, element_ids: list[int], name: str, value: Any) -> Any:
        return await self._request(
            "POST", "/parameters", json={"element_ids": element_ids, "name": name, "value": value}
        )

    async def set_size(self, element_ids: list[int], width_mm: float, height_mm: float | None) -> Any:
        return await self._request(
            "POST", "/size",
            json={"element_ids": element_ids, "width_mm": width_mm, "height_mm": height_mm},
        )
