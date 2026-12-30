using System.Text;
using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs;

namespace Meloberry.Application.AgentBridge;

/// <summary>
/// Generates the workspace documentation bundle (<c>docs/INDEX.md</c>, <c>docs/python-sdk.md</c>,
/// <c>docs/article-blocks.md</c>, <c>docs/quiz-questions.md</c>) from <see cref="IContentSpecRegistry"/>
/// and loads the embedded <c>mby_builder.py</c> SDK.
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

    public static IReadOnlyDictionary<string, string> RenderAll(IContentSpecRegistry specRegistry)
    {
        ArgumentNullException.ThrowIfNull(specRegistry);
        const string cmd = "mby";

        var blocks = specRegistry.All
            .Where(m => string.Equals(m.Category, "block", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var questions = specRegistry.All
            .Where(m => string.Equals(m.Category, "question", StringComparison.OrdinalIgnoreCase))
            .ToList();

        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [BuilderSdkFileName] = LoadPythonBuilderSdk(),
            [IndexDocPath] = RenderIndexDoc(cmd, blocks, questions),
            [PythonSdkDocPath] = RenderPythonSdkDoc(cmd, specRegistry),
            [ArticleBlocksDocPath] = RenderSpecCatalogDoc(
                title: $"Article Block Specifications ({blocks.Count} Topics)",
                intro: "These blocks are valid inside `article` and `caseStudy` components (`components[].kind` is `\"article\"` or `\"caseStudy\"`). Every spec uses the envelope `{ \"id\"?: string, \"topic\": string, \"bodyFile\"?: string, \"data\"?: object }`.",
                modules: blocks),
            [QuizQuestionsDocPath] = RenderSpecCatalogDoc(
                title: $"Quiz Question Specifications ({questions.Count} Topics)",
                intro: "These questions are valid inside `quiz` and `caseStudy` components (`components[].kind` is `\"quiz\"` or `\"caseStudy\"`). Every spec uses the envelope `{ \"id\"?: string, \"topic\": string, \"bodyFile\"?: string, \"layoutOverrides\"?: Record<string,string>, \"data\": object }`.",
                modules: questions)
        };
    }

    private static string RenderIndexDoc(
        string cmd,
        IReadOnlyList<IContentSpecModule> blocks,
        IReadOnlyList<IContentSpecModule> questions)
    {
        var blockList = string.Join(", ", blocks.Select(m => $"`{m.Topic}`"));
        var questionList = string.Join(", ", questions.Select(m => $"`{m.Topic}`"));
        var bodyFileTopics = blocks.Concat(questions)
            .Where(m => ContentTopicCatalog.SupportsBodyFile(m.Topic))
            .Select(m => $"`{m.Topic}`")
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine("# Meloberry Specification Documentation Index");
        sb.AppendLine();
        sb.AppendLine("Use this documentation bundle alongside `./mby_builder.py` to author Meloberry study sessions (`./session.json`).");
        sb.AppendLine();
        sb.AppendLine("## Documentation Map");
        sb.AppendLine();
        sb.AppendLine("- **[Python Builder SDK (`./docs/python-sdk.md`)](./python-sdk.md)** — Recommended authoring workflow using `./mby_builder.py` (enforces scope, enums, and normalized rects in Python; emits `./session.json`).");
        sb.AppendLine($"- **[Article Blocks (`./docs/article-blocks.md`)](./article-blocks.md)** — Generated JSON `data` reference for all {blocks.Count} article block specs.");
        sb.AppendLine($"- **[Quiz Questions (`./docs/quiz-questions.md`)](./quiz-questions.md)** — Generated JSON `data` reference for all {questions.Count} quiz question specs.");
        sb.AppendLine($"- **Machine-Readable JSON Schema**: Run `{cmd} spec --schema --json` for the session JSON Schema.");
        sb.AppendLine();
        sb.AppendLine("## Topic Scope Matrix (Strict)");
        sb.AppendLine();
        sb.AppendLine("| Component Kind | Allowed Topics |");
        sb.AppendLine("| :--- | :--- |");
        sb.AppendLine($"| **`article`** ({blocks.Count} blocks) | {blockList} |");
        sb.AppendLine($"| **`quiz`** ({questions.Count} questions) | {questionList} |");
        sb.AppendLine($"| **`caseStudy`** (vignette + questions) | All {blocks.Count} article blocks + all {questions.Count} quiz questions |");
        sb.AppendLine();
        sb.AppendLine("## End-to-End Authoring Workflow");
        sb.AppendLine();
        sb.AppendLine($"1. **Inspect sessions / presets**: `{cmd} session list --json` (or `{cmd} session info --json` inside a checked-out workbench) and `{cmd} preset list --json` for starter blueprints.");
        sb.AppendLine($"2. **Unpack or extract PDF sources (if needed)**: Run `{cmd} pdf unpack <pdf> --workspace . --pattern sections --json` to extract section Markdown and figure images (returns a manifest of output paths). For targeted figures or pages, run `{cmd} pdf extract <pdf> \"Figure X.Y\" --workspace . --json` (add `--emit-boxes-json --for relabel` for interactive diagram specs) or `{cmd} pdf render <pdf> --pages 1-3 --json`.");
        sb.AppendLine($"3. **Author via Python SDK**: Write long prose/tables in `./content/*.md` and wire components in `./build_study.py` using `from mby_builder import Session`, emitting `./session.json`.");
        sb.AppendLine($"4. **Validate (`check`)**: `{cmd} check ./session.json --json` (strict exit-2 gate validating schema, cross-item links, and content rules).");
        sb.AppendLine($"5. **Save (`session save`)**: `{cmd} session save ./session.json --json` (saves the session, updating the target session in place when `--session <id>` or a linked workbench is present).");
        sb.AppendLine($"6. **Build & Package**: `{cmd} build <sessionId> -o ./dist_web --all-themes --verify --json` (compiles the WebApp and runs automated verification) and `{cmd} pkg export <sessionId> -o ./study.mbypkg --include-layout --json`.");
        sb.AppendLine();
        sb.AppendLine("## Modes & External Content Mapping");
        sb.AppendLine();
        sb.AppendLine("| Topic | Mode / Option Group | Values |");
        sb.AppendLine("| :--- | :--- | :--- |");
        foreach (var module in blocks.Concat(questions))
        {
            foreach (var grp in module.ModeGroups)
            {
                var values = string.Join(" \\| ", grp.Options.Select(o => $"`{o.Key}`"));
                sb.AppendLine($"| `{module.Topic}` | {grp.Label} (`{grp.FieldName}`) | {values} |");
            }
        }
        sb.AppendLine($"| `bodyFile` | External plain `.md` (`file=` in SDK) | {string.Join(", ", bodyFileTopics)} |");
        return sb.ToString().TrimEnd() + "\n";
    }

    private static string RenderSpecCatalogDoc(
        string title,
        string intro,
        IReadOnlyList<IContentSpecModule> modules)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {title}");
        sb.AppendLine();
        sb.AppendLine(intro);
        sb.AppendLine();

        for (int i = 0; i < modules.Count; i++)
        {
            var module = modules[i];
            var def = module.BuildSchemaDefinition();
            var displayName = def.DisplayName ?? module.DisplayName;

            sb.AppendLine($"## {i + 1}. `{def.Topic}` — {displayName}");
            sb.AppendLine();
            sb.AppendLine(def.Summary);
            if (!string.IsNullOrWhiteSpace(module.AuthoringHint))
                sb.AppendLine($"- **Authoring Hint**: {module.AuthoringHint}");
            if (ContentTopicCatalog.SupportsBodyFile(def.Topic))
                sb.AppendLine("- **`bodyFile`**: Supported (mutually exclusive with inline body content).");
            if (module.SupportsImage)
                sb.AppendLine("- **Assets**: Accepts any workspace-relative image path (such as `assets/...` or paths returned by `mby pdf unpack` / `mby pdf extract`); only referenced images are bundled.");

            var dataFields = def.Fields
                .Where(f => !string.Equals(f.Name, "topic", StringComparison.OrdinalIgnoreCase) &&
                            (!string.Equals(f.Name, "id", StringComparison.OrdinalIgnoreCase) || string.Equals(def.Topic, "link", StringComparison.OrdinalIgnoreCase)) &&
                            !string.Equals(f.Name, "layoutOverrides", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (dataFields.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("| Field | Type | Required | Description |");
                sb.AppendLine("| :--- | :--- | :--- | :--- |");
                foreach (var field in dataFields)
                {
                    var req = field.Required ? "Yes" : "No";
                    var extra = FormatFieldConstraints(field);
                    sb.AppendLine($"| `{field.Name}` | `{field.Type}` | {req} | {EscapePipe(field.Description + extra)} |");
                }
            }

            if (!string.IsNullOrWhiteSpace(def.CompactSignature))
            {
                sb.AppendLine();
                sb.AppendLine("```text");
                sb.AppendLine(def.CompactSignature.Trim());
                sb.AppendLine("```");
            }

            sb.AppendLine();
        }

        return sb.ToString().TrimEnd() + "\n";
    }

    private static string FormatFieldConstraints(TopicFieldSpec field)
    {
        var notes = new List<string>();
        if (field.AllowedValues is { Count: > 0 })
            notes.Add($"allowed: {string.Join(", ", field.AllowedValues.Select(v => $"`{v}`"))}");
        if (field.MinValue.HasValue || field.MaxValue.HasValue)
            notes.Add($"range: {field.MinValue?.ToString() ?? "-inf"}..{field.MaxValue?.ToString() ?? "+inf"}");
        if (!string.IsNullOrWhiteSpace(field.Pattern))
            notes.Add($"pattern: `{field.Pattern}`");
        return notes.Count > 0 ? $" ({string.Join("; ", notes)})" : string.Empty;
    }

    private static string EscapePipe(string text) =>
        text.Replace("|", "\\|", StringComparison.Ordinal).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

    private static string RenderPythonSdkDoc(string cmd, IContentSpecRegistry specRegistry)
    {
        var quizMethods = specRegistry.All
            .Where(m => string.Equals(m.Category, "question", StringComparison.OrdinalIgnoreCase))
            .Select(m => $"`{m.Topic.Replace('-', '_')}`")
            .ToList();

        return $$"""
        # Meloberry Python Builder SDK (`mby_builder.py`)

        `./mby_builder.py` is a zero-dependency Python 3.10+ SDK emitted into every active workspace. It enforces article/quiz/caseStudy scope at the Python API level, validates enums and referenced files locally, and emits `./session.json`.

        ## Quick Start

        ```python
        from mby_builder import Session, blank, error

        s = Session("Hemostasis & Thrombosis", description="Coagulation cascade & disorders")

        with s.article("Primary Hemostasis", id="art_hemo") as a:
            a.text(file="content/01_intro.md", id="intro")
            a.image("assets/fig1.png", caption="Platelet adhesion", id="fig_plug")
            a.callout("clinical", "[vWF](mby://card/vwf) deficiency impairs GpIb adhesion.", title="vWD Pearl")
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

        with s.case_study("Bleeding Vignette", id="case_hemo") as cs:
            cs.text("A 14-year-old presents with mucocutaneous epistaxis and prolonged bleeding time.")
            cs.mcq("Most likely diagnosis?", [("vWD", True), ("Hemophilia A", False)])
            cs.numeric("Normal bleeding time upper limit (min)?", answer=9, tolerance=10, tolerance_mode="percent", unit="min")

        s.write("session.json")
        # Or validate / save directly via CLI:
        # s.check(mby="{{cmd}}")
        # s.save(mby="{{cmd}}")
        ```

        ## First-Class `CaseStudy` Components
        `s.case_study(...)` creates a first-class `caseStudy` component (`components[].kind == "caseStudy"`) pairing reusable article vignette blocks (`text`, `image`, `callout`, `table`, `diagram_explore`, `reveal`, `link`) with any of the {{quizMethods.Count}} quiz question specs:
        {{string.Join(", ", quizMethods)}}.

        ## Good Practices
        - Put long article prose and plain GFM pipe tables in `./content/*.md` and reference them via `file="content/..."` on supported top-level specs.
        - Use explicit `id=` slugs (`^[a-z0-9][a-z0-9_-]{0,31}$`) so spec IDs stay stable when reordering and across spaced-repetition reviews.
        - Prefer `masks="assets/fig.meta.json"` on `relabel()` / `diagram_explore()` instead of manually copying box coordinates. When authoring manual `boxes=`, `rect` is **normalized `0.0–1.0` image fractions `[x, y, w, h]`** (`0 <= x,y < 1`, `w,h > 0`, `x+w <= 1`, `y+h <= 1` — never pixel coordinates). To link multiple separate boxes into one logical slot/hotspot with a single external badge and branching leader lines, use `include=[{"label": "Stasis", "masks": ["Stasis", "(e.g., ...)"]}]` or tuple shorthand `("ABNORMAL", "BLOOD FLOW")` in `relabel()`, tuple keys `{("Stasis", "(e.g., ...)"): "Note"}` in `diagram_explore()`, or `"rects": [[...], [...]]` in manual `boxes=`.
        - Validate with `{{cmd}} check ./session.json --json` before saving, then run `{{cmd}} session save ./session.json --json` and `{{cmd}} build <sessionId> -o ./dist_web --all-themes --verify --json`.

        ## Pitfalls to Avoid
        - Do not use reserved positional IDs (`c1`, `q1`, `c2`, `q2`) as explicit `id=` values.
        - Do not pass both `masks=` and `boxes=` to `relabel()` or `diagram_explore()` — choose one.
        - Do not pass both inline `text`/`markdown` and `file=` to specs that support `bodyFile`.
        - `case_study()` requires at least 1 quiz question.
        - Check `needsReview: true` flags in extracted figure metadata and proofread labels before embedding.
        - **Hover Link Cards (`a.link`)**: Defining `a.link("vwf", ...)` creates a hover card definition that only renders when referenced inline via `[vWF](mby://card/vwf)` in prose, callouts, tables, or quizzes. Unreferenced cards emit a non-blocking `Lint.UnusedLinkCard` warning; referencing a missing `mby://card/<id>` fails validation with `Lint.MissingLinkCard` (Exit 2).
        - **Session Persistence**: `{{cmd}} session save ./session.json` updates the checked-out session in place when linked (pass `--attach-source <pdf>` to attach the source PDF). One-shot `{{cmd}} build ./session.json` is ephemeral by default (pass `--save-session` or `--session <id>` to save).

        ## Preset Blueprint Helpers
        - `s.to_preset_dict(name=..., description=...)` — Exports this session's component/spec blueprint as an `.mbypreset` v0 dict (strips all authored content).
        - `s.save_preset(name=..., mby="{{cmd}}")` — Pipes the blueprint JSON via stdin into `{{cmd}} preset import - --json` (strictly validated).
        - `Session.apply_preset(preset_id_or_file, session_id=..., comp=..., is_file=False, force=False, mby="{{cmd}}")` — Applies a library preset ID or `.mbypreset` file. **WARNING (DESTRUCTIVE):** Replaces all existing components, blocks, questions, and link cards in scope with empty starter placeholders. Overwriting authored content requires `force=True` and may lead to unintended outcomes.
        """;
    }
}
