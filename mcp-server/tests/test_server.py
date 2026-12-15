import pytest
from mcp import Client

from kh_elec_mcp.server import mcp

pytestmark = pytest.mark.anyio


@pytest.fixture
def anyio_backend():
    return "asyncio"


async def test_tools_listed():
    async with Client(mcp) as client:
        names = {t.name for t in (await client.list_tools()).tools}
    assert {"search_cables", "size_cable_tray", "size_conduit", "revit_set_containment_size", "revit_add_my_tool",
            "revit_check_supports"} <= names


async def test_size_tray_call():
    async with Client(mcp) as client:
        res = await client.call_tool(
            "size_cable_tray", {"cables": [{"code": "CU-XLPE-4C-95", "qty": 6}]}
        )
    assert not res.is_error
    assert res.structured_content["width_mm"] > 0


async def test_bad_input_is_tool_error():
    async with Client(mcp) as client:
        res = await client.call_tool("size_conduit", {"cables": [{"code": "NOPE"}]})
    assert res.is_error
    assert "unknown cable code" in res.content[0].text


async def test_excel_export(tmp_path, monkeypatch):
    monkeypatch.setenv("KH_EXPORT_DIR", str(tmp_path))
    async with Client(mcp) as client:
        r = (await client.call_tool("size_trunking", {"cables": [{"od_mm": 8, "qty": 10}]})).structured_content
        r["route"] = "LC-01"
        out = await client.call_tool("export_excel_report", {"results": [r], "file_name": "../x"})
    assert not out.is_error
    assert (tmp_path / "x.xlsx").exists()


async def test_revit_not_running(tmp_path, monkeypatch):
    monkeypatch.setenv("KH_INSTANCES_DIR", str(tmp_path))
    async with Client(mcp) as client:
        res = await client.call_tool("revit_status", {})
    assert res.is_error
    assert "Cannot reach Revit" in res.content[0].text


async def test_revit_bridge_roundtrip(fake_revit):
    async with Client(mcp) as client:
        res = await client.call_tool("revit_count_elements", {"category": "Walls", "include_links": True})
        assert not res.is_error, res.content
        assert fake_revit.calls[-1] == {"command": "count_elements", "args": {"category": "Walls", "include_links": True, "view_only": False}}
        assert fake_revit.tokens[-1] == "secret-token"

        res = await client.call_tool("revit_add_my_tool", {
            "name": "Door Takeoff",
            "steps": [{"command": "export_takeoff", "args": {"category": "Doors"}}],
        })
        assert not res.is_error
        assert fake_revit.calls[-1]["args"]["steps"] == [{"command": "export_takeoff", "args": {"category": "Doors"}}]

        fake_revit.reply = {"ok": False, "error": "The user declined the change in Revit. Nothing was modified."}
        res = await client.call_tool("revit_set_parameter", {"element_ids": [1], "name": "Comments", "value": "x"})
        assert res.is_error and "declined" in res.content[0].text


async def test_stale_instance_is_skipped(fake_revit, tmp_path):
    import json, os, time
    stale = tmp_path / "revit-99999.json"
    stale.write_text(json.dumps({"url": "http://127.0.0.1:9", "token": "x"}))
    future = time.time() + 60
    os.utime(stale, (future, future))  # newest file, but dead
    async with Client(mcp) as client:
        res = await client.call_tool("revit_status", {})
    assert not res.is_error


async def test_containment_sizer_args(fake_revit):
    async with Client(mcp) as client:
        res = await client.call_tool("revit_apply_containment_sizes", {
            "all_elements": True, "system": "trunking", "cables": "FR-2C-1.5-SIG x20", "only_too_small": True})
        assert not res.is_error, res.content
        assert fake_revit.calls[-1] == {"command": "apply_containment_sizes", "args": {
            "all": True, "system": "trunking", "cables": "FR-2C-1.5-SIG x20", "formation": "touching",
            "method": "fill_ratio", "fill_limit": 0.4, "spare": 0.0, "only_too_small": True}}  # trunking -> its default spare

        res = await client.call_tool("revit_size_containment", {"element_ids": [5, 6], "system": "conduit"})
        args = fake_revit.calls[-1]["args"]
        assert args["element_ids"] == [5, 6] and args["system"] == "conduit" and "all" not in args

        n = len(fake_revit.calls)
        res = await client.call_tool("revit_size_containment", {"cables": " ; "})
        assert res.is_error and len(fake_revit.calls) == n  # rejected before reaching Revit
        assert "empty" in res.content[0].text

        res = await client.call_tool("revit_size_containment", {"system": "duct"})
        assert res.is_error and len(fake_revit.calls) == n


