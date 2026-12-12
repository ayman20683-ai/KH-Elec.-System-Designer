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


HANDBOOK = """\
Contents
Table 9 Sample Resistance 1115
Sample Electrical Code Handbook 2099 T1
900.22 Revised to say something new. SR-1.
Sample Electrical Code Handbook 2099 40
Article
900 Sample Trays
Contents
900.22 Number of Cables
900.21 Other Rule. Short rule text that mentions Table 900.22(A) for
the tray width.
900.22 Number of Conductors or
Cables. Ground-fault style wrapped title, text starts here.
(A) Multiconductor Cables. Rules for multiconductor cables.
E D6 B35 B2F4 C AF2C E8840C0B7294
Article 900 ● Sample Trays 900.22
41 2099 Sample Electrical Code Handbook
Table 900.22(a) Allowable Sample Fill Area
Width 150 mm, fill 4500 mm2
(B) Single-Conductor Cables. Rules for single conductor cables.
(1) Ladder Trays. Sum of the diameters.
Table 900.22(B)(1) Allowable Single Fill
Width 150 mm, fill 4200 mm2
Sample Electrical Code Handbook 2099 42
Table 900.22(b)(1) Continued
Width 300 mm, fill 8400 mm2
Table 9 Sample Resistance and Reactance
Ohms per km 0.1
Informative Annex A
Annex text about examples 900.99 Not A Section. here.
 Index
-A-
Ampacity, 900.22, Table 9
"""


def test_handbook_layout(tmp_path, monkeypatch):
    """Running page headers, running heads, wrapped titles, a table printed mid-section,
    'Continued' tables, front-matter revision notes, the table of contents and the index."""
    monkeypatch.setenv("KH_DATA_DIR", str(tmp_path / "data"))
    from kh_elec_mcp import codes
    f = tmp_path / "handbook.md"
    f.write_text(HANDBOOK, "utf-8")
    found = codes.parse(f)
    by = {(s["kind"], s["ref"]): s for s in found}
    assert set(by) == {("article", "Article 900"), ("section", "900.21"), ("section", "900.22"),
                       ("table", "Table 900.22(A)"), ("table", "Table 900.22(B)(1)"),
                       ("table", "Chapter 9 Table 9"), ("annex", "Annex A")}
    sec = by[("section", "900.22")]
    assert sec["title"] == "Number of Conductors or Cables" and sec["page"] == "40"
    assert "(B) Single-Conductor Cables" in sec["text"]          # back from the table to the section
    assert "Width 300 mm" in by[("table", "Table 900.22(B)(1)")]["text"]  # 'Continued' joined
    assert by[("table", "Chapter 9 Table 9")]["page"] == "42"    # not the contents line
    assert "Ampacity," not in by[("annex", "Annex A")]["text"]  # the index is left out

    codes.import_document(str(f), "NEC", "2099", apply=True)
    part = codes.section("900.22(B)(1)")
    assert part["page"] == "41" and part["section_page"] == "40" and part["text"].startswith("(1) Ladder Trays")
    hits = codes.search("900.22(B)(1)")["results"]
    assert [(h["ref"], h["page"]) for h in hits] == [("900.22(B)(1)", "41"), ("Table 900.22(B)(1)", "41")]
    assert codes.search("Table 9")["results"][0]["ref"] == "Chapter 9 Table 9"
    assert codes.section("900.22")["last_page"] == "41"


def test_parts_and_phrases(tmp_path, monkeypatch):
    monkeypatch.setenv("KH_DATA_DIR", str(tmp_path / "data"))
    from kh_elec_mcp import codes
    f = tmp_path / "parts.md"
    f.write_text(
        "ARTICLE 905 Sample Sources\n"
        "905.10 Systems in General. Systems and more systems, systems everywhere, part of systems.\n"
        "Part IV. Microgrid Systems\n"
        "Commentary about the part.\n"
        "905.150 System Operation. Microgrid systems shall be permitted to operate alone.\n"
        "905.170 Interconnect Devices. Devices shall be listed.\n"
        "ARTICLE 906 Other\n906.1 Scope. Other things.\n", "utf-8")
    codes.import_document(str(f), "NEC", "2099", apply=True)
    hits = codes.search("Part IV. Microgrid Systems")["results"]
    assert hits[0]["ref"] == "Article 905 Part IV"
    assert "905.10" not in codes.section("905.10")["text"] and "Part IV" not in codes.section("905.10")["text"]
    assert codes.section("Article 905 Part IV")["text"].endswith("Sections in this part: 905.150, 905.170")
    assert codes.search("Section 905.150")["results"][0]["ref"] == "905.150"
