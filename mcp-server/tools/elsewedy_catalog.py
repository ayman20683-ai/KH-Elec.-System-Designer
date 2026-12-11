"""Build kh_elec_mcp/data/cables.json from the Elsewedy Electric "Power Cables" catalogue.

Input: the catalogues converted to Markdown (tables as | rows |), e.g. power-cables-new.md,
and optionally the "Fire Cables" catalogue (converted by elsewedy_fire.py):
    python tools/elsewedy_catalog.py power-cables-new.md src/kh_elec_mcp/data/cables.json [--fire Fire_Cables_Catalogue.md]

Only rows with an Elsewedy product code are used; the overall diameter (second to last
column) and weight (last column) are taken as printed. Cable attributes come from the
product code, checked against the table headings:
    1st letter  C = copper, A = aluminium      2nd letter  P = PVC, X = XLPE insulation
    3rd char    voltage family (1 = 0.6/1 kV, A = 1.8/3, B = 3.6/6, 2 = 6/10, 3 = 8.7/15, 4 = 12/20, 5 = 18/30)
    T10n        n cores (T105 = 4 cores with reduced neutral)
    last group  U unarmoured, G/A steel tape (STA), W steel wire (SWA), B aluminium tape (ATA),
                X aluminium wire (AWA), Z unarmoured (1.8/3 kV multicore)
    CPD-*       450/750 V PVC building wires (S solid, T stranded, F flexible)
Overhead conductors, aerial bundled and high-voltage cables are not used for containment sizing.
"""

from __future__ import annotations

import json
import re
import sys
from datetime import date
from pathlib import Path

CODE = re.compile(r"^(?P<fam>[CA][PX][0-9A-Z])-(?P<t>T10[1-5])-(?P<arm>[UGWBXZA])(?P<n>\d{2})$")
WIRE = re.compile(r"^CPD-(?P<kind>[STF])001-U\d{2}$")
VOLTAGE = {"1": "0.6/1", "A": "1.8/3", "B": "3.6/6", "2": "6/10", "3": "8.7/15", "4": "12/20", "5": "18/30"}
ARMOUR = {"U": "", "Z": "", "G": "STA", "A": "STA", "W": "SWA", "B": "ATA", "X": "AWA"}
WIRE_KIND = {"S": "SOLID", "T": "", "F": "FLEX"}


def cells(line: str) -> list[str]:
    return [c.strip() for c in line.strip().strip("|").split("|")]


def number(text: str) -> float | None:
    m = re.search(r"\d+(?:\.\d+)?", text.replace(",", "."))
    return float(m.group(0)) if m else None


def sizes(text: str) -> tuple[float | None, float | None]:
    """'95 SM / 50 SM' -> (95, 50); '1.5 RM' -> (1.5, None)."""
    parts = [number(p) for p in text.split("/")]
    return (parts[0] if parts else None), (parts[1] if len(parts) > 1 else None)


