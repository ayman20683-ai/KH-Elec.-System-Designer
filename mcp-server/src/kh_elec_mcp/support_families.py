"""KH MEP support family recipes (data/support_families.json).

The Revit add-in builds real, parametric Generic Model families from these recipes (it needs Revit, so
the .rfa files are made on the user's PC). This module reads the recipes, evaluates the Revit-style
formulas at the default values and checks every part, so a recipe error is caught by the tests and not
in Revit.

Recipe coordinates (mm, origin and axes as the family convention says):
  "120"          fixed value
  "KH Width"     a parameter
  "-(KH Width / 2 + 50 mm)" a formula, signed; X and Y formulas must be >= 0 after the sign is taken off
Formulas use the Revit syntax: + - * /, parentheses, if(), and(), or(), not(), < > =, numbers with " mm".
"""

from __future__ import annotations

import re
from typing import Any

from .calculations import CalcError, _load

SHAPES = ("box", "ring", "cyl", "strut", "brace", "rod")
MATERIALS = ("steel", "fixing", "concrete", "resin", "rubber")


class FormulaError(CalcError):
    pass


# ------------------------------------------------------------------ formulas

_NUM = re.compile(r"\d+(?:\.\d+)?(?:\s*mm\b)?")


def _tokens(text: str, names: list[str]) -> list[tuple[str, Any]]:
    out: list[tuple[str, Any]] = []
    i = 0
    by_len = sorted(names, key=len, reverse=True)
    while i < len(text):
        c = text[i]
        if c.isspace():
            i += 1
            continue
        m = _NUM.match(text, i)
        if m:
            out.append(("num", float(re.match(r"\d+(?:\.\d+)?", m.group()).group())))
            i = m.end()
            continue
        for fn in ("if", "and", "or", "not"):
            if re.match(fn + r"\s*\(", text[i:]):
                out.append(("fn", fn))
                i += len(fn)
                break
        else:
            for n in by_len:
                if text.startswith(n, i) and (i + len(n) == len(text) or not (text[i + len(n)].isalnum() or text[i + len(n)] == "_")):
                    out.append(("name", n))
                    i += len(n)
                    break
            else:
                if c in "+-*/(),<>=":
                    out.append(("op", c))
                    i += 1
                else:
                    raise FormulaError(f"cannot read '{text[i:]}' in formula '{text}'")
    return out


class _Parser:
    def __init__(self, tokens, values):
        self.t, self.i, self.v = tokens, 0, values

    def peek(self):
        return self.t[self.i] if self.i < len(self.t) else (None, None)

    def take(self, op=None):
        tok = self.peek()
        if op is not None and tok != ("op", op):
            raise FormulaError(f"expected '{op}'")
        self.i += 1
        return tok

    def expr(self):
        left = self.sum()
        while self.peek() in (("op", "<"), ("op", ">"), ("op", "=")):
            op = self.take()[1]
            right = self.sum()
            left = {"<": left < right, ">": left > right, "=": abs(left - right) < 1e-9}[op]
        return left

    def sum(self):
        v = self.term()
        while self.peek() in (("op", "+"), ("op", "-")):
            op = self.take()[1]
            r = self.term()
            v = v + r if op == "+" else v - r
        return v

    def term(self):
        v = self.unary()
        while self.peek() in (("op", "*"), ("op", "/")):
            op = self.take()[1]
            r = self.unary()
            v = v * r if op == "*" else v / r
        return v

    def unary(self):
        if self.peek() == ("op", "-"):
            self.take()
            return -self.unary()
        return self.atom()

    def atom(self):
        kind, val = self.take()
        if kind == "num":
            return val
        if kind == "name":
            return self.v[val]
        if kind == "fn":
            self.take("(")
            args = [self.expr()]
            while self.peek() == ("op", ","):
                self.take()
                args.append(self.expr())
            self.take(")")
            if val == "if":
                return args[1] if args[0] else args[2]
            if val == "and":
                return all(args)
            if val == "or":
                return any(args)
            return not args[0]
        if (kind, val) == ("op", "("):
            v = self.expr()
            self.take(")")
            return v
        raise FormulaError(f"unexpected '{val}'")


def evaluate(formula: str, values: dict[str, Any]) -> Any:
    p = _Parser(_tokens(formula, list(values)), values)
    v = p.expr()
    if p.i != len(p.t):
        raise FormulaError(f"extra text in formula '{formula}'")
    return v


