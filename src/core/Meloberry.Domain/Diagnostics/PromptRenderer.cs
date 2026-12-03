using System.Text;
using System.Text.RegularExpressions;
using Meloberry.Domain.Common;
using Meloberry.Domain.Drafts;
using Meloberry.Domain.Scaffolding;

namespace Meloberry.Domain.Diagnostics;

public sealed record PromptRenderInput(
    WorkspaceDraftSnapshot Draft,
    DraftReadinessReport Readiness,
    string CliPrefix = "mby",
    bool UsesWrapperShim = false,
    DraftWorkflowMode? ModeOverride = null,
    string? McpEndpointUrl = null);

public sealed record PromptRenderResult(
    string Markdown,
    string PlainText,
    int CharacterCount,
    int ApproximateTokens,
    DraftReadinessReport Readiness);

public static partial class PromptRenderer
{
    [GeneratedRegex(@"^#{1,6}\s+", RegexOptions.Multiline)]
    private static partial Regex HeadingPrefixRegex();

    [GeneratedRegex(@"^`{3,}[^\n]*\n?", RegexOptions.Multiline)]
    private static partial Regex CodeFenceOpenRegex();

    [GeneratedRegex(@"^`{3,}\s*$", RegexOptions.Multiline)]
    private static partial Regex CodeFenceCloseRegex();

    [GeneratedRegex(@"\*\*([^*]+)\*\*")]
    private static partial Regex BoldRegex();

    public static PromptRenderResult Render(PromptRenderInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var draft = input.Draft;
        var mode = input.ModeOverride ?? draft.WorkflowMode;
        var cmd = string.IsNullOrWhiteSpace(input.CliPrefix) ? "mby" : input.CliPrefix.Trim();

        var markdown = mode switch
        {
            DraftWorkflowMode.Direct => RenderDirect(draft, input.Readiness, cmd),
            DraftWorkflowMode.LiveAgent => RenderLiveAgent(draft, input.Readiness, cmd, input.McpEndpointUrl),
            _ => RenderClassicPrompt(draft, cmd)
        };

        var plain = ToPlainText(markdown);
        return new PromptRenderResult(
            Markdown: markdown,
            PlainText: plain,
            CharacterCount: markdown.Length,
            ApproximateTokens: TokenEstimator.EstimateTokens(markdown),
            Readiness: input.Readiness);
    }

    public static string ToPlainText(string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
            return string.Empty;

        var text = markdown.Replace("\r\n", "\n", StringComparison.Ordinal);
        text = CodeFenceCloseRegex().Replace(text, string.Empty);
        text = CodeFenceOpenRegex().Replace(text, string.Empty);
        text = HeadingPrefixRegex().Replace(text, string.Empty);
        text = BoldRegex().Replace(text, "$1");
        text = text.Replace("`", string.Empty, StringComparison.Ordinal);
        return text.Trim() + "\n";
    }

    private static string RenderDirect(WorkspaceDraftSnapshot draft, DraftReadinessReport readiness, string cmd)
    {
        var sb = new StringBuilder();
        var title = string.IsNullOrWhiteSpace(draft.Title) ? "Study Module" : draft.Title.Trim();

        sb.AppendLine($"# Direct Build Readiness — {title}");
        sb.AppendLine();
        sb.AppendLine($"- **Container**: {FormatContainer(draft.Container)}");
        sb.AppendLine($"- **Readiness**: {(readiness.IsReady ? "Ready to finalize" : $"Incomplete ({readiness.MissingSpecs} missing)")} — {readiness.FilledSpecs}/{readiness.TotalSpecs} spec(s) filled");
        if (!string.IsNullOrWhiteSpace(draft.WorkingDirectory))
            sb.AppendLine($"- **Workspace**: `{draft.WorkingDirectory}`");
        sb.AppendLine();

        sb.AppendLine("## Component Checklist");
        sb.AppendLine();
        if (readiness.Components.Count == 0)
        {
            sb.AppendLine("- _No active components configured._");
        }
        else
        {
            foreach (var comp in readiness.Components)
            {
                var status = comp.IsReady ? "READY" : "MISSING CONTENT";
                sb.AppendLine($"### {comp.Title} (`{comp.ComponentId}`, {comp.Kind.ToString().ToLowerInvariant()}) — {comp.FilledSpecs}/{comp.TotalSpecs} [{status}]");
                if (comp.Specs.Count == 0)
                {
                    sb.AppendLine("- _Empty component — add at least one spec item._");
                }
                else
                {
                    foreach (var spec in comp.Specs)
                    {
                        var mark = spec.IsFilled ? "x" : " ";
                        var sub = string.IsNullOrWhiteSpace(spec.Subtype) ? string.Empty : $" ({spec.Subtype})";
                        var reason = string.IsNullOrWhiteSpace(spec.Reason) ? string.Empty : $" — {spec.Reason}";
                        sb.AppendLine($"- [{mark}] `{spec.SpecId}` `{spec.Topic}`{sub}{reason}");
                    }
                }
                sb.AppendLine();
            }
        }

        sb.AppendLine("## Finalize Command");
        sb.AppendLine();
        var wsArg = string.IsNullOrWhiteSpace(draft.WorkingDirectory) ? "." : draft.WorkingDirectory;
        var phFlag = draft.AllowPlaceholdersOnFinalize ? " --placeholders" : string.Empty;
        sb.AppendLine("```bash");
        sb.AppendLine($"{cmd} draft finalize --workspace \"{wsArg}\"{phFlag} --all-themes --verify --json");
        sb.AppendLine("```");

        return sb.ToString().TrimEnd() + "\n";
    }

