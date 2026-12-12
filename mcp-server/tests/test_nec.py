"""NEC 2017 calculations. Expected values are read from the NEC 2017 tables."""
import json

import pytest
from mcp import Client

from kh_elec_mcp import nec
from kh_elec_mcp.calculations import CalcError
from kh_elec_mcp.server import mcp


@pytest.fixture
def anyio_backend():
    return "asyncio"


def test_tables_spot_values():
    d = nec.data()
    assert d["edition"] == "2017"
    assert d["ampacity"]["copper"]["4/0"]["75"] == 230
    assert d["ampacity"]["aluminum"]["500"]["75"] == 310
    assert d["ampacity"]["copper"]["12"] == {"60": 20, "75": 25, "90": 30}
    assert nec.ambient_factor(40, 90) == 0.91 and nec.ambient_factor(28, 75) == 1.0
    assert nec.adjustment_factor(3) == 1.0 and nec.adjustment_factor(9) == 0.7 and nec.adjustment_factor(45) == 0.35
    assert d["egc"]["rows"][2] == {"max_a": 60, "copper": "10", "aluminum": "8"}
    assert d["ocpd_standard"]["ratings_a"][:5] == [15, 20, 25, 30, 35]


def test_metric_mapping():
    assert nec.from_metric(125) == "4/0" and nec.from_metric(120) == "4/0" and nec.from_metric(95) == "3/0"
    assert nec.metric_for("4/0") == 120 and nec.metric_for("12") == 4
    assert nec.parse_size("250 kcmil") == "250" and nec.parse_size("#12 AWG") == "12" and nec.parse_size("0000") == "4/0"
    with pytest.raises(CalcError):
        nec.parse_size("13")


def test_ampacity_with_factors():
    r = nec.ampacity("4/0", insulation_c=90, ambient_c=40, current_carrying=6)
    assert r["base_ampacity_a"] == 260 and r["adjusted_ampacity_a"] == round(260 * 0.91 * 0.8, 1)
    assert r["termination_c"] == 75 and r["usable_ampacity_a"] == r["adjusted_ampacity_a"]
    small = nec.ampacity("12")
    assert small["usable_ampacity_a"] == 20 and small["max_ocpd_a"] == 20 and "240.4(D)" in small["refs"]
    assert nec.ampacity(size_mm2=125)["size"] == "4/0"


def test_select_conductor():
    r = nec.select_conductor(continuous_a=16)
    assert r["size"] == "12" and r["ocpd_a"] == 20
    r = nec.select_conductor(continuous_a=80)       # 100 A at 60°C terminals (110.14(C)(1)(a))
    assert r["size"] == "1" and r["ocpd_a"] == 100 and r["metric_equivalent_mm2"] == 50
    r = nec.select_conductor(continuous_a=200, circuit="feeder")   # 250 A at 75°C
    assert r["size"] == "250" and r["ocpd_a"] == 250 and "215.2(A)(1)(a)" in r["refs"]
    r = nec.select_conductor(continuous_a=1200, parallel_sets=4)  # 1600 A device: 240.4(C), 4 x 420 A
    assert r["size"] == "600" and r["ocpd_a"] == 1600
    long = nec.select_conductor(continuous_a=40, length_m=120, voltage=400)
    assert long["upsized_for_voltage_drop_from"] == "6" and long["voltage_drop"]["drop_percent"] <= 3
    assert sizes_index(long["size"]) > sizes_index("6")


def sizes_index(s):
    return nec.sizes().index(s)


def test_voltage_drop_formula():
    r = nec.voltage_drop(100, 50, 400, size="2", power_factor=1.0)
    resistance = nec.data()["ac_impedance"]["sizes"]["2"]["r_cu_pvc"]
    assert r["drop_v"] == round(3 ** 0.5 * 100 * resistance * 0.05, 2)
    single = nec.voltage_drop(10, 30, 230, size="12", phases=1, power_factor=1.0)
    assert single["drop_v"] == round(2 * 10 * nec.data()["ac_impedance"]["sizes"]["12"]["r_cu_pvc"] * 0.03, 2)
    assert "50 Hz" in " ".join(nec.voltage_drop(100, 50, 400, size="2", frequency_hz=50)["notes"])


def test_egc():
    assert nec.egc_size(60)["size"] == "10"
    r = nec.egc_size(200, phase_size="4/0", phase_size_for_ampacity="3/0")
    assert r["size"] == "4" and "250.122(B)" in r["refs"]


