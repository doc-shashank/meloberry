using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs.Specs.Diff;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs.Specs.Diff;

public sealed class DiffSpecModule : IContentSpecModule
{
    public static DiffSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => DiffSpecDescriptor.Instance;
    public IReadOnlyList<SchemaModeGroupSpec> ModeGroups { get; } =
    [
        new("mode", "Mode", false,
        [
            new("fill", "Fill", "diff-fill"),
            new("spot-wrong", "Spot wrong", "diff-spot-wrong"),
            new("rearrange", "Rearrange", "diff-rearrange")
        ]),
        new("options", "Extra", true,
        [
            new("bank", "Word bank", "diff-bank")
        ])
    ];
    public string MarkdownHint => "Wrap in `:::diff{mode=\"fill|spot-wrong|rearrange\"}` ... `:::` around a Markdown pipe table.";
    public string MarkdownStarter => ":::diff{mode=\"fill\"}\n| Property | Type A | Type B |\n| --- | --- | --- |\n| Onset | {{Acute}} | {{Chronic}} |\n:::";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "diff",
            CompactSignature: """
                // Question: diff (comparative table drill: mode="fill" | "spot-wrong" | "rearrange")
                { type:"diff", ref?:string, mode:"fill"|"spot-wrong"|"rearrange", title?:string, bank?:bool, fuzzy?:bool, caseSensitive?:bool, allowNoError?:bool, placeholder?:string, headers:string[], alignments?:("left"|"center"|"right")[], rows:string[][], explanation?:string, layoutOverrides?:Record<string,string> }
                // Markdown: :::diff{mode="spot-wrong" title="..." placeholder?="..."}\n| Prop | A | B |\n|---|---|---|\n| X | ~~wrong~~ -> fix \| alias | {{fix | alias}} |\n:::
                """,
            Command: "Inside quiz.questions[] or :::diff{...} in Markdown",
            Summary: "Comparative differentiation table supporting fill-blanks (with optional bank), spot-wrong cells, and row-wise rearrange.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.TypeField("diff"),
                SpecModuleHelpers.RefField,
                new("mode", "string", true, "Interaction mode.", ["fill", "spot-wrong", "rearrange"]),
                new("title", "string", false, "Optional table prompt/header title (Markdown/KaTeX supported)."),
                new("bank", "boolean", false, "Show clickable shuffled word bank in 'fill' mode (default false)."),
                new("fuzzy", "boolean", false, "Allow Levenshtein distance <= 1 in 'fill' mode (default true)."),
                new("caseSensitive", "boolean", false, "Require exact case match in 'fill' mode (default false)."),
                new("allowNoError", "boolean", false, "Display 'No error in table' option in 'spot-wrong' mode (default false)."),
                new("placeholder", "string", false, "Optional blank input placeholder text in 'fill' mode."),
                new("headers", "array<string>", true, ">=2 column headers (>=3 for 'rearrange': col 0 feature + >=2 entities)."),
                new("alignments", "array<string>", false, "Optional per-column alignment ('left' | 'center' | 'right'); length must match headers.length."),
                new("rows", "array<array<string>>", true, ">=1 row; mark 'fill' blanks with '{{ans | alias}}' and 'spot-wrong' faults with '~~wrong~~ -> fix \\| alias' or '~~wrong~~ -> {{fix | alias}}'."),
                SpecModuleHelpers.ExplanationField,
                SpecModuleHelpers.McqLayoutOverridesField
            ],
            Example: new
            {
                type = "diff",
                mode = "spot-wrong",
                title = "Gram-Positive vs Gram-Negative",
                headers = new[] { "Property", "Gram-Positive", "Gram-Negative" },
                rows = new[] { new[] { "Outer membrane", "~~Present~~ -> Absent | None", "Present" } },
                explanation = "Gram-positive bacteria lack an outer lipid membrane."
            },
            Scope: "content",
            Category: "question");

    public Task LintQuestionAsync(Question question, SpecLintContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq) return Task.CompletedTask;
        if (!SpecModuleHelpers.TryDeserializePayload<DifferentiationPayload>(pq, "Differentiation", context, out var p)) return Task.CompletedTask;
        var mode = Phase2PayloadRules.NormalizeDiffMode(p.Mode);
        if (!Phase2PayloadRules.IsValidDiffMode(mode))
        {
            context.AddError("Lint.InvalidDiffMode", pq.Id, $"Invalid differentiation mode '{p.Mode}'. Supported modes: 'fill', 'spot-wrong', 'rearrange'.");
            return Task.CompletedTask;
        }
        bool tableInvalid = false;
        if (p.Headers is null || p.Headers.Count < 2 || p.Headers.Any(h => h is null) || p.Headers.All(string.IsNullOrWhiteSpace))
        {
            context.AddError("Lint.InvalidDiffTable", pq.Id, "Differentiation table requires at least 2 non-null column headers.");
            tableInvalid = true;
        }
        else if (mode == "rearrange" && p.Headers.Count < 3)
        {
            context.AddError("Lint.InvalidDiffTable", pq.Id, "Differentiation mode 'rearrange' requires at least 3 columns (1 feature column + at least 2 entity columns).");
            tableInvalid = true;
        }
        if (!tableInvalid && p.Alignments is { Count: > 0 })
        {
            if (p.Alignments.Count != p.Headers!.Count ||
                p.Alignments.Any(a => a is null || a.Trim().ToLowerInvariant() is not ("left" or "center" or "right")))
            {
                context.AddError("Lint.InvalidDiffTable", pq.Id, "Differentiation table alignments must match headers length and use 'left', 'center', or 'right'.");
                tableInvalid = true;
            }
        }
        if (!tableInvalid)
        {
            if (p.Rows is null || p.Rows.Count == 0)
            {
                context.AddError("Lint.InvalidDiffTable", pq.Id, "Differentiation table requires at least 1 data row.");
                tableInvalid = true;
            }
            else
            {
                for (int r = 0; r < p.Rows.Count; r++)
                {
                    if (p.Rows[r] is null || p.Rows[r].Count != p.Headers!.Count || p.Rows[r].Any(c => c is null))
                    {
                        context.AddError("Lint.InvalidDiffTable", pq.Id, $"Differentiation row {r + 1} has {p.Rows[r]?.Count ?? 0} cell(s) or null cell, expected {p.Headers!.Count}.");
                        tableInvalid = true;
                    }
                }
            }
        }
        if (tableInvalid) return Task.CompletedTask;

        var parsed = Phase2PayloadRules.ParseDifferentiationTable(mode, p.Headers, p.Rows);
        if (mode == "fill")
        {
            if (!parsed.IsSuccess || parsed.Value.Count(c => c.IsBlank) == 0)
                context.AddError("Lint.DiffMissingBlanks", pq.Id, parsed.IsSuccess ? "Differentiation 'fill' mode requires at least 1 '{{answer}}' blank cell." : parsed.Error!.Description);
            else if (p.SpecialCells is null || p.SpecialCells.Count != parsed.Value.Count ||
                     p.SpecialCells.Any(c => c is null || !c.IsBlank || c.BlankAnswers is null || c.BlankAnswers.Count == 0))
                context.AddError("Lint.InvalidQuestionPayload", pq.Id, "Differentiation 'fill' question has missing or out-of-sync specialCells in payload JSON.");
        }
        else if (mode == "spot-wrong")
        {
            if (!parsed.IsSuccess)
                context.AddError("Lint.DiffMissingFaults", pq.Id, parsed.Error!.Description);
            else if (!p.AllowNoError && parsed.Value.Count(c => c.IsError) == 0)
                context.AddError("Lint.DiffMissingFaults", pq.Id, "Differentiation 'spot-wrong' mode requires at least 1 '~~wrong~~ -> correction' cell unless 'allowNoError' is true.");
            else if (p.SpecialCells is null || p.SpecialCells.Count != parsed.Value.Count ||
                     p.SpecialCells.Any(c => c is null || !c.IsError || c.Corrections is null || c.Corrections.Count == 0))
                context.AddError("Lint.InvalidQuestionPayload", pq.Id, "Differentiation 'spot-wrong' question has missing or out-of-sync specialCells in payload JSON.");
        }
        return Task.CompletedTask;
    }

    public void ProjectQuestionSpec(Question question, JsonObject obj, Func<Question, bool, JsonObject> projectNestedQuestion)
    {
        if (Phase1PayloadCodec.TryDeserialize<DifferentiationPayload>(question.PayloadJson, out var diff) && diff is not null)
        {
            obj["mode"] = diff.Mode;
            SpecModuleHelpers.AddIfNotEmpty(obj, "title", diff.Title);
            obj["bank"] = diff.Bank;
            obj["fuzzy"] = diff.Fuzzy;
            obj["caseSensitive"] = diff.CaseSensitive;
            obj["allowNoError"] = diff.AllowNoError;
            SpecModuleHelpers.AddIfNotEmpty(obj, "placeholder", diff.Placeholder);
            obj["headers"] = SpecModuleHelpers.ToStringArray(diff.Headers ?? []);
            if (diff.Alignments is { Count: > 0 })
                obj["alignments"] = SpecModuleHelpers.ToStringArray(diff.Alignments);
            obj["rows"] = SpecModuleHelpers.ToStringMatrix(diff.Rows ?? []);
            SpecModuleHelpers.AddIfNotEmpty(obj, "explanation", diff.Explanation);
        }
    }

    public string ProjectQuestionMarkdown(Question question, string fence, Func<Question, string, string> projectNestedQuestion)
    {
        var sb = new StringBuilder();
        var refAttr = fence == ":::" && !string.IsNullOrWhiteSpace(question.RefKey) ? $"ref=\"{question.RefKey}\"" : null;
        Phase1PayloadCodec.TryDeserialize<DifferentiationPayload>(question.PayloadJson, out var diff);
        var attrs = new List<string>();
        if (refAttr is not null) attrs.Add(refAttr);
        attrs.Add($"mode=\"{diff?.Mode ?? "fill"}\"");
        if (diff is not null)
        {
            if (!string.IsNullOrWhiteSpace(diff.Title)) attrs.Add($"title=\"{SpecModuleHelpers.EscapeAttr(diff.Title)}\"");
            if (diff.Bank) attrs.Add("bank=true");
            if (!diff.Fuzzy) attrs.Add("fuzzy=false");
            if (diff.CaseSensitive) attrs.Add("caseSensitive=true");
            if (diff.AllowNoError) attrs.Add("allowNoError=true");
            if (!string.IsNullOrWhiteSpace(diff.Placeholder)) attrs.Add($"placeholder=\"{SpecModuleHelpers.EscapeAttr(diff.Placeholder)}\"");
        }
        sb.AppendLine($"{fence}diff{{{string.Join(' ', attrs)}}}");
        SpecModuleHelpers.AppendMarkdownTable(sb, diff?.Headers ?? [], diff?.Alignments ?? [], diff?.Rows ?? []);
        SpecModuleHelpers.AppendExplanationAndLayout(sb, diff?.Explanation, fence == ":::" ? question.LayoutOverrides : null, fence);
        sb.Append(fence);
        return sb.ToString();
    }

    private static readonly HashSet<string> PatchFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "mode", "title", "bank", "fuzzy", "caseSensitive", "allowNoError", "placeholder", "headers", "alignments", "rows", "explanation", "ref", "layoutOverrides"
    };

    public IReadOnlySet<string> AllowedPatchFields => PatchFields;

    public bool TryParsePatchSetValue(string topKeyLower, string rawValue, out JsonNode? parsedValue)
    {
        if (topKeyLower is "bank" or "fuzzy" or "casesensitive" or "allownoerror" &&
            !string.Equals(rawValue.Trim(), "null", StringComparison.OrdinalIgnoreCase))
            return SpecPatchHelpers.TryParseBoolSetValue(rawValue, out parsedValue);
        parsedValue = null;
        return false;
    }

    public Task<Result> PatchQuestionAsync(Question question, JsonObject patch, SpecPatchContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq ||
            !Phase1PayloadCodec.TryDeserialize<DifferentiationPayload>(pq.PayloadJson, out var current) || current is null)
            return Task.FromResult<Result>(new Error("Patch.InvalidValue", "Existing differentiation question has corrupted payload JSON.", ErrorType.Validation));

        var mode = current.Mode;
        var title = current.Title;
        var bank = current.Bank;
        var fuzzy = current.Fuzzy;
        var caseSensitive = current.CaseSensitive;
        var allowNoError = current.AllowNoError;
        var headers = current.Headers ?? [];
        var alignments = current.Alignments ?? [];
        var rows = current.Rows ?? [];
        var specialCells = current.SpecialCells ?? [];
        var explanation = current.Explanation;
        var placeholder = current.Placeholder;
        bool recomputeSpecial = false;

        if (SpecPatchHelpers.TryGetProp(patch, "mode", out var modeNode))
        {
            if (modeNode is null || modeNode.GetValueKind() != JsonValueKind.String)
                return Task.FromResult<Result>(new Error("Patch.InvalidValue", "'mode' must be 'fill', 'spot-wrong', or 'rearrange'.", ErrorType.Validation, Path: "mode"));
            var normMode = Phase2PayloadRules.NormalizeDiffMode(modeNode.GetValue<string>());
            if (!Phase2PayloadRules.IsValidDiffMode(normMode))
                return Task.FromResult<Result>(new Error("Patch.InvalidValue", $"Invalid differentiation mode '{normMode}'. Use 'fill', 'spot-wrong', or 'rearrange'.", ErrorType.Validation, Path: "mode"));
            mode = normMode;
            recomputeSpecial = true;
        }
        if (SpecPatchHelpers.TryReadNullableString(patch, "title", out var tVal, out var tErr)) title = tVal;
        else if (tErr is not null) return Task.FromResult<Result>(tErr);
        if (SpecPatchHelpers.TryReadBool(patch, "bank", out var bVal, out var bErr)) bank = bVal;
        else if (bErr is not null) return Task.FromResult<Result>(bErr);
        if (SpecPatchHelpers.TryReadBool(patch, "fuzzy", out var fVal, out var fErr)) fuzzy = fVal;
        else if (fErr is not null) return Task.FromResult<Result>(fErr);
        if (SpecPatchHelpers.TryReadBool(patch, "caseSensitive", out var csVal, out var csErr)) caseSensitive = csVal;
        else if (csErr is not null) return Task.FromResult<Result>(csErr);
        if (SpecPatchHelpers.TryReadBool(patch, "allowNoError", out var aneVal, out var aneErr)) allowNoError = aneVal;
        else if (aneErr is not null) return Task.FromResult<Result>(aneErr);

        var gridRes = SpecPatchHelpers.PatchTableGridFields(patch, 2, "Differentiation", ref headers, ref alignments, ref rows, out bool gridChanged);
        if (!gridRes.IsSuccess) return Task.FromResult<Result>(gridRes.Error!);
        if (gridChanged) recomputeSpecial = true;

        if (SpecPatchHelpers.TryReadNullableString(patch, "placeholder", out var phVal, out var phErr)) placeholder = phVal;
        else if (phErr is not null) return Task.FromResult<Result>(phErr);

        if (SpecPatchHelpers.TryReadNullableString(patch, "explanation", out var expVal, out var expErr)) explanation = expVal;
        else if (expErr is not null) return Task.FromResult<Result>(expErr);

        if (headers.Count < 2)
            return Task.FromResult<Result>(new Error("Patch.InvalidValue", "Differentiation table requires at least 2 columns.", ErrorType.Validation, Path: "headers"));
        if (mode == "rearrange" && headers.Count < 3)
            return Task.FromResult<Result>(new Error("Patch.InvalidValue", "Differentiation mode 'rearrange' requires at least 3 columns.", ErrorType.Validation, Path: "headers"));
        for (int r = 0; r < rows.Count; r++)
        {
            if (rows[r] is null || rows[r].Count != headers.Count)
                return Task.FromResult<Result>(new Error("Patch.InvalidValue", $"Differentiation row {r + 1} has {rows[r]?.Count ?? 0} cell(s), expected {headers.Count}.", ErrorType.Validation, Path: "rows"));
        }

        if (recomputeSpecial)
        {
            var specialRes = Phase2PayloadRules.ParseDifferentiationTable(mode, headers, rows);
            if (!specialRes.IsSuccess) return Task.FromResult<Result>(specialRes.Error!);
            specialCells = specialRes.Value;
        }

        return Task.FromResult(pq.SetPayloadJson(Phase1PayloadCodec.Serialize(new DifferentiationPayload(
            mode, title, bank, fuzzy, caseSensitive, allowNoError, headers, alignments, rows, specialCells, explanation, placeholder))));
    }
}
