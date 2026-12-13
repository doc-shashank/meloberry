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
        string? Explanation);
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

        public bool IsValidPackagePayload(
            string? payloadJson,
            Func<string?, bool> isSafeRelativeAssetPath,
            bool allowCaseGroup,
            Func<CaseSubQuestion?, bool> validateCaseSubQuestion) =>
            PayloadCodec.TryDeserialize<MechanismPayload>(payloadJson, out var mp) &&
            mp is not null &&
            mp.Steps is { Count: >= 2 } &&
            mp.Steps.All(s => s is not null && !string.IsNullOrWhiteSpace(s.Text));
    }
}
