using System.Text;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.AgentBridge;

public sealed record AgentsMdTopicSchema(
    string Topic,
    string Category,
    string DisplayName,
    string Summary,
    string Command,
    string CompactSignature,
    IReadOnlyList<TopicFieldSpec> Fields,
    string? ExampleJson = null,
    string? MarkdownHint = null,
    string? MarkdownStarter = null);

public sealed record AgentsMdRenderInput(
    string ExecutableName,
    string Version,
    string? WorkspacePath,
    string AuthoringFormat,
    IReadOnlyList<AgentsMdTopicSchema> SelectedSchemas,
    IReadOnlyList<string>? ExtraSections = null);

public static class AgentsMdRenderer
{
    private const string Cmd = "mby";

    public static string Render(AgentsMdRenderInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var sb = new StringBuilder();
        sb.AppendLine("# AGENTS.md — Meloberry Workspace Contract");
        sb.AppendLine();
        sb.AppendLine($"Generated natively by **{input.ExecutableName} v{input.Version}**. Read the exported specification docs in `./docs/` and author study sessions using `./mby_builder.py` -> `./session.yaml`.");
        sb.AppendLine();

        AppendToolsetSection(sb, input, Cmd);
        AppendContractSection(sb, Cmd);
        AppendWorkflowSection(sb, input, Cmd);
        AppendDocsIndexSection(sb, Cmd);

        if (input.ExtraSections is { Count: > 0 })
        {
            foreach (var extra in input.ExtraSections.Where(s => !string.IsNullOrWhiteSpace(s)))
            {
                sb.AppendLine(extra.TrimEnd());
                sb.AppendLine();
            }
        }

        return sb.ToString().TrimEnd() + "\n";
    }

    private static void AppendToolsetSection(StringBuilder sb, AgentsMdRenderInput input, string cmd)
    {
        sb.AppendLine("## 1. Workspace & Toolset");
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(input.WorkspacePath))
        {
            sb.AppendLine($"- **Workspace Root**: `{input.WorkspacePath}`");
        }

