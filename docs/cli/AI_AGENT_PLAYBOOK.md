# AI Agent Playbook

Minimal-token recipes for AI coding agents authoring study WebApps with the 14-verb `mby` CLI and the workspace Python Builder SDK (`mby_builder.py`).

---

## 1. Bootstrap Workspace Docs & Python SDK

When Meloberry Studio checks out an AI Workbench (or when you run `mby prime`), Meloberry exports a lean `AGENTS.md`, exhaustive `<workspace>/docs/`, and the zero-dependency `./mby_builder.py` SDK:

```bash
mby prime --workspace . --json
```

Exported files:
- `./AGENTS.md` — Lean workspace contract, scope matrix, curriculum & PDF OCR caveats
- `./mby_builder.py` — Zero-dependency Python 3.10+ Builder SDK (`Session`, `Article`, `Quiz`, `CaseBuilder`, `blank`, `error`)
- `./docs/INDEX.md`, `./docs/python-sdk.md`, `./docs/article-blocks.md`, `./docs/quiz-questions.md`

Discover flags on demand without dumping giant help blobs:

```bash
mby help pdf masks --json
mby session save --help --json
```

---

## 2. Canonical 3-Step Authoring Workflow (Unified `<SessionId>.db`)

```bash
# 1. Inspect existing sessions, taxonomy, or starter presets
mby session list --json
mby session taxonomy list --json
mby preset list --json

# 2. Write long prose/tables in ./content/*.md and wire components in ./build_study.py
python build_study.py   # emits ./session.json (canonical JSON Session IR)

# 3. Validate -> Persist -> Build & Verify (or export .mbypkg)
mby check ./session.json --json
mby session save ./session.json --json
mby build <sessionId> -o ./dist_web --all-themes --verify --json
mby pkg export <sessionId> -o ./study.mbypkg --include-layout --json
```

Inside a checked-out workbench (containing `.meloberry-session`), `mby session save ./session.json --json` automatically updates the linked `<SessionId>.db` in place. Use `mby session export-ir <sessionId> -o ./session.json --json` to project an existing session back to canonical IR.

---

## 3. Low-Token PDF Unpack, Outline, OCR, LaTeX & Masking (`mby pdf`)

```bash
# 1. Check native PDF engine & ONNX runtime status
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

Use the generated `assets/*.png` and `.meta.json` sidecars directly in `q.relabel(image=..., masks=...)` or `a.diagram_explore(image=..., masks=...)`. Always proofread extracted captions/labels for PDF ligature/OCR glitches (`fbrin` → `fibrin`, `fow` → `flow`).

---

## 4. One-Shot Ephemeral Compile & Vault Media (`mby build` & `mby media`)

```bash
mby build ./session.json -o ./dist_web --all-themes --verify --json
mby media library --kind image --limit 10 --json
mby media assets list Session_2026... --unused --json
mby media assets prune Session_2026... --json
```

---

## 5. Spaced-Repetition Analytics, Telemetry & Review Decks (`mby analyze` & `mby review`)

Study runs saved via `mby analyze ingest <report.json> <webDir>`, `mby analyze ingest <folder>`, or live `/api/analysis` automatically update `<app-data>/review_schedule.db`.

```bash
# Check due cards, dashboard KPIs, or hydrated weak/leech insights
mby review status --json
mby review dashboard --days 30 --json
mby review insights --workspace . --limit 15 --json

# Build a cross-workspace review or non-destructive cram WebApp
mby review build --limit 30 -o ./review_web --all-themes --json
mby review build --cram --workspace Session_2026... --leeches-only -o ./cram_web --json

# Export a portable v0 review package for Android or Desktop
mby review export --platform android -o ./daily_review.mbypkg --limit 30 --json
```
