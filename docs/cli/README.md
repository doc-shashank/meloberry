# Meloberry CLI (`mby`)

Stateless, AI-agent-first compiler for deterministic study helper WebApps. Agents author content via the workspace Python SDK (`mby_builder.py` → `session.json`) or directly as canonical JSON (`schemaVersion: "0.0"`) with plain `.md` `bodyFile` prose; `mby` owns themes, bounded layout profiles, lint validation, unified session persistence, and rendering.

## Docs

- [COMMANDS.md](COMMANDS.md) — Complete reference for all 14 core `mby` commands (`prime`, `spec`, `session`, `media`, `preset`, `pdf`, `check`, `build`, `pkg`, `layout`, `verify`, `analyze`, `review`, `version`)
- [AI_AGENT_PLAYBOOK.md](AI_AGENT_PLAYBOOK.md) — Minimal-token agent workflows (`mby prime`, `mby_builder.py`, `mby check`, `mby session save`, `mby pdf`)
- [JSON_AND_PACKAGES.md](JSON_AND_PACKAGES.md) — Canonical `session.json` examples, inline syntax, `.mbypreset`, `.mbypkg` v0 & error codes
- [LAYOUTS_LINT_AND_WEBAPP.md](LAYOUTS_LINT_AND_WEBAPP.md) — Global, base, and 18 per-spec layout profiles, lint codes, WebApp output & verifier

## Entity IDs, Storage & Addressing

| Prefix | Entity | Persistence |
| :--- | :--- | :--- |
| `Session_<YYYYMMDD_HHMMSS_fff>` | Study Session | `<app-data>/sessions/<id>/<id>.db` + `assets/` |
| `Component_<YYYYMMDD_HHMMSS_fff>` | Session Component (`article` \| `quiz` \| `case-study`) | `Components` table (links stored in `Components.LinksJson`) |
| `ArtComp_<YYYYMMDD_HHMMSS_fff>` | Article Block (`text` \| `image` \| `callout` \| `table` \| `diagram-explore` \| `reveal`) | `ArticleBlocks` table |
| `Q_<YYYYMMDD_HHMMSS_fff>` | Question (`mcq` \| `flashcard` \| `fill-blank` \| `assertion-reason` \| `spot-error` \| `diff` \| `mechanism` \| `relabel` \| `classify` \| `match` \| `numeric`) | `Questions` table (`PayloadJson`) |

Every managed session lives as a single source of truth in `<app-data>/sessions/<id>/<id>.db` (with `PendingSpecs` storing work-in-progress GUI items inside the same SQLite database). Checked-out agent workbenches link to a managed session via a `.meloberry-session` pointer file. Component `ref` slugs (`^[a-z0-9][a-z0-9_-]{0,31}$`) are deterministically auto-generated from `title`/filename if omitted.

### Addressing
Commands that inspect or compile persisted workspaces (`check`, `build`, `pkg export`) accept either a direct workspace ID or a path/slug:
- `<sessionId>#c<n>` — 1-based component in session
- `<sessionId>#c<n>.b<m>` — 1-based block in article component
- `<sessionId>#c<n>.q<m>` — 1-based question in quiz component
- `<wsId>#<ref>` — entity with matching `ref` slug (`^[a-z0-9][a-z0-9_-]{0,31}$`)

## Global Flags & Environment Variables

| Flag / Env | Effect |
| :--- | :--- |
| `--json` | Minified single-line JSON on stdout/stderr |
| `--app-data <dir>` | Override full AppData directory (including ONNX runtime/models) |
| `--app-data-temp <dir>` | Shift mutable AppData (`sessions/`, DBs, `uploads/`, `pdf_cache/`, `logs/`) while reusing permanent ONNX runtime/models |
| `--quiet` / `--verbose` | Minimal summary output vs full lists/reports |
| `-h`, `--help` | Print global command card, command summary, or subcommand-scoped help (`mby <cmd> <subcmd> --help --json` / `mby help <cmd> <subcmd> --json`) |
| `-v`, `--version` | Print CLI version and .NET runtime |
| `--` | End of options (required before positional arguments starting with `-`; bare `-` reads `stdin`) |
| `MBY_AGENT=1` | Implicitly enables `--json` (also accepts `true`) |
| `MBY_APP_DATA=<dir>` | Default `--app-data` directory |
| `MBY_APP_DATA_TEMP=<dir>` | Default `--app-data-temp` directory (mutually exclusive with `MBY_APP_DATA`) |
| `MBY_BROWSER_PATH=<path>` | Explicit Edge/Chrome executable path for `--headless` / `--verify` |
| `MBY_OFFLINE=1` | Disables automatic ONNX runtime/model downloads during `mby pdf` commands |

Command-specific `-o`, `--out <dir|file>` is supported on `prime`, `session checkout`, `session export-ir`, `pdf text`, `pdf outline`, `pdf render`, `build`, `pkg export`, `pkg open-for-edit`, and `review`.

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
