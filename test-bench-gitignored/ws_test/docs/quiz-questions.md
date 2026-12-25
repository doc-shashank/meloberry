# Quiz Question Specifications (12 Quiz-Only Topics)

These topics are valid **only** inside `quiz` components (`components[].kind == "quiz"`). Every spec has the envelope `{ "id"?: string, "topic": string, "bodyFile"?: string, "layoutOverrides"?: Record<string,string>, "data": object }`.

## 1. `mcq` — Multiple Choice

MCQ question with optional image & explanation.
- **Authoring Hint**: Provide prompt text, 2..26 options [{text, imagePath?, isCorrect}], optional isMultiCorrect and explanation.
- **Assets**: Supports workspace-relative image paths (`assets/...`, magic-byte verified).

| Field | Type | Required | Description |
| :--- | :--- | :--- | :--- |
| `text` | `string` | Yes | Prompt Markdown. |
| `imagePath` | `string` | No | Optional prompt image. |
| `explanation` | `string` | No | Optional explanation Markdown. |
| `isMultiCorrect` | `boolean` | No | Multiple correct answers (default false). |
| `maxOptions` | `integer` | No | Option slot cap (2..26, default 4; auto-expands up to 26 when omitted and >4 options provided). (range: 2..26) |
| `options` | `array<mcqOption>` | Yes | 2..26 options with text/imagePath + isCorrect. |

```text
// Quiz spec: mcq (options: 2..26, >=1 isCorrect)
{ id?:string, topic:"mcq", data:{ text:string, imagePath?:string, explanation?:string, isMultiCorrect?:bool, maxOptions?:2..26, options:[{index?:int,text?:string,imagePath?:string,isCorrect?:bool}] }, layoutOverrides?:Record<string,string> }
```

## 2. `flashcard` — Flashcard

Two-sided flashcard with text and/or image per face.
- **Authoring Hint**: Provide front and back objects ({text?, imagePath?, position?}).
- **Assets**: Supports workspace-relative image paths (`assets/...`, magic-byte verified).

| Field | Type | Required | Description |
| :--- | :--- | :--- | :--- |
| `front` | `flashcardSide` | Yes | Front face: text and/or imagePath + position. |
| `back` | `flashcardSide` | Yes | Back face: text and/or imagePath + position. |

```text
// Quiz spec: flashcard
{ id?:string, topic:"flashcard", data:{ front:{text?:string,imagePath?:string,position?:"belowImage"|"aboveImage"}, back:{text?:string,imagePath?:string,position?:"belowImage"|"aboveImage"} }, layoutOverrides?:Record<string,string> }
```

## 3. `fill-blank` — Fill in the Blank

Free-recall fill-in-the-blank question with aliases, Greek/fuzzy tolerance, and self-grade override.
- **Authoring Hint**: Mark inline blanks inside data.text using {{primary | alias}}.

| Field | Type | Required | Description |
| :--- | :--- | :--- | :--- |
| `text` | `string` | Yes | Prompt containing >=1 '{{primary \| alias}}' blank slot. |
| `fuzzy` | `boolean` | No | Allow Levenshtein distance <= 1 for answers >= 6 chars (default true). |
| `caseSensitive` | `boolean` | No | Require exact letter case match (default false). |
| `placeholder` | `string` | No | Optional blank input placeholder text. |
| `explanation` | `string` | No | Optional explanation Markdown/KaTeX. |

```text
// Quiz spec: fill-blank (free recall with {{primary | alias}} slots)
{ id?:string, topic:"fill-blank", data:{ text:string, fuzzy?:bool, caseSensitive?:bool, placeholder?:string, explanation?:string }, layoutOverrides?:Record<string,string> }
```

## 4. `assertion-reason` — Assertion-Reason

Standardized Assertion (A) & Reason (R) question without repetitive option boilerplate.
- **Authoring Hint**: Provide assertion, reason, answer enum, optional scheme ('4opt'|'5opt'), and explanation.

