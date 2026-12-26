using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.ContentSpecs.Ir;

public enum ArticleBlockKind { Text, Image, Callout, Table, DiagramExplore, Reveal }

public enum CalloutTone { Pearl, Clinical, Warning }

public sealed class ArticleBlock : IIndexedEntity
{
    private ArticleBlock(
        string id,
        string componentId,
        int index,
        ArticleBlockKind kind,
        string? textContent,
        string? imagePath,
        string? refKey = null,
        string? caption = null,
        string? alt = null,
        CalloutTone? calloutTone = null,
        string? title = null,
        string? payloadJson = null,
        SourceCitation? sourceCitation = null,
        int stageIndex = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(componentId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(index);
        Id = id;
        ComponentId = componentId;
        Index = index;
        Kind = kind;
        TextContent = textContent;
        ImagePath = imagePath;
        RefKey = string.IsNullOrWhiteSpace(refKey) ? null : refKey.Trim().ToLowerInvariant();
        Caption = string.IsNullOrWhiteSpace(caption) ? null : caption.Trim();
        Alt = string.IsNullOrWhiteSpace(alt) ? null : alt.Trim();
        CalloutTone = calloutTone;
        Title = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        PayloadJson = string.IsNullOrWhiteSpace(payloadJson) ? null : payloadJson.Trim();
        SourceCitation = sourceCitation;
        StageIndex = Math.Max(0, stageIndex);
    }

    public static string ToWireString(ArticleBlockKind kind) => kind switch
    {
        ArticleBlockKind.Text => "text",
        ArticleBlockKind.Image => "image",
        ArticleBlockKind.Callout => "callout",
        ArticleBlockKind.Table => "table",
        ArticleBlockKind.DiagramExplore => "diagram-explore",
        ArticleBlockKind.Reveal => "reveal",
        _ => "text"
    };

    public static bool TryParseKind(string? raw, out ArticleBlockKind kind)
    {
        switch ((raw ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "text": kind = ArticleBlockKind.Text; return true;
            case "image": kind = ArticleBlockKind.Image; return true;
            case "callout": kind = ArticleBlockKind.Callout; return true;
            case "table": kind = ArticleBlockKind.Table; return true;
            case "diagram-explore": kind = ArticleBlockKind.DiagramExplore; return true;
            case "reveal": kind = ArticleBlockKind.Reveal; return true;
            default: kind = ArticleBlockKind.Text; return false;
        }
    }

    public string Id { get; private set; }
    public string ComponentId { get; private set; }
    public int Index { get; private set; }
    public ArticleBlockKind Kind { get; private set; }
    public string? TextContent { get; private set; }
    public string? ImagePath { get; private set; }
    public string? RefKey { get; private set; }
    public string? Caption { get; private set; }
    public string? Alt { get; private set; }
    public CalloutTone? CalloutTone { get; private set; }
    public string? Title { get; private set; }
    public string? PayloadJson { get; private set; }
    public SourceCitation? SourceCitation { get; private set; }
    public int StageIndex { get; private set; }

    public static bool TryParseCalloutTone(string? raw, out CalloutTone tone)
    {
        tone = Ir.CalloutTone.Pearl;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        switch (raw.Trim().ToLowerInvariant())
        {
            case "pearl":
                tone = Ir.CalloutTone.Pearl;
                return true;
            case "clinical":
                tone = Ir.CalloutTone.Clinical;
                return true;
            case "warning":
                tone = Ir.CalloutTone.Warning;
                return true;
            default:
                return false;
        }
    }

    public static string CalloutToneToString(CalloutTone tone) => tone switch
    {
        Ir.CalloutTone.Clinical => "clinical",
        Ir.CalloutTone.Warning => "warning",
        _ => "pearl"
    };

    public static Result<ArticleBlock> CreateText(string id, string componentId, string textContent) =>
        string.IsNullOrWhiteSpace(textContent)
            ? ArticleErrors.EmptyContent()
            : new ArticleBlock(id, componentId, 1, ArticleBlockKind.Text, textContent, null);

    public static ArticleBlock CreateImage(string id, string componentId, string imagePath, string? caption = null, string? alt = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        return new(id, componentId, 1, ArticleBlockKind.Image, null, imagePath, caption: caption, alt: alt);
    }

    public static Result<ArticleBlock> CreateCallout(string id, string componentId, CalloutTone tone, string textContent, string? title = null) =>
        string.IsNullOrWhiteSpace(textContent)
            ? ArticleErrors.EmptyCalloutContent()
            : new ArticleBlock(id, componentId, 1, ArticleBlockKind.Callout, textContent, null, calloutTone: tone, title: title);

    public static Result<ArticleBlock> CreateTable(string id, string componentId, string payloadJson, string? title = null) =>
        string.IsNullOrWhiteSpace(payloadJson)
            ? ArticleErrors.InvalidTablePayload("Table payload JSON cannot be empty.")
            : new ArticleBlock(id, componentId, 1, ArticleBlockKind.Table, null, null, title: title, payloadJson: payloadJson);

    public static Result<ArticleBlock> CreateDiagramExplore(
        string id,
        string componentId,
        string imagePath,
        string payloadJson,
        string? title = null,
        string? caption = null,
        string? alt = null) =>
        string.IsNullOrWhiteSpace(imagePath)
            ? ArticleErrors.EmptyImagePath()
            : string.IsNullOrWhiteSpace(payloadJson)
                ? ArticleErrors.InvalidDiagramExplorePayload("Diagram Explorer payload JSON cannot be empty.")
                : new ArticleBlock(id, componentId, 1, ArticleBlockKind.DiagramExplore, null, imagePath.Trim(), caption: caption, alt: alt, title: title, payloadJson: payloadJson);

    public static Result<ArticleBlock> CreateReveal(string id, string componentId, string payloadJson, string? title = null) =>
        string.IsNullOrWhiteSpace(payloadJson)
            ? ArticleErrors.InvalidRevealPayload("Reveal block payload JSON cannot be empty.")
            : new ArticleBlock(id, componentId, 1, ArticleBlockKind.Reveal, null, null, title: title, payloadJson: payloadJson);

    public static ArticleBlock Rehydrate(
        string id,
        string componentId,
        int index,
        ArticleBlockKind kind,
        string? textContent,
        string? imagePath,
        string? refKey = null,
        string? caption = null,
        string? alt = null,
        CalloutTone? calloutTone = null,
        string? title = null,
        string? payloadJson = null,
        SourceCitation? sourceCitation = null,
        int stageIndex = 0) =>
        new(id, componentId, index, kind, textContent, imagePath, refKey, caption, alt, calloutTone, title, payloadJson, sourceCitation, stageIndex);

    public void SetSourceCitation(SourceCitation? citation) => SourceCitation = citation;
    public void SetStageIndex(int stageIndex) => StageIndex = Math.Max(0, stageIndex);

    public Result SetRefKey(string? refKey)
    {
        var res = RefKeyValidator.ValidateAndNormalize(refKey);
        if (!res.IsSuccess) return res.Error!;
        RefKey = res.Value;
        return Result.Success();
    }

    public Result UpdateText(string textContent)
    {
        if (Kind != ArticleBlockKind.Text) return ArticleErrors.WrongBlockKind(Id, "text");
        if (string.IsNullOrWhiteSpace(textContent)) return ArticleErrors.EmptyContent();
        TextContent = textContent;
        return Result.Success();
    }

    public Result UpdateImage(string imagePath)
    {
        if (Kind != ArticleBlockKind.Image) return ArticleErrors.WrongBlockKind(Id, "image");
        if (string.IsNullOrWhiteSpace(imagePath)) return ArticleErrors.EmptyImagePath();
        ImagePath = imagePath;
        return Result.Success();
    }

    public Result SetImageCaption(string? caption)
    {
        if (Kind != ArticleBlockKind.Image) return ArticleErrors.WrongBlockKind(Id, "image");
        Caption = string.IsNullOrWhiteSpace(caption) ? null : caption.Trim();
        return Result.Success();
    }

    public Result SetImageAlt(string? alt)
    {
        if (Kind != ArticleBlockKind.Image) return ArticleErrors.WrongBlockKind(Id, "image");
        Alt = string.IsNullOrWhiteSpace(alt) ? null : alt.Trim();
        return Result.Success();
    }

    public Result UpdateCallout(CalloutTone? tone, string? textContent, string? title, bool updateTitle = false)
    {
        if (Kind != ArticleBlockKind.Callout) return ArticleErrors.WrongBlockKind(Id, "callout");
        if (textContent is not null)
        {
            if (string.IsNullOrWhiteSpace(textContent)) return ArticleErrors.EmptyCalloutContent();
            TextContent = textContent;
        }
        if (tone.HasValue) CalloutTone = tone.Value;
        if (updateTitle || title is not null)
            Title = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        return Result.Success();
    }

    public Result UpdateTablePayload(string payloadJson, string? title = null, bool updateTitle = false)
    {
        if (Kind != ArticleBlockKind.Table) return ArticleErrors.WrongBlockKind(Id, "table");
        if (string.IsNullOrWhiteSpace(payloadJson)) return ArticleErrors.InvalidTablePayload("Table payload JSON cannot be empty.");
        PayloadJson = payloadJson.Trim();
        if (updateTitle || title is not null)
            Title = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        return Result.Success();
    }

    public Result UpdateDiagramExplorePayload(
        string imagePath,
        string payloadJson,
        string? title = null,
        bool updateTitle = false,
        string? caption = null,
        bool updateCaption = false,
        string? alt = null,
        bool updateAlt = false)
    {
        if (Kind != ArticleBlockKind.DiagramExplore) return ArticleErrors.WrongBlockKind(Id, "diagram-explore");
        if (string.IsNullOrWhiteSpace(imagePath)) return ArticleErrors.EmptyImagePath();
        if (string.IsNullOrWhiteSpace(payloadJson)) return ArticleErrors.InvalidDiagramExplorePayload("Diagram Explorer payload JSON cannot be empty.");
        ImagePath = imagePath.Trim();
        PayloadJson = payloadJson.Trim();
        if (updateTitle || title is not null)
            Title = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        if (updateCaption || caption is not null)
            Caption = string.IsNullOrWhiteSpace(caption) ? null : caption.Trim();
        if (updateAlt || alt is not null)
            Alt = string.IsNullOrWhiteSpace(alt) ? null : alt.Trim();
        return Result.Success();
    }

    public Result UpdateRevealPayload(string payloadJson, string? title = null, bool updateTitle = false)
    {
        if (Kind != ArticleBlockKind.Reveal) return ArticleErrors.WrongBlockKind(Id, "reveal");
        if (string.IsNullOrWhiteSpace(payloadJson)) return ArticleErrors.InvalidRevealPayload("Reveal block payload JSON cannot be empty.");
        PayloadJson = payloadJson.Trim();
        if (updateTitle || title is not null)
            Title = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        return Result.Success();
    }

    internal void ReassignComponentInternal(string newComponentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(newComponentId);
        ComponentId = newComponentId;
    }

    public ArticleBlock CloneWithNewId(string newBlockId, string targetComponentId, string? newRefKey = null) =>
        Rehydrate(
            newBlockId,
            targetComponentId,
            1,
            Kind,
            TextContent,
            ImagePath,
            newRefKey,
            Caption,
            Alt,
            CalloutTone,
            Title,
            PayloadJson,
            SourceCitation,
            StageIndex);

    void IIndexedEntity.SetIndexInternal(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(index);
        Index = index;
    }
}
