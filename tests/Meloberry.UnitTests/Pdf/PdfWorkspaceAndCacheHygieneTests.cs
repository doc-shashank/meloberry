using Meloberry.Application.Kernel;
using Meloberry.Application.Pdf.Analysis;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.Pdf.Extraction;
using Meloberry.Application.Pdf.Models;
using Meloberry.Application.Pdf;
using Meloberry.Application;
using Meloberry.Domain.Pdf.Documents;
using Meloberry.Domain.Pdf.Models;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Pdf.Documents;
using Meloberry.Infrastructure.Pdf.Models;
using Meloberry.Infrastructure.Pdf;
using Meloberry.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Meloberry.UnitTests.Pdf;

public sealed class WorkspaceAndLintTests
{
    [Fact]
    public async Task SqliteWorkspace_RoundTrip_AutoDiscovery_Refresh_And_LintFailureDetection()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "mby_pdf_ws_" + Guid.NewGuid().ToString("N"));
        var appDataA = Path.Combine(tempRoot, "appdata_a");
        var appDataB = Path.Combine(tempRoot, "appdata_b");
        var workDir = Path.Combine(tempRoot, "work");
        Directory.CreateDirectory(workDir);

        try
        {
            var pdfPath = Path.Combine(tempRoot, "paper.pdf");
            await File.WriteAllBytesAsync(pdfPath, OnnxAndPdfIngestionTests.BuildSampleMultiPagePdfBytes());

            string docId;
            string firstFigId;
            string extractedPng;

            // Scope A: ingest and extract
            {
                await using var spA = BuildProvider(appDataA);
                using var scope = spA.CreateScope();

                var ingest = scope.ServiceProvider.GetRequiredService<IngestPdfHandler>();
                var res = await ingest.HandleAsync(new IngestPdfCommand(pdfPath, workDir, RetainDatabase: true, Offline: true));
                Assert.True(res.IsSuccess);
                Assert.True(res.Value.RetainDatabase);
                docId = res.Value.Id;
                Assert.NotNull(res.Value.Figures);
                Assert.NotEmpty(res.Value.Figures!);
                firstFigId = res.Value.Figures![0].Id;
                Assert.False(File.Exists(Path.Combine(workDir, docId, "source.pdf")));

                var render = scope.ServiceProvider.GetRequiredService<RenderPagesHandler>();
                var qaOverlayDir = Path.Combine(workDir, "qa_overlay");
                var internalQaOverlayDir = Path.Combine(res.Value.WorkspaceDirectory, "qa_overlay");
                var renderKeepRes = await render.HandleAsync(new RenderPagesCommand(docId, 1, false, qaOverlayDir, "png", 100, Overlay: true));
                Assert.True(renderKeepRes.IsSuccess);
                string overlayFile = renderKeepRes.Value.Artifacts[0].OutputImagePath;
                Assert.True(File.Exists(overlayFile));

                var renderInternalRes = await render.HandleAsync(new RenderPagesCommand(docId, 1, false, internalQaOverlayDir, "png", 100, Overlay: true));
                Assert.True(renderInternalRes.IsSuccess);
                string internalOverlayFile = renderInternalRes.Value.Artifacts[0].OutputImagePath;
                Assert.True(File.Exists(internalOverlayFile));

                var extract = scope.ServiceProvider.GetRequiredService<ExtractFiguresHandler>();
                var extKeep = await extract.HandleAsync(new ExtractFiguresCommand(firstFigId, Format: "png", Dpi: 150, PaddingPx: 8, KeepOverlay: true));
                Assert.True(extKeep.IsSuccess);
                Assert.Equal(0, extKeep.Value.CleanedOverlayCount);
                Assert.True(File.Exists(overlayFile));
                Assert.True(File.Exists(internalOverlayFile));

                var extRes = await extract.HandleAsync(new ExtractFiguresCommand(firstFigId, Format: "png", Dpi: 150, PaddingPx: 8));
                Assert.True(extRes.IsSuccess);
                Assert.Equal(2, extRes.Value.CleanedOverlayCount);
                Assert.False(File.Exists(overlayFile));
                Assert.True(Directory.Exists(qaOverlayDir)); // Bug 19: external user directory must not be deleted
                Assert.False(File.Exists(internalOverlayFile));
                Assert.False(Directory.Exists(internalQaOverlayDir)); // Workspace-internal empty overlay dir is cleaned up
                Assert.NotNull(extRes.Value.Artifacts);
                extractedPng = extRes.Value.Artifacts![0].OutputImagePath;
                Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(extractedPng)!, "*.meta.json"));

                var lint = scope.ServiceProvider.GetRequiredService<LintDocumentHandler>();
                var lintRes = await lint.HandleAsync(new LintDocumentQuery(docId));
                Assert.True(lintRes.IsSuccess);
                Assert.True(lintRes.Value.IsClean);
            }

            // Scope B (brand new AppData registry): portable directory discovery finds Doc_* in workDir
            {
                await using var spB = BuildProvider(appDataB);
                using var scope = spB.CreateScope();

                var docRepoB = scope.ServiceProvider.GetRequiredService<IDocumentWorkspaceRepository>();
                var listItems = await docRepoB.ListDocumentsAsync(workDir);
                Assert.Single(listItems);
                Assert.Equal(docId, listItems[0].DocumentId);

                // Refresh with strict high threshold (0.99) drops lower-confidence items
                var ingestB = scope.ServiceProvider.GetRequiredService<IngestPdfHandler>();
                var reRes = await ingestB.HandleAsync(new IngestPdfCommand(docId, Refresh: true, ConfidenceThreshold: 0.99, Offline: true));
                Assert.True(reRes.IsSuccess);
                Assert.True(reRes.Value.FigureCount <= reRes.Value.PreviousFigureCount);

                // Restore figures by refreshing at 0.35
                var restoreRes = await ingestB.HandleAsync(new IngestPdfCommand(docId, Refresh: true, ConfidenceThreshold: 0.35, Offline: true));
                Assert.True(restoreRes.IsSuccess);
                Assert.True(restoreRes.Value.FigureCount >= 3);

                // Corrupt extracted image and verify Lint detects Lint.BrokenExtractedImage
                var info = await scope.ServiceProvider.GetRequiredService<GetTargetHandler>()
                    .HandleAsync(new GetTargetQuery(docId, ViewMode.Outline));
                Assert.True(info.IsSuccess);
                string activeFig = info.Value.Figures![0].Id;
                var ext2 = await scope.ServiceProvider.GetRequiredService<ExtractFiguresHandler>()
                    .HandleAsync(new ExtractFiguresCommand(activeFig));
                Assert.True(ext2.IsSuccess);
                Assert.NotNull(ext2.Value.Artifacts);
                await File.WriteAllTextAsync(ext2.Value.Artifacts![0].OutputImagePath, "NOT_PNG");

                var lintAfter = await scope.ServiceProvider.GetRequiredService<LintDocumentHandler>()
                    .HandleAsync(new LintDocumentQuery(docId));
                Assert.True(lintAfter.IsSuccess);
                Assert.False(lintAfter.Value.IsClean);
                Assert.Contains(lintAfter.Value.Issues, i => i.Code == "Lint.BrokenExtractedImage");
            }
        }
        finally
        {
            TryDelete(tempRoot);
        }
    }

    [Fact]
    public async Task EphemeralIngest_DiscardsDbAfterExtract_WhileProjectIngest_MovesPdfAndRetainsDb()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "mby_pdf_proj_" + Guid.NewGuid().ToString("N"));
        var appData = Path.Combine(tempRoot, "appdata");
        var cwdDir = Path.Combine(tempRoot, "cwd");
        var workDir = Path.Combine(tempRoot, "work");
        var outDir = Path.Combine(tempRoot, "out_figs");
        Directory.CreateDirectory(cwdDir);
        Directory.CreateDirectory(workDir);

        try
        {
            var services = new ServiceCollection();
            services.AddApplication();
            services.AddInfrastructure(opts => opts.AppDataDirectory = appData);
            services.AddSingleton<IWorkingDirectoryProvider>(new FixedWorkingDirectoryProvider(cwdDir));
            await using var sp = services.BuildServiceProvider();
            using var scope = sp.CreateScope();

            // 1. Default non-project ingest -> extract discards Doc_* DB & removes empty Doc_* dir
            var ephPdf = Path.Combine(tempRoot, "ephemeral.pdf");
            await File.WriteAllBytesAsync(ephPdf, OnnxAndPdfIngestionTests.BuildSampleMultiPagePdfBytes());

            var ingest = scope.ServiceProvider.GetRequiredService<IngestPdfHandler>();
            var ingRes = await ingest.HandleAsync(new IngestPdfCommand(ephPdf, workDir, Offline: true));
            Assert.True(ingRes.IsSuccess);
            Assert.False(ingRes.Value.RetainDatabase);
            Assert.True(Directory.Exists(ingRes.Value.WorkspaceDirectory));

            var extract = scope.ServiceProvider.GetRequiredService<ExtractFiguresHandler>();
            var extRes = await extract.HandleAsync(new ExtractFiguresCommand(ingRes.Value.Id, Selectors: ["all"], OutputDirectory: outDir));
            Assert.True(extRes.IsSuccess);
            Assert.False(extRes.Value.RetainedDatabase);
            Assert.NotEmpty(Directory.GetFiles(outDir, "fig_*.png"));
            Assert.False(Directory.Exists(ingRes.Value.WorkspaceDirectory));
            Assert.Empty(Directory.GetFiles(workDir, "*.db", SearchOption.AllDirectories));
            Assert.True(File.Exists(ephPdf));

            // 2. Project ingest without dir -> moves PDF into <CWD>/project_<PDF name>/ and keeps DB forever
            var projSourcePdf = Path.Combine(tempRoot, "My Anatomy Chapter.pdf");
            await File.WriteAllBytesAsync(projSourcePdf, OnnxAndPdfIngestionTests.BuildSampleMultiPagePdfBytes());

            var openRes = await ingest.HandleAsync(new IngestPdfCommand(projSourcePdf, ProjectMode: true, Offline: true));
            Assert.True(openRes.IsSuccess);
            Assert.False(openRes.Value.ReopenedExisting);

            string expectedProjectDir = Path.Combine(cwdDir, "project_My Anatomy Chapter");
            string expectedMovedPdf = Path.Combine(expectedProjectDir, "My Anatomy Chapter.pdf");
            Assert.Equal(expectedProjectDir, openRes.Value.WorkspaceDirectory);
            Assert.Equal(expectedMovedPdf, openRes.Value.StoredPdfPath);
            Assert.False(File.Exists(projSourcePdf));
            Assert.True(File.Exists(expectedMovedPdf));
            Assert.True(File.Exists(openRes.Value.DatabasePath));

            // Extracting without --retain-db STILL keeps project DB intact
            var projExtRes = await extract.HandleAsync(new ExtractFiguresCommand(openRes.Value.Id, Selectors: ["all"]));
            Assert.True(projExtRes.IsSuccess);
            Assert.True(projExtRes.Value.RetainedDatabase);
            Assert.True(File.Exists(openRes.Value.DatabasePath));

            // Re-opening existing project directory loads it without re-ingesting
            var reopenRes = await ingest.HandleAsync(new IngestPdfCommand(expectedProjectDir, ProjectMode: true));
            Assert.True(reopenRes.IsSuccess);
            Assert.True(reopenRes.Value.ReopenedExisting);
            Assert.Equal(openRes.Value.Id, reopenRes.Value.Id);

            // Repository discovers the project workspace in CWD
            var docRepo = scope.ServiceProvider.GetRequiredService<IDocumentWorkspaceRepository>();
            var listItems = await docRepo.ListDocumentsAsync(cwdDir);
            Assert.Contains(listItems, d => d.DocumentId == openRes.Value.Id && d.WorkspaceMode == "project");

            // Deleting underlying DB causes listing to prune the missing registry entry cleanly
            File.Delete(openRes.Value.DatabasePath!);
            var prunedList = await docRepo.ListDocumentsAsync(cwdDir);
            Assert.DoesNotContain(prunedList, d => d.DocumentId == openRes.Value.Id);

            // SEC-01: QA overlay cleanup never deletes non-image spoofed _overlay.png or unrelated files
            var secPdf = Path.Combine(tempRoot, "sec.pdf");
            await File.WriteAllBytesAsync(secPdf, OnnxAndPdfIngestionTests.BuildSampleMultiPagePdfBytes());
            var secIngest = await ingest.HandleAsync(new IngestPdfCommand(secPdf, workDir, RetainDatabase: true, Offline: true));
            Assert.True(secIngest.IsSuccess);
            string spoofOverlay = Path.Combine(workDir, "fake_overlay.png");
            await File.WriteAllTextAsync(spoofOverlay, "NOT A REAL PNG");
            string validOverlay = (await scope.ServiceProvider.GetRequiredService<RenderPagesHandler>()
                .HandleAsync(new RenderPagesCommand(secIngest.Value.Id, 1, false, workDir, "png", 96, Overlay: true)))
                .Value.Artifacts[0].OutputImagePath;
            Assert.True(File.Exists(validOverlay));

            // Manually plant spoofed overlay path in .qa_overlays to verify magic-byte gate on cleanup
            string manifestPath = Path.Combine(secIngest.Value.WorkspaceDirectory, ".qa_overlays");
            await File.AppendAllTextAsync(manifestPath, Environment.NewLine + spoofOverlay + Environment.NewLine);
            var secExtract = await extract.HandleAsync(new ExtractFiguresCommand(secIngest.Value.Id, Selectors: ["f1"], OutputDirectory: outDir));
            Assert.True(secExtract.IsSuccess);
            Assert.False(File.Exists(validOverlay));
            Assert.True(File.Exists(spoofOverlay));
        }
        finally
        {
            TryDelete(tempRoot);
        }
    }

    [Fact]
    public async Task DatabaseWithUnsupportedCategoryRow_ThrowsInvalidDataExceptionOnLoad()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "mby_pdf_invalid_cat_db_" + Guid.NewGuid().ToString("N"));
        var appData = Path.Combine(tempRoot, "appdata");
        var workDir = Path.Combine(tempRoot, "work");
        Directory.CreateDirectory(workDir);

        try
        {
            var pdfPath = Path.Combine(tempRoot, "sample.pdf");
            await File.WriteAllBytesAsync(pdfPath, OnnxAndPdfIngestionTests.BuildSampleMultiPagePdfBytes());

            await using var sp = BuildProvider(appData);
            using var scope = sp.CreateScope();

            var ingest = scope.ServiceProvider.GetRequiredService<IngestPdfHandler>();
            var res = await ingest.HandleAsync(new IngestPdfCommand(pdfPath, workDir, RetainDatabase: true, Offline: true));
            Assert.True(res.IsSuccess);
            string dbPath = res.Value.DatabasePath!;

            await using (var conn = new SqliteConnection($"Data Source={dbPath}"))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO DocumentFigures (Id, SortIndex, PageNumber, PageFigureIndex, Category, BboxX, BboxY, BboxW, BboxH, Confidence, Source, Label, Caption)
                    VALUES ('Fig_InvalidCat', 98, 1, 98, 'unsupported_cat_xyz', 20, 20, 100, 80, 0.90, 'onnx', 'Bad 1', 'Bad 1');
                    """;
                await cmd.ExecuteNonQueryAsync();
            }

            var repo = scope.ServiceProvider.GetRequiredService<IDocumentWorkspaceRepository>();
            await Assert.ThrowsAsync<InvalidDataException>(() => repo.FindDocumentAsync(res.Value.Id));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TryDelete(tempRoot);
        }
    }

    [Fact]
    public async Task AppSettingsDatabase_StalePdfModelConfigSchema_RecreatesTableWithoutCrashingRuntimeStatus()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "mby_pdf_stale_schema_" + Guid.NewGuid().ToString("N"));
        var appData = Path.Combine(tempRoot, "appdata");
        Directory.CreateDirectory(appData);

        try
        {
            var appSettingsDbPath = Path.Combine(appData, "app_settings.db");
            await using (var conn = new SqliteConnection($"Data Source={appSettingsDbPath};Pooling=False"))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE PdfModelConfig (
                        Id INTEGER PRIMARY KEY,
                        ModelName TEXT NOT NULL,
                        UpdatedAtUtc TEXT NOT NULL
                    );
                    INSERT INTO PdfModelConfig (Id, ModelName, UpdatedAtUtc)
                    VALUES (1, 'legacy', '2026-12-10T00:00:00Z');
                    """;
                await cmd.ExecuteNonQueryAsync();
            }

            await using var sp = BuildProvider(appData);
            using var scope = sp.CreateScope();
            var statusHandler = scope.ServiceProvider.GetRequiredService<GetRuntimeStatusHandler>();
            var res = await statusHandler.HandleAsync(new GetRuntimeStatusQuery());
            Assert.True(res.IsSuccess, res.Error?.Description);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TryDelete(tempRoot);
        }
    }

    private sealed class FixedWorkingDirectoryProvider(string currentDir) : IWorkingDirectoryProvider
    {
        public string GetCurrentDirectory() => currentDir;
        public string NormalizeDirectoryPath(string? explicitPath) =>
            string.IsNullOrWhiteSpace(explicitPath) ? currentDir : Path.GetFullPath(explicitPath.Trim());
        public bool DirectoryExists(string path) => Directory.Exists(path);
        public bool FileExists(string path) => File.Exists(path);
    }

    private static ServiceProvider BuildProvider(string appDataDir)
    {
        var services = new ServiceCollection();
        services.AddApplication();
        services.AddInfrastructure(opts => opts.AppDataDirectory = appDataDir);
        return services.BuildServiceProvider();
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
        }
    }
}

