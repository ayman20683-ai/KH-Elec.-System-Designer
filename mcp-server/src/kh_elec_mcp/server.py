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

from mcp.server.mcpserver import Context, MCPServer
from mcp.server.mcpserver.exceptions import ToolError
from mcp.types import ToolAnnotations
from pydantic import BaseModel, Field

from . import calculations as calc
from . import catalog, codes, library, nec, support_families, updates
from .jobs import JobError, JobStore
from .bridges.excel import export_clash_report, export_report
from .bridges.revit import NOT_RUNNING, RevitBridge, RevitBridgeError

INSTRUCTIONS = """\
Tools for electrical containment design (cable trays, trunking, conduits) from
KH Elec. System Designer, plus a live bridge to Autodesk Revit.

The user's library (on their PC): BEFORE a design task call list_rules (with the
project name if known, e.g. the Revit model name from revit_status) and follow
the rules; the sizing tools already use the saved defaults when you leave fill /
spare / formation / method out (pass project too). When the user states a
preference, corrects you, or a reviewer comment / mistake comes up, offer
remember_rule (kind preference / review / mistake with its fix; project-only when
it is about one project); numeric defaults go to set_default. When a multi-step
job worked and may be repeated, offer save_command with the exact tool calls you
made, values that change as {placeholders}; run it later with run_command.
(revit_add_my_tool is different: a one-click Revit button that runs without AI.)

Workflow: look cables up with search_cables (or take OD from the user), size
with size_cable_tray / size_trunking / size_conduit (AUTO) or check_fill
(MANUAL), then export_excel_report. revit_* tools need Revit open with the
KH Elec. add-in; for federated models ask whether links should be included.
Tools that change the model ask the user in Revit too, but say what you are
about to change first. When the user repeats a request, offer revit_add_my_tool.
revit_clash_* tools use KH Clash Manager (if installed): sources -> run -> summary
-> list -> show; for saved clashes use source='model'. To keep a run: save_preview,
tell the user the summary, then save_run. Writes need KH Clash Manager's saving switch on.
If a revit_* tool answers status='running' with a job_id, tell the user and call
revit_job_status until it is done. Several Revit windows open: revit_instances,
then revit_use_instance.
Cable catalog: Elsewedy Electric power and fire cables (OD and weight as printed in
their catalogues). Codes: CU-XLPE-4C-95 (0.6/1 kV Cu/XLPE/PVC), armoured CU-XLPE-SWA-4C-95
(also STA, ATA, AWA), reduced neutral CU-XLPE-4C-95/50, aluminium AL-..., PVC CU-PVC-...,
other voltages end in -6/10KV etc., building wires CU-PVC-1C-2.5-750V(-FLEX/-SOLID).
Fire resistant (LS0H): FR-CU-MICA-XLPE-LS0H-4C-95, FR-CU-MICA-XLPE-SWA-LS0H-4C-95(-F120/-F2),
screened FR-CU-MICA-XLPE-OS-LS0H-7C-1.5, pairs/triples ...-5P-1.5 / ...-5T-1.5 (cores = 2x / 3x).
Fire alarm 500 V: FA-CU-PVC-2C-1.5 (-OS, -SOLID, -FLEX).
Find them with search_cables. Entries with approximate=true are not from the catalogue.
Another supplier: import_cable_catalog with their Excel/CSV.
Electrical codes (NEC / NFPA 70, Egyptian code, ...): the user imports their own copy
(import_code_document); answer code questions with search_code / get_code_section and
always quote the section number, edition and page. Never state a code requirement from
memory as if it were quoted: if the code is not imported, say so.
NEC 2017 calculations (tables built in): nec_ampacity, nec_select_conductor (load -> size, breaker,
voltage drop), nec_voltage_drop, nec_egc_size, nec_conduit_fill, nec_tray_fill (392.22). Quote the refs
each result returns and say they are NEC 2017 (numbers differ in other editions, e.g. Table 310.16 in 2023).
Metric cables take the values of the next smaller AWG size. size_cable_tray is the company fill-ratio
method; nec_tray_fill is the NEC 392.22 check: say which one you used.
MEP supports (ducts, pipes, cable trays, conduits): list_support_rules, then revit_preview_supports and,
after the user agrees, revit_place_supports. Conduit spacing is NEC 2017; tray, duct and pipe spacing are
project defaults, not code values: ask for the project's spec and save it with set_support_rule.
mep_support_count works without Revit. After placing, revit_check_supports reports the R-15 model check. Support families: list_support_families (71 KH types), build them in
Revit with revit_create_support_families, then revit_place_supports(kh_families=true or family_types).
"""

mcp = MCPServer(
    name="kh-elec",
    title="KH Elec. System Designer",
    instructions=INSTRUCTIONS,
    version=updates.installed_version(),
)
revit = RevitBridge()
jobs = JobStore()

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


async def _guard(coro) -> Any:
    try:
        return await coro
    except RevitBridgeError as e:
        raise ToolError(str(e)) from e


def _label(coro) -> str:
    frame = getattr(coro, "cr_frame", None)  # the bridge command of revit.call(command, ...)
    return str(frame.f_locals.get("command", "revit")) if frame else "revit"


async def _revit(coro, label: str | None = None) -> Any:
    """Run a Revit call; if it takes longer than the client may wait, return a job id instead
    (see jobs.py and revit_job_status)."""
    return await jobs.run(label or _label(coro), _guard(coro))


# ------------------------------------------------------------------ catalog


@mcp.tool(annotations=READ_ONLY)
def search_cables(
    query: Annotated[str | None, Field(description="Words that must all match the code, Elsewedy product code or "
                                                     "construction, e.g. 'XLPE SWA', 'CX1-T104', 'Al/XLPE', '750V'")] = None,
    cores: int | None = None,
    size_mm2: float | None = None,
    cable_type: Literal["power", "lc", "signal"] | None = None,
    voltage: Annotated[str | None, Field(description="e.g. '0.6/1 kV', '450/750 V', '6/10 kV'")] = None,
    limit: Annotated[int, Field(ge=1, le=500)] = 40,
) -> dict[str, Any]:
    """Search the cable catalog: codes with outside diameter (OD), and for catalogue cables the
    Elsewedy product code, construction, voltage and weight. Use the 'code' in sizing tools."""
    cat = calc.cable_catalog()
    found = calc.find_cables(query, cores, size_mm2, cable_type, voltage)
    return {"source": cat["source"], "note": cat["_note"], "count": len(found),
            "truncated": len(found) > limit, "cables": found[:limit]}


@mcp.tool(annotations=ToolAnnotations(readOnlyHint=False, destructiveHint=False, openWorldHint=False))
def import_cable_catalog(
    path: Annotated[str, Field(description="Supplier catalog on this PC: .xlsx or .csv with a header row")],
    apply: Annotated[bool, Field(description="false = preview only; true = save it as the catalog")] = False,
    source: Annotated[str, Field(description="Catalog name shown in reports, e.g. 'Elsewedy 2026'")] = "supplier catalog",
    sheet: str | None = None,
    code_column: Annotated[str | None, Field(description="Exact header of the cable code column (auto-detected if omitted)")] = None,
    od_column: Annotated[str | None, Field(description="Exact header of the overall diameter (mm) column")] = None,
    size_column: Annotated[str | None, Field(description="Exact header of the cross section (mm²) column")] = None,
    cores_column: str | None = None,
    type_column: str | None = None,
    default_type: Literal["power", "lc", "signal"] = "power",
    merge: Annotated[bool, Field(description="Keep cables of the current imported catalog that the file does not have")] = False,
) -> dict[str, Any]:
    """Use another supplier's cable catalog instead of the bundled Elsewedy one.
    First call with apply=false and show the user the columns found, a few rows and the problems;
    call again with apply=true only after they confirm. Rows without a code get CU-XLPE-<cores>C-<size>.
    The Revit Containment Sizer uses the same catalog. Outside diameters must be in mm."""
    cols = {k: v for k, v in {"code": code_column, "od_mm": od_column, "size_mm2": size_column,
                               "cores": cores_column, "type": type_column}.items() if v}
    try:
        parsed = catalog.parse_catalog(path, sheet, cols, default_type)
    except calc.CalcError as e:
        raise ToolError(str(e)) from e
    out: dict[str, Any] = {
        "file": parsed["file"], "header_row": parsed["header_row"], "columns_found": parsed["columns"],
        "cables_read": len(parsed["cables"]), "sample": parsed["cables"][:8],
        "problems": parsed["problems"][:30], "problem_count": len(parsed["problems"]),
    }
    if not apply:
        out["next"] = "Show this to the user. If it is right, call again with apply=true."
        return out
    note = f"Imported from {Path(parsed['file']).name}. Check against the printed catalog before a submittal."
    out["saved"] = catalog.write_catalog(parsed["cables"], source, note, merge)
    out["revit"] = "The Revit Containment Sizer uses it from its next sizing (no restart needed)."
    return out


