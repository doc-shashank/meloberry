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

        using var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir);
        using var scope = sp.CreateScope();
        var upload = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Orchestration.UploadSessionAssetHandler>();
        var library = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Media.GetMediaLibraryHandler>();
        var optimize = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Media.OptimizeMediaImageHandler>();

        // VER-37: invalid role rejected
        var badRoleRes = await upload.HandleAsync(new Meloberry.Application.Orchestration.UploadSessionAssetCommand(sessionId, img1, Role: "banana"));
        Assert.False(badRoleRes.IsSuccess);
        Assert.Contains("Media.InvalidRole", badRoleRes.Error!.Code);

        // Upload 2 images and 1 PDF
        Assert.True((await upload.HandleAsync(new Meloberry.Application.Orchestration.UploadSessionAssetCommand(sessionId, img1, Role: "asset"))).IsSuccess);
        Assert.True((await upload.HandleAsync(new Meloberry.Application.Orchestration.UploadSessionAssetCommand(sessionId, img2, Role: "asset"))).IsSuccess);
        var upPdfRes = await upload.HandleAsync(new Meloberry.Application.Orchestration.UploadSessionAssetCommand(sessionId, pdfFile, Role: "source"));
        Assert.True(upPdfRes.IsSuccess, upPdfRes.Error?.Description);
        var pdfSha = upPdfRes.Value.Sha256;

        // Media library filtering by MediaKind & SessionId
        var imgLib = await library.HandleAsync(new Meloberry.Application.Media.GetMediaLibraryQuery(MediaKind: "image"));
        Assert.Equal(2, imgLib.Assets.Count);
        var missingLib = await library.HandleAsync(new Meloberry.Application.Media.GetMediaLibraryQuery(SessionId: "Session_NONEXISTENT"));
        Assert.Empty(missingLib.Assets);
        var sessionLib = await library.HandleAsync(new Meloberry.Application.Media.GetMediaLibraryQuery(SessionId: sessionId));
        Assert.Equal(3, sessionLib.Assets.Count);

        // VER-67: optimize PDF returns Media.NotAnImage
        var optPdfRes = await optimize.HandleAsync(new Meloberry.Application.Media.OptimizeMediaImageCommand(Sha256: pdfSha[..12]));
        Assert.False(optPdfRes.IsSuccess);
        Assert.Contains("Media.NotAnImage", optPdfRes.Error!.Code);

        // VER-35: optimize .txt returns Media.InvalidImage
        var optTxtRes = await optimize.HandleAsync(new Meloberry.Application.Media.OptimizeMediaImageCommand(FilePath: txtFile));
        Assert.False(optTxtRes.IsSuccess);
        Assert.Contains("Media.InvalidImage", optTxtRes.Error!.Code);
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
                ["pdf", "extract", Path.Combine(ws, "missing.pdf"), "--workspace", ws, "--offline", "--json"], missC, _fx.AppDataDir));
            var badPdfC = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
                ["pdf", "outline", badPdf, "--workspace", ws, "--offline", "--json"], badPdfC, _fx.AppDataDir));

            // Index valid PDF via Application handler (pdf index moved to Studio)
            string docId;
            using (var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir))
            using (var scope = sp.CreateScope())
            {
                var ingest = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Media.IngestPdfWithCacheHandler>();
                var idxRes = await ingest.HandleAsync(new Meloberry.Application.Media.IngestPdfWithCacheCommand(pdfPath, ws, Offline: true));
                Assert.True(idxRes.IsSuccess, idxRes.Error?.Description);
                docId = idxRes.Value.Summary.DocumentId;
            }

            // VER-11: pdf unpack --json writes 0 bytes to stderr
            var unpackC = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
                ["pdf", "unpack", pdfPath, "--workspace", ws, "--pattern", "single", "--offline", "--json"], unpackC, _fx.AppDataDir));
            Assert.Equal(string.Empty, unpackC.StandardError);

            // VER-20, VER-23, VER-24, VER-87: invalid pages/flags/conflicts fail rc=2
            foreach (var argv in new[]
            {
                new[] { "pdf", "extract", docId, "--workspace", ws, "--obfuscate-labels", "--emit-boxes-json", "--json" },
                new[] { "pdf", "extract", docId, "--workspace", ws, "--emit-boxes-yaml", "--json" },
                new[] { "pdf", "render", docId, "--pages", "1,,2", "--json" },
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
