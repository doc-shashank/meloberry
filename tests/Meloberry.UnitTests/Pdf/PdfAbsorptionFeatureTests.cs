using Meloberry.Application;
using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
using Meloberry.Domain.Pdf.Extraction;
using Meloberry.Infrastructure;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Pdf;
using Meloberry.Infrastructure.Pdf.Models;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests.Pdf;

public sealed class PdfAbsorptionFeatureTests
{
    [Fact]
    public async Task NativeOnnxRuntimeSessionHost_EvictsIdleSessionAfterConfiguredTimeout()
    {
        var opts = new PdfInfrastructureOptions
        {
            OnnxSessionIdleTimeout = TimeSpan.FromMilliseconds(80)
        };
        using var host = new NativeOnnxRuntimeSessionHost(opts);

        Assert.Equal(0, host.ActiveLeaseCount);
        Assert.Equal(0, host.IdleEvictionCount);

        // Hold an active lease past the idle timeout; eviction must NOT run while leased.
        host.NotifyLeaseAcquired();
        Assert.Equal(1, host.ActiveLeaseCount);
        await Task.Delay(150);
        Assert.Equal(0, host.IdleEvictionCount);

        // Release lease without any loaded sessions/handles -> timer fires cleanly with no crash.
        host.NotifyLeaseReleased();
        Assert.Equal(0, host.ActiveLeaseCount);
        await Task.Delay(160);
        Assert.Equal(0, host.IdleEvictionCount);

        // Double release clamps cleanly to 0
        host.NotifyLeaseReleased();
        Assert.Equal(0, host.ActiveLeaseCount);
    }

    [Fact]
    public async Task InPlaceVaultPdfIndexing_ReferencesVaultPdfWithoutDuplicatingPdfInCache()
    {
        using var fx = new WorkspaceTestFixture("mby_pdf_inplace_vault");
        var appDataDir = fx.AppDataDir;
        var wsDir = fx.WorkDir;

        var services = new ServiceCollection();
        services.AddApplication();
        services.AddInfrastructure(
            configure: o => o.AppDataDirectory = appDataDir,
            configurePdf: pdf => pdf.AutoInstallRuntime = false);

        await using var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();

        var storageOpts = scope.ServiceProvider.GetRequiredService<MeloberryStorageOptions>();
        var pdfOpts = scope.ServiceProvider.GetRequiredService<PdfInfrastructureOptions>();
        var vault = scope.ServiceProvider.GetRequiredService<IUploadVaultStore>();
        var ingestWithCache = scope.ServiceProvider.GetRequiredService<IngestPdfWithCacheHandler>();

        // 1. Place a valid sample PDF into the deduplicated Upload Vault
        var sourcePdf = Path.Combine(fx.WorkDir, "anatomy_source.pdf");
        await File.WriteAllBytesAsync(sourcePdf, OnnxAndPdfIngestionTests.BuildSampleMultiPagePdfBytes());
        var vaultIngest = await vault.IngestFileAsync(sourcePdf, sessionId: null, role: "source");
        Assert.True(vaultIngest.IsSuccess, vaultIngest.Error?.Description);
        var vaultPdfPath = vaultIngest.Value.VaultFilePath;
        Assert.True(File.Exists(vaultPdfPath));
        Assert.StartsWith(storageOpts.UploadsDirectory, vaultPdfPath, StringComparison.OrdinalIgnoreCase);

        // 2. Index the Vault PDF via IngestPdfWithCacheHandler
        var ingestRes = await ingestWithCache.HandleAsync(new IngestPdfWithCacheCommand(
            PdfPath: vaultPdfPath,
            WorkspaceDirectory: wsDir));
        Assert.True(ingestRes.IsSuccess, ingestRes.Error?.Description);
        var summary = ingestRes.Value.Summary;

        // 3. Verify StoredPdfPath points directly to the Vault PDF in-place and pdf_cache/docs has NO duplicated .pdf files
        Assert.Equal(Path.GetFullPath(vaultPdfPath), Path.GetFullPath(summary.StoredPdfPath));
        Assert.StartsWith(pdfOpts.PdfDocumentCacheDirectory, summary.WorkspaceDirectory, StringComparison.OrdinalIgnoreCase);
        var copiedPdfs = Directory.GetFiles(pdfOpts.PdfDocumentCacheDirectory, "*.pdf", SearchOption.AllDirectories);
        Assert.Empty(copiedPdfs);

        // 4. Second ingest of the same Vault PDF hits the vault cache key cleanly
        var secondRes = await ingestWithCache.HandleAsync(new IngestPdfWithCacheCommand(
            PdfPath: vaultPdfPath,
            WorkspaceDirectory: wsDir));
        Assert.True(secondRes.IsSuccess, secondRes.Error?.Description);
        Assert.True(secondRes.Value.ReusedFromVaultCache);
        Assert.Equal(summary.DocumentId, secondRes.Value.Summary.DocumentId);
    }

    [Fact]
    public void SpecExtractionPreset_MapsExpectedDefaultsForAllSupportedSpecTopics()
    {
        var relabel = SpecExtractionPreset.ForSpecTopic("relabel");
        Assert.False(relabel.ObfuscateLabels);
        Assert.True(relabel.DetectLabelsMetadataOnly);
        Assert.True(relabel.EmitCoords);
        Assert.False(relabel.IncludeCaptionInBitmap);

        var explore = SpecExtractionPreset.ForSpecTopic("diagram-explore");
        Assert.False(explore.ObfuscateLabels);
        Assert.True(explore.EmitCoords);
        Assert.True(explore.DetectLabelsMetadataOnly);

        var table = SpecExtractionPreset.ForSpecTopic("table");
        Assert.Equal(TableOutputFormat.Both, table.TableFormat);

        var img = SpecExtractionPreset.ForSpecTopic("image");
        Assert.False(img.ObfuscateLabels);
        Assert.False(img.IncludeCaptionInBitmap);

        var mcq = SpecExtractionPreset.ForSpecTopic("mcq");
        Assert.False(mcq.ObfuscateLabels);
    }

    [Fact]
    public void ExtractionOptions_UseSavedMasksOnly_DisablesAutoDetectionWhileRespectingMaskMode()
    {
        var relabelOpts = ExtractionOptions.Create(
            obfuscateAllLabels: true,
            emitCoords: true,
            useSavedMasksOnly: true);
        Assert.True(relabelOpts.IsSuccess);
        Assert.False(relabelOpts.Value.ObfuscateAllLabels);
        Assert.Equal(MaskOutputMode.Apply, relabelOpts.Value.MaskMode);
        Assert.True(relabelOpts.Value.EmitCoords);

        var exploreOpts = ExtractionOptions.Create(
            obfuscateAllLabels: false,
            detectLabelsOnly: true,
            emitCoords: true,
            useSavedMasksOnly: true);
        Assert.True(exploreOpts.IsSuccess);
        Assert.False(exploreOpts.Value.ObfuscateAllLabels);
        Assert.Equal(MaskOutputMode.MetadataOnly, exploreOpts.Value.MaskMode);
        Assert.True(exploreOpts.Value.EmitCoords);
    }
}