| Field | Type | Required | Description |
| :--- | :--- | :--- | :--- |
| `assertion` | `string` | Yes | Assertion (A) statement Markdown/KaTeX. |
| `reason` | `string` | Yes | Reason (R) statement Markdown/KaTeX. |
| `answer` | `string` | Yes | Canonical answer enum. (allowed: `both-explain`, `both-no-explain`, `a-true-r-false`, `a-false-r-true`, `both-false`) |
| `scheme` | `string` | No | Option scheme (defaults to '5opt' when answer is 'both-false', else '4opt'; explicit '4opt' with 'both-false' fails lint). (allowed: `4opt`, `5opt`) |
| `explanation` | `string` | No | Optional explanation Markdown/KaTeX. |

```text
// Quiz spec: assertion-reason (auto-generates standard 4- or 5-option choices from canonical answer enum)
{ id?:string, topic:"assertion-reason", data:{ assertion:string, reason:string, answer:"both-explain"|"both-no-explain"|"a-true-r-false"|"a-false-r-true"|"both-false", scheme?:"4opt"|"5opt", explanation?:string }, layoutOverrides?:Record<string,string> }
```

## 5. `spot-error` — Spot the Error

Identify incorrect segment(s) in a statement, with optional image, correction input, and 'No error' trap.
- **Authoring Hint**: Mark >=2 candidate spans in data.text with [valid] and faulty spans with [~~wrong~~ -> correction].
- **Assets**: Supports workspace-relative image paths (`assets/...`, magic-byte verified).

| Field | Type | Required | Description |
| :--- | :--- | :--- | :--- |
| `text` | `string` | Yes | Statement with >=2 '[span]' segments; mark faulty spans as '[~~wrong~~ -> fix \| alias]'. |
| `imagePath` | `string` | No | Optional prompt diagram image path. |
| `requireFix` | `boolean` | No | Require typing the correction for tapped error span(s) (default false). |
| `allowNoError` | `boolean` | No | Display a 'No error in statement' button (default false; defaults true when noError=true). |
| `noError` | `boolean` | No | Statement has zero error spans and 'No error' is the correct answer (default false). |
| `explanation` | `string` | No | Optional explanation Markdown/KaTeX. |

```text
// Quiz spec: spot-error (tappable [span] chips with [~~wrong~~ -> correction | alias] error spans)
{ id?:string, topic:"spot-error", data:{ text:string, imagePath?:string, requireFix?:bool, allowNoError?:bool, noError?:bool, explanation?:string }, layoutOverrides?:Record<string,string> }
```

## 6. `diff` — Differentiation Table

Comparative differentiation table supporting fill-blanks (with optional bank), spot-wrong cells, and row-wise rearrange.
- **Authoring Hint**: Set mode ('fill'|'spot-wrong'|'rearrange') with headers/rows arrays (or a GFM pipe table bodyFile).
- **`bodyFile`**: Supported (mutually exclusive with inline body content).

| Field | Type | Required | Description |
| :--- | :--- | :--- | :--- |
| `mode` | `string` | Yes | Interaction mode. (allowed: `fill`, `spot-wrong`, `rearrange`) |
| `title` | `string` | No | Optional table prompt/header title (Markdown/KaTeX supported). |
| `bank` | `boolean` | No | Show clickable shuffled word bank in 'fill' mode (default false). |
| `fuzzy` | `boolean` | No | Allow Levenshtein distance <= 1 in 'fill' mode (default true). |
| `caseSensitive` | `boolean` | No | Require exact case match in 'fill' mode (default false). |
| `allowNoError` | `boolean` | No | Display 'No error in table' option in 'spot-wrong' mode (default false). |
| `placeholder` | `string` | No | Optional blank input placeholder text in 'fill' mode. |
| `headers` | `array<string>` | Yes | >=2 column headers (>=3 for 'rearrange'; or provide GFM pipe table via bodyFile). |
| `alignments` | `array<string>` | No | Optional per-column alignment ('left' \| 'center' \| 'right'); length must match headers.length. |
| `rows` | `array<array<string>>` | Yes | >=1 row; mark 'fill' blanks with '{{ans \| alias}}' and 'spot-wrong' faults with '~~wrong~~ -> fix \| alias'. |
| `explanation` | `string` | No | Optional explanation Markdown/KaTeX. |

