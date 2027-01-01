using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Contracts;

namespace Meloberry.Infrastructure.WebApp.Specs.Questions;

internal sealed class FlashcardWebSpecPlugin : IWebSpecPlugin
{
    public static FlashcardWebSpecPlugin Instance { get; } = new();
    public string Kind => "flashcard";
    public QuestionType? QuestionType => Domain.ContentSpecs.Ir.QuestionType.Flashcard;
    public IReadOnlyList<string> RequiredCapabilities { get; } = [WebCapabilities.RatingRow];

    internal static readonly string FlashcardFlipJs =
        WebAppRuntimeAssetLoader.Load("questions", "flashcard-flip.js");

    private static readonly IReadOnlyList<WebComponentModule> Modules =
    [
        new(
            "flashcard",
            "questions",
            f => f.HasSpec("flashcard"),
            WebAppRuntimeAssetLoader.Load("questions", "flashcard.css"),
            WebAppRuntimeAssetLoader.Load("questions", "flashcard.js")
                .Replace("/*!__FLASHCARD_FLIP_JS__*/", FlashcardFlipJs + "\n", StringComparison.Ordinal))
    ];

    public IReadOnlyList<WebComponentModule> GetRuntimeModules() => Modules;

    public SlideRenderModel BuildQuestionSlide(
        Question question, IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout, IReadOnlyDictionary<string, string> fullLayout, WebSpecRenderContext ctx)
    {
        if (question is not FlashcardQuestion card)
            return new SlideRenderModel(question.Id, Kind, LayoutOverrides: mergedLayout);

        return new SlideRenderModel(
            card.Id,
            "flashcard",
            LayoutOverrides: mergedLayout,
            RefKey: question.RefKey,
            SpecData: new FlashcardRenderModel(BuildSideRenderModel(card.Front, fullLayout, ctx), BuildSideRenderModel(card.Back, fullLayout, ctx)));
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
        if (s.SpecData is FlashcardRenderModel fc)
        {
            if (!string.IsNullOrWhiteSpace(fc.Front.ImagePath) || !string.IsNullOrWhiteSpace(fc.Back.ImagePath))
                features.AddCapability(WebCapabilities.Images);
            features.InspectHtml(fc.Front.TextHtml);
            features.InspectHtml(fc.Back.TextHtml);
        }
    }
}
