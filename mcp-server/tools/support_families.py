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
SO, IN, GP = "KH Stand Off", "KH Insulation", "KH Soffit Gap"
# R-01 multi-tier trapeze: integer KH Tiers (1-4), channel tops above the lowest channel top
TS, CH, RT, EM = "KH Tiers", "KH Channel Height", "KH Rod Tail", "KH Edge Margin"
TIER_HEIGHTS = ["KH Tier 2 Height", "KH Tier 3 Height", "KH Tier 4 Height"]
MAX_TIERS = 1 + len(TIER_HEIGHTS)

sys.path.insert(0, str(Path(__file__).parent))
import catalogue_fischer as fx  # noqa: E402

CLAMP_LISTS = {
    # steel pipe OD (EN 10255 / ISO 4200 DN15 ... DN600)
    "pipe": [21.3, 26.9, 33.7, 42.4, 48.3, 60.3, 76.1, 88.9, 114.3, 139.7, 168.3, 219.1, 273, 323.9, 355.6,
             406.4, 457, 508, 610],
    # metric conduit OD
    "conduit": [16, 20, 25, 32, 40, 50, 63, 75, 90, 110],
    # round duct diameters
    "duct": [100, 125, 150, 160, 200, 250, 300, 315, 355, 400, 450, 500, 560, 630, 710, 800, 900, 1000, 1250],
    # fischer FRSR two-screw clamps (top of each clamping range), then FRSM heavy duty above 355 mm
    "pipe_clamp": [r[2] for r in fx.FRSR] + [r[2] for r in fx.FRSM if r[2] > fx.FRSR[-1][2]],
    # fischer clevis hanger FCH (top of each clamping range)
    "fch": [r[2] for r in fx.FCH],
    # fischer U-strap USP (D)
    "usp": [r[1] for r in fx.USP],
    # fischer U-bolt UB50 (D)
    "ub50": [r[1] for r in fx.UB50],
}
# riser clamps: pipe clamp sizes, then round duct sizes above them
CLAMP_LISTS["riser"] = CLAMP_LISTS["pipe_clamp"] + [d for d in CLAMP_LISTS["duct"] if d > CLAMP_LISTS["pipe_clamp"][-1]]

