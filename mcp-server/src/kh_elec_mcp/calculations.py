"""Pure engineering calculations: cable lookup and containment sizing.

No MCP or I/O code lives here, so the logic can be unit-tested and reused
by other front-ends (Revit add-in, CLI, web).
"""

from __future__ import annotations

import json
import math
import os
import re
from dataclasses import dataclass
from functools import lru_cache
from importlib import resources
from pathlib import Path
from typing import Any, Iterable, Literal

Formation = Literal["touching", "spaced"]
TrayMethod = Literal["fill_ratio", "single_layer"]

# Conduit fill limits by number of cables (NEC Chapter 9, Table 1 convention).
CONDUIT_FILL = {1: 0.53, 2: 0.31}
CONDUIT_FILL_DEFAULT = 0.40
TRUNKING_FILL = 0.40  # LC / signal trunking, matches the desktop app.


class CalcError(ValueError):
    """Raised for invalid input or when no standard size fits."""


# --------------------------------------------------------------------------- data


def user_data_dir() -> Path:
    """Per-user data folder shared with the Revit add-in: files here replace the bundled ones
    (e.g. the official supplier cable catalog written by import_cable_catalog)."""
    if os.environ.get("KH_DATA_DIR"):
        return Path(os.environ["KH_DATA_DIR"])
    base = os.environ.get("LOCALAPPDATA") or Path.home() / "AppData" / "Local"
    return Path(base) / "KH-Elec" / "data"


@lru_cache(maxsize=16)
def _parse(path: str, mtime: float) -> dict[str, Any]:
    try:
        return json.loads(Path(path).read_text("utf-8-sig"))
    except (OSError, ValueError) as e:
        raise CalcError(f"cannot read data file {path}: {e}") from e


@lru_cache(maxsize=None)
def _bundled(name: str) -> dict[str, Any]:
    return json.loads(resources.files("kh_elec_mcp.data").joinpath(name).read_text("utf-8"))


def _load(name: str) -> dict[str, Any]:
    user = user_data_dir() / name
    if user.is_file():  # re-read automatically when the file changes
        return _parse(str(user), user.stat().st_mtime)
    return _bundled(name)


def cable_catalog() -> dict[str, Any]:
    cat = _load("cables.json")
    cat.setdefault("source", "user")
    cat.setdefault("_note", "")
    return cat


def containment_sizes() -> dict[str, Any]:
    return _load("containment.json")


def find_cables(
    query: str | None = None,
    cores: int | None = None,
    size_mm2: float | None = None,
    cable_type: str | None = None,
    voltage: str | None = None,
) -> list[dict[str, Any]]:
    """Every word of `query` must appear in the code, product code or construction
    (e.g. 'XLPE SWA 4C', 'CX1-T104', 'Al/XLPE')."""
    words = (query or "").upper().split()
    out = []
    for c in cable_catalog()["cables"]:
        text = " ".join(str(c.get(k, "")) for k in ("code", "product_code", "construction")).upper()
        if any(w not in text for w in words):
            continue
        if cores is not None and c["cores"] != cores:
            continue
        if size_mm2 is not None and not math.isclose(c["size_mm2"], size_mm2):
            continue
        if cable_type and c["type"] != cable_type:
            continue
        if voltage and str(c.get("voltage", "")).replace(" ", "").lower() != voltage.replace(" ", "").lower():
            continue
        out.append(c)
    return out


# ------------------------------------------------------------------------ cables


@dataclass(frozen=True)
class CableLine:
    od_mm: float
    qty: int
    label: str

    @property
    def area_mm2(self) -> float:
        return math.pi * self.od_mm**2 / 4 * self.qty

    @property
    def width_mm(self) -> float:
        return self.od_mm * self.qty


def resolve_cables(items: Iterable[dict[str, Any]]) -> list[CableLine]:
    """Turn [{code|od_mm, qty}] into CableLine objects, looking codes up."""
    by_code = {c["code"].upper(): c for c in cable_catalog()["cables"]}
    lines: list[CableLine] = []
    for i, item in enumerate(items):
        qty = int(item.get("qty", 1))
        if qty < 1:
            raise CalcError(f"item {i}: qty must be >= 1")
        if item.get("od_mm") is not None:
            od = float(item["od_mm"])
            label = item.get("code") or f"OD {od:g} mm"
        elif item.get("code"):
            cable = by_code.get(str(item["code"]).upper())
            if cable is None:
                raise CalcError(f"item {i}: unknown cable code {item['code']!r}")
            od, label = float(cable["od_mm"]), cable["code"]
        else:
            raise CalcError(f"item {i}: give either 'code' or 'od_mm'")
        if od <= 0:
            raise CalcError(f"item {i}: od_mm must be > 0")
        lines.append(CableLine(od, qty, label))
    if not lines:
        raise CalcError("no cables given")
    return lines


