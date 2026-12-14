"""Write src/kh_elec_mcp/data/support_families.json: the 57 KH MEP support families (the user's
"KH MEP Supports - Family Reference Library": 48 support configurations + 9 structural fixings).

Run: python tools/support_families.py  (then the tests check every recipe at its default values)

Geometry is schematic, like the reference library: steel sections, rods, clamps and fixings at typical
sizes (41x41 strut channel, M10 rod, 5 mm clamp band). The sizes that follow the run (width, height,
service OD) and the lengths found on site (rod, leg, arm, brace) are parameters; hardware sizes are fixed.

Conventions (the Revit add-in places families this way):
  X across the run, Y along the run, Z up; lengths in mm.
  ceiling / floor supports: origin at the centre of the underside of the run
  ring clamps: origin at the bottom of the pipe / conduit / round duct
  wall supports: origin at the wall face, top of the arm
  risers: origin on the axis of the vertical run, at the bottom of the lower clamp
  fixings: origin at the structure surface
  bracing: origin at the attachment point on the support
"""

from __future__ import annotations

import json
import sys
from pathlib import Path

W, H, D, L = "KH Width", "KH Height", "KH Service OD", "KH Rod Length"
G, A, WD, S = "KH Leg Height", "KH Arm Length", "KH Wall Distance", "KH Tier Spacing"
BS, LG, BL, C = "KH Bracket Spacing", "KH Length", "KH Brace Length", "KH Clamp Size"
SL, FT, PS, PH = "KH Stiffener Length", "KH Flange Thickness", "KH Plate Size", "KH Post Height"

CLAMP_LISTS = {
    # steel pipe OD (EN 10255 / ISO 4200 DN15 ... DN600)
    "pipe": [21.3, 26.9, 33.7, 42.4, 48.3, 60.3, 76.1, 88.9, 114.3, 139.7, 168.3, 219.1, 273, 323.9, 355.6,
             406.4, 457, 508, 610],
    # metric conduit OD
    "conduit": [16, 20, 25, 32, 40, 50, 63, 75, 90, 110],
    # round duct diameters
    "duct": [100, 125, 150, 160, 200, 250, 300, 315, 355, 400, 450, 500, 560, 630, 710, 800, 900, 1000, 1250],
}


# ------------------------------------------------------------------ helpers

def mm(v: float) -> str:
    return f"{v:g}"


def half(p: str, off: float = 0) -> str:
    s = f"{p} / 2"
    if off > 0:
        s += f" + {off:g} mm"
    elif off < 0:
        s += f" - {-off:g} mm"
    return s


def plus(p: str, off: float) -> str:
    return p if off == 0 else f"{p} + {off:g} mm" if off > 0 else f"{p} - {-off:g} mm"


def neg(s: str) -> str:
    s = s.strip()
    try:
        return mm(-float(s))
    except ValueError:
        return f"-({s})"


def box(x, y, z, mat="steel"):
    return {"shape": "box", "x": list(x), "y": list(y), "z": list(z), "mat": mat}


def rod(x="0", y="0", z=("0", L), d=10, mat="steel"):
    """A round threaded rod: centre (x, y), from z[0] up to z[1]."""
    return {"shape": "rod", "x": x, "y": y, "z": list(z), "d": d, "mat": mat}


def mx(part):
    """Mirror across the YZ plane (x -> -x)."""
    q = dict(part)
    q["x"] = neg(part["x"]) if part["shape"] == "rod" else [neg(part["x"][1]), neg(part["x"][0])]
    return q


def my(part):
    q = dict(part)
    q["y"] = neg(part["y"]) if part["shape"] == "rod" else [neg(part["y"][1]), neg(part["y"][0])]
    return q


def both_x(part):
    return [part, mx(part)]


def four(part):
    return [part, mx(part), my(part), mx(my(part))]


def sym(v: float):
    return [mm(-v), mm(v)]


def ring(part="full", t=5, y=(-15, 15), mat="steel", gap=0, z0=0):
    return {"shape": "ring", "axis": "y", "part": part, "t": t, "gap": gap, "z0": z0,
            "y": [mm(y[0]), mm(y[1])], "mat": mat}


