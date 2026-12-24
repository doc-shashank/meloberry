using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;

namespace Meloberry.Domain.ContentSpecs.Specs.Mcq;

public sealed class McqSpecDescriptor : IContentSpecDescriptor
{
    public static McqSpecDescriptor Instance { get; } = new();

    public string Topic => "mcq";
    public string Category => "question";
    public string DisplayName => "Multiple Choice";
    public QuestionType? QuestionType => Ir.QuestionType.Mcq;

    public void CollectQuestionAssets(Question question, List<string> assets)
    {
        if (question is not McqQuestion mcq) return;
        if (!string.IsNullOrWhiteSpace(mcq.ImagePath)) assets.Add(mcq.ImagePath);
        assets.AddRange(mcq.Options.Where(o => !string.IsNullOrWhiteSpace(o.ImagePath)).Select(o => o.ImagePath!));
    }

    public string? InferQuestionSubtype(Question question) =>
        question is McqQuestion mcq ? (mcq.IsMultiCorrect ? "multi" : "single") : null;
}
