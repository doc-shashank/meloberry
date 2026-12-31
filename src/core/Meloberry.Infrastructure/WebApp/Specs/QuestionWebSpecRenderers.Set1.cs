using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.WebApp.Components;
using static Meloberry.Infrastructure.WebApp.SlidingWebAppGenerator;

namespace Meloberry.Infrastructure.WebApp.Specs;

internal sealed class McqWebSpecRenderer : IWebSpecRenderer
{
    public static McqWebSpecRenderer Instance { get; } = new();
    public string Kind => "mcq";
    public QuestionType? QuestionType => Domain.ContentSpecs.Ir.QuestionType.Mcq;

    public SlideRenderModel BuildQuestionSlide(
        Question question, IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout, IReadOnlyDictionary<string, string> fullLayout, WebSpecRenderContext ctx)
    {
        if (question is not McqQuestion mcq)
            return new SlideRenderModel(question.Id, Kind, mergedLayout, null, null, null, null);

        var options = mcq.Options.Select(o => new McqOptionRenderModel(
            o.Index,
            !string.IsNullOrWhiteSpace(o.Text) ? ctx.RenderSafeMarkdownHtml(o.Text) : null,
            ctx.EncodeAssetPath(o.ImagePath),
            o.IsCorrect,
            !string.IsNullOrWhiteSpace(o.Explanation) ? ctx.RenderSafeMarkdownHtml(o.Explanation) : null)).ToList();
        var explanationHtml = !string.IsNullOrWhiteSpace(mcq.Explanation) ? ctx.RenderSafeMarkdownHtml(mcq.Explanation) : null;
        return new SlideRenderModel(mcq.Id, "mcq", mergedLayout,
            new McqRenderModel(ctx.RenderSafeMarkdownHtml(mcq.Text), mcq.IsMultiCorrect, options, ctx.EncodeAssetPath(mcq.ImagePath), explanationHtml, mcq.ShuffleOptions),
            null, null, null,
            RefKey: question.RefKey);
    }

    public void ContributeQuestionFeatures(SlideRenderModel s, WebAppFeatureAccumulator features)
    {
        features.Add(WebAppFeatures.Mcq);
        if (s.Mcq is not null)
        {
            if (s.Mcq.ShuffleOptions)
                features.Add(WebAppFeatures.Shuffle);
            if (!string.IsNullOrWhiteSpace(s.Mcq.ImagePath) || s.Mcq.Options.Any(o => !string.IsNullOrWhiteSpace(o.ImagePath)))
                features.Add(WebAppFeatures.Images);
            features.InspectHtml(s.Mcq.PromptHtml);
            features.InspectHtml(s.Mcq.ExplanationHtml);
            foreach (var o in s.Mcq.Options)
            {
                features.InspectHtml(o.TextHtml);
                features.InspectHtml(o.ExplanationHtml);
            }
        }
    }
}

internal sealed class FlashcardWebSpecRenderer : IWebSpecRenderer
{
    public static FlashcardWebSpecRenderer Instance { get; } = new();
    public string Kind => "flashcard";
    public QuestionType? QuestionType => Domain.ContentSpecs.Ir.QuestionType.Flashcard;

    public SlideRenderModel BuildQuestionSlide(
        Question question, IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout, IReadOnlyDictionary<string, string> fullLayout, WebSpecRenderContext ctx)
    {
        if (question is not FlashcardQuestion card)
            return new SlideRenderModel(question.Id, Kind, mergedLayout, null, null, null, null);

        return new SlideRenderModel(card.Id, "flashcard", mergedLayout, null,
            new FlashcardRenderModel(BuildSideRenderModel(card.Front, fullLayout, ctx), BuildSideRenderModel(card.Back, fullLayout, ctx)),
            null, null,
            RefKey: question.RefKey);
    }

    private static FlashcardSideRenderModel BuildSideRenderModel(
        FlashcardSide side, IReadOnlyDictionary<string, string> cardLayout, WebSpecRenderContext ctx)
    {
        var defaultPos = cardLayout.TryGetValue("defaultTextPosition", out var dtp) && string.Equals(dtp, "aboveImage", StringComparison.OrdinalIgnoreCase)
            ? "aboveImage" : "belowImage";
        var pos = side.IsPositionExplicit
            ? (side.Position == MediaPosition.TextAboveImage ? "aboveImage" : "belowImage")
            : (side.Position == MediaPosition.TextAboveImage ? "aboveImage" : defaultPos);
        return new(!string.IsNullOrWhiteSpace(side.Text) ? ctx.RenderSafeMarkdownHtml(side.Text) : null, ctx.EncodeAssetPath(side.ImagePath), pos);
    }

