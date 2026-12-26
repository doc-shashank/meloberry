using System.Globalization;
using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.Orchestration;
using Meloberry.Cli.Abstractions;

namespace Meloberry.Cli.Commands;

public sealed partial class PdfCliCommand
{
    public sealed partial class Handler
    {
        private async Task<int> HandleApplySpecAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf apply-spec <figureId|docId> [--topic image|relabel|diagram-explore|table|text|mcq|flashcard|spot-error|numeric|case] [--workspace dir] [--comp id] [--spec id] [--latex str] [--prefer-image]", context.GlobalOptions.Json);

            if (!TryResolveExistingWorkspace(context, out var workspace, out var wsErr))
                return wsErr!.Value;

            if (!CliCommandHelpers.TryParseOptionalIntOption(context, "dpi", 72, 600, out int? dpi, out var dpiErr))
                return dpiErr!.Value;
            if (!CliCommandHelpers.TryParseOptionalIntOption(context, "padding", 0, 100, out int? pad, out var padErr))
                return padErr!.Value;
            if (!CliCommandHelpers.TryParseOptionalIntOption(context, "mask-padding", 0, 20, out int? mpad, out var mpadErr))
                return mpadErr!.Value;

            var res = await applyPdfToSpecHandler.HandleAsync(
                new ApplyPdfToSpecCommand(
                    Target: context.PositionalArgs[1].Trim(),
                    WorkspaceDirectory: workspace,
                    SpecTopic: context.GetOptionValue("topic") ?? "image",
                    ComponentId: context.GetOptionValue("comp"),
                    SpecId: context.GetOptionValue("spec"),
                    OutputSubdirectory: context.GetOptionValue("out-subdir") ?? "assets",
                    Format: context.GetOptionValue("format") ?? "png",
                    Dpi: dpi,
                    PaddingPx: pad,
                    IncludeCaption: context.HasFlag("include-caption") ? true : null,
                    ObfuscateLabels: context.HasFlag("obfuscate-labels") ? true : null,
                    EmitCoords: context.HasFlag("coords") ? true : null,
                    TableFormat: context.GetOptionValue("table-format"),
                    MaskStyle: context.GetOptionValue("style") ?? context.GetOptionValue("mask-style"),
                    MaskColorHex: context.GetOptionValue("color") ?? context.GetOptionValue("mask-color"),
                    TightLabelMasks: context.HasFlag("tight-label-masks"),
                    MaskPaddingPx: mpad,
                    SplitPanels: context.HasFlag("split-panels"),
                    PreserveVectors: context.HasFlag("preserve-vectors"),
                    EquationLatex: context.GetOptionValue("latex"),
                    PreferEquationImage: context.HasFlag("prefer-image"),
                    Source: "cli"),
                context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var v = res.Value;
            object payload = context.GlobalOptions.Verbose
                ? v
                : new
                {
                    v.SpecTopic,
                    v.ComponentId,
                    v.SpecId,
                    v.AppliedToDraft,
                    v.ImagePath,
                    specData = context.GlobalOptions.Quiet ? (JsonElement?)null : v.SpecData,
                    figureId = v.Artifact.FigureId,
                    pageNumber = v.Artifact.PageNumber
                };
            CliCommandHelpers.WriteOutput(
                context,
                payload,
                $"Applied PDF target '{v.Artifact.FigureId}' as '{v.SpecTopic}' ({v.ImagePath}){(string.IsNullOrWhiteSpace(v.SpecId) ? string.Empty : $" -> {v.ComponentId}.{v.SpecId}")}.");
            return ExitCodes.Success;
        }

        private async Task<int> HandleBatchApplyAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf batch-apply <items.json|-> [--workspace dir] [--article-comp id] [--quiz-comp id] [--format png|jpg] [--dpi n]", context.GlobalOptions.Json);

            if (!TryResolveExistingWorkspace(context, out var workspace, out var wsErr))
                return wsErr!.Value;

            if (!CliCommandHelpers.TryParseOptionalIntOption(context, "dpi", 72, 600, out int? dpi, out var dpiErr))
                return dpiErr!.Value;

            var (filePath, inlineJson, errExit) = await CliCommandHelpers.ReadJsonInputAsync(context, context.PositionalArgs[1]);
            if (errExit is not null) return errExit.Value;

