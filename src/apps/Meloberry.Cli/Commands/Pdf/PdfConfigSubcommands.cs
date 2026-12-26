using System.Globalization;
using Meloberry.Application.Pdf.Configuration;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.Pdf.Models;
using Meloberry.Cli.Abstractions;

namespace Meloberry.Cli.Commands;

public sealed partial class PdfCliCommand
{
    public sealed partial class Handler
    {
        private Task<int> HandleRuntimeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 2)
                return Task.FromResult(CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    "Usage: mby pdf runtime <status|install|uninstall> [options]",
                    context.GlobalOptions.Json));

            var action = context.PositionalArgs[1].Trim().ToLowerInvariant();
            return action switch
            {
                "status" => HandleStatusAsync(context),
                "install" => HandleInstallAsync(context),
                "uninstall" => HandleUninstallAsync(context),
                _ => Task.FromResult(CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    $"Unknown pdf runtime action '{action}'. Use 'status', 'install', or 'uninstall'.",
                    context.GlobalOptions.Json))
            };
        }

        private async Task<int> HandleStatusAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    $"Unexpected positional argument '{context.PositionalArgs[2]}' for 'pdf runtime status'.",
                    context.GlobalOptions.Json,
                    hint: "Usage: mby pdf runtime status [--json]");

            var statusRes = await pdfExtraction.GetRuntimeStatusAsync(context.CancellationToken);
            if (!statusRes.IsSuccess)
                return statusRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            var status = statusRes.Value;
            var modelRes = await getModelInfoHandler.HandleAsync(new GetModelInfoQuery(), context.CancellationToken);
            var cacheRes = await getCacheStatusHandler.HandleAsync(new GetCacheStatusQuery(), context.CancellationToken);

            var runtimeReady = status.IsInstalled && status.PretrainedModelInstalled;
            var warnings = BuildWarnings(status);

            if (!context.GlobalOptions.Json)
            {
                foreach (var w in warnings)
                    context.Console.Error.WriteLine($"Warning: {w}");
            }

            object payload;
            if (context.GlobalOptions.Quiet)
            {
                payload = new
                {
                    pdfEngineAvailable = true,
                    pdfRuntimeReady = runtimeReady,
                    status.ActiveInferenceEngine,
                    status.InstalledProvider
                };
            }
            else if (context.GlobalOptions.Verbose)
            {
                payload = new
                {
                    pdfEngineAvailable = true,
                    pdfRuntimeReady = runtimeReady,
                    status.IsInstalled,
                    status.InstalledProvider,
                    status.ActiveInferenceEngine,
                    status.InstalledVersion,
                    status.RuntimeDirectory,
                    status.PretrainedModelInstalled,
                    status.TotalInstalledBytes,
                    status.DiagnosticMessage,
                    model = modelRes.IsSuccess ? modelRes.Value : null,
                    cache = cacheRes.IsSuccess ? cacheRes.Value : null,
                    warnings = warnings.Count > 0 ? warnings : null
                };
            }
            else
            {
                payload = new
                {
                    pdfEngineAvailable = true,
                    pdfRuntimeReady = runtimeReady,
                    status.IsInstalled,
                    status.InstalledProvider,
                    status.ActiveInferenceEngine,
                    status.InstalledVersion,
                    status.PretrainedModelInstalled,
                    status.TotalInstalledBytes,
                    status.DiagnosticMessage,
                    model = modelRes.IsSuccess
                        ? new
                        {
                            modelRes.Value.ModelName,
                            modelRes.Value.IsBuiltIn,
                            modelRes.Value.ConfidenceThreshold,
                            modelRes.Value.IouThreshold
                        }
                        : null,
                    cache = cacheRes.IsSuccess
                        ? new
                        {
                            cacheRes.Value.CachedDocumentCount,
                            cacheRes.Value.TotalBytes
                        }
                        : null,
                    warnings = warnings.Count > 0 ? warnings : null
                };
            }

            CliCommandHelpers.WriteOutput(
                context,
                payload,
                $"PDF Engine: built-in | ONNX Runtime: {(runtimeReady ? $"ready ({status.InstalledProvider})" : "not downloaded")} | Engine: {status.ActiveInferenceEngine}");
            return ExitCodes.Success;
        }

        private async Task<int> HandleInstallAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    $"Unexpected positional argument '{context.PositionalArgs[2]}' for 'pdf runtime install'.",
                    context.GlobalOptions.Json,
                    hint: "Use '--provider <directml|cpu>'");

            var provider = context.GetOptionValue("provider") ?? "directml";
            bool includeModel = !context.HasFlag("skip-model");
            bool force = context.HasFlag("force");

            Action<string>? onProgress = context.GlobalOptions.Json
                ? null
                : line => context.Console.Error.WriteLine(line);

            var res = await pdfExtraction.EnsureRuntimeAsync(provider, includeModel, force, onProgress, context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var status = res.Value;
            var runtimeReady = status.IsInstalled && status.PretrainedModelInstalled;
            CliCommandHelpers.WriteOutput(
                context,
                new
                {
                    pdfEngineAvailable = true,
                    pdfRuntimeReady = runtimeReady,
                    status.IsInstalled,
                    status.InstalledProvider,
                    status.ActiveInferenceEngine,
                    status.PretrainedModelInstalled,
                    status.RuntimeDirectory
                },
                $"PDF ONNX runtime setup finished ({status.InstalledProvider}, modelInstalled={status.PretrainedModelInstalled}).");
            return ExitCodes.Success;
        }

        private async Task<int> HandleUninstallAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf runtime uninstall [--keep-model] [--json]", context.GlobalOptions.Json);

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

        private async Task<int> HandleModelAsync(CliInvocationContext context)
        {
            var action = context.PositionalArgs.Count >= 2 ? context.PositionalArgs[1].Trim().ToLowerInvariant() : "info";

            switch (action)
            {
                case "info":
                {
                    if (context.PositionalArgs.Count > 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf model info", context.GlobalOptions.Json);

                    var res = await getModelInfoHandler.HandleAsync(new GetModelInfoQuery(), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, $"Active model: {res.Value.ModelName} (conf={res.Value.ConfidenceThreshold}, iou={res.Value.IouThreshold}, engine={res.Value.InferenceEngine}).");
                    return ExitCodes.Success;
                }
                case "set":
                {
                    if (context.PositionalArgs.Count != 3)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf model set <onnxPath> [--confidence 0..1] [--iou 0..1]", context.GlobalOptions.Json);

                    if (!CliCommandHelpers.TryParseConfidenceOption(context, out double? conf, out int? confErr))
                        return confErr!.Value;
                    if (!CliCommandHelpers.TryParseOptionalDoubleOption(context, "iou", 0.1, 0.95, out double? iou, out int? iouErr))
                        return iouErr!.Value;

                    var res = await setModelHandler.HandleAsync(new SetModelCommand(context.PositionalArgs[2].Trim(), conf, iou), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, $"Updated ONNX layout model: {res.Value.ModelName}.");
                    return ExitCodes.Success;
                }
                case "threshold":
                {
                    if (context.PositionalArgs.Count is < 2 or > 3)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf model threshold <0.05..0.99> [--iou <0.1..0.95>]", context.GlobalOptions.Json);

                    if (context.PositionalArgs.Count == 3 && context.NamedOptions.ContainsKey("confidence"))
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Specify confidence either as a positional argument or via '--confidence <0.05..0.99>', not both.", context.GlobalOptions.Json);

                    double? conf = null;
                    if (context.PositionalArgs.Count == 3)
                    {
                        if (!double.TryParse(context.PositionalArgs[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double posConf) || !double.IsFinite(posConf) || posConf < 0.05 || posConf > 0.99)
                            return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid confidence threshold '{context.PositionalArgs[2]}'. Pass a number between 0.05 and 0.99.", context.GlobalOptions.Json);
                        conf = posConf;
                    }
                    else if (!CliCommandHelpers.TryParseConfidenceOption(context, out conf, out int? confErr))
                        return confErr!.Value;

                    if (!conf.HasValue)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf model threshold <0.05..0.99> [--iou <0.1..0.95>]", context.GlobalOptions.Json);

                    if (!CliCommandHelpers.TryParseOptionalDoubleOption(context, "iou", 0.1, 0.95, out double? iou, out int? iouErr))
                        return iouErr!.Value;

                    var res = await setModelThresholdHandler.HandleAsync(new SetModelThresholdCommand(conf.Value, iou), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, $"Updated thresholds: confidence={res.Value.ConfidenceThreshold}, iou={res.Value.IouThreshold}.");
                    return ExitCodes.Success;
                }
                case "reset":
                {
                    if (context.PositionalArgs.Count != 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf model reset", context.GlobalOptions.Json);

                    var res = await resetModelHandler.HandleAsync(new ResetModelCommand(), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, $"Reset layout model to default ({res.Value.ModelName}).");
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
                case "get":
                {
                    if (context.PositionalArgs.Count > 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf config get", context.GlobalOptions.Json);

                    var res = await getPdfDefaultsHandler.HandleAsync(new GetPdfDefaultsQuery(), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    CliCommandHelpers.WriteOutput(context, res.Value, $"PDF defaults: format={res.Value.Format}, dpi={res.Value.Dpi}, maskStyle={res.Value.MaskStyle}, provider={res.Value.DefaultProvider}.");
                    return ExitCodes.Success;
                }
                case "set":
                {
                    if (context.PositionalArgs.Count != 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf config set [options]", context.GlobalOptions.Json);
                    if (!CliCommandHelpers.TryParseOptionalIntOption(context, "dpi", 72, 600, out int? dpi, out var dpiErr)) return dpiErr!.Value;
                    if (!CliCommandHelpers.TryParseOptionalIntOption(context, "padding", 0, 100, out int? pad, out var padErr)) return padErr!.Value;
                    if (!CliCommandHelpers.TryParseOptionalIntOption(context, "mask-padding", 0, 20, out int? mpad, out var mpadErr)) return mpadErr!.Value;

                    if (TryResolveBoolToggle(context, "include-caption", "no-include-caption", out bool? includeCaption, out var bErr)) return bErr!.Value;
                    if (TryResolveBoolToggle(context, "include-metadata", "no-include-metadata", out bool? includeMetadata, out bErr)) return bErr!.Value;
                    if (TryResolveBoolToggle(context, "emit-manifest", "no-emit-manifest", out bool? emitManifest, out bErr)) return bErr!.Value;
                    if (TryResolveBoolToggle(context, "tight-bounds", "no-tight-bounds", out bool? tightBounds, out bErr)) return bErr!.Value;
                    if (TryResolveBoolToggle(context, "extract-contour", "no-extract-contour", out bool? extractContour, out bErr)) return bErr!.Value;
                    if (TryResolveBoolToggle(context, "prefer-polygon-masks", "no-prefer-polygon-masks", out bool? preferPolygonMasks, out bErr)) return bErr!.Value;
                    if (TryResolveBoolToggle(context, "auto-install", "no-auto-install", out bool? autoInstall, out bErr)) return bErr!.Value;
                    if (TryResolveBoolToggle(context, "offline", "no-offline", out bool? offlineByDefault, out bErr)) return bErr!.Value;
                    if (TryResolveBoolToggle(context, "exclude-headers-footers", "no-exclude-headers-footers", out bool? excludeHeadersFooters, out bErr)) return bErr!.Value;
                    if (TryResolveBoolToggle(context, "de-hyphenate", "no-de-hyphenate", out bool? deHyphenate, out bErr)) return bErr!.Value;
                    if (TryResolveBoolToggle(context, "normalize-ligatures", "no-normalize-ligatures", out bool? normalizeLigatures, out bErr)) return bErr!.Value;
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
                        EmitManifest: emitManifest,
                        TightBounds: tightBounds,
                        ExtractContour: extractContour,
                        MaskStyle: context.GetOptionValue("mask-style") ?? context.GetOptionValue("style"),
                        MaskColorHex: context.GetOptionValue("mask-color") ?? context.GetOptionValue("color"),
                        MaskMode: context.GetOptionValue("mask-mode"),
                        PreferPolygonMasks: preferPolygonMasks,
                        DefaultProvider: context.GetOptionValue("provider"),
                        AutoInstallRuntime: autoInstall,
                        OfflineByDefault: offlineByDefault,
                        TextFormat: context.GetOptionValue("text-format"),
                        ExcludeHeadersFooters: excludeHeadersFooters,
                        DeHyphenate: deHyphenate,
                        NormalizeLigatures: normalizeLigatures,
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
                    if (context.PositionalArgs.Count != 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf config reset", context.GlobalOptions.Json);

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
                    if (context.PositionalArgs.Count > 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf cache status", context.GlobalOptions.Json);

                    var res = await getCacheStatusHandler.HandleAsync(new GetCacheStatusQuery(), context.CancellationToken);
                    if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
                    var v = res.Value;
                    CliCommandHelpers.WriteOutput(context, v, $"PDF cache: {v.CachedDocumentCount} doc(s), {v.TotalBytes} byte(s) in '{v.CacheDirectory}'.");
                    return ExitCodes.Success;
                }
                case "clear":
                {
                    if (context.PositionalArgs.Count != 2)
                        return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf cache clear [--include-projects]", context.GlobalOptions.Json);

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
    }
}