    private static string RenderLiveAgent(WorkspaceDraftSnapshot draft, DraftReadinessReport readiness, string cmd, string? mcpEndpointUrl)
    {
        var sb = new StringBuilder();
        var title = string.IsNullOrWhiteSpace(draft.Title) ? "Study Module" : draft.Title.Trim();
        var mcpUrl = string.IsNullOrWhiteSpace(mcpEndpointUrl) ? "http://127.0.0.1:47821/mcp" : mcpEndpointUrl.Trim();

        sb.AppendLine($"# Meloberry Live Agent Task — {title}");
        sb.AppendLine();
        sb.AppendLine("You are an expert medical/STEM educator and study-module author. Ground every fact, mechanism, and question in the workspace source material below.");
        sb.AppendLine();
        sb.AppendLine("## Workspace Context");
        sb.AppendLine($"- **Container**: {FormatContainer(draft.Container)}");
        if (!string.IsNullOrWhiteSpace(draft.Description))
            sb.AppendLine($"- **Description**: {draft.Description.Trim()}");
        if (!string.IsNullOrWhiteSpace(draft.WorkingDirectory))
            sb.AppendLine($"- **Workspace**: `{draft.WorkingDirectory}`");
        sb.AppendLine($"- **Meloberry MCP Endpoint**: `{mcpUrl}`");
        sb.AppendLine($"- **Readiness**: {readiness.FilledSpecs}/{readiness.TotalSpecs} filled ({readiness.MissingSpecs} missing, {readiness.InvalidSpecs} invalid)");
        sb.AppendLine();

        AppendQualityAndStructureRules(sb, draft);

        sb.AppendLine("## One-Shot Execution Workflow (Meloberry MCP)");
        sb.AppendLine();
        sb.AppendLine("Do **NOT** call mutations one card at a time just to animate the UI. Author one complete batch plan and let `meloberry_apply_plan` validate upfront and animate the GUI smoothly.");
        sb.AppendLine();
        sb.AppendLine("1. **Inspect workspace**: Call `meloberry_get_workspace` to verify active component/spec IDs and attached files.");
        sb.AppendLine("2. **Extract PDF figures (if needed)**: Call `meloberry_pdf_index` -> `meloberry_pdf_extract` (and `meloberry_pdf_masks` for `relabel`/`diagram-explore`).");
        sb.AppendLine("3. **Verify topic syntax**: Call `meloberry_get_topic_syntax` for any topic you are unsure about (or read `./AGENTS.md`).");
        sb.AppendLine("4. **Apply one-shot plan**: Call `meloberry_apply_plan` once with all component/spec mutations and complete fenced Markdown:");
        sb.AppendLine("```json");
        sb.AppendLine("{");
        sb.AppendLine("  \"steps\": [");
        sb.AppendLine("    { \"op\": \"patch-meta\", \"title\": \"Module Title\" },");
        sb.AppendLine("    { \"op\": \"add-comp\", \"kind\": \"quiz\", \"title\": \"Concept Check\" },");
        sb.AppendLine("    { \"op\": \"add-spec\", \"componentId\": \"$prev.compId\", \"topic\": \"mcq\", \"rawMarkdown\": \":::mcq\\nStem?\\n- [x] Correct\\n- [ ] Distractor\\n:::explanation\\nRationale.\\n:::\" }");
        sb.AppendLine("  ]");
        sb.AppendLine("}");
        sb.AppendLine("```");
        sb.AppendLine("5. **Verify readiness**: Call `meloberry_check_readiness` (confirm `isReady: true` and `invalidSpecs: 0`).");
        sb.AppendLine("6. **Finalize & verify**: Call `meloberry_finalize` (`includeAllThemes: true`, `verify: true`).");
        sb.AppendLine();
        sb.AppendLine($"_Non-MCP CLI fallback: write `./draft-plan.json` and run `{cmd} draft batch ./draft-plan.json --json` -> `{cmd} check --readiness --json` -> `{cmd} draft finalize --all-themes --verify --json`._");
        sb.AppendLine();

        AppendSourceMaterial(sb, draft, includeMelomgHint: draft.UseMelomgForPdfs);
        AppendComponentBlueprint(sb, draft);

        return sb.ToString().TrimEnd() + "\n";
    }

