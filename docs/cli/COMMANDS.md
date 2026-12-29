# `mby` CLI Command Reference (10 Core Verbs / 34 Leaves)

`mby` is Meloberry's AI-agent-first 10-verb Author + Attempt-Reviewer CLI. Pass `--json` (or set `MBY_AGENT=1`) for minified single-line JSON envelopes (`{"success":true,"data":...}`). Use `mby help <command> <subcommand> --json` or `mby <command> <subcommand> --help --json` for token-efficient subcommand-scoped help (`--verbose` expands all options on top-level `--help --json`).

## All 10 Commands

| Verb | Usage | Notes |
| :--- | :--- | :--- |
| `prime` | `prime [--workspace dir] [-o file] [--force]` | Exports `AGENTS.md`, `mby_builder.py`, and `./docs/*.md` into the active workspace |
| `spec` | `spec [topic\|@group...] [--templates] [--nested] [--subtype variant] [--schema]` | Bare `spec` returns a compact topic index; pass topics (including `preset`, `pkg`, `build`, `review`), groups, `--schema`, or `--verbose` |
| `session` | `session <list\|create\|info\|update\|save\|export-ir\|checkout\|taxonomy> [args...]` | Manages study sessions (`update` edits title/desc/subject/topic independently; `save` persists `session.json`; `export-ir` exports a saved session to `session.json`; `checkout -o <dir>` creates agent workbenches; flat `taxonomy [--subject] [--status]` lists Subjects & Topics) |
| `preset` | `preset <list\|show\|apply\|save\|export\|import\|rm> [args...]` | Full validated CRUD for workflow & component `.mbypreset` v0 blueprints (`save` accepts JSON/`-` or `--from-session <id> --name <name>`; `apply` accepts `<presetId>` or `--file <path>` with optional `--comp <id>`). **WARNING (DESTRUCTIVE):** `preset apply` replaces all existing components, blocks, questions, and link cards in scope with empty `PendingSpecs` placeholders; overwriting authored content requires `--force` (exit `4` / `Preset.OverwriteRequiresForce` otherwise) and may lead to unintended outcomes |
| `pdf` | `pdf <runtime <status\|install>\|unpack\|outline\|text\|extract\|render> [args...]` | 7-leaf PDF engine: `runtime <status\|install>`, `unpack` (`--offline`), `outline` (`--source auto\|bookmarks\|headings`, `--pages`, `-o`), `text` (`--pages`, `--format markdown\|json`, `-o`), `extract` (`--emit-boxes-json`, `--for relabel\|diagram-explore`), and `render` (`--pages`, `--dpi`, `--overlay`, `-o`) |
| `check` | `check [sessionId[#addr]\|session.json\|-] [--readiness]` | Unified mandatory validator auto-detecting `Session_*[#addr]` vs `session.json`/`-` (or checked-out workbench session). Fails with exit `2` on any incomplete/invalid spec or lint error unless `--readiness` is passed (exit `0` report) |
| `build` | `build <sessionId\|session.json\|-> [-o webDir\|out.html] [--single-file] [--all-themes] [--theme <t>] [--verify] [--static-only] [--timeout 30] [--save-session] [--session <id>] [--attach-source <f>...] [--skip-invalid]` | Compiles standalone offline HTML/CSS/JS Study WebApp and owns static/headless CDP QA via `--verify` (`session.json` builds are ephemeral by default; pass `--save-session` or `--session <id>` to save; `--attach-source` requires `--save-session` or `--session <id>` with `session.json`; `--skip-invalid` opts into partial build reporting `skippedItems[]`) |
| `pkg` | `pkg <export\|open-for-edit> [args...]` | Portable `.mbypkg` v0 export (`export <sessionId...> [--platform desktop\|android] [-o path] [--title t] [--desc d] [--include-layout] [--skip-invalid]`) and unpacking into a managed session or editable folder (`open-for-edit <file.mbypkg> [-o dir] [--activate-bridge]`) |
| `review` | `review <ingest\|insights\|dashboard\|build\|export> [args...]` | Unified attempt-review & SRS verb: ingests `*.analysis.json` telemetry (`ingest <file\|dir\|-> [--update-schedule-on-cram]`), hydrates weak/leech dossiers (`insights --limit <n> [--prompt]`), reports KPIs/forecast (`dashboard`), and compiles/exports review or cram decks (`build [--cram]` / `export --platform <p> [--cram]`) |
| `version` | `version [--json]` | CLI version, .NET runtime, and active `data.capabilities` (omitted on `--quiet`) |

*(Session deletion, media Vault hygiene, interactive PDF masks/OCR/LaTeX, `.mbypkg` inspect/import, visual layout editing, live interactive Study Reader preview, and personal exam target/SRS configuration are owned by Meloberry Studio.)*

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
