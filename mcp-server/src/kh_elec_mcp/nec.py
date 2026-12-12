"""NEC (NFPA 70) 2017 calculations.

The numbers come from data/nec2017.json, built by tools/nec_tables.py from the user's copy of
the NEC Handbook 2017 and checked row by row. Every result names the section / table it used;
the code text itself is not shipped (search_code quotes it from the user's own copy).

Metric conductors: the NEC sizes conductors in AWG / kcmil. As the Handbook commentary to
Chapter 9 Table 8 explains, a metric (mm2) conductor takes the ampacity of the next SMALLER
AWG / kcmil size (125 mm2 -> 4/0 AWG), and an AWG size is matched by the smallest metric size
whose area is not smaller (4/0 AWG = 107.2 mm2 -> 120 mm2).
"""

from __future__ import annotations

import math
import re
from typing import Any, Iterable

from . import calculations as calc
from .calculations import CalcError

EDITION = "NEC 2017"
NOTE = ("NEC 2017 values (NFPA 70-2017). Section and table numbers differ in other editions "
        "(e.g. Table 310.15(B)(16) became Table 310.16 in 2023): check against the edition that applies.")
METRIC = [0.5, 0.75, 1, 1.5, 2.5, 4, 6, 10, 16, 25, 35, 50, 70, 95, 120, 150, 185, 240, 300, 400, 500, 630,
          800, 1000]
MATERIALS = {"cu": "copper", "copper": "copper", "al": "aluminum", "aluminum": "aluminum", "aluminium": "aluminum"}
CONDUIT_MATERIAL = {"pvc": "pvc", "nonmetallic": "pvc", "aluminum": "al", "aluminium": "al", "al": "al",
                    "steel": "steel", "emt": "steel", "rmc": "steel", "imc": "steel"}


def data() -> dict[str, Any]:
    return calc._load("nec2017.json")


def _result(refs: Iterable[str], **values: Any) -> dict[str, Any]:
    return {**values, "code": EDITION, "refs": sorted(set(refs), key=list(refs).index), "note": NOTE}


# ------------------------------------------------------------------- conductor sizes


def sizes() -> list[str]:
    return list(data()["conductor"]["sizes"])


def area_mm2(size: str) -> float:
    return float(data()["conductor"]["sizes"][size]["area_mm2"])


def parse_size(size: str | int | float) -> str:
    """'12', '12 AWG', '#12', '4/0', '250 kcmil', '250MCM' -> table key."""
    s = str(size).strip().lower().replace("#", "")
    s = re.sub(r"\s*(awg|kcmil|mcm)$", "", s).strip()
    s = {"0": "1/0", "00": "2/0", "000": "3/0", "0000": "4/0"}.get(s, s)
    if s.endswith(".0"):
        s = s[:-2]
    if s not in data()["conductor"]["sizes"]:
        raise CalcError(f"unknown conductor size {size!r}: use AWG / kcmil ({', '.join(sizes())}) "
                        "or give size_mm2 for a metric conductor")
    return s


def from_metric(mm2: float) -> str:
    """Largest AWG / kcmil size whose area does not exceed the metric size (Handbook, Ch. 9 Table 8)."""
    best = None
    for s in sizes():
        if area_mm2(s) <= mm2 * 1.001:
            best = s
    if best is None:
        raise CalcError(f"{mm2:g} mm2 is smaller than 18 AWG")
    return best


def metric_for(size: str) -> float | None:
    """Smallest standard metric size not smaller than the AWG size."""
    a = area_mm2(size)
    return next((m for m in METRIC if m >= a * 0.999), None)


def conductor(size: str | None = None, size_mm2: float | None = None) -> tuple[str, dict[str, Any]]:
    if (size is None) == (size_mm2 is None):
        raise CalcError("give either size (AWG / kcmil) or size_mm2 (metric)")
    if size is not None:
        key = parse_size(size)
        return key, {"size": key, "area_mm2": area_mm2(key), "metric_equivalent_mm2": metric_for(key)}
    if size_mm2 <= 0:
        raise CalcError("size_mm2 must be > 0")
    key = from_metric(size_mm2)
    return key, {"size_mm2": size_mm2, "size": key, "area_mm2": area_mm2(key),
                 "metric_note": f"{size_mm2:g} mm2 uses the values of {key} (the next smaller AWG / kcmil size)"}


def _material(material: str) -> str:
    m = MATERIALS.get(str(material).lower())
    if not m:
        raise CalcError("material must be copper or aluminum")
    return m


def _temp(t: int) -> str:
    if int(t) not in (60, 75, 90):
        raise CalcError("temperature rating must be 60, 75 or 90 (°C)")
    return str(int(t))


