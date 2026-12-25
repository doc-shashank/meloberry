using System.Globalization;
using Meloberry.Application.Pdf.Analysis;
using Meloberry.Application.Pdf.Configuration;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.Pdf.Extraction;
using Meloberry.Application.Pdf.Models;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Pdf.Documents;

namespace Meloberry.Cli.Commands;

public sealed partial class PdfCliCommand
{
    public sealed partial class Handler
    {
        private async Task<int> HandleUninstallAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 1)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf uninstall [--keep-model] [--json]", context.GlobalOptions.Json);

            var res = await uninstallRuntimeHandler.HandleAsync(
                new UninstallRuntimeCommand(KeepModel: context.HasFlag("keep-model")),
                context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var v = res.Value;
            CliCommandHelpers.WriteOutput(
                context,
                v,
                $"Uninstalled ONNX runtime (removedFiles={v.RemovedFileCount}, freedBytes={v.FreedBytes}, modelRemoved={v.RemovedPretrainedModel}).");
            return ExitCodes.Success;
        }

        private async Task<int> HandleRenderAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf render <pdfPath|docId> [--pages 1-3|all] [--dpi 150] [--format png|jpg] [--overlay] [-o dir]", context.GlobalOptions.Json);

            var rawTarget = context.PositionalArgs[1].Trim();
            var workspace = Path.TrimEndingDirectorySeparator(workingDirectoryProvider.NormalizeDirectoryPath(context.GetOptionValue("workspace")));
            var resolvedPdf = File.Exists(rawTarget)
                ? Path.GetFullPath(rawTarget)
                : (Directory.Exists(workspace) && File.Exists(Path.Combine(workspace, rawTarget))
                    ? Path.GetFullPath(Path.Combine(workspace, rawTarget))
                    : rawTarget);
            string docId = resolvedPdf;

