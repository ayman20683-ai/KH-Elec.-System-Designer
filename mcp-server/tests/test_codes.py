"""Code search on a made-up document laid out like the NEC (no real code text)."""
import json

import pytest
from mcp import Client

from kh_elec_mcp.server import mcp

pytestmark = pytest.mark.anyio

SAMPLE = """\
ARTICLE 900 Sample Trays
900.1 Scope. This article covers sample trays for testing the search.
900.22 Number of Cables. The number of multiconductor cables in a sample tray
shall not exceed the fill given in Table 900.22(A). See 900.1 for the scope.
(A) Ladder Trays. Ladder trays follow the column for ladders.
70-123
Table 900.22(A) Allowable Sample Fill Area
Width 150 mm, fill 4500 mm2
ARTICLE 901 Sample Conduits
901.10 Uses Permitted. Sample conduit shall be permitted in dry locations.
Chapter 9 Table 1 Percent of Cross Section of Sample Conduit
One cable 53, two cables 31, over two 40
"""


@pytest.fixture
def anyio_backend():
    return "asyncio"


@pytest.fixture
def code_file(tmp_path, monkeypatch):
    monkeypatch.setenv("KH_DATA_DIR", str(tmp_path / "data"))
    f = tmp_path / "sample-code.md"
    f.write_text(SAMPLE, "utf-8")
    return f


def data(res):
    assert not res.is_error, res.content
    return res.structured_content if res.structured_content is not None else json.loads(res.content[0].text)


async def test_import_search_and_read(code_file):
    async with Client(mcp) as c:
        res = await c.call_tool("search_code", {"query": "tray"})
        assert res.is_error and "No code imported" in res.content[0].text

        preview = data(await c.call_tool("import_code_document", {"path": str(code_file), "edition": "2099"}))
        assert preview["found"] == {"article": 2, "section": 3, "table": 2} and "next" in preview
        data(await c.call_tool("import_code_document", {"path": str(code_file), "edition": "2099", "apply": True}))
        assert data(await c.call_tool("list_code_documents", {}))["codes"][0]["sections"] == 7

        hits = data(await c.call_tool("search_code", {"query": "multiconductor cables tray fill"}))["results"]
        assert hits[0]["ref"] == "900.22" and hits[0]["page"] == "1" and hits[0]["edition"] == "2099"

        by_number = data(await c.call_tool("search_code", {"query": "Table 900.22(A)"}))["results"]
        assert by_number[0]["ref"] == "Table 900.22(A)" and by_number[0]["page"] == "70-123"
        assert data(await c.call_tool("search_code", {"query": "900.22"}))["results"][0]["ref"] == "900.22"

        sec = data(await c.call_tool("get_code_section", {"ref": "900.22", "code": "nec 2099"}))
        assert sec["title"] == "Number of Cables" and "(A) Ladder Trays" in sec["text"]
        table = data(await c.call_tool("get_code_section", {"ref": "Chapter 9 Table 1"}))
        assert "over two 40" in table["text"]
        assert (await c.call_tool("get_code_section", {"ref": "999.9"})).is_error
        assert (await c.call_tool("search_code", {"query": "x", "code": "IEC"})).is_error


async def test_import_rejects_non_code(tmp_path, monkeypatch):
    monkeypatch.setenv("KH_DATA_DIR", str(tmp_path / "data"))
    f = tmp_path / "notes.txt"
    f.write_text("just some notes\nnothing numbered here\n", "utf-8")
    async with Client(mcp) as c:
        res = await c.call_tool("import_code_document", {"path": str(f)})
    assert res.is_error and "No numbered sections" in res.content[0].text


async def test_pdf_import(tmp_path, monkeypatch):
    """A real PDF with a text layer (written with the reportlab-free minimal writer below)."""
    monkeypatch.setenv("KH_DATA_DIR", str(tmp_path / "data"))
    from kh_elec_mcp import codes
    pdf = tmp_path / "code.pdf"
    pdf.write_bytes(_tiny_pdf(["ARTICLE 900 Sample Trays", "900.22 Number of Cables. Fill limits apply.", "70-55"]))
    found = codes.parse(pdf)
    assert [s["ref"] for s in found] == ["Article 900", "900.22"]
    assert found[1]["page"] == "70-55"


def _tiny_pdf(lines):
    """Smallest valid one-page PDF with the given text lines."""
    content = "BT /F1 12 Tf 50 750 Td 14 TL " + " ".join(f"({l}) Tj T*" for l in lines) + " ET"
    objs = [
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
        f"<< /Length {len(content)} >>\nstream\n{content}\nendstream",
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
    ]
    out, offsets = b"%PDF-1.4\n", []
    for i, o in enumerate(objs, 1):
        offsets.append(len(out))
        out += f"{i} 0 obj\n{o}\nendobj\n".encode()
    xref = len(out)
    out += f"xref\n0 {len(objs) + 1}\n0000000000 65535 f \n".encode()
    out += b"".join(f"{o:010d} 00000 n \n".encode() for o in offsets)
    out += f"trailer\n<< /Size {len(objs) + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n".encode()
    return out
