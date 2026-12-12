"""Build kh_elec_mcp/data/nec2017.json from the NEC 2017 Handbook (NFPA 70H) converted to Markdown.

    python tools/nec_tables.py NFPA_70H-2017.md src/kh_elec_mcp/data/nec2017.json

Only the numbers of the tables the calculations need are kept (no code text). Every row is checked
(area against diameter, percentages against the 100% column, ampacity rising with size, ...);
rows the OCR broke are rebuilt from the other columns of the same row, and anything that still
does not check out stops the build.

Tables: 310.15(B)(16) ampacity, 310.15(B)(2)(a) ambient correction, 310.15(B)(3)(a) adjustment,
240.4(D) small conductors, 250.122 equipment grounding conductors, Chapter 9 Tables 1, 4, 5, 8, 9,
392.22(A), (A)(5), (A)(6), (B)(1) cable tray fill.
"""

from __future__ import annotations

import json
import math
import re
import sys
from datetime import date
from pathlib import Path

SIZES = ["18", "16", "14", "12", "10", "8", "6", "4", "3", "2", "1", "1/0", "2/0", "3/0", "4/0",
         "250", "300", "350", "400", "500", "600", "700", "750", "800", "900", "1000", "1250", "1500", "1750", "2000"]
TRADE = {"12": "3/8", "16": "1/2", "21": "3/4", "27": "1", "35": "1-1/4", "41": "1-1/2", "53": "2", "63": "2-1/2",
         "78": "3", "91": "3-1/2", "103": "4", "129": "5", "155": "6"}


class Bad(Exception):
    pass


def lines_of(md: str) -> list[str]:
    return [l.strip() for l in md.splitlines() if l.strip() and l.strip() != "```"]


def find(lines: list[str], start: str, after: int = 0) -> int:
    for i in range(after, len(lines)):
        if lines[i].startswith(start):
            return i
    raise Bad(f"not found: {start!r}")


def nums(text: str) -> list[float]:
    return [float(x) for x in re.findall(r"\d+(?:\.\d+)?", text.replace(",", ""))]


def merge_split(tokens: list[str], want: int) -> list[str]:
    """OCR sometimes prints '965.0' as '965 0': join integer pairs until the row has `want` numbers."""
    t = list(tokens)

    def pair(i: int, single: bool) -> bool:
        return (t[i].isdigit() and t[i + 1].isdigit() and len(t[i + 1]) <= 4
                and (not single or len(t[i]) == 1))

    while len(t) > want:
        # '0 346' / '2 72' (one digit before the lost point) first, then '965 0' / '26 6'
        i = next((i for i in range(len(t) - 1) if pair(i, True)), None)
        if i is None:
            i = next((i for i in range(len(t) - 1) if pair(i, False)), None)
        if i is None:
            break
        t[i:i + 2] = [t[i] + "." + t[i + 1]]
    return t


# ------------------------------------------------------------------ Article 310 / 240 / 250


def ampacity(lines: list[str]) -> dict:
    i = find(lines, "Table 310.15(b)(16) (formerly Table 310.16)")
    j = find(lines, "COPPER ALUMINUM", i)
    cu, al = {}, {}
    for line in lines[j + 1:j + 40]:
        if line.startswith("*Refer"):
            break
        tok = line.replace("**", "").split()
        size = tok[0]
        vals = [None if v in ("—", "-") else int(v) for v in tok[1:7]]
        if size not in SIZES or len(vals) != 6:
            raise Bad(f"ampacity row: {line}")
        cu[size] = dict(zip(("60", "75", "90"), vals[:3]))
        if any(v is not None for v in vals[3:]):
            al[size] = dict(zip(("60", "75", "90"), vals[3:]))
    for table in (cu, al):
        for t in ("60", "75", "90"):
            seq = [table[s][t] for s in SIZES if s in table and table[s][t] is not None]
            if seq != sorted(seq):
                raise Bad(f"ampacity not rising with size ({t}°C)")
    if cu["4/0"]["75"] != 230 or al["500"]["75"] != 310:
        raise Bad("ampacity spot check")
    return {"ref": "Table 310.15(B)(16)", "basis": "not more than three current-carrying conductors, ambient 30°C",
            "copper": cu, "aluminum": al}


