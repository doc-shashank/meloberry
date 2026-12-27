using System.Globalization;
using System.Text;
using System.Text.Json;
using Meloberry.Application.Kernel;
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
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf ls [--dir path] [--limit 25] [--all]", context.GlobalOptions.Json);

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
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf outline <docId|pdfPath> [--source auto|bookmarks|headings] [--pages range|all] [-o file]", context.GlobalOptions.Json);

            var source = (context.GetTrimmedOptionValue("source") ?? "auto").ToLowerInvariant();
            if (source is not ("auto" or "bookmarks" or "headings"))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --source '{source}'. Use 'auto', 'bookmarks', or 'headings'.", context.GlobalOptions.Json);

            var (docId, resolveErr) = await ResolveOrIngestDocumentIdAsync(context, context.PositionalArgs[1].Trim(), defaultOffline: true);
            if (resolveErr is not null) return resolveErr.Value;

            var pages = context.GetTrimmedOptionValue("pages");
            var res = await getDocumentOutlineHandler.HandleAsync(
                new GetDocumentOutlineQuery(
                    Target: docId!,
                    IncludeHeadingsFallback: source != "bookmarks",
                    Source: source,
                    Pages: pages),
                context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var warnings = await CollectRuntimeWarningsAsync(context);
            var v = res.Value;
            string? writtenPath = null;
            var outFile = context.GetTrimmedOptionValue("out");
            if (!string.IsNullOrWhiteSpace(outFile))
            {
                var body = outFile.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                    ? JsonSerializer.Serialize(v, MeloberryJsonOptions.IndentedCamelCase) + "\n"
                    : FormatOutlineMarkdown(v) + "\n";
                var writeRes = await WriteTextOutputFileAsync(outFile, body, context.CancellationToken);
                if (!writeRes.IsSuccess)
                    return writeRes.ToExitCode(context.Console, context.GlobalOptions.Json);
                writtenPath = writeRes.Value;
            }

            object payload = context.GlobalOptions.Quiet
                ? new
                {
                    v.DocumentId,
                    v.Title,
                    v.PageCount,
                    source,
                    v.HasNativeBookmarks,
                    nodeCount = v.Nodes.Count,
                    outputPath = writtenPath,
                    warnings = warnings.Count > 0 ? warnings : null
                }
                : writtenPath is not null
                    ? new
                    {
                        v.DocumentId,
                        v.Title,
                        v.PageCount,
                        source,
                        v.HasNativeBookmarks,
                        nodeCount = v.Nodes.Count,
                        outputPath = writtenPath,
                        v.Nodes,
                        warnings = warnings.Count > 0 ? warnings : null
                    }
                    : new
                    {
                        v.DocumentId,
                        v.Title,
                        v.PageCount,
                        v.HasNativeBookmarks,
                        v.Nodes,
                        warnings = warnings.Count > 0 ? warnings : null
                    };

            var humanText = writtenPath is not null
                ? $"Wrote outline for '{v.Title}' ({v.DocumentId}, {v.Nodes.Count} top-level node(s)) to '{writtenPath}'."
                : $"Outline for '{v.Title}' ({v.DocumentId}): {v.Nodes.Count} top-level node(s), nativeBookmarks={v.HasNativeBookmarks}.";
            CliCommandHelpers.WriteOutput(context, payload, humanText);
            return ExitCodes.Success;
        }

        private async Task<int> HandleOcrAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf ocr <figureId> [--dpi 200]", context.GlobalOptions.Json);

            if (!CliCommandHelpers.TryParseBoundedIntOption(context, "dpi", 100, 360, 200, out int dpi, out var dpiErr))
                return dpiErr!.Value;

            var res = await runFigureOcrHandler.HandleAsync(
                new RunFigureOcrCommand(
                    Address: context.PositionalArgs[1].Trim(),
                    SaveAsMasks: false,
                    Dpi: dpi),
                context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var v = res.Value;
            object payload = context.GlobalOptions.Quiet
                ? new { v.FigureId, v.PageNumber, v.Engine, boxCount = v.Boxes.Count }
                : v;
            CliCommandHelpers.WriteOutput(context, payload, $"OCR ({v.Engine}) on '{v.FigureId}': detected {v.Boxes.Count} box(es).");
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

        private async Task<int> HandleMasksAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 3)
                return CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    "Usage: mby pdf masks <auto|list|add|rm|clear> <figureId> [options]",
                    context.GlobalOptions.Json);

            var action = context.PositionalArgs[1].Trim().ToLowerInvariant();
            var figureId = context.PositionalArgs[2].Trim();

            switch (action)
            {
                case "auto":
                {
                    if (context.PositionalArgs.Count != 3)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf masks auto <figureId> [--match text] [--ocr] [--dpi 100..360] [--mask-style solid|blur|pixelate|whiteout] [--mask-color #RRGGBB]", context.GlobalOptions.Json);

                    if (!CliCommandHelpers.TryParseBoundedIntOption(context, "dpi", 100, 360, 200, out int dpi, out var dpiErr))
                        return dpiErr!.Value;

                    var res = await autoMaskFigureLabelsHandler.HandleAsync(
                        new AutoMaskFigureLabelsCommand(
                            figureId,
                            MatchPatterns: context.GetOptionValue("match"),
                            Style: context.GetOptionValue("mask-style"),
                            ColorHex: context.GetOptionValue("mask-color"),
                            UseOcrFallback: true,
                            ForceOcr: context.HasFlag("ocr"),
                            Dpi: dpi),
                        context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, $"Auto-added {res.Value.AddedCount} mask(s) to '{figureId}' (total={res.Value.TotalMasks}).");
                    return ExitCodes.Success;
                }
                case "list":
                {
                    if (context.PositionalArgs.Count != 3)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf masks list <figureId>", context.GlobalOptions.Json);

                    var res = await listFigureMasksHandler.HandleAsync(new ListFigureMasksQuery(figureId), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, $"Figure '{figureId}': {res.Value.SavedMasks.Count} saved mask(s), {res.Value.DetectedLabels.Count} detected label(s).");
                    return ExitCodes.Success;
                }
                case "add":
                {
                    if (context.PositionalArgs.Count != 3)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf masks add <figureId> (--box <x,y,w,h> | --poly <x1,y1;x2,y2;...>) [--label text] [--mask-style mode] [--mask-color #RRGGBB]", context.GlobalOptions.Json);

                    bool hasPoly = context.NamedOptions.ContainsKey("poly");
                    bool hasBox = context.NamedOptions.ContainsKey("box");
                    if (hasPoly && hasBox)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Cannot combine '--poly' with '--box'. Provide only one mask geometry.", context.GlobalOptions.Json);

                    var rawPoly = context.GetOptionValue("poly");
                    var rawBox = context.GetOptionValue("box");
                    IReadOnlyList<PdfPoint>? polygon = null;
                    BoundingBox box = new(0, 0, 1, 1);

                    if (hasPoly)
                    {
                        if (string.IsNullOrWhiteSpace(rawPoly))
                            return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Option '--poly' cannot be empty.", context.GlobalOptions.Json);
                        if (!TryParsePolygon(rawPoly, out polygon, out var polyErr))
                            return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", polyErr ?? "Invalid polygon coordinates.", context.GlobalOptions.Json);
                    }
                    else if (hasBox)
                    {
                        if (string.IsNullOrWhiteSpace(rawBox))
                            return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Option '--box' cannot be empty.", context.GlobalOptions.Json);
                        if (!TryParseBox(rawBox, out box, out var boxErr))
                            return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", boxErr ?? "Invalid bounding box coordinates.", context.GlobalOptions.Json);
                    }
                    else
                    {
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Provide either --box x,y,w,h or --poly x1,y1;x2,y2;... to add a mask.", context.GlobalOptions.Json);
                    }

                    var res = await addFigureMaskHandler.HandleAsync(
                        new AddFigureMaskCommand(
                            Address: figureId,
                            X: box.X,
                            Y: box.Y,
                            Width: box.Width,
                            Height: box.Height,
                            LabelText: context.GetOptionValue("label"),
                            Style: context.GetOptionValue("mask-style"),
                            ColorHex: context.GetOptionValue("mask-color"),
                            Polygon: polygon),
                        context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, $"Added mask #{res.Value.AddedMask.Index} to '{figureId}' (total={res.Value.TotalMasks}).");
                    return ExitCodes.Success;
                }
                case "rm":
                {
                    if (context.PositionalArgs.Count != 4)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf masks rm <figureId> <index>", context.GlobalOptions.Json);

                    if (!int.TryParse(context.PositionalArgs[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int maskIndex) || maskIndex < 1)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid 1-based mask index '{context.PositionalArgs[3]}'.", context.GlobalOptions.Json);

                    var res = await removeFigureMaskHandler.HandleAsync(new RemoveFigureMaskCommand(figureId, maskIndex), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, $"Removed mask #{maskIndex} from '{figureId}' (remaining={res.Value.RemainingMasks}).");
                    return ExitCodes.Success;
                }
                case "clear":
                {
                    if (context.PositionalArgs.Count != 3)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf masks clear <figureId>", context.GlobalOptions.Json);

                    var res = await clearFigureMasksHandler.HandleAsync(new ClearFigureMasksCommand(figureId), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, $"Cleared {res.Value.ClearedCount} mask(s) from '{figureId}'.");
                    return ExitCodes.Success;
                }
                default:
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unknown masks action '{action}'. Use 'auto', 'list', 'add', 'rm', or 'clear'.", context.GlobalOptions.Json);
            }
        }

        private static string FormatOutlineMarkdown(DocumentOutlineResponse outline)
        {
            if (outline.Nodes.Count == 0)
                return "No outline nodes detected.";

            var sb = new StringBuilder();
            static void AppendNodes(StringBuilder builder, IReadOnlyList<DocumentOutlineNodeDto> nodes)
            {
                foreach (var n in nodes)
                {
                    var hashes = new string('#', Math.Clamp(n.Level, 1, 6));
                    var pageRange = n.StartPage == n.EndPage ? $"p.{n.StartPage}" : $"pp.{n.StartPage}-{n.EndPage}";
                    builder.AppendLine($"{hashes} {n.Title} ({pageRange})");
                    if (n.Children.Count > 0)
                        AppendNodes(builder, n.Children);
                }
            }
            AppendNodes(sb, outline.Nodes);
            return sb.ToString().TrimEnd();
        }
    }
}
