namespace Meloberry.Domain.Kernel;

public static class IndexErrors
{
    public static Error OutOfIndexBounds(int index, int min, int max) =>
        new("Index.OutOfIndexBounds", $"Index {index} is out of bounds. Allowed 1-based range is {min}..{max}.", ErrorType.Validation);
}

public static class SessionErrors
{
    public static Error NotFound(string sessionId) => new("Session.NotFound", $"Session '{sessionId}' was not found.", ErrorType.NotFound);
    public static Error InvalidWorkingDirectory(string path) => new("Session.InvalidWorkingDirectory", $"Working directory '{path}' is invalid.", ErrorType.Validation);
    public static Error EmptyName() => new("Session.EmptyName", "Session name cannot be empty.", ErrorType.Validation);
}

public static class AddressErrors
{
    public static Error InvalidAddress(string address) => new("Address.Invalid", $"Invalid entity address '{address}'. Use <id> or <wsId>#c<n>[.b<m>|.q<m>] | <setId>#q<m> | <wsId>#<ref>.", ErrorType.Validation);
    public static Error NotFound(string address) => new("Address.NotFound", $"Entity at address '{address}' was not found.", ErrorType.NotFound);
    public static Error InvalidRef(string rawRef, string? suggestedSlug = null)
    {
        var trimmed = rawRef.Trim();
        var reason = trimmed.Length > RefKeyValidator.MaxLength
            ? $"exceeds max length {RefKeyValidator.MaxLength} (got {trimmed.Length})"
            : "contains disallowed characters or an invalid leading character";

        return new(
            "Address.InvalidRef",
            $"Invalid ref '{rawRef}': {reason}. Must match pattern ^[a-z0-9][a-z0-9_-]{{0,31}}$ (lowercase ASCII letters, digits, '-' or '_').",
            ErrorType.Validation,
            Hint: string.IsNullOrWhiteSpace(suggestedSlug)
                ? "Use <=32 lowercase ASCII letters, digits, '-' or '_' starting with a letter/digit, or omit ref on components to auto-generate."
                : $"Use suggested valid ref '{suggestedSlug}' (<=32 chars), or omit ref on components to auto-generate.");
    }
    public static Error ReservedRef(string rawRef, string? suggestedSlug = null) =>
        new(
            "Address.InvalidRef",
            $"Ref '{rawRef}' conflicts with reserved positional path syntax ('c<n>' or 'q<n>').",
            ErrorType.Validation,
            Hint: string.IsNullOrWhiteSpace(suggestedSlug)
                ? "Choose a slug that is not of the form c<number> or q<number>."
                : $"Use suggested valid ref '{suggestedSlug}' instead.");
    public static Error DuplicateRef(string refKey) => new("Address.DuplicateRef", $"Duplicate ref '{refKey}' within workspace.", ErrorType.Conflict);
}