# product per clamp size, for the KH_Product parameter ("fischer FRSR 87-92 M8 / M10")
PRODUCTS = {
    "FRSR": {"source": f"fischer System Catalogue 2023 p. {fx.FRSR_PAGE} / {fx.FRSM_PAGE}", "fit": "range",
             "items": [[f"fischer {r[0]}", r[1], r[2]] for r in fx.FRSR]
                      + [[f"fischer {r[0]}", r[1], r[2]] for r in fx.FRSM if r[2] > fx.FRSR[-1][2]]},
    "FCH": {"source": f"fischer System Catalogue 2023 p. {fx.FCH_PAGE}", "fit": "range",
            "items": [[f"fischer {r[0]}", r[1], r[2]] for r in fx.FCH]},
    "USP": {"source": f"fischer System Catalogue 2023 p. {fx.USP_PAGE}", "fit": "next",
            "items": [[f"fischer {r[0]}", r[1], r[1]] for r in fx.USP]},
    "UB50": {"source": f"fischer System Catalogue 2023 p. {fx.UB50_PAGE}", "fit": "next",
             "items": [[f"fischer U-bolt {r[0]}", r[1], r[1]] for r in fx.UB50]},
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


def ring(part="full", t=5, y=(-15, 15), mat="steel", gap=0, z0=0, axis_at_origin=False):
    """A clamp ring around the service (axis along Y): centre half a clamp size above the origin + z0, or at the
    origin (axis_at_origin: families whose origin is the pipe axis)."""
    r = {"shape": "ring", "axis": "y", "part": part, "t": t, "gap": gap, "z0": z0,
         "y": [mm(y[0]), mm(y[1])], "mat": mat}
    if axis_at_origin:
        r["center"] = "origin"
    return r


def ring_z(z, t=6, b_mat="steel"):
    return {"shape": "ring", "axis": "z", "part": "full", "t": t, "gap": 0, "z": list(z), "mat": b_mat}


def strut(p0, p1, a, y, mat="steel"):
    return {"shape": "strut", "pts": [list(p0), list(p1)], "a": a, "y": list(y), "mat": mat}


def hcyl(x, r, y=0, z=0, mat="steel"):
    """A round bar along X (a stud into a wall) from x[0] to x[1], its axis at (y, z)."""
    return {"shape": "cyl", "axis": "x", "y": y, "z": z, "r": r, "x": list(x), "mat": mat}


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


def tier_trapeze(w=W):
    """R-01 / R-05: ONE support per station for a group of runs: a channel per tier on two common rods. KH Tiers
    (1-4) shows the channels above the lowest one (no separate instance per tier); KH Tier n Height = top of the n-th
    channel from the bottom above the lowest channel top (the origin, under the lowest run); KH Width = channel
    length; rods KH Edge Margin / 2 inside the channel ends, KH Rod Tail below the lowest channel; KH Channel Height
    41 or 21 (41x41 / 41x21 strut)."""
    half_w = at_least(half(w), "60 mm")
    rx = at_least(f"{w} / 2 - {EM} / 2", "30 mm")
    parts = [box([neg(half_w), half_w], sym(20.5), [neg(CH), "0"])]
    for k, t in enumerate(TIER_HEIGHTS, start=2):
        b = box([neg(half_w), half_w], sym(20.5), [f"{t} - {CH}", t])
        b["visible"] = f"{TS} > {k - 1}"
        parts.append(b)
    bottom = f"-({CH} + {RT})"
    parts += both_x(rod(rx, "0", [bottom, L]))
    parts += both_x(box([f"{rx} - 12 mm", f"{rx} + 12 mm"], sym(12), [bottom, f"8 mm - {CH} - {RT}"], "fixing"))
    return parts


TIER_PARAMS = {W: 400, L: 1000, CH: 41, RT: 50, EM: 50, **{t: 200 * (i + 1) for i, t in enumerate(TIER_HEIGHTS)}}


def tier_floor_frame(w=W):
    """R-05: ONE floor rack per station for stacked runs: a channel beam per tier (KH Tiers 1-4, no separate instance
    per tier) on two channel posts with base plates. Origin at the top of the lowest beam; KH Leg Height = floor to
    the origin; KH Tier n Height = n-th beam top above the lowest one; posts KH Edge Margin / 2 inside the beam ends."""
    half_w = at_least(half(w), "60 mm")
    rx = at_least(f"{w} / 2 - {EM} / 2", "30 mm")
    parts = [box([neg(half_w), half_w], sym(20.5), [neg(CH), "0"])]
    for k, t in enumerate(TIER_HEIGHTS, start=2):
        b = box([neg(half_w), half_w], sym(20.5), [f"{t} - {CH}", t])
        b["visible"] = f"{TS} > {k - 1}"
        parts.append(b)
    # the posts reach the highest beam the family can show; above the shown tiers they are hidden with the beams
    parts += both_x(box([f"{rx} - 20.5 mm", f"{rx} + 20.5 mm"], sym(20.5), [neg(plus(G, -10)), neg(CH)]))
    for k, (lo, hi) in enumerate(zip(["0"] + TIER_HEIGHTS[:-1], TIER_HEIGHTS), start=2):
        for p in both_x(box([f"{rx} - 20.5 mm", f"{rx} + 20.5 mm"], sym(20.5), [lo, f"{hi} - {CH}"])):
            p["visible"] = f"{TS} > {k - 1}"
            parts.append(p)
    parts += both_x(box([f"{rx} - 50 mm", f"{rx} + 50 mm"], sym(50), [neg(G), neg(plus(G, -10))], "fixing"))
    return parts


FLOOR_TIER_PARAMS = {W: 600, G: 500, CH: 41, RT: 50, EM: 100, **{t: 300 * (i + 1) for i, t in enumerate(TIER_HEIGHTS)}}


def floor_frame(w=W, leg=50, ext=100, sec=41, tiers=()):
    parts = [box([neg(half(w, ext)), half(w, ext)], sym(sec / 2), [mm(-sec), "0"])]
    top = mm(-sec)
    for z in tiers:
        parts.append(box([neg(half(w, ext)), half(w, ext)], sym(sec / 2), [f"{z} - {sec:g} mm", z]))
        top = z
    parts += both_x(box([half(w, leg - sec / 2), half(w, leg + sec / 2)], sym(sec / 2), [neg(G), top]))
    parts += both_x(box([half(w, leg - 50), half(w, leg + 50)], sym(50), [neg(G), neg(plus(G, -10))], "fixing"))
    return parts


def round_duct_stand():
    """Round duct on the floor / roof (duct axis along Y, origin: bottom of the duct at the middle of the stand):
    two C-channel posts KH Length apart along the duct, each with a saddle under the duct and a U-clamp band over
    it bolted to the saddle flanges at the axis, a C-channel cross member between the posts, base plates with
    4 anchors each. Schematic: member sizes per the project's structural / support standard."""
    def at(y, off):   # a Y coordinate KH Length / 2 + off from the middle (y = +1 / -1: which post)
        e = half(LG, off)
        return e if y > 0 else neg(e)

    parts = []
    for y in (1, -1):
        yy = [at(y, -25), at(y, 25)] if y > 0 else [at(y, 25), at(y, -25)]
        parts.append(box(sym(50), yy, [neg(G), "-5"]))                                          # post
        parts.append(box(sym(100), [at(y, -100), at(y, 100)] if y > 0 else [at(y, 100), at(y, -100)],
                         [neg(G), neg(plus(G, -10))], "fixing"))                                 # base plate
        for bx in (-70, 70):
            for by in (-70, 70):
                parts.append(box([mm(bx - 8), mm(bx + 8)], [at(y, by - 8), at(y, by + 8)] if y > 0 else [at(y, by + 8), at(y, by - 8)],
                                 [neg(plus(G, -10)), neg(plus(G, -22))], "fixing"))             # anchor bolts
        band = [at(y, -20), at(y, 20)] if y > 0 else [at(y, 20), at(y, -20)]
        seat = [at(y, -30), at(y, 30)] if y > 0 else [at(y, 30), at(y, -30)]
        parts.append(box([neg(half(C, 5)), half(C, 5)], seat, ["-5", "0"]))                     # saddle seat
        r = ring("full", 4, (0, 0))
        r["y"] = band
        parts.append(r)                                                                          # saddle + U-clamp
        for sx in (1, -1):
            fl = [half(C, 4), half(C, 40)] if sx > 0 else [neg(half(C, 40)), neg(half(C, 4))]
            parts.append(box(fl, seat, [half(C, -3), half(C, 3)]))                               # flange
            bl = [half(C, 15), half(C, 29)] if sx > 0 else [neg(half(C, 29)), neg(half(C, 15))]
            parts.append(box(bl, [at(y, -7), at(y, 7)] if y > 0 else [at(y, 7), at(y, -7)],
                             [half(C, 3), half(C, 13)], "fixing"))                               # bolt
    parts.append(box(["50", "100"], [neg(half(LG, 25)), half(LG, 25)], [neg(half(G, 25)), neg(half(G, -25))]))  # cross member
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


def frsr_ring(at_axis=False, y=10):
    """fischer FRSR-type two-screw clamp: 3 mm EPDM lining, 2 x 20 mm band (FRSR p. 140-141: band 1.0-2.0 x 20),
    two ears with the locking screws at the axis height."""
    up = (lambda off: mm(off)) if at_axis else (lambda off: half(C, off) if off else half(C))
    parts = [ring("full", 3, (-y, y), "rubber", axis_at_origin=at_axis),
             ring("full", 2, (-y, y), "steel", gap=3, axis_at_origin=at_axis)]
    for x0, x1 in ((4, 22),):
        parts += both_x(box([half(C, x0), half(C, x1)], sym(y), [up(-4), up(-1)]))
        parts += both_x(box([half(C, x0), half(C, x1)], sym(y), [up(1), up(4)]))
        parts += both_x(box([half(C, 9), half(C, 17)], sym(4), [up(4), up(9)], "fixing"))
    return parts


def rect_band(z0, z1, t=5):
    """A flat-bar frame round a vertical rectangle (H along X, W along Y)."""
    parts = both_x(box([half(H), half(H, t)], [neg(half(W, t)), half(W, t)], [z0, z1], "fixing"))
    parts += [box([neg(half(H, t)), half(H, t)], [half(W), half(W, t)], [z0, z1], "fixing")]
    return parts + [my(parts[-1])]


def rect_riser(t=5, levels=2):
    """Wall brackets for a vertical rectangle (wall at X = -KH Wall Distance): two levels KH Bracket Spacing apart, or one."""
    parts = []
    # the band / ring at the height of the channel arms, beside them (parallel), not on top of them
    lv = [("-45", "4", "-41", "0", "-120", "40"),
          (plus(BS, -45), plus(BS, 4), plus(BS, -41), BS, plus(BS, -120), plus(BS, 40))][:levels]
    for b0, b1, a0, a1, p0, p1 in lv:
        parts += rect_band(b0, b1, t)
        arm = box([neg(WD), half(H, 80)], [half(W, t), half(W, t + 41)], [a0, a1])
        parts += [arm, my(arm)]
        parts.append(box([neg(WD), neg(plus(WD, -10))], [neg(half(W, 70)), half(W, 70)], [p0, p1], "fixing"))
    return parts


def round_riser(t=6, levels=2):
    parts = []
    # the band / ring at the height of the channel arms, beside them (parallel), not on top of them
    lv = [("-45", "4", "-41", "0", "-120", "40"),
          (plus(BS, -45), plus(BS, 4), plus(BS, -41), BS, plus(BS, -120), plus(BS, 40))][:levels]
    for b0, b1, a0, a1, p0, p1 in lv:
        parts.append(ring_z([b0, b1], t, "fixing"))
        arm = box([neg(WD), half(C, 80)], [half(C, t), half(C, t + 41)], [a0, a1])
        parts += [arm, my(arm)]
        parts.append(box([neg(WD), neg(plus(WD, -10))], [neg(half(C, 70)), half(C, 70)], [p0, p1], "fixing"))
    return parts


def slab_riser_round():
    """A two-piece riser clamp at a floor: its ears rest on the slab on elastomer pads (origin: axis, top of slab)."""
    return ([ring_z(["6", "56"], 8)]
            + both_x(box([half(C, 60), half(C, 140)], sym(30), ["0", "6"], "rubber"))
            + both_x(box([half(C, 8), half(C, 150)], sym(10), ["6", "56"]))
            + both_x(box([half(C, 24), half(C, 40)], sym(20), ["22", "40"], "fixing")))


def slab_riser_rect():
    """A frame round a vertical duct / tray on two 41x41 channels resting on the slab (origin: centre, top of slab)."""
    return (rect_band("41", "101")
            + both_x(box([half(H, 5), half(H, 46)], [neg(half(W, 150)), half(W, 150)], ["0", "41"]))
            + four(box([half(H, 20), half(H, 31)], [half(W, 100), half(W, 120)], ["41", "49"], "fixing")))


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


def fam(code, title, group, systems, mount, params, parts, description, clamp=None, texts=None, product=None,
        clamp_source=D, ints=None, ring_step=None):
    parts = guard(parts)
    f = {
        "code": code, "name": f"KH_{code.replace('-', '_')}_{title.replace(' / ', '___').replace(' ', '_').replace('-', '_')}",
        "title": title, "group": group, "systems": systems, "mount": mount, "description": description,
        "params": params, "parts": parts,
    }
    if clamp:
        f["clamp"] = {"source": clamp_source, "list": clamp}
        if ring_step:
            f["clamp"]["step"] = ring_step
    if product:
        f["product"] = product
    if ints:
        f["ints"] = ints
    f["texts"] = {"KH Rod Size": "M10", "KH Channel": "41x41", **(texts or {})}
    return f


# PP-18: the wall plate never closer to the pipe axis than the clamp half + a 21 mm stud
WDS = at_least(WD, f"{C} / 2 + 21 mm")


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
        fam("CT-04", "Multi-Tier Support", ct, ["tray"], "ceiling", dict(TIER_PARAMS), tier_trapeze(),
            "R-05: ONE support per station for trays of one service stacked above each other: a 41x41 channel per "
            "tier (KH Tiers 1-4, no separate instance per tier) on two common drop rods. Origin at the top of the "
            "lowest channel (under the lowest tray); KH Tier n Height = n-th channel top above the lowest one; "
            "KH Width = channel length.", ints={TS: 2}),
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
            "Clevis around the pipe on one rod (fischer FCH sizes, p. 154).", clamp="fch", product="FCH"),
        fam("PP-02", "Split Ring Hanger", pp, ["pipe"], "ceiling", {D: 88.9, **rl},
            frsr_ring() + [box(sym(8), sym(8), [plus(C, 5), plus(C, 20)], "fixing"), rod(z=[plus(C, 20), L])],
            "Two-screw clamp with EPDM lining (fischer FRSR / FRSM sizes, p. 140 / 150) on one rod, welded nut on top.",
            clamp="pipe_clamp", product="FRSR"),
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
        fam("PP-09", "Adjustable Floor Stand", pp, ["pipe", "conduit"], "floor", {D: 88.9, G: 400},
            frsr_ring() + [box(sym(8), sym(8), ["-20", "-5"], "fixing"), rod(z=["-60", "-20"], d=12),
                           box(sym(11), sym(11), ["-68", "-60"], "fixing"), rod(z=[neg(plus(G, -10)), "-60"], d=42),
                           box(sym(75), sym(75), [neg(G), neg(plus(G, -10))])]
            + four(box(["50", "62"], ["50", "62"], [neg(G), neg(plus(G, -15))], "fixing")),
            "One pipe on the floor or roof: lined clamp on an M12 adjusting stud, tube post, 150 x 150 base plate with "
            "4 anchors. KH Leg Height = floor to the bottom of the pipe (BOP). Clamp: fischer FRSR sizes; post and plate "
            "schematic (not in the catalogue).", clamp="pipe_clamp", product="FRSR"),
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
        fam("PP-13", "Channel Pipe Clamp", pp, ["pipe"], "channel", {D: 88.9, SO: 50},
            frsr_ring() + [box(sym(8), sym(8), ["-20", "-5"], "fixing"), rod(z=[neg(at_least(SO, "30 mm")), "-20"]),
                           box(sym(12), sym(20.5), [neg(at_least(SO, "30 mm")), neg(plus(at_least(SO, "30 mm"), -8))], "fixing")],
            "Lined clamp (fischer FRSR) on a stud into the channel of a shared trapeze (origin at the bottom of the pipe; "
            "KH Stand Off = channel top to the bottom of the pipe).", clamp="pipe_clamp", product="FRSR"),
        fam("PP-14", "Channel U-Bolt", pp, ["pipe"], "channel", {D: 88.9},
            [ring("top", 10, (-5, 5))]
            + both_x(rod(half(C, 5), "0", ["-55", half(C)]))
            + both_x(box([half(C, -3), half(C, 13)], sym(8), ["-55", "-47"], "fixing"))
            + both_x(box([half(C, -3), half(C, 13)], sym(8), ["0", "8"], "fixing")),
            "U-bolt over the pipe through the channel of a shared trapeze (fischer UB50 sizes, p. 157; origin at the "
            "bottom of the pipe on the channel top).", clamp="ub50", product="UB50"),
        fam("PP-15", "Insulated Pipe Clamp", pp, ["pipe"], "channel", {D: 88.9, IN: 25},
            [box([neg(half(C)), half(C)], sym(50), ["0", half(C)], "rubber"),
             ring("top", 2, (-12.5, 12.5))]
            + both_x(box([half(C), half(C, 2)], sym(12.5), ["0", half(C)]))
            + both_x(box([half(C, 2), half(C, 30)], sym(12.5), ["0", "2"]))
            + both_x(box([half(C, 12), half(C, 22)], sym(6), ["2", "8"], "fixing")),
            "Insulated pipe on the channel of a shared trapeze: load-bearing insulation block (half its height) and a "
            "steel strap over the insulation, bolted to the channel. KH Insulation = insulation thickness; the clamp "
            "fits the outside of the insulation (fischer U-strap USP sizes). Block schematic.",
            clamp="usp", product="USP", clamp_source=f"({D} + 2 * {IN})"),
        fam("PP-16", "Two Post Floor Frame", pp, ["pipe"], "floor_frame", {W: 900, G: 1200},
            [box([neg(half(W, 100)), half(W, 100)], sym(20.5), ["-41", "0"])]
            + both_x(box([half(W, 59), half(W, 100)], sym(20.5), [neg(plus(G, -10)), "-41"]))
            + both_x(box([half(W, 30), half(W, 130)], sym(50), [neg(G), neg(plus(G, -10))])),
            "Pipes on the floor or roof clamped ON TOP of a 41x41 channel beam (PP-13 / PP-15 clamps, never a hanger "
            "under it) on two channel posts with base plates (origin at the top of the beam; KH Leg Height = floor to "
            "the top of the beam; KH Width = width of the pipe group)."),
        fam("PP-17", "Wall Bracket Clamp", pp, ["pipe"], "wall", {D: 88.9, WD: 200},
            frsr_ring() + [box(sym(8), sym(8), ["-20", "-5"], "fixing"), rod(z=["-50", "-20"]),
                           box([neg(WD), half(C, 40)], sym(20.5), ["-91", "-50"]),
                           box([neg(plus(WD, 10)), neg(WD)], sym(40), ["-180", "-30"], "fixing")],
            "Lined clamp (fischer FRSR) on a 41x41 cantilever arm (fischer FCA 41: 300 - 1000 mm, p. 183) from the "
            "wall (origin at the bottom of the pipe; KH Wall Distance = wall face to the pipe axis).",
            clamp="pipe_clamp", product="FRSR"),
        fam("PP-18", "Wall Stand Off Clamp", pp, ["pipe", "conduit"], "wall", {D: 25, WD: 60},
            frsr_ring(at_axis=True)
            + [box([neg(half(C, 20)), neg(half(C, 5))], sym(8), sym(8), "fixing"),
               hcyl([neg(WDS), neg(half(C, 20))], 5),
               box([neg(plus(WDS, 3)), neg(WDS)], sym(15), sym(40))],
            "Small pipe or conduit close to a wall: lined clamp (fischer FRSR) on a threaded stud from a base plate "
            "(fischer GPL 80 x 30 x 3, p. 251) (origin on the pipe axis; KH Wall Distance = wall face to the axis).",
            clamp="pipe_clamp", product="FRSR", texts={"KH Origin": "pipe axis"}),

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
        fam("DT-11", "Round Duct Floor Stand", dt, ["duct"], "floor", {D: 315, G: 400, LG: 800}, round_duct_stand(),
            "Two C-channel posts KH Length apart along the round duct, each with a saddle and a U-clamp bolted at "
            "the axis, a cross member between them, base plates with 4 anchors (origin: bottom of the duct).",
            clamp="duct", ring_step=10),
        fam("DT-08", "Vertical Duct Support", dt, ["duct"], "riser", {**DUCT, WD: 400, BS: 1500}, rect_riser(),
            "Wall brackets with frames for a vertical rectangular duct."),

        fam("PP-19", "Riser Clamp On Slab", pp, ["pipe", "conduit", "duct"], "riser_slab", {D: 88.9},
            slab_riser_round(),
            "Vertical pipe, conduit or round duct at a floor: two-piece riser clamp whose ears rest on the slab on "
            "elastomer pads (origin on the axis at the top of the slab). Schematic: check the real clamp and the "
            "load it takes.", clamp="riser"),
        fam("PP-20", "Riser Wall Clamp", pp, ["pipe", "conduit", "duct"], "riser_wall", {D: 88.9, WD: 250},
            round_riser(levels=1),
            "Vertical pipe, conduit or round duct between floors: clamp on two 41x41 arms from the wall (origin on the "
            "axis; KH Wall Distance = wall face to the axis).", clamp="riser"),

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
        fam("CN-04", "Conduit Trapeze", cn, ["conduit"], "ceiling", dict(TIER_PARAMS), tier_trapeze(),
            "One support per station for a group of conduits: a strut channel per tier (KH Tiers 1-4, no separate "
            "instance per tier) on two common rods; a strut clamp (CN-08) per conduit. KH Width = channel length "
            "(outside of the outer conduits + 2 x edge margin); KH Tier n Height = n-th channel top above the lowest one.",
            ints={TS: 1}, texts={"KH Channel": "41x41 / 41x21 (KH Channel Height)"}),
        fam("CN-05", "Strut Mounted Clamp", cn, ["conduit"], "ceiling", {W: 300, D: 25, **rl},
            trapeze() + [ring("top", 2.5, (-10, 10))],
            "Channel on two rods with a strut clamp over the conduit.", clamp="conduit"),
        fam("CN-06", "Vertical Conduit Support", cn, ["conduit"], "riser", {D: 25, WD: 150, BS: 1500}, round_riser(t=3),
            "Clamps on wall brackets for a vertical conduit.", clamp="conduit"),
        fam("CN-07", "Ceiling Strap", cn, ["conduit"], "soffit", {D: 25, GP: 0},
            [ring("bottom", 2, (-12.5, 12.5))]
            + both_x(box([half(C), half(C, 2)], sym(12.5), [half(C), plus(f"{C} + {GP}", 0)]))
            + both_x(box([half(C, 2), f"{C} / 2 + if({C} > 72 mm, 48 mm, 30 mm)"], sym(12.5),
                         [plus(f"{C} + {GP}", -2), f"{C} + {GP}"]))
            + both_x(box([half(C, 12), half(C, 24)], sym(6), [plus(f"{C} + {GP}", -8), plus(f"{C} + {GP}", -2)], "fixing"))
            + both_x(box([half(C, 16), half(C, 20)], sym(2), [f"{C} + {GP}", plus(f"{C} + {GP}", 40)], "fixing")),
            "Conduit right under the slab: two-hole U-strap fixed to the soffit, no rod (fischer U-strap USP sizes, "
            "p. 162; origin at the bottom of the conduit; KH Soffit Gap = top of the conduit to the soffit).",
            clamp="usp", product="USP"),
        fam("CN-08", "Strut Conduit Clamp", cn, ["conduit"], "channel", {D: 25, SO: 0},
            [ring("top", 2, (-12.5, 12.5))]
            + both_x(box([half(C), half(C, 2)], sym(12.5), [neg(SO), half(C)]))
            + both_x(box([half(C, 2), half(C, 14)], sym(12.5), [neg(SO), f"2 mm - {SO}"]))
            + [box(sym(10), sym(10), [f"-8 mm - {SO}", neg(SO)], "fixing")],
            "Two-piece strut clamp over a conduit, bolted into the channel of a shared trapeze (origin at the bottom of "
            "the conduit; KH Stand Off = channel top to the bottom of the conduit). Schematic, no catalogue item: "
            "check the real clamp.", clamp="conduit"),

        fam("DT-09", "Riser Frame On Slab", dt, ["duct"], "riser_slab", {**DUCT}, slab_riser_rect(),
            "Vertical rectangular duct at a floor: frame round the duct on two 41x41 channels resting on the slab "
            "(origin at the centre, top of the slab; KH Width along the channels, KH Height across)."),
        fam("DT-10", "Riser Wall Bracket", dt, ["duct"], "riser_wall", {**DUCT, WD: 400}, rect_riser(levels=1),
            "Vertical rectangular duct between floors: frame round the duct on two arms from the wall (origin at the "
            "centre; KH Width along the wall, KH Height out from it; KH Wall Distance = wall face to the centre)."),
        fam("CT-09", "Riser Support On Slab", ct, ["tray"], "riser_slab", {**TRAY}, slab_riser_rect(),
            "Vertical tray at a floor: frame round the tray on two 41x41 channels resting on the slab (origin at the "
            "centre, top of the slab)."),
        fam("CT-10", "Riser Wall Bracket", ct, ["tray"], "riser_wall", {**TRAY, WD: 250}, rect_riser(levels=1),
            "Vertical tray between floors: frame round the tray on two arms from the wall (origin at the centre; "
            "KH Width along the wall, KH Height out from it; KH Wall Distance = wall face to the centre)."),

        fam("MS-01", "Combined Trapeze", ms, ["duct", "pipe", "tray", "conduit"], "ceiling", {W: 900, **rl}, trapeze(),
            "One trapeze for several services; KH Width = width of the group."),
        fam("MS-02", "Multi-Level Support", ms, ["duct", "pipe", "tray", "conduit"], "ceiling", dict(TIER_PARAMS),
            tier_trapeze(),
            "R-05: ONE support per station for stacked runs of different services (trays, ducts): a 41x41 channel per "
            "tier (KH Tiers 1-4, no separate instance per tier) on two common drop rods. Origin at the top of the "
            "lowest channel; KH Tier n Height = n-th channel top above the lowest one; KH Width = channel length.",
            ints={TS: 2}),
        fam("MS-03", "Modular Portal Frame", ms, ["duct", "pipe", "tray", "conduit"], "floor", {W: 900, G: 500},
            floor_frame(leg=80, ext=100.5),
            "Floor portal frame for several services."),
        fam("MS-04", "Prefabricated MEP Rack", ms, ["duct", "pipe", "tray", "conduit"], "floor", dict(FLOOR_TIER_PARAMS),
            tier_floor_frame(),
            "R-05: ONE floor rack per station for stacked runs: a 41x41 beam per tier (KH Tiers 1-4, no separate "
            "instance per tier) on two posts with base plates. Origin at the top of the lowest beam; KH Leg Height = "
            "floor to the origin; KH Tier n Height = n-th beam top above the lowest one; KH Width = beam length.",
            ints={TS: 2}),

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


