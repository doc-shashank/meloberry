using System.Text.RegularExpressions;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.ContentSpecs.Payloads
{
    public sealed record DiffCellSpec(
        int RowIndex,
        int ColIndex,
        string RawText,
        bool IsBlank,
        IReadOnlyList<string>? BlankAnswers,
        bool IsError,
        string? WrongText,
        IReadOnlyList<string>? Corrections);

    public sealed record DifferentiationPayload(
        string Mode,
        string? Title,
        bool Bank,
        bool Fuzzy,
        bool CaseSensitive,
        bool AllowNoError,
        IReadOnlyList<string> Headers,
        IReadOnlyList<string> Alignments,
        IReadOnlyList<IReadOnlyList<string>> Rows,
        IReadOnlyList<DiffCellSpec> SpecialCells,
        string? Explanation,
        string? Placeholder = null);

    public static partial class Phase2PayloadRules
    {
        public static readonly IReadOnlyList<string> DiffModes =
            ["fill", "spot-wrong", "rearrange"];

        [GeneratedRegex(@"^~~(?<wrong>.*?)~~\s*->\s*(?<fix>.+)$", RegexOptions.Singleline | RegexOptions.Compiled)]
        private static partial Regex DiffFaultCellRegex();

        public static bool IsValidDiffMode(string? mode) =>
            !string.IsNullOrWhiteSpace(mode) &&
            DiffModes.Contains(mode.Trim(), StringComparer.OrdinalIgnoreCase);

        public static string NormalizeDiffMode(string? mode) =>
            string.IsNullOrWhiteSpace(mode) ? string.Empty : mode.Trim().ToLowerInvariant();

        public static Result<IReadOnlyList<DiffCellSpec>> ParseDifferentiationTable(
            string? mode,
            IReadOnlyList<string>? headers,
            IReadOnlyList<IReadOnlyList<string>>? rows)
        {
            var normMode = NormalizeDiffMode(mode);
            if (!IsValidDiffMode(normMode))
                return new Error("Diff.InvalidMode", $"Invalid differentiation mode '{mode}'. Supported modes: 'fill', 'spot-wrong', 'rearrange'.", ErrorType.Validation);

            if (headers is not { Count: >= 2 } || headers.All(string.IsNullOrWhiteSpace))
                return new Error("Diff.InvalidTable", "Differentiation table requires at least 2 column headers.", ErrorType.Validation);

            if (rows is not { Count: >= 1 })
                return new Error("Diff.InvalidTable", "Differentiation table requires at least 1 data row.", ErrorType.Validation);

            for (int r = 0; r < rows.Count; r++)
            {
                if (rows[r] is null || rows[r].Count != headers.Count)
                    return new Error("Diff.InvalidTable", $"Differentiation row {r + 1} has {rows[r]?.Count ?? 0} cell(s), expected {headers.Count}.", ErrorType.Validation);
            }

            if (normMode == "rearrange")
            {
                if (headers.Count < 3)
                    return new Error("Diff.InvalidTable", "Differentiation mode 'rearrange' requires at least 3 columns (1 feature column + at least 2 entity columns).", ErrorType.Validation);
                return Array.Empty<DiffCellSpec>();
            }

            var specialCells = new List<DiffCellSpec>();
            if (normMode == "fill")
            {
                for (int r = 0; r < rows.Count; r++)
                {
                    for (int c = 0; c < headers.Count; c++)
                    {
                        var cell = rows[r][c] ?? string.Empty;
                        var spansRes = Phase1PayloadRules.FindFillBlankSpans(cell);
                        if (!spansRes.IsSuccess)
                            return new Error("Diff.MalformedBlankCell", $"Malformed blank cell at row {r + 1}, column {c + 1}: {spansRes.Error!.Description}", ErrorType.Validation);

                        if (spansRes.Value.Count == 0)
                            continue;

                        if (spansRes.Value.Count > 1)
                            return new Error("Diff.MalformedBlankCell", $"Cell at row {r + 1}, column {c + 1} contains multiple '{{{{...}}}}' blanks; use at most one blank per table cell.", ErrorType.Validation);

                        var slotRes = Phase1PayloadRules.ParseFillBlankTemplate(cell);
                        if (!slotRes.IsSuccess)
                            return new Error("Diff.MalformedBlankCell", $"Invalid blank cell at row {r + 1}, column {c + 1}: {slotRes.Error!.Description}", ErrorType.Validation);

                        specialCells.Add(new DiffCellSpec(
                            r, c, cell,
                            IsBlank: true,
                            BlankAnswers: slotRes.Value[0].Answers,
                            IsError: false,
                            WrongText: null,
                            Corrections: null));
                    }
                }
                return specialCells;
            }

            // normMode == "spot-wrong"
            for (int r = 0; r < rows.Count; r++)
            {
                for (int c = 0; c < headers.Count; c++)
                {
                    var cell = rows[r][c] ?? string.Empty;
                    if (!ContainsOutsideCodeAndMath(cell, "~~"))
                        continue;

                    var trimmedCell = cell.Trim();
                    var m = DiffFaultCellRegex().Match(trimmedCell);
                    if (!m.Success)
                        return new Error("Diff.MalformedFaultCell", $"Malformed fault cell at row {r + 1}, column {c + 1}: '{cell}'. Expected '~~wrong~~ -> correction \\| alias' or '~~wrong~~ -> {{{{correction | alias}}}}'.", ErrorType.Validation);

                    var wrongText = m.Groups["wrong"].Value.Trim();
                    var fixRaw = m.Groups["fix"].Value.Trim();
                    if (string.IsNullOrEmpty(wrongText) || string.IsNullOrEmpty(fixRaw))
                        return new Error("Diff.MalformedFaultCell", $"Fault cell at row {r + 1}, column {c + 1} must specify non-empty wrong text and correction.", ErrorType.Validation);

                    if (fixRaw.StartsWith("{{", StringComparison.Ordinal) || fixRaw.EndsWith("}}", StringComparison.Ordinal))
                    {
                        var braceSpans = Phase1PayloadRules.FindFillBlankSpans(fixRaw);
                        if (!braceSpans.IsSuccess || braceSpans.Value.Count != 1 ||
                            braceSpans.Value[0].OpenIndex != 0 || braceSpans.Value[0].CloseIndex != fixRaw.Length - 2)
                        {
                            return new Error("Diff.MalformedFaultCell", $"Malformed braced correction alias list at row {r + 1}, column {c + 1}: '{fixRaw}'.", ErrorType.Validation);
                        }
                        fixRaw = fixRaw[2..^2].Trim();
                    }

                    var parts = Phase1PayloadRules.SplitPipeAliases(fixRaw);
                    var corrections = new List<string>(parts.Count);
                    foreach (var p in parts)
                    {
                        var trimmedFix = p.Trim();
                        if (string.IsNullOrEmpty(trimmedFix))
                            return new Error("Diff.MalformedFaultCell", $"Fault cell at row {r + 1}, column {c + 1} contains an empty correction alias.", ErrorType.Validation);
                        corrections.Add(trimmedFix);
                    }

                    specialCells.Add(new DiffCellSpec(
                        r, c, cell,
                        IsBlank: false,
                        BlankAnswers: null,
                        IsError: true,
                        WrongText: wrongText,
                        Corrections: corrections));
                }
            }

            return specialCells;
        }

        private static bool ContainsOutsideCodeAndMath(string text, string token)
        {
            int i = 0;
            while (i < text.Length)
            {
                if (Phase1PayloadRules.TrySkipInlineCodeSpan(text, i, out int afterCode)) { i = afterCode; continue; }
                if (Phase1PayloadRules.TrySkipMathSpan(text, i, out int afterMath)) { i = afterMath; continue; }
                if (i + token.Length <= text.Length && string.CompareOrdinal(text, i, token, 0, token.Length) == 0)
                    return true;
                i++;
            }
            return false;
        }
    }
}

namespace Meloberry.Domain.ContentSpecs.Specs.Diff
{
    public sealed class DiffSpecDescriptor : IContentSpecDescriptor
    {
        public static DiffSpecDescriptor Instance { get; } = new();

        public string Topic => "diff";
        public string Category => "question";
        public string DisplayName => "Differentiation Table";
        public QuestionType? QuestionType => Ir.QuestionType.Differentiation;

        public bool IsValidPackagePayload(
            string? payloadJson,
            Func<string?, bool> isSafeRelativeAssetPath,
            bool allowCaseGroup,
            Func<CaseSubQuestion?, bool> validateCaseSubQuestion) =>
            Phase1PayloadCodec.TryDeserialize<DifferentiationPayload>(payloadJson, out var dp) &&
            dp is not null &&
            Phase2PayloadRules.IsValidDiffMode(dp.Mode) &&
            dp.Headers is { Count: >= 2 } &&
            dp.Headers.All(h => h is not null) &&
            dp.Rows is { Count: >= 1 } &&
            dp.Rows.All(r => r is not null && r.Count == dp.Headers.Count && r.All(c => c is not null)) &&
            dp.SpecialCells is not null &&
            dp.SpecialCells.All(sc => sc is not null);
    }
}
