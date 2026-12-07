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
KH Elec. add-in; for federated models ask whether links should be included.
Tools that change the model ask the user in Revit too, but say what you are
about to change first. When the user repeats a request, offer revit_add_my_tool.
Catalog data marked source=sample is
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
# These talk to the KH Elec. Revit add-in. Anything that changes the model is
# also confirmed by the user in a Revit dialog before it runs.

MODIFIES = ToolAnnotations(readOnlyHint=False, destructiveHint=True, idempotentHint=False, openWorldHint=False)
WRITES_FILE = ToolAnnotations(readOnlyHint=False, destructiveHint=False, openWorldHint=False)

Category = Annotated[str, Field(description="Revit category name, e.g. 'Walls', 'Cable Trays', 'Pipes', 'Doors'")]
IncludeLinks = Annotated[bool, Field(description="Also count elements in every loaded Revit link")]
ViewOnly = Annotated[bool, Field(description="Only elements visible in the active view (host model)")]


def _args(**kw: Any) -> dict[str, Any]:
    return {k: v for k, v in kw.items() if v is not None}


@mcp.tool(annotations=READ_ONLY)
async def revit_status() -> Any:
    """Check the connection to Revit: version, open model, active view, workshared or not."""
    return await _revit(revit.call("status"))


@mcp.tool(annotations=READ_ONLY)
async def revit_list_links() -> Any:
    """Revit links in the open model: name, loaded or not, number of instances."""
    return await _revit(revit.call("list_links"))


@mcp.tool(annotations=READ_ONLY)
async def revit_count_elements(category: Category, include_links: IncludeLinks = False, view_only: ViewOnly = False) -> Any:
    """Count elements of a category in the host model and, optionally, each link, with a total."""
    return await _revit(revit.call("count_elements", _args(category=category, include_links=include_links, view_only=view_only)))


@mcp.tool(annotations=READ_ONLY)
async def revit_list_elements(
    category: Category,
    parameters: Annotated[list[str], Field(description="Parameter names to read, e.g. ['Mark', 'Comments', 'Width']")] = [],
    include_links: IncludeLinks = False,
    view_only: ViewOnly = False,
    limit: int = 200,
) -> Any:
    """List elements (id, family, type, level + chosen parameters). Use the ids with other revit_* tools."""
    return await _revit(revit.call("list_elements", _args(
        category=category, parameters=parameters, include_links=include_links, view_only=view_only, limit=limit)))


@mcp.tool(annotations=READ_ONLY)
async def revit_takeoff(
    category: Annotated[str | None, Field(description="Revit category; omit for every model category")] = None,
    include_links: IncludeLinks = False,
    view_only: ViewOnly = False,
) -> Any:
    """Quantity takeoff grouped by category/family/type: count, length (m), area (m²), volume (m³)."""
    return await _revit(revit.call("takeoff", _args(category=category, include_links=include_links, view_only=view_only)))


@mcp.tool(annotations=WRITES_FILE)
async def revit_export_takeoff(
    category: Annotated[str | None, Field(description="Revit category; omit for every model category")] = None,
    include_links: IncludeLinks = False,
    view_only: ViewOnly = False,
    file_name: str | None = None,
) -> Any:
    """Quantity takeoff straight to an Excel file (Documents/KH-Elec/Exports). Returns the path."""
    return await _revit(revit.call("export_takeoff", _args(
        category=category, include_links=include_links, view_only=view_only, file_name=file_name)))


@mcp.tool(annotations=WRITES_FILE)
async def revit_export_elements(
    category: Category,
    parameters: list[str] = [],
    include_links: IncludeLinks = False,
    view_only: ViewOnly = False,
    file_name: str | None = None,
) -> Any:
    """Export elements of a category with chosen parameters to Excel. Returns the path."""
    return await _revit(revit.call("export_elements", _args(
        category=category, parameters=parameters, include_links=include_links, view_only=view_only, file_name=file_name)))