# the family the Revit add-in uses for each kind of support point (keys of family_types)
DEFAULTS = {
    "tray": "CT-01", "duct": "DT-01", "duct_round": "DT-05", "pipe": "PP-02", "conduit": "CN-03",
    "pipe_large": "PP-01", "pipe_insulated": "PP-10",
    "tray_wall": "CT-02", "duct_wall": "DT-06", "pipe_wall": "PP-17", "pipe_wall_small": "PP-18", "conduit_wall": "PP-18",
    "conduit_soffit": "CN-07", "conduit_group": "CN-04", "conduit_clamp": "CN-08",
    "pipe_group": "PP-04", "pipe_clamp": "PP-13", "pipe_clamp_insulated": "PP-15",
    "tray_stack": "CT-04", "stack": "MS-02", "floor_stack": "MS-04", "mixed_trapeze": "MS-01", "mixed_floor": "MS-03",
    "brace_lateral": "SB-01", "brace_longitudinal": "SB-02",
    "tray_floor": "CT-05", "duct_floor": "DT-07", "duct_round_floor": "DT-11", "pipe_floor": "PP-09", "conduit_floor": "PP-09", "pipe_floor_group": "PP-16",
    "tray_riser_slab": "CT-09", "tray_riser_wall": "CT-10", "duct_riser_slab": "DT-09", "duct_riser_wall": "DT-10",
    "duct_round_riser_slab": "PP-19", "duct_round_riser_wall": "PP-20", "pipe_riser_slab": "PP-19",
    "pipe_riser_wall": "PP-20", "conduit_riser_slab": "PP-19", "conduit_riser_wall": "PP-20",
}

