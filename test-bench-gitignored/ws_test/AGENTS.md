# AGENTS.md — Meloberry Workspace Contract

Generated natively by **mby v0.4.1**. Read the exported specification docs in `./docs/` and author study sessions using `./mby_builder.py` -> `./session.json`.

## 1. Workspace & Toolset

- **Workspace Root**: `C:\Users\BRIN\ControllableAppData\BetterAntigravityProjects\Collection01\Meloberry\Project\test-bench-gitignored\ws_test`
- **CLI Command**: `mby` (streamlined CLI; always pass `--json` or set `MBY_AGENT=1`; `--json` returns compact summaries by default — add `--verbose` for full payloads or `--quiet` for minimal counts)
- **Python Builder SDK**: `./mby_builder.py` (zero-dependency Python 3.10+ SDK)
- **Reference Docs**: `./docs/INDEX.md`, `./docs/python-sdk.md`, `./docs/article-blocks.md`, `./docs/quiz-questions.md`

## 2. Execution Contract & Authoring Rules

- **Exit Codes**: `0` Ok, `1` IO/Error, `2` Lint/Validation, `3` NotFound, `4` Conflict, `5` Unauthorized.
- **Strict Topic Scope**:
  - **Article blocks (7)**: `text`, `image`, `callout`, `table`, `diagram-explore`, `reveal`, `link`.
  - **Quiz questions (12)**: `mcq`, `flashcard`, `fill-blank`, `assertion-reason`, `spot-error`, `diff`, `mechanism`, `relabel`, `classify`, `match`, `numeric`, `case`.
- **Curriculum Design**: Presets (`mby preset list --json`) provide structural starters, not full textbook arcs. For large source material, outline your pedagogical modules (paired articles + quizzes) before authoring specs.
- **PDF Ligature & OCR Proofreading**: PDF-extracted captions and mask labels may contain font-ligature or OCR glitches (e.g., `fbrin` -> `fibrin`, `fow` -> `flow`). Always proofread and clean extracted text before embedding.
- **Assets**: All `image` / `masks` paths must be workspace-relative (`assets/...`) and pass magic-byte verification (`.png/.jpg/.jpeg/.gif/.webp/.bmp/.svg`).
- **Never block on servers**: pass `--no-wait` on `build --preview` or `layout edit`.

## 3. Canonical Authoring & Validation Workflow

- **Target Container**: Study Session (Articles + Quizzes)
- **Inspect Draft (outline default)**: `mby draft get --workspace . --json` *(pass `--view full` for inline data)*
- **Refresh Docs / SDK (if missing)**: `mby prime --workspace . --json`
- **Author via Python SDK**: Write long prose/tables in `./content/*.md`, wire components & questions in `./build_study.py` using `from mby_builder import Session`, and run `python build_study.py` to emit canonical `./session.json` (`schemaVersion: "0.0"`).
- **Pre-Flight Dry-Run (All Errors at Once)**: `mby draft sync ./session.json --dry-run --workspace . --json`
- **Apply & Live Studio Sync**: `mby draft sync ./session.json --workspace . --json`
- **Strict Lint Gate & Finalize**: `mby check --lint --workspace . --json` *(exits `2` on any missing/invalid spec; use `mby check --readiness --workspace . --json` for non-failing status)* -> `mby draft finalize --workspace . --all-themes --verify --json`
- **Headless QA**: `mby verify ./dist_web --json`
- **Post-Study Remediation Loop**: Inspect `.meloberry/study-summary.json` or run `mby review insights --workspace . --top 15 --json` to retrieve hydrated weak/leech prompts, recurring distractors, and missed sub-items -> strengthen explanations, callouts, or mnemonics in `build_study.py` / `./content/*.md` (preserving `refKey` values so SRS history reconciles) -> `mby draft sync ./session.json --workspace . --json` -> `mby draft finalize --workspace . --all-themes --verify --json`.

## 4. Exported Specification Docs & Secondary Tools