@mcp.tool(annotations=ToolAnnotations(readOnlyHint=False, destructiveHint=False, openWorldHint=False))
def reset_cable_catalog() -> dict[str, Any]:
    """Go back to the bundled Elsewedy cable catalog (the imported one is kept as cables.json.bak)."""
    return catalog.reset_catalog()


@mcp.tool(annotations=ToolAnnotations(readOnlyHint=True, openWorldHint=True))
async def check_for_updates() -> dict[str, Any]:
    """Is a newer KH Elec. installer published? Asks GitHub Releases only when called; installs nothing.
    Give the user the download link if update_available is true."""
    return await updates.check()


# ------------------------------------------------------------------ the user's library


def _lib(fn, *args, **kwargs) -> Any:
    try:
        return fn(*args, **kwargs)
    except calc.CalcError as e:
        raise ToolError(str(e)) from e


LOCAL_WRITE = ToolAnnotations(readOnlyHint=False, destructiveHint=False, openWorldHint=False)
LOCAL_DELETE = ToolAnnotations(readOnlyHint=False, destructiveHint=True, openWorldHint=False)
Project = Annotated[str | None, Field(description="Project name (e.g. the Revit model name); omit for global")]


@mcp.tool(annotations=READ_ONLY)
def list_rules(
    project: Annotated[str | None, Field(description="Current project name, to add its own rules and defaults")] = None,
) -> dict[str, Any]:
    """The user's saved rules (global + this project), sizing defaults and saved commands.
    Call it before a design task and follow the rules."""
    return _lib(library.rules_for, project)


@mcp.tool(annotations=LOCAL_WRITE)
def remember_rule(
    text: Annotated[str, Field(description="The rule in the user's words, e.g. 'Main feeders are always SWA'")],
    kind: Annotated[Literal["preference", "default", "review", "mistake"],
                    Field(description="preference / default / review = a reviewer's comment / mistake = a mistake to avoid")] = "preference",
    project: Project = None,
    fix: Annotated[str | None, Field(description="For a mistake: how it was fixed / what to do instead")] = None,
    rule_id: Annotated[str | None, Field(description="Id from list_rules to change an existing rule")] = None,
) -> dict[str, Any]:
    """Save a rule so every later session follows it (stored on the user's PC). Say what you saved."""
    return _lib(library.remember, text, kind, project, fix, rule_id)


@mcp.tool(annotations=LOCAL_DELETE)
def forget_rule(rule_id: Annotated[str, Field(description="Rule id from list_rules, e.g. R-0003")]) -> dict[str, Any]:
    """Delete one saved rule."""
    return _lib(library.forget, rule_id)


@mcp.tool(annotations=LOCAL_WRITE)
def set_default(
    name: Literal["tray_fill_limit", "tray_spare", "tray_formation", "tray_method", "trunking_fill_limit", "trunking_spare"],
    value: Annotated[str | float | None, Field(description="0.2 or '20%' for fill / spare; touching|spaced; "
                                                           "fill_ratio|single_layer. Empty = back to the standard value")],
    project: Project = None,
) -> dict[str, Any]:
    """Save a sizing default. size_cable_tray, size_trunking and the revit containment tools use it when a
    call leaves the value out (project defaults win over global ones). The Revit Containment Sizer window too."""
    return _lib(library.set_default, name, value, project)


class CommandStep(BaseModel):
    tool: str = Field(description="Name of a KH Elec. tool, e.g. revit_size_containment, export_excel_report")
    args: dict[str, Any] = Field(default_factory=dict, description="Its arguments; use {name} for a value given at run time")


class CommandParam(BaseModel):
    name: str = Field(pattern=r"^[A-Za-z_][A-Za-z0-9_]*$")
    description: str = ""
    default: Any = None


# A command must not edit the library or start another command.
NOT_A_STEP = {"run_command", "save_command", "delete_command", "import_library", "remember_rule", "forget_rule", "set_default"}


@mcp.tool(annotations=LOCAL_WRITE)
def save_command(
    name: Annotated[str, Field(description="Short name, e.g. 'Weekly tray check'")],
    steps: Annotated[list[CommandStep], Field(min_length=1)],
    description: str = "",
    params: Annotated[list[CommandParam], Field(description="Values asked at run time, used as {name} in step args")] = [],
    project: Project = None,
) -> dict[str, Any]:
    """Save a job that worked as a named command (tool calls in order) for run_command.
    The same name replaces the old command. Tell the user how to run it ('run <name>')."""
    known = {t.name for t in mcp._tool_manager.list_tools()}
    return _lib(library.save_command, name, [s.model_dump() for s in steps], description,
                [p.model_dump() for p in params], project, known, NOT_A_STEP)


@mcp.tool(annotations=READ_ONLY)
def list_commands(project: Project = None) -> Any:
    """The user's saved commands with their steps, parameters and last run."""
    return {"commands": _lib(library.list_commands, project)}


@mcp.tool(annotations=LOCAL_DELETE)
def delete_command(name: str) -> dict[str, Any]:
    """Delete a saved command."""
    return _lib(library.delete_command, name)


async def _run_steps(name: str, steps: list[dict[str, Any]], ctx: Context) -> dict[str, Any]:
    done: list[dict[str, Any]] = []
    for i, step in enumerate(steps, 1):
        try:
            result = await mcp._tool_manager.call_tool(step["tool"], step["args"], ctx)
            # a long Revit step answers with a job handle: wait for it here
            while isinstance(result, dict) and result.get("status") == "running" and result.get("job_id"):
                result = await jobs.status(result["job_id"], 50)
                if result.get("status") == "done":
                    result = result.get("result")
        except (ToolError, JobError, RevitBridgeError) as e:
            _lib(library.record_run, name, False)
            return {"command": name, "status": "failed", "failed_step": i, "tool": step["tool"], "error": str(e),
                    "steps_done": done}
        done.append({"step": i, "tool": step["tool"], "result": result})
    _lib(library.record_run, name, True)
    return {"command": name, "status": "ok", "steps": done}


@mcp.tool(annotations=ToolAnnotations(readOnlyHint=False, destructiveHint=True, openWorldHint=False))
async def run_command(
    name: Annotated[str, Field(description="Saved command name (list_commands)")],
    ctx: Context,
    values: Annotated[dict[str, Any], Field(description="Values for the command's params")] = {},
    preview: Annotated[bool, Field(description="Only show the tool calls that would run")] = False,
) -> Any:
    """Run a saved command: its tool calls in order, stopping at the first error. Steps that change the
    Revit model are still confirmed in Revit. Long runs answer status='running' + job_id (revit_job_status).
    Unless the user asked for this exact command, use preview=true first and say what it will do."""
    cmd = _lib(library.get_command, name)
    steps = _lib(library.fill_args, cmd, values)
    available = {t.name for t in mcp._tool_manager.list_tools()}
    missing = [s["tool"] for s in steps if s["tool"] not in available]
    if preview or missing:
        out: dict[str, Any] = {"command": cmd["name"], "description": cmd.get("description", ""), "steps": steps}
        if missing:
            out["status"] = "cannot run"
            out["error"] = ("These tools are not available in this server profile (light / read-only): "
                            + ", ".join(sorted(set(missing))))
        return out
    return await jobs.run("command " + cmd["name"], _run_steps(cmd["name"], steps, ctx))


@mcp.tool(annotations=LOCAL_WRITE)
def export_library(
    file_name: str = "kh-elec-library.json",
    project: Annotated[str | None, Field(description="Only global items + this project's")] = None,
    what: Literal["all", "rules", "commands"] = "all",
) -> dict[str, Any]:
    """Write the user's rules, defaults and commands to one file (in the export folder) to send to the team."""
    name = Path(file_name).name
    if not name.lower().endswith(".json"):
        name += ".json"
    return _lib(library.export, _export_dir() / name, project, what)


