namespace Meloberry.Domain.Kernel;

/// <summary>
/// Canonical WebApp theme token allowlist shared across Workspaces, WebApp, Review, and CLI layers.
/// </summary>
public static class ThemeTokens
{
    public static readonly IReadOnlyList<string> AllowedThemes = ["berry", "light", "dark", "paper"];

    private static readonly HashSet<string> AllowedThemeSet = new(AllowedThemes, StringComparer.OrdinalIgnoreCase);

    public static bool IsValidTheme(string? theme) =>
        !string.IsNullOrWhiteSpace(theme) && AllowedThemeSet.Contains(theme.Trim());

    public static Result<string?> ValidateOptionalTheme(string? rawTheme)
    {
        if (rawTheme is null)
            return (string?)null;

        var trimmed = rawTheme.Trim();
        if (string.IsNullOrWhiteSpace(trimmed) || !AllowedThemeSet.Contains(trimmed))
        {
            return new Error(
                "Theme.Invalid",
                $"Invalid theme '{rawTheme}'. Allowed themes: {string.Join(", ", AllowedThemes)}.",
                ErrorType.Validation);
        }

        return trimmed.ToLowerInvariant();
    }
}
