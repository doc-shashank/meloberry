# AI Agent Playbook

Minimal-token recipes for AI coding agents authoring study WebApps and reviewing attempt telemetry with the 9-verb `mby` CLI and the workspace Python Builder SDK (`mby_builder.py`).

---

## 1. Bootstrap Workspace Docs & Python SDK

When Meloberry Studio checks out an AI Workbench (or when you run `mby prime`), Meloberry exports a lean `AGENTS.md`, exhaustive `<workspace>/docs/`, and the zero-dependency `./mby_builder.py` SDK:

```bash
mby prime --workspace . --json
```

Exported files:
- `./AGENTS.md` — Lean workspace contract, scope matrix, curriculum & PDF OCR caveats
- `./mby_builder.py` — Zero-dependency Python 3.10+ Builder SDK (`Session`, `Article`, `Quiz`, `CaseStudy`, `blank`, `error`, plus `to_preset_dict()`, `save_preset()`, and `apply_preset()`)
- `./docs/INDEX.md`, `./docs/python-sdk.md`, `./docs/article-blocks.md`, `./docs/quiz-questions.md`

Discover flags on demand without dumping giant help blobs:

```bash
mby preset apply --help --json
mby spec preset --json
mby session save --help --json
```

---

## 2. Canonical 3-Step Authoring Workflow

```bash
# 1. Inspect existing sessions, taxonomy, or starter presets
mby session list --json
mby session taxonomy --json
mby preset list --json

# 2. Write long prose/tables in ./content/*.md and wire components in ./build_study.py
python build_study.py   # emits ./session.json

# 3. Validate -> Save -> Build & Verify (or export .mbypkg)
mby check ./session.json --json
mby session save ./session.json --json
mby build <sessionId> -o ./dist_web --all-themes --verify --json
mby pkg export <sessionId> -o ./study.mbypkg --include-layout --json
```

Inside a checked-out workbench, `mby session save ./session.json --json` automatically updates the linked session in place. Use `mby session export-ir <sessionId> -o ./session.json --json` to export an existing session back to `session.json`.

---

## 3. Validated Preset Blueprints (`mby preset`)

```bash
# Inspect built-in and custom presets
mby preset list --json
mby preset show session-standard-study --json

# Import a validated blueprint directly from an existing session (strips authored content)
mby preset import --from-session <sessionId> --name "Cardiology Blueprint" --json

# Export and re-import portable .mbypreset v0 files
mby preset export <sessionId> -o ./cardio.mbypreset --json
mby preset import ./cardio.mbypreset --json

# Apply a preset to an empty/pending-only session (no --force needed)
mby preset apply session-standard-study <sessionId> --json
```

> **WARNING (DESTRUCTIVE):** `mby preset apply` permanently replaces all existing components, blocks, questions, and link cards in scope with empty `PendingSpecs` placeholders. Overwriting authored content is blocked with exit `4` (`Preset.OverwriteRequiresForce`) unless `--force` is passed, and may lead to unintended outcomes.

---

## 4. Low-Token PDF Unpack, Outline, Text, Figure Extraction & Page Rendering (`mby pdf`)

```bash
# 1. Check PDF engine & figure-detection runtime status
mby pdf runtime status --json

# 2. One-shot unpack: extract text + figures arranged by heading into .meloberry/sources/<slug>/
mby pdf unpack ./chapter4.pdf --workspace . --pattern sections --json

# 3. Fast bookmark/heading outline or page-range text saved to file (zero stdout bloat)
mby pdf outline ./chapter4.pdf --source headings --pages 1-20 -o ./toc.md --json
mby pdf text ./chapter4.pdf --pages 1-5 -o ./chapter4_p1_5.md --json

# 4. Targeted figure extraction & QA page rendering
mby pdf extract ./chapter4.pdf "Figure 4.1" --workspace . --emit-boxes-json --for relabel --json
mby pdf render ./chapter4.pdf --pages 1-3 --dpi 150 --json
```

Use the generated figure images and `.meta.json` sidecars directly (from `assets/` or `.meloberry/sources/<slug>/...`) in `q.relabel(image=..., masks=...)` or `a.diagram_explore(image=..., masks=...)`. Always proofread extracted captions/labels for PDF ligature/OCR glitches (`fbrin` → `fibrin`, `fow` → `flow`). *(Interactive mask surgery, OCR, and LaTeX extraction run in Meloberry Studio's PDF Workbench.)*

---

## 5. One-Shot Ephemeral Compile & Verify (`mby build`)

```bash
mby build ./session.json -o ./dist_web --all-themes --verify --json
```

---

## 6. Attempt Telemetry, Spaced-Repetition Review & Targeted Remediation (`mby review`)

Attempted WebApp study runs ingested via `mby review ingest <file|dir|->` automatically update the spaced-repetition schedule.

```bash
# Ingest attempt telemetry
mby review ingest ./exported_reports --json

# Inspect dashboard KPIs or hydrated weak/leech insights
mby review dashboard --days 30 --json
mby review insights --workspace . --limit 15 --json

# Build a cross-workspace review or non-destructive cram WebApp
mby review build --limit 30 -o ./review_web --all-themes --json
mby review build --cram --workspace Session_2026... --leeches-only -o ./cram_web --json

# Export a portable v0 review package for Android or Desktop
mby review export --platform android -o ./daily_review.mbypkg --limit 30 --json
```
