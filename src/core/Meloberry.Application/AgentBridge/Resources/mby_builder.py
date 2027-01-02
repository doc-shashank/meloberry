"""Meloberry Python Builder SDK (zero-dependency, stdlib-only, Python 3.10+).

Author Meloberry study sessions in typed Python and emit `./session.json`
with instant client-side validation.
"""

from __future__ import annotations

from dataclasses import dataclass, field
import json
import math
from pathlib import Path
import re
import subprocess
import sys
from typing import Any, Iterator, Sequence

__all__ = ["Session", "Article", "Quiz", "CaseStudy", "blank", "error"]

_SLUG_RE = re.compile(r"^[a-z0-9][a-z0-9_-]{0,31}$")
_CARD_ID_RE = re.compile(r"^[a-z0-9][a-z0-9_-]{0,63}$")
_CARD_URI_RE = re.compile(r"mby://card/([a-zA-Z0-9_-]+)")
_RESERVED_SLUGS = re.compile(r"^[cq][0-9]+$")

_CALLOUT_TONES = {"pearl", "clinical", "warning"}
_TABLE_ALIGNMENTS = {"left", "center", "right"}
_AR_ANSWERS = {"both-explain", "both-no-explain", "a-true-r-false", "a-false-r-true", "both-false"}
_AR_SCHEMES = {"4opt", "5opt"}
_DIFF_MODES = {"fill", "spot-wrong", "rearrange"}
_RELABEL_MODES = {"reveal", "bank", "recall"}
_RELABEL_STYLES = {"solid", "blur", "pixelate", "whiteout"}
_TOLERANCE_MODES = {"absolute", "percent"}
_SPOT_ERROR_SPAN_RE = re.compile(r"\[~~[^~\]]*?\S[^~\]]*?~~(?:\s*->\s*[^\]]+)?\]")
_FILL_BLANK_TOKEN_RE = re.compile(r"\{\{[^{}]*?\S[^{}]*?\}\}")
_QUIZ_TOPICS = {
    "mcq", "flashcard", "fill-blank", "assertion-reason", "spot-error",
    "diff", "mechanism", "relabel", "classify", "match", "numeric",
}


def blank(answer: str, aliases: Sequence[str] | None = None) -> str:
    """Format a fill-in-the-blank token: {{primary | alias1 | alias2}}."""
    parts = [answer.strip()]
    if aliases:
        parts.extend(a.strip() for a in aliases if a and a.strip())
    return "{{" + " | ".join(parts) + "}}"


def error(wrong: str, fix: str | None = None) -> str:
    """Format a spot-error span: [~~wrong~~ -> fix] or [~~wrong~~]."""
    if fix is not None and fix.strip():
        return f"[~~{wrong.strip()}~~ -> {fix.strip()}]"
    return f"[~~{wrong.strip()}~~]"


def _validate_slug(slug: str, label: str, errors: list[str]) -> None:
    if not _SLUG_RE.match(slug):
        errors.append(f"{label}: id '{slug}' must match ^[a-z0-9][a-z0-9_-]{{0,31}}$")
    elif _RESERVED_SLUGS.match(slug):
        errors.append(f"{label}: id '{slug}' conflicts with reserved positional syntax (c<n>/q<n>)")


def _is_blank(value: str | None) -> bool:
    return value is None or not str(value).strip()


def _validate_confined_path(
    workspace: Path,
    rel_path: str,
    ctx: str,
    label: str,
    errors: list[str],
) -> Path | None:
    if _is_blank(rel_path):
        errors.append(f"{ctx}: {label} path cannot be empty.")
        return None
    raw = str(rel_path).strip().replace("\\", "/")
    p = Path(raw)
    if p.is_absolute() or raw.startswith("/") or (len(raw) >= 2 and raw[1] == ":"):
        errors.append(f"{ctx}: {label} '{rel_path}' must be a workspace-relative path.")
        return None
    ws_root = workspace.resolve()
    try:
        resolved = (ws_root / p).resolve()
        resolved.relative_to(ws_root)
    except (OSError, ValueError):
        errors.append(f"{ctx}: {label} '{rel_path}' escapes the workspace directory.")
        return None
    return resolved


def _validate_fill_blanks(text: str, ctx: str, errors: list[str]) -> int:
    if _is_blank(text):
        errors.append(f"{ctx}: fill_blank() text cannot be empty or whitespace.")
        return 0
    i = 0
    n = len(text)
    count = 0
    while i < n:
        if text.startswith("}}", i):
            errors.append(f"{ctx}: unmatched '}}}}' closing delimiter in fill_blank() text.")
            return count
        if text.startswith("{{", i):
            close_idx = text.find("}}", i + 2)
            if close_idx == -1:
                errors.append(f"{ctx}: unclosed '{{{{' delimiter in fill_blank() text.")
                return count
            inner = text[i + 2 : close_idx]
            if "{{" in inner:
                errors.append(f"{ctx}: nested '{{{{' delimiter inside blank token.")
                return count
            answers = [part.strip() for part in inner.split("|")]
            if not any(answers) or any(not a for a in answers):
                errors.append(f"{ctx}: blank token '{{{{{inner}}}}}' must contain non-empty answer text.")
            else:
                count += 1
            i = close_idx + 2
        else:
            i += 1
    if count == 0:
        errors.append(f"{ctx}: fill_blank() text must contain at least one valid {{{{answer}}}} token (use blank()).")
    return count


def _validate_normalized_rect(rect: Any, ctx: str, errors: list[str]) -> list[float] | None:
    """Validate normalized [0.0..1.0] image-fraction coordinates [x, y, w, h]."""
    if not isinstance(rect, Sequence) or isinstance(rect, (str, bytes)) or len(rect) != 4:
        errors.append(f"{ctx}: 'rect' must be a 4-number sequence [x, y, w, h] of normalized 0..1 image fractions.")
        return None
    try:
        x, y, w, h = (float(rect[0]), float(rect[1]), float(rect[2]), float(rect[3]))
    except (TypeError, ValueError):
        errors.append(f"{ctx}: 'rect' values {list(rect)} must be finite numbers in 0..1.")
        return None
    if not all(math.isfinite(v) for v in (x, y, w, h)):
        errors.append(f"{ctx}: 'rect' values must be finite numbers.")
        return None
    if (
        x < 0.0 or y < 0.0 or x >= 1.0 or y >= 1.0
        or w <= 0.0 or h <= 0.0
        or (x + w) > 1.0001 or (y + h) > 1.0001
    ):
        errors.append(
            f"{ctx}: rect [{x}, {y}, {w}, {h}] is out of bounds. "
            "Use normalized 0..1 image fractions (0 <= x,y < 1, w,h > 0, x+w <= 1, y+h <= 1 — not pixels)."
        )
        return None
    return [x, y, w, h]


def _split_gfm_row(line: str) -> list[str]:
    s = line.strip()
    if s.startswith("|"):
        s = s[1:]
    if s.endswith("|") and not s.endswith(r"\|"):
        s = s[:-1]
    cells: list[str] = []
    buf: list[str] = []
    i = 0
    while i < len(s):
        if s[i] == "\\" and i + 1 < len(s) and s[i + 1] == "|":
            buf.append("|")
            i += 2
        elif s[i] == "|":
            cells.append("".join(buf).strip())
            buf = []
            i += 1
        else:
            buf.append(s[i])
            i += 1
    cells.append("".join(buf).strip())
    return cells


