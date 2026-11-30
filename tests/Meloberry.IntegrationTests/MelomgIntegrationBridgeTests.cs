using System.Text.Json;
using Meloberry.Application;
using Meloberry.Application.Abstractions;
using Meloberry.Domain.Payloads;
using Meloberry.Infrastructure;
using Meloberry.Integrations.Melomg;
using Meloberry.TestSupport;
using Melomg.Application.Abstractions;
using Melomg.Domain.Documents;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.IntegrationTests;

public sealed class MelomgIntegrationBridgeTests
{
    [Fact]
    public void UnifiedServiceCollection_ResolvesMeloberryAndMelomgWithoutCollisions()
    {
        using var fixture = new WorkspaceTestFixture("mby_melomg_di");
        var services = new ServiceCollection();
        services.AddApplication();
        services.AddInfrastructure(opts => opts.AppDataDirectory = fixture.AppDataDir);
        services.AddMelomgIntegration(opts =>
        {
            opts.AppDataDirectory = fixture.AppDataDir;
            opts.AutoInstallRuntime = false;
        });

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using var scope = provider.CreateScope();
        var port = scope.ServiceProvider.GetRequiredService<IPdfFigureExtractionPort>();
        var workspaceRepo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();
        var melomgRepo = scope.ServiceProvider.GetRequiredService<IDocumentWorkspaceRepository>();

        Assert.True(port.IsAvailable);
        Assert.IsType<MelomgPdfFigureExtractionAdapter>(port);
        Assert.NotNull(workspaceRepo);
        Assert.NotNull(melomgRepo);
    }

    [Fact]
    public void WithoutMelomgIntegration_DefaultNullPortIsResolvedAndReportsUnavailable()
    {
        using var fixture = new WorkspaceTestFixture("mby_null_port");
        using var provider = fixture.CreateProvider();
        using var scope = provider.CreateScope();

        var port = scope.ServiceProvider.GetRequiredService<IPdfFigureExtractionPort>();

        Assert.False(port.IsAvailable);
        Assert.IsType<NullPdfFigureExtractionPort>(port);
    }

    [Fact]
    public async Task GetRuntimeStatusAsync_SucceedsAgainstIsolatedAppDataDirectory()
    {
        using var fixture = new WorkspaceTestFixture("mby_melomg_rt");
        var isolatedAppData = fixture.SubDir("isolated_appdata");

        var services = new ServiceCollection();
        services.AddApplication();
        services.AddInfrastructure(opts => opts.AppDataDirectory = isolatedAppData);
        services.AddMelomgIntegration(opts =>
        {
            opts.AppDataDirectory = isolatedAppData;
            opts.AutoInstallRuntime = false;
        });

        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var port = scope.ServiceProvider.GetRequiredService<IPdfFigureExtractionPort>();

        Assert.True(port.IsAvailable);

        var statusResult = await port.GetRuntimeStatusAsync();
        Assert.True(statusResult.IsSuccess, statusResult.Error?.Description);

        var status = statusResult.Value;
        Assert.False(status.IsInstalled);
        Assert.StartsWith(isolatedAppData, status.RuntimeDirectory, StringComparison.OrdinalIgnoreCase);
        Assert.False(string.IsNullOrWhiteSpace(status.ActiveModelName));
    }

    [Fact]
    public void MaskNormalization_RoundTripsIdenticallyToPhase2PayloadsMetaJsonParsing()
    {
        const int imgW = 1200;
        const int imgH = 800;

        var appliedMasks = new[]
        {
            new AppliedMaskInfo(1, new BoundingBox(10, 20, 100, 40), 120, 80, 240, 64, "Left Ventricle", "solid", "saved"),
            new AppliedMaskInfo(2, new BoundingBox(200, 150, 90, 35), 960, 720, 300, 120, "Aorta", "blur", "auto"),
            new AppliedMaskInfo(3, new BoundingBox(5, 5, 30, 20), -10, -5, 130, 50, "Apex", "whiteout", "saved")
        };

        var metaJson = JsonSerializer.Serialize(new
        {
            pixelWidth = imgW,
            pixelHeight = imgH,
            appliedMasks = appliedMasks.Select(m => new
            {
                index = m.Index,
                pixelX = m.PixelX,
                pixelY = m.PixelY,
                pixelWidth = m.PixelWidth,
                pixelHeight = m.PixelHeight,
                text = m.Text,
                style = m.Style
            })
        });

        var parsedResult = Phase2PayloadRules.ParseMaskSidecarJson(metaJson);
        Assert.True(parsedResult.IsSuccess, parsedResult.Error?.Description);

        var normalized = appliedMasks
            .Select(m => MelomgMaskNormalizer.NormalizeAppliedMask(m, imgW, imgH))
            .ToList();

        Assert.Equal(parsedResult.Value.Count, normalized.Count);

        for (int i = 0; i < normalized.Count; i++)
        {
            var expected = parsedResult.Value[i];
            var actual = normalized[i];

            Assert.Equal(expected.Index, actual.Index);
            Assert.Equal(expected.Label, actual.LabelText);
            Assert.Equal(expected.X, actual.X, precision: 12);
            Assert.Equal(expected.Y, actual.Y, precision: 12);
            Assert.Equal(expected.W, actual.Width, precision: 12);
            Assert.Equal(expected.H, actual.Height, precision: 12);
            Assert.True(Phase2PayloadRules.HasValidNormalizedBox(actual.X, actual.Y, actual.Width, actual.Height));
        }
    }

    [Fact]
    public void WorkingDirectoryBridge_ForwardsCustomHostWorkingDirectoryToMelomg()
    {
        using var fixture = new WorkspaceTestFixture("mby_melomg_cwd");
        var customDir = fixture.SubDir("custom_workspace");

        var services = new ServiceCollection();
        services.AddApplication();
        services.AddInfrastructure(opts => opts.AppDataDirectory = fixture.AppDataDir);
        services.AddSingleton<Meloberry.Application.Abstractions.IWorkingDirectoryProvider>(new FixedWorkingDirectoryProvider(customDir));
        services.AddMelomgIntegration(opts =>
        {
            opts.AppDataDirectory = fixture.AppDataDir;
            opts.AutoInstallRuntime = false;
        });

        using var provider = services.BuildServiceProvider();
        var melomgCwd = provider.GetRequiredService<Melomg.Application.Abstractions.IWorkingDirectoryProvider>();

        Assert.Equal(customDir, melomgCwd.GetCurrentDirectory());
        Assert.Equal(customDir, melomgCwd.NormalizeDirectoryPath(null));
    }

    private sealed class FixedWorkingDirectoryProvider(string root) : Meloberry.Application.Abstractions.IWorkingDirectoryProvider
    {
        public string GetCurrentDirectory() => root;
        public string NormalizeDirectoryPath(string? explicitPath) =>
            string.IsNullOrWhiteSpace(explicitPath) ? root : Path.GetFullPath(explicitPath.Trim());
        public bool DirectoryExists(string path) => Directory.Exists(path);
        public bool FileExists(string path) => File.Exists(path);
    }
}
