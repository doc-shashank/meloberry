using System.Text.Json;
using System.Text.Json.Serialization;
using Meloberry.Application.Abstractions;
using Meloberry.Application.UseCases.Drafts;
using Meloberry.Application.UseCases.Presets;
using Meloberry.Domain.Common;
using Meloberry.Domain.Drafts;
using Meloberry.Domain.Presets;
using Meloberry.Domain.Scaffolding;
using Meloberry.Infrastructure;
using Meloberry.Infrastructure.Services;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests;

public sealed class DraftAndPresetTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_draft_preset");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public void PathConfinement_DriveRootAndSelfEquality_AreHardened()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.True(PathConfinement.TryResolveInside(@"D:\", "assets/fig.png", out var resolved));
            Assert.Equal(@"D:\assets\fig.png", resolved);

            Assert.False(PathConfinement.TryResolveInside(@"D:\", ".", out _));
            Assert.False(PathConfinement.TryResolveInside(@"D:\", "./", out _));
            Assert.False(PathConfinement.TryResolveInside(@"D:\", "../outside.png", out _));
            Assert.False(PathConfinement.TryResolveInsideAllowingAbsolute(@"D:\", @"D:\", out _));
            Assert.True(PathConfinement.TryResolveInsideAllowingAbsolute(@"D:\", @"D:\notes\a.md", out var absResolved));
            Assert.Equal(@"D:\notes\a.md", absResolved);
        }

        var ws = _fx.SubDir("confine_ws");
        Assert.False(PathConfinement.TryResolveInside(ws, ".", out _));
        Assert.False(PathConfinement.TryResolveInside(ws, "./", out _));
        Assert.False(PathConfinement.TryResolveInside(ws, "../sibling.md", out _));
        Assert.False(PathConfinement.TryResolveInsideAllowingAbsolute(ws, ws, out _));
        Assert.False(PathConfinement.TryResolveInsideAllowingAbsolute(ws, ws + "_sibling/a.md", out _));

        var nested = Path.Combine(ws, "notes", "intro.md");
        Assert.True(PathConfinement.TryResolveInsideAllowingAbsolute(ws, nested, out var okAbs));
        Assert.Equal(Path.GetFullPath(nested), okAbs);
    }

    [Fact]
    public void WorkspaceDraft_Mutations_KindMismatch_And_ReadinessRules_Work()
    {
        var draft = WorkspaceDraft.CreateDefault(_fx.WorkDir);
        Assert.Equal(BlueprintContainerKind.Session, draft.Container);
        Assert.Equal(2, draft.Components.Count);

        // Kind mismatch on move-spec-to (article -> quiz)
        var mismatch = draft.MoveSpecTo("a1", "text_1", "q1", null);
        Assert.False(mismatch.IsSuccess);
        Assert.Equal("Draft.ComponentKindMismatch", mismatch.Error!.Code);

        // Invalid topic for kind
        var badTopic = draft.AddSpec("a1", "mcq", 1, null, null, null, null);
        Assert.False(badTopic.IsSuccess);
        Assert.Equal("Draft.InvalidTopic", badTopic.Error!.Code);

        // Add component, add spec, update subtype/clear subtype, clone, move
        var addComp = draft.AddComponent(BlueprintComponentKind.Article, "Appendix");
        Assert.True(addComp.IsSuccess);
        var appId = addComp.Value.TargetComponentId!;

        var addSpec = draft.AddSpec(appId, "callout", 1, "clinical", ["clinical"], "High yield", null);
        Assert.True(addSpec.IsSuccess);
        var specId = addSpec.Value.TargetSpecId!;

        // Empty component check vs non-image ImageFile missing RawText
        var imgOnlyOnMcq = draft.SetSpecContent("q1", "mcq_1", new BlueprintContentSource(
            Mode: BlueprintContentMode.ImageFile,
            ImagePath: "assets/fig.png",
            RawText: null));
        Assert.True(imgOnlyOnMcq.IsSuccess);

        var readiness = draft.EvaluateReadiness();
        Assert.False(readiness.IsReady);
        var mcqItem = readiness.Components.Single(c => c.ComponentId == "q1").Specs.Single(s => s.SpecId == "mcq_1");
        Assert.False(mcqItem.IsFilled);
        Assert.Contains("body text", mcqItem.Reason, StringComparison.OrdinalIgnoreCase);

        // Update subtype to empty clears it while omitting leaves it intact
        var keepSub = draft.UpdateSpec(appId, specId, null, hasSubtype: false, null, hasNotes: false, null, hasModes: false);
        Assert.True(keepSub.IsSuccess);
        Assert.Equal("clinical", draft.Components.Single(c => c.Id == appId).OrderedItems![0].Subtype);

        var clearSub = draft.UpdateSpec(appId, specId, "", hasSubtype: true, "", hasNotes: true, [], hasModes: true);
        Assert.True(clearSub.IsSuccess);
        Assert.Null(draft.Components.Single(c => c.Id == appId).OrderedItems![0].Subtype);
    }

    [Fact]
    public async Task DraftRepository_LegacyMigration_SnapshotRoundTrip_And_PathNormalization_Work()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var getDraft = scope.ServiceProvider.GetRequiredService<GetDraftHandler>();
        var replaceDraft = scope.ServiceProvider.GetRequiredService<ReplaceDraftHandler>();
        var mutateDraft = scope.ServiceProvider.GetRequiredService<MutateDraftHandler>();

        var ws = _fx.SubDir("legacy_ws");
        var metaDir = Path.Combine(ws, ".meloberry");
        Directory.CreateDirectory(metaDir);
        Directory.CreateDirectory(Path.Combine(ws, "notes"));
        Directory.CreateDirectory(Path.Combine(ws, "assets"));
        var notePath = Path.Combine(ws, "notes", "intro.md");
        var imgPath = Path.Combine(ws, "assets", "fig.png");
        await File.WriteAllTextAsync(notePath, "# Intro\nBody.");
        await TestAssets.WritePngAsync(imgPath);

        // Legacy pc-draft.json migration on read
        var legacyJson = """
        {
          "container": "standaloneArticle",
          "title": "Legacy Study",
          "workflowMode": "classicPrompt",
          "sourceText": "Raw source notes",
          "copiedFolders": ["refs"],
          "attachments": [{ "name": "ch1.pdf", "relativePath": "ch1.pdf", "kind": "pdf", "sizeBytes": 1234 }],
          "components": [
            {
              "id": "a1",
              "kind": "article",
              "title": "Legacy Article",
              "selections": [{ "topic": "text", "enabled": true, "desiredCount": 1 }]
            }
          ]
        }
        """;
        await File.WriteAllTextAsync(Path.Combine(metaDir, "pc-draft.json"), legacyJson);

        var loaded = await getDraft.HandleAsync(new GetDraftQuery(ws));
        Assert.True(loaded.IsSuccess, loaded.Error?.Description);
        Assert.Equal("Legacy Study", loaded.Value.Draft.Title);
        Assert.Equal("Raw source notes", loaded.Value.Draft.SourceText);
        Assert.Equal(["refs"], loaded.Value.Draft.CopiedFolders);
        Assert.Single(loaded.Value.Draft.Attachments!);
        Assert.False(loaded.Value.Draft.AgentsMdExists);

        // Create AGENTS.md and confirm AgentsMdExists detects it
        await File.WriteAllTextAsync(Path.Combine(ws, "AGENTS.md"), "# AGENTS");
        var loadedWithAgents = await getDraft.HandleAsync(new GetDraftQuery(ws));
        Assert.True(loadedWithAgents.Value.Draft.AgentsMdExists);

        // Replace draft with rooted-inside-workspace paths -> normalized to relative forward-slash
        var replacePayload = JsonSerializer.Serialize(new WorkspaceDraftSnapshot(
            Container: BlueprintContainerKind.StandaloneArticle,
            Title: "Normalized Draft",
            WorkflowMode: DraftWorkflowMode.Direct,
            SourceText: "Keep me",
            CopiedFolders: ["refs"],
            Attachments: [new DraftSourceAttachment("doc.pdf", "doc.pdf", "pdf", 99)],
            Components:
            [
                new BlueprintComponent("a1", BlueprintComponentKind.Article, "Notes",
                    [new BlueprintSelection("text", true, 1), new BlueprintSelection("image", true, 1)],
                    [
                        new BlueprintSpecInstance("text_1", "text", 1, null, new BlueprintContentSource(BlueprintContentMode.MarkdownFile, MarkdownFilePath: notePath)),
                        new BlueprintSpecInstance("image_1", "image", 1, null, new BlueprintContentSource(BlueprintContentMode.ImageFile, ImagePath: imgPath, Caption: "Fig 1"))
                    ])
            ]),
            new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
            });

        var replaced = await replaceDraft.HandleAsync(new ReplaceDraftCommand(ws, InlineJson: replacePayload, EmitSignal: true, Source: "unit-test"));
        Assert.True(replaced.IsSuccess, replaced.Error?.Description);
        Assert.True(File.Exists(Path.Combine(metaDir, "draft.json")));
        Assert.True(File.Exists(Path.Combine(ws, ".meloberry", "events.jsonl")));

        var draftJsonOnDisk = await File.ReadAllTextAsync(Path.Combine(metaDir, "draft.json"));
        Assert.Contains("\"standaloneArticle\"", draftJsonOnDisk);
        Assert.Contains("\"direct\"", draftJsonOnDisk);
        Assert.Contains("\"markdownFile\"", draftJsonOnDisk);
        Assert.Contains("\"imageFile\"", draftJsonOnDisk);
        Assert.DoesNotContain("\"StandaloneArticle\"", draftJsonOnDisk);

        var items = replaced.Value.Draft.Components![0].OrderedItems!;
        Assert.Equal("notes/intro.md", items[0].Content!.MarkdownFilePath);
        Assert.Equal("assets/fig.png", items[1].Content!.ImagePath);

        // Reject escaping path and bad extension on add-spec & set-content
        var outsideFile = Path.Combine(_fx.WorkDir, "escape.md");
        await File.WriteAllTextAsync(outsideFile, "# Outside");
        var escapeAdd = await mutateDraft.HandleAsync(new MutateDraftCommand(
            Op: "add-spec", WorkspacePath: ws, ComponentId: "a1", Topic: "text",
            ContentMode: BlueprintContentMode.MarkdownFile, MarkdownFilePath: outsideFile));
        Assert.False(escapeAdd.IsSuccess);
        Assert.Equal("Draft.InvalidPath", escapeAdd.Error!.Code);

        var badExtPath = Path.Combine(ws, "notes", "bad.txt");
        await File.WriteAllTextAsync(badExtPath, "plain");
        var badExtSet = await mutateDraft.HandleAsync(new MutateDraftCommand(
            Op: "set-content", WorkspacePath: ws, ComponentId: "a1", SpecId: "text_1",
            ContentMode: BlueprintContentMode.MarkdownFile, MarkdownFilePath: "notes/bad.txt"));
        Assert.False(badExtSet.IsSuccess);
        Assert.Equal("Draft.InvalidExtension", badExtSet.Error!.Code);
    }

    [Fact]
    public async Task FinalizeDraft_NormalizesRootedPaths_BuildsFromUnrelatedCwd_SupportsOutParent_AndRespectsSignalGuard()
    {
        var prevSignalEnv = Environment.GetEnvironmentVariable("MBY_SIGNAL");
        Environment.SetEnvironmentVariable("MBY_SIGNAL", null);
        try
        {
            using var sp = _fx.CreateProvider();
            using var scope = sp.CreateScope();
            var finalize = scope.ServiceProvider.GetRequiredService<FinalizeDraftHandler>();

            var ws = _fx.SubDir("finalize_ws");
            Directory.CreateDirectory(Path.Combine(ws, ".meloberry"));
            Directory.CreateDirectory(Path.Combine(ws, "notes"));
            Directory.CreateDirectory(Path.Combine(ws, "assets"));
            var absMd = Path.Combine(ws, "notes", "part1.md");
            var absImg = Path.Combine(ws, "assets", "diagram.png");
            await File.WriteAllTextAsync(absMd, "## Concept\n\nBody text from absolute workspace path.");
            await TestAssets.WritePngAsync(absImg);

            // Hand-edited draft.json containing rooted-inside-workspace paths
            var handEditedDraft = $$"""
            {
              "container": "standaloneArticle",
              "title": "Hand Edited Module",
              "workflowMode": "direct",
              "components": [
                {
                  "id": "a1",
                  "kind": "article",
                  "title": "Lesson 1",
                  "selections": [
                    { "topic": "text", "enabled": true, "desiredCount": 1 },
                    { "topic": "image", "enabled": true, "desiredCount": 1 }
                  ],
                  "orderedItems": [
                    {
                      "id": "text_1",
                      "topic": "text",
                      "instanceNumber": 1,
                      "content": { "mode": "markdownFile", "markdownFilePath": {{JsonSerializer.Serialize(absMd)}} }
                    },
                    {
                      "id": "image_1",
                      "topic": "image",
                      "instanceNumber": 1,
                      "content": { "mode": "imageFile", "imagePath": {{JsonSerializer.Serialize(absImg)}}, "caption": "Diagram 1" }
                    }
                  ]
                }
              ]
            }
            """;
            await File.WriteAllTextAsync(Path.Combine(ws, ".meloberry", "draft.json"), handEditedDraft);

            var outParent = _fx.SubDir("out_parent_dir");
            var res = await finalize.HandleAsync(new FinalizeDraftCommand(
                WorkspacePath: ws,
                AllowPlaceholders: false,
                OutputParentDirectory: outParent,
                IncludeAllThemes: true,
                VerifyWeb: true,
                StaticVerifyOnly: true,
                EmitSignal: false));

            Assert.True(res.IsSuccess, res.Error?.Description);
            Assert.StartsWith(Path.GetFullPath(outParent), Path.GetFullPath(res.Value.WebAppDirectory), StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(res.Value.IndexHtmlPath));
            Assert.NotNull(res.Value.Verify);
            Assert.True(res.Value.Verify!.Passed);

            // Signal must NOT be written when EmitSignal == false and MBY_SIGNAL is unset
            Assert.Null(res.Value.SignalPath);
            Assert.False(File.Exists(Path.Combine(ws, ".meloberry", "events.jsonl")));

            // Transient staging dir must be cleaned up
            var buildSrcDir = Path.Combine(ws, ".meloberry", "build-src");
            if (Directory.Exists(buildSrcDir))
                Assert.Empty(Directory.GetDirectories(buildSrcDir));

            // Pre-validation rejects missing ImagePath before scaffold
            var missingImgDraft = handEditedDraft.Replace(JsonSerializer.Serialize(absImg), "\"assets/missing.png\"");
            await File.WriteAllTextAsync(Path.Combine(ws, ".meloberry", "draft.json"), missingImgDraft);
            var failRes = await finalize.HandleAsync(new FinalizeDraftCommand(WorkspacePath: ws));
            Assert.False(failRes.IsSuccess);
            Assert.Equal("Draft.FileNotFound", failRes.Error!.Code);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MBY_SIGNAL", prevSignalEnv);
        }
    }

    [Fact]
    public async Task Presets_BuiltIns_CustomNormalization_ExportSaveDeduplication_ImportApply_And_BuiltInGuard_Work()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var listPresets = scope.ServiceProvider.GetRequiredService<ListPresetsHandler>();
        var savePreset = scope.ServiceProvider.GetRequiredService<SavePresetHandler>();
        var deletePreset = scope.ServiceProvider.GetRequiredService<DeletePresetHandler>();
        var exportPreset = scope.ServiceProvider.GetRequiredService<ExportPresetHandler>();
        var importPreset = scope.ServiceProvider.GetRequiredService<ImportPresetHandler>();
        var applyPreset = scope.ServiceProvider.GetRequiredService<ApplyPresetHandler>();
        var presetRepo = scope.ServiceProvider.GetRequiredService<IPresetRepository>();

        // 1. 9 built-in presets with materialized OrderedItems
        var initial = await listPresets.HandleAsync();
        Assert.True(initial.IsSuccess);
        Assert.Equal(9, initial.Value.Presets.Count);
        Assert.Equal(3, initial.Value.Presets.Count(p => p.Container == BlueprintContainerKind.Session));
        Assert.Equal(3, initial.Value.Presets.Count(p => p.Container == BlueprintContainerKind.StandaloneArticle));
        Assert.Equal(3, initial.Value.Presets.Count(p => p.Container == BlueprintContainerKind.StandaloneQuiz));
        Assert.All(initial.Value.Presets, p =>
        {
            Assert.True(p.IsBuiltIn);
            Assert.NotNull(p.Components);
            Assert.All(p.Components!, c => Assert.NotEmpty(c.OrderedItems!));
        });

        // 2. Built-in delete guard
        var delBuiltIn = await deletePreset.HandleAsync(new DeletePresetCommand("session-standard-study"));
        Assert.False(delBuiltIn.IsSuccess);
        Assert.Equal("Preset.BuiltInProtected", delBuiltIn.Error!.Code);

        // 3. Save custom preset lacking OrderedItems -> List normalizes OrderedItems
        var customJson = """
        {
          "id": "custom-biochem",
          "name": "Biochem Pathway",
          "description": "Custom preset",
          "container": "standaloneQuiz",
          "components": [
            {
              "id": "q1",
              "kind": "quiz",
              "title": "Biochem Quiz",
              "selections": [{ "topic": "mcq", "enabled": true, "desiredCount": 2 }]
            }
          ]
        }
        """;
        var saved = await savePreset.HandleAsync(new SavePresetCommand(InlineJson: customJson));
        Assert.True(saved.IsSuccess, saved.Error?.Description);
        var listed = await listPresets.HandleAsync();
        var foundCustom = Assert.Single(listed.Value.Presets, p => p.Id == "custom-biochem");
        Assert.Equal(2, foundCustom.Components![0].OrderedItems!.Count);

        // 4. Export with --input and --save targeting PresetsDirectory directly -> zero duplicates!
        var libTargetPath = Path.Combine(presetRepo.PresetsDirectory, "biochem_direct.mbypreset");
        var exportInLib = await exportPreset.HandleAsync(new ExportPresetCommand(
            OutputFilePath: libTargetPath,
            InlineJson: customJson,
            SaveToLibrary: true));
        Assert.True(exportInLib.IsSuccess, exportInLib.Error?.Description);
        Assert.Equal(libTargetPath, exportInLib.Value.SavedPath);
        var libFiles = Directory.GetFiles(presetRepo.PresetsDirectory, "*.mbypreset");
        Assert.Single(libFiles);

        // 5. Export from workspace (workflow + component) -> import -> apply + kind mismatch check
        var ws = _fx.SubDir("preset_ws");
        var extWfFile = Path.Combine(_fx.WorkDir, "exported_wf.mbypreset");
        var expWs = await exportPreset.HandleAsync(new ExportPresetCommand(extWfFile, WorkspacePath: ws, Name: "Exported From WS"));
        Assert.True(expWs.IsSuccess, expWs.Error?.Description);
        Assert.Equal(PresetFileScope.Workflow, expWs.Value.Scope);

        var imported = await importPreset.HandleAsync(new ImportPresetCommand(extWfFile));
        Assert.True(imported.IsSuccess, imported.Error?.Description);

        var compFile = Path.Combine(_fx.WorkDir, "article_comp.mbypreset");
        var expComp = await exportPreset.HandleAsync(new ExportPresetCommand(compFile, WorkspacePath: ws, ComponentId: "a1", Name: "Article Card"));
        Assert.True(expComp.IsSuccess, expComp.Error?.Description);
        Assert.Equal(PresetFileScope.Component, expComp.Value.Scope);

        // Apply component preset to quiz component -> ComponentKindMismatch
        var wrongKind = await applyPreset.HandleAsync(new ApplyPresetCommand(compFile, WorkspacePath: ws, TargetComponentId: "q1"));
        Assert.False(wrongKind.IsSuccess);
        Assert.Equal("Preset.ComponentKindMismatch", wrongKind.Error!.Code);

        // Apply component preset to article component -> succeeds
        var okComp = await applyPreset.HandleAsync(new ApplyPresetCommand(compFile, WorkspacePath: ws, TargetComponentId: "a1"));
        Assert.True(okComp.IsSuccess, okComp.Error?.Description);

        // Apply built-in workflow preset
        var okWf = await applyPreset.HandleAsync(new ApplyPresetCommand("quiz-exam-drill", WorkspacePath: ws));
        Assert.True(okWf.IsSuccess, okWf.Error?.Description);
        Assert.Equal(BlueprintContainerKind.StandaloneQuiz, okWf.Value.Draft.Container);

        // Delete custom preset succeeds
        var delCustom = await deletePreset.HandleAsync(new DeletePresetCommand("custom-biochem"));
        Assert.True(delCustom.IsSuccess);
    }

    [Fact]
    public async Task CustomPresets_WithLongSharedPrefix_DoNotCollideOrOverwrite()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var savePreset = scope.ServiceProvider.GetRequiredService<SavePresetHandler>();
        var listPresets = scope.ServiceProvider.GetRequiredService<ListPresetsHandler>();
        var presetRepo = scope.ServiceProvider.GetRequiredService<IPresetRepository>();

        var p1Json = """
        {
          "name": "Cardiology Board Review Part 1",
          "description": "First part",
          "container": "Session",
          "selections": [{ "topic": "text", "enabled": true, "desiredCount": 1 }]
        }
        """;
        var p2Json = """
        {
          "name": "Cardiology Board Review Part 2",
          "description": "Second part",
          "container": "Session",
          "selections": [{ "topic": "mcq", "enabled": true, "desiredCount": 2 }]
        }
        """;

        var res1 = await savePreset.HandleAsync(new SavePresetCommand(InlineJson: p1Json));
        var res2 = await savePreset.HandleAsync(new SavePresetCommand(InlineJson: p2Json));
        Assert.True(res1.IsSuccess, res1.Error?.Description);
        Assert.True(res2.IsSuccess, res2.Error?.Description);
        Assert.NotEqual(res1.Value.Id, res2.Value.Id);

        var files = Directory.GetFiles(presetRepo.PresetsDirectory, "*.mbypreset");
        Assert.Equal(2, files.Length);

        var listed = await listPresets.HandleAsync();
        Assert.Contains(listed.Value.Presets, p => p.Name == "Cardiology Board Review Part 1");
        Assert.Contains(listed.Value.Presets, p => p.Name == "Cardiology Board Review Part 2");
    }

    [Fact]
    public async Task SavePreset_StripsWorkspaceSpecContentFromOrderedItems()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var savePreset = scope.ServiceProvider.GetRequiredService<SavePresetHandler>();
        var listPresets = scope.ServiceProvider.GetRequiredService<ListPresetsHandler>();

        var leakyPresetJson = """
        {
          "name": "Clinical Template With Content",
          "description": "Should strip rawText/file/image content",
          "container": "session",
          "components": [
            {
              "id": "a1",
              "kind": "article",
              "title": "Article 1",
              "orderedItems": [
                {
                  "id": "s1",
                  "topic": "text",
                  "instanceNumber": 1,
                  "content": { "mode": "rawText", "rawText": "Secret workspace notes" }
                },
                {
                  "id": "s2",
                  "topic": "image",
                  "instanceNumber": 1,
                  "content": { "mode": "imageFile", "imagePath": "assets/private.png", "caption": "Fig 1" }
                }
              ]
            }
          ]
        }
        """;

        var saved = await savePreset.HandleAsync(new SavePresetCommand(InlineJson: leakyPresetJson));
        Assert.True(saved.IsSuccess, saved.Error?.Description);
        Assert.All(saved.Value.Components![0].OrderedItems!, item => Assert.Null(item.Content));

        var listed = await listPresets.HandleAsync();
        var reloaded = Assert.Single(listed.Value.Presets, p => p.Id == saved.Value.Id);
        Assert.All(reloaded.Components![0].OrderedItems!, item => Assert.Null(item.Content));
    }

    [Fact]
    public async Task DraftSpecUpdate_SynchronizesModes_And_ImageOnlyLinkPassesReadinessAndFinalize()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var getDraft = scope.ServiceProvider.GetRequiredService<GetDraftHandler>();
        var mutateDraft = scope.ServiceProvider.GetRequiredService<MutateDraftHandler>();
        var finalizeDraft = scope.ServiceProvider.GetRequiredService<FinalizeDraftHandler>();

        var ws = _fx.SubDir("draft_mode_and_link");
        await TestAssets.WritePngAsync(Path.Combine(ws, "card_fig.png"));

        var initial = await getDraft.HandleAsync(new GetDraftQuery(ws));
        Assert.True(initial.IsSuccess, initial.Error?.Description);
        var defaultCallout = Assert.Single(initial.Value.Draft.Components![0].OrderedItems!, i => i.Topic == "callout");
        Assert.Equal("clinical", defaultCallout.Subtype);

        // B7: update-spec --subtype warning and "" synchronize Selections[].Modes with OrderedItems[].Subtype
        var updWarning = await mutateDraft.HandleAsync(new MutateDraftCommand(
            "update-spec", WorkspacePath: ws, ComponentId: "a1", SpecId: defaultCallout.Id, Subtype: "warning", HasSubtype: true));
        Assert.True(updWarning.IsSuccess, updWarning.Error?.Description);
        var calloutSel1 = Assert.Single(updWarning.Value.Draft.Components![0].Selections, s => s.Topic == "callout");
        Assert.Equal(["warning"], calloutSel1.Modes);

        var updClear = await mutateDraft.HandleAsync(new MutateDraftCommand(
            "update-spec", WorkspacePath: ws, ComponentId: "a1", SpecId: defaultCallout.Id, Subtype: "", HasSubtype: true));
        Assert.True(updClear.IsSuccess, updClear.Error?.Description);
        var calloutSel2 = Assert.Single(updClear.Value.Draft.Components![0].Selections, s => s.Topic == "callout");
        Assert.True(calloutSel2.Modes is null or { Count: 0 });

        // B8: Image-only link spec passes readiness check and draft finalize
        foreach (var existingItem in updClear.Value.Draft.Components![0].OrderedItems!)
            await mutateDraft.HandleAsync(new MutateDraftCommand("rm-spec", WorkspacePath: ws, ComponentId: "a1", SpecId: existingItem.Id));
        await mutateDraft.HandleAsync(new MutateDraftCommand("rm-comp", WorkspacePath: ws, ComponentId: "q1"));

        var addedLink = await mutateDraft.HandleAsync(new MutateDraftCommand(
            "add-spec",
            WorkspacePath: ws,
            ComponentId: "a1",
            Topic: "link",
            ContentMode: BlueprintContentMode.ImageFile,
            ImagePath: "card_fig.png"));
        Assert.True(addedLink.IsSuccess, addedLink.Error?.Description);

        var readiness = WorkspaceDraft.Rehydrate(addedLink.Value.Draft, ws).EvaluateReadiness();
        Assert.True(readiness.IsReady);

        var finalized = await finalizeDraft.HandleAsync(new FinalizeDraftCommand(WorkspacePath: ws, StaticVerifyOnly: true));
        Assert.True(finalized.IsSuccess, finalized.Error?.Description);
    }

    [Fact]
    public void DraftEnumParser_ValidatesAllDraftEnumsStrictly()
    {
        Assert.True(DraftEnumParser.ParseOptionalContainer(null).IsSuccess);
        Assert.Null(DraftEnumParser.ParseOptionalContainer(" ").Value);

        var cOk = DraftEnumParser.ParseOptionalContainer("standalone-article");
        Assert.True(cOk.IsSuccess);
        Assert.Equal(BlueprintContainerKind.StandaloneArticle, cOk.Value);

        var cBad = DraftEnumParser.ParseOptionalContainer("folder");
        Assert.False(cBad.IsSuccess);
        Assert.Equal(ErrorType.Validation, cBad.Error!.Type);
        Assert.Equal("Draft.InvalidEnumValue", cBad.Error.Code);

        var kOk = DraftEnumParser.ParseOptionalComponentKind("quiz");
        Assert.True(kOk.IsSuccess);
        Assert.Equal(BlueprintComponentKind.Quiz, kOk.Value);
        Assert.False(DraftEnumParser.ParseOptionalComponentKind("deck").IsSuccess);

        var mOk = DraftEnumParser.ParseOptionalContentMode("markdown-file");
        Assert.True(mOk.IsSuccess);
        Assert.Equal(BlueprintContentMode.MarkdownFile, mOk.Value);
        Assert.False(DraftEnumParser.ParseOptionalContentMode("audio").IsSuccess);

        var fOk = DraftEnumParser.ParseOptionalAuthoringFormat("single-markdown");
        Assert.True(fOk.IsSuccess);
        Assert.Equal(DraftAuthoringFormat.SingleMarkdown, fOk.Value);
        Assert.False(DraftEnumParser.ParseOptionalAuthoringFormat("yaml").IsSuccess);

        var wOk = DraftEnumParser.ParseOptionalWorkflowMode("live_agent");
        Assert.True(wOk.IsSuccess);
        Assert.Equal(DraftWorkflowMode.LiveAgent, wOk.Value);

        var wBad = DraftEnumParser.ParseOptionalWorkflowMode("AgentAssisted");
        Assert.False(wBad.IsSuccess);
        Assert.Equal(ErrorType.Validation, wBad.Error!.Type);
        Assert.Equal("Draft.InvalidEnumValue", wBad.Error.Code);
    }

    [Fact]
    public void MutableWorkingDirectoryProvider_ValidatesAndUpdatesActiveDirectory()
    {
        var initial = _fx.SubDir("initial_ws");
        var next = _fx.SubDir("next_ws");
        var provider = new MutableWorkingDirectoryProvider(initial);

        Assert.Equal(Path.GetFullPath(initial), provider.ActiveDirectory);
        Assert.Equal(Path.GetFullPath(initial), provider.GetCurrentDirectory());

        var bad = provider.SetActiveDirectory(Path.Combine(_fx.TempRoot, "does_not_exist"));
        Assert.False(bad.IsSuccess);
        Assert.Equal(ErrorType.Validation, bad.Error!.Type);
        Assert.Equal(Path.GetFullPath(initial), provider.ActiveDirectory);

        var ok = provider.SetActiveDirectory(next);
        Assert.True(ok.IsSuccess);
        Assert.Equal(Path.GetFullPath(next), provider.ActiveDirectory);
        Assert.Equal(Path.Combine(Path.GetFullPath(next), "assets", "fig.png"), provider.NormalizeDirectoryPath("assets/fig.png"));
    }

    [Fact]
    public void ProcessMelomgAdapter_ResolvesSiblingInnoSetupInstallPath()
    {
        var installRoot = _fx.SubDir("MeloberryInstall");
        var guiDir = Directory.CreateDirectory(Path.Combine(installRoot, "GUI")).FullName;
        var melomgDir = Directory.CreateDirectory(Path.Combine(installRoot, "MELOMG")).FullName;
        var siblingExe = Path.Combine(melomgDir, "melomg.exe");
        File.WriteAllText(siblingExe, string.Empty);

        var resolved = ProcessMelomgAdapter.ResolveExecutablePath(
            configuredPath: null,
            baseDirectory: guiDir,
            envExecutable: null,
            pathVariable: null);

        Assert.Equal(Path.GetFullPath(siblingExe), resolved);

        var customExe = Path.Combine(_fx.SubDir("custom_melomg"), "melomg.exe");
        File.WriteAllText(customExe, string.Empty);
        var configuredResolved = ProcessMelomgAdapter.ResolveExecutablePath(
            configuredPath: customExe,
            baseDirectory: guiDir,
            envExecutable: null,
            pathVariable: null);

        Assert.Equal(Path.GetFullPath(customExe), configuredResolved);
    }
}
