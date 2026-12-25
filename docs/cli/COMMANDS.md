# `mby` CLI Command Reference (13 Core Verbs)

`mby` is Meloberry's streamlined 13-verb CLI (`v0.4.0`). Pass `--json` (or set `MBY_AGENT=1`) for machine-readable envelopes (`{"success":true,"data":...}`).

## All 13 Commands

| Verb | Usage | Notes |
| :--- | :--- | :--- |
| `prime` | `prime [--workspace d] [--format docs\|prompt]` | Default `docs` exports `AGENTS.md`, `mby_builder.py`, and `./docs/*.md` into the workspace |
| `spec` | `spec [topic\|@group...] [--templates] [--nested] [--icons] [--schema]` | Bare `spec` returns a compact topic index; pass topics/groups/`--schema`/`--verbose` for full details |
| `session` | `session <list\|create\|info\|rename\|rm\|upload\|checkout\|pull\|cleanup> [args...]` | Manages LocalAppData study sessions, SHA-256 deduplicated Vault uploads, disposable agent workbenches (`.meloberry-session`), and metadata pulls |
| `preset` | `preset <list\|show\|apply\|export\|import\|save\|rm> [args...]` | Manage and apply built-in/custom curriculum starter presets (`list` returns compact metadata; `show <id>` returns full tree) |
| `pdf` | `pdf <status\|install\|uninstall\|index\|extract\|text\|unpack\|render\|ls\|get\|add\|patch\|rm\|check\|masks\|model\|config\|cache> [args...]` | Native integrated PDFium + ONNX PDF intelligence engine; `pdf unpack` extracts text + figures into `.meloberry/sources/<slug>/` + `assets/<slug>/` with a compact manifest; `pdf extract` supports `--obfuscate-labels`, `--style`, `--color`, `--padding`, `--ignore-saved-masks`, `--emit-boxes-json` & `--emit-boxes-yaml` (`--for relabel\|diagram-explore`); `pdf text` supports `--headings-only` & `-o <file>`; `pdf render\|ls\|get\|add\|patch\|rm\|check\|masks` provide full surgical figure, integrity check & rect/polygon mask control; `pdf model\|config\|cache` manage ONNX models, extraction defaults (with `--no-*` disable toggles), and document cache |
| `draft` | `draft <get\|replace\|patch\|comp\|spec\|sync\|finalize> [args...]` | Manages `.meloberry/draft.json`; `draft get` defaults to `--view outline` (`--view full` / `--verbose` for inline data); mutations & `draft sync` return compact summaries by default (`--verbose` for full snapshot) |
| `check` | `check <addr> \| check --readiness\|--lint [--workspace d]` | Mandatory lint validation, draft readiness, or strict draft lint gate (`--lint` exits `2` on issues; returns summary + failing items unless `--verbose`) |
| `build` | `build <target\|-> [-o webDir] [--verify\|--static-only] [--all-themes]` | Compiles standalone offline HTML/CSS/JS Study WebApp |
| `pkg` | `pkg <export\|import> [args...]` | Portable `.mbypkg` v0 archive export/import (`desktop` / `android`) |
| `layout` | `layout <get\|set\|reset\|edit> [args...]` | Global and entity layout profile configuration (bare `layout get` returns non-default overrides unless `<target>` or `--verbose` is given) |
| `analyze` | `analyze <webDir\|report.json> [--headless\|--static-only] [--ingest f\|-]` | Headless Edge/Chrome CDP verification & telemetry analysis (feeds spaced-repetition store) |
| `review` | `review <status\|build\|export> [--limit 30] [--workspace id] [--kind type]` | Spaced-repetition due queue inspection (`--quiet` omits `dueCards` in both text and JSON) & cross-workspace review deck compilation (WebApp / `.mbypkg` v0) |
| `version` | `version [--json]` | Component versions & toolchain diagnostics |

## `mby draft` Subcommands
- `draft get [--view outline|full] [--workspace d]`
- `draft replace <file|-> [--workspace d]`
- `draft patch [--title s] [--desc s] [--mode direct|liveAgent] [--workspace d]`
- `draft comp <add|rename|rm|move>` (0-based index for `move`)
- `draft spec <add|update|rm|move|clone|move-to|set-content>` (0-based index for `move`/`move-to`)
- `draft sync <session.json|wsId> [--dry-run] [--workspace d] [--no-signal]`
- `draft finalize [--workspace d] [--placeholders] [-o webDir] [--all-themes] [--verify] [--static-only]`

## Exit Codes
- `0` Success
- `1` IO / Unexpected Error
- `2` Validation / Lint Failure
- `3` Not Found
- `4` Conflict
- `5` Unauthorized
