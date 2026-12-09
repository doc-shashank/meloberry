using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;

namespace Meloberry.Domain.ContentSpecs.Payloads
{
    public sealed record CaseSubMcqOption(
        int Index,
        string? Text,
        string? ImagePath,
        bool IsCorrect);

    public sealed record CaseSubMcqData(
        string Text,
        int MaxOptions,
        bool IsMultiCorrect,
        IReadOnlyList<CaseSubMcqOption> Options,
        string? ImagePath = null,
        string? Explanation = null);

    public sealed record CaseSubFlashcardSide(
        string? Text,
        string? ImagePath,
        string Position);

    public sealed record CaseSubFlashcardData(
        CaseSubFlashcardSide Front,
        CaseSubFlashcardSide Back);

    public sealed record CaseSubQuestion(
        int Index,
        string Type,
        CaseSubMcqData? Mcq = null,
        CaseSubFlashcardData? Flashcard = null,
        string? PayloadJson = null);

    public sealed record CaseGroupPayload(
        string? Title,
        string Stem,
        string? ImagePath,
        string? Caption,
        IReadOnlyList<CaseSubQuestion> Questions,
        string? Explanation = null);

    public static partial class Phase3PayloadRules
    {
        public const int MaxCaseQuestions = 10;
    }

    public static class CaseSubQuestionExtensions
    {
        public static Question RehydrateToDomainQuestion(this CaseSubQuestion sub, QuestionType subType, string subId, string containerId) =>
            subType switch
            {
                QuestionType.Mcq when sub.Mcq is not null => McqQuestion.Rehydrate(
                    subId,
                    containerId,
                    sub.Index + 1,
                    sub.Mcq.Text ?? string.Empty,
                    Math.Max(2, sub.Mcq.MaxOptions),
                    sub.Mcq.IsMultiCorrect,
                    (sub.Mcq.Options ?? []).Select(o => McqOption.Create(o.Index, o.Text, o.ImagePath, o.IsCorrect)),
                    imagePath: sub.Mcq.ImagePath,
                    explanation: sub.Mcq.Explanation),
                QuestionType.Flashcard when sub.Flashcard is not null => FlashcardQuestion.Rehydrate(
                    subId,
                    containerId,
                    sub.Index + 1,
                    FlashcardSide.Rehydrate(sub.Flashcard.Front.Text, sub.Flashcard.Front.ImagePath,
                        string.Equals(sub.Flashcard.Front.Position, "aboveImage", StringComparison.OrdinalIgnoreCase)
                            ? MediaPosition.TextAboveImage : MediaPosition.TextBelowImage),
                    FlashcardSide.Rehydrate(sub.Flashcard.Back.Text, sub.Flashcard.Back.ImagePath,
                        string.Equals(sub.Flashcard.Back.Position, "aboveImage", StringComparison.OrdinalIgnoreCase)
                            ? MediaPosition.TextAboveImage : MediaPosition.TextBelowImage)),
                _ => PayloadQuestion.Rehydrate(subId, containerId, sub.Index + 1, subType, sub.PayloadJson ?? "{}")
            };
    }
}

namespace Meloberry.Domain.ContentSpecs.Specs.Case
{
    public sealed class CaseSpecDescriptor : IContentSpecDescriptor
    {
        public static CaseSpecDescriptor Instance { get; } = new();

        public string Topic => "case";
        public string Category => "question";
        public string DisplayName => "Case Vignette";
        public QuestionType? QuestionType => Ir.QuestionType.CaseGroup;

        public void CollectQuestionAssets(Question question, List<string> assets)
        {
            if (question is not PayloadQuestion pq ||
                !Phase1PayloadCodec.TryDeserialize<CaseGroupPayload>(pq.PayloadJson, out var caseP) ||
                caseP is null)
                return;

            if (!string.IsNullOrWhiteSpace(caseP.ImagePath))
                assets.Add(caseP.ImagePath);
            if (caseP.Questions is not null)
            {
                foreach (var sub in caseP.Questions)
                {
                    if (sub is not null && Quiz.TryParseQuestionType(sub.Type, out var subType) && subType != Ir.QuestionType.CaseGroup)
                        WorkspaceAssetCollector.CollectQuestionAssets(sub.RehydrateToDomainQuestion(subType, $"{question.Id}:sub-{sub.Index}", question.ContainerId), assets);
                }
            }
        }

        public bool IsValidPackagePayload(
            string? payloadJson,
            Func<string?, bool> isSafeRelativeAssetPath,
            bool allowCaseGroup,
            Func<CaseSubQuestion?, bool> validateCaseSubQuestion) =>
            allowCaseGroup &&
            Phase1PayloadCodec.TryDeserialize<CaseGroupPayload>(payloadJson, out var cs) &&
            cs is not null &&
            !string.IsNullOrWhiteSpace(cs.Stem) &&
            isSafeRelativeAssetPath(cs.ImagePath) &&
            cs.Questions is { Count: >= 2 } &&
            cs.Questions.All(validateCaseSubQuestion);
    }
}
