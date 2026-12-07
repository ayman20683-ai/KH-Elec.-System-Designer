"""Write sizing results to an Excel report."""

from __future__ import annotations

from datetime import datetime
from pathlib import Path
from typing import Any

from openpyxl import Workbook
from openpyxl.styles import Font, PatternFill

HEADER_FILL = PatternFill("solid", fgColor="1F4E78")
HEADER_FONT = Font(bold=True, color="FFFFFF")


def export_report(results: list[dict[str, Any]], path: Path, project: str = "") -> Path:
    wb = Workbook()
    ws = wb.active
    ws.title = "Summary"
    ws.append(["KH Elec. System Designer - Containment Report"])
    ws["A1"].font = Font(bold=True, size=14)
    ws.append(["Project", project])
    ws.append(["Generated", datetime.now().strftime("%Y-%m-%d %H:%M")])
    ws.append([])
    cols = ["Route", "System", "Selected size", "Cables", "Cable area mm²", "Fill %", "Limit %", "Status"]
    ws.append(cols)
    for cell in ws[ws.max_row]:
        cell.fill, cell.font = HEADER_FILL, HEADER_FONT

    detail = wb.create_sheet("Cables")
    detail.append(["Route", "Cable", "OD mm", "Qty", "Area mm²"])
    for cell in detail[1]:
        cell.fill, cell.font = HEADER_FILL, HEADER_FONT

    for i, r in enumerate(results, 1):
        route = r.get("route") or f"R{i:02d}"
        ws.append([
            route, r.get("system"), _size_text(r), r.get("cable_count"),
            r.get("total_cable_area_mm2"),
            r.get("fill_pct", r.get("width_utilisation_pct")),
            r.get("fill_limit_pct"),
            "FAIL" if r.get("pass") is False else "OK",
        ])
        for line in r.get("lines", []):
            detail.append([route, line["label"], line["od_mm"], line["qty"], line["area_mm2"]])

    for sheet in (ws, detail):
        for col in sheet.columns:
            width = max(len(str(c.value or "")) for c in col)
            sheet.column_dimensions[col[0].column_letter].width = min(max(width + 2, 10), 45)

    path.parent.mkdir(parents=True, exist_ok=True)
    wb.save(path)
    return path


def _size_text(r: dict[str, Any]) -> str:
    if r.get("system") == "conduit":
        return f"Ø{r.get('size_mm') or r.get('inside_diameter_mm')}"
    w = r.get("width_mm")
    h = r.get("depth_mm") or r.get("height_mm")
    return f"{w}x{h}" if w and h else ""
