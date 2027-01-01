using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;

namespace Meloberry.Domain.ContentSpecs.Payloads
{
    public sealed record MechanismStep(
        int StepId,
        int OrderGroup,
        string Text,
        bool IsDistractor);

    public sealed record MechanismPayload(
        string? Title,
        IReadOnlyList<MechanismStep> Steps,
        string? Explanation,
        string? ImagePath = null,
        bool ShowTargetCount = false,
        bool ShuffleBank = true);
}

namespace Meloberry.Domain.ContentSpecs.Specs.Mechanism
{
    public sealed class MechanismSpecDescriptor : IContentSpecDescriptor
    {
        public static MechanismSpecDescriptor Instance { get; } = new();

        public string Topic => "mechanism";
        public string Category => "question";
        public string DisplayName => "Mechanism Sequence";
        public QuestionType? QuestionType => Ir.QuestionType.Mechanism;
        public bool IsCompositeQuestion => true;
        public long EasyCeilingMs => 35_000;
        public long HardFloorMs => 180_000;

        public void CollectQuestionAssets(Question question, List<string> assets)
        {
            if (question is PayloadQuestion pq &&
                PayloadCodec.TryDeserialize<MechanismPayload>(pq.PayloadJson, out var mp) &&
                !string.IsNullOrWhiteSpace(mp?.ImagePath))
            {
                assets.Add(mp.ImagePath);
            }
        }

        public (string? Prompt, string? Explanation)? ExtractQuestionPromptAndExplanation(Question question) =>
            question is PayloadQuestion pq && !string.IsNullOrWhiteSpace(pq.PayloadJson) &&
            PayloadCodec.TryDeserialize<MechanismPayload>(pq.PayloadJson, out var mc) && mc is not null
                ? (mc.Title ?? "Mechanism sequence", mc.Explanation)
                : null;

        public IEnumerable<string> EnumerateQuestionMarkdownStrings(Question question)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<MechanismPayload>(pq.PayloadJson, out var mp) ||
                mp is null)
                yield break;

            if (!string.IsNullOrWhiteSpace(mp.Title)) yield return mp.Title;
            if (mp.Steps is not null)
                foreach (var st in mp.Steps)
                    if (!string.IsNullOrWhiteSpace(st.Text)) yield return st.Text;
            if (!string.IsNullOrWhiteSpace(mp.Explanation)) yield return mp.Explanation;
        }

        public (bool IsFilled, string? Reason) EvaluateDraftDataReadiness(JsonElement dataObject) =>
            SpecDescriptorHelpers.HasNonEmptyArray(dataObject, "steps")
                ? (true, null)
                : (false, "Mechanism spec requires a non-empty 'steps' array.");

        public JsonObject BuildPlaceholderData(string specId, IReadOnlyList<string> subtypeTokens, ref bool requiresPlaceholderImage)
        {
            var steps = new JsonArray(
                new JsonObject { ["orderGroup"] = 1, ["text"] = "Initial trigger", ["isDistractor"] = false },
                new JsonObject { ["orderGroup"] = 2, ["text"] = "Downstream cascade", ["isDistractor"] = false });
            if (SpecDescriptorHelpers.HasToken(subtypeTokens, "parallel"))
                steps.Add(new JsonObject { ["orderGroup"] = 2, ["text"] = "Parallel branch effect", ["isDistractor"] = false });
            if (SpecDescriptorHelpers.HasToken(subtypeTokens, "distractors"))
                steps.Add(new JsonObject { ["text"] = "Decoy distractor step", ["isDistractor"] = true });

            return new JsonObject
            {
                ["title"] = "Mechanism Sequence",
                ["steps"] = steps
            };
        }

        public JsonObject? ProjectQuestionToDataObject(Question question)
        {
            if (question is not PayloadQuestion pq ||
                !PayloadCodec.TryDeserialize<MechanismPayload>(pq.PayloadJson, out var mp) ||
                mp is null)
                return null;

            var obj = new JsonObject();
            if (!string.IsNullOrWhiteSpace(mp.Title)) obj["title"] = mp.Title;
            if (!string.IsNullOrWhiteSpace(mp.ImagePath)) obj["imagePath"] = SpecDescriptorHelpers.NormalizeAsset(mp.ImagePath);
            if (mp.ShowTargetCount) obj["showTargetCount"] = true;
            if (!mp.ShuffleBank) obj["shuffleBank"] = false;
            var steps = new JsonArray();
            foreach (var st in mp.Steps ?? [])
            {
                var stObj = new JsonObject { ["text"] = st.Text };
                if (st.IsDistractor) stObj["isDistractor"] = true;
                else stObj["orderGroup"] = st.OrderGroup;
                steps.Add(stObj);
            }
            obj["steps"] = steps;
            if (!string.IsNullOrWhiteSpace(mp.Explanation)) obj["explanation"] = mp.Explanation;
            return obj;
        }

        public bool IsValidPackagePayload(
            string? payloadJson,
            Func<string?, bool> isSafeRelativeAssetPath) =>
            PayloadCodec.TryDeserialize<MechanismPayload>(payloadJson, out var mp) &&
            mp is not null &&
            mp.Steps is { Count: >= 2 } &&
            mp.Steps.All(s => s is not null && !string.IsNullOrWhiteSpace(s.Text)) &&
            isSafeRelativeAssetPath(mp.ImagePath);
    }
}
