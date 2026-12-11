"""The user's own library: rules the AI follows, sizing defaults, and saved commands.

Everything is in one JSON file on the user's PC (<KH-Elec>/library/library.json, next to the
data folder; KH_LIBRARY_DIR overrides it). Nothing is uploaded. The Revit add-in reads the
sizing defaults from the same file.

  rules     things the AI must remember: a preference, a default, a reviewer's comment, a mistake
            and its fix. Global, or for one project (the project name the user uses, e.g. the
            Revit model name).
  defaults  values the sizing tools use when a call does not give them (tray spare, fill limit...).
  commands  a job that worked, saved under a name: a list of tool calls with {placeholders},
            run again later with run_command.
"""

from __future__ import annotations

import json
import os
import re
import shutil
from datetime import datetime
from pathlib import Path
from typing import Any

from . import calculations as calc

VERSION = 1
KINDS = ("preference", "default", "review", "mistake")

# name -> (description, allowed values or None for a fraction 0..1)
DEFAULTS: dict[str, tuple[str, tuple[str, ...] | None]] = {
    "tray_fill_limit": ("cable tray fill limit (fraction, 0.4 = 40%)", None),
    "tray_spare": ("cable tray spare capacity (fraction)", None),
    "tray_formation": ("cable tray formation", ("touching", "spaced")),
    "tray_method": ("cable tray sizing method", ("fill_ratio", "single_layer")),
    "trunking_fill_limit": ("trunking fill limit (fraction)", None),
    "trunking_spare": ("trunking spare capacity (fraction)", None),
}
STANDARD = {"tray_fill_limit": 0.40, "tray_spare": 0.25, "tray_formation": "touching", "tray_method": "fill_ratio",
            "trunking_fill_limit": 0.40, "trunking_spare": 0.0}


class LibraryError(calc.CalcError):
    pass


def library_dir() -> Path:
    if os.environ.get("KH_LIBRARY_DIR"):
        return Path(os.environ["KH_LIBRARY_DIR"])
    return calc.user_data_dir().parent / "library"


def library_file() -> Path:
    return library_dir() / "library.json"


def _now() -> str:
    return datetime.now().isoformat(timespec="seconds")


def _empty() -> dict[str, Any]:
    return {"version": VERSION, "rules": [], "defaults": {"global": {}, "projects": {}}, "commands": []}


def _norm_project(project: str | None) -> str | None:
    project = (project or "").strip()
    return project or None


def _key(project: str | None) -> str:
    """'Tower.rvt' and 'tower' are the same project (the Revit add-in matches them the same way)."""
    p = (project or "").strip().casefold()
    return p[:-4] if p.endswith(".rvt") else p


def _same(a: str | None, b: str | None) -> bool:
    return _key(a) == _key(b)


def load() -> dict[str, Any]:
    path = library_file()
    if not path.is_file():
        return _empty()
    try:
        data = json.loads(path.read_text("utf-8-sig"))
    except (OSError, ValueError) as e:
        raise LibraryError(f"cannot read {path}: {e}. Fix or delete the file (a copy is in library.json.bak).") from e
    base = _empty()
    base.update({k: v for k, v in data.items() if k in base})
    base["defaults"].setdefault("global", {})
    base["defaults"].setdefault("projects", {})
    return base


def save(data: dict[str, Any]) -> Path:
    path = library_file()
    path.parent.mkdir(parents=True, exist_ok=True)
    if path.is_file():
        shutil.copy2(path, path.with_suffix(".json.bak"))
    tmp = path.with_suffix(".json.tmp")
    tmp.write_text(json.dumps(data, indent=1, ensure_ascii=False), "utf-8")
    tmp.replace(path)
    return path


# ------------------------------------------------------------------ rules


def _next_id(rules: list[dict[str, Any]]) -> str:
    nums = [int(m.group(1)) for r in rules if (m := re.fullmatch(r"R-(\d+)", str(r.get("id", ""))))]
    return f"R-{(max(nums) if nums else 0) + 1:04d}"