            if (File.Exists(resolvedPdf) || (!AddressResolver.LooksLikeEntityIdAddress(rawTarget) && rawTarget.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)))
            {
                var ingestRes = await coreIngestPdfHandler.HandleAsync(
                    new IngestPdfCommand(TargetPath: Path.GetFullPath(resolvedPdf), RetainDatabase: true),
                    context.CancellationToken);
                if (!ingestRes.IsSuccess)
                    return ingestRes.ToExitCode(context.Console, context.GlobalOptions.Json);
                docId = ingestRes.Value.Id;
            }

            int? dpi = null;
            if (TryParseOptionalInt(context, "dpi", 72, 600, out dpi, out var dpiErr))
                return dpiErr!.Value;

            var format = (context.GetOptionValue("format") ?? "png").Trim().ToLowerInvariant();
            var outDir = context.GetOptionValue("out");
            bool overlay = context.HasFlag("overlay");
            var rawPages = context.GetOptionValue("pages");

            if (string.IsNullOrWhiteSpace(rawPages) || rawPages.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                var res = await renderPagesHandler.HandleAsync(
                    new RenderPagesCommand(docId, PageNumber: null, RenderAll: true, OutputDirectory: outDir, Format: format, Dpi: dpi, Overlay: overlay),
                    context.CancellationToken);
                if (!res.IsSuccess)
                    return res.ToExitCode(context.Console, context.GlobalOptions.Json);

                CliCommandHelpers.WriteOutput(context, res.Value, $"Rendered {res.Value.RenderedCount} page(s) of '{docId}' into '{res.Value.OutputDirectory}'.");
                return ExitCodes.Success;
            }

            var pageNumbers = ParsePageRange(rawPages);
            if (pageNumbers.Count == 0)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --pages range '{rawPages}'. Use e.g. '1', '1-3', '2,4-6', or 'all'.", context.GlobalOptions.Json);

            var allArtifacts = new List<RenderedPageArtifact>();
            RenderPagesResponse? lastResp = null;
            foreach (var p in pageNumbers)
            {
                var res = await renderPagesHandler.HandleAsync(
                    new RenderPagesCommand(docId, PageNumber: p, RenderAll: false, OutputDirectory: outDir, Format: format, Dpi: dpi, Overlay: overlay),
                    context.CancellationToken);
                if (!res.IsSuccess)
                    return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                lastResp = res.Value;
                allArtifacts.AddRange(res.Value.Artifacts);
            }

            var combined = lastResp! with { RenderedCount = allArtifacts.Count, Artifacts = allArtifacts };
            CliCommandHelpers.WriteOutput(context, combined, $"Rendered {combined.RenderedCount} page(s) of '{docId}' into '{combined.OutputDirectory}'.");
            return ExitCodes.Success;
        }

        private async Task<int> HandleListDocsAsync(CliInvocationContext context)
        {
            var dir = context.GetOptionValue("dir");
            var res = await listDocumentsHandler.HandleAsync(new ListDocumentsQuery(dir), context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var docs = res.Value;
            CliCommandHelpers.WriteOutput(
                context,
                new { count = docs.Count, documents = docs },
                docs.Count == 0 ? "No indexed PDF documents found." : $"Found {docs.Count} indexed PDF document(s).");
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

            if (TryParseOptionalInt(context, "page", 1, 100000, out int? page, out var pageErr))
                return pageErr!.Value;

            double? minConf = null;
            var rawMinConf = context.GetOptionValue("min-conf");
            if (!string.IsNullOrWhiteSpace(rawMinConf))
            {
                if (!double.TryParse(rawMinConf, NumberStyles.Float, CultureInfo.InvariantCulture, out double mc) || mc < 0 || mc > 1)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --min-conf '{rawMinConf}'. Provide a number in [0..1].", context.GlobalOptions.Json);
                minConf = mc;
            }

            var res = await getTargetHandler.HandleAsync(
                new GetTargetQuery(context.PositionalArgs[1].Trim(), view, page, context.GetOptionValue("category"), minConf),
                context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var v = res.Value;
            CliCommandHelpers.WriteOutput(context, v, $"Target '{v.DocumentId}' ({v.Target}, view={v.View}).");
            return ExitCodes.Success;
        }

        private async Task<int> HandleAddFigureAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf add <docId> --page <n> --box <x,y,w,h> [--category ...] [--number ...] [--label ...] [--caption ...]", context.GlobalOptions.Json);

            if (TryParseOptionalInt(context, "page", 1, 100000, out int? page, out var pageErr))
                return pageErr!.Value;
            if (!page.HasValue)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Missing required --page <n> option.", context.GlobalOptions.Json);

            var rawBox = context.GetOptionValue("box");
            if (!TryParseBox(rawBox, out var box, out var boxMsg))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", boxMsg!, context.GlobalOptions.Json);

            if (TryParseOptionalInt(context, "index", 1, 100000, out int? idx, out var idxErr))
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

            if (TryParseOptionalInt(context, "move", 1, 100000, out int? moveIdx, out var moveErr))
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

            // Bare `mby pdf masks <figureId>` preserves legacy auto-mask normalized boxes contract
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
                    else if (TryParseOptionalInt(context, "index", 1, 100000, out maskIndex, out var idxErr))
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

        private async Task<int> HandleModelAsync(CliInvocationContext context)
        {
            var action = context.PositionalArgs.Count >= 2 ? context.PositionalArgs[1].Trim().ToLowerInvariant() : "info";
            var role = context.GetOptionValue("role");

            switch (action)
            {
                case "info" or "status":
                {
                    var res = await getModelInfoHandler.HandleAsync(new GetModelInfoQuery(), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, $"Active model: {res.Value.ModelName} (conf={res.Value.ConfidenceThreshold}, iou={res.Value.IouThreshold}, engine={res.Value.InferenceEngine}).");
                    return ExitCodes.Success;
                }
                case "set":
                {
                    if (context.PositionalArgs.Count != 3)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf model set <onnxPath> [--role layout|segmentation|text-det] [--confidence 0..1] [--iou 0..1]", context.GlobalOptions.Json);

                    if (!CliCommandHelpers.TryParseConfidenceOption(context, out double? conf, out int? confErr))
                        return confErr!.Value;
                    if (TryParseOptionalDouble(context, "iou", 0.1, 0.95, out double? iou, out var iouErr))
                        return iouErr!.Value;

                    var res = await setModelHandler.HandleAsync(new SetModelCommand(context.PositionalArgs[2].Trim(), conf, iou, role), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, $"Updated ONNX model ({role ?? "layout"}): {res.Value.ModelName}.");
                    return ExitCodes.Success;
                }
                case "threshold":
                {
                    double? conf = null;
                    if (context.PositionalArgs.Count >= 3 && double.TryParse(context.PositionalArgs[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double posConf))
                        conf = posConf;
                    else if (!CliCommandHelpers.TryParseConfidenceOption(context, out conf, out int? confErr))
                        return confErr!.Value;

                    if (!conf.HasValue)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf model threshold <0.05..0.99> [--iou <0.1..0.95>] [--role layout|segmentation|text-det]", context.GlobalOptions.Json);

                    if (TryParseOptionalDouble(context, "iou", 0.1, 0.95, out double? iou, out var iouErr))
                        return iouErr!.Value;

                    var res = await setModelThresholdHandler.HandleAsync(new SetModelThresholdCommand(conf.Value, iou, role), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, $"Updated thresholds: confidence={res.Value.ConfidenceThreshold}, iou={res.Value.IouThreshold}.");
                    return ExitCodes.Success;
                }
                case "reset":
                {
                    var res = await resetModelHandler.HandleAsync(new ResetModelCommand(role), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, $"Reset model ({role ?? "layout"}) to default ({res.Value.ModelName}).");
                    return ExitCodes.Success;
                }
                default:
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unknown model subcommand '{action}'. Use 'info', 'set', 'threshold', or 'reset'.", context.GlobalOptions.Json);
            }
        }

        private async Task<int> HandleConfigAsync(CliInvocationContext context)
        {
            var action = context.PositionalArgs.Count >= 2 ? context.PositionalArgs[1].Trim().ToLowerInvariant() : "get";
            switch (action)
            {
                case "get" or "show":
                {
                    var res = await getPdfDefaultsHandler.HandleAsync(new GetPdfDefaultsQuery(), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, $"PDF defaults: format={res.Value.Format}, dpi={res.Value.Dpi}, maskStyle={res.Value.MaskStyle}, provider={res.Value.DefaultProvider}.");
                    return ExitCodes.Success;
                }
                case "set":
                {
                    if (TryParseOptionalInt(context, "dpi", 72, 600, out int? dpi, out var dpiErr)) return dpiErr!.Value;
                    if (TryParseOptionalInt(context, "padding", 0, 100, out int? pad, out var padErr)) return padErr!.Value;
                    if (TryParseOptionalInt(context, "mask-padding", 0, 20, out int? mpad, out var mpadErr)) return mpadErr!.Value;

                    if (TryResolveBoolToggle(context, "include-caption", "no-include-caption", out bool? includeCaption, out var bErr)) return bErr!.Value;
                    if (TryResolveBoolToggle(context, "include-metadata", "no-include-metadata", out bool? includeMetadata, out bErr)) return bErr!.Value;
                    if (TryResolveBoolToggle(context, "tight-bounds", "no-tight-bounds", out bool? tightBounds, out bErr)) return bErr!.Value;
                    if (TryResolveBoolToggle(context, "extract-contour", "no-extract-contour", out bool? extractContour, out bErr)) return bErr!.Value;
                    if (TryResolveBoolToggle(context, "auto-install", "no-auto-install", out bool? autoInstall, out bErr)) return bErr!.Value;
                    if (TryResolveBoolToggle(context, "offline", "no-offline", out bool? offlineByDefault, out bErr)) return bErr!.Value;
                    if (TryResolveBoolToggle(context, "tight-label-masks", "no-tight-label-masks", out bool? tightLabelMasks, out bErr)) return bErr!.Value;
                    if (TryResolveBoolToggle(context, "coords", "no-coords", out bool? emitCoords, out bErr)) return bErr!.Value;
                    if (TryResolveBoolToggle(context, "split-panels", "no-split-panels", out bool? splitPanels, out bErr)) return bErr!.Value;
                    if (TryResolveBoolToggle(context, "preserve-vectors", "no-preserve-vectors", out bool? preserveVectors, out bErr)) return bErr!.Value;

                    var cmd = new UpdatePdfDefaultsCommand(
                        Format: context.GetOptionValue("format"),
                        Dpi: dpi,
                        Quality: context.GetOptionValue("quality"),
                        PaddingPx: pad,
                        IncludeCaption: includeCaption,
                        IncludeMetadata: includeMetadata,
                        TightBounds: tightBounds,
                        ExtractContour: extractContour,
                        MaskStyle: context.GetOptionValue("mask-style") ?? context.GetOptionValue("style"),
                        MaskColorHex: context.GetOptionValue("mask-color") ?? context.GetOptionValue("color"),
                        MaskMode: context.GetOptionValue("mask-mode"),
                        DefaultProvider: context.GetOptionValue("provider"),
                        AutoInstallRuntime: autoInstall,
                        OfflineByDefault: offlineByDefault,
                        TightLabelMasks: tightLabelMasks,
                        MaskPaddingPx: mpad,
                        EmitCoords: emitCoords,
                        TableFormat: context.GetOptionValue("table-format"),
                        SplitPanels: splitPanels,
                        PreserveVectors: preserveVectors);

                    var res = await updatePdfDefaultsHandler.HandleAsync(cmd, context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, $"Updated PDF defaults (format={res.Value.Format}, dpi={res.Value.Dpi}, provider={res.Value.DefaultProvider}).");
                    return ExitCodes.Success;
                }
                case "reset":
                {
                    var res = await resetPdfDefaultsHandler.HandleAsync(new ResetPdfDefaultsCommand(), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, "Reset PDF extraction defaults.");
                    return ExitCodes.Success;
                }
                default:
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unknown config subcommand '{action}'. Use 'get', 'set', or 'reset'.", context.GlobalOptions.Json);
            }
        }

        private async Task<int> HandleCacheAsync(CliInvocationContext context)
        {
            var action = context.PositionalArgs.Count >= 2 ? context.PositionalArgs[1].Trim().ToLowerInvariant() : "status";
            switch (action)
            {
                case "status":
                {
                    var res = await getCacheStatusHandler.HandleAsync(new GetCacheStatusQuery(), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    var v = res.Value;
                    CliCommandHelpers.WriteOutput(context, v, $"PDF cache: {v.CachedDocumentCount} doc(s), {v.TotalBytes} byte(s) in '{v.CacheDirectory}'.");
                    return ExitCodes.Success;
                }
                case "clear":
                {
                    var res = await clearCacheHandler.HandleAsync(new ClearCacheCommand(IncludeProjects: context.HasFlag("include-projects")), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    var v = res.Value;
                    CliCommandHelpers.WriteOutput(context, v, $"Cleared {v.RemovedDocuments} cached doc(s) ({v.FreedBytes} byte(s) freed).");
                    return ExitCodes.Success;
                }
                default:
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unknown cache subcommand '{action}'. Use 'status' or 'clear'.", context.GlobalOptions.Json);
            }
        }

        private static bool TryResolveBoolToggle(
            CliInvocationContext context,
            string positiveFlag,
            string negativeFlag,
            out bool? value,
            out int? errorExit)
        {
            value = null;
            errorExit = null;
            bool pos = context.HasFlag(positiveFlag);
            bool neg = context.HasFlag(negativeFlag);
            if (pos && neg)
            {
                errorExit = CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    $"Cannot specify both '--{positiveFlag}' and '--{negativeFlag}' together.",
                    context.GlobalOptions.Json);
                return true;
            }
            if (pos) value = true;
            else if (neg) value = false;
            return false;
        }

        private static bool TryParseOptionalInt(CliInvocationContext context, string optionName, int min, int max, out int? value, out int? errorExit)
        {
            value = null;
            errorExit = null;
            var raw = context.GetOptionValue(optionName);
            if (string.IsNullOrWhiteSpace(raw)) return false;

            if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) || parsed < min || parsed > max)
            {
                errorExit = CliResultExtensions.WriteValidationError(
                    context.Console, "Cli.InvalidArgs", $"Invalid --{optionName} '{raw}'. Provide an integer between {min} and {max}.", context.GlobalOptions.Json);
                return true;
            }
            value = parsed;
            return false;
        }

        private static bool TryParseOptionalDouble(CliInvocationContext context, string optionName, double min, double max, out double? value, out int? errorExit)
        {
            value = null;
            errorExit = null;
            var raw = context.GetOptionValue(optionName);
            if (string.IsNullOrWhiteSpace(raw)) return false;

            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) || parsed < min || parsed > max)
            {
                errorExit = CliResultExtensions.WriteValidationError(
                    context.Console, "Cli.InvalidArgs", $"Invalid --{optionName} '{raw}'. Provide a number between {min} and {max}.", context.GlobalOptions.Json);
                return true;
            }
            value = parsed;
            return false;
        }

        private static bool TryParseBox(string? raw, out BoundingBox box, out string? error)
        {
            box = new BoundingBox(0, 0, 1, 1);
            error = null;
            if (string.IsNullOrWhiteSpace(raw))
            {
                error = "Missing bounding box coordinates (expected x,y,w,h in PDF points).";
                return false;
            }

            var parts = raw.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length != 4 ||
                !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) ||
                !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y) ||
                !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double w) ||
                !double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double h))
            {
                error = $"Invalid bounding box '{raw}'. Expected four comma-separated numbers: x,y,w,h.";
                return false;
            }

            var res = BoundingBox.Create(x, y, w, h);
            if (!res.IsSuccess)
            {
                error = res.Error!.Description;
                return false;
            }
            box = res.Value;
            return true;
        }

        private static bool TryParsePolygon(string raw, out IReadOnlyList<PdfPoint>? points, out string? error)
        {
            points = null;
            error = null;
            var list = new List<PdfPoint>();
            foreach (var pair in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var xy = pair.Split(',', StringSplitOptions.TrimEntries);
                if (xy.Length != 2 ||
                    !double.TryParse(xy[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) ||
                    !double.TryParse(xy[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y))
                {
                    error = $"Invalid polygon vertex '{pair}'. Expected format: x1,y1;x2,y2;x3,y3...";
                    return false;
                }
                list.Add(new PdfPoint(x, y));
            }
            if (list.Count < 3)
            {
                error = "Polygon mask requires at least 3 vertices (x1,y1;x2,y2;x3,y3).";
                return false;
            }
            points = list;
            return true;
        }

        private static List<int> ParsePageRange(string raw)
        {
            var pages = new SortedSet<int>();
            foreach (var seg in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var dash = seg.IndexOf('-');
                if (dash > 0)
                {
                    if (int.TryParse(seg[..dash], NumberStyles.Integer, CultureInfo.InvariantCulture, out int a) &&
                        int.TryParse(seg[(dash + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int b) &&
                        a >= 1 && b >= a && b - a < 2000)
                    {
                        for (int p = a; p <= b; p++) pages.Add(p);
                    }
                    else return [];
                }
                else if (int.TryParse(seg, NumberStyles.Integer, CultureInfo.InvariantCulture, out int single) && single >= 1)
                {
                    pages.Add(single);
                }
                else return [];
            }
            return [.. pages];
        }
    }
}
