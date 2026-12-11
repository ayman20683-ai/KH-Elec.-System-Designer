import csv
import json

import pytest
from mcp import Client
from openpyxl import Workbook

from kh_elec_mcp import server
from kh_elec_mcp.server import mcp

pytestmark = pytest.mark.anyio


@pytest.fixture
def anyio_backend():
    return "asyncio"


def data(res):
    assert not res.is_error, res.content
    return res.structured_content if res.structured_content is not None else json.loads(res.content[0].text)


@pytest.fixture
def fast_jobs(monkeypatch):
    monkeypatch.setattr(server.jobs, "wait", 0.2)
    yield server.jobs


# ------------------------------------------------------------------ long jobs


async def test_slow_revit_call_becomes_a_job(fake_revit, fast_jobs):
    fake_revit.delay = 0.8
    fake_revit.reply = {"ok": True, "result": {"clashes": 12}}
    async with Client(mcp) as client:
        first = data(await client.call_tool("revit_clash_run", {"test": "Ducts vs Beams"}))
        assert first["status"] == "running" and first["command"] == "clash_run"
        done = data(await client.call_tool("revit_job_status", {"job_id": first["job_id"], "wait_seconds": 5}))
    assert done["status"] == "done" and done["result"] == {"clashes": 12}


async def test_fast_call_is_answered_directly(fake_revit):
    async with Client(mcp) as client:
        res = data(await client.call_tool("revit_status", {}))
    assert res == {"echo": "status"}


async def test_job_error_and_unknown_job(fake_revit, fast_jobs):
    fake_revit.delay = 0.6
    fake_revit.reply = {"ok": False, "error": "The user cancelled."}
    async with Client(mcp) as client:
        first = data(await client.call_tool("revit_set_containment_size", {"element_ids": [1], "width_mm": 300}))
        res = await client.call_tool("revit_job_status", {"job_id": first["job_id"], "wait_seconds": 5})
        assert res.is_error and "cancelled" in res.content[0].text
        res = await client.call_tool("revit_job_status", {"job_id": "job-999"})
    assert res.is_error and "Unknown" in res.content[0].text


async def test_clash_excel_export_runs_as_one_job(fake_revit, fast_jobs, tmp_path, monkeypatch):
    monkeypatch.setenv("KH_EXPORT_DIR", str(tmp_path))
    fake_revit.delay = 0.15  # each page is quick, the whole export is not
    fake_revit.queue = [
        {"ok": True, "result": {"total": 1, "by_status": [{"name": "New", "count": 1}]}},
        {"ok": True, "result": {"matching": 1, "clashes": [{"id": "R-0001", "status": "New"}]}},
    ]
    async with Client(mcp) as client:
        first = data(await client.call_tool("revit_clash_export_excel", {"source": "run"}))
        assert first["status"] == "running"
        done = data(await client.call_tool("revit_job_status", {"job_id": first["job_id"], "wait_seconds": 5}))
    assert done["result"]["clashes"] == 1


# ------------------------------------------------------------------ several Revit windows


async def test_instances_and_choice(fake_revit):
    fake_revit.reply = {"ok": True, "result": {"document": "Tower.rvt"}}
    async with Client(mcp) as client:
        res = data(await client.call_tool("revit_instances", {}))
        assert res["instances"][0]["pid"] == 1234 and res["instances"][0]["status"]["document"] == "Tower.rvt"
        assert (await client.call_tool("revit_use_instance", {"pid": 99})).is_error
        ok = data(await client.call_tool("revit_use_instance", {"pid": 1234}))
        assert ok["using"]["pid"] == 1234
        await client.call_tool("revit_use_instance", {})
    assert server.revit.preferred_pid is None


# ------------------------------------------------------------------ supplier catalog


@pytest.fixture
def data_dir(tmp_path, monkeypatch):
    d = tmp_path / "data"
    monkeypatch.setenv("KH_DATA_DIR", str(d))
    return d


def _xlsx(path):
    wb = Workbook()
    ws = wb.active
    ws.append(["Supplier cable data sheet"])
    ws.append([])
    ws.append(["No. of Cores", "Nominal Cross Section (mm²)", "Approx. Overall Diameter (mm)", "Weight kg/km"])
    ws.append([4, 95, 37.5, 4000])
    ws.append([1, 240, "26.8 mm", 2500])
    ws.append([3, 2.5, "n/a", 100])
    wb.save(path)