    public void ContributeQuestionFeatures(SlideRenderModel s, WebAppFeatureAccumulator features)
    {
        features.Add(WebAppFeatures.Flashcard);
        if (s.Flashcard is not null)
        {
            if (!string.IsNullOrWhiteSpace(s.Flashcard.Front.ImagePath) || !string.IsNullOrWhiteSpace(s.Flashcard.Back.ImagePath))
                features.Add(WebAppFeatures.Images);
            features.InspectHtml(s.Flashcard.Front.TextHtml);
            features.InspectHtml(s.Flashcard.Back.TextHtml);
        }
    }
}

internal sealed class FillBlankWebSpecRenderer : IWebSpecRenderer
{
    public static FillBlankWebSpecRenderer Instance { get; } = new();
    public string Kind => "fill-blank";
    public QuestionType? QuestionType => Domain.ContentSpecs.Ir.QuestionType.FillBlank;

    public SlideRenderModel BuildQuestionSlide(
        Question question, IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout, IReadOnlyDictionary<string, string> fullLayout, WebSpecRenderContext ctx)
    {
        if (!PayloadCodec.TryDeserialize<FillBlankPayload>(question.PayloadJson, out var fb) || fb is null)
            return new SlideRenderModel(question.Id, Kind, mergedLayout, null, null, null, null);

        var promptHtml = RenderFillBlankPromptHtml(fb.Text, ctx);
        var blanks = (fb.Blanks ?? []).Select(b =>
        {
            var answers = (b.Answers ?? []).ToList();
            var primaryHtml = answers.Count > 0 ? ctx.RenderInlineSafeMarkdownHtml(answers[0]) : null;
            return new FillBlankSlotRenderModel(b.Index, answers, primaryHtml);
        }).ToList();
        var expHtml = !string.IsNullOrWhiteSpace(fb.Explanation) ? ctx.RenderSafeMarkdownHtml(fb.Explanation) : null;
        return new SlideRenderModel(question.Id, "fill-blank", mergedLayout, null, null, null, null,
            FillBlank: new FillBlankRenderModel(promptHtml, blanks, fb.Fuzzy, fb.CaseSensitive, expHtml, fb.Placeholder, ctx.EncodeAssetPath(fb.ImagePath)),
            RefKey: question.RefKey);
    }

    private static string RenderFillBlankPromptHtml(string template, WebSpecRenderContext ctx)
    {
        if (string.IsNullOrWhiteSpace(template)) return string.Empty;
        var spansRes = PayloadRules.FindFillBlankSpans(template);
        if (!spansRes.IsSuccess || spansRes.Value.Count == 0)
            return ctx.RenderSafeMarkdownHtml(template);

        var sb = new System.Text.StringBuilder();
        int pos = 0;
        for (int slotIdx = 0; slotIdx < spansRes.Value.Count; slotIdx++)
        {
            var span = spansRes.Value[slotIdx];
            sb.Append(template, pos, span.OpenIndex - pos);
            sb.Append($"MBYBLANKSLOT{slotIdx}END");
            pos = span.CloseIndex + 2;
        }
        if (pos < template.Length)
            sb.Append(template, pos, template.Length - pos);
        return ctx.RenderSafeMarkdownHtml(sb.ToString());
    }

    public void ContributeQuestionFeatures(SlideRenderModel s, WebAppFeatureAccumulator features)
    {
        features.Add(WebAppFeatures.FillBlank);
        if (s.FillBlank is not null)
        {
            if (!string.IsNullOrWhiteSpace(s.FillBlank.ImagePath)) features.Add(WebAppFeatures.Images);
            features.InspectHtml(s.FillBlank.PromptHtml);
            features.InspectHtml(s.FillBlank.ExplanationHtml);
            foreach (var b in s.FillBlank.Blanks) features.InspectHtml(b.PrimaryAnswerHtml);
        }
    }
}

