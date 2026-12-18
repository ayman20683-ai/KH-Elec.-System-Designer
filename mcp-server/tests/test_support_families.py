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
    # the 57 of the reference library + CN-07, PP-13 .. PP-18 and the risers PP-19, PP-20, DT-09, DT-10, CT-09, CT-10
    assert len(fams) == 72
    assert len({f["code"] for f in fams}) == 72 and len({f["name"] for f in fams}) == 72
    problems = [p for f in fams for p in sf.check_family(f, lib)]
    assert problems == []
    for f in fams:
        assert f["name"].startswith("KH_" + f["code"].replace("-", "_") + "_")
        assert f["mount"] in ("ceiling", "floor", "wall", "riser", "rack", "surface", "equipment", "bracing", "fixing",
                              "soffit", "channel", "floor_frame", "riser_slab", "riser_wall")
    assert set(lib["defaults"]) == set(lib["key_mounts"])


def test_groups_match_the_reference_library():
    counts = {}
    for f in sf.library()["families"]:
        counts[f["code"][:2]] = counts.get(f["code"][:2], 0) + 1
    assert counts == {"CT": 10, "PP": 20, "DT": 11, "CN": 8, "MS": 4, "EQ": 6, "SB": 4, "FX": 9}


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
        assert mounts[code] in lib["key_mounts"][key], (key, code)
        if key.endswith("_riser_wall"):
            assert mounts[code] == "riser_wall"
        elif key.endswith("_riser_slab"):
            assert mounts[code] == "riser_slab"
        elif key.endswith("_wall") or key == "pipe_wall_small":
            assert mounts[code] == "wall"


def test_rods_are_round():
    """Every hanger rod is a round rod part (no square rods), M10 by default."""
    lib = sf.library()
    rods = [(f["code"], p) for f in lib["families"] for p in f["parts"] if p["shape"] == "rod"]
    assert len(rods) > 40
    # hanger rods M10; the floor stand's adjusting stud (12) and tube post (42) are rod parts too
    assert all(p["d"] == 10 for _, p in rods if "KH Rod Length" in p["z"][1])
    assert {p["d"] for _, p in rods} == {10, 12, 42}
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


def test_fischer_products_and_clamps():
    lib = sf.library()
    frsr = lib["products"]["FRSR"]["items"]
    assert frsr[0] == ["fischer FRSR 11-14 M8", 11.0, 14.0] and "140" in lib["products"]["FRSR"]["source"]
    assert lib["clamp_lists"]["pipe_clamp"][0] == 14.0 and lib["clamp_lists"]["pipe_clamp"][-1] == 508.0
    assert lib["clamp_lists"]["usp"][0] == 21.0
    # the insulated clamp fits the outside of the insulation
    pp15 = next(f for f in lib["families"] if f["code"] == "PP-15")
    v = sf.default_values(pp15, lib)
    assert v["KH Clamp Size"] == pytest.approx(88.9 + 50)   # the OD itself, not rounded to a catalogue size
    assert sf.ring_steps(14, 508)[:2] == [15.0, 20.0] and sf.ring_steps(14, 508)[-1] == 510.0
    assert sf.product_for(lib, "FRSR", 88.9) == "fischer FRSR 87-92 M8 / M10"
    assert sf.product_for(lib, "USP", 25) == "fischer U-STRAP 27"
    assert sf.product_for(lib, "FRSR", 900) is None
    # R-12: the design OD must be inside a clamping range: no "next range up"
    assert sf.product_for(lib, "FRSR", 152) == "fischer FRSR 148-153 M8 / M10"
    assert sf.product_for(lib, "FRSR", 203) == "fischer FRSR 193-203 M8 / M10"
    assert sf.product_for(lib, "FRSR", 95) is None



def test_family_keys_match_everywhere():
    """defaults / key_mounts, the MCP family_types keys, the add-in's Keys and the window rows name the same keys."""
    import re
    import typing
    from pathlib import Path

    from kh_elec_mcp import server

    keys = set(sf.library()["defaults"])
    assert set(typing.get_args(server.FamilyKey)) == keys
    addin = Path(__file__).parents[2] / "revit-addin" / "KH.Revit"
    cmd = (addin / "Commands" / "SupportCommands.cs").read_text(encoding="utf-8")
    block = re.search(r"string\[\] Keys =\s*\{(.*?)\};", cmd, re.S).group(1)
    assert set(re.findall(r'"(\w+)"', block)) == keys
    win = (addin / "Ribbon" / "SupportsWindow.cs").read_text(encoding="utf-8")
    rows = re.search(r"FamilyRows =\s*\{(.*?)\};", win, re.S).group(1)
    assert set(re.findall(r'\("(\w+)",', rows)) == keys


def test_multi_tier_trapeze_one_instance_per_station():
    """R-01 / R-05: CN-04 holds up to 4 tiers in one family (KH Tiers shows the channels), CN-08 clamps on the channel."""
    lib = sf.library()
    cn04 = next(f for f in lib["families"] if f["code"] == "CN-04")
    assert cn04["ints"] == {"KH Tiers": 1}
    vis = [p["visible"] for p in cn04["parts"] if "visible" in p]
    assert vis == ["KH Tiers > 1", "KH Tiers > 2", "KH Tiers > 3"]
    values = sf.default_values(cn04, lib)
    for tiers, shown in ((1, 0), (2, 1), (3, 2), (4, 3)):
        assert sum(sf.evaluate(v, {**values, "KH Tiers": tiers}) for v in vis) == shown
    assert not sf.check_family(cn04, lib)
    cn08 = next(f for f in lib["families"] if f["code"] == "CN-08")
    assert cn08["mount"] == "channel" and cn08["clamp"]["list"] == "conduit"
    assert lib["defaults"]["conduit_group"] == "CN-04" and lib["defaults"]["conduit_clamp"] == "CN-08"


def test_stacks_are_one_family_with_a_tier_count():
    """R-05: CT-04 (one service), MS-02 (mixed), MS-04 (floor rack) carry every tier in ONE instance (KH Tiers);
    mixed services side by side take MS-01 / MS-03."""
    lib = sf.library()
    by = {f["code"]: f for f in lib["families"]}
    for code in ("CT-04", "MS-02", "MS-04"):
        f = by[code]
        assert f["ints"] == {"KH Tiers": 2}
        assert "KH Tier 2 Height" in f["params"] and "KH Edge Margin" in f["params"]
        assert {p.get("visible") for p in f["parts"] if "visible" in p} == {"KH Tiers > 1", "KH Tiers > 2", "KH Tiers > 3"}
        assert not sf.check_family(f, lib), code
    assert by["MS-04"]["mount"] == "floor" and "KH Leg Height" in by["MS-04"]["params"]
    d = lib["defaults"]
    assert (d["tray_stack"], d["stack"], d["floor_stack"], d["mixed_trapeze"], d["mixed_floor"]) == \
        ("CT-04", "MS-02", "MS-04", "MS-01", "MS-03")


def test_straps_reach_the_half_band_ends():
    """Half clamp rings stop 4.35 degrees off the axis line: the straps / ears / U-bolt legs meeting them reach there."""
    fams = {f["code"]: f for f in sf.library()["families"]}
    for code in ("PP-01", "PP-14", "PP-15", "CN-01", "CN-02", "CN-07", "CN-08", "DT-11"):
        parts = fams[code]["parts"]
        assert any(p["shape"] == "ring" and p["part"] in ("top", "bottom") for p in parts), code
        reach = [p for p in parts if p["shape"] in ("box", "rod") and "0.07584" in json.dumps(p.get("z", []))]
        assert reach, code