            string rawJson;
            if (inlineJson is not null)
            {
                rawJson = inlineJson;
            }
            else
            {
                var fullPath = Path.GetFullPath(filePath!);
                if (!File.Exists(fullPath))
                    return CliResultExtensions.WriteNotFoundError(context.Console, "File.NotFound", $"Batch items file '{filePath}' was not found.", context.GlobalOptions.Json);
                rawJson = (await File.ReadAllTextAsync(fullPath, context.CancellationToken)).TrimStart('\uFEFF');
            }

            List<BatchPdfQueueItem>? items;
            try
            {
                using var doc = JsonDocument.Parse(rawJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    items = JsonSerializer.Deserialize<List<BatchPdfQueueItem>>(rawJson, MeloberryJsonOptions.LenientCamelCase);
                }
                else if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                         doc.RootElement.TryGetProperty("items", out var itemsEl) &&
                         itemsEl.ValueKind == JsonValueKind.Array)
                {
                    items = JsonSerializer.Deserialize<List<BatchPdfQueueItem>>(itemsEl.GetRawText(), MeloberryJsonOptions.LenientCamelCase);
                }
                else
                {
                    return CliResultExtensions.WriteValidationError(context.Console, "Json.ParseError", "Batch apply payload must be a JSON array or an object with an 'items' array.", context.GlobalOptions.Json);
                }
            }
            catch (JsonException ex)
            {
                return CliResultExtensions.WriteValidationError(context.Console, "Json.ParseError", $"Invalid batch items JSON: {ex.Message}", context.GlobalOptions.Json);
            }

            if (!CliCommandHelpers.TryGetOptionalNonEmptyOption(context, "out-subdir", out var outSubdir, out var subErr))
                return subErr!.Value;

            var res = await batchApplyPdfItemsHandler.HandleAsync(
                new BatchApplyPdfItemsCommand(
                    WorkspaceDirectory: workspace,
                    Items: items ?? [],
                    DefaultArticleComponentId: context.GetOptionValue("article-comp"),
                    DefaultQuizComponentId: context.GetOptionValue("quiz-comp"),
                    Format: context.GetOptionValue("format") ?? "png",
                    Dpi: dpi,
                    Source: "cli",
                    OutputSubdirectory: outSubdir),
                context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var v = res.Value;
            object payload = context.GlobalOptions.Verbose
                ? v
                : context.GlobalOptions.Quiet
                    ? new { v.AddedCount }
                    : new { v.AddedCount, v.Applied };
            CliCommandHelpers.WriteOutput(context, payload, $"Batch-applied {v.AddedCount} PDF item(s) into workspace '{workspace}'.");
            return ExitCodes.Success;
        }

        private async Task<int> HandleUnpackDraftAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf unpack-draft <docId|pdfPath> [--workspace dir] [--sections file|-] [--no-text] [--no-figures] [--no-tables] [--no-equations] [--format png|jpg] [--dpi n]", context.GlobalOptions.Json);

            if (!TryResolveExistingWorkspace(context, out var workspace, out var wsErr))
                return wsErr!.Value;

            var (docId, resolveErr) = await ResolveOrIngestDocumentIdAsync(context, context.PositionalArgs[1].Trim());
            if (resolveErr is not null) return resolveErr.Value;

            if (!CliCommandHelpers.TryParseOptionalIntOption(context, "dpi", 72, 600, out int? dpi, out var dpiErr))
                return dpiErr!.Value;

            List<UnpackSectionSelection>? sections = null;
            var (secFile, secInline, secErr) = await CliCommandHelpers.ReadOptionalJsonOptionAsync(context, "sections");
            if (secErr is not null) return secErr.Value;
            if (secFile is not null || secInline is not null)
            {
                string rawSec;
                if (secInline is not null)
                {
                    rawSec = secInline;
                }
                else
                {
                    var fullSec = Path.GetFullPath(secFile!);
                    if (!File.Exists(fullSec))
                        return CliResultExtensions.WriteNotFoundError(context.Console, "Json.FileNotFound", $"Sections file '{secFile}' was not found.", context.GlobalOptions.Json);
                    rawSec = (await File.ReadAllTextAsync(fullSec, context.CancellationToken)).TrimStart('\uFEFF');
                }
                try
                {
                    sections = JsonSerializer.Deserialize<List<UnpackSectionSelection>>(rawSec, MeloberryJsonOptions.LenientCamelCase);
                }
                catch (JsonException ex)
                {
                    return CliResultExtensions.WriteValidationError(context.Console, "Json.ParseError", $"Invalid --sections JSON: {ex.Message}", context.GlobalOptions.Json);
                }
            }

