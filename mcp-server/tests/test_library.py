import json

import pytest
from mcp import Client

from kh_elec_mcp import library, server
from kh_elec_mcp.server import mcp

pytestmark = pytest.mark.anyio


@pytest.fixture
def anyio_backend():
    return "asyncio"


def data(res):
    assert not res.is_error, res.content
    return res.structured_content if res.structured_content is not None else json.loads(res.content[0].text)


def error(res) -> str:
    assert res.is_error
    return res.content[0].text


async def test_rules_global_and_project(library_dir):
    async with Client(mcp) as c:
        r1 = data(await c.call_tool("remember_rule", {"text": "Main feeders are always SWA"}))
        assert r1["status"] == "saved" and r1["rule"]["id"] == "R-0001"
        again = data(await c.call_tool("remember_rule", {"text": "main feeders are always swa"}))
        assert again["status"] == "already saved"
        await c.call_tool("remember_rule", {"text": "Use LS0H cables", "project": "Tower"})
        await c.call_tool("remember_rule", {"text": "Tray depth was too small at riser", "kind": "mistake",
                                            "fix": "Use 100 mm depth in risers", "project": "Tower"})

        glob = data(await c.call_tool("list_rules", {}))
        assert [r["text"] for r in glob["rules"]] == ["Main feeders are always SWA"]
        assert glob["other_projects"] == ["Tower"]
        tower = data(await c.call_tool("list_rules", {"project": "tower.RVT"}))  # case and .rvt do not matter
        assert len(tower["rules"]) == 3
        assert tower["rules"][2]["fix"] == "Use 100 mm depth in risers"

        data(await c.call_tool("forget_rule", {"rule_id": "r-0002"}))
        assert len(data(await c.call_tool("list_rules", {"project": "Tower"}))["rules"]) == 2
        assert "No rule" in error(await c.call_tool("forget_rule", {"rule_id": "R-0099"}))
    assert (library_dir / "library.json").is_file()


async def test_defaults_used_by_sizing():
    cables = [{"code": "CU-XLPE-4C-95", "qty": 6}]

    def area(r):
        return r["width_mm"] * r["depth_mm"]
    async with Client(mcp) as c:
        standard = data(await c.call_tool("size_cable_tray", {"cables": cables}))
        data(await c.call_tool("set_default", {"name": "tray_spare", "value": "60%"}))
        assert library.defaults()["tray_spare"] == 0.6
        mine = data(await c.call_tool("size_cable_tray", {"cables": cables}))
        assert area(mine) > area(standard)
        # project default wins; an explicit argument wins over both
        data(await c.call_tool("set_default", {"name": "tray_spare", "value": 0, "project": "Tower"}))
        tower = data(await c.call_tool("size_cable_tray", {"cables": cables, "project": "Tower"}))
        assert area(tower) < area(standard)
        given = data(await c.call_tool("size_cable_tray", {"cables": cables, "spare": 0.25}))
        assert area(given) == area(standard)
        assert "between 0 and 100" in error(await c.call_tool("set_default", {"name": "tray_spare", "value": 150}))
        data(await c.call_tool("set_default", {"name": "tray_spare", "value": ""}))
        assert library.defaults()["tray_spare"] == 0.25


async def test_revit_containment_gets_defaults(fake_revit):
    library.set_default("tray_fill_limit", 0.3)
    library.set_default("tray_spare", 0.1)
    async with Client(mcp) as c:
        data(await c.call_tool("revit_size_containment", {"system": "tray"}))
        data(await c.call_tool("revit_size_containment", {"system": "auto", "fill_limit": 0.5}))
    tray, auto = fake_revit.calls[0]["args"], fake_revit.calls[1]["args"]
    assert tray["fill_limit"] == 0.3 and tray["spare"] == 0.1 and tray["formation"] == "touching"
    assert auto["fill_limit"] == 0.5 and "spare" not in auto  # auto: the add-in picks tray/trunking spare


