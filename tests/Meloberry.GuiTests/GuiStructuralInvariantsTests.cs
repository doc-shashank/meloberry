using System.Text.RegularExpressions;
using Meloberry.Application.Kernel;
using Meloberry.Gui.Bridge;
using Meloberry.Gui.Bridge.Controllers;
using Meloberry.GuiTests.Support;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.GuiTests;

public sealed class GuiStructuralInvariantsTests
{
    [Fact]
    public void AllGuiWebAssetUiIcons_ResolveToSvgFilesOnDisk()
    {
        var webAssetsRoot = Path.Combine(GuiTestHost.GuiRoot, "WebAssets");
        var iconsDir = Path.Combine(webAssetsRoot, "icons");
        Assert.True(Directory.Exists(iconsDir), $"Missing WebAssets/icons directory: {iconsDir}");

        var iconCallRx = new Regex(@"\buiIcon\(\s*[""']([a-z0-9-]+)[""']", RegexOptions.Compiled);
        var missing = new List<string>();
        foreach (var jsFile in Directory.GetFiles(Path.Combine(webAssetsRoot, "js"), "*.js", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(jsFile);
            foreach (Match m in iconCallRx.Matches(text))
            {
                var iconName = m.Groups[1].Value;
                var svgPath = Path.Combine(iconsDir, $"{iconName}.svg");
                if (!File.Exists(svgPath))
                    missing.Add($"{Path.GetRelativePath(webAssetsRoot, jsFile)} -> icons/{iconName}.svg");
            }
        }

        Assert.Empty(missing);
    }

    [Fact]
    public void AllRegisteredRpcControllers_HaveNonEmptyUniqueSupportedMethods()
    {
        var controllerTypes = typeof(ShellRpcController).Assembly
            .GetTypes()
            .Where(t => !t.IsAbstract && typeof(IRpcController).IsAssignableFrom(t))
            .ToList();
        Assert.NotEmpty(controllerTypes);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ctrlType in controllerTypes)
        {
            var methodsField = ctrlType.GetField("SupportedMethods");
            Assert.NotNull(methodsField);
            var methods = (IReadOnlyList<string>)methodsField.GetValue(null)!;
            Assert.NotEmpty(methods);
            foreach (var m in methods)
            {
                Assert.True(seen.Add(m), $"Duplicate RPC method registration detected: '{m}' in {ctrlType.Name}");
            }
        }
    }

    [Fact]
    public void IndexHtml_ContainsCoreNavigationAndSettingsModalContainers()
    {
        var html = GuiTestHost.ReadGuiWebAsset("index.html");
        Assert.Contains("topbarAnalyticsBadge", html, StringComparison.Ordinal);
        Assert.Contains("settingsModal", html, StringComparison.Ordinal);
    }

    [Fact]
    public void HostMetadataCapabilities_MatchLiveRegisteredRpcMethods()
    {
        using var host = GuiTestHost.Create();
        var caps = host.Provider.GetRequiredService<IHostMetadataProvider>().GetMetadata().Capabilities!;
        var expected = host.Router.RegisteredMethods.OrderBy(m => m, StringComparer.Ordinal).ToArray();

        Assert.Equal(expected, caps);
        Assert.Contains("lansync.status", caps);
        Assert.DoesNotContain("spec.icons", caps);
        Assert.DoesNotContain("batch.atomic", caps);
    }
}