internal sealed class AssertionReasonWebSpecRenderer : IWebSpecRenderer
{
    public static AssertionReasonWebSpecRenderer Instance { get; } = new();
    public string Kind => "assertion-reason";
    public QuestionType? QuestionType => Domain.ContentSpecs.Ir.QuestionType.AssertionReason;

    public SlideRenderModel BuildQuestionSlide(
        Question question, IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout, IReadOnlyDictionary<string, string> fullLayout, WebSpecRenderContext ctx)
    {
        if (!PayloadCodec.TryDeserialize<AssertionReasonPayload>(question.PayloadJson, out var ar) || ar is null)
            return new SlideRenderModel(question.Id, Kind, mergedLayout, null, null, null, null);

        var expHtml = !string.IsNullOrWhiteSpace(ar.Explanation) ? ctx.RenderSafeMarkdownHtml(ar.Explanation) : null;
        var customOpts = ar.CustomOptions is { Count: > 0 }
            ? ar.CustomOptions.Select(o => new AssertionReasonCustomOptionRenderModel(o.Code, ctx.RenderInlineSafeMarkdownHtml(o.Label))).ToList()
            : null;
        return new SlideRenderModel(question.Id, "assertion-reason", mergedLayout, null, null, null, null,
            AssertionReason: new AssertionReasonRenderModel(
                ctx.RenderSafeMarkdownHtml(ar.Assertion),
                ctx.RenderSafeMarkdownHtml(ar.Reason),
                ar.Answer,
                ar.Scheme,
                expHtml,
                ctx.EncodeAssetPath(ar.ImagePath),
                customOpts),
            RefKey: question.RefKey);
    }

    public void ContributeQuestionFeatures(SlideRenderModel s, WebAppFeatureAccumulator features)
    {
        features.Add(WebAppFeatures.AssertionReason);
        if (!string.IsNullOrWhiteSpace(s.AssertionReason?.ImagePath)) features.Add(WebAppFeatures.Images);
        features.InspectHtml(s.AssertionReason?.AssertionHtml);
        features.InspectHtml(s.AssertionReason?.ReasonHtml);
        features.InspectHtml(s.AssertionReason?.ExplanationHtml);
        if (s.AssertionReason?.CustomOptions is not null)
            foreach (var o in s.AssertionReason.CustomOptions) features.InspectHtml(o.LabelHtml);
    }
}

internal sealed class SpotErrorWebSpecRenderer : IWebSpecRenderer
{
    public static SpotErrorWebSpecRenderer Instance { get; } = new();
    public string Kind => "spot-error";
    public QuestionType? QuestionType => Domain.ContentSpecs.Ir.QuestionType.SpotError;

    public SlideRenderModel BuildQuestionSlide(
        Question question, IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout, IReadOnlyDictionary<string, string> fullLayout, WebSpecRenderContext ctx)
    {
        if (!PayloadCodec.TryDeserialize<SpotErrorPayload>(question.PayloadJson, out var se) || se is null)
            return new SlideRenderModel(question.Id, Kind, mergedLayout, null, null, null, null);

        var segs = (se.Segments ?? []).Select(s =>
        {
            var corrections = s.Corrections?.ToList();
            var primaryFixHtml = corrections is { Count: > 0 } ? ctx.RenderInlineSafeMarkdownHtml(corrections[0]) : null;
            return new SpotErrorSegmentRenderModel(
                s.SpanIndex,
                ctx.RenderInlineSafeMarkdownHtml(s.Text),
                s.IsCandidate,
                s.IsError,
                corrections,
                primaryFixHtml);
        }).ToList();
        var expHtml = !string.IsNullOrWhiteSpace(se.Explanation) ? ctx.RenderSafeMarkdownHtml(se.Explanation) : null;
        return new SlideRenderModel(question.Id, "spot-error", mergedLayout, null, null, null, null,
            SpotError: new SpotErrorRenderModel(segs, se.RequireFix, se.AllowNoError, se.NoError, expHtml, ctx.EncodeAssetPath(se.ImagePath)),
            RefKey: question.RefKey);
    }

    public void ContributeQuestionFeatures(SlideRenderModel s, WebAppFeatureAccumulator features)
    {
        features.Add(WebAppFeatures.SpotError);
        if (s.SpotError is not null)
        {
            if (!string.IsNullOrWhiteSpace(s.SpotError.ImagePath)) features.Add(WebAppFeatures.Images);
            features.InspectHtml(s.SpotError.ExplanationHtml);
            foreach (var seg in s.SpotError.Segments)
            {
                features.InspectHtml(seg.Html);
                features.InspectHtml(seg.PrimaryCorrectionHtml);
            }
        }
    }
}

