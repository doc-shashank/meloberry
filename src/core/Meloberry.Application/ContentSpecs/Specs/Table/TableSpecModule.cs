using System.Text;
using System.Text.Json.Nodes;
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
    public string MarkdownHint => "Wrap a Markdown pipe table in `:::table` ... `:::` (optional `hideableCols=\"2\"` / `stickyFirstCol=true`).";
    public string MarkdownStarter => ":::table\n| Feature | Entity A | Entity B |\n| --- | --- | --- |\n| Mechanism | Value A | Value B |\n:::";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "table",
            CompactSignature: """
                // Article block: table (interactive study table with hideable columns & sticky first column)
                { kind:"table", ref?:string, title?:string, caption?:string, stickyFirstCol?:bool, hideableCols?:int[] /* 1-based (1..headers.length) */, headers:string[], alignments?:("left"|"center"|"right")[] /* len==headers.length */, rows:string[][], footnote?:string }
                // Markdown: :::table{title="..." stickyFirstCol=true hideableCols="2,3"}\n| Col1 | Col2 |\n|---|---|\n| A | B |\n:::footnote\n...\n:::
                """,
            Command: "Inside article.blocks[] or :::table{...} in Markdown",
            Summary: "First-class interactive study table with column masking, sticky first column, caption, and footnote.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.KindField("table"),
                SpecModuleHelpers.RefField,
                new("title", "string", false, "Optional table header toolbar title."),
                new("caption", "string", false, "Optional Markdown/KaTeX table caption."),
                new("stickyFirstCol", "boolean", false, "Stick first column during horizontal scroll (default false)."),
                new("hideableCols", "array<integer>", false, "1-based column indices that can be blurred/masked for active recall."),
                new("headers", "array<string>", true, "Non-empty column header labels (Markdown/KaTeX supported)."),
                new("alignments", "array<string>", false, "Optional per-column alignment ('left' | 'center' | 'right'); length must match headers.length."),
                new("rows", "array<array<string>>", true, "At least 1 row; each row must match headers.length."),
                new("footnote", "string", false, "Optional Markdown/KaTeX table footnote.")
            ],
            Example: new
            {
                kind = "table",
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
        if (!Phase1PayloadCodec.TryDeserialize<TableBlockPayload>(block.PayloadJson, out var table) || table is null)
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

    public JsonObject ProjectBlockSpec(ArticleBlock block)
    {
        var obj = new JsonObject { ["kind"] = "table" };
        SpecModuleHelpers.AddIfNotEmpty(obj, "ref", block.RefKey);
        if (Phase1PayloadCodec.TryDeserialize<TableBlockPayload>(block.PayloadJson, out var tbl) && tbl is not null)
        {
            SpecModuleHelpers.AddIfNotEmpty(obj, "title", tbl.Title ?? block.CalloutTitle);
            SpecModuleHelpers.AddIfNotEmpty(obj, "caption", tbl.Caption);
            obj["stickyFirstCol"] = tbl.StickyFirstCol;
            if (tbl.HideableCols is { Count: > 0 })
                obj["hideableCols"] = SpecModuleHelpers.ToIntArray(tbl.HideableCols);
            obj["headers"] = SpecModuleHelpers.ToStringArray(tbl.Headers ?? []);
            if (tbl.Alignments is { Count: > 0 })
                obj["alignments"] = SpecModuleHelpers.ToStringArray(tbl.Alignments);
            obj["rows"] = SpecModuleHelpers.ToStringMatrix(tbl.Rows ?? []);
            SpecModuleHelpers.AddIfNotEmpty(obj, "footnote", tbl.Footnote);
        }
        else
        {
            SpecModuleHelpers.AddIfNotEmpty(obj, "title", block.CalloutTitle);
            obj["headers"] = new JsonArray();
            obj["rows"] = new JsonArray();
        }
        return obj;
    }

    public string ProjectBlockMarkdown(ArticleBlock block)
    {
        var attrs = new List<string>();
        if (!string.IsNullOrWhiteSpace(block.RefKey)) attrs.Add($"ref=\"{block.RefKey}\"");
        var tbl = Phase1PayloadCodec.TryDeserialize<TableBlockPayload>(block.PayloadJson, out var parsed) && parsed is not null
            ? parsed
            : new TableBlockPayload(block.CalloutTitle, null, false, [], [], [], [], null);

        var title = tbl.Title ?? block.CalloutTitle;
        if (!string.IsNullOrWhiteSpace(title)) attrs.Add($"title=\"{SpecModuleHelpers.EscapeAttr(title)}\"");
        if (!string.IsNullOrWhiteSpace(tbl.Caption)) attrs.Add($"caption=\"{SpecModuleHelpers.EscapeAttr(tbl.Caption)}\"");
        if (tbl.StickyFirstCol) attrs.Add("stickyFirstCol=true");
        if (tbl.HideableCols is { Count: > 0 }) attrs.Add($"hideableCols=\"{string.Join(',', tbl.HideableCols)}\"");

        var sb = new StringBuilder();
        sb.AppendLine(attrs.Count == 0 ? ":::table" : $":::table{{{string.Join(' ', attrs)}}}");
        SpecModuleHelpers.AppendMarkdownTable(sb, tbl.Headers ?? [], tbl.Alignments ?? [], tbl.Rows ?? []);
        if (!string.IsNullOrWhiteSpace(tbl.Footnote))
        {
            sb.AppendLine(":::footnote");
            sb.AppendLine(tbl.Footnote);
        }
        sb.Append(":::");
        return sb.ToString();
    }
}
