using System.Text;
using System.Text.RegularExpressions;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.AgentBridge;

public sealed record PromptRenderInput(
    WorkspaceDraftSnapshot Draft,
    DraftReadinessReport Readiness,
    DraftWorkflowMode? ModeOverride = null,
    bool PdfGuidanceEnabled = true,
    bool PdfRuntimeReady = true,
    string? EducatorRole = null,
    bool PlainText = false);

public sealed record PromptRenderResult(
    string Markdown,
    string PlainText,
    int CharacterCount,
    int ApproximateTokens,
    DraftReadinessReport Readiness);

public static partial class PromptRenderer
{
    private const string DefaultEducatorRole =
        "You are an expert educator and study-module author. Ground every fact, mechanism, and question in the workspace source material below.";

    private const string SessionContainerLabel = "Study Session (Articles + Quizzes)";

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
        const string cmd = "mby";

        var markdown = mode switch
        {
            DraftWorkflowMode.Direct => RenderDirect(draft, input.Readiness, cmd),
            _ => RenderLiveAgent(draft, input.Readiness, cmd, input.PdfGuidanceEnabled, input.PdfRuntimeReady, input.EducatorRole)
        };

        var plain = ToPlainText(markdown);
        var activeText = input.PlainText ? plain : markdown;
        return new PromptRenderResult(
            Markdown: markdown,
            PlainText: plain,
            CharacterCount: activeText.Length,
            ApproximateTokens: TokenEstimator.EstimateTokens(activeText),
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
        sb.AppendLine($"- **Container**: {SessionContainerLabel}");
        var incompleteParts = new List<string>();
        if (readiness.MissingSpecs > 0) incompleteParts.Add($"{readiness.MissingSpecs} missing");
        if (readiness.InvalidSpecs > 0) incompleteParts.Add($"{readiness.InvalidSpecs} invalid");
        var incompleteText = incompleteParts.Count > 0 ? string.Join(", ", incompleteParts) : "incomplete";
        sb.AppendLine($"- **Readiness**: {(readiness.IsReady ? "Ready to finalize" : $"Incomplete ({incompleteText})")} — {readiness.FilledSpecs}/{readiness.TotalSpecs} spec(s) filled");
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
                bool hasInvalid = comp.Specs.Any(s => !s.IsValid);
                bool hasMissing = comp.Specs.Count == 0 || comp.Specs.Any(s => !s.IsFilled);
                var status = comp.IsReady
                    ? "READY"
                    : hasInvalid && hasMissing
                        ? "MISSING & INVALID CONTENT"
                        : hasInvalid
                            ? "INVALID CONTENT"
                            : "MISSING CONTENT";
                sb.AppendLine($"### {comp.Title} (`{comp.ComponentId}`, {comp.Kind.ToString().ToLowerInvariant()}) — {comp.FilledSpecs}/{comp.TotalSpecs} [{status}]");
                if (comp.Specs.Count == 0)
                {
                    sb.AppendLine("- _Empty component — add at least one spec item._");
                }
                else
                {
                    foreach (var spec in comp.Specs)
                    {
                        var mark = !spec.IsValid ? "!" : spec.IsFilled ? "x" : " ";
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

    private static string RenderLiveAgent(
        WorkspaceDraftSnapshot draft,
        DraftReadinessReport readiness,
        string cmd,
        bool pdfGuidanceEnabled,
        bool pdfRuntimeReady,
        string? educatorRole)
    {
        var sb = new StringBuilder();
        var title = string.IsNullOrWhiteSpace(draft.Title) ? "Study Module" : draft.Title.Trim();
        var roleLine = string.IsNullOrWhiteSpace(educatorRole)
            ? DefaultEducatorRole
            : $"Role: {educatorRole.Trim()}. Ground every fact, mechanism, and question in the workspace source material below.";
        var activeComponents = WorkspaceDraft.Rehydrate(draft).Components;

        sb.AppendLine($"# Meloberry Live Agent Task — {title}");
        sb.AppendLine();
        sb.AppendLine(roleLine);
        sb.AppendLine();
        sb.AppendLine("## Workspace Context");
        sb.AppendLine($"- **Container**: {SessionContainerLabel}");
        if (!string.IsNullOrWhiteSpace(draft.Description))
            sb.AppendLine($"- **Description**: {draft.Description.Trim()}");
        if (!string.IsNullOrWhiteSpace(draft.WorkingDirectory))
            sb.AppendLine($"- **Workspace**: `{draft.WorkingDirectory}`");
        sb.AppendLine($"- **Primary Tool**: `{cmd}` (workspace-scoped CLI)");
        sb.AppendLine($"- **Readiness**: {readiness.FilledSpecs}/{readiness.TotalSpecs} filled ({readiness.MissingSpecs} missing, {readiness.InvalidSpecs} invalid)");
        sb.AppendLine();

        AppendQualityAndStructureRules(sb, activeComponents);

        sb.AppendLine($"## CLI-First Execution Workflow (`{cmd}`)");
        sb.AppendLine();
        sb.AppendLine("Author your study session using the workspace Python SDK (`./mby_builder.py`) -> `./session.json`, then validate and sync atomically into the workspace draft.");
        sb.AppendLine();
        sb.AppendLine($"1. **Inspect workspace & docs**: Run `{cmd} draft get --workspace . --json` and read `./AGENTS.md` + `./docs/python-sdk.md` (run `{cmd} prime --workspace . --json` if `./docs/` is missing).");
        if (pdfGuidanceEnabled && draft.UsePdfExtraction)
        {
            var runtimeNote = pdfRuntimeReady
                ? string.Empty
                : $" *(Run `{cmd} pdf runtime install` first if the ONNX runtime/model has not been downloaded yet.)*";
            sb.AppendLine($"2. **Unpack PDF sources & figures (if needed)**: Run `{cmd} pdf unpack <pdf> --workspace . --pattern sections --json` to extract structured text + figures into `.meloberry/sources/` with a compact manifest (or `{cmd} pdf index <pdf>` -> `{cmd} pdf extract <pdf|docId> [selectors...] --workspace . --emit-boxes-json --for relabel --json` for targeted figures; always proofread extracted captions/labels for ligature/OCR glitches).{runtimeNote}");
            sb.AppendLine($"3. **Author via Python SDK**: Write long prose/tables in `./content/*.md` and wire components in `./build_study.py` using `from mby_builder import Session`, then run `python build_study.py` to emit canonical `./session.json`.");
            sb.AppendLine($"4. **Pre-flight dry-run & sync**: Run `{cmd} draft sync ./session.json --dry-run --workspace . --json` (checks all specs at once), then `{cmd} draft sync ./session.json --workspace . --json`.");
        }
        else
        {
            sb.AppendLine($"2. **Author via Python SDK**: Write long prose/tables in `./content/*.md` and wire components in `./build_study.py` using `from mby_builder import Session`, then run `python build_study.py` to emit canonical `./session.json`.");
            sb.AppendLine($"3. **Pre-flight dry-run & sync**: Run `{cmd} draft sync ./session.json --dry-run --workspace . --json` (checks all specs at once), then `{cmd} draft sync ./session.json --workspace . --json`.");
        }
        var checkStep = pdfGuidanceEnabled && draft.UsePdfExtraction ? 5 : 4;
        var finalizeStep = checkStep + 1;
        sb.AppendLine($"{checkStep}. **Verify lint & readiness**: Run `{cmd} check draft --workspace . --json` (exits `2` on missing/invalid specs; use `{cmd} check draft --readiness --workspace . --json` for non-failing inspection).");
        sb.AppendLine($"{finalizeStep}. **Finalize & verify**: Run `{cmd} draft finalize --workspace . --all-themes --verify --json`.");
        sb.AppendLine();

        AppendSourceMaterial(sb, draft, cmd, includePdfHint: pdfGuidanceEnabled && draft.UsePdfExtraction, pdfRuntimeReady: pdfRuntimeReady);
        AppendComponentBlueprint(sb, activeComponents);

        return sb.ToString().TrimEnd() + "\n";
    }

    private static void AppendQualityAndStructureRules(StringBuilder sb, IReadOnlyList<BlueprintComponent> activeComponents)
    {
        bool hasExplicitSpecs = activeComponents.Any(c => c.OrderedItems is { Count: > 0 });

        sb.AppendLine("## Authoring & Structure Rules");
        sb.AppendLine();
        if (hasExplicitSpecs)
        {
            sb.AppendLine("- **Structure Rule**: The target components and spec IDs below are already configured — fill those exact IDs/subtypes (and add extra specs only if needed to cover the material).");
        }
        else
        {
            sb.AppendLine($"- **Structure Rule**: No fixed spec sequence is locked yet — outline a logical multi-module curriculum (paired articles + quizzes) fitting `{SessionContainerLabel}` before authoring. You can also inspect starter presets via `mby preset list --json`.");
        }
        sb.AppendLine("- **Canonical Session IR**: Emit strict JSON (`schemaVersion: \"0.0\"`) via `./mby_builder.py` -> `./session.json` (run `mby spec --schema --json` for the machine-readable JSON Schema). Use plain `./content/*.md` files via `bodyFile` for long prose or GFM pipe tables.");
        sb.AppendLine("- **Math & Assets**: Use KaTeX (`$inline$`, `$$block$$`) for equations. All `image` / `masks` paths must be workspace-relative (`assets/...`).");
        sb.AppendLine();
    }

    private static void AppendSourceMaterial(StringBuilder sb, WorkspaceDraftSnapshot draft, string cmd, bool includePdfHint, bool pdfRuntimeReady)
    {
        bool hasText = !string.IsNullOrWhiteSpace(draft.SourceText);
        bool hasAttachments = draft.Attachments is { Count: > 0 };
        bool hasFolders = draft.CopiedFolders is { Count: > 0 };

        if (!hasText && !hasAttachments && !hasFolders && !includePdfHint)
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

        if (includePdfHint)
        {
            sb.AppendLine("### PDF Unpack & Figure Extraction (`mby pdf`)");
            sb.AppendLine("Unpack a textbook PDF into organized section Markdown + extracted figures (or extract individual figures into `./assets`):");
            if (!pdfRuntimeReady)
                sb.AppendLine($"> **Note:** PDF ONNX runtime/model is not downloaded yet — run `{cmd} pdf runtime install` before unpacking/indexing/extracting.");
            sb.AppendLine("```bash");
            sb.AppendLine($"{cmd} pdf unpack <pdf> --workspace . --pattern sections --json");
            sb.AppendLine($"{cmd} pdf extract <pdf> \"Figure X.Y\" --workspace . --json");
            sb.AppendLine("```");
            sb.AppendLine();
        }

        if (hasText)
        {
            var fence = MakeCodeFence(draft.SourceText);
            sb.AppendLine("### Inline Notes");
            sb.AppendLine($"{fence}markdown");
            sb.AppendLine(draft.SourceText!.Trim());
            sb.AppendLine(fence);
            sb.AppendLine();
        }
    }

    private static void AppendComponentBlueprint(StringBuilder sb, IReadOnlyList<BlueprintComponent> active)
    {
        sb.AppendLine("## Target Structure");
        sb.AppendLine();

        if (active.Count == 0)
        {
            sb.AppendLine("- _No components specified yet._");
            sb.AppendLine();
            return;
        }

        for (int i = 0; i < active.Count; i++)
        {
            var comp = active[i];
            sb.AppendLine($"### {i + 1}. {comp.Title} (`{comp.Kind.ToString().ToLowerInvariant()}`, id: `{comp.Id}`)");
            var items = comp.OrderedItems ?? [];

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

            foreach (var grp in items.GroupBy(i => i.Topic, StringComparer.OrdinalIgnoreCase))
            {
                var subtypes = grp.Where(i => !string.IsNullOrWhiteSpace(i.Subtype))
                    .Select(i => i.Subtype!.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var notes = grp.Where(i => !string.IsNullOrWhiteSpace(i.Notes))
                    .Select(i => i.Notes!.Trim())
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                var modeNote = subtypes.Count > 0 ? $" [modes: {string.Join(", ", subtypes)}]" : string.Empty;
                var extraNote = notes.Count > 0 ? $" — {string.Join("; ", notes)}" : string.Empty;
                sb.AppendLine($"- `{grp.Key}` x{grp.Count()}{modeNote}{extraNote}");
            }

            sb.AppendLine();
        }
    }

    private static string MakeCodeFence(string? content)
    {
        if (string.IsNullOrEmpty(content))
            return "```";

        var maxRun = 0;
        var run = 0;
        foreach (var ch in content)
        {
            if (ch == '`')
            {
                run++;
                if (run > maxRun)
                    maxRun = run;
            }
            else
            {
                run = 0;
            }
        }

        return new string('`', Math.Max(3, maxRun + 1));
    }
}
