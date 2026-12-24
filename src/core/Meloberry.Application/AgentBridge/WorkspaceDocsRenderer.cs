using System.Text;

namespace Meloberry.Application.AgentBridge;

/// <summary>
/// Generates the complete workspace documentation bundle (docs/INDEX.md, docs/python-sdk.md,
/// docs/article-blocks.md, docs/quiz-questions.md) and loads the embedded mby_builder.py SDK.
/// </summary>
public static class WorkspaceDocsRenderer
{
    public const string BuilderSdkFileName = "mby_builder.py";
    public const string IndexDocPath = "docs/INDEX.md";
    public const string PythonSdkDocPath = "docs/python-sdk.md";
    public const string ArticleBlocksDocPath = "docs/article-blocks.md";
    public const string QuizQuestionsDocPath = "docs/quiz-questions.md";

    private const string EmbeddedSdkResourceName = "Meloberry.Application.AgentBridge.Resources.mby_builder.py";

    public static string LoadPythonBuilderSdk()
    {
        var asm = typeof(WorkspaceDocsRenderer).Assembly;
        using var stream = asm.GetManifestResourceStream(EmbeddedSdkResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{EmbeddedSdkResourceName}' was not found.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public static IReadOnlyDictionary<string, string> RenderAll()
    {
        const string cmd = "mby";
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [BuilderSdkFileName] = LoadPythonBuilderSdk(),
            [IndexDocPath] = RenderIndexDoc(cmd),
            [PythonSdkDocPath] = RenderPythonSdkDoc(cmd),
            [ArticleBlocksDocPath] = RenderArticleBlocksDoc(),
            [QuizQuestionsDocPath] = RenderQuizQuestionsDoc()
        };
    }

    private static string RenderIndexDoc(string cmd) => $$"""
        # Meloberry Specification Documentation Index

        Use this documentation bundle alongside `./mby_builder.py` to author Meloberry study sessions as canonical strict JSON Session IR (`session.json`, `schemaVersion: "0.0"`).

        ## Documentation Map

        - **[Python Builder SDK (`./docs/python-sdk.md`)](./python-sdk.md)** — Recommended authoring workflow using `./mby_builder.py` (enforces scope, enums, and normalized rects in Python; compiles directly to canonical `./session.json`).
        - **[Article Blocks (`./docs/article-blocks.md`)](./article-blocks.md)** — Exhaustive JSON `data` reference for all 7 article-only block specs.
        - **[Quiz Questions (`./docs/quiz-questions.md`)](./quiz-questions.md)** — Exhaustive JSON `data` reference for all 12 quiz-only question specs.
        - **Machine-Readable JSON Schema**: Run `{{cmd}} spec --schema --json` for the Draft 2020-12 JSON Schema.

        ## Topic Scope Matrix (Strict)

        | Component Kind | Allowed Topics |
        | :--- | :--- |
        | **`article`** (7 blocks) | `text`, `image`, `callout`, `table`, `diagram-explore`, `reveal`, `link` |
        | **`quiz`** (12 questions) | `mcq`, `flashcard`, `fill-blank`, `assertion-reason`, `spot-error`, `diff`, `mechanism`, `relabel`, `case`, `classify`, `match`, `numeric` |

        ## End-to-End Authoring Workflow

        1. **Inspect draft / presets**: `{{cmd}} draft get --workspace . --json` (outline default; pass `--view full` for inline data) or `{{cmd}} preset list --json` for starter scaffolds.
        2. **Unpack or extract PDF sources (if needed)**: Run `{{cmd}} pdf unpack <pdf> --workspace . --pattern sections --json` to extract structured text + figures into `.meloberry/sources/<slug>/` + `assets/<slug>/` with a compact manifest. For targeted figures, run `{{cmd}} pdf index <pdf> --workspace . --json` → `{{cmd}} pdf extract <pdf> "Figure X.Y" --workspace . --json` (add `--obfuscate-labels --emit-boxes-json [--for relabel|diagram-explore]` for diagram specs; run `{{cmd}} pdf masks <figureId>` for mask inspection).
        3. **Author via Python SDK**: Write long prose/tables in `./content/*.md` and wire components in `./build_study.py` using `from mby_builder import Session`, emitting `./session.json`.
        4. **Pre-flight dry-run (Full Lint + Validation)**: `{{cmd}} draft sync ./session.json --dry-run --workspace . --json` (runs strict JSON schema, cross-spec link, and full content lint checks in one pass).
        5. **Apply & live Studio sync**: `{{cmd}} draft sync ./session.json --workspace . --json` (replaces the draft's components/specs atomically while preserving workspace preferences, and animates Meloberry Studio live).
        6. **Verify & Finalize**: `{{cmd}} check --lint --workspace . --json` (strict exit-2 gate) → `{{cmd}} draft finalize --workspace . -o ./dist_web --all-themes --verify --json` (headless verify also captures `diagram-explore`/`relabel` overlay screenshots in `./dist_web/reports/overlays/`).

        ## Terminology & Field Mapping

        | Topic | Draft `modes` / `subtype` | Python SDK (`mby_builder.py`) | Session IR `data` Field |
        | :--- | :--- | :--- | :--- |
        | `callout` | `pearl` \| `clinical` \| `warning` | `a.callout(tone=...)` | `data.tone` |
        | `table` | `stickyFirstCol`, `hideableCols` | `sticky_first_col=True`, `hideable_cols=[...]` | `data.stickyFirstCol`, `data.hideableCols` |
        | `reveal` | `showFirst` | `show_first=True` | `data.showFirst` |
        | `mcq` | `single` \| `multi` | `multi=True` | `data.isMultiCorrect` |
        | `assertion-reason` | `4opt` \| `5opt` | `scheme="4opt"|"5opt"` | `data.scheme` |
        | `diff` | `fill` \| `spot-wrong` \| `rearrange` | `mode="..."` | `data.mode` |
        | `relabel` | `reveal` \| `bank` \| `recall` | `mode="..."`, `style="..."` | `data.mode`, `data.style` |
        | `bodyFile` | External plain `.md` | `file="content/..."` | `spec.bodyFile` (`text`, `callout`, `link`, `table`, `diff`) |
        """;

    private static string RenderPythonSdkDoc(string cmd) => $$"""
        # Meloberry Python Builder SDK (`mby_builder.py`)

        `./mby_builder.py` is a zero-dependency Python 3.10+ SDK emitted into every active workspace. It enforces article/quiz scope at the Python API level, validates enums and referenced files locally, and compiles directly to canonical `./session.json` (`schemaVersion: "0.0"`).

        ## Quick Start

        ```python
        from mby_builder import Session, blank, error

        s = Session("Hemostasis & Thrombosis", description="Coagulation cascade & disorders")

        with s.article("Primary Hemostasis", id="art_hemo") as a:
            a.text(file="content/01_intro.md", id="intro")
            a.image("assets/fig1.png", caption="Platelet adhesion", id="fig_plug")
            a.callout("clinical", "vWF deficiency impairs GpIb adhesion.", title="vWD Pearl")
            a.table(file="content/01_table.md", hideable_cols=[2, 3], sticky_first_col=True)
            a.reveal([("Step 1", "Endothelial injury"), ("Step 2", "vWF binding")], show_first=True)
            a.link("vwf", "Von Willebrand factor bridges subendothelial collagen and GpIb.", title="vWF")

        with s.quiz("Hemostasis Check", id="quiz_hemo") as q:
            q.mcq(
                prompt="Which glycoprotein mediates platelet adhesion to vWF?",
                options=[("GpIb", True), ("GpIIb/IIIa", False), ("GpIa/IIa", False)],
                explanation="GpIb binds vWF; GpIIb/IIIa mediates aggregation.",
            )
            q.flashcard("Primary hemostasis product?", "Temporary platelet plug")
            q.fill_blank(f"Adhesion requires {blank('vWF', aliases=['von Willebrand factor'])}.")
            q.assertion_reason(
                assertion="Aspirin prolongs bleeding time.",
                reason="Aspirin irreversibly inhibits COX-1.",
                answer="both-explain",
            )
            q.spot_error(f"In [primary hemostasis], [GpIb] binds {error('fibrinogen', fix='vWF')}.", require_fix=True)
            q.mechanism(["Tissue factor exposure", "Factor VIIa activation", "Thrombin burst"], distractors=["Plasminogen activation"])
            q.relabel(image="assets/fig1.png", masks="assets/fig1.meta.json", mode="bank", style="blur")
            q.classify({"Intrinsic": ["Factor XII", "Factor XI"], "Extrinsic": ["Factor VII"]})
            q.match([("GpIb", "Adhesion"), ("GpIIb/IIIa", "Aggregation")], distractors=["Fibrinolysis"])
            q.numeric("Normal platelet lower bound (x10^9/L)?", answer=150, tolerance=5, tolerance_mode="percent", unit="x10^9/L")
            q.case("A 14-year-old presents with epistaxis...", title="Bleeding Vignette") \
                .add_mcq("Most likely diagnosis?", [("vWD", True), ("Hemophilia A", False)]) \
                .add_numeric("Normal bleeding time upper limit (min)?", answer=9, tolerance=10, tolerance_mode="percent", unit="min")

        s.write("session.json")
        # Or validate directly via CLI:
        # s.sync(dry_run=True, mby="{{cmd}}")
        ```

        ## Good Practices
        - Put long article prose and plain GFM pipe tables in `./content/*.md` and reference them via `file="content/..."` (`text()`, `table()`, `callout()`, `link()`, and `diff()` all emit `bodyFile`).
        - Use explicit `id=` slugs (`^[a-z0-9][a-z0-9_-]{0,31}$`) so spec IDs stay stable when reordering.
        - Prefer `masks="assets/fig.meta.json"` on `relabel()` / `diagram_explore()` instead of manually copying box coordinates. When authoring manual `boxes=`, `rect` is **normalized `0.0–1.0` image fractions `[x, y, w, h]`** (`0 <= x,y < 1`, `w,h > 0`, `x+w <= 1`, `y+h <= 1` — never pixel coordinates).
        - Note that `mby draft sync ./session.json` performs a full declarative replace of components/specs (preserving workspace preferences), and `mby draft finalize -o ./dist_web` gives a deterministic output directory.
        - Always run `{{cmd}} draft sync ./session.json --dry-run --workspace . --json` (runs full content lint) before committing.

        ## Pitfalls to Avoid
        - Do not use reserved positional IDs (`c1`, `q1`, `c2`, `q2`) as explicit `id=` values.
        - Do not pass both `masks=` and `boxes=` to `relabel()` or `diagram_explore()` — choose one.
        - Do not pass both inline `text`/`markdown` and `file=` to `text()`, `callout()`, `table()`, `link()`, or `diff()`.
        - `case()` requires at least 2 sub-questions (`.add_mcq` / `.add_numeric` / `.add_fill_blank`).
        - Always proofread PDF-extracted captions and mask labels (check `needsReview: true`) before embedding.
        """;

    private static string RenderArticleBlocksDoc() => """
        # Article Block Specifications (7 Article-Only Topics)

        These topics are valid **only** inside `article` components (`components[].kind == "article"`). Every spec has the envelope `{ "id"?: string, "topic": string, "bodyFile"?: string, "data"?: object }`.

        ## 1. `text` — Markdown + KaTeX Prose
        - **`data`**: `{ "text": string }` — OR omit `data.text` and set `"bodyFile": "content/intro.md"`.
        - **Good Practice**: Keep sections focused with `##` headings and reference hover cards via `[term](mby://card/<id>)`.

        ## 2. `image` — Validated Figure Block
        - **`data`**: `{ "imagePath": string, "caption"?: string, "alt"?: string }`.
        - **Rules**: `imagePath` must be workspace-relative and pass magic-byte verification (`.png/.jpg/.jpeg/.gif/.webp/.bmp/.svg`).

        ## 3. `callout` — High-Yield Callout Box
        - **`data`**: `{ "tone"?: "pearl"|"clinical"|"warning", "title"?: string, "text"?: string }` (supports `bodyFile` instead of `data.text`).

        ## 4. `table` — Interactive Study Table
        - **`data`**: `{ "title"?: string, "caption"?: string, "stickyFirstCol"?: bool, "hideableCols"?: int[], "headers"?: string[], "alignments"?: ("left"|"center"|"right")[], "rows"?: string[][], "footnote"?: string }`.
        - **`bodyFile`**: Optional plain GFM pipe table `.md` file (mutually exclusive with inline `headers`/`rows`).
        - **Pitfall**: Every row must match `headers.length`, and `hideableCols` uses 1-based column indices (`1..headers.length`).

        ## 5. `diagram-explore` — Interactive Annotated Diagram
        - **`data`**: `{ "imagePath": string, "title"?: string, "caption"?: string, "alt"?: string, "masksPath"?: string, "hotspots": [{ "label": string, "note": string, "rect"?: [x, y, w, h] }] }`.
        - **Coordinate Contract**: When `masksPath` is omitted, every hotspot requires `rect: [x, y, w, h]` in **normalized `0.0–1.0` image fractions** (`0 <= x, y < 1`, `w, h > 0`, `x + w <= 1`, `y + h <= 1`), NOT pixel coordinates.

        ## 6. `reveal` — Step-by-Step Progressive Disclosure
        - **`data`**: `{ "title"?: string, "showFirst"?: bool, "steps": [{ "heading": string, "body": string }] }`.

        ## 7. `link` — Hover Definition Card
        - **`data`**: `{ "id": string, "title"?: string, "text"?: string, "imagePath"?: string }` (supports `bodyFile` instead of `data.text`).
        - **Usage**: Reference from article text using `[display text](mby://card/<id>)` (forward references to cards defined later in the session are supported).
        """;

    private static string RenderQuizQuestionsDoc() => """
        # Quiz Question Specifications (12 Quiz-Only Topics)

        These topics are valid **only** inside `quiz` components (`components[].kind == "quiz"`). Every spec has the envelope `{ "id"?: string, "topic": string, "bodyFile"?: string, "layoutOverrides"?: Record<string,string>, "data": object }`.

        ## 1. `mcq` — Multiple Choice
        - **`data`**: `{ "text": string, "imagePath"?: string, "isMultiCorrect"?: bool, "maxOptions"?: 2..26, "options": [{ "text"?: string, "imagePath"?: string, "isCorrect": bool }], "explanation"?: string }`.
        - **Rules**: 2..26 options; at least 1 `isCorrect: true` (and `isMultiCorrect: true` when >1 option is correct).

        ## 2. `flashcard` — Two-Sided Active Recall
        - **`data`**: `{ "front": { "text"?: string, "imagePath"?: string, "position"?: "belowImage"|"aboveImage" }, "back": { ... } }`.

        ## 3. `fill-blank` — Cloze / Fill in the Blank
        - **`data`**: `{ "text": string, "fuzzy"?: bool, "caseSensitive"?: bool, "placeholder"?: string, "explanation"?: string }`.
        - **Inline Syntax**: Mark blanks with `{{primary | alias1 | alias2}}`.

        ## 4. `assertion-reason` — Assertion-Reason
        - **`data`**: `{ "assertion": string, "reason": string, "answer": "both-explain"|"both-no-explain"|"a-true-r-false"|"a-false-r-true"|"both-false", "scheme"?: "4opt"|"5opt", "explanation"?: string }`.

        ## 5. `spot-error` — Error Identification
        - **`data`**: `{ "text": string, "imagePath"?: string, "requireFix"?: bool, "allowNoError"?: bool, "noError"?: bool, "explanation"?: string }`.
        - **Inline Syntax**: Must contain `>=2` `[span]` tokens; mark faults as `[~~wrong~~ -> correction | alias]`.

        ## 6. `diff` — Differentiation Table
        - **`data`**: `{ "mode": "fill"|"spot-wrong"|"rearrange", "title"?: string, "bank"?: bool, "fuzzy"?: bool, "caseSensitive"?: bool, "allowNoError"?: bool, "placeholder"?: string, "headers"?: string[], "alignments"?: string[], "rows"?: string[][], "explanation"?: string }`.
        - **`bodyFile`**: Optional plain GFM pipe table `.md` file (mutually exclusive with inline `headers`/`rows`).

        ## 7. `mechanism` — Pathway / Sequence Ordering
        - **`data`**: `{ "title"?: string, "steps": [{ "orderGroup"?: int, "text": string, "isDistractor"?: bool }], "explanation"?: string }`.
        - **Rules**: Equal `orderGroup` values denote parallel/commutative steps; `isDistractor: true` marks decoys.

        ## 8. `relabel` — Interactive Diagram Relabeling
        - **`data`**: `{ "imagePath": string, "prompt"?: string, "mode"?: "reveal"|"bank"|"recall", "style"?: "solid"|"blur"|"pixelate"|"whiteout", "masksPath"?: string, "include"?: string[], "boxes"?: [{ "label": string, "aliases"?: string[], "rect": [x, y, w, h] }], "distractors"?: string[], "fuzzy"?: bool, "caseSensitive"?: bool, "explanation"?: string }`.
        - **Coordinate Contract**: `rect: [x, y, w, h]` uses **normalized `0.0–1.0` image fractions**, NOT pixel coordinates. `masksPath` and `boxes` are mutually exclusive.

        ## 9. `case` — Clinical / STEM Case Vignette
        - **`data`**: `{ "title"?: string, "stem": string, "imagePath"?: string, "caption"?: string, "questions": [{ "topic": string, "data": object }], "explanation"?: string }`.
        - **Rules**: Requires `>=2` non-case sub-questions.

        ## 10. `classify` — Bucket Classification
        - **`data`**: `{ "title"?: string, "buckets": string[], "items": [{ "bucket": string, "text": string }], "explanation"?: string }`.

        ## 11. `match` — Term Matching
        - **`data`**: `{ "title"?: string, "pairs": [{ "left": string, "right": string }], "distractors"?: string[], "explanation"?: string }`.

        ## 12. `numeric` — Numeric Calculation
        - **`data`**: `{ "prompt": string, "answer": number, "tolerance"?: number, "toleranceMode"?: "absolute"|"percent", "unit"?: string, "placeholder"?: string, "imagePath"?: string, "explanation"?: string }`.
        """;
}
