using System.Text.RegularExpressions;

namespace Meloberry.Domain.Kernel;

public static partial class TaxonomyNameValidator
{
    public const int MaxLength = 100;

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();

    public static Result<string> ValidateRequired(string? raw, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Equals(fieldName, "subject", StringComparison.OrdinalIgnoreCase)
                ? TaxonomyErrors.SubjectRequired()
                : TaxonomyErrors.TopicRequired();
        }

        if (raw.Any(char.IsControl))
        {
            return new Error(
                "Taxonomy.InvalidName",
                $"{fieldName} cannot contain control characters or newlines.",
                ErrorType.Validation);
        }

        var cleaned = MultiSpaceRegex().Replace(raw.Trim(), " ");
        if (cleaned.Length > MaxLength)
        {
            return new Error(
                "Taxonomy.NameTooLong",
                $"{fieldName} cannot exceed {MaxLength} characters.",
                ErrorType.Validation);
        }

        if (cleaned.Contains("..", StringComparison.Ordinal) ||
            cleaned.Contains('/') ||
            cleaned.Contains('\\'))
        {
            return new Error(
                "Taxonomy.InvalidName",
                $"{fieldName} cannot contain path separators ('/', '\\') or '..'.",
                ErrorType.Validation);
        }

        return cleaned;
    }

    public static string NormalizeKey(string value) =>
        MultiSpaceRegex().Replace((value ?? string.Empty).Trim(), " ").ToLowerInvariant();
}

public static class TaxonomyErrors
{
    public static Error SubjectRequired() =>
        new(
            "Taxonomy.SubjectRequired",
            "A Subject is required when creating a study session.",
            ErrorType.Validation,
            Hint: "Run 'mby session taxonomy --json' to inspect existing subjects or pass --subject <name>.");

    public static Error TopicRequired() =>
        new(
            "Taxonomy.TopicRequired",
            "A Topic is required when creating a study session.",
            ErrorType.Validation,
            Hint: "Run 'mby session taxonomy --json' to inspect existing topics for your subject or pass --topic <name>.");
}
