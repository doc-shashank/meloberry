# `mby` CLI Command Reference (11 Core Verbs)

`mby` is Meloberry's AI-agent-first 11-verb Author + Attempt-Reviewer CLI. Pass `--json` (or set `MBY_AGENT=1`) for minified single-line JSON envelopes (`{"success":true,"data":...}`). Use `mby help <command> <subcommand> --json` or `mby <command> <subcommand> --help --json` for token-efficient subcommand-scoped help (`--verbose` expands all options on top-level `--help --json`).

## All 11 Commands

| Verb | Usage | Notes |
| :--- | :--- | :--- |
| `prime` | `prime [--workspace dir] [-o file] [--force]` | Exports `AGENTS.md`, `mby_builder.py`, and `./docs/*.md` into the active workspace |
| `spec` | `spec [topic\|@group...] [--templates] [--nested] [--subtype variant] [--schema]` | Bare `spec` returns a compact topic index; pass topics/groups/`--schema`/`--verbose` for full details |
| `session` | `session <list\|create\|info\|update\|rm\|save\|export-ir\|checkout\|census\|taxonomy\|preset <list\|show>> [args...]` | Manages study sessions (`update` edits title/desc/subject/topic independently; `save` persists `session.json`; `export-ir` exports a saved session to `session.json`; `checkout -o <dir> [--metadata-only]` creates agent workbenches or metadata exports; `census` computes counts; flat `taxonomy [--subject] [--status]` lists Subjects & Topics; `preset <list\|show>` inspects starter presets for `session create --preset`) |
| `media` | `media <upload\|library\|assets <list\|prune>\|optimize> [args...]` | Manages shared media library uploads, paginated library inspection (`--limit`/`--all`), session asset hygiene (`assets list [sessionId] [--unused]` / `assets prune [sessionId]`), and image optimization |
| `pdf` | `pdf <runtime <status\|install>\|unpack\|outline\|text\|index\|extract\|render\|ocr\|latex\|masks <auto\|list\|add\|rm\|clear> <figId>\|ls\|get> [args...]` | 12-subcommand PDF extraction engine: `runtime <status\|install>`, `unpack` (`--offline`), `outline` (`--source auto\|bookmarks\|headings`, `--pages`, `-o`), `text` (`--pages`, `--format markdown\|json`, `-o`), `index`, `extract` (`--emit-boxes-json`, `--for relabel\|diagram-explore`), `render`, local Windows `ocr`, KaTeX `latex`, surgical `masks` (`auto [--ocr --dpi]`, `add --box/--poly --mask-style --mask-color`, `rm <figId> <index>`, `list`, `clear`), `ls`, and `get` |
| `check` | `check [sessionId[#addr]\|session.json\|-] [--readiness]` | Unified mandatory validator auto-detecting `Session_*[#addr]` vs `session.json`/`-` (or checked-out workbench session). Fails with exit `2` on any incomplete/invalid spec or lint error unless `--readiness` is passed (exit `0` report) |
| `build` | `build <sessionId\|session.json\|-> [-o webDir\|out.html] [--single-file] [--all-themes] [--theme <t>] [--verify] [--static-only] [--timeout 30] [--save-session] [--session <id>] [--attach-source <f>...] [--skip-invalid]` | Compiles standalone offline HTML/CSS/JS Study WebApp (`session.json` builds are ephemeral by default; pass `--save-session` or `--session <id>` to save; `--attach-source` requires `--save-session` or `--session <id>` with `session.json`; `--skip-invalid` opts into partial build reporting `skippedItems[]`) |
| `pkg` | `pkg <export\|inspect\|import\|open-for-edit> [args...]` | Portable `.mbypkg` archive export (`export <sessionId...> [--platform desktop\|android] [-o path] [--title t] [--desc d] [--include-layout] [--skip-invalid]`), read-only inspection, conflict-safe import (`--copy`/`--overwrite`), and unpacking into a managed session or editable folder (`open-for-edit <file.mbypkg> [-o dir] [--activate-bridge]`) |
| `verify` | `verify <webDir\|out.html> [--static-only] [--timeout 30]` | Automated WebApp QA statically (`--static-only`) or via headless browser verification |
| `review` | `review <ingest\|report\|status\|insights\|dashboard\|exams\|reconcile\|build\|export> [args...]` | Unified attempt-review & SRS verb: ingests `*.analysis.json` telemetry (`ingest <file\|dir\|-> [webDir]`), summarizes saved runs (`report <webDir\|report.json> [--all]`), inspects due queue (`status`), hydrated weak/leech dossiers (`insights --limit <n>`), KPIs/forecast (`dashboard`), read-only exam targets (`exams`), ID reconciliation (`reconcile`), and review/cram decks (`build [--cram]` / `export --platform <p> [--cram]`) |
| `version` | `version [--json]` | CLI version, .NET runtime, and active `data.capabilities` (omitted on `--quiet`) |

*(Visual layout editing, live interactive Study Reader preview, personal exam target/SRS configuration, and global vault/cache/taxonomy maintenance are owned by Meloberry Studio.)*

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
