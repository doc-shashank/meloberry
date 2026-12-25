# Meloberry Python Builder SDK (`mby_builder.py`)

`./mby_builder.py` is a zero-dependency Python 3.10+ SDK emitted into every active workspace. It enforces article/quiz scope at the Python API level, validates enums and referenced files locally, and compiles directly to canonical `./session.json` (`schemaVersion: "0.0"`).

## Quick Start

```python
from mby_builder import Session, blank, error

s = Session("Hemostasis & Thrombosis", description="Coagulation cascade & disorders")

with s.article("Primary Hemostasis", id="art_hemo") as a:
    a.text(file="content/01_intro.md", id="intro")
    a.image("assets/fig1.png", caption="Platelet adhesion", id="fig_plug")
    a.callout("clinical", "vWF deficiency impairs GpIb adhesion.", title="vWD Pearl")
    a.table(file="content/01_table.md", hideable_cols=[2, 3], sticky_first_col=True)
    a.reveal([("Step 1", "Endothelial injury"), ("Step 2", "vWF binding")], show_first=True)
    a.link("vwf", "Von Willebrand factor bridges subendothelial collagen and GpIb.", title="vWF")

with s.quiz("Hemostasis Check", id="quiz_hemo") as q:
    q.mcq(
        prompt="Which glycoprotein mediates platelet adhesion to vWF?",
        options=[("GpIb", True), ("GpIIb/IIIa", False), ("GpIa/IIa", False)],
        explanation="GpIb binds vWF; GpIIb/IIIa mediates aggregation.",
    )
    q.flashcard("Primary hemostasis product?", "Temporary platelet plug")
    q.fill_blank(f"Adhesion requires {blank('vWF', aliases=['von Willebrand factor'])}.")
    q.assertion_reason(
        assertion="Aspirin prolongs bleeding time.",
        reason="Aspirin irreversibly inhibits COX-1.",
        answer="both-explain",
    )
    q.spot_error(f"In [primary hemostasis], [GpIb] binds {error('fibrinogen', fix='vWF')}.", require_fix=True)
    q.mechanism(["Tissue factor exposure", "Factor VIIa activation", "Thrombin burst"], distractors=["Plasminogen activation"])
    q.relabel(image="assets/fig1.png", masks="assets/fig1.meta.json", mode="bank", style="blur")
    q.classify({"Intrinsic": ["Factor XII", "Factor XI"], "Extrinsic": ["Factor VII"]})
    q.match([("GpIb", "Adhesion"), ("GpIIb/IIIa", "Aggregation")], distractors=["Fibrinolysis"])
    q.numeric("Normal platelet lower bound (x10^9/L)?", answer=150, tolerance=5, tolerance_mode="percent", unit="x10^9/L")
    q.case("A 14-year-old presents with epistaxis...", title="Bleeding Vignette") \
        .add_mcq("Most likely diagnosis?", [("vWD", True), ("Hemophilia A", False)]) \
        .add_numeric("Normal bleeding time upper limit (min)?", answer=9, tolerance=10, tolerance_mode="percent", unit="min")

s.write("session.json")
# Or validate directly via CLI:
# s.sync(dry_run=True, mby="mby")
```

## Nested `CaseBuilder` Methods
`q.case(...)` supports all 11 non-case quiz sub-question types (nested `case` inside `case` and `bodyFile` inside sub-questions are disallowed):
`add_mcq`, `add_flashcard`, `add_fill_blank`, `add_assertion_reason`, `add_spot_error`, `add_diff`, `add_mechanism`, `add_relabel`, `add_classify`, `add_match`, `add_numeric`.

## Good Practices
- Put long article prose and plain GFM pipe tables in `./content/*.md` and reference them via `file="content/..."` on supported top-level specs.
- Use explicit `id=` slugs (`^[a-z0-9][a-z0-9_-]{0,31}$`) so spec IDs stay stable when reordering.
- Prefer `masks="assets/fig.meta.json"` on `relabel()` / `diagram_explore()` instead of manually copying box coordinates. When authoring manual `boxes=`, `rect` is **normalized `0.0–1.0` image fractions `[x, y, w, h]`** (`0 <= x,y < 1`, `w,h > 0`, `x+w <= 1`, `y+h <= 1` — never pixel coordinates).
- Note that `mby draft sync ./session.json` performs a full declarative replace of components/specs (preserving workspace preferences), and `mby draft finalize -o ./dist_web` gives a deterministic output directory.
- Always run `mby draft sync ./session.json --dry-run --workspace . --json` (runs full content lint) before committing.

## Pitfalls to Avoid
- Do not use reserved positional IDs (`c1`, `q1`, `c2`, `q2`) as explicit `id=` values.
- Do not pass both `masks=` and `boxes=` to `relabel()` or `diagram_explore()` — choose one.
- Do not pass both inline `text`/`markdown` and `file=` to specs that support `bodyFile`.
- `case()` requires at least 2 sub-questions.
- Always proofread PDF-extracted captions and mask labels (check `needsReview: true`) before embedding.