            if (!CliCommandHelpers.TryGetOptionalNonEmptyOption(context, "out-subdir", out var outSubdir, out var subErr))
                return subErr!.Value;

            var res = await unpackPdfToDraftHandler.HandleAsync(
                new UnpackPdfToDraftCommand(
                    Target: docId!,
                    WorkspaceDirectory: workspace,
                    Sections: sections,
                    IncludeText: !context.HasFlag("no-text"),
                    IncludeFigures: !context.HasFlag("no-figures"),
                    IncludeTables: !context.HasFlag("no-tables"),
                    IncludeEquations: !context.HasFlag("no-equations"),
                    Format: context.GetOptionValue("format") ?? "png",
                    Dpi: dpi,
                    Source: "cli",
                    OutputSubdirectory: outSubdir),
                context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var v = res.Value;
            object payload = context.GlobalOptions.Verbose
                ? v
                : context.GlobalOptions.Quiet
                    ? new { v.DocumentId, v.DocumentTitle, v.SectionsCreated, v.SpecsCreated }
                    : new { v.DocumentId, v.DocumentTitle, v.SectionsCreated, v.SpecsCreated, v.Sections };
            CliCommandHelpers.WriteOutput(context, payload, $"Unpacked '{v.DocumentTitle}' ({v.DocumentId}) into draft: {v.SectionsCreated} section(s), {v.SpecsCreated} spec(s).");
            return ExitCodes.Success;
        }

        private async Task<int> HandleResolveCitationAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf resolve-citation --page <n> [--doc id] [--source-path path] [--figure id] [--region x,y,w,h]", context.GlobalOptions.Json);

            if (!CliCommandHelpers.TryParseOptionalIntOption(context, "page", 1, 100000, out int? page, out var pageErr))
                return pageErr!.Value;
            if (!page.HasValue)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Missing required --page <n> option for 'pdf resolve-citation'.", context.GlobalOptions.Json);

            double[]? region = null;
            if (!CliCommandHelpers.TryGetOptionalNonEmptyOption(context, "region", out var rawRegion, out var regEmptyErr))
                return regEmptyErr!.Value;
            if (rawRegion is not null)
            {
                var parts = rawRegion.Split(',', StringSplitOptions.TrimEntries);
                if (parts.Length != 4 ||
                    !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) ||
                    !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y) ||
                    !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double w) ||
                    !double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double h) ||
                    !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(w) || !double.IsFinite(h))
                {
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --region '{rawRegion}'. Expected four finite comma-separated numbers: x,y,w,h.", context.GlobalOptions.Json);
                }
                if (x < 0 || y < 0 || w <= 0 || h <= 0 || x + w > 1.0001 || y + h > 1.0001)
                {
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --region '{rawRegion}'. Expected normalized [0..1] bounds (x >= 0, y >= 0, w > 0, h > 0, x+w <= 1, y+h <= 1).", context.GlobalOptions.Json);
                }
                region = [x, y, w, h];
            }

            var res = await resolvePdfCitationTargetHandler.HandleAsync(
                new ResolvePdfCitationQuery(
                    PageNumber: page.Value,
                    DocumentId: context.GetOptionValue("doc"),
                    SourcePath: context.GetOptionValue("source-path"),
                    FigureId: context.GetOptionValue("figure"),
                    Region: region),
                context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var v = res.Value;
            CliCommandHelpers.WriteOutput(
                context,
                v,
                $"Resolved citation -> doc={v.DocumentId ?? "(unindexed)"}, page={v.PageNumber}, figure={v.FigureId ?? "-"}, indexed={v.ExistsInIndex}.");
            return ExitCodes.Success;
        }
    }
}