def remember(text: str, kind: str = "preference", project: str | None = None, fix: str | None = None,
             rule_id: str | None = None) -> dict[str, Any]:
    text = (text or "").strip()
    if not text:
        raise LibraryError("Write the rule text.")
    if kind not in KINDS:
        raise LibraryError(f"kind must be one of {', '.join(KINDS)}")
    project = _norm_project(project)
    data = load()
    rules = data["rules"]
    if rule_id:
        rule = next((r for r in rules if r["id"].upper() == rule_id.upper()), None)
        if rule is None:
            raise LibraryError(f"No rule {rule_id}. See list_rules.")
        rule.update(text=text, kind=kind, project=project, fix=(fix or "").strip() or None, updated=_now())
        status = "updated"
    else:
        rule = next((r for r in rules if r["text"].casefold() == text.casefold() and _same(r.get("project"), project)), None)
        if rule is not None:
            return {"status": "already saved", "rule": rule}
        rule = {"id": _next_id(rules), "text": text, "kind": kind, "project": project,
                "fix": (fix or "").strip() or None, "created": _now(), "updated": _now()}
        rules.append(rule)
        status = "saved"
    save(data)
    return {"status": status, "rule": rule}


def forget(rule_id: str) -> dict[str, Any]:
    data = load()
    rule = next((r for r in data["rules"] if r["id"].upper() == (rule_id or "").upper()), None)
    if rule is None:
        raise LibraryError(f"No rule {rule_id}. See list_rules.")
    data["rules"].remove(rule)
    save(data)
    return {"status": "removed", "rule": rule}


def rules_for(project: str | None = None) -> dict[str, Any]:
    """Global rules plus the project's rules, the merged defaults, and the saved command names."""
    project = _norm_project(project)
    data = load()
    rules = [r for r in data["rules"] if not r.get("project") or (project and _same(r["project"], project))]
    projects = sorted({r["project"] for r in data["rules"] if r.get("project")} |
                      set(data["defaults"]["projects"]) | {c["project"] for c in data["commands"] if c.get("project")})
    return {
        "project": project,
        "rules": rules,
        "defaults": defaults(project),
        "commands": [{"name": c["name"], "description": c.get("description", ""), "project": c.get("project")}
                     for c in data["commands"] if not c.get("project") or (project and _same(c["project"], project))],
        "other_projects": [p for p in projects if not _same(p, project)],
        "file": str(library_file()),
    }


# ------------------------------------------------------------------ defaults


def _check_default(name: str, value: Any) -> Any:
    if name not in DEFAULTS:
        raise LibraryError(f"Unknown default '{name}'. Known: {', '.join(DEFAULTS)}")
    allowed = DEFAULTS[name][1]
    if allowed is not None:
        if str(value) not in allowed:
            raise LibraryError(f"{name} must be one of {', '.join(allowed)}")
        return str(value)
    try:
        v = float(str(value).strip().rstrip("%"))
    except ValueError as e:
        raise LibraryError(f"{name} must be a number (0.25 or 25%)") from e
    if v > 1:  # 25 -> 0.25
        v /= 100
    if not 0 <= v <= 1:
        raise LibraryError(f"{name} must be between 0 and 100%")
    return round(v, 4)


def set_default(name: str, value: Any, project: str | None = None) -> dict[str, Any]:
    """value None or '' removes the saved value (back to the standard one)."""
    project = _norm_project(project)
    data = load()
    d = data["defaults"]
    target = d["global"] if project is None else d["projects"].setdefault(
        next((p for p in d["projects"] if _same(p, project)), project), {})
    if value is None or str(value).strip() == "":
        if name not in DEFAULTS:
            raise LibraryError(f"Unknown default '{name}'. Known: {', '.join(DEFAULTS)}")
        target.pop(name, None)
    else:
        target[name] = _check_default(name, value)
    d["projects"] = {k: v for k, v in d["projects"].items() if v}
    save(data)
    return {"project": project, "defaults": defaults(project)}