# ------------------------------------------------------------------- ampacity


def base_ampacity(size: str, material: str, temp_c: int) -> int | None:
    row = data()["ampacity"][material].get(size)
    return None if row is None else row[_temp(temp_c)]


def ambient_factor(ambient_c: float, temp_c: int) -> float:
    for row in data()["ambient_correction"]["rows"]:
        if ambient_c <= row["max_c"]:
            f = row[_temp(temp_c)]
            if f is None:
                raise CalcError(f"a {temp_c}°C conductor cannot be used at {ambient_c:g}°C ambient "
                                "(Table 310.15(B)(2)(a))")
            return float(f)
    raise CalcError(f"ambient {ambient_c:g}°C is above Table 310.15(B)(2)(a)")


def adjustment_factor(current_carrying: int) -> float:
    if current_carrying < 1:
        raise CalcError("current_carrying must be >= 1")
    for row in data()["adjustment"]["rows"]:
        if current_carrying >= row["min"] and (row["max"] is None or current_carrying <= row["max"]):
            return row["percent"] / 100
    return 1.0


def termination_temp(circuit_a: float | None, size: str) -> int:
    """110.14(C)(1): 60°C for circuits of 100 A or less or 14-1 AWG, else 75°C, unless the
    equipment is listed and marked otherwise."""
    if circuit_a is not None:
        return 60 if circuit_a <= 100 else 75
    return 60 if sizes().index(size) <= sizes().index("1") else 75


def _ampacity(size: str, material: str, insulation_c: int, ambient_c: float, current_carrying: int,
              termination_c: int | None, circuit_a: float | None = None) -> dict[str, Any]:
    base = base_ampacity(size, material, insulation_c)
    if base is None:
        raise CalcError(f"Table 310.15(B)(16) has no {insulation_c}°C {material} value for {size}")
    k_t = ambient_factor(ambient_c, insulation_c)
    k_n = adjustment_factor(current_carrying)
    adjusted = base * k_t * k_n
    term = int(termination_c) if termination_c else termination_temp(circuit_a, size)
    term = min(term, int(insulation_c))
    term_amp = base_ampacity(size, material, term)
    usable = min(adjusted, term_amp) if term_amp is not None else adjusted
    small = data()["small_conductor_ocpd"][material].get(size)
    return {
        "size": size,
        "material": material,
        "base_ampacity_a": base,
        "insulation_c": int(insulation_c),
        "ambient_c": ambient_c,
        "ambient_factor": k_t,
        "current_carrying_conductors": current_carrying,
        "adjustment_factor": k_n,
        "adjusted_ampacity_a": round(adjusted, 1),
        "termination_c": term,
        "termination_ampacity_a": term_amp,
        "usable_ampacity_a": round(usable, 1),
        "max_ocpd_a": small,
    }


def ampacity(size: str | None = None, size_mm2: float | None = None, material: str = "copper",
             insulation_c: int = 90, ambient_c: float = 30, current_carrying: int = 3,
             termination_c: int | None = None) -> dict[str, Any]:
    material = _material(material)
    key, info = conductor(size, size_mm2)
    r = _ampacity(key, material, insulation_c, ambient_c, current_carrying, termination_c)
    refs = ["Table 310.15(B)(16)", "Table 310.15(B)(2)(a)", "Table 310.15(B)(3)(a)", "110.14(C)"]
    if r["max_ocpd_a"]:
        refs.append("240.4(D)")
    explain = (f"{r['base_ampacity_a']} A x {r['ambient_factor']:g} (ambient) x {r['adjustment_factor']:g} "
               f"({current_carrying} current-carrying) = {r['adjusted_ampacity_a']:g} A; terminals "
               f"{r['termination_c']}°C limit {r['termination_ampacity_a']} A -> {r['usable_ampacity_a']:g} A")
    return _result(refs, **{**info, **r}, explain=explain,
                   termination_note="110.14(C)(1): 60°C for circuits of 100 A or less / 14-1 AWG, 75°C above, "
                                    "unless the equipment is listed and marked otherwise (pass termination_c).")


# ------------------------------------------------------------------- voltage drop


