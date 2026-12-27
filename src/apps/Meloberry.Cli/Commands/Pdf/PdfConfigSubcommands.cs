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

        private async Task<int> HandleCacheAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf cache clear [--include-projects]", context.GlobalOptions.Json);

            var action = context.PositionalArgs[1].Trim().ToLowerInvariant();
            if (action != "clear")
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Unknown cache subcommand '{action}'. Use 'clear' (inspect cache status via 'mby pdf runtime status').", context.GlobalOptions.Json);

            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf cache clear [--include-projects]", context.GlobalOptions.Json);

            var res = await clearCacheHandler.HandleAsync(new ClearCacheCommand(IncludeProjects: context.HasFlag("include-projects")), context.CancellationToken);
            if (!res.IsSuccess) return res.ToExitCode(context.Console, context.GlobalOptions.Json);
            var v = res.Value;
            CliCommandHelpers.WriteOutput(context, v, $"Cleared {v.RemovedDocuments} cached doc(s) ({v.FreedBytes} byte(s) freed).");
            return ExitCodes.Success;
        }
    }
}