@mcp.tool(annotations=LOCAL_WRITE)
def import_library(
    path: Annotated[str, Field(description="A library file from export_library (e.g. from a colleague)")],
    apply: Annotated[bool, Field(description="false = preview; true = add it to the user's library")] = False,
) -> dict[str, Any]:
    """Add a colleague's rules, defaults and commands. New rules are added, commands with the same
    name are replaced, defaults are overwritten. Preview first."""
    return _lib(library.import_file, path, apply)


# ------------------------------------------------------------------ electrical codes (the user's own copy)


@mcp.tool(annotations=LOCAL_WRITE)
def import_code_document(
    path: Annotated[str, Field(description="The user's copy of the code on this PC: .pdf (with text), .md or .txt")],
    code: Annotated[str, Field(description="Short name, e.g. NEC, ECP (Egyptian code), IEC 60364")] = "NEC",
    edition: Annotated[str, Field(description="Edition / year, e.g. 2023")] = "",
    apply: Annotated[bool, Field(description="false = preview what was found; true = save the index")] = False,
) -> dict[str, Any]:
    """Index an electrical code the user owns so search_code can quote it with section and page.
    The text stays on the user's PC. Preview first."""
    return _lib(codes.import_document, path, code, edition, apply)


@mcp.tool(annotations=READ_ONLY)
def search_code(
    query: Annotated[str, Field(description="Words ('cable tray fill multiconductor') or a number ('392.22', 'Table 310.16')")],
    code: Annotated[str | None, Field(description="NEC, NEC 2023, ...; omit = every imported code")] = None,
    limit: int = 8,
) -> dict[str, Any]:
    """Search the imported electrical codes. Results give section, title, page and a snippet;
    read the full text with get_code_section before relying on it."""
    return _lib(codes.search, query, code, limit)


@mcp.tool(annotations=READ_ONLY)
def get_code_section(
    ref: Annotated[str, Field(description="Section or table, e.g. '392.22', 'Table 392.22(A)', 'Chapter 9 Table 1'")],
    code: Annotated[str | None, Field(description="NEC, NEC 2023, ...; omit = first imported code that has it")] = None,
) -> dict[str, Any]:
    """Full text of one code section or table, with its page. Quote it with the section number and edition."""
    return _lib(codes.section, ref, code)


@mcp.tool(annotations=READ_ONLY)
def list_code_documents() -> dict[str, Any]:
    """Electrical codes the user has imported (code, edition, number of sections)."""
    return {"codes": codes.documents()}


# ------------------------------------------------------------------ NEC 2017 calculations

Material = Annotated[Literal["copper", "aluminum"], Field(description="Conductor material")]
Temp = Literal[60, 75, 90]
SizeAwg = Annotated[str | None, Field(description="AWG / kcmil, e.g. '12', '4/0', '250'")]
SizeMm2 = Annotated[float | None, Field(gt=0, description="Metric conductor size in mm2 (instead of size)")]


class NecConductor(BaseModel):
    """A building wire (wire_type + size), a catalog cable (code) or an outside diameter."""

    wire_type: str | None = Field(None, description="Chapter 9 Table 5 type: THHN, THWN, XHHW, RHH, RHW, THW, TW")
    size: str | None = Field(None, description="AWG / kcmil for wire_type, e.g. '12', '1/0', '250'")
    code: str | None = Field(None, description="Catalog cable code (counts as one conductor)")
    od_mm: float | None = Field(None, gt=0, description="Outside diameter, mm")
    qty: int = Field(1, ge=1)


class NecTrayCable(BaseModel):
    """A cable in a tray: catalog code, or od_mm + cores + size_mm2."""

    code: str | None = Field(None, description="Catalog code, e.g. CU-XLPE-4C-95 (gives OD, cores, size, voltage)")
    od_mm: float | None = Field(None, gt=0)
    cores: int | None = Field(None, ge=1, description="1 = single-conductor cable")
    size_mm2: float | None = Field(None, gt=0, description="Conductor size, mm2")
    control: bool | None = Field(None, description="Control / signal cable (catalog signal cables are by default)")
    voltage: str | None = Field(None, description="Rating, e.g. '0.6/1 kV' (over 2000 V uses 392.22(C))")
    qty: int = Field(1, ge=1)


@mcp.tool(annotations=READ_ONLY)
def nec_ampacity(
    size: SizeAwg = None,
    size_mm2: SizeMm2 = None,
    material: Material = "copper",
    insulation_c: Annotated[Temp, Field(description="Conductor insulation rating, °C (THHN/XHHW-2 = 90)")] = 90,
    ambient_c: float = 30,
    current_carrying: Annotated[int, Field(ge=1, description="Current-carrying conductors in the raceway / cable")] = 3,
    termination_c: Annotated[Temp | None, Field(description="Terminal rating if the equipment is marked; omit = 110.14(C)(1)")] = None,
) -> dict[str, Any]:
    """NEC 2017 conductor ampacity: Table 310.15(B)(16) x ambient correction x adjustment for more than
    three conductors, limited by the terminal temperature (110.14(C)), with the 240.4(D) limit."""
    return _run(nec.ampacity, size, size_mm2, material, insulation_c, ambient_c, current_carrying, termination_c)


@mcp.tool(annotations=READ_ONLY)
def nec_select_conductor(
    continuous_a: Annotated[float, Field(ge=0, description="Continuous load, A (3 hours or more)")] = 0,
    noncontinuous_a: Annotated[float, Field(ge=0, description="Noncontinuous load, A")] = 0,
    circuit: Literal["branch", "feeder"] = "branch",
    material: Material = "copper",
    insulation_c: Temp = 90,
    ambient_c: float = 30,
    current_carrying: Annotated[int, Field(ge=1)] = 3,
    termination_c: Temp | None = None,
    ocpd_a: Annotated[float | None, Field(gt=0, description="Breaker / fuse rating; omit = smallest standard rating for the load")] = None,
    parallel_sets: Annotated[int, Field(ge=1, le=20)] = 1,
    length_m: Annotated[float | None, Field(gt=0, description="One-way length, to check voltage drop")] = None,
    voltage: Annotated[float | None, Field(gt=0, description="System voltage (line-to-line for 3-phase)")] = None,
    phases: Literal[1, 3] = 3,
    power_factor: Annotated[float, Field(gt=0, le=1)] = 0.85,
    conduit: Literal["pvc", "aluminum", "steel"] = "pvc",
    frequency_hz: Annotated[float, Field(description="60 = Table 9 as printed; 50 scales the reactance")] = 60,
    max_drop_percent: float = 3,
) -> dict[str, Any]:
    """NEC 2017: smallest conductor for a load: 210.19(A)(1) / 215.2(A)(1) (a) 125% of continuous at the
    terminal column and (b) the load after correction / adjustment, overcurrent protection (240.4, 240.6),
    and voltage drop when length and voltage are given. Also gives the metric equivalent size."""
    return _run(nec.select_conductor, continuous_a, noncontinuous_a, material, insulation_c, ambient_c,
                current_carrying, termination_c, ocpd_a, circuit, parallel_sets, length_m, voltage, phases,
                power_factor, conduit, frequency_hz, max_drop_percent)


@mcp.tool(annotations=READ_ONLY)
def nec_voltage_drop(
    current_a: Annotated[float, Field(gt=0)],
    length_m: Annotated[float, Field(gt=0, description="One-way length")],
    voltage: Annotated[float, Field(gt=0, description="Line-to-line for 3-phase")],
    size: SizeAwg = None,
    size_mm2: SizeMm2 = None,
    phases: Literal[1, 3] = 3,
    power_factor: Annotated[float, Field(gt=0, le=1)] = 0.85,
    material: Material = "copper",
    conduit: Literal["pvc", "aluminum", "steel"] = "pvc",
    frequency_hz: float = 60,
    parallel_sets: Annotated[int, Field(ge=1)] = 1,
    limit_percent: float = 3,
) -> dict[str, Any]:
    """Voltage drop with NEC Chapter 9 Table 9 (R and XL, effective Z at the power factor)."""
    return _run(nec.voltage_drop, current_a, length_m, voltage, size, size_mm2, phases, power_factor, material,
                conduit, frequency_hz, parallel_sets, limit_percent)


