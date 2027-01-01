using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Contracts;

namespace Meloberry.Infrastructure.WebApp.Specs.Questions;

internal sealed class DiffWebSpecPlugin : IWebSpecPlugin
{
    public static DiffWebSpecPlugin Instance { get; } = new();
    public string Kind => "diff";
    public QuestionType? QuestionType => Domain.ContentSpecs.Ir.QuestionType.Differentiation;
    public IReadOnlyList<string> RequiredCapabilities { get; } =
    [
        WebCapabilities.GradedCore,
        WebCapabilities.RecallMatching,
        WebCapabilities.BlankInput,
        WebCapabilities.NoErrorToggle,
        WebCapabilities.DragAndDrop,
        WebCapabilities.Shuffle
    ];

    private static readonly IReadOnlyList<WebComponentModule> Modules =
    [
        new("diff", "questions", f => f.HasSpec("diff"), WebAppRuntimeAssetLoader.Load("questions", "diff.css"), WebAppRuntimeAssetLoader.Load("questions", "diff.js"))
    ];

    public IReadOnlyList<WebComponentModule> GetRuntimeModules() => Modules;

    public SlideRenderModel BuildQuestionSlide(
        Question question, IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout, IReadOnlyDictionary<string, string> fullLayout, WebSpecRenderContext ctx)
    {
        if (!PayloadCodec.TryDeserialize<DifferentiationPayload>(question.PayloadJson, out var dp) || dp is null)
            return new SlideRenderModel(question.Id, Kind, LayoutOverrides: mergedLayout);

        var mode = PayloadRules.NormalizeDiffMode(dp.Mode);
        var headersList = dp.Headers ?? [];
        var alignmentsList = dp.Alignments ?? [];
        var rowsList = dp.Rows ?? [];
        var specials = dp.SpecialCells ?? [];
        var specialMap = specials
            .Where(sc => sc is not null)
            .GroupBy(sc => (sc.RowIndex, sc.ColIndex))
            .ToDictionary(g => g.Key, g => g.First());

        var headersHtml = headersList.Select(h => ctx.RenderInlineSafeMarkdownHtml(h ?? string.Empty)).ToList();
        var rowsHtml = new List<List<string>>(rowsList.Count);
        var rowsRaw = mode == "rearrange" ? new List<List<string>>(rowsList.Count) : null;
        int blankCounter = 0;

        var specialModels = new List<DiffCellRenderModel>();

        for (int r = 0; r < rowsList.Count; r++)
        {
            var srcRow = rowsList[r] ?? [];
            var htmlRow = new List<string>(srcRow.Count);
            var rawRow = rowsRaw is not null ? new List<string>(srcRow.Count) : null;
            for (int c = 0; c < srcRow.Count; c++)
            {
                var cellText = srcRow[c] ?? string.Empty;
                rawRow?.Add(cellText);
                if (specialMap.TryGetValue((r, c), out var spec))
                {
                    if (mode == "fill" && spec.IsBlank)
                    {
                        var cellSlots = spec.BlankSlots is { Count: > 0 }
                            ? spec.BlankSlots
                            : (spec.BlankAnswers is { Count: > 0 } ? [new FillBlankSlot(1, spec.BlankAnswers)] : []);
                        htmlRow.Add(RenderDiffFillCellHtml(cellText, ref blankCounter, cellSlots, r, c, specialModels, ctx));
                        continue;
                    }
                    if (mode == "spot-wrong" && spec.IsError)
                    {
                        var corrections = spec.Corrections?.ToList();
                        specialModels.Add(new DiffCellRenderModel(
                            r, c, -1, false, null, null, true, corrections,
                            corrections is { Count: > 0 } ? ctx.RenderInlineSafeMarkdownHtml(corrections[0]) : null));
                        htmlRow.Add(ctx.RenderInlineSafeMarkdownHtml(spec.WrongText ?? cellText));
                        continue;
                    }
                }
                htmlRow.Add(ctx.RenderInlineSafeMarkdownHtml(cellText));
            }
            rowsHtml.Add(htmlRow);
            rowsRaw?.Add(rawRow!);
        }

        var expHtml = !string.IsNullOrWhiteSpace(dp.Explanation) ? ctx.RenderSafeMarkdownHtml(dp.Explanation) : null;
        var effectiveAlignments = (alignmentsList.Count == 0 || alignmentsList.All(a => string.Equals(a, "left", StringComparison.OrdinalIgnoreCase)))
            ? null
            : alignmentsList.ToList();
        var distractorsRaw = dp.Distractors is { Count: > 0 } ? dp.Distractors.ToList() : null;
        var distractorsHtml = distractorsRaw is { Count: > 0 }
            ? distractorsRaw.Select(d => ctx.RenderInlineSafeMarkdownHtml(d)).ToList()
            : null;
        return new SlideRenderModel(
            question.Id,
            "diff",
            LayoutOverrides: mergedLayout,
            RefKey: question.RefKey,
            SpecData: new DifferentiationRenderModel(
                mode,
                dp.Title,
                ctx.RenderOptionalTitleHtml(dp.Title),
                dp.Bank,
                dp.Fuzzy,
                dp.CaseSensitive,
                dp.AllowNoError,
                headersHtml,
                effectiveAlignments,
                rowsHtml,
                rowsRaw,
                specialModels,
                expHtml,
                dp.Placeholder,
                distractorsHtml,
                distractorsRaw,
                dp.RequireFix,
                dp.ShuffleBank));
    }