def _impedance(size: str, material: str, conduit: str, pf: float, frequency_hz: float) -> tuple[float, float, float]:
    row = data()["ac_impedance"]["sizes"].get(size)
    if row is None:
        raise CalcError(f"Chapter 9 Table 9 has no values for {size} (it covers 14 AWG - 1000 kcmil)")
    c = CONDUIT_MATERIAL.get(str(conduit).lower())
    if not c:
        raise CalcError("conduit must be pvc, aluminum or steel")
    r = row[f"r_{'cu' if material == 'copper' else 'al'}_{c}"]
    if r is None:
        raise CalcError(f"Chapter 9 Table 9 has no {material} resistance for {size}")
    xl = row["xl_steel" if c == "steel" else "xl_pvc_al"] * frequency_hz / 60
    if not 0 < pf <= 1:
        raise CalcError("power factor must be between 0 and 1")
    ze = r * pf + xl * math.sin(math.acos(pf))
    return r, xl, ze


def _drop(size: str, material: str, current_a: float, length_m: float, voltage: float, phases: int, pf: float,
          conduit: str, frequency_hz: float, sets: int) -> dict[str, Any]:
    if phases not in (1, 3):
        raise CalcError("phases must be 1 or 3")
    if length_m <= 0 or voltage <= 0 or current_a <= 0:
        raise CalcError("length, voltage and current must be > 0")
    r, xl, ze = _impedance(size, material, conduit, pf, frequency_hz)
    factor = math.sqrt(3) if phases == 3 else 2
    volts = factor * current_a * ze / sets * length_m / 1000
    return {"r_ohm_km": r, "xl_ohm_km": round(xl, 4), "ze_ohm_km": round(ze, 4), "drop_v": round(volts, 2),
            "drop_percent": round(volts / voltage * 100, 2)}


def voltage_drop(current_a: float, length_m: float, voltage: float, size: str | None = None,
                 size_mm2: float | None = None, phases: int = 3, power_factor: float = 0.85,
                 material: str = "copper", conduit: str = "pvc", frequency_hz: float = 60,
                 parallel_sets: int = 1, limit_percent: float = 3) -> dict[str, Any]:
    material = _material(material)
    key, info = conductor(size, size_mm2)
    d = _drop(key, material, current_a, length_m, voltage, phases, power_factor, conduit, frequency_hz,
              parallel_sets)
    notes = ["Ze = R x PF + XL x sin(arccos PF) (Chapter 9 Table 9, Note 2); "
             + ("3-phase: drop = 1.732 x I x Ze x L" if phases == 3 else "1-phase: drop = 2 x I x Ze x L")]
    if frequency_hz != 60:
        notes.append(f"Table 9 is for 60 Hz; XL was scaled to {frequency_hz:g} Hz (not a table value)")
    notes.append("The 3% branch / feeder and 5% total limits are informational notes (210.19(A) IN No. 4, "
                 "215.2(A)(1) IN No. 2), not requirements, unless the project specification makes them so.")
    return _result(["Chapter 9 Table 9", "210.19(A) Informational Note No. 4", "215.2(A)(1) Informational Note No. 2"],
                   **info, material=material, current_a=current_a, length_m=length_m, voltage=voltage,
                   phases=phases, power_factor=power_factor, conduit=conduit, parallel_sets=parallel_sets,
                   **d, limit_percent=limit_percent, ok=d["drop_percent"] <= limit_percent, notes=notes)


# ------------------------------------------------------------------- overcurrent / conductor selection


def standard_ocpd(at_least: float) -> int:
    for r in data()["ocpd_standard"]["ratings_a"]:
        if r >= at_least - 1e-9:
            return r
    raise CalcError(f"no standard overcurrent device of {at_least:g} A or more in Table 240.6(A)")


def _protected(usable: float, ocpd: float, small_limit: int | None) -> tuple[bool, str]:
    if small_limit is not None and ocpd > small_limit:
        return False, f"240.4(D) limits this size to {small_limit} A"
    if usable >= ocpd:
        return True, "ampacity >= overcurrent device (240.4)"
    if ocpd <= 800 and standard_ocpd(usable) == ocpd:
        return True, ("240.4(B): next higher standard rating above the ampacity; only if the circuit does not "
                      "supply more than one receptacle for cord-and-plug loads and the device is not adjustable "
                      "above it")
    return False, f"ampacity {usable:g} A < {ocpd:g} A overcurrent device"


