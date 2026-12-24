using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.ContentSpecs.Specs.Image;

public sealed class ImageSpecDescriptor : IContentSpecDescriptor
{
    public static ImageSpecDescriptor Instance { get; } = new();

    public string Topic => "image";
    public string Category => "block";
    public string DisplayName => "Image Block";
    public ArticleBlockKind? BlockKind => ArticleBlockKind.Image;

    public void CollectBlockAssets(ArticleBlock block, List<string> assets)
    {
        if (!string.IsNullOrWhiteSpace(block.ImagePath))
            assets.Add(block.ImagePath);
    }

    public IEnumerable<string> EnumerateBlockMarkdownStrings(ArticleBlock block)
    {
        if (!string.IsNullOrWhiteSpace(block.Caption))
            yield return block.Caption;
    }

    public (bool IsFilled, string? Reason) EvaluateDraftDataReadiness(JsonElement dataObject) =>
        SpecDescriptorHelpers.HasNonEmptyString(dataObject, "imagePath")
            ? (true, null)
            : (false, "Image spec requires a non-empty 'imagePath'.");

    public JsonObject BuildPlaceholderData(string specId, IReadOnlyList<string> subtypeTokens, ref bool requiresPlaceholderImage)
    {
        requiresPlaceholderImage = true;
        return new JsonObject
        {
            ["imagePath"] = PathConfinement.PlaceholderAssetPath,
            ["caption"] = "Placeholder diagram",
            ["alt"] = "Placeholder diagram"
        };
    }

    public JsonObject ProjectBlockToDataObject(ArticleBlock block)
    {
        var obj = new JsonObject { ["imagePath"] = SpecDescriptorHelpers.NormalizeAsset(block.ImagePath) ?? string.Empty };
        if (!string.IsNullOrWhiteSpace(block.Caption)) obj["caption"] = block.Caption.Trim();
        if (!string.IsNullOrWhiteSpace(block.Alt)) obj["alt"] = block.Alt.Trim();
        return obj;
    }
}