    private static string RenderClassicPrompt(WorkspaceDraftSnapshot draft, string cmd)
    {
        var sb = new StringBuilder();
        var title = string.IsNullOrWhiteSpace(draft.Title) ? "Study Module" : draft.Title.Trim();

        sb.AppendLine($"# Author Meloberry Study Module — {title}");
        sb.AppendLine();
        sb.AppendLine("You are an expert medical/STEM educator and study-module author. Ground every fact, mechanism, and question in the workspace source material below.");
        sb.AppendLine();
        sb.AppendLine("## Workspace Context");
        sb.AppendLine($"- **Target Container**: {FormatContainer(draft.Container)}");
        sb.AppendLine($"- **Authoring Format**: {FormatAuthoring(draft.AuthoringFormat)}");
        if (!string.IsNullOrWhiteSpace(draft.Description))
            sb.AppendLine($"- **Description**: {draft.Description.Trim()}");
        if (!string.IsNullOrWhiteSpace(draft.WorkingDirectory))
            sb.AppendLine($"- **Workspace**: `{draft.WorkingDirectory}`");
        sb.AppendLine();

        if (draft.AgentsMdExists)
        {
            sb.AppendLine("> **AGENTS.md Ready:** Read `./AGENTS.md` in this workspace for exact CLI syntax and finalizable topic templates.");
            sb.AppendLine();
        }

        AppendQualityAndStructureRules(sb, draft);
        AppendSourceMaterial(sb, draft, includeMelomgHint: draft.UseMelomgForPdfs);
        AppendComponentBlueprint(sb, draft);

        var sourceTarget = draft.AuthoringFormat switch
        {
            DraftAuthoringFormat.SingleMarkdown => "./study.md",
            DraftAuthoringFormat.Json => "./spec.json",
            _ => "./study_src/"
        };

        sb.AppendLine("## Build, Sync & Verification Commands");
        sb.AppendLine();
        sb.AppendLine("```bash");
        sb.AppendLine($"{cmd} build {sourceTarget} -o ./dist_web --all-themes --verify --sync-draft --signal --json");
        sb.AppendLine("```");

        return sb.ToString().TrimEnd() + "\n";
    }

    private static void AppendQualityAndStructureRules(StringBuilder sb, WorkspaceDraftSnapshot draft)
    {
        var rehydrated = WorkspaceDraft.Rehydrate(draft);
        var active = rehydrated.ResolveActiveComponents();
        bool hasExplicitSpecs = active.Any(c => c.OrderedItems is { Count: > 0 } || c.Selections.Any(s => s.Enabled));

        sb.AppendLine("## Authoring & Structure Rules");
        sb.AppendLine();
        if (hasExplicitSpecs)
        {
            sb.AppendLine("- **Structure Rule**: The target components and spec IDs below are already configured — fill those exact IDs/subtypes (and add extra specs only if needed to cover the material).");
        }
        else
        {
            sb.AppendLine($"- **Structure Rule**: No fixed spec sequence is locked yet — design a complete, logical curriculum fitting `{FormatContainer(draft.Container)}` using well-structured articles and active-recall quizzes.");
        }
        sb.AppendLine("- **Markdown Fence Rules**: Wrap each block/question in `:::<topic>{attrs}` ... `:::`. Sub-sections (`:::explanation`, `:::front`, `:::back`, `:::footnote`, `:::layout`) are inline dividers closed once by a single trailing `:::`. Never use `> Explanation:` inside `:::mcq`.");
        sb.AppendLine("- **Math & Assets**: Use KaTeX (`$inline$`, `$$block$$`) for equations. All `image` / `masks` paths must be workspace-relative (`assets/...`).");
        sb.AppendLine();
    }

