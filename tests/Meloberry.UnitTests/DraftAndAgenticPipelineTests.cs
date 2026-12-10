using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Meloberry.Application.AgentBridge;
using Meloberry.Application.Analytics;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Application.Orchestration;
using Meloberry.Application.WebApp;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.AgentBridge;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Presets;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure;
using Meloberry.Infrastructure.AgentBridge;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Media;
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
        Assert.Empty(draft.Components);

        // Seed an article and quiz component for mutation tests
        var preset = BuiltInPresetsCatalog.All[0];
        draft = WorkspaceDraft.Rehydrate(new WorkspaceDraftSnapshot(
            Container: preset.Container,
            Title: preset.Name,
            Description: preset.Description,
            Components: preset.Components), _fx.WorkDir);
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

        // Legacy pc-draft.json migration on read (including legacy standaloneArticle container)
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
        Assert.Equal(BlueprintContainerKind.Session, loaded.Value.Draft.Container);
        Assert.Single(loaded.Value.Draft.Components!);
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
            Container: BlueprintContainerKind.Session,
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
        Assert.Contains("\"session\"", draftJsonOnDisk);
        Assert.Contains("\"direct\"", draftJsonOnDisk);
        Assert.Contains("\"markdownFile\"", draftJsonOnDisk);
        Assert.Contains("\"imageFile\"", draftJsonOnDisk);
        Assert.DoesNotContain("\"Session\"", draftJsonOnDisk);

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
              "container": "session",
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
        Assert.Equal(9, initial.Value.Presets.Count(p => p.Container == BlueprintContainerKind.Session));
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
          "container": "session",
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
        var seedPreset = await applyPreset.HandleAsync(new ApplyPresetCommand("session-standard-study", WorkspacePath: ws));
        Assert.True(seedPreset.IsSuccess, seedPreset.Error?.Description);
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
        Assert.Equal(BlueprintContainerKind.Session, okWf.Value.Draft.Container);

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

        var applyPreset = scope.ServiceProvider.GetRequiredService<ApplyPresetHandler>();
        var ws = _fx.SubDir("draft_mode_and_link");
        await TestAssets.WritePngAsync(Path.Combine(ws, "card_fig.png"));
        Assert.True((await applyPreset.HandleAsync(new ApplyPresetCommand("session-standard-study", WorkspacePath: ws))).IsSuccess);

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

        var cOk = DraftEnumParser.ParseOptionalContainer("session");
        Assert.True(cOk.IsSuccess);
        Assert.Equal(BlueprintContainerKind.Session, cOk.Value);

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

    [Fact]
    public void ProcessMelomgAdapter_ResolvesNestedAndRegistryInstallDirsWithCorrectPrecedence()
    {
        var installRoot = _fx.SubDir("UnifiedMeloberry");
        var nestedMelomgDir = Directory.CreateDirectory(Path.Combine(installRoot, "MELOMG")).FullName;
        var nestedExe = Path.Combine(nestedMelomgDir, "melomg.exe");
        File.WriteAllText(nestedExe, string.Empty);

        // Nested {BaseDir}\MELOMG\melomg.exe resolves first
        var resolvedNested = ProcessMelomgAdapter.ResolveExecutablePath(
            configuredPath: null,
            baseDirectory: installRoot,
            envExecutable: null,
            pathVariable: null,
            registryInstallDirectories: []);
        Assert.Equal(Path.GetFullPath(nestedExe), resolvedNested);

        // When no local/sibling MELOMG exists, registry install dir beats PATH
        var isolatedBase = _fx.SubDir("IsolatedMeloberry");
        var regDir = _fx.SubDir("RegistryMelomg");
        var regExe = Path.Combine(regDir, "melomg.exe");
        File.WriteAllText(regExe, string.Empty);

        var pathDir = _fx.SubDir("PathMelomg");
        var pathExe = Path.Combine(pathDir, "melomg.exe");
        File.WriteAllText(pathExe, string.Empty);

        var resolvedFromRegistry = ProcessMelomgAdapter.ResolveExecutablePath(
            configuredPath: null,
            baseDirectory: isolatedBase,
            envExecutable: null,
            pathVariable: pathDir,
            registryInstallDirectories: [regDir]);
        Assert.Equal(Path.GetFullPath(regExe), resolvedFromRegistry);

        // When registry install dir has no melomg.exe, falls back to PATH
        var emptyRegDir = _fx.SubDir("EmptyRegistryMelomg");
        var resolvedFromPath = ProcessMelomgAdapter.ResolveExecutablePath(
            configuredPath: null,
            baseDirectory: isolatedBase,
            envExecutable: null,
            pathVariable: pathDir,
            registryInstallDirectories: [emptyRegDir]);
        Assert.Equal(Path.GetFullPath(pathExe), resolvedFromPath);
    }
}

