using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;

namespace Meloberry.Domain.ContentSpecs.Specs.Callout;

public sealed class CalloutSpecDescriptor : IContentSpecDescriptor
{
    public static CalloutSpecDescriptor Instance { get; } = new();

    public string Topic => "callout";
    public string Category => "block";
    public string DisplayName => "Callout Box";
    public ArticleBlockKind? BlockKind => ArticleBlockKind.Callout;

    public IEnumerable<string> EnumerateBlockMarkdownStrings(ArticleBlock block)
    {
        if (!string.IsNullOrWhiteSpace(block.Title))
            yield return block.Title;
        if (!string.IsNullOrWhiteSpace(block.TextContent))
            yield return block.TextContent;
    }

    public (bool IsFilled, string? Reason) EvaluateDraftDataReadiness(JsonElement dataObject) =>
        SpecDescriptorHelpers.HasNonEmptyString(dataObject, "text")
            ? (true, null)
            : (false, "Callout spec requires a non-empty 'text' field.");

    public JsonObject BuildPlaceholderData(string specId, IReadOnlyList<string> subtypeTokens, ref bool requiresPlaceholderImage)
    {
        var tone = SpecDescriptorHelpers.FirstMatchingToken(subtypeTokens, "pearl", "clinical", "warning") ?? "pearl";
        return new JsonObject
        {
            ["tone"] = tone,
            ["title"] = "Key Concept",
            ["text"] = "Placeholder callout insight."
        };
    }

    public JsonObject ProjectBlockToDataObject(ArticleBlock block)
    {
        var obj = new JsonObject
        {
            ["tone"] = block.CalloutTone.HasValue ? ArticleBlock.CalloutToneToString(block.CalloutTone.Value) : "pearl",
            ["text"] = block.TextContent ?? string.Empty
        };
        if (!string.IsNullOrWhiteSpace(block.Title)) obj["title"] = block.Title.Trim();
        return obj;
    }

    public string? InferBlockSubtype(ArticleBlock block) =>
        block.CalloutTone.HasValue ? ArticleBlock.CalloutToneToString(block.CalloutTone.Value) : "pearl";
}
