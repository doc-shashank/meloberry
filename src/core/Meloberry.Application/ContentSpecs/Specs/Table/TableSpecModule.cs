using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs.Specs.Table;

namespace Meloberry.Application.ContentSpecs.Specs.Table;

public sealed class TableSpecModule : IContentSpecModule
{
    public static TableSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => TableSpecDescriptor.Instance;
    public IReadOnlyList<SchemaModeGroupSpec> ModeGroups { get; } =
    [
        new("options", "Table", true,
        [
            new("hideableCols", "Hideable cols", "table-hideableCols"),
            new("stickyFirstCol", "Sticky 1st col", "table-stickyFirstCol")
        ])
    ];
    public string AuthoringHint => "Provide headers + rows JSON arrays (or a plain GFM pipe-table bodyFile) plus optional hideableCols/stickyFirstCol.";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "table",
            CompactSignature: """
                // Article spec: table (headers/rows JSON or plain GFM pipe table via bodyFile)
                { id?:string, topic:"table", bodyFile?:"content/*.md", data:{ title?:string, caption?:string, stickyFirstCol?:bool, hideableCols?:int[], headers?:string[], alignments?:("left"|"center"|"right")[], rows?:string[][], footnote?:string } }
                """,
            Command: "Inside article or caseStudy specs[]",
            Summary: "First-class interactive study table with column masking, sticky first column, caption, and footnote.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.RefField,
                SpecModuleHelpers.TopicField("table"),
                new("title", "string", false, "Optional table header toolbar title."),
                new("caption", "string", false, "Optional Markdown/KaTeX table caption."),
                new("stickyFirstCol", "boolean", false, "Stick first column during horizontal scroll (default false)."),
                new("hideableCols", "array<integer>", false, "1-based column indices that can be blurred/masked for active recall."),
                new("headers", "array<string>", true, "Non-empty column header labels (or supply a GFM pipe table via bodyFile)."),
                new("alignments", "array<string>", false, "Optional per-column alignment ('left' | 'center' | 'right'); length must match headers.length."),
                new("rows", "array<array<string>>", true, "At least 1 row; each row must match headers.length."),
                new("footnote", "string", false, "Optional Markdown/KaTeX table footnote.")
            ],
            Example: new
            {
                title = "Loop vs Thiazide Diuretics",
                stickyFirstCol = true,
                hideableCols = new[] { 2, 3 },
                headers = new[] { "Feature", "Loop", "Thiazide" },
                rows = new[] { new[] { "Serum Ca2+", "Decreased", "Increased" } },
                footnote = "Both can cause hypokalemia."
            },
            Scope: "content",
            Category: "block");

    public Task LintBlockAsync(ArticleBlock block, SpecLintContext context, CancellationToken ct)
    {
        if (!PayloadCodec.TryDeserialize<TableBlockPayload>(block.PayloadJson, out var table) || table is null)
        {
            context.AddError("Lint.InvalidTablePayload", block.Id, "Article table block has missing or invalid payload JSON.");
            return Task.CompletedTask;
        }
        if (table.Headers is null || table.Headers.Count == 0)
        {
            context.AddError("Lint.InvalidTablePayload", block.Id, "Table block must have at least 1 header column.");
            return Task.CompletedTask;
        }
        if (table.Headers.All(string.IsNullOrWhiteSpace))
            context.AddError("Lint.InvalidTablePayload", block.Id, "Table block headers cannot be all whitespace.");
        if (table.Alignments is { Count: > 0 })
        {
            if (table.Alignments.Count != table.Headers.Count)
                context.AddError("Lint.InvalidTablePayload", block.Id, $"Table alignments count ({table.Alignments.Count}) does not match headers count ({table.Headers.Count}).");
            for (int a = 0; a < table.Alignments.Count; a++)
            {
                var align = table.Alignments[a]?.Trim().ToLowerInvariant();
                if (align is not ("left" or "center" or "right"))
                    context.AddError("Lint.InvalidTablePayload", block.Id, $"Table alignment '{table.Alignments[a]}' at column {a + 1} is invalid. Use 'left', 'center', or 'right'.");
            }
        }
        if (table.Rows is null || table.Rows.Count == 0)
        {
            context.AddError("Lint.InvalidTablePayload", block.Id, "Table block must have at least 1 data row.");
            return Task.CompletedTask;
        }
        for (int r = 0; r < table.Rows.Count; r++)
        {
            if (table.Rows[r] is null || table.Rows[r].Count != table.Headers.Count)
                context.AddError("Lint.InvalidTablePayload", block.Id, $"Table row {r + 1} has {table.Rows[r]?.Count ?? 0} cell(s), expected {table.Headers.Count}.");
        }
        if (table.HideableCols is not null)
        {
            var seenCols = new HashSet<int>();
            foreach (var col in table.HideableCols)
            {
                if (col < 1 || col > table.Headers.Count)
                    context.AddError("Lint.InvalidTableHideableCol", block.Id, $"Table hideableCols index {col} is out of bounds (1..{table.Headers.Count}).");
                else if (!seenCols.Add(col))
                    context.AddError("Lint.InvalidTableHideableCol", block.Id, $"Duplicate table hideableCols index {col}.");
            }
        }
        return Task.CompletedTask;
    }
}