internal sealed class ClassifyWebSpecRenderer : IWebSpecRenderer
{
    public static ClassifyWebSpecRenderer Instance { get; } = new();
    public string Kind => "classify";
    public QuestionType? QuestionType => Domain.ContentSpecs.Ir.QuestionType.Classify;

    public SlideRenderModel BuildQuestionSlide(
        Question question, IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout, IReadOnlyDictionary<string, string> fullLayout, WebSpecRenderContext ctx)
    {
        if (!PayloadCodec.TryDeserialize<ClassifyPayload>(question.PayloadJson, out var cl) || cl is null)
            return new SlideRenderModel(question.Id, Kind, mergedLayout, null, null, null, null);

        var buckets = (cl.Buckets ?? [])
            .Where(b => b is not null)
            .Select(b => new ClassifyBucketRenderModel(b.BucketId, ctx.RenderInlineSafeMarkdownHtml(b.Name)))
            .ToList();
        var items = (cl.Items ?? [])
            .Where(it => it is not null)
            .Select(it => new ClassifyItemRenderModel(
                it.ItemId,
                it.BucketId,
                !string.IsNullOrWhiteSpace(it.Text) ? ctx.RenderInlineSafeMarkdownHtml(it.Text) : null,
                ctx.EncodeAssetPath(it.ImagePath),
                it.IsDistractor))
            .ToList();
        var expHtml = !string.IsNullOrWhiteSpace(cl.Explanation) ? ctx.RenderSafeMarkdownHtml(cl.Explanation) : null;
        return new SlideRenderModel(question.Id, "classify", mergedLayout, null, null, null, null,
            Classify: new ClassifyRenderModel(
                cl.Title,
                ctx.RenderOptionalTitleHtml(cl.Title),
                buckets,
                items,
                expHtml,
                cl.ShuffleBank),
            RefKey: question.RefKey);
    }

    public void ContributeQuestionFeatures(SlideRenderModel s, WebAppFeatureAccumulator features)
    {
        features.Add(WebAppFeatures.Classify);
        if (s.Classify is not null)
        {
            if (s.Classify.Items.Any(it => !string.IsNullOrWhiteSpace(it.ImagePath))) features.Add(WebAppFeatures.Images);
            features.InspectHtml(s.Classify.TitleHtml);
            features.InspectHtml(s.Classify.ExplanationHtml);
            foreach (var b in s.Classify.Buckets) features.InspectHtml(b.NameHtml);
            foreach (var it in s.Classify.Items) features.InspectHtml(it.Html);
        }
    }
}

internal sealed class MatchWebSpecRenderer : IWebSpecRenderer
{
    public static MatchWebSpecRenderer Instance { get; } = new();
    public string Kind => "match";
    public QuestionType? QuestionType => Domain.ContentSpecs.Ir.QuestionType.Match;

