# Meloberry Specification Documentation Index

Use this documentation bundle alongside `./mby_builder.py` to author Meloberry study sessions as canonical strict JSON Session IR (`session.json`, `schemaVersion: "0.0"`).

## Documentation Map

- **[Python Builder SDK (`./docs/python-sdk.md`)](./python-sdk.md)** — Recommended authoring workflow using `./mby_builder.py` (enforces scope, enums, and normalized rects in Python; compiles directly to canonical `./session.json`).
- **[Article Blocks (`./docs/article-blocks.md`)](./article-blocks.md)** — Generated JSON `data` reference for all 7 article-only block specs.
- **[Quiz Questions (`./docs/quiz-questions.md`)](./quiz-questions.md)** — Generated JSON `data` reference for all 12 quiz-only question specs.
- **Machine-Readable JSON Schema**: Run `mby spec --schema --json` for the Draft 2020-12 JSON Schema.

## Topic Scope Matrix (Strict)

| Component Kind | Allowed Topics |
| :--- | :--- |
| **`article`** (7 blocks) | `text`, `image`, `callout`, `table`, `diagram-explore`, `reveal`, `link` |
| **`quiz`** (12 questions) | `mcq`, `flashcard`, `fill-blank`, `assertion-reason`, `spot-error`, `diff`, `mechanism`, `relabel`, `classify`, `match`, `numeric`, `case` |

## End-to-End Authoring Workflow

1. **Inspect draft / presets**: `mby draft get --workspace . --json` (outline default; pass `--view full` for inline data) or `mby preset list --json` for starter scaffolds.
2. **Unpack or extract PDF sources (if needed)**: Run `mby pdf unpack <pdf> --workspace . --pattern sections --json` to extract structured text + figures into `.meloberry/sources/<slug>/` + `assets/<slug>/` with a compact manifest. For targeted figures, run `mby pdf index <pdf> --workspace . --json` -> `mby pdf extract <pdf> "Figure X.Y" --workspace . --json` (add `--obfuscate-labels --emit-boxes-json --for relabel` for diagram specs; run `mby pdf masks <figureId>` for mask inspection).
3. **Author via Python SDK**: Write long prose/tables in `./content/*.md` and wire components in `./build_study.py` using `from mby_builder import Session`, emitting `./session.json`.
4. **Pre-flight dry-run (Full Lint + Validation)**: `mby draft sync ./session.json --dry-run --workspace . --json` (runs strict JSON schema, cross-spec link, and full content lint checks in one pass).
5. **Apply & live Studio sync**: `mby draft sync ./session.json --workspace . --json` (replaces the draft's components/specs atomically while preserving workspace preferences, and animates Meloberry Studio live).
6. **Verify & Finalize**: `mby check --lint --workspace . --json` (strict exit-2 gate) -> `mby draft finalize --workspace . -o ./dist_web --all-themes --verify --json` (headless verify also captures `diagram-explore`/`relabel` overlay screenshots in `./dist_web/reports/overlays/`).

## Modes & External Content Mapping

| Topic | Mode / Option Group | Values |
| :--- | :--- | :--- |
| `callout` | Tone (`tone`) | `pearl` \| `clinical` \| `warning` |
| `table` | Table (`options`) | `hideableCols` \| `stickyFirstCol` |
| `reveal` | Behavior (`options`) | `showFirst` |
| `mcq` | Selection (`variant`) | `single` \| `multi` \| `mixed` |
| `flashcard` | Style (`variant`) | `text` \| `diagram` \| `mixed` |
| `fill-blank` | Matching (`matching`) | `fuzzy` \| `caseSensitive` |
| `assertion-reason` | Scheme (`scheme`) | `4opt` \| `5opt` |
| `assertion-reason` | Extra (`options`) | `both-false` |
| `spot-error` | Behavior (`options`) | `requireFix` \| `allowNoError` |
| `diff` | Mode (`mode`) | `fill` \| `spot-wrong` \| `rearrange` |
| `diff` | Extra (`options`) | `bank` |
| `mechanism` | Structure (`features`) | `parallel` \| `distractors` |
| `relabel` | Mode (`mode`) | `reveal` \| `bank` \| `recall` |
| `relabel` | Mask (`style`) | `solid` \| `blur` \| `pixelate` \| `whiteout` |
| `bodyFile` | External plain `.md` (`file=` in SDK) | `text`, `callout`, `table`, `link`, `diff` |