def _summary(lines: list[CableLine]) -> dict[str, Any]:
    return {
        "cable_count": sum(l.qty for l in lines),
        "total_cable_area_mm2": round(sum(l.area_mm2 for l in lines), 1),
        "sum_of_diameters_mm": round(sum(l.width_mm for l in lines), 1),
        "max_od_mm": max(l.od_mm for l in lines),
        "lines": [
            {"label": l.label, "od_mm": l.od_mm, "qty": l.qty, "area_mm2": round(l.area_mm2, 1)}
            for l in lines
        ],
    }


# ------------------------------------------------------------------------- trays


def size_tray(
    items: Iterable[dict[str, Any]],
    formation: Formation = "touching",
    method: TrayMethod = "fill_ratio",
    fill_limit: float = 0.40,
    spare: float = 0.25,
) -> dict[str, Any]:
    """Pick the smallest standard cable tray.

    fill_ratio:   total cable area * (1+spare) <= fill_limit * W * D
    single_layer: touching -> W >= sum(OD) * (1+spare)
                  spaced   -> W >= 2 * sum(OD) * (1+spare)  (one-diameter gap)
    Spaced formation always uses single_layer.
    """
    _check_ratio(fill_limit, "fill_limit")
    _check_spare(spare)
    lines = resolve_cables(items)
    s = _summary(lines)
    if formation == "spaced":
        method = "single_layer"

    sizes = containment_sizes()["tray"]
    candidates = sorted(
        ((w, d) for w in sizes["widths_mm"] for d in sizes["depths_mm"]),
        key=lambda wd: (wd[0] * wd[1], wd[0]),
    )
    if method == "single_layer":
        factor = 2.0 if formation == "spaced" else 1.0
        req_w = s["sum_of_diameters_mm"] * factor * (1 + spare)
        candidates.sort(key=lambda wd: (wd[0], wd[1]))
        for w, d in candidates:
            if w >= req_w and d >= s["max_od_mm"]:
                return {
                    "system": "cable_tray", "formation": formation, "method": method,
                    "width_mm": w, "depth_mm": d,
                    "required_width_mm": round(req_w, 1),
                    "width_utilisation_pct": round(req_w / w * 100, 1),
                    "spare_pct": spare * 100, **s,
                }
        raise CalcError(f"no standard tray wide enough (need {req_w:.0f} mm); split the route")

    req_area = s["total_cable_area_mm2"] * (1 + spare)
    for w, d in candidates:
        if d >= s["max_od_mm"] and req_area <= fill_limit * w * d:
            return {
                "system": "cable_tray", "formation": formation, "method": method,
                "width_mm": w, "depth_mm": d,
                "fill_pct": round(s["total_cable_area_mm2"] / (w * d) * 100, 1),
                "fill_limit_pct": fill_limit * 100, "spare_pct": spare * 100, **s,
            }
    raise CalcError("no standard tray large enough; split the cables over several trays")


# ---------------------------------------------------------------------- trunking


def size_trunking(
    items: Iterable[dict[str, Any]], fill_limit: float = TRUNKING_FILL, spare: float = 0.0
) -> dict[str, Any]:
    _check_ratio(fill_limit, "fill_limit")
    _check_spare(spare)
    lines = resolve_cables(items)
    s = _summary(lines)
    req_area = s["total_cable_area_mm2"] * (1 + spare)
    sizes = sorted(containment_sizes()["trunking"]["sizes_mm"], key=lambda wh: (wh[0] * wh[1], wh[0]))
    for w, h in sizes:
        if min(w, h) >= s["max_od_mm"] and req_area <= fill_limit * w * h:
            return {
                "system": "trunking", "width_mm": w, "height_mm": h,
                "fill_pct": round(s["total_cable_area_mm2"] / (w * h) * 100, 1),
                "fill_limit_pct": fill_limit * 100, "spare_pct": spare * 100, **s,
            }
    raise CalcError("no standard trunking large enough")


# ----------------------------------------------------------------------- conduit


def conduit_fill_limit(cable_count: int) -> float:
    return CONDUIT_FILL.get(cable_count, CONDUIT_FILL_DEFAULT)