@mcp.tool(annotations=READ_ONLY)
def nec_egc_size(
    ocpd_a: Annotated[float, Field(gt=0, description="Rating of the breaker / fuse ahead of the circuit")],
    material: Material = "copper",
    phase_size: Annotated[str | None, Field(description="Installed phase conductor size (AWG / kcmil)")] = None,
    phase_size_for_ampacity: Annotated[str | None, Field(description="Minimum phase size for ampacity, when it was increased (e.g. for voltage drop)")] = None,
) -> dict[str, Any]:
    """Equipment grounding conductor size: Table 250.122, increased in proportion per 250.122(B)."""
    return _run(nec.egc_size, ocpd_a, material, phase_size, phase_size_for_ampacity)


@mcp.tool(annotations=READ_ONLY)
def nec_conduit_fill(
    conductors: Annotated[list[NecConductor], Field(min_length=1)],
    conduit_type: Annotated[str, Field(description="EMT, IMC, RMC, PVC 40, PVC 80, ENT, FMC, LFMC, LFNC-A/B/C, ...")] = "EMT",
    trade_size: Annotated[str | None, Field(description="Check this size (e.g. '1', '1-1/4' or metric 35); omit = choose")] = None,
    nipple: Annotated[bool, Field(description="Nipple of 600 mm or less (60% fill)")] = False,
) -> dict[str, Any]:
    """NEC Chapter 9 conduit fill: Table 1 percentages, Table 4 conduit areas, Table 5 wire areas
    (cables by their OD)."""
    return _run(nec.conduit_fill, [c.model_dump() for c in conductors], conduit_type, trade_size, nipple)


@mcp.tool(annotations=READ_ONLY)
def nec_tray_fill(
    cables: Annotated[list[NecTrayCable], Field(min_length=1)],
    tray_type: Literal["ladder", "ventilated_trough", "wire_mesh", "solid_bottom", "ventilated_channel", "solid_channel"] = "ladder",
    width_mm: Annotated[float | None, Field(gt=0, description="Check this inside width; omit = smallest that passes")] = None,
    depth_mm: Annotated[float | None, Field(gt=0, description="Usable inside depth (needed for control / signal cables only)")] = None,
) -> dict[str, Any]:
    """NEC 2017 392.22 cable tray fill (multiconductor (A), single-conductor (B), over 2000 V (C)):
    chooses the rule from the cable sizes and gives the limit and the width that passes."""
    return _run(nec.tray_fill, [c.model_dump() for c in cables], tray_type, width_mm, depth_mm)


# ------------------------------------------------------------------ sizing


@mcp.tool(annotations=READ_ONLY)
def size_cable_tray(
    cables: Cables,
    formation: Literal["touching", "spaced"] | None = None,
    method: Literal["fill_ratio", "single_layer"] | None = None,
    fill_limit: float | None = None,
    spare: float | None = None,
    project: Annotated[str | None, Field(description="Project name, for its saved defaults")] = None,
) -> dict[str, Any]:
    """AUTO mode: choose the smallest standard cable tray (width x depth).

    fill_limit and spare are fractions (0.4 = 40%); left out = the user's saved defaults
    (set_default), else touching / fill_ratio / 0.40 / 0.25. 'spaced' formation leaves
    one cable diameter between cables and always sizes as a single layer.
    """
    d = _lib(library.defaults, project)
    return _run(calc.size_tray, _items(cables), formation or d["tray_formation"], method or d["tray_method"],
                d["tray_fill_limit"] if fill_limit is None else fill_limit, d["tray_spare"] if spare is None else spare)


@mcp.tool(annotations=READ_ONLY)
def size_trunking(
    cables: Cables,
    fill_limit: float | None = None,
    spare: float | None = None,
    project: Annotated[str | None, Field(description="Project name, for its saved defaults")] = None,
) -> dict[str, Any]:
    """AUTO mode: choose the smallest standard trunking. Left out = saved defaults, else 40% fill, 0 spare."""
    d = _lib(library.defaults, project)
    return _run(calc.size_trunking, _items(cables), d["trunking_fill_limit"] if fill_limit is None else fill_limit,
                d["trunking_spare"] if spare is None else spare)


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
async def revit_job_status(
    job_id: Annotated[str, Field(description="job_id returned by a revit_* tool that answered status='running'")],
    wait_seconds: Annotated[float, Field(ge=0, le=50, description="How long to wait for it to finish")] = 30,
) -> Any:
    """Result of a long Revit job (a big clash run, a sync, a confirmation the user has not answered yet).
    Returns status='done' with the result, or status='running' again: then tell the user and ask again."""
    try:
        return await jobs.status(job_id, wait_seconds)
    except JobError as e:
        raise ToolError(str(e)) from e


@mcp.tool(annotations=READ_ONLY)
async def revit_instances() -> Any:
    """Every Revit open with the KH Elec. add-in: process id, version and open model.
    Use when several Revit windows are open, then revit_use_instance to choose one."""
    found = await revit.instances()
    if not found:
        raise ToolError(NOT_RUNNING)
    return {"instances": found, "jobs": jobs.list()}


@mcp.tool(annotations=READ_ONLY)
async def revit_use_instance(
    pid: Annotated[int | None, Field(description="Process id from revit_instances; omit to go back to the newest Revit")] = None,
) -> Any:
    """Send all later revit_* calls to this Revit (when several are open)."""
    try:
        inst = revit.use(pid)
    except RevitBridgeError as e:
        raise ToolError(str(e)) from e
    if inst is None:
        return {"using": "the newest Revit"}
    return {"using": {"pid": inst.get("pid"), "revit_version": inst.get("version")}}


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
Spare = Annotated[float | None, Field(description="Spare fraction; omitted = saved default (system tray/trunking) or 0.25 for trays, 0 for trunking; not used for conduits")]


def _containment_args(element_ids, all_elements, system, cables, formation, method, fill_limit, spare,
                      project=None, **extra) -> dict[str, Any]:
    if cables is not None:
        _run(calc.parse_cable_list, cables)  # fail early, with the same message Revit would give
    # the user's saved defaults for values left out (spare only when the system is known)
    d = _lib(library.defaults, project)
    formation = formation or d["tray_formation"]
    method = method or d["tray_method"]
    if fill_limit is None:
        fill_limit = d["trunking_fill_limit"] if system == "trunking" else d["tray_fill_limit"]
    if spare is None and system in ("tray", "trunking"):
        spare = d[system + "_spare"]
    return _args(element_ids=element_ids, all=all_elements or None, system=system, cables=cables, formation=formation,
                 method=method, fill_limit=fill_limit, spare=spare, **extra)


@mcp.tool(annotations=READ_ONLY)
async def revit_size_containment(
    element_ids: ContainmentIds = None,
    all_elements: Annotated[bool, Field(description="Every cable tray and conduit in the model")] = False,
    system: System = "auto",
    cables: ContainmentCables = None,
    formation: Literal["touching", "spaced"] | None = None,
    method: Literal["fill_ratio", "single_layer"] | None = None,
    fill_limit: Annotated[float | None, Field(description="Trays and trunking; conduits use 53/31/40%. Omit = saved default")] = None,
    spare: Spare = None,
    project: Annotated[str | None, Field(description="Project name, for its saved defaults")] = None,
) -> Any:
    """KH Containment Sizer in Revit, PREVIEW for cable trays, trunking and conduits: current size, cables,
    recommended size, fill and status (ok / too small / larger than needed / no cables / error). Changes nothing."""
    return await _revit(revit.call("size_containment", _containment_args(
        element_ids, all_elements, system, cables, formation, method, fill_limit, spare, project)))


@mcp.tool(annotations=MODIFIES)
async def revit_apply_containment_sizes(
    element_ids: ContainmentIds = None,
    all_elements: bool = False,
    system: System = "auto",
    cables: ContainmentCables = None,
    formation: Literal["touching", "spaced"] | None = None,
    method: Literal["fill_ratio", "single_layer"] | None = None,
    fill_limit: float | None = None,
    spare: Spare = None,
    project: Annotated[str | None, Field(description="Project name, for its saved defaults")] = None,
    only_too_small: Annotated[bool, Field(description="Only enlarge elements that are too small; never shrink")] = False,
) -> Any:
    """KH Containment Sizer in Revit, APPLY: resize trays/trunking (width, height) or conduits (diameter),
    write KH_Fill (and KH_Cables when cables is given). Run revit_size_containment first and tell the user
    what will change. CHANGES THE MODEL (confirmed in Revit, one undo)."""
    return await _revit(revit.call("apply_containment_sizes", _containment_args(
        element_ids, all_elements, system, cables, formation, method, fill_limit, spare, project,
        only_too_small=only_too_small or None)))


