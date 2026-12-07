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
    assert {"search_cables", "size_cable_tray", "size_conduit", "revit_set_size"} <= names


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


async def test_revit_offline_is_clear_error(monkeypatch):
    from kh_elec_mcp import server
    monkeypatch.setattr(server.revit, "base_url", "http://127.0.0.1:9")
    async with Client(mcp) as client:
        res = await client.call_tool("revit_status", {})
    assert res.is_error
    assert "Cannot reach Revit" in res.content[0].text