Full definitions, subtypes, enums, good practices, and pitfalls are exported into `./docs/`:
- [`./docs/INDEX.md`](./docs/INDEX.md) — Scope matrix & workflow overview
- [`./docs/python-sdk.md`](./docs/python-sdk.md) — Complete `mby_builder.py` Python SDK API & examples
- [`./docs/article-blocks.md`](./docs/article-blocks.md) — Exhaustive reference for all 7 article blocks
- [`./docs/quiz-questions.md`](./docs/quiz-questions.md) — Exhaustive reference for all 12 quiz questions
- Quick terminal lookup: `mby spec` (compact index), `mby spec mcq relabel --json`, or `mby spec --schema --json` (Draft 2020-12 JSON Schema).

### Secondary CLI Tools (discover flags on demand via `mby help <cmd> [subcmd] --json`)
- **Surgical & Batch Draft Edits**: `mby draft --help --json` (`draft patch`, `draft comp`, `draft spec`, `draft batch` for edits without regenerating `session.json`).
- **Media & Upload Vault**: `mby media library --json`, `mby media upload <file> --session <id> --json`, `mby media assets --unused --json`, `mby media optimize <sha256|file> --json`, `mby media cleanup --json`.
- **Session Inspection**: `mby session census --json`, `mby session list --json`, `mby session info --json`.
- **Curriculum Presets**: `mby preset list --json`, `mby preset show <id> --json`, `mby preset apply <id> --workspace . --json`.
- **Layout Profiles**: `mby layout get --json` (non-default overrides), `mby layout get mcq --json`, `mby layout set <target> <prop> <val> --json`, `mby layout --help --json`.
- **One-Shot Build & Packages**: `mby build --help --json` (ephemeral/single-file WebApp builds), `mby pkg --help --json` (`.mbypkg` v0 export, course pack, inspect, import, `open-for-edit`).
- **Spaced-Repetition & Diagnostics**: `mby review status --json`, `mby review insights --workspace . --json`, `mby review dashboard --json`, `mby review exam list --json`, `mby review cram --json`, `mby review reconcile <wsId> --json`, `mby review --help --json`.

## 5. Live CLI & Workspace Sync Workflow

- **Live Studio Sync**: `mby draft`, `mby preset apply`, `mby pdf extract`/`unpack`, and `mby build` append structured events to `.meloberry/events.jsonl` by default (opt out with `--no-signal` or `MBY_SIGNAL=0`). Meloberry Studio tails new events and `./assets/` changes live.
- **Native PDF Unpack, Text, Figure & Mask Engine (`mby pdf`)**:
  - `mby pdf status --json`
  - **One-Shot Unpack (recommended for textbook PDFs)**: `mby pdf unpack <pdf> --workspace . --pattern sections --json` *(extracts structured text + figures into `.meloberry/sources/<slug>/` + `assets/<slug>/` and returns a compact manifest with section paths & token counts; supports `--pattern sections|pages|single`, `--pages 1-5`, `--no-figures`)*
  - **Fast Outline / Text to File**: `mby pdf text <pdf|docId> --headings-only --json` or `mby pdf text <pdf|docId> --pages 1-5 -o ./source.md --json`
  - **Targeted Figure Extraction**: `mby pdf index <pdf> --workspace . --json` -> `mby pdf extract <pdf|docId> [selectors...] --workspace . --obfuscate-labels --emit-boxes-json --for relabel --json`
  - **Surgical Page Render, Outline, OCR, LaTeX & Mask Editing**: `mby pdf outline <docId|pdf> --json`, `mby pdf render <pdf|docId> --pages 1-3 --json`, `mby pdf ocr <figureId> --json`, `mby pdf latex <figureId|docId> --json`, `mby pdf ls --json`, `mby pdf get <docId|figureId> --view full --json`, `mby pdf add <docId> --page 1 --box x,y,w,h --json`, `mby pdf patch <figureId> --box x,y,w,h --json`, `mby pdf masks <figureId> [auto|list|add|rm|clear] --json`
  - **PDF-to-Draft Bridge**: `mby pdf apply-spec <figureId> --topic image --workspace . --json`, `mby pdf batch-apply <items.json|-> --workspace . --json`, `mby pdf unpack-draft <docId|pdf> --workspace . --json`, `mby pdf resolve-citation --page 1 --doc <docId> --json`
