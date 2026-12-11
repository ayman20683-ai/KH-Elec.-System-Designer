"""Import a supplier cable catalog (Excel or CSV) into the KH Elec. cable catalog.

The result is written to <user data>/cables.json, which both the MCP server and the
Revit add-in (Containment Sizer) use instead of the bundled (Elsewedy) catalog.
Nothing is invented: every row comes from the user's file, and rows that cannot be
read are reported, not guessed.
"""

from __future__ import annotations

import csv
import json
import re
import shutil
from datetime import date
from pathlib import Path
from typing import Any, Iterable

from .calculations import CalcError, user_data_dir

# Header words that identify each column (lower case, compared after removing punctuation).
HEADERS = {
    "code": ("code", "catalog code", "catalogue code", "cable code", "item code", "ref", "reference"),
    "cores": ("cores", "no of cores", "number of cores", "core", "no cores", "conductors"),
    "size_mm2": ("size", "size mm2", "cross section", "csa", "nominal cross section", "conductor size", "section mm2", "mm2"),
    "od_mm": ("od", "od mm", "outer diameter", "overall diameter", "outside diameter", "approx overall diameter",
              "approximate overall diameter", "diameter", "cable diameter", "overall dia"),
    "type": ("type", "cable type", "application", "use"),
}
TYPES = {"power", "lc", "signal"}
MAX_ROWS = 20000


def _norm(text: Any) -> str:
    return re.sub(r"[^a-z0-9]+", " ", str(text or "").lower().replace("²", "2")).strip()


def _number(value: Any) -> float | None:
    if value is None or isinstance(value, bool):
        return None
    if isinstance(value, (int, float)):
        return float(value)
    m = re.search(r"\d+(?:[.,]\d+)?", str(value))
    return float(m.group(0).replace(",", ".")) if m else None


def _read_rows(path: Path, sheet: str | None) -> list[list[Any]]:
    suffix = path.suffix.lower()
    if suffix in (".xlsx", ".xlsm"):
        from openpyxl import load_workbook

        wb = load_workbook(path, read_only=True, data_only=True)
        try:
            if sheet and sheet not in wb.sheetnames:
                raise CalcError(f"sheet {sheet!r} not found; sheets: {', '.join(wb.sheetnames)}")
            ws = wb[sheet] if sheet else wb.worksheets[0]
            return [list(r) for r, _ in zip(ws.iter_rows(values_only=True), range(MAX_ROWS + 50))]
        finally:
            wb.close()
    if suffix in (".csv", ".txt"):
        text = path.read_text("utf-8-sig", errors="replace")
        dialect = csv.Sniffer().sniff(text[:4096], delimiters=",;\t") if text.strip() else csv.excel
        return [row for row, _ in zip(csv.reader(text.splitlines(), dialect), range(MAX_ROWS + 50))]
    raise CalcError("use an .xlsx or .csv file (save .xls files as .xlsx first)")


def _find_header(rows: list[list[Any]], columns: dict[str, str]) -> tuple[int, dict[str, int]]:
    """Header row index and field -> column index. `columns` maps a field to the exact header text."""
    for i, row in enumerate(rows[:30]):
        names = [_norm(c) for c in row]
        found: dict[str, int] = {}
        for fld, words in HEADERS.items():
            wanted = (_norm(columns[fld]),) if columns.get(fld) else words
            for j, n in enumerate(names):
                if n and j not in found.values() and n in wanted:
                    found[fld] = j
                    break
            else:  # looser match: a header that starts with one of the words
                for j, n in enumerate(names):
                    if n and j not in found.values() and not columns.get(fld) and any(n.startswith(w + " ") for w in words):
                        found[fld] = j
                        break
        if "od_mm" in found and ("code" in found or "size_mm2" in found):
            return i, found
    raise CalcError(
        "could not find the header row. It needs an outside-diameter column (e.g. 'Overall Diameter') and a "
        "code or size column. Pass the exact header names with code_column / od_column / size_column / cores_column.")


def _code(cores: float | None, size: float | None, insulation: str) -> str | None:
    if not cores or not size:
        return None
    return f"CU-{insulation}-{int(cores)}C-{size:g}"


