namespace Meloberry.Domain.Scaffolding;

public enum BlueprintContainerKind { Session, StandaloneArticle, StandaloneQuiz }

public enum BlueprintComponentKind { Article, Quiz }

public enum BlueprintContentMode { None, RawText, MarkdownFile, ImageFile }

public sealed record BlueprintContentSource(
    BlueprintContentMode Mode = BlueprintContentMode.None,
    string? RawText = null,
    string? MarkdownFilePath = null,
    string? ImagePath = null,
    string? Caption = null,
    string? AltText = null);

public sealed record BlueprintSelection(
    string Topic,
    bool Enabled,
    int? DesiredCount = null,
    string? Notes = null,
    IReadOnlyList<string>? Modes = null,
    IReadOnlyDictionary<string, int>? ModeCounts = null);

public sealed record BlueprintSpecInstance(
    string Id,
    string Topic,
    int InstanceNumber,
    string? Subtype = null,
    BlueprintContentSource? Content = null);

public sealed record BlueprintComponent(
    string Id,
    BlueprintComponentKind Kind,
    string Title,
    IReadOnlyList<BlueprintSelection> Selections,
    IReadOnlyList<BlueprintSpecInstance>? OrderedItems = null);

public sealed record PromptDraftBlueprint(
    BlueprintContainerKind Container,
    string? Title,
    string? Description = null,
    IReadOnlyList<BlueprintSelection>? Selections = null,
    IReadOnlyList<BlueprintComponent>? Components = null,
    bool AllowPlaceholdersOnFinalize = false);

public sealed record NormalizedBlueprint(
    BlueprintContainerKind Container,
    string Title,
    string? Description,
    IReadOnlyList<BlueprintComponent> Components,
    bool AllowPlaceholders);

public sealed record ScaffoldMissingContentItem(
    string ComponentId,
    string ComponentTitle,
    string SpecId,
    string Topic);

public sealed record GeneratedScaffoldOutput(
    string Format,
    string Slug,
    string? RawJson,
    IReadOnlyDictionary<string, string>? MarkdownFiles,
    IReadOnlyList<string> ReferencedAssetPaths,
    IReadOnlyList<ScaffoldMissingContentItem> MissingContentSpecs,
    IReadOnlyList<string> PlaceholderSpecsUsed,
    bool RequiresPlaceholderImage,
    IReadOnlyList<string> Warnings);

public static class BlueprintComponentHelpers
{
    public static IReadOnlyList<BlueprintComponent> ResolveActiveComponents(
        BlueprintContainerKind container,
        IReadOnlyList<BlueprintComponent>? components)
    {
        var list = components ?? [];
        return container switch
        {
            BlueprintContainerKind.StandaloneArticle => list.Where(c => c.Kind == BlueprintComponentKind.Article).Take(1).ToList(),
            BlueprintContainerKind.StandaloneQuiz => list.Where(c => c.Kind == BlueprintComponentKind.Quiz).Take(1).ToList(),
            _ => list.ToList()
        };
    }

    public static IReadOnlyList<BlueprintComponent> BuildFromLegacySelections(
        BlueprintContainerKind container,
        string fallbackTitle,
        IReadOnlyList<BlueprintSelection>? selections)
    {
        if (selections is not { Count: > 0 })
            return [];

        bool isQuiz = container == BlueprintContainerKind.StandaloneQuiz;
        return
        [
            new BlueprintComponent(
                isQuiz ? "q1" : "a1",
                isQuiz ? BlueprintComponentKind.Quiz : BlueprintComponentKind.Article,
                fallbackTitle,
                selections)
        ];
    }
}