    private static string RenderDiffFillCellHtml(
        string cellText,
        ref int blankCounter,
        IReadOnlyList<FillBlankSlot> cellSlots,
        int rowIdx,
        int colIdx,
        List<DiffCellRenderModel> specialModels,
        WebSpecRenderContext ctx)
    {
        var spansRes = PayloadRules.FindFillBlankSpans(cellText);
        if (!spansRes.IsSuccess || spansRes.Value.Count == 0)
            return ctx.RenderInlineSafeMarkdownHtml(cellText);

        var sb = new System.Text.StringBuilder();
        int pos = 0;
        for (int i = 0; i < spansRes.Value.Count; i++)
        {
            var span = spansRes.Value[i];
            int sIdx = blankCounter++;
            var answers = i < cellSlots.Count ? cellSlots[i].Answers.ToList() : [];
            specialModels.Add(new DiffCellRenderModel(
                rowIdx, colIdx, sIdx, true, answers,
                answers.Count > 0 ? ctx.RenderInlineSafeMarkdownHtml(answers[0]) : null,
                false, null, null));
            sb.Append(cellText, pos, span.OpenIndex - pos);
            sb.Append($"MBYDIFFSLOT{sIdx}END");
            pos = span.CloseIndex + 2;
        }
        if (pos < cellText.Length)
            sb.Append(cellText, pos, cellText.Length - pos);
        return ctx.RenderInlineSafeMarkdownHtml(sb.ToString());
    }

    public void ContributeQuestionFeatures(SlideRenderModel s, WebAppFeatureAccumulator features)
    {
        if (s.SpecData is DifferentiationRenderModel diff)
        {
            features.InspectHtml(diff.TitleHtml);
            features.InspectHtml(diff.ExplanationHtml);
            foreach (var h in diff.HeadersHtml) features.InspectHtml(h);
            foreach (var r in diff.RowsHtml) foreach (var c in r) features.InspectHtml(c);
            foreach (var sc in diff.SpecialCells)
            {
                features.InspectHtml(sc.PrimaryAnswerHtml);
                features.InspectHtml(sc.PrimaryCorrectionHtml);
            }
            foreach (var dh in diff.DistractorsHtml ?? [])
                features.InspectHtml(dh);
        }
    }
}
