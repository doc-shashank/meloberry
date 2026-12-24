using System.Text.Json;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;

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
        dataObject.TryGetProperty("imagePath", out var imgEl) &&
        imgEl.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(imgEl.GetString())
            ? (true, null)
            : (false, "Image spec requires a non-empty 'imagePath'.");
}
