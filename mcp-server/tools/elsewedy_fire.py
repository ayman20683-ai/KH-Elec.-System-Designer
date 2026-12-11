"""Elsewedy Electric "Fire Cables" catalogue -> cable rows for kh_elec_mcp/data/cables.json.

Used by elsewedy_catalog.py; can also be run alone to check a conversion:
    python tools/elsewedy_fire.py Fire_Cables_Catalogue.md [second_ocr_copy.md]

Overall diameter and weight are the last two columns of every table, taken as printed.
The table families (from the catalogue headings) are identified by product code:

  FA009001-006   fire alarm, stranded Cu/PVC/PVC, unscreened, 500 V, BS EN 50288-7
  FA002001-006   fire alarm, stranded Cu/PVC/OS/PVC (collective screen)
  FA009007-012   fire alarm, solid conductor          FA0090013-018  flexible conductor
  MOD-T001-*     single core Cu/MICA/LS0H 450/750 V (Fire Guard 100, BS 6387)
  MX1-TL01-U/X   single core Cu/MICA/XLPE/LS0H, unarmoured / AWA, 0.6/1 kV
  CB1|MX1-TL0n-U multi core Cu/MICA/XLPE/LS0H 0.6/1 kV, n cores   (-W = SWA)
  MX1-TL0n-W..-F120 / -F2   Cu/MICA/XLPE/SWA/LS0H to BS 7846 F120 / F2
  MX1-TLA5       5 cores (not stated in the tables: from the code and the weight, about 5/4 of TL04)
  FR064012-033   multi core Cu/MICA/XLPE/OS/LS0H 0.6/1 kV     FR069012-033 same, SWA armoured
  FR064034-051   multi pair Cu/MICA/OS/LS0H 500 V             FR069034-050 same, SWA armoured
  FR064052-068   multi triple Cu/MICA/XLPE/OS/LS0H 500 V      FR069051-066 same, SWA armoured
In the FA/FR tables the cross section is printed once per group (merged cell); it is filled
to the whole group, a group starting again whenever the core / pair count goes down.
"""

from __future__ import annotations

import re
import sys
from pathlib import Path

FA = re.compile(r"^FA00(?P<fam>[29])0*(?P<n>\d{1,2})$")
FR = re.compile(r"^FR06(?P<fam>[49])0(?P<n>\d{2})$")
MOD = re.compile(r"^MOD-T001-U\d{2}-00-00$")
MX = re.compile(r"^(?:CB1|MX1)-TL(?P<c>0[1-5]|A5)-(?P<arm>[UWX])\d{2}(?:-00-00-(?P<cls>F120|F2))?$")


def cells(line: str) -> list[str]:
    return [c.strip() for c in line.strip().strip("|").split("|")]


def number(text: str) -> float | None:
    m = re.search(r"\d+(?:\.\d+)?", text.replace(",", "."))
    return float(m.group(0)) if m else None


def fa_kind(fam: str, n: int) -> tuple[str, str]:
    """(code suffix, construction) of a fire alarm cable."""
    if fam == "2":
        return "OS", "Cu/PVC/OS/PVC fire alarm cable, stranded, collective screen"
    if n <= 6:
        return "", "Cu/PVC/PVC fire alarm cable, stranded"
    if n <= 12:
        return "SOLID", "Cu/PVC/PVC fire alarm cable, solid conductor"
    return "FLEX", "Cu/PVC/PVC fire alarm cable, flexible conductor"


def fr_kind(fam: str, n: int) -> tuple[str, int, str, str]:
    """(group, multiplier, construction, voltage) of an FR06x cable; group C = cores, P = pairs, T = triples."""
    arm = fam == "9"
    if n <= 33:
        return "C", 1, "Cu/MICA/XLPE/OS/" + ("SWA/" if arm else "") + "LS0H", "0.6/1 kV"
    if n <= (51 if fam == "4" else 50):
        return "P", 2, "Cu/MICA/OS/" + ("SWA/" if arm else "") + "LS0H multi pair", "500 V"
    return "T", 3, "Cu/MICA/XLPE/OS/" + ("SWA/" if arm else "") + "LS0H multi triple", "500 V"


