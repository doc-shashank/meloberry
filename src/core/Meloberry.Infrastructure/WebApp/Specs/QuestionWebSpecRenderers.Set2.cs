using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.WebApp.Components;
using static Meloberry.Infrastructure.WebApp.SlidingWebAppGenerator;

namespace Meloberry.Infrastructure.WebApp.Specs;

internal sealed class DiffWebSpecRenderer : IWebSpecRenderer
{
    public static DiffWebSpecRenderer Instance { get; } = new();
    public string Kind => "diff";
    public QuestionType? QuestionType => Domain.ContentSpecs.Ir.QuestionType.Differentiation;

    public SlideRenderModel BuildQuestionSlide(
        Question question, IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout, IReadOnlyDictionary<string, string> fullLayout, WebSpecRenderContext ctx)
    {
        if (!PayloadCodec.TryDeserialize<DifferentiationPayload>(question.PayloadJson, out var dp) || dp is null)
            return new SlideRenderModel(question.Id, Kind, mergedLayout, null, null, null, null);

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
        return new SlideRenderModel(question.Id, "diff", mergedLayout, null, null, null, null,
            Differentiation: new DifferentiationRenderModel(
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
                dp.ShuffleBank),
            RefKey: question.RefKey);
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
        features.Add(WebAppFeatures.Diff);
        if (s.Differentiation is not null)
        {
            features.InspectHtml(s.Differentiation.TitleHtml);
            features.InspectHtml(s.Differentiation.ExplanationHtml);
            foreach (var h in s.Differentiation.HeadersHtml) features.InspectHtml(h);
            foreach (var r in s.Differentiation.RowsHtml) foreach (var c in r) features.InspectHtml(c);
            foreach (var sc in s.Differentiation.SpecialCells)
            {
                features.InspectHtml(sc.PrimaryAnswerHtml);
                features.InspectHtml(sc.PrimaryCorrectionHtml);
            }
            foreach (var dh in s.Differentiation.DistractorsHtml ?? [])
                features.InspectHtml(dh);
        }
    }
}

internal sealed class MechanismWebSpecRenderer : IWebSpecRenderer
{
    public static MechanismWebSpecRenderer Instance { get; } = new();
    public string Kind => "mechanism";
    public QuestionType? QuestionType => Domain.ContentSpecs.Ir.QuestionType.Mechanism;

    public SlideRenderModel BuildQuestionSlide(
        Question question, IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout, IReadOnlyDictionary<string, string> fullLayout, WebSpecRenderContext ctx)
    {
        if (!PayloadCodec.TryDeserialize<MechanismPayload>(question.PayloadJson, out var mp) || mp is null)
            return new SlideRenderModel(question.Id, Kind, mergedLayout, null, null, null, null);

        var steps = (mp.Steps ?? [])
            .Where(s => s is not null)
            .Select(s => new MechanismStepRenderModel(s.StepId, s.OrderGroup, ctx.RenderInlineSafeMarkdownHtml(s.Text ?? string.Empty), s.IsDistractor))
            .ToList();
        var expHtml = !string.IsNullOrWhiteSpace(mp.Explanation) ? ctx.RenderSafeMarkdownHtml(mp.Explanation) : null;
        return new SlideRenderModel(question.Id, "mechanism", mergedLayout, null, null, null, null,
            Mechanism: new MechanismRenderModel(
                mp.Title,
                ctx.RenderOptionalTitleHtml(mp.Title),
                steps,
                expHtml,
                ctx.EncodeAssetPath(mp.ImagePath),
                mp.ShowTargetCount,
                mp.ShuffleBank),
            RefKey: question.RefKey);
    }

    public void ContributeQuestionFeatures(SlideRenderModel s, WebAppFeatureAccumulator features)
    {
        features.Add(WebAppFeatures.Mechanism);
        if (s.Mechanism is not null)
        {
            if (!string.IsNullOrWhiteSpace(s.Mechanism.ImagePath)) features.Add(WebAppFeatures.Images);
            features.InspectHtml(s.Mechanism.TitleHtml);
            features.InspectHtml(s.Mechanism.ExplanationHtml);
            foreach (var st in s.Mechanism.Steps) features.InspectHtml(st.Html);
        }
    }
}

internal sealed class RelabelWebSpecRenderer : IWebSpecRenderer
{
    public static RelabelWebSpecRenderer Instance { get; } = new();
    public string Kind => "relabel";
    public QuestionType? QuestionType => Domain.ContentSpecs.Ir.QuestionType.RelabelImage;

    public SlideRenderModel BuildQuestionSlide(
        Question question, IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout, IReadOnlyDictionary<string, string> fullLayout, WebSpecRenderContext ctx)
    {
        if (!PayloadCodec.TryDeserialize<RelabelImagePayload>(question.PayloadJson, out var rel) || rel is null)
            return new SlideRenderModel(question.Id, Kind, mergedLayout, null, null, null, null);

        var boxes = (rel.Boxes ?? [])
            .Where(b => b is not null && b.Rect is { Count: 4 })
            .Select(b => new RelabelBoxRenderModel(
                b.Index,
                b.Label,
                (b.Aliases ?? []).ToList(),
                b.Rect[0],
                b.Rect[1],
                b.Rect[2],
                b.Rect[3],
                b.Rects is { Count: > 1 }
                    ? b.Rects.Where(r => r is { Count: 4 }).Select(r => r.ToList()).ToList()
                    : null))
            .ToList();
        var promptHtml = !string.IsNullOrWhiteSpace(rel.Prompt) ? ctx.RenderSafeMarkdownHtml(rel.Prompt) : null;
        var expHtml = !string.IsNullOrWhiteSpace(rel.Explanation) ? ctx.RenderSafeMarkdownHtml(rel.Explanation) : null;
        var avoidRects = rel.AvoidRects is { Count: > 0 }
            ? rel.AvoidRects.Where(r => r is { Count: 4 }).Select(r => r.ToList()).ToList()
            : null;
        return new SlideRenderModel(question.Id, "relabel", mergedLayout, null, null, null, null,
            Relabel: new RelabelRenderModel(
                ctx.EncodeAssetPath(rel.ImagePath) ?? string.Empty,
                promptHtml,
                PayloadRules.NormalizeRelabelMode(rel.Mode),
                PayloadRules.NormalizeRelabelStyle(rel.Style),
                rel.Fuzzy,
                rel.CaseSensitive,
                boxes,
                (rel.Distractors ?? []).ToList(),
                expHtml,
                avoidRects is { Count: > 0 } ? avoidRects : null,
                rel.UniformMaskWidth,
                rel.ShuffleBank),
            RefKey: question.RefKey);
    }

    public void ContributeQuestionFeatures(SlideRenderModel s, WebAppFeatureAccumulator features)
    {
        features.Add(WebAppFeatures.Relabel);
        features.Add(WebAppFeatures.Images);
        features.InspectHtml(s.Relabel?.PromptHtml);
        features.InspectHtml(s.Relabel?.ExplanationHtml);
    }
}