def select_conductor(continuous_a: float = 0, noncontinuous_a: float = 0, material: str = "copper",
                     insulation_c: int = 90, ambient_c: float = 30, current_carrying: int = 3,
                     termination_c: int | None = None, ocpd_a: float | None = None, circuit: str = "branch",
                     parallel_sets: int = 1, length_m: float | None = None, voltage: float | None = None,
                     phases: int = 3, power_factor: float = 0.85, conduit: str = "pvc", frequency_hz: float = 60,
                     max_drop_percent: float = 3) -> dict[str, Any]:
    """Smallest conductor meeting 210.19(A)(1) / 215.2(A)(1) (a) and (b), 110.14(C), 240.4 and,
    when length and voltage are given, the voltage-drop limit."""
    material = _material(material)
    if continuous_a < 0 or noncontinuous_a < 0 or continuous_a + noncontinuous_a <= 0:
        raise CalcError("give the load: continuous_a and / or noncontinuous_a (> 0)")
    if parallel_sets < 1:
        raise CalcError("parallel_sets must be >= 1")
    sec = "215.2(A)(1)" if circuit == "feeder" else "210.19(A)(1)"
    need_a = noncontinuous_a + 1.25 * continuous_a          # (a): before adjustment, terminal column
    need_b = noncontinuous_a + continuous_a                 # (b): after correction / adjustment
    ocpd = ocpd_a if ocpd_a is not None else standard_ocpd(need_a)
    per_set_a, per_set_b, per_set_ocpd = need_a / parallel_sets, need_b / parallel_sets, ocpd / parallel_sets
    check_vd = length_m is not None and voltage is not None
    refs = [sec + "(a)", sec + "(b)", "Table 310.15(B)(16)", "Table 310.15(B)(2)(a)", "Table 310.15(B)(3)(a)",
            "110.14(C)", "240.4", "Table 240.6(A)"]
    if ocpd_a is None:
        refs.append("210.20(A)" if circuit == "branch" else "215.3")
    if parallel_sets > 1:
        refs.append("310.10(H)")
    ampacity_size = None  # first size meeting everything but voltage drop
    start = sizes().index("1/0") if parallel_sets > 1 else sizes().index("14" if material == "copper" else "12")
    for size in sizes()[start:]:
        if base_ampacity(size, material, insulation_c) is None:
            continue
        a = _ampacity(size, material, insulation_c, ambient_c, current_carrying, termination_c, ocpd)
        term_amp = a["termination_ampacity_a"] or 0
        ok_a = term_amp >= per_set_a
        ok_b = a["adjusted_ampacity_a"] >= per_set_b
        ok_p, why_p = _protected(a["usable_ampacity_a"] * parallel_sets, ocpd, a["max_ocpd_a"])
        vd = None
        if check_vd and ok_a and ok_b and ok_p:
            if size not in data()["ac_impedance"]["sizes"]:
                break
            vd = _drop(size, material, need_b, length_m, voltage, phases, power_factor, conduit, frequency_hz,
                       parallel_sets)
        ok_vd = vd is None or vd["drop_percent"] <= max_drop_percent
        if ok_a and ok_b and ok_p and ok_vd:
            if vd is not None:
                refs.append("Chapter 9 Table 9")
            return _result(
                refs,
                size=size,
                parallel_sets=parallel_sets,
                material=material,
                area_mm2=area_mm2(size),
                metric_equivalent_mm2=metric_for(size),
                ocpd_a=ocpd,
                ocpd_note=("given" if ocpd_a is not None else
                           f"smallest standard rating >= {need_a:g} A (noncontinuous + 125% continuous)"),
                checks={
                    "a": f"{sec}(a): {term_amp} A at {a['termination_c']}°C terminals >= "
                         f"{noncontinuous_a:g} + 1.25 x {continuous_a:g} = {per_set_a:g} A" + _per_set(parallel_sets),
                    "b": f"{sec}(b): {a['adjusted_ampacity_a']:g} A after factors >= {per_set_b:g} A"
                         + _per_set(parallel_sets),
                    "protection": why_p,
                    **({"voltage_drop": f"{vd['drop_percent']:g}% <= {max_drop_percent:g}%"} if vd else {}),
                },
                ampacity=a,
                voltage_drop=vd,
                upsized_for_voltage_drop_from=ampacity_size,
                metric_note="A metric conductor must be at least metric_equivalent_mm2: it takes the ampacity of "
                            "the next smaller AWG size (Handbook commentary, Chapter 9 Table 8).",
            )
        if ok_a and ok_b and ok_p and ampacity_size is None:
            ampacity_size = size
    raise CalcError("no single conductor in Table 310.15(B)(16) meets the load"
                    + ("" if parallel_sets > 1 else ": try parallel_sets (1/0 and larger, 310.10(H))")
                    + (" or a shorter route / larger voltage-drop limit" if check_vd else ""))


def _per_set(n: int) -> str:
    return f" per set ({n} in parallel)" if n > 1 else ""


# ------------------------------------------------------------------- equipment grounding conductor