def _parse_gfm_table(markdown: str, ctx: str, errors: list[str]) -> tuple[list[str], list[str], list[list[str]]]:
    lines = [ln.strip() for ln in markdown.strip().splitlines() if ln.strip()]
    if len(lines) < 3:
        errors.append(f"{ctx}: Markdown pipe table requires header, separator, and at least 1 data row.")
        return [], [], []
    headers = _split_gfm_row(lines[0])
    sep_cells = _split_gfm_row(lines[1])
    if len(sep_cells) != len(headers):
        errors.append(f"{ctx}: Table separator column count ({len(sep_cells)}) does not match headers ({len(headers)}).")
        return [], [], []
    alignments: list[str] = []
    for cell in sep_cells:
        c = cell.strip()
        if c.startswith(":") and c.endswith(":"):
            alignments.append("center")
        elif c.endswith(":"):
            alignments.append("right")
        else:
            alignments.append("left")
    rows: list[list[str]] = []
    for r_idx, ln in enumerate(lines[2:], start=1):
        row = _split_gfm_row(ln)
        if len(row) != len(headers):
            errors.append(f"{ctx}: Table row {r_idx} has {len(row)} cells, expected {len(headers)}.")
        rows.append(row)
    return headers, alignments, rows


@dataclass
class _SpecEntry:
    spec_id: str
    topic: str
    subtype: str | None = None
    data: dict[str, Any] | None = None
    body_file: str | None = None
    layout_overrides: dict[str, str] | None = None
    notes: str | None = None
    asset_paths: list[str] = field(default_factory=list)
    raw_errors: list[str] = field(default_factory=list)


class _ComponentBase:
    def __init__(self, kind: str, title: str, comp_id: str) -> None:
        self.kind = kind
        self.title = title
        self.id = comp_id
        self.specs: list[_SpecEntry] = []
        self._counts: dict[str, int] = {}

    def _next_id(self, topic: str, explicit_id: str | None) -> str:
        if explicit_id is not None and explicit_id.strip():
            return explicit_id.strip().lower()
        n = self._counts.get(topic, 0) + 1
        self._counts[topic] = n
        short_topic = topic.replace("-", "_")
        suffix = f"_{short_topic}_{n}"
        if len(self.id) + len(suffix) <= 32:
            return f"{self.id}{suffix}"
        keep = max(1, 32 - len(suffix) - 5)
        head = self.id[:keep].rstrip("-_") or "s"
        tail = self.id[-4:].lstrip("-_") or "x"
        return f"{head}_{tail}{suffix}"[:32]

    def __enter__(self):
        return self

    def __exit__(self, exc_type, exc, tb) -> None:
        return None


