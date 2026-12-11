"""Search the user's own copy of an electrical code (NEC / NFPA 70, the Egyptian code, ...).

The code text is copyrighted, so it is never bundled: the user imports the PDF / Markdown they
own, and an index (sections with their text and page) is kept on their PC in
<KH-Elec>/data/codes/<code>-<edition>.json. The AI then answers with the section number and page.

Recognised headings (NEC style, also works for most codes that number sections the same way):
    ARTICLE 392 Cable Trays
    392.22 Number of Conductors or Cables. <text>
    Table 392.22(A) Allowable Cable Fill Area ...     Chapter 9 Table 1 ...
Page labels: the printed "70-123" page footer when found, else the PDF page number. In Markdown,
a line that is only a page label ("70-123", "Page 12", "<!-- page 12 -->") starts a new page.
"""

from __future__ import annotations

import json
import math
import re
from datetime import date
from pathlib import Path
from typing import Any

from . import calculations as calc


class CodeError(calc.CalcError):
    pass


ARTICLE = re.compile(r"^\s*ARTICLE\s+(\d{2,4})\b[\s.:\-–—]*(.*)$", re.I)
SECTION = re.compile(r"^\s*(\d{2,4}\.\d{1,3})\s+([A-Z(][^.]{1,120})\.\s*(.*)$")
TABLE = re.compile(r"^\s*(?:(Chapter\s+\d+\s+)?Table)\s+((?:\d{2,4}\.\d{1,3}|\d+)(?:\([A-Za-z0-9]+\))*)\s*(.*)$", re.I)
PAGE_MARK = re.compile(r"^\s*(?:<!--\s*page\s*(\S+)\s*-->|page\s+(\d+)|(\d{2,3}[-–]\d{1,4}))\s*$", re.I)
PAGE_FOOTER = re.compile(r"\b(70[-–]\d{1,4})\b")
REF = re.compile(r"^(?:table\s+|chapter\s+\d+\s+table\s+)?(\d{2,4}(?:\.\d{1,3})?(?:\([A-Za-z0-9]+\))*)$", re.I)
WORD = re.compile(r"[a-z0-9]+(?:\.[0-9]+)?", re.I)


def codes_dir() -> Path:
    return calc.user_data_dir() / "codes"


def _slug(code: str, edition: str) -> str:
    return re.sub(r"[^a-z0-9]+", "-", f"{code}-{edition}".lower()).strip("-")


# ------------------------------------------------------------------ reading the document


def _pages(path: Path) -> list[tuple[str, str]]:
    """[(page label, text)]"""
    suffix = path.suffix.lower()
    if suffix == ".pdf":
        try:
            from pypdf import PdfReader
        except ImportError as e:  # pragma: no cover - bundled with the installer
            raise CodeError("PDF support (pypdf) is not installed.") from e
        try:
            reader = PdfReader(str(path))
        except Exception as e:  # noqa: BLE001 - pypdf raises many kinds
            raise CodeError(f"cannot read {path.name}: {e}") from e
        if reader.is_encrypted:
            raise CodeError(f"{path.name} is password protected; open it and save an unprotected copy.")
        out = []
        for i, page in enumerate(reader.pages, 1):
            text = page.extract_text() or ""
            footer = PAGE_FOOTER.findall(text[-200:] + " " + text[:200])
            out.append((footer[-1].replace("–", "-") if footer else str(i), text))
        if not any(t.strip() for _, t in out):
            raise CodeError(f"{path.name} has no text layer (a scanned PDF). Convert it with OCR first.")
        return out
    if suffix in (".md", ".txt", ".markdown"):
        text = path.read_text("utf-8", errors="replace")
        out, label, buf = [], "1", []
        for line in text.splitlines():
            m = PAGE_MARK.match(line)
            if m:
                out.append((label, "\n".join(buf)))
                label, buf = next(g for g in m.groups() if g).replace("–", "-"), []
            else:
                buf.append(line)
        out.append((label, "\n".join(buf)))
        return [(p, t) for p, t in out if t.strip()]
    raise CodeError("Use a .pdf, .md or .txt file.")