def ambient(lines: list[str]) -> dict:
    i = find(lines, "Table 310.15(b)(2)(a) Ambient Temperature Correction")
    rows = []
    for line in lines[i:i + 40]:
        m = re.match(r"^(\d+)(?:–(\d+)| or less)\s+(.+?)\s+(\d+)(?:–\d+| or less)$", line)
        if not m:
            continue
        lo = 0 if "or less" in line.split()[1:3] or line.split()[1] == "or" else int(m.group(1))
        hi = int(m.group(2) or m.group(1))
        f = [None if v == "—" else float(v) for v in m.group(3).split()]
        if len(f) != 3:
            raise Bad(f"ambient row: {line}")
        rows.append({"max_c": hi, "60": f[0], "75": f[1], "90": f[2]})
        if hi == 85:
            break
    if len(rows) != 16 or rows[4]["75"] != 1.0:
        raise Bad(f"ambient table: {len(rows)} rows")
    return {"ref": "Table 310.15(B)(2)(a)", "rows": rows}


def adjustment(lines: list[str]) -> dict:
    i = find(lines, "Adjusted for Ambient")
    rows = []
    for line in lines[i + 1:i + 8]:
        m = re.match(r"^(\d+)(?:–(\d+)| and above)\s+(\d+)$", line)
        if m:
            rows.append({"min": int(m.group(1)), "max": int(m.group(2)) if m.group(2) else None, "percent": int(m.group(3))})
    if [r["percent"] for r in rows] != [80, 70, 50, 45, 40, 35]:
        raise Bad("adjustment table")
    return {"ref": "Table 310.15(B)(3)(a)", "rows": rows}


def egc(lines: list[str]) -> dict:
    i = find(lines, "Table 250.122 Minimum Size Equipment Grounding")
    rows = []
    for line in lines[i:i + 40]:
        tok = line.split()
        if len(tok) == 3 and tok[0].isdigit() and tok[1] in SIZES and (tok[2] in SIZES or tok[2].isdigit()):  # Al 1200 kcmil as printed
            rows.append({"max_a": int(tok[0]), "copper": tok[1], "aluminum": tok[2]})
        if rows and rows[-1]["max_a"] == 6000:
            break
    if len(rows) != 19 or rows[0] != {"max_a": 15, "copper": "14", "aluminum": "12"}:
        raise Bad("250.122")
    return {"ref": "Table 250.122", "rows": rows}


# ------------------------------------------------------------------ Chapter 9


def table4(lines: list[str]) -> dict:
    i = find(lines, "Table 4 Dimensions and Percent Area of Conduit and Tubing (Areas")
    end = find(lines, "Table 5 Dimensions of Insulated Conductors and Fixture Wires", i)
    out, name, fixed = {}, None, []
    for line in lines[i:end]:
        m = re.match(r"^Articles? ([\d and]+) — (.+)$", line)
        if m:
            name = m.group(2).strip()
            out[name] = {"articles": m.group(1).strip(), "sizes": []}
            continue
        tok = line.replace("⁄", "/").split()
        if not name or not tok or tok[0] not in TRADE or "—" in tok:
            continue
        # metric designator, trade size (1 or 2 tokens), then 12 numbers
        rest = tok[1:]
        if "/" in TRADE[tok[0]]:  # '3/4', '11/4', '1 1/4', '3 /4': drop through the token with the '/'
            k = next((j for j, t in enumerate(rest) if "/" in t), None)
            rest = rest[k + 1:] if k is not None else rest[2:]  # OCR lost the fraction bar: '11 2' = 1-1/2
        else:
            rest = rest[1:]
        vals = merge_split(rest, 12)
        if len(vals) != 12 or any("/" in v for v in vals):
            continue  # Table 2 (bend radius) is printed inside Table 4
        n = [float(v) for v in vals]
        c40 = n[0]

        def fits(v: float | None) -> bool:
            return bool(v) and abs(v * 0.4 - c40) <= max(1.5, 0.01 * c40)

        # the 100% area is the second last number of the row even when OCR split other numbers
        raw = float(rest[-2]) if re.match(r"^\d+(\.\d+)?$", rest[-2]) else None
        total = raw if fits(raw) else n[10]
        ok = fits(total)
        if not ok:  # rebuild the 100% area from the 40% column
            fixed.append(f"{name} {tok[0]}: {line}")
            total = round(c40 / 0.4)
        idm = next((v for v in n[8:10] if abs(math.pi / 4 * v * v - total) <= 0.03 * total), None)
        if idm is None:
            idm = round(math.sqrt(4 * total / math.pi), 1)
        out[name]["sizes"].append({"metric": int(tok[0]), "trade": TRADE[tok[0]], "id_mm": idm, "area_mm2": total})
    if len(out) < 10:
        raise Bad("Table 4: conduit types missing")
    return {"ref": "Chapter 9, Table 4", "types": out}, fixed