# the mounts each key accepts
KEY_MOUNTS = {
    "tray": ["ceiling", "floor"], "duct": ["ceiling", "floor"], "duct_round": ["ceiling", "floor"],
    "pipe": ["ceiling", "floor"], "conduit": ["ceiling", "floor"],
    "pipe_large": ["ceiling"], "pipe_insulated": ["ceiling"],
    "tray_wall": ["wall"], "duct_wall": ["wall"], "pipe_wall": ["wall"], "pipe_wall_small": ["wall"], "conduit_wall": ["wall"],
    "conduit_soffit": ["soffit"], "conduit_group": ["ceiling"], "conduit_clamp": ["channel"], "pipe_group": ["ceiling"], "pipe_clamp": ["channel"], "pipe_clamp_insulated": ["channel"],
    "tray_floor": ["floor"], "duct_floor": ["floor"], "duct_round_floor": ["floor"], "pipe_floor": ["floor"], "conduit_floor": ["floor"],
    "pipe_floor_group": ["floor_frame"],
    "tray_stack": ["ceiling"], "stack": ["ceiling"], "floor_stack": ["floor"], "mixed_trapeze": ["ceiling"], "mixed_floor": ["floor"],
    "brace_lateral": ["bracing"], "brace_longitudinal": ["bracing"],
    **{f"{k}_riser_{m}": [f"riser_{m}"] for k in ("tray", "duct", "duct_round", "pipe", "conduit") for m in ("slab", "wall")},
}


def main(path: str) -> None:
    data = {
        "_note": "KH MEP support families. The Revit add-in builds them as parametric Generic Model families "
                 "(MEP Supports > Create KH families). Schematic geometry at typical hardware sizes "
                 "(41x41 channel, M10 rod); check the real hardware against the project specification and "
                 "the manufacturer's data. Units mm; X across the run, Y along it, Z up.",
        "clamp_lists": CLAMP_LISTS,
        "defaults": DEFAULTS,
        "key_mounts": KEY_MOUNTS,
        "products": PRODUCTS,
        "families": families(),
    }
    Path(path).write_text(json.dumps(data, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"{len(data['families'])} families -> {path}")


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else str(Path(__file__).parents[1] / "src/kh_elec_mcp/data/support_families.json"))
