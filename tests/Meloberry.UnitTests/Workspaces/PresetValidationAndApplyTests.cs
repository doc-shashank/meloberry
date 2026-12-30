using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Workspaces.Presets;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces.Presets;
using Meloberry.Domain.Workspaces;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using Xunit;

namespace Meloberry.UnitTests.Workspaces;

public sealed class PresetValidationAndApplyTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_preset_validation");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public void PresetValidator_AcceptsAllBuiltInPresets()
    {
        var validator = new PresetValidator(ContentSpecRegistry.Default);

        foreach (var preset in BuiltInPresetsCatalog.All)
        {
            var res = validator.ValidateWorkflowPreset(preset, requireCustomIdProtection: false);
            Assert.True(res.IsSuccess, $"Built-in preset '{preset.Id}' failed validation: {res.Error?.Description}");
        }
    }

    [Theory]
    [InlineData("", "Valid Title", ComponentKind.Article, "text", null, "spec_1", 0, "name")]
    [InlineData("Valid Preset", "", ComponentKind.Article, "text", null, "spec_1", 0, "title")]
    [InlineData("Valid Preset", "Valid Title", ComponentKind.Article, "nonexistent-topic", null, "spec_1", 0, "topic")]
    [InlineData("Valid Preset", "Valid Title", ComponentKind.Article, "mcq", "single", "spec_1", 0, "article")]
    [InlineData("Valid Preset", "Valid Title", ComponentKind.Quiz, "callout", "clinical", "spec_1", 0, "quiz")]
    [InlineData("Valid Preset", "Valid Title", ComponentKind.Quiz, "mcq", "bogus-subtype", "spec_1", 0, "subtype")]
    [InlineData("Valid Preset", "Valid Title", ComponentKind.Quiz, "mcq", "single multi", "spec_1", 0, "single")]
    [InlineData("Valid Preset", "Valid Title", ComponentKind.Article, "text", "some-mode", "spec_1", 0, "subtype")]
    [InlineData("Valid Preset", "Valid Title", ComponentKind.Article, "text", null, "c1", 0, "reserved")]
    [InlineData("Valid Preset", "Valid Title", ComponentKind.Quiz, "mcq", "single", "q2", 0, "reserved")]
    [InlineData("Valid Preset", "Valid Title", ComponentKind.Article, "text", null, "bad space id", 0, "id")]
    [InlineData("Valid Preset", "Valid Title", ComponentKind.Article, "text", null, "spec_1", -1, "stage")]
    public void PresetValidator_RejectsInvalidWorkflowPresets(
        string presetName,
        string compTitle,
        ComponentKind compKind,
        string topic,
        string? subtype,
        string specId,
        int stageIndex,
        string expectedReasonFragment)
    {
        var validator = new PresetValidator(ContentSpecRegistry.Default);
        var preset = new WorkflowPreset(
            Id: "custom-test-preset",
            Name: presetName,
            Description: "Test description",
            Components:
            [
                new PresetComponent(
                    Id: "art_1",
                    Kind: compKind,
                    Title: compTitle,
                    OrderedItems: [new PresetSpecItem(specId, topic, 1, subtype, null, stageIndex)])
            ],
            IsBuiltIn: false);

        var res = validator.ValidateWorkflowPreset(preset, requireCustomIdProtection: true);
        Assert.False(res.IsSuccess, $"Expected validation failure mentioning '{expectedReasonFragment}'.");
        Assert.Equal(ErrorType.Validation, res.Error!.Type);
        Assert.Contains(expectedReasonFragment, res.Error.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PresetValidator_RejectsEmptyComponents_DuplicateIds_InvalidEnum_AndBuiltInOverwrite()
    {
        var validator = new PresetValidator(ContentSpecRegistry.Default);

        // 1. Empty components list
        var emptyComps = new WorkflowPreset("custom-empty", "Empty", "Desc", Components: [], IsBuiltIn: false);
        Assert.False(validator.ValidateWorkflowPreset(emptyComps, requireCustomIdProtection: true).IsSuccess);

        // 2. Duplicate component IDs
        var dupComps = new WorkflowPreset("custom-dup-comp", "Dup Comp", "Desc",
        [
            new PresetComponent("art_1", ComponentKind.Article, "A1", [new PresetSpecItem("txt_1", "text", 1)]),
            new PresetComponent("ART_1", ComponentKind.Article, "A2", [new PresetSpecItem("txt_2", "text", 1)])
        ]);
        Assert.False(validator.ValidateWorkflowPreset(dupComps, requireCustomIdProtection: true).IsSuccess);

        // 3. Duplicate spec IDs within component
        var dupSpecs = new WorkflowPreset("custom-dup-spec", "Dup Spec", "Desc",
        [
            new PresetComponent("art_1", ComponentKind.Article, "A1",
            [
                new PresetSpecItem("txt_1", "text", 1),
                new PresetSpecItem("TXT_1", "text", 2)
            ])
        ]);
        Assert.False(validator.ValidateWorkflowPreset(dupSpecs, requireCustomIdProtection: true).IsSuccess);

        // 4. Invalid ComponentKind enum value
        var badKind = new WorkflowPreset("custom-bad-kind", "Bad Kind", "Desc",
        [
            new PresetComponent("c_x", (ComponentKind)999, "Bad", [new PresetSpecItem("txt_1", "text", 1)])
        ]);
        Assert.False(validator.ValidateWorkflowPreset(badKind, requireCustomIdProtection: true).IsSuccess);

        // 5. Built-in ID protection
        var builtInCollision = new WorkflowPreset("session-standard-study", "Overwrite BuiltIn", "Desc",
        [
            new PresetComponent("art_1", ComponentKind.Article, "A1", [new PresetSpecItem("txt_1", "text", 1)])
        ]);
        var builtInRes = validator.ValidateWorkflowPreset(builtInCollision, requireCustomIdProtection: true);
        Assert.False(builtInRes.IsSuccess);
        Assert.Equal("Preset.BuiltInProtected", builtInRes.Error!.Code);

        // 6. Valid multi-group subtype (relabel: mode + style) & multi-select (table)
        var validMulti = new WorkflowPreset("custom-valid-multi", "Valid Multi", "Desc",
        [
            new PresetComponent("art_1", ComponentKind.Article, "Tables",
            [
                new PresetSpecItem("tbl_1", "table", 1, "hideableCols stickyFirstCol")
            ]),
            new PresetComponent("case_1", ComponentKind.CaseStudy, "Case",
            [
                new PresetSpecItem("vignette_1", "text", 1),
                new PresetSpecItem("rel_1", "relabel", 1, "bank blur")
            ])
        ]);
        var okRes = validator.ValidateWorkflowPreset(validMulti, requireCustomIdProtection: true);
        Assert.True(okRes.IsSuccess, okRes.Error?.Description);
    }

    [Fact]
    public async Task SaveImportExportPresetHandlers_EnforceValidation_AndSupportFromSession()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var saveHandler = scope.ServiceProvider.GetRequiredService<SavePresetHandler>();
        var importHandler = scope.ServiceProvider.GetRequiredService<ImportPresetHandler>();
        var exportHandler = scope.ServiceProvider.GetRequiredService<ExportPresetHandler>();
        var createHandler = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var mutateHandler = scope.ServiceProvider.GetRequiredService<MutateSessionAuthoringHandler>();

        // 1. SavePresetHandler rejects invalid topic/scope JSON
        var invalidJson = """
            {
              "formatVersion": 0,
              "scope": "workflow",
              "name": "Bad Agent Preset",
              "workflowPreset": {
                "id": "custom-bad-agent",
                "name": "Bad Agent Preset",
                "description": "Invalid scope",
                "components": [
                  {
                    "id": "art_1",
                    "kind": "article",
                    "title": "Article",
                    "orderedItems": [
                      { "id": "wrong_1", "topic": "mcq", "instanceNumber": 1, "subtype": "single" }
                    ]
                  }
                ]
              }
            }
            """;
        var badSave = await saveHandler.HandleAsync(new SavePresetCommand(InlineJson: invalidJson));
        Assert.False(badSave.IsSuccess);
        Assert.Equal(ErrorType.Validation, badSave.Error!.Type);

        // 2. ImportPresetHandler rejects invalid .mbypreset file
        var badFile = Path.Combine(_fx.WorkDir, "bad.mbypreset");
        await File.WriteAllTextAsync(badFile, invalidJson);
        var badImport = await importHandler.HandleAsync(new ImportPresetCommand(badFile));
        Assert.False(badImport.IsSuccess);
        Assert.Equal(ErrorType.Validation, badImport.Error!.Type);

        // 3. ExportPresetHandler rejects invalid inline preset JSON
        var badExportOut = Path.Combine(_fx.WorkDir, "bad_out.mbypreset");
        var badExport = await exportHandler.HandleAsync(new ExportPresetCommand(badExportOut, InlineJson: invalidJson));
        Assert.False(badExport.IsSuccess);
        Assert.False(File.Exists(badExportOut));

        // 4. SavePresetHandler supports FromSessionId directly without temp file
        var created = (await createHandler.HandleAsync(new CreateManagedSessionCommand(
            Title: "Cardiology Blueprint",
            Subject: "Cardiology",
            Topic: "Valves"))).Value;

        var artId = (await mutateHandler.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddComponent(ComponentKind.Article, "Valve Basics"), created.SessionId))).Value.TargetComponentId!;
        await mutateHandler.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(artId, "text", 1, ContentMode: SpecContentMode.Data,
                Data: JsonSerializer.SerializeToElement(new { text = "Authored body that should be stripped." })),
            created.SessionId));

        var savedFromSession = await saveHandler.HandleAsync(new SavePresetCommand(
            FromSessionId: created.SessionId,
            Name: "Cardiology Custom Blueprint",
            Description: "Reusable valve template"));
        Assert.True(savedFromSession.IsSuccess, savedFromSession.Error?.Description);
        Assert.Equal("Cardiology Custom Blueprint", savedFromSession.Value.Name);
        Assert.Single(savedFromSession.Value.Components!);
        Assert.Single(savedFromSession.Value.Components![0].OrderedItems!);
        Assert.Equal("text", savedFromSession.Value.Components![0].OrderedItems![0].Topic);
    }

    [Fact]
    public async Task ApplyPresetHandler_GuardsAuthoredContentUnlessForceIsTrue()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var create = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateSessionAuthoringHandler>();
        var applyPreset = scope.ServiceProvider.GetRequiredService<ApplyPresetHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        // 1. Empty session -> Force: false succeeds immediately
        var session = (await create.HandleAsync(new CreateManagedSessionCommand(
            Title: "Guard Test Session",
            Subject: "Neurology",
            Topic: "Cranial Nerves"))).Value;

        var applyOnEmpty = await applyPreset.HandleAsync(new ApplyPresetCommand(
            PresetId: "session-standard-study",
            SessionId: session.SessionId,
            Force: false));
        Assert.True(applyOnEmpty.IsSuccess, applyOnEmpty.Error?.Description);

        // 2. Pending-only session (no authored content yet) -> Force: false still succeeds
        var applyOnPendingOnly = await applyPreset.HandleAsync(new ApplyPresetCommand(
            PresetId: "session-rapid-revision",
            SessionId: session.SessionId,
            Force: false));
        Assert.True(applyOnPendingOnly.IsSuccess, applyOnPendingOnly.Error?.Description);

        // 3. Author real content in the first component -> Force: false MUST fail with Conflict
        var compId = applyOnPendingOnly.Value.Session.Components![0].Id;
        var addReal = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(compId, "text", 1, ContentMode: SpecContentMode.Data,
                Data: JsonSerializer.SerializeToElement(new { text = "Important authored notes." })),
            session.SessionId));
        Assert.True(addReal.IsSuccess, addReal.Error?.Description);

        var blockedWorkflow = await applyPreset.HandleAsync(new ApplyPresetCommand(
            PresetId: "session-visual-clinical",
            SessionId: session.SessionId,
            Force: false));
        Assert.False(blockedWorkflow.IsSuccess);
        Assert.Equal("Preset.OverwriteRequiresForce", blockedWorkflow.Error!.Code);
        Assert.Equal(ErrorType.Conflict, blockedWorkflow.Error.Type);

        // Verify existing authored content was NOT wiped
        var docStillIntact = await repo.LoadSessionDocumentAsync(session.SessionId);
        Assert.NotNull(docStillIntact);
        Assert.Single(docStillIntact!.Session.Components[0].ArticleBlocks);

        // 4. Component-scoped preset on authored component also blocks without Force
        var compPresetPath = Path.Combine(_fx.WorkDir, "article_comp.mbypreset");
        var compPresetJson = """
            {
              "formatVersion": 0,
              "scope": "component",
              "name": "Quick Article Comp",
              "componentPreset": {
                "id": "art_comp",
                "kind": "article",
                "title": "Quick Article",
                "orderedItems": [
                  { "id": "intro_1", "topic": "text", "instanceNumber": 1 }
                ]
              }
            }
            """;
        await File.WriteAllTextAsync(compPresetPath, compPresetJson);

        var blockedComp = await applyPreset.HandleAsync(new ApplyPresetCommand(
            FilePath: compPresetPath,
            SessionId: session.SessionId,
            TargetComponentId: compId,
            Force: false));
        Assert.False(blockedComp.IsSuccess);
        Assert.Equal("Preset.OverwriteRequiresForce", blockedComp.Error!.Code);

        // 5. Force: true succeeds and replaces content with empty PendingSpecs
        var forcedWorkflow = await applyPreset.HandleAsync(new ApplyPresetCommand(
            PresetId: "session-visual-clinical",
            SessionId: session.SessionId,
            Force: true));
        Assert.True(forcedWorkflow.IsSuccess, forcedWorkflow.Error?.Description);
        var docReplaced = await repo.LoadSessionDocumentAsync(session.SessionId);
        Assert.Equal(3, docReplaced!.Session.Components.Count);
        Assert.Empty(docReplaced.Session.Components[0].ArticleBlocks);
        Assert.NotEmpty(docReplaced.PendingSpecs);
    }

    [Fact]
    public async Task SchemaTopics_IncludePreset_AndExcludeRemovedVerify()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var schemaHandler = scope.ServiceProvider.GetRequiredService<GetSchemaHandler>();

        var presetTopic = await schemaHandler.HandleAsync(new GetSchemaQuery(["preset"]));
        Assert.True(presetTopic.IsSuccess, presetTopic.Error?.Description);
        Assert.Contains(presetTopic.Value.Schemas, s => s.Topic == "preset");

        var verifyTopic = await schemaHandler.HandleAsync(new GetSchemaQuery(["verify"]));
        Assert.False(verifyTopic.IsSuccess);
    }
}