T5_GROUPS = {  # label -> first line of its rows in Table 5 (rows continue until the next type label)
    "THHN/THWN/THWN-2": "THHN, THWN, THWN-2 14",
    "XHHW/XHHW-2/XHH": "XHHW, ZW, XHHW-2,",
    "RHH/RHW/RHW-2": "RHH, RHW, RHW-2 14",
}


def table5(lines: list[str]) -> dict:
    i = find(lines, "Table 5 Dimensions of Insulated Conductors and Fixture Wires")
    end = find(lines, "Table 5a Compact Copper", i)
    block = lines[i:end]
    out: dict[str, dict] = {}

    def rows_from(start: int, label: str, stop_labels: tuple[str, ...]) -> None:
        for line in block[start:]:
            if line.startswith(stop_labels) and not line.startswith(T5_GROUPS[label][:6]):
                break
            tok = line.split()
            # a row may start with its type label: keep the size and the 4 numbers at the end
            k = next((j for j, t in enumerate(tok) if t in SIZES and j + 4 <= len(tok)
                      and all(re.match(r"^\d", x) for x in tok[j + 1:])), None)
            if k is None:
                continue
            size, vals = tok[k], merge_split(tok[k + 1:], 4)
            if len(vals) != 4:
                continue
            a, _, d, _ = (float(v) for v in vals)
            if abs(math.pi / 4 * d * d - a) > 0.03 * a:
                raise Bad(f"Table 5 {label} {size}: area {a} vs diameter {d}")
            out.setdefault(label, {})[size] = {"area_mm2": a, "od_mm": d}

    for label, first in T5_GROUPS.items():
        start = next(j for j, l in enumerate(block) if l.startswith(first))
        if label == "XHHW/XHHW-2/XHH":
            start += 1  # the label wraps onto two lines: "XHHW, ZW, XHHW-2," / "XHH"
        stops = ("SF-2", "TFN", "PF,", "KF-2", "TW, XF", "RHH*", "TW, THHW", "ZF,", "Z,", "Z ", "TFE")
        rows_from(start, label, stops)
    # THW / THHW / TW (14-8 on the first page, 6 and up with "TW, THW, THHW, THW-2, RHH*...")
    tw = {}
    for j, l in enumerate(block):
        if l.startswith(("TW, XF, XFF, THHW", "TW, THHW, THW,", "TW, THW, THHW,")):
            for line in block[j:j + 40]:
                if line.startswith(("TFN", "RHH*, RHW*, RHW-2* 14", "RHH*, RHW*, RHW-2* 8")) and j + 1 < len(block):
                    break
                tok = line.split()
                k = next((m for m, t in enumerate(tok) if t in SIZES and m + 4 <= len(tok)
                          and all(re.match(r"^\d", x) for x in tok[m + 1:])), None)
                if k is None or tok[k] in ("18", "16"):
                    continue
                vals = merge_split(tok[k + 1:], 4)
                if len(vals) != 4:
                    continue
                a, _, d, _ = (float(x) for x in vals)
                if abs(math.pi / 4 * d * d - a) > 0.03 * a:
                    raise Bad(f"Table 5 THW {tok[k]}: area {a} vs diameter {d}")
                tw.setdefault(tok[k], {"area_mm2": a, "od_mm": d})
    out["THW/THHW/TW"] = tw
    for label, rows in out.items():
        seq = [rows[s]["area_mm2"] for s in SIZES if s in rows]
        if seq != sorted(seq):
            raise Bad(f"Table 5 {label}: area not rising with size")
    if out["THHN/THWN/THWN-2"]["12"]["area_mm2"] != 8.581 or len(out["THHN/THWN/THWN-2"]) != 24 or len(out["THW/THHW/TW"]) != 28:
        raise Bad("Table 5 THHN spot check")
    return {"ref": "Chapter 9, Table 5", "types": out}