def egc_size(ocpd_a: float, material: str = "copper", phase_size: str | None = None,
             phase_size_for_ampacity: str | None = None) -> dict[str, Any]:
    material = _material(material)
    if ocpd_a <= 0:
        raise CalcError("ocpd_a must be > 0")
    row = next((r for r in data()["egc"]["rows"] if ocpd_a <= r["max_a"]), None)
    if row is None:
        raise CalcError(f"Table 250.122 stops at {data()['egc']['rows'][-1]['max_a']} A")
    size = row[material]
    refs = ["Table 250.122"]
    notes = []
    if phase_size and phase_size_for_ampacity:
        big, small = parse_size(phase_size), parse_size(phase_size_for_ampacity)
        if area_mm2(big) > area_mm2(small) and size in data()["conductor"]["sizes"]:
            need = area_mm2(size) * area_mm2(big) / area_mm2(small)
            bigger = next((s for s in sizes() if area_mm2(s) >= need * 0.999), None)
            if bigger and area_mm2(bigger) > area_mm2(size):
                notes.append(f"250.122(B): phase conductors increased {small} -> {big}, so the EGC goes up in "
                             f"proportion: {area_mm2(size):g} x {area_mm2(big):g} / {area_mm2(small):g} = "
                             f"{need:.1f} mm2 -> {bigger}")
                size = bigger
            refs.append("250.122(B)")
    if phase_size and size in data()["conductor"]["sizes"]:
        ph = parse_size(phase_size)
        if area_mm2(size) > area_mm2(ph):
            notes.append(f"250.122(A): need not be larger than the circuit conductors ({ph})")
            size = ph
            refs.append("250.122(A)")
    return _result(refs, ocpd_a=ocpd_a, material=material, size=size,
                   area_mm2=area_mm2(size) if size in data()["conductor"]["sizes"] else None,
                   metric_equivalent_mm2=metric_for(size) if size in data()["conductor"]["sizes"] else None,
                   table_row=f"up to {row['max_a']} A", notes=notes)


# ------------------------------------------------------------------- conduit fill (Chapter 9)


def _conduit_type(name: str) -> str:
    types = data()["conduit"]["types"]
    n = str(name).strip().lower()
    alias = {"pvc": "schedule 40", "pvc 40": "schedule 40", "pvc40": "schedule 40", "sch 40": "schedule 40",
             "pvc 80": "schedule 80", "pvc80": "schedule 80", "sch 80": "schedule 80", "hdpe": "schedule 40"}
    n = alias.get(n, n)
    hits = [t for t in types if n == t.lower() or f"({n})" in t.lower() or n in t.lower()]
    if len(hits) != 1:
        raise CalcError(f"conduit type {name!r} {'is ambiguous' if hits else 'not found'}; Chapter 9 Table 4 "
                        f"types: EMT, ENT, FMC, IMC, LFNC-A, LFNC-B, LFNC-C, LFMC, RMC, PVC 40, PVC 80, "
                        f"Type A PVC, Type EB PVC")
    return hits[0]


def _wire_type(name: str) -> str:
    n = str(name).strip().upper()
    for t in data()["wire"]["types"]:
        if n == t.upper() or n in t.upper().split("/"):
            return t
    raise CalcError(f"wire type {name!r} not in Chapter 9 Table 5 here: "
                    f"{', '.join(data()['wire']['types'])}")


def _catalog_cable(code: str) -> dict[str, Any]:
    c = {x["code"].upper(): x for x in calc.cable_catalog()["cables"]}.get(str(code).upper())
    if c is None:
        raise CalcError(f"unknown cable code {code!r} (search_cables)")
    return c


