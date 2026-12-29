using System.Globalization;
using System.Text;
using Meloberry.Application.Media;
using Meloberry.Application.Pdf.Analysis;
using Meloberry.Application.Pdf.Configuration;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.Pdf.Extraction;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Kernel;

namespace Meloberry.Cli.Commands;

public sealed partial class PdfCliCommand
{
    public sealed partial class Handler
    {
        private async Task<(string? DocumentId, int? ErrorExit)> ResolveOrIngestDocumentIdAsync(
            CliInvocationContext context,
            string rawTarget,
            bool defaultOffline = false)
        {
            var workspace = Path.TrimEndingDirectorySeparator(workingDirectoryProvider.NormalizeDirectoryPath(context.GetOptionValue("workspace")));
            var resolvedPdf = File.Exists(rawTarget)
                ? Path.GetFullPath(rawTarget)
                : (Directory.Exists(workspace) && File.Exists(Path.Combine(workspace, rawTarget))
                    ? Path.GetFullPath(Path.Combine(workspace, rawTarget))
                    : rawTarget);

            if (File.Exists(resolvedPdf) || (!AddressResolver.LooksLikeEntityIdAddress(rawTarget) && rawTarget.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)))
            {
                bool effectiveOffline = defaultOffline || context.HasFlag("offline");
                if (!effectiveOffline)
                {
                    var defaultsRes = await getPdfDefaultsHandler.HandleAsync(new GetPdfDefaultsQuery(), context.CancellationToken);
                    if (defaultsRes.IsSuccess && (defaultsRes.Value.OfflineByDefault || !defaultsRes.Value.AutoInstallRuntime))
                        effectiveOffline = true;
                }

                var ingestRes = await coreIngestPdfHandler.HandleAsync(
                    new IngestPdfCommand(
                        TargetPath: Path.GetFullPath(resolvedPdf),
                        RetainDatabase: true,
                        Offline: effectiveOffline),
                    context.CancellationToken);
                if (!ingestRes.IsSuccess)
                    return (null, ingestRes.ToExitCode(context.Console, context.GlobalOptions.Json));
                return (ingestRes.Value.Id, null);
            }

            return (resolvedPdf, null);
        }

        private static async Task<Result<string>> WriteTextOutputFileAsync(string rawPath, string content, CancellationToken ct)
        {
            var fullPath = Path.GetFullPath(rawPath.Trim());
            if (Directory.Exists(fullPath))
                return new Error("Cli.InvalidPath", $"Expected a file path, but '{rawPath}' is a directory.", ErrorType.Validation);

            try
            {
                var parent = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrWhiteSpace(parent))
                    Directory.CreateDirectory(parent);
                await File.WriteAllTextAsync(fullPath, content, new UTF8Encoding(false), ct);
                return fullPath;
            }
            catch (IOException ex)
            {
                return new Error("Cli.InvalidPath", $"Cannot write output file '{rawPath}': {ex.Message}", ErrorType.Validation);
            }
        }

        private async Task<List<string>> CollectRuntimeWarningsAsync(CliInvocationContext context)
        {
            var statusRes = await pdfExtraction.GetRuntimeStatusAsync(context.CancellationToken);
            if (!statusRes.IsSuccess)
                return [];

            var warnings = BuildWarnings(statusRes.Value);
            if (!context.GlobalOptions.Json)
            {
                foreach (var w in warnings)
                    context.Console.Error.WriteLine($"Warning: {w}");
            }
            return warnings;
        }

        private static List<string> BuildWarnings(PdfRuntimeStatusDto status)
        {
            var warnings = new List<string>();
            if (!status.IsInstalled || !status.PretrainedModelInstalled)
            {
                if (!string.IsNullOrWhiteSpace(status.DiagnosticMessage))
                    warnings.Add(status.DiagnosticMessage);
                warnings.Add("PDF ONNX runtime/model not installed ('mby pdf runtime install').");
            }
            return warnings;
        }

        private bool TryResolveExistingWorkspace(CliInvocationContext context, out string workspace, out int? errorExit)
        {
            workspace = Path.TrimEndingDirectorySeparator(workingDirectoryProvider.NormalizeDirectoryPath(context.GetOptionValue("workspace")));
            if (!workingDirectoryProvider.DirectoryExists(workspace))
            {
                errorExit = Result.Failure(new Error("Workspace.NotFound", $"Workspace '{workspace}' does not exist.", ErrorType.NotFound))
                    .ToExitCode(context.Console, context.GlobalOptions.Json);
                return false;
            }

            errorExit = null;
            return true;
        }

        private static List<int> ParsePageRange(string raw)
        {
            var pages = new SortedSet<int>();
            foreach (var seg in raw.Split(',', StringSplitOptions.TrimEntries))
            {
                if (string.IsNullOrWhiteSpace(seg))
                    return [];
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

        private static IReadOnlyList<object> FormatBoxesJson(IReadOnlyList<NormalizedMaskBoxDto> masks, bool includeNoteStubs)
        {
            var list = new List<object>(masks.Count);
            foreach (var m in masks)
            {
                var label = m.LabelText ?? $"Label {m.Index + 1}";
                double[] rect =
                [
                    Math.Round(m.X, 4),
                    Math.Round(m.Y, 4),
                    Math.Round(m.Width, 4),
                    Math.Round(m.Height, 4)
                ];
                if (includeNoteStubs)
                    list.Add(new { label, rect, note = $"Describe {label}." });
                else
                    list.Add(new { label, rect });
            }
            return list;
        }
    }
}