async def test_clash_tools(fake_revit):
    async with Client(mcp) as client:
        await client.call_tool("revit_clash_run", {
            "name": "Ducts vs Beams", "type": "clearance", "clearance_mm": 50,
            "a": {"categories": ["Ducts"]},
            "b": {"sources": ["host", "STR"], "categories": ["Structural Framing"]}})
        assert fake_revit.calls[-1] == {"command": "clash_run", "args": {
            "name": "Ducts vs Beams", "type": "clearance", "clearance_mm": 50.0,
            "a": {"sources": ["host"], "categories": ["Ducts"]},
            "b": {"sources": ["host", "STR"], "categories": ["Structural Framing"]}}}

        await client.call_tool("revit_clash_list", {"source": "run", "status": "New"})
        assert fake_revit.calls[-1] == {"command": "clash_list", "args": {
            "source": "run", "status": "New", "limit": 50, "offset": 0}}

        n = len(fake_revit.calls)
        res = await client.call_tool("revit_clash_run", {"type": "clearance", "a": {"categories": ["Ducts"]}, "b": {"categories": ["Walls"]}})
        assert res.is_error and len(fake_revit.calls) == n  # clearance without a distance
        res = await client.call_tool("revit_clash_show", {"action": "zoom"})
        assert res.is_error and len(fake_revit.calls) == n  # no id
        await client.call_tool("revit_clash_show", {"action": "reset"})
        assert fake_revit.calls[-1] == {"command": "clash_show", "args": {"source": "model", "action": "reset"}}


async def test_clash_manager_missing(fake_revit):
    fake_revit.reply = {"ok": False, "error": "Unknown command 'clash_summary'. Call list_commands to see what is available."}
    async with Client(mcp) as client:
        res = await client.call_tool("revit_clash_summary", {})
        assert res.is_error and "KH Clash Manager is not connected" in res.content[0].text


async def test_clash_saving_tools(fake_revit):
    async with Client(mcp) as client:
        await client.call_tool("revit_clash_update", {"ids": ["M-0001", "M-0002"], "status": "Reviewed", "assigned_to": "Ahmed"})
        assert fake_revit.calls[-1] == {"command": "clash_update", "args": {
            "ids": ["M-0001", "M-0002"], "status": "Reviewed", "assigned_to": "Ahmed"}}
        n = len(fake_revit.calls)
        assert (await client.call_tool("revit_clash_update", {"ids": ["M-0001"]})).is_error
        assert (await client.call_tool("revit_clash_update", {"ids": ["M-0001"], "status": "New"})).is_error
        assert len(fake_revit.calls) == n
        await client.call_tool("revit_clash_save_run", {"preview_hash": "abc"})
        assert fake_revit.calls[-1] == {"command": "clash_save_run", "args": {"preview_hash": "abc"}}


async def test_clash_saved_tests_and_excel(fake_revit, tmp_path, monkeypatch):
    async with Client(mcp) as client:
        await client.call_tool("revit_clash_run", {"test": "Ducts vs Beams"})
        assert fake_revit.calls[-1] == {"command": "clash_run", "args": {"test": "Ducts vs Beams"}}
        n = len(fake_revit.calls)
        assert (await client.call_tool("revit_clash_run", {"a": {"categories": ["Ducts"]}})).is_error
        assert len(fake_revit.calls) == n

    monkeypatch.setenv("KH_EXPORT_DIR", str(tmp_path / "out"))
    rows = [{"id": f"M-{i:04d}", "status": "New" if i % 2 else "Reviewed", "test": "T1",
             "a": {"category": "Ducts", "name": "Duct", "element_id": i}, "b": {"category": "Beams"}} for i in range(1, 701)]
    fake_revit.queue = [
        {"ok": True, "result": {"source": "model", "total": 700, "by_status": [{"name": "New", "count": 350}]}},
        {"ok": True, "result": {"matching": 700, "clashes": rows[:500]}},
        {"ok": True, "result": {"matching": 700, "clashes": rows[500:]}},
    ]
    async with Client(mcp) as client:
        res = await client.call_tool("revit_clash_export_excel", {"file_name": "../evil"})
    assert not res.is_error, res.content
    out = res.structured_content
    assert out["clashes"] == 700 and out["path"].endswith("evil.xlsx") and str(tmp_path / "out") in out["path"]
    assert [c["args"]["offset"] for c in fake_revit.calls if c["command"] == "clash_list"] == [0, 500]

    from openpyxl import load_workbook
    wb = load_workbook(out["path"])
    assert wb["Clashes"].max_row == 701 and wb["Clashes"]["A2"].value == "M-0001"


