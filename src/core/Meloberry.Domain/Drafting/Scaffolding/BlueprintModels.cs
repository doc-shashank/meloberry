using System.Text.Json;
using System.Text.Json.Serialization;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;

namespace Meloberry.Domain.Drafting.Scaffolding;

[JsonConverter(typeof(BlueprintContainerKindJsonConverter))]
public enum BlueprintContainerKind { Session }

public sealed class BlueprintContainerKindJsonConverter : JsonConverter<BlueprintContainerKind>
{
    public override BlueprintContainerKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var raw = (reader.GetString() ?? string.Empty).Trim().ToLowerInvariant();
            return raw switch
            {
                "session"
                    or "article" or "standalonearticle" or "standalone-article" or "standalone_article"
                    or "quiz" or "standalonequiz" or "standalone-quiz" or "standalone_quiz"
                    => BlueprintContainerKind.Session,
                _ => throw new JsonException($"Invalid BlueprintContainerKind value '{raw}'.")
            };
        }

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int num) && num is 0 or 1 or 2)
            return BlueprintContainerKind.Session;

        throw new JsonException($"Unexpected token '{reader.TokenType}' when parsing BlueprintContainerKind.");
    }

    public override void Write(Utf8JsonWriter writer, BlueprintContainerKind value, JsonSerializerOptions options) =>
        writer.WriteStringValue("session");
}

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
        IReadOnlyList<BlueprintComponent>? components) =>
        (components ?? []).ToList();

    public static IReadOnlyList<BlueprintComponent> BuildFromLegacySelections(
        string fallbackTitle,
        IReadOnlyList<BlueprintSelection>? selections)
    {
        if (selections is not { Count: > 0 })
            return [];

        var articleSelections = selections.Where(s => !ContentSpecs.ContentTopicCatalog.IsQuizTopic(s.Topic)).ToList();
        var quizSelections = selections.Where(s => ContentSpecs.ContentTopicCatalog.IsQuizTopic(s.Topic)).ToList();

        var result = new List<BlueprintComponent>(2);
        if (articleSelections.Count > 0)
            result.Add(new BlueprintComponent("a1", BlueprintComponentKind.Article, fallbackTitle, articleSelections));
        if (quizSelections.Count > 0)
            result.Add(new BlueprintComponent("q1", BlueprintComponentKind.Quiz, articleSelections.Count > 0 ? $"{fallbackTitle} Quiz" : fallbackTitle, quizSelections));
        return result;
    }

    public static IReadOnlyList<BlueprintComponent> BuildFromLegacySelections(
        BlueprintContainerKind _,
        string fallbackTitle,
        IReadOnlyList<BlueprintSelection>? selections) =>
        BuildFromLegacySelections(fallbackTitle, selections);
}
