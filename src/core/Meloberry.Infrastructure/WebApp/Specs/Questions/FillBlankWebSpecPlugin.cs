using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Contracts;

namespace Meloberry.Infrastructure.WebApp.Specs.Questions;

internal sealed class FillBlankWebSpecPlugin : IWebSpecPlugin
{
    public static FillBlankWebSpecPlugin Instance { get; } = new();
    public string Kind => "fill-blank";
    public QuestionType? QuestionType => Domain.ContentSpecs.Ir.QuestionType.FillBlank;
    public IReadOnlyList<string> RequiredCapabilities { get; } =
    [
        WebCapabilities.GradedCore,
        WebCapabilities.RecallMatching,
        WebCapabilities.BlankInput
    ];

    private static readonly IReadOnlyList<WebComponentModule> Modules =
    [
        new("fill-blank", "questions", f => f.HasSpec("fill-blank"), WebAppRuntimeAssetLoader.Load("questions", "fill-blank.css"), WebAppRuntimeAssetLoader.Load("questions", "fill-blank.js"))
    ];

    public IReadOnlyList<WebComponentModule> GetRuntimeModules() => Modules;

    public SlideRenderModel BuildQuestionSlide(
        Question question, IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout, IReadOnlyDictionary<string, string> fullLayout, WebSpecRenderContext ctx)
    {
        if (!PayloadCodec.TryDeserialize<FillBlankPayload>(question.PayloadJson, out var fb) || fb is null)
            return new SlideRenderModel(question.Id, Kind, LayoutOverrides: mergedLayout);

        var promptHtml = RenderFillBlankPromptHtml(fb.Text, ctx);
        var blanks = (fb.Blanks ?? []).Select(b =>
        {
            var answers = (b.Answers ?? []).ToList();
            var primaryHtml = answers.Count > 0 ? ctx.RenderInlineSafeMarkdownHtml(answers[0]) : null;
            return new FillBlankSlotRenderModel(b.Index, answers, primaryHtml);
        }).ToList();
        var expHtml = !string.IsNullOrWhiteSpace(fb.Explanation) ? ctx.RenderSafeMarkdownHtml(fb.Explanation) : null;
        return new SlideRenderModel(
            question.Id,
            "fill-blank",
            LayoutOverrides: mergedLayout,
            RefKey: question.RefKey,
            SpecData: new FillBlankRenderModel(promptHtml, blanks, fb.Fuzzy, fb.CaseSensitive, expHtml, fb.Placeholder, ctx.EncodeAssetPath(fb.ImagePath)));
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
        if (s.SpecData is FillBlankRenderModel fb)
        {
            if (!string.IsNullOrWhiteSpace(fb.ImagePath)) features.AddCapability(WebCapabilities.Images);
            features.InspectHtml(fb.PromptHtml);
            features.InspectHtml(fb.ExplanationHtml);
            foreach (var b in fb.Blanks) features.InspectHtml(b.PrimaryAnswerHtml);
        }
    }
}
