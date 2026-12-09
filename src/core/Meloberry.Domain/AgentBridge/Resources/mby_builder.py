"""Meloberry Python Builder SDK (zero-dependency, stdlib-only, Python 3.10+).

Author Meloberry study sessions in typed Python and compile them deterministically
to `session.yaml` + `generated-specs/*.md`, with instant client-side validation.
"""

from __future__ import annotations

from dataclasses import dataclass, field
import json
from pathlib import Path
import re
import subprocess
from typing import Any, Sequence

__all__ = ["Session", "Article", "Quiz", "CaseBuilder", "blank", "error"]

_SLUG_RE = re.compile(r"^[a-z0-9][a-z0-9_-]{0,31}$")
_RESERVED_SLUGS = re.compile(r"^[cq][0-9]+$")

_CALLOUT_TONES = {"pearl", "clinical", "warning"}
_AR_ANSWERS = {"both-explain", "both-no-explain", "a-true-r-false", "a-false-r-true", "both-false"}
_AR_SCHEMES = {"4opt", "5opt"}
_DIFF_MODES = {"fill", "spot-wrong", "rearrange"}
_RELABEL_MODES = {"reveal", "bank", "recall"}
_RELABEL_STYLES = {"solid", "blur", "pixelate", "whiteout"}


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


def _q(val: str) -> str:
    escaped = (
        val.replace("\\", "\\\\")
        .replace('"', '\\"')
        .replace("\r", "\\r")
        .replace("\n", "\\n")
        .replace("\t", "\\t")
    )
    return f'"{escaped}"'


def _attr_str(attrs: dict[str, Any]) -> str:
    parts: list[str] = []
    for k, v in attrs.items():
        if v is None:
            continue
        if isinstance(v, bool):
            parts.append(f"{k}={'true' if v else 'false'}")
        elif isinstance(v, (int, float)):
            parts.append(f"{k}={v}")
        else:
            parts.append(f"{k}={_q(str(v))}")
    return "{" + " ".join(parts) + "}" if parts else ""


def _validate_slug(slug: str, label: str, errors: list[str]) -> None:
    if not _SLUG_RE.match(slug):
        errors.append(f"{label}: id '{slug}' must match ^[a-z0-9][a-z0-9_-]{{0,31}}$")
    elif _RESERVED_SLUGS.match(slug):
        errors.append(f"{label}: id '{slug}' conflicts with reserved positional syntax (c<n>/q<n>)")


def _validate_normalized_rect(rect: Any, ctx: str, errors: list[str]) -> bool:
    """Validate normalized [0.0..1.0] image-fraction coordinates [x, y, w, h]."""
    if not isinstance(rect, Sequence) or isinstance(rect, (str, bytes)) or len(rect) != 4:
        errors.append(f"{ctx}: 'rect' must be a 4-number sequence [x, y, w, h] of normalized 0..1 image fractions.")
        return False
    try:
        x, y, w, h = (float(rect[0]), float(rect[1]), float(rect[2]), float(rect[3]))
    except (TypeError, ValueError):
        errors.append(f"{ctx}: 'rect' values {list(rect)} must be finite numbers in 0..1.")
        return False
    if (
        x < 0.0 or y < 0.0 or x >= 1.0 or y >= 1.0
        or w <= 0.0 or h <= 0.0
        or (x + w) > 1.0001 or (y + h) > 1.0001
    ):
        errors.append(
            f"{ctx}: rect [{x}, {y}, {w}, {h}] is out of bounds. "
            "Use normalized 0..1 image fractions (0 <= x,y < 1, w,h > 0, x+w <= 1, y+h <= 1 — not pixels)."
        )
        return False
    return True


