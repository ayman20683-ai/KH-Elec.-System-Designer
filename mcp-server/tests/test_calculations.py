import math

import pytest

from kh_elec_mcp import calculations as calc


def test_lookup_by_code_and_od():
    lines = calc.resolve_cables([{"code": "cu-xlpe-4c-95", "qty": 2}, {"od_mm": 10, "qty": 3}])
    assert lines[0].od_mm == 33.1 and lines[0].qty == 2  # Elsewedy CX1-T104-U16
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


@pytest.mark.parametrize("text,expected", [
    ("CU-XLPE-4C-95 x6", [{"code": "CU-XLPE-4C-95", "qty": 6}]),
    ("CU-XLPE-4C-95", [{"code": "CU-XLPE-4C-95", "qty": 1}]),
    ("6 x CU-XLPE-1C-240", [{"code": "CU-XLPE-1C-240", "qty": 6}]),
    ("OD26.5 x3; 18mm*2\n12", [{"od_mm": 26.5, "qty": 3}, {"od_mm": 18.0, "qty": 2}, {"od_mm": 12.0, "qty": 1}]),
    ("OD٢٦٫٥ x٦", [{"od_mm": 26.5, "qty": 6}]),
    ("26.5 × 4, cat6-utp x 10", [{"od_mm": 26.5, "qty": 4}, {"code": "cat6-utp", "qty": 10}]),
])
def test_parse_cable_list(text, expected):
    assert calc.parse_cable_list(text) == expected


def test_parse_roundtrip_and_size():
    items = calc.parse_cable_list("CU-XLPE-4C-95 x6; CU-XLPE-1C-240 x12")
    assert calc.parse_cable_list(calc.format_cable_list(items)) == items
    r = calc.size_tray(items)
    assert (r["width_mm"], r["depth_mm"], r["fill_pct"]) == (500, 75, 29.0)


def test_parse_empty():
    with pytest.raises(calc.CalcError):
        calc.parse_cable_list(" ; ")


@pytest.mark.parametrize("code,product,od,cores", [
    ("FA-CU-PVC-2C-1.5", "FA009004", 7.15, 2),
    ("FA-CU-PVC-4C-1.5-OS", "FA002006", None, 4),
    ("FR-CU-MICA-XLPE-OS-LS0H-7C-1.5", "FR064016", 13.08, 7),
    ("FR-CU-MICA-XLPE-SWA-LS0H-4C-95-F2", "MX1-TL04-W16-00-00-F2", 39.4, 4),
    ("FR-CU-MICA-XLPE-LS0H-1C-95", "MX1-TL01-U16", 17.4, 1),
    ("FR-CU-MICA-OS-SWA-LS0H-10P-2.5", "FR069049", 33.19, 20),
])
def test_fire_catalogue(code, product, od, cores):
    c = next(x for x in calc.cable_catalog()["cables"] if x["code"] == code)
    assert c["product_code"] == product and c["cores"] == cores
    if od is not None:
        assert c["od_mm"] == od