class Article(_ComponentBase):
    """Article component builder (exposes only the 7 valid article block specs)."""

    def __init__(self, title: str, comp_id: str) -> None:
        super().__init__("article", title, comp_id)

    def text(self, text: str | None = None, *, file: str | None = None, id: str | None = None) -> str:
        sid = self._next_id("text", id)
        errs: list[str] = []
        has_file = not _is_blank(file)
        if text is None and not has_file:
            errs.append(f"{self.id}.{sid}: text() requires 'text' or 'file'.")
        elif text is not None and has_file:
            errs.append(f"{self.id}.{sid}: text() accepts either 'text' or 'file', not both.")
        elif text is not None and _is_blank(text):
            errs.append(f"{self.id}.{sid}: text() content cannot be empty or whitespace.")
        data = {"text": text} if (text is not None and not _is_blank(text)) else None
        self.specs.append(_SpecEntry(sid, "text", data=data, body_file=file if has_file else None, raw_errors=errs))
        return sid

    def image(
        self,
        image_path: str,
        *,
        caption: str | None = None,
        alt: str | None = None,
        id: str | None = None,
    ) -> str:
        sid = self._next_id("image", id)
        errs: list[str] = []
        assets: list[str] = []
        if not image_path or not image_path.strip():
            errs.append(f"{self.id}.{sid}: image() requires a workspace-relative 'image_path'.")
        else:
            assets.append(image_path.strip())
        data: dict[str, Any] = {"imagePath": image_path.strip() if image_path else ""}
        if caption:
            data["caption"] = caption
        if alt:
            data["alt"] = alt
        self.specs.append(_SpecEntry(sid, "image", data=data, asset_paths=assets, raw_errors=errs))
        return sid

    def callout(
        self,
        tone: str = "pearl",
        text: str | None = None,
        *,
        file: str | None = None,
        title: str | None = None,
        id: str | None = None,
    ) -> str:
        sid = self._next_id("callout", id)
        errs: list[str] = []
        t = tone.strip().lower()
        if t not in _CALLOUT_TONES:
            errs.append(f"{self.id}.{sid}: invalid callout tone '{tone}'. Allowed: {sorted(_CALLOUT_TONES)}.")
        has_file = not _is_blank(file)
        if text is None and not has_file:
            errs.append(f"{self.id}.{sid}: callout() requires 'text' or 'file'.")
        elif text is not None and has_file:
            errs.append(f"{self.id}.{sid}: callout() accepts either 'text' or 'file', not both.")
        elif text is not None and _is_blank(text):
            errs.append(f"{self.id}.{sid}: callout() text cannot be empty or whitespace.")
        data: dict[str, Any] = {"tone": t}
        if title:
            data["title"] = title
        if text is not None and not _is_blank(text):
            data["text"] = text.strip()
        self.specs.append(_SpecEntry(sid, "callout", subtype=t, data=data, body_file=file if has_file else None, raw_errors=errs))
        return sid

    def table(
        self,
        markdown: str | None = None,
        *,
        headers: Sequence[str] | None = None,
        rows: Sequence[Sequence[str]] | None = None,
        alignments: Sequence[str] | None = None,
        file: str | None = None,
        title: str | None = None,
        caption: str | None = None,
        hideable_cols: Sequence[int] | None = None,
        sticky_first_col: bool = False,
        footnote: str | None = None,
        id: str | None = None,
    ) -> str:
        sid = self._next_id("table", id)
        errs: list[str] = []
        sources = sum(1 for x in (bool(markdown), bool(headers or rows), bool(file)) if x)
        if sources == 0:
            errs.append(f"{self.id}.{sid}: table() requires 'markdown', 'headers'+'rows', or 'file'.")
        elif sources > 1:
            errs.append(f"{self.id}.{sid}: table() accepts only one of 'markdown', 'headers'+'rows', or 'file'.")

        data: dict[str, Any] = {}
        if title:
            data["title"] = title
        if caption:
            data["caption"] = caption
        if sticky_first_col:
            data["stickyFirstCol"] = True
        if footnote:
            data["footnote"] = footnote.strip()

        if markdown:
            h, a, r = _parse_gfm_table(markdown, f"{self.id}.{sid}", errs)
            data["headers"] = h
            data["alignments"] = a
            data["rows"] = r
        elif headers is not None or rows is not None:
            header_list = [str(c) for c in (headers or [])]
            row_list = [[str(cell) for cell in row] for row in (rows or [])]
            if not header_list:
                errs.append(f"{self.id}.{sid}: table() requires at least 1 header column.")
            if not row_list:
                errs.append(f"{self.id}.{sid}: table() requires at least 1 data row.")
            for r_idx, row in enumerate(row_list, start=1):
                if header_list and len(row) != len(header_list):
                    errs.append(f"{self.id}.{sid}: table() row {r_idx} has {len(row)} cells, expected {len(header_list)}.")
            data["headers"] = header_list
            if alignments:
                align_list = [str(a).strip().lower() for a in alignments]
                if header_list and len(align_list) != len(header_list):
                    errs.append(f"{self.id}.{sid}: table() alignments count ({len(align_list)}) does not match headers ({len(header_list)}).")
                for a_idx, align in enumerate(align_list):
                    if align not in _TABLE_ALIGNMENTS:
                        errs.append(f"{self.id}.{sid}: table() alignment[{a_idx}] '{align}' is invalid. Allowed: {sorted(_TABLE_ALIGNMENTS)}.")
                data["alignments"] = align_list
            data["rows"] = row_list

        if hideable_cols is not None:
            col_indices = [int(c) for c in hideable_cols]
            data["hideableCols"] = col_indices
            col_count = len(data.get("headers", []))
            seen_cols: set[int] = set()
            for col_idx in col_indices:
                if col_idx < 1 or (col_count > 0 and col_idx > col_count):
                    errs.append(
                        f"{self.id}.{sid}: table() hideable_cols index {col_idx} is out of bounds "
                        f"(expected 1..{col_count if col_count > 0 else 'N'})."
                    )
                elif col_idx in seen_cols:
                    errs.append(f"{self.id}.{sid}: duplicate table() hideable_cols index {col_idx}.")
                else:
                    seen_cols.add(col_idx)

        self.specs.append(_SpecEntry(sid, "table", data=data if data else None, body_file=file, raw_errors=errs))
        return sid

    def diagram_explore(
        self,
        image: str,
        *,
        masks: str | None = None,
        boxes: Sequence[dict[str, Any]] | None = None,
        annotations: dict[str | tuple[str, ...], str] | None = None,
        title: str | None = None,
        caption: str | None = None,
        alt: str | None = None,
        id: str | None = None,
    ) -> str:
        sid = self._next_id("diagram-explore", id)
        errs: list[str] = []
        assets: list[str] = []
        if not image or not image.strip():
            errs.append(f"{self.id}.{sid}: diagram_explore() requires 'image'.")
        else:
            assets.append(image.strip())
        if masks and masks.strip():
            assets.append(masks.strip())
        if bool(masks) == bool(boxes):
            errs.append(f"{self.id}.{sid}: diagram_explore() requires either 'masks' OR 'boxes' (not both/neither).")

        hotspots: list[dict[str, Any]] = []
        if boxes:
            for b_idx, b in enumerate(boxes):
                lbl = str(b.get("label", "")).strip()
                rect = b.get("rect")
                rects = b.get("rects")
                note = str(b.get("note", "")).strip()
                if not lbl:
                    errs.append(f"{self.id}.{sid}: diagram_explore() box[{b_idx}] requires a non-empty 'label'.")
                if not note:
                    errs.append(f"{self.id}.{sid}: diagram_explore() box[{b_idx}] ('{lbl or b_idx}') requires a non-empty 'note'.")
                entry: dict[str, Any] = {"label": lbl, "note": note}
                if rects is not None:
                    if not isinstance(rects, (list, tuple)) or len(rects) == 0:
                        errs.append(f"{self.id}.{sid} box[{b_idx}] ('{lbl or b_idx}'): 'rects' must be a non-empty list of [x, y, w, h].")
                    else:
                        parsed_rects: list[list[float]] = []
                        for r_idx, r in enumerate(rects):
                            pr = _validate_normalized_rect(r, f"{self.id}.{sid} box[{b_idx}].rects[{r_idx}] ('{lbl or b_idx}')", errs)
                            if pr is not None:
                                parsed_rects.append(pr)
                        if parsed_rects:
                            entry["rect"] = parsed_rects[0]
                            if len(parsed_rects) > 1:
                                entry["rects"] = parsed_rects
                else:
                    parsed_rect = _validate_normalized_rect(rect, f"{self.id}.{sid} box[{b_idx}] ('{lbl or b_idx}')", errs)
                    if parsed_rect is not None:
                        entry["rect"] = parsed_rect
                hotspots.append(entry)
        elif annotations:
            for k, v in annotations.items():
                note = str(v).strip()
                if isinstance(k, (tuple, list)):
                    mask_terms = [str(m).strip() for m in k if str(m).strip()]
                    if not mask_terms:
                        errs.append(f"{self.id}.{sid}: diagram_explore() tuple annotation key cannot be empty.")
                        continue
                    hotspots.append({"label": mask_terms[0], "note": note, "masks": mask_terms})
                else:
                    hotspots.append({"label": str(k).strip(), "note": note})

        data: dict[str, Any] = {"imagePath": image.strip() if image else "", "hotspots": hotspots}
        if title:
            data["title"] = title
        if caption:
            data["caption"] = caption
        if alt:
            data["alt"] = alt
        if masks:
            data["masksPath"] = masks.strip()
        self.specs.append(_SpecEntry(sid, "diagram-explore", data=data, asset_paths=assets, raw_errors=errs))
        return sid

    def reveal(
        self,
        steps: Sequence[tuple[str, str]],
        *,
        title: str | None = None,
        show_first: bool = False,
        id: str | None = None,
    ) -> str:
        sid = self._next_id("reveal", id)
        errs: list[str] = []
        if not steps:
            errs.append(f"{self.id}.{sid}: reveal() requires at least 1 (heading, body) step.")
        step_objs: list[dict[str, str]] = []
        for idx, (h, b) in enumerate(steps, start=1):
            if _is_blank(h):
                errs.append(f"{self.id}.{sid}: reveal() step {idx} requires a non-empty heading.")
            if _is_blank(b):
                errs.append(f"{self.id}.{sid}: reveal() step {idx} requires a non-empty body.")
            step_objs.append({"heading": h.strip(), "body": b.strip()})
        data: dict[str, Any] = {
            "steps": step_objs
        }
        if title:
            data["title"] = title
        if show_first:
            data["showFirst"] = True
        self.specs.append(_SpecEntry(sid, "reveal", data=data, raw_errors=errs))
        return sid

    def link(
        self,
        card_id: str,
        text: str | None = None,
        *,
        file: str | None = None,
        title: str | None = None,
        image: str | None = None,
        id: str | None = None,
    ) -> str:
        sid = self._next_id("link", id)
        errs: list[str] = []
        assets = [image.strip()] if image and image.strip() else []
        if not card_id or not card_id.strip():
            errs.append(f"{self.id}.{sid}: link() requires 'card_id'.")
        if not text and not file and not image:
            errs.append(f"{self.id}.{sid}: link() requires 'text', 'file', or 'image'.")
        elif text and file:
            errs.append(f"{self.id}.{sid}: link() accepts either 'text' or 'file', not both.")
        data: dict[str, Any] = {"id": card_id.strip()}
        if title:
            data["title"] = title
        if text:
            data["text"] = text.strip()
        if image:
            data["imagePath"] = image.strip()
        self.specs.append(_SpecEntry(sid, "link", data=data, body_file=file, asset_paths=assets, raw_errors=errs))
        return sid