def ring_z(z, t=6, b_mat="steel"):
    return {"shape": "ring", "axis": "z", "part": "full", "t": t, "gap": 0, "z": list(z), "mat": b_mat}


def strut(p0, p1, a, y, mat="steel"):
    return {"shape": "strut", "pts": [list(p0), list(p1)], "a": a, "y": list(y), "mat": mat}


def brace(direction, a, s, mat="steel", origin=(0, 0, 0)):
    return {"shape": "brace", "origin": list(origin), "dir": list(direction), "a": a, "s": list(s), "mat": mat}


# ------------------------------------------------------------------ assemblies

def trapeze_bar(w=W, ext=100, sec=41):
    return box([neg(half(w, ext)), half(w, ext)], sym(sec / 2), [mm(-sec), "0"])


def hanger_rods(w=W, rc=50, bottom=-49, top=L):
    r = rod(half(w, rc), "0", [mm(bottom), top])
    nut = box([half(w, rc - 12), half(w, rc + 12)], sym(12), [mm(bottom), mm(bottom + 8)], "fixing")
    return both_x(r) + both_x(nut)


def trapeze(w=W):
    return [trapeze_bar(w)] + hanger_rods(w)


def tier_bar(w=W, z=S):
    return box([neg(half(w, 100)), half(w, 100)], sym(20.5), [f"{z} - 41 mm", z])


def floor_frame(w=W, leg=50, ext=100, sec=41, tiers=()):
    parts = [box([neg(half(w, ext)), half(w, ext)], sym(sec / 2), [mm(-sec), "0"])]
    top = mm(-sec)
    for z in tiers:
        parts.append(box([neg(half(w, ext)), half(w, ext)], sym(sec / 2), [f"{z} - {sec:g} mm", z]))
        top = z
    parts += both_x(box([half(w, leg - sec / 2), half(w, leg + sec / 2)], sym(sec / 2), [neg(G), top]))
    parts += both_x(box([half(w, leg - 50), half(w, leg + 50)], sym(50), [neg(G), neg(plus(G, -10))], "fixing"))
    return parts


def cantilever(y=(-20.5, 20.5)):
    return [
        box(["0", "10"], [mm(y[0] - 30), mm(y[1] + 30)], ["-180", "30"], "fixing"),
        box(["10", A], [mm(y[0]), mm(y[1])], ["-41", "0"]),
        strut([10, -170], [280, -41], 30, [mm(y[0] + 5), mm(y[1] - 5)]),
    ]


def ring_hanger(t=5, band=15, ears=True, swivel=False, rod_gap=5):
    parts = [ring("full", t, (-band, band))]
    top = plus(C, t)
    if ears:
        parts += both_x(box([half(C, t), half(C, t + 12)], sym(10), [half(C, -4), half(C, 4)], "fixing"))
    nut_h = 24 if swivel else 10
    parts.append(box(sym(12 if swivel else 8), sym(12 if swivel else 8), [top, plus(C, t + nut_h)], "fixing"))
    parts.append(rod(z=[plus(C, t + nut_h), L]))
    return parts


def rect_riser(t=5):
    parts = []
    for z0, z1 in (("0", "50"), (BS, plus(BS, 50))):
        parts += both_x(box([half(H), half(H, t)], [neg(half(W, t)), half(W, t)], [z0, z1], "fixing"))
        parts += [box([neg(half(H, t)), half(H, t)], [half(W), half(W, t)], [z0, z1], "fixing")]
        parts += [my(parts[-1])]
    for z0, z1 in (("-41", "0"), (plus(BS, -41), BS)):
        arm = box([neg(WD), half(H, 80)], [half(W, t), half(W, t + 41)], [z0, z1])
        parts += [arm, my(arm)]
    for z0, z1 in (("-120", "40"), (plus(BS, -120), plus(BS, 40))):
        parts.append(box([neg(WD), neg(plus(WD, -10))], [neg(half(W, 70)), half(W, 70)], [z0, z1], "fixing"))
    return parts


