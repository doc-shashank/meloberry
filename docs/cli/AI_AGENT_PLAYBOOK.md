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

Discover flags on demand without dumping giant help blobs:

```bash
mby help pdf masks --json
mby draft batch --help --json
```

---

## 2. Canonical Live Agent Workflow (Studio-Synced)

```bash
# 1. Inspect current draft (outline default) or list starter presets
mby draft get --workspace . --json
mby preset list --json

# 2. Write long prose/tables in ./content/*.md and wire components in ./build_study.py
python build_study.py   # emits ./session.json (canonical JSON Session IR)

# 3. Pre-flight dry-run (collects ALL structural + content errors in one pass)
mby draft sync ./session.json --dry-run --workspace . --json

# 4. Apply & sync live to Meloberry Studio (.meloberry/draft.json + events.jsonl)
mby draft sync ./session.json --workspace . --json

# 5. Verify full lint & compile WebApp + all 4 themes + headless CDP verification
mby check --lint --workspace . --json
mby draft finalize --workspace . -o ./dist_web --all-themes --verify --json
```

For surgical multi-step draft edits without regenerating `session.json`, pass an atomic step plan via `mby draft batch <plan.json|-> --workspace . --json`.

---

## 3. Low-Token PDF Unpack, OCR, LaTeX & Draft Bridges (`mby pdf`)

```bash
# 1. Check native PDF engine & ONNX runtime status
mby pdf status --json

# 2. One-shot unpack: extract text + figures arranged by heading into .meloberry/sources/<slug>/ & assets/<slug>/
mby pdf unpack ./chapter4.pdf --workspace . --pattern sections --json

# 3. Fast heading outline, document bookmark tree, or page-range text saved to file (zero stdout bloat)
mby pdf outline <docId> --json
mby pdf text ./chapter4.pdf --headings-only --json
mby pdf text ./chapter4.pdf --pages 1-5 -o ./chapter4_p1_5.md --json

# 4. Targeted figure extraction, OCR, KaTeX equations & surgical box/mask refinement
mby pdf index ./chapter4.pdf --workspace . --json
mby pdf render <docId> --pages 1-3 --json
mby pdf ocr <figureId> --save-masks --json
mby pdf latex <figureId> --json
mby pdf add <docId> --page 1 --box 40,80,420,260 --category diagram --json
mby pdf masks <figureId> add --rect 120,140,80,18 --label "Atrium" --json
mby pdf extract ./chapter4.pdf "Figure 4.1" --workspace . --obfuscate-labels --emit-boxes-json --for relabel --json

# 5. Direct PDF-to-draft bridges (with page-level sourceCitation metadata)
mby pdf apply-spec <figureId> --topic relabel --workspace . --json
mby pdf unpack-draft <docId> --workspace . --json
```

Use the generated `assets/*.png` and `.meta.json` sidecars directly in `q.relabel(image=..., masks=...)` or `a.diagram_explore(image=..., masks=...)`. Always proofread extracted captions/labels for PDF ligature/OCR glitches (`fbrin` → `fibrin`, `fow` → `flow`).

---

## 4. One-Shot Ephemeral Compile & Vault Media (`mby build` & `mby media`)

```bash
mby build ./session.json -o ./dist_web --ephemeral --all-themes --verify --json
mby media library --kind image --limit 10 --json
mby media assets --session Session_2026... --unused --json
```

---

## 5. Spaced-Repetition Analytics, Telemetry & Review Decks (`mby analyze` & `mby review`)

Study runs saved via `mby analyze <webDir> --ingest <report.json>`, `mby analyze --ingest <folder>`, or live `/api/analysis` automatically update `<app-data>/review_schedule.db`.

```bash
# Check due cards, dashboard KPIs, or hydrated weak/leech insights
mby review status --json
mby review dashboard --days 30 --json
mby review insights --workspace . --top 15 --json

# Build a cross-workspace review or non-destructive cram WebApp
mby review build --limit 30 -o ./review_web --all-themes --json
mby review cram --workspace Session_2026... --leeches-only -o ./cram_web --json

# Export a portable v0 review package for Android or Desktop
mby review export android ./daily_review.mbypkg --limit 30 --json
```
