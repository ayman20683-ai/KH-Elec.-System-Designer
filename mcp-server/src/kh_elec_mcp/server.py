"""KH Elec. MCP server.

Exposes the KH Elec. System Designer calculations and a Revit bridge as MCP
tools, so any MCP-capable AI client (Claude, ChatGPT, Gemini CLI, Cursor,
VS Code Copilot, local Ollama models via an MCP host, ...) can use them.

Run:
    kh-elec-mcp                       # stdio (desktop clients)
    kh-elec-mcp --http --port 8000    # streamable HTTP at /mcp (remote clients)
"""

from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
from typing import Annotated, Any, Literal

from mcp.server.mcpserver import MCPServer
from mcp.server.mcpserver.exceptions import ToolError
from mcp.types import ToolAnnotations
from pydantic import BaseModel, Field

from . import calculations as calc
from .bridges.excel import export_report
from .bridges.revit import RevitBridge, RevitBridgeError

INSTRUCTIONS = """\
Tools for electrical containment design (cable trays, trunking, conduits) from
KH Elec. System Designer, plus a live bridge to Autodesk Revit.

Workflow: look cables up with search_cables (or take OD from the user), size
with size_cable_tray / size_trunking / size_conduit (AUTO) or check_fill
(MANUAL), then export_excel_report. revit_* tools need Revit open with the
KH Elec. pyRevit extension. Always confirm with the user before any revit_set_*
tool, because it changes the model. Catalog data marked source=sample is
approximate and must be replaced with the supplier catalog before a submittal.
"""

mcp = MCPServer(
    name="kh-elec",
    title="KH Elec. System Designer",
    instructions=INSTRUCTIONS,
    version="0.1.0",
)
revit = RevitBridge()

READ_ONLY = ToolAnnotations(readOnlyHint=True, openWorldHint=False)


class CableItem(BaseModel):
    """One cable line: either a catalog code or an explicit outside diameter."""

    code: str | None = Field(None, description="Catalog code, e.g. CU-XLPE-4C-95")
    od_mm: float | None = Field(None, gt=0, description="Outside diameter in mm (overrides code)")
    qty: int = Field(1, ge=1, description="Number of identical cables")


Cables = Annotated[list[CableItem], Field(min_length=1, description="Cables in the route")]


def _items(cables: list[CableItem]) -> list[dict[str, Any]]:
    return [c.model_dump() for c in cables]


def _run(fn, *args, **kwargs) -> dict[str, Any]:
    try:
        return fn(*args, **kwargs)
    except calc.CalcError as e:
        raise ToolError(str(e)) from e


async def _revit(coro) -> Any:
    try:
        return await coro
    except RevitBridgeError as e:
        raise ToolError(str(e)) from e


# ------------------------------------------------------------------ catalog


@mcp.tool(annotations=READ_ONLY)
def search_cables(
    query: str | None = None,
    cores: int | None = None,
    size_mm2: float | None = None,
    cable_type: Literal["power", "lc", "signal"] | None = None,
) -> dict[str, Any]:
    """Search the cable catalog and return codes with outside diameters (OD)."""
    cat = calc.cable_catalog()
    found = calc.find_cables(query, cores, size_mm2, cable_type)
    return {"source": cat["source"], "note": cat["_note"], "count": len(found), "cables": found}


# ------------------------------------------------------------------ sizing


@mcp.tool(annotations=READ_ONLY)
def size_cable_tray(
    cables: Cables,
    formation: Literal["touching", "spaced"] = "touching",
    method: Literal["fill_ratio", "single_layer"] = "fill_ratio",
    fill_limit: float = 0.40,
    spare: float = 0.25,
) -> dict[str, Any]:
    """AUTO mode: choose the smallest standard cable tray (width x depth).

    fill_limit and spare are fractions (0.4 = 40%). 'spaced' formation leaves
    one cable diameter between cables and always sizes as a single layer.
    """
    return _run(calc.size_tray, _items(cables), formation, method, fill_limit, spare)


@mcp.tool(annotations=READ_ONLY)
def size_trunking(cables: Cables, fill_limit: float = 0.40, spare: float = 0.0) -> dict[str, Any]:
    """AUTO mode: choose the smallest standard trunking (40% fill for LC/signal by default)."""
    return _run(calc.size_trunking, _items(cables), fill_limit, spare)