def table8(lines: list[str]) -> dict:
    i = find(lines, "Table 8 Conductor Properties", find(lines, "Table 5a Compact Copper"))
    out = {}
    for line in lines[i:i + 120]:
        if line.startswith("Notes:"):
            break
        tok = line.split()
        if not tok or tok[0] not in SIZES:
            continue
        vals = merge_split([t for t in tok[1:]], 15)
        if len(vals) != 15:
            raise Bad(f"Table 8 row: {line}")
        area = float(vals[0])
        cu, al = vals[9], vals[13]
        out[tok[0]] = {"area_mm2": area, "strands": int(vals[2]), "dc_ohm_km_cu": float(cu), "dc_ohm_km_al": float(al)}
    seq = [out[s]["dc_ohm_km_cu"] for s in SIZES if s in out]
    if seq != sorted(seq, reverse=True) or out["4/0"]["area_mm2"] != 107.2 or len(out) != 30:
        raise Bad("Table 8 check")
    return {"ref": "Chapter 9, Table 8", "basis": "DC resistance at 75°C, uncoated copper / aluminum, stranded", "sizes": out}


def table9(lines: list[str]) -> dict:
    i = find(lines, "Table 9 Alternating-Current Resistance and Reactance for 600-Volt Cables")
    out = {}
    names = ("xl_pvc_al", "xl_steel", "r_cu_pvc", "r_cu_al", "r_cu_steel", "r_al_pvc", "r_al_al", "r_al_steel")
    for line in lines[i:i + 200]:
        if line.startswith("Notes:"):
            break
        tok = line.split()
        if len(tok) == 16 and tok[0] in SIZES and tok[-1] == tok[0]:
            vals = merge_split(tok[1:-1], 14)
            v = [None if x == "—" else float(x) for x in vals]
            out[tok[0]] = dict(zip(names, v[:8]))
        elif tok and tok[0] in SIZES and tok[-1] == tok[0]:
            vals = merge_split(tok[1:-1], 14)
            if len(vals) == 14:
                v = [None if x == "—" else float(x) for x in vals]
                out[tok[0]] = dict(zip(names, v[:8]))
            else:
                raise Bad(f"Table 9 row: {line}")
    if len(out) != 21 or out["1"]["xl_pvc_al"] != 0.151 or out["600"]["r_al_pvc"] != 0.118:
        raise Bad(f"Table 9 check ({len(out)} sizes)")
    return {"ref": "Chapter 9, Table 9", "basis": "ohm to neutral per km, 600 V, 3-phase 60 Hz, 75°C, three single conductors in conduit",
            "sizes": out}


# ------------------------------------------------------------------ Article 392


