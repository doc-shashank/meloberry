using System.Text.Json;
using System.Text.Json.Nodes;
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

    public static partial class PayloadRules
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
        public bool IsCompositeQuestion => true;
        public long EasyCeilingMs => 35_000;
        public long HardFloorMs => 180_000;

        public void CollectQuestionAssets(Question question, List<string> assets)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<CaseGroupPayload>(pq.PayloadJson, out var caseP) ||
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

        public IEnumerable<string> EnumerateQuestionMarkdownStrings(Question question)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<CaseGroupPayload>(pq.PayloadJson, out var cg) ||
                cg is null)
                yield break;

            if (!string.IsNullOrWhiteSpace(cg.Title)) yield return cg.Title;
            if (!string.IsNullOrWhiteSpace(cg.Stem)) yield return cg.Stem;
            if (!string.IsNullOrWhiteSpace(cg.Caption)) yield return cg.Caption;
            if (!string.IsNullOrWhiteSpace(cg.Explanation)) yield return cg.Explanation;
            if (cg.Questions is not null)
            {
                foreach (var sub in cg.Questions)
                {
                    if (sub is null || !Quiz.TryParseQuestionType(sub.Type, out var subType) || subType == Ir.QuestionType.CaseGroup)
                        continue;
                    if (DomainContentSpecRegistry.TryGetByQuestionType(subType, out var subDesc))
                    {
                        var rehydrated = sub.RehydrateToDomainQuestion(subType, $"{question.Id}:sub-{sub.Index}", question.ContainerId);
                        foreach (var txt in subDesc.EnumerateQuestionMarkdownStrings(rehydrated))
                            yield return txt;
                    }
                }
            }
        }

        public (bool IsFilled, string? Reason) EvaluateDraftDataReadiness(JsonElement dataObject)
        {
            if (!SpecDescriptorHelpers.HasNonEmptyString(dataObject, "stem"))
                return (false, "Case spec requires a non-empty 'stem' vignette.");
            if (!SpecDescriptorHelpers.HasNonEmptyArray(dataObject, "questions"))
                return (false, "Case spec requires a non-empty 'questions' array.");
            return (true, null);
        }

        public JsonObject BuildPlaceholderData(string specId, IReadOnlyList<string> subtypeTokens, ref bool requiresPlaceholderImage) =>
            new()
            {
                ["title"] = "Clinical Vignette",
                ["stem"] = "A patient presents with classic clinical findings.",
                ["questions"] = new JsonArray(
                    new JsonObject
                    {
                        ["topic"] = "mcq",
                        ["data"] = new JsonObject
                        {
                            ["text"] = "Most likely diagnosis?",
                            ["options"] = new JsonArray(
                                new JsonObject { ["text"] = "Diagnosis A", ["isCorrect"] = true },
                                new JsonObject { ["text"] = "Diagnosis B", ["isCorrect"] = false })
                        }
                    },
                    new JsonObject
                    {
                        ["topic"] = "numeric",
                        ["data"] = new JsonObject
                        {
                            ["prompt"] = "Expected lab value?",
                            ["answer"] = 10,
                            ["tolerance"] = 1,
                            ["toleranceMode"] = "absolute"
                        }
                    })
            };

        public JsonObject? ProjectQuestionToDataObject(Question question)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<CaseGroupPayload>(pq.PayloadJson, out var cg) ||
                cg is null)
                return null;

            var obj = new JsonObject();
            if (!string.IsNullOrWhiteSpace(cg.Title)) obj["title"] = cg.Title;
            obj["stem"] = cg.Stem;
            if (!string.IsNullOrWhiteSpace(cg.ImagePath)) obj["imagePath"] = SpecDescriptorHelpers.NormalizeAsset(cg.ImagePath);
            if (!string.IsNullOrWhiteSpace(cg.Caption)) obj["caption"] = cg.Caption;
            var subs = new JsonArray();
            foreach (var sub in cg.Questions ?? [])
            {
                if (sub is null || !Quiz.TryParseQuestionType(sub.Type, out var subType) || subType == Ir.QuestionType.CaseGroup)
                    continue;
                var rehydrated = sub.RehydrateToDomainQuestion(subType, $"sub_{sub.Index}", "case");
                var subData = DomainContentSpecRegistry.TryGetByQuestionType(subType, out var subDesc)
                    ? subDesc.ProjectQuestionToDataObject(rehydrated) ?? new JsonObject()
                    : new JsonObject();
                subs.Add(new JsonObject
                {
                    ["topic"] = Question.ToWireString(subType),
                    ["data"] = subData
                });
            }
            obj["questions"] = subs;
            if (!string.IsNullOrWhiteSpace(cg.Explanation)) obj["explanation"] = cg.Explanation;
            return obj;
        }

        public bool IsValidPackagePayload(
            string? payloadJson,
            Func<string?, bool> isSafeRelativeAssetPath,
            bool allowCaseGroup,
            Func<CaseSubQuestion?, bool> validateCaseSubQuestion) =>
            allowCaseGroup &&
            PayloadCodec.TryDeserialize<CaseGroupPayload>(payloadJson, out var cs) &&
            cs is not null &&
            !string.IsNullOrWhiteSpace(cs.Stem) &&
            isSafeRelativeAssetPath(cs.ImagePath) &&
            cs.Questions is { Count: >= 2 } &&
            cs.Questions.All(validateCaseSubQuestion);
    }
}
