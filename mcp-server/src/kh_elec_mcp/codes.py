"""Search the user's own copy of an electrical code (NEC / NFPA 70, the Egyptian code, ...).

The code text is copyrighted, so it is never bundled: the user imports the PDF / Markdown they
own, and an index (sections with their text and page) is kept on their PC in
<KH-Elec>/data/codes/<code>-<edition>.json. The AI then answers with the section number and page.

Recognised headings (NEC style, also works for most codes that number sections the same way):
    ARTICLE 392 Cable Trays
    392.22 Number of Conductors or Cables. <text>
    Table 392.22(A) Allowable Cable Fill Area ...     Chapter 9 Table 1 ...
    Article                       (the NEC Handbook prints the word on its own line,
    392 Cable Trays                then the number and title)
Page labels: the printed "70-123" page footer when found, else the PDF page number. In Markdown,
a line that is only a page label ("70-123", "Page 12", "<!-- page 12 -->") or a running page
header ("National Electrical Code Handbook 2017 391", "392 2017 National Electrical Code Handbook")
starts a new page. Running heads ("Article 392 ● Cable Trays 392.22"), scan marks and the tables
of contents are skipped; when a heading appears twice the copy with the most text is kept.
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


ARTICLE = re.compile(r"^\s*ARTICLE\s+(\d{2,4})\b[\s.:\-–—]*(.*)$")       # upper case only: "Article 392 for" is text
ARTICLE_WORD = re.compile(r"^\s*article\s*$", re.I)
ARTICLE_NEXT = re.compile(r"^\s*(\d{2,4})\s+([A-Z].{2,120})$")
SECTION = re.compile(r"^\s*(\d{2,4}\.\d{1,3})\s+([A-Z(][^.]{1,120})\.\s*(.*)$")
TABLE = re.compile(r"^\s*(?:(Chapter\s+\d+\s+)?Table)\s+((?:\d{2,4}\.\d{1,3}|\d+[A-Z]?)(?:\([A-Za-z0-9]+\))*)\s*(.*)$", re.I)
_PAGE_NO = r"(\d{1,4}|[ivxlcdm]{1,6}|[A-Z]\d{1,3})"
PAGE_HEAD = re.compile(r"^\s*(?:" + _PAGE_NO + r"\s+(?:19|20)\d\d\s+[A-Za-z][A-Za-z .,&-]{3,80}(?:Handbook|Code)"
                       r"|[A-Za-z][A-Za-z .,&-]{3,80}(?:Handbook|Code)\s+(?:19|20)\d\d\s+" + _PAGE_NO + r")\s*$")
SUBSECTION = re.compile(r"^\s*\((?:[A-Za-z]|\d{1,2})\)\s+[A-Z][a-z]+(?:[ ,-]+[A-Za-z]+)*[.]?")
HEAD_START = re.compile(r"^\s*(\d{2,4}\.\d{1,3})\s+([A-Z][^.]{1,100})$")
HEAD_CONT = re.compile(r"^\s*([A-Za-z][^.(]{0,80})\.\s*(.*)$")
PART = re.compile(r"^\s*Part\s+([IVX]{1,5})\.\s+([A-Z][^.]{2,100})$")
ANNEX = re.compile(r"^\s*(?:Informative\s+)?Annex\s+([A-Z])(?:\s+([A-Z][^.]{2,100}))?$")
INDEX_START = re.compile(r"^\s*(?:[-–—]\s*A\s*[-–—]|A)\s*$")
SCAN_MARK = re.compile(r"^(?=.*\b(?=[A-F0-9]*[A-F])(?=[A-F0-9]*\d)[A-F0-9]{2,}\b)[A-F0-9 -]{8,}$")  # 'D60B35 2 8 40C0B 29'

TOC_TAIL = re.compile(r"\s(\d{1,4})$")
PAGE_MARK = re.compile(r"^\s*(?:<!--\s*page\s*(\S+)\s*-->|page\s+(\d+)|(\d{2,3}[-–]\d{1,4}))\s*$", re.I)
PAGE_FOOTER = re.compile(r"\b(70[-–]\d{1,4})\b")
REF = re.compile(r"^(?:(?:table\s+|chapter\s+\d+\s+table\s+)\d{1,4}[A-Z]?|\d{2,4})(?:\.\d{1,3})?(?:\([A-Za-z0-9]+\))*$", re.I)
PREFIX = re.compile(r"^\s*(?:section|sec\.?|clause|§+)\s*(?=\d)", re.I)
ARTICLE_Q = re.compile(r"^\s*(?:article|art\.?)\s*(\d{2,4})\s*$", re.I)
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
            m = PAGE_MARK.match(line) or PAGE_HEAD.match(line)
            if m:
                out.append((label, "\n".join(buf)))
                label, buf = next(g for g in m.groups() if g).replace("–", "-"), []
            else:
                buf.append(line)
        out.append((label, "\n".join(buf)))
        return _unheaded_pages([(p, t) for p, t in out if t.strip()])
    raise CodeError("Use a .pdf, .md or .txt file.")


def _unheaded_pages(pages: list[tuple[str, str]]) -> list[tuple[str, str]]:
    """An article's first page prints no running header, so its text sits under the previous page's
    label. When the labels jump one page (T45 -> 2, 66 -> 68), the missing page starts at the
    'Article' heading on that page."""
    out: list[tuple[str, str]] = []
    for i, (label, text) in enumerate(pages):
        nxt = pages[i + 1][0] if i + 1 < len(pages) else None
        gap = None
        if nxt and nxt.isdigit():
            n = int(nxt)
            if (label.isdigit() and int(label) == n - 2) or (not label.isdigit() and n == 2):
                gap = str(n - 1)
        if gap:
            lines = text.split("\n")
            at = next((j for j in range(len(lines) - 1, -1, -1)
                       if ARTICLE_WORD.match(_clean(lines[j])) and j + 1 < len(lines)
                       and ARTICLE_NEXT.match(_clean(lines[j + 1]))), None)
            if at is not None:
                out += [(label, "\n".join(lines[:at])), (gap, "\n".join(lines[at:]))]
                continue
        out.append((label, text))
    return out


def _clean(line: str) -> str:
    return re.sub(r"[*_#>`|]+", " ", line).strip()


def _rank(s: dict[str, Any]) -> tuple[bool, int]:
    """Of two copies of a heading keep the one in the body (numbered page, not the front matter's
    revision notes on pages i, T7, ...) with the most text."""
    body = s["page"].isdigit() or bool(re.match(r"^\d+-\d+$", s["page"]))
    if s["kind"] == "part":  # the article's contents list names its parts first; the real heading comes later
        return body, s["_n"]
    return body, len(s["text"])


NOT_TITLE = {"through", "and", "or", "shall", "is", "are", "as", "for", "in", "of", "to", "with", "where", "if",
             "the", "applies", "apply", "must", "may", "can", "was", "were", "has", "have", "be"}


def _table_title(title: str) -> bool:
    """'Table 310.16 shall ...' / 'Table 310.15(B)(16) Through' are sentences, not a table heading."""
    if not title:
        return True
    first = title.split()[0].lower().strip(",.;:")
    return (title[0].isupper() or title[0] == "(") and first not in NOT_TITLE


def parse(path: str | Path) -> list[dict[str, Any]]:
    """Sections in document order: {ref, kind (article / section / table), title, page, text}."""
    p = Path(path).expanduser()
    if not p.is_file():
        raise CodeError(f"File not found: {p}")
    sections: list[dict[str, Any]] = []
    article: str | None = None
    current: dict[str, Any] | None = None

    def start(ref: str, kind: str, title: str, page: str, first: str = "") -> dict[str, Any]:
        s = {"ref": ref, "kind": kind, "title": title.strip(" .:-–—")[:160], "page": page,
             "lines": [(first, page)] if first else []}
        s["_n"] = len(sections)
        sections.append(s)
        return s

    pending_article = False
    flat = [(page, _clean(raw)) for page, text in _pages(p) for raw in text.splitlines()]
    flat = [(pg, ln) for pg, ln in flat if ln and "●" not in ln and not SCAN_MARK.match(ln)]
    skip = -1
    last_section: dict[str, Any] | None = None
    for i, (page, line) in enumerate(flat):
        if i == skip:
            continue
        if line.lower() == "index" and sections and i + 1 < len(flat) and INDEX_START.match(flat[i + 1][1]):
            break  # the alphabetical index at the end: every word, no requirements
        if (m := PART.match(line)) and article:
            current = start(f"Article {article} Part {m.group(1)}", "part", m.group(2), page)
            continue
        if m := ANNEX.match(line):
            article = ""  # no numbered sections inside an annex
            current = start(f"Annex {m.group(1)}", "annex", m.group(2) or "", page)
            continue
        if pending_article:
            pending_article = False
            if m := ARTICLE_NEXT.match(line):
                article, last_section = m.group(1), None
                current = start(f"Article {article}", "article", m.group(2), page)
                continue
        if ARTICLE_WORD.match(line):
            pending_article = True
            continue
        if m := ARTICLE.match(line):
            article, last_section = m.group(1), None
            current = start(f"Article {article}", "article", m.group(2), page)
            continue
        m = TABLE.match(line)
        if m and current is not None and current["kind"] == "table" and m.group(3).lower().startswith("continued") \
                and _norm_ref(current["ref"]).endswith(_norm_ref(m.group(2)).lower()):
            continue  # "Table 310.104(A) Continued" on the next page: same table
        if m and _table_title(m.group(3)):
            num = re.sub(r"\(([a-z0-9]+)\)", lambda g: "(" + g.group(1).upper() + ")", m.group(2))
            # NEC tables numbered without an article (Table 1, Table 5A) are the Chapter 9 tables
            ref = ("Chapter 9 " if m.group(1) or "." not in num else "") + "Table " + num
            current = start(ref, "table", m.group(3), page)
            continue
        m = SECTION.match(line)
        if not m and (h := HEAD_START.match(line)) and i + 1 < len(flat):
            # the title wraps: "210.8 Ground-Fault Circuit-Interrupter Protection for" / "Personnel. Ground-..."
            nxt = flat[i + 1][1]
            c = HEAD_CONT.match(nxt)
            if c and not SECTION.match(nxt) and not HEAD_START.match(nxt):
                joined = h.group(2)[:-1] + c.group(1) if h.group(2).endswith("-") else h.group(2) + " " + c.group(1)
                m = SECTION.match(f"{h.group(1)} {joined}. {c.group(2)}")
                if m and (article is None or m.group(1).split(".")[0] == article):
                    skip = i + 1
        if m and (article is None or m.group(1).split(".")[0] == article):
            current = last_section = start(m.group(1), "section", m.group(2), page, m.group(3))
            continue
        if current is not None and current["kind"] == "table" and last_section is not None and SUBSECTION.match(line):
            current = last_section  # "(B) Number of Single-Conductor Cables. ..." after a table printed mid-section
        if current is not None:
            current["lines"].append((line, page))
    best: dict[tuple[str, str], dict[str, Any]] = {}
    for s in sections:
        parts, marks, at, last = [], [], 0, s["page"]
        for ln, pg in s.pop("lines"):
            ln = re.sub(r"[ \t]+", " ", ln).strip()
            if pg != last:
                marks.append([at, pg])  # text from this offset on is on page pg
                last = pg
            parts.append(ln)
            at += len(ln) + 1
        s["text"] = "\n".join(parts)
        if marks:
            s["page_marks"] = marks
        if not s["text"] and TOC_TAIL.search(s["title"]):  # a table-of-contents line ("Table 8 Conductor Properties 1115")
            continue
        key = (s["kind"], s["ref"].lower())
        if key not in best or _rank(s) > _rank(best[key]):
            best[key] = s
    keep = {id(s) for s in best.values()}
    part = None
    for s in sections:
        s.pop("_n", None)
        if id(s) not in keep:
            continue
        if s["kind"] == "part":
            part = s
            s["contains"] = []
        elif s["kind"] == "section" and part is not None:
            part["contains"].append(s["ref"])
        elif s["kind"] in ("article", "annex"):
            part = None
    return [s for s in sections if id(s) in keep]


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


def _split_sub(ref: str) -> tuple[str, str | None]:
    """'250.122(B)(1)' -> ('250.122', '(B)(1)')"""
    m = re.match(r"^\s*(\d{2,4}\.\d{1,3})((?:\([A-Za-z0-9]+\))+)\s*$", ref)
    return (m.group(1), m.group(2)) if m else (ref, None)


def _sub_at(text: str, sub: str) -> int | None:
    """Where '(B)' (or '(B)(1)': '(B)' then its '(1)') starts in the section text, at a line start."""
    at = 0
    for part in re.findall(r"\([A-Za-z0-9]+\)", sub):
        m = re.compile(r"(?:^|\n)\s*" + re.escape(part) + r"\s").search(text, at)
        if not m:
            return None
        at = m.start() + (1 if text[m.start()] == "\n" else 0)
    return at


def _norm_ref(text: str) -> str:
    return re.sub(r"\s+", "", text).lower().replace("chapter9", "")


def page_at(s: dict[str, Any], offset: int) -> str:
    """Printed page of the text at this offset of a section (sections can run over several pages)."""
    page = s["page"]
    for at, pg in s.get("page_marks", []):
        if at > offset:
            break
        page = pg
    return page


def _first_hit(text: str, words: list[str]) -> int:
    low = text.lower()
    hits = [low.find(w) for w in words if low.find(w) >= 0]
    return min(hits) if hits else 0


def _snippet(text: str, words: list[str], width: int = 320) -> str:
    at = max(0, _first_hit(text, words) - 80)
    s = text[at:at + width].replace("\n", " ")
    return ("…" if at else "") + s + ("…" if at + width < len(text) else "")


def _hit(doc: dict[str, Any], s: dict[str, Any], words: list[str], score: float | None = None) -> dict[str, Any]:
    out = {"code": doc["code"], "edition": doc.get("edition", ""), "ref": s["ref"], "kind": s["kind"],
           "title": s["title"], "page": page_at(s, _first_hit(s["text"], words)), "snippet": _snippet(s["text"], words)}
    if score is not None:
        out["score"] = round(score, 2)
    return out


def search(query: str, code: str | None = None, limit: int = 8) -> dict[str, Any]:
    query = (query or "").strip()
    if not query:
        raise CodeError("Give words or a section number to search for.")
    docs = _pick(code)
    limit = max(1, min(limit, 25))
    query = PREFIX.sub("", query).strip() or query          # "Section 90.2", "Sec. 250.122", "§ 210.8"
    if m := ARTICLE_Q.match(query):                          # "Article 90", "Art. 392"
        hits = [_hit(d, s, []) for d in docs for s in d["sections"]
                if s["kind"] == "article" and s["ref"].lower() == f"article {m.group(1)}"]
        if hits:
            return {"query": query, "results": hits[:limit]}
    # a section / table number: exact (and its subsections) first
    ref = REF.match(query)
    if ref:
        key = _norm_ref(query).replace("table", "")
        hits = [_hit(d, s, []) for d in docs for s in d["sections"]
                if _norm_ref(s["ref"]).replace("table", "") == key
                or (s["kind"] != "article" and _norm_ref(s["ref"]).replace("table", "").startswith(key + "("))]
        base, sub = _split_sub(query)
        if sub and "table" not in query.lower():  # '392.22(B)(1)': the part of 392.22 first, then same-numbered tables
            parts = []
            for d in docs:
                for s in d["sections"]:
                    if s["kind"] == "section" and _norm_ref(s["ref"]) == _norm_ref(base):
                        at = _sub_at(s["text"], sub)
                        if at is not None:
                            parts.append({**_hit(d, s, []), "ref": s["ref"] + sub, "part_of": s["ref"],
                                          "page": page_at(s, at), "snippet": _snippet(s["text"][at:], [])})
            hits = parts + hits
        if hits:
            return {"query": query, "results": hits[:limit]}
    words = [w.lower() for w in WORD.findall(query) if len(w) > 1 or w.isdigit()]
    if not words:
        raise CodeError("Give words or a section number to search for.")
    results = []
    phrase = re.compile(r"[^a-z0-9]+".join(map(re.escape, words))) if len(words) > 1 else None
    for d in docs:
        n = len(d["sections"]) or 1
        df = {w: sum(1 for s in d["sections"] if w in (s["title"] + " " + s["text"]).lower()) for w in words}
        for s in d["sections"]:
            body = s["text"].lower()
            title = (s["ref"] + " " + s["title"]).lower()   # 'article 705 part iv microgrid systems'

            matched = [w for w in words if w in body or w in title]
            if len(matched) < max(1, math.ceil(len(words) * 0.6)):
                continue
            score = 0.0
            for w in matched:
                idf = math.log(1 + n / (1 + df[w]))
                score += idf * (math.log(1 + body.count(w)) + (2.0 if w in title else 0.0))
            score *= len(matched) / len(words)
            at = None
            if phrase:  # the words together, in this order ('Part IV. Microgrid Systems'): well ahead
                if phrase.search(title):
                    score += 20
                    at = 0
                elif m := phrase.search(body):
                    score += 10
                    at = m.start()
            results.append((score, d, s, at))
    results.sort(key=lambda r: -r[0])
    out = []
    for sc, d, s, at in results[:limit]:
        h = _hit(d, s, words, sc)
        if at:
            h["page"] = page_at(s, at)
            h["snippet"] = _snippet(s["text"][at:], [])
        out.append(h)
    return {"query": query, "results": out}


def section(ref: str, code: str | None = None, max_chars: int = 6000) -> dict[str, Any]:
    key = _norm_ref(ref).replace("table", "")
    want_table = "table" in ref.lower()
    found = [(d, s) for d in _pick(code) for s in d["sections"] if _norm_ref(s["ref"]).replace("table", "") == key]
    found.sort(key=lambda ds: (ds[1]["kind"] == "table") != want_table)  # '392.22' = the section, 'Table 392.22' = the table
    focus = None
    if found and not want_table and found[0][1]["kind"] == "table" and _split_sub(ref)[1]:
        found = []  # '392.22(B)(1)' means the subsection, not Table 392.22(B)(1)
    if not found:
        base, sub = _split_sub(ref)
        if sub:
            found = [(d, s) for d in _pick(code) for s in d["sections"]
                     if s["kind"] == "section" and _norm_ref(s["ref"]) == _norm_ref(base)]
            focus = sub
    if found:
        d, s = found[0]
        text = s["text"]
        if focus:
            at = _sub_at(text, focus)
            if at is None:
                raise CodeError(f"{ref}: {s['ref']} has no {focus}. Try get_code_section('{s['ref']}').")
            out = section(s["ref"], d["code"] + " " + d.get("edition", ""), max_chars=10**9)
            out.update(ref=ref, part_of=s["ref"], page=page_at(s, at), section_page=s["page"],
                       text=text[at:at + max_chars], truncated=len(text) - at > max_chars)
            return out
        if s.get("contains"):
            text += "\n\nSections in this part: " + ", ".join(s["contains"])
        return {"code": d["code"], "edition": d.get("edition", ""), "ref": s["ref"], "title": s["title"],
                "page": s["page"], "last_page": page_at(s, len(text)), "text": text[:max_chars], "truncated": len(text) > max_chars}
    raise CodeError(f"Section {ref} not found. Try search_code with words from it.")
