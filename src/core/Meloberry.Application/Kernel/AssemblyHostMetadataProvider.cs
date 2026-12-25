using System.Reflection;
using System.Runtime.InteropServices;

namespace Meloberry.Application.Kernel;

/// <summary>
/// Resolves unified host metadata from compiled MSBuild assembly attributes.
/// Safe under single-file publishing and test runners (does not rely on entry assembly or Assembly.Location).
/// </summary>
public sealed class AssemblyHostMetadataProvider(
    Assembly assembly,
    string executableName = "mby",
    IEnumerable<IEngineCapabilityContributor>? capabilityContributors = null) : IHostMetadataProvider
{
    private readonly HostMetadata _cached = ReadFromAssembly(assembly, executableName, capabilityContributors);

    public HostMetadata GetMetadata() => _cached;

    private static HostMetadata ReadFromAssembly(
        Assembly assembly,
        string executableName,
        IEnumerable<IEngineCapabilityContributor>? capabilityContributors)
    {
        var rawInfoVer = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var cleanVer = rawInfoVer?.Split('+', 2)[0].Trim();
        if (string.IsNullOrWhiteSpace(cleanVer))
        {
            var asmVer = assembly.GetName().Version;
            cleanVer = asmVer is not null ? $"{asmVer.Major}.{asmVer.Minor}.{asmVer.Build}" : "1.0.0";
        }

        var productName = assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product;
        if (string.IsNullOrWhiteSpace(productName))
            productName = "Meloberry CLI";

        var metadataAttrs = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().ToList();
        var appName = metadataAttrs
            .FirstOrDefault(a => string.Equals(a.Key, "AppName", StringComparison.OrdinalIgnoreCase))?.Value;
        if (string.IsNullOrWhiteSpace(appName))
            appName = assembly.GetCustomAttribute<AssemblyCompanyAttribute>()?.Company;
        if (string.IsNullOrWhiteSpace(appName))
            appName = "Meloberry";

        var repoUrl = metadataAttrs
            .FirstOrDefault(a => string.Equals(a.Key, "RepositoryUrl", StringComparison.OrdinalIgnoreCase))?.Value;
        if (string.IsNullOrWhiteSpace(repoUrl))
            repoUrl = "https://github.com/doc-shashank/meloberry";

        IReadOnlyList<string> capabilities = capabilityContributors is null
            ? []
            : capabilityContributors
                .SelectMany(c => c.GetCapabilities())
                .Where(cap => !string.IsNullOrWhiteSpace(cap))
                .Select(cap => cap.Trim())
                .Distinct(StringComparer.Ordinal)
                .OrderBy(cap => cap, StringComparer.Ordinal)
                .ToArray();

        return new HostMetadata(
            ProductName: productName,
            ExecutableName: executableName,
            Version: cleanVer,
            Runtime: RuntimeInformation.FrameworkDescription,
            AppName: appName.Trim(),
            RepositoryUrl: repoUrl.Trim(),
            Capabilities: capabilities,
            InformationalVersion: string.IsNullOrWhiteSpace(rawInfoVer) ? cleanVer : rawInfoVer.Trim());
    }
}
