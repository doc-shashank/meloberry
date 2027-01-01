using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.ContentSpecs.Contracts;

/// <summary>
/// Canonical Domain-layer descriptor for one of Meloberry's 18 content specs.
/// Owns identity, asset extraction, markdown text enumeration, starter templates,
/// JSON IR projection, draft readiness/subtype rules, and package payload validation.
/// </summary>
public interface IContentSpecDescriptor
{
    string Topic { get; }
    string Category { get; }
    string DisplayName { get; }
    ArticleBlockKind? BlockKind => null;
    QuestionType? QuestionType => null;
    QuestionGradingKind GradingKind => QuestionType.HasValue ? QuestionGradingKind.Graded : QuestionGradingKind.NonQuestion;
    bool IsCompositeQuestion => false;
    long EasyCeilingMs => 15_000;
    long HardFloorMs => 90_000;

    void CollectBlockAssets(ArticleBlock block, List<string> assets) { }
    void CollectQuestionAssets(Question question, List<string> assets) { }

    IEnumerable<string> EnumerateBlockMarkdownStrings(ArticleBlock block) => [];
    IEnumerable<string> EnumerateQuestionMarkdownStrings(Question question) => [];

    (string? Prompt, string? Explanation)? ExtractQuestionPromptAndExplanation(Question question) => null;

    (bool IsFilled, string? Reason) EvaluateDraftDataReadiness(JsonElement dataObject) => (true, null);

    JsonObject BuildPlaceholderData(string specId, IReadOnlyList<string> subtypeTokens, ref bool requiresPlaceholderImage);

    JsonObject? ProjectBlockToDataObject(ArticleBlock block) => null;
    JsonObject? ProjectQuestionToDataObject(Question question) => null;

    string? InferBlockSubtype(ArticleBlock block) => null;

    string? InferQuestionSubtype(Question question) => null;

    bool IsValidPackagePayload(
        string? payloadJson,
        Func<string?, bool> isSafeRelativeAssetPath) => true;
}
