# `mby` Command Reference

All 20 commands support `--json`, `--app-data <dir>`, `--quiet`, `--verbose`, `-h`/`--help`, and `--` end-of-options.

---

## Command Summary (20 Commands)

| Command | Usage | Indexing / Notes |
| :--- | :--- | :--- |
| `prime` | `prime [--topics t1,t2\|@grp] [--container session\|article\|quiz] [--format card\|agents-md\|prompt] [--mode direct\|liveAgent\|classicPrompt] [--blueprint f\|-] [--cli-prefix cmd] [--authoring-format fmt] [--workspace d] [--wrapper-shim] [--plain-text] [-o f]` | `card` stays under 1550 CRLF chars; `--wrapper-shim` accepted for compatibility |
| `spec` | `spec [topic\|@group...] [--templates] [--nested] [--icons]` | Groups: `@content`, `@containers`, `@blocks`, `@questions`, `@other`, `@formats`, `@workflows` |
| `draft` | `draft <get\|replace\|patch\|comp\|spec\|batch\|sync\|finalize> [args...] [--workspace d] [--signal\|--no-signal]` | `comp move`, `spec move`, `spec move-to` use **0-based** indices |
| `preset` | `preset <list\|apply\|export\|import\|save\|rm> [args...] [--workspace d] [-o f]` | Alias: `ls` for `list`; includes 9 built-in presets |
| `pdf` | `pdf <status\|install\|index\|extract\|masks> [args...] [--workspace d]` | Subprocess bridge over `melomg.exe --json`; `extract` emits `assets_updated` unless `--no-signal` |
| `apply` | `apply [addr] <file\|dir\|-> [-o d] [--at idx] [--build d] [--verify] [--static-only] [--all-themes] [--signal] [--signal-dir d] [--sync-draft] [--timeout 30] [--export plat[:path]] [--dry-run]` | `--at` is **1-based**; `apply` emits `data.lint` without failing unless `--build` or `--export` is set |
| `patch` | `patch <addr> [file\|-] [--set k=v] [--move idx:shift\|exchange] [--to compAddr[:idx]] [--at idx] [--order id1,id2,...] [--md] [--subtype s] [--image path]` | `--move` and `--at` are **1-based** |
| `clone` | `clone <addr> [--to compAddr] [--at idx] [--ref slug]` | `--at` is **1-based** |
| `get` | `get <addr> [--view outline\|full\|ids\|spec\|markdown] [-o dir]` | Inspects workspace/entity; `--view markdown -o <dir>` exports modular Markdown + assets |
| `ls` | `ls [dir] [--all] [--web]` | Discovers workspaces (`Session_*`/`Set_*`) or built WebApps (`--web`) |
| `rm` | `rm <addr>` | Deletes a workspace, component, block, or question |
| `check` | `check <addr> \| check --readiness [--workspace d] [--blueprint f\|-]` | Mandatory lint gate (exits `2` on lint errors) or draft readiness check |
| `asset` | `asset <add\|ls\|prune> <wsAddr\|--dir d> [file] [--kind image\|markdown\|auto] [--dry-run]` | Stages/hashes images into `assets/` or Markdown into `notes/` |
| `scaffold` | `scaffold <blueprint\|preset\|-> [--format md\|json] [-o path] [--apply] [--placeholders]` | Generates lint-clean Markdown or JSON scaffolds |
| `build` | `build <addr\|file\|dir\|-> [-o webDir] [--verify] [--static-only] [--ephemeral] [--all-themes] [--signal\|--no-signal] [--signal-dir d] [--sync-draft] [--timeout 30] [--preview] [--no-wait]` | Emits `webapp_built` signal by default unless `--no-signal` / `MBY_SIGNAL=0` |
| `batch` | `batch <file\|->` | Atomic 13-op transaction with `$0.id` / `$prev.id` substitution |
| `pkg` | `pkg export <wsId> <desktop\|android> [outPath] [--include-layout] \| pkg import <file.mbypkg> [destDir]` | Mandatory lint runs before export |
| `layout` | `layout <get [target] \| set <target> <prop> <val> \| reset [target] [prop...] \| edit [target] [--no-wait]>` | Targets: 3 Tier-1 base profiles + 17 Tier-2 spec profiles (`20` total) |
| `analyze` | `analyze <webDir\|report.json> [--headless] [--static-only] [--timeout 30] [--ingest f\|-] [--live] [--no-wait] [--all]` | CDP verification, telemetry ingestion, or report aggregation |
| `version` | `version` | Prints CLI version and .NET runtime |

---

## `mby draft` Subcommands & `draft batch` (14 Ops)

