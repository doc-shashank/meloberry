using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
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
    public async Task Phase4_BuildAndReviewThemeGuards_And_LayoutResetInheritance()
    {
        var ws = _fx.SubDir("p4_ws");
        var irPath = Path.Combine(ws, "session.json");
        await File.WriteAllTextAsync(irPath, """
            {
              "schemaVersion": "0.0",
              "title": "Theme Guard Session",
              "components": [{ "id": "a1", "kind": "article", "title": "A", "specs": [{ "id": "t1", "topic": "text", "data": { "text": "Hello." } }] }]
            }
            """);

        // VER-46: invalid theme rejected across build and review build
        foreach (var argv in new[]
        {
            new[] { "build", irPath, "--theme", "neon", "--json" },
            new[] { "review", "build", "--theme", "neon", "--json" }
        })
        {
            var c = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(argv, c, _fx.AppDataDir));
        }

        // VER-18: layout reset preserves Tier-1 article override (verified directly via Application handlers used by Studio)
        using var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir);
        using var scope = sp.CreateScope();
        var setLayout = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Layouts.SetLayoutPropertyHandler>();
        var resetLayout = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Layouts.ResetLayoutProfileHandler>();
        var getLayout = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Layouts.GetLayoutBoundsHandler>();

        Assert.True((await setLayout.HandleAsync(new Meloberry.Application.Layouts.SetLayoutPropertyCommand("article", "blockSpacingPx", "36"))).IsSuccess);
        Assert.True((await setLayout.HandleAsync(new Meloberry.Application.Layouts.SetLayoutPropertyCommand("callout", "blockSpacingPx", "24"))).IsSuccess);
        Assert.True((await resetLayout.HandleAsync(new Meloberry.Application.Layouts.ResetLayoutProfileCommand("callout"))).IsSuccess);
        var calloutBounds = await getLayout.HandleAsync(new Meloberry.Application.Layouts.GetLayoutBoundsQuery("callout"));
        Assert.True(calloutBounds.IsSuccess);
        Assert.Equal("36", calloutBounds.Value.Properties.First(p => p.Property == "blockSpacingPx").CurrentValue);
    }

    [Fact]
    public async Task Phase5_PdfValidation_Offline_And_JsonHygiene()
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

            // Seed a manual figure via Application handler (GUI-only PDF add was removed from CLI)
            string figId;
            using (var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir))
            using (var scope = sp.CreateScope())
            {
                var addFig = scope.ServiceProvider.GetRequiredService<AddManualFigureHandler>();
                var addRes = await addFig.HandleAsync(new AddManualFigureCommand(
                    docId, 1, 70, 490, 240, 180, Category: "diagram", Caption: "Diagram A"));
                Assert.True(addRes.IsSuccess, addRes.Error?.Description);
                figId = addRes.Value.FigureId;
            }

            // VER-11: pdf unpack --json writes 0 bytes to stderr
            var unpackC = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
                ["pdf", "unpack", pdfPath, "--workspace", ws, "--pattern", "single", "--offline", "--json"], unpackC, _fx.AppDataDir));
            Assert.Equal(string.Empty, unpackC.StandardError);

            // VER-20, VER-23, VER-24, VER-87: invalid box/poly/pages/flags/conflicts all fail rc=2
            foreach (var argv in new[]
            {
                new[] { "pdf", "extract", docId, "--workspace", ws, "--obfuscate-labels", "--emit-boxes-json", "--json" },
                new[] { "pdf", "extract", docId, "--workspace", ws, "--emit-boxes-yaml", "--json" },
                new[] { "pdf", "masks", "add", figId, "--box", "10,10,50,50", "--poly", "10,10;60,10;60,60", "--json" },
                new[] { "pdf", "masks", "add", figId, "--poly", "0.1,0.1;0.5,0.1;0.5,0.5", "--json" },
                new[] { "pdf", "masks", "add", figId, "--rect", "10,10,50,50", "--json" },
                new[] { "pdf", "render", docId, "--pages", "1,,2", "--json" },
                new[] { "pdf", "masks", "rm", figId, "1", "--index", "1", "--json" },
                new[] { "pdf", "unpack", pdfPath, "--workspace", ws, "--split-level", "5", "--json" }
            })
            {
                var c = new TestConsole();
                Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(argv, c, _fx.AppDataDir));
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
