using System.Text.RegularExpressions;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.Orchestration;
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

    [Fact]
    public void RpcJs_LongRunningMethodsAndAllJsRpcCalls_ExistInRegisteredRpcRouter()
    {
        using var host = GuiTestHost.Create();
        var registered = new HashSet<string>(host.Router.RegisteredMethods, StringComparer.OrdinalIgnoreCase);

        var jsRoot = Path.Combine(GuiTestHost.GuiRoot, "WebAssets", "js");
        var rpcJs = File.ReadAllText(Path.Combine(jsRoot, "core", "rpc.js"));

        var longRunningMatch = Regex.Match(rpcJs, @"LONG_RUNNING_RPC_METHODS\s*=\s*new\s+Set\(\s*\[(.*?)\]\s*\)", RegexOptions.Singleline);
        Assert.True(longRunningMatch.Success, "Could not locate LONG_RUNNING_RPC_METHODS set in rpc.js.");

        var unknownLongRunning = Regex.Matches(longRunningMatch.Groups[1].Value, @"""([a-z0-9_.]+)""", RegexOptions.IgnoreCase)
            .Select(m => m.Groups[1].Value)
            .Where(m => !registered.Contains(m))
            .ToList();
        Assert.True(unknownLongRunning.Count == 0, $"LONG_RUNNING_RPC_METHODS contains unregistered RPCs: {string.Join(", ", unknownLongRunning)}");

        var rpcCallRx = new Regex(@"\brpc\.call\(\s*[""']([a-z0-9_.]+)[""']", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        var unknownCalls = new List<string>();
        foreach (var jsFile in Directory.GetFiles(jsRoot, "*.js", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(jsFile);
            foreach (Match m in rpcCallRx.Matches(text))
            {
                var method = m.Groups[1].Value;
                if (!registered.Contains(method))
                    unknownCalls.Add($"{Path.GetRelativePath(jsRoot, jsFile)} -> {method}");
            }
        }

        Assert.True(unknownCalls.Count == 0, $"Frontend JS calls unregistered RPC methods: {string.Join("; ", unknownCalls)}");
    }

    [Fact]
    public void AllRpcControllers_SupportedMethodsMatchSwitchCases()
    {
        var controllersRoot = Path.Combine(GuiTestHost.GuiRoot, "Bridge", "Controllers");
        var controllerFiles = Directory.GetFiles(controllersRoot, "*RpcController.cs", SearchOption.AllDirectories)
            .Where(f => !string.Equals(Path.GetFileName(f), "IRpcController.cs", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.NotEmpty(controllerFiles);

        var supportedBlockRx = new Regex(@"SupportedMethods\s*=\s*\[(.*?)\];", RegexOptions.Singleline | RegexOptions.Compiled);
        var stringLiteralRx = new Regex(@"""([a-z0-9_.]+)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        var caseArmRx = new Regex(@"(?:case\s+""([a-z0-9_.]+)""\s*:|""([a-z0-9_.]+)""\s*=>|method\.Equals\(\s*""([a-z0-9_.]+)"")", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        foreach (var file in controllerFiles)
        {
            var text = File.ReadAllText(file);
            var supportedMatch = supportedBlockRx.Match(text);
            Assert.True(supportedMatch.Success, $"Missing SupportedMethods block in {Path.GetFileName(file)}.");

            var supported = stringLiteralRx.Matches(supportedMatch.Groups[1].Value)
                .Select(m => m.Groups[1].Value)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var invokeIdx = text.IndexOf("InvokeAsync(", StringComparison.Ordinal);
            Assert.True(invokeIdx >= 0, $"Missing InvokeAsync in {Path.GetFileName(file)}.");
            var invokeBody = text[invokeIdx..];

            var handled = caseArmRx.Matches(invokeBody)
                .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value)
                .Where(m => m.Contains('.', StringComparison.Ordinal))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var unhandled = supported.Except(handled, StringComparer.OrdinalIgnoreCase).ToList();
            var unregistered = handled.Except(supported, StringComparer.OrdinalIgnoreCase).ToList();

            Assert.True(
                unhandled.Count == 0 && unregistered.Count == 0,
                $"{Path.GetFileName(file)} RPC parity mismatch. Unhandled SupportedMethods: [{string.Join(", ", unhandled)}]; Unregistered switch arms: [{string.Join(", ", unregistered)}]");
        }
    }

    [Fact]
    public void GuiSpecForms_CoverAll18RegisteredContentSpecTopics()
    {
        var formsDir = Path.Combine(GuiTestHost.GuiRoot, "WebAssets", "js", "domains", "authoring", "forms");
        var formFiles = new[] { "block-forms.js", "simple-quiz-forms.js", "interactive-quiz-forms.js" };

        var setBlockRx = new Regex(@"export\s+const\s+[A-Z_]+TOPICS\s*=\s*new\s+Set\(\s*\[(.*?)\]\s*\)", RegexOptions.Singleline);
        var topicRx = new Regex(@"""([a-z0-9-]+)""", RegexOptions.IgnoreCase);

        var guiTopics = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in formFiles)
        {
            var text = File.ReadAllText(Path.Combine(formsDir, file));
            var match = setBlockRx.Match(text);
            Assert.True(match.Success, $"Could not find exported *_TOPICS set in {file}.");
            foreach (Match tm in topicRx.Matches(match.Groups[1].Value))
                guiTopics.Add(tm.Groups[1].Value);
        }

        var expectedTopics = ContentSpecRegistry.Default.All
            .Select(s => s.Topic)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var missing = expectedTopics.Except(guiTopics, StringComparer.OrdinalIgnoreCase).ToList();
        var extra = guiTopics.Except(expectedTopics, StringComparer.OrdinalIgnoreCase).ToList();
        Assert.True(
            missing.Count == 0 && extra.Count == 0,
            $"GUI form topic drift. Missing: [{string.Join(", ", missing)}]; Extra: [{string.Join(", ", extra)}]");
    }

    [Fact]
    public async Task PdfConfigGet_ReturnsBackendDerivedSpecPresets()
    {
        using var host = GuiTestHost.Create();
        var payload = await host.CallRpcSuccessAsync("pdf.config.get");

        Assert.True(payload.TryGetProperty("specPresets", out var presetsEl), "pdf.config.get must include specPresets.");
        foreach (var key in SpecExtractionPreset.CanonicalPresetKeys)
        {
            var expected = SpecExtractionPreset.ForSpecTopic(key == "default" ? null : key);
            Assert.True(presetsEl.TryGetProperty(key, out var item), $"Missing specPreset '{key}' in pdf.config.get.");
            Assert.Equal(expected.ObfuscateLabels, item.GetProperty("obfuscateLabels").GetBoolean());
            Assert.Equal(expected.EmitCoords, item.GetProperty("emitCoords").GetBoolean());
            Assert.Equal(expected.IncludeCaptionInBitmap, item.GetProperty("includeCaption").GetBoolean());
            Assert.Equal(expected.TableFormat.ToString().ToLowerInvariant(), item.GetProperty("tableFormat").GetString());
            Assert.Equal(expected.PreferredTargetField, item.GetProperty("preferredTargetField").GetString());
        }
    }
}
