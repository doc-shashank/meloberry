using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs;

internal static class SpecModuleHelpers
{
    public static readonly TopicFieldSpec RefField =
        new("id", "string", false, "Optional spec slug (max 32, ^[a-z0-9][a-z0-9_-]{0,31}$).", null, RefKeyValidator.MaxLength, RefKeyValidator.Pattern);

    public static readonly TopicFieldSpec ExplanationField =
        new("explanation", "string", false, "Optional explanation Markdown/KaTeX.");

    public static readonly TopicFieldSpec McqLayoutOverridesField =
        new("layoutOverrides", "object<string,string>", false, "Bounded layout overrides.");

    public static TopicFieldSpec TopicField(string topicName) =>
        new("topic", "string", true, $"Must be '{topicName}'.", [topicName]);

    public static bool TryDeserializePayload<T>(PayloadQuestion pq, string label, SpecLintContext context, out T payload) where T : class
    {
        if (PayloadCodec.TryDeserialize<T>(pq.PayloadJson, out var parsed) && parsed is not null)
        {
            payload = parsed;
            return true;
        }
        context.AddError("Lint.InvalidQuestionPayload", pq.Id, $"{label} question has invalid payload JSON.");
        payload = null!;
        return false;
    }
}
