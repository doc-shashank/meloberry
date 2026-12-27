using System.Text;
using System.Text.RegularExpressions;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces;

namespace Meloberry.Application.AgentBridge;

public sealed record PromptRenderInput(
    SessionEditorSnapshot Session,
    SessionReadinessReport Readiness,
    SessionWorkflowMode? ModeOverride = null,
    bool PdfGuidanceEnabled = true,
    bool PdfRuntimeReady = true,
    string? EducatorRole = null,
    bool PlainText = false);

public sealed record PromptRenderResult(
    string Markdown,
    string PlainText,
    int CharacterCount,
    int ApproximateTokens,
    SessionReadinessReport Readiness);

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

        var session = input.Session;
        var mode = input.ModeOverride ?? session.WorkflowMode;
        const string cmd = "mby";

        var markdown = mode switch
        {
            SessionWorkflowMode.Direct => RenderDirect(session, input.Readiness, cmd),
            _ => RenderLiveAgent(session, input.Readiness, cmd, input.PdfGuidanceEnabled, input.PdfRuntimeReady, input.EducatorRole)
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

    private static string RenderDirect(SessionEditorSnapshot session, SessionReadinessReport readiness, string cmd)
    {
        var sb = new StringBuilder();
        var title = string.IsNullOrWhiteSpace(session.Title) ? "Study Module" : session.Title.Trim();

        sb.AppendLine($"# Direct Build Readiness — {title}");
        sb.AppendLine();
        sb.AppendLine($"- **Container**: {SessionContainerLabel}");
        var incompleteParts = new List<string>();
        if (readiness.MissingSpecs > 0) incompleteParts.Add($"{readiness.MissingSpecs} missing");
        if (readiness.InvalidSpecs > 0) incompleteParts.Add($"{readiness.InvalidSpecs} invalid");
        var incompleteText = incompleteParts.Count > 0 ? string.Join(", ", incompleteParts) : "incomplete";
        sb.AppendLine($"- **Readiness**: {(readiness.IsReady ? "Ready to build" : $"Incomplete ({incompleteText})")} — {readiness.FilledSpecs}/{readiness.TotalSpecs} spec(s) filled");
        if (!string.IsNullOrWhiteSpace(session.WorkingDirectory))
            sb.AppendLine($"- **Workspace**: `{session.WorkingDirectory}`");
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

        sb.AppendLine("## Build Command");
        sb.AppendLine();
        var targetArg = !string.IsNullOrWhiteSpace(session.SessionId) ? session.SessionId : "./session.json";
        sb.AppendLine("```bash");
        sb.AppendLine($"{cmd} build \"{targetArg}\" --all-themes --verify --json");
        sb.AppendLine("```");

        return sb.ToString().TrimEnd() + "\n";
    }

    private static string RenderLiveAgent(
        SessionEditorSnapshot session,
        SessionReadinessReport readiness,
        string cmd,
        bool pdfGuidanceEnabled,
        bool pdfRuntimeReady,
        string? educatorRole)
    {
        var sb = new StringBuilder();
        var title = string.IsNullOrWhiteSpace(session.Title) ? "Study Module" : session.Title.Trim();
        var roleLine = string.IsNullOrWhiteSpace(educatorRole)
            ? DefaultEducatorRole
            : $"Role: {educatorRole.Trim()}. Ground every fact, mechanism, and question in the workspace source material below.";
        var activeComponents = session.Components ?? [];

        sb.AppendLine($"# Meloberry Live Agent Task — {title}");
        sb.AppendLine();
        sb.AppendLine(roleLine);
        sb.AppendLine();
        sb.AppendLine("## Workspace Context");
        sb.AppendLine($"- **Container**: {SessionContainerLabel}");
        if (!string.IsNullOrWhiteSpace(session.SessionId))
            sb.AppendLine($"- **Session ID**: `{session.SessionId}`");
        if (!string.IsNullOrWhiteSpace(session.Description))
            sb.AppendLine($"- **Description**: {session.Description.Trim()}");
        if (!string.IsNullOrWhiteSpace(session.WorkingDirectory))
            sb.AppendLine($"- **Workspace**: `{session.WorkingDirectory}`");
        sb.AppendLine($"- **Primary Tool**: `{cmd}` (streamlined 14-verb CLI)");
        sb.AppendLine($"- **Readiness**: {readiness.FilledSpecs}/{readiness.TotalSpecs} filled ({readiness.MissingSpecs} missing, {readiness.InvalidSpecs} invalid)");
        sb.AppendLine();

        AppendQualityAndStructureRules(sb, activeComponents);

        sb.AppendLine($"## CLI-First Execution Workflow (`{cmd}`)");
        sb.AppendLine();
        sb.AppendLine("Author your study session using the workspace Python SDK (`./mby_builder.py`) -> `./session.json`, then validate and save/build directly into the unified session store.");
        sb.AppendLine();
        sb.AppendLine($"1. **Inspect docs & session**: Read `./AGENTS.md` + `./docs/python-sdk.md` (run `{cmd} prime --workspace . --json` if `./docs/` is missing).");
        int step = 2;
        if (pdfGuidanceEnabled && session.UsePdfExtraction)
        {
            var runtimeNote = pdfRuntimeReady
                ? string.Empty
                : $" *(Run `{cmd} pdf runtime install` first if the ONNX runtime/model has not been downloaded yet.)*";
            sb.AppendLine($"{step++}. **Unpack PDF sources & figures (if needed)**: Run `{cmd} pdf unpack <pdf> --workspace . --pattern sections --json` to extract structured text + figures into `.meloberry/sources/` with a compact manifest (always proofread extracted captions/labels for ligature/OCR glitches).{runtimeNote}");
        }
        sb.AppendLine($"{step++}. **Author via Python SDK**: Write long prose/tables in `./content/*.md` and wire components in `./build_study.py` using `from mby_builder import Session`, then run `python build_study.py` to emit canonical `./session.json`.");
        sb.AppendLine($"{step++}. **Validate Session IR**: Run `{cmd} check ./session.json --json` (exits `2` on any missing/invalid spec).");
        var sessFlag = !string.IsNullOrWhiteSpace(session.SessionId) ? $" --session {session.SessionId}" : string.Empty;
        sb.AppendLine($"{step++}. **Save & Build**: Run `{cmd} session save ./session.json{sessFlag} --json` (to persist into the Studio library) or `{cmd} build ./session.json{sessFlag} --all-themes --verify --json` (to compile and verify the offline WebApp).");
        sb.AppendLine();

        AppendSourceMaterial(sb, session, cmd, includePdfHint: pdfGuidanceEnabled && session.UsePdfExtraction, pdfRuntimeReady: pdfRuntimeReady);
        AppendComponentBlueprint(sb, activeComponents);

        return sb.ToString().TrimEnd() + "\n";
    }

    private static void AppendQualityAndStructureRules(StringBuilder sb, IReadOnlyList<SessionEditorComponent> activeComponents)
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

    private static void AppendSourceMaterial(StringBuilder sb, SessionEditorSnapshot session, string cmd, bool includePdfHint, bool pdfRuntimeReady)
    {
        bool hasText = !string.IsNullOrWhiteSpace(session.SourceText);
        if (!hasText && !includePdfHint)
            return;

        sb.AppendLine("## Source Material");
        sb.AppendLine();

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
            var fence = MakeCodeFence(session.SourceText);
            sb.AppendLine("### Inline Notes");
            sb.AppendLine($"{fence}markdown");
            sb.AppendLine(session.SourceText!.Trim());
            sb.AppendLine(fence);
            sb.AppendLine();
        }
    }

    private static void AppendComponentBlueprint(StringBuilder sb, IReadOnlyList<SessionEditorComponent> active)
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
                if (comp.Kind == ComponentKind.Quiz)
                    sb.AppendLine("- Fallback: author **5 `mcq`** questions (default when no quiz specs are selected).");
                else
                    sb.AppendLine("- _No specs selected._");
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
