using Meloberry.Infrastructure.WebApp.Capabilities;

namespace Meloberry.Infrastructure.WebApp.Features;

internal sealed record WebFeatureContext(
    WebHostSurface Surface,
    WebAppFeatureSet Features,
    bool IncludeAllThemes,
    bool SingleFile,
    string ThemeMode,
    string SessionMode);