@mcp.tool(annotations=WRITES_FILE)
async def revit_export_containment_sizes(
    element_ids: ContainmentIds = None,
    all_elements: bool = True,
    system: System = "auto",
    formation: Literal["touching", "spaced"] | None = None,
    method: Literal["fill_ratio", "single_layer"] | None = None,
    fill_limit: float | None = None,
    spare: Spare = None,
    project: Annotated[str | None, Field(description="Project name, for its saved defaults")] = None,
    file_name: str | None = None,
) -> Any:
    """Containment sizing report (from each element's KH_Cables) to Excel. Returns the path."""
    return await _revit(revit.call("export_containment_sizes", _containment_args(
        element_ids, all_elements, system, None, formation, method, fill_limit, spare, project, file_name=file_name)))


# ------------------------------------------------------------------ MEP supports

SupportSystem = Literal["duct", "pipe", "tray", "conduit"]
SupportIds = Annotated[list[int] | None, Field(description="Duct / pipe / cable tray / conduit ids; omit to use the selection "
                                                           "(or view / all_elements)")]


class SupportRuleIn(BaseModel):
    spacing_m: float = Field(description="Maximum distance between supports, m")
    end_m: float = Field(0.6, description="Distance of the first and last support from the run ends (and fittings), m")
    max_size_mm: float | None = Field(None, description="Rule applies up to this size (nominal diameter, or width for "
                                                        "rectangular ducts and trays); omit = any size")
    match: str | None = Field(None, description="Only types whose name contains this, e.g. 'PVC'")
    source: str | None = Field(None, description="Where the value comes from, e.g. 'Project spec 23 05 29'")


WallBrackets = Annotated[bool, Field(description="A run whose side is within wall_gap_m of a wall gets a wall bracket "
                                                "(arm out of the wall), not a hanger from the slab")]
Mount = Annotated[Literal["auto", "ceiling", "wall", "floor"], Field(
    description="auto (default): wall bracket where a wall is within wall_gap_m, floor stand / frame where a floor or roof "
                "is below and nothing is above or the floor is closer, hanger elsewhere; ceiling: always hangers from the "
                "slab; wall: always wall brackets on the nearest wall within 3 m (hanger where there is none); floor: always "
                "stands / frames on the floor or roof below (hanger where there is none). Force one only when the user asks")]
GroupPipes = Annotated[bool, Field(description="Parallel pipes at the same level, side by side within group_gap_m, share one "
                                              "trapeze (spacing of the smallest pipe) with a clamp per pipe: insulated clamp "
                                              "(PP-15) on insulated pipes, lined clamp (PP-13) on bare ones; on the floor a "
                                              "two-post frame (PP-16) with each pipe hung under it")]
GroupGap = Annotated[float | None, Field(ge=0, le=1, description="Largest side gap between pipes of one group, m; omit = "
                                                                  "the project's pipe_group_gap_mm limit (300 mm by default)")]
GroupConduits = Annotated[bool, Field(description="Conduits side by side (clear gap up to the group_gap_mm limit, 150 mm by "
                                                 "default) or stacked share ONE support per station: a CN-04 trapeze with a "
                                                 "channel per tier (KH Tiers) and a CN-08 strut clamp per conduit. Coincident "
                                                 "conduits (same centre line and elevation) are reported as Warnings and get "
                                                 "no supports")]
Limits = Annotated[dict[str, float] | None, Field(description="Engineering limits for this call only, e.g. {'max_tiers': 4, "
                                                             "'group_gap_mm': 200} (list_support_limits; save them per "
                                                             "project with set_support_limit)")]
MaxRod = Annotated[float | None, Field(description="Longest rod searched for structure above, m; omit = the project's "
                                                    "max_rod_mm limit (6 m by default)")]
# family_types keys: what kind of support point a family is used for
FamilyKey = Literal["tray", "duct", "duct_round", "pipe", "conduit", "pipe_large", "pipe_insulated",
                    "tray_wall", "duct_wall", "pipe_wall", "pipe_wall_small", "conduit_wall",
                    "conduit_soffit", "conduit_group", "conduit_clamp", "pipe_group", "pipe_clamp", "pipe_clamp_insulated",
                    "tray_floor", "duct_floor", "duct_round_floor", "pipe_floor", "conduit_floor", "pipe_floor_group",
                    "tray_stack", "stack", "floor_stack", "mixed_trapeze", "mixed_floor",
                    "brace_lateral", "brace_longitudinal",
                    "tray_riser_slab", "tray_riser_wall", "duct_riser_slab", "duct_riser_wall",
                    "duct_round_riser_slab", "duct_round_riser_wall", "pipe_riser_slab", "pipe_riser_wall",
                    "conduit_riser_slab", "conduit_riser_wall"]
Risers = Annotated[bool, Field(description="Vertical runs get a support resting on every slab they pass through (PP-19 "
                                          "round, DT-09 ducts, CT-09 trays) and wall brackets between floors at the same "
                                          "spacing rule on the nearest wall within 1 m (PP-20, DT-10, CT-10)")]
StackTiers = Annotated[bool, Field(description="Trays / rectangular ducts stacked right above each other share one "
                                              "multi-tier support (common rods to the lowest tier, a channel per tier)")]
WallGap = Annotated[float, Field(ge=0, le=3, description="Wall face to the side of the run, m, for a wall bracket")]


def _support_args(element_ids, view, all_elements, systems, include_links, max_rod_m, project, rules=None,
                  wall_brackets=True, wall_gap_m=0.3, stack_tiers=True, mount="auto", group_pipes=True, group_gap_m=None,
                  risers=True, group_conduits=True, limits=None, excel=False, **extra):
    return _args(element_ids=element_ids, view=view or None, all=all_elements or None, systems=systems,
                 include_links=include_links, max_rod_m=max_rod_m, wall_brackets=wall_brackets, wall_gap_m=wall_gap_m,
                 stack_tiers=stack_tiers, mount=mount, group_pipes=group_pipes, group_gap_m=group_gap_m,
                 risers=risers, group_conduits=group_conduits, limits=limits or None, excel=excel or None, project=project,
                 rules={k: [r.model_dump(exclude_none=True) for r in v] for k, v in rules.items()} if rules else None,
                 **extra)


@mcp.tool(annotations=READ_ONLY)
def list_support_rules(project: Project = None) -> dict[str, Any]:
    """Support (hanger) spacing per MEP system and size: conduit = NEC 2017 (358.30, 342.30, 344.30, Table 352.30);
    tray, duct and pipe = PROJECT DEFAULTS, not code values, until the user saves their own (set_support_rule).
    Each rule says its source and origin (standard / yours / project)."""
    return {"rules": _lib(library.support_rules, project),
            "note": "Tray spacing per NEC 392.30(A) follows the manufacturer's instructions; duct and pipe spacing follow "
                    "the project specification (e.g. SMACNA, MSS SP-58). Confirm them with the user."}


@mcp.tool(annotations=LOCAL_WRITE)
def set_support_rule(
    system: SupportSystem,
    rules: Annotated[list[SupportRuleIn] | None, Field(description="The whole list for this system; empty = back to standard")] = None,
    project: Project = None,
) -> dict[str, Any]:
    """Save the user's support spacing for one system (whole list, smallest size first), for a project or globally.
    The Revit MEP Supports window and revit_place_supports use it."""
    return _lib(library.set_support_rules, system, [r.model_dump() for r in rules] if rules else None, project)


@mcp.tool(annotations=READ_ONLY)
def list_support_limits(project: Project = None) -> dict[str, Any]:
    """The engineering limits of the MEP support tool (group_gap_mm, tier tolerance, max_tiers, max_rod_mm, max_leg_mm,
    max_arm_mm, duplicate_tolerance_mm, ...): each with its value, default and origin (default / yours / project). The
    defaults are PROJECT DEFAULTS from the change requirements, not code values; set the project's with set_support_limit."""
    return _lib(library.support_limits, project)


@mcp.tool(annotations=LOCAL_WRITE)
def set_support_limit(
    key: Annotated[str, Field(description="A limit from list_support_limits, e.g. 'group_gap_mm' or 'max_tiers'")],
    value: Annotated[float | None, Field(description="New value (mm unless the name says otherwise); omit = back to the default")] = None,
    project: Project = None,
) -> dict[str, Any]:
    """Save one engineering limit of the support tool for a project (or for all projects). The Revit MEP Supports
    tool uses it on the next preview / place."""
    return _lib(library.set_support_limit, key, value, project)