@dataclass
class _SpecEntry:
    spec_id: str
    topic: str
    subtype: str | None = None
    markdown: str | None = None
    file_path: str | None = None
    image_path: str | None = None
    caption: str | None = None
    alt: str | None = None
    wrap_header: str | None = None
    wrap_footer: str | None = None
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
        return f"{topic}_{n}"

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
        self.specs.append(_SpecEntry(sid, "text", markdown=text, file_path=file, raw_errors=errs))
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
        if not image_path or not image_path.strip():
            errs.append(f"{self.id}.{sid}: image() requires a workspace-relative 'image_path'.")
        self.specs.append(
            _SpecEntry(sid, "image", image_path=image_path, caption=caption, alt=alt, raw_errors=errs)
        )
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
        if file and not text:
            if not title:
                self.specs.append(_SpecEntry(sid, "callout", subtype=t, file_path=file, raw_errors=errs))
            else:
                attrs = _attr_str({"tone": t, "title": title})
                self.specs.append(
                    _SpecEntry(
                        sid,
                        "callout",
                        subtype=t,
                        file_path=file,
                        wrap_header=f":::callout{attrs}",
                        wrap_footer=":::",
                        raw_errors=errs,
                    )
                )
        else:
            attrs = _attr_str({"tone": t, "title": title})
            body = text if text is not None else ""
            md = f":::callout{attrs}\n{body.strip()}\n:::"
            self.specs.append(_SpecEntry(sid, "callout", subtype=t, markdown=md, raw_errors=errs))
        return sid

    def table(
        self,
        markdown: str | None = None,
        *,
        file: str | None = None,
        title: str | None = None,
        hideable_cols: Sequence[int] | None = None,
        sticky_first_col: bool = False,
        footnote: str | None = None,
        id: str | None = None,
    ) -> str:
        sid = self._next_id("table", id)
        errs: list[str] = []
        if not markdown and not file:
            errs.append(f"{self.id}.{sid}: table() requires 'markdown' or 'file'.")
        elif markdown and file:
            errs.append(f"{self.id}.{sid}: table() accepts either 'markdown' or 'file', not both.")
        has_wrapper_opts = bool(title or hideable_cols or sticky_first_col or footnote)
        if file and not markdown:
            if not has_wrapper_opts:
                self.specs.append(_SpecEntry(sid, "table", file_path=file, raw_errors=errs))
            else:
                attrs = _attr_str({
                    "title": title,
                    "stickyFirstCol": True if sticky_first_col else None,
                    "hideableCols": ",".join(str(c) for c in hideable_cols) if hideable_cols else None,
                })
                fn = f":::footnote\n{footnote.strip()}\n:::" if footnote else ":::"
                self.specs.append(
                    _SpecEntry(
                        sid,
                        "table",
                        file_path=file,
                        wrap_header=f":::table{attrs}",
                        wrap_footer=fn,
                        raw_errors=errs,
                    )
                )
        else:
            attrs = _attr_str({
                "title": title,
                "stickyFirstCol": True if sticky_first_col else None,
                "hideableCols": ",".join(str(c) for c in hideable_cols) if hideable_cols else None,
            })
            body = (markdown or "").strip()
            fn = f"\n:::footnote\n{footnote.strip()}" if footnote else ""
            md = f":::table{attrs}\n{body}{fn}\n:::"
            self.specs.append(_SpecEntry(sid, "table", markdown=md, raw_errors=errs))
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
        attrs = _attr_str({"image": image, "masks": masks, "title": title, "caption": caption, "alt": alt})
        lines = [f":::diagram-explore{attrs}"]
        if boxes:
            lines.append("boxes:")
            for b_idx, b in enumerate(boxes):
                lbl = str(b.get("label", "")).strip()
                rect = b.get("rect")
                note = str(b.get("note", "")).strip()
                if not lbl:
                    errs.append(f"{self.id}.{sid}: diagram_explore() box[{b_idx}] requires a non-empty 'label'.")
                rect_ok = _validate_normalized_rect(rect, f"{self.id}.{sid} box[{b_idx}] ('{lbl or b_idx}')", errs)
                if not note:
                    errs.append(f"{self.id}.{sid}: diagram_explore() box[{b_idx}] ('{lbl or b_idx}') requires a non-empty 'note'.")
                lines.append(f"  - label: {_q(lbl)}")
                if rect_ok:
                    lines.append(f"    rect: [{rect[0]}, {rect[1]}, {rect[2]}, {rect[3]}]")
                if note:
                    lines.append(f"    note: {_q(note)}")
        elif annotations:
            for k, v in annotations.items():
                lines.append(f"- {k}: {v}")
        lines.append(":::")
        self.specs.append(_SpecEntry(sid, "diagram-explore", markdown="\n".join(lines), asset_paths=assets, raw_errors=errs))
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
        attrs = _attr_str({"title": title, "showFirst": True if show_first else None})
        lines = [f":::reveal{attrs}"]
        for heading, body in steps:
            lines.append(f"> {heading.strip()}")
            lines.append(body.strip())
            lines.append("")
        lines.append(":::")
        self.specs.append(_SpecEntry(sid, "reveal", markdown="\n".join(lines), raw_errors=errs))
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
        attrs = _attr_str({"id": card_id.strip(), "title": title, "image": image})
        if file and not text:
            self.specs.append(
                _SpecEntry(
                    sid,
                    "link",
                    file_path=file,
                    wrap_header=f":::link{attrs}",
                    wrap_footer=":::",
                    asset_paths=assets,
                    raw_errors=errs,
                )
            )
        else:
            body = (text or "").strip()
            md = f":::link{attrs}\n{body}\n:::"
            self.specs.append(_SpecEntry(sid, "link", markdown=md, asset_paths=assets, raw_errors=errs))
        return sid