Subcommands:
- `draft get [--workspace d]`
- `draft replace <file|-> [--workspace d] [--no-signal]`
- `draft patch [--title s] [--desc s] [--container kind] [--format fmt] [--mode m] [--use-melomg bool] [--allow-placeholders bool] [--source-text s]`
- `draft comp add <article|quiz> [--title s]`
- `draft comp rename <compId> --title s`
- `draft comp rm <compId>`
- `draft comp move <compId> <0-based-index>`
- `draft spec add <compId> <topic> [--qty 1..50] [--subtype s] [--modes csv] [--notes s] [--raw text|-] [--file rel] [--image rel]`
- `draft spec update <compId> <specId> [--subtype s] [--modes csv] [--notes s]`
- `draft spec rm <compId> <specId>`
- `draft spec move <compId> <specId> <0-based-index>`
- `draft spec clone <compId> <specId>`
- `draft spec move-to <srcCompId> <specId> <dstCompId> [0-based-index]`
- `draft spec set-content <compId> <specId> [--clear | --raw text|- | --file rel | --image rel [--raw text|-] [--caption c] [--alt a]]`
- `draft batch <file|-> [--no-validate] [--workspace d] [--no-signal]`
- `draft sync <src|wsId> [--workspace d] [--no-signal]`
- `draft finalize [--workspace d] [--placeholders] [-o webDir] [--out-parent d] [--all-themes] [--verify] [--static-only] [--timeout 30] [--no-signal]`

### All 14 `draft batch` Operations
Passed as a JSON array `[...]` or `{ "steps": [...] }`:
1. `patch-meta` (`title?`, `description?`, `container?`, `authoringFormat?`, `workflowMode?`, `useMelomgForPdfs?`, `allowPlaceholdersOnFinalize?`, `sourceText?`)
2. `add-comp` (`kind`: `"article"`|`"quiz"`, `title?`)
3. `rename-comp` (`componentId`, `title`)
4. `rm-comp` (`componentId`)
5. `move-comp` (`componentId`, `index` 0-based)
6. `add-spec` (`componentId`, `topic`, `quantity?`, `subtype?`, `modes?`, `notes?`, `rawMarkdown?`, `filePath?`, `imagePath?`, `caption?`, `alt?`)
7. `update-spec` (`componentId`, `specId`, `subtype?`, `modes?`, `notes?`)
8. `rm-spec` (`componentId`, `specId`)
9. `move-spec` (`componentId`, `specId`, `index` 0-based)
10. `clone-spec` (`componentId`, `specId`)
11. `move-spec-to` (`componentId`, `specId`, `targetComponentId`, `index?` 0-based)
12. `set-content` (`componentId`, `specId`, `clearContent?`, `rawMarkdown?`, `filePath?`, `imagePath?`, `caption?`, `alt?`)
13. `clear-components` (no extra fields)
14. `replace` (`replacementDraft`: full `WorkspaceDraftSnapshot`)

---

## `mby batch` (13 Atomic Operations)

Executed inside `ChainTransactionManager` (all steps roll back on any failure). Supports `$0.id`..`$N.id` and `$prev.id` in `addr`/`target`/`to`:

| `op` | Required / Key Fields |
| :--- | :--- |
| `apply` | `spec` or `file`, optional `addr`, `out`, `at`, `build`, `verify`, `staticOnly`, `timeout`, `export`, `dryRun` |
| `scaffold` | `spec` or `file`, optional `out`, `apply`, `placeholders` |
| `patch` | `addr`, and one or more of `data`/`patch`/`file`, `set` (`string[]`), `move` (`"idx:shift\|exchange"`), `to`, `at`, `order` (`string[]`), `md`, `subtype`, `image` |
| `move` | `addr`, `to` (alias `target`), optional `at` |
| `reorder` | `addr`, `order` (`string[]`) |
| `clone` | `addr`, optional `to`, `at`, `ref` |
| `asset-add` | `addr` (or `dir`), `file`, optional `kind` |
| `asset-prune` | `addr`, optional `dryRun` |
| `rm` | `addr` |
| `check` | `addr` |
| `build` | `addr`, optional `out`, `verify`, `staticOnly`, `timeout`, `allThemes` |
| `pkg` | `addr`, optional `platform` (`desktop`\|`android`), `out`, `includeLayout` |
| `layout` | `target`, `property`, `value` |

---

## Built-in Presets (`mby preset list`, 9 Workflow Presets)

- **Session Presets (3):**
  1. `session-standard-study` — Standard Study Session
  2. `session-visual-clinical` — Visual & Clinical Deep-Dive
  3. `session-rapid-revision` — Rapid High-Yield Revision
- **Standalone Article Presets (3):**
  4. `article-concept-guide` — Structured Concept Guide
  5. `article-visual-atlas` — Visual Atlas & Diagram Walkthrough
  6. `article-clinical-notes` — High-Yield Clinical Notes
- **Standalone Quiz Presets (3):**
  7. `quiz-exam-drill` — Exam Practice Drill
  8. `quiz-active-recall` — Active Recall & Flashcard Deck
  9. `quiz-mechanism-lab` — Mechanisms & Visual Lab Quiz
