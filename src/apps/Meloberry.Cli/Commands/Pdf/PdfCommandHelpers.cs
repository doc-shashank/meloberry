using System.Globalization;
using System.Text;
using Meloberry.Application.Media;
using Meloberry.Application.Pdf.Analysis;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.Pdf.Extraction;
using Meloberry.Cli.Abstractions;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Pdf.Documents;

namespace Meloberry.Cli.Commands;

public sealed partial class PdfCliCommand
{
    public sealed partial class Handler
    {
        private async Task<(string? DocumentId, int? ErrorExit)> ResolveOrIngestDocumentIdAsync(CliInvocationContext context, string rawTarget)
        {
            var workspace = Path.TrimEndingDirectorySeparator(workingDirectoryProvider.NormalizeDirectoryPath(context.GetOptionValue("workspace")));
            var resolvedPdf = File.Exists(rawTarget)
                ? Path.GetFullPath(rawTarget)
                : (Directory.Exists(workspace) && File.Exists(Path.Combine(workspace, rawTarget))
                    ? Path.GetFullPath(Path.Combine(workspace, rawTarget))
                    : rawTarget);

            if (File.Exists(resolvedPdf) || (!AddressResolver.LooksLikeEntityIdAddress(rawTarget) && rawTarget.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)))
            {
                var ingestRes = await coreIngestPdfHandler.HandleAsync(
                    new IngestPdfCommand(
                        TargetPath: Path.GetFullPath(resolvedPdf),
                        RetainDatabase: true,
                        Offline: context.HasFlag("offline")),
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
                warnings.Add("PDF ONNX runtime/model not installed ('mby pdf runtime install').");
            return warnings;
        }

        private bool TryResolveExistingWorkspace(CliInvocationContext context, out string workspace, out int? errorExit)
        {
            workspace = Path.TrimEndingDirectorySeparator(workingDirectoryProvider.NormalizeDirectoryPath(context.GetOptionValue("workspace")));
            if (!workingDirectoryProvider.DirectoryExists(workspace))
            {
                errorExit = Result.Failure(new Error("Draft.WorkspaceNotFound", $"Workspace '{workspace}' does not exist.", ErrorType.NotFound))
                    .ToExitCode(context.Console, context.GlobalOptions.Json);
                return false;
            }

            errorExit = null;
            return true;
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
                !double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double h) ||
                !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(w) || !double.IsFinite(h))
            {
                error = $"Invalid bounding box '{raw}'. Expected four finite comma-separated numbers: x,y,w,h.";
                return false;
            }

            if ((x <= 1.0 && y <= 1.0 && w <= 1.0 && h <= 1.0) || w < 2.0 || h < 2.0)
            {
                error = $"Bounding box '{raw}' looks like normalized coordinates or is too small. '--box'/'--rect' require PDF points with width and height >= 2pt (e.g. on a 612x792 page: 72,100,400,250).";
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
            foreach (var pair in raw.Split(';', StringSplitOptions.TrimEntries))
            {
                if (string.IsNullOrWhiteSpace(pair))
                {
                    error = $"Invalid polygon '{raw}': contains an empty vertex segment.";
                    return false;
                }
                var xy = pair.Split(',', StringSplitOptions.TrimEntries);
                if (xy.Length != 2 ||
                    !double.TryParse(xy[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) ||
                    !double.TryParse(xy[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y) ||
                    !double.IsFinite(x) || !double.IsFinite(y))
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
            if (list.All(p => p.X >= 0 && p.X <= 1.0 && p.Y >= 0 && p.Y <= 1.0))
            {
                error = $"Polygon '{raw}' looks like normalized 0..1 fractions. '--poly' requires PDF points (e.g. 100,120;200,120;150,220).";
                return false;
            }
            double minX = list.Min(p => p.X), maxX = list.Max(p => p.X);
            double minY = list.Min(p => p.Y), maxY = list.Max(p => p.Y);
            if (maxX - minX < 2.0 || maxY - minY < 2.0)
            {
                error = $"Polygon '{raw}' has bounding dimensions smaller than 2pt. '--poly' requires PDF points.";
                return false;
            }
            points = list;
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

        private static string FormatBoxesYaml(IReadOnlyList<NormalizedMaskBoxDto> masks, bool includeNoteStubs)
        {
            var sb = new StringBuilder();
            sb.AppendLine("boxes:");
            foreach (var m in masks)
            {
                var label = EscapeYamlDoubleQuoted(m.LabelText ?? $"Label {m.Index + 1}");
                sb.AppendLine($"  - label: \"{label}\"");
                sb.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"    rect: [{m.X:0.####}, {m.Y:0.####}, {m.Width:0.####}, {m.Height:0.####}]"));
                if (includeNoteStubs)
                    sb.AppendLine($"    note: \"Describe {label}.\"");
            }
            return sb.ToString().TrimEnd();
        }

        private static string EscapeYamlDoubleQuoted(string raw) =>
            raw.Replace("\\", "\\\\", StringComparison.Ordinal)
               .Replace("\"", "\\\"", StringComparison.Ordinal)
               .Replace("\r", "\\r", StringComparison.Ordinal)
               .Replace("\n", "\\n", StringComparison.Ordinal)
               .Replace("\t", "\\t", StringComparison.Ordinal);
    }
}
