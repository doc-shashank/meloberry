# Layouts, Lint Rules & Compiled WebApp

---

## Two-Tier Layout System (20 Targets)

Layout profiles persist in `<app-data>/app_settings.db` (`LayoutProfiles` table):
- **Tier 1 (3 Base Profiles):** `article`, `mcq`, `flashcard`
- **Tier 2 (17 Per-Spec Profiles):** Inherit defaults from their Tier-1 base profile and can be overridden independently:
  - Article specs (`article` base): `text`, `image`, `callout`, `table`, `diagram-explore`, `reveal`, `link`
  - Question specs (`mcq` base): `fill-blank`, `assertion-reason`, `spot-error`, `diff`, `mechanism`, `relabel`, `case`, `classify`, `match`, `numeric`
  - (`flashcard` has no separate Tier-2 children; it is both a base profile and a spec.)
- **Deck-Global Properties:** `themeMode` and `slideTransitionMs` synchronize across all profiles.
- **`mby layout edit [target]`:** Launches the 19-spec editor (`text`..`case`; defaults to `text`).

### All 21 Layout Properties

| Property | Type / Bounds | Default | Applicable Targets |
| :--- | :--- | :--- | :--- |
| `themeMode` | `berry \| light \| dark \| paper` | `berry` | All 20 (deck-global) |
| `slideTransitionMs` | `100..1200` (int) | `380` | All 20 (deck-global) |
| `cardMaxWidthPx` | `480..1400` | `840` | All 20 |
| `cardPaddingPx` | `12..64` | `32` | All 20 |
| `promptFontSizePx` | `14..42` | `22` | All 20 |
| `bodyFontSizePx` | `12..28` | `16` | All 20 |
| `imageMaxHeightPx` | `120..800` | `360` | All 20 |
| `contentAlign` | `left \| center \| right` | `left` | All 20 |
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
| `caseStemMaxHeightPx` | `160..640` | `320` | `case` |

---

## Lint Rules

Mandatory lint runs on `check`, `build`, `apply --build/--export`, and `pkg export` (exits `2` on any `Error`).

- **Structure & Assets:** `Lint.TargetNotFound`, `Lint.EmptySession`, `Lint.EmptyComponent`, `Lint.BrokenAssetDirectory`, `Lint.BrokenImageFile`, `Lint.DuplicateLinkCardId`, `Lint.MissingLinkCard`, `Lint.UnresolvedArticleLink`, `Lint.UnresolvedSessionLink`
- **Article Blocks:** `Lint.EmptyArticleBlock`, `Lint.InvalidTablePayload`, `Lint.InvalidTableHideableCol`, `Lint.InvalidDiagramExplorePayload`, `Lint.EmptyDiagramHotspots`, `Lint.EmptyDiagramHotspotLabel`, `Lint.EmptyDiagramHotspotNote`, `Lint.InvalidDiagramHotspotBounds`, `Lint.ExcessiveDiagramHotspots` (Warning), `Lint.InvalidRevealPayload`, `Lint.EmptyRevealSteps`, `Lint.EmptyRevealStep`, `Lint.ExcessiveRevealSteps` (Warning)
- **MCQ & Flashcard:** `Lint.EmptyQuestionPrompt`, `Lint.EmptyOption`, `Lint.UnfilledOptionSlot`, `Lint.InsufficientOptions`, `Lint.NoCorrectOption`, `Lint.MultipleCorrectInSingle`, `Lint.QuestionTypeMismatch`, `Lint.EmptyFlashcardSide`, `Lint.InvalidQuestionPayload`
- **Fill-Blank, Assertion-Reason, Spot-Error & Diff:** `Lint.NoFillBlanks`, `Lint.UnbalancedBlankDelimiters`, `Lint.EmptyBlankAnswer`, `Lint.EmptyAssertionOrReason`, `Lint.InvalidAssertionReasonAnswer`, `Lint.InvalidAssertionReasonScheme`, `Lint.InsufficientSpotErrorSpans`, `Lint.SpotErrorMissingFault`, `Lint.SpotErrorEmptyCorrection`, `Lint.SpotErrorConflictingNoError`, `Lint.InvalidDiffTable`, `Lint.InvalidDiffMode`, `Lint.DiffMissingBlanks`, `Lint.DiffMissingFaults`
- **Mechanism, Relabel, Classify, Match, Numeric & Case:** `Lint.InsufficientMechanismSteps`, `Lint.EmptyMechanismStep`, `Lint.DuplicateMechanismStep`, `Lint.ExcessiveMechanismDistractors` (Warning), `Lint.EmptyRelabelBoxes`, `Lint.EmptyRelabelLabel`, `Lint.InvalidRelabelBoxBounds`, `Lint.InvalidRelabelMode`, `Lint.InvalidRelabelStyle`, `Lint.InsufficientClassifyBuckets`, `Lint.EmptyClassifyBucket`, `Lint.DuplicateClassifyBucket`, `Lint.EmptyClassifyItem`, `Lint.DuplicateClassifyItem`, `Lint.ExcessiveClassifyBuckets` (Warning), `Lint.ExcessiveClassifyItems` (Warning), `Lint.InsufficientMatchPairs`, `Lint.EmptyMatchItem`, `Lint.DuplicateMatchItem`, `Lint.ExcessiveMatchPairs` (Warning), `Lint.ExcessiveMatchDistractors` (Warning), `Lint.InvalidNumericAnswer`, `Lint.InvalidNumericTolerance`, `Lint.EmptyCaseStem`, `Lint.InsufficientCaseQuestions`, `Lint.ExcessiveCaseQuestions` (Warning), `Lint.NestedCaseNotAllowed`

---

## Compiled WebApp Output, Verification & Telemetry

- **Tree-Shaken Output:** `SlidingWebAppGenerator` emits only CSS/JS modules used by the active `WebAppFeatureSet`, and subsets KaTeX only when math delimiters are present.
- **Multi-Theme Bridge (`--all-themes`):** Emits all 4 CSS themes (`berry`, `light`, `dark`, `paper`) and listens for `window.postMessage({ type: 'mby-theme', theme })` for live switching in Meloberry Viewer.
- **Headless CDP Verifier (`--verify` / `mby verify`):** Launches Edge/Chrome (`--timeout 5..180`, default `30`), steps every slide/question, checks images, horizontal overflow, KaTeX rendering, and console/page errors, and writes `reports/verify.latest.json`. Pass `--static-only` for offline checks without a browser.
- **Live Telemetry (`analyze live` & `analyze ingest`):** `analyze live <webDir>` serves `POST /api/analysis` to save `reports/*.analysis.json`; `analyze ingest <file|-> <webDir>` saves to `<webDir>/reports/` and updates SRS, while `analyze ingest <file|folder|->` ingests standalone reports or watched folders directly into `review_schedule.db`.
