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


# ---------------------------------------------------------------- clash report

STATUS_FILL = {
    "New": "F8CBAD", "Active": "FFE699", "Reviewed": "BDD7EE", "Approved": "C6E0B4", "Resolved": "D9D9D9",
}
CLASH_COLUMNS = [
    ("ID", lambda c: c.get("id")),
    ("Status", lambda c: c.get("status")),
    ("Test", lambda c: c.get("test")),
    ("Type", lambda c: c.get("type")),
    ("Distance", lambda c: c.get("distance")),
    ("A Category", lambda c: (c.get("a") or {}).get("category")),
    ("A Element", lambda c: (c.get("a") or {}).get("name")),
    ("A ID", lambda c: (c.get("a") or {}).get("element_id")),
    ("A Discipline", lambda c: (c.get("a") or {}).get("discipline")),
    ("A Source", lambda c: (c.get("a") or {}).get("source")),
    ("B Category", lambda c: (c.get("b") or {}).get("category")),
    ("B Element", lambda c: (c.get("b") or {}).get("name")),
    ("B ID", lambda c: (c.get("b") or {}).get("element_id")),
    ("B Discipline", lambda c: (c.get("b") or {}).get("discipline")),
    ("B Source", lambda c: (c.get("b") or {}).get("source")),
    ("Assigned to", lambda c: c.get("assigned_to")),
    ("Priority", lambda c: c.get("priority")),
    ("Description", lambda c: c.get("description")),
    ("Comments", lambda c: c.get("comments")),
    ("Clash key", lambda c: c.get("clash_key")),
]


def export_clash_report(summary: dict[str, Any], clashes: list[dict[str, Any]], path: Path,
                        title: str = "", filters: dict[str, Any] | None = None) -> Path:
    """KH Clash Manager clashes: a Summary sheet (counts) and a filterable Clashes sheet."""
    wb = Workbook()
    ws = wb.active
    ws.title = "Summary"
    ws.append([f"KH Clash Manager - Clash Report{(' - ' + title) if title else ''}"])
    ws["A1"].font = Font(bold=True, size=14)
    ws.append(["Source", summary.get("source")])
    ws.append(["Generated", datetime.now().strftime("%Y-%m-%d %H:%M")])
    ws.append(["Clashes (all)", summary.get("total")])
    ws.append(["Clashes in this report", len(clashes)])
    active = {k: v for k, v in (filters or {}).items() if v not in (None, "")}
    if active:
        ws.append(["Filters", ", ".join(f"{k}={v}" for k, v in active.items())])
    for key, label in (("by_status", "Status"), ("by_test", "Test"), ("by_discipline", "Disciplines"),
                       ("by_category", "Categories"), ("by_type", "Type")):
        groups = summary.get(key) or []
        if not groups:
            continue
        ws.append([])
        ws.append([label, "Count"])
        for cell in ws[ws.max_row]:
            cell.fill, cell.font = HEADER_FILL, HEADER_FONT
        for g in groups:
            ws.append([g.get("name"), g.get("count")])
            if key == "by_status" and g.get("name") in STATUS_FILL:
                ws.cell(ws.max_row, 1).fill = PatternFill("solid", fgColor=STATUS_FILL[g["name"]])

    detail = wb.create_sheet("Clashes")
    detail.append([name for name, _ in CLASH_COLUMNS])
    for cell in detail[1]:
        cell.fill, cell.font = HEADER_FILL, HEADER_FONT
    for c in clashes:
        detail.append([get(c) for _, get in CLASH_COLUMNS])
        fill = STATUS_FILL.get(c.get("status") or "")
        if fill:
            detail.cell(detail.max_row, 2).fill = PatternFill("solid", fgColor=fill)
    detail.freeze_panes = "B2"
    if clashes:
        detail.auto_filter.ref = detail.dimensions

    for sheet in (ws, detail):
        for col in sheet.columns:
            width = max(len(str(c.value or "")) for c in col[1:] or col) if sheet is detail else max(len(str(c.value or "")) for c in col)
            sheet.column_dimensions[col[0].column_letter].width = min(max(width + 2, 10), 50)

    path.parent.mkdir(parents=True, exist_ok=True)
    wb.save(path)
    return path
