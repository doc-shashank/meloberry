using System.Text;
using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Cli.Abstractions;

namespace Meloberry.Cli.Commands;

public sealed partial class PdfCliCommand
{
    public sealed partial class Handler
    {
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