@mcp.tool(annotations=READ_ONLY)
def mep_support_count(
    system: SupportSystem,
    length_m: Annotated[float, Field(description="Length of a straight run, m")],
    size_mm: Annotated[float | None, Field(description="Nominal diameter, or width for rectangular ducts and trays")] = None,
    type_name: Annotated[str, Field(description="Type name, e.g. 'PVC Schedule 40' (rules with 'match')")] = "",
    project: Project = None,
) -> dict[str, Any]:
    """How many supports a straight run needs and where (m from the start), with the rule used. No Revit needed."""
    rule = _lib(library.support_rule_for, _lib(library.support_rules, project), system, size_mm, type_name)
    pos = library.support_positions(length_m, rule["spacing_m"], rule.get("end_m", 0.6))
    return {"system": system, "length_m": length_m, "size_mm": size_mm, "supports": len(pos), "positions_m": pos,
            "rule": rule}


@mcp.tool(annotations=READ_ONLY)
async def revit_preview_supports(
    element_ids: SupportIds = None,
    view: Annotated[bool, Field(description="Every run in the active view")] = False,
    all_elements: Annotated[bool, Field(description="Every run in the model")] = False,
    systems: Annotated[list[SupportSystem] | None, Field(description="Omit = all four")] = None,
    include_links: Annotated[bool, Field(description="Find slabs / beams above in linked models too")] = True,
    max_rod_m: MaxRod = None,
    project: Annotated[str | None, Field(description="Project name, for its saved support rules")] = None,
    rules: Annotated[dict[SupportSystem, list[SupportRuleIn]] | None,
                     Field(description="Override the saved spacing for this call only")] = None,
    wall_brackets: WallBrackets = True,
    wall_gap_m: WallGap = 0.3,
    stack_tiers: StackTiers = True,
    mount: Mount = "auto",
    group_pipes: GroupPipes = True,
    group_gap_m: GroupGap = None,
    risers: Risers = True,
    group_conduits: GroupConduits = True,
    limits: Limits = None,
    excel: Annotated[bool, Field(description="Also write the report and the station BOQ to Excel")] = False,
) -> Any:
    """MEP supports PREVIEW in Revit: supports per run and per system, rule used, rod length from the slab / beam /
    ceiling above to the underside of each run, wall brackets where a wall is close beside the run, floor stands,
    shared pipe-group supports, conduit straps on the soffit, riser supports on slabs and walls, runs with no structure above, runs skipped (vertical,
    curved, too short). Returns the validation report: issues [{severity Error|Warning, rule (R-01 ...), ids, message}],
    errors, warnings, can_place, and the conduit-group station BOQ (rods, channels per tier, clamps per size, anchors).
    Any Error blocks revit_place_supports: tell the user each one. Changes nothing."""
    return await _revit(revit.call("preview_supports", _support_args(
        element_ids, view, all_elements, systems, include_links, max_rod_m, project, rules, wall_brackets, wall_gap_m, stack_tiers, mount,
        group_pipes, group_gap_m, risers, group_conduits, limits, excel)))


@mcp.tool(annotations=MODIFIES)
async def revit_place_supports(
    element_ids: SupportIds = None,
    view: bool = False,
    all_elements: bool = False,
    systems: list[SupportSystem] | None = None,
    include_links: bool = True,
    max_rod_m: MaxRod = None,
    project: str | None = None,
    rules: dict[SupportSystem, list[SupportRuleIn]] | None = None,
    wall_brackets: WallBrackets = True,
    wall_gap_m: WallGap = 0.3,
    stack_tiers: StackTiers = True,
    mount: Mount = "auto",
    group_pipes: GroupPipes = True,
    group_gap_m: GroupGap = None,
    risers: Risers = True,
    group_conduits: GroupConduits = True,
    limits: Limits = None,
    allow_unassigned: Annotated[bool, Field(description="Place even where no catalogue product holds the run's design OD "
                                                        "(KH_Product left empty). Only when the user says so")] = False,
    kh_families: Annotated[bool, Field(description="Use the KH support families (default; false = simple Generic Model "
                                                   "supports). Missing ones, or ones built by an older version, are built "
                                                   "and loaded first (about a second each). Defaults in list_support_families: CT-01 "
                                                   "trays, DT-01 / DT-05 ducts, PP-02 pipes, CN-03 conduits, CN-07 conduits "
                                                   "right under the slab; by a wall CT-02, DT-06, PP-17, PP-18 for pipes up to "
                                                   "50 mm and conduits; pipe groups PP-04 + PP-13 / PP-15; on the floor CT-05, "
                                                   "DT-07, PP-09, PP-16; risers PP-19 / PP-20, DT-09 / "
                                                   "DT-10, CT-09 / CT-10)")] = True,
    build_families: Annotated[bool, Field(description="Build / rebuild the KH families needed first (default)")] = True,
    family_types: Annotated[dict[FamilyKey, str] | None,
                            Field(description="Per kind of support: a KH code like 'PP-02' / 'CT-05', 'Family : Type', "
                                              "or 'simple' (Generic Model, no family)")] = None,
    family_type: Annotated[str | None, Field(description="One 'Family : Type' for every system (origin at the top centre of the "
                                                         "support bar, X across the run); omit all = simple Generic Model supports")] = None,
    width_parameter: str = "Width",
    rod_parameter: str = "Rod Length",
    replace: Annotated[bool, Field(description="Remove this tool's earlier supports on the same runs first")] = True,
) -> Any:
    """Place MEP supports (hangers, trapezes for trays and rectangular ducts) along ducts, pipes, cable trays and
    conduits. Run revit_preview_supports first and tell the user the count and the spacing rules (say which are
    project defaults, not code values). Refused, changing nothing, while the report has an Error (allow_unassigned
    lets 'no catalogue product' errors through). CHANGES THE MODEL (confirmed in Revit, one undo)."""
    return await _revit(revit.call("place_supports", _support_args(
        element_ids, view, all_elements, systems, include_links, max_rod_m, project, rules, wall_brackets, wall_gap_m, stack_tiers, mount,
        group_pipes, group_gap_m, risers, group_conduits, limits, allow_unassigned=allow_unassigned or None, kh_families=kh_families, build_families=build_families, family_types=family_types, family_type=family_type,
        width_parameter=width_parameter, rod_parameter=rod_parameter, replace=replace)))


@mcp.tool(annotations=READ_ONLY)
def list_support_families(
    code: Annotated[str | None, Field(description="One family, e.g. 'PP-02'")] = None,
    system: Annotated[SupportSystem | None, Field(description="Only families for this system")] = None,
) -> dict[str, Any]:
    """The 71 KH MEP support families (CT trays, PP pipes, DT ducts, CN conduits, MS multi-service, EQ equipment,
    SB seismic bracing, FX fixings): what each is, its mount (ceiling / floor types are placed along runs by
    revit_place_supports; wall, riser, rack, surface, equipment, bracing and fixing types are placed by hand) and
    its parameters. No Revit needed."""
    return _lib(support_families.summary, code, system)


@mcp.tool(annotations=MODIFIES)
async def revit_create_support_families(
    codes: Annotated[list[str] | None, Field(description="e.g. ['CT-01', 'PP-02']; omit = all 70")] = None,
    folder: Annotated[str | None, Field(description="Where to save the .rfa files; omit = %LOCALAPPDATA%\\KH-Elec\\families\\Revit <version>")] = None,
    template_path: Annotated[str | None, Field(description="Metric Generic Model.rft; found automatically")] = None,
    load: bool = True,
) -> Any:
    """Build the KH support families in Revit as parametric Generic Model families (.rfa, with KH shared
    parameters for schedules) and load them into the model. About a minute for all 70; returns the ones that
    failed or did not flex. CHANGES THE MODEL (loads families; confirmed in Revit)."""
    return await _revit(revit.call("create_support_families", _args(codes=codes, folder=folder, template_path=template_path, load=load)))


@mcp.tool(annotations=READ_ONLY)
async def revit_list_support_families() -> Any:
    """KH support families loaded in the open model, and the ones not loaded yet."""
    return await _revit(revit.call("list_support_families"))


