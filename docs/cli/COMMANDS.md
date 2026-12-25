# `mby` CLI Command Reference (15 Core Verbs)

`mby` is Meloberry's AI-agent-first 15-verb CLI (`v0.4.0`). Pass `--json` (or set `MBY_AGENT=1`) for minified single-line JSON envelopes (`{"success":true,"data":...}`). Use `mby help <command> <subcommand> --json` or `mby <command> <subcommand> --help --json` for token-efficient subcommand-scoped help (`--verbose` expands all options on top-level `--help --json`).

## All 15 Commands

| Verb | Usage | Notes |
| :--- | :--- | :--- |
| `prime` | `prime [docs\|prompt] [--workspace d] [--mode direct\|liveAgent] [--blueprint f\|-] [--plain-text] [-o f]` | Default `docs` exports `AGENTS.md`, `mby_builder.py`, and `./docs/*.md`. `prompt` returns Markdown `guide` (or `plainText` when `--plain-text` is passed; `--verbose` includes both) |
| `spec` | `spec [topic\|@group...] [--templates] [--nested] [--icons] [--schema]` | Bare `spec` returns a compact topic index; `--icons` returns compact icon metadata; pass topics/groups/`--schema`/`--verbose` for full details |
| `session` | `session <list\|create\|info\|rename\|rm\|checkout\|pull\|census> [args...]` | Manages LocalAppData study sessions, disposable agent workbenches (`checkout -o <dir>`), metadata pulls (`pull -o <dir>`), and session content census (`census`) |
| `media` | `media <upload\|library\|assets <list\|prune>\|optimize\|cleanup> [args...]` | Manages SHA-256 deduplicated Vault uploads, paginated library inspection (`--limit`/`--all`), session asset hygiene (`assets list [--unused]` / `assets prune`), image optimization, and orphan cleanup |
| `preset` | `preset <list\|show\|apply\|export\|import\|rm> [args...]` | Manage and apply built-in/custom curriculum starter presets (`list` returns compact metadata; `show <id>` returns full tree; `import <file\|->` imports `.mbypreset` or raw JSON) |
| `pdf` | `pdf <runtime <status\|install\|uninstall>\|index\|extract\|text\|unpack\|render\|outline\|ocr\|latex\|ls\|get\|add\|patch\|rm\|check\|masks <auto\|list\|add\|rm\|clear> <figId>\|apply-spec\|batch-apply\|unpack-draft\|resolve-citation\|model\|config\|cache> [args...]` | Native integrated PDFium + ONNX PDF intelligence engine: `runtime`, `unpack` (`--offline`), `text` (`--headings-only`, `-o`), `extract` (`--emit-boxes-json`, `--for relabel\|diagram-explore`), `outline`, local Windows `ocr` (`--save-masks`), KaTeX `latex`, `render`, surgical `ls\|get\|add\|patch\|rm\|check\|masks`, draft bridges (`apply-spec`, `batch-apply`, `unpack-draft`, `resolve-citation`), and `model\|config\|cache` |
| `draft` | `draft <get\|replace\|patch\|comp\|spec\|batch\|sync\|finalize> [args...]` | Manages `.meloberry/draft.json`; `draft get` defaults to `--view outline`; `draft patch` uses paired boolean flags (`--use-pdf`/`--no-use-pdf`, `--allow-placeholders`/`--no-allow-placeholders`); atomic `draft batch <plan.json\|->`; CWD-relative explicit file/output paths on `sync` and `finalize` |
| `check` | `check <session [addr] \| draft [--readiness] [--workspace d] [--session id] [--blueprint f\|-]>` | Mandatory lint validation on a persisted session (`check session`), or full completeness + content lint on a draft / canonical `session.json` (`check draft`; exits `2` on issues unless `--readiness` is passed) |
| `build` | `build <wsId\|session.json\|-> [-o webDir\|out.html] [--single-file] [--verify] [--static-only] [--save-session] [--all-themes]` | Compiles standalone offline HTML/CSS/JS Study WebApp (`session.json` builds are ephemeral by default; pass `--save-session` to persist to the Sessions library, `--all-themes` is opt-in) |
| `pkg` | `pkg <export\|inspect\|import\|open-for-edit> [args...]` | Portable `.mbypkg` v0 archive export (`export <wsId...> --platform <desktop\|android> [-o path] [--title t] [--desc d] [--include-layout]`), SHA-256 inspection, conflict-safe import defaulting to `<app-data>/sessions/` (`--copy`/`--overwrite`), and unpacking into editable draft workspaces (`open-for-edit`) |
| `layout` | `layout <get\|set\|reset\|edit> [args...]` | Global and entity layout profile configuration (bare `layout get` returns non-default overrides unless `<target>` or `--verbose` is given) |
| `verify` | `verify <webDir\|out.html> [--static-only] [--timeout 30]` | Automated WebApp QA statically (`--static-only`) or via zero-touch headless Edge/Chrome CDP inspection |
| `analyze` | `analyze <ingest <file\|dir\|-> [webDir] \| live <webDir> [--no-wait] \| report <webDir\|report.json> [--all]>` | Ingests single telemetry reports, watched folders of `*.analysis.json`, or live `/api/analysis` sessions into `review_schedule.db`, or summarizes saved runs |
| `review` | `review <status\|insights\|dashboard\|config\|exam\|reconcile\|build\|export> [args...]` | Spaced-repetition due queue (`status`), hydrated weak/leech dossiers (`insights --limit <n>`), KPIs/forecast (`dashboard`), SRS config (`config --leech-threshold <n>`), exam targets (`exam list\|set\|rm`), RefKey reconciliation (`reconcile`), and review/cram decks (`build [--cram]` / `export --platform <p> [--cram]`) |
| `version` | `version [--json]` | CLI version, .NET runtime, and active `data.capabilities` (omitted on `--quiet`) |

## Global Options
- `--json`: Minified single-line JSON envelope (`{"success":true,"data":...}`).
- `--app-data <dir>` (`MBY_APP_DATA`): Full clean-room AppData isolation (including ONNX runtime/models).
- `--app-data-temp <dir>` (`MBY_APP_DATA_TEMP`): Shifts mutable program-generated AppData (`sessions/`, DBs, `uploads/`, `pdf_cache/`, `logs/`) while reusing permanent ONNX runtime/models from `%LOCALAPPDATA%\Meloberry\studio\onnx\`. Mutually exclusive with `--app-data`.
- `--quiet` / `--verbose`: Minimal counts or full DTO expansion.
- `-h, --help` / `-v, --version`: Scoped help or version info.

## `mby draft` Subcommands
- `draft get [--view outline|full] [--workspace d] [--session id]`
- `draft replace <file|-> [--workspace d] [--session id]`
- `draft patch [--title s] [--desc s] [--mode direct|liveAgent] [--use-pdf|--no-use-pdf] [--allow-placeholders|--no-allow-placeholders] [--workspace d]`
- `draft comp <add|rename|rm|move>` (0-based index for `move`)
- `draft spec <add|update|rm|move|clone|move-to|set-content>` (0-based index for `move`/`move-to`)
- `draft batch <plan.json|-> [--workspace d] [--session id] [--no-validate]`
- `draft sync <session.json|wsId> [--dry-run] [--workspace d]`
- `draft finalize [--workspace d] [--placeholders] [-o webDir] [--all-themes] [--single-file] [--verify] [--static-only] [--new-session] [--attach-source <path>]`

## Exit Codes
- `0` Success
- `1` IO / Unexpected Error
- `2` Validation / Lint Failure
- `3` Not Found
- `4` Conflict
- `5` Unauthorized
