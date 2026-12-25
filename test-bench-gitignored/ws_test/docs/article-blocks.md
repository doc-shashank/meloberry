# Article Block Specifications (7 Article-Only Topics)

These topics are valid **only** inside `article` components (`components[].kind == "article"`). Every spec has the envelope `{ "id"?: string, "topic": string, "bodyFile"?: string, "data"?: object }`.

## 1. `text` — Text Block

Markdown + KaTeX vertical text block (inline data.text or external plain .md bodyFile).
- **Authoring Hint**: Plain Markdown + KaTeX in data.text or via bodyFile ('content/*.md').
- **`bodyFile`**: Supported (mutually exclusive with inline body content).

| Field | Type | Required | Description |
| :--- | :--- | :--- | :--- |
| `text` | `string` | Yes | Non-empty Markdown/KaTeX text (or use spec.bodyFile). |

```text
// Article spec: text (inline data.text OR plain Markdown bodyFile)
{ id?:string, topic:"text", bodyFile?:"content/*.md", data?:{ text:string } }
```

## 2. `image` — Image Block

Validated image block with optional caption (<figcaption>) and alt text.
- **Authoring Hint**: Workspace-relative imagePath with optional caption and alt text.
- **Assets**: Supports workspace-relative image paths (`assets/...`, magic-byte verified).

| Field | Type | Required | Description |
| :--- | :--- | :--- | :--- |
| `imagePath` | `string` | Yes | Relative path inside workspace root (assets/...). |
| `caption` | `string` | No | Optional caption rendered inside <figcaption> (Markdown/KaTeX supported). |
| `alt` | `string` | No | Optional accessibility alt text. |

```text
// Article spec: image
{ id?:string, topic:"image", data:{ imagePath:string, caption?:string, alt?:string } }
```

## 3. `callout` — Callout Box

High-yield textbook callout box ('pearl' | 'clinical' | 'warning').
- **Authoring Hint**: Set tone ('pearl'|'clinical'|'warning'), optional title, and Markdown text (or bodyFile).
- **`bodyFile`**: Supported (mutually exclusive with inline body content).

| Field | Type | Required | Description |
| :--- | :--- | :--- | :--- |
| `tone` | `string` | No | Callout style tone (defaults to 'pearl'). (allowed: `pearl`, `clinical`, `warning`) |
| `title` | `string` | No | Optional callout header title. |
| `text` | `string` | Yes | Non-empty Markdown/KaTeX body (or provide spec.bodyFile). |

```text
// Article spec: callout
{ id?:string, topic:"callout", bodyFile?:"content/*.md", data:{ tone?:"pearl"|"clinical"|"warning", title?:string, text?:string } }
```

## 4. `table` — Study Table

First-class interactive study table with column masking, sticky first column, caption, and footnote.
- **Authoring Hint**: Provide headers + rows JSON arrays (or a plain GFM pipe-table bodyFile) plus optional hideableCols/stickyFirstCol.
- **`bodyFile`**: Supported (mutually exclusive with inline body content).

| Field | Type | Required | Description |
| :--- | :--- | :--- | :--- |
| `title` | `string` | No | Optional table header toolbar title. |
| `caption` | `string` | No | Optional Markdown/KaTeX table caption. |
| `stickyFirstCol` | `boolean` | No | Stick first column during horizontal scroll (default false). |
| `hideableCols` | `array<integer>` | No | 1-based column indices that can be blurred/masked for active recall. |
| `headers` | `array<string>` | Yes | Non-empty column header labels (or supply a GFM pipe table via bodyFile). |
| `alignments` | `array<string>` | No | Optional per-column alignment ('left' \| 'center' \| 'right'); length must match headers.length. |
| `rows` | `array<array<string>>` | Yes | At least 1 row; each row must match headers.length. |
| `footnote` | `string` | No | Optional Markdown/KaTeX table footnote. |

```text
// Article spec: table (headers/rows JSON or plain GFM pipe table via bodyFile)
{ id?:string, topic:"table", bodyFile?:"content/*.md", data:{ title?:string, caption?:string, stickyFirstCol?:bool, hideableCols?:int[], headers?:string[], alignments?:("left"|"center"|"right")[], rows?:string[][], footnote?:string } }
```

## 5. `diagram-explore` — Interactive Diagram

Interactive anatomical/conceptual diagram with clickable normalized hotspots revealing Markdown/KaTeX annotation cards.
- **Authoring Hint**: Provide imagePath and hotspots [{label, note, rect:[x,y,w,h]}] (or masksPath + [{label, note}]).
- **Assets**: Supports workspace-relative image paths (`assets/...`, magic-byte verified).

| Field | Type | Required | Description |
| :--- | :--- | :--- | :--- |
| `imagePath` | `string` | Yes | Relative path to the unmasked diagram image. |
| `title` | `string` | No | Optional explorer title. |
| `caption` | `string` | No | Optional caption. |
| `alt` | `string` | No | Optional alt text. |
| `masksPath` | `string` | No | Optional .meta.json sidecar (hotspots specify {label, note} matched case-insensitively). |
| `hotspots` | `array<diagramHotspot>` | Yes | Non-empty list of hotspot annotations ({label, note, rect:[x,y,w,h]} if no masksPath). Coordinates are normalized 0..1 image fractions. |

```text
// Article spec: diagram-explore (interactive hotspot explorer over one unmasked image + mby pdf .meta.json or inline rect)
{ id?:string, topic:"diagram-explore", data:{ imagePath:string, title?:string, caption?:string, alt?:string, masksPath?:string, hotspots:[{label:string,note:string,rect?:[x,y,w,h]}] } }
```

## 6. `reveal` — Step-by-Step Reveal

Sequential progressive disclosure cards inside articles for active-recall pacing.
- **Authoring Hint**: Provide ordered steps [{heading, body}] with optional title and showFirst.

| Field | Type | Required | Description |
| :--- | :--- | :--- | :--- |
| `title` | `string` | No | Optional header title. |
| `showFirst` | `boolean` | No | Reveal the first step immediately on load (default false). |
| `steps` | `array<revealStep>` | Yes | Non-empty ordered list of {heading, body} steps. |

```text
// Article spec: reveal (progressive step-through cards inside an article)
{ id?:string, topic:"reveal", data:{ title?:string, showFirst?:bool, steps:[{heading:string,body:string}] } }
```

## 7. `link` — Hover Link Card

Article hover link card referenced inline via [text](mby://card/<id>).
- **Authoring Hint**: Define {id, title?, text?, imagePath?} (or bodyFile); reference inline via [label](mby://card/<id>).
- **`bodyFile`**: Supported (mutually exclusive with inline body content).
- **Assets**: Supports workspace-relative image paths (`assets/...`, magic-byte verified).

| Field | Type | Required | Description |
| :--- | :--- | :--- | :--- |
| `title` | `string` | No | Optional hover card header title. |
| `text` | `string` | No | Hover card Markdown/KaTeX body text (or use spec.bodyFile). |
| `imagePath` | `string` | No | Optional hover card image path. |

```text
// Article spec: link (hover definition card referenced via [label](mby://card/<id>))
{ id?:string, topic:"link", bodyFile?:"content/*.md", data:{ id:string, title?:string, text?:string, imagePath?:string } }
```