```text
// Quiz spec: diff (comparative table drill: mode="fill" | "spot-wrong" | "rearrange")
{ id?:string, topic:"diff", bodyFile?:"content/*.md", data:{ mode:"fill"|"spot-wrong"|"rearrange", title?:string, bank?:bool, fuzzy?:bool, caseSensitive?:bool, allowNoError?:bool, placeholder?:string, headers?:string[], alignments?:("left"|"center"|"right")[], rows?:string[][], explanation?:string }, layoutOverrides?:Record<string,string> }
```

## 7. `mechanism` — Mechanism Sequence

Pathway and cascade sequencing question supporting parallel/commutative step groups and distractor decoys.
- **Authoring Hint**: Provide steps [{orderGroup, text, isDistractor?}]; equal orderGroup marks parallel/commutative steps.

| Field | Type | Required | Description |
| :--- | :--- | :--- | :--- |
| `title` | `string` | No | Optional mechanism prompt/title (Markdown/KaTeX supported). |
| `steps` | `array<mechanismStep>` | Yes | >=2 ordered steps (orderGroup >= 1; equal orderGroup = parallel/commutative) plus optional distractors (isDistractor=true). |
| `explanation` | `string` | No | Optional explanation Markdown/KaTeX. |

```text
// Quiz spec: mechanism (pathway/cascade ordering with parallel orderGroup steps & optional distractors)
{ id?:string, topic:"mechanism", data:{ title?:string, steps:[{orderGroup?:int, text:string, isDistractor?:bool}], explanation?:string }, layoutOverrides?:Record<string,string> }
```

## 8. `relabel` — Diagram Relabel

Interactive image-occlusion and diagram relabeling with reveal, word-bank, and typed recall modes over one unmasked image.
- **Authoring Hint**: Provide imagePath + mode/style and either masksPath (.meta.json) or inline boxes [{label, aliases?, rect:[x,y,w,h]}].
- **Assets**: Supports workspace-relative image paths (`assets/...`, magic-byte verified).

| Field | Type | Required | Description |
| :--- | :--- | :--- | :--- |
| `imagePath` | `string` | Yes | Relative path to the single unmasked diagram image. |
| `prompt` | `string` | No | Optional prompt/instruction Markdown/KaTeX. |
| `mode` | `string` | No | Interaction mode (default 'bank'). (allowed: `reveal`, `bank`, `recall`) |
| `style` | `string` | No | Occlusion box style (default 'solid'). (allowed: `solid`, `blur`, `pixelate`, `whiteout`) |
| `masksPath` | `string` | No | Optional sidecar (mby pdf extract .meta.json). Mutually exclusive with inline 'boxes'. |
| `include` | `array<string>` | No | Optional label filter applied to sidecar boxes (case-insensitive exact then substring). |
| `boxes` | `array<relabelBox>` | No | Inline boxes with normalized 0..1 image-fraction coordinates ({label, aliases?, rect:[x,y,w,h]}). Mutually exclusive with masksPath. |
| `distractors` | `array<string>` | No | Optional decoy labels added to the shuffled bank in 'bank' mode. |
| `fuzzy` | `boolean` | No | Allow Levenshtein distance <= 1 in 'recall' mode (default true). |
| `caseSensitive` | `boolean` | No | Require exact case match in 'recall' mode (default false). |
| `explanation` | `string` | No | Optional explanation Markdown/KaTeX. |

```text
// Quiz spec: relabel (single unmasked image + normalized [0..1] overlay boxes via inline rect or mby pdf .meta.json)
{ id?:string, topic:"relabel", data:{ imagePath:string, prompt?:string, mode?:"reveal"|"bank"|"recall", style?:"solid"|"blur"|"pixelate"|"whiteout", masksPath?:string, include?:string[], boxes?:[{label:string,aliases?:string[],rect:[x,y,w,h]}], distractors?:string[], fuzzy?:bool, caseSensitive?:bool, explanation?:string }, layoutOverrides?:Record<string,string> }
```

## 9. `classify` — Classification

Interactive multi-bucket classification / grouping drill with click-to-sort and drag-and-drop.
- **Authoring Hint**: Provide 2..4 buckets[] and items [{bucket, text}] with optional title and explanation.