def _clean(line: str) -> str:
    return re.sub(r"[*_#>`|]+", " ", line).strip()


def parse(path: str | Path) -> list[dict[str, Any]]:
    """Sections in document order: {ref, kind (article / section / table), title, page, text}."""
    p = Path(path).expanduser()
    if not p.is_file():
        raise CodeError(f"File not found: {p}")
    sections: list[dict[str, Any]] = []
    article: str | None = None
    current: dict[str, Any] | None = None

    def start(ref: str, kind: str, title: str, page: str, first: str = "") -> dict[str, Any]:
        s = {"ref": ref, "kind": kind, "title": title.strip(" .:-–—")[:160], "page": page, "lines": [first] if first else []}
        sections.append(s)
        return s

    for page, text in _pages(p):
        for raw in text.splitlines():
            line = _clean(raw)
            if not line:
                continue
            if m := ARTICLE.match(line):
                article = m.group(1)
                current = start(f"Article {article}", "article", m.group(2), page)
                continue
            if m := TABLE.match(line):
                ref = ("Chapter 9 " if m.group(1) else "") + "Table " + m.group(2)
                current = start(ref, "table", m.group(3), page)
                continue
            m = SECTION.match(line)
            if m and (article is None or m.group(1).split(".")[0] == article):
                current = start(m.group(1), "section", m.group(2), page, m.group(3))
                continue
            if current is not None:
                current["lines"].append(line)
    out = []
    for s in sections:
        s["text"] = re.sub(r"[ \t]+", " ", "\n".join(s.pop("lines"))).strip()
        out.append(s)
    return out


# ------------------------------------------------------------------ the index on the user's PC


def import_document(path: str, code: str = "NEC", edition: str = "", apply: bool = False) -> dict[str, Any]:
    code = (code or "").strip() or "NEC"
    edition = (edition or "").strip()
    sections = parse(path)
    counts = {k: sum(1 for s in sections if s["kind"] == k) for k in ("article", "section", "table")}
    out: dict[str, Any] = {
        "file": str(Path(path).expanduser()), "code": code, "edition": edition, "found": counts,
        "sample": [{k: s[k] for k in ("ref", "title", "page")} for s in sections if s["kind"] != "article"][:12],
    }
    if counts["section"] + counts["table"] == 0:
        raise CodeError("No numbered sections found (like '392.22 Title.'). Is this the code text?")
    if not apply:
        out["next"] = "Show this to the user. If it looks right, call again with apply=true."
        return out
    target = codes_dir() / (_slug(code, edition) + ".json")
    target.parent.mkdir(parents=True, exist_ok=True)
    tmp = target.with_suffix(".tmp")
    tmp.write_text(json.dumps({"code": code, "edition": edition, "source_file": Path(path).name,
                               "imported": date.today().isoformat(), "sections": sections}, ensure_ascii=False), "utf-8")
    tmp.replace(target)
    _cache.pop(str(target), None)
    out["saved"] = str(target)
    return out


_cache: dict[str, tuple[float, dict[str, Any]]] = {}


def _load_all() -> list[dict[str, Any]]:
    docs = []
    d = codes_dir()
    for f in sorted(d.glob("*.json")) if d.is_dir() else []:
        mtime = f.stat().st_mtime
        hit = _cache.get(str(f))
        if not hit or hit[0] != mtime:
            try:
                hit = (mtime, json.loads(f.read_text("utf-8")))
            except (OSError, ValueError):
                continue
            _cache[str(f)] = hit
        docs.append({**hit[1], "_file": f})
    return docs


def documents() -> list[dict[str, Any]]:
    return [{"code": d["code"], "edition": d.get("edition", ""), "sections": len(d["sections"]),
             "source_file": d.get("source_file"), "imported": d.get("imported"), "index": str(d["_file"])}
            for d in _load_all()]


