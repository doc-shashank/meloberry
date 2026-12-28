using System.Text.RegularExpressions;

namespace Meloberry.Domain.Kernel;

public static class WindowsPathSegmentValidator
{
    public const int MaxSegmentLength = 128;

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly char[] ForbiddenChars = ['/', '\\', ':', '*', '?', '"', '<', '>', '|'];

    public static bool IsSafeSegment(string? segment)
    {
        if (string.IsNullOrWhiteSpace(segment))
            return false;

        if (segment.Length > MaxSegmentLength)
            return false;

        if (segment is "." or "..")
            return false;

        if (segment[^1] is '.' or ' ')
            return false;

        foreach (char c in segment)
        {
            if (char.IsControl(c))
                return false;
        }

        if (segment.IndexOfAny(ForbiddenChars) >= 0)
            return false;

        if (IsReservedDeviceName(segment))
            return false;

        return true;
    }

    public static bool IsReservedDeviceName(string? segment)
    {
        if (string.IsNullOrWhiteSpace(segment))
            return false;

        var trimmed = segment.Trim();
        if (ReservedDeviceNames.Contains(trimmed))
            return true;

        int dotIndex = trimmed.IndexOf('.');
        return dotIndex > 0 && ReservedDeviceNames.Contains(trimmed[..dotIndex]);
    }
}

public static class PathSafetyValidator
{
    private static readonly char[] IllegalPathChars = ['<', '>', '|', '"', '*', '?'];

    public static Result<string> ValidatePathSyntax(string? rawPath, string optionLabel = "-o / --out")
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return new Error("Cli.InvalidPath", $"Path for '{optionLabel}' cannot be empty or whitespace.", ErrorType.Validation);

        var trimmed = rawPath.Trim();
        foreach (char c in trimmed)
        {
            if (char.IsControl(c))
                return new Error("Cli.InvalidPath", $"Path '{trimmed}' contains illegal control characters.", ErrorType.Validation);
        }

        if (trimmed.IndexOfAny(IllegalPathChars) >= 0)
            return new Error("Cli.InvalidPath", $"Path '{trimmed}' contains illegal path characters (<, >, |, \", *, ?).", ErrorType.Validation);

        int firstColon = trimmed.IndexOf(':');
        if (firstColon >= 0)
        {
            bool validDriveColon = firstColon == 1 && char.IsAsciiLetter(trimmed[0]) && trimmed.IndexOf(':', 2) < 0;
            if (!validDriveColon)
                return new Error("Cli.InvalidPath", $"Path '{trimmed}' contains an illegal ':' character.", ErrorType.Validation);
        }

        return trimmed;
    }
}

public static partial class SessionIdValidator
{
    public const int MaxLength = 128;

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeSessionIdRegex();

    public static Result<string> Validate(string? rawSessionId)
    {
        if (string.IsNullOrWhiteSpace(rawSessionId))
            return Invalid("Session ID cannot be empty.");

        if (char.IsWhiteSpace(rawSessionId[0]) || char.IsWhiteSpace(rawSessionId[^1]))
            return Invalid($"Session ID '{rawSessionId}' cannot have leading or trailing whitespace.");

        if (!WindowsPathSegmentValidator.IsSafeSegment(rawSessionId))
            return Invalid($"Session ID '{rawSessionId}' contains unsafe characters, trailing dots, or a reserved Windows device name.");

        if (rawSessionId.Contains("..", StringComparison.Ordinal))
            return Invalid($"Session ID '{rawSessionId}' cannot contain '..'.");

        if (!SafeSessionIdRegex().IsMatch(rawSessionId))
            return Invalid($"Session ID '{rawSessionId}' must start with an ASCII letter or digit and contain only letters, digits, '.', '_', or '-'.");

        return rawSessionId;
    }

    private static Error Invalid(string message) =>
        new("Session.InvalidId", message, ErrorType.Validation);
}

public static class SessionDescriptionValidator
{
    public const int MaxLength = 4000;

    public static Result<string> ValidateOptional(string? rawDescription)
    {
        if (rawDescription is null)
            return string.Empty;

        foreach (char c in rawDescription)
        {
            if (char.IsControl(c) && c is not ('\r' or '\n' or '\t'))
                return new Error("Session.InvalidDescription", "Session description cannot contain disallowed control characters.", ErrorType.Validation);
        }

        var trimmed = rawDescription.Trim();
        if (trimmed.Length > MaxLength)
        {
            return new Error(
                "Session.InvalidDescription",
                $"Session description cannot exceed {MaxLength} characters (got {trimmed.Length}).",
                ErrorType.Validation);
        }

        return trimmed;
    }
}

public sealed class StorageCorruptionException : Exception
{
    public const string DefaultErrorCode = "Storage.DatabaseCorrupted";

    public StorageCorruptionException(
        string databasePath,
        string message,
        Exception? innerException = null,
        string? hint = null)
        : base(message, innerException)
    {
        DatabasePath = databasePath;
        Hint = string.IsNullOrWhiteSpace(hint)
            ? $"The Meloberry SQLite database at '{databasePath}' is corrupted or unreadable. Back up or remove the damaged file and re-run the command to reinitialize it."
            : hint;
    }

    public string ErrorCode => DefaultErrorCode;
    public string DatabasePath { get; }
    public string Hint { get; }
}