| Field | Type | Required | Description |
| :--- | :--- | :--- | :--- |
| `title` | `string` | No | Optional prompt/heading. |
| `buckets` | `array<string>` | Yes | 2 to 4 bucket names. |
| `items` | `array<classifyItem>` | Yes | Items mapped via bucket name. |
| `explanation` | `string` | No | Optional explanation Markdown/KaTeX. |

```text
// Quiz spec: classify (sort shuffled chips into 2-4 named category buckets)
{ id?:string, topic:"classify", data:{ title?:string, buckets:string[], items:[{bucket:string,text:string}], explanation?:string }, layoutOverrides?:Record<string,string> }
```

## 10. `match` — Matching

Two-column matching question with optional unmatched distractors.
- **Authoring Hint**: Provide >=2 pairs [{left, right}] with optional distractors[], title, and explanation.

| Field | Type | Required | Description |
| :--- | :--- | :--- | :--- |
| `title` | `string` | No | Optional prompt/heading. |
| `pairs` | `array<matchPair>` | Yes | At least 2 {left, right} pairs. |
| `distractors` | `array<string>` | No | Optional right-column decoy choices. |
| `explanation` | `string` | No | Optional explanation Markdown/KaTeX. |

```text
// Quiz spec: match (two-column pairing with optional distractor decoys)
{ id?:string, topic:"match", data:{ title?:string, pairs:[{left:string,right:string}], distractors?:string[], explanation?:string }, layoutOverrides?:Record<string,string> }
```

## 11. `numeric` — Numeric Response

Quantitative calculation question graded against an absolute or percentage tolerance range.
- **Authoring Hint**: Provide prompt, finite numeric answer, optional numeric tolerance + toleranceMode ('absolute'|'percent'), and unit.
- **Assets**: Supports workspace-relative image paths (`assets/...`, magic-byte verified).

| Field | Type | Required | Description |
| :--- | :--- | :--- | :--- |
| `prompt` | `string` | Yes | Question prompt. |
| `answer` | `number` | Yes | Exact finite numeric answer. |
| `tolerance` | `number` | No | Non-negative numeric tolerance (default 0). |
| `toleranceMode` | `string` | No | Tolerance interpretation (default 'absolute'). (allowed: `absolute`, `percent`) |
| `unit` | `string` | No | Optional displayed unit badge. |
| `placeholder` | `string` | No | Optional input placeholder. |
| `imagePath` | `string` | No | Optional diagram/figure image. |
| `explanation` | `string` | No | Optional explanation Markdown/KaTeX. |

```text
// Quiz spec: numeric (quantitative free-recall with absolute or percentage tolerance)
{ id?:string, topic:"numeric", data:{ prompt:string, answer:number, tolerance?:number, toleranceMode?:"absolute"|"percent", unit?:string, placeholder?:string, imagePath?:string, explanation?:string }, layoutOverrides?:Record<string,string> }
```

## 12. `case` — Case Vignette

Pinned shared vignette/case stem driving multiple linked interactive sub-questions with rolled-up telemetry.
- **Authoring Hint**: Provide shared stem and >=2 non-case sub-questions [{topic, data}].
- **Assets**: Supports workspace-relative image paths (`assets/...`, magic-byte verified).

| Field | Type | Required | Description |
| :--- | :--- | :--- | :--- |
| `title` | `string` | No | Optional case heading. |
| `stem` | `string` | Yes | Shared Markdown/KaTeX vignette stem. |
| `imagePath` | `string` | No | Optional image attached to the shared stem. |
| `caption` | `string` | No | Optional caption for the stem image. |
| `questions` | `array<caseSubQuestion>` | Yes | 2 or more non-case sub-questions ({topic, data}). |
| `explanation` | `string` | No | Optional overall case takeaway Markdown/KaTeX. |

```text
// Quiz spec: case (shared vignette stem + 2+ nested sub-questions; no nested 'case')
{ id?:string, topic:"case", data:{ title?:string, stem:string, imagePath?:string, caption?:string, questions:[{topic:string, data:object}], explanation?:string }, layoutOverrides?:Record<string,string> }
```
