using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.Layouts;
using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Workspaces;
using Meloberry.Application.Workspaces.Presets;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces.Presets;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Media;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests;

public sealed class Phase3To5RegressionTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_phase3_5_unit");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task Phase3_MarkdownAssetExtractor_ProtectsMarkdownImages_DuringPruneAndCollection()
    {
        var md = """
            Here is an inline image ![diagram](assets/ref_md.png "caption")
            and an HTML img <img src="./assets/html_img.png?v=1" alt="x"/>.
            ```markdown
            ![ignored](assets/in_code_block.png)
            ```
            """;

        var extracted = new List<string>();
        MarkdownAssetReferenceExtractor.ExtractAssetPaths(md, extracted);
        Assert.Contains("assets/ref_md.png", extracted);
        Assert.Contains("assets/html_img.png", extracted);
        Assert.DoesNotContain("assets/in_code_block.png", extracted);

        // End-to-end hygiene test: Markdown-referenced image in inline data & bodyFile survives prune
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var createSession = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateSessionAuthoringHandler>();
        var pruneHandler = scope.ServiceProvider.GetRequiredService<PruneUnusedSessionAssetsHandler>();

        var created = (await createSession.HandleAsync(new CreateManagedSessionCommand(
            Title: "MD Prune",
            Subject: "Media",
            Topic: "Markdown"))).Value;
        var ws = created.StorageDirectory;
        var assetsDir = Path.Combine(ws, "assets");
        Directory.CreateDirectory(assetsDir);
        var refInline = Path.Combine(assetsDir, "ref_inline.png");
        var refBody = Path.Combine(assetsDir, "ref_body.png");
        var unused = Path.Combine(assetsDir, "orphan.png");
        await TestAssets.WritePngAsync(refInline);
        await TestAssets.WritePngAsync(refBody);
        await TestAssets.WritePngAsync(unused);

        var bodyPath = Path.Combine(ws, "notes.md");
        await File.WriteAllTextAsync(bodyPath, "See ![body diagram](assets/ref_body.png)");

        var compId = (await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddComponent(ComponentKind.Article, "Notes"), created.SessionId))).Value.TargetComponentId!;
        using var inlineDoc = JsonDocument.Parse("""{"text":"Look at ![inline](assets/ref_inline.png)"}""");
        Assert.True((await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(compId, "text", 1, ContentMode: SpecContentMode.Data, Data: inlineDoc.RootElement.Clone()), created.SessionId))).IsSuccess);
        Assert.True((await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(compId, "text", 1, ContentMode: SpecContentMode.BodyFile, BodyFile: "notes.md"), created.SessionId))).IsSuccess);

        var pruneRes = await pruneHandler.HandleAsync(new PruneUnusedSessionAssetsCommand(SessionId: created.SessionId));
        Assert.True(pruneRes.IsSuccess, pruneRes.Error?.Description);
        Assert.True(File.Exists(refInline), "Inline Markdown image must be protected.");
        Assert.True(File.Exists(refBody), "BodyFile Markdown image must be protected.");
        Assert.False(File.Exists(unused), "Unreferenced asset should be pruned.");

        // WorkspaceAssetCollector also extracts Markdown images from StudySession
        var block = ArticleBlock.CreateText("b1", "c1", "Text with ![chart](assets/ref_inline.png)").Value;
        var comp = SessionComponent.Rehydrate("c1", "Session_1", 1, ComponentKind.Article, null, [block]);
        var session = StudySession.Rehydrate("Session_1", ws, null, [comp], "Test");
        var sessionAssets = WorkspaceAssetCollector.CollectSessionAssets(session);
        Assert.Contains("assets/ref_inline.png", sessionAssets);
    }

    [Fact]
    public async Task Phase3_TruncatedRasterFiles_RejectedByInspectorAndVault_And_NativeProcessorRejectsInvalid()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var inspector = scope.ServiceProvider.GetRequiredService<IContentInspector>();
        var vault = scope.ServiceProvider.GetRequiredService<IUploadVaultStore>();

        var dir = _fx.SubDir("truncated_imgs");
        var truncPng = Path.Combine(dir, "trunc.png");
        await File.WriteAllBytesAsync(truncPng, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 1, 0, 0]);
        var truncJpg = Path.Combine(dir, "trunc.jpg");
        await File.WriteAllBytesAsync(truncJpg, [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1]);

        var insPng = await inspector.CopyAndVerifyImageAsync(truncPng, _fx.SubDir("ws_trunc"));
        Assert.False(insPng.IsSuccess);
        Assert.Equal(ErrorType.Validation, insPng.Error!.Type);

        var insJpg = await inspector.CopyAndVerifyImageAsync(truncJpg, _fx.SubDir("ws_trunc2"));
        Assert.False(insJpg.IsSuccess);
        Assert.Equal(ErrorType.Validation, insJpg.Error!.Type);

        var vPng = await vault.IngestFileAsync(truncPng);
        Assert.False(vPng.IsSuccess);
        Assert.Equal(ErrorType.Validation, vPng.Error!.Type);

        var vJpg = await vault.IngestFileAsync(truncJpg);
        Assert.False(vJpg.IsSuccess);
        Assert.Equal(ErrorType.Validation, vJpg.Error!.Type);

        // VER-35: NativeImageProcessor fails with Validation on .txt, 0-byte .png, and corrupt .png
        var proc = new NativeImageProcessor(new MeloberryStorageOptions { AppDataDirectory = _fx.SubDir("imgproc_appdata") });
        if (proc.IsSupported)
        {
            var txtFile = Path.Combine(dir, "not_img.txt");
            await File.WriteAllTextAsync(txtFile, "hello world");
            var zeroPng = Path.Combine(dir, "zero.png");
            await File.WriteAllBytesAsync(zeroPng, []);

            var rTxt = await proc.OptimizeImageAsync(txtFile, _fx.SubDir("opt_out"));
            Assert.False(rTxt.IsSuccess);
            Assert.Equal("Media.InvalidImage", rTxt.Error!.Code);

            var rZero = await proc.OptimizeImageAsync(zeroPng, _fx.SubDir("opt_out"));
            Assert.False(rZero.IsSuccess);
            Assert.Equal("Media.InvalidImage", rZero.Error!.Code);

            var rTrunc = await proc.OptimizeImageAsync(truncPng, _fx.SubDir("opt_out"));
            Assert.False(rTrunc.IsSuccess);
            Assert.Equal("Media.InvalidImage", rTrunc.Error!.Code);
        }
    }

    [Fact]
    public async Task Phase3_VaultOptimizeToJpeg_UpdatesAliases_CleansOptTmp_And_PruneReclaimsVaultOrphans()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var createSession = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var upload = scope.ServiceProvider.GetRequiredService<UploadSessionAssetHandler>();
        var optimize = scope.ServiceProvider.GetRequiredService<OptimizeMediaImageHandler>();
        var vault = scope.ServiceProvider.GetRequiredService<IUploadVaultStore>();
        var storage = scope.ServiceProvider.GetRequiredService<IStoragePathProvider>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();
        var pruneHandler = scope.ServiceProvider.GetRequiredService<PruneUnusedSessionAssetsHandler>();

        var s1 = (await createSession.HandleAsync(new CreateManagedSessionCommand(Title: "Opt Sync", Subject: "Media", Topic: "Optimization"))).Value;
        var s2 = (await createSession.HandleAsync(new CreateManagedSessionCommand(Title: "Orphan Source", Subject: "Media", Topic: "Cleanup"))).Value;

        var srcPng = Path.Combine(_fx.SubDir("opt_src"), "photo.png");
        await WriteOpaqueRgbPngAsync(srcPng, 320, 200);
        var up1 = (await upload.HandleAsync(new UploadSessionAssetCommand(s1.SessionId, srcPng, "asset"))).Value;

        var optRes = await optimize.HandleAsync(new OptimizeMediaImageCommand(
            Sha256: up1.Sha256,
            MaxDimensionPx: 256,
            JpegQuality: 85,
            ConvertLargePngPhotosToJpeg: true));
        Assert.True(optRes.IsSuccess, optRes.Error?.Description);
        Assert.True(optRes.Value.WasModified);

        // VER-34: SessionAssetLinks alias & session assets copy updated to .jpg
        var links = await vault.ListSessionUploadsAsync(s1.SessionId);
        Assert.Single(links);
        Assert.EndsWith(".jpg", links[0].AssetAlias, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(s1.StorageDirectory, "assets", links[0].AssetAlias)));
        Assert.False(File.Exists(Path.Combine(s1.StorageDirectory, "assets", "photo.png")));

        // VER-88: No leftover .opt_tmp directories under uploads/
        var optTmpDirs = Directory.GetDirectories(storage.UploadsDirectory, ".opt_tmp*");
        Assert.Empty(optTmpDirs);

        // VER-39 & VER-68: Deleting s2 leaves a Vault orphan; pruning s1 with 0 unused local files still reclaims Vault orphans
        var orphanPdf = Path.Combine(_fx.SubDir("orphan_src"), "notes.md");
        await File.WriteAllTextAsync(orphanPdf, "# Orphan note");
        await upload.HandleAsync(new UploadSessionAssetCommand(s2.SessionId, orphanPdf, "source"));
        await repo.DeleteSessionAsync(s2.SessionId);

        var emptySession = (await createSession.HandleAsync(new CreateManagedSessionCommand(Title: "Empty Prune", Subject: "Media", Topic: "Cleanup"))).Value;
        var pruneRes = await pruneHandler.HandleAsync(new PruneUnusedSessionAssetsCommand(SessionId: emptySession.SessionId, PruneVaultOrphans: true));
        Assert.True(pruneRes.IsSuccess, pruneRes.Error?.Description);
        Assert.Equal(0, pruneRes.Value.RemovedFileCount);
        Assert.Equal(1, pruneRes.Value.VaultOrphansRemoved);
    }

    [Fact]
    public async Task Phase4_AttachSourceAtomicity_LayoutInheritance_RawPresetSave_And_ThemeGuard()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var applyHandler = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var createSession = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateSessionAuthoringHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();
        var setLayout = scope.ServiceProvider.GetRequiredService<SetLayoutPropertyHandler>();
        var resetLayout = scope.ServiceProvider.GetRequiredService<ResetLayoutProfileHandler>();
        var getLayout = scope.ServiceProvider.GetRequiredService<GetLayoutBoundsHandler>();
        var savePreset = scope.ServiceProvider.GetRequiredService<SavePresetHandler>();

        // VER-06: save with missing --attach-source fails before creating any orphan session
        var orphanWs = _fx.SubDir("orphan_save_ws");
        var irJson = """{"schemaVersion":"0.0","title":"A","components":[{"id":"a1","kind":"article","title":"A","specs":[{"id":"t1","topic":"text","data":{"text":"Hello world"}}]}]}""";
        var beforeSessions = await repo.ListRecentSessionsAsync(100);
        var badAttach = await applyHandler.HandleAsync(new ApplySpecCommand(
            JsonFilePath: null,
            InlineJson: irJson,
            WorkingDirectory: orphanWs,
            AttachSourcePaths: [Path.Combine(orphanWs, "does_not_exist.pdf")]));
        Assert.False(badAttach.IsSuccess);
        Assert.Equal(ErrorType.NotFound, badAttach.Error!.Type);
        var afterSessions = await repo.ListRecentSessionsAsync(100);
        Assert.Equal(beforeSessions.Count, afterSessions.Count);

        // VER-18: layout reset on Tier-2 callout preserves Tier-1 article override "36"
        Assert.True((await setLayout.HandleAsync(new SetLayoutPropertyCommand("article", "blockSpacingPx", "36"))).IsSuccess);
        Assert.True((await setLayout.HandleAsync(new SetLayoutPropertyCommand("callout", "blockSpacingPx", "28"))).IsSuccess);
        var resetRes = await resetLayout.HandleAsync(new ResetLayoutProfileCommand("callout"));
        Assert.True(resetRes.IsSuccess, resetRes.Error?.Description);
        Assert.Equal("36", resetRes.Value.GetValue("blockSpacingPx"));

        var calloutBounds = (await getLayout.HandleAsync(new GetLayoutBoundsQuery("callout"))).Value;
        Assert.Equal("36", calloutBounds.Properties.First(p => p.Property == "blockSpacingPx").CurrentValue);

        // VER-43: SavePresetHandler accepts raw WorkflowPreset JSON
        var rawPresetJson = JsonSerializer.Serialize(new WorkflowPreset(
            Id: "custom_raw_test",
            Name: "Custom Raw Preset",
            Description: "From preset show",
            Components: [new PresetComponent("a1", ComponentKind.Article, "Intro", [])]), MeloberryJsonOptions.StrictCamelCase);
        var savedPreset = await savePreset.HandleAsync(new SavePresetCommand(InlineJson: rawPresetJson));
        Assert.True(savedPreset.IsSuccess, savedPreset.Error?.Description);
        Assert.Equal("Custom Raw Preset", savedPreset.Value.Name);

        // Theme allowlist + multi-mode subtype joining
        Assert.False(ThemeTokens.ValidateOptionalTheme("neon").IsSuccess);
        Assert.True(ThemeTokens.ValidateOptionalTheme("dark").IsSuccess);

        var sCheck = (await createSession.HandleAsync(new CreateManagedSessionCommand(Title: "Check Modes", Subject: "General", Topic: "Modes"))).Value;
        var qCompId = (await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddComponent(ComponentKind.Quiz, "Quiz"), sCheck.SessionId))).Value.TargetComponentId!;
        var multiModeAdd = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(qCompId, "mcq", 1, Subtype: null, Modes: ["clinical", "vignette"]), sCheck.SessionId));
        Assert.True(multiModeAdd.IsSuccess, multiModeAdd.Error?.Description);
        Assert.Equal("clinical vignette", multiModeAdd.Value.Session.Components![0].OrderedItems[0].Subtype);
    }

    private static async Task WriteOpaqueRgbPngAsync(string path, int width, int height)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var rawScanlines = new byte[height * (1 + width * 3)];
        for (int y = 0; y < height; y++)
        {
            int rowStart = y * (1 + width * 3);
            rawScanlines[rowStart] = 0;
            for (int x = 0; x < width; x++)
            {
                int px = rowStart + 1 + x * 3;
                rawScanlines[px] = (byte)((x * 255) / Math.Max(1, width - 1));
                rawScanlines[px + 1] = (byte)((y * 255) / Math.Max(1, height - 1));
                rawScanlines[px + 2] = (byte)(((x + y) * 127) / Math.Max(1, width + height - 2));
            }
        }

        byte[] idatPayload;
        using (var ms = new MemoryStream())
        {
            using (var zlib = new System.IO.Compression.ZLibStream(ms, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
                zlib.Write(rawScanlines, 0, rawScanlines.Length);
            idatPayload = ms.ToArray();
        }

        using var outMs = new MemoryStream();
        outMs.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        var ihdr = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), height);
        ihdr[8] = 8;
        ihdr[9] = 2;
        WritePngChunk(outMs, "IHDR", ihdr);
        WritePngChunk(outMs, "IDAT", idatPayload);
        WritePngChunk(outMs, "IEND", []);
        await File.WriteAllBytesAsync(path, outMs.ToArray());
    }

    private static void WritePngChunk(Stream s, string type, byte[] data)
    {
        Span<byte> lenBuf = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(lenBuf, data.Length);
        s.Write(lenBuf);

        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        s.Write(data);

        uint crc = 0xFFFFFFFFu;
        foreach (byte b in typeBytes) crc = UpdateCrc32(crc, b);
        foreach (byte b in data) crc = UpdateCrc32(crc, b);
        crc ^= 0xFFFFFFFFu;

        Span<byte> crcBuf = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(crcBuf, crc);
        s.Write(crcBuf);
    }

    private static uint UpdateCrc32(uint crc, byte b)
    {
        crc ^= b;
        for (int k = 0; k < 8; k++)
            crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        return crc;
    }
}
