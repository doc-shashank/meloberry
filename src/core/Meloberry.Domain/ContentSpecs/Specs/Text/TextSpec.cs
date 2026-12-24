using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;

namespace Meloberry.Domain.ContentSpecs.Specs.Text;

public sealed class TextSpecDescriptor : IContentSpecDescriptor
{
    public static TextSpecDescriptor Instance { get; } = new();

    public string Topic => "text";
    public string Category => "block";
    public string DisplayName => "Text Block";
    public ArticleBlockKind? BlockKind => ArticleBlockKind.Text;

    public IEnumerable<string> EnumerateBlockMarkdownStrings(ArticleBlock block)
    {
        if (!string.IsNullOrWhiteSpace(block.TextContent))
            yield return block.TextContent;
    }

    public (bool IsFilled, string? Reason) EvaluateDraftDataReadiness(JsonElement dataObject) =>
        SpecDescriptorHelpers.HasNonEmptyString(dataObject, "text")
            ? (true, null)
            : (false, "Text spec requires a non-empty 'text' field.");

    public JsonObject BuildPlaceholderData(string specId, IReadOnlyList<string> subtypeTokens, ref bool requiresPlaceholderImage) =>
        new() { ["text"] = $"## {specId}\n\nPlaceholder study notes." };

    public JsonObject ProjectBlockToDataObject(ArticleBlock block) =>
        new() { ["text"] = block.TextContent ?? string.Empty };
}
