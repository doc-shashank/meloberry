using System.Text;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.AgentBridge;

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

    private const string EmbeddedSdkResourceName = "Meloberry.Domain.AgentBridge.Resources.mby_builder.py";

    public static string LoadPythonBuilderSdk()
    {
        var asm = typeof(WorkspaceDocsRenderer).Assembly;
        using var stream = asm.GetManifestResourceStream(EmbeddedSdkResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{EmbeddedSdkResourceName}' was not found.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public static IReadOnlyDictionary<string, string> RenderAll(string cliPrefix = "mby")
    {
        var cmd = string.IsNullOrWhiteSpace(cliPrefix) ? "mby" : cliPrefix.Trim();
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

        Use this documentation bundle alongside `./mby_builder.py` to author Meloberry study sessions cleanly without guessing syntax or topic scopes.

        ## Documentation Map

        - **[Python Builder SDK (`./docs/python-sdk.md`)](./python-sdk.md)** — Recommended authoring workflow using `./mby_builder.py` (enforces scope & enums in Python, compiles to `session.yaml` + `generated-specs/*.md`).
        - **[Article Blocks (`./docs/article-blocks.md`)](./article-blocks.md)** — Exhaustive reference for all 7 article-only block specs.
        - **[Quiz Questions (`./docs/quiz-questions.md`)](./quiz-questions.md)** — Exhaustive reference for all 12 quiz-only question specs.

        ## Topic Scope Matrix (Strict)

        | Component Kind | Allowed Topics |
        | :--- | :--- |
        | **`article`** (7 blocks) | `text`, `image`, `callout`, `table`, `diagram-explore`, `reveal`, `link` |
        | **`quiz`** (12 questions) | `mcq`, `flashcard`, `fill-blank`, `assertion-reason`, `spot-error`, `diff`, `mechanism`, `relabel`, `case`, `classify`, `match`, `numeric` |

        ## End-to-End Authoring Workflow

        1. **Inspect draft / presets**: `{{cmd}} draft get --workspace . --json` (or `{{cmd}} preset list --json` for starter scaffolds).
        2. **Extract PDF figures (if needed)**: `{{cmd}} pdf index <pdf> --workspace . --json` → `{{cmd}} pdf extract <pdf> "Figure X.Y" --workspace . --json` (omit `--include-caption` to keep caption as metadata only; add `--obfuscate-labels --emit-boxes-yaml [--for relabel|diagram-explore]` for diagram specs; run `{{cmd}} pdf masks <figureId>` for mask inspection).
        3. **Author via Python SDK**: Write prose in `./content/*.md` and wire components in `./build_study.py` using `from mby_builder import Session`.
        4. **Pre-flight dry-run (Full Lint + Validation)**: `{{cmd}} draft sync ./session.yaml --dry-run --workspace . --json` (runs structural, schema, cross-spec link, and full content lint checks in one pass).
        5. **Apply & live Studio sync**: `{{cmd}} draft sync ./session.yaml --workspace . --json` (replaces the draft's components/specs atomically while preserving workspace preferences, and animates Meloberry Studio live).
        6. **Verify & Finalize**: `{{cmd}} check --lint --workspace . --json` → `{{cmd}} draft finalize --workspace . -o ./dist_web --all-themes --verify --json` (headless verify also captures `diagram-explore`/`relabel` overlay screenshots in `./dist_web/reports/overlays/`).

        ## Terminology & Subtype / Attribute Mapping

        | Topic | Draft `modes` / `subtype` | Python SDK (`mby_builder.py`) | Rendered Fence Attr |
        | :--- | :--- | :--- | :--- |
        | `callout` | `pearl` \| `clinical` \| `warning` | `a.callout(tone=...)` | `tone="..."` |
        | `table` | `stickyFirstCol`, `hideableCols` | `sticky_first_col=True`, `hideable_cols=[...]` | `stickyFirstCol=true hideableCols="..."` |
        | `reveal` | `showFirst` | `show_first=True` | `showFirst=true` |
        | `mcq` | `single` \| `multi` | `multi=True` | `multi=true` |
        | `assertion-reason` | `4opt` \| `5opt` | `scheme="4opt"|"5opt"` | `scheme="..."` |
        | `diff` | `fill` \| `spot-wrong` \| `rearrange` | `mode="..."` | `mode="..."` |
        | `relabel` | `reveal` \| `bank` \| `recall` | `mode="..."`, `style="..."` | `mode="..." style="..."` |
        | JSON / `mby spec` | `ref` / `imagePath` / `hotspots` | `id=` / `image=` / `boxes=` | `id=` / `image=` / `boxes:` |
        """;

    private static string RenderPythonSdkDoc(string cmd) => $$"""
        # Meloberry Python Builder SDK (`mby_builder.py`)

        `./mby_builder.py` is a zero-dependency Python 3.10+ SDK emitted into every active workspace. It enforces article/quiz scope at the Python API level, validates enums and referenced files locally, and compiles to `./session.yaml` + `./generated-specs/*.md`.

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
            q.relabel(image="assets/fig1.png", masks="assets/fig1.masks.json", mode="bank", style="blur")
            q.classify({"Intrinsic": ["Factor XII", "Factor XI"], "Extrinsic": ["Factor VII"]})
            q.match([("GpIb", "Adhesion"), ("GpIIb/IIIa", "Aggregation")], distractors=["Fibrinolysis"])
            q.numeric("Normal platelet lower bound (x10^9/L)?", answer=150, tolerance="5%", unit="x10^9/L")
            q.case("A 14-year-old presents with epistaxis...", title="Bleeding Vignette") \
                .add_mcq("Most likely diagnosis?", [("vWD", True), ("Hemophilia A", False)]) \
                .add_numeric("Normal bleeding time upper limit (min)?", answer=9, tolerance="10%", unit="min")

        s.write("session.yaml")
        # Or validate directly via CLI:
        # s.sync(dry_run=True, mby="{{cmd}}")
        ```

        ## Good Practices
        - Put long article prose and pipe tables in `./content/*.md` and reference them via `file="content/..."` (`text()`, `table()`, `callout()`, and `link()` all support `file=`).
        - Use explicit `id=` slugs (`^[a-z0-9][a-z0-9_-]{0,31}$`) so spec IDs never shift when reordering (and whenever targeting preconfigured preset IDs).
        - Prefer `masks="assets/fig.masks.json"` on `relabel()` / `diagram_explore()` instead of manually copying box coordinates. When authoring manual `boxes=`, `rect` is **normalized `0.0–1.0` image fractions `[x, y, w, h]`** (`0 <= x,y < 1`, `w,h > 0`, `x+w <= 1`, `y+h <= 1` — never pixel coordinates).
        - Note that `mby draft sync ./session.yaml` performs a full declarative replace of components/specs (preserving workspace preferences), and `mby draft finalize -o ./dist_web` gives a deterministic output directory.
        - Always run `{{cmd}} draft sync ./session.yaml --dry-run --workspace . --json` (runs full content lint) before committing.

        ## Pitfalls to Avoid
        - Do not use reserved positional IDs (`c1`, `q1`, `c2`, `q2`) as explicit `id=` values.
        - Do not pass both `masks=` and `boxes=` to `relabel()` or `diagram_explore()` — choose one.
        - Do not pass both inline `text`/`markdown` and `file=` to `text()`, `callout()`, `table()`, or `link()`.
        - `case()` requires at least 2 sub-questions (`.add_mcq` / `.add_numeric` / `.add_fill_blank`).
        - Always proofread PDF-extracted captions and mask labels (check `needsReview: true`) before embedding.
        """;

    private static string RenderArticleBlocksDoc() => """
        # Article Block Specifications (7 Article-Only Topics)

        These topics are valid **only** inside `article` components.

        ## 1. `text` — Markdown + KaTeX Prose
        - **Syntax**: Plain Markdown with `$inline$` or `$$block$$` KaTeX. No outer fence needed.
        - **Good Practice**: Keep sections focused with `##` headings and reference hover cards via `[term](mby://card/<id>)`.

        ## 2. `image` — Validated Figure Block
        - **SDK / Manifest Syntax**: `a.image("assets/fig.png", caption="...", alt="...")` emits a structured YAML entry (`image:`, `caption:`, `alt:`) in `session.yaml` (not a `:::image` fence). Standalone Markdown files also accept `![Alt text](assets/fig.png "Optional caption")`.
        - **Rules**: Path must be workspace-relative and pass magic-byte verification (`.png/.jpg/.jpeg/.gif/.webp/.bmp/.svg`).

        ## 3. `callout` — High-Yield Callout Box
        - **Subtypes (`tone`)**: `pearl` (default), `clinical`, `warning`.
        - **Syntax**: `:::callout{tone="clinical" title="Clinical Note"}\nBody...\n:::`

        ## 4. `table` — Interactive Study Table
        - **Attrs**: `title`, `stickyFirstCol=true`, `hideableCols="2,3"` (1-based column indices).
        - **Sub-section**: Optional inline `:::footnote` divider before the single closing `:::`.
        - **Pitfall**: Every row must have the same column count as the header, and `hideableCols` indices must be within `1..columnCount`.

        ## 5. `diagram-explore` — Interactive Annotated Diagram
        - **Attrs**: `image="assets/fig.png"` (required), `masks="assets/fig.masks.json"` (optional), `title`, `caption`, `alt`.
        - **Body**: Either inline `boxes:` YAML (`label`, `rect: [x, y, w, h]`, `note` — all required) OR `masks=` + `- Label: Annotation Markdown` (cannot combine `masks=` and `boxes:`).
        - **Coordinate Contract**: `rect: [x, y, w, h]` values **must be normalized `0.0–1.0` image fractions** (`0 <= x, y < 1`, `w, h > 0`, `x + w <= 1`, `y + h <= 1`), NOT pixel coordinates.

        ## 6. `reveal` — Step-by-Step Progressive Disclosure
        - **Attrs**: `title`, `showFirst=true|false`.
        - **Body**: Separate progressive steps with `> Step Heading` lines.

        ## 7. `link` — Hover Definition Card
        - **Attrs**: `id="slug"` (required), `title`, `image="assets/fig.png"`.
        - **Usage**: Reference from article text using `[display text](mby://card/slug)` (forward references to cards defined later in the session are supported).
        """;

    private static string RenderQuizQuestionsDoc() => """
        # Quiz Question Specifications (12 Quiz-Only Topics)

        These topics are valid **only** inside `quiz` components. All question directives support an optional inline `:::explanation` divider closed once by a single trailing `:::`.

        ## 1. `mcq` — Multiple Choice
        - **Attrs**: `multi=true|false`, `maxOptions=2..26`, `image="assets/fig.png"`.
        - **Body**: Stem followed by 2..26 `- [x]` / `- [ ]` options (at least 1 `- [x]`).
        - **Pitfall**: Never use `> Explanation:` inside `:::mcq` — always use `:::explanation`.

        ## 2. `flashcard` — Two-Sided Active Recall
        - **Attrs**: `frontPosition="belowImage"|"aboveImage"`.
        - **Body**: Inline `:::front` and `:::back` dividers (each non-empty text or image), closed once by `:::`.

        ## 3. `fill-blank` — Cloze / Fill in the Blank
        - **Attrs**: `fuzzy=true|false`, `caseSensitive=true|false`, `placeholder="..."`.
        - **Body**: Mark blanks with `{{primary | alias1 | alias2}}`.

        ## 4. `assertion-reason` — Assertion-Reason
        - **Attrs**: `answer` (required: `both-explain` | `both-no-explain` | `a-true-r-false` | `a-false-r-true` | `both-false`), `scheme="4opt"|"5opt"` (defaults to `5opt` for `both-false`, else `4opt`).
        - **Body**: `A: ...` and `R: ...` lines.

        ## 5. `spot-error` — Error Identification
        - **Attrs**: `requireFix=true|false`, `allowNoError=true|false`, `noError=true|false`, `image`.
        - **Body**: Must contain `>=2` `[span]` tokens; mark errors as `[~~wrong~~ -> correction]`.

        ## 6. `diff` — Differentiation Table
        - **Attrs**: `mode="fill"|"spot-wrong"|"rearrange"` (required), `title`, `bank=true|false`, `fuzzy=true|false`, `allowNoError=true|false`.
        - **Body**: Markdown pipe table with `{{answer}}` (fill) or `~~wrong~~ -> fix` (spot-wrong).

        ## 7. `mechanism` — Pathway / Sequence Ordering
        - **Attrs**: `title`.
        - **Body**: Numbered steps (`1.`, `2a.`, `2b.` for parallel steps) and optional `! Distractor` lines.

        ## 8. `relabel` — Interactive Diagram Relabeling
        - **Attrs**: `image="assets/fig.png"` (required), `masks="assets/fig.masks.json"` (optional), `mode="reveal"|"bank"|"recall"`, `style="solid"|"blur"|"pixelate"|"whiteout"`, `fuzzy`, `caseSensitive`.
        - **Body**: `prompt:`, optional `include:` (only with `masks=`), optional `distractors:`, or inline `boxes:` YAML (`label`, `rect: [x, y, w, h]` — cannot combine `masks=` and `boxes:`).
        - **Coordinate Contract**: `rect: [x, y, w, h]` values **must be normalized `0.0–1.0` image fractions** (`0 <= x, y < 1`, `w, h > 0`, `x + w <= 1`, `y + h <= 1`), NOT pixel coordinates.

        ## 9. `case` — Clinical / STEM Case Vignette
        - **Attrs**: `title`, `caption`.
        - **Body**: Shared vignette stem + optional `![img](assets/fig.png)` + **at least 2** 4-colon nested sub-questions (`::::mcq` ... `::::`, `::::numeric` ... `::::`, `::::fill-blank` ... `::::`).

        ## 10. `classify` — Bucket Classification
        - **Attrs**: `title`.
        - **Body**: `[Bucket Name]` headings followed by `- Item` bullets (`>=2` buckets).

        ## 11. `match` — Term Matching
        - **Attrs**: `title`.
        - **Body**: `- Left :: Right` pairs (`>=2`) and optional `! Distractor` lines.

        ## 12. `numeric` — Numeric Calculation
        - **Attrs**: `answer=<number>` (required), `tolerance="5%"|"0.5"`, `unit="..."`, `placeholder`, `image`.
        - **Body**: Question prompt.
        """;
}
