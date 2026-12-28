namespace Meloberry.Domain.Kernel;

public static class SessionTitleValidator
{
    public const int MaxLength = 200;

    public static Result<string> ValidateOptional(string? rawTitle, string defaultValue)
    {
        if (string.IsNullOrWhiteSpace(rawTitle))
            return defaultValue;

        if (rawTitle.Any(char.IsControl))
            return new Error("Session.InvalidTitle", "Session title cannot contain control characters or newlines.", ErrorType.Validation);

        var trimmed = rawTitle.Trim();
        if (trimmed.Length > MaxLength)
            return new Error("Session.InvalidTitle", $"Session title cannot exceed {MaxLength} characters (got {trimmed.Length}).", ErrorType.Validation);

        if (trimmed.Contains("..", StringComparison.Ordinal) ||
            trimmed.Contains('/') ||
            trimmed.Contains('\\'))
        {
            return new Error("Session.InvalidTitle", "Session title cannot contain path separators ('/', '\\') or '..'.", ErrorType.Validation);
        }

        if (WindowsPathSegmentValidator.IsReservedDeviceName(trimmed))
            return new Error("Session.InvalidTitle", $"Session title '{trimmed}' cannot be a reserved Windows device name.", ErrorType.Validation);

        return trimmed;
    }
}
