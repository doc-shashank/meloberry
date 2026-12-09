using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Specs.Image;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs.Specs.Image;

public sealed class ImageSpecModule : IContentSpecModule
{
    public static ImageSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => ImageSpecDescriptor.Instance;
    public bool SupportsImage => true;
    public string MarkdownHint => "Pick a workspace image or extract from PDF. Use `![alt](assets/file.png \"caption\")`.";
    public string MarkdownStarter => "![Diagram alt text](assets/placeholder.png \"Optional caption\")";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "image",
            CompactSignature: """
                // Article block: image
                { kind:"image", ref?:string /* max 32, ^[a-z0-9][a-z0-9_-]{0,31}$ */, imagePath:string, caption?:string, alt?:string }
                // Ex: {"kind":"image","imagePath":"assets/fig_2.1.png","caption":"Fig. 2.1 Cellular response","alt":"Diagram of necrosis vs apoptosis"}
                """,
            Command: "Inside article.blocks[]",
            Summary: "Validated image block with optional caption (<figcaption>) and alt text.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.KindField("image"),
                SpecModuleHelpers.RefField,
                new("imagePath", "string", true, "Relative path inside JSON/MD/workspace root (copied & stored as assets/<stem>_<hash8>.<ext>)."),
                new("caption", "string", false, "Optional caption rendered atomically inside <figcaption> (supports Markdown/KaTeX)."),
                new("alt", "string", false, "Optional accessibility alt text.")
            ],
            Example: new { kind = "image", imagePath = "assets/fig_2.1.png", caption = "Fig. 2.1 Overview", alt = "Overview diagram" },
            Scope: "content",
            Category: "block");

    public Task LintBlockAsync(ArticleBlock block, SpecLintContext context, CancellationToken ct) =>
        context.CheckImageAssetAsync(block.ImagePath, block.Id, ct);

    public JsonObject ProjectBlockSpec(ArticleBlock block)
    {
        var obj = new JsonObject { ["kind"] = "image" };
        SpecModuleHelpers.AddIfNotEmpty(obj, "ref", block.RefKey);
        obj["imagePath"] = block.ImagePath ?? string.Empty;
        SpecModuleHelpers.AddIfNotEmpty(obj, "caption", block.Caption);
        SpecModuleHelpers.AddIfNotEmpty(obj, "alt", block.Alt);
        return obj;
    }

    public string ProjectBlockMarkdown(ArticleBlock block)
    {
        var alt = (block.Alt ?? string.Empty)
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("]", "\\]", StringComparison.Ordinal)
            .Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ');
        var target = MarkdownSmartWrapper.FormatMarkdownImageTarget(block.ImagePath ?? string.Empty);
        return string.IsNullOrWhiteSpace(block.Caption)
            ? $"![{alt}]({target})"
            : $"![{alt}]({target} \"{SpecModuleHelpers.EscapeAttr(block.Caption)}\")";
    }

    private static readonly HashSet<string> PatchFields = new(StringComparer.OrdinalIgnoreCase) { "imagePath", "caption", "alt", "ref" };

    public IReadOnlySet<string> AllowedPatchFields => PatchFields;

    public async Task<Result> PatchBlockAsync(ArticleBlock block, JsonObject patch, SpecPatchContext context, CancellationToken ct)
    {
        if (SpecPatchHelpers.TryGetProp(patch, "imagePath", out var imgNode))
        {
            var imgRes = await context.CopyPatchedImageAsync(imgNode, "imagePath", allowNull: false, "'imagePath' must be a non-empty string.", ct);
            if (!imgRes.IsSuccess) return imgRes.Error!;
            var res = block.UpdateImage(imgRes.Value!);
            if (!res.IsSuccess) return res.Error!;
        }
        if (SpecPatchHelpers.TryGetProp(patch, "caption", out var capNode))
        {
            if (capNode is not null && capNode.GetValueKind() != JsonValueKind.String)
                return new Error("Patch.InvalidValue", "'caption' must be a string or null.", ErrorType.Validation, Path: "caption");
            var res = block.SetImageCaption(capNode?.GetValue<string>());
            if (!res.IsSuccess) return res.Error!;
        }
        if (SpecPatchHelpers.TryGetProp(patch, "alt", out var altNode))
        {
            if (altNode is not null && altNode.GetValueKind() != JsonValueKind.String)
                return new Error("Patch.InvalidValue", "'alt' must be a string or null.", ErrorType.Validation, Path: "alt");
            var res = block.SetImageAlt(altNode?.GetValue<string>());
            if (!res.IsSuccess) return res.Error!;
        }
        return Result.Success();
    }
}