async def test_import_catalog_preview_then_apply(data_dir, tmp_path):
    f = tmp_path / "supplier.xlsx"
    _xlsx(f)
    async with Client(mcp) as client:
        prev = data(await client.call_tool("import_cable_catalog", {"path": str(f)}))
        assert prev["cables_read"] == 2 and prev["problem_count"] == 1 and "saved" not in prev
        assert not (data_dir / "cables.json").exists()
        done = data(await client.call_tool("import_cable_catalog",
                                       {"path": str(f), "apply": True, "source": "Supplier 2026"}))
        assert done["saved"]["cables"] == 2
        found = data(await client.call_tool("search_cables", {"query": "CU-XLPE-4C-95"}))
        assert found["source"] == "Supplier 2026" and found["cables"][0]["od_mm"] == 37.5
        sized = data(await client.call_tool("size_conduit", {"cables": [{"code": "CU-XLPE-1C-240"}]}))
        assert sized["max_od_mm"] == 26.8
        await client.call_tool("reset_cable_catalog", {})
        found = data(await client.call_tool("search_cables", {"query": "CU-XLPE-4C-95"}))
    assert found["source"].startswith("Elsewedy")


async def test_import_catalog_csv_with_named_columns(data_dir, tmp_path):
    f = tmp_path / "cat.csv"
    with f.open("w", newline="", encoding="utf-8") as h:
        w = csv.writer(h, delimiter=";")
        w.writerow(["Item", "Dia", "Kind"])
        w.writerow(["EW-LC-2x1.5", "9,2", "LC"])
        w.writerow(["EW-PWR-4x16; armoured", "21", "power"])
    async with Client(mcp) as client:
        res = data(await client.call_tool("import_cable_catalog", {
            "path": str(f), "apply": True, "code_column": "Item", "od_column": "Dia", "type_column": "Kind"}))
    cat = json.loads((data_dir / "cables.json").read_text("utf-8"))
    codes = {c["code"]: c for c in cat["cables"]}
    assert res["cables_read"] == 2
    assert codes["EW-LC-2x1.5"]["od_mm"] == 9.2 and codes["EW-LC-2x1.5"]["type"] == "lc"
    assert "EW-PWR-4x16/ armoured" in codes  # ';' never inside a code


async def test_import_catalog_bad_file(data_dir, tmp_path):
    f = tmp_path / "x.csv"
    f.write_text("a,b\n1,2\n", "utf-8")
    async with Client(mcp) as client:
        res = await client.call_tool("import_cable_catalog", {"path": str(f)})
    assert res.is_error and "header row" in res.content[0].text


# ------------------------------------------------------------------ profiles


def test_light_and_read_only_profiles(monkeypatch):
    saved = dict(mcp._tool_manager._tools)
    try:
        names = server.configure("light", read_only=True)
        assert "revit_clash_run" in names and "size_cable_tray" in names
        assert "revit_apply_containment_sizes" not in names  # changes the model
        assert "revit_clash_update" not in names and len(names) < 25
    finally:
        mcp._tool_manager._tools.clear()
        mcp._tool_manager._tools.update(saved)


# ------------------------------------------------------------------ updates


async def test_update_check(monkeypatch):
    from kh_elec_mcp import updates

    releases = [
        {"draft": False, "prerelease": False, "html_url": "r1", "assets": [{"name": "KH.ELEC.SYSTEM.DESIGNER.V2.0"}]},
        {"draft": False, "prerelease": False, "html_url": "r2", "body": "notes",
         "assets": [{"name": "KHElec_0.3.0_Setup.exe", "browser_download_url": "https://x/KHElec_0.3.0_Setup.exe"}]},
        {"draft": True, "assets": [{"name": "KHElec_9.0.0_Setup.exe"}]},
    ]

    class Resp:
        def raise_for_status(self):
            pass

        def json(self):
            return releases

    class FakeClient:
        def __init__(self, *a, **k):
            pass

        async def __aenter__(self):
            return self

        async def __aexit__(self, *a):
            pass

        async def get(self, url):
            assert "api.github.com" in url
            return Resp()

    monkeypatch.setattr(updates.httpx, "AsyncClient", FakeClient)
    monkeypatch.setattr(updates, "installed_version", lambda: "0.1.0.7")
    res = await updates.check()
    assert res["update_available"] and res["latest"]["version"] == "0.3.0"
    monkeypatch.setattr(updates, "installed_version", lambda: "0.3.0.1")
    assert not (await updates.check())["update_available"]
    monkeypatch.setenv("KH_NO_UPDATE_CHECK", "1")
    assert (await updates.check())["checked"] is False
