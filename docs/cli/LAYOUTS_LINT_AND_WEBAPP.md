# Layouts, Lint Rules & Compiled WebApp

---

## Layout Profile Hierarchy (22 Targets)

Layout profiles persist in `<app-data>/app_settings.db` (`LayoutProfiles` table) and are configured visually via **Meloberry Studio's Layout Editor** (and bundled into `.mbypkg` archives via `mby pkg export --include-layout`):

- **Global (`global`):** Deck-global settings (`themeMode`, `slideTransitionMs`).
- **Base Profiles (4):** `article`, `mcq`, `flashcard`, `case-study`.
- **Per-Spec Profiles (18 content specs):** Inherit defaults from their base profile and can be overridden independently:
  - Article specs (`article` base): `text`, `image`, `callout`, `table`, `diagram-explore`, `reveal`, `link`
  - Question specs (`mcq` base): `mcq`, `fill-blank`, `assertion-reason`, `spot-error`, `diff`, `mechanism`, `relabel`, `classify`, `match`, `numeric`
  - Flashcard (`flashcard` base & spec): `flashcard`

### Core Layout Properties

In addition to shared card-frame, typography, media, and per-spec styling tokens (colors, radii, padding, font families), core structural layout bounds include:

| Property | Type / Bounds | Default | Applicable Targets |
| :--- | :--- | :--- | :--- |
| `themeMode` | `berry \| light \| dark \| paper` | `berry` | `global` |
| `slideTransitionMs` | `100..1200` (int) | `380` | `global` |
| `cardMaxWidthPx` | `480..1400` | `840` | All profile targets |
| `cardPaddingPx` | `12..64` | `32` | All profile targets |
| `promptFontSizePx` | `14..42` | `22` | All profile targets |
| `bodyFontSizePx` | `12..28` | `16` | All profile targets |
| `imageMaxHeightPx` | `120..800` | `360` | All profile targets |
| `contentAlign` | `left \| center \| right` | `left` | All profile targets |
| `optionColumns` | `1..2` | `1` | `mcq`, `assertion-reason` |
| `optionGapPx` | `6..32` | `12` | `mcq`, `assertion-reason` |
| `defaultTextPosition` | `belowImage \| aboveImage` | `belowImage` | `flashcard` |
| `flipDurationMs` | `150..1000` | `450` | `flashcard` |
| `blockSpacingPx` | `8..48` | `20` | `article` + 7 article specs |
| `hotspotPinSizePx` | `16..40` | `26` | `diagram-explore` |
| `revealStepGapPx` | `6..32` | `14` | `reveal` |
| `linkCardMaxWidthPx` | `320..900` | `560` | `link` |
| `blankInputMinWidthPx` | `72..260` | `120` | `fill-blank` |
| `bucketColumns` | `1..3` | `2` | `classify` |
| `matchGapPx` | `6..28` | `12` | `match` |
| `numericInputWidthPx` | `100..360` | `180` | `numeric` |
| `caseStemMaxHeightPx` | `160..640` | `320` | `case-study` |

---

## Lint Rules

Mandatory lint runs on `check`, `build`, `session save`, and `pkg export` (exits `2` on any `Error`).

