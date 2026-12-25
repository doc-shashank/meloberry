using System.Text.Json;
using Meloberry.Application.AgentBridge;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Media;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.Kernel;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Meloberry.CliTests;

[Collection("CwdTests")]
public sealed class CliPdfUnpackAndCompactJsonTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_cli_unpack_compact");

    public void Dispose() => _fx.Dispose();

    private ServiceProvider BuildProviderWithFakePdf(FakePdfExtractionPort fakePdf) =>
        _fx.CreateProvider("appdata_fake_pdf", services =>
        {
            services.AddCli();
            services.Replace(ServiceDescriptor.Singleton<IPdfFigureExtractionPort>(fakePdf));
        });

    [Fact]
    public async Task PdfUnpack_SectionsPagesSingleAndOptions_ArrangeTextAndFiguresWithCompactManifest()
    {
        var ws = _fx.SubDir("unpack_ws");
        var pdfPath = Path.Combine(ws, "Hemostasis Chapter.pdf");
        await File.WriteAllTextAsync(pdfPath, "%PDF-1.4 fake");

        var fakePdf = new FakePdfExtractionPort(pdfPath);
        using var sp = BuildProviderWithFakePdf(fakePdf);

        // 1. Default --pattern sections
        var secC = new TestConsole();
        var secExit = await CliApplicationRunner.ExecuteWithProviderAsync(
            ["pdf", "unpack", pdfPath, "--workspace", ws, "--json"], secC, sp);
        Assert.True(secExit == ExitCodes.Success, $"unpack sections failed: {secC.StandardOutput}\n{secC.StandardError}");

        using (var doc = JsonDocument.Parse(secC.StandardOutput))
        {
            Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal("sections", data.GetProperty("pattern").GetString());
            Assert.Equal(2, data.GetProperty("sectionCount").GetInt32());
            Assert.Equal(2, data.GetProperty("figureCount").GetInt32());

            var manifestRel = data.GetProperty("manifestPath").GetString()!;
            var indexRel = data.GetProperty("indexPath").GetString()!;
            Assert.True(File.Exists(Path.Combine(ws, manifestRel.Replace('/', Path.DirectorySeparatorChar))));
            Assert.True(File.Exists(Path.Combine(ws, indexRel.Replace('/', Path.DirectorySeparatorChar))));

            var sections = data.GetProperty("sections").EnumerateArray().ToList();
            Assert.Equal("Primary Hemostasis", sections[0].GetProperty("title").GetString());
            Assert.Equal(1, sections[0].GetProperty("pageStart").GetInt32());
            Assert.Equal(2, sections[0].GetProperty("pageEnd").GetInt32());
            Assert.Equal(1, sections[0].GetProperty("figures").GetArrayLength());

            var fig1 = sections[0].GetProperty("figures")[0];
            Assert.Equal("Platelet fibrin plug", fig1.GetProperty("caption").GetString());
            Assert.True(fig1.GetProperty("needsReview").GetBoolean());
            var fig1ImgRel = fig1.GetProperty("imagePath").GetString()!;
            Assert.True(File.Exists(Path.Combine(ws, fig1ImgRel.Replace('/', Path.DirectorySeparatorChar))));

            var sec0Path = Path.Combine(ws, sections[0].GetProperty("filePath").GetString()!.Replace('/', Path.DirectorySeparatorChar));
            var sec0Md = await File.ReadAllTextAsync(sec0Path);
            Assert.Contains("# Primary Hemostasis", sec0Md);
            Assert.Contains("## Figures", sec0Md);
            Assert.Contains(fig1ImgRel, sec0Md);

            Assert.Equal("Secondary Coagulation", sections[1].GetProperty("title").GetString());
            Assert.Equal(3, sections[1].GetProperty("pageStart").GetInt32());
            Assert.Equal(1, sections[1].GetProperty("figures").GetArrayLength());

            // Live Studio sync event emitted for extracted figures
            Assert.True(File.Exists(Path.Combine(ws, ".meloberry", "events.jsonl")));
        }

        // 2. --pattern pages --pages 2 --no-figures --quiet
        var pageC = new TestConsole();
        var pageExit = await CliApplicationRunner.ExecuteWithProviderAsync(
            ["pdf", "unpack", pdfPath, "--workspace", ws, "--pattern", "pages", "--pages", "2", "--no-figures", "--out-subdir", ".meloberry/sources/p2_only", "--quiet", "--json"],
            pageC, sp);
        Assert.True(pageExit == ExitCodes.Success, $"unpack pages failed: {pageC.StandardOutput}\n{pageC.StandardError}");
        using (var doc = JsonDocument.Parse(pageC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal("pages", data.GetProperty("pattern").GetString());
            Assert.Equal(1, data.GetProperty("sectionCount").GetInt32());
            Assert.Equal(0, data.GetProperty("figureCount").GetInt32());
            Assert.False(data.TryGetProperty("sections", out _), "Expected --quiet to omit sections array from stdout JSON.");
        }
        Assert.True(File.Exists(Path.Combine(ws, ".meloberry", "sources", "p2_only", "pages", "page_002.md")));

        // 3. --pattern single
        var singleC = new TestConsole();
        var singleExit = await CliApplicationRunner.ExecuteWithProviderAsync(
            ["pdf", "unpack", pdfPath, "--workspace", ws, "--pattern", "single", "--no-figures", "--out-subdir", ".meloberry/sources/single_doc", "--json"],
            singleC, sp);
        Assert.Equal(ExitCodes.Success, singleExit);
        Assert.True(File.Exists(Path.Combine(ws, ".meloberry", "sources", "single_doc", "document.md")));
    }

    [Fact]
    public async Task PdfTextAndExtract_AvoidRedundantBlobs_AndSupportHeadingsOnlyOutFileAndBoxesJson()
    {
        var ws = _fx.SubDir("pdf_text_extract_ws");
        var pdfPath = Path.Combine(ws, "ch1.pdf");
        await File.WriteAllTextAsync(pdfPath, "%PDF-1.4 fake");

        var fakePdf = new FakePdfExtractionPort(pdfPath);
        using var sp = BuildProviderWithFakePdf(fakePdf);

        // 1. Default pdf text --json emits markdown only (no duplicate blocks)
        var mdC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteWithProviderAsync(
            ["pdf", "text", pdfPath, "--workspace", ws, "--json"], mdC, sp));
        using (var doc = JsonDocument.Parse(mdC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal("markdown", data.GetProperty("format").GetString());
            Assert.True(data.TryGetProperty("markdown", out _));
            Assert.False(data.TryGetProperty("blocks", out _));
        }

        // 2. pdf text --format json emits blocks only (no duplicate markdown)
        var blocksC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteWithProviderAsync(
            ["pdf", "text", pdfPath, "--format", "json", "--workspace", ws, "--json"], blocksC, sp));
        using (var doc = JsonDocument.Parse(blocksC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal("json", data.GetProperty("format").GetString());
            Assert.False(data.TryGetProperty("markdown", out _));
            Assert.True(data.TryGetProperty("blocks", out var b) && b.GetArrayLength() > 0);
        }

        // 3. pdf text --headings-only returns compact TOC
        var tocC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteWithProviderAsync(
            ["pdf", "text", pdfPath, "--headings-only", "--workspace", ws, "--json"], tocC, sp));
        using (var doc = JsonDocument.Parse(tocC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal("headings", data.GetProperty("format").GetString());
            Assert.Equal(2, data.GetProperty("headingCount").GetInt32());
            Assert.Equal("Primary Hemostasis", data.GetProperty("headings")[0].GetProperty("text").GetString());
        }

        // 4. pdf text -o writes file and returns metadata without inline markdown/blocks
        var textOut = Path.Combine(ws, "extracted_text.md");
        var outC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteWithProviderAsync(
            ["pdf", "text", pdfPath, "-o", textOut, "--workspace", ws, "--json"], outC, sp));
        Assert.True(File.Exists(textOut));
        using (var doc = JsonDocument.Parse(outC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal(Path.GetFullPath(textOut), data.GetProperty("outputPath").GetString());
            Assert.False(data.TryGetProperty("markdown", out _));
            Assert.False(data.TryGetProperty("blocks", out _));
        }

        // 5. pdf extract --emit-boxes-json --for diagram-explore emits structured boxes + note stubs without duplicate changedAssets/masks
        var extC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteWithProviderAsync(
            ["pdf", "extract", pdfPath, "1.1", "--workspace", ws, "--emit-boxes-json", "--for", "diagram-explore", "--json"], extC, sp));
        using (var doc = JsonDocument.Parse(extC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.False(data.TryGetProperty("changedAssets", out _), "changedAssets should be omitted unless --verbose.");
            var art = data.GetProperty("artifacts")[0];
            Assert.False(art.TryGetProperty("masks", out _), "raw masks should be omitted when --emit-boxes-json is active unless --verbose.");
            var box0 = art.GetProperty("boxes")[0];
            Assert.Equal("GpIb", box0.GetProperty("label").GetString());
            Assert.Equal(4, box0.GetProperty("rect").GetArrayLength());
            Assert.Contains("Describe GpIb", box0.GetProperty("note").GetString());
        }
    }

    [Fact]
    public async Task CompactJsonOutputs_TrimBloatByDefault_AndExpandOnVerbose()
    {
        var ws = _fx.SubDir("compact_ws");
        Directory.CreateDirectory(Path.Combine(ws, "content"));
        Directory.CreateDirectory(Path.Combine(ws, "assets"));
        await File.WriteAllTextAsync(Path.Combine(ws, "content", "intro.md"), "## Intro\n\nBody.");

        // 1. draft comp/spec mutations return compact summary by default, full draft on --verbose
        var addCompC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["draft", "comp", "add", "quiz", "--title", "Drill", "--workspace", ws, "--json"], addCompC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(addCompC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal("add-comp", data.GetProperty("op").GetString());
            Assert.False(data.TryGetProperty("draft", out _), "Mutation should omit full draft by default.");
        }

        var addSpecVerboseC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["draft", "spec", "add", "q1", "mcq", "--data", """{"text":"Q1?","options":[{"text":"Yes","isCorrect":true},{"text":"No","isCorrect":false}]}""", "--workspace", ws, "--verbose", "--json"],
            addSpecVerboseC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(addSpecVerboseC.StandardOutput))
        {
            Assert.True(doc.RootElement.GetProperty("data").TryGetProperty("draft", out _));
        }

        // 2. draft get defaults to --view outline (omits inline data blob); --view full includes it
        var getOutlineC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["draft", "get", "--workspace", ws, "--json"], getOutlineC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(getOutlineC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal("outline", data.GetProperty("view").GetString());
            var spec0 = data.GetProperty("draft").GetProperty("components")[0].GetProperty("specs")[0];
            Assert.True(spec0.GetProperty("hasData").GetBoolean());
            Assert.False(spec0.TryGetProperty("content", out _));
        }

        var getFullC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["draft", "get", "--view", "full", "--workspace", ws, "--json"], getFullC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(getFullC.StandardOutput))
        {
            var item0 = doc.RootElement.GetProperty("data").GetProperty("draft").GetProperty("components")[0].GetProperty("orderedItems")[0];
            Assert.Equal("Q1?", item0.GetProperty("content").GetProperty("data").GetProperty("text").GetString());
        }

        // 3. draft sync returns compact summary by default, full draft on --verbose
        var sessionPath = Path.Combine(ws, "session.json");
        await File.WriteAllTextAsync(sessionPath, """
            {
              "schemaVersion": "0.0",
              "title": "Compact Test",
              "components": [
                { "kind": "article", "id": "art_1", "title": "Art", "specs": [{ "id": "s1", "topic": "text", "bodyFile": "content/intro.md" }] },
                { "kind": "quiz", "id": "quiz_1", "title": "Quiz", "specs": [{ "id": "m1", "topic": "mcq", "data": { "text": "Q?", "options": [{ "text": "A", "isCorrect": true }, { "text": "B", "isCorrect": false }] } }] }
              ]
            }
            """);

        var syncC = new TestConsole();
        var syncExit = await CliApplicationRunner.ExecuteAsync(
            ["draft", "sync", sessionPath, "--dry-run", "--workspace", ws, "--json"], syncC, _fx.AppDataDir);
        Assert.True(syncExit == ExitCodes.Success, $"draft sync --dry-run failed: {syncC.StandardOutput}\n{syncC.StandardError}");
        using (var doc = JsonDocument.Parse(syncC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.True(data.GetProperty("dryRun").GetBoolean());
            Assert.Equal(2, data.GetProperty("componentCount").GetInt32());
            Assert.False(data.TryGetProperty("draft", out _));
        }

        var syncVerboseC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["draft", "sync", sessionPath, "--dry-run", "--workspace", ws, "--verbose", "--json"], syncVerboseC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(syncVerboseC.StandardOutput))
        {
            Assert.True(doc.RootElement.GetProperty("data").TryGetProperty("draft", out _));
        }

        // 4. check --readiness omits ready components by default; --verbose includes all
        var checkDefaultC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["check", "--readiness", "--workspace", ws, "--json"], checkDefaultC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(checkDefaultC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.True(data.GetProperty("isReady").GetBoolean());
            Assert.Equal(0, data.GetProperty("components").GetArrayLength());
        }

        var checkVerboseC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["check", "--readiness", "--workspace", ws, "--verbose", "--json"], checkVerboseC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(checkVerboseC.StandardOutput))
        {
            Assert.Equal(1, doc.RootElement.GetProperty("data").GetProperty("components").GetArrayLength());
        }

        // 5. preset list returns compact summary; preset show returns full components
        var presetListC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["preset", "list", "--json"], presetListC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(presetListC.StandardOutput))
        {
            var first = doc.RootElement.GetProperty("data").GetProperty("presets")[0];
            Assert.True(first.TryGetProperty("componentCount", out _));
            Assert.False(first.TryGetProperty("components", out _));
        }

        var presetShowC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["preset", "show", "session-standard-study", "--json"], presetShowC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(presetShowC.StandardOutput))
        {
            Assert.True(doc.RootElement.GetProperty("data").GetProperty("components").GetArrayLength() >= 2);
        }

        // 6. bare spec returns compact index; spec mcq returns full schema
        var bareSpecC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["spec", "--json"], bareSpecC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(bareSpecC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal("index", data.GetProperty("mode").GetString());
            Assert.True(data.GetProperty("topics").GetArrayLength() >= 19);
            Assert.False(data.TryGetProperty("schemas", out _));
        }

        // 7. bare layout get returns only non-default overrides
        var bareLayout0 = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["layout", "get", "--json"], bareLayout0, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(bareLayout0.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal("overrides", data.GetProperty("mode").GetString());
            Assert.Equal(0, data.GetProperty("overrideCount").GetInt32());
        }

        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["layout", "set", "global", "themeMode", "dark", "--json"], new TestConsole(), _fx.AppDataDir));
        var bareLayout1 = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["layout", "get", "--json"], bareLayout1, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(bareLayout1.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal(1, data.GetProperty("overrideCount").GetInt32());
            Assert.Equal("themeMode", data.GetProperty("properties")[0].GetProperty("property").GetString());
        }

        // 8. review status --quiet omits dueCards in JSON
        var reviewQuietC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["review", "status", "--quiet", "--json"], reviewQuietC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(reviewQuietC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal(0, data.GetProperty("dueCount").GetInt32());
            Assert.False(data.TryGetProperty("dueCards", out _));
        }
    }

    [Fact]
    public void AgentsMd_IncludesUnpackLintGateAndSecondaryToolsWithoutDuplicatingWorkflow()
    {
        var live = AgentsMdRenderer.BuildLiveCliWorkflowSection(pdfRuntimeReady: true);
        var md = AgentsMdRenderer.Render(new AgentsMdRenderInput("mby", "0.4.0", ".", [live]), ContentSpecRegistry.Default);

        Assert.Contains("mby check --lint", md);
        Assert.Contains("mby pdf unpack", md);
        Assert.Contains("mby pdf text", md);
        Assert.Contains("--emit-boxes-json", md);
        Assert.Contains("Secondary CLI Tools", md);
        Assert.Contains("mby layout get", md);
        Assert.Contains("mby review status", md);

        // Section 5 should not duplicate the canonical draft sync workflow from Section 3
        int firstSync = md.IndexOf("mby draft sync ./session.json --dry-run", StringComparison.Ordinal);
        int lastSync = md.LastIndexOf("mby draft sync ./session.json --dry-run", StringComparison.Ordinal);
        Assert.True(firstSync > 0 && firstSync == lastSync, "Expected draft sync --dry-run to appear once (no Section 3/5 duplication).");
    }

    [Fact]
    public async Task SessionMediaCli_LibraryAssetsHygieneAndOptimize_WorkEndToEnd()
    {
        // 1. Create two sessions and upload the same PNG to verify deduplication reporting in 'session library'
        var c1 = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["session", "create", "--title", "Lib A", "--json"], c1, _fx.AppDataDir));
        string s1Id;
        string s1Dir;
        using (var doc = JsonDocument.Parse(c1.StandardOutput))
        {
            var d = doc.RootElement.GetProperty("data");
            s1Id = d.GetProperty("sessionId").GetString()!;
            s1Dir = d.GetProperty("storageDirectory").GetString()!;
        }

        var c2 = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["session", "create", "--title", "Lib B", "--json"], c2, _fx.AppDataDir));
        string s2Id;
        using (var doc = JsonDocument.Parse(c2.StandardOutput))
            s2Id = doc.RootElement.GetProperty("data").GetProperty("sessionId").GetString()!;

        var imgPath = Path.Combine(_fx.SubDir("cli_media_src"), "diagram.png");
        await TestAssets.WritePngAsync(imgPath);

        var up1 = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["media", "upload", imgPath, "--session", s1Id, "--json"], up1, _fx.AppDataDir));
        var up2 = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["media", "upload", imgPath, "--session", s2Id, "--json"], up2, _fx.AppDataDir));

        var libC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["media", "library", "--kind", "image", "--json"], libC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(libC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal(1, data.GetProperty("uniqueAssetCount").GetInt32());
            Assert.Equal(2, data.GetProperty("totalReferenceCount").GetInt32());
            Assert.True(data.GetProperty("savedBytes").GetInt64() > 0);
            Assert.True(data.GetProperty("assets")[0].TryGetProperty("sha256Prefix", out _));
        }

        // 2. Scan all assets vs --unused, then prune unused session assets
        var allAssetsC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["media", "assets", s1Id, "--json"], allAssetsC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(allAssetsC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal("all", data.GetProperty("mode").GetString());
            Assert.True(data.GetProperty("assets").GetArrayLength() >= 1);
        }

        var scanC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["media", "assets", s1Id, "--unused", "--json"], scanC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(scanC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal("unused", data.GetProperty("mode").GetString());
            Assert.True(data.GetProperty("unusedAssetCount").GetInt32() >= 1);
        }

        var pruneC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["media", "assets", s1Id, "--prune", "--json"], pruneC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(pruneC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.True(data.GetProperty("removedFileCount").GetInt32() >= 1);
        }
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(s1Dir, "assets")));

        // 3. Optimize a standalone PNG down to max 256px
        var optTarget = Path.Combine(_fx.SubDir("cli_opt_src"), "big.png");
        await TestAssets.WritePngAsync(optTarget);
        var optC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["media", "optimize", optTarget, "--max-dim", "256", "--json"], optC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(optC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.True(data.GetProperty("wasModified").GetBoolean());
            Assert.Equal(256, data.GetProperty("optimizedWidth").GetInt32());
        }
    }

    private sealed class FakePdfExtractionPort(string pdfPath) : IPdfFigureExtractionPort
    {
        public bool IsAvailable => true;

        public Task<Result<PdfRuntimeStatusDto>> GetRuntimeStatusAsync(CancellationToken ct = default) =>
            Task.FromResult(Result<PdfRuntimeStatusDto>.Success(new PdfRuntimeStatusDto(
                IsInstalled: true,
                InstalledProvider: "cpu",
                ActiveInferenceEngine: "onnx-cpu",
                InstalledVersion: "1.0.0",
                RuntimeDirectory: Path.GetTempPath(),
                ActiveModelName: "doclayout_yolo",
                ActiveModelPath: "model.onnx",
                PretrainedModelInstalled: true,
                PretrainedModelPath: "model.onnx",
                TotalInstalledBytes: 1024)));

        public Task<Result<PdfRuntimeStatusDto>> EnsureRuntimeAsync(string provider, bool includeModel, Action<string>? onProgress, CancellationToken ct = default) =>
            GetRuntimeStatusAsync(ct);

        public Task<Result<PdfDocumentSummaryDto>> IngestPdfAsync(
            string path,
            string workspaceDirectory,
            double? confidenceOverride = null,
            bool refresh = false,
            Action<PdfProgressDto>? onProgress = null,
            CancellationToken ct = default)
        {
            var figs = new List<PdfDocumentFigureOutlineDto>
            {
                new(1, "Fig_20261224_000001_001", "1.1", 2, "diagram", "Figure 1.1", "Platelet \uFB01brin plug"),
                new(2, "Fig_20261224_000001_002", "1.2", 3, "figure", "Figure 1.2", "Intrinsic pathway")
            };

            return Task.FromResult(Result<PdfDocumentSummaryDto>.Success(new PdfDocumentSummaryDto(
                DocumentId: "Doc_20261224_000001_001",
                Title: "Hemostasis Chapter",
                WorkspaceDirectory: workspaceDirectory,
                StoredPdfPath: pdfPath,
                PageCount: 3,
                FigureCount: figs.Count,
                ModelName: "doclayout_yolo",
                ConfidenceThreshold: 0.25,
                InferenceEngine: "onnx-cpu",
                Figures: figs)));
        }

        public async Task<Result<IReadOnlyList<PdfExtractedFigureDto>>> ExtractFiguresAsync(
            PdfExtractRequest request,
            Action<PdfProgressDto>? onProgress = null,
            CancellationToken ct = default)
        {
            var outDir = request.OutputDirectory ?? Path.GetTempPath();
            Directory.CreateDirectory(outDir);

            var all = new List<(string Id, string Num, int Page, string Label, string Caption, string FileName)>
            {
                ("Fig_20261224_000001_001", "1.1", 2, "Figure 1.1", "Platelet \uFB01brin plug", "fig_1_1.png"),
                ("Fig_20261224_000001_002", "1.2", 3, "Figure 1.2", "Intrinsic pathway", "fig_1_2.png")
            };

            var selected = request.Selectors is { Count: > 0 } && !request.Selectors.Contains("all", StringComparer.OrdinalIgnoreCase)
                ? all.Where(a => request.Selectors.Any(s =>
                    s.Equals(a.Id, StringComparison.OrdinalIgnoreCase) ||
                    s.Equals(a.Num, StringComparison.OrdinalIgnoreCase) ||
                    s.Equals(a.Label, StringComparison.OrdinalIgnoreCase))).ToList()
                : all;

            var results = new List<PdfExtractedFigureDto>();
            foreach (var item in selected)
            {
                var imgPath = Path.Combine(outDir, item.FileName);
                await TestAssets.WritePngAsync(imgPath);

                var masks = new List<NormalizedMaskBoxDto>
                {
                    new(0, 0.1, 0.2, 0.25, 0.08, "GpIb", "solid")
                };

                if (request.IncludeMetadata)
                {
                    var metaPath = Path.ChangeExtension(imgPath, ".meta.json");
                    await File.WriteAllTextAsync(metaPath, """{"boxes":[{"label":"GpIb","rect":[0.1,0.2,0.25,0.08]}]}""", ct);
                }

                results.Add(new PdfExtractedFigureDto(
                    FigureId: item.Id,
                    PageNumber: item.Page,
                    ImagePath: imgPath,
                    PixelWidth: 800,
                    PixelHeight: 600,
                    Caption: item.Caption,
                    Label: item.Label,
                    FigureNumber: item.Num,
                    Masks: masks));
            }

            return Result<IReadOnlyList<PdfExtractedFigureDto>>.Success(results);
        }

        public Task<Result<IReadOnlyList<NormalizedMaskBoxDto>>> AutoMaskFigureAsync(string figureId, int paddingPx = 6, CancellationToken ct = default) =>
            Task.FromResult(Result<IReadOnlyList<NormalizedMaskBoxDto>>.Success([new(0, 0.1, 0.2, 0.25, 0.08, "GpIb", "solid")]));

        public Task<Result<PdfExtractedTextDto>> ExtractTextAsync(
            string target,
            string? pages = null,
            string format = "markdown",
            bool includeCaptions = false,
            string? headingQuery = null,
            int? headingLevel = null,
            bool includeTables = true,
            CancellationToken ct = default)
        {
            var blocks = new List<PdfTextBlockDto>
            {
                new(0, 1, "heading", 1, "Primary Hemostasis", 18, true, false),
                new(1, 1, "paragraph", null, "Endothelial injury exposes subendothelial collagen.", 11, false, false),
                new(2, 2, "paragraph", null, "Platelets adhere via GpIb and von Willebrand factor.", 11, false, false),
                new(3, 3, "heading", 1, "Secondary Coagulation", 18, true, false),
                new(4, 3, "paragraph", null, "Thrombin converts fibrinogen into cross-linked fibrin.", 11, false, false)
            };

            const string md = "# Primary Hemostasis\n\nEndothelial injury exposes subendothelial collagen.\n\nPlatelets adhere via GpIb and von Willebrand factor.\n\n# Secondary Coagulation\n\nThrombin converts fibrinogen into cross-linked fibrin.\n";

            return Task.FromResult(Result<PdfExtractedTextDto>.Success(new PdfExtractedTextDto(
                DocumentId: "Doc_20261224_000001_001",
                SourcePdfPath: pdfPath,
                PageCount: 3,
                Format: format,
                BlockCount: blocks.Count,
                HeadingCount: 2,
                ParagraphCount: 3,
                FromCache: false,
                Markdown: md,
                Blocks: blocks)));
        }
    }
}