@mcp.tool(annotations=MODIFIES)
async def revit_delete_supports(
    element_ids: SupportIds = None,
    all_elements: Annotated[bool, Field(description="Every support this tool placed in the model")] = False,
) -> Any:
    """Delete the supports this tool placed (Comments start with KH-SUPPORT) on the given runs, or all of them.
    CHANGES THE MODEL (confirmed in Revit, one undo)."""
    return await _revit(revit.call("delete_supports", _args(element_ids=element_ids, all=all_elements or None)))


@mcp.tool(annotations=WRITES_FILE)
async def revit_check_supports(
    project: Annotated[str | None, Field(description="Project name, for its saved limits")] = None,
    limits: Limits = None,
    excel: Annotated[bool, Field(description="Also write the report to Excel")] = False,
) -> Any:
    """R-15 check of the KH supports already in the model (changes nothing). counts must all be 0: identical_xyz,
    legs_over_max_leg, clamp_range_not_od, hangers_under_floor_frames, separate_upper_tier_instances,
    hydronic_on_non_insulated_supports; pass = all zero; issues = Severity | Rule | IDs | Message rows."""
    return await _revit(revit.call("check_supports", _args(project=project, limits=limits, excel=excel or None)))


@mcp.tool(annotations=WRITES_FILE)
async def revit_export_supports(file_name: str | None = None) -> Any:
    """Excel list of the KH supports in the model (run, system, size, rod length, level, position) with totals
    per system. Returns the path."""
    return await _revit(revit.call("export_supports", _args(file_name=file_name)))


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
    """The user's own buttons on the My Tools panel (KH Elec. add-in)."""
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
    The same name replaces an existing button. The user confirms in Revit.
    KH Clash Manager steps work too, e.g. a weekly clash check:
    [{command: clash_run, args: {test: 'Ducts vs Beams'}},
     {command: clash_export_excel, args: {source: 'run', status: 'New'}}]
    (clash commands that change the model cannot be button steps)."""
    return await _revit(revit.call("add_my_tool", _args(
        name=name, description=description, icon_text=icon_text, color=color,
        steps=[s.model_dump() for s in steps])))


@mcp.tool(annotations=MODIFIES)
async def revit_remove_my_tool(name: str) -> Any:
    """Remove one of the user's My Tools buttons."""
    return await _revit(revit.call("remove_my_tool", {"name": name}))


# ------------------------------------------------------------------ KH Clash Manager

ClashSource = Annotated[
    Literal["model", "run", "navisworks"],
    Field(description="'model' = clash records saved in the Revit model by KH Clash Manager, "
                      "'run' = the last clash_run in this session, 'navisworks' = the last imported report"),
]
ClashId = Annotated[str, Field(description="Clash id from revit_clash_list (e.g. M-0003) or its clash key")]


class ClashSet(BaseModel):
    sources: list[str] = Field(default_factory=lambda: ["host"], description="'host' and/or link names from revit_clash_sources")
    categories: list[str] = Field(min_length=1, description="Category names, e.g. 'Ducts', 'Cable Trays', 'Structural Framing'")


async def _clash(command: str, args: dict[str, Any] | None = None) -> Any:
    return await jobs.run(command, _clash_call(command, args))


async def _clash_call(command: str, args: dict[str, Any] | None = None) -> Any:
    try:
        return await revit.call(command, args or {})
    except RevitBridgeError as e:
        if "Unknown command" in str(e):
            raise ToolError(
                "KH Clash Manager is not connected to the AI bridge in this Revit. Install KH Clash Manager, "
                "then re-run the KH Elec. installer (it adds the AI connector), and restart Revit.") from e
        raise ToolError(str(e)) from e


@mcp.tool(annotations=READ_ONLY)
async def revit_clash_sources() -> Any:
    """KH Clash Manager: the host model and links that can be clash-checked, with the
    clash categories found in each. Call before revit_clash_run."""
    return await _clash("clash_sources")


@mcp.tool(annotations=READ_ONLY)
async def revit_clash_run(
    a: ClashSet | None = None,
    b: ClashSet | None = None,
    name: Annotated[str, Field(description="Test name, e.g. 'Ducts vs Beams L02'")] = "AI clash test",
    type: Literal["hard", "clearance"] = "hard",
    clearance_mm: Annotated[float | None, Field(gt=0, le=10000, description="Required for clearance tests")] = None,
    test: Annotated[str | None, Field(description="Run a test saved in the model (revit_clash_tests) instead of a, b, type")] = None,
) -> Any:
    """KH Clash Manager: run a clash detection test between set A and set B (host and/or links),
    or a saved test by name. Results stay in memory (nothing is saved to the model); review them with
    revit_clash_summary / revit_clash_list using source='run'. Large models can take minutes.
    An incomplete run never means the unchecked pairs are clash-free: say so if 'complete' is false."""
    if test:
        return await _clash("clash_run", {"test": test})
    if a is None or b is None:
        raise ToolError("Give both a and b (sets to check), or test (a saved test name).")
    if type == "clearance" and clearance_mm is None:
        raise ToolError("clearance_mm is required for a clearance test.")
    return await _clash("clash_run", _args(
        name=name, type=type, clearance_mm=clearance_mm if type == "clearance" else None,
        a=a.model_dump(), b=b.model_dump()))


@mcp.tool(annotations=READ_ONLY)
async def revit_clash_import_navisworks(
    path: Annotated[str, Field(description="Full path of the Navisworks clash report (.xml) on the user's PC")],
) -> Any:
    """KH Clash Manager: read a Navisworks clash report for review (source='navisworks')."""
    return await _clash("clash_import_navisworks", {"path": path})


@mcp.tool(annotations=READ_ONLY)
async def revit_clash_summary(source: ClashSource = "model", refresh: bool = False) -> Any:
    """KH Clash Manager: clash counts by status, test, type, discipline pair and category pair.
    refresh=True re-reads the records saved in the model."""
    return await _clash("clash_summary", {"source": source, "refresh": refresh})


@mcp.tool(annotations=READ_ONLY)
async def revit_clash_list(
    source: ClashSource = "model",
    status: Annotated[str | None, Field(description="New, Active, Reviewed, Approved or Resolved")] = None,
    test: Annotated[str | None, Field(description="Part of the test name")] = None,
    discipline: str | None = None,
    category: Annotated[str | None, Field(description="Part of an element category, e.g. 'Duct'")] = None,
    search: Annotated[str | None, Field(description="Text in element names, description, comments or assignee")] = None,
    limit: Annotated[int, Field(ge=1, le=500)] = 50,
    offset: Annotated[int, Field(ge=0)] = 0,
) -> Any:
    """KH Clash Manager: list clashes (id, status, test, both elements with category,
    discipline and element id, distance, assignee, priority, comments). Page with offset."""
    return await _clash("clash_list", _args(source=source, status=status, test=test, discipline=discipline,
                                             category=category, search=search, limit=limit, offset=offset))


@mcp.tool(annotations=ToolAnnotations(readOnlyHint=False, destructiveHint=False, openWorldHint=False))
async def revit_clash_show(
    id: ClashId | None = None,
    source: ClashSource = "model",
    action: Literal["select", "zoom", "isolate", "hide", "reset"] = "zoom",
) -> Any:
    """KH Clash Manager: show a clash to the user in the active Revit view. isolate/hide are
    temporary view modes (no model data changes); 'reset' (no id) ends them."""
    if action != "reset" and not id:
        raise ToolError("id is required (from revit_clash_list).")
    return await _clash("clash_show", _args(id=id, source=source, action=action))


@mcp.tool(annotations=WRITES_FILE)
async def revit_clash_snapshot(id: ClashId, source: ClashSource = "model") -> Any:
    """KH Clash Manager: save a PNG of the active view framed on a clash (clashes saved in the
    model only). Returns the file path."""
    return await _clash("clash_snapshot", {"id": id, "source": source})


@mcp.tool(annotations=READ_ONLY)
async def revit_clash_saving_status() -> Any:
    """KH Clash Manager: can clashes be saved to this model? (its 'Enable saving' switch,
    model set up or not, number of stored clashes). Check before updating or saving."""
    return await _clash("clash_saving_status")


