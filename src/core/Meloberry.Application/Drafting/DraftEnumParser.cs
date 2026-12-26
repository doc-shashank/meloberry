using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Drafting;

public static class DraftEnumParser
{
    public static bool TryParseComponentKind(string? raw, out BlueprintComponentKind value)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = default;
            return false;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "article":
                value = BlueprintComponentKind.Article;
                return true;
            case "quiz":
                value = BlueprintComponentKind.Quiz;
                return true;
            case "casestudy":
            case "case-study":
            case "case_study":
                value = BlueprintComponentKind.CaseStudy;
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
            : InvalidEnumError("componentKind", raw, "article, quiz, case-study");
    }

    public static bool TryParseContentMode(string? raw, out BlueprintContentMode value)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = default;
            return false;
        }

        switch (raw.Trim())
        {
            case "none":
                value = BlueprintContentMode.None;
                return true;
            case "data":
                value = BlueprintContentMode.Data;
                return true;
            case "bodyFile":
                value = BlueprintContentMode.BodyFile;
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
            : InvalidEnumError("contentMode", raw, "none, data, bodyFile");
    }

    public static bool TryParseWorkflowMode(string? raw, out DraftWorkflowMode value)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = default;
            return false;
        }

        switch (raw.Trim())
        {
            case "direct":
                value = DraftWorkflowMode.Direct;
                return true;
            case "liveAgent":
                value = DraftWorkflowMode.LiveAgent;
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
            : InvalidEnumError("workflowMode", raw, "direct, liveAgent");
    }

    public static bool TryParseExportTarget(string? raw, out DraftExportTarget value)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = default;
            return false;
        }

        switch (raw.Trim())
        {
            case "localOnly":
                value = DraftExportTarget.LocalOnly;
                return true;
            case "webApp":
                value = DraftExportTarget.WebApp;
                return true;
            case "mbypkg":
                value = DraftExportTarget.Mbypkg;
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
            : InvalidEnumError("exportTarget", raw, "webApp, mbypkg, localOnly");
    }

    private static Error InvalidEnumError(string fieldName, string rawValue, string allowedValues) =>
        new("Draft.InvalidEnumValue", $"Invalid {fieldName} '{rawValue}'. Allowed values: {allowedValues}.", ErrorType.Validation);
}
