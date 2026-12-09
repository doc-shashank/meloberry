# AI Agent Playbook

Minimal-token recipes for AI coding agents authoring study WebApps with `mby` and the workspace Python Builder SDK (`mby_builder.py`).

---

## 1. Bootstrap Workspace Docs & Python SDK

When Meloberry Studio activates a workspace (or when you run `mby prime`), Meloberry exports a lean `AGENTS.md`, exhaustive `<workspace>/docs/`, and the zero-dependency `./mby_builder.py` SDK:

```bash
mby prime --workspace . --json
```

Exported files:
- `./AGENTS.md` — Lean workspace contract, scope matrix, curriculum & PDF OCR caveats
- `./mby_builder.py` — Zero-dependency Python 3.10+ Builder SDK (`Session`, `Article`, `Quiz`, `CaseBuilder`, `blank`, `error`)
- `./docs/INDEX.md`, `./docs/python-sdk.md`, `./docs/article-blocks.md`, `./docs/quiz-questions.md`

---

## 2. Canonical Live Agent Workflow (Studio-Synced)

```bash
# 1. Inspect current draft (or list starter presets)
mby draft get --workspace . --json
mby preset list --json

# 2. Write long prose/tables in ./content/*.md and wire components in ./build_study.py
python build_study.py   # emits ./session.yaml + ./generated-specs/*.md

# 3. Pre-flight dry-run (collects ALL structural + content errors in one pass)
mby draft sync ./session.yaml --dry-run --workspace . --json

# 4. Apply & sync live to Meloberry Studio (.meloberry/draft.json + events.jsonl)
mby draft sync ./session.yaml --workspace . --json

# 5. Verify full lint & compile WebApp + all 4 themes + headless CDP verification
mby check --lint --workspace . --json
mby draft finalize --workspace . -o ./dist_web --all-themes --verify --json
```

---

## 3. Low-Token PDF Figure Extraction (`mby pdf`)

```bash
# 1. Check melomg availability & ONNX runtime
mby pdf status --json

# 2. Index figures in a textbook chapter
mby pdf index ./chapter4.pdf --workspace . --json

# 3. Extract figures (optionally obfuscated + ready-to-paste normalized [0..1] boxes YAML)
mby pdf extract ./chapter4.pdf "Figure 4.1" --workspace . --obfuscate-labels --emit-boxes-yaml --for relabel --json
```

Use the generated `assets/*.png` and `.masks.json` sidecars directly in `q.relabel(image=..., masks=...)` or `a.diagram_explore(image=..., masks=...)`. Always proofread extracted captions/labels for PDF ligature/OCR glitches (`fbrin` → `fibrin`, `fow` → `flow`).

---

## 4. One-Shot Ephemeral Compile & Verify

```bash
mby build ./articles/ -o ./dist_web --ephemeral --all-themes --verify --json
```

---

## 5. Spaced-Repetition Telemetry & Review Decks

Live `/api/analysis` runs and `mby analyze <webDir> --ingest <report.json>` automatically feed `<app-data>/review_schedule.db`:

```bash
# Inspect due review queue (all workspaces or scoped to one)
mby review status --json

# Compile a cross-workspace WebApp or portable .mbypkg v0 review deck
mby review build --limit 30 -o ./review_web --all-themes --json
mby review export android ./daily_review.mbypkg --limit 30 --json
```

---

## 5. Spaced-Repetition Telemetry & Review Decks (`mby review`)

Study runs saved via `mby analyze <webDir> --ingest <report.json>` or live `/api/analysis` automatically update `<app-data>/review_schedule.db`.

```bash
# Check due cards across all workspaces (or filter by --workspace / --kind)
mby review status --json

# Build a cross-workspace review WebApp (supports --prune-orphans and --all-themes)
mby review build --limit 30 -o ./review_web --all-themes --json

# Export a portable v0 review package for Android or Desktop
mby review export android ./daily_review.mbypkg --limit 30 --json
```
