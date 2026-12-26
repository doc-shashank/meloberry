using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.TestSupport;
using Xunit;

namespace Meloberry.CliTests;

[Collection("CwdTests")]
public sealed class CliPhase3To5RegressionTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_cli_phase3_5");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task Phase3_MediaValidation_PaginationParity_And_MarkdownPruneProtection()
    {
        var createC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "create", "--subject", "Media", "--topic", "Validation", "--title", "Phase3 Media", "--json"], createC, _fx.AppDataDir));
        var sessionId = JsonDocument.Parse(createC.StandardOutput).RootElement.GetProperty("data").GetProperty("sessionId").GetString()!;

        var filesDir = _fx.SubDir("media_files");
        var img1 = Path.Combine(filesDir, "img1.png");
        var img2 = Path.Combine(filesDir, "img2.png");
        var pdfFile = Path.Combine(filesDir, "sample.pdf");
        var txtFile = Path.Combine(filesDir, "plain.txt");
        await TestAssets.WritePngAsync(img1);
        await TestAssets.WritePngAsync(img2, extraSuffix: [0x01, 0x02]);
        await File.WriteAllBytesAsync(pdfFile, BuildSamplePdfBytes());
        await File.WriteAllTextAsync(txtFile, "plain text");

        // VER-37: invalid --role rejected
        var badRoleC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["media", "upload", img1, "--session", sessionId, "--role", "banana", "--json"], badRoleC, _fx.AppDataDir));
        Assert.Contains("Media.InvalidRole", badRoleC.StandardError);

        // Upload 2 images and 1 PDF
        var upPdfC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["media", "upload", img1, "--session", sessionId, "--role", "asset", "--json"], new TestConsole(), _fx.AppDataDir));
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["media", "upload", img2, "--session", sessionId, "--role", "asset", "--json"], new TestConsole(), _fx.AppDataDir));
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["media", "upload", pdfFile, "--session", sessionId, "--role", "source", "--json"], upPdfC, _fx.AppDataDir));
        var pdfSha = JsonDocument.Parse(upPdfC.StandardOutput).RootElement.GetProperty("data").GetProperty("sha256").GetString()!;

        // VER-69: invalid --kind & missing --session
        var badKindC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["media", "library", "--kind", "bogus", "--json"], badKindC, _fx.AppDataDir));
        var badSessC = new TestConsole();
        Assert.Equal(ExitCodes.NotFound, await CliApplicationRunner.ExecuteAsync(
            ["media", "library", "--session", "Session_NONEXISTENT", "--json"], badSessC, _fx.AppDataDir));

        // VER-41: --limit 1 --verbose still respects --limit and emits returnedCount/truncated
        var libVerbC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["media", "library", "--limit", "1", "--verbose", "--json"], libVerbC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(libVerbC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal(1, data.GetProperty("returnedCount").GetInt32());
            Assert.True(data.GetProperty("truncated").GetBoolean());
            Assert.Equal(1, data.GetProperty("assets").GetArrayLength());
        }

        // VER-67: media optimize <pdfShaPrefix> returns rc=2 Media.NotAnImage (not rc=3)
        var optPdfC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["media", "optimize", pdfSha[..12], "--json"], optPdfC, _fx.AppDataDir));
        Assert.Contains("Media.NotAnImage", optPdfC.StandardError);

        // VER-35: media optimize on .txt returns rc=2
        var optTxtC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["media", "optimize", txtFile, "--json"], optTxtC, _fx.AppDataDir));
        Assert.Contains("Media.InvalidImage", optTxtC.StandardError);
    }

    [Fact]
    public async Task Phase4_DraftCliGuards_BatchNull_Themes_BodyFile_And_LayoutReset()
    {
        var ws = _fx.SubDir("draft_p4_ws");
        var mdFile = Path.Combine(ws, "note.md");
        await File.WriteAllTextAsync(mdFile, "# Note\n\nBody text.");

        // VER-72 & VER-79: empty --workspace, empty --view, and --session + --workspace conflict
        foreach (var argv in new[]
        {
            new[] { "draft", "get", "--workspace", "", "--json" },
            new[] { "draft", "get", "--workspace", ws, "--view", "", "--json" },
            new[] { "draft", "get", "--session", "Session_1", "--workspace", ws, "--json" }
        })
        {
            var c = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(argv, c, _fx.AppDataDir));
        }

        // VER-05: draft batch [null] via stdin returns rc=2 (not rc=1 NRE)
        var nullBatchC = new TestConsole("[null]");
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["draft", "batch", "-", "--workspace", ws, "--json"], nullBatchC, _fx.AppDataDir));
        Assert.Contains("Json.ParseError", nullBatchC.StandardError);

        // VER-44 & VER-45: --body-file rejected on mcq; --data {"text":...} + --body-file rejected on text
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["draft", "comp", "add", "quiz", "--title", "Q", "--workspace", ws, "--json"], new TestConsole(), _fx.AppDataDir));
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["draft", "comp", "add", "article", "--title", "A", "--workspace", ws, "--json"], new TestConsole(), _fx.AppDataDir));

        var badMcqBodyC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["draft", "spec", "add", "q1", "mcq", "--body-file", "note.md", "--workspace", ws, "--json"], badMcqBodyC, _fx.AppDataDir));

        var conflictDataBodyC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["draft", "spec", "add", "a1", "text", "--body-file", "note.md", "--data", "{\"text\":\"inline\"}", "--workspace", ws, "--json"], conflictDataBodyC, _fx.AppDataDir));

        // Allowed: non-body metadata (e.g. callout tone) + --body-file
        var okHybridC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["draft", "spec", "add", "a1", "callout", "--body-file", "note.md", "--data", "{\"tone\":\"clinical\"}", "--workspace", ws, "--json"], okHybridC, _fx.AppDataDir));

        // VER-46 & VER-78: invalid theme, empty export-target/platform, --package-out with webApp, -o + --out-parent
        foreach (var argv in new[]
        {
            new[] { "draft", "finalize", "--workspace", ws, "--theme", "neon", "--json" },
            new[] { "draft", "finalize", "--workspace", ws, "--export-target", "", "--json" },
            new[] { "draft", "finalize", "--workspace", ws, "--target-platform", "", "--json" },
            new[] { "draft", "finalize", "--workspace", ws, "--package-out", Path.Combine(ws, "x.mbypkg"), "--json" },
            new[] { "draft", "finalize", "--workspace", ws, "-o", Path.Combine(ws, "out1"), "--out-parent", ws, "--json" },
            new[] { "review", "build", "--theme", "neon", "--json" }
        })
        {
            var c = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(argv, c, _fx.AppDataDir));
        }

        // VER-18: layout reset preserves Tier-1 article override
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["layout", "set", "article", "blockSpacingPx", "36", "--json"], new TestConsole(), _fx.AppDataDir));
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["layout", "set", "callout", "blockSpacingPx", "24", "--json"], new TestConsole(), _fx.AppDataDir));
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["layout", "reset", "callout", "--json"], new TestConsole(), _fx.AppDataDir));
        var getCalloutC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["layout", "get", "callout", "--json"], getCalloutC, _fx.AppDataDir));
        Assert.Contains("\"currentValue\":\"36\"", getCalloutC.StandardOutput);
    }

    [Fact]
    public async Task Phase5_PdfValidation_Offline_JsonHygiene_CitationResolution_And_BatchAtomicity()
    {
        var prevOffline = Environment.GetEnvironmentVariable("MBY_OFFLINE");
        Environment.SetEnvironmentVariable("MBY_OFFLINE", "1");
        try
        {
            var ws = _fx.SubDir("pdf_p5_ws");
            var pdfPath = Path.Combine(ws, "sample_p5.pdf");
            await File.WriteAllBytesAsync(pdfPath, BuildSamplePdfBytes());
            var badPdf = Path.Combine(ws, "not_a_pdf.pdf");
            await File.WriteAllTextAsync(badPdf, "this is not a pdf");

            // VER-08: missing & non-PDF files fail immediately without triggering downloads; outline accepts --offline
            var missC = new TestConsole();
            Assert.Equal(ExitCodes.NotFound, await CliApplicationRunner.ExecuteAsync(
                ["pdf", "index", Path.Combine(ws, "missing.pdf"), "--workspace", ws, "--json"], missC, _fx.AppDataDir));
            var badPdfC = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
                ["pdf", "outline", badPdf, "--workspace", ws, "--offline", "--json"], badPdfC, _fx.AppDataDir));

            // Index valid PDF
            var idxC = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
                ["pdf", "index", pdfPath, "--workspace", ws, "--offline", "--json"], idxC, _fx.AppDataDir));
            var docId = JsonDocument.Parse(idxC.StandardOutput).RootElement.GetProperty("data").GetProperty("documentId").GetString()!;

            // Add a manual figure so we have a guaranteed Fig_* target
            var addFigC = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
                ["pdf", "add", docId, "--page", "1", "--box", "70,490,240,180", "--category", "diagram", "--caption", "Diagram A", "--json"], addFigC, _fx.AppDataDir));
            var figId = JsonDocument.Parse(addFigC.StandardOutput).RootElement.GetProperty("data").GetProperty("figureId").GetString()!;

            // VER-11: pdf unpack --json writes 0 bytes to stderr
            var unpackC = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
                ["pdf", "unpack", pdfPath, "--workspace", ws, "--pattern", "single", "--offline", "--json"], unpackC, _fx.AppDataDir));
            Assert.Equal(string.Empty, unpackC.StandardError);

            // VER-19: resolve-citation --source-path <indexedPdf> returns existsInIndex: true
            var citeC = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
                ["pdf", "resolve-citation", "--page", "1", "--source-path", pdfPath, "--json"], citeC, _fx.AppDataDir));
            using (var citeDoc = JsonDocument.Parse(citeC.StandardOutput))
            {
                var data = citeDoc.RootElement.GetProperty("data");
                Assert.True(data.GetProperty("existsInIndex").GetBoolean());
                Assert.Equal(docId, data.GetProperty("documentId").GetString());
            }

            // VER-20, VER-23, VER-24, VER-87: invalid region/box/poly/pages/flags/conflicts all fail rc=2
            foreach (var argv in new[]
            {
                new[] { "pdf", "resolve-citation", "--page", "1", "--region", "NaN,0,0.5,0.5", "--json" },
                new[] { "pdf", "resolve-citation", "--page", "1", "--region", "-0.1,0,0.5,0.5", "--json" },
                new[] { "pdf", "resolve-citation", "--page", "1", "--region", "0.8,0,0.5,0.5", "--json" },
                new[] { "pdf", "unpack-draft", docId, "--workspace", ws, "--no-text", "--no-figures", "--no-tables", "--no-equations", "--json" },
                new[] { "pdf", "extract", docId, "--workspace", ws, "--obfuscate-labels", "--emit-boxes-json", "--json" },
                new[] { "pdf", "extract", docId, "--workspace", ws, "--emit-boxes-json", "--emit-boxes-yaml", "--json" },
                new[] { "pdf", "masks", "add", figId, "--rect", "10,10,50,50", "--poly", "10,10;60,10;60,60", "--json" },
                new[] { "pdf", "masks", "add", figId, "--poly", "0.1,0.1;0.5,0.1;0.5,0.5", "--json" },
                new[] { "pdf", "add", docId, "--page", "1", "--box", "0,0,1.1,1.1", "--json" },
                new[] { "pdf", "render", docId, "--pages", "1,,2", "--json" },
                new[] { "pdf", "model", "threshold", "0.4", "--confidence", "0.5", "--json" },
                new[] { "pdf", "masks", "rm", figId, "1", "--index", "1", "--json" },
                new[] { "pdf", "unpack", pdfPath, "--workspace", ws, "--split-level", "5", "--json" }
            })
            {
                var c = new TestConsole();
                Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(argv, c, _fx.AppDataDir));
            }

            // VER-09: pdf batch-apply atomically rolls back item 1's draft mutation and PNG when item 2 fails
            var atomicWs = _fx.SubDir("pdf_atomic_ws");
            var batchJson = JsonSerializer.Serialize(new[]
            {
                new { figureId = figId, specTopic = "image" },
                new { figureId = "Fig_DOES_NOT_EXIST", specTopic = "image" }
            });
            var batchFailC = new TestConsole(batchJson);
            var batchFailExit = await CliApplicationRunner.ExecuteAsync(
                ["pdf", "batch-apply", "-", "--workspace", atomicWs, "--json"], batchFailC, _fx.AppDataDir);
            Assert.NotEqual(ExitCodes.Success, batchFailExit);
            Assert.False(File.Exists(Path.Combine(atomicWs, ".meloberry", "draft.json")), "Failed batch-apply must roll back draft.json.");
            var atomicAssetsDir = Path.Combine(atomicWs, "assets");
            Assert.True(!Directory.Exists(atomicAssetsDir) || Directory.GetFiles(atomicAssetsDir, "*", SearchOption.AllDirectories).Length == 0,
                "Failed batch-apply must roll back extracted PNG files.");

            // VER-22: pdf batch-apply --out-subdir writes extracted image into custom subdirectory
            var customSubWs = _fx.SubDir("pdf_custom_sub_ws");
            var okBatchJson = JsonSerializer.Serialize(new[] { new { figureId = figId, specTopic = "image" } });
            var batchOkC = new TestConsole(okBatchJson);
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
                ["pdf", "batch-apply", "-", "--workspace", customSubWs, "--out-subdir", "assets/custom_figs", "--json"], batchOkC, _fx.AppDataDir));
            using (var doc = JsonDocument.Parse(batchOkC.StandardOutput))
            {
                var imgRel = doc.RootElement.GetProperty("data").GetProperty("applied")[0].GetProperty("imagePath").GetString()!;
                Assert.StartsWith("assets/custom_figs/", imgRel, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("MBY_OFFLINE", prevOffline);
        }
    }

    private static byte[] BuildSamplePdfBytes()
    {
        var rgbPixels = new byte[16 * 16 * 3];
        for (int i = 0; i < rgbPixels.Length; i += 3)
        {
            rgbPixels[i] = 45;
            rgbPixels[i + 1] = 120;
            rgbPixels[i + 2] = 220;
        }

        byte[] compressedImg;
        using (var ms = new MemoryStream())
        {
            using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                z.Write(rgbPixels, 0, rgbPixels.Length);
            compressedImg = ms.ToArray();
        }

        string p1Content =
            "BT /F1 18 Tf 72 720 Td (Chapter 1: System Architecture) Tj ET\n" +
            "BT /F1 11 Tf 72 695 Td (This chapter introduces the core pipeline components.) Tj ET\n" +
            "q 220 0 0 160 80 500 cm /Im1 Do Q\n" +
            "BT /F1 11 Tf 82 478 Td (Fig. 2.1: Sample Architecture) Tj ET\n";

        using var pdf = new MemoryStream();
        void WriteAscii(string s)
        {
            var b = Encoding.Latin1.GetBytes(s);
            pdf.Write(b, 0, b.Length);
        }

        WriteAscii("%PDF-1.4\n");
        var offsets = new List<long>();
        void BeginObj(int id)
        {
            offsets.Add(pdf.Position);
            WriteAscii($"{id} 0 obj\n");
        }

        BeginObj(1); WriteAscii("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        BeginObj(2); WriteAscii("<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 612 792] >>\nendobj\n");
        BeginObj(3); WriteAscii("<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 4 0 R >> /XObject << /Im1 6 0 R >> >> /Contents 5 0 R >>\nendobj\n");
        BeginObj(4); WriteAscii("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");
        BeginObj(5); WriteAscii($"<< /Length {Encoding.Latin1.GetByteCount(p1Content)} >>\nstream\n{p1Content}endstream\nendobj\n");
        BeginObj(6); WriteAscii($"<< /Type /XObject /Subtype /Image /Width 16 /Height 16 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {compressedImg.Length} >>\nstream\n");
        pdf.Write(compressedImg, 0, compressedImg.Length);
        WriteAscii("\nendstream\nendobj\n");

        long xrefOffset = pdf.Position;
        WriteAscii($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var off in offsets) WriteAscii($"{off:D10} 00000 n \n");
        WriteAscii($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n");
        return pdf.ToArray();
    }
}