public sealed class RuntimeAndCacheHygieneTests
{
    [Fact]
    public async Task OnnxRuntimeManager_SkipsModelWhenNotRequired_RepairsMissingOrCorrupt_And_SkipsIdenticalForce()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"melomg_hygiene_{Guid.NewGuid():N}");
        try
        {
            var ortPkg = BuildZipArchive(("runtimes/win-x64/native/onnxruntime.dll", BuildFakePeBytes("ORT_MAIN")));
            var modelBytes = TestOnnxModelBuilder.BuildSyntheticOnnxModel(1024, 1024, 17);
            var handler = new CountingMockDownloadHandler(new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["https://test.local/ort-cpu.nupkg"] = ortPkg,
                ["https://test.local/doclayout.onnx"] = modelBytes
            });

            var opts = new PdfInfrastructureOptions
            {
                AppDataDirectory = Path.Combine(tempRoot, "appdata"),
                DefaultRuntimeProvider = "cpu",
                VerifyNativeLoadOnInstall = false,
                AutoInstallRuntime = true,
                CpuRuntimePackageUrl = "https://test.local/ort-cpu.nupkg",
                PretrainedModelDownloadUrl = "https://test.local/doclayout.onnx",
                ExpectedCpuRuntimeSha256 = Sha256Hex(ortPkg),
                ExpectedPretrainedModelSha256 = Sha256Hex(modelBytes),
                HttpMessageHandlerOverride = handler
            };

            var engine = new OnnxProtobufEngine();
            using var sessionHost = new NativeOnnxRuntimeSessionHost();
            var mgr = new OnnxRuntimeManager(opts, engine, sessionHost);

            // 1. requirePretrainedModel: false skips 40 MB model download
            var s1 = await mgr.EnsureReadyForInferenceAsync(allowAutoInstall: true, requirePretrainedModel: false);
            Assert.True(s1.IsInstalled);
            Assert.False(s1.PretrainedModelInstalled);
            Assert.Equal(1, handler.GetCount("https://test.local/ort-cpu.nupkg"));
            Assert.Equal(0, handler.GetCount("https://test.local/doclayout.onnx"));

            // 2. requirePretrainedModel: true auto-downloads missing model without re-downloading DLLs
            var s2 = await mgr.EnsureReadyForInferenceAsync(allowAutoInstall: true, requirePretrainedModel: true);
            Assert.True(s2.IsInstalled);
            Assert.True(s2.PretrainedModelInstalled);
            Assert.Equal(1, handler.GetCount("https://test.local/ort-cpu.nupkg"));
            Assert.Equal(1, handler.GetCount("https://test.local/doclayout.onnx"));

            // 3. Force = true skips re-downloading identical verified model
            var forceRes = await mgr.InstallAsync(new OnnxRuntimeInstallRequest("cpu", IncludeModel: true, Force: true));
            Assert.True(forceRes.IsSuccess);
            Assert.Equal(2, handler.GetCount("https://test.local/ort-cpu.nupkg"));
            Assert.Equal(1, handler.GetCount("https://test.local/doclayout.onnx"));

            // 4. Corrupt pretrained model on disk is detected and repaired
            await File.WriteAllBytesAsync(opts.PretrainedModelPath, [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D]);
            var corruptStatus = await mgr.GetStatusAsync();
            Assert.False(corruptStatus.PretrainedModelInstalled);

            var repaired = await mgr.EnsureReadyForInferenceAsync(allowAutoInstall: true, requirePretrainedModel: true);
            Assert.True(repaired.PretrainedModelInstalled);
            Assert.Equal(2, handler.GetCount("https://test.local/doclayout.onnx"));
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task CacheStore_ClearsCachedDocs_PreservesProjectDocs_And_PrunesStaleRegistry()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"melomg_cache_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var opts = new PdfInfrastructureOptions { AppDataDirectory = Path.Combine(tempRoot, "appdata") };
            var wd = new WorkingDirectoryProvider();
            var settingsDb = new PdfSettingsDatabase(opts);
            var qaStore = new FileSystemQaOverlayStore();
            var repo = new SqliteDocumentWorkspaceRepository(settingsDb, wd, qaStore);
            var cacheStore = new DocumentCacheStore(opts, settingsDb, qaStore);

            string userPdf = Path.Combine(tempRoot, "book.pdf");
            await File.WriteAllTextAsync(userPdf, "%PDF-1.4\n");

            // Standard cached doc in AppData cache/docs/
            string cachedDir = Path.Combine(opts.PdfDocumentCacheDirectory, "Doc_cached1");
            var cachedDoc = PdfDocument.Create(
                "Doc_cached1", "Cached Book", userPdf, userPdf, new string('a', 64), cachedDir,
                OnnxModelProfile.BuiltInModelName, 0.35, DateTimeOffset.UtcNow,
                [new PdfPageInfo(1, 612, 792, 0)], WorkspaceMode.Standard, retainDatabase: true).Value;
            await repo.CreateDocumentAsync(cachedDoc);

            // Project doc in user project folder
            string projectDir = Path.Combine(tempRoot, "project_book");
            string projectPdf = Path.Combine(projectDir, "book.pdf");
            Directory.CreateDirectory(projectDir);
            await File.WriteAllTextAsync(projectPdf, "%PDF-1.4\n");
            var projectDoc = PdfDocument.Create(
                "Doc_proj1", "Project Book", projectPdf, projectPdf, new string('b', 64), projectDir,
                OnnxModelProfile.BuiltInModelName, 0.35, DateTimeOffset.UtcNow,
                [new PdfPageInfo(1, 612, 792, 0)], WorkspaceMode.Project, retainDatabase: true).Value;
            await repo.CreateDocumentAsync(projectDoc);

            var statusHandler = new GetCacheStatusHandler(cacheStore);
            var clearHandler = new ClearCacheHandler(cacheStore);

            var status = (await statusHandler.HandleAsync(new GetCacheStatusQuery())).Value;
            Assert.Equal(1, status.CachedDocumentCount);
            Assert.True(status.TotalBytes > 0);

            var cleared = (await clearHandler.HandleAsync(new ClearCacheCommand(IncludeProjects: false))).Value;
            Assert.True(cleared.RemovedDocuments >= 1);
            Assert.True(cleared.FreedBytes > 0);
            Assert.False(Directory.Exists(cachedDir));
            Assert.True(File.Exists(userPdf));
            Assert.True(File.Exists(Path.Combine(projectDir, "Doc_proj1.db")));
            Assert.True(File.Exists(projectPdf));
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task OnnxRuntimeManager_CancellationDoesNotDeadlockGate_ConcurrentInstallsDownloadOnce_And_ShaCheckedWithoutPinnedFlag()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"melomg_rt_lock_{Guid.NewGuid():N}");
        try
        {
            var ortPkg = BuildZipArchive(("runtimes/win-x64/native/onnxruntime.dll", BuildFakePeBytes("ORT_MAIN")));
            var modelBytes = TestOnnxModelBuilder.BuildSyntheticOnnxModel(1024, 1024, 17);
            var handler = new CountingMockDownloadHandler(new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["https://test.local/ort-cpu.nupkg"] = ortPkg,
                ["https://test.local/doclayout.onnx"] = modelBytes
            });

            var opts = new PdfInfrastructureOptions
            {
                AppDataDirectory = Path.Combine(tempRoot, "appdata"),
                DefaultRuntimeProvider = "cpu",
                VerifyNativeLoadOnInstall = false,
                RequirePinnedSha256 = false,
                CpuRuntimePackageUrl = "https://test.local/ort-cpu.nupkg",
                PretrainedModelDownloadUrl = "https://test.local/doclayout.onnx",
                ExpectedCpuRuntimeSha256 = Sha256Hex(ortPkg),
                ExpectedPretrainedModelSha256 = Sha256Hex(modelBytes),
                HttpMessageHandlerOverride = handler
            };

            var engine = new OnnxProtobufEngine();
            using var sessionHost = new NativeOnnxRuntimeSessionHost();
            var mgr = new OnnxRuntimeManager(opts, engine, sessionHost);

            // 1. Pre-cancelled InstallAsync must not deadlock _gate
            using var preCancelled = new CancellationTokenSource();
            preCancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => mgr.InstallAsync(new OnnxRuntimeInstallRequest("cpu", IncludeModel: true), cancellationToken: preCancelled.Token));

            // 2. Concurrent installs serialize cleanly and only download once
            var tasks = Enumerable.Range(0, 3)
                .Select(_ => mgr.InstallAsync(new OnnxRuntimeInstallRequest("cpu", IncludeModel: true)))
                .ToArray();
            var results = await Task.WhenAll(tasks);
            Assert.All(results, r => Assert.True(r.IsSuccess));
            Assert.Equal(1, handler.GetCount("https://test.local/ort-cpu.nupkg"));
            Assert.Equal(1, handler.GetCount("https://test.local/doclayout.onnx"));
            Assert.Empty(Directory.GetFiles(opts.OnnxRuntimeRootDirectory, ".manifest.*.tmp"));

            // 3. Corrupt model is still detected when RequirePinnedSha256 = false if ExpectedPretrainedModelSha256 is set
            await File.WriteAllBytesAsync(opts.PretrainedModelPath, [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D]);
            var corruptStatus = await mgr.GetStatusAsync();
            Assert.False(corruptStatus.PretrainedModelInstalled);
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void NativeOnnxRuntimeSessionHost_EvictsStaleEntries_And_DefersDisposalWhileLeased()
    {
        using var host = new NativeOnnxRuntimeSessionHost();
        var oldSession = new TrackingDisposable();
        var newSession = new TrackingDisposable();

        var oldEntry = new NativeOnnxRuntimeSessionHost.CachedSessionEntry(
            oldSession, "onnxruntime-cpu", "images", 1024, 1024, null);
        Assert.True(oldEntry.TryAcquireLease());

        host.RegisterAndEvictStaleEntriesLocked(@"C:\models\doclayout.onnx", @"C:\models\doclayout.onnx|cpu|1|1024x1024|", oldEntry);
        Assert.Equal(1, host.CachedSessionCount);

        var newEntry = new NativeOnnxRuntimeSessionHost.CachedSessionEntry(
            newSession, "onnxruntime-cpu", "images", 1024, 1024, null);
        Assert.True(newEntry.TryAcquireLease());

        host.RegisterAndEvictStaleEntriesLocked(@"C:\models\doclayout.onnx", @"C:\models\doclayout.onnx|cpu|2|1024x1024|", newEntry);
        Assert.Equal(1, host.CachedSessionCount);
        Assert.False(oldSession.IsDisposed);

        oldEntry.ReleaseLease();
        Assert.True(oldSession.IsDisposed);

        newEntry.ReleaseLease();
        Assert.False(newSession.IsDisposed);
    }

    [Fact]
    public async Task CacheStore_RespectsTempAgeGuard_PrunesMissingSourcePdf_And_PreservesProjectPdfAndFigures()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"melomg_cache_edge_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        string freshTemp = Path.Combine(Path.GetTempPath(), $"mby_pdf_oneshot_fresh_{Guid.NewGuid():N}");
        string agedTemp = Path.Combine(Path.GetTempPath(), $"mby_pdf_oneshot_aged_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(freshTemp);
            Directory.CreateDirectory(agedTemp);
            await File.WriteAllBytesAsync(Path.Combine(agedTemp, "stale.bin"), [1, 2, 3, 4]);
            Directory.SetLastWriteTimeUtc(agedTemp, DateTime.UtcNow.AddMinutes(-20));

            var opts = new PdfInfrastructureOptions { AppDataDirectory = Path.Combine(tempRoot, "appdata") };
            var wd = new WorkingDirectoryProvider();
            var settingsDb = new PdfSettingsDatabase(opts);
            var qaStore = new FileSystemQaOverlayStore();
            var repo = new SqliteDocumentWorkspaceRepository(settingsDb, wd, qaStore);
            var cacheStore = new DocumentCacheStore(opts, settingsDb, qaStore);

            // Missing source PDF entry
            string missingPdf = Path.Combine(tempRoot, "deleted_book.pdf");
            string staleCacheDir = Path.Combine(opts.PdfDocumentCacheDirectory, "Doc_stale1");
            var staleDoc = PdfDocument.Create(
                "Doc_stale1", "Deleted Book", missingPdf, missingPdf, new string('c', 64), staleCacheDir,
                OnnxModelProfile.BuiltInModelName, 0.35, DateTimeOffset.UtcNow,
                [new PdfPageInfo(1, 612, 792, 0)], WorkspaceMode.Standard, retainDatabase: true,
                sourceCanonicalPath: missingPdf).Value;
            await repo.CreateDocumentAsync(staleDoc);

            // Project doc with PDF + extracted figure
            string projectDir = Path.Combine(tempRoot, "project_keep");
            string projectPdf = Path.Combine(projectDir, "book.pdf");
            string projectFigs = Path.Combine(projectDir, "figures");
            Directory.CreateDirectory(projectFigs);
            var pdfPayload = new byte[4096];
            Array.Fill(pdfPayload, (byte)'P');
            await File.WriteAllBytesAsync(projectPdf, pdfPayload);
            string keptFig = Path.Combine(projectFigs, "fig_1.png");
            await File.WriteAllBytesAsync(keptFig, [1, 2, 3]);

            var projectDoc = PdfDocument.Create(
                "Doc_proj_keep", "Project Keep", projectPdf, projectPdf, new string('d', 64), projectDir,
                OnnxModelProfile.BuiltInModelName, 0.35, DateTimeOffset.UtcNow,
                [new PdfPageInfo(1, 612, 792, 0)], WorkspaceMode.Project, retainDatabase: true,
                sourceCanonicalPath: projectPdf).Value;
            await repo.CreateDocumentAsync(projectDoc);

            var status = await cacheStore.GetCacheStatusAsync();
            Assert.True(status.StaleRegistryCount >= 1);

            var cleared = await cacheStore.ClearCacheAsync(includeProjects: true);
            Assert.True(Directory.Exists(freshTemp));
            Assert.False(Directory.Exists(agedTemp));
            Assert.False(Directory.Exists(staleCacheDir));
            Assert.True(File.Exists(projectPdf));
            Assert.True(File.Exists(keptFig));
            Assert.False(File.Exists(Path.Combine(projectDir, "Doc_proj_keep.db")));
            Assert.True(cleared.FreedBytes < pdfPayload.LongLength + 100000);
        }
        finally
        {
            try { if (Directory.Exists(freshTemp)) Directory.Delete(freshTemp, recursive: true); } catch { }
            try { if (Directory.Exists(agedTemp)) Directory.Delete(agedTemp, recursive: true); } catch { }
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task ExtractFigures_InvalidatesHeuristicDedupAfterModelChange_And_DefaultsNonProjectOutputToCwd()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"melomg_dedup_{Guid.NewGuid():N}");
        var cwdDir = Path.Combine(tempRoot, "cwd");
        var appData = Path.Combine(tempRoot, "appdata");
        Directory.CreateDirectory(cwdDir);
        try
        {
            var pdfPath = Path.Combine(tempRoot, "sample.pdf");
            await File.WriteAllBytesAsync(pdfPath, OnnxAndPdfIngestionTests.BuildSampleMultiPagePdfBytes());

            var services = new ServiceCollection();
            services.AddApplication();
            services.AddInfrastructure(
                configure: o => o.AppDataDirectory = appData,
                configurePdf: pdf => pdf.AutoInstallRuntime = false);
            services.AddSingleton<IWorkingDirectoryProvider>(new FixedWorkingDirectoryProvider(cwdDir));

            await using var sp = services.BuildServiceProvider();
            using var scope = sp.CreateScope();
            var extract = scope.ServiceProvider.GetRequiredService<ExtractFiguresHandler>();
            var setModel = scope.ServiceProvider.GetRequiredService<SetModelHandler>();

            // 1. Initial --retain-db extract under heuristic-fallback writes to cwd (not cache/docs/Doc_*/figures)
            var res1 = await extract.HandleAsync(new ExtractFiguresCommand(
                pdfPath, Selectors: ["all"], RetainDatabase: true, Offline: true));
            Assert.True(res1.IsSuccess, res1.Error?.Description);
            Assert.Equal(cwdDir, res1.Value.OutputDirectory);
            string docId1 = res1.Value.DocumentId;

            // 2. Direct extract by Doc_id without -o also writes to cwd
            var resDirect = await extract.HandleAsync(new ExtractFiguresCommand(docId1, Selectors: ["all"], Offline: true));
            Assert.True(resDirect.IsSuccess, resDirect.Error?.Description);
            Assert.Equal(cwdDir, resDirect.Value.OutputDirectory);

            // 3. Switch active model to a custom ONNX file -> dedup must invalidate heuristic-fallback cache
            var customModelPath = Path.Combine(tempRoot, "custom_layout_imgsz640.onnx");
            await File.WriteAllBytesAsync(customModelPath, TestOnnxModelBuilder.BuildSyntheticOnnxModel(640, 640, 17));
            var setRes = await setModel.HandleAsync(new SetModelCommand(customModelPath));
            Assert.True(setRes.IsSuccess, setRes.Error?.Description);

            var res2 = await extract.HandleAsync(new ExtractFiguresCommand(
                pdfPath, Selectors: ["all"], RetainDatabase: true, Offline: true));
            Assert.True(res2.IsSuccess, res2.Error?.Description);
            Assert.NotEqual(docId1, res2.Value.DocumentId);
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task OnnxRuntimeManager_StalledDownloadFailsFastViaReadStallTimeout_And_SurfacesDiagnosticInStatus()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"melomg_stall_{Guid.NewGuid():N}");
        try
        {
            using var handler = new StallingStreamDownloadHandler();
            var opts = new PdfInfrastructureOptions
            {
                AppDataDirectory = Path.Combine(tempRoot, "appdata"),
                DefaultRuntimeProvider = "cpu",
                VerifyNativeLoadOnInstall = false,
                AutoInstallRuntime = true,
                DownloadReadStallTimeout = TimeSpan.FromMilliseconds(200),
                AutoInstallOverallTimeout = TimeSpan.FromSeconds(15),
                CpuRuntimePackageUrl = "https://test.local/stalled.nupkg",
                HttpMessageHandlerOverride = handler
            };

            var engine = new OnnxProtobufEngine();
            using var sessionHost = new NativeOnnxRuntimeSessionHost();
            var mgr = new OnnxRuntimeManager(opts, engine, sessionHost);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var status = await mgr.EnsureReadyForInferenceAsync(allowAutoInstall: true);
            sw.Stop();

            Assert.False(status.IsInstalled);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"Expected fast stall abort, took {sw.Elapsed.TotalSeconds:F2}s");
            Assert.Contains("stalled", status.DiagnosticMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);

            // Subsequent status lookup in the same process must retain the diagnostic so CLI warnings can report it
            var followUpStatus = await mgr.GetStatusAsync();
            Assert.False(followUpStatus.IsInstalled);
            Assert.Contains("stalled", followUpStatus.DiagnosticMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private sealed class StallingStreamDownloadHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new HangingReadStream())
            };
            resp.Content.Headers.ContentLength = 1024 * 1024;
            return Task.FromResult(resp);
        }
    }

    private sealed class HangingReadStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 1024 * 1024;
        public override long Position { get; set; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class TrackingDisposable : IDisposable
    {
        public bool IsDisposed { get; private set; }
        public void Dispose() => IsDisposed = true;
    }

    private sealed class FixedWorkingDirectoryProvider(string cwd) : IWorkingDirectoryProvider
    {
        public string GetCurrentDirectory() => cwd;
        public string NormalizeDirectoryPath(string? explicitPath) =>
            string.IsNullOrWhiteSpace(explicitPath) ? cwd : Path.GetFullPath(explicitPath.Trim());
        public bool DirectoryExists(string path) => Directory.Exists(path);
        public bool FileExists(string path) => File.Exists(path);
    }

    private sealed class CountingMockDownloadHandler(Dictionary<string, byte[]> payloads) : HttpMessageHandler
    {
        private readonly Dictionary<string, int> _counts = new(StringComparer.OrdinalIgnoreCase);

        public int GetCount(string url) => _counts.GetValueOrDefault(url, 0);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri?.ToString() ?? string.Empty;
            _counts[url] = _counts.GetValueOrDefault(url, 0) + 1;

            if (payloads.TryGetValue(url, out var bytes))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(bytes)
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static byte[] BuildZipArchive(params (string EntryPath, byte[] Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in entries)
            {
                var entry = zip.CreateEntry(path);
                using var s = entry.Open();
                s.Write(content, 0, content.Length);
            }
        }
        return ms.ToArray();
    }

    private static byte[] BuildFakePeBytes(string tag)
    {
        var bytes = new byte[256];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        var tagBytes = Encoding.ASCII.GetBytes(tag);
        Array.Copy(tagBytes, 0, bytes, 64, Math.Min(tagBytes.Length, 128));
        return bytes;
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
