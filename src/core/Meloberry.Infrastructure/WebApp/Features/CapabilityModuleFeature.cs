using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;

namespace Meloberry.Infrastructure.WebApp.Features;

/// <summary>
/// Declarative <see cref="IWebAppFeature"/> for capability-gated CSS/JS runtime modules
/// that do not require custom HTML slots, SVG symbols, or payload extensions.
/// </summary>
internal sealed class CapabilityModuleFeature : IWebAppFeature
{
    private readonly Func<WebAppFeatureSet, bool> _isNeeded;
    private readonly Lazy<IReadOnlyList<WebComponentModule>> _modules;

    public CapabilityModuleFeature(
        string id,
        int order,
        string outputSubDir,
        Func<WebAppFeatureSet, bool> isNeeded,
        string? cssFileName,
        string? jsFileName)
    {
        Id = id;
        Order = order;
        _isNeeded = isNeeded;
        _modules = new Lazy<IReadOnlyList<WebComponentModule>>(() =>
        [
            new(
                id,
                outputSubDir,
                isNeeded,
                cssFileName is null ? null : WebAppRuntimeAssetLoader.Load(outputSubDir, cssFileName),
                jsFileName is null ? null : WebAppRuntimeAssetLoader.Load(outputSubDir, jsFileName))
        ]);
    }

    public string Id { get; }
    public int Order { get; }

    public bool IsEnabled(WebFeatureContext context) => _isNeeded(context.Features);

    public IReadOnlyList<WebComponentModule> GetRuntimeModules(WebFeatureContext context) => _modules.Value;
}
