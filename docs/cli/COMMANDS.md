# `mby` CLI Command Reference (12 Core Verbs)

`mby` is Meloberry's streamlined 12-verb CLI (`v0.4.0`). Pass `--json` (or set `MBY_AGENT=1`) for machine-readable envelopes (`{"success":true,"data":...}`).

## All 12 Commands

| Verb | Usage | Notes |
| :--- | :--- | :--- |
| `prime` | `prime [--workspace d] [--format docs\|card\|agents-md\|prompt]` | Default `docs` exports `AGENTS.md`, `mby_builder.py`, and `./docs/*.md` into the workspace |
| `spec` | `spec [topic\|@group...] [--templates] [--nested] [--icons]` | Concise high-level spec lookup (exhaustive docs live in `<workspace>/docs/`) |
| `preset` | `preset <list\|apply\|export\|import\|save\|rm> [args...]` | Manage and apply built-in/custom curriculum starter presets |
| `pdf` | `pdf <status\|install\|index\|extract\|masks> [args...]` | WinRT-free facade over standalone `melomg.exe`; supports `--obfuscate-labels`, `--emit-boxes-yaml` (`--for relabel\|diagram-explore`), and persists DB for `pdf masks` |
| `draft` | `draft <get\|replace\|patch\|comp\|spec\|sync\|finalize> [args...]` | Manages `.meloberry/draft.json`; `draft sync ./session.yaml --dry-run` runs full content lint and reports all errors at once |
| `check` | `check <addr> \| check --readiness\|--lint [--workspace d]` | Mandatory lint validation, draft readiness, or full draft lint gate (`--lint` exits `2` on issues) |
| `build` | `build <target\|-> [-o webDir] [--verify\|--static-only] [--all-themes]` | Compiles standalone offline HTML/CSS/JS Study WebApp |
| `pkg` | `pkg <export\|import> [args...]` | Portable `.mbypkg` v0 archive export/import (`desktop` / `android`) |
| `layout` | `layout <get\|set\|reset\|edit> [args...]` | Global and entity layout profile configuration |
| `analyze` | `analyze <webDir\|report.json> [--headless\|--static-only] [--ingest f\|-]` | Headless Edge/Chrome CDP verification & telemetry analysis (feeds spaced-repetition store) |
| `review` | `review <status\|build\|export> [--limit 30] [--workspace id] [--kind type]` | Spaced-repetition due queue inspection & cross-workspace review deck compilation (WebApp / `.mbypkg` v0) |
| `version` | `version [--json]` | Component versions & toolchain diagnostics |

## `mby draft` Subcommands
- `draft get [--workspace d]`
- `draft replace <file|-> [--workspace d]`
- `draft patch [--title s] [--desc s] [--mode direct|liveAgent|classicPrompt] [--workspace d]`
- `draft comp <add|rename|rm|move>` (0-based index for `move`)
- `draft spec <add|update|rm|move|clone|move-to|set-content>` (0-based index for `move`/`move-to`)
- `draft sync <session.yaml|src|wsId> [--dry-run] [--workspace d] [--no-signal]`
- `draft finalize [--workspace d] [--placeholders] [-o webDir] [--all-themes] [--verify] [--static-only]`

## Exit Codes
- `0` Success
- `1` IO / Unexpected Error
- `2` Validation / Lint Failure
- `3` Not Found
- `4` Conflict
- `5` Unauthorized
