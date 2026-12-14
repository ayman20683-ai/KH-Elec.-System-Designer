import json

import pytest
from mcp import Client

from kh_elec_mcp import support_families as sf
from kh_elec_mcp.server import mcp

pytestmark = pytest.mark.anyio


@pytest.fixture
def anyio_backend():
    return "asyncio"


def test_every_recipe_builds_at_its_defaults():
    lib = sf.library()
    fams = lib["families"]
    assert len(fams) == 57
    assert len({f["code"] for f in fams}) == 57 and len({f["name"] for f in fams}) == 57
    problems = [p for f in fams for p in sf.check_family(f, lib)]
    assert problems == []
    for f in fams:
        assert f["name"].startswith("KH_" + f["code"].replace("-", "_") + "_")
        assert f["mount"] in ("ceiling", "floor", "wall", "riser", "rack", "surface", "equipment", "bracing", "fixing")
    for key, code in lib["defaults"].items():
        f = next(f for f in fams if f["code"] == code)
        assert f["mount"] == ("wall" if key.endswith("_wall") else "ceiling")


def test_groups_match_the_reference_library():
    counts = {}
    for f in sf.library()["families"]:
        counts[f["code"][:2]] = counts.get(f["code"][:2], 0) + 1
    assert counts == {"CT": 8, "PP": 12, "DT": 8, "CN": 6, "MS": 4, "EQ": 6, "SB": 4, "FX": 9}


def test_formulas():
    v = {"KH Width": 300.0, "KH Rod Length": 50.0, "KH Clamp Size": 88.9}
    assert sf.evaluate("KH Width / 2 + 50 mm", v) == 200
    assert sf.evaluate("-(KH Width / 2 - 30 mm)", v) == -120
    assert sf.evaluate("if(KH Rod Length > KH Clamp Size + 5 mm, KH Rod Length, KH Clamp Size + 5 mm)", v) == pytest.approx(93.9)
    assert sf.evaluate("and(KH Width > 200 mm, not(KH Width > 300 mm))", v) is True
    assert sf.split_sign("-(a + b)") == (-1, "a + b")
    assert sf.split_sign("-(a) + (b)") == (-1, "(a) + (b)")
    with pytest.raises(sf.FormulaError):
        sf.evaluate("KH Width $ 2", v)


@pytest.mark.parametrize("od, clamp", [(10, 21.3), (21.3, 21.3), (21.4, 26.9), (88.9, 88.9), (90, 114.3), (700, 610)])
def test_clamp_choice_and_one_visible_ring(od, clamp):
    sizes = sf.library()["clamp_lists"]["pipe"]
    v = {"KH Service OD": od}
    assert sf.evaluate(sf.clamp_formula("KH Service OD", sizes), v) == clamp
    visible = [i for i in range(len(sizes)) if sf.evaluate(sf.ring_visible("KH Service OD", sizes, i), v)]
    assert len(visible) == 1
    assert sizes[visible[0]] == clamp


def test_rods_and_legs_never_turn_inside_out():
    lib = sf.library()
    for f in lib["families"]:
        values = sf.default_values(f, lib)
        for name in ("KH Rod Length", "KH Leg Height"):
            if name in values:
                values[name] = 0.0
        for p in f["parts"]:
            if p["shape"] in ("box", "rod"):
                z = [sf.split_sign(c) for c in p["z"]]
                lo, hi = (s * sf.evaluate(c, values) for s, c in z)
                assert hi > lo, (f["code"], p["z"])


def test_wall_defaults_are_wall_brackets():
    lib = sf.library()
    mounts = {f["code"]: f["mount"] for f in lib["families"]}
    for key, code in lib["defaults"].items():
        assert mounts[code] == ("wall" if key.endswith("_wall") else "ceiling"), (key, code)


def test_rods_are_round():
    """Every hanger rod is a round rod part (no square rods), M10 by default."""
    lib = sf.library()
    rods = [(f["code"], p) for f in lib["families"] for p in f["parts"] if p["shape"] == "rod"]
    assert len(rods) > 40
    assert all(p["d"] == 10 for _, p in rods)
    ct01 = [p for c, p in rods if c == "CT-01"]
    assert sorted(p["x"] for p in ct01) == ["-(KH Width / 2 + 50 mm)", "KH Width / 2 + 50 mm"]
    # no 10 x 10 mm square box left from the old rods
    for f in lib["families"]:
        for p in f["parts"]:
            if p["shape"] == "box":
                assert not (p["x"] == ["-5", "5"] and p["y"] == ["-5", "5"]), f["code"]
    bad = {"code": "T", "params": {}, "parts": [{"shape": "rod", "x": "0", "z": ["0", "10"]}]}
    assert any("needs y" in e for e in sf.check_family(bad, lib))


async def test_list_tool():
    async with Client(mcp) as c:
        res = await c.call_tool("list_support_families", {"system": "pipe"})
        assert not res.is_error, res.content
        data = json.loads(res.content[0].text)
        codes = [f["code"] for f in data["families"]]
        assert "PP-01" in codes and "CT-01" not in codes and "MS-01" in codes
        one = json.loads((await c.call_tool("list_support_families", {"code": "FX-04"})).content[0].text)["families"][0]
        assert one["family"] == "KH_FX_04_Beam_Clamp" and one["auto_place"] is False and "KH Flange Thickness" in one["parameters"]
        bad = await c.call_tool("list_support_families", {"code": "ZZ-99"})
        assert bad.is_error
