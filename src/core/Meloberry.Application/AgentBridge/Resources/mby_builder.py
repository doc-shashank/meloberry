"""Meloberry Python Builder SDK (zero-dependency, stdlib-only, Python 3.10+).

Author Meloberry study sessions in typed Python and compile them deterministically
to canonical `session.json` (Session IR schemaVersion "0.0") via `json.dumps`,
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

__all__ = ["Session", "Article", "Quiz", "CaseBuilder", "blank", "error"]

_SLUG_RE = re.compile(r"^[a-z0-9][a-z0-9_-]{0,31}$")
_CARD_ID_RE = re.compile(r"^[a-z0-9][a-z0-9_-]{0,63}$")
_CARD_URI_RE = re.compile(r"mby://card/([a-zA-Z0-9_-]+)")
_RESERVED_SLUGS = re.compile(r"^[cq][0-9]+$")

_CALLOUT_TONES = {"pearl", "clinical", "warning"}
_AR_ANSWERS = {"both-explain", "both-no-explain", "a-true-r-false", "a-false-r-true", "both-false"}
_AR_SCHEMES = {"4opt", "5opt"}
_DIFF_MODES = {"fill", "spot-wrong", "rearrange"}
_RELABEL_MODES = {"reveal", "bank", "recall"}
_RELABEL_STYLES = {"solid", "blur", "pixelate", "whiteout"}
_TOLERANCE_MODES = {"absolute", "percent"}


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
        if not text and not file:
            errs.append(f"{self.id}.{sid}: text() requires 'text' or 'file'.")
        elif text and file:
            errs.append(f"{self.id}.{sid}: text() accepts either 'text' or 'file', not both.")
        data = {"text": text} if text else None
        self.specs.append(_SpecEntry(sid, "text", data=data, body_file=file, raw_errors=errs))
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
        if not text and not file:
            errs.append(f"{self.id}.{sid}: callout() requires 'text' or 'file'.")
        elif text and file:
            errs.append(f"{self.id}.{sid}: callout() accepts either 'text' or 'file', not both.")
        data: dict[str, Any] = {"tone": t}
        if title:
            data["title"] = title
        if text:
            data["text"] = text.strip()
        self.specs.append(_SpecEntry(sid, "callout", subtype=t, data=data, body_file=file, raw_errors=errs))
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
        if hideable_cols:
            data["hideableCols"] = [int(c) for c in hideable_cols]
        if footnote:
            data["footnote"] = footnote.strip()

        if markdown:
            h, a, r = _parse_gfm_table(markdown, f"{self.id}.{sid}", errs)
            data["headers"] = h
            data["alignments"] = a
            data["rows"] = r
        elif headers is not None or rows is not None:
            data["headers"] = [str(c) for c in (headers or [])]
            if alignments:
                data["alignments"] = [str(a) for a in alignments]
            data["rows"] = [[str(cell) for cell in row] for row in (rows or [])]

        self.specs.append(_SpecEntry(sid, "table", data=data if data else None, body_file=file, raw_errors=errs))
        return sid

    def diagram_explore(
        self,
        image: str,
        *,
        masks: str | None = None,
        boxes: Sequence[dict[str, Any]] | None = None,
        annotations: dict[str, str] | None = None,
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
                note = str(b.get("note", "")).strip()
                if not lbl:
                    errs.append(f"{self.id}.{sid}: diagram_explore() box[{b_idx}] requires a non-empty 'label'.")
                parsed_rect = _validate_normalized_rect(rect, f"{self.id}.{sid} box[{b_idx}] ('{lbl or b_idx}')", errs)
                if not note:
                    errs.append(f"{self.id}.{sid}: diagram_explore() box[{b_idx}] ('{lbl or b_idx}') requires a non-empty 'note'.")
                entry: dict[str, Any] = {"label": lbl, "note": note}
                if parsed_rect is not None:
                    entry["rect"] = parsed_rect
                hotspots.append(entry)
        elif annotations:
            for k, v in annotations.items():
                hotspots.append({"label": str(k).strip(), "note": str(v).strip()})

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
        data: dict[str, Any] = {
            "steps": [{"heading": h.strip(), "body": b.strip()} for h, b in steps]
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


class CaseBuilder:
    """Fluent builder for nested sub-questions inside a case spec (all 11 non-case quiz types)."""

    def __init__(self, spec_id: str, comp_id: str, stem: str, title: str | None, image: str | None, caption: str | None, explanation: str | None) -> None:
        self.spec_id = spec_id
        self.comp_id = comp_id
        self.stem = stem
        self.title = title
        self.image = image
        self.caption = caption
        self.explanation = explanation
        self._sub_quiz = Quiz(title or spec_id, comp_id)
        self.errors: list[str] = []

    def add_mcq(self, prompt: str, options: Sequence[tuple[str, bool]], *, explanation: str | None = None, multi: bool = False, image: str | None = None) -> CaseBuilder:
        self._sub_quiz.mcq(prompt, options, explanation=explanation, multi=multi, image=image)
        return self

    def add_flashcard(self, front: str, back: str, *, front_image: str | None = None, back_image: str | None = None) -> CaseBuilder:
        self._sub_quiz.flashcard(front, back, front_image=front_image, back_image=back_image)
        return self

    def add_fill_blank(self, text: str, *, fuzzy: bool = True, case_sensitive: bool = False, placeholder: str | None = None, explanation: str | None = None) -> CaseBuilder:
        self._sub_quiz.fill_blank(text, fuzzy=fuzzy, case_sensitive=case_sensitive, placeholder=placeholder, explanation=explanation)
        return self

    def add_assertion_reason(self, assertion: str, reason: str, answer: str, *, scheme: str | None = None, explanation: str | None = None) -> CaseBuilder:
        self._sub_quiz.assertion_reason(assertion, reason, answer, scheme=scheme, explanation=explanation)
        return self

    def add_spot_error(self, text: str, *, require_fix: bool = False, allow_no_error: bool = False, no_error: bool = False, image: str | None = None, explanation: str | None = None) -> CaseBuilder:
        self._sub_quiz.spot_error(text, require_fix=require_fix, allow_no_error=allow_no_error, no_error=no_error, image=image, explanation=explanation)
        return self

    def add_diff(
        self,
        table_markdown: str | None = None,
        *,
        headers: Sequence[str] | None = None,
        rows: Sequence[Sequence[str]] | None = None,
        alignments: Sequence[str] | None = None,
        mode: str = "fill",
        title: str | None = None,
        bank: bool = False,
        fuzzy: bool = True,
        case_sensitive: bool = False,
        allow_no_error: bool = False,
        placeholder: str | None = None,
        explanation: str | None = None,
    ) -> CaseBuilder:
        self._sub_quiz.diff(
            table_markdown,
            headers=headers,
            rows=rows,
            alignments=alignments,
            mode=mode,
            title=title,
            bank=bank,
            fuzzy=fuzzy,
            case_sensitive=case_sensitive,
            allow_no_error=allow_no_error,
            placeholder=placeholder,
            explanation=explanation,
        )
        return self

    def add_mechanism(self, steps: Sequence[str], *, distractors: Sequence[str] | None = None, title: str | None = None, explanation: str | None = None) -> CaseBuilder:
        self._sub_quiz.mechanism(steps, distractors=distractors, title=title, explanation=explanation)
        return self

    def add_relabel(
        self,
        image: str,
        *,
        masks: str | None = None,
        boxes: Sequence[dict[str, Any]] | None = None,
        include: Sequence[str] | None = None,
        distractors: Sequence[str] | None = None,
        prompt: str | None = None,
        mode: str = "bank",
        style: str = "blur",
        fuzzy: bool = True,
        case_sensitive: bool = False,
        explanation: str | None = None,
    ) -> CaseBuilder:
        self._sub_quiz.relabel(
            image,
            masks=masks,
            boxes=boxes,
            include=include,
            distractors=distractors,
            prompt=prompt,
            mode=mode,
            style=style,
            fuzzy=fuzzy,
            case_sensitive=case_sensitive,
            explanation=explanation,
        )
        return self

    def add_classify(self, buckets: dict[str, Sequence[str]], *, title: str | None = None, explanation: str | None = None) -> CaseBuilder:
        self._sub_quiz.classify(buckets, title=title, explanation=explanation)
        return self

    def add_match(self, pairs: Sequence[tuple[str, str]], *, distractors: Sequence[str] | None = None, title: str | None = None, explanation: str | None = None) -> CaseBuilder:
        self._sub_quiz.match(pairs, distractors=distractors, title=title, explanation=explanation)
        return self

    def add_numeric(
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
    ) -> CaseBuilder:
        self._sub_quiz.numeric(
            prompt,
            answer,
            tolerance=tolerance,
            tolerance_mode=tolerance_mode,
            unit=unit,
            placeholder=placeholder,
            image=image,
            explanation=explanation,
        )
        return self

    def render(self) -> tuple[dict[str, Any], list[str], list[str]]:
        errs = list(self.errors)
        assets: list[str] = [self.image.strip()] if self.image and self.image.strip() else []
        sub_questions: list[dict[str, Any]] = []
        for sp in self._sub_quiz.specs:
            for e in sp.raw_errors:
                errs.append(f"{self.comp_id}.{self.spec_id} sub-{sp.topic}: {e}")
            assets.extend(sp.asset_paths)
            sub_questions.append({"topic": sp.topic, "data": sp.data})
        if len(sub_questions) < 2:
            errs.append(f"{self.comp_id}.{self.spec_id}: case() requires at least 2 sub-questions (non-case quiz types).")
        d: dict[str, Any] = {
            "stem": self.stem.strip(),
            "questions": sub_questions,
        }
        if self.title:
            d["title"] = self.title
        if self.image:
            d["imagePath"] = self.image.strip()
        if self.caption:
            d["caption"] = self.caption
        if self.explanation:
            d["explanation"] = self.explanation.strip()
        return d, errs, assets


class Quiz(_ComponentBase):
    """Quiz component builder (exposes only the 12 valid quiz question specs)."""

    def __init__(self, title: str, comp_id: str) -> None:
        super().__init__("quiz", title, comp_id)
        self._cases: list[tuple[int, CaseBuilder]] = []

    def _finalize_cases(self) -> None:
        for idx, cb in self._cases:
            data, errs, assets = cb.render()
            self.specs[idx].data = data
            self.specs[idx].raw_errors = list(errs)
            self.specs[idx].asset_paths = list(assets)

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
        if not any(ok for _, ok in options):
            errs.append(f"{self.id}.{sid}: mcq() requires at least 1 correct option.")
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
        if "{{" not in text or "}}" not in text:
            errs.append(f"{self.id}.{sid}: fill_blank() text must contain at least one {{{{answer}}}} token (use blank()).")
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
        ans = answer.strip().lower()
        if ans not in _AR_ANSWERS:
            errs.append(f"{self.id}.{sid}: invalid assertion_reason answer '{answer}'. Allowed: {sorted(_AR_ANSWERS)}.")
        if scheme is not None and scheme not in _AR_SCHEMES:
            errs.append(f"{self.id}.{sid}: invalid scheme '{scheme}'. Allowed: {sorted(_AR_SCHEMES)}.")
        resolved_scheme = scheme or ("5opt" if ans == "both-false" else "4opt")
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
            data["headers"] = [str(c) for c in (headers or [])]
            if alignments:
                data["alignments"] = [str(a) for a in alignments]
            data["rows"] = [[str(cell) for cell in row] for row in (rows or [])]
        elif not file:
            errs.append(f"{self.id}.{sid}: diff() requires 'table_markdown', 'headers'+'rows', or 'file'.")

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
                step_objs.append({"orderGroup": int(m.group(1)), "text": m.group(2).strip()})
            else:
                step_objs.append({"orderGroup": idx, "text": s})
        if distractors:
            for d in distractors:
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
        include: Sequence[str] | None = None,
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
                data["include"] = [str(x).strip() for x in include]
        if distractors:
            data["distractors"] = [str(x).strip() for x in distractors]
        if boxes:
            box_objs: list[dict[str, Any]] = []
            for b_idx, b in enumerate(boxes):
                lbl = str(b.get("label", "")).strip()
                rect = b.get("rect")
                if not lbl:
                    errs.append(f"{self.id}.{sid}: relabel() box[{b_idx}] requires a non-empty 'label'.")
                parsed_rect = _validate_normalized_rect(rect, f"{self.id}.{sid} box[{b_idx}] ('{lbl or b_idx}')", errs)
                entry: dict[str, Any] = {"label": lbl}
                if b.get("aliases"):
                    entry["aliases"] = [str(a).strip() for a in b["aliases"] if str(a).strip()]
                if parsed_rect is not None:
                    entry["rect"] = parsed_rect
                box_objs.append(entry)
            data["boxes"] = box_objs
        if explanation:
            data["explanation"] = explanation.strip()
        self.specs.append(_SpecEntry(sid, "relabel", subtype=m, data=data, asset_paths=assets, raw_errors=errs))
        return sid

    def case(
        self,
        stem: str,
        *,
        title: str | None = None,
        image: str | None = None,
        caption: str | None = None,
        explanation: str | None = None,
        id: str | None = None,
    ) -> CaseBuilder:
        sid = self._next_id("case", id)
        cb = CaseBuilder(sid, self.id, stem, title, image, caption, explanation)
        self._cases.append((len(self.specs), cb))
        self.specs.append(_SpecEntry(sid, "case"))
        return cb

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
        item_objs: list[dict[str, str]] = []
        for bname, items in buckets.items():
            for it in items:
                item_objs.append({"bucket": bname.strip(), "text": it.strip()})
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
        data: dict[str, Any] = {
            "pairs": [{"left": left.strip(), "right": right.strip()} for left, right in pairs]
        }
        if distractors:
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
        if not math.isfinite(float(tolerance)) or float(tolerance) < 0:
            errs.append(f"{self.id}.{sid}: numeric() tolerance must be a finite number >= 0.")
        data: dict[str, Any] = {
            "prompt": prompt.strip(),
            "answer": float(answer),
            "tolerance": float(tolerance),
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

    def article(self, title: str, *, id: str | None = None) -> Article:
        self._a_seq += 1
        cid = id.strip().lower() if id and id.strip() else f"a{self._a_seq}"
        comp = Article(title, cid)
        self.components.append(comp)
        return comp

    def quiz(self, title: str, *, id: str | None = None) -> Quiz:
        self._q_seq += 1
        cid = id.strip().lower() if id and id.strip() else f"q{self._q_seq}"
        comp = Quiz(title, cid)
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
        if not self.components:
            errors.append("Session must contain at least one article or quiz component.")
        seen_comps: set[str] = set()
        seen_refs: set[str] = set()
        card_owners: dict[str, tuple[str, str]] = {}
        referenced_cards: set[str] = set()
        pending_card_refs: list[tuple[str, str]] = []

        for comp in self.components:
            if isinstance(comp, Quiz):
                comp._finalize_cases()
            if not _SLUG_RE.match(comp.id):
                errors.append(f"Component id '{comp.id}' must match ^[a-z0-9][a-z0-9_-]{{0,31}}$.")
            comp_key = comp.id.lower()
            if comp_key in seen_comps:
                errors.append(f"Duplicate component id '{comp.id}'.")
            else:
                seen_comps.add(comp_key)
                seen_refs.add(comp_key)
            if not comp.specs:
                errors.append(f"Component '{comp.id}' ('{comp.title}') has no specs.")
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
                    body_path = self.workspace / sp.body_file
                    if not body_path.exists():
                        errors.append(f"{comp.id}.{sp.spec_id}: referenced bodyFile '{sp.body_file}' does not exist.")
                    else:
                        try:
                            body_text = body_path.read_text(encoding="utf-8")
                        except OSError:
                            body_text = None

                for asset_rel in sp.asset_paths:
                    if not (self.workspace / asset_rel).exists():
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
                else:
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
        out_path.write_text(json.dumps(payload, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
        return out_path

    def sync(
        self,
        session_path: str | Path = "session.json",
        *,
        dry_run: bool = False,
        mby: str = "mby",
    ) -> dict[str, Any]:
        written = self.write(session_path)
        cmd = [mby, "draft", "sync", str(written), "--workspace", str(self.workspace), "--json"]
        if dry_run:
            cmd.append("--dry-run")
        proc = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8")
        raw = (proc.stdout or proc.stderr or "").strip()
        try:
            payload = json.loads(raw) if raw else {}
        except json.JSONDecodeError as ex:
            raise RuntimeError(f"mby returned non-JSON output (exit {proc.returncode}): {raw}") from ex
        if proc.returncode != 0 or not payload.get("success", False):
            raise RuntimeError(f"mby draft sync failed (exit {proc.returncode}): {json.dumps(payload, indent=2)}")
        return payload
