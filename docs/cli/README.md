# Meloberry CLI (`mby` v0.2.0)

Stateless, AI-agent-first compiler for deterministic study helper WebApps. Agents supply content and organization via JSON, Markdown (`.md` + frontmatter), or modular directories; `mby` owns themes, bounded layout profiles, lint validation, and rendering.

## Docs

- [COMMANDS.md](COMMANDS.md) — Complete reference for all 20 `mby` commands, `draft batch`, `batch`, and `preset`
- [AI_AGENT_PLAYBOOK.md](AI_AGENT_PLAYBOOK.md) — Minimal-token agent workflows (`draft batch`, `draft sync`, `mby pdf`, one-shot)
- [JSON_AND_PACKAGES.md](JSON_AND_PACKAGES.md) — Strict JSON/Markdown schemas, surgical `patch`, `.mbypreset`, `.meloberry/events.jsonl`, `.mbypkg` v2.0 & error codes
- [LAYOUTS_LINT_AND_WEBAPP.md](LAYOUTS_LINT_AND_WEBAPP.md) — Two-tier 20-target layout system, all 21 properties, lint codes, WebApp output & CDP verifier

## Entity IDs, Storage & Addressing

| Prefix | Entity | Persistence |
| :--- | :--- | :--- |
| `Session_<YYYYMMDD_HHMMSS_fff>` | Study Session | `<dir>/<id>/<id>.db` + `assets/` |
| `Component_<YYYYMMDD_HHMMSS_fff>` | Session Component (`article` \| `quiz`) | `Components` table (links stored in `Components.LinksJson`) |
| `ArtComp_<YYYYMMDD_HHMMSS_fff>` | Article Block (`text` \| `image` \| `callout` \| `table` \| `diagram-explore` \| `reveal`) | `ArticleBlocks` table |
| `Set_<YYYYMMDD_HHMMSS_fff>` | Standalone Quiz (`mcq` \| `flashcard` \| `mixed`) | `<dir>/<id>/<id>.db` + `assets/` |
| `Q_<YYYYMMDD_HHMMSS_fff>` | Question (`mcq` \| `flashcard` \| `fill-blank` \| `assertion-reason` \| `spot-error` \| `diff` \| `mechanism` \| `relabel` \| `case` \| `classify` \| `match` \| `numeric`) | `Questions` + `McqOptions` tables |

Unless `-o` is specified, new workspace DB folders default under `.meloberry/workspaces/<id>/`, while `ls` discovers both CWD and `.meloberry/workspaces/`. Component `ref` slugs (`^[a-z0-9][a-z0-9_-]{0,31}$`) are deterministically auto-generated from `title`/filename if omitted.

### `.meloberry/` Workspace Directory Layout
- `.meloberry/draft.json` — Active study draft (`mby draft ...`)
- `.meloberry/events.jsonl` — Append-only v1 live sync event stream (`draft_updated`, `webapp_built`, `assets_updated`)
- `.meloberry/workspaces/<id>/` — Persisted SQLite workspace databases (`<id>.db` + `assets/`)

### Addressing
All read (`get`), `patch`, `clone`, `check`, and `rm` commands accept either a direct ID or a workspace path/slug (`apply [addr]` targets a `session`, `component`, or standalone `quiz` only — use `patch` for blocks or questions):
- `<sessionId>#c<n>` — 1-based component in session
- `<sessionId>#c<n>.b<m>` — 1-based block in article component
- `<sessionId>#c<n>.q<m>` — 1-based question in quiz component
- `<setId>#q<m>` — 1-based question in standalone quiz (`Set_*` only; use `<sessionId>#c<n>.q<m>` inside sessions)
- `<wsId>#<ref>` — entity with matching `ref` slug (`^[a-z0-9][a-z0-9_-]{0,31}$`)

## Global Flags & Environment Variables

| Flag / Env | Effect |
| :--- | :--- |
| `--json` | Minified single-line JSON on stdout/stderr |
| `--app-data <dir>` | Override `app_settings.db` & `.mby_id_clock` directory |
| `--quiet` / `--verbose` | Minimal summary output vs full lists/reports |
| `-h`, `--help` | Print prime grammar card (or command-specific help when paired with `<cmd>`) |
| `-v`, `--version` | Print CLI version and .NET runtime |
| `--` | End of options (required before positional arguments starting with `-`; bare `-` reads `stdin`) |
| `MBY_AGENT=1` | Implicitly enables `--json` (also accepts `true`) |
| `MBY_APP_DATA=<dir>` | Default `--app-data` directory |
| `MBY_SIGNAL=0` | Suppresses default `.meloberry/events.jsonl` event emission (`draft`, `pdf extract`, `build`) |
| `MBY_SIGNAL_DIR=<dir>` | Default directory for `.meloberry/events.jsonl` when `--signal-dir` is omitted |
| `MBY_BROWSER_PATH=<path>` | Explicit Edge/Chrome executable path for `--headless` / `--verify` |
| `MELOMG_EXE=<path>` | Explicit path to standalone `melomg.exe` for `mby pdf` |
| `MELOMG_HOME=<dir>` | Override MELOMG runtime/model/cache directory |

Command-specific `-o`, `--out <dir|file>` is supported on `prime`, `draft finalize`, `preset export`, `apply`, `get --view markdown`, `build`, and `scaffold` (`pkg` uses positional `[outPath]` / `[destDir]`).

## JSON Envelope & Exit Codes

Success (`exit 0`, stdout): `{"success":true,"data":{...}}`  
Failure (`exit != 0`, stderr): `{"success":false,"error":{"code":"...","description":"...","type":"...","path":"...","hint":"..."},"data":{...}}`

| Code | Meaning |
| :--- | :--- |
| `0` | Success |
| `1` | General I/O, SQLite, cancellation, or unexpected CLI error |
| `2` | Validation, JSON/Markdown schema, bounds, or `Lint.Failed` |
| `3` | Target workspace, entity, file, or topic not found |
| `4` | Conflict (`Address.DuplicateRef`, `Package.TargetExists`, etc.) |
| `5` | Unauthorized / Forbidden (`ErrorType.Unauthorized` or `ErrorType.Forbidden`) |