def round_riser(t=6):
    parts = [ring_z(["0", "50"], t, "fixing"), ring_z([BS, plus(BS, 50)], t, "fixing")]
    for z0, z1 in (("-41", "0"), (plus(BS, -41), BS)):
        arm = box([neg(WD), half(C, 80)], [half(C, t), half(C, t + 41)], [z0, z1])
        parts += [arm, my(arm)]
    for z0, z1 in (("-120", "40"), (plus(BS, -120), plus(BS, 40))):
        parts.append(box([neg(WD), neg(plus(WD, -10))], [neg(half(C, 70)), half(C, 70)], [z0, z1], "fixing"))
    return parts


def shoe():
    return [box(sym(40), sym(100), ["-100", "0"]), box(sym(80), sym(120), ["-110", "-100"])]


def anchor_rod(top="0"):
    return [rod(z=[neg(L), top]),
            box(sym(12), sym(12), [neg(L), neg(plus(L, -8))], "fixing")]


def eq_corner_rods():
    r = rod(half(W, 50), half(LG, -100), ["-49", L])
    nut = box([half(W, 38), half(W, 62)], [half(LG, -112), half(LG, -88)], ["-49", "-41"], "fixing")
    return four(r) + four(nut)


# ------------------------------------------------------------------ the 57 families

TRAY = {W: 300, H: 100}
DUCT = {W: 600, H: 400}
EQUIP = {W: 800, LG: 1200}


def at_least(p: str, minimum: str) -> str:
    return f"if({p} > {minimum}, {p}, {minimum})"


def guard(parts):
    """Rods and legs never turn inside out when the rod / leg found on site is shorter than the hardware:
    a rod ends at least 20 mm above its bottom, a leg is at least 100 mm, a rod under a fixing at least 60 mm."""
    leg = at_least(G, "100 mm")
    down = at_least(L, "60 mm")  # rods hanging from a fixing
    swap = {neg(G): neg(leg), neg(plus(G, -10)): neg(plus(leg, -10)), neg(L): neg(down), neg(plus(L, -8)): neg(plus(down, -8))}
    out = []
    for p in parts:
        q = dict(p)
        if q["shape"] in ("box", "rod"):
            z = [swap.get(v, v) for v in q["z"]]
            if z[1] == L and (not is_num(z[0]) or float(z[0]) > -20):
                z[1] = at_least(L, plus(z[0], 20))
            q["z"] = z
        out.append(q)
    return out


def is_num(s: str) -> bool:
    try:
        float(s)
        return True
    except ValueError:
        return False


def fam(code, title, group, systems, mount, params, parts, description, clamp=None, texts=None):
    parts = guard(parts)
    f = {
        "code": code, "name": f"KH_{code.replace('-', '_')}_{title.replace(' / ', '___').replace(' ', '_').replace('-', '_')}",
        "title": title, "group": group, "systems": systems, "mount": mount, "description": description,
        "params": params, "parts": parts,
    }
    if clamp:
        f["clamp"] = {"source": D, "list": clamp}
    f["texts"] = {"KH Rod Size": "M10", "KH Channel": "41x41", **(texts or {})}
    return f