async def test_save_and_run_command(tmp_path, monkeypatch):
    monkeypatch.setenv("KH_EXPORT_DIR", str(tmp_path))
    steps = [
        {"tool": "size_cable_tray", "args": {"cables": [{"code": "{feeder}", "qty": "{count}"}]}},
        {"tool": "size_conduit", "args": {"cables": [{"code": "{feeder}"}]}},
    ]
    async with Client(mcp) as c:
        saved = data(await c.call_tool("save_command", {
            "name": "Feeder check", "steps": steps, "description": "tray + conduit for one feeder",
            "params": [{"name": "feeder"}, {"name": "count", "default": 2}]}))
        assert saved["status"] == "saved"
        assert "Declare" in error(await c.call_tool("save_command", {
            "name": "bad", "steps": [{"tool": "size_conduit", "args": {"cables": [{"code": "{x}"}]}}]}))
        assert "no tool" in error(await c.call_tool("save_command", {"name": "bad", "steps": [{"tool": "nope"}]}))
        assert "cannot be a command step" in error(await c.call_tool("save_command", {
            "name": "loop", "steps": [{"tool": "run_command", "args": {"name": "loop"}}]}))

        preview = data(await c.call_tool("run_command", {"name": "feeder check", "values": {"feeder": "CU-XLPE-4C-16"},
                                                         "preview": True}))
        assert preview["steps"][0]["args"]["cables"][0] == {"code": "CU-XLPE-4C-16", "qty": 2}  # number kept a number

        run = data(await c.call_tool("run_command", {"name": "Feeder check", "values": {"feeder": "CU-XLPE-4C-16", "count": 3}}))
        assert run["status"] == "ok" and len(run["steps"]) == 2
        assert run["steps"][0]["result"]["cable_count"] == 3

        failed = data(await c.call_tool("run_command", {"name": "Feeder check", "values": {"feeder": "NO-SUCH-CABLE"}}))
        assert failed["status"] == "failed" and failed["failed_step"] == 1

        assert "needs a value for feeder" in error(await c.call_tool("run_command", {"name": "Feeder check"}))
        listed = data(await c.call_tool("list_commands", {}))["commands"][0]
        assert listed["runs"] == 2 and listed["last_ok"] is False

        # share with a colleague: export, wipe, import (preview then apply)
        await c.call_tool("remember_rule", {"text": "Spare 20% on trays"})
        exported = data(await c.call_tool("export_library", {"file_name": "team"}))
        assert exported["rules"] == 1 and exported["commands"] == 1
        library.save(library._empty())
        preview = data(await c.call_tool("import_library", {"path": exported["path"]}))
        assert preview["new_rules"] == ["Spare 20% on trays"] and "next" in preview
        assert data(await c.call_tool("list_commands", {}))["commands"] == []
        data(await c.call_tool("import_library", {"path": exported["path"], "apply": True}))
        assert data(await c.call_tool("list_commands", {}))["commands"][0]["name"] == "Feeder check"

        data(await c.call_tool("delete_command", {"name": "feeder check"}))
        assert data(await c.call_tool("list_commands", {}))["commands"] == []


async def test_command_with_revit_job(fake_revit, monkeypatch):
    """A slow Revit step becomes a job inside the command; the command waits for it."""
    monkeypatch.setattr(server.jobs, "wait", 0.3)
    fake_revit.delay = 0.6
    library.save_command("Status", [{"tool": "revit_status", "args": {}}])
    async with Client(mcp) as c:
        first = data(await c.call_tool("run_command", {"name": "Status"}))
        assert first["status"] == "running"
        done = data(await c.call_tool("revit_job_status", {"job_id": first["job_id"], "wait_seconds": 5}))
    assert done["status"] == "done" and done["result"]["status"] == "ok"
    assert done["result"]["steps"][0]["result"] == {"echo": "status"}


def test_read_only_keeps_library_but_commands_cannot_reach_model(monkeypatch):
    saved = dict(mcp._tool_manager._tools)
    try:
        names = server.configure("full", read_only=True)
        assert {"run_command", "remember_rule", "forget_rule"} <= set(names)
        assert "revit_apply_containment_sizes" not in names
    finally:
        mcp._tool_manager._tools.clear()
        mcp._tool_manager._tools.update(saved)