class Quiz(_ComponentBase):
    """Quiz component builder (exposes only the 11 valid quiz question specs)."""

    def __init__(self, title: str, comp_id: str) -> None:
        super().__init__("quiz", title, comp_id)

    def mcq(
        self,
        prompt: str,
        options: Sequence[tuple[str, bool]],
        *,
        explanation: str | None = None,
        multi: bool = False,
        image: str | None = None,
        id: str | None = None,
    ) -> str:
        sid = self._next_id("mcq", id)
        errs: list[str] = []
        if not prompt.strip() and not image:
            errs.append(f"{self.id}.{sid}: mcq() requires a non-empty prompt or image.")
        if len(options) < 2 or len(options) > 26:
            errs.append(f"{self.id}.{sid}: mcq() requires 2..26 options (got {len(options)}).")
        for opt_idx, (opt_text, _) in enumerate(options, start=1):
            if _is_blank(opt_text):
                errs.append(f"{self.id}.{sid}: mcq() option {opt_idx} cannot be empty or whitespace.")
        correct_count = sum(1 for _, ok in options if ok)
        if correct_count == 0:
            errs.append(f"{self.id}.{sid}: mcq() requires at least 1 correct option.")
        elif not multi and correct_count > 1:
            errs.append(f"{self.id}.{sid}: single-correct mcq() cannot have {correct_count} correct options (pass multi=True).")
        data: dict[str, Any] = {
            "text": prompt.strip(),
            "isMultiCorrect": bool(multi),
            "options": [{"text": opt_text.strip(), "isCorrect": bool(ok)} for opt_text, ok in options],
        }
        if image:
            data["imagePath"] = image.strip()
        if explanation:
            data["explanation"] = explanation.strip()
        self.specs.append(
            _SpecEntry(
                sid,
                "mcq",
                subtype="multi" if multi else "single",
                data=data,
                asset_paths=[image.strip()] if image and image.strip() else [],
                raw_errors=errs,
            )
        )
        return sid

    def flashcard(
        self,
        front: str,
        back: str,
        *,
        front_image: str | None = None,
        back_image: str | None = None,
        id: str | None = None,
    ) -> str:
        sid = self._next_id("flashcard", id)
        errs: list[str] = []
        assets = [p.strip() for p in (front_image, back_image) if p and p.strip()]
        if not front.strip() and not front_image:
            errs.append(f"{self.id}.{sid}: flashcard() requires non-empty front text or front_image.")
        if not back.strip() and not back_image:
            errs.append(f"{self.id}.{sid}: flashcard() requires non-empty back text or back_image.")
        front_obj: dict[str, Any] = {}
        if front.strip():
            front_obj["text"] = front.strip()
        if front_image:
            front_obj["imagePath"] = front_image.strip()
        back_obj: dict[str, Any] = {}
        if back.strip():
            back_obj["text"] = back.strip()
        if back_image:
            back_obj["imagePath"] = back_image.strip()
        self.specs.append(_SpecEntry(sid, "flashcard", data={"front": front_obj, "back": back_obj}, asset_paths=assets, raw_errors=errs))
        return sid

    def fill_blank(
        self,
        text: str,
        *,
        fuzzy: bool = True,
        case_sensitive: bool = False,
        placeholder: str | None = None,
        explanation: str | None = None,
        id: str | None = None,
    ) -> str:
        sid = self._next_id("fill-blank", id)
        errs: list[str] = []
        _validate_fill_blanks(text, f"{self.id}.{sid}", errs)
        data: dict[str, Any] = {
            "text": text.strip(),
            "fuzzy": bool(fuzzy),
            "caseSensitive": bool(case_sensitive),
        }
        if placeholder:
            data["placeholder"] = placeholder
        if explanation:
            data["explanation"] = explanation.strip()
        self.specs.append(_SpecEntry(sid, "fill-blank", data=data, raw_errors=errs))
        return sid

    def assertion_reason(
        self,
        assertion: str,
        reason: str,
        answer: str,
        *,
        scheme: str | None = None,
        explanation: str | None = None,
        id: str | None = None,
    ) -> str:
        sid = self._next_id("assertion-reason", id)
        errs: list[str] = []
        if _is_blank(assertion):
            errs.append(f"{self.id}.{sid}: assertion_reason() requires a non-empty 'assertion'.")
        if _is_blank(reason):
            errs.append(f"{self.id}.{sid}: assertion_reason() requires a non-empty 'reason'.")
        ans = answer.strip().lower()
        if ans not in _AR_ANSWERS:
            errs.append(f"{self.id}.{sid}: invalid assertion_reason answer '{answer}'. Allowed: {sorted(_AR_ANSWERS)}.")
        if scheme is not None and scheme not in _AR_SCHEMES:
            errs.append(f"{self.id}.{sid}: invalid scheme '{scheme}'. Allowed: {sorted(_AR_SCHEMES)}.")
        resolved_scheme = scheme or ("5opt" if ans == "both-false" else "4opt")
        if resolved_scheme == "4opt" and ans == "both-false":
            errs.append(f"{self.id}.{sid}: assertion_reason() answer 'both-false' requires scheme='5opt' (not '4opt').")
        data: dict[str, Any] = {
            "assertion": assertion.strip(),
            "reason": reason.strip(),
            "answer": ans,
            "scheme": resolved_scheme,
        }
        if explanation:
            data["explanation"] = explanation.strip()
        self.specs.append(_SpecEntry(sid, "assertion-reason", subtype=resolved_scheme, data=data, raw_errors=errs))
        return sid

    def spot_error(
        self,
        text: str,
        *,
        require_fix: bool = False,
        allow_no_error: bool = False,
        no_error: bool = False,
        image: str | None = None,
        explanation: str | None = None,
        id: str | None = None,
    ) -> str:
        sid = self._next_id("spot-error", id)
        errs: list[str] = []
        if len(re.findall(r"\[[^\]]+\]", text)) < 2:
            errs.append(f"{self.id}.{sid}: spot_error() requires at least 2 [span] tokens.")
        if not no_error and not _SPOT_ERROR_SPAN_RE.search(text):
            errs.append(f"{self.id}.{sid}: spot_error() requires at least 1 error span '[~~wrong~~]' when no_error=False.")
        data: dict[str, Any] = {
            "text": text.strip(),
            "requireFix": bool(require_fix),
            "allowNoError": bool(allow_no_error or no_error),
            "noError": bool(no_error),
        }
        if image:
            data["imagePath"] = image.strip()
        if explanation:
            data["explanation"] = explanation.strip()
        self.specs.append(
            _SpecEntry(
                sid,
                "spot-error",
                data=data,
                asset_paths=[image.strip()] if image and image.strip() else [],
                raw_errors=errs,
            )
        )
        return sid

    def diff(
        self,
        table_markdown: str | None = None,
        *,
        headers: Sequence[str] | None = None,
        rows: Sequence[Sequence[str]] | None = None,
        alignments: Sequence[str] | None = None,
        file: str | None = None,
        mode: str = "fill",
        title: str | None = None,
        bank: bool = False,
        fuzzy: bool = True,
        case_sensitive: bool = False,
        allow_no_error: bool = False,
        placeholder: str | None = None,
        explanation: str | None = None,
        id: str | None = None,
    ) -> str:
        sid = self._next_id("diff", id)
        errs: list[str] = []
        m = mode.strip().lower()
        if m not in _DIFF_MODES:
            errs.append(f"{self.id}.{sid}: invalid diff mode '{mode}'. Allowed: {sorted(_DIFF_MODES)}.")

        data: dict[str, Any] = {
            "mode": m,
            "bank": bool(bank),
            "fuzzy": bool(fuzzy),
            "caseSensitive": bool(case_sensitive),
            "allowNoError": bool(allow_no_error),
        }
        if title:
            data["title"] = title
        if placeholder:
            data["placeholder"] = placeholder
        if explanation:
            data["explanation"] = explanation.strip()

        if table_markdown:
            h, a, r = _parse_gfm_table(table_markdown, f"{self.id}.{sid}", errs)
            data["headers"] = h
            data["alignments"] = a
            data["rows"] = r
        elif headers is not None or rows is not None:
            header_list = [str(c) for c in (headers or [])]
            row_list = [[str(cell) for cell in row] for row in (rows or [])]
            for r_idx, row in enumerate(row_list, start=1):
                if header_list and len(row) != len(header_list):
                    errs.append(f"{self.id}.{sid}: diff() row {r_idx} has {len(row)} cells, expected {len(header_list)}.")
            data["headers"] = header_list
            if alignments:
                data["alignments"] = [str(a) for a in alignments]
            data["rows"] = row_list
        elif not file:
            errs.append(f"{self.id}.{sid}: diff() requires 'table_markdown', 'headers'+'rows', or 'file'.")

        if m == "fill" and not file and "rows" in data:
            has_blank = any(
                _FILL_BLANK_TOKEN_RE.search(cell)
                for row in data["rows"]
                for cell in row
            )
            if not has_blank:
                errs.append(f"{self.id}.{sid}: diff(mode='fill') requires at least 1 cell with a {{{{answer}}}} blank token.")

        self.specs.append(_SpecEntry(sid, "diff", subtype=m, data=data, body_file=file, raw_errors=errs))
        return sid

    def mechanism(
        self,
        steps: Sequence[str],
        *,
        distractors: Sequence[str] | None = None,
        title: str | None = None,
        explanation: str | None = None,
        id: str | None = None,
    ) -> str:
        sid = self._next_id("mechanism", id)
        errs: list[str] = []
        if len(steps) < 2:
            errs.append(f"{self.id}.{sid}: mechanism() requires at least 2 steps.")
        step_objs: list[dict[str, Any]] = []
        for idx, step in enumerate(steps, start=1):
            s = step.strip()
            m = re.match(r"^([0-9]+)[a-z]?\.\s+(.*)$", s)
            if m:
                step_text = m.group(2).strip()
                step_objs.append({"orderGroup": int(m.group(1)), "text": step_text})
            else:
                step_text = s
                step_objs.append({"orderGroup": idx, "text": step_text})
            if _is_blank(step_text):
                errs.append(f"{self.id}.{sid}: mechanism() step {idx} cannot be empty or whitespace.")
        if distractors:
            for d_idx, d in enumerate(distractors, start=1):
                if _is_blank(d):
                    errs.append(f"{self.id}.{sid}: mechanism() distractor {d_idx} cannot be empty or whitespace.")
                step_objs.append({"text": d.strip(), "isDistractor": True})
        data: dict[str, Any] = {"steps": step_objs}
        if title:
            data["title"] = title
        if explanation:
            data["explanation"] = explanation.strip()
        self.specs.append(_SpecEntry(sid, "mechanism", data=data, raw_errors=errs))
        return sid

    def relabel(
        self,
        image: str,
        *,
        masks: str | None = None,
        boxes: Sequence[dict[str, Any]] | None = None,
        include: Sequence[str | tuple[str, ...] | list[str] | dict[str, Any]] | None = None,
        distractors: Sequence[str] | None = None,
        prompt: str | None = None,
        mode: str = "bank",
        style: str = "blur",
        fuzzy: bool = True,
        case_sensitive: bool = False,
        explanation: str | None = None,
        id: str | None = None,
    ) -> str:
        sid = self._next_id("relabel", id)
        errs: list[str] = []
        assets: list[str] = []
        if not image or not image.strip():
            errs.append(f"{self.id}.{sid}: relabel() requires 'image'.")
        else:
            assets.append(image.strip())
        if masks and masks.strip():
            assets.append(masks.strip())
        m = mode.strip().lower()
        st = style.strip().lower()
        if m not in _RELABEL_MODES:
            errs.append(f"{self.id}.{sid}: invalid relabel mode '{mode}'. Allowed: {sorted(_RELABEL_MODES)}.")
        if st not in _RELABEL_STYLES:
            errs.append(f"{self.id}.{sid}: invalid relabel style '{style}'. Allowed: {sorted(_RELABEL_STYLES)}.")
        if bool(masks) == bool(boxes):
            errs.append(f"{self.id}.{sid}: relabel() requires either 'masks' OR 'boxes' (not both/neither).")
        if include and not masks:
            errs.append(f"{self.id}.{sid}: relabel() 'include' can only be used with 'masks'.")

        data: dict[str, Any] = {
            "imagePath": image.strip() if image else "",
            "mode": m,
            "style": st,
            "fuzzy": bool(fuzzy),
            "caseSensitive": bool(case_sensitive),
        }
        if prompt:
            data["prompt"] = prompt.strip()
        if masks:
            data["masksPath"] = masks.strip()
            if include:
                inc_out: list[Any] = []
                for i_idx, item in enumerate(include):
                    if isinstance(item, str):
                        s = item.strip()
                        if s:
                            inc_out.append(s)
                    elif isinstance(item, (tuple, list)):
                        ms = [str(x).strip() for x in item if str(x).strip()]
                        if not ms:
                            errs.append(f"{self.id}.{sid}: relabel() include[{i_idx}] tuple/list cannot be empty.")
                        else:
                            inc_out.append({"label": " ".join(ms), "masks": ms})
                    elif isinstance(item, dict):
                        raw_masks = item.get("masks")
                        if not isinstance(raw_masks, (list, tuple)) or not raw_masks:
                            errs.append(f"{self.id}.{sid}: relabel() include[{i_idx}] dict requires a non-empty 'masks' list.")
                        else:
                            ms = [str(x).strip() for x in raw_masks if str(x).strip()]
                            if not ms:
                                errs.append(f"{self.id}.{sid}: relabel() include[{i_idx}] dict 'masks' cannot be empty.")
                            else:
                                entry_obj: dict[str, Any] = {"masks": ms}
                                raw_lbl = str(item.get("label", "")).strip()
                                if raw_lbl:
                                    entry_obj["label"] = raw_lbl
                                inc_out.append(entry_obj)
                    else:
                        errs.append(f"{self.id}.{sid}: relabel() include[{i_idx}] must be a string, tuple/list of mask labels, or {{'label'?, 'masks': [...]}} dict.")
                if inc_out:
                    data["include"] = inc_out
        if distractors:
            data["distractors"] = [str(x).strip() for x in distractors]
        if boxes:
            box_objs: list[dict[str, Any]] = []
            for b_idx, b in enumerate(boxes):
                lbl = str(b.get("label", "")).strip()
                rect = b.get("rect")
                rects = b.get("rects")
                if not lbl:
                    errs.append(f"{self.id}.{sid}: relabel() box[{b_idx}] requires a non-empty 'label'.")
                entry: dict[str, Any] = {"label": lbl}
                if b.get("aliases"):
                    entry["aliases"] = [str(a).strip() for a in b["aliases"] if str(a).strip()]
                if rects is not None:
                    if not isinstance(rects, (list, tuple)) or len(rects) == 0:
                        errs.append(f"{self.id}.{sid} box[{b_idx}] ('{lbl or b_idx}'): 'rects' must be a non-empty list of [x, y, w, h].")
                    else:
                        parsed_rects: list[list[float]] = []
                        for r_idx, r in enumerate(rects):
                            pr = _validate_normalized_rect(r, f"{self.id}.{sid} box[{b_idx}].rects[{r_idx}] ('{lbl or b_idx}')", errs)
                            if pr is not None:
                                parsed_rects.append(pr)
                        if parsed_rects:
                            entry["rect"] = parsed_rects[0]
                            if len(parsed_rects) > 1:
                                entry["rects"] = parsed_rects
                else:
                    parsed_rect = _validate_normalized_rect(rect, f"{self.id}.{sid} box[{b_idx}] ('{lbl or b_idx}')", errs)
                    if parsed_rect is not None:
                        entry["rect"] = parsed_rect
                box_objs.append(entry)
            data["boxes"] = box_objs
        if explanation:
            data["explanation"] = explanation.strip()
        self.specs.append(_SpecEntry(sid, "relabel", subtype=m, data=data, asset_paths=assets, raw_errors=errs))
        return sid

    def classify(
        self,
        buckets: dict[str, Sequence[str]],
        *,
        title: str | None = None,
        explanation: str | None = None,
        id: str | None = None,
    ) -> str:
        sid = self._next_id("classify", id)
        errs: list[str] = []
        if len(buckets) < 2:
            errs.append(f"{self.id}.{sid}: classify() requires at least 2 buckets.")
        bucket_names = [b.strip() for b in buckets.keys()]
        for b_idx, bname in enumerate(bucket_names, start=1):
            if _is_blank(bname):
                errs.append(f"{self.id}.{sid}: classify() bucket {b_idx} name cannot be empty or whitespace.")
        item_objs: list[dict[str, str]] = []
        for bname, items in buckets.items():
            for it in items:
                if _is_blank(it):
                    errs.append(f"{self.id}.{sid}: classify() item in bucket '{bname.strip()}' cannot be empty or whitespace.")
                item_objs.append({"bucket": bname.strip(), "text": it.strip()})
        if not item_objs:
            errs.append(f"{self.id}.{sid}: classify() requires at least 1 item across its buckets.")
        data: dict[str, Any] = {"buckets": bucket_names, "items": item_objs}
        if title:
            data["title"] = title
        if explanation:
            data["explanation"] = explanation.strip()
        self.specs.append(_SpecEntry(sid, "classify", data=data, raw_errors=errs))
        return sid

    def match(
        self,
        pairs: Sequence[tuple[str, str]],
        *,
        distractors: Sequence[str] | None = None,
        title: str | None = None,
        explanation: str | None = None,
        id: str | None = None,
    ) -> str:
        sid = self._next_id("match", id)
        errs: list[str] = []
        if len(pairs) < 2:
            errs.append(f"{self.id}.{sid}: match() requires at least 2 pairs.")
        pair_objs: list[dict[str, str]] = []
        for p_idx, (left, right) in enumerate(pairs, start=1):
            if _is_blank(left) or _is_blank(right):
                errs.append(f"{self.id}.{sid}: match() pair {p_idx} requires non-empty left and right text.")
            pair_objs.append({"left": left.strip(), "right": right.strip()})
        data: dict[str, Any] = {
            "pairs": pair_objs
        }
        if distractors:
            for d_idx, d in enumerate(distractors, start=1):
                if _is_blank(d):
                    errs.append(f"{self.id}.{sid}: match() distractor {d_idx} cannot be empty or whitespace.")
            data["distractors"] = [d.strip() for d in distractors]
        if title:
            data["title"] = title
        if explanation:
            data["explanation"] = explanation.strip()
        self.specs.append(_SpecEntry(sid, "match", data=data, raw_errors=errs))
        return sid

    def numeric(
        self,
        prompt: str,
        answer: int | float,
        *,
        tolerance: int | float = 0,
        tolerance_mode: str = "absolute",
        unit: str | None = None,
        placeholder: str | None = None,
        image: str | None = None,
        explanation: str | None = None,
        id: str | None = None,
    ) -> str:
        sid = self._next_id("numeric", id)
        errs: list[str] = []
        if not prompt.strip() and not image:
            errs.append(f"{self.id}.{sid}: numeric() requires a non-empty prompt or image.")
        if tolerance_mode not in _TOLERANCE_MODES:
            errs.append(f"{self.id}.{sid}: invalid tolerance_mode '{tolerance_mode}'. Use 'absolute' or 'percent'.")
        try:
            ans_val = float(answer)
        except (TypeError, ValueError):
            ans_val = float("nan")
        if not math.isfinite(ans_val):
            errs.append(f"{self.id}.{sid}: numeric() answer must be a finite number (got {answer!r}).")
        try:
            tol_val = float(tolerance)
        except (TypeError, ValueError):
            tol_val = float("nan")
        if not math.isfinite(tol_val) or tol_val < 0:
            errs.append(f"{self.id}.{sid}: numeric() tolerance must be a finite number >= 0.")
        elif tolerance_mode == "percent" and math.isfinite(ans_val):
            if not math.isfinite(abs(ans_val) * (tol_val / 100.0)):
                errs.append(f"{self.id}.{sid}: numeric() percent tolerance overflows finite range.")
        data: dict[str, Any] = {
            "prompt": prompt.strip(),
            "answer": ans_val,
            "tolerance": tol_val,
            "toleranceMode": tolerance_mode,
        }
        if unit:
            data["unit"] = unit
        if placeholder:
            data["placeholder"] = placeholder
        if image:
            data["imagePath"] = image.strip()
        if explanation:
            data["explanation"] = explanation.strip()
        self.specs.append(
            _SpecEntry(
                sid,
                "numeric",
                data=data,
                asset_paths=[image.strip()] if image and image.strip() else [],
                raw_errors=errs,
            )
        )
        return sid

    def free_recall(
        self,
        prompt: str,
        model_answer: str,
        *,
        key_points: list[str] | None = None,
        placeholder: str | None = None,
        image: str | None = None,
        image_position: str = "above",
        explanation: str | None = None,
        id: str | None = None,
    ) -> str:
        sid = self._next_id("free-recall", id)
        errs: list[str] = []
        if not prompt or not prompt.strip():
            errs.append(f"{self.id}.{sid}: free_recall() requires a non-empty prompt.")
        if not model_answer or not model_answer.strip():
            errs.append(f"{self.id}.{sid}: free_recall() requires a non-empty model_answer.")
        data: dict[str, Any] = {
            "prompt": (prompt or "").strip(),
            "modelAnswer": (model_answer or "").strip(),
        }
        if key_points:
            cleaned_kp = [str(k).strip() for k in key_points if str(k).strip()]
            if cleaned_kp:
                data["keyPoints"] = cleaned_kp
        if placeholder:
            data["placeholder"] = placeholder.strip()
        if image:
            data["imagePath"] = image.strip()
            if image_position == "below":
                data["imagePosition"] = "below"
        if explanation:
            data["explanation"] = explanation.strip()
        self.specs.append(
            _SpecEntry(
                sid,
                "free-recall",
                data=data,
                asset_paths=[image.strip()] if image and image.strip() else [],
                raw_errors=errs,
            )
        )
        return sid