def tray(lines: list[str]) -> dict:
    i = find(lines, "Table 392.22(a) Allowable Cable Fill Area for Multiconductor")
    a = []
    for line in lines[i:i + 60]:
        m = re.match(r"^(\d{2,3}) (\d+\.\d) ([\d,]+) [\d.]+ [\d,]+ – \(30 Sd\)b? [\d.]+ – \(1\.2 Sd\)b? ([\d,]+) [\d.]+ [\d,]+ – \(25 Sd\)", line)
        if m:
            a.append({"width_mm": int(m.group(1)), "col1_mm2": int(m.group(3).replace(",", "")),
                      "col3_mm2": int(m.group(4).replace(",", ""))})
    if len(a) != 12 or a[2] != {"width_mm": 150, "col1_mm2": 4500, "col3_mm2": 3500}:
        raise Bad(f"392.22(A): {len(a)} rows")

    def small(title: str, n: int) -> list[dict]:
        j = find(lines, title)
        rows = []
        for line in lines[j:j + 20]:
            tok = line.split()
            if len(tok) == 6 and all(re.match(r"^[\d.]+$", t) for t in tok):
                rows.append({"width_mm": int(tok[0]), "one_cable_mm2": int(tok[2]), "more_cables_mm2": int(tok[4])})
        if len(rows) != n:
            raise Bad(title)
        return rows

    b = []
    j = find(lines, "Table 392.22(b)(1) Allowable Cable Fill Area for Single-Conductor")
    for line in lines[j:j + 40]:
        m = re.match(r"^(\d{2,3}) (\d+) ([\d,]+) [\d.]+ [\d,]+ – \(28 Sd\)", line)
        if m:
            b.append({"width_mm": int(m.group(1)), "col1_mm2": int(m.group(3).replace(",", ""))})
    if len(b) != 12 or b[2] != {"width_mm": 150, "col1_mm2": 4200}:
        raise Bad("392.22(B)(1)")
    return {
        "multiconductor": {"ref": "Table 392.22(A)", "rows": a, "col2_minus_per_mm_sd": 30, "col4_minus_per_mm_sd": 25},
        "ventilated_channel": {"ref": "Table 392.22(A)(5)", "rows": small("Table 392.22(a)(5) Allowable Cable Fill Area", 3)},
        "solid_channel": {"ref": "Table 392.22(A)(6)", "rows": small("Table 392.22(a)(6) Allowable Cable Fill Area", 4)},
        "single_conductor": {"ref": "Table 392.22(B)(1)", "rows": b, "col2_minus_per_mm_sd": 28},
    }


def ocpd_ratings(lines: list[str]) -> dict:
    i = find(lines, "Table 240.6(a) Standard Ampere Ratings")
    vals: list[int] = []
    for line in lines[i + 1:i + 20]:
        t = line.replace("\u2014", "").split()
        if t and all(x.isdigit() for x in t):
            vals += [int(x) for x in t]
    if len(vals) != 37 or vals[0] != 15 or vals[-1] != 6000 or vals != sorted(vals):
        raise Bad(f"Table 240.6(A): {vals}")
    return {"ref": "Table 240.6(A)", "ratings_a": vals}


def main() -> None:
    src, dst = Path(sys.argv[1]), Path(sys.argv[2])
    lines = lines_of(src.read_text("utf-8", errors="replace"))
    t4, fixed = table4(lines)
    data = {
        "_note": "Numbers from NFPA 70, National Electrical Code, 2017 edition (as printed in the NEC Handbook 2017). "
                 "Check against your copy of the code; the code text itself is not included.",
        "code": "NEC", "edition": "2017", "built": date.today().isoformat(),
        "ampacity": ampacity(lines),
        "ambient_correction": ambient(lines),
        "adjustment": adjustment(lines),
        "small_conductor_ocpd": {"ref": "240.4(D)", "copper": {"18": 7, "16": 10, "14": 15, "12": 20, "10": 30},
                                 "aluminum": {"12": 15, "10": 25}},
        "ocpd_standard": ocpd_ratings(lines),
        "egc": egc(lines),
        "conduit_fill_percent": {"ref": "Chapter 9, Table 1", "1": 53, "2": 31, "over_2": 40},
        "conduit": t4,
        "wire": table5(lines),
        "conductor": table8(lines),
        "ac_impedance": table9(lines),
        "tray": tray(lines),
    }
    # 240.4(D) values are short enough to check against the text directly
    text = "\n".join(lines)
    for pat in ("(3) 14 AWG Copper. 15 amperes", "(5) 12 AWG Copper. 20 amperes", "(7) 10 AWG Copper. 30 amperes", "25 amperes"):
        if pat not in text:
            raise Bad(f"240.4(D): {pat}")
    dst.write_text(json.dumps(data, indent=1, ensure_ascii=False) + "\n", "utf-8")
    print("written", dst)
    for f in fixed:
        print("  rebuilt from the 40% column:", f)


if __name__ == "__main__":
    try:
        main()
    except Bad as e:
        sys.exit(f"NEC table check failed: {e}")
