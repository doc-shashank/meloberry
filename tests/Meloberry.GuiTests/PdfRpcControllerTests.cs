using System.Text;
using Meloberry.GuiTests.Support;
using Xunit;

namespace Meloberry.GuiTests;

public sealed class PdfRpcControllerTests
{
    private static byte[] BuildSinglePagePdfBytes()
    {
        var content = Encoding.Latin1.GetBytes("BT /F1 16 Tf 72 720 Td (Figure 1.1 Cardiac Cycle) Tj ET\n");
        using var ms = new MemoryStream();
        void W(string s) { var b = Encoding.Latin1.GetBytes(s); ms.Write(b, 0, b.Length); }
        W("%PDF-1.4\n");
        var offs = new long[6];
        offs[1] = ms.Position; W("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        offs[2] = ms.Position; W("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        offs[3] = ms.Position; W("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>\nendobj\n");
        offs[4] = ms.Position; W("4 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");
        offs[5] = ms.Position; W($"5 0 obj\n<< /Length {content.Length} >>\nstream\n"); ms.Write(content); W("\nendstream\nendobj\n");
        long xref = ms.Position;
        W("xref\n0 6\n0000000000 65535 f \n");
        for (int i = 1; i <= 5; i++) W($"{offs[i]:D10} 00000 n \n");
        W($"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return ms.ToArray();
    }

    [Fact]
    public async Task PdfDocFigureMaskAndPageRenderRpcs_RoundTripEndToEnd()
    {
        using var host = GuiTestHost.Create();

        await host.CallRpcSuccessAsync("pdf.config.update", new { autoInstallRuntime = false, offlineByDefault = true });

        var pdfPath = Path.Combine(host.Fixture.WorkDir, "rpc_pdf_sample.pdf");
        await File.WriteAllBytesAsync(pdfPath, BuildSinglePagePdfBytes());

        var ingest = await host.CallRpcSuccessAsync("pdf.doc.ingest", new { pdfPath });
        var docId = ingest.GetProperty("documentId").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(docId));

        // pdf.doc.get
        var docGet = await host.CallRpcSuccessAsync("pdf.doc.get", new { documentId = docId });
        Assert.Equal(docId, docGet.GetProperty("documentId").GetString());

        // pdf.doc.check
        var docCheck = await host.CallRpcSuccessAsync("pdf.doc.check", new { documentId = docId });
        Assert.True(docCheck.ValueKind == System.Text.Json.JsonValueKind.Object);

        // pdf.page.render
        var pageRender = await host.CallRpcSuccessAsync("pdf.page.render", new { documentId = docId, pageNumber = 1, dpi = 72 });
        Assert.False(string.IsNullOrWhiteSpace(pageRender.GetProperty("previewUrl").GetString()));

        // pdf.figure.add
        var figAdd = await host.CallRpcSuccessAsync("pdf.figure.add", new
        {
            documentId = docId,
            pageNumber = 1,
            x = 50.0,
            y = 50.0,
            width = 200.0,
            height = 150.0,
            category = "figure",
            label = "Fig 1.1"
        });
        var figureId = figAdd.GetProperty("figureId").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(figureId));

        // pdf.figure.patch
        await host.CallRpcSuccessAsync("pdf.figure.patch", new
        {
            figureId,
            label = "Fig 1.1 Updated",
            caption = "Updated caption"
        });

        // pdf.mask.list, pdf.mask.add, pdf.mask.remove, pdf.mask.auto, pdf.mask.clear
        var maskListEmpty = await host.CallRpcSuccessAsync("pdf.mask.list", new { figureId });
        Assert.Equal(figureId, maskListEmpty.GetProperty("figureId").GetString());

        await host.CallRpcSuccessAsync("pdf.mask.add", new
        {
            figureId,
            x = 0.1,
            y = 0.1,
            width = 0.2,
            height = 0.1,
            label = "Aorta",
            style = "blur"
        });

        await host.CallRpcSuccessAsync("pdf.mask.remove", new { figureId, maskIndex = 1 });
        await host.CallRpcSuccessAsync("pdf.mask.auto", new { figureId });
        await host.CallRpcSuccessAsync("pdf.mask.clear", new { figureId });

        // pdf.figure.delete
        await host.CallRpcSuccessAsync("pdf.figure.delete", new { figureId });
    }

    [Fact]
    public async Task PdfModelSetThresholdAndRuntimeUninstallRpcs_ValidateAndExecute()
    {
        using var host = GuiTestHost.Create();

        // pdf.model.set (missing param -> MissingParameter; missing file -> error)
        var errMissingPath = await host.CallRpcErrorAsync("pdf.model.set", new { });
        Assert.Equal("Rpc.MissingParameter", errMissingPath.GetProperty("code").GetString());

        var errNotFound = await host.CallRpcErrorAsync("pdf.model.set", new { modelPath = Path.Combine(host.Fixture.TempRoot, "missing.onnx") });
        Assert.False(string.IsNullOrWhiteSpace(errNotFound.GetProperty("code").GetString()));

        // pdf.model.threshold
        var errMissingConf = await host.CallRpcErrorAsync("pdf.model.threshold", new { });
        Assert.Equal("Rpc.MissingParameter", errMissingConf.GetProperty("code").GetString());

        var threshRes = await host.CallRpcSuccessAsync("pdf.model.threshold", new { confidenceThreshold = 0.42, iouThreshold = 0.45 });
        Assert.True(threshRes.ValueKind == System.Text.Json.JsonValueKind.Object);

        // pdf.runtime.uninstall
        var uninstallRes = await host.CallRpcSuccessAsync("pdf.runtime.uninstall", new { keepModel = true });
        Assert.True(uninstallRes.ValueKind == System.Text.Json.JsonValueKind.Object);
    }
}