def split_sign(coord: str) -> tuple[int, str]:
    """'-(a + b)' -> (-1, 'a + b'); '-a' -> (-1, 'a'); 'a' -> (1, 'a')."""
    s = coord.strip()
    if s.startswith("-"):
        core = s[1:].strip()
        if core.startswith("(") and core.endswith(")") and _balanced(core[1:-1]):
            core = core[1:-1].strip()
        return -1, core
    return 1, s


def _balanced(s: str) -> bool:
    depth = 0
    for c in s:
        depth += c == "("
        depth -= c == ")"
        if depth < 0:
            return False
    return depth == 0


def is_number(coord: str) -> bool:
    return re.fullmatch(r"-?\d+(?:\.\d+)?", coord.strip()) is not None


# ------------------------------------------------------------------ recipes

RING_STEP_MM = 5.0


def ring_steps(lo: float, hi: float) -> list[float]:
    """Drawn ring diameters: 5 mm steps covering the catalogue range (the ring shown: first step >= the OD)."""
    import math
    d = max(RING_STEP_MM, math.ceil(lo / RING_STEP_MM) * RING_STEP_MM)
    out = []
    while d < hi + RING_STEP_MM - 1e-9:
        out.append(d)
        d += RING_STEP_MM
    return out


def clamp_formula(source: str, sizes: list[float]) -> str:
    """Revit formula: the smallest listed size >= source (the largest one above the list)."""
    f = f"{sizes[-1]:g} mm"
    for prev, cur in reversed(list(zip(sizes, sizes[1:]))):
        f = f"if(not({source} > {prev:g} mm), {prev:g} mm, {f})"
    return f


def ring_visible(source: str, sizes: list[float], i: int) -> str:
    """Revit Yes/No formula for ring i of the clamp list."""
    if i == 0:
        return f"not({source} > {sizes[0]:g} mm)"
    if i == len(sizes) - 1:
        return f"{source} > {sizes[i - 1]:g} mm"
    return f"and({source} > {sizes[i - 1]:g} mm, not({source} > {sizes[i]:g} mm))"


def library() -> dict[str, Any]:
    return _load("support_families.json")


def default_values(fam: dict[str, Any], lib: dict[str, Any] | None = None) -> dict[str, Any]:
    """Every parameter of a family at its default values (mm), formulas evaluated."""
    lib = lib or library()
    values: dict[str, Any] = dict(fam.get("params", {}))
    values.update(fam.get("ints", {}))
    values.update(fam.get("consts", {}))
    for name, formula in fam.get("defs", []):
        values[name] = evaluate(formula, values)
    clamp = fam.get("clamp")
    if clamp:
        # KH Clamp Size = the service OD itself (no rounding to a catalogue size)
        values["KH Clamp Size"] = evaluate(clamp["source"], values)
    return values