@mcp.tool(annotations=READ_ONLY)
async def revit_model_health() -> Any:
    """Model health check before sharing: warnings (grouped), file size, in-place families,
    CAD imports, unloaded links, views not on sheets, groups."""
    return await _revit(revit.call("model_health"))


@mcp.tool(annotations=ToolAnnotations(readOnlyHint=False, destructiveHint=False, openWorldHint=False))
async def revit_select_elements(element_ids: list[int]) -> Any:
    """Select elements in Revit and zoom to them, so the user can see them."""
    return await _revit(revit.call("select_elements", {"element_ids": element_ids}))


@mcp.tool(annotations=MODIFIES)
async def revit_set_parameter(
    element_ids: list[int],
    name: str,
    value: Annotated[str, Field(description="New value as text; numbers use project display units, e.g. '150'")],
) -> Any:
    """Set an instance parameter on elements. CHANGES THE MODEL (the user confirms in Revit; one undo)."""
    return await _revit(revit.call("set_parameter", {"element_ids": element_ids, "name": name, "value": value}))


@mcp.tool(annotations=MODIFIES)
async def revit_set_containment_size(element_ids: list[int], width_mm: float, height_mm: float | None = None) -> Any:
    """Resize cable trays (width/height) or conduits (diameter = width_mm), e.g. after size_cable_tray.
    CHANGES THE MODEL (the user confirms in Revit; one undo)."""
    return await _revit(revit.call("set_containment_size", _args(element_ids=element_ids, width_mm=width_mm, height_mm=height_mm)))


@mcp.tool(annotations=MODIFIES)
async def revit_sync_with_central(comment: str | None = None, compact: bool = False) -> Any:
    """Synchronize with Central: add the comment, relinquish everything, save local, optional compact."""
    return await _revit(revit.call("sync_with_central", _args(comment=comment, compact=compact)))


ContainmentCables = Annotated[
    str | None,
    Field(description="Cables for ALL the chosen elements, e.g. 'CU-XLPE-4C-95 x6; CU-XLPE-1C-240 x12; OD26.5 x3'. "
                      "Omit to use each element's own KH_Cables parameter."),
]
ContainmentIds = Annotated[list[int] | None, Field(description="Cable tray / conduit ids; omit to use the selection in Revit")]
System = Annotated[
    Literal["auto", "tray", "trunking", "conduit"],
    Field(description="auto: conduits as conduits, cable trays whose family/type name contains 'trunk' as trunking, "
                      "other cable trays as trays. tray/trunking: only cable trays, sized that way. conduit: only conduits."),
]
Spare = Annotated[float | None, Field(description="Spare fraction; default 0.25 for trays, 0 for trunking; not used for conduits")]


def _containment_args(element_ids, all_elements, system, cables, formation, method, fill_limit, spare, **extra) -> dict[str, Any]:
    if cables is not None:
        _run(calc.parse_cable_list, cables)  # fail early, with the same message Revit would give
    return _args(element_ids=element_ids, all=all_elements or None, system=system, cables=cables, formation=formation,
                 method=method, fill_limit=fill_limit, spare=spare, **extra)


@mcp.tool(annotations=READ_ONLY)
async def revit_size_containment(
    element_ids: ContainmentIds = None,
    all_elements: Annotated[bool, Field(description="Every cable tray and conduit in the model")] = False,
    system: System = "auto",
    cables: ContainmentCables = None,
    formation: Literal["touching", "spaced"] = "touching",
    method: Literal["fill_ratio", "single_layer"] = "fill_ratio",
    fill_limit: Annotated[float, Field(description="Trays and trunking; conduits use 53/31/40%")] = 0.40,
    spare: Spare = None,
) -> Any:
    """KH Containment Sizer in Revit, PREVIEW for cable trays, trunking and conduits: current size, cables,
    recommended size, fill and status (ok / too small / larger than needed / no cables / error). Changes nothing."""
    return await _revit(revit.call("size_containment", _containment_args(
        element_ids, all_elements, system, cables, formation, method, fill_limit, spare)))