def test_conduit_fill():
    r = nec.conduit_fill([{"wire_type": "THHN", "size": "12", "qty": 9}], "EMT")
    assert r["trade_size"] == "1/2" and r["fill_limit_percent"] == 40
    assert nec.conduit_fill([{"wire_type": "THHN", "size": "12", "qty": 10}], "EMT")["trade_size"] == "3/4"
    one = nec.conduit_fill([{"code": "CU-XLPE-4C-95"}], "PVC 40")
    assert one["fill_limit_percent"] == 53 and one["ok"]
    with pytest.raises(CalcError):
        nec.conduit_fill([{"od_mm": 10}], "steel pipe")


@pytest.mark.parametrize("cables,tray,ref", [
    ([{"code": "CU-XLPE-4C-95", "qty": 10}], "ladder", "392.22(A)(1)(b)"),
    ([{"code": "CU-XLPE-4C-240", "qty": 4}], "ladder", "392.22(A)(1)(a)"),
    ([{"code": "CU-XLPE-4C-95", "qty": 10}, {"code": "CU-XLPE-4C-240", "qty": 3}], "ladder", "392.22(A)(1)(c)"),
    ([{"code": "CU-XLPE-4C-95", "qty": 10}], "solid_bottom", "392.22(A)(3)(b)"),
    ([{"code": "CU-XLPE-1C-240", "qty": 12}], "ladder", "392.22(B)(1)(b)"),
    ([{"code": "CU-XLPE-1C-630", "qty": 6}, {"code": "CU-XLPE-1C-300", "qty": 12}], "ladder", "392.22(B)(1)(c)"),
    ([{"code": "CU-XLPE-1C-120", "qty": 6}], "ladder", "392.22(B)(1)(d)"),
    ([{"code": "CU-PVC-ATA-1C-25-1.8/3KV", "qty": 6}], "ladder", "392.22(C)"),
])
def test_tray_rules(cables, tray, ref):
    assert nec.tray_fill(cables, tray)["refs"][0] == ref


def test_tray_columns():
    # 10 x 4C-95 smaller than 4/0 -> area against Column 1
    r = nec.tray_fill([{"code": "CU-XLPE-4C-95", "qty": 10}], width_mm=300)
    assert r["limit"] == 9000 and r["unit"] == "mm2"
    mixed = nec.tray_fill([{"code": "CU-XLPE-4C-95", "qty": 10}, {"code": "CU-XLPE-4C-240", "qty": 3}], width_mm=600)
    sd = 3 * [c for c in mixed["cables"] if c["label"] == "CU-XLPE-4C-240"][0]["od_mm"]
    assert mixed["limit"] == round(18000 - 30 * sd, 1)
    ctrl = nec.tray_fill([{"code": "FA-CU-PVC-2C-1.5", "qty": 40}], width_mm=100, depth_mm=200)
    assert ctrl["refs"][0] == "392.22(A)(2)" and ctrl["limit"] == 100 * 150 * 0.5
    with pytest.raises(CalcError):
        nec.tray_fill([{"code": "CU-XLPE-1C-240"}, {"code": "CU-XLPE-4C-95"}])
    warn = nec.tray_fill([{"code": "CU-XLPE-1C-35", "qty": 3}, {"code": "CU-XLPE-1C-120", "qty": 3}])
    assert any("392.10(B)(1)(a)" in w for w in warn["warnings"])


@pytest.mark.anyio
async def test_nec_tools():
    async with Client(mcp) as c:
        res = await c.call_tool("nec_select_conductor", {"continuous_a": 80, "noncontinuous_a": 10})
        assert not res.is_error
        r = json.loads(res.content[0].text)
        assert r["code"] == "NEC 2017" and r["size"] and "Table 310.15(B)(16)" in r["refs"]
        res = await c.call_tool("nec_tray_fill", {"cables": [{"code": "CU-XLPE-4C-95", "qty": 10}]})
        assert json.loads(res.content[0].text)["ok"]
        res = await c.call_tool("nec_conduit_fill", {"conductors": [{"wire_type": "THHN", "size": "12", "qty": 3}]})
        assert json.loads(res.content[0].text)["trade_size"] == "1/2"
        bad = await c.call_tool("nec_ampacity", {"size": "13"})
        assert bad.is_error
