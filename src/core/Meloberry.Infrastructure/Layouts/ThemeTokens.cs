namespace Meloberry.Infrastructure.Layouts;

/// <summary>
/// Canonical CSS custom-property tokens for the themes defined in <see cref="Meloberry.Domain.Kernel.ThemeTokens"/>
/// (berry, light, dark, paper), shared between the Layout Editor and WebApp compiler/canvas.
/// </summary>
internal static class ThemeCssTokens
{
    public const string BerryVarsBody =
        "--bg: #fdf6f9; --surface: #ffffff; --text: #1f1722; --muted: #6c5b70; --accent: #b8295b; --accent-soft: #fce8ef; --select: #2563eb; --select-soft: #e0edff; --table-hideable-bg: #eef2ff; --table-hideable-color: #3730a3; --border: #ecd7e0; --ok: #198754; --bad: #dc3545; --gray-label: #9e9e9e; --slide-ms: 380ms; --callout-pearl: #b45309; --callout-pearl-bg: #fffbeb; --callout-clinical: #0369a1; --callout-clinical-bg: #f0f9ff; --callout-warning: #dc2626; --callout-warning-bg: #fef2f2;";

    public const string LightVarsBody =
        "--bg: #f6f8fa; --surface: #ffffff; --accent: #2563eb; --accent-soft: #dbeafe; --select: #7c3aed; --select-soft: #ede9fe; --table-hideable-bg: #ecfdf5; --table-hideable-color: #065f46; --border: #e2e8f0; --text: #0f172a; --muted: #475569; --callout-pearl: #b45309; --callout-pearl-bg: #fffbeb; --callout-clinical: #0369a1; --callout-clinical-bg: #f0f9ff; --callout-warning: #dc2626; --callout-warning-bg: #fef2f2;";

    public const string DarkVarsBody =
        "--bg: #0f1117; --surface: #181b24; --text: #f1f5f9; --muted: #94a3b8; --accent: #f43f5e; --accent-soft: #311520; --select: #38bdf8; --select-soft: rgba(56, 189, 248, 0.16); --table-hideable-bg: rgba(99, 102, 241, 0.22); --table-hideable-color: #c7d2fe; --border: #2a2f3d; --callout-pearl: #fbbf24; --callout-pearl-bg: rgba(245, 158, 11, 0.12); --callout-clinical: #38bdf8; --callout-clinical-bg: rgba(14, 165, 233, 0.12); --callout-warning: #f87171; --callout-warning-bg: rgba(239, 68, 68, 0.13);";

    public const string PaperVarsBody =
        "--bg: #f7f3e9; --surface: #fffdf8; --text: #2c241b; --muted: #6f6254; --accent: #9a3412; --accent-soft: #ffedd5; --select: #1d4ed8; --select-soft: #e0e7ff; --table-hideable-bg: #eef2e6; --table-hideable-color: #3f6212; --border: #e7dcc8; --callout-pearl: #b45309; --callout-pearl-bg: #fef7e0; --callout-clinical: #0369a1; --callout-clinical-bg: #eef7fb; --callout-warning: #dc2626; --callout-warning-bg: #fdf0ed;";

    public const string BerryVars = ":root { " + BerryVarsBody + " }";
    public const string LightOverrides = "html[data-theme=\"light\"] { " + LightVarsBody + " }";
    public const string DarkOverrides = "html[data-theme=\"dark\"] { " + DarkVarsBody + " }";
    public const string PaperOverrides = "html[data-theme=\"paper\"] { " + PaperVarsBody + " }";

    public const string EditorAppThemeCss =
        "html[data-app-theme=\"berry\"] { " + BerryVarsBody + " }\n" +
        "html[data-app-theme=\"light\"] { " + LightVarsBody + " }\n" +
        "html[data-app-theme=\"dark\"] { " + DarkVarsBody + " }\n" +
        "html[data-app-theme=\"paper\"] { " + PaperVarsBody + " }\n" +
        "#previewStage[data-theme=\"berry\"], #canvasStage[data-theme=\"berry\"] { " + BerryVarsBody + " }\n" +
        "#previewStage[data-theme=\"light\"], #canvasStage[data-theme=\"light\"] { " + LightVarsBody + " }\n" +
        "#previewStage[data-theme=\"dark\"], #canvasStage[data-theme=\"dark\"] { " + DarkVarsBody + " }\n" +
        "#previewStage[data-theme=\"paper\"], #canvasStage[data-theme=\"paper\"] { " + PaperVarsBody + " }";

    public static string BuildThemeCss(string? activeTheme) => activeTheme?.Trim().ToLowerInvariant() switch
    {
        "berry" => BerryVars,
        "light" => $"{BerryVars}\n{LightOverrides}",
        "dark" => $"{BerryVars}\n{DarkOverrides}",
        "paper" => $"{BerryVars}\n{PaperOverrides}",
        _ => $"{BerryVars}\n{LightOverrides}\n{DarkOverrides}\n{PaperOverrides}"
    };
}
