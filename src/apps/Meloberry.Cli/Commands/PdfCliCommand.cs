using System.Globalization;
using System.Text;
using Meloberry.Application.Abstractions;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Common;

namespace Meloberry.Cli.Commands;

public sealed class PdfCliCommand : CliCommand
{
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "skip-model", "include-caption", "obfuscate-labels", "no-signal"
    };

    private static readonly HashSet<string> AllowedValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "workspace", "confidence", "out-subdir", "provider", "format"
    };

    public PdfCliCommand()
        : base(new CommandDescriptor(
            Verb: "pdf",
            Usage: "pdf <status|install|index|extract|masks> [args...] [--workspace dir] [--json]",
            Description: "Thin WinRT-free PDF figure extraction facade over standalone melomg.exe.",
            HandlerType: typeof(Handler),
            AllowedFlagOptions: AllowedFlags,
            AllowedValueOptions: AllowedValues,
            Prerequisites: "Requires standalone melomg.exe (installed via Meloberry Suite/MELOMG installer or MELOMG_EXE). Run 'mby pdf install' to download the ONNX runtime and model.",
            OptionsHelp:
            [
                "--workspace <dir>       Target workspace directory (defaults to CWD).",
                "--confidence <0..1>     Detection confidence threshold override.",
                "--out-subdir <subdir>   Output subdirectory inside workspace (default: assets).",
                "--format <png|jpg>      Output image format for extract (default: png).",
                "--provider <dirml|cpu>  ONNX execution provider for 'pdf install' (default: directml).",
                "--skip-model            Skip pretrained YOLO model download during 'pdf install'.",
                "--include-caption       Include figure caption region when extracting.",
                "--obfuscate-labels      Obfuscate detected text labels on extracted figures.",
                "--no-signal             Suppress .meloberry/events.jsonl assets_updated emission."
            ],
            Examples:
            [
                "mby pdf status --json",
                "mby pdf install --provider directml --json",
                "mby pdf index ./chapter1.pdf --workspace . --json",
                "mby pdf extract ./chapter1.pdf \"Figure 1.2\" --workspace . --json",
                "mby pdf masks fig_abc123 --json"
            ]))
    {
    }

    public sealed class Handler(
        IPdfFigureExtractionPort pdfExtraction,
        IWorkingDirectoryProvider workingDirectoryProvider,
        IBuildSignalWriter? signalWriter = null,
        ISignalPolicy? signalPolicy = null) : ICommandHandler
    {
        public async Task<int> InvokeAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 1)
            {
                return CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.InvalidArgs",
                    $"Usage: {new PdfCliCommand().Descriptor.Usage}",
                    context.GlobalOptions.Json);
            }

            var sub = context.PositionalArgs[0].Trim().ToLowerInvariant();
            switch (sub)
            {
                case "status":
                    return await HandleStatusAsync(context);
                case "install":
                    return await HandleInstallAsync(context);
                case "index":
                    return await HandleIndexAsync(context);
                case "extract":
                    return await HandleExtractAsync(context);
                case "masks":
                    return await HandleMasksAsync(context);
                default:
                    return CliResultExtensions.WriteValidationError(
                        context.Console,
                        "Cli.InvalidArgs",
                        $"Unknown pdf subcommand '{sub}'. Use 'status', 'install', 'index', 'extract', or 'masks'.",
                        context.GlobalOptions.Json);
            }
        }

        private async Task<int> HandleStatusAsync(CliInvocationContext context)
        {
            var statusRes = await pdfExtraction.GetRuntimeStatusAsync(context.CancellationToken);
            if (!statusRes.IsSuccess)
                return statusRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            var status = statusRes.Value;
            var melomgInstalled = pdfExtraction.IsAvailable &&
                !string.Equals(status.ActiveInferenceEngine, "melomg-cli-missing", StringComparison.OrdinalIgnoreCase);
            var runtimeReady = melomgInstalled && status.IsInstalled && status.PretrainedModelInstalled;
            var warnings = BuildWarnings(melomgInstalled, status);

            if (!context.GlobalOptions.Json)
            {
                foreach (var w in warnings)
                    context.Console.Error.WriteLine($"Warning: {w}");
            }

            var payload = new
            {
                melomgInstalled,
                melomgRuntimeReady = runtimeReady,
                status.IsInstalled,
                status.InstalledProvider,
                status.ActiveInferenceEngine,
                status.InstalledVersion,
                status.RuntimeDirectory,
                status.ActiveModelName,
                status.PretrainedModelInstalled,
                status.TotalInstalledBytes,
                status.DiagnosticMessage,
                warnings
            };

            CliCommandHelpers.WriteOutput(
                context,
                payload,
                $"MELOMG: {(melomgInstalled ? "installed" : "missing")} | Runtime: {(runtimeReady ? $"ready ({status.InstalledProvider})" : "not downloaded")} | Engine: {status.ActiveInferenceEngine}");
            return ExitCodes.Success;
        }

        private async Task<int> HandleInstallAsync(CliInvocationContext context)
        {
            var provider = context.GetOptionValue("provider") ?? "directml";
            bool includeModel = !context.HasFlag("skip-model");

            Action<string>? onProgress = context.GlobalOptions.Json
                ? null
                : line => context.Console.Error.WriteLine(line);

            var res = await pdfExtraction.EnsureRuntimeAsync(provider, includeModel, onProgress, context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            var status = res.Value;
            var runtimeReady = status.IsInstalled && status.PretrainedModelInstalled;
            CliCommandHelpers.WriteOutput(
                context,
                new
                {
                    melomgInstalled = true,
                    melomgRuntimeReady = runtimeReady,
                    status.IsInstalled,
                    status.InstalledProvider,
                    status.ActiveInferenceEngine,
                    status.PretrainedModelInstalled,
                    status.RuntimeDirectory
                },
                $"MELOMG runtime setup finished ({status.InstalledProvider}, modelInstalled={status.PretrainedModelInstalled}).");
            return ExitCodes.Success;
        }

        private async Task<int> HandleIndexAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf index <pdfPath> [--workspace dir] [--confidence 0..1]", context.GlobalOptions.Json);

            var workspace = Path.TrimEndingDirectorySeparator(workingDirectoryProvider.NormalizeDirectoryPath(context.GetOptionValue("workspace")));
            if (!workingDirectoryProvider.DirectoryExists(workspace))
                return Result.Failure(new Error("Draft.WorkspaceNotFound", $"Workspace '{workspace}' does not exist.", ErrorType.NotFound)).ToExitCode(context.Console, context.GlobalOptions.Json);

            var rawPdf = context.PositionalArgs[1].Trim();
            var fullPdf = Path.IsPathRooted(rawPdf)
                ? Path.GetFullPath(rawPdf)
                : Path.GetFullPath(Path.Combine(workspace, rawPdf));

            double? confidence = null;
            var rawConf = context.GetOptionValue("confidence");
            if (!string.IsNullOrWhiteSpace(rawConf))
            {
                if (!double.TryParse(rawConf, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) || parsed < 0 || parsed > 1)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Option '--confidence' must be a number between 0 and 1.", context.GlobalOptions.Json);
                confidence = parsed;
            }

            var (gateErr, warnings) = await CheckRuntimeWarningsAsync(context);
            if (gateErr is not null)
                return gateErr.ToExitCode(context.Console, context.GlobalOptions.Json);

            var ingestRes = await pdfExtraction.IngestPdfAsync(fullPdf, workspace, confidence, context.CancellationToken);
            if (!ingestRes.IsSuccess)
                return ingestRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            var doc = ingestRes.Value;
            CliCommandHelpers.WriteOutput(
                context,
                new
                {
                    doc.DocumentId,
                    doc.Title,
                    doc.WorkspaceDirectory,
                    doc.PageCount,
                    doc.FigureCount,
                    doc.ModelName,
                    doc.InferenceEngine,
                    doc.Figures,
                    warnings
                },
                $"Indexed '{doc.Title}' ({doc.DocumentId}): {doc.PageCount} page(s), {doc.FigureCount} figure(s) [{doc.InferenceEngine}].");
            return ExitCodes.Success;
        }

        private async Task<int> HandleExtractAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count < 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf extract <pdfPath|docId> [selectors...] [--workspace dir] [--out-subdir assets] [--format png|jpg] [--include-caption] [--obfuscate-labels] [--no-signal]", context.GlobalOptions.Json);

            var workspace = Path.TrimEndingDirectorySeparator(workingDirectoryProvider.NormalizeDirectoryPath(context.GetOptionValue("workspace")));
            if (!workingDirectoryProvider.DirectoryExists(workspace))
                return Result.Failure(new Error("Draft.WorkspaceNotFound", $"Workspace '{workspace}' does not exist.", ErrorType.NotFound)).ToExitCode(context.Console, context.GlobalOptions.Json);

            var outSubdir = (context.GetOptionValue("out-subdir") ?? "assets").Trim();
            if (!PathConfinement.TryResolveInside(workspace, outSubdir, out var fullOutDir))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Output subdirectory '{outSubdir}' must stay inside the active workspace.", context.GlobalOptions.Json);

            Directory.CreateDirectory(fullOutDir);

            var rawTarget = context.PositionalArgs[1].Trim();
            var resolvedTarget = File.Exists(rawTarget)
                ? Path.GetFullPath(rawTarget)
                : (File.Exists(Path.Combine(workspace, rawTarget)) ? Path.GetFullPath(Path.Combine(workspace, rawTarget)) : rawTarget);

            var selectors = context.PositionalArgs.Skip(2).ToList();
            var format = (context.GetOptionValue("format") ?? "png").Trim().ToLowerInvariant();
            if (format is not ("png" or "jpg" or "jpeg"))
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", $"Invalid --format '{format}'. Use 'png' or 'jpg'.", context.GlobalOptions.Json);

            double? confidence = null;
            var rawConf = context.GetOptionValue("confidence");
            if (!string.IsNullOrWhiteSpace(rawConf))
            {
                if (!double.TryParse(rawConf, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) || parsed < 0 || parsed > 1)
                    return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Option '--confidence' must be a number between 0 and 1.", context.GlobalOptions.Json);
                confidence = parsed;
            }

            var (gateErr, warnings) = await CheckRuntimeWarningsAsync(context);
            if (gateErr is not null)
                return gateErr.ToExitCode(context.Console, context.GlobalOptions.Json);

            var extractRes = await pdfExtraction.ExtractFiguresAsync(
                new PdfExtractRequest(
                    Target: resolvedTarget,
                    Selectors: selectors,
                    OutputDirectory: fullOutDir,
                    Format: format,
                    IncludeCaption: context.HasFlag("include-caption"),
                    ObfuscateAllLabels: context.HasFlag("obfuscate-labels"),
                    ConfidenceThreshold: confidence),
                context.CancellationToken);

            if (!extractRes.IsSuccess)
                return extractRes.ToExitCode(context.Console, context.GlobalOptions.Json);

            var changedAssets = new List<string>();
            var artifacts = new List<object>();
            foreach (var fig in extractRes.Value)
            {
                var relImg = ToWorkspaceRelative(workspace, fig.ImagePath);
                if (!string.IsNullOrWhiteSpace(relImg))
                    changedAssets.Add(relImg);

                var masksPath = Path.ChangeExtension(fig.ImagePath, ".masks.json");
                string? relMasks = null;
                if (!string.IsNullOrWhiteSpace(masksPath) && File.Exists(masksPath))
                {
                    relMasks = ToWorkspaceRelative(workspace, masksPath);
                    if (!string.IsNullOrWhiteSpace(relMasks))
                        changedAssets.Add(relMasks);
                }

                artifacts.Add(new
                {
                    fig.FigureId,
                    fig.PageNumber,
                    imagePath = relImg,
                    masksPath = relMasks,
                    fig.PixelWidth,
                    fig.PixelHeight,
                    fig.Caption,
                    fig.Label,
                    fig.FigureNumber,
                    fig.Masks
                });
            }

            string? signalPath = null;
            bool suppressSignal = context.HasFlag("no-signal");
            bool autoSignal = signalPolicy?.IsAutoSignalEnabled == true;
            if (!suppressSignal && autoSignal && signalWriter is not null && changedAssets.Count > 0)
            {
                signalPath = await signalWriter.WriteAssetsUpdatedSignalAsync(
                    new AssetsSignalRequest(
                        WorkspacePath: workspace,
                        ChangedRelativePaths: changedAssets,
                        Source: "cli",
                        SignalDirectory: signalPolicy?.DefaultSignalDirectory ?? workspace),
                    context.CancellationToken);
            }

            CliCommandHelpers.WriteOutput(
                context,
                new
                {
                    workspacePath = workspace,
                    extractedCount = artifacts.Count,
                    changedAssets,
                    artifacts,
                    signalPath,
                    warnings
                },
                $"Extracted {artifacts.Count} figure(s) into '{outSubdir}'.");
            return ExitCodes.Success;
        }

        private async Task<int> HandleMasksAsync(CliInvocationContext context)
        {
            if (context.PositionalArgs.Count != 2)
                return CliResultExtensions.WriteValidationError(context.Console, "Cli.InvalidArgs", "Usage: mby pdf masks <figureId>", context.GlobalOptions.Json);

            var (gateErr, warnings) = await CheckRuntimeWarningsAsync(context);
            if (gateErr is not null)
                return gateErr.ToExitCode(context.Console, context.GlobalOptions.Json);

            var res = await pdfExtraction.AutoMaskFigureAsync(context.PositionalArgs[1].Trim(), context.CancellationToken);
            if (!res.IsSuccess)
                return res.ToExitCode(context.Console, context.GlobalOptions.Json);

            CliCommandHelpers.WriteOutput(
                context,
                new
                {
                    figureId = context.PositionalArgs[1].Trim(),
                    masks = res.Value,
                    warnings
                },
                $"Detected {res.Value.Count} mask box(es) for '{context.PositionalArgs[1].Trim()}'.");
            return ExitCodes.Success;
        }

        private async Task<(Result? GateError, List<string> Warnings)> CheckRuntimeWarningsAsync(CliInvocationContext context)
        {
            var statusRes = await pdfExtraction.GetRuntimeStatusAsync(context.CancellationToken);
            if (!statusRes.IsSuccess)
                return (Result.Failure(statusRes.Error!), []);

            var status = statusRes.Value;
            var melomgInstalled = pdfExtraction.IsAvailable &&
                !string.Equals(status.ActiveInferenceEngine, "melomg-cli-missing", StringComparison.OrdinalIgnoreCase);

            if (!melomgInstalled)
            {
                return (Result.Failure(new Error(
                    "Melomg.NotInstalled",
                    "Standalone melomg.exe was not found. Install MELOMG or set MELOMG_EXE.",
                    ErrorType.NotFound)), []);
            }

            var warnings = BuildWarnings(melomgInstalled, status);
            if (!context.GlobalOptions.Json)
            {
                foreach (var w in warnings)
                    context.Console.Error.WriteLine($"Warning: {w}");
            }
            return (null, warnings);
        }

        private static List<string> BuildWarnings(bool melomgInstalled, PdfRuntimeStatusDto status)
        {
            var warnings = new List<string>();
            if (!melomgInstalled)
            {
                warnings.Add(string.IsNullOrWhiteSpace(status.DiagnosticMessage)
                    ? "Standalone melomg.exe is not installed."
                    : status.DiagnosticMessage);
                return warnings;
            }

            if (!status.IsInstalled || !status.PretrainedModelInstalled)
            {
                warnings.Add("MELOMG ONNX runtime/model is not downloaded yet. Run 'mby pdf install' to download it for accurate figure detection.");
            }
            return warnings;
        }

        private static string ToWorkspaceRelative(string workspace, string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            try
            {
                var full = Path.GetFullPath(path);
                return Path.GetRelativePath(workspace, full).Replace('\\', '/');
            }
            catch
            {
                return path.Replace('\\', '/');
            }
        }
    }
}