def convert(md: str) -> tuple[list[dict], list[str]]:
    out: dict[str, dict] = {}
    problems: list[str] = []
    table: list[tuple[str, float, float]] = []  # (key, size, od) of the current table, for checks

    def check_table() -> None:
        for (k1, s1, d1), (k2, s2, d2) in zip(table, table[1:]):
            if k1.split("-")[:-1] == k2.split("-")[:-1] and s2 > s1 and d2 < d1 - 0.05:
                problems.append(f"OD goes down: {k1} {d1} mm -> {k2} {d2} mm (kept as printed)")
        table.clear()

    for line in md.splitlines():
        if not line.startswith("|"):
            if table:
                check_table()
            continue
        c = cells(line)
        if not c or not (CODE.match(c[0]) or WIRE.match(c[0])):
            continue
        product = c[0]
        size, neutral = sizes(c[1])
        od, weight = number(c[-2]), number(c[-1])
        if size is None or od is None or weight is None or not 1 <= od <= 200 or weight <= od:
            problems.append(f"{product}: unreadable row {c[1:]} (skipped)")
            continue
        if m := CODE.match(product):
            cond = "CU" if product[0] == "C" else "AL"
            ins = "PVC" if product[1] == "P" else "XLPE"
            volt = VOLTAGE.get(product[2])
            if volt is None:
                continue
            cores = int(m["t"][-1])
            cores = 4 if cores == 5 else cores
            arm = ARMOUR[m["arm"]]
            size_txt = f"{size:g}" + (f"/{neutral:g}" if neutral else "")
            code = "-".join(p for p in (cond, ins, arm, f"{cores}C", size_txt) if p)
            if volt != "0.6/1":
                code += f"-{volt}KV"
            construction = "/".join(p for p in ("Cu" if cond == "CU" else "Al", ins, arm, "PVC") if p)
            voltage = f"{volt} kV"
        else:
            kind = WIRE.match(product)["kind"]
            cores, neutral = 1, None
            code = "-".join(p for p in ("CU-PVC-1C", f"{size:g}", "750V", WIRE_KIND[kind]) if p)
            construction, voltage = "Cu/PVC building wire" + {"S": " (solid)", "T": "", "F": " (flexible)"}[kind], "450/750 V"
        key = code.upper()
        if key in out:
            if abs(out[key]["od_mm"] - od) > 0.05:
                problems.append(f"{code}: printed twice with different OD ({out[key]['od_mm']} / {od}); first kept")
            continue
        row = {"code": code, "cores": cores, "size_mm2": size, "od_mm": od, "type": "power",
               "catalog": "Elsewedy Power", "product_code": product, "construction": construction, "voltage": voltage, "weight_kg_km": weight}
        if neutral:
            row["neutral_mm2"] = neutral
        out[key] = row
        table.append((product, size, od))
    check_table()
    return list(out.values()), problems


# Kept from the earlier sample catalog: the power catalogue has no control / data cables.
NON_POWER = [
    {"code": "FR-2C-1.5-SIG", "cores": 2, "size_mm2": 1.5, "od_mm": 8.0, "type": "signal", "approximate": True},
    {"code": "CAT6-UTP", "cores": 8, "size_mm2": 0.2, "od_mm": 6.2, "type": "signal", "approximate": True},
]


def main() -> None:
    args = sys.argv[1:]
    fire = None
    if "--fire" in args:
        i = args.index("--fire")
        fire = Path(args[i + 1])
        del args[i:i + 2]
    src, dst = Path(args[0]), Path(args[1])
    cables, problems = convert(src.read_text("utf-8", errors="replace"))
    order = {"0.6/1 kV": 0, "450/750 V": 1}
    cables.sort(key=lambda c: (order.get(c["voltage"], 2), c["voltage"], not c["construction"].startswith("Cu"),
                               c["construction"], c["cores"], c["size_mm2"]))
    names = "'Power Cables'"
    if fire:
        sys.path.insert(0, str(Path(__file__).parent))
        import elsewedy_fire

        fire_cables, fire_problems = elsewedy_fire.convert(fire.read_text("utf-8", errors="replace"))
        known = {c["code"].upper() for c in cables}
        for c in fire_cables:
            c["catalog"] = "Elsewedy Fire"
        cables += [c for c in fire_cables if c["code"].upper() not in known]
        problems += fire_problems
        names = "'Power Cables' and 'Fire Cables'"
    data = {
        "_note": f"Overall diameters and weights from the Elsewedy Electric {names} catalogues (approximate values "
                 "subject to manufacturing tolerance, as stated there). Entries marked approximate=true "
                 "are NOT from a catalogue: replace them with your supplier's values.",
        "source": "Elsewedy Electric " + names.replace("'", "") + " catalogues",
        "imported": date.today().isoformat(),
        "cables": cables + [c for c in NON_POWER if c["code"].upper() not in {x["code"].upper() for x in cables}],
    }
    for c in data["cables"]:
        for k in ("size_mm2", "od_mm", "weight_kg_km", "neutral_mm2"):
            if isinstance(c.get(k), float) and c[k].is_integer():
                c[k] = int(c[k])
    # one cable per line: small file, readable diffs
    rows = ",\n".join("  " + json.dumps(c, ensure_ascii=False) for c in data["cables"])
    head = json.dumps({k: v for k, v in data.items() if k != "cables"}, ensure_ascii=False, indent=1)[:-2]
    dst.write_text(head + ',\n "cables": [\n' + rows + "\n ]\n}\n", "utf-8")
    print(f"{len(cables)} catalogue cables -> {dst}")
    for p in problems:
        print("  !", p)


if __name__ == "__main__":
    main()
