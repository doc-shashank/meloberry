using System.Text;
using System.Text.RegularExpressions;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.ContentSpecs.Payloads
{
    public sealed record TableBlockPayload(
        string? Title,
        string? Caption,
        bool StickyFirstCol,
        IReadOnlyList<int> HideableCols,
        IReadOnlyList<string> Headers,
        IReadOnlyList<string> Alignments,
        IReadOnlyList<IReadOnlyList<string>> Rows,
        string? Footnote);

    public static partial class Phase1PayloadRules
    {
        [GeneratedRegex(@"^:?-+:?$", RegexOptions.Compiled)]
        private static partial Regex TableSeparatorCellRegex();

        public static Result<(IReadOnlyList<string> Headers, IReadOnlyList<string> Alignments, IReadOnlyList<IReadOnlyList<string>> Rows)> ParseMarkdownTable(string? rawMarkdownTable)
        {
            if (string.IsNullOrWhiteSpace(rawMarkdownTable))
                return new Error("Table.InvalidFormat", "Table body cannot be empty.", ErrorType.Validation);

            var lines = rawMarkdownTable
                .Replace("\r\n", "\n")
                .Replace('\r', '\n')
                .Split('\n')
                .Select(l => l.Trim())
                .Where(l => !string.IsNullOrEmpty(l))
                .ToList();

            if (lines.Count < 3)
                return new Error("Table.InvalidFormat", "Markdown table requires a header row, an alignment separator row, and at least one data row.", ErrorType.Validation);

            if (!lines[0].Contains('|') || !lines[1].Contains('|'))
                return new Error("Table.InvalidFormat", "Markdown table rows must use '|' pipe delimiters.", ErrorType.Validation);

            var headers = SplitPipeRow(lines[0]);
            if (headers.Count == 0 || headers.All(string.IsNullOrWhiteSpace))
                return new Error("Table.InvalidFormat", "Markdown table header row must contain at least one column.", ErrorType.Validation);

            var sepCells = SplitPipeRow(lines[1]);
            if (sepCells.Count != headers.Count)
                return new Error("Table.InvalidFormat", $"Markdown table separator row has {sepCells.Count} column(s), expected {headers.Count}.", ErrorType.Validation);

            var alignments = new List<string>(headers.Count);
            foreach (var cell in sepCells)
            {
                var t = cell.Trim();
                if (!TableSeparatorCellRegex().IsMatch(t))
                    return new Error("Table.InvalidFormat", $"Invalid table alignment separator cell '{t}'. Use '---', ':---', ':---:', or '---:'.", ErrorType.Validation);

                bool leftColon = t.StartsWith(':');
                bool rightColon = t.EndsWith(':');
                alignments.Add(leftColon && rightColon ? "center" : (rightColon ? "right" : "left"));
            }

            var rows = new List<IReadOnlyList<string>>(lines.Count - 2);
            for (int i = 2; i < lines.Count; i++)
            {
                if (!lines[i].Contains('|'))
                    return new Error("Table.InvalidFormat", $"Table data row {i - 1} must use '|' pipe delimiters.", ErrorType.Validation);

                var cells = SplitPipeRow(lines[i]);
                if (cells.Count != headers.Count)
                    return new Error("Table.InvalidFormat", $"Table data row {i - 1} has {cells.Count} column(s), expected {headers.Count}.", ErrorType.Validation);

                rows.Add(cells);
            }

            return (headers, alignments, rows);
        }

        public static List<string> SplitPipeRow(string line)
        {
            var span = line.Trim();
            if (span.StartsWith('|')) span = span[1..];
            if (span.EndsWith('|') && !IsEscaped(span, span.Length - 1)) span = span[..^1];

            var cells = new List<string>();
            var current = new StringBuilder();
            int blankDepth = 0;
            int codeTickLen = 0;

            int i = 0;
            while (i < span.Length)
            {
                if (codeTickLen > 0)
                {
                    if (span[i] == '`')
                    {
                        int runLen = 0;
                        while (i + runLen < span.Length && span[i + runLen] == '`') runLen++;
                        current.Append(span, i, runLen);
                        i += runLen;
                        if (runLen == codeTickLen)
                            codeTickLen = 0;
                        continue;
                    }
                    current.Append(span[i]);
                    i++;
                    continue;
                }

                if (span[i] == '`' && !IsEscaped(span, i))
                {
                    int runLen = 0;
                    while (i + runLen < span.Length && span[i + runLen] == '`') runLen++;
                    if (HasMatchingCodeFenceClose(span, i + runLen, runLen))
                        codeTickLen = runLen;
                    current.Append(span, i, runLen);
                    i += runLen;
                    continue;
                }

                if (TrySkipMathSpan(span, i, out int afterMath))
                {
                    current.Append(span, i, afterMath - i);
                    i = afterMath;
                    continue;
                }

                if (i + 1 < span.Length && span[i] == '{' && span[i + 1] == '{')
                {
                    blankDepth++;
                    current.Append("{{");
                    i += 2;
                    continue;
                }

                if (blankDepth > 0 && i + 1 < span.Length && span[i] == '}' && span[i + 1] == '}')
                {
                    blankDepth--;
                    current.Append("}}");
                    i += 2;
                    continue;
                }

                if (span[i] == '|')
                {
                    if (blankDepth > 0)
                    {
                        current.Append('|');
                        i++;
                        continue;
                    }

                    if (IsEscaped(span, i))
                    {
                        if (current.Length > 0 && current[^1] == '\\')
                            current.Length--;
                        current.Append('|');
                        i++;
                        continue;
                    }

                    cells.Add(current.ToString().Trim());
                    current.Clear();
                    i++;
                    continue;
                }

                current.Append(span[i]);
                i++;
            }
            cells.Add(current.ToString().Trim());
            return cells;
        }
    }
}

namespace Meloberry.Domain.ContentSpecs.Specs.Table
{
    public sealed class TableSpecDescriptor : IContentSpecDescriptor
    {
        public static TableSpecDescriptor Instance { get; } = new();

        public string Topic => "table";
        public string Category => "block";
        public string DisplayName => "Study Table";
        public ArticleBlockKind? BlockKind => ArticleBlockKind.Table;

        public IEnumerable<string> EnumerateBlockMarkdownStrings(ArticleBlock block)
        {
            if (!Phase1PayloadCodec.TryDeserialize<TableBlockPayload>(block.PayloadJson, out var tbl) || tbl is null)
                yield break;

            if (!string.IsNullOrWhiteSpace(tbl.Title)) yield return tbl.Title;
            if (!string.IsNullOrWhiteSpace(tbl.Caption)) yield return tbl.Caption;
            if (!string.IsNullOrWhiteSpace(tbl.Footnote)) yield return tbl.Footnote;
            if (tbl.Headers is not null)
                foreach (var h in tbl.Headers)
                    if (!string.IsNullOrWhiteSpace(h)) yield return h;
            if (tbl.Rows is not null)
                foreach (var row in tbl.Rows)
                    foreach (var cell in row)
                        if (!string.IsNullOrWhiteSpace(cell)) yield return cell;
        }
    }
}