class CaseStudy(_ComponentBase):
    """First-class Case Study component builder (combines all 7 article blocks and all 11 quiz question specs)."""

    def __init__(self, title: str, comp_id: str) -> None:
        super().__init__("caseStudy", title, comp_id)

    text = Article.text
    image = Article.image
    callout = Article.callout
    table = Article.table
    diagram_explore = Article.diagram_explore
    reveal = Article.reveal
    link = Article.link

    mcq = Quiz.mcq
    flashcard = Quiz.flashcard
    fill_blank = Quiz.fill_blank
    assertion_reason = Quiz.assertion_reason
    spot_error = Quiz.spot_error
    diff = Quiz.diff
    mechanism = Quiz.mechanism
    relabel = Quiz.relabel
    classify = Quiz.classify
    match = Quiz.match
    numeric = Quiz.numeric
    free_recall = Quiz.free_recall


class Session:
    """Root Meloberry Study Session builder (emits canonical Session IR v0.0 JSON)."""

    def __init__(self, title: str, *, description: str | None = None, workspace: str | Path = ".") -> None:
        self.title = title
        self.description = description
        self.workspace = Path(workspace).resolve()
        self.components: list[_ComponentBase] = []
        self.warnings: list[str] = []
        self._a_seq = 0
        self._q_seq = 0
        self._cs_seq = 0

    def article(self, title: str, *, id: str | None = None) -> Article:
        self._a_seq += 1
        cid = id.strip().lower() if id and id.strip() else f"a{self._a_seq}"
        comp = Article(title, cid)
        self.components.append(comp)
        return comp

    def quiz(self, title: str, *, id: str | None = None) -> Quiz:
        self._q_seq += 1
        cid = id.strip().lower() if id and id.strip() else f"quiz_{self._q_seq}"
        comp = Quiz(title, cid)
        self.components.append(comp)
        return comp

    def case_study(self, title: str, *, id: str | None = None) -> CaseStudy:
        self._cs_seq += 1
        cid = id.strip().lower() if id and id.strip() else f"case_{self._cs_seq}"
        comp = CaseStudy(title, cid)
        self.components.append(comp)
        return comp

    @staticmethod
    def _iter_strings(obj: Any) -> Iterator[str]:
        if isinstance(obj, str):
            yield obj
        elif isinstance(obj, dict):
            for v in obj.values():
                yield from Session._iter_strings(v)
        elif isinstance(obj, (list, tuple)):
            for item in obj:
                yield from Session._iter_strings(item)

    def validate_with_warnings(self) -> tuple[list[str], list[str]]:
        errors = self.validate()
        return errors, list(self.warnings)

    def validate(self) -> list[str]:
        errors: list[str] = []
        warnings: list[str] = []
        if _is_blank(self.title):
            errors.append("Session title cannot be empty or whitespace.")
        if not self.components:
            errors.append("Session must contain at least one article, quiz, or caseStudy component.")
        seen_comps: set[str] = set()
        seen_refs: set[str] = set()
        card_owners: dict[str, tuple[str, str]] = {}
        referenced_cards: set[str] = set()
        pending_card_refs: list[tuple[str, str]] = []

        for comp in self.components:
            _validate_slug(comp.id, f"Component '{comp.title}'", errors)
            comp_key = comp.id.lower()
            if comp_key in seen_comps:
                errors.append(f"Duplicate component id '{comp.id}'.")
            else:
                seen_comps.add(comp_key)
                seen_refs.add(comp_key)
            if not comp.specs:
                errors.append(f"Component '{comp.id}' ('{comp.title}') has no specs.")
            elif isinstance(comp, CaseStudy) and not any(sp.topic in _QUIZ_TOPICS for sp in comp.specs):
                errors.append(f"Component '{comp.id}' ('{comp.title}'): case_study() requires at least 1 quiz question.")
            seen_specs: set[str] = set()
            for sp in comp.specs:
                _validate_slug(sp.spec_id, f"{comp.id}.{sp.spec_id}", errors)
                spec_key = sp.spec_id.lower()
                if spec_key in seen_specs:
                    errors.append(f"Duplicate spec id '{sp.spec_id}' in component '{comp.id}'.")
                seen_specs.add(spec_key)
                if sp.topic != "link":
                    if spec_key in seen_refs:
                        errors.append(
                            f"Address.DuplicateRef: Duplicate ref '{sp.spec_id}' across session (component '{comp.id}'). "
                            "Spec IDs must be unique across all components in a session."
                        )
                    else:
                        seen_refs.add(spec_key)
                errors.extend(sp.raw_errors)

                body_text: str | None = None
                if sp.body_file:
                    body_path = _validate_confined_path(
                        self.workspace,
                        sp.body_file,
                        f"{comp.id}.{sp.spec_id}",
                        "bodyFile",
                        errors,
                    )
                    if body_path is not None:
                        if not body_path.exists():
                            errors.append(f"{comp.id}.{sp.spec_id}: referenced bodyFile '{sp.body_file}' does not exist.")
                        else:
                            try:
                                body_text = body_path.read_text(encoding="utf-8")
                            except OSError:
                                body_text = None

                for asset_rel in sp.asset_paths:
                    asset_path = _validate_confined_path(
                        self.workspace,
                        asset_rel,
                        f"{comp.id}.{sp.spec_id}",
                        "asset",
                        errors,
                    )
                    if asset_path is not None and not asset_path.exists():
                        errors.append(f"{comp.id}.{sp.spec_id}: referenced asset '{asset_rel}' does not exist.")

                if sp.topic == "link" and isinstance(sp.data, dict):
                    raw_cid = str(sp.data.get("id", "")).strip()
                    if raw_cid:
                        if not _CARD_ID_RE.match(raw_cid.lower()):
                            errors.append(f"{comp.id}.{sp.spec_id}: link card id '{raw_cid}' must match ^[a-z0-9][a-z0-9_-]{{0,63}}$.")
                        cid_key = raw_cid.lower()
                        if cid_key in card_owners:
                            first_comp, _ = card_owners[cid_key]
                            errors.append(f"Lint.DuplicateLinkCardId: Duplicate hover link card id '{raw_cid}' already defined in '{first_comp}'.")
                        else:
                            card_owners[cid_key] = (comp.id, raw_cid)

                texts_to_scan: list[str] = []
                if sp.data is not None:
                    texts_to_scan.extend(self._iter_strings(sp.data))
                if body_text:
                    texts_to_scan.append(body_text)
                for txt in texts_to_scan:
                    for match in _CARD_URI_RE.finditer(txt):
                        target_id = match.group(1)
                        referenced_cards.add(target_id.lower())
                        pending_card_refs.append((f"{comp.id}.{sp.spec_id}", target_id))

        for loc, target_id in pending_card_refs:
            if target_id.lower() not in card_owners:
                errors.append(
                    f"Lint.MissingLinkCard: Native link 'mby://card/{target_id}' in '{loc}' references an undefined link card. "
                    f"Add a.link('{target_id}', ...) inside an article component."
                )

        for cid_key, (owner_comp, raw_cid) in card_owners.items():
            if cid_key not in referenced_cards:
                warnings.append(
                    f"Lint.UnusedLinkCard: Hover link card '{raw_cid}' in article '{owner_comp}' is never referenced via 'mby://card/{raw_cid}'."
                )

        self.warnings = warnings
        return errors

    def to_dict(self) -> dict[str, Any]:
        errs = self.validate()
        if errs:
            raise ValueError("Meloberry SDK validation failed:\n" + "\n".join(f"  - {e}" for e in errs))

        comp_dicts: list[dict[str, Any]] = []
        for comp in self.components:
            spec_dicts: list[dict[str, Any]] = []
            for sp in comp.specs:
                spec_obj: dict[str, Any] = {
                    "id": sp.spec_id,
                    "topic": sp.topic,
                }
                if sp.subtype:
                    spec_obj["subtype"] = sp.subtype
                if sp.notes:
                    spec_obj["notes"] = sp.notes
                if sp.body_file:
                    spec_obj["bodyFile"] = sp.body_file.replace("\\", "/")
                if sp.data is not None:
                    spec_obj["data"] = sp.data
                if sp.layout_overrides:
                    spec_obj["layoutOverrides"] = sp.layout_overrides
                spec_dicts.append(spec_obj)

            comp_dicts.append({
                "id": comp.id,
                "kind": comp.kind,
                "title": comp.title,
                "specs": spec_dicts,
            })

        root: dict[str, Any] = {
            "schemaVersion": "0.0",
            "title": self.title,
        }
        if self.description:
            root["description"] = self.description
        root["components"] = comp_dicts
        return root

    def write(self, session_path: str | Path = "session.json") -> Path:
        payload = self.to_dict()
        for w in self.warnings:
            print(f"[mby_builder warning] {w}", file=sys.stderr)
        out_path = self.workspace / session_path
        out_path.parent.mkdir(parents=True, exist_ok=True)
        out_path.write_text(json.dumps(payload, indent=2, ensure_ascii=False, allow_nan=False) + "\n", encoding="utf-8")
        return out_path

    def check(
        self,
        session_path: str | Path = "session.json",
        *,
        readiness: bool = False,
        mby: str = "mby",
    ) -> dict[str, Any]:
        written = self.write(session_path)
        cmd = [mby, "check", str(written), "--json"]
        if readiness:
            cmd.append("--readiness")
        return self._run_mby(cmd, "mby check")

    def save(
        self,
        session_path: str | Path = "session.json",
        *,
        session_id: str | None = None,
        attach_sources: Sequence[str | Path] | None = None,
        mby: str = "mby",
    ) -> dict[str, Any]:
        written = self.write(session_path)
        cmd = [mby, "session", "save", str(written), "--json"]
        if session_id and session_id.strip():
            cmd.extend(["--session", session_id.strip()])
        if attach_sources:
            for src in attach_sources:
                cmd.extend(["--attach-source", str(src)])
        return self._run_mby(cmd, "mby session save")

    def to_preset_dict(
        self,
        *,
        name: str | None = None,
        description: str | None = None,
        preset_id: str = "",
    ) -> dict[str, Any]:
        """Export this session's structural blueprint as an '.mbypreset' v0 dict (strips all authored content)."""
        preset_name = (name if name is not None else self.title).strip()
        if not preset_name:
            raise ValueError("Preset name cannot be empty or whitespace.")
        preset_desc = (description if description is not None else (self.description or "")).strip()
        if not self.components:
            raise ValueError("Preset must contain at least one component.")

        comp_dicts: list[dict[str, Any]] = []
        for comp in self.components:
            per_topic: dict[str, int] = {}
            ordered_items: list[dict[str, Any]] = []
            for sp in comp.specs:
                topic_key = sp.topic.lower()
                inst_num = per_topic.get(topic_key, 0) + 1
                per_topic[topic_key] = inst_num
                item_obj: dict[str, Any] = {
                    "id": sp.spec_id,
                    "topic": sp.topic,
                    "instanceNumber": inst_num,
                }
                if sp.subtype:
                    item_obj["subtype"] = sp.subtype
                if sp.notes:
                    item_obj["notes"] = sp.notes
                ordered_items.append(item_obj)

            comp_dicts.append({
                "id": comp.id,
                "kind": comp.kind,
                "title": comp.title,
                "orderedItems": ordered_items,
            })

        wf_preset: dict[str, Any] = {
            "id": preset_id.strip(),
            "name": preset_name,
            "description": preset_desc,
            "components": comp_dicts,
        }
        payload: dict[str, Any] = {
            "formatVersion": 0,
            "scope": "workflow",
            "name": preset_name,
            "workflowPreset": wf_preset,
        }
        if preset_desc:
            payload["description"] = preset_desc
        return payload

    def save_preset(
        self,
        *,
        name: str | None = None,
        description: str | None = None,
        preset_id: str = "",
        mby: str = "mby",
    ) -> dict[str, Any]:
        """Validate and save this session's structural blueprint into the local preset library via stdin."""
        preset_dict = self.to_preset_dict(name=name, description=description, preset_id=preset_id)
        serialized = json.dumps(preset_dict, indent=2, ensure_ascii=False, allow_nan=False)
        return self._run_mby([mby, "preset", "import", "-", "--json"], "mby preset import", input_text=serialized)

    @classmethod
    def apply_preset(
        cls,
        preset_id_or_file: str,
        *,
        session_id: str | None = None,
        comp: str | None = None,
        is_file: bool = False,
        force: bool = False,
        mby: str = "mby",
        cwd: str | Path | None = None,
    ) -> dict[str, Any]:
        """Apply a workflow or component preset via `mby preset apply`.

        WARNING (DESTRUCTIVE): Applying a preset replaces all existing components,
        blocks, questions, and link cards in scope with empty PendingSpecs placeholders.
        Overwriting authored content requires ``force=True`` and may lead to unintended outcomes.
        """
        target = preset_id_or_file.strip()
        if not target:
            raise ValueError("preset_id_or_file cannot be empty.")
        cmd = [mby, "preset", "apply"]
        if is_file:
            cmd.extend(["--file", target])
        else:
            cmd.append(target)
        if session_id and session_id.strip():
            cmd.append(session_id.strip())
        if comp and comp.strip():
            cmd.extend(["--comp", comp.strip()])
        if force:
            cmd.append("--force")
        cmd.append("--json")
        return cls._invoke_mby(cmd, "mby preset apply", cwd=str(Path(cwd).resolve()) if cwd else None)

    def _run_mby(self, cmd: list[str], label: str, *, input_text: str | None = None) -> dict[str, Any]:
        return self._invoke_mby(cmd, label, cwd=str(self.workspace), input_text=input_text)

    @staticmethod
    def _invoke_mby(
        cmd: list[str],
        label: str,
        *,
        cwd: str | None = None,
        input_text: str | None = None,
    ) -> dict[str, Any]:
        kwargs: dict[str, Any] = {
            "capture_output": True,
            "text": True,
            "encoding": "utf-8",
        }
        if cwd is not None:
            kwargs["cwd"] = cwd
        if input_text is not None:
            kwargs["input"] = input_text
        proc = subprocess.run(cmd, **kwargs)
        raw = (proc.stdout or proc.stderr or "").strip()
        try:
            payload = json.loads(raw) if raw else {}
        except json.JSONDecodeError as ex:
            raise RuntimeError(f"{label} returned non-JSON output (exit {proc.returncode}): {raw}") from ex
        if proc.returncode != 0 or not payload.get("success", False):
            raise RuntimeError(f"{label} failed (exit {proc.returncode}): {json.dumps(payload, indent=2)}")
        return payload
