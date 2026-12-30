using Meloberry.Application.Analytics;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Infrastructure.AgentBridge;
using Meloberry.Infrastructure.Kernel;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests.Kernel;

public sealed class KernelInfrastructureEdgeTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    [Fact]
    public void EmbeddedOpenSourceNoticeProvider_ReturnsNoticeTextAndAllBundledLibraries()
    {
        var provider = new EmbeddedOpenSourceNoticeProvider();
        var doc = provider.GetNotice();

        Assert.False(string.IsNullOrWhiteSpace(doc.NoticeText));
        Assert.NotEmpty(doc.Libraries);
        Assert.Contains(doc.Libraries, l => l.Name.Equals("SkiaSharp", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(doc.Libraries, l => l.Name.Equals("KaTeX", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(doc.Libraries, l => l.Name.Equals("Markdig", StringComparison.OrdinalIgnoreCase));
        Assert.All(doc.Libraries, l =>
        {
            Assert.False(string.IsNullOrWhiteSpace(l.Name));
            Assert.False(string.IsNullOrWhiteSpace(l.License));
            Assert.False(string.IsNullOrWhiteSpace(l.Url));
        });
    }

    [Fact]
    public void MutableWorkingDirectoryProvider_TracksValidUpdatesAndRejectsEmptyOrInvalidPaths()
    {
        var initial = _fx.SubDir("wd_initial");
        var next = _fx.SubDir("wd_next");
        var provider = new MutableWorkingDirectoryProvider(initial);

        Assert.Equal(Path.GetFullPath(initial), provider.ActiveDirectory);

        var ok = provider.SetActiveDirectory(next);
        Assert.True(ok.IsSuccess, ok.Error?.Description);
        Assert.Equal(Path.GetFullPath(next), provider.ActiveDirectory);

        var empty = provider.SetActiveDirectory("   ");
        Assert.False(empty.IsSuccess);
        Assert.Equal(Path.GetFullPath(next), provider.ActiveDirectory);
    }

    [Fact]
    public void CliExecutableResolver_PrefersConfiguredPathThenEnvThenBaseDirThenPath()
    {
        var root = _fx.SubDir("cli_resolve");
        var cfgDir = Path.Combine(root, "cfg");
        var envDir = Path.Combine(root, "env");
        var baseDir = Path.Combine(root, "base");
        var pathDir = Path.Combine(root, "path");
        Directory.CreateDirectory(cfgDir);
        Directory.CreateDirectory(envDir);
        Directory.CreateDirectory(baseDir);
        Directory.CreateDirectory(pathDir);

        var cfgExe = Path.Combine(cfgDir, "mby.exe");
        var envExe = Path.Combine(envDir, "mby.exe");
        var baseExe = Path.Combine(baseDir, "mby.exe");
        var pathExe = Path.Combine(pathDir, "mby.cmd");
        File.WriteAllText(cfgExe, "stub");
        File.WriteAllText(envExe, "stub");
        File.WriteAllText(baseExe, "stub");
        File.WriteAllText(pathExe, "stub");

        Assert.Equal(Path.GetFullPath(cfgExe), CliExecutableResolver.ResolveCliExecutablePath(cfgExe, baseDir, envExe, pathDir));
        Assert.Equal(Path.GetFullPath(envExe), CliExecutableResolver.ResolveCliExecutablePath(null, baseDir, envExe, pathDir));
        Assert.Equal(Path.GetFullPath(baseExe), CliExecutableResolver.ResolveCliExecutablePath(null, baseDir, null, pathDir));
        Assert.Equal(Path.GetFullPath(pathExe), CliExecutableResolver.ResolveCliExecutablePath(null, _fx.SubDir("empty_base"), null, pathDir));
        Assert.Null(CliExecutableResolver.ResolveCliExecutablePath(null, _fx.SubDir("empty_base2"), null, _fx.SubDir("empty_path")));
    }

    [Fact]
    public void ConfinedFileResolver_ResolvesComponentAndRootFallbackWhileRejectingEscapes()
    {
        var root = _fx.SubDir("confined_root");
        var compDir = Path.Combine(root, "components", "c1");
        Directory.CreateDirectory(compDir);
        var rootAsset = Path.Combine(root, "assets", "shared.png");
        Directory.CreateDirectory(Path.GetDirectoryName(rootAsset)!);
        File.WriteAllText(rootAsset, "png");

        var okFallback = ConfinedFileResolver.TryResolveConfinedInputFile("assets/shared.png", compDir, root, out var resolved);
        Assert.True(okFallback);
        Assert.Equal(Path.GetFullPath(rootAsset), resolved);

        var escaped = ConfinedFileResolver.TryResolveConfinedInputFile("../../../../outside.png", compDir, root, out _);
        Assert.False(escaped);

        var blank = ConfinedFileResolver.TryResolveConfinedInputFile("   ", compDir, root, out _);
        Assert.False(blank);
    }

    [Fact]
    public async Task UploadVaultStore_And_ReviewScheduleStore_HandleEmptyStateCleanly()
    {
        using var sp = _fx.CreateProvider();
        var vault = sp.GetRequiredService<IUploadVaultStore>();
        var srs = sp.GetRequiredService<IReviewScheduleStore>();

        var uploads = await vault.ListSessionUploadsAsync("Session_20261120_100100_001");
        Assert.Empty(uploads);

        var due = await srs.QueryDueCardsAsync(DateTimeOffset.UtcNow, limit: 20);
        Assert.NotNull(due);
        Assert.Equal(0, due.TotalTrackedCards);
        Assert.Empty(due.DueCards);
    }
}
