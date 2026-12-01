using Meloberry.Domain.Common;
using Meloberry.Domain.Drafts;
using Meloberry.Domain.Scaffolding;

namespace Meloberry.Application.UseCases.Drafts;

public static class DraftEnumParser
{
    public static bool TryParseContainer(string? raw, out BlueprintContainerKind value)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = default;
            return false;
        }

        switch (NormalizeToken(raw))
        {
            case "session":
                value = BlueprintContainerKind.Session;
                return true;
            case "article" or "standalonearticle":
                value = BlueprintContainerKind.StandaloneArticle;
                return true;
            case "quiz" or "standalonequiz":
                value = BlueprintContainerKind.StandaloneQuiz;
                return true;
            default:
                value = default;
                return false;
        }
    }

    public static Result<BlueprintContainerKind?> ParseOptionalContainer(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return Result<BlueprintContainerKind?>.Success(null);

        return TryParseContainer(raw, out var value)
            ? Result<BlueprintContainerKind?>.Success(value)
            : InvalidEnumError("container", raw, "session, standaloneArticle, standaloneQuiz");
    }

    public static bool TryParseComponentKind(string? raw, out BlueprintComponentKind value)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = default;
            return false;
        }

        switch (NormalizeToken(raw))
        {
            case "article":
                value = BlueprintComponentKind.Article;
                return true;
            case "quiz":
                value = BlueprintComponentKind.Quiz;
                return true;
            default:
                value = default;
                return false;
        }
    }

    public static Result<BlueprintComponentKind?> ParseOptionalComponentKind(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return Result<BlueprintComponentKind?>.Success(null);

        return TryParseComponentKind(raw, out var value)
            ? Result<BlueprintComponentKind?>.Success(value)
            : InvalidEnumError("componentKind", raw, "article, quiz");
    }

    public static bool TryParseContentMode(string? raw, out BlueprintContentMode value)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = default;
            return false;
        }

        switch (NormalizeToken(raw))
        {
            case "none":
                value = BlueprintContentMode.None;
                return true;
            case "rawtext" or "raw":
                value = BlueprintContentMode.RawText;
                return true;
            case "markdownfile" or "markdown" or "md" or "file":
                value = BlueprintContentMode.MarkdownFile;
                return true;
            case "imagefile" or "image" or "img":
                value = BlueprintContentMode.ImageFile;
                return true;
            default:
                value = default;
                return false;
        }
    }

    public static Result<BlueprintContentMode?> ParseOptionalContentMode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return Result<BlueprintContentMode?>.Success(null);

        return TryParseContentMode(raw, out var value)
            ? Result<BlueprintContentMode?>.Success(value)
            : InvalidEnumError("contentMode", raw, "none, rawText, markdownFile, imageFile");
    }

    public static bool TryParseAuthoringFormat(string? raw, out DraftAuthoringFormat value)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = default;
            return false;
        }

        switch (NormalizeToken(raw))
        {
            case "markdowndirectory" or "md" or "dir":
                value = DraftAuthoringFormat.MarkdownDirectory;
                return true;
            case "singlemarkdown" or "single":
                value = DraftAuthoringFormat.SingleMarkdown;
                return true;
            case "json":
                value = DraftAuthoringFormat.Json;
                return true;
            default:
                value = default;
                return false;
        }
    }

    public static Result<DraftAuthoringFormat?> ParseOptionalAuthoringFormat(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return Result<DraftAuthoringFormat?>.Success(null);

        return TryParseAuthoringFormat(raw, out var value)
            ? Result<DraftAuthoringFormat?>.Success(value)
            : InvalidEnumError("authoringFormat", raw, "markdownDirectory, singleMarkdown, json");
    }

    public static bool TryParseWorkflowMode(string? raw, out DraftWorkflowMode value)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = default;
            return false;
        }

        switch (NormalizeToken(raw))
        {
            case "direct":
                value = DraftWorkflowMode.Direct;
                return true;
            case "live" or "liveagent":
                value = DraftWorkflowMode.LiveAgent;
                return true;
            case "classic" or "classicprompt" or "prompt":
                value = DraftWorkflowMode.ClassicPrompt;
                return true;
            default:
                value = default;
                return false;
        }
    }

    public static Result<DraftWorkflowMode?> ParseOptionalWorkflowMode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return Result<DraftWorkflowMode?>.Success(null);

        return TryParseWorkflowMode(raw, out var value)
            ? Result<DraftWorkflowMode?>.Success(value)
            : InvalidEnumError("workflowMode", raw, "direct, liveAgent, classicPrompt");
    }

    public static bool TryParseExportTarget(string? raw, out DraftExportTarget value)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = default;
            return false;
        }

        switch (NormalizeToken(raw))
        {
            case "webapp" or "web":
                value = DraftExportTarget.WebApp;
                return true;
            case "mbypkg" or "pkg" or "package":
                value = DraftExportTarget.Mbypkg;
                return true;
            case "both" or "all":
                value = DraftExportTarget.Both;
                return true;
            default:
                value = default;
                return false;
        }
    }

    public static Result<DraftExportTarget?> ParseOptionalExportTarget(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return Result<DraftExportTarget?>.Success(null);

        return TryParseExportTarget(raw, out var value)
            ? Result<DraftExportTarget?>.Success(value)
            : InvalidEnumError("exportTarget", raw, "webApp, mbypkg, both");
    }

    private static string NormalizeToken(string raw) =>
        raw.Trim().Replace("-", string.Empty).Replace("_", string.Empty).ToLowerInvariant();

    private static Error InvalidEnumError(string fieldName, string rawValue, string allowedValues) =>
        new("Draft.InvalidEnumValue", $"Invalid {fieldName} '{rawValue}'. Allowed values: {allowedValues}.", ErrorType.Validation);
}