def defaults(project: str | None = None) -> dict[str, Any]:
    """Standard values, then the user's global ones, then the project's."""
    d = load()["defaults"]
    out = dict(STANDARD)
    out.update({k: v for k, v in d["global"].items() if k in DEFAULTS})
    if project:
        for p, vals in d["projects"].items():
            if _same(p, project):
                out.update({k: v for k, v in vals.items() if k in DEFAULTS})
    return out


def default(name: str, given: Any, project: str | None = None) -> Any:
    """The value a call gave, else the saved default, else the standard one."""
    return given if given is not None else defaults(_norm_project(project))[name]


# ------------------------------------------------------------------ commands

PLACEHOLDER = re.compile(r"\{([A-Za-z_][A-Za-z0-9_]*)\}")


def _find_command(data: dict[str, Any], name: str) -> dict[str, Any] | None:
    return next((c for c in data["commands"] if c["name"].casefold() == (name or "").strip().casefold()), None)


def save_command(name: str, steps: list[dict[str, Any]], description: str = "", params: list[dict[str, Any]] | None = None,
                 project: str | None = None, known_tools: set[str] | None = None,
                 forbidden: set[str] = frozenset()) -> dict[str, Any]:
    name = (name or "").strip()
    if not name:
        raise LibraryError("Give the command a name.")
    if not steps:
        raise LibraryError("A command needs at least one step.")
    params = params or []
    declared = {p["name"] for p in params}
    used: set[str] = set()
    for i, s in enumerate(steps, 1):
        tool = s.get("tool", "")
        if tool in forbidden:
            raise LibraryError(f"Step {i}: {tool} cannot be a command step.")
        if known_tools is not None and tool not in known_tools:
            raise LibraryError(f"Step {i}: no tool named '{tool}'.")
        used |= set(PLACEHOLDER.findall(json.dumps(s.get("args", {}), ensure_ascii=False)))
    missing = used - declared
    if missing:
        raise LibraryError(f"Declare these placeholders in params: {', '.join(sorted(missing))}")
    data = load()
    old = _find_command(data, name)
    cmd = {"name": name, "description": description.strip(), "project": _norm_project(project), "params": params,
           "steps": [{"tool": s["tool"], "args": s.get("args", {})} for s in steps],
           "created": old["created"] if old else _now(), "updated": _now(),
           "runs": old.get("runs", 0) if old else 0, "last_run": old.get("last_run") if old else None,
           "last_ok": old.get("last_ok") if old else None}
    if old:
        data["commands"][data["commands"].index(old)] = cmd
    else:
        data["commands"].append(cmd)
    save(data)
    return {"status": "replaced" if old else "saved", "command": cmd}


def get_command(name: str) -> dict[str, Any]:
    cmd = _find_command(load(), name)
    if cmd is None:
        raise LibraryError(f"No saved command '{name}'. See list_commands.")
    return cmd


def delete_command(name: str) -> dict[str, Any]:
    data = load()
    cmd = _find_command(data, name)
    if cmd is None:
        raise LibraryError(f"No saved command '{name}'. See list_commands.")
    data["commands"].remove(cmd)
    save(data)
    return {"status": "removed", "name": cmd["name"]}


def list_commands(project: str | None = None) -> list[dict[str, Any]]:
    project = _norm_project(project)
    return [c for c in load()["commands"] if not project or not c.get("project") or _same(c["project"], project)]


def fill_args(cmd: dict[str, Any], values: dict[str, Any] | None) -> list[dict[str, Any]]:
    """Steps with every {placeholder} replaced. A string that is only '{name}' takes the value as is
    (a number or a list stays a number or a list)."""
    values = dict(values or {})
    for p in cmd.get("params", []):
        if p["name"] not in values:
            if "default" in p and p["default"] is not None:
                values[p["name"]] = p["default"]
            else:
                raise LibraryError(f"'{cmd['name']}' needs a value for {p['name']}"
                                   + (f" ({p['description']})" if p.get("description") else ""))

    def sub(v: Any) -> Any:
        if isinstance(v, str):
            whole = PLACEHOLDER.fullmatch(v)
            if whole:
                return values[whole.group(1)]
            return PLACEHOLDER.sub(lambda m: str(values[m.group(1)]), v)
        if isinstance(v, list):
            return [sub(x) for x in v]
        if isinstance(v, dict):
            return {k: sub(x) for k, x in v.items()}
        return v

    return [{"tool": s["tool"], "args": sub(s.get("args", {}))} for s in cmd["steps"]]