def families():
    ct, pp, dt, cn = "Cable Tray & Ladder", "Pipe", "HVAC Duct", "Electrical Conduit"
    ms, eq, sb, fx = "Multi-Service", "Equipment & Vibration", "Seismic Bracing", "Structural Fixings"
    rl = {L: 500}
    out = [
        fam("CT-01", "Trapeze Support", ct, ["tray"], "ceiling", {**TRAY, **rl}, trapeze(),
            "41x41 channel under the tray on two M10 drop rods."),
        fam("CT-02", "Cantilever Support", ct, ["tray"], "wall", {A: 450}, cantilever(),
            "Wall-mounted channel arm with a diagonal strut; the tray sits on the arm."),
        fam("CT-03", "Single Rod Support", ct, ["tray"], "ceiling", {**TRAY, **rl},
            [trapeze_bar(ext=50)]
            + both_x(box([half(W, 45), half(W, 50)], sym(12.5), ["-41", plus(H, 65)]))
            + [box([neg(half(W, 50)), half(W, 50)], sym(12.5), [plus(H, 60), plus(H, 65)]),
               box(sym(12), sym(12), [plus(H, 65), plus(H, 73)], "fixing"),
               rod(z=[plus(H, 73), L])],
            "Channel under the tray hung from one centre rod through a strap bridle."),
        fam("CT-04", "Multi-Tier Support", ct, ["tray"], "ceiling", {**TRAY, **rl, S: 300},
            [trapeze_bar(), tier_bar()] + hanger_rods(),
            "Two channel tiers on common drop rods; KH Tier Spacing = underside of lower tray to underside of upper tray."),
        fam("CT-05", "Floor Mounted Support", ct, ["tray"], "floor", {**TRAY, G: 400}, floor_frame(),
            "Channel frame standing on the floor, legs on base plates."),
        fam("CT-06", "Vertical Riser Support", ct, ["tray"], "riser", {**TRAY, WD: 250, BS: 1000}, rect_riser(),
            "Wall brackets with clamps for a vertical tray; KH Width along the wall, KH Height out from it."),
        fam("CT-07", "Direct Ceiling Support", ct, ["tray"], "ceiling", {**TRAY, L: 120}, trapeze(),
            "Channel close under the slab on short threaded studs."),
        fam("CT-08", "Portal Frame Support", ct, ["tray"], "floor", {**TRAY, G: 400}, floor_frame(leg=80, ext=100.5, sec=41),
            "Floor portal frame, legs at the ends of the beam."),

        fam("PP-01", "Clevis Hanger", pp, ["pipe"], "ceiling", {D: 88.9, **rl},
            [ring("bottom", 6, (-20, 20))]
            + both_x(box([half(C), half(C, 6)], sym(20), [half(C), plus(C, 30)]))
            + [box([neg(half(C, 6)), half(C, 6)], sym(20), [plus(C, 30), plus(C, 36)]),
               box(sym(10), sym(10), [plus(C, 36), plus(C, 44)], "fixing"),
               rod(z=[plus(C, 44), L])],
            "Clevis around the pipe on one M10 rod.", clamp="pipe"),
        fam("PP-02", "Split Ring Hanger", pp, ["pipe"], "ceiling", {D: 88.9, **rl}, ring_hanger(),
            "Split ring clamp on one M10 rod.", clamp="pipe"),
        fam("PP-03", "Swivel Ring Hanger", pp, ["pipe"], "ceiling", {D: 88.9, **rl}, ring_hanger(ears=False, swivel=True),
            "Ring hanger with swivel nut on one M10 rod.", clamp="pipe"),
        fam("PP-04", "Trapeze Pipe Support", pp, ["pipe"], "ceiling", {W: 400, **rl}, trapeze(),
            "Channel on two rods carrying one or more pipes; KH Width = width of the pipe group."),
        fam("PP-05", "Wall Bracket Support", pp, ["pipe"], "wall", {A: 450}, cantilever(),
            "Wall-mounted channel arm with diagonal strut."),
        fam("PP-06", "Riser Clamp", pp, ["pipe"], "riser", {D: 88.9, WD: 250, BS: 1000}, round_riser(),
            "Clamps on wall brackets for a vertical pipe.", clamp="pipe"),
        fam("PP-07", "Pipe Shoe Support", pp, ["pipe"], "rack", {D: 88.9}, shoe(),
            "Shoe under the pipe resting on steel (origin at the pipe bottom, steel 110 mm below)."),
        fam("PP-08", "Roller Support", pp, ["pipe"], "rack", {D: 88.9},
            [box(sym(70), sym(60), ["-110", "-100"])]
            + both_x(box(["10", "46"], sym(55), ["-100", "-38"]))
            + [{"shape": "cyl", "axis": "y", "x": 28, "z": -20, "r": 18, "y": ["-50", "50"], "mat": "fixing"},
               {"shape": "cyl", "axis": "y", "x": -28, "z": -20, "r": 18, "y": ["-50", "50"], "mat": "fixing"}],
            "Pipe on two rollers on a base plate, for thermal movement."),
        fam("PP-09", "Adjustable Floor Stand", pp, ["pipe"], "floor", {D: 88.9, G: 400}, floor_frame(w=D, leg=130, ext=150),
            "Floor stand frame under the pipe."),
        fam("PP-10", "Insulated Pipe Support", pp, ["pipe"], "ceiling", {D: 140, **rl},
            [ring("full", 5, (-15, 15)), ring("bottom", 4, (-75, 75), "fixing", gap=5)]
            + [box(sym(8), sym(8), [plus(C, 5), plus(C, 15)], "fixing"), rod(z=[plus(C, 15), L])],
            "Clamp around the insulation with a protection shield; KH Service OD = outside of the insulation.",
            clamp="pipe"),
        fam("PP-11", "Guide Support", pp, ["pipe"], "rack", {D: 88.9},
            shoe() + both_x(box(["85", "110"], sym(60), ["-110", "-50"], "fixing")),
            "Pipe shoe between two guide stops: free to slide along the pipe only."),
        fam("PP-12", "Fixed Anchor Support", pp, ["pipe"], "rack", {D: 88.9},
            shoe() + both_x(box(["85", "110"], sym(60), ["-110", "-50"], "fixing"))
            + [strut([40, -20], [95, -60], 10, ["-60", "60"], "fixing"), strut([-40, -20], [-95, -60], 10, ["-60", "60"], "fixing")],
            "Pipe shoe welded to stops: no movement."),

        fam("DT-01", "Trapeze Hanger", dt, ["duct"], "ceiling", {**DUCT, L: 800}, trapeze(),
            "41x41 channel under the duct on two M10 rods."),
        fam("DT-02", "L-Bracket Hanger", dt, ["duct"], "ceiling", {**DUCT, L: 800},
            both_x(box([half(W), half(W, 4)], sym(25), [plus(H, -120), plus(H, -40)], "fixing"))
            + both_x(box([half(W), half(W, 60)], sym(25), [plus(H, -44), plus(H, -40)], "fixing"))
            + both_x(rod(half(W, 45), "0", [plus(H, -52), L]))
            + both_x(box([half(W, 33), half(W, 57)], sym(12), [plus(H, -52), plus(H, -44)], "fixing")),
            "Angle brackets fixed to the duct sides, hung on two rods."),
        fam("DT-03", "Z-Bracket Hanger", dt, ["duct"], "ceiling", {**DUCT, L: 800},
            both_x(box([half(W), half(W, 60)], sym(25), [plus(H, -44), plus(H, -40)], "fixing"))
            + both_x(box([half(W), half(W, 4)], sym(25), ["-4", plus(H, -40)], "fixing"))
            + both_x(box([half(W, -30), half(W, 4)], sym(25), ["-4", "0"], "fixing"))
            + both_x(rod(half(W, 45), "0", [plus(H, -52), L]))
            + both_x(box([half(W, 33), half(W, 57)], sym(12), [plus(H, -52), plus(H, -44)], "fixing")),
            "Z brackets taking the duct bottom corners, hung on two rods."),
        fam("DT-04", "Strap Hanger", dt, ["duct"], "ceiling", {**DUCT, L: 800},
            [box([neg(half(W, 1.5)), half(W, 1.5)], sym(12.5), ["-1.5", "0"])]
            + both_x(box([half(W), half(W, 1.5)], sym(12.5), ["-1.5", L]))
            + both_x(box([half(W, 1.5), half(W, 9.5)], sym(4), [half(H, -4), half(H, 4)], "fixing")),
            "Galvanised straps under and up the sides of the duct, screwed to it."),
        fam("DT-05", "Circular Duct Clamp", dt, ["duct"], "ceiling", {D: 315, **rl}, ring_hanger(t=8, band=20),
            "Ring clamp around a round duct on one M10 rod.", clamp="duct"),
        fam("DT-06", "Wall Mounted Support", dt, ["duct"], "wall", {A: 700}, cantilever(),
            "Wall-mounted arm with diagonal strut."),
        fam("DT-07", "Floor / Roof Support", dt, ["duct"], "floor", {**DUCT, G: 400}, floor_frame(leg=80, ext=100.5),
            "Frame standing on the floor or roof."),
        fam("DT-08", "Vertical Duct Support", dt, ["duct"], "riser", {**DUCT, WD: 400, BS: 1500}, rect_riser(),
            "Wall brackets with frames for a vertical rectangular duct."),

        fam("CN-01", "One Hole Strap", cn, ["conduit"], "surface", {D: 25},
            [ring("top", 2.5, (-10, 10))]
            + both_x(box([half(C), half(C, 2.5)], sym(10), ["0", half(C)]))
            + [box([neg(half(C, 28)), neg(half(C, 2.5))], sym(10), ["0", "2.5"]),
               box([neg(half(C, 20)), neg(half(C, 12))], sym(4), ["-25", "4"], "fixing")],
            "One-hole saddle on the surface (origin at the conduit bottom on the surface).", clamp="conduit"),
        fam("CN-02", "Two Hole Strap", cn, ["conduit"], "surface", {D: 25},
            [ring("top", 2.5, (-10, 10))]
            + both_x(box([half(C), half(C, 2.5)], sym(10), ["0", half(C)]))
            + both_x(box([half(C, 2.5), half(C, 28)], sym(10), ["0", "2.5"]))
            + both_x(box([half(C, 12), half(C, 20)], sym(4), ["-25", "4"], "fixing")),
            "Two-hole saddle on the surface.", clamp="conduit"),
        fam("CN-03", "Single Rod Hanger", cn, ["conduit"], "ceiling", {D: 25, **rl}, ring_hanger(t=3, band=10),
            "Ring clamp on one M10 rod.", clamp="conduit"),
        fam("CN-04", "Conduit Trapeze", cn, ["conduit"], "ceiling", {W: 300, **rl}, trapeze(),
            "Channel on two rods for a group of conduits; KH Width = width of the group."),
        fam("CN-05", "Strut Mounted Clamp", cn, ["conduit"], "ceiling", {W: 300, D: 25, **rl},
            trapeze() + [ring("top", 2.5, (-10, 10))],
            "Channel on two rods with a strut clamp over the conduit.", clamp="conduit"),
        fam("CN-06", "Vertical Conduit Support", cn, ["conduit"], "riser", {D: 25, WD: 150, BS: 1500}, round_riser(t=3),
            "Clamps on wall brackets for a vertical conduit.", clamp="conduit"),

        fam("MS-01", "Combined Trapeze", ms, ["duct", "pipe", "tray", "conduit"], "ceiling", {W: 900, **rl}, trapeze(),
            "One trapeze for several services; KH Width = width of the group."),
        fam("MS-02", "Multi-Level Support", ms, ["duct", "pipe", "tray", "conduit"], "ceiling", {W: 900, S: 400, **rl},
            [trapeze_bar(), tier_bar()] + hanger_rods(),
            "Two-level trapeze for several services."),
        fam("MS-03", "Modular Portal Frame", ms, ["duct", "pipe", "tray", "conduit"], "floor", {W: 900, G: 500},
            floor_frame(leg=80, ext=100.5),
            "Floor portal frame for several services."),
        fam("MS-04", "Prefabricated MEP Rack", ms, ["duct", "pipe", "tray", "conduit"], "floor", {W: 900, G: 500, S: 400},
            floor_frame(leg=80, ext=100.5, tiers=(S,)),
            "Two-level floor rack."),

        fam("EQ-01", "Suspended FCU Support", eq, [], "equipment", {**EQUIP, **rl},
            [box([neg(half(W, 100)), half(W, 100)], [half(LG, -120.5), half(LG, -79.5)], ["-41", "0"])]
            + [my(box([neg(half(W, 100)), half(W, 100)], [half(LG, -120.5), half(LG, -79.5)], ["-41", "0"]))]
            + eq_corner_rods(),
            "Two channels under the unit on four rods (origin at the centre of the underside of the unit)."),
        fam("EQ-02", "Spring Hanger", eq, [], "equipment", {L: 800},
            [rod(z=["0", "120"]), box(sym(45), sym(45), ["120", "128"]),
             box(sym(30), sym(30), ["128", "292"], "fixing"), box(sym(45), sym(45), ["292", "300"]),
             rod(z=["300", L])],
            "Spring isolation hanger on the rod (origin at the attachment on top of the unit; KH Rod Length up to the structure)."),
        fam("EQ-03", "Anti-Vibration Pad", eq, [], "equipment", dict(EQUIP),
            four(box([half(W, -100), half(W, -20)], [half(LG, -100), half(LG, -20)], ["-30", "0"], "rubber")),
            "Four pads under the unit corners."),
        fam("EQ-04", "Inertia Base Support", eq, [], "equipment", dict(EQUIP),
            [box([neg(half(W, 100)), half(W, 100)], [neg(half(LG, 100)), half(LG, 100)], ["-150", "0"], "concrete")]
            + four(box([half(W, 20), half(W, 80)], [half(LG, 20), half(LG, 80)], ["-250", "-150"], "fixing")),
            "Concrete inertia base on four spring mounts (floor 250 mm under the unit)."),
        fam("EQ-05", "Equipment Wall Bracket", eq, [], "wall", {LG: 600, A: 600},
            [box(["10", A], [half(LG, -120.5), half(LG, -79.5)], ["-41", "0"]),
             box(["0", "10"], [half(LG, -150), half(LG, -50)], ["-180", "30"], "fixing"),
             strut([10, -170], [280, -41], 30, [half(LG, -115), half(LG, -85)])]
            + [my(box(["10", A], [half(LG, -120.5), half(LG, -79.5)], ["-41", "0"])),
               my(box(["0", "10"], [half(LG, -150), half(LG, -50)], ["-180", "30"], "fixing")),
               my(strut([10, -170], [280, -41], 30, [half(LG, -115), half(LG, -85)]))],
            "Two wall arms with struts (origin at the wall face, top of the arms; KH Length along the wall)."),
        fam("EQ-06", "Equipment Steel Frame", eq, [], "floor", {**EQUIP, G: 400},
            four(box([half(W), half(W, 50)], [half(LG), half(LG, 50)], [neg(G), "-50"]))
            + [box([neg(half(W, 50)), half(W, 50)], [half(LG), half(LG, 50)], ["-50", "0"])]
            + [my(box([neg(half(W, 50)), half(W, 50)], [half(LG), half(LG, 50)], ["-50", "0"]))]
            + both_x(box([half(W), half(W, 50)], [neg(half(LG)), half(LG)], ["-50", "0"])),
            "Steel frame on four legs under the unit."),

        fam("SB-01", "Lateral Bracing", sb, [], "bracing", {BL: 1000},
            [brace([0.7071, 0, 0.7071], 41, ["0", BL]), brace([0.7071, 0, 0.7071], 60, ["0", "40"], "fixing"),
             brace([0.7071, 0, 0.7071], 60, [plus(BL, -40), BL], "fixing")],
            "45 degree channel brace across the run (origin at the trapeze end)."),
        fam("SB-02", "Longitudinal Bracing", sb, [], "bracing", {BL: 1000},
            [brace([0, 0.7071, 0.7071], 41, ["0", BL]), brace([0, 0.7071, 0.7071], 60, ["0", "40"], "fixing"),
             brace([0, 0.7071, 0.7071], 60, [plus(BL, -40), BL], "fixing")],
            "45 degree channel brace along the run."),
        fam("SB-03", "Cable Bracing", sb, [], "bracing", {BL: 1000},
            [brace([0.7071, 0, 0.7071], 8, ["0", BL], "fixing"), brace([0.7071, 0, 0.7071], 20, ["0", "30"]),
             brace([0.7071, 0, 0.7071], 20, [plus(BL, -30), BL])],
            "Steel cable brace at 45 degrees; place in pairs."),
        fam("SB-04", "Rod Stiffener", sb, [], "bracing", {SL: 600},
            [box(["5", "26"], sym(20.5), ["0", SL]), box(["-8", "30"], sym(24), ["50", "80"], "fixing"),
             box(["-8", "30"], sym(24), [plus(SL, -80), plus(SL, -50)], "fixing")],
            "Channel clamped to a hanger rod (origin at the rod, at the bottom of the stiffener)."),

        fam("FX-01", "Expansion Anchor", fx, [], "fixing", {L: 300},
            [box(sym(7), sym(7), ["0", "50"], "fixing"), box(sym(10), sym(10), ["50", "70"], "fixing")] + anchor_rod("50"),
            "Torque-controlled expansion anchor in concrete with the rod below (origin at the soffit)."),
        fam("FX-02", "Drop-in Anchor", fx, [], "fixing", {L: 300},
            [box(sym(9), sym(9), ["0", "40"], "fixing")] + anchor_rod("30"),
            "Drop-in anchor with the rod below."),
        fam("FX-03", "Chemical Anchor", fx, [], "fixing", {L: 300},
            [box(sym(8), sym(8), ["0", "90"], "resin")] + anchor_rod("85"),
            "Bonded (resin) anchor with the rod below."),
        fam("FX-04", "Beam Clamp", fx, [], "fixing", {L: 300, FT: 15},
            [box(sym(30), sym(20), ["-25", "0"]), box(["25", "35"], sym(20), ["-25", plus(FT, 10)]),
             box(["5", "35"], sym(20), [FT, plus(FT, 10)])]
            + [rod(z=[neg(L), "-25"]), box(sym(12), sym(12), [neg(L), neg(plus(L, -8))], "fixing")],
            "Clamp on the beam flange with the rod below (origin at the underside of the flange)."),
        fam("FX-05", "Cast-in Channel", fx, [], "fixing", {L: 300, LG: 300},
            [box([neg(half(LG)), half(LG)], sym(20), ["0", "30"]), box(sym(15), sym(10), ["5", "15"], "fixing")]
            + anchor_rod("15"),
            "Channel cast into the slab, T-bolt and rod (KH Length = channel length)."),
        fam("FX-06", "Base Plate", fx, [], "fixing", {PS: 200, PH: 300},
            [box([neg(half(PS)), half(PS)], [neg(half(PS)), half(PS)], ["0", "15"]),
             box(sym(50), sym(50), ["15", plus(PH, 15)])]
            + four(box([half(PS, -35), half(PS, -25)], [half(PS, -35), half(PS, -25)], ["-80", "30"], "fixing")),
            "Base plate with four anchors and a post (origin at the floor)."),
        fam("FX-07", "Purlin Clamp", fx, [], "fixing", {L: 300, FT: 8},
            [box(sym(25), sym(15), ["-20", "0"]), box(["-30", "-20"], sym(15), ["-20", plus(FT, 8)]),
             box(["-30", "-5"], sym(15), [FT, plus(FT, 8)])]
            + [rod(z=[neg(L), "-20"]), box(sym(12), sym(12), [neg(L), neg(plus(L, -8))], "fixing")],
            "Clamp on a purlin flange with the rod below."),
        fam("FX-08", "Direct Fastening", fx, [], "fixing", {L: 300},
            [box(sym(3), sym(3), ["0", "30"], "fixing"), box(sym(15), sym(15), ["-5", "0"])] + anchor_rod("-5"),
            "Powder-actuated fastener with a rod hanger."),
        fam("FX-09", "Deck Attachment", fx, [], "fixing", {L: 300},
            [box(sym(25), sym(10), ["0", "15"], "fixing")] + anchor_rod("5"),
            "Insert in the metal deck rib with the rod below (origin at the deck soffit)."),
    ]
    return out


def main(path: str) -> None:
    data = {
        "_note": "KH MEP support families. The Revit add-in builds them as parametric Generic Model families "
                 "(MEP Supports > Create KH families). Schematic geometry at typical hardware sizes "
                 "(41x41 channel, M10 rod); check the real hardware against the project specification and "
                 "the manufacturer's data. Units mm; X across the run, Y along it, Z up.",
        "clamp_lists": CLAMP_LISTS,
        "defaults": {"tray": "CT-01", "duct": "DT-01", "duct_round": "DT-05", "pipe": "PP-01", "conduit": "CN-03",
                     "tray_wall": "CT-02", "duct_wall": "DT-06", "pipe_wall": "PP-05", "conduit_wall": "PP-05"},
        "families": families(),
    }
    Path(path).write_text(json.dumps(data, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"{len(data['families'])} families -> {path}")


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else str(Path(__file__).parents[1] / "src/kh_elec_mcp/data/support_families.json"))