    private static void AppendSourceMaterial(StringBuilder sb, WorkspaceDraftSnapshot draft, bool includeMelomgHint)
    {
        bool hasText = !string.IsNullOrWhiteSpace(draft.SourceText);
        bool hasAttachments = draft.Attachments is { Count: > 0 };
        bool hasFolders = draft.CopiedFolders is { Count: > 0 };

        if (!hasText && !hasAttachments && !hasFolders && !includeMelomgHint)
            return;

        sb.AppendLine("## Source Material");
        sb.AppendLine();

        if (hasAttachments)
        {
            sb.AppendLine("### Attached Files");
            foreach (var att in draft.Attachments!)
            {
                var path = string.IsNullOrWhiteSpace(att.RelativePath) ? att.Name : att.RelativePath;
                sb.AppendLine($"- `{path}`");
            }
            sb.AppendLine();
        }

        if (hasFolders)
        {
            sb.AppendLine("### Workspace Reference Folders");
            foreach (var folder in draft.CopiedFolders!)
                sb.AppendLine($"- `{folder}`");
            sb.AppendLine();
        }

        if (includeMelomgHint)
        {
            sb.AppendLine("### PDF Figure Extraction (`melomg`)");
            sb.AppendLine("Extract referenced textbook figures before embedding image/relabel/diagram-explore specs:");
            sb.AppendLine("```bash");
            sb.AppendLine("melomg extract <pdf> \"Figure X.Y\" -o ./assets --retain-db --offline --json");
            sb.AppendLine("```");
            sb.AppendLine();
        }

        if (hasText)
        {
            var fence = TokenEstimator.MakeCodeFence(draft.SourceText);
            sb.AppendLine("### Inline Notes");
            sb.AppendLine($"{fence}markdown");
            sb.AppendLine(draft.SourceText!.Trim());
            sb.AppendLine(fence);
            sb.AppendLine();
        }
    }

    private static void AppendComponentBlueprint(StringBuilder sb, WorkspaceDraftSnapshot draft)
    {
        var rehydrated = WorkspaceDraft.Rehydrate(draft);
        var active = rehydrated.ResolveActiveComponents();

        sb.AppendLine("## Target Structure");
        sb.AppendLine();

        if (active.Count == 0)
        {
            if (draft.Container == BlueprintContainerKind.StandaloneQuiz)
            {
                sb.AppendLine("- Default Quiz fallback: author **5 `mcq`** questions covering key concepts from the source material.");
            }
            else
            {
                sb.AppendLine("- _No components specified yet._");
            }
            sb.AppendLine();
            return;
        }

        for (int i = 0; i < active.Count; i++)
        {
            var comp = active[i];
            sb.AppendLine($"### {i + 1}. {comp.Title} (`{comp.Kind.ToString().ToLowerInvariant()}`, id: `{comp.Id}`)");
            var items = comp.OrderedItems is { Count: > 0 }
                ? comp.OrderedItems
                : SpecOrderExpander.Expand(comp);

            if (items.Count == 0)
            {
                if (comp.Kind == BlueprintComponentKind.Quiz)
                {
                    sb.AppendLine("- Fallback: author **5 `mcq`** questions (default when no quiz specs are selected).");
                }
                else
                {
                    sb.AppendLine("- _No specs selected._");
                }
                sb.AppendLine();
                continue;
            }

            var seq = string.Join(" -> ", items.Select(it =>
                string.IsNullOrWhiteSpace(it.Subtype) ? $"`{it.Topic}`" : $"`{it.Topic}({it.Subtype})`"));
            sb.AppendLine($"- **Exact Sequence**: {seq}");

            foreach (var sel in comp.Selections.Where(s => s.Enabled))
            {
                var qty = Math.Clamp(sel.DesiredCount ?? 1, 1, 50);
                var modeNote = sel.Modes is { Count: > 0 } ? $" [modes: {string.Join(", ", sel.Modes)}]" : string.Empty;
                var extraNote = string.IsNullOrWhiteSpace(sel.Notes) ? string.Empty : $" — {sel.Notes.Trim()}";
                sb.AppendLine($"- `{sel.Topic}` x{qty}{modeNote}{extraNote}");
            }

            sb.AppendLine();
        }
    }

    private static string FormatContainer(BlueprintContainerKind kind) => kind switch
    {
        BlueprintContainerKind.StandaloneArticle => "Standalone Article",
        BlueprintContainerKind.StandaloneQuiz => "Standalone Quiz",
        _ => "Study Session (Articles + Quizzes)"
    };

    private static string FormatAuthoring(DraftAuthoringFormat fmt) => fmt switch
    {
        DraftAuthoringFormat.SingleMarkdown => "Single Markdown File (`./study.md`)",
        DraftAuthoringFormat.Json => "JSON (`./spec.json`)",
        _ => "Modular Markdown Directory (`./study_src/`)"
    };
}