async def test_support_rules(library_dir):
    std = library.support_rules()
    assert set(std) == {"conduit", "tray", "duct", "pipe"}
    rules = std
    # conduit: NEC 2017 (PVC Table 352.30; EMT 358.30(A))
    assert library.support_rule_for(rules, "conduit", 25, "PVC Sch 40")["spacing_m"] == 0.9
    assert library.support_rule_for(rules, "conduit", 63, "PVC Sch 40")["spacing_m"] == 1.8
    assert library.support_rule_for(rules, "conduit", 25, "EMT")["spacing_m"] == 3.0
    assert "352.30" in library.support_rule_for(rules, "conduit", 25, "PVC")["source"]
    assert "project default" in library.support_rule_for(rules, "duct", 600)["source"].lower()
    assert library.support_rule_for(rules, "pipe", 80)["spacing_m"] == 3.0
    assert library.support_rule_for(rules, "pipe", 300)["spacing_m"] == 4.2

    assert library.support_positions(10, 3, 0.9) == [0.9, 3.633, 6.367, 9.1]
    assert library.support_positions(1.0, 3, 0.9) == [0.5]
    assert library.support_positions(6.8, 2.5, 0.9) == [0.9, 3.4, 5.9]
    assert library.support_positions(0, 3, 0.9) == []

    async with Client(mcp) as c:
        saved = data(await c.call_tool("set_support_rule", {
            "system": "duct", "project": "Tower",
            "rules": [{"spacing_m": 2.0, "end_m": 0.5, "source": "Spec 23 31 13"},
                      {"spacing_m": 3.0, "end_m": 0.5, "max_size_mm": 400}]}))
        assert [r["spacing_m"] for r in saved["rules"]] == [3.0, 2.0]  # sized rule first
        tower = data(await c.call_tool("list_support_rules", {"project": "tower.rvt"}))["rules"]
        assert tower["duct"][0]["origin"].startswith("project") and tower["pipe"][0]["origin"] == "standard"
        assert data(await c.call_tool("list_support_rules", {}))["rules"]["duct"][0]["origin"] == "standard"

        n = data(await c.call_tool("mep_support_count", {"system": "duct", "length_m": 10, "size_mm": 800, "project": "Tower"}))
        assert n["rule"]["spacing_m"] == 2.0 and n["supports"] == 6 and n["positions_m"][0] == 0.5
        n = data(await c.call_tool("mep_support_count", {"system": "conduit", "length_m": 10, "size_mm": 20, "type_name": "PVC"}))
        assert n["rule"]["spacing_m"] == 0.9 and n["supports"] == 11

        bad = await c.call_tool("set_support_rule", {"system": "duct", "rules": [{"spacing_m": 1, "end_m": 2}]})
        assert "end_m" in error(bad)
        reset = data(await c.call_tool("set_support_rule", {"system": "duct", "project": "Tower"}))
        assert reset["rules"][0]["origin"] == "standard"


def test_support_positions_with_fixed_tiers():
    pos = library.support_positions_with(10, 3, 0.9, [1.2, 4.0])
    assert pos[:2] == [0.9, 1.2] and 4.0 in pos and pos[-1] == 9.1
    assert all(b - a <= 3 + 1e-9 for a, b in zip(pos, pos[1:]))
    # the fixed ones already close enough to the ends: nothing added there
    assert library.support_positions_with(6, 3, 0.9, [0.5, 3.0, 5.5]) == [0.5, 3.0, 5.5]
    assert library.support_positions_with(6, 3, 0.9, []) == library.support_positions(6, 3, 0.9)


def test_support_limits(library_dir):
    """Engineering limits are per-project rules like the spacing (no hard-coded limits)."""
    d = library.support_limits()
    assert d["limits"]["group_gap_mm"]["value"] == 150 and d["limits"]["max_leg_mm"]["value"] == 1200
    assert d["limits"]["max_tiers"]["value"] == 4 and d["limits"]["duplicate_tolerance_mm"]["value"] == 5
    assert d["limits"]["rod_tail_mm"]["value"] == 10   # the nut under the channel, no spare rod
    assert d["rule_version"]
    library.set_support_limit("max_leg_mm", 1000)
    library.set_support_limit("max_leg_mm", 800, "Tower.rvt")
    assert library.support_limits("tower")["limits"]["max_leg_mm"]["value"] == 800
    assert library.support_limits("Other")["limits"]["max_leg_mm"]["value"] == 1000
    assert library.support_limits()["limits"]["max_leg_mm"]["origin"] == "yours"
    library.set_support_limit("max_leg_mm", None, "Tower.rvt")
    assert library.support_limits("tower")["limits"]["max_leg_mm"]["value"] == 1000
    for key, bad in (("nope", 1), ("max_tiers", 5), ("group_overlap_min", 2), ("max_rod_mm", -1)):
        with pytest.raises(library.LibraryError):
            library.set_support_limit(key, bad)
    # the spacing rules are untouched by limits
    assert "limits" not in library.support_rules()