    public SlideRenderModel BuildQuestionSlide(
        Question question, IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout, IReadOnlyDictionary<string, string> fullLayout, WebSpecRenderContext ctx)
    {
        if (!PayloadCodec.TryDeserialize<MatchPayload>(question.PayloadJson, out var mt) || mt is null)
            return new SlideRenderModel(question.Id, Kind, mergedLayout, null, null, null, null);

        var pairs = (mt.Pairs ?? [])
            .Where(p => p is not null)
            .Select(p => new MatchPairRenderModel(
                p.PairId,
                !string.IsNullOrWhiteSpace(p.Left) ? ctx.RenderInlineSafeMarkdownHtml(p.Left) : null,
                !string.IsNullOrWhiteSpace(p.Right) ? ctx.RenderInlineSafeMarkdownHtml(p.Right) : null,
                ctx.EncodeAssetPath(p.LeftImagePath),
                ctx.EncodeAssetPath(p.RightImagePath)))
            .ToList();
        var pool = pairs.Select((p, idx) => new MatchBankOptionRenderModel(idx, p.RightHtml, p.PairId, p.RightImagePath)).ToList();
        int nextOptId = pool.Count;
        foreach (var dec in (mt.Distractors ?? []).Where(d => d is not null && (!string.IsNullOrWhiteSpace(d.Text) || !string.IsNullOrWhiteSpace(d.ImagePath))))
            pool.Add(new MatchBankOptionRenderModel(
                nextOptId++,
                !string.IsNullOrWhiteSpace(dec.Text) ? ctx.RenderInlineSafeMarkdownHtml(dec.Text) : null,
                null,
                ctx.EncodeAssetPath(dec.ImagePath)));
        var expHtml = !string.IsNullOrWhiteSpace(mt.Explanation) ? ctx.RenderSafeMarkdownHtml(mt.Explanation) : null;
        return new SlideRenderModel(question.Id, "match", mergedLayout, null, null, null, null,
            Match: new MatchRenderModel(
                mt.Title,
                ctx.RenderOptionalTitleHtml(mt.Title),
                pairs,
                pool,
                expHtml,
                !string.IsNullOrWhiteSpace(mt.LeftHeader) ? ctx.RenderInlineSafeMarkdownHtml(mt.LeftHeader) : null,
                !string.IsNullOrWhiteSpace(mt.RightHeader) ? ctx.RenderInlineSafeMarkdownHtml(mt.RightHeader) : null,
                mt.ShuffleBank),
            RefKey: question.RefKey);
    }

    public void ContributeQuestionFeatures(SlideRenderModel s, WebAppFeatureAccumulator features)
    {
        features.Add(WebAppFeatures.Match);
        if (s.Match is not null)
        {
            if (s.Match.Pairs.Any(p => !string.IsNullOrWhiteSpace(p.LeftImagePath) || !string.IsNullOrWhiteSpace(p.RightImagePath)) ||
                s.Match.RightPool.Any(r => !string.IsNullOrWhiteSpace(r.ImagePath)))
            {
                features.Add(WebAppFeatures.Images);
            }
            features.InspectHtml(s.Match.TitleHtml);
            features.InspectHtml(s.Match.LeftHeaderHtml);
            features.InspectHtml(s.Match.RightHeaderHtml);
            features.InspectHtml(s.Match.ExplanationHtml);
            foreach (var p in s.Match.Pairs)
            {
                features.InspectHtml(p.LeftHtml);
                features.InspectHtml(p.RightHtml);
            }
            foreach (var r in s.Match.RightPool) features.InspectHtml(r.Html);
        }
    }
}

internal sealed class NumericWebSpecRenderer : IWebSpecRenderer
{
    public static NumericWebSpecRenderer Instance { get; } = new();
    public string Kind => "numeric";
    public QuestionType? QuestionType => Domain.ContentSpecs.Ir.QuestionType.Numeric;

    public SlideRenderModel BuildQuestionSlide(
        Question question, IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout, IReadOnlyDictionary<string, string> fullLayout, WebSpecRenderContext ctx)
    {
        if (!PayloadCodec.TryDeserialize<NumericPayload>(question.PayloadJson, out var nm) || nm is null)
            return new SlideRenderModel(question.Id, Kind, mergedLayout, null, null, null, null);

        var expHtml = !string.IsNullOrWhiteSpace(nm.Explanation) ? ctx.RenderSafeMarkdownHtml(nm.Explanation) : null;
        return new SlideRenderModel(question.Id, "numeric", mergedLayout, null, null, null, null,
            Numeric: new NumericRenderModel(
                ctx.RenderSafeMarkdownHtml(nm.Prompt),
                nm.Answer,
                nm.Tolerance,
                PayloadRules.NormalizeToleranceMode(nm.ToleranceMode),
                nm.Unit,
                nm.Placeholder,
                ctx.EncodeAssetPath(nm.ImagePath),
                expHtml,
                nm.UnitAliases?.ToList(),
                PayloadRules.NormalizeNumericImagePosition(nm.ImagePosition)),
            RefKey: question.RefKey);
    }

    public void ContributeQuestionFeatures(SlideRenderModel s, WebAppFeatureAccumulator features)
    {
        features.Add(WebAppFeatures.Numeric);
        if (!string.IsNullOrWhiteSpace(s.Numeric?.ImagePath)) features.Add(WebAppFeatures.Images);
        features.InspectHtml(s.Numeric?.PromptHtml);
        features.InspectHtml(s.Numeric?.ExplanationHtml);
    }
}