def size_conduit(items: Iterable[dict[str, Any]]) -> dict[str, Any]:
    lines = resolve_cables(items)
    s = _summary(lines)
    limit = conduit_fill_limit(s["cable_count"])
    for t in containment_sizes()["conduit"]["trade_sizes"]:
        inner = math.pi * t["id_mm"] ** 2 / 4
        if t["id_mm"] > s["max_od_mm"] and s["total_cable_area_mm2"] <= limit * inner:
            return {
                "system": "conduit", "size_mm": t["size_mm"], "inside_diameter_mm": t["id_mm"],
                "fill_pct": round(s["total_cable_area_mm2"] / inner * 100, 1),
                "fill_limit_pct": limit * 100, **s,
            }
    raise CalcError("no standard conduit large enough; use several conduits or trunking")


# --------------------------------------------------------------- manual checking


def check_fill(
    items: Iterable[dict[str, Any]],
    system: Literal["cable_tray", "trunking", "conduit"],
    width_mm: float | None = None,
    depth_mm: float | None = None,
    inside_diameter_mm: float | None = None,
    fill_limit: float | None = None,
) -> dict[str, Any]:
    """MANUAL mode: check a container the engineer already chose."""
    lines = resolve_cables(items)
    s = _summary(lines)
    if system == "conduit":
        if not inside_diameter_mm:
            raise CalcError("inside_diameter_mm is required for a conduit")
        inner = math.pi * inside_diameter_mm**2 / 4
        limit = fill_limit or conduit_fill_limit(s["cable_count"])
    else:
        if not (width_mm and depth_mm):
            raise CalcError("width_mm and depth_mm are required")
        inner = width_mm * depth_mm
        limit = fill_limit or (TRUNKING_FILL if system == "trunking" else 0.40)
    _check_ratio(limit, "fill_limit")
    fill = s["total_cable_area_mm2"] / inner
    return {
        "system": system, "fill_pct": round(fill * 100, 1), "fill_limit_pct": limit * 100,
        "pass": fill <= limit,
        "remaining_area_mm2": round(limit * inner - s["total_cable_area_mm2"], 1), **s,
    }


def _check_ratio(v: float, name: str) -> None:
    if not 0 < v <= 1:
        raise CalcError(f"{name} must be between 0 and 1 (e.g. 0.4 for 40%)")


def _check_spare(v: float) -> None:
    if not 0 <= v <= 1:
        raise CalcError("spare must be between 0 and 1 (e.g. 0.25 for 25%)")


# ------------------------------------------------------- cable list text format
# The same format is parsed by the Revit add-in (KH_Cables parameter):
#   "CU-XLPE-4C-95 x6; CU-XLPE-1C-240 x12; OD26.5 x3"
# Entries are separated by ';' ',' or new lines. Each entry is a catalog code
# or an outside diameter ("OD26.5", "26.5mm", "26.5"), with an optional
# quantity written "x6", "×6" or "*6" after it, or "6x" before it.

_QTY_PREFIX = re.compile(r"^\s*(?P<qty>\d+)\s*[x×*]\s*(?P<what>.+?)\s*$", re.IGNORECASE)
_QTY_SUFFIX = re.compile(r"^\s*(?P<what>.+?)\s*(?:[x×*]\s*(?P<qty>\d+))?\s*$", re.IGNORECASE)
_OD = re.compile(r"^(?:OD\s*)?(?P<od>\d+(?:\.\d+)?)\s*(?:mm)?$", re.IGNORECASE)


_ARABIC_DIGITS = str.maketrans("٠١٢٣٤٥٦٧٨٩۰۱۲۳۴۵۶۷۸۹٫", "01234567890123456789.")


def parse_cable_list(text: str) -> list[dict[str, Any]]:
    items: list[dict[str, Any]] = []
    for raw in re.split(r"[;,\n\r]+", (text or "").translate(_ARABIC_DIGITS)):
        if not raw.strip():
            continue
        m = _QTY_PREFIX.match(raw) or _QTY_SUFFIX.match(raw)
        what, qty = m.group("what").strip(), int(m.group("qty") or 1)
        od = _OD.match(what)
        items.append({"od_mm": float(od.group("od")), "qty": qty} if od else {"code": what, "qty": qty})
    if not items:
        raise CalcError("the cable list is empty")
    return items


def format_cable_list(items: Iterable[dict[str, Any]]) -> str:
    parts = []
    for it in items:
        what = it.get("code") or f"OD{float(it['od_mm']):g}"
        parts.append(f"{what} x{int(it.get('qty', 1))}")
    return "; ".join(parts)
