using System.Globalization;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.Pdf.Extraction;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Pdf.Documents;

namespace Meloberry.Cli.Commands;

public sealed partial class PdfCliCommand
{
    public sealed partial class Handler
    {
        private async Task<int> HandleListDocsAsync(CliInvocationContext context)
        {
            if (!CliCommandHelpers.TryParseBoundedIntOption(context, "limit", 1, 500, 25, out int limit, out var limitErr))
                return limitErr!.Value;

            var dir = context.GetOptionValue("dir");
            var res = await listDocumentsHandler.HandleAsync(new ListDocumentsQuery(dir), context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var docs = res.Value;
            bool showAll = context.HasFlag("all") || context.GlobalOptions.Verbose;
            var sliced = showAll ? docs : docs.Take(limit).ToList();
            bool truncated = sliced.Count < docs.Count;

            object payload = context.GlobalOptions.Quiet
                ? new
                {
                    count = docs.Count,
                    documentIds = sliced.Select(d => d.DocumentId).ToList(),
                    truncated
                }
                : new
                {
                    count = docs.Count,
                    returnedCount = sliced.Count,
                    truncated,
                    documents = sliced
                };

            CliCommandHelpers.WriteOutput(
                context,
                payload,
                docs.Count == 0
                    ? "No indexed PDF documents found."
                    : truncated
                        ? $"Found {docs.Count} indexed PDF document(s) (showing {sliced.Count}; pass '--all' for full list)."
                        : $"Found {docs.Count} indexed PDF document(s).");
            return ExitCodes.Success;
        }

        private async Task<int> HandleGetTargetAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf get <docId|figureId> [--view outline|full|ids] [--page <n>] [--category <cat>] [--min-conf <0..1>]", context.GlobalOptions.Json);

            var viewRaw = (context.GetOptionValue("view") ?? "outline").Trim().ToLowerInvariant();
            var view = viewRaw switch
            {
                "outline" => ViewMode.Outline,
                "full" => ViewMode.Full,
                "ids" => ViewMode.Ids,
                _ => (ViewMode)(-1)
            };
            if (!Enum.IsDefined(view))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --view '{viewRaw}'. Use 'outline', 'full', or 'ids'.", context.GlobalOptions.Json);

            if (!CliCommandHelpers.TryParseOptionalIntOption(context, "page", 1, 100000, out int? page, out var pageErr))
                return pageErr!.Value;

            if (!CliCommandHelpers.TryParseOptionalDoubleOption(context, "min-conf", 0, 1, out double? minConf, out var minConfErr))
                return minConfErr!.Value;

            var res = await getTargetHandler.HandleAsync(
                new GetTargetQuery(context.PositionalArgs[1].Trim(), view, page, context.GetOptionValue("category"), minConf),
                context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var v = res.Value;
            CliCommandHelpers.WriteOutput(context, v, $"Target '{v.DocumentId}' ({v.Target}, view={v.View}).");
            return ExitCodes.Success;
        }

        private async Task<int> HandleOutlineAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf outline <docId|pdfPath> [--no-fallback]", context.GlobalOptions.Json);

            var (docId, resolveErr) = await ResolveOrIngestDocumentIdAsync(context, context.PositionalArgs[1].Trim());
            if (resolveErr is not null) return resolveErr.Value;

            var res = await getDocumentOutlineHandler.HandleAsync(
                new GetDocumentOutlineQuery(docId!, IncludeHeadingsFallback: !context.HasFlag("no-fallback")),
                context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var v = res.Value;
            object payload = context.GlobalOptions.Quiet
                ? new { v.DocumentId, v.Title, v.PageCount, v.HasNativeBookmarks, nodeCount = v.Nodes.Count }
                : v;
            CliCommandHelpers.WriteOutput(context, payload, $"Outline for '{v.Title}' ({v.DocumentId}): {v.Nodes.Count} top-level node(s), nativeBookmarks={v.HasNativeBookmarks}.");
            return ExitCodes.Success;
        }

        private async Task<int> HandleOcrAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf ocr <figureId> [--save-masks] [--dpi 200] [--style solid|blur|pixelate|whiteout] [--color #RRGGBB]", context.GlobalOptions.Json);

            if (!CliCommandHelpers.TryParseBoundedIntOption(context, "dpi", 100, 360, 200, out int dpi, out var dpiErr))
                return dpiErr!.Value;

            var res = await runFigureOcrHandler.HandleAsync(
                new RunFigureOcrCommand(
                    Address: context.PositionalArgs[1].Trim(),
                    SaveAsMasks: context.HasFlag("save-masks"),
                    Dpi: dpi,
                    Style: context.GetOptionValue("style") ?? context.GetOptionValue("mask-style"),
                    ColorHex: context.GetOptionValue("color") ?? context.GetOptionValue("mask-color")),
                context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var v = res.Value;
            object payload = context.GlobalOptions.Quiet
                ? new { v.FigureId, v.PageNumber, v.Engine, boxCount = v.Boxes.Count, v.SavedMaskCount }
                : v;
            CliCommandHelpers.WriteOutput(context, payload, $"OCR ({v.Engine}) on '{v.FigureId}': detected {v.Boxes.Count} box(es), savedMasks={v.SavedMaskCount}.");
            return ExitCodes.Success;
        }

        private async Task<int> HandleLatexAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf latex <figureId|docId> [--page n] [--box x,y,w,h]", context.GlobalOptions.Json);

            if (!CliCommandHelpers.TryParseOptionalIntOption(context, "page", 1, 100000, out int? page, out var pageErr))
                return pageErr!.Value;

            BoundingBox? regionPts = null;
            var rawBox = context.GetOptionValue("box");
            if (!string.IsNullOrWhiteSpace(rawBox))
            {
                if (!TryParseBox(rawBox, out var parsedBox, out var boxMsg))
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", boxMsg!, context.GlobalOptions.Json);
                regionPts = parsedBox;
            }

            var res = await extractEquationLatexHandler.HandleAsync(
                new ExtractEquationLatexCommand(context.PositionalArgs[1].Trim(), page, regionPts),
                context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var v = res.Value;
            CliCommandHelpers.WriteOutput(context, v, $"Equation ({v.Source}, conf={v.Confidence:F2}, fallback={v.RecommendImageFallback}): {v.Latex}");
            return ExitCodes.Success;
        }

        private async Task<int> HandleAddFigureAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf add <docId> --page <n> --box <x,y,w,h> [--category ...] [--number ...] [--label ...] [--caption ...]", context.GlobalOptions.Json);

            if (!CliCommandHelpers.TryParseOptionalIntOption(context, "page", 1, 100000, out int? page, out var pageErr))
                return pageErr!.Value;
            if (!page.HasValue)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Missing required --page <n> option.", context.GlobalOptions.Json);

            var rawBox = context.GetOptionValue("box");
            if (!TryParseBox(rawBox, out var box, out var boxMsg))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", boxMsg!, context.GlobalOptions.Json);

            if (!CliCommandHelpers.TryParseOptionalIntOption(context, "index", 1, 100000, out int? idx, out var idxErr))
                return idxErr!.Value;

            var res = await addManualFigureHandler.HandleAsync(
                new AddManualFigureCommand(
                    DocumentId: context.PositionalArgs[1].Trim(),
                    PageNumber: page.Value,
                    X: box.X,
                    Y: box.Y,
                    Width: box.Width,
                    Height: box.Height,
                    Category: context.GetOptionValue("category"),
                    Caption: context.GetOptionValue("caption"),
                    Label: context.GetOptionValue("label"),
                    FigureNumber: context.GetOptionValue("number"),
                    Index: idx),
                context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var v = res.Value;
            CliCommandHelpers.WriteOutput(context, v, $"Added manual figure '{v.FigureId}' on page {v.PageNumber} ({v.Category}).");
            return ExitCodes.Success;
        }

        private async Task<int> HandlePatchTargetAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf patch <docId|figureId> [--box <x,y,w,h>] [--category ...] [--number ...] [--label ...] [--caption ...] [--title ...] [--move <index>]", context.GlobalOptions.Json);

            BoundingBox? bbox = null;
            var rawBox = context.GetOptionValue("box");
            if (!string.IsNullOrWhiteSpace(rawBox))
            {
                if (!TryParseBox(rawBox, out var parsedBox, out var boxMsg))
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", boxMsg!, context.GlobalOptions.Json);
                bbox = parsedBox;
            }

            if (!CliCommandHelpers.TryParseOptionalIntOption(context, "move", 1, 100000, out int? moveIdx, out var moveErr))
                return moveErr!.Value;

            var res = await patchTargetHandler.HandleAsync(
                new PatchTargetCommand(
                    Address: context.PositionalArgs[1].Trim(),
                    Title: context.GetOptionValue("title"),
                    BoundingBox: bbox,
                    Caption: context.GetOptionValue("caption"),
                    Label: context.GetOptionValue("label"),
                    FigureNumber: context.GetOptionValue("number"),
                    Category: context.GetOptionValue("category"),
                    MoveIndex: moveIdx),
                context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            CliCommandHelpers.WriteOutput(context, res.Value, $"Patched {res.Value.EntityKind} '{res.Value.TargetId}'.");
            return ExitCodes.Success;
        }

        private async Task<int> HandleRemoveTargetAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf rm <docId|figureId> [--json]", context.GlobalOptions.Json);

            var res = await deleteTargetHandler.HandleAsync(new DeleteTargetCommand(context.PositionalArgs[1].Trim()), context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            CliCommandHelpers.WriteOutput(context, res.Value, $"Removed {res.Value.EntityKind} '{res.Value.DeletedId}'.");
            return ExitCodes.Success;
        }

        private async Task<int> HandleCheckDocumentAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf check <docId> [--json]", context.GlobalOptions.Json);

            var docId = context.PositionalArgs[1].Trim();
            var res = await lintDocumentHandler.HandleAsync(new LintDocumentQuery(docId), context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var v = res.Value;
            CliCommandHelpers.WriteOutput(
                context,
                v,
                $"Checked '{v.TargetId}': clean={v.IsClean}, errors={v.ErrorCount}, warnings={v.WarningCount}.");
            return v.ErrorCount == 0 ? ExitCodes.Success : ExitCodes.ValidationError;
        }

        private async Task<int> HandleMasksAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 2)
                return CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    "Usage: mby pdf masks <figureId> [auto|list|add|rm|clear] [--rect x,y,w,h | --poly x1,y1;x2,y2;...] [--label ...] [--style solid|blur|pixelate|whiteout] [--color #RRGGBB] [--index <n>]",
                    context.GlobalOptions.Json);