async def test_support_tools(fake_revit):
    async with Client(mcp) as client:
        res = await client.call_tool("revit_place_supports", {
            "view": True, "systems": ["duct", "pipe"], "family_type": "Hanger : Rod",
            "rules": {"duct": [{"spacing_m": 2.0, "end_m": 0.5}]}})
        assert not res.is_error, res.content
        assert fake_revit.calls[-1] == {"command": "place_supports", "args": {
            "view": True, "systems": ["duct", "pipe"], "include_links": True,
            "wall_brackets": True, "wall_gap_m": 0.3, "stack_tiers": True, "mount": "auto",
            "group_pipes": True, "risers": True, "group_conduits": True,
            "rules": {"duct": [{"spacing_m": 2.0, "end_m": 0.5}]}, "kh_families": True, "build_families": True,
            "family_type": "Hanger : Rod",
            "width_parameter": "Width", "rod_parameter": "Rod Length", "replace": True}}
        await client.call_tool("revit_delete_supports", {"all_elements": True})
        assert fake_revit.calls[-1] == {"command": "delete_supports", "args": {"all": True}}
        await client.call_tool("revit_preview_supports", {"element_ids": [7]})
        assert fake_revit.calls[-1]["args"]["element_ids"] == [7]
        await client.call_tool("revit_preview_supports", {"view": True, "wall_brackets": False, "wall_gap_m": 0.5})
        assert fake_revit.calls[-1]["args"]["wall_brackets"] is False and fake_revit.calls[-1]["args"]["wall_gap_m"] == 0.5
        await client.call_tool("revit_preview_supports", {"view": True, "mount": "wall"})
        assert fake_revit.calls[-1]["args"]["mount"] == "wall"
        bad = await client.call_tool("revit_preview_supports", {"view": True, "mount": "roof"})
        assert bad.is_error
        await client.call_tool("revit_preview_supports", {"view": True, "mount": "floor", "group_pipes": False})
        assert fake_revit.calls[-1]["args"]["mount"] == "floor" and fake_revit.calls[-1]["args"]["group_pipes"] is False
        res = await client.call_tool("revit_place_supports", {
            "view": True, "family_types": {"pipe_clamp_insulated": "PP-15", "pipe_floor_group": "PP-16", "conduit_soffit": "CN-07"}})
        assert not res.is_error, res.content
        assert fake_revit.calls[-1]["args"]["family_types"]["pipe_floor_group"] == "PP-16"
        bad = await client.call_tool("revit_place_supports", {"view": True, "family_types": {"pipe_roof": "PP-09"}})
        assert bad.is_error
        # R-01 / R-12 / R-14 arguments reach Revit
        await client.call_tool("revit_preview_supports", {"view": True, "limits": {"max_tiers": 4}, "excel": True,
                                                          "max_rod_m": 4, "group_gap_m": 0.2})
        a = fake_revit.calls[-1]["args"]
        assert a["limits"] == {"max_tiers": 4} and a["excel"] is True and a["max_rod_m"] == 4 and a["group_gap_m"] == 0.2
        await client.call_tool("revit_place_supports", {"view": True, "allow_unassigned": True, "group_conduits": False})
        a = fake_revit.calls[-1]["args"]
        assert a["allow_unassigned"] is True and a["group_conduits"] is False and "excel" not in a


async def test_support_family_tools(fake_revit):
    async with Client(mcp) as client:
        await client.call_tool("revit_place_supports", {"all_elements": True, "kh_families": True,
                                                        "family_types": {"pipe": "PP-02"}})
        args = fake_revit.calls[-1]["args"]
        assert args["kh_families"] is True and args["family_types"] == {"pipe": "PP-02"} and args["all"] is True
        await client.call_tool("revit_place_supports", {"view": True, "family_types": {"tray_wall": "CT-02"}})
        assert fake_revit.calls[-1]["args"]["family_types"] == {"tray_wall": "CT-02"}
        await client.call_tool("revit_create_support_families", {"codes": ["CT-01"]})
        assert fake_revit.calls[-1] == {"command": "create_support_families", "args": {"codes": ["CT-01"], "load": True}}