- **Structure & Assets:** `Lint.TargetNotFound`, `Lint.EmptySession`, `Lint.EmptyComponent`, `Lint.BrokenAssetDirectory`, `Lint.BrokenImageFile`, `Lint.DuplicateLinkCardId`, `Lint.MissingLinkCard`, `Lint.UnresolvedArticleLink`, `Lint.UnresolvedSessionLink`
- **Article Blocks:** `Lint.EmptyArticleBlock`, `Lint.InvalidTablePayload`, `Lint.InvalidTableHideableCol`, `Lint.InvalidDiagramExplorePayload`, `Lint.EmptyDiagramHotspots`, `Lint.EmptyDiagramHotspotLabel`, `Lint.EmptyDiagramHotspotNote`, `Lint.InvalidDiagramHotspotBounds`, `Lint.ExcessiveDiagramHotspots` (Warning), `Lint.InvalidRevealPayload`, `Lint.EmptyRevealSteps`, `Lint.EmptyRevealStep`, `Lint.ExcessiveRevealSteps` (Warning)
- **MCQ & Flashcard:** `Lint.EmptyQuestionPrompt`, `Lint.EmptyOption`, `Lint.UnfilledOptionSlot`, `Lint.InsufficientOptions`, `Lint.NoCorrectOption`, `Lint.MultipleCorrectInSingle`, `Lint.QuestionTypeMismatch`, `Lint.EmptyFlashcardSide`, `Lint.InvalidQuestionPayload`
- **Fill-Blank, Assertion-Reason, Spot-Error & Diff:** `Lint.NoFillBlanks`, `Lint.UnbalancedBlankDelimiters`, `Lint.EmptyBlankAnswer`, `Lint.EmptyAssertionOrReason`, `Lint.InvalidAssertionReasonAnswer`, `Lint.InvalidAssertionReasonScheme`, `Lint.InsufficientSpotErrorSpans`, `Lint.SpotErrorMissingFault`, `Lint.SpotErrorEmptyCorrection`, `Lint.SpotErrorConflictingNoError`, `Lint.InvalidDiffTable`, `Lint.InvalidDiffMode`, `Lint.DiffMissingBlanks`, `Lint.DiffMissingFaults`
- **Mechanism, Relabel, Classify, Match & Numeric:** `Lint.InsufficientMechanismSteps`, `Lint.EmptyMechanismStep`, `Lint.DuplicateMechanismStep`, `Lint.ExcessiveMechanismDistractors` (Warning), `Lint.EmptyRelabelBoxes`, `Lint.EmptyRelabelLabel`, `Lint.InvalidRelabelBoxBounds`, `Lint.InvalidRelabelMode`, `Lint.InvalidRelabelStyle`, `Lint.InsufficientClassifyBuckets`, `Lint.EmptyClassifyBucket`, `Lint.DuplicateClassifyBucket`, `Lint.EmptyClassifyItem`, `Lint.DuplicateClassifyItem`, `Lint.ExcessiveClassifyBuckets` (Warning), `Lint.ExcessiveClassifyItems` (Warning), `Lint.InsufficientMatchPairs`, `Lint.EmptyMatchItem`, `Lint.DuplicateMatchItem`, `Lint.ExcessiveMatchPairs` (Warning), `Lint.ExcessiveMatchDistractors` (Warning), `Lint.InvalidNumericAnswer`, `Lint.InvalidNumericTolerance`

---

## Compiled WebApp Output, Verification & Telemetry

- **Tree-Shaken Output:** `SlidingWebAppGenerator` emits only CSS/JS modules used by the active `WebAppFeatureSet`, and subsets KaTeX only when math delimiters are present.
- **Multi-Theme Bridge (`--all-themes`):** Emits all 4 CSS themes (`berry`, `light`, `dark`, `paper`) and listens for `window.postMessage({ type: 'mby-theme', theme })` for live switching in Meloberry Viewer.
- **Headless CDP Verifier (`--verify` / `mby verify`):** Launches Edge/Chrome (`--timeout 5..180`, default `30`), steps every slide/question, checks images, horizontal overflow, KaTeX rendering, and console/page errors, and writes `reports/verify.latest.json`. Pass `--static-only` for offline checks without a browser.
- **Attempt Telemetry (`mby review ingest` & `mby review report`):** `review ingest <file|-> <webDir>` saves `reports/*.analysis.json` into `<webDir>/reports/` and updates SRS, while `review ingest <file|folder|->` ingests standalone reports or folders directly into `review_schedule.db`. Summarize saved runs with `review report <webDir|report.json> [--all]`. (Live browser study & automatic capture run inside Meloberry Studio's Study Reader.)