@mcp.tool(annotations=MODIFIES)
async def revit_apply_containment_sizes(
    element_ids: ContainmentIds = None,
    all_elements: bool = False,
    system: System = "auto",
    cables: ContainmentCables = None,
    formation: Literal["touching", "spaced"] = "touching",
    method: Literal["fill_ratio", "single_layer"] = "fill_ratio",
    fill_limit: float = 0.40,
    spare: Spare = None,
    only_too_small: Annotated[bool, Field(description="Only enlarge elements that are too small; never shrink")] = False,
) -> Any:
    """KH Containment Sizer in Revit, APPLY: resize trays/trunking (width, height) or conduits (diameter),
    write KH_Fill (and KH_Cables when cables is given). Run revit_size_containment first and tell the user
    what will change. CHANGES THE MODEL (confirmed in Revit, one undo)."""
    return await _revit(revit.call("apply_containment_sizes", _containment_args(
        element_ids, all_elements, system, cables, formation, method, fill_limit, spare,
        only_too_small=only_too_small or None)))


@mcp.tool(annotations=WRITES_FILE)
async def revit_export_containment_sizes(
    element_ids: ContainmentIds = None,
    all_elements: bool = True,
    system: System = "auto",
    formation: Literal["touching", "spaced"] = "touching",
    method: Literal["fill_ratio", "single_layer"] = "fill_ratio",
    fill_limit: float = 0.40,
    spare: Spare = None,
    file_name: str | None = None,
) -> Any:
    """Containment sizing report (from each element's KH_Cables) to Excel. Returns the path."""
    return await _revit(revit.call("export_containment_sizes", _containment_args(
        element_ids, all_elements, system, None, formation, method, fill_limit, spare, file_name=file_name)))


@mcp.tool(annotations=MODIFIES)
async def revit_add_kh_parameters() -> Any:
    """Add the KH_Cables and KH_Fill text parameters to Cable Trays and Conduits (once per project).
    Afterwards cables can be written per element with revit_set_parameter(name='KH_Cables')."""
    return await _revit(revit.call("ensure_kh_parameters"))


class ToolStep(BaseModel):
    command: str = Field(description="An add-in command name, e.g. export_takeoff, model_health, set_parameter")
    args: dict[str, Any] = Field(default_factory=dict, description="Fixed arguments for the command")


@mcp.tool(annotations=READ_ONLY)
async def revit_list_commands() -> Any:
    """Command names the Revit add-in understands (used as My Tools steps)."""
    return await _revit(revit.call("list_commands"))


@mcp.tool(annotations=READ_ONLY)
async def revit_list_my_tools() -> Any:
    """The user's own buttons on the KH Elec. > My Tools panel."""
    return await _revit(revit.call("list_my_tools"))


@mcp.tool(annotations=ToolAnnotations(readOnlyHint=False, destructiveHint=False, openWorldHint=False))
async def revit_add_my_tool(
    name: Annotated[str, Field(description="Short button label, e.g. 'Door Takeoff'")],
    steps: Annotated[list[ToolStep], Field(min_length=1)],
    description: str = "",
    icon_text: Annotated[str | None, Field(description="1-3 letters drawn on the icon")] = None,
    color: Literal["blue", "green", "orange", "purple", "red", "teal"] = "blue",
) -> Any:
    """Save a job the user repeats as a permanent one-click button in Revit (My Tools panel).
    It then runs without the AI. Offer this when the user asks for the same thing twice.
    The same name replaces an existing button. The user confirms in Revit."""
    return await _revit(revit.call("add_my_tool", _args(
        name=name, description=description, icon_text=icon_text, color=color,
        steps=[s.model_dump() for s in steps])))


@mcp.tool(annotations=MODIFIES)
async def revit_remove_my_tool(name: str) -> Any:
    """Remove one of the user's My Tools buttons."""
    return await _revit(revit.call("remove_my_tool", {"name": name}))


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
