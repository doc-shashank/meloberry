using System.Text.Json;
using System.Text.Json.Nodes;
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
        IReadOnlyList<string>? Corrections,
        IReadOnlyList<FillBlankSlot>? BlankSlots = null);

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
        string? Placeholder = null,
        IReadOnlyList<string>? Distractors = null,
        bool RequireFix = false,
        bool ShuffleBank = true);

    public static partial class PayloadRules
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
                        var spansRes = PayloadRules.FindFillBlankSpans(cell);
                        if (!spansRes.IsSuccess)
                            return new Error("Diff.MalformedBlankCell", $"Malformed blank cell at row {r + 1}, column {c + 1}: {spansRes.Error!.Description}", ErrorType.Validation);

                        if (spansRes.Value.Count == 0)
                            continue;

                        var slotRes = PayloadRules.ParseFillBlankTemplate(cell);
                        if (!slotRes.IsSuccess)
                            return new Error("Diff.MalformedBlankCell", $"Invalid blank cell at row {r + 1}, column {c + 1}: {slotRes.Error!.Description}", ErrorType.Validation);

                        specialCells.Add(new DiffCellSpec(
                            r, c, cell,
                            IsBlank: true,
                            BlankAnswers: slotRes.Value[0].Answers,
                            IsError: false,
                            WrongText: null,
                            Corrections: null,
                            BlankSlots: slotRes.Value));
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
                        return new Error("Diff.MalformedFaultCell", $"Malformed fault cell at row {r + 1}, column {c + 1}: '{cell}'. Expected '~~wrong~~ -> correction \\| alias'.", ErrorType.Validation);

                    var wrongText = m.Groups["wrong"].Value.Trim();
                    var fixRaw = m.Groups["fix"].Value.Trim();
                    if (string.IsNullOrEmpty(wrongText) || string.IsNullOrEmpty(fixRaw))
                        return new Error("Diff.MalformedFaultCell", $"Fault cell at row {r + 1}, column {c + 1} must specify non-empty wrong text and correction.", ErrorType.Validation);

                    var parts = PayloadRules.SplitPipeAliases(fixRaw);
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
                if (PayloadRules.TrySkipInlineCodeSpan(text, i, out int afterCode)) { i = afterCode; continue; }
                if (PayloadRules.TrySkipMathSpan(text, i, out int afterMath)) { i = afterMath; continue; }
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
        public bool IsCompositeQuestion => true;
        public long EasyCeilingMs => 35_000;
        public long HardFloorMs => 180_000;

        public (string? Prompt, string? Explanation)? ExtractQuestionPromptAndExplanation(Question question) =>
            question is PayloadQuestion pq && !string.IsNullOrWhiteSpace(pq.PayloadJson) &&
            PayloadCodec.TryDeserialize<DifferentiationPayload>(pq.PayloadJson, out var df) && df is not null
                ? (df.Title ?? "Differentiation table", df.Explanation)
                : null;

        public IEnumerable<string> EnumerateQuestionMarkdownStrings(Question question)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<DifferentiationPayload>(pq.PayloadJson, out var dp) ||
                dp is null)
                yield break;

            if (!string.IsNullOrWhiteSpace(dp.Title)) yield return dp.Title;
            if (dp.Headers is not null)
                foreach (var h in dp.Headers)
                    if (!string.IsNullOrWhiteSpace(h)) yield return h;
            if (dp.Rows is not null)
                foreach (var row in dp.Rows)
                    if (row is not null)
                        foreach (var cell in row)
                            if (!string.IsNullOrWhiteSpace(cell)) yield return cell;
            if (!string.IsNullOrWhiteSpace(dp.Explanation)) yield return dp.Explanation;
        }

        public (bool IsFilled, string? Reason) EvaluateDraftDataReadiness(JsonElement dataObject)
        {
            if (!SpecDescriptorHelpers.HasNonEmptyString(dataObject, "mode"))
                return (false, "Diff spec requires a 'mode' ('fill', 'spot-wrong', or 'rearrange').");
            if (!SpecDescriptorHelpers.HasNonEmptyArray(dataObject, "headers") &&
                !SpecDescriptorHelpers.HasNonEmptyArray(dataObject, "rows"))
            {
                return (false, "Diff spec requires non-empty 'headers' and 'rows' (or a Markdown bodyFile).");
            }
            return (true, null);
        }

        public JsonObject BuildPlaceholderData(string specId, IReadOnlyList<string> subtypeTokens, ref bool requiresPlaceholderImage)
        {
            var mode = SpecDescriptorHelpers.FirstMatchingToken(subtypeTokens, "fill", "spot-wrong", "rearrange") ?? "fill";
            bool bank = SpecDescriptorHelpers.HasToken(subtypeTokens, "bank");
            var row = mode switch
            {
                "spot-wrong" => new JsonArray("Onset", "Acute", "~~Instantaneous~~ -> Chronic"),
                "rearrange" => new JsonArray("Onset", "Acute", "Chronic"),
                _ => new JsonArray("Onset", "{{Acute}}", "{{Chronic}}")
            };
            return new JsonObject
            {
                ["mode"] = mode,
                ["bank"] = bank,
                ["title"] = "Differentiation Table",
                ["headers"] = new JsonArray("Feature", "Condition A", "Condition B"),
                ["alignments"] = new JsonArray("left", "left", "left"),
                ["rows"] = new JsonArray(row)
            };
        }

        public JsonObject? ProjectQuestionToDataObject(Question question)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<DifferentiationPayload>(pq.PayloadJson, out var dp) ||
                dp is null)
                return null;

            var obj = new JsonObject { ["mode"] = dp.Mode };
            if (!string.IsNullOrWhiteSpace(dp.Title)) obj["title"] = dp.Title;
            if (dp.Bank) obj["bank"] = true;
            obj["fuzzy"] = dp.Fuzzy;
            if (dp.CaseSensitive) obj["caseSensitive"] = true;
            if (dp.AllowNoError) obj["allowNoError"] = true;
            if (dp.RequireFix) obj["requireFix"] = true;
            if (!dp.ShuffleBank) obj["shuffleBank"] = false;
            if (!string.IsNullOrWhiteSpace(dp.Placeholder)) obj["placeholder"] = dp.Placeholder;
            if (dp.Distractors is { Count: > 0 }) obj["distractors"] = new JsonArray(dp.Distractors.Select(d => (JsonNode)d).ToArray());
            obj["headers"] = new JsonArray((dp.Headers ?? []).Select(h => (JsonNode)h).ToArray());
            if (dp.Alignments is { Count: > 0 }) obj["alignments"] = new JsonArray(dp.Alignments.Select(a => (JsonNode)a).ToArray());
            obj["rows"] = new JsonArray((dp.Rows ?? []).Select(r => (JsonNode)new JsonArray(r.Select(c => (JsonNode)c).ToArray())).ToArray());
            if (!string.IsNullOrWhiteSpace(dp.Explanation)) obj["explanation"] = dp.Explanation;
            return obj;
        }

        public string? InferQuestionSubtype(Question question) =>
            PayloadCodec.TryDeserialize<DifferentiationPayload>(question.PayloadJson, out var dp) &&
            !string.IsNullOrWhiteSpace(dp?.Mode)
                ? dp.Mode
                : null;

        public bool IsValidPackagePayload(
            string? payloadJson,
            Func<string?, bool> isSafeRelativeAssetPath) =>
            PayloadCodec.TryDeserialize<DifferentiationPayload>(payloadJson, out var dp) &&
            dp is not null &&
            PayloadRules.IsValidDiffMode(dp.Mode) &&
            dp.Headers is { Count: >= 2 } &&
            dp.Headers.All(h => h is not null) &&
            dp.Rows is { Count: >= 1 } &&
            dp.Rows.All(r => r is not null && r.Count == dp.Headers.Count && r.All(c => c is not null)) &&
            dp.SpecialCells is not null &&
            dp.SpecialCells.All(sc => sc is not null);
    }
}