class CaseBuilder:
    """Fluent builder for nested 4-colon sub-questions inside :::case."""

    def __init__(self, spec_id: str, comp_id: str, stem: str, title: str | None, image: str | None, caption: str | None, explanation: str | None) -> None:
        self.spec_id = spec_id
        self.comp_id = comp_id
        self.stem = stem
        self.title = title
        self.image = image
        self.caption = caption
        self.explanation = explanation
        self.sub_blocks: list[str] = []
        self.errors: list[str] = []

    def add_mcq(self, prompt: str, options: Sequence[tuple[str, bool]], *, explanation: str | None = None, multi: bool = False) -> CaseBuilder:
        if len(options) < 2 or len(options) > 26:
            self.errors.append(f"{self.comp_id}.{self.spec_id}: case sub-mcq requires 2..26 options.")
        if not any(ok for _, ok in options):
            self.errors.append(f"{self.comp_id}.{self.spec_id}: case sub-mcq requires at least 1 correct option.")
        attrs = _attr_str({"multi": True if multi else None})
        lines = [f"::::mcq{attrs}", prompt.strip()]
        for opt_text, is_correct in options:
            lines.append(f"- [{'x' if is_correct else ' '}] {opt_text.strip()}")
        if explanation:
            lines.append(":::explanation")
            lines.append(explanation.strip())
        lines.append("::::")
        self.sub_blocks.append("\n".join(lines))
        return self

    def add_numeric(self, prompt: str, answer: int | float, *, tolerance: str | None = None, unit: str | None = None, explanation: str | None = None) -> CaseBuilder:
        attrs = _attr_str({"answer": answer, "tolerance": tolerance, "unit": unit})
        lines = [f"::::numeric{attrs}", prompt.strip()]
        if explanation:
            lines.append(":::explanation")
            lines.append(explanation.strip())
        lines.append("::::")
        self.sub_blocks.append("\n".join(lines))
        return self

    def add_fill_blank(self, text: str, *, fuzzy: bool = True, case_sensitive: bool = False, explanation: str | None = None) -> CaseBuilder:
        attrs = _attr_str({"fuzzy": fuzzy, "caseSensitive": True if case_sensitive else None})
        lines = [f"::::fill-blank{attrs}", text.strip()]
        if explanation:
            lines.append(":::explanation")
            lines.append(explanation.strip())
        lines.append("::::")
        self.sub_blocks.append("\n".join(lines))
        return self

    def render(self) -> tuple[str, list[str]]:
        errs = list(self.errors)
        if len(self.sub_blocks) < 2:
            errs.append(f"{self.comp_id}.{self.spec_id}: case() requires at least 2 sub-questions (.add_mcq / .add_numeric / .add_fill_blank).")
        attrs = _attr_str({"title": self.title, "caption": self.caption})
        lines = [f":::case{attrs}", self.stem.strip()]
        if self.image:
            lines.append(f"![Case figure]({self.image})")
        lines.extend(self.sub_blocks)
        if self.explanation:
            lines.append(":::explanation")
            lines.append(self.explanation.strip())
        lines.append(":::")
        return "\n".join(lines), errs


