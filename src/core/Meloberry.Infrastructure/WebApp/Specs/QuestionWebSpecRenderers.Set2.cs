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
                        htmlRow.Add(RenderDiffFillCellHtml(cellText, blankCounter++, ctx));
                        continue;
                    }
                    if (mode == "spot-wrong" && spec.IsError)
                    {
                        htmlRow.Add(ctx.RenderInlineSafeMarkdownHtml(spec.WrongText ?? cellText));
                        continue;
                    }
                }
                htmlRow.Add(ctx.RenderInlineSafeMarkdownHtml(cellText));
            }
            rowsHtml.Add(htmlRow);
            rowsRaw?.Add(rawRow!);
        }

        int slotIdx = 0;
        var specialModels = specials
            .Where(sc => sc is not null)
            .Select(sc =>
            {
                var answers = sc.BlankAnswers?.ToList();
                var corrections = sc.Corrections?.ToList();
                return new DiffCellRenderModel(
                    sc.RowIndex,
                    sc.ColIndex,
                    sc.IsBlank ? slotIdx++ : -1,
                    sc.IsBlank,
                    answers,
                    answers is { Count: > 0 } ? ctx.RenderInlineSafeMarkdownHtml(answers[0]) : null,
                    sc.IsError,
                    corrections,
                    corrections is { Count: > 0 } ? ctx.RenderInlineSafeMarkdownHtml(corrections[0]) : null);
            }).ToList();

        var expHtml = !string.IsNullOrWhiteSpace(dp.Explanation) ? ctx.RenderSafeMarkdownHtml(dp.Explanation) : null;
        var effectiveAlignments = (alignmentsList.Count == 0 || alignmentsList.All(a => string.Equals(a, "left", StringComparison.OrdinalIgnoreCase)))
            ? null
            : alignmentsList.ToList();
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
                dp.Placeholder),
            RefKey: question.RefKey);
    }

    private static string RenderDiffFillCellHtml(string cellText, int slotIdx, WebSpecRenderContext ctx)
    {
        var spansRes = PayloadRules.FindFillBlankSpans(cellText);
        if (!spansRes.IsSuccess || spansRes.Value.Count == 0)
            return ctx.RenderInlineSafeMarkdownHtml(cellText);
        var span = spansRes.Value[0];
        var replaced = string.Concat(
            cellText.AsSpan(0, span.OpenIndex),
            $"MBYDIFFSLOT{slotIdx}END",
            cellText.AsSpan(span.CloseIndex + 2));
        return ctx.RenderInlineSafeMarkdownHtml(replaced);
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
                expHtml),
            RefKey: question.RefKey);
    }

    public void ContributeQuestionFeatures(SlideRenderModel s, WebAppFeatureAccumulator features)
    {
        features.Add(WebAppFeatures.Mechanism);
        if (s.Mechanism is not null)
        {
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
            .Select(b => new RelabelBoxRenderModel(b.Index, b.Label, (b.Aliases ?? []).ToList(), b.Rect[0], b.Rect[1], b.Rect[2], b.Rect[3]))
            .ToList();
        var promptHtml = !string.IsNullOrWhiteSpace(rel.Prompt) ? ctx.RenderSafeMarkdownHtml(rel.Prompt) : null;
        var expHtml = !string.IsNullOrWhiteSpace(rel.Explanation) ? ctx.RenderSafeMarkdownHtml(rel.Explanation) : null;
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
                expHtml),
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

internal sealed class CaseWebSpecRenderer : IWebSpecRenderer
{
    public static CaseWebSpecRenderer Instance { get; } = new();
    public string Kind => "case";
    public QuestionType? QuestionType => Domain.ContentSpecs.Ir.QuestionType.CaseGroup;

    public SlideRenderModel BuildQuestionSlide(
        Question question, IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout, IReadOnlyDictionary<string, string> fullLayout, WebSpecRenderContext ctx)
    {
        if (!PayloadCodec.TryDeserialize<CaseGroupPayload>(question.PayloadJson, out var cs) || cs is null)
            return new SlideRenderModel(question.Id, Kind, mergedLayout, null, null, null, null);

        var parentExplicitOverrides = ctx.MergeSparseOverrides("mcq", componentOverrides, question.LayoutOverrides);
        var subSlides = new List<SlideRenderModel>();
        foreach (var sub in cs.Questions ?? [])
        {
            if (sub is null || !Quiz.TryParseQuestionType(sub.Type, out var subType) || subType == Domain.ContentSpecs.Ir.QuestionType.CaseGroup)
                continue;
            var subTargetType = subType == Domain.ContentSpecs.Ir.QuestionType.Flashcard ? "flashcard" : "mcq";
            var filteredOverrides = ctx.FilterOverridesForTarget(subTargetType, parentExplicitOverrides);
            var subId = $"{question.Id}_sub{sub.Index}";
            var childDomain = sub.RehydrateToDomainQuestion(subType, subId, question.ContainerId);
            subSlides.Add(ctx.BuildQuestionSlide(childDomain, layouts, filteredOverrides));
        }

        var expHtml = !string.IsNullOrWhiteSpace(cs.Explanation) ? ctx.RenderSafeMarkdownHtml(cs.Explanation) : null;
        return new SlideRenderModel(question.Id, "case", mergedLayout, null, null, null, null,
            CaseGroup: new CaseGroupRenderModel(
                cs.Title,
                ctx.RenderOptionalTitleHtml(cs.Title),
                ctx.RenderSafeMarkdownHtml(cs.Stem),
                ctx.EncodeAssetPath(cs.ImagePath),
                !string.IsNullOrWhiteSpace(cs.Caption) ? ctx.RenderSafeMarkdownHtml(cs.Caption) : null,
                subSlides,
                expHtml),
            RefKey: question.RefKey);
    }

    public void ContributeQuestionFeatures(SlideRenderModel s, WebAppFeatureAccumulator features)
    {
        features.Add(WebAppFeatures.Case);
        if (s.CaseGroup is not null)
        {
            if (!string.IsNullOrWhiteSpace(s.CaseGroup.ImagePath)) features.Add(WebAppFeatures.Images);
            features.InspectHtml(s.CaseGroup.TitleHtml);
            features.InspectHtml(s.CaseGroup.StemHtml);
            features.InspectHtml(s.CaseGroup.CaptionHtml);
            features.InspectHtml(s.CaseGroup.ExplanationHtml);
            foreach (var sub in s.CaseGroup.Questions) features.VisitSlide(sub);
        }
    }
}