        sb.AppendLine($"- **CLI Command**: `{cmd}` (12-verb streamlined CLI; always pass `--json` or set `MBY_AGENT=1`)");
        sb.AppendLine($"- **Python Builder SDK**: `./{WorkspaceDocsRenderer.BuilderSdkFileName}` (zero-dependency Python 3.10+ SDK)");
        sb.AppendLine($"- **Reference Docs**: `./{WorkspaceDocsRenderer.IndexDocPath}`, `./{WorkspaceDocsRenderer.PythonSdkDocPath}`, `./{WorkspaceDocsRenderer.ArticleBlocksDocPath}`, `./{WorkspaceDocsRenderer.QuizQuestionsDocPath}`");
        sb.AppendLine();
    }

    private static void AppendContractSection(StringBuilder sb, string cmd)
    {
        sb.AppendLine("## 2. Execution Contract & Authoring Rules");
        sb.AppendLine();
        sb.AppendLine("- **Exit Codes**: `0` Ok, `1` IO/Error, `2` Lint/Validation, `3` NotFound, `4` Conflict, `5` Unauthorized.");
        sb.AppendLine("- **Strict Topic Scope**:");
        sb.AppendLine("  - **Article blocks (7)**: `text`, `image`, `callout`, `table`, `diagram-explore`, `reveal`, `link`.");
        sb.AppendLine("  - **Quiz questions (12)**: `mcq`, `flashcard`, `fill-blank`, `assertion-reason`, `spot-error`, `diff`, `mechanism`, `relabel`, `case`, `classify`, `match`, `numeric`.");
        sb.AppendLine("- **Curriculum Design**: Presets (`" + cmd + " preset list --json`) provide structural starters, not full textbook arcs. For large source material, outline your pedagogical modules (paired articles + quizzes) before authoring specs.");
        sb.AppendLine("- **PDF Ligature & OCR Proofreading**: PDF-extracted captions and mask labels may contain font-ligature or OCR glitches (e.g., `fbrin` -> `fibrin`, `fow` -> `flow`). Always proofread and clean extracted text before embedding.");
        sb.AppendLine("- **Assets**: All `image` / `masks` paths must be workspace-relative (`assets/...`) and pass magic-byte verification (`.png/.jpg/.jpeg/.gif/.webp/.bmp/.svg`).");
        sb.AppendLine("- **Never block on servers**: pass `--no-wait` on `build --preview` or `layout edit`.");
        sb.AppendLine();
    }

    private static void AppendWorkflowSection(StringBuilder sb, AgentsMdRenderInput input, string cmd)
    {
        sb.AppendLine("## 3. Canonical Authoring & Sync Workflow");
        sb.AppendLine();
        sb.AppendLine($"- **Target Container**: {FormatContainerLabel()}");
        sb.AppendLine($"- **Refresh Docs / SDK (if missing)**: `{cmd} prime --workspace . --json`");
        sb.AppendLine($"- **Author via Python SDK**: Write long prose/tables in `./content/*.md`, wire components & questions in `./build_study.py` using `from mby_builder import Session`, and run `python build_study.py` to emit `./session.yaml` + `./generated-specs/*.md`.");
        sb.AppendLine($"- **Pre-Flight Dry-Run (All Errors at Once)**: `{cmd} draft sync ./session.yaml --dry-run --workspace . --json`");
        sb.AppendLine($"- **Apply & Live Studio Sync**: `{cmd} draft sync ./session.yaml --workspace . --json`");
        sb.AppendLine($"- **Readiness & Finalize**: `{cmd} check --readiness --workspace . --json` -> `{cmd} draft finalize --workspace . --all-themes --verify --json`");
        sb.AppendLine($"- **Headless QA**: `{cmd} analyze ./dist_web --headless --json`");
        sb.AppendLine();
    }

    private static void AppendDocsIndexSection(StringBuilder sb, string cmd)
    {
        sb.AppendLine("## 4. Exported Specification Documentation");
        sb.AppendLine();
        sb.AppendLine($"Full definitions, subtypes, enums, good practices, and pitfalls are exported into `./docs/`:");
        sb.AppendLine($"- [`./{WorkspaceDocsRenderer.IndexDocPath}`](./{WorkspaceDocsRenderer.IndexDocPath}) — Scope matrix & workflow overview");
        sb.AppendLine($"- [`./{WorkspaceDocsRenderer.PythonSdkDocPath}`](./{WorkspaceDocsRenderer.PythonSdkDocPath}) — Complete `mby_builder.py` Python SDK API & examples");
        sb.AppendLine($"- [`./{WorkspaceDocsRenderer.ArticleBlocksDocPath}`](./{WorkspaceDocsRenderer.ArticleBlocksDocPath}) — Exhaustive reference for all 7 article blocks");
        sb.AppendLine($"- [`./{WorkspaceDocsRenderer.QuizQuestionsDocPath}`](./{WorkspaceDocsRenderer.QuizQuestionsDocPath}) — Exhaustive reference for all 12 quiz questions");
        sb.AppendLine($"- Quick terminal lookup: `{cmd} spec <topic>`");
        sb.AppendLine();
    }

    private static string FormatContainerLabel() =>
        DraftDisplayLabels.FormatSessionLabel(includeStudySubtitle: true);

    private static string NormalizeAuthoringFormat(string? authoringFormat)
    {
        return (authoringFormat ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "singlemarkdown" => "singleMarkdown",
            "json" => "json",
            _ => "markdownDirectory"
        };
    }

    private static string FormatAuthoringLabel(string? authoringFormat) => NormalizeAuthoringFormat(authoringFormat) switch
    {
        "singleMarkdown" => DraftDisplayLabels.FormatAuthoringLabel(DraftAuthoringFormat.SingleMarkdown, includePaths: true),
        "json" => DraftDisplayLabels.FormatAuthoringLabel(DraftAuthoringFormat.Json, includePaths: true),
        _ => DraftDisplayLabels.FormatAuthoringLabel(DraftAuthoringFormat.MarkdownDirectory, includePaths: true)
    };

    public static string BuildLiveCliWorkflowSection(
        bool includeMelomg = true,
        bool melomgRuntimeReady = true)
    {
        var pdfLines = includeMelomg
            ? $"""
              - **PDF Figure Extraction (`{Cmd} pdf`)**:
                - `{Cmd} pdf status --json`
                -{(melomgRuntimeReady ? "" : $" `{Cmd} pdf install` *(run once before indexing/extracting)*\n  -")} `{Cmd} pdf index <pdf> --workspace . --json`
                - `{Cmd} pdf extract <pdf|docId> [selectors...] --workspace . --json`
                - `{Cmd} pdf masks <figureId> --json`
              """
            : "- **PDF Figure Extraction**: `melomg` is not installed in this environment; reference images directly from `./assets/` or ask the user to extract figures in Meloberry Studio.";

        return $$"""
        ## 5. Live CLI & Workspace Sync Workflow

        - **Primary CLI (`{{Cmd}}`)** (CWD/workspace-scoped):
          - `{{Cmd}} draft get --workspace . --json`
          - `{{Cmd}} draft sync ./session.yaml --dry-run --workspace . --json`
          - `{{Cmd}} draft sync ./session.yaml --workspace . --json`
          - `{{Cmd}} check --readiness --workspace . --json`
          - `{{Cmd}} draft finalize --workspace . --all-themes --verify --json`
        - **Live Studio Sync**: `{{Cmd}} draft` and `{{Cmd}} pdf extract` append structured events to `.meloberry/events.jsonl` by default (opt out with `--no-signal` or `MBY_SIGNAL=0`). Meloberry Studio tails new events and `./assets/` changes live.
        {{pdfLines}}
        """;
    }

    public static string BuildEditingExistingPackageSection(string sourcePackagePath) =>
        $$"""
        ## 6. Editing Existing `.mbypkg` Package

        - **Source Package**: `{{sourcePackagePath}}`
        - This workspace was unpacked from an existing `.mbypkg` archive into `.meloberry/draft.json` and `./assets/`.
        - Inspect and edit the draft using `{{Cmd}} draft get --workspace . --json` and `{{Cmd}} draft sync ./session.yaml --workspace . --json` (or `{{Cmd}} draft comp` / `{{Cmd}} draft spec`).
        - **Re-export & overwrite the original `.mbypkg`**:
          - `{{Cmd}} draft finalize --workspace . --export-target mbypkg --package-out "{{sourcePackagePath}}" --include-layout --json`
        - **Export to a new `.mbypkg` + WebApp** (without overwriting the original):
          - `{{Cmd}} draft finalize --workspace . --export-target both --all-themes --include-layout --json`
        """;
}