class Quiz(_ComponentBase):
    """Quiz component builder (exposes only the 12 valid quiz question specs)."""

    def __init__(self, title: str, comp_id: str) -> None:
        super().__init__("quiz", title, comp_id)
        self._cases: list[tuple[int, CaseBuilder]] = []

    def _finalize_cases(self) -> None:
        for idx, cb in self._cases:
            md, errs = cb.render()
            self.specs[idx].markdown = md
            self.specs[idx].raw_errors = list(errs)
            self.specs[idx].asset_paths = [cb.image.strip()] if cb.image and cb.image.strip() else []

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
        attrs = _attr_str({"multi": True if multi else None, "image": image})
        lines = [f":::mcq{attrs}", prompt.strip()]
        for opt_text, is_correct in options:
            lines.append(f"- [{'x' if is_correct else ' '}] {opt_text.strip()}")
        if explanation:
            lines.append(":::explanation")
            lines.append(explanation.strip())
        lines.append(":::")
        self.specs.append(
            _SpecEntry(
                sid,
                "mcq",
                subtype="multi" if multi else "single",
                markdown="\n".join(lines),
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
        lines = [":::flashcard", ":::front"]
        if front_image:
            lines.append(f"![Front]({front_image})")
        if front.strip():
            lines.append(front.strip())
        lines.append(":::back")
        if back_image:
            lines.append(f"![Back]({back_image})")
        if back.strip():
            lines.append(back.strip())
        lines.append(":::")
        self.specs.append(_SpecEntry(sid, "flashcard", markdown="\n".join(lines), asset_paths=assets, raw_errors=errs))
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
        attrs = _attr_str({"fuzzy": fuzzy, "caseSensitive": True if case_sensitive else None, "placeholder": placeholder})
        lines = [f":::fill-blank{attrs}", text.strip()]
        if explanation:
            lines.append(":::explanation")
            lines.append(explanation.strip())
        lines.append(":::")
        self.specs.append(_SpecEntry(sid, "fill-blank", markdown="\n".join(lines), raw_errors=errs))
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
        attrs = _attr_str({"answer": ans, "scheme": scheme})
        lines = [f":::assertion-reason{attrs}", f"A: {assertion.strip()}", f"R: {reason.strip()}"]
        if explanation:
            lines.append(":::explanation")
            lines.append(explanation.strip())
        lines.append(":::")
        self.specs.append(_SpecEntry(sid, "assertion-reason", subtype=scheme or ("5opt" if ans == "both-false" else "4opt"), markdown="\n".join(lines), raw_errors=errs))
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
        attrs = _attr_str({
            "image": image,
            "requireFix": True if require_fix else None,
            "allowNoError": True if allow_no_error else None,
            "noError": True if no_error else None,
        })
        lines = [f":::spot-error{attrs}", text.strip()]
        if explanation:
            lines.append(":::explanation")
            lines.append(explanation.strip())
        lines.append(":::")
        self.specs.append(
            _SpecEntry(
                sid,
                "spot-error",
                markdown="\n".join(lines),
                asset_paths=[image.strip()] if image and image.strip() else [],
                raw_errors=errs,
            )
        )
        return sid

    def diff(
        self,
        table_markdown: str,
        *,
        mode: str = "fill",
        title: str | None = None,
        bank: bool = False,
        fuzzy: bool = True,
        allow_no_error: bool = False,
        explanation: str | None = None,
        id: str | None = None,
    ) -> str:
        sid = self._next_id("diff", id)
        errs: list[str] = []
        m = mode.strip().lower()
        if m not in _DIFF_MODES:
            errs.append(f"{self.id}.{sid}: invalid diff mode '{mode}'. Allowed: {sorted(_DIFF_MODES)}.")
        attrs = _attr_str({
            "mode": m,
            "title": title,
            "bank": True if bank else None,
            "fuzzy": fuzzy,
            "allowNoError": True if allow_no_error else None,
        })
        lines = [f":::diff{attrs}", table_markdown.strip()]
        if explanation:
            lines.append(":::explanation")
            lines.append(explanation.strip())
        lines.append(":::")
        self.specs.append(_SpecEntry(sid, "diff", subtype=m, markdown="\n".join(lines), raw_errors=errs))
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
        attrs = _attr_str({"title": title})
        lines = [f":::mechanism{attrs}"]
        for idx, step in enumerate(steps, start=1):
            s = step.strip()
            lines.append(s if re.match(r"^[0-9]+[a-z]?\.\s+", s) else f"{idx}. {s}")
        if distractors:
            for d in distractors:
                lines.append(f"! {d.strip()}")
        if explanation:
            lines.append(":::explanation")
            lines.append(explanation.strip())
        lines.append(":::")
        self.specs.append(_SpecEntry(sid, "mechanism", markdown="\n".join(lines), raw_errors=errs))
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
        attrs = _attr_str({
            "image": image,
            "masks": masks,
            "mode": m,
            "style": st,
            "fuzzy": fuzzy,
            "caseSensitive": True if case_sensitive else None,
        })
        lines = [f":::relabel{attrs}"]
        if prompt:
            lines.append(f"prompt: {prompt.strip()}")
        if include:
            lines.append("include: [" + ", ".join(_q(x) for x in include) + "]")
        if distractors:
            lines.append("distractors: [" + ", ".join(_q(x) for x in distractors) + "]")
        if boxes:
            lines.append("boxes:")
            for b_idx, b in enumerate(boxes):
                lbl = str(b.get("label", "")).strip()
                rect = b.get("rect")
                if not lbl:
                    errs.append(f"{self.id}.{sid}: relabel() box[{b_idx}] requires a non-empty 'label'.")
                rect_ok = _validate_normalized_rect(rect, f"{self.id}.{sid} box[{b_idx}] ('{lbl or b_idx}')", errs)
                lines.append(f"  - label: {_q(lbl)}")
                if rect_ok:
                    lines.append(f"    rect: [{rect[0]}, {rect[1]}, {rect[2]}, {rect[3]}]")
        if explanation:
            lines.append(":::explanation")
            lines.append(explanation.strip())
        lines.append(":::")
        self.specs.append(_SpecEntry(sid, "relabel", subtype=m, markdown="\n".join(lines), asset_paths=assets, raw_errors=errs))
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
        attrs = _attr_str({"title": title})
        lines = [f":::classify{attrs}"]
        for bname, items in buckets.items():
            lines.append(f"[{bname.strip()}]")
            for it in items:
                lines.append(f"- {it.strip()}")
        if explanation:
            lines.append(":::explanation")
            lines.append(explanation.strip())
        lines.append(":::")
        self.specs.append(_SpecEntry(sid, "classify", markdown="\n".join(lines), raw_errors=errs))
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
        attrs = _attr_str({"title": title})
        lines = [f":::match{attrs}"]
        for left, right in pairs:
            lines.append(f"- {left.strip()} :: {right.strip()}")
        if distractors:
            for d in distractors:
                lines.append(f"! {d.strip()}")
        if explanation:
            lines.append(":::explanation")
            lines.append(explanation.strip())
        lines.append(":::")
        self.specs.append(_SpecEntry(sid, "match", markdown="\n".join(lines), raw_errors=errs))
        return sid

    def numeric(
        self,
        prompt: str,
        answer: int | float,
        *,
        tolerance: str | None = None,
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
        attrs = _attr_str({
            "answer": answer,
            "tolerance": tolerance,
            "unit": unit,
            "placeholder": placeholder,
            "image": image,
        })
        lines = [f":::numeric{attrs}", prompt.strip()]
        if explanation:
            lines.append(":::explanation")
            lines.append(explanation.strip())
        lines.append(":::")
        self.specs.append(
            _SpecEntry(
                sid,
                "numeric",
                markdown="\n".join(lines),
                asset_paths=[image.strip()] if image and image.strip() else [],
                raw_errors=errs,
            )
        )
        return sid


class Session:
    """Root Meloberry Study Session builder."""

    def __init__(self, title: str, *, description: str | None = None, workspace: str | Path = ".") -> None:
        self.title = title
        self.description = description
        self.workspace = Path(workspace).resolve()
        self.components: list[_ComponentBase] = []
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

    def validate(self) -> list[str]:
        errors: list[str] = []
        if not self.components:
            errors.append("Session must contain at least one article or quiz component.")
        seen_comps: set[str] = set()
        for comp in self.components:
            if isinstance(comp, Quiz):
                comp._finalize_cases()
            if not _SLUG_RE.match(comp.id):
                errors.append(f"Component id '{comp.id}' must match ^[a-z0-9][a-z0-9_-]{{0,31}}$.")
            if comp.id in seen_comps:
                errors.append(f"Duplicate component id '{comp.id}'.")
            seen_comps.add(comp.id)
            if not comp.specs:
                errors.append(f"Component '{comp.id}' ('{comp.title}') has no specs.")
            seen_specs: set[str] = set()
            for sp in comp.specs:
                _validate_slug(sp.spec_id, f"{comp.id}.{sp.spec_id}", errors)
                if sp.spec_id in seen_specs:
                    errors.append(f"Duplicate spec id '{sp.spec_id}' in component '{comp.id}'.")
                seen_specs.add(sp.spec_id)
                errors.extend(sp.raw_errors)
                if sp.file_path and not (self.workspace / sp.file_path).exists():
                    errors.append(f"{comp.id}.{sp.spec_id}: referenced file '{sp.file_path}' does not exist.")
                if sp.image_path and not (self.workspace / sp.image_path).exists():
                    errors.append(f"{comp.id}.{sp.spec_id}: referenced image '{sp.image_path}' does not exist.")
                for asset_rel in sp.asset_paths:
                    if not (self.workspace / asset_rel).exists():
                        errors.append(f"{comp.id}.{sp.spec_id}: referenced asset '{asset_rel}' does not exist.")
        return errors

    def write(self, manifest_path: str | Path = "session.yaml", *, specs_dir: str = "generated-specs") -> Path:
        errs = self.validate()
        if errs:
            raise ValueError("Meloberry SDK validation failed:\n" + "\n".join(f"  - {e}" for e in errs))

        out_manifest = self.workspace / manifest_path
        yaml_lines = [f"title: {_q(self.title)}"]
        if self.description:
            yaml_lines.append(f"description: {_q(self.description)}")
        yaml_lines.append("components:")

        for comp in self.components:
            yaml_lines.append(f"  - kind: {comp.kind}")
            yaml_lines.append(f"    id: {_q(comp.id)}")
            yaml_lines.append(f"    title: {_q(comp.title)}")
            yaml_lines.append("    specs:")
            for sp in comp.specs:
                yaml_lines.append(f"      - id: {_q(sp.spec_id)}")
                yaml_lines.append(f"        topic: {sp.topic}")
                if sp.subtype:
                    yaml_lines.append(f"        subtype: {_q(sp.subtype)}")
                if sp.image_path:
                    yaml_lines.append(f"        image: {_q(sp.image_path)}")
                    if sp.caption:
                        yaml_lines.append(f"        caption: {_q(sp.caption)}")
                    if sp.alt:
                        yaml_lines.append(f"        alt: {_q(sp.alt)}")
                elif sp.file_path and sp.wrap_header is not None:
                    raw_body = (self.workspace / sp.file_path).read_text(encoding="utf-8-sig").strip()
                    if raw_body.startswith(f":::{sp.topic}"):
                        rendered_md = raw_body
                    else:
                        rendered_md = f"{sp.wrap_header}\n{raw_body}\n{sp.wrap_footer or ':::'}"
                    rel_md = f"{specs_dir}/{comp.id}/{sp.spec_id}.md"
                    full_md = self.workspace / rel_md
                    full_md.parent.mkdir(parents=True, exist_ok=True)
                    full_md.write_text(rendered_md.rstrip() + "\n", encoding="utf-8")
                    yaml_lines.append(f"        file: {_q(rel_md)}")
                elif sp.file_path and sp.markdown is None:
                    yaml_lines.append(f"        file: {_q(sp.file_path)}")
                elif sp.markdown is not None:
                    rel_md = f"{specs_dir}/{comp.id}/{sp.spec_id}.md"
                    full_md = self.workspace / rel_md
                    full_md.parent.mkdir(parents=True, exist_ok=True)
                    full_md.write_text(sp.markdown.rstrip() + "\n", encoding="utf-8")
                    yaml_lines.append(f"        file: {_q(rel_md)}")

        out_manifest.parent.mkdir(parents=True, exist_ok=True)
        out_manifest.write_text("\n".join(yaml_lines) + "\n", encoding="utf-8")
        return out_manifest

    def sync(
        self,
        manifest_path: str | Path = "session.yaml",
        *,
        dry_run: bool = False,
        mby: str = "mby",
    ) -> dict[str, Any]:
        written = self.write(manifest_path)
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
