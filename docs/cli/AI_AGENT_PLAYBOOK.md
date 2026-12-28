# AI Agent Playbook

Minimal-token recipes for AI coding agents authoring study WebApps and reviewing attempt telemetry with the 11-verb `mby` CLI and the workspace Python Builder SDK (`mby_builder.py`).

---

## 1. Bootstrap Workspace Docs & Python SDK

When Meloberry Studio checks out an AI Workbench (or when you run `mby prime`), Meloberry exports a lean `AGENTS.md`, exhaustive `<workspace>/docs/`, and the zero-dependency `./mby_builder.py` SDK:

```bash
mby prime --workspace . --json
```

Exported files:
- `./AGENTS.md` — Lean workspace contract, scope matrix, curriculum & PDF OCR caveats
- `./mby_builder.py` — Zero-dependency Python 3.10+ Builder SDK (`Session`, `Article`, `Quiz`, `CaseStudy`, `blank`, `error`)
- `./docs/INDEX.md`, `./docs/python-sdk.md`, `./docs/article-blocks.md`, `./docs/quiz-questions.md`

Discover flags on demand without dumping giant help blobs:

```bash
mby help pdf masks --json
mby session save --help --json
```

---

## 2. Canonical 3-Step Authoring Workflow

```bash
# 1. Inspect existing sessions, taxonomy, or starter presets
mby session list --json
mby session taxonomy --json
mby session preset list --json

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

## 3. Low-Token PDF Unpack, Outline, OCR, LaTeX & Masking (`mby pdf`)

```bash
# 1. Check PDF engine & figure-detection runtime status
mby pdf runtime status --json

# 2. One-shot unpack: extract text + figures arranged by heading into .meloberry/sources/<slug>/
mby pdf unpack ./chapter4.pdf --workspace . --pattern sections --json

# 3. Fast bookmark/heading outline or page-range text saved to file (zero stdout bloat)
mby pdf outline ./chapter4.pdf --source headings --pages 1-20 -o ./toc.md --json
mby pdf text ./chapter4.pdf --pages 1-5 -o ./chapter4_p1_5.md --json

# 4. Targeted figure extraction, OCR, KaTeX equations & surgical mask refinement
mby pdf index ./chapter4.pdf --workspace . --json
mby pdf render <docId> --pages 1-3 --json
mby pdf ocr <figureId> --json
mby pdf latex <figureId> --json
mby pdf masks auto <figureId> --ocr --dpi 240 --json
mby pdf masks add <figureId> --box 120,140,80,18 --label "Atrium" --mask-style solid --json
mby pdf extract ./chapter4.pdf "Figure 4.1" --workspace . --emit-boxes-json --for relabel --json
```

Use the generated figure images and `.meta.json` sidecars directly (from `assets/` or `.meloberry/sources/<slug>/...`) in `q.relabel(image=..., masks=...)` or `a.diagram_explore(image=..., masks=...)`. Always proofread extracted captions/labels for PDF ligature/OCR glitches (`fbrin` → `fibrin`, `fow` → `flow`).

---

## 4. One-Shot Ephemeral Compile & Media Library (`mby build` & `mby media`)

```bash
mby build ./session.json -o ./dist_web --all-themes --verify --json
mby media library --kind image --limit 10 --json
mby media assets list Session_2026... --unused --json
mby media assets prune Session_2026... --json
```

---

## 5. Attempt Telemetry, Spaced-Repetition Review & Targeted Remediation (`mby review`)

Attempted WebApp study runs ingested via `mby review ingest <report.json> [webDir]` or `mby review ingest <folder>` automatically update the spaced-repetition schedule and can be summarized via `mby review report <webDir|report.json> [--all]`.

```bash
# Ingest attempt telemetry & inspect reports
mby review ingest ./exported_reports --json
mby review report ./study_web --all --json

# Check due cards, dashboard KPIs, upcoming exams, or hydrated weak/leech insights
mby review status --json
mby review dashboard --days 30 --json
mby review exams --json
mby review insights --workspace . --limit 15 --json

# Build a cross-workspace review or non-destructive cram WebApp
mby review build --limit 30 -o ./review_web --all-themes --json
mby review build --cram --workspace Session_2026... --leeches-only -o ./cram_web --json

# Export a portable v0 review package for Android or Desktop
mby review export --platform android -o ./daily_review.mbypkg --limit 30 --json
```