def record_run(name: str, ok: bool) -> None:
    data = load()
    cmd = _find_command(data, name)
    if cmd is not None:
        cmd["runs"] = cmd.get("runs", 0) + 1
        cmd["last_run"] = _now()
        cmd["last_ok"] = ok
        save(data)


# ------------------------------------------------------------------ share with the team


def export(path: Path, project: str | None = None, what: str = "all") -> dict[str, Any]:
    """Write rules / defaults / commands to a file a colleague can import."""
    project = _norm_project(project)
    data = load()

    def keep(item_project: str | None) -> bool:
        return project is None or not item_project or _same(item_project, project)

    out = {"kh_elec_library": VERSION, "exported": _now(), "project": project, "rules": [], "defaults": {"global": {}, "projects": {}},
           "commands": []}
    if what in ("all", "rules"):
        out["rules"] = [r for r in data["rules"] if keep(r.get("project"))]
        out["defaults"] = {"global": data["defaults"]["global"],
                           "projects": {p: v for p, v in data["defaults"]["projects"].items() if keep(p)}}
    if what in ("all", "commands"):
        out["commands"] = [c for c in data["commands"] if keep(c.get("project"))]
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(out, indent=1, ensure_ascii=False), "utf-8")
    return {"path": str(path), "rules": len(out["rules"]), "commands": len(out["commands"])}


def import_file(path: str, apply: bool = False) -> dict[str, Any]:
    """Preview (apply=False) or merge a library file: rules are added when new, commands with the
    same name are replaced, defaults are overwritten key by key."""
    p = Path(path).expanduser()
    try:
        incoming = json.loads(p.read_text("utf-8-sig"))
    except (OSError, ValueError) as e:
        raise LibraryError(f"cannot read {p}: {e}") from e
    if not isinstance(incoming, dict) or not ({"rules", "commands", "defaults"} & incoming.keys()):
        raise LibraryError(f"{p.name} is not a KH Elec. library file.")
    data = load()
    new_rules = [r for r in incoming.get("rules", []) if r.get("text") and not any(
        x["text"].casefold() == r["text"].casefold() and _same(x.get("project"), r.get("project")) for x in data["rules"])]
    cmds = [c for c in incoming.get("commands", []) if c.get("name") and c.get("steps")]
    replaced = [c["name"] for c in cmds if _find_command(data, c["name"])]
    inc_defaults = incoming.get("defaults") or {}
    out = {"file": str(p), "new_rules": [r["text"] for r in new_rules], "commands": [c["name"] for c in cmds],
           "commands_replaced": replaced, "defaults": inc_defaults}
    if not apply:
        out["next"] = "Show this to the user. If it is right, call again with apply=true."
        return out
    for r in new_rules:
        data["rules"].append({"id": _next_id(data["rules"]), "text": r["text"],
                              "kind": r.get("kind") if r.get("kind") in KINDS else "preference",
                              "project": _norm_project(r.get("project")), "fix": r.get("fix"),
                              "created": _now(), "updated": _now()})
    for c in cmds:
        old = _find_command(data, c["name"])
        c = {**c, "runs": 0, "last_run": None, "last_ok": None, "updated": _now()}
        if old:
            data["commands"][data["commands"].index(old)] = c
        else:
            data["commands"].append(c)
    for k, v in (inc_defaults.get("global") or {}).items():
        if k in DEFAULTS:
            data["defaults"]["global"][k] = _check_default(k, v)
    for proj, vals in (inc_defaults.get("projects") or {}).items():
        target = data["defaults"]["projects"].setdefault(proj, {})
        target.update({k: _check_default(k, v) for k, v in (vals or {}).items() if k in DEFAULTS})
    out["saved"] = str(save(data))
    return out
