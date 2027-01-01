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
    public string AuthoringHint => "Set mode ('fill'|'spot-wrong'|'rearrange') with headers/rows arrays (or a GFM pipe table bodyFile).";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "diff",
            CompactSignature: """
                // Quiz spec: diff (comparative table drill: mode="fill" | "spot-wrong" | "rearrange")
                { id?:string, topic:"diff", bodyFile?:"content/*.md", data:{ mode:"fill"|"spot-wrong"|"rearrange", title?:string, bank?:bool, distractors?:string[], requireFix?:bool, shuffleBank?:bool, fuzzy?:bool, caseSensitive?:bool, allowNoError?:bool, placeholder?:string, headers?:string[], alignments?:("left"|"center"|"right")[], rows?:string[][], explanation?:string }, layoutOverrides?:Record<string,string> }
                """,
            Command: "Inside quiz or caseStudy specs[]",
            Summary: "Comparative differentiation table supporting multi-blank fill cells (with optional bank & distractors), spot-wrong cells (with optional requireFix), and row-wise rearrange.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.RefField,
                SpecModuleHelpers.TopicField("diff"),
                new("mode", "string", true, "Interaction mode.", ["fill", "spot-wrong", "rearrange"]),
                new("title", "string", false, "Optional table prompt/header title (Markdown/KaTeX supported)."),
                new("bank", "boolean", false, "Show clickable word bank in 'fill' mode (default false)."),
                new("distractors", "array<string>", false, "Optional decoy chips added to the word bank in 'fill' mode."),
                new("requireFix", "boolean", false, "Require typing corrections for flagged cells in 'spot-wrong' mode (default false)."),
                new("shuffleBank", "boolean", false, "Shuffle bank chips / rearrange rows on each WebApp opening (default true)."),
                new("fuzzy", "boolean", false, "Allow Levenshtein distance <= 1 in 'fill'/'spot-wrong' mode (default true)."),
                new("caseSensitive", "boolean", false, "Require exact case match in 'fill' mode (default false)."),
                new("allowNoError", "boolean", false, "Display 'No Error' option in 'spot-wrong' mode (default false)."),
                new("placeholder", "string", false, "Optional blank input placeholder text in 'fill' mode."),
                new("headers", "array<string>", true, ">=2 column headers (>=3 for 'rearrange'; or provide GFM pipe table via bodyFile)."),
                new("alignments", "array<string>", false, "Optional per-column alignment ('left' | 'center' | 'right'); length must match headers.length."),
                new("rows", "array<array<string>>", true, ">=1 row; mark 'fill' blanks with '{{ans | alias}}' (1+ per cell) and 'spot-wrong' faults with '~~wrong~~ -> fix | alias'."),
                SpecModuleHelpers.ExplanationField,
                SpecModuleHelpers.McqLayoutOverridesField
            ],
            Example: new
            {
                mode = "spot-wrong",
                title = "Gram-Positive vs Gram-Negative",
                headers = new[] { "Property", "Gram-Positive", "Gram-Negative" },
                rows = new[] { new[] { "Outer membrane", "~~Present~~ -> Absent | None", "Present" } },
                explanation = "Gram-positive bacteria lack an outer lipid membrane."
            },
            Scope: "content",
            Category: "question");

    public Task<Result<string?>> MaterializeQuestionPayloadAsync(SpecPayloadMaterializationContext context, CancellationToken ct)
    {
        if (!PayloadCodec.TryDeserialize<DifferentiationPayload>(context.Spec.PayloadJson, out var parsed) || parsed is null)
            return Task.FromResult<Result<string?>>(new Error("Json.InvalidQuestion", "Differentiation question requires 'mode', 'headers', and 'rows'.", ErrorType.Validation));

        var mode = PayloadRules.NormalizeDiffMode(parsed.Mode);
        var headers = parsed.Headers ?? [];
        var rows = parsed.Rows ?? [];
        var alignments = parsed.Alignments is { Count: > 0 }
            ? parsed.Alignments
            : Enumerable.Repeat("left", headers.Count).ToList();
        var specialRes = PayloadRules.ParseDifferentiationTable(mode, headers, rows);
        var distractors = (parsed.Distractors ?? [])
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Select(d => d.Trim())
            .ToList();
        return Task.FromResult(Result<string?>.Success(PayloadCodec.Serialize(new DifferentiationPayload(
            mode,
            string.IsNullOrWhiteSpace(parsed.Title) ? null : parsed.Title.Trim(),
            parsed.Bank,
            parsed.Fuzzy,
            parsed.CaseSensitive,
            parsed.AllowNoError,
            headers,
            alignments,
            rows,
            specialRes.IsSuccess ? specialRes.Value : [],
            string.IsNullOrWhiteSpace(parsed.Explanation) ? null : parsed.Explanation.Trim(),
            string.IsNullOrWhiteSpace(parsed.Placeholder) ? null : parsed.Placeholder.Trim(),
            distractors.Count > 0 ? distractors : null,
            parsed.RequireFix,
            parsed.ShuffleBank))));
    }

    public Task LintQuestionAsync(Question question, SpecLintContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq) return Task.CompletedTask;
        if (!SpecModuleHelpers.TryDeserializePayload<DifferentiationPayload>(pq, "Differentiation", context, out var p)) return Task.CompletedTask;
        var mode = PayloadRules.NormalizeDiffMode(p.Mode);
        if (!PayloadRules.IsValidDiffMode(mode))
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

        var parsed = PayloadRules.ParseDifferentiationTable(mode, p.Headers, p.Rows);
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
}