def _pick(code: str | None) -> list[dict[str, Any]]:
    docs = _load_all()
    if not docs:
        raise CodeError("No code imported yet. Ask the user for their copy (PDF or Markdown) and use import_code_document.")
    if code:
        want = code.strip().lower()
        chosen = [d for d in docs if want in (d["code"].lower(), _slug(d["code"], d.get("edition", "")),
                                              f"{d['code']} {d.get('edition', '')}".lower().strip())]
        if not chosen:
            raise CodeError(f"No imported code '{code}'. Imported: " + ", ".join(f"{d['code']} {d.get('edition', '')}".strip() for d in docs))
        return chosen
    return docs


def _norm_ref(text: str) -> str:
    return re.sub(r"\s+", "", text).lower().replace("chapter9", "")


def _snippet(text: str, words: list[str], width: int = 320) -> str:
    low = text.lower()
    hits = [low.find(w) for w in words if low.find(w) >= 0]
    at = max(0, min(hits) - 80) if hits else 0
    s = text[at:at + width].replace("\n", " ")
    return ("…" if at else "") + s + ("…" if at + width < len(text) else "")


def _hit(doc: dict[str, Any], s: dict[str, Any], words: list[str], score: float | None = None) -> dict[str, Any]:
    out = {"code": doc["code"], "edition": doc.get("edition", ""), "ref": s["ref"], "kind": s["kind"],
           "title": s["title"], "page": s["page"], "snippet": _snippet(s["text"], words)}
    if score is not None:
        out["score"] = round(score, 2)
    return out


def search(query: str, code: str | None = None, limit: int = 8) -> dict[str, Any]:
    query = (query or "").strip()
    if not query:
        raise CodeError("Give words or a section number to search for.")
    docs = _pick(code)
    limit = max(1, min(limit, 25))
    # a section / table number: exact (and its subsections) first
    ref = REF.match(query)
    if ref:
        key = _norm_ref(query)
        hits = [_hit(d, s, []) for d in docs for s in d["sections"]
                if _norm_ref(s["ref"]).replace("table", "") in (key.replace("table", ""),)
                or (s["kind"] != "article" and _norm_ref(s["ref"]).replace("table", "").startswith(key.replace("table", "") + "("))]
        if hits:
            return {"query": query, "results": hits[:limit]}
    words = [w.lower() for w in WORD.findall(query) if len(w) > 1 or w.isdigit()]
    if not words:
        raise CodeError("Give words or a section number to search for.")
    results = []
    for d in docs:
        n = len(d["sections"]) or 1
        df = {w: sum(1 for s in d["sections"] if w in (s["title"] + " " + s["text"]).lower()) for w in words}
        for s in d["sections"]:
            body = s["text"].lower()
            title = s["title"].lower()
            matched = [w for w in words if w in body or w in title]
            if len(matched) < max(1, math.ceil(len(words) * 0.6)):
                continue
            score = 0.0
            for w in matched:
                idf = math.log(1 + n / (1 + df[w]))
                score += idf * (math.log(1 + body.count(w)) + (2.0 if w in title else 0.0))
            score *= len(matched) / len(words)
            results.append((score, d, s))
    results.sort(key=lambda r: -r[0])
    return {"query": query, "results": [_hit(d, s, words, sc) for sc, d, s in results[:limit]]}


def section(ref: str, code: str | None = None, max_chars: int = 6000) -> dict[str, Any]:
    key = _norm_ref(ref).replace("table", "")
    want_table = "table" in ref.lower()
    found = [(d, s) for d in _pick(code) for s in d["sections"] if _norm_ref(s["ref"]).replace("table", "") == key]
    found.sort(key=lambda ds: (ds[1]["kind"] == "table") != want_table)  # '392.22' = the section, 'Table 392.22' = the table
    if found:
        d, s = found[0]
        text = s["text"]
        return {"code": d["code"], "edition": d.get("edition", ""), "ref": s["ref"], "title": s["title"],
                "page": s["page"], "text": text[:max_chars], "truncated": len(text) > max_chars}
    raise CodeError(f"Section {ref} not found. Try search_code with words from it.")