def convert(md: str) -> tuple[list[dict], list[str]]:
    rows: dict[str, dict] = {}
    problems: list[str] = []
    group: list[dict] = []  # FA/FR rows waiting for their merged cross-section cell
    last: tuple[str, int] | None = None

    def close_group() -> None:
        size = next((g["_size"] for g in group if g["_size"]), None)
        for g in group:
            if size is None:
                problems.append(f"{g['product_code']}: no cross section in its group (skipped)")
                rows.pop(g["product_code"], None)
            else:
                g["size_mm2"] = size
        group.clear()

    for line in md.splitlines():
        if not line.startswith("|"):
            continue
        c = cells(line)
        product = c[0]
        if not (FA.match(product) or FR.match(product) or MOD.match(product) or MX.match(product)):
            continue
        if product in rows:
            continue  # printed again (two-page spreads, repeated tables): first kept
        od, weight = number(c[-2]), number(c[-1])
        if od is None or weight is None or not 1 <= od <= 200 or weight <= od:
            problems.append(f"{product}: unreadable row {c[1:]} (skipped)")
            continue
        row: dict = {"product_code": product, "od_mm": od, "weight_kg_km": weight}

        if m := (FA.match(product) or FR.match(product)):
            fam, n = m["fam"], int(m["n"])
            count = int(number(c[1]) or 0)
            raw = c[2].replace(" ", "")
            size = number(raw) if raw and raw != "." else None
            if size and size >= 50:  # OCR lost the decimal point: "100" / "150" -> 1.00 / 1.50
                size /= 100
            prefix = product[:5]
            if last is None or last[0] != prefix or count <= last[1] or (size and any(g["_size"] for g in group)):
                close_group()
            last = (prefix, count)
            row["_size"] = size
            if product.startswith("FA"):
                suffix, construction = fa_kind(fam, n)
                row.update(cores=count, type="signal", construction=construction, voltage="500 V",
                           _code=lambda s, k=count, x=suffix: "-".join(p for p in ("FA-CU-PVC", f"{k}C", f"{s:g}", x) if p))
            else:
                grp, mult, construction, voltage = fr_kind(fam, n)
                tag = construction.split(" ")[0].replace("Cu/", "CU-").replace("/", "-")
                row.update(cores=count * mult, type="power" if grp == "C" else "signal",
                           construction=construction, voltage=voltage,
                           _code=lambda s, k=count, g=grp, t=tag: f"FR-{t}-{k}{g}-{s:g}")
                if grp != "C":
                    row["pairs" if grp == "P" else "triples"] = count
            group.append(row)
        else:
            size = number(c[1])
            if size is None:
                problems.append(f"{product}: no cross section (skipped)")
                continue
            row["size_mm2"] = size
            if MOD.match(product):
                cores, construction, voltage, cls = 1, "Cu/MICA/LS0H", "450/750 V", ""
            else:
                m = MX.match(product)
                cores = 5 if m["c"] == "A5" else int(m["c"])
                arm = {"U": "", "W": "SWA", "X": "AWA"}[m["arm"]]
                construction = "/".join(p for p in ("Cu/MICA/XLPE", arm, "LS0H") if p)
                voltage, cls = "0.6/1 kV", m["cls"] or ""
                if cls:
                    construction += f" (BS 7846 {cls})"
            tag = construction.split(" ")[0].replace("Cu/", "CU-").replace("/", "-")
            row.update(cores=cores, type="power", construction=construction, voltage=voltage,
                       _code=lambda s, k=cores, t=tag, x=cls: "-".join(p for p in ("FR", t, f"{k}C", f"{s:g}", x) if p))
        rows[product] = row
    close_group()

    out: dict[str, dict] = {}
    for r in rows.values():
        code = r.pop("_code")(r["size_mm2"])
        r.pop("_size", None)
        if code.upper() in out:
            problems.append(f"{code}: two product codes ({out[code.upper()]['product_code']}, {r['product_code']}); first kept")
            continue
        out[code.upper()] = {"code": code, "cores": r.pop("cores"), "size_mm2": r.pop("size_mm2"),
                             "od_mm": r.pop("od_mm"), "type": r.pop("type"), **r}
    cables = list(out.values())
    for a, b in zip(cables, cables[1:]):
        same = a["construction"] == b["construction"] and a["cores"] == b["cores"]
        if same and b["size_mm2"] > a["size_mm2"] and b["od_mm"] < a["od_mm"] - 0.05:
            problems.append(f"OD goes down: {a['code']} {a['od_mm']} -> {b['code']} {b['od_mm']} (kept as printed)")
    return cables, problems


def main() -> None:
    first, problems = convert(Path(sys.argv[1]).read_text("utf-8", errors="replace"))
    print(f"{len(first)} fire cables")
    for p in problems:
        print("  !", p)
    if len(sys.argv) > 2:  # second OCR copy of the same catalogue: report every disagreement
        other = {c["product_code"]: c for c in convert(Path(sys.argv[2]).read_text("utf-8", errors="replace"))[0]}
        for c in first:
            o = other.get(c["product_code"])
            if o is None:
                print("  only in first:", c["product_code"])
            elif any(o[k] != c[k] for k in ("code", "od_mm", "weight_kg_km", "size_mm2", "cores")):
                print("  differs:", c["product_code"], {k: (c[k], o[k]) for k in ("code", "od_mm", "weight_kg_km") if o[k] != c[k]})
        for p in other.keys() - {c["product_code"] for c in first}:
            print("  only in second:", p)


if __name__ == "__main__":
    main()
