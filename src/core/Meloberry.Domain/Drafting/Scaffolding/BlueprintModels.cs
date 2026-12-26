using System.Text.Json;

namespace Meloberry.Domain.Drafting.Scaffolding;

public enum BlueprintComponentKind { Article, Quiz, CaseStudy }

public enum BlueprintContentMode { None, Data, BodyFile }

public sealed record BlueprintContentSource(
    BlueprintContentMode Mode = BlueprintContentMode.None,
    JsonElement? Data = null,
    string? BodyFile = null);

public sealed record BlueprintSpecInstance(
    string Id,
    string Topic,
    int InstanceNumber,
    string? Subtype = null,
    BlueprintContentSource? Content = null,
    string? Notes = null,
    int StageIndex = 0);

public sealed record BlueprintComponent(
    string Id,
    BlueprintComponentKind Kind,
    string Title,
    IReadOnlyList<BlueprintSpecInstance>? OrderedItems = null);

public sealed record PromptDraftBlueprint(
    string? Title,
    string? Description = null,
    IReadOnlyList<BlueprintComponent>? Components = null,
    bool AllowPlaceholdersOnFinalize = false);

public sealed record NormalizedBlueprint(
    string Title,
    string? Description,
    IReadOnlyList<BlueprintComponent> Components,
    bool AllowPlaceholders,
    string? Subject = null,
    string? Topic = null);

public sealed record ScaffoldMissingContentItem(
    string ComponentId,
    string ComponentTitle,
    string SpecId,
    string Topic);

public sealed record GeneratedScaffoldOutput(
    string Slug,
    string RawJson,
    IReadOnlyList<string> ReferencedAssetPaths,
    IReadOnlyList<ScaffoldMissingContentItem> MissingContentSpecs,
    IReadOnlyList<string> PlaceholderSpecsUsed,
    bool RequiresPlaceholderImage,
    IReadOnlyList<string> Warnings);