@mcp.tool(annotations=READ_ONLY)
def size_conduit(cables: Cables) -> dict[str, Any]:
    """AUTO mode: choose the smallest conduit trade size (fill 53% / 31% / 40% for 1 / 2 / 3+ cables)."""
    return _run(calc.size_conduit, _items(cables))


@mcp.tool(annotations=READ_ONLY)
def check_fill(
    cables: Cables,
    system: Literal["cable_tray", "trunking", "conduit"],
    width_mm: float | None = None,
    depth_mm: float | None = None,
    inside_diameter_mm: float | None = None,
    fill_limit: float | None = None,
) -> dict[str, Any]:
    """MANUAL mode: check the fill ratio of a container size the engineer chose."""
    return _run(calc.check_fill, _items(cables), system, width_mm, depth_mm, inside_diameter_mm, fill_limit)


# ------------------------------------------------------------------ excel


def _export_dir() -> Path:
    return Path(os.environ.get("KH_EXPORT_DIR", Path.home() / "KH-Elec-Reports")).resolve()


@mcp.tool(annotations=ToolAnnotations(readOnlyHint=False, destructiveHint=False, openWorldHint=False))
def export_excel_report(
    results: Annotated[
        list[dict[str, Any]],
        Field(description="Result objects returned by the size_* / check_fill tools; add a 'route' key to name each"),
    ],
    file_name: str = "containment-report.xlsx",
    project: str = "",
) -> dict[str, Any]:
    """Write sizing results to an Excel report in the export folder (KH_EXPORT_DIR)."""
    name = Path(file_name).name  # never write outside the export folder
    if not name.lower().endswith(".xlsx"):
        name += ".xlsx"
    path = export_report(results, _export_dir() / name, project)
    return {"path": str(path), "routes": len(results)}


# ------------------------------------------------------------------ revit


@mcp.tool(annotations=READ_ONLY)
async def revit_status() -> Any:
    """Check the connection to Revit and return the open document name and units."""
    return await _revit(revit.status())


@mcp.tool(annotations=READ_ONLY)
async def revit_list_containment(
    category: Literal["cable_trays", "conduits"], level: str | None = None
) -> Any:
    """List cable trays or conduits in the active Revit model (id, type, size, length, level)."""
    return await _revit(revit.list_containment(category, level))


@mcp.tool(annotations=ToolAnnotations(readOnlyHint=False, destructiveHint=True, openWorldHint=False))
async def revit_set_size(
    element_ids: list[int], width_mm: float, height_mm: float | None = None
) -> Any:
    """Resize Revit cable trays (width/height) or conduits (diameter = width_mm). Changes the model."""
    return await _revit(revit.set_size(element_ids, width_mm, height_mm))


@mcp.tool(annotations=ToolAnnotations(readOnlyHint=False, destructiveHint=True, openWorldHint=False))
async def revit_set_parameter(element_ids: list[int], name: str, value: str | float | int) -> Any:
    """Set an instance parameter (e.g. 'Comments', 'Fill Ratio') on Revit elements. Changes the model."""
    return await _revit(revit.set_parameter(element_ids, name, value))


# ------------------------------------------------------------------ resources & prompts


@mcp.resource("kh-elec://catalog/cables", mime_type="application/json")
def cables_resource() -> str:
    """The full cable catalog (code, cores, size, OD)."""
    return json.dumps(calc.cable_catalog(), indent=2)


@mcp.resource("kh-elec://catalog/containment", mime_type="application/json")
def containment_resource() -> str:
    """Standard tray, trunking and conduit sizes used for auto-sizing."""
    return json.dumps(calc.containment_sizes(), indent=2)


@mcp.prompt()
def design_route(description: str) -> str:
    """Size the containment for a cable route described in plain language."""
    return (
        "You are an MEP electrical engineer using the KH Elec. tools.\n"
        f"Route description: {description}\n\n"
        "1. Identify every cable and quantity; use search_cables to get OD.\n"
        "2. Pick the right system (tray for power, trunking for LC/signal, conduit for small counts).\n"
        "3. Size it with the matching size_* tool and explain the fill ratio.\n"
        "4. Offer to export an Excel report and, if Revit is connected, to apply the size."
    )


# ------------------------------------------------------------------ entry point


def main() -> None:
    parser = argparse.ArgumentParser(description="KH Elec. MCP server")
    parser.add_argument("--http", action="store_true", help="serve streamable HTTP instead of stdio")
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=8000)
    args = parser.parse_args()
    if args.http:
        mcp.run("streamable-http", host=args.host, port=args.port)
    else:
        mcp.run()


if __name__ == "__main__":
    main()