def conduit_fill(conductors: list[dict[str, Any]], conduit_type: str = "EMT", trade_size: str | None = None,
                 nipple: bool = False) -> dict[str, Any]:
    """conductors: [{wire_type, size, qty} | {code, qty} | {od_mm, qty}] (a cable counts as one conductor)."""
    if not conductors:
        raise CalcError("no conductors given")
    ctype = _conduit_type(conduit_type)
    lines, count, total = [], 0, 0.0
    for i, item in enumerate(conductors):
        qty = int(item.get("qty", 1))
        if qty < 1:
            raise CalcError(f"item {i}: qty must be >= 1")
        if item.get("od_mm"):
            od = float(item["od_mm"])
            area, label, ref = math.pi * od * od / 4, item.get("code") or f"OD {od:g} mm", "Chapter 9 Note 9"
        elif item.get("code") and not item.get("wire_type"):
            c = _catalog_cable(item["code"])
            od = float(c["od_mm"])
            area, label, ref = math.pi * od * od / 4, c["code"], "Chapter 9 Note 9"
        elif item.get("wire_type") and item.get("size"):
            wt = _wire_type(item["wire_type"])
            key = parse_size(item["size"])
            row = data()["wire"]["types"][wt].get(key)
            if row is None:
                raise CalcError(f"item {i}: Table 5 has no {key} for {wt}")
            area, od, label, ref = row["area_mm2"], row["od_mm"], f"{wt} {key}", "Chapter 9 Table 5"
        else:
            raise CalcError(f"item {i}: give wire_type + size, a catalog code, or od_mm")
        lines.append({"label": label, "qty": qty, "od_mm": od, "area_mm2": round(area * qty, 2), "ref": ref})
        count += qty
        total += area * qty
    pct = 60 if nipple else data()["conduit_fill_percent"]["1" if count == 1 else "2" if count == 2 else "over_2"]
    sizes_ = data()["conduit"]["types"][ctype]["sizes"]
    refs = ["Chapter 9 Table 1", "Chapter 9 Table 4"] + sorted({l["ref"] for l in lines})
    if nipple:
        refs.append("Chapter 9 Note 4")
    max_od = max(l["od_mm"] for l in lines)

    def row_for(s: dict[str, Any]) -> dict[str, Any]:
        allowed = s["area_mm2"] * pct / 100
        return {"trade_size": s["trade"], "metric_designator": s["metric"], "id_mm": s["id_mm"],
                "area_mm2": s["area_mm2"], "allowed_mm2": round(allowed, 1),
                "fill_percent": round(total / s["area_mm2"] * 100, 1), "ok": total <= allowed + 1e-9 and max_od <= s["id_mm"]}

    if trade_size is not None:
        t = str(trade_size).replace(" ", "").replace("-", "")
        s = next((s for s in sizes_ if str(s["trade"]).replace(" ", "").replace("-", "") == t
                  or str(s["metric"]) == t), None)
        if s is None:
            raise CalcError(f"{ctype} has no trade size {trade_size!r}: "
                            f"{', '.join(str(x['trade']) for x in sizes_)}")
        chosen = row_for(s)
    else:
        chosen = next((r for r in map(row_for, sizes_) if r["ok"]), None)
        if chosen is None:
            raise CalcError(f"no {ctype} size holds {total:.0f} mm2 at {pct}% (largest "
                            f"{sizes_[-1]['trade']}): split the run")
    jam = None
    if count == 3 and lines and len({l["od_mm"] for l in lines}) == 1:
        ratio = chosen["id_mm"] / lines[0]["od_mm"]
        if 2.8 <= ratio <= 3.2:
            jam = f"ID / OD = {ratio:.2f}: three conductors may jam on pulling (Chapter 9 Table 1 Informational Note 2)"
    return _result(refs, conduit_type=ctype, conductor_count=count, fill_limit_percent=pct,
                   total_area_mm2=round(total, 1), **chosen, lines=lines, jam_warning=jam)


# ------------------------------------------------------------------- cable tray fill (392.22)

FOUR_0 = 107.2       # 4/0 AWG, mm2 (Table 392.22(A) note b)
KCMIL_250 = 126.7
KCMIL_1000 = 507     # Table 392.22(B)(1) note b
ONE_0 = 53.49
TRAY_TYPES = ("ladder", "ventilated_trough", "wire_mesh", "solid_bottom", "ventilated_channel", "solid_channel")


def _rated_v(voltage: str | None) -> float | None:
    if not voltage:
        return None
    m = re.findall(r"(\d+(?:\.\d+)?)", str(voltage))
    if not m:
        return None
    v = max(float(x) for x in m)
    return v * 1000 if "kv" in str(voltage).lower() else v


def _tray_cable(i: int, item: dict[str, Any]) -> dict[str, Any]:
    qty = int(item.get("qty", 1))
    if qty < 1:
        raise CalcError(f"item {i}: qty must be >= 1")
    c = _catalog_cable(item["code"]) if item.get("code") else {}
    od = item.get("od_mm") or c.get("od_mm")
    cores = item.get("cores") or c.get("cores")
    size = item.get("size_mm2") or c.get("size_mm2")
    if not od:
        raise CalcError(f"item {i}: give a catalog code or od_mm")
    if not cores:
        raise CalcError(f"item {i}: give cores (1 = single-conductor cable)")
    control = item.get("control")
    if control is None:
        control = c.get("type") in ("signal", "lc")
    if size is None and not control:
        raise CalcError(f"item {i}: give size_mm2 (conductor size) for a power cable")
    return {"label": item.get("code") or c.get("code") or f"OD {od:g} mm", "qty": qty, "od_mm": float(od),
            "cores": int(cores), "size_mm2": float(size) if size else None, "control": bool(control),
            "rated_v": _rated_v(item.get("voltage") or c.get("voltage"))}


