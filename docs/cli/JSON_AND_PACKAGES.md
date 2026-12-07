# JSON Specs, Markdown Grammar, Events & Packaging

---

## Article Block & Question Examples

### `diagram-explore` (Interactive Hotspot Explorer)
```json
{
  "kind": "diagram-explore",
  "ref": "cardiac-diagram",
  "title": "Heart Valves",
  "imagePath": "assets/heart.png",
  "caption": "Anterior view",
  "alt": "Diagram of heart valves",
  "hotspots": [
    { "label": "Mitral Valve", "note": "Bicuspid valve between LA and LV.", "rect": [0.42, 0.55, 0.12, 0.09] }
  ]
}
```

### `reveal` (Progressive Step-by-Step Reveal)
```json
{
  "kind": "reveal",
  "ref": "coag-cascade",
  "title": "Extrinsic Pathway",
  "showFirst": false,
  "steps": [
    { "heading": "Tissue Factor", "body": "Exposed upon vascular injury." },
    { "heading": "Factor VIIa", "body": "Activates Factor X -> Xa." }
  ]
}
```

---

## Markdown Grammar Highlights

- **Single-File & Directory Mode:** `01_article.md`, `02_quiz.md` (or `session.json` + Markdown files) with YAML frontmatter (`type`, `title`, `ref`, `subtype`, `image`, `caption`, `alt`, etc.).
- **Inline Dividers:** Use `---` inside a multi-question or multi-block Markdown file to separate items cleanly.
- **4-Colon Nested `:::case` Blocks:** Inside a `:::case` vignette block, nest sub-questions using 4 colons (`::::mcq`, `::::fill-blank`, `::::numeric`, etc., closed with `::::`).

---

## `.mbypreset` v1 Schema

```json
{
  "formatVersion": 1,
  "scope": "workflow",
  "name": "Anatomy Drill",
  "description": "Visual article + relabel quiz",
  "workflowPreset": {
    "id": "custom-anatomy",
    "name": "Anatomy Drill",
    "description": "Visual article + relabel quiz",
    "container": "session",
    "components": [
      {
        "id": "a1",
        "kind": "article",
        "title": "Overview",
        "specs": [{ "id": "s1", "topic": "diagram-explore", "subtype": null, "modes": [], "notes": null }]
      }
    ]
  }
}
```
(`scope` is `"workflow"` with `workflowPreset`, or `"component"` with `componentPreset`.)

---

## `.meloberry/events.jsonl` v1 Schema

Each line is a self-contained JSON object appended atomically:

```json
{"version":1,"id":"a1b2c3d4e5f6...","timestamp":"2026-12-06T04:30:00.0000000Z","event":"draft_updated","source":"cli","producer":"mby/1.0.0","workspacePath":"C:/ws","op":"add-spec","summary":"Added spec"}
```

| `event` | Key Fields | Emitted By |
| :--- | :--- | :--- |
| `draft_updated` | `version`, `id`, `timestamp`, `source`, `producer`, `workspacePath`, `op`, `summary`, `targetComponentId?`, `targetSpecId?`, `changedIds?` | `mby draft *`, `mby preset apply`, `mby build --sync-draft` |
| `webapp_built` | `version`, `id`, `timestamp`, `source`, `producer`, `workspaceId`, `webOutputPath`, `title` | `mby build`, `mby draft finalize` |
| `assets_updated` | `version`, `id`, `timestamp`, `source`, `producer`, `workspacePath`, `changedAssets` | `mby pdf extract`, GUI `melomg.pdf.extract` |

---

## `.mbypkg` v2.0 Package Format (and v1.0 Migration)

A `.mbypkg` file is a ZIP archive containing:
- `manifest.json` (`packageVersion`, `kind`, `id`, `exportedAtUtc`, `assets`, `targetPlatform`)
- `workspace.json` (canonical session/quiz/components/blocks/questions/links)
- `layouts.json` (optional; present when `--include-layout` is passed)
- `assets/*` (content-hashed media referenced by relative paths)

**v1.0 Migration:** `mby pkg import` and `OpenPackageForEditingHandler` automatically upgrade v1.0 `.mbypkg` manifests and payloads into v2.0 SQLite workspaces.

---

## Consolidated Error Code Catalog

| Code | Exit | Meaning |
| :--- | :--- | :--- |
| `Cli.ParseError` / `Cli.InvalidArgs` / `Cli.UnknownCommand` / `Cli.UnsupportedOption` | `2` | Invalid CLI syntax, option, or missing argument |
| `Cli.EmptyStdin` | `2` | `-` passed for stdin but stream was empty |
| `Json.FileNotFound` / `Json.ParseError` | `3` / `2` | Missing JSON file or malformed JSON |
| `Draft.WorkspaceNotFound` / `Draft.NotFound` | `3` | Workspace or `.meloberry/draft.json` missing |
| `Lint.Failed` | `2` | Mandatory lint gate failed on `check`, `build`, `draft finalize`, or `pkg export` |
| `Manifest.*` | `2` / `3` | Declarative `session.yaml` manifest syntax, unknown key, duplicate ID, conflicting content, or missing file |
| `Address.NotFound` / `Address.DuplicateRef` | `3` / `4` | Unresolved `#path`/`#ref` or duplicate `ref` slug |
| `Layout.InvalidTargetType` / `Layout.UnknownProperty` / `Layout.OutOfBounds` / `Layout.GlobalPropertyOnEntity` | `2` | Unknown layout target, invalid/global property, or out-of-bounds value |
| `Package.TargetExists` | `4` | Export/import target already exists |
| `PdfExtraction.Unavailable` / `Melomg.NotInstalled` | `3` / `1` | `melomg.exe` missing or extraction failed |
| `Verify.Failed` / `Analysis.TargetNotFound` | `2` / `3` | Headless/static verification failed or WebApp dir missing |