public sealed class Phase2WorkflowEnginesTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_phase2");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task ActivateWorkspace_GeneratesAgentsMdAndControlBat_SupportsContainerSwitchAndIdempotency()
    {
        var fakeCliDir = _fx.SubDir("fake_cli");
        var fakeCliExe = Path.Combine(fakeCliDir, "mby.exe");
        await File.WriteAllTextAsync(fakeCliExe, "stub");

        using var sp = _fx.CreateProvider(configure: services =>
        {
            services.AddInfrastructure(opts =>
            {
                opts.AppDataDirectory = _fx.AppDataDir;
                opts.CliExecutablePath = fakeCliExe;
            });
        });

        using var scope = sp.CreateScope();
        var activate = scope.ServiceProvider.GetRequiredService<ActivateWorkspaceHandler>();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateDraftHandler>();

        var ws = Path.Combine(_fx.WorkDir, "new_activated_ws");
        Assert.False(Directory.Exists(ws));

        var res1 = await activate.HandleAsync(new ActivateWorkspaceCommand(
            WorkspacePath: ws,
            Container: BlueprintContainerKind.Session,
            Title: "Renal Physiology",
            Description: "Nephron transport and diuretics"));

        Assert.True(res1.IsSuccess, res1.Error?.Description);
        Assert.True(Directory.Exists(ws));
        Assert.True(File.Exists(res1.Value.AgentsMdPath));
        Assert.True(res1.Value.CliResolved || res1.Value.CliPath is null);
        Assert.True(res1.Value.CliResolved);
        Assert.Equal(Path.GetFullPath(fakeCliExe), res1.Value.CliPath);
        Assert.Equal(BlueprintContainerKind.Session, res1.Value.Draft.Container);
        Assert.Equal("Renal Physiology", res1.Value.Draft.Title);
        Assert.True(res1.Value.Draft.AgentsMdExists);

        var agentsMd = await File.ReadAllTextAsync(res1.Value.AgentsMdPath!);
        Assert.Contains("mby", agentsMd);
        Assert.Contains("## 5. Live CLI & Workspace Sync Workflow", agentsMd);
        Assert.Contains("events.jsonl", agentsMd);
        Assert.Contains("draft sync ./session.yaml", agentsMd);
        Assert.True(File.Exists(Path.Combine(ws, "mby_builder.py")));
        Assert.True(File.Exists(Path.Combine(ws, "docs", "INDEX.md")));
        Assert.True(File.Exists(Path.Combine(ws, "docs", "python-sdk.md")));

        // Add custom component then re-activate idempotently â€” existing components must survive
        var addComp = await mutate.HandleAsync(new MutateDraftCommand(
            Op: "add-comp",
            WorkspacePath: ws,
            ComponentKind: BlueprintComponentKind.Quiz,
            Title: "Diuretics Drill"));
        Assert.True(addComp.IsSuccess, addComp.Error?.Description);
        var countBefore = addComp.Value.Draft.Components!.Count;

        var res2 = await activate.HandleAsync(new ActivateWorkspaceCommand(WorkspacePath: ws));
        Assert.True(res2.IsSuccess, res2.Error?.Description);
        Assert.Equal(countBefore, res2.Value.Draft.Components!.Count);
        Assert.Equal("Renal Physiology", res2.Value.Draft.Title);

        // Activating a fresh session defaults to an empty component list
        var emptyWs = Path.Combine(_fx.WorkDir, "empty_session_ws");
        var resEmpty = await activate.HandleAsync(new ActivateWorkspaceCommand(
            WorkspacePath: emptyWs,
            Container: BlueprintContainerKind.Session,
            Title: "Pharmacology Rapid Quiz"));
        Assert.True(resEmpty.IsSuccess, resEmpty.Error?.Description);
        Assert.Equal(BlueprintContainerKind.Session, resEmpty.Value.Draft.Container);
        Assert.Empty(resEmpty.Value.Draft.Components!);
    }

    [Fact]
    public void CliExecutableResolver_RespectsLookupPrecedenceIncludingSiblingCliInstallDir()
    {
        var root = _fx.SubDir("install_root");
        var guiDir = Directory.CreateDirectory(Path.Combine(root, "GUI")).FullName;
        var cliDir = Directory.CreateDirectory(Path.Combine(root, "CLI")).FullName;
        var pathDir = Directory.CreateDirectory(Path.Combine(root, "path_bin")).FullName;

        var pathMby = Path.Combine(pathDir, "mby.exe");
        File.WriteAllText(pathMby, "path");
        Assert.Equal(pathMby, WorkspaceAgentBridgeWriter.ResolveCliExecutablePath(null, guiDir, null, pathDir));

        var siblingCliMby = Path.Combine(cliDir, "mby.exe");
        File.WriteAllText(siblingCliMby, "cli");
        Assert.Equal(siblingCliMby, WorkspaceAgentBridgeWriter.ResolveCliExecutablePath(null, guiDir, null, pathDir));

        var appDir = Directory.CreateDirectory(Path.Combine(root, "app")).FullName;
        var versionedCli = Path.Combine(appDir, "mby-cli-0.3.0.exe");
        File.WriteAllText(versionedCli, "versioned");
        Assert.Equal(versionedCli, WorkspaceAgentBridgeWriter.ResolveCliExecutablePath(null, guiDir, null, pathDir));

        var envMby = Path.Combine(_fx.SubDir("env_bin"), "mby.exe");
        File.WriteAllText(envMby, "env");
        Assert.Equal(envMby, WorkspaceAgentBridgeWriter.ResolveCliExecutablePath(null, guiDir, envMby, pathDir));

        var explicitMby = Path.Combine(_fx.SubDir("explicit_bin"), "mby.exe");
        File.WriteAllText(explicitMby, "explicit");
        Assert.Equal(explicitMby, WorkspaceAgentBridgeWriter.ResolveCliExecutablePath(explicitMby, guiDir, envMby, pathDir));
    }

    [Fact]
    public void CliExecutableResolver_ResolvesExtensionlessUnixMbyAcrossPathSiblingAndVersionedAppDir()
    {
        var root = _fx.SubDir("unix_install_root");
        var guiDir = Directory.CreateDirectory(Path.Combine(root, "GUI")).FullName;
        var cliDir = Directory.CreateDirectory(Path.Combine(root, "CLI")).FullName;
        var pathDir = Directory.CreateDirectory(Path.Combine(root, "path_bin")).FullName;

        var pathMby = Path.Combine(pathDir, "mby");
        File.WriteAllText(pathMby, "path");
        Assert.Equal(pathMby, WorkspaceAgentBridgeWriter.ResolveCliExecutablePath(null, guiDir, null, pathDir, isWindows: false));

        var siblingCliMby = Path.Combine(cliDir, "mby");
        File.WriteAllText(siblingCliMby, "cli");
        Assert.Equal(siblingCliMby, WorkspaceAgentBridgeWriter.ResolveCliExecutablePath(null, guiDir, null, pathDir, isWindows: false));

        var appDir = Directory.CreateDirectory(Path.Combine(root, "app")).FullName;
        var versionedCli = Path.Combine(appDir, "mby-cli-0.4.0");
        File.WriteAllText(versionedCli, "versioned");
        Assert.Equal(versionedCli, WorkspaceAgentBridgeWriter.ResolveCliExecutablePath(null, guiDir, null, pathDir, isWindows: false));
    }

    [Fact]
    public async Task FileSystemWorkspaceSignalWatcher_PublishesExternalSignals_SuppressesGuiEchoes_AndCatchesDirectDraftEdits()
    {
        var ws = _fx.SubDir("watched_ws");
        var bus = new InMemoryWorkspaceEventBus();
        var draftEvents = new ConcurrentQueue<DraftUpdatedEvent>();
        var webEvents = new ConcurrentQueue<WebAppBuiltEvent>();
        using var sub1 = bus.SubscribeDraftUpdated(e => draftEvents.Enqueue(e));
        using var sub2 = bus.SubscribeWebAppBuilt(e => webEvents.Enqueue(e));

        using var watcher = new FileSystemWorkspaceSignalWatcher(bus, debounceMs: 120);
        watcher.Watch(ws);
        Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(ws)), watcher.WatchedDirectory);

        var metadataProvider = new AssemblyHostMetadataProvider(typeof(Phase2WorkflowEnginesTests).Assembly, "mby");
        var writer = new FileBuildSignalWriter(metadataProvider);

        // 1. Self-originated GUI signal + companion draft.json write must NOT echo
        var mbyDir = Path.Combine(ws, ".meloberry");
        Directory.CreateDirectory(mbyDir);
        await File.WriteAllTextAsync(Path.Combine(mbyDir, "draft.json"), """{"title":"From GUI"}""");
        await writer.WriteDraftUpdatedSignalAsync(new DraftSignalRequest(
            WorkspacePath: ws,
            Op: "patch-meta",
            Summary: "GUI title update",
            Source: "gui",
            SignalDirectory: ws));

        await Task.Delay(350);
        Assert.Empty(draftEvents);

        // 2. External agent draft_updated signal triggers DraftUpdatedEvent
        await File.WriteAllTextAsync(Path.Combine(mbyDir, "draft.json"), """{"title":"From Agent"}""");
        await writer.WriteDraftUpdatedSignalAsync(new DraftSignalRequest(
            WorkspacePath: ws,
            Op: "add-spec",
            Summary: "Added callout block",
            TargetComponentId: "a1",
            TargetSpecId: "callout_1",
            Source: "agent",
            SignalDirectory: ws));

        var gotDraft = await WaitUntilAsync(() => !draftEvents.IsEmpty, TimeSpan.FromSeconds(4));
        Assert.True(gotDraft, "Expected DraftUpdatedEvent from external .meloberry/events.jsonl");
        Assert.True(draftEvents.TryDequeue(out var draftEvt));
        Assert.Equal("add-spec", draftEvt.Op);
        Assert.Equal("a1", draftEvt.TargetComponentId);
        Assert.Equal("callout_1", draftEvt.TargetSpecId);
        Assert.Equal("agent", draftEvt.Source);

        // Wait briefly to confirm companion draft.json did not double-fire
        await Task.Delay(180);
        Assert.Empty(draftEvents);

        // 3. External webapp_built signal triggers WebAppBuiltEvent
        var fakeWebOut = _fx.SubDir("watched_web_out");
        await writer.WriteWebAppBuiltSignalAsync(new BuildSignalRequest(
            WorkspaceId: "Session_123",
            StorageDirectory: ws,
            WebOutputDirectory: fakeWebOut,
            Title: "Cardio Deck",
            SignalDirectory: ws,
            Source: "cli"));

        var gotWeb = await WaitUntilAsync(() => !webEvents.IsEmpty, TimeSpan.FromSeconds(4));
        Assert.True(gotWeb, "Expected WebAppBuiltEvent from external .meloberry/events.jsonl");
        Assert.True(webEvents.TryDequeue(out var webEvt));
        Assert.Equal("Session_123", webEvt.WorkspaceId);
        Assert.Equal("Cardio Deck", webEvt.Title);

        // 4. Direct external edit to .meloberry/draft.json without writing .meloberry/events.jsonl triggers fallback event
        await File.WriteAllTextAsync(Path.Combine(mbyDir, "draft.json"), """{"title":"Direct External Edit"}""");
        var gotFallback = await WaitUntilAsync(() => !draftEvents.IsEmpty, TimeSpan.FromSeconds(4));
        Assert.True(gotFallback, "Expected fallback DraftUpdatedEvent on direct .meloberry/draft.json edit");
        Assert.True(draftEvents.TryDequeue(out var fallbackEvt));
        Assert.Equal("external-file", fallbackEvt.Op);
    }

    [Fact]
    public async Task FinalizeDraft_ExportsWebApp_Mbypkg_AndBoth_AndParsesExportTargetStrictly()
    {
        Assert.Equal(DraftExportTarget.WebApp, DraftEnumParser.ParseOptionalExportTarget("webApp").Value);
        Assert.Equal(DraftExportTarget.Mbypkg, DraftEnumParser.ParseOptionalExportTarget("mbypkg").Value);
        Assert.Equal(DraftExportTarget.Both, DraftEnumParser.ParseOptionalExportTarget("both").Value);
        Assert.False(DraftEnumParser.ParseOptionalExportTarget("pdf").IsSuccess);

        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateDraftHandler>();
        var finalize = scope.ServiceProvider.GetRequiredService<FinalizeDraftHandler>();

        var ws = _fx.SubDir("finalize_dual_ws");
        await SeedReadySessionDraftAsync(ws, mutate);

        // 1. WebApp only
        var webOut = _fx.SubDir("out_webapp_only");
        var webOnlyRes = await finalize.HandleAsync(new FinalizeDraftCommand(
            WorkspacePath: ws,
            OutputDirectory: webOut,
            ExportTarget: DraftExportTarget.WebApp,
            IncludeAllThemes: true));
        Assert.True(webOnlyRes.IsSuccess, webOnlyRes.Error?.Description);
        Assert.True(File.Exists(webOnlyRes.Value.IndexHtmlPath));
        Assert.Null(webOnlyRes.Value.PackagePath);
        Assert.Equal(DraftExportTarget.WebApp, webOnlyRes.Value.ExportTarget);

        // 2. Mbypkg only
        var pkgOnlyPath = Path.Combine(_fx.SubDir("out_pkg_only"), "study.mbypkg");
        var pkgOnlyRes = await finalize.HandleAsync(new FinalizeDraftCommand(
            WorkspacePath: ws,
            ExportTarget: DraftExportTarget.Mbypkg,
            PackageOutputPath: pkgOnlyPath,
            TargetPlatform: "android",
            IncludeLayout: true));
        Assert.True(pkgOnlyRes.IsSuccess, pkgOnlyRes.Error?.Description);
        Assert.Equal(string.Empty, pkgOnlyRes.Value.WebAppDirectory);
        Assert.Equal(string.Empty, pkgOnlyRes.Value.IndexHtmlPath);
        Assert.NotNull(pkgOnlyRes.Value.PackagePath);
        Assert.True(File.Exists(pkgOnlyRes.Value.PackagePath));
        Assert.Equal(DraftExportTarget.Mbypkg, pkgOnlyRes.Value.ExportTarget);

        // 3. Both WebApp + Mbypkg
        var bothWebOut = _fx.SubDir("out_both_web");
        var bothPkgPath = Path.Combine(_fx.SubDir("out_both_pkg"), "study_both.mbypkg");
        var bothRes = await finalize.HandleAsync(new FinalizeDraftCommand(
            WorkspacePath: ws,
            OutputDirectory: bothWebOut,
            IncludeAllThemes: true,
            ExportTarget: DraftExportTarget.Both,
            PackageOutputPath: bothPkgPath,
            TargetPlatform: "desktop"));
        Assert.True(bothRes.IsSuccess, bothRes.Error?.Description);
        Assert.True(File.Exists(bothRes.Value.IndexHtmlPath));
        Assert.NotNull(bothRes.Value.PackagePath);
        Assert.True(File.Exists(bothRes.Value.PackagePath));
        Assert.Equal(DraftExportTarget.Both, bothRes.Value.ExportTarget);
    }

    [Fact]
    public async Task OpenPackageForEditing_RejectsNonMbypkg_AndRoundTripsSessionAndQuizPreservingOrderContentAndAssets()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateDraftHandler>();
        var finalize = scope.ServiceProvider.GetRequiredService<FinalizeDraftHandler>();
        var openForEdit = scope.ServiceProvider.GetRequiredService<OpenPackageForEditingHandler>();

        // Reject non-.mbypkg extension
        var badFile = Path.Combine(_fx.WorkDir, "notes.zip");
        await File.WriteAllTextAsync(badFile, "not a package");
        var badRes = await openForEdit.HandleAsync(new OpenPackageForEditingCommand(badFile));
        Assert.False(badRes.IsSuccess);
        Assert.Equal("Package.InvalidExtension", badRes.Error!.Code);

        // Build rich session with image asset + article blocks + quiz questions -> export .mbypkg
        var srcWs = _fx.SubDir("src_roundtrip_ws");
        await SeedReadySessionDraftAsync(srcWs, mutate);
        var exportedPkg = Path.Combine(_fx.SubDir("exported_pkgs"), "cardio.mbypkg");
        var firstExport = await finalize.HandleAsync(new FinalizeDraftCommand(
            WorkspacePath: srcWs,
            ExportTarget: DraftExportTarget.Mbypkg,
            PackageOutputPath: exportedPkg));
        Assert.True(firstExport.IsSuccess, firstExport.Error?.Description);

        // Reopen .mbypkg into a fresh edit workspace with Agent Bridge enabled
        var editWs = _fx.SubDir("edit_roundtrip_ws");
        var openRes = await openForEdit.HandleAsync(new OpenPackageForEditingCommand(
            PackagePath: firstExport.Value.PackagePath!,
            WorkingDirectory: editWs,
            ActivateAgentBridge: true));

        Assert.True(openRes.IsSuccess, openRes.Error?.Description);
        Assert.Equal(BlueprintContainerKind.Session, openRes.Value.Draft.Container);
        Assert.Equal("Cardiovascular Physiology", openRes.Value.Draft.Title);
        Assert.True(openRes.Value.CopiedAssetCount >= 1);
        Assert.True(File.Exists(openRes.Value.AgentsMdPath));
        Assert.True(openRes.Value.CliResolved || openRes.Value.CliPath is null);

        var comps = openRes.Value.Draft.Components!;
        Assert.Equal(2, comps.Count);
        Assert.Equal(BlueprintComponentKind.Article, comps[0].Kind);
        Assert.Equal("Hemodynamics", comps[0].Title);
        Assert.Equal(BlueprintComponentKind.Quiz, comps[1].Kind);
        Assert.Equal("Rapid Check", comps[1].Title);

        var articleItems = comps[0].OrderedItems!;
        Assert.Equal(["text", "callout", "image"], articleItems.Select(i => i.Topic).ToArray());
        Assert.Equal(BlueprintContentMode.ImageFile, articleItems[2].Content?.Mode);
        Assert.False(string.IsNullOrWhiteSpace(articleItems[2].Content?.ImagePath));
        Assert.True(File.Exists(Path.Combine(editWs, articleItems[2].Content!.ImagePath!.Replace('/', Path.DirectorySeparatorChar))));

        var quizItems = comps[1].OrderedItems!;
        Assert.Equal(["mcq", "flashcard"], quizItems.Select(i => i.Topic).ToArray());

        // Mutate the reopened draft (reorder components and add a new text block) and re-finalize to a new .mbypkg
        var addExtra = await mutate.HandleAsync(new MutateDraftCommand(
            Op: "add-spec",
            WorkspacePath: editWs,
            ComponentId: comps[0].Id,
            Topic: "text",
            ContentMode: BlueprintContentMode.RawText,
            RawText: "Added after reopening package for edit."));
        Assert.True(addExtra.IsSuccess, addExtra.Error?.Description);

        var moveQuizFirst = await mutate.HandleAsync(new MutateDraftCommand(
            Op: "move-comp",
            WorkspacePath: editWs,
            ComponentId: comps[1].Id,
            TargetIndex: 0));
        Assert.True(moveQuizFirst.IsSuccess, moveQuizFirst.Error?.Description);

        var reExportPkg = Path.Combine(_fx.SubDir("reexported_pkgs"), "cardio_v2.mbypkg");
        var secondExport = await finalize.HandleAsync(new FinalizeDraftCommand(
            WorkspacePath: editWs,
            ExportTarget: DraftExportTarget.Mbypkg,
            PackageOutputPath: reExportPkg));
        Assert.True(secondExport.IsSuccess, secondExport.Error?.Description);
        Assert.True(File.Exists(secondExport.Value.PackagePath));

        // Open v2 package and verify new order and added block survived round-trip
        var verifyWs = _fx.SubDir("verify_v2_ws");
        var openV2 = await openForEdit.HandleAsync(new OpenPackageForEditingCommand(
            PackagePath: secondExport.Value.PackagePath!,
            WorkingDirectory: verifyWs));
        Assert.True(openV2.IsSuccess, openV2.Error?.Description);
        Assert.Equal(BlueprintComponentKind.Quiz, openV2.Value.Draft.Components![0].Kind);
        Assert.Equal(BlueprintComponentKind.Article, openV2.Value.Draft.Components![1].Kind);
        Assert.Equal(4, openV2.Value.Draft.Components![1].OrderedItems!.Count);
        Assert.Contains("Added after reopening package for edit.", openV2.Value.Draft.Components![1].OrderedItems![3].Content?.RawText);
    }

    [Fact]
    public async Task OpenViewerTarget_ServesWebAppDirectoryAndMbypkg_AndCleansUpTempDirectoryOnClose()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateDraftHandler>();
        var finalize = scope.ServiceProvider.GetRequiredService<FinalizeDraftHandler>();
        var openViewer = scope.ServiceProvider.GetRequiredService<OpenViewerTargetHandler>();
        var closeViewer = scope.ServiceProvider.GetRequiredService<CloseViewerTargetHandler>();

        // Error validations
        var emptyDir = _fx.SubDir("not_a_webapp");
        var idxErr = await openViewer.HandleAsync(new OpenViewerTargetCommand(emptyDir));
        Assert.False(idxErr.IsSuccess);
        Assert.Equal("Viewer.IndexNotFound", idxErr.Error!.Code);

        var missingRes = await openViewer.HandleAsync(new OpenViewerTargetCommand(Path.Combine(_fx.WorkDir, "missing.mbypkg")));
        Assert.False(missingRes.IsSuccess);
        Assert.Equal("Viewer.TargetNotFound", missingRes.Error!.Code);

        var wrongFile = Path.Combine(_fx.WorkDir, "readme.txt");
        await File.WriteAllTextAsync(wrongFile, "hello");
        var unsupportedRes = await openViewer.HandleAsync(new OpenViewerTargetCommand(wrongFile));
        Assert.False(unsupportedRes.IsSuccess);
        Assert.Equal("Viewer.UnsupportedTarget", unsupportedRes.Error!.Code);

        // Build both a WebApp directory and a .mbypkg
        var ws = _fx.SubDir("viewer_src_ws");
        await SeedReadySessionDraftAsync(ws, mutate);
        var webOut = _fx.SubDir("viewer_web_out");
        var pkgPath = Path.Combine(_fx.SubDir("viewer_pkg_out"), "viewer_deck.mbypkg");
        var fin = await finalize.HandleAsync(new FinalizeDraftCommand(
            WorkspacePath: ws,
            OutputDirectory: webOut,
            IncludeAllThemes: true,
            ExportTarget: DraftExportTarget.Both,
            PackageOutputPath: pkgPath));
        Assert.True(fin.IsSuccess, fin.Error?.Description);

        using var http = new HttpClient();

        // 1. Open WebApp directory directly
        var openWeb = await openViewer.HandleAsync(new OpenViewerTargetCommand(webOut));
        Assert.True(openWeb.IsSuccess, openWeb.Error?.Description);
        Assert.Equal(ViewerTargetKind.WebAppDirectory, openWeb.Value.TargetKind);
        Assert.False(openWeb.Value.IsEphemeral);

        var webResp = await http.GetAsync(openWeb.Value.Url);
        Assert.Equal(HttpStatusCode.OK, webResp.StatusCode);
        var webHtml = await webResp.Content.ReadAsStringAsync();
        Assert.Contains("<!DOCTYPE html", webHtml, StringComparison.OrdinalIgnoreCase);

        // 2. Switch to .mbypkg target â€” serves ephemeral WebApp and creates temp dir
        var openPkg = await openViewer.HandleAsync(new OpenViewerTargetCommand(fin.Value.PackagePath!));
        Assert.True(openPkg.IsSuccess, openPkg.Error?.Description);
        Assert.Equal(ViewerTargetKind.Mbypkg, openPkg.Value.TargetKind);
        Assert.True(openPkg.Value.IsEphemeral);
        Assert.Equal("Cardiovascular Physiology", openPkg.Value.Title);

        var ephemeralWebRoot = openPkg.Value.ServedRootPath;
        var ephemeralParentRoot = Directory.GetParent(ephemeralWebRoot)!.FullName;
        Assert.True(Directory.Exists(ephemeralParentRoot));

        var pkgResp = await http.GetAsync(openPkg.Value.Url);
        Assert.Equal(HttpStatusCode.OK, pkgResp.StatusCode);
        var pkgHtml = await pkgResp.Content.ReadAsStringAsync();
        Assert.Contains("Cardiovascular Physiology", pkgHtml, StringComparison.OrdinalIgnoreCase);

        // 3. Close viewer â€” stops server and deletes ephemeral temp folder
        var closed = await closeViewer.HandleAsync();
        Assert.True(closed.IsSuccess);
        Assert.True(closed.Value);
        Assert.False(Directory.Exists(ephemeralParentRoot));
    }

    private static async Task SeedReadySessionDraftAsync(string ws, MutateDraftHandler mutate)
    {
        var assetsDir = Path.Combine(ws, "assets");
        Directory.CreateDirectory(assetsDir);
        await File.WriteAllBytesAsync(Path.Combine(assetsDir, "heart.png"), ScaffoldGenerator.PlaceholderPngBytes);

        // Start from a clean, deterministic two-component draft via ReplaceDraft or MutateDraft
        var patch = await mutate.HandleAsync(new MutateDraftCommand(
            Op: "patch-meta",
            WorkspacePath: ws,
            Title: "Cardiovascular Physiology",
            HasTitle: true,
            Description: "Core hemodynamics module",
            HasDescription: true,
            Container: BlueprintContainerKind.Session));
        Assert.True(patch.IsSuccess, patch.Error?.Description);

        // Remove default preset components to build deterministic components
        foreach (var existing in patch.Value.Draft.Components!.ToList())
        {
            var rm = await mutate.HandleAsync(new MutateDraftCommand(
                Op: "rm-comp",
                WorkspacePath: ws,
                ComponentId: existing.Id));
            Assert.True(rm.IsSuccess, rm.Error?.Description);
        }

        var addArt = await mutate.HandleAsync(new MutateDraftCommand(
            Op: "add-comp",
            WorkspacePath: ws,
            ComponentKind: BlueprintComponentKind.Article,
            Title: "Hemodynamics"));
        Assert.True(addArt.IsSuccess, addArt.Error?.Description);
        var artId = addArt.Value.TargetComponentId!;

        Assert.True((await mutate.HandleAsync(new MutateDraftCommand(
            Op: "add-spec",
            WorkspacePath: ws,
            ComponentId: artId,
            Topic: "text",
            ContentMode: BlueprintContentMode.RawText,
            RawText: "Cardiac output equals heart rate multiplied by stroke volume."))).IsSuccess);

        Assert.True((await mutate.HandleAsync(new MutateDraftCommand(
            Op: "add-spec",
            WorkspacePath: ws,
            ComponentId: artId,
            Topic: "callout",
            Subtype: "clinical",
            ContentMode: BlueprintContentMode.RawText,
            RawText: "Preload increases stroke volume via the Frank-Starling mechanism."))).IsSuccess);

        Assert.True((await mutate.HandleAsync(new MutateDraftCommand(
            Op: "add-spec",
            WorkspacePath: ws,
            ComponentId: artId,
            Topic: "image",
            ContentMode: BlueprintContentMode.ImageFile,
            ImagePath: "assets/heart.png",
            Caption: "Pressure-volume loop",
            AltText: "PV loop diagram"))).IsSuccess);

        var addQuiz = await mutate.HandleAsync(new MutateDraftCommand(
            Op: "add-comp",
            WorkspacePath: ws,
            ComponentKind: BlueprintComponentKind.Quiz,
            Title: "Rapid Check"));
        Assert.True(addQuiz.IsSuccess, addQuiz.Error?.Description);
        var quizId = addQuiz.Value.TargetComponentId!;

        Assert.True((await mutate.HandleAsync(new MutateDraftCommand(
            Op: "add-spec",
            WorkspacePath: ws,
            ComponentId: quizId,
            Topic: "mcq",
            ContentMode: BlueprintContentMode.RawText,
            RawText: """
                Which variable directly determines preload?
                - [x] End-diastolic volume
                - [ ] Systemic vascular resistance
                :::explanation
                Preload reflects ventricular wall stretch at the end of diastole.
                """))).IsSuccess);

        Assert.True((await mutate.HandleAsync(new MutateDraftCommand(
            Op: "add-spec",
            WorkspacePath: ws,
            ComponentId: quizId,
            Topic: "flashcard",
            ContentMode: BlueprintContentMode.RawText,
            RawText: """
                :::front
                Formula for Mean Arterial Pressure (MAP)?
                :::back
                MAP = DBP + 1/3 (SBP - DBP)
                """))).IsSuccess);
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> predicate, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (predicate())
                return true;
            await Task.Delay(25);
        }
        return predicate();
    }
}

public sealed class AgenticPipelineOverhaulTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_agentic_overhaul");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task All19TopicStarters_ParseAndValidateCleanly()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var schemaHandler = scope.ServiceProvider.GetRequiredService<GetSchemaHandler>();
        var specLoader = scope.ServiceProvider.GetRequiredService<IDeclarativeSpecLoader>();

        var schemaRes = await schemaHandler.HandleAsync(new GetSchemaQuery(["@content"], IncludeTemplates: true));
        Assert.True(schemaRes.IsSuccess, schemaRes.Error?.Description);
        var contentSchemas = schemaRes.Value.Schemas
            .Where(s => s.Category is "block" or "question")
            .ToList();
        Assert.Equal(19, contentSchemas.Count);

        foreach (var def in contentSchemas)
        {
            Assert.False(string.IsNullOrWhiteSpace(def.MarkdownHint), $"Missing MarkdownHint for '{def.Topic}'");
            Assert.False(string.IsNullOrWhiteSpace(def.MarkdownStarter), $"Missing MarkdownStarter for '{def.Topic}'");

            var wrapped = MarkdownSmartWrapper.SmartWrapSingleFragment(
                def.Topic, subtype: null, def.MarkdownStarter!, imagePath: null, caption: null, alt: null, out _);
            var parsed = await specLoader.ParseFragmentAsync(def.Topic, wrapped);
            Assert.True(parsed.IsSuccess, $"Topic '{def.Topic}' starter failed to parse: {parsed.Error?.Code} - {parsed.Error?.Description}");
        }
    }

    [Fact]
    public void MarkdownSmartWrapper_AvoidsDoubleFence_ReconcilesSubtype_AndReplacesPlaceholderImage()
    {
        // 1. Unwrapped fragment with :::explanation and single trailing ::: should NOT get double :::
        var unwrappedMcq = "Which ion?\n- [x] Na+\n- [ ] K+\n:::explanation\nRapid influx.\n:::";
        var wrappedMcq = MarkdownSmartWrapper.SmartWrapSingleFragment("mcq", "multi", unwrappedMcq, null, null, null, out _);
        Assert.StartsWith(":::mcq{multi=true}", wrappedMcq);
        Assert.False(wrappedMcq.EndsWith(":::\n:::"), $"Double closing fence detected:\n{wrappedMcq}");

        // 2. Pre-fenced :::mcq without {multi=true} reconciles draft subtype "multi"
        var preFenced = ":::mcq\nPick two:\n- [x] A\n- [x] B\n- [ ] C\n:::";
        var reconciled = MarkdownSmartWrapper.SmartWrapSingleFragment("mcq", "multi", preFenced, null, null, null, out _);
        Assert.StartsWith(":::mcq{multi=true}", reconciled);

        // 3. Pre-fenced :::diagram-explore with placeholder image replaces placeholder when real image is attached
        var preFencedDiagram = ":::diagram-explore{image=\"assets/placeholder.png\"}\nboxes:\n  - label: \"A\"\n    rect: [0.1, 0.1, 0.2, 0.2]\n:::";
        var withRealImg = MarkdownSmartWrapper.SmartWrapSingleFragment("diagram-explore", null, preFencedDiagram, "assets/heart.png", null, null, out _);
        Assert.Contains("image=\"assets/heart.png\"", withRealImg);
        Assert.DoesNotContain("assets/placeholder.png", withRealImg);
    }

    [Fact]
    public async Task MarkdownSpecParser_ProvidesActionableHintsForMcqBlockquoteAndStrayFence()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var specLoader = scope.ServiceProvider.GetRequiredService<IDeclarativeSpecLoader>();

        var badMcq = await specLoader.ParseFragmentAsync("mcq", ":::mcq\nStem?\n- [x] A\n- [ ] B\n> **Explanation:** No.\n:::");
        Assert.False(badMcq.IsSuccess);
        Assert.Equal("Markdown.InvalidMcq", badMcq.Error!.Code);
        Assert.Contains(":::explanation", badMcq.Error.Hint ?? string.Empty);

        var strayFence = await specLoader.LoadFromTextAsync("---\nkind: quiz\n---\n:::mcq\nStem?\n- [x] A\n- [ ] B\n:::explanation\nWhy.\n:::\n:::");
        Assert.False(strayFence.IsSuccess);
        Assert.Equal("Markdown.UnexpectedContentInQuiz", strayFence.Error!.Code);
        Assert.Contains("inline dividers", strayFence.Error.Hint ?? string.Empty);
    }

    [Fact]
    public async Task CheckDraftReadiness_ValidatesSyntax_And_FinalizePreservesFailedStage()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var activate = scope.ServiceProvider.GetRequiredService<ActivateWorkspaceHandler>();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateDraftHandler>();
        var readiness = scope.ServiceProvider.GetRequiredService<CheckDraftReadinessHandler>();
        var finalize = scope.ServiceProvider.GetRequiredService<FinalizeDraftHandler>();

        var ws = _fx.SubDir("readiness_syntax_ws");
        var act = await activate.HandleAsync(new ActivateWorkspaceCommand(ws, BlueprintContainerKind.Session, "Quiz"));
        Assert.True(act.IsSuccess, act.Error?.Description);
        var addComp = await mutate.HandleAsync(new MutateDraftCommand(Op: "add-comp", WorkspacePath: ws, ComponentKind: BlueprintComponentKind.Quiz, Title: "Quiz"));
        Assert.True(addComp.IsSuccess, addComp.Error?.Description);
        var qCompId = addComp.Value.TargetComponentId!;

        var addBad = await mutate.HandleAsync(new MutateDraftCommand(
            Op: "add-spec",
            WorkspacePath: ws,
            ComponentId: qCompId,
            Topic: "mcq",
            ContentMode: BlueprintContentMode.RawText,
            RawText: ":::mcq\nStem?\n- [x] A\n- [ ] B\n> **Explanation:** Invalid blockquote\n:::"));
        Assert.True(addBad.IsSuccess, addBad.Error?.Description);

        var readyRes = await readiness.HandleAsync(new CheckDraftReadinessQuery(ws));
        Assert.True(readyRes.IsSuccess, readyRes.Error?.Description);
        Assert.False(readyRes.Value.IsReady);
        Assert.Equal(1, readyRes.Value.InvalidSpecs);
        var badSpec = readyRes.Value.Components.First(c => c.ComponentId == qCompId).Specs.Single(s => s.SpecId == addBad.Value.TargetSpecId);
        Assert.False(badSpec.IsValid);
        Assert.Equal("Markdown.InvalidMcq", badSpec.ValidationErrorCode);

        var finRes = await finalize.HandleAsync(new FinalizeDraftCommand(ws, AllowPlaceholders: true));
        Assert.False(finRes.IsSuccess);
        Assert.Contains("Preserved staging files", finRes.Error!.Hint ?? string.Empty);
        var buildSrc = Path.Combine(ws, ".meloberry", "build-src");
        Assert.True(Directory.Exists(buildSrc));
        Assert.NotEmpty(Directory.GetDirectories(buildSrc, "stage_*"));
    }

    [Fact]
    public async Task AgentsMd_InMarkdownMode_IsCompactAndCliFirst()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var prime = scope.ServiceProvider.GetRequiredService<GetPrimeGuideHandler>();

        var res = await prime.HandleAsync(new GetPrimeGuideQuery(
            Topics: ["@content"],
            Container: "session",
            Format: "agents-md",
            AuthoringFormat: "markdownDirectory"));

        Assert.True(res.IsSuccess, res.Error?.Description);
        Assert.True(res.Value.Guide.Length < 16000, $"Expected compact AGENTS.md (<16KB), got {res.Value.Guide.Length} chars");
        Assert.Contains("mby_builder.py", res.Value.Guide);
        Assert.Contains("./docs/INDEX.md", res.Value.Guide);
        Assert.DoesNotContain("<details><summary>Example JSON</summary>", res.Value.Guide);
    }

    [Fact]
    public async Task BatchDraftMutations_DryRunRollback_Chaining_And_SyncDraftFromSource()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var activate = scope.ServiceProvider.GetRequiredService<ActivateWorkspaceHandler>();
        var batch = scope.ServiceProvider.GetRequiredService<BatchDraftMutationsHandler>();
        var getDraft = scope.ServiceProvider.GetRequiredService<GetDraftHandler>();
        var sync = scope.ServiceProvider.GetRequiredService<SyncDraftFromSourceHandler>();

        var ws = _fx.SubDir("batch_sync_ws");
        await activate.HandleAsync(new ActivateWorkspaceCommand(ws, BlueprintContainerKind.Session, "Initial"));

        // 1. Failing batch rolls back atomically (draft remains untouched)
        var badBatch = await batch.HandleAsync(new BatchDraftMutationsCommand(
            WorkspacePath: ws,
            Steps:
            [
                new DraftBatchStep("patch-meta", Title: "Should Not Persist"),
                new DraftBatchStep("add-comp", Kind: "quiz", Title: "Bad Quiz"),
                new DraftBatchStep("add-spec", ComponentId: "$prev.compId", Topic: "mcq", RawMarkdown: ":::mcq\nOnly one option\n- [x] A\n:::")
            ]));
        Assert.False(badBatch.IsSuccess);
        var afterFail = await getDraft.HandleAsync(new GetDraftQuery(ws));
        Assert.Equal("Initial", afterFail.Value.Draft.Title);
        Assert.Empty(afterFail.Value.Draft.Components!);

        // 2. Valid batch with $prev.compId chaining succeeds
        var goodBatch = await batch.HandleAsync(new BatchDraftMutationsCommand(
            WorkspacePath: ws,
            Steps:
            [
                new DraftBatchStep("patch-meta", Title: "Batch Title"),
                new DraftBatchStep("add-comp", Kind: "quiz", Title: "Quiz 1"),
                new DraftBatchStep("add-spec", ComponentId: "$prev.compId", Topic: "mcq", RawMarkdown: ":::mcq\nQ1?\n- [x] Yes\n- [ ] No\n:::explanation\nBecause.\n:::")
            ]));
        Assert.True(goodBatch.IsSuccess, goodBatch.Error?.Description);
        Assert.Equal(3, goodBatch.Value.StepsApplied);

        // 3. SyncDraftFromSource projects ./study_src/ while preserving WorkflowMode
        var studySrc = Path.Combine(ws, "study_src");
        Directory.CreateDirectory(studySrc);
        await File.WriteAllTextAsync(Path.Combine(studySrc, "_session.md"), "---\ntitle: Synced Title\ndescription: Synced desc\n---\n");
        await File.WriteAllTextAsync(Path.Combine(studySrc, "01_intro.md"), "# Intro\n\nHello synced world.\n");

        var syncRes = await sync.HandleAsync(new SyncDraftFromSourceCommand("./study_src", ws));
        Assert.True(syncRes.IsSuccess, syncRes.Error?.Description);
        Assert.Equal("Synced Title", syncRes.Value.Draft.Title);
        Assert.Single(syncRes.Value.Draft.Components!);
    }

    [Fact]
    public async Task FileBuildSignalWriter_AppendsEventsWithoutClobbering()
    {
        var ws = _fx.SubDir("signal_preserve_ws");
        var writer = new FileBuildSignalWriter(new AssemblyHostMetadataProvider(typeof(FileBuildSignalWriter).Assembly, "mby"));

        await writer.WriteWebAppBuiltSignalAsync(new BuildSignalRequest(
            WorkspaceId: "Session_1",
            StorageDirectory: ws,
            WebOutputDirectory: Path.Combine(ws, "dist_web"),
            Title: "Cardiac Deck",
            SignalDirectory: ws));

        var sigPath = await writer.WriteDraftUpdatedSignalAsync(new DraftSignalRequest(
            WorkspacePath: ws,
            Op: "add-spec",
            Summary: "Added mcq",
            SignalDirectory: ws));

        var lines = await File.ReadAllLinesAsync(sigPath);
        Assert.Equal(2, lines.Length);
        Assert.Contains("\"event\":\"webapp_built\"", lines[0]);
        Assert.Contains("\"workspaceId\":\"Session_1\"", lines[0]);
        Assert.Contains("\"title\":\"Cardiac Deck\"", lines[0]);
        Assert.Contains("\"event\":\"draft_updated\"", lines[1]);
        Assert.Contains("\"op\":\"add-spec\"", lines[1]);
    }

    [Fact]
    public async Task DraftContentValidator_ValidatesRelabel_Placeholders_And_SpotErrorSpans()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var validator = scope.ServiceProvider.GetRequiredService<IDraftContentValidator>();
        var ws = _fx.SubDir("validator_regressions_ws");
        await TestAssets.WritePngAsync(Path.Combine(ws, "assets", "fig.png"));

        var validRelabel = new BlueprintSpecInstance(
            Id: "relabel_1",
            Topic: "relabel",
            InstanceNumber: 1,
            Subtype: null,
            Content: new BlueprintContentSource(
                Mode: BlueprintContentMode.RawText,
                RawText: ":::relabel{image=\"assets/fig.png\"}\nboxes:\n  - label: \"Aorta\"\n    rect: [0.1, 0.1, 0.2, 0.2]\n:::"));

        var placeholderImgBlock = new BlueprintSpecInstance(
            Id: "image_1",
            Topic: "image",
            InstanceNumber: 1,
            Subtype: null,
            Content: new BlueprintContentSource(
                Mode: BlueprintContentMode.ImageFile,
                ImagePath: "assets/placeholder.png"));

        var badSpotError = new BlueprintSpecInstance(
            Id: "spot-error_1",
            Topic: "spot-error",
            InstanceNumber: 1,
            Subtype: null,
            Content: new BlueprintContentSource(
                Mode: BlueprintContentMode.RawText,
                RawText: ":::spot-error\nOnly [~~one~~ -> fix] candidate.\n:::"));

        var draft = WorkspaceDraft.Rehydrate(new WorkspaceDraftSnapshot(
            Container: BlueprintContainerKind.Session,
            Title: "Validator Test",
            AllowPlaceholdersOnFinalize: false,
            WorkingDirectory: ws,
            Components:
            [
                new BlueprintComponent("q1", BlueprintComponentKind.Quiz, "Quiz", [], [validRelabel, badSpotError]),
                new BlueprintComponent("a1", BlueprintComponentKind.Article, "Article", [], [placeholderImgBlock])
            ]));

        var issues = await validator.ValidateDraftAsync(draft, ws);
        Assert.DoesNotContain(issues, i => i.ErrorCode == "Lint.RelabelMissingImage");
        Assert.Contains(issues, i => i.ErrorCode is "Lint.SpotErrorSpans" or "Markdown.InvalidSpotError");
        Assert.Contains(issues, i => i.ErrorCode == "Draft.ImageNotFound");

        var draftAllowPlaceholders = WorkspaceDraft.Rehydrate(draft.ToSnapshot() with
        {
            AllowPlaceholdersOnFinalize = true,
            Components =
            [
                new BlueprintComponent("a1", BlueprintComponentKind.Article, "Article", [], [placeholderImgBlock]),
                new BlueprintComponent("q1", BlueprintComponentKind.Quiz, "Quiz", [], [validRelabel])
            ]
        });

        var placeholderIssues = await validator.ValidateDraftAsync(draftAllowPlaceholders, ws);
        Assert.Empty(placeholderIssues);
    }

    [Fact]
    public async Task SignalWatcher_TailsNewEventsFromEof_WatchesAssets_And_RollsBackTransaction()
    {
        var ws = _fx.SubDir("signal_watcher_regressions_ws");
        using var sp = _fx.CreateProvider();
        var bus = sp.GetRequiredService<IWorkspaceEventBus>();
        var builtEvents = new List<WebAppBuiltEvent>();
        var assetEvents = new List<WorkspaceAssetsUpdatedEvent>();
        using var sub1 = bus.SubscribeWebAppBuilt(e => builtEvents.Add(e));
        using var sub2 = bus.SubscribeAssetsUpdated(e => assetEvents.Add(e));

        var writer = new FileBuildSignalWriter(new AssemblyHostMetadataProvider(typeof(FileBuildSignalWriter).Assembly, "mby"));
        // Pre-existing event before Watch() must be ignored (EOF seeding)
        await writer.WriteWebAppBuiltSignalAsync(new BuildSignalRequest(
            WorkspaceId: "Session_Prior",
            StorageDirectory: ws,
            WebOutputDirectory: Path.Combine(ws, "prior_web"),
            Title: "Prior Deck",
            SignalDirectory: ws,
            Source: "cli"));

        using var watcher = new FileSystemWorkspaceSignalWatcher(bus, debounceMs: 25);
        watcher.Watch(ws);
        await Task.Delay(120);
        Assert.Empty(builtEvents);

        // Appending webapp_built followed immediately by draft_updated preserves BOTH events in .meloberry/events.jsonl
        await writer.WriteWebAppBuiltSignalAsync(new BuildSignalRequest(
            WorkspaceId: "Session_2",
            StorageDirectory: ws,
            WebOutputDirectory: Path.Combine(ws, "dist_web"),
            Title: "Renal Deck",
            SignalDirectory: ws,
            Source: "build"));

        await writer.WriteDraftUpdatedSignalAsync(new DraftSignalRequest(
            WorkspacePath: ws,
            Op: "sync",
            Summary: "Synced",
            SignalDirectory: ws,
            Source: "build"));

        await Task.Delay(220);
        Assert.Single(builtEvents);
        Assert.Equal("Session_2", builtEvents[0].WorkspaceId);
        Assert.Equal("Renal Deck", builtEvents[0].Title);

        // Direct asset file creation under assets/ emits debounced WorkspaceAssetsUpdatedEvent
        var assetsDir = Path.Combine(ws, "assets");
        Directory.CreateDirectory(assetsDir);
        await File.WriteAllBytesAsync(Path.Combine(assetsDir, "fig_cardiac.png"), [0x89, 0x50, 0x4E, 0x47]);
        await Task.Delay(450);
        Assert.Contains(assetEvents, e => e.ChangedRelativePaths.Any(p => p.Contains("fig_cardiac.png", StringComparison.OrdinalIgnoreCase)));

        // Transaction rollback should restore/remove .meloberry/events.jsonl
        var txMgr = sp.GetRequiredService<IChainTransactionManager>();
        var txWriter = new FileBuildSignalWriter(new AssemblyHostMetadataProvider(typeof(FileBuildSignalWriter).Assembly, "mby"), txMgr);
        var eventsPath = FileBuildSignalWriter.ResolveEventsFilePath(ws);
        using (var tx = txMgr.Begin())
        {
            await txWriter.WriteWebAppBuiltSignalAsync(new BuildSignalRequest(
                WorkspaceId: "Session_RolledBack",
                StorageDirectory: ws,
                WebOutputDirectory: Path.Combine(ws, "dist_rb"),
                Title: "Should Rollback",
                SignalDirectory: ws));
            Assert.Contains("Session_RolledBack", await File.ReadAllTextAsync(eventsPath));
            // Dispose without Commit -> Rollback
        }
        Assert.DoesNotContain("Session_RolledBack", await File.ReadAllTextAsync(eventsPath));
    }

    [Fact]
    public async Task SyncDraftFromSource_PreservesRichBlocksAndQuestions()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var activate = scope.ServiceProvider.GetRequiredService<ActivateWorkspaceHandler>();
        var sync = scope.ServiceProvider.GetRequiredService<SyncDraftFromSourceHandler>();

        var ws = _fx.SubDir("sync_rich_ws");
        await activate.HandleAsync(new ActivateWorkspaceCommand(ws, BlueprintContainerKind.Session, "Initial"));
        await TestAssets.WritePngAsync(Path.Combine(ws, "assets", "fig.png"));

        var studySrc = Path.Combine(ws, "study_src");
        Directory.CreateDirectory(studySrc);
        await File.WriteAllTextAsync(Path.Combine(studySrc, "_session.md"), "---\nkind: session\nname: Rich Sync\norder:\n  - 01_article.md\n  - 02_quiz.md\n---\n");
        await File.WriteAllTextAsync(Path.Combine(studySrc, "01_article.md"),
            "---\nkind: article\ntitle: Rich Article\n---\n\n" +
            ":::table{title=\"Electrolytes\"}\n| Ion | Value |\n| --- | --- |\n| Na+ | 140 |\n:::\n\n" +
            ":::diagram-explore{image=\"assets/fig.png\"}\nboxes:\n  - label: \"Valve\"\n    note: \"Mitral\"\n    rect: [0.1, 0.1, 0.2, 0.2]\n:::\n\n" +
            ":::reveal{title=\"Steps\"}\n> Step 1\nBody 1\n:::\n\n" +
            ":::link{id=\"card1\" title=\"Ref\"}\nSee details\n:::\n");
        await File.WriteAllTextAsync(Path.Combine(studySrc, "02_quiz.md"),
            "---\nkind: quiz\ntitle: Rich Quiz\n---\n\n" +
            ":::mcq{image=\"assets/fig.png\"}\nPick one\n- [x] A\n- [ ] B\n:::\n\n" +
            ":::flashcard\n:::front\n![](assets/fig.png)\nFront text\n:::back\nBack text\n:::\n\n" +
            ":::relabel{image=\"assets/fig.png\"}\nboxes:\n  - label: \"Aorta\"\n    rect: [0.1, 0.2, 0.3, 0.4]\n:::\n\n" +
            ":::spot-error\nThe [~~left~~ -> right] [ventricle] pumps.\n:::\n\n" +
            ":::case{title=\"Case 1\"}\nPatient stem.\n::::mcq\nSub Q?\n- [x] Yes\n- [ ] No\n::::\n:::\n");

        var syncRes = await sync.HandleAsync(new SyncDraftFromSourceCommand("./study_src", ws));
        Assert.True(syncRes.IsSuccess, syncRes.Error?.Description);

        var comps = syncRes.Value.Draft.Components!;
        Assert.Equal(2, comps.Count);

        var artItems = comps[0].OrderedItems!;
        Assert.Contains(artItems, i => i.Topic == "table" && i.Content!.RawText!.Contains("Electrolytes"));
        Assert.Contains(artItems, i => i.Topic == "diagram-explore" && i.Content!.RawText!.Contains("Valve"));
        Assert.Contains(artItems, i => i.Topic == "reveal" && i.Content!.RawText!.Contains("Step 1"));
        Assert.Contains(artItems, i => i.Topic == "link" && i.Content!.RawText!.Contains("id=\"card1\""));

        var quizItems = comps[1].OrderedItems!;
        Assert.Contains(quizItems, i => i.Topic == "mcq" && i.Content!.RawText!.Contains("image=\"assets/fig.png\""));
        Assert.Contains(quizItems, i => i.Topic == "flashcard" && i.Content!.RawText!.Contains("assets/fig.png"));
        Assert.Contains(quizItems, i => i.Topic == "relabel" && i.Content!.RawText!.Contains("Aorta"));
        Assert.Contains(quizItems, i => i.Topic == "spot-error" && i.Content!.RawText!.Contains("[~~left~~ -> right]"));
        Assert.Contains(quizItems, i => i.Topic == "case" && i.Content!.RawText!.Contains("::::mcq"));
    }

    [Fact]
    public async Task BatchDraftMutations_Replace_InvalidKind_And_CancelRollback()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var activate = scope.ServiceProvider.GetRequiredService<ActivateWorkspaceHandler>();
        var batch = scope.ServiceProvider.GetRequiredService<BatchDraftMutationsHandler>();
        var getDraft = scope.ServiceProvider.GetRequiredService<GetDraftHandler>();

        var ws = _fx.SubDir("batch_regressions_ws");
        await activate.HandleAsync(new ActivateWorkspaceCommand(ws, BlueprintContainerKind.Session, "BeforeBatch"));

        // 1. Unrecognized add-comp kind fails validation
        var badKind = await batch.HandleAsync(new BatchDraftMutationsCommand(
            WorkspacePath: ws,
            Steps: [new DraftBatchStep("add-comp", Kind: "quizz", Title: "Typo")]));
        Assert.False(badKind.IsSuccess);
        Assert.Equal("Cli.InvalidArgs", badKind.Error!.Code);

        // 2. replace preserves Attachments, CopiedFolders, and expands Selections when OrderedItems is []
        var replacement = new WorkspaceDraftSnapshot(
            Container: BlueprintContainerKind.Session,
            Title: "Replaced Title",
            Attachments: [new DraftSourceAttachment("notes.md", "notes.md", "notes.md")],
            CopiedFolders: ["assets"],
            Components:
            [
                new BlueprintComponent(
                    Id: "custom_q",
                    Kind: BlueprintComponentKind.Quiz,
                    Title: "Custom Quiz",
                    Selections: [new BlueprintSelection("mcq", Enabled: true, DesiredCount: 2, Notes: "Keep note", Modes: ["single"])],
                    OrderedItems: [])
            ]);

        var replaceRes = await batch.HandleAsync(new BatchDraftMutationsCommand(
            WorkspacePath: ws,
            ValidateContent: false,
            Steps: [new DraftBatchStep("replace", ReplacementDraft: replacement)]));
        Assert.True(replaceRes.IsSuccess, replaceRes.Error?.Description);

        var afterReplace = await getDraft.HandleAsync(new GetDraftQuery(ws));
        Assert.Equal("Replaced Title", afterReplace.Value.Draft.Title);
        Assert.Single(afterReplace.Value.Draft.Attachments!);
        Assert.Single(afterReplace.Value.Draft.CopiedFolders!);
        Assert.Equal("custom_q", afterReplace.Value.Draft.Components![0].Id);
        Assert.Equal(2, afterReplace.Value.Draft.Components[0].OrderedItems!.Count);
        Assert.Equal("Keep note", afterReplace.Value.Draft.Components[0].Selections[0].Notes);

        // 3. Pre-cancelled token aborts before touching draft.json
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            batch.HandleAsync(new BatchDraftMutationsCommand(
                WorkspacePath: ws,
                ValidateContent: false,
                Steps:
                [
                    new DraftBatchStep("patch-meta", Title: "Mid-Replay Partial"),
                    new DraftBatchStep("add-comp", Kind: "article", Title: "Second Step")
                ]),
                cts.Token));

        var afterCancel = await getDraft.HandleAsync(new GetDraftQuery(ws));
        Assert.Equal("Replaced Title", afterCancel.Value.Draft.Title);
    }

    [Fact]
    public void MarkdownSmartWrapper_HandlesUnquotedAndSingleQuotedImageAttributes()
    {
        var unquoted = ":::relabel{image=assets/fig.png}\nboxes:\n  - label: \"A\"\n    rect: [0.1, 0.1, 0.2, 0.2]\n:::";
        var wrappedUnquoted = MarkdownSmartWrapper.SmartWrapSingleFragment("relabel", null, unquoted, "assets/other.png", null, null, out _);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(wrappedUnquoted, @"\bimage="));
        Assert.Contains("image=assets/fig.png", wrappedUnquoted);

        var singleQuoted = ":::relabel{image='assets/placeholder.png'}\nboxes:\n  - label: \"A\"\n    rect: [0.1, 0.1, 0.2, 0.2]\n:::";
        var wrappedSingle = MarkdownSmartWrapper.SmartWrapSingleFragment("relabel", null, singleQuoted, "assets/real.png", null, null, out _);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(wrappedSingle, @"\bimage="));
        Assert.Contains("image=\"assets/real.png\"", wrappedSingle);
    }
}

