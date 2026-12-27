# `mby` CLI Command Reference (14 Core Verbs)

`mby` is Meloberry's AI-agent-first 14-verb CLI (`v0.5.2`). Pass `--json` (or set `MBY_AGENT=1`) for minified single-line JSON envelopes (`{"success":true,"data":...}`). Use `mby help <command> <subcommand> --json` or `mby <command> <subcommand> --help --json` for token-efficient subcommand-scoped help (`--verbose` expands all options on top-level `--help --json`).

## All 14 Commands

| Verb | Usage | Notes |
| :--- | :--- | :--- |
| `prime` | `prime [docs\|prompt] [--workspace d] [--session id] [--mode direct\|liveAgent] [--role text] [--plain-text] [-o f]` | Default `docs` exports `AGENTS.md`, `mby_builder.py`, and `./docs/*.md`. `prompt` renders compact session-aware Markdown (or `plainText` with `--plain-text`) directly from `<SessionId>.db` |
| `spec` | `spec [topic\|@group...] [--templates] [--nested] [--icons] [--schema]` | Bare `spec` returns a compact topic index; `--icons` returns compact icon metadata; pass topics/groups/`--schema`/`--verbose` for full details |
| `session` | `session <list\|create\|info\|update\|rm\|save\|export-ir\|checkout\|census\|taxonomy> [args...]` | Manages LocalAppData `<SessionId>.db` study sessions (`update` edits title/desc/subject/topic independently; `save` persists canonical `session.json`; `export-ir` projects `<SessionId>.db` to `session.json`; `checkout -o <dir> [--metadata-only]` creates agent workbenches or metadata exports; `census` computes counts; `taxonomy <list\|prune-orphans>` manages Subjects & Topics) |
| `media` | `media <upload\|library\|assets <list\|prune>\|optimize\|cleanup> [args...]` | Manages SHA-256 deduplicated Vault uploads, paginated library inspection (`--limit`/`--all`), session asset hygiene (`assets list [sessionId] [--unused]` / `assets prune [sessionId]` decoupled from global vault cleanup), image optimization, and global orphan cleanup (`cleanup`) |
| `preset` | `preset <list\|show> [presetId]` | Read-only inspection of built-in/custom starter presets (pass `--preset <id>` to `session create`; manage custom presets in Studio) |
| `pdf` | `pdf <runtime <status\|install\|uninstall>\|unpack\|outline\|text\|index\|extract\|render\|ocr\|latex\|masks <auto\|list\|add\|rm\|clear> <figId>\|ls\|get\|cache clear> [args...]` | Streamlined 13-subcommand agent PDF intelligence engine: `runtime`, `unpack` (`--offline`), `outline` (`--source auto\|bookmarks\|headings`, `--pages`, `-o`), `text` (`--pages`, `--format markdown\|json`, `-o`), `index`, `extract` (`--emit-boxes-json`, `--for relabel\|diagram-explore`), `render`, local Windows `ocr`, KaTeX `latex`, surgical `masks` (`auto [--ocr --dpi]`, `add --box/--poly --mask-style --mask-color`, `rm <figId> <index>`, `list`, `clear`), `ls`, `get`, and `cache clear` |
| `check` | `check [sessionId[#addr]\|session.json\|-] [--readiness]` | Unified mandatory validator auto-detecting `Session_*[#addr]` vs `session.json`/`-` (or `.meloberry-session` pointer). Fails with exit `2` on any `PendingSpecs` or lint error unless `--readiness` is passed (exit `0` report) |
| `build` | `build <sessionId\|session.json\|-> [-o webDir\|out.html] [--single-file] [--all-themes] [--theme <t>] [--verify] [--static-only] [--timeout 30] [--save-session] [--session <id>] [--attach-source <f>...] [--skip-invalid] [--preview] [--no-wait]` | Compiles standalone offline HTML/CSS/JS Study WebApp (`session.json` builds are ephemeral by default; pass `--save-session` or `--session <id>` to persist; `--skip-invalid` opts into partial build reporting `skippedItems[]`) |
| `pkg` | `pkg <export\|inspect\|import\|open-for-edit> [args...]` | Portable `.mbypkg` v0 archive export (`export <sessionId...> [--platform desktop\|android] [-o path] [--title t] [--desc d] [--include-layout] [--skip-invalid]`), SHA-256 inspection, conflict-safe import defaulting to `<app-data>/sessions/` (`--copy`/`--overwrite`), and unpacking into a managed session or canonical `session.json` folder (`open-for-edit <file.mbypkg> [-o dir] [--activate-bridge]`) |
| `layout` | `layout <get\|set\|reset> [args...]` | Global and entity layout profile configuration (bare `layout get` returns non-default overrides unless `<target>` or `--verbose` is given; GUI Studio owns the visual Layout Editor) |
| `verify` | `verify <webDir\|out.html> [--static-only] [--timeout 30]` | Automated WebApp QA statically (`--static-only`) or via zero-touch headless Edge/Chrome CDP inspection |
| `analyze` | `analyze <ingest <file\|dir\|-> [webDir] \| live <webDir> [--no-wait] \| report <webDir\|report.json> [--all]>` | Ingests single telemetry reports, watched folders of `*.analysis.json`, or live `/api/analysis` sessions into `review_schedule.db`, or summarizes saved runs |
| `review` | `review <status\|insights\|dashboard\|config\|exam\|reconcile\|build\|export> [args...]` | Spaced-repetition due queue (`status`), hydrated weak/leech dossiers (`insights --limit <n>`), KPIs/forecast (`dashboard`), SRS config (`config --leech-threshold <n>`), exam targets (`exam list\|set <wsId>\|rm <wsId>`), RefKey reconciliation (`reconcile`), and review/cram decks (`build [--cram]` / `export --platform <p> [--cram]`) |
| `version` | `version [--json]` | CLI version, .NET runtime, and active `data.capabilities` (omitted on `--quiet`) |

## Global Options
- `--json`: Minified single-line JSON envelope (`{"success":true,"data":...}`).
- `--app-data <dir>` (`MBY_APP_DATA`): Full clean-room AppData isolation (including ONNX runtime/models).
- `--app-data-temp <dir>` (`MBY_APP_DATA_TEMP`): Shifts mutable program-generated AppData (`sessions/`, DBs, `uploads/`, `pdf_cache/`, `logs/`) while reusing permanent ONNX runtime/models from `%LOCALAPPDATA%\Meloberry\studio\onnx\`. Mutually exclusive with `--app-data`.
- `--quiet` / `--verbose`: Minimal counts or full DTO expansion.
- `-h, --help` / `-v, --version`: Scoped help or version info.

## Exit Codes
- `0` Success
- `1` IO / Unexpected Error
- `2` Validation / Lint Failure
- `3` Not Found
- `4` Conflict
- `5` Unauthorized