@mcp.tool(annotations=MODIFIES)
async def revit_clash_update(
    ids: Annotated[list[str], Field(min_length=1, max_length=500, description="Ids from revit_clash_list with source='model'")],
    status: Literal["Active", "Reviewed", "Approved", "Resolved"] | None = None,
    assigned_to: str | None = None,
    priority: Literal["none", "low", "medium", "high"] | None = None,
    comment: Annotated[str | None, Field(description="Appended to the existing comments")] = None,
) -> Any:
    """KH Clash Manager: change clashes saved in the model (status, assignee, priority, add a comment)
    in one transaction. The user confirms in Revit; KH Clash Manager records the Revit user and time
    and refuses edits if someone else changed the clash meanwhile."""
    if status is None and assigned_to is None and priority is None and comment is None:
        raise ToolError("Nothing to change: give status, assigned_to, priority or comment.")
    return await _clash("clash_update", _args(ids=ids, status=status, assigned_to=assigned_to, priority=priority, comment=comment))


@mcp.tool(annotations=READ_ONLY)
async def revit_clash_save_preview(
    rebaseline: Annotated[bool, Field(description="Move matching clashes of other tests to this test (status unchanged)")] = False,
    resolve_deleted: Annotated[bool, Field(description="Resolve clashes whose element was deleted")] = False,
) -> Any:
    """KH Clash Manager: what saving the last revit_clash_run would do (new clashes, updates,
    clashes needing the user's decision). Show the summary to the user before revit_clash_save_run."""
    return await _clash("clash_save_preview", {"rebaseline": rebaseline, "resolve_deleted": resolve_deleted})


@mcp.tool(annotations=MODIFIES)
async def revit_clash_save_run(
    preview_hash: Annotated[str, Field(description="preview_hash from revit_clash_save_preview")],
) -> Any:
    """KH Clash Manager: save the last clash run to the model exactly as previewed. Refused if the
    model changed since the preview. The user confirms in Revit."""
    return await _clash("clash_save_run", {"preview_hash": preview_hash})


@mcp.tool(annotations=READ_ONLY)
async def revit_clash_tests() -> Any:
    """KH Clash Manager: clash tests saved in the model (name, type, sets A and B).
    Run one with revit_clash_run(test=name)."""
    return await _clash("clash_tests")


@mcp.tool(annotations=MODIFIES)
async def revit_clash_save_test(
    name: Annotated[str | None, Field(max_length=100, description="Test name; default = the last run's name. Same name replaces it")] = None,
) -> Any:
    """KH Clash Manager: save the last revit_clash_run setup (type, sets A and B) as a reusable
    test in the model. The user confirms in Revit."""
    return await _clash("clash_save_test", _args(name=name))


MAX_EXPORT_CLASHES = 20000


@mcp.tool(annotations=WRITES_FILE)
async def revit_clash_export_excel(
    source: ClashSource = "model",
    status: Annotated[str | None, Field(description="New, Active, Reviewed, Approved or Resolved")] = None,
    test: str | None = None,
    discipline: str | None = None,
    category: str | None = None,
    search: str | None = None,
    file_name: str = "clash-report.xlsx",
    title: str = "",
) -> dict[str, Any]:
    """KH Clash Manager: Excel clash report in the export folder (KH_EXPORT_DIR): a Summary sheet
    (counts by status, test, disciplines, categories) and a filterable Clashes sheet with both
    elements, ids, assignee, priority and comments. Same filters as revit_clash_list."""
    filters = _args(status=status, test=test, discipline=discipline, category=category, search=search)
    return await jobs.run("clash_export_excel", _export_clashes(source, filters, file_name, title))


async def _export_clashes(source: str, filters: dict[str, Any], file_name: str, title: str) -> dict[str, Any]:
    summary = await _clash_call("clash_summary", {"source": source})
    clashes: list[dict[str, Any]] = []
    while len(clashes) < MAX_EXPORT_CLASHES:
        page = await _clash_call("clash_list", {"source": source, **filters, "limit": 500, "offset": len(clashes)})
        rows = page.get("clashes") or []
        clashes.extend(rows)
        if not rows or len(clashes) >= page.get("matching", 0):
            break
    name = Path(file_name).name  # never write outside the export folder
    if not name.lower().endswith(".xlsx"):
        name += ".xlsx"
    path = export_clash_report(summary, clashes, _export_dir() / name, title, filters)
    return {"path": str(path), "clashes": len(clashes), "truncated": len(clashes) >= MAX_EXPORT_CLASHES}


# ------------------------------------------------------------------ resources & prompts


@mcp.resource("kh-elec://catalog/cables", mime_type="application/json")
def cables_resource() -> str:
    """The full cable catalog (code, cores, size, OD)."""
    return json.dumps(calc.cable_catalog(), indent=2)


@mcp.resource("kh-elec://catalog/containment", mime_type="application/json")
def containment_resource() -> str:
    """Standard tray, trunking and conduit sizes used for auto-sizing."""
    return json.dumps(calc.containment_sizes(), indent=2)


@mcp.resource("kh-elec://library", mime_type="application/json")
def library_resource() -> str:
    """The user's rules, sizing defaults and saved commands."""
    return json.dumps(library.load(), indent=2, ensure_ascii=False)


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


# Small local models (Ollama, LM Studio) and some clients cope badly with 40+ tools:
# the "light" profile keeps the everyday ones.
LIGHT_TOOLS = {
    "search_cables", "size_cable_tray", "size_trunking", "size_conduit", "check_fill", "export_excel_report",
    "revit_status", "revit_job_status", "revit_count_elements", "revit_list_elements", "revit_takeoff",
    "revit_export_takeoff", "revit_model_health", "revit_select_elements", "revit_size_containment",
    "revit_apply_containment_sizes", "revit_clash_run", "revit_clash_summary", "revit_clash_list",
    "revit_clash_show", "revit_clash_export_excel",
    "list_rules", "remember_rule", "set_default", "save_command", "list_commands", "run_command",
    "search_code", "get_code_section", "nec_select_conductor", "nec_voltage_drop", "nec_tray_fill",
    "revit_preview_supports", "revit_place_supports",
}

# They only touch the user's own library file, and a command can only reach the tools that are left.
KEEP_IN_READ_ONLY = {"forget_rule", "delete_command", "run_command"}


def configure(profile: str = "full", read_only: bool = False) -> list[str]:
    """Keep only the tools of a profile; read_only also drops every tool that changes the model.
    Returns the names of the tools left."""
    if profile not in ("full", "light"):
        raise ValueError("profile must be 'full' or 'light'")
    for tool in list(mcp._tool_manager.list_tools()):
        drop = profile == "light" and tool.name not in LIGHT_TOOLS
        drop = drop or (read_only and tool.name not in KEEP_IN_READ_ONLY
                        and tool.annotations is not None and bool(tool.annotations.destructive_hint))
        if drop:
            mcp.remove_tool(tool.name)
    return sorted(t.name for t in mcp._tool_manager.list_tools())


def _env_flag(name: str) -> bool:
    return os.environ.get(name, "").strip().lower() in ("1", "true", "yes", "on")


def main() -> None:
    parser = argparse.ArgumentParser(description="KH Elec. MCP server")
    parser.add_argument("--http", action="store_true", help="serve streamable HTTP instead of stdio")
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=8000)
    parser.add_argument("--tools", choices=["full", "light"], default=os.environ.get("KH_ELEC_TOOLS", "full"),
                        help="light: about 20 everyday tools, for small local models (env KH_ELEC_TOOLS)")
    parser.add_argument("--read-only", action="store_true", default=_env_flag("KH_ELEC_READ_ONLY"),
                        help="no tool that changes the Revit model (env KH_ELEC_READ_ONLY=1)")
    parser.add_argument("--import-code", metavar="FILE",
                        help="index the user's copy of an electrical code (.pdf / .md / .txt) and exit "
                             "(used by the Code Search window in Revit)")
    parser.add_argument("--code", default="NEC", help="with --import-code: short name, e.g. NEC")
    parser.add_argument("--edition", default="", help="with --import-code: edition, e.g. 2017")
    args = parser.parse_args()
    if args.import_code:
        import sys
        try:
            result = codes.import_document(args.import_code, args.code, args.edition, apply=True)
        except calc.CalcError as e:
            print(json.dumps({"error": str(e)}, ensure_ascii=False))
            sys.exit(1)
        print(json.dumps({k: result[k] for k in ("code", "edition", "found", "saved")}, ensure_ascii=False))
        return
    configure(args.tools, args.read_only)
    if args.http:
        mcp.run("streamable-http", host=args.host, port=args.port)
    else:
        mcp.run()


if __name__ == "__main__":
    main()