public sealed class PrimeAgentsAndBuildExtensionsTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_prime_build");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public void TokenEstimator_ProducesPositiveDeterministicBpeEstimates()
    {
        Assert.Equal(0, TokenEstimator.EstimateTokens(string.Empty));
        Assert.Equal(0, TokenEstimator.EstimateTokens("   \r\n  "));

        var shortEstimate = TokenEstimator.EstimateTokens("mby apply ./study --json");
        var longEstimate = TokenEstimator.EstimateTokens(string.Join("\n", Enumerable.Repeat("## Section\nContent block with `table` and `mcq` schema fields.", 12)));

        Assert.True(shortEstimate > 0);
        Assert.True(longEstimate > shortEstimate * 5);
    }

    [Fact]
    public async Task PrimeHandler_CardFormat_StaysWithinCrlfBudget_And_AgentsMdFormat_GeneratesTargetedPlaybook()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var handler = scope.ServiceProvider.GetRequiredService<GetPrimeGuideHandler>();

        var cardResult = await handler.HandleAsync(new GetPrimeGuideQuery());
        Assert.True(cardResult.IsSuccess, cardResult.Error?.Description);
        var crlfCard = cardResult.Value.Guide.Replace("\r\n", "\n").Replace("\n", "\r\n");
        Assert.True(crlfCard.Length < 1550, $"Default prime card CRLF length was {crlfCard.Length} (>= 1550).");
        Assert.Contains("link", cardResult.Value.SpecTopics);
        Assert.Contains("prime", cardResult.Value.Commands);
        Assert.Contains("draft", cardResult.Value.Commands);
        Assert.Contains("build", cardResult.Value.Commands);
        Assert.Contains("review", cardResult.Value.Commands);
        Assert.Equal(12, cardResult.Value.Commands.Count);
        Assert.True(cardResult.Value.ApproximateTokens > 0);

        var outFile = Path.Combine(_fx.WorkDir, "AGENTS.generated.md");
        var agentsResult = await handler.HandleAsync(new GetPrimeGuideQuery(
            Topics: ["mcq", "link", "markdown"],
            Container: "session",
            Format: "agents-md",
            CliPrefix: "mby",
            AuthoringFormat: "markdownDirectory",
            WorkspacePath: _fx.WorkDir,
            OutputFilePath: outFile));

        Assert.True(agentsResult.IsSuccess, agentsResult.Error?.Description);
        Assert.Equal(outFile, agentsResult.Value.WrittenPath);
        Assert.True(File.Exists(outFile));
        Assert.NotNull(agentsResult.Value.IncludedTopics);
        Assert.Contains("mcq", agentsResult.Value.IncludedTopics);
        Assert.Contains("link", agentsResult.Value.IncludedTopics);
        Assert.Contains("markdown", agentsResult.Value.IncludedTopics);
        Assert.True(agentsResult.Value.ApproximateTokens > 20);
        Assert.Equal(agentsResult.Value.Guide.Length, agentsResult.Value.CharacterCount);

        var text = await File.ReadAllTextAsync(outFile);
        Assert.Equal(agentsResult.Value.Guide, text);
        Assert.Contains("mby", text);
        Assert.Contains(_fx.WorkDir, text);
        Assert.Contains("Study Session", text);
        Assert.Contains("./docs/python-sdk.md", text);
        Assert.Contains("./mby_builder.py", text);

        // Fix #5: layouts topic and @other group are included in agents-md output
        var layoutsOnly = await handler.HandleAsync(new GetPrimeGuideQuery(
            Topics: ["layouts"],
            Format: "agents-md"));
        Assert.True(layoutsOnly.IsSuccess, layoutsOnly.Error?.Description);
        Assert.NotNull(layoutsOnly.Value.IncludedTopics);
        Assert.Contains("layouts", layoutsOnly.Value.IncludedTopics);
        Assert.Contains("./docs/INDEX.md", layoutsOnly.Value.Guide);

        var otherGroup = await handler.HandleAsync(new GetPrimeGuideQuery(
            Topics: ["@other"],
            Format: "agents-md"));
        Assert.True(otherGroup.IsSuccess, otherGroup.Error?.Description);
        Assert.NotNull(otherGroup.Value.IncludedTopics);
        Assert.Contains("layouts", otherGroup.Value.IncludedTopics);
        Assert.Contains("./docs/INDEX.md", otherGroup.Value.Guide);
    }

    [Fact]
    public async Task Build_AllThemes_And_Signal_EmitFourThemesBridge_And_AtomicSignalFile()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var build = scope.ServiceProvider.GetRequiredService<BuildWebAppHandler>();
        var batch = scope.ServiceProvider.GetRequiredService<BatchOperationsHandler>();

        var specJson = """
        {
          "kind": "session",
          "name": "Theme Signal Study",
          "components": [
            {
              "kind": "article",
              "title": "Intro",
              "blocks": [{ "kind": "text", "text": "Hello Meloberry" }]
            }
          ]
        }
        """;

        var applied = await apply.HandleAsync(new ApplySpecCommand(null, null, specJson, _fx.WorkDir));
        Assert.True(applied.IsSuccess, applied.Error?.Description);
        var wsId = applied.Value.TargetId;

        var outWeb = _fx.SubDir("all_themes_web");
        var signalDir = _fx.SubDir("signal_root");
        var built = await build.HandleAsync(new BuildWebAppCommand(
            wsId,
            outWeb,
            IncludeAllThemes: true,
            EmitSignal: true,
            SignalDirectory: signalDir));

        Assert.True(built.IsSuccess, built.Error?.Description);
        var css = await File.ReadAllTextAsync(Path.Combine(outWeb, "styles.css"));
        var js = await File.ReadAllTextAsync(Path.Combine(outWeb, "app.js"));
        Assert.Matches(@":root\s*\{", css);
        Assert.Contains("#fdf6f9", css);
        Assert.Contains("light", css);
        Assert.Contains("dark", css);
        Assert.Contains("paper", css);
        Assert.Contains("mby-theme-override", js);
        Assert.Contains("mby-theme-applied", js);
        Assert.Contains("127.0.0.1", js);
        Assert.Contains("localhost", js);

        var signalFile = Path.Combine(signalDir, ".meloberry", "events.jsonl");
        Assert.True(File.Exists(signalFile));
        Assert.False(File.Exists(signalFile + ".tmp"));
        var signalText = await File.ReadAllTextAsync(signalFile);
        Assert.Contains("\"version\":1", signalText);
        Assert.Contains("\"event\":\"webapp_built\"", signalText);
        Assert.Contains($"\"workspaceId\":\"{wsId}\"", signalText);
        Assert.Contains("Theme Signal Study", signalText);
        Assert.Contains("\"producer\":\"mby/", signalText);

        var batchWeb = _fx.SubDir("batch_all_themes_web");
        var batchSignalDir = _fx.SubDir("batch_signal_root");
        var batchJson = JsonSerializer.Serialize(new[]
        {
            new
            {
                op = "build",
                addr = wsId,
                @out = batchWeb,
                allThemes = true,
                signal = true,
                signalDir = batchSignalDir
            }
        });
        var batchRes = await batch.HandleAsync(new BatchOperationsCommand(InlineJson: batchJson));
        Assert.True(batchRes.IsSuccess, batchRes.Error?.Description);
        Assert.Contains("mby-theme-override", await File.ReadAllTextAsync(Path.Combine(batchWeb, "app.js")));
        Assert.True(File.Exists(Path.Combine(batchSignalDir, ".meloberry", "events.jsonl")));
    }

    [Fact]
    public async Task ListWorkspaces_WebDiscovery_And_AnalyzeIngest_RoundTripReports()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var discover = scope.ServiceProvider.GetRequiredService<DiscoverWebAppsHandler>();
        var analyze = scope.ServiceProvider.GetRequiredService<AnalyzeWebAppHandler>();

        var scanDir = _fx.SubDir("web_scan");
        var webA = Path.Combine(scanDir, "alpha_web");
        var specJson = """
        {
          "kind": "session",
          "name": "Discoverable Session",
          "components": [
            { "kind": "article", "blocks": [{ "kind": "text", "text": "Slide 1" }] }
          ]
        }
        """;
        var builtRes = await apply.HandleAsync(new ApplySpecCommand(null, null, specJson, _fx.WorkDir, BuildOutDir: webA));
        Assert.True(builtRes.IsSuccess, builtRes.Error?.Description);
        var wsId = builtRes.Value.TargetId;

        var webB = Path.Combine(scanDir, "beta_web");
        Directory.CreateDirectory(webB);
        await File.WriteAllTextAsync(Path.Combine(webB, "index.html"), "<html></html>");
        await File.WriteAllTextAsync(Path.Combine(webB, "app.js"), "console.log('ok');");

        // Dot directories and incomplete dirs must be ignored
        var dotWeb = Path.Combine(scanDir, ".hidden_web");
        Directory.CreateDirectory(dotWeb);
        await File.WriteAllTextAsync(Path.Combine(dotWeb, "index.html"), "<html></html>");
        await File.WriteAllTextAsync(Path.Combine(dotWeb, "app.js"), "console.log('hidden');");
        var partialDir = Path.Combine(scanDir, "not_a_webapp");
        Directory.CreateDirectory(partialDir);
        await File.WriteAllTextAsync(Path.Combine(partialDir, "index.html"), "<html></html>");

        var rawReport = $$"""
        {
          "schemaVersion": "1.0",
          "workspaceId": "{{wsId}}",
          "title": "Discoverable Session",
          "startedAtUtc": "2026-11-28T07:00:00Z",
          "completedAtUtc": "2026-11-28T07:05:00Z",
          "totalDurationMs": 12000,
          "summary": {
            "totalSlides": 1,
            "mcqTotal": 0,
            "mcqCorrectFirstTry": 0,
            "mcqCorrectFinal": 0,
            "mcqAccuracyPercent": 0,
            "flashcardTotal": 0,
            "flashcardKnown": 0,
            "flashcardNeedsReview": 0,
            "articleSlidesViewed": 1
          },
          "slides": [],
          "weakItemIds": []
        }
        """;
        var wrappedPayload = $"{{\"report\":{rawReport},\"markdown\":\"# Custom Ingested MD\"}}";

        var ingestWrapped = await analyze.IngestAsync(new IngestAnalysisCommand(webB, InlineJson: wrappedPayload));
        Assert.True(ingestWrapped.IsSuccess, ingestWrapped.Error?.Description);
        Assert.True(File.Exists(ingestWrapped.Value.JsonPath));
        Assert.True(File.Exists(ingestWrapped.Value.MarkdownPath));
        Assert.Equal("# Custom Ingested MD", await File.ReadAllTextAsync(ingestWrapped.Value.MarkdownPath));

        var ingestRaw = await analyze.IngestAsync(new IngestAnalysisCommand(webA, InlineJson: rawReport));
        Assert.True(ingestRaw.IsSuccess, ingestRaw.Error?.Description);

        var loaded = await analyze.HandleAsync(new AnalyzeWebAppQuery(webB));
        Assert.True(loaded.IsSuccess, loaded.Error?.Description);
        Assert.Equal(wsId, loaded.Value.LatestReport.WorkspaceId);

        var badJson = await analyze.IngestAsync(new IngestAnalysisCommand(webB, InlineJson: "{not json"));
        Assert.False(badJson.IsSuccess);
        var missingDir = await analyze.IngestAsync(new IngestAnalysisCommand(Path.Combine(scanDir, "missing_web"), InlineJson: rawReport));
        Assert.False(missingDir.IsSuccess);

        var discovered = await discover.DiscoverWebAppsAsync(scanDir);
        Assert.True(discovered.IsSuccess, discovered.Error?.Description);
        Assert.Equal(2, discovered.Value.Count);
        var beta = Assert.Single(discovered.Value, w => w.Name == "beta_web");
        Assert.Equal(1, beta.ReportCount);
        Assert.Equal("2026-11-28T07:05:00Z", beta.LatestCompletedAtUtc);
    }

    [Fact]
    public async Task BatchRollback_RevertsSignalFileCreatedOrModifiedByBuildStep()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var batch = scope.ServiceProvider.GetRequiredService<BatchOperationsHandler>();

        var spec = """{"kind":"quiz","quizType":"mcq","name":"Signal Rollback","questions":[{"type":"mcq","text":"1+1?","options":[{"text":"2","isCorrect":true},{"text":"3"}]}]}""";
        var applied = await apply.HandleAsync(new ApplySpecCommand(null, null, spec, _fx.WorkDir));
        Assert.True(applied.IsSuccess, applied.Error?.Description);
        var wsId = applied.Value.TargetId;

        var sigDir = _fx.SubDir("batch_sig_dir");
        var sigPath = Path.Combine(sigDir, ".meloberry", "events.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(sigPath)!);
        await File.WriteAllTextAsync(sigPath, "previous-signal-content");
        var webOut = Path.Combine(_fx.SubDir("batch_web_out"), "rolled_back_web");

        var opsJson = $$"""
        [
          { "op": "build", "addr": "{{wsId}}", "out": "{{webOut.Replace("\\", "\\\\")}}", "signal": true, "signalDir": "{{sigDir.Replace("\\", "\\\\")}}" },
          { "op": "patch", "addr": "{{wsId}}", "data": { "nonExistentField": true } }
        ]
        """;
        var batchRes = await batch.HandleAsync(new BatchOperationsCommand(InlineJson: opsJson));
        Assert.False(batchRes.IsSuccess);
        Assert.False(Directory.Exists(webOut));
        Assert.Equal("previous-signal-content", await File.ReadAllTextAsync(sigPath));

        // Also verify newly created .meloberry/events.jsonl is deleted on rollback
        var freshSigDir = _fx.SubDir("batch_fresh_sig_dir");
        var freshSigPath = Path.Combine(freshSigDir, ".meloberry", "events.jsonl");
        var freshWebOut = Path.Combine(_fx.SubDir("batch_fresh_web_out"), "rolled_back_fresh");
        var freshOpsJson = $$"""
        [
          { "op": "build", "addr": "{{wsId}}", "out": "{{freshWebOut.Replace("\\", "\\\\")}}", "signal": true, "signalDir": "{{freshSigDir.Replace("\\", "\\\\")}}" },
          { "op": "patch", "addr": "{{wsId}}", "data": { "nonExistentField": true } }
        ]
        """;
        var freshBatchRes = await batch.HandleAsync(new BatchOperationsCommand(InlineJson: freshOpsJson));
        Assert.False(freshBatchRes.IsSuccess);
        Assert.False(File.Exists(freshSigPath));
    }
}

public sealed class PrimePromptAndReadinessTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_prime_prompt");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task PrimeAgentsMd_RejectsRemovedContainers_And_AllowsSessionTopics()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var prime = scope.ServiceProvider.GetRequiredService<GetPrimeGuideHandler>();

        // Session includes both question topics (mcq), blocks (link), and formats (markdown)
        var sessionRes = await prime.HandleAsync(new GetPrimeGuideQuery(
            Topics: ["mcq", "link", "markdown"],
            Container: "session",
            Format: "agents-md"));
        Assert.True(sessionRes.IsSuccess, sessionRes.Error?.Description);
        Assert.NotNull(sessionRes.Value.IncludedTopics);
        Assert.Contains("mcq", sessionRes.Value.IncludedTopics);
        Assert.Contains("link", sessionRes.Value.IncludedTopics);
        Assert.Contains("markdown", sessionRes.Value.IncludedTopics);

        // Legacy standaloneQuiz container is rejected
        var quizRes = await prime.HandleAsync(new GetPrimeGuideQuery(
            Topics: null,
            Container: "standaloneQuiz",
            Format: "agents-md"));
        Assert.False(quizRes.IsSuccess);
    }

    [Fact]
    public async Task PrimePrompt_RendersAllThreeWorkflowModes_MelomgHint_AgentsMdNotice_And_5McqFallback()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var prime = scope.ServiceProvider.GetRequiredService<GetPrimeGuideHandler>();

        var ws = _fx.SubDir("prompt_ws");
        await File.WriteAllTextAsync(Path.Combine(ws, "AGENTS.md"), "# AGENTS");

        var jsonOpts = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
        };

        var blueprint = new WorkspaceDraftSnapshot(
            Container: BlueprintContainerKind.Session,
            Title: "Renal Physiology",
            Description: "GFR and tubular transport",
            WorkflowMode: DraftWorkflowMode.ClassicPrompt,
            WorkingDirectory: ws,
            UseMelomgForPdfs: true,
            Components:
            [
                new BlueprintComponent("a1", BlueprintComponentKind.Article, "Filtration",
                    [new BlueprintSelection("text", true, 1), new BlueprintSelection("callout", true, 1, Modes: ["clinical"])],
                    [
                        new BlueprintSpecInstance("text_1", "text", 1, null, new BlueprintContentSource(BlueprintContentMode.RawText, "Body")),
                        new BlueprintSpecInstance("callout_1", "callout", 1, "clinical", null)
                    ]),
                new BlueprintComponent("q1", BlueprintComponentKind.Quiz, "Empty Quiz", [], [])
            ]);

        var rawJson = JsonSerializer.Serialize(blueprint, jsonOpts);

        // ClassicPrompt
        var classic = await prime.HandleAsync(new GetPrimeGuideQuery(
            Format: "prompt",
            InlineBlueprintJson: rawJson,
            Mode: "classicPrompt"));
        Assert.True(classic.IsSuccess, classic.Error?.Description);
        Assert.Contains("AGENTS.md Ready", classic.Value.Guide);
        Assert.Contains("mby pdf extract <pdf>", classic.Value.Guide);
        Assert.Contains("Exact Sequence", classic.Value.Guide);
        Assert.Contains("5 `mcq`", classic.Value.Guide);
        Assert.False(string.IsNullOrWhiteSpace(classic.Value.PlainText));
        Assert.DoesNotContain("**", classic.Value.PlainText);
        Assert.NotNull(classic.Value.Readiness);
        Assert.False(classic.Value.Readiness!.IsReady);

        // Direct
        var direct = await prime.HandleAsync(new GetPrimeGuideQuery(
            Format: "prompt",
            InlineBlueprintJson: rawJson,
            Mode: "direct"));
        Assert.True(direct.IsSuccess, direct.Error?.Description);
        Assert.Contains("Direct Build Readiness", direct.Value.Guide);
        Assert.Contains("draft finalize", direct.Value.Guide);

        // LiveAgent (CLI-first mby draft + mby pdf)
        var live = await prime.HandleAsync(new GetPrimeGuideQuery(
            Format: "prompt",
            InlineBlueprintJson: rawJson,
            Mode: "liveAgent",
            CliPrefix: "mby",
            IncludeMelomgGuidance: true,
            MelomgRuntimeReady: false));
        Assert.True(live.IsSuccess, live.Error?.Description);
        Assert.Contains("Meloberry Live Agent Task", live.Value.Guide);
        Assert.Contains("mby draft sync ./session.yaml --dry-run", live.Value.Guide);
        Assert.Contains("mby check --readiness", live.Value.Guide);
        Assert.Contains("mby pdf install", live.Value.Guide);
        Assert.Contains("mby", live.Value.Guide);
        Assert.DoesNotContain("meloberry_apply_plan", live.Value.Guide);

        // When MELOMG is unavailable, prompt omits mby pdf instructions
        var liveNoMelomg = await prime.HandleAsync(new GetPrimeGuideQuery(
            Format: "prompt",
            InlineBlueprintJson: rawJson,
            Mode: "liveAgent",
            CliPrefix: "mby",
            IncludeMelomgGuidance: false));
        Assert.True(liveNoMelomg.IsSuccess);
        Assert.DoesNotContain("mby pdf", liveNoMelomg.Value.Guide);
    }

    [Fact]
    public async Task PrimePrompt_And_CheckReadiness_ReturnExactErrorTypesForMissingOrMalformedBlueprint()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var prime = scope.ServiceProvider.GetRequiredService<GetPrimeGuideHandler>();
        var readiness = scope.ServiceProvider.GetRequiredService<CheckDraftReadinessHandler>();

        var missingPath = Path.Combine(_fx.WorkDir, "does_not_exist.json");
        var pMissing = await prime.HandleAsync(new GetPrimeGuideQuery(Format: "prompt", BlueprintFilePath: missingPath));
        Assert.False(pMissing.IsSuccess);
        Assert.Equal("Json.FileNotFound", pMissing.Error!.Code);
        Assert.Equal(ErrorType.NotFound, pMissing.Error.Type);

        var pBad = await prime.HandleAsync(new GetPrimeGuideQuery(Format: "prompt", InlineBlueprintJson: "{bad json"));
        Assert.False(pBad.IsSuccess);
        Assert.Equal("Json.ParseError", pBad.Error!.Code);
        Assert.Equal(ErrorType.Validation, pBad.Error.Type);

        var rMissing = await readiness.HandleAsync(new CheckDraftReadinessQuery(BlueprintFilePath: missingPath));
        Assert.False(rMissing.IsSuccess);
        Assert.Equal(ErrorType.NotFound, rMissing.Error!.Type);

        var rBad = await readiness.HandleAsync(new CheckDraftReadinessQuery(InlineBlueprintJson: "{bad json"));
        Assert.False(rBad.IsSuccess);
        Assert.Equal(ErrorType.Validation, rBad.Error!.Type);
    }

    [Fact]
    public void PromptRenderer_ToPlainText_StripsMultiBacktickFencesWithoutLeavingLanguageTag()
    {
        const string md = """
            # Title

            ````markdown
            Inner ```code``` block
            ````
            """;

        var plain = Meloberry.Domain.AgentBridge.PromptRenderer.ToPlainText(md);
        Assert.DoesNotContain("````", plain);
        Assert.DoesNotContain("markdown", plain);
        Assert.Contains("Title", plain);
        Assert.Contains("Inner code block", plain);
    }

    [Fact]
    public async Task ScaffoldJson_RoundTripsAuthoredSpecsAndAssets_And_RollsBackDirectoryMutations()
    {
        using var sp = _fx.CreateProvider("appdata_scaffold_rt");
        using var scope = sp.CreateScope();
        var scaffold = scope.ServiceProvider.GetRequiredService<ScaffoldHandler>();
        var txMgr = scope.ServiceProvider.GetRequiredService<IChainTransactionManager>();

        var srcDir = _fx.SubDir("scaffold_src");
        var assetsSrc = Path.Combine(srcDir, "assets");
        Directory.CreateDirectory(assetsSrc);
        await TestAssets.WritePngAsync(Path.Combine(assetsSrc, "heart.png"));
        await File.WriteAllTextAsync(Path.Combine(assetsSrc, "heart.masks.json"), """
            [
              { "label": "Aorta", "rect": [0.1, 0.1, 0.2, 0.2] },
              { "label": "Mitral", "rect": [0.4, 0.4, 0.2, 0.2] }
            ]
            """);

        var blueprint = """
        {
          "container": "session",
          "title": "Cardiology Roundtrip",
          "allowPlaceholders": false,
          "components": [
            {
              "id": "a1",
              "kind": "article",
              "title": "Anatomy",
              "orderedItems": [
                {
                  "id": "diag_1",
                  "topic": "diagram-explore",
                  "content": {
                    "mode": "rawText",
                    "rawText": ":::diagram-explore{image=\"assets/heart.png\" masks=\"assets/heart.masks.json\"}\n- Aorta: Main systemic artery.\n:::"
                  }
                }
              ]
            },
            {
              "id": "q1",
              "kind": "quiz",
              "title": "Recall",
              "orderedItems": [
                {
                  "id": "fb_1",
                  "topic": "fill-blank",
                  "content": { "mode": "rawText", "rawText": "The {{mitral}} valve separates LA and LV." }
                },
                {
                  "id": "se_1",
                  "topic": "spot-error",
                  "content": { "mode": "rawText", "rawText": "The [aorta] carries [~~deoxygenated~~ -> oxygenated] blood." }
                },
                {
                  "id": "rel_1",
                  "topic": "relabel",
                  "content": { "mode": "rawText", "rawText": ":::relabel{image=\"assets/heart.png\" masks=\"assets/heart.masks.json\"}\nprompt: Label the aorta\ninclude: Aorta\n:::" }
                }
              ]
            }
          ]
        }
        """;

        var jsonOut = Path.Combine(_fx.TempRoot, "scaffold_out", "study.json");
        var res = await scaffold.HandleAsync(new ScaffoldCommand(
            InlineJson: blueprint,
            Format: "json",
            OutputPath: jsonOut,
            Apply: true,
            ApplyWorkingDirectory: _fx.WorkDir,
            BaseDirectoryOverride: srcDir));
        Assert.True(res.IsSuccess, res.Error?.Description);
        Assert.NotNull(res.Value.Applied);
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(jsonOut)!, "assets", "heart.png")));
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(jsonOut)!, "assets", "heart.masks.json")));
        Assert.Contains("\"text\"", res.Value.RawJson);
        Assert.Contains("\"masksPath\"", res.Value.RawJson);

        // Verify NotifyDirectoryMutating & JSON output rollback restore prior state
        var mdOutDir = Path.Combine(_fx.TempRoot, "md_rollback_dir");
        Directory.CreateDirectory(mdOutDir);
        await File.WriteAllTextAsync(Path.Combine(mdOutDir, "keep.txt"), "original");
        await File.WriteAllTextAsync(jsonOut, "{\"stale\":true}");

        using (var tx = txMgr.Begin())
        {
            var mdRes = await scaffold.HandleAsync(new ScaffoldCommand(
                InlineJson: blueprint,
                Format: "md",
                OutputPath: mdOutDir,
                Apply: false,
                BaseDirectoryOverride: srcDir));
            Assert.True(mdRes.IsSuccess, mdRes.Error?.Description);

            var jRes = await scaffold.HandleAsync(new ScaffoldCommand(
                InlineJson: blueprint,
                Format: "json",
                OutputPath: jsonOut,
                Apply: false,
                BaseDirectoryOverride: srcDir));
            Assert.True(jRes.IsSuccess, jRes.Error?.Description);

            tx.Rollback();
        }

        Assert.True(File.Exists(Path.Combine(mdOutDir, "keep.txt")));
        Assert.DoesNotContain(Directory.GetFiles(mdOutDir), f => f.EndsWith(".md", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("{\"stale\":true}", await File.ReadAllTextAsync(jsonOut));
    }

    [Fact]
    public async Task SignalWatcher_DetectsTrimRewrite_And_PreservesUnseenEvents()
    {
        var wsDir = _fx.SubDir("sig_rewrite_ws");
        var metaDir = Path.Combine(wsDir, ".meloberry");
        Directory.CreateDirectory(metaDir);
        var eventsPath = FileBuildSignalWriter.ResolveEventsFilePath(wsDir);

        var seedLine = JsonSerializer.Serialize(new
        {
            version = 1, id = "sig-0", timestamp = DateTimeOffset.UtcNow.ToString("O"),
            @event = "draft_updated", source = "cli", producer = "mby/0.3.0",
            workspacePath = wsDir, op = "patch", summary = "Seed"
        }) + "\n";
        await File.WriteAllTextAsync(eventsPath, seedLine);

        var bus = new InMemoryWorkspaceEventBus();
        var observed = new ConcurrentQueue<DraftUpdatedEvent>();
        using var sub = bus.SubscribeDraftUpdated(observed.Enqueue);
        using var watcher = new FileSystemWorkspaceSignalWatcher(bus, debounceMs: 25);
        watcher.Watch(wsDir);

        // Simulate trim rewrite where prefix changes AND file length exceeds original offset
        var rewritten =
            JsonSerializer.Serialize(new
            {
                version = 1, id = "sig-1", timestamp = DateTimeOffset.UtcNow.ToString("O"),
                @event = "draft_updated", source = "cli", producer = "mby/0.3.0",
                workspacePath = wsDir, op = "patch", summary = "After trim 1"
            }) + "\n" +
            JsonSerializer.Serialize(new
            {
                version = 1, id = "sig-2", timestamp = DateTimeOffset.UtcNow.ToString("O"),
                @event = "draft_updated", source = "cli", producer = "mby/0.3.0",
                workspacePath = wsDir, op = "patch", summary = "After trim 2 with extra payload"
            }) + "\n";
        await File.WriteAllTextAsync(eventsPath, rewritten);

        var deadline = DateTime.UtcNow.AddSeconds(4);
        while (DateTime.UtcNow < deadline && observed.Count < 2)
            await Task.Delay(40);

        Assert.Contains(observed, e => e.Summary == "After trim 1");
        Assert.Contains(observed, e => e.Summary == "After trim 2 with extra payload");
        Assert.DoesNotContain(observed, e => e.Summary == "Seed");
    }
}