            var figureId = context.PositionalArgs[1].Trim();
            var action = context.PositionalArgs.Count >= 3
                ? context.PositionalArgs[2].Trim().ToLowerInvariant()
                : "auto";

            if (context.PositionalArgs.Count == 2)
            {
                var warnings = await CollectRuntimeWarningsAsync(context);
                var res = await pdfExtraction.AutoMaskFigureAsync(figureId, ct: context.CancellationToken);
                if (!res.IsSuccess)
                    return res.ToExitCode(context.Console, context.GlobalOptions.Json);

                CliCommandHelpers.WriteOutput(
                    context,
                    new
                    {
                        figureId,
                        masks = res.Value,
                        warnings = warnings.Count > 0 ? warnings : null
                    },
                    $"Detected {res.Value.Count} mask box(es) for '{figureId}'.");
                return ExitCodes.Success;
            }

            switch (action)
            {
                case "auto":
                {
                    var res = await autoMaskFigureLabelsHandler.HandleAsync(
                        new AutoMaskFigureLabelsCommand(
                            figureId,
                            MatchPatterns: context.GetOptionValue("match"),
                            Style: context.GetOptionValue("style"),
                            ColorHex: context.GetOptionValue("color")),
                        context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, $"Auto-added {res.Value.AddedCount} mask(s) to '{figureId}' (total={res.Value.TotalMasks}).");
                    return ExitCodes.Success;
                }
                case "list" or "ls":
                {
                    var res = await listFigureMasksHandler.HandleAsync(new ListFigureMasksQuery(figureId), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, $"Figure '{figureId}': {res.Value.SavedMasks.Count} saved mask(s), {res.Value.DetectedLabels.Count} detected label(s).");
                    return ExitCodes.Success;
                }
                case "add":
                {
                    var rawPoly = context.GetOptionValue("poly");
                    var rawRect = context.GetOptionValue("rect") ?? context.GetOptionValue("box");
                    IReadOnlyList<PdfPoint>? polygon = null;
                    BoundingBox box = new(0, 0, 1, 1);

                    if (!string.IsNullOrWhiteSpace(rawPoly))
                    {
                        if (!TryParsePolygon(rawPoly, out polygon, out var polyErr))
                            return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", polyErr!, context.GlobalOptions.Json);
                    }
                    else if (!string.IsNullOrWhiteSpace(rawRect))
                    {
                        if (!TryParseBox(rawRect, out box, out var rectErr))
                            return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", rectErr!, context.GlobalOptions.Json);
                    }
                    else
                    {
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Provide either --rect x,y,w,h or --poly x1,y1;x2,y2;... to add a mask.", context.GlobalOptions.Json);
                    }

                    var res = await addFigureMaskHandler.HandleAsync(
                        new AddFigureMaskCommand(
                            Address: figureId,
                            X: box.X,
                            Y: box.Y,
                            Width: box.Width,
                            Height: box.Height,
                            LabelText: context.GetOptionValue("label"),
                            Style: context.GetOptionValue("style"),
                            ColorHex: context.GetOptionValue("color"),
                            Polygon: polygon),
                        context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, $"Added mask #{res.Value.AddedMask.Index} to '{figureId}' (total={res.Value.TotalMasks}).");
                    return ExitCodes.Success;
                }
                case "rm" or "remove" or "delete":
                {
                    int? maskIndex = null;
                    if (context.PositionalArgs.Count >= 4 && int.TryParse(context.PositionalArgs[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int posIdx))
                        maskIndex = posIdx;
                    else if (!CliCommandHelpers.TryParseOptionalIntOption(context, "index", 1, 100000, out maskIndex, out var idxErr))
                        return idxErr!.Value;

                    if (!maskIndex.HasValue || maskIndex.Value < 1)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Provide 1-based mask index via positional arg or --index <n>.", context.GlobalOptions.Json);

                    var res = await removeFigureMaskHandler.HandleAsync(new RemoveFigureMaskCommand(figureId, maskIndex.Value), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, $"Removed mask #{maskIndex.Value} from '{figureId}' (remaining={res.Value.RemainingMasks}).");
                    return ExitCodes.Success;
                }
                case "clear":
                {
                    var res = await clearFigureMasksHandler.HandleAsync(new ClearFigureMasksCommand(figureId), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, $"Cleared {res.Value.ClearedCount} mask(s) from '{figureId}'.");
                    return ExitCodes.Success;
                }
                default:
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unknown masks action '{action}'. Use 'auto', 'list', 'add', 'rm', or 'clear'.", context.GlobalOptions.Json);
            }
        }
    }
}