def check_family(fam: dict[str, Any], lib: dict[str, Any] | None = None) -> list[str]:
    """Problems of one recipe at its default values (empty = fine)."""
    lib = lib or library()
    errors: list[str] = []
    try:
        values = default_values(fam, lib)
    except (FormulaError, KeyError, ZeroDivisionError) as e:
        return [f"{fam.get('code')}: parameters: {e}"]

    def num(coord: str, axis: str, where: str) -> float | None:
        try:
            sign, core = split_sign(coord)
            v = evaluate(core, values)
            if axis in "xy" and not is_number(coord) and v < -1e-9:
                errors.append(f"{where}: {axis} '{coord}': the formula after the sign must not be negative ({v:g})")
            return sign * v
        except (FormulaError, KeyError, ZeroDivisionError, IndexError) as e:
            errors.append(f"{where}: {axis} '{coord}': {e}")
            return None

    for i, part in enumerate(fam.get("parts", [])):
        where = f"{fam['code']} part {i} ({part.get('shape')})"
        shape = part.get("shape")
        if shape not in SHAPES:
            errors.append(f"{where}: unknown shape")
            continue
        if part.get("mat", "steel") not in MATERIALS:
            errors.append(f"{where}: unknown material {part.get('mat')}")
        axes = {"box": "xyz", "ring": "z" if part.get("axis") == "z" else "y",
                "cyl": "x" if part.get("axis") == "x" else "y", "strut": "y", "brace": "", "rod": "z"}[shape]
        for axis in axes:
            pair = part.get(axis)
            if not pair or len(pair) != 2:
                errors.append(f"{where}: needs {axis} [from, to]")
                continue
            a, b = num(pair[0], axis, where), num(pair[1], axis, where)
            if a is not None and b is not None and not b - a > 0.5:
                errors.append(f"{where}: {axis} from {a:g} to {b:g} mm")
        if shape == "ring":
            if not fam.get("clamp"):
                errors.append(f"{where}: ring without a family clamp")
            if part.get("part", "full") not in ("full", "top", "bottom"):
                errors.append(f"{where}: part must be full / top / bottom")
            if part.get("axis", "y") not in ("y", "z"):
                errors.append(f"{where}: axis y or z")
        if shape == "brace":
            s = part.get("s", [])
            if len(s) != 2:
                errors.append(f"{where}: needs s [from, to] along the brace")
            else:
                a, b = num(s[0], "s", where), num(s[1], "s", where)
                if a is not None and b is not None and not b - a > 0.5:
                    errors.append(f"{where}: s from {a:g} to {b:g} mm")
        if shape == "rod":
            # a round rod: centre (x, y), vertical from z[0] to z[1], diameter d
            for axis in "xy":
                if not isinstance(part.get(axis), str):
                    errors.append(f"{where}: needs {axis} (the rod centre)")
                else:
                    num(part[axis], axis, where)
            if not isinstance(part.get("d"), (int, float)) or part["d"] <= 0:
                errors.append(f"{where}: needs d (rod diameter, mm)")
        if shape == "cyl":
            fixed = ("y", "z") if part.get("axis") == "x" else ("x", "z")
            if not all(isinstance(part.get(k), (int, float)) for k in fixed + ("r",)):
                errors.append(f"{where}: needs numbers {', '.join(fixed)} and r")
        if "visible" in part:
            # a Yes/No formula on the family's parameters (e.g. "KH Tiers > 1": the channel of tier 2)
            try:
                v = evaluate(part["visible"], values)
                if not isinstance(v, bool):
                    errors.append(f"{where}: visible '{part['visible']}' is not a yes/no formula")
            except (FormulaError, KeyError, ZeroDivisionError, IndexError) as e:
                errors.append(f"{where}: visible '{part['visible']}': {e}")
        if shape == "ring" and part.get("center", "clamp") not in ("clamp", "origin"):
            errors.append(f"{where}: center clamp (half a clamp size above the origin) or origin")
        if shape == "strut" and len(part.get("pts", [])) != 2:
            errors.append(f"{where}: needs pts [[x, z], [x, z]]")
    if fam.get("clamp") and fam["clamp"].get("list") not in lib.get("clamp_lists", {}):
        errors.append(f"{fam['code']}: unknown clamp list")
    return errors


def product_for(lib: dict[str, Any], table: str, od_mm: float) -> str | None:
    """The catalogue item for a design OD (OD + 2 x insulation): the clamping range that holds it ("range"), or the
    next nominal size up ("next"). No match = None (an Error in the support report, R-12): never the next range up.
    Same as Products.For in the Revit add-in."""
    t = lib.get("products", {}).get(table)
    if not t:
        return None
    tol = 0.05
    if t["fit"] == "range":
        return next((name for name, lo, hi in t["items"] if lo - tol <= od_mm <= hi + tol), None)
    return next((name for name, lo, hi in sorted(t["items"], key=lambda i: i[2]) if od_mm <= hi + tol), None)


def summary(code: str | None = None, system: str | None = None) -> dict[str, Any]:
    """The recipes without geometry: what the family is for and the parameters it has."""
    lib = library()
    fams = lib["families"]
    if code:
        fams = [f for f in fams if f["code"].lower() == code.lower() or f["name"].lower() == code.lower()]
        if not fams:
            raise CalcError(f"no support family {code}; codes look like CT-01, PP-03, FX-04")
    if system:
        fams = [f for f in fams if system in f.get("systems", [])]
    return {
        "families": [{
            "code": f["code"], "family": f["name"], "title": f["title"], "group": f["group"],
            "systems": f.get("systems", []), "mount": f["mount"], "description": f.get("description", ""),
            "parameters": {**f.get("params", {}), **f.get("ints", {})}, "auto_place": f["mount"] in ("ceiling", "floor"),
        } for f in fams],
        "count": len(fams),
        "defaults": lib.get("defaults", {}),
        "note": lib.get("_note", ""),
    }