def tray_fill(cables: list[dict[str, Any]], tray_type: str = "ladder", width_mm: float | None = None,
              depth_mm: float | None = None) -> dict[str, Any]:
    """392.22 for cables rated 2000 V or less (and 392.22(C) above). Without width_mm, the smallest
    width in the table that passes is chosen."""
    if tray_type not in TRAY_TYPES:
        raise CalcError(f"tray_type must be one of {', '.join(TRAY_TYPES)}")
    if not cables:
        raise CalcError("no cables given")
    items = [_tray_cable(i, c) for i, c in enumerate(cables)]
    t = data()["tray"]
    warnings = []
    singles = [c for c in items if c["cores"] == 1]
    multis = [c for c in items if c["cores"] > 1]
    sum_d = sum(c["od_mm"] * c["qty"] for c in items)
    area = lambda cs: sum(math.pi * c["od_mm"] ** 2 / 4 * c["qty"] for c in cs)  # noqa: E731
    channel = tray_type in ("ventilated_channel", "solid_channel")
    std_widths = [r["width_mm"] for r in (t["ventilated_channel"]["rows"] if tray_type == "ventilated_channel"
                                          else t["solid_channel"]["rows"] if tray_type == "solid_channel"
                                          else t["multiconductor"]["rows"])]

    def col(table: str, w: float, key: str) -> float | None:
        rows = [r for r in t[table]["rows"] if r["width_mm"] <= w + 1e-9]
        return rows[-1][key] if rows else None

    if any((c["rated_v"] or 0) > 2000 for c in items):
        rule = ("392.22(C)", "cables over 2000 V: sum of diameters <= tray width, single layer",
                lambda w: (sum_d, w, "mm"))
    elif singles and multis:
        raise CalcError("single-conductor and multiconductor cables in one tray: 392.22(A) and (B) are separate "
                        "rules; check each in its own section (with a divider) or tray")
    elif singles:
        warnings.append("392.10(B): single-conductor cables in cable tray are permitted in industrial establishments "
                        "where only qualified persons service the tray system: check 392.10 for this building")
        small = [c for c in singles if c["size_mm2"] is not None and c["size_mm2"] < ONE_0]
        if small:
            warnings.append("392.10(B)(1)(a): single-conductor cables in cable tray must be 1/0 AWG (53.5 mm2; "
                            "metric 70 mm2) or larger: " + ", ".join(c["label"] for c in small))
        if tray_type == "solid_bottom" or tray_type == "solid_channel":
            raise CalcError("392.22(B) gives single-conductor limits only for ladder, ventilated trough, wire mesh "
                            "and ventilated channel trays")
        if tray_type == "ventilated_channel":
            rule = ("392.22(B)(2)", "sum of diameters <= channel width", lambda w: (sum_d, w, "mm"))
        else:
            big = [c for c in singles if c["size_mm2"] >= KCMIL_1000]
            mid = [c for c in singles if KCMIL_250 <= c["size_mm2"] < KCMIL_1000]
            low = [c for c in singles if c["size_mm2"] < KCMIL_250]
            sd_big = sum(c["od_mm"] * c["qty"] for c in big)
            if low:
                rule = ("392.22(B)(1)(d)", "a cable is 1/0-4/0 AWG: sum of diameters of all single conductors "
                        "<= tray width", lambda w: (sum_d, w, "mm"))
                if mid and big:
                    warnings.append("also check 392.22(B)(1)(c) for the 250-900 kcmil cables")
            elif not mid:
                rule = ("392.22(B)(1)(a)", "all 1000 kcmil or larger: sum of diameters <= width, single layer",
                        lambda w: (sum_d, w, "mm"))
            elif not big:
                rule = ("392.22(B)(1)(b)", "all 250-900 kcmil: area <= Table 392.22(B)(1) Column 1",
                        lambda w: (area(mid), col("single_conductor", w, "col1_mm2"), "mm2"))
            else:
                rule = ("392.22(B)(1)(c)", f"area of cables under 1000 kcmil <= Column 2 = Column 1 - 28 x Sd "
                        f"(Sd = {sd_big:g} mm)",
                        lambda w: (area(mid), (col("single_conductor", w, "col1_mm2") or 0) - 28 * sd_big, "mm2"))
    else:
        control_only = all(c["control"] for c in multis)
        big = [c for c in multis if not c["control"] and c["size_mm2"] is not None and c["size_mm2"] >= FOUR_0]
        rest = [c for c in multis if c not in big]
        sd_big = sum(c["od_mm"] * c["qty"] for c in big)
        if channel:
            key = "ventilated_channel" if tray_type == "ventilated_channel" else "solid_channel"
            ref = "392.22(A)(5)" if key == "ventilated_channel" else "392.22(A)(6)"
            n = sum(c["qty"] for c in multis)
            k = "one_cable_mm2" if n == 1 else "more_cables_mm2"
            rule = (ref + ("(a)" if n == 1 else "(b)"), f"area <= Table {ref} {'Column 1' if n == 1 else 'Column 2'}",
                    lambda w: (area(multis), col(key, w, k), "mm2"))
        elif control_only:
            pct = 40 if tray_type == "solid_bottom" else 50
            if depth_mm is None:
                raise CalcError("control / signal cables only: give depth_mm (usable inside depth)")
            d = min(depth_mm, 150)
            rule = ("392.22(A)(4)" if pct == 40 else "392.22(A)(2)",
                    f"control / signal only: area <= {pct}% of width x {d:g} mm depth (max 150 mm)",
                    lambda w: (area(multis), w * d * pct / 100, "mm2"))
        elif tray_type == "solid_bottom":
            if not rest:
                rule = ("392.22(A)(3)(a)", "all 4/0 AWG or larger: sum of diameters <= 90% of width, single layer",
                        lambda w: (sum_d, 0.9 * w, "mm"))
            elif not big:
                rule = ("392.22(A)(3)(b)", "all smaller than 4/0 AWG: area <= Table 392.22(A) Column 3",
                        lambda w: (area(rest), col("multiconductor", w, "col3_mm2"), "mm2"))
            else:
                rule = ("392.22(A)(3)(c)", f"area of cables under 4/0 <= Column 4 = Column 3 - 25 x Sd (Sd = "
                        f"{sd_big:g} mm); 4/0+ cables in a single layer with nothing on them",
                        lambda w: (area(rest), (col("multiconductor", w, "col3_mm2") or 0) - 25 * sd_big, "mm2"))
        else:
            if not rest:
                rule = ("392.22(A)(1)(a)", "all 4/0 AWG or larger: sum of diameters <= width, single layer",
                        lambda w: (sum_d, w, "mm"))
            elif not big:
                rule = ("392.22(A)(1)(b)", "all smaller than 4/0 AWG: area <= Table 392.22(A) Column 1",
                        lambda w: (area(rest), col("multiconductor", w, "col1_mm2"), "mm2"))
            else:
                rule = ("392.22(A)(1)(c)", f"area of cables under 4/0 <= Column 2 = Column 1 - 30 x Sd (Sd = "
                        f"{sd_big:g} mm); 4/0+ cables in a single layer with nothing on them",
                        lambda w: (area(rest), (col("multiconductor", w, "col1_mm2") or 0) - 30 * sd_big, "mm2"))

    ref, text, fn = rule

    def check(w: float) -> dict[str, Any]:
        value, limit, unit = fn(w)
        ok = limit is not None and limit > 0 and value <= limit + 1e-9
        return {"width_mm": w, "value": round(value, 1), "limit": None if limit is None else round(limit, 1),
                "unit": unit, "percent_of_limit": round(value / limit * 100, 1) if limit and limit > 0 else None,
                "ok": ok}

    if width_mm is not None:
        result = check(width_mm)
        if width_mm not in std_widths and result["unit"] == "mm2" and not ref.startswith(("392.22(A)(2)", "392.22(A)(4)")):
            warnings.append(f"{width_mm:g} mm is not a width in the table: the next smaller row was used")
    else:
        result = next((r for r in map(check, std_widths) if r["ok"]), None)
        if result is None:
            raise CalcError(f"{ref}: no width up to {std_widths[-1]} mm is enough ({text}); split the cables")
    tables = {"392.22(A)(1)": "Table 392.22(A)", "392.22(A)(3)": "Table 392.22(A)",
              "392.22(A)(5)": "Table 392.22(A)(5)", "392.22(A)(6)": "Table 392.22(A)(6)",
              "392.22(B)(1)": "Table 392.22(B)(1)"}
    refs = [ref] + [v for k, v in tables.items() if ref.startswith(k) and result["unit"] == "mm2"]
    return _result(refs, tray_type=tray_type, rule=text, **result, cable_count=sum(c["qty"] for c in items),
                   sum_of_diameters_mm=round(sum_d, 1), total_area_mm2=round(area(items), 1),
                   cables=[{k: c[k] for k in ("label", "qty", "od_mm", "cores", "size_mm2", "control")} for c in items],
                   size_note="Size classes use conductor mm2: 4/0 AWG = 107.2, 250 kcmil = 126.7, 1000 kcmil = 507, "
                             "1/0 = 53.5 (a metric size between two classes is treated as the smaller AWG).",
                   warnings=warnings)
