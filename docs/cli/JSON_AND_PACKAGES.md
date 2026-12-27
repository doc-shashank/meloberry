# Session JSON Specs, Inline Syntax, Presets & Packaging

---

## Canonical `session.json` Examples (`schemaVersion: "0.0"`)

Run `mby spec --schema --json` for the complete machine-readable JSON Schema, or author via `./mby_builder.py` (exported by `mby prime`).

### `diagram-explore` (Article / CaseStudy Block)
```json
{
  "id": "cardiac-diagram",
  "topic": "diagram-explore",
  "data": {
    "title": "Heart Valves",
    "imagePath": "assets/heart.png",
    "caption": "Anterior view",
    "alt": "Diagram of heart valves",
    "hotspots": [
      { "label": "Mitral Valve", "note": "Bicuspid valve between LA and LV.", "rect": [0.42, 0.55, 0.12, 0.09] }
    ]
  }
}
```

### `reveal` (Article / CaseStudy Block)
```json
{
  "id": "coag-cascade",
  "topic": "reveal",
  "data": {
    "title": "Extrinsic Pathway",
    "showFirst": false,
    "steps": [
      { "heading": "Tissue Factor", "body": "Exposed upon vascular injury." },
      { "heading": "Factor VIIa", "body": "Activates Factor X -> Xa." }
    ]
  }
}
```

### `caseStudy` Component (Vignette Blocks + Quiz Questions)
```json
{
  "id": "bleeding-case",
  "kind": "caseStudy",
  "title": "Bleeding Vignette",
  "specs": [
    { "id": "vignette", "topic": "text", "data": { "text": "A 14-year-old presents with mucocutaneous bleeding." } },
    {
      "id": "dx",
      "topic": "mcq",
      "data": {
        "text": "Most likely diagnosis?",
        "options": [
          { "text": "von Willebrand disease", "isCorrect": true },
          { "text": "Hemophilia A", "isCorrect": false }
        ]
      }
    }
  ]
}
```

---

## External Markdown (`bodyFile`) & Inline Syntax Highlights

- **External Markdown (`bodyFile`):** Long prose, callouts, hover link cards, and plain GFM pipe tables can live in `./content/*.md` and be referenced via `"bodyFile": "content/..."` on supported topics (`text`, `callout`, `table`, `link`, `diff`). `bodyFile` is mutually exclusive with inline body content.
- **Fill-in-the-Blank (`fill-blank` / `diff`):** Mark blanks inline with `{{primary | alias1 | alias2}}`.
- **Spot-the-Error (`spot-error` / `diff`):** Mark candidate spans with `[valid]` and faulty spans with `[~~wrong~~ -> correction | alias]`.
- **Hover Link Cards (`link`):** Define a card in an `article` or `caseStudy` component and reference it inline via `[label](mby://card/<id>)`.

---

## `.mbypreset` v0 Schema

```json
{
  "formatVersion": 0,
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

## `.mbypkg` v0 Package Format

A `.mbypkg` v0 archive (`packageVersion: "0.0"`) is a ZIP archive containing:
- `manifest.json` (`packageVersion`, `kind`, `id`, `exportedAtUtc`, `assets`, `targetPlatform`)
- `workspace.json` (canonical session/components/blocks/questions/links)
- `layouts.json` (optional; present when `--include-layout` is passed)
- `assets/*` (content-hashed media referenced by relative paths)

Any `packageVersion` other than `"0.0"` is rejected (`Package.UnsupportedVersion`).

---

## Consolidated Error Code Catalog

| Code | Exit | Meaning |
| :--- | :--- | :--- |
| `Cli.ParseError` / `Cli.InvalidArgs` / `Cli.UnknownCommand` / `Cli.UnsupportedOption` | `2` | Invalid CLI syntax, option, or missing argument |
| `Cli.EmptyStdin` | `2` | `-` passed for stdin but stream was empty |
| `Json.FileNotFound` / `Json.ParseError` | `3` / `2` | Missing JSON file or malformed JSON |
| `Json.*` | `2` / `3` | `session.json` schema violation, unknown property, invalid type, bad `schemaVersion`, or missing `bodyFile` |
| `Session.NotFound` / `Session.InvalidTopic` | `3` / `2` | Managed session not found or topic invalid for component kind |
| `Lint.Failed` | `2` | Mandatory lint gate failed on `check`, `build`, or `pkg export` |
| `Address.NotFound` / `Address.DuplicateRef` | `3` / `4` | Unresolved `#path`/`#ref` or duplicate `id` slug |
| `Layout.InvalidTargetType` / `Layout.UnknownProperty` / `Layout.OutOfBounds` / `Layout.GlobalPropertyOnEntity` | `2` | Unknown layout target, invalid/global property, or out-of-bounds value |
| `Package.TargetExists` | `4` | Export/import target already exists |
| `PdfExtraction.Unavailable` / `Pdf.InvalidFormat` | `1` / `2` | PDF extraction failed or input PDF is invalid |
| `Verify.Failed` / `Analysis.TargetNotFound` | `2` / `3` | Headless/static verification failed or WebApp dir missing |
