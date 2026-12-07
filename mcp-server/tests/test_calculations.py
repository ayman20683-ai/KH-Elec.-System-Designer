import math

import pytest

from kh_elec_mcp import calculations as calc


def test_lookup_by_code_and_od():
    lines = calc.resolve_cables([{"code": "cu-xlpe-4c-95", "qty": 2}, {"od_mm": 10, "qty": 3}])
    assert lines[0].od_mm == 40.0 and lines[0].qty == 2
    assert math.isclose(lines[1].area_mm2, 3 * math.pi * 25)


def test_unknown_code():
    with pytest.raises(calc.CalcError, match="unknown cable code"):
        calc.resolve_cables([{"code": "NOPE"}])


def test_tray_fill_ratio():
    # 6 x 40 mm cables: area 7540 mm2, *1.25 = 9425 -> needs W*D >= 23562 at 40%
    r = calc.size_tray([{"od_mm": 40, "qty": 6}])
    assert r["width_mm"] * r["depth_mm"] >= 23562
    assert r["depth_mm"] >= 40
    assert r["fill_pct"] <= 40


def test_tray_spaced_single_layer():
    # sum OD 240, spaced x2 = 480, +25% = 600
    r = calc.size_tray([{"od_mm": 40, "qty": 6}], formation="spaced")
    assert r["method"] == "single_layer"
    assert r["width_mm"] == 600


def test_trunking_40pct():
    r = calc.size_trunking([{"od_mm": 8, "qty": 20}])  # 1005 mm2 -> W*H >= 2513
    assert r["width_mm"] * r["height_mm"] >= 2513
    assert r["fill_pct"] <= 40


def test_conduit_fill_limits():
    assert calc.conduit_fill_limit(1) == 0.53
    assert calc.conduit_fill_limit(2) == 0.31
    assert calc.conduit_fill_limit(5) == 0.40
    r = calc.size_conduit([{"od_mm": 10.5, "qty": 3}])
    assert r["fill_pct"] <= 40 and r["inside_diameter_mm"] > 10.5


def test_check_fill_manual():
    r = calc.check_fill([{"od_mm": 20, "qty": 10}], "cable_tray", width_mm=100, depth_mm=50)
    assert r["pass"] is False  # 3142 / 5000 = 62.8%
    assert r["fill_pct"] == pytest.approx(62.8, abs=0.1)


def test_too_big():
    with pytest.raises(calc.CalcError):
        calc.size_conduit([{"od_mm": 60, "qty": 4}])
