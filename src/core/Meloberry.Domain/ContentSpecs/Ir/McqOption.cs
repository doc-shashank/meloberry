namespace Meloberry.Domain.ContentSpecs.Ir;

public sealed class McqOption
{
    private McqOption(int index, string? text, string? imagePath, bool isCorrect, string? explanation)
    {
        Index = index;
        Text = text;
        ImagePath = imagePath;
        IsCorrect = isCorrect;
        Explanation = string.IsNullOrWhiteSpace(explanation) ? null : explanation.Trim();
    }

    public int Index { get; private set; }
    public string? Text { get; private set; }
    public string? ImagePath { get; private set; }
    public bool IsCorrect { get; private set; }
    public string? Explanation { get; private set; }

    public static McqOption Create(int index, string? text, string? imagePath, bool isCorrect = false, string? explanation = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(index);
        return new McqOption(index, text, imagePath, isCorrect, explanation);
    }

    internal void UpdateContent(string? text, string? imagePath, string? explanation = null)
    {
        Text = text;
        ImagePath = imagePath;
        Explanation = string.IsNullOrWhiteSpace(explanation) ? null : explanation.Trim();
    }

    internal void SetCorrect(bool isCorrect) => IsCorrect = isCorrect;
}