def parse_catalog(
    path: str | Path,
    sheet: str | None = None,
    columns: dict[str, str] | None = None,
    default_type: str = "power",
    insulation: str = "XLPE",
) -> dict[str, Any]:
    """Read a supplier file into catalog rows plus the problems found. Writes nothing."""
    p = Path(path).expanduser()
    if not p.is_file():
        raise CalcError(f"file not found: {p}")
    if default_type not in TYPES:
        raise CalcError(f"default_type must be one of {sorted(TYPES)}")
    rows = _read_rows(p, sheet)
    header, col = _find_header(rows, columns or {})
    cables: dict[str, dict[str, Any]] = {}
    problems: list[str] = []
    for n, row in enumerate(rows[header + 1:], start=header + 2):
        cell = lambda f: row[col[f]] if f in col and col[f] < len(row) else None  # noqa: E731
        if not any(v not in (None, "") for v in row):
            continue
        od = _number(cell("od_mm"))
        cores = _number(cell("cores"))
        size = _number(cell("size_mm2"))
        # ',' ';' and line breaks separate cables in KH_Cables lists: never inside a code.
        code = re.sub(r"\s+", " ", re.sub(r"[;,\r\n]+", "/", str(cell("code") or ""))).strip() or _code(cores, size, insulation)
        if not code:
            problems.append(f"row {n}: no code, and no cores + size to build one")
            continue
        if od is None or not 1 <= od <= 250:
            problems.append(f"row {n} ({code}): outside diameter {cell('od_mm')!r} is not a value in mm")
            continue
        typ = _norm(cell("type"))
        typ = next((t for t in TYPES if t in typ.split()), default_type) if typ else default_type
        if code.upper() in (c.upper() for c in cables):
            problems.append(f"row {n}: duplicate code {code} (first one kept)")
            continue
        cables[code] = {"code": code, "cores": int(cores) if cores else 0, "size_mm2": size or 0,
                        "od_mm": round(od, 2), "type": typ}
    if not cables:
        raise CalcError("no cable rows could be read. " + "; ".join(problems[:5]))
    return {"file": str(p), "header_row": header + 1,
            "columns": {f: rows[header][j] for f, j in col.items()},
            "cables": list(cables.values()), "problems": problems}


def write_catalog(cables: Iterable[dict[str, Any]], source: str, note: str, merge: bool) -> dict[str, Any]:
    """Write <user data>/cables.json (the previous file is kept as cables.json.bak)."""
    target = user_data_dir() / "cables.json"
    target.parent.mkdir(parents=True, exist_ok=True)
    rows = {c["code"].upper(): c for c in cables}
    kept = 0
    if merge and target.is_file():
        try:
            old = json.loads(target.read_text("utf-8-sig")).get("cables", [])
        except (OSError, ValueError):
            old = []
        for c in old:
            if c.get("code", "").upper() not in rows:
                rows[c["code"].upper()] = c
                kept += 1
    if target.is_file():
        shutil.copy2(target, target.with_suffix(".json.bak"))
    data = {"_note": note, "source": source, "imported": date.today().isoformat(),
            "cables": sorted(rows.values(), key=lambda c: (c.get("type", ""), c.get("cores", 0), c.get("size_mm2", 0), c["code"]))}
    tmp = target.with_suffix(".json.tmp")
    tmp.write_text(json.dumps(data, indent=1, ensure_ascii=False), "utf-8")
    tmp.replace(target)
    return {"path": str(target), "cables": len(data["cables"]), "kept_from_previous": kept}


def reset_catalog() -> dict[str, Any]:
    """Go back to the bundled Elsewedy catalog (the user file is renamed, not deleted)."""
    target = user_data_dir() / "cables.json"
    if not target.is_file():
        return {"reset": False, "message": "No imported catalog: the bundled Elsewedy catalog is already used."}
    shutil.move(str(target), str(target.with_suffix(".json.bak")))
    return {"reset": True, "backup": str(target.with_suffix(".json.bak"))}
