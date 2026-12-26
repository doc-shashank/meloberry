using System.Text.Json;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Drafting;
using Meloberry.Application.Orchestration;
using Meloberry.Application.WebApp;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class DraftRpcController(
    GetDraftHandler getDraftHandler,
    GetDraftCanvasHtmlHandler getDraftCanvasHtmlHandler,
    MutateDraftHandler mutateDraftHandler,
    CheckDraftReadinessHandler checkDraftReadinessHandler,
    FinalizeDraftHandler finalizeDraftHandler,
    ListPresetsHandler listPresetsHandler,
    SavePresetHandler savePresetHandler,
    DeletePresetHandler deletePresetHandler,
    ApplyPresetHandler applyPresetHandler,
    ImportPresetHandler importPresetHandler,
    ExportPresetHandler exportPresetHandler,
    ISessionIrLoader sessionIrLoader,
    IWorkspaceRepository? workspaceRepository = null) : IRpcController
{
    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "draft.get",
        "draft.canvas.html",
        "draft.mutate",
        "draft.spec.validate",
        "draft.readiness",
        "draft.syncLocal",
        "draft.finalize",
        "preset.list",
        "preset.save",
        "preset.delete",
        "preset.apply",
        "preset.import",
        "preset.export"
    ];

    public async Task<Result<object?>> InvokeAsync(string method, JsonElement? parameters, CancellationToken cancellationToken)
    {
        switch (method.ToLowerInvariant())
        {
            case "draft.get":
                return RpcParams.Box(await getDraftHandler.HandleAsync(
                    new GetDraftQuery(RpcParams.GetString(parameters, "workspacePath")),
                    cancellationToken));

            case "draft.canvas.html":
                return RpcParams.Box(await getDraftCanvasHtmlHandler.HandleAsync(
                    new GetDraftCanvasHtmlQuery(
                        WorkspacePath: RpcParams.GetString(parameters, "workspacePath"),
                        ComponentId: RpcParams.GetString(parameters, "componentId"),
                        QuestionSpecId: RpcParams.GetString(parameters, "questionSpecId"),
                        AppTheme: RpcParams.GetString(parameters, "appTheme")),
                    cancellationToken));

            case "draft.mutate":
            {
                var op = RpcParams.GetString(parameters, "op");
                if (string.IsNullOrWhiteSpace(op)) return RpcParams.MissingParam("op");

                var mutationRes = TryBuildRpcMutation(op, parameters);
                if (!mutationRes.IsSuccess) return mutationRes.Error!;

                var command = new MutateDraftCommand(
                    Mutation: mutationRes.Value,
                    WorkspacePath: RpcParams.GetString(parameters, "workspacePath"));
                return RpcParams.Box(await mutateDraftHandler.HandleAsync(command, cancellationToken));
            }

            case "draft.spec.validate":
            {
                var topic = RpcParams.GetString(parameters, "topic");
                if (string.IsNullOrWhiteSpace(topic))
                    return RpcParams.MissingParam("topic");

                JsonElement? data = RpcParams.TryGetProperty(parameters, "data", out var dataEl) && dataEl.ValueKind == JsonValueKind.Object
                    ? dataEl.Clone()
                    : null;
                var bodyFile = RpcParams.GetString(parameters, "bodyFile");
                var workspacePath = RpcParams.GetString(parameters, "workspacePath");

                if (data is null && string.IsNullOrWhiteSpace(bodyFile))
                    return Result<object?>.Success(new { valid = true, isEmpty = true });

                var parseRes = await sessionIrLoader.ParseSpecDataAsync(
                    topic,
                    data,
                    bodyFile,
                    workspacePath,
                    cancellationToken: cancellationToken);

                return parseRes.IsSuccess
                    ? Result<object?>.Success(new { valid = true })
                    : Result<object?>.Success(new
                    {
                        valid = false,
                        error = parseRes.Error!.Description,
                        hint = parseRes.Error.Hint
                    });
            }

            case "draft.readiness":
            {
                var query = new CheckDraftReadinessQuery(
                    WorkspacePath: RpcParams.GetString(parameters, "workspacePath"),
                    BlueprintFilePath: RpcParams.GetString(parameters, "blueprintFilePath"),
                    InlineBlueprintJson: RpcParams.GetRawJsonOrString(parameters, "blueprint"));
                return RpcParams.Box(await checkDraftReadinessHandler.HandleAsync(query, cancellationToken));
            }

            case "draft.synclocal":
            {
                var wsPath = RpcParams.GetString(parameters, "workspacePath");
                var sessionId = RpcParams.GetString(parameters, "sessionId");
                var readinessRes = await checkDraftReadinessHandler.HandleAsync(
                    new CheckDraftReadinessQuery(WorkspacePath: wsPath),
                    cancellationToken);
                if (!readinessRes.IsSuccess) return readinessRes.Error!;

                if (readinessRes.Value.IsReady)
                {
                    var finRes = await finalizeDraftHandler.HandleAsync(
                        new FinalizeDraftCommand(
                            WorkspacePath: wsPath,
                            SessionId: sessionId,
                            AllowPlaceholders: false,
                            ExportTarget: DraftExportTarget.LocalOnly),
                        cancellationToken);
                    if (finRes.IsSuccess)
                    {
                        return Result<object?>.Success(new
                        {
                            synced = true,
                            ready = true,
                            status = "Ready",
                            sessionId = finRes.Value.TargetId,
                            readiness = readinessRes.Value
                        });
                    }

                    await MarkSessionDraftIfTrackedAsync(wsPath, sessionId, cancellationToken);
                    return Result<object?>.Success(new
                    {
                        synced = false,
                        ready = false,
                        status = "Draft",
                        sessionId,
                        readiness = readinessRes.Value,
                        error = finRes.Error!.Description
                    });
                }

                await MarkSessionDraftIfTrackedAsync(wsPath, sessionId, cancellationToken);
                return Result<object?>.Success(new
                {
                    synced = false,
                    ready = false,
                    status = "Draft",
                    sessionId,
                    readiness = readinessRes.Value
                });
            }

            case "draft.finalize":
            {
                var exportTargetRes = DraftEnumParser.ParseOptionalExportTarget(RpcParams.GetString(parameters, "exportTarget"));
                if (!exportTargetRes.IsSuccess) return exportTargetRes.Error!;

                var target = exportTargetRes.Value ?? Domain.Drafting.Drafts.DraftExportTarget.WebApp;
                var explicitOutDir = RpcParams.GetString(parameters, "outputDirectory");
                var explicitOutParent = RpcParams.GetString(parameters, "outputParentDirectory");
                var explicitPkgPath = RpcParams.GetString(parameters, "packageOutputPath");
                var defaultExportDir = RpcParams.GetString(parameters, "defaultExportDirectory");

                if (!string.IsNullOrWhiteSpace(defaultExportDir))
                {
                    var fullExportDir = Path.GetFullPath(defaultExportDir.Trim());
                    Directory.CreateDirectory(fullExportDir);
                    if (string.IsNullOrWhiteSpace(explicitOutDir) && string.IsNullOrWhiteSpace(explicitOutParent) &&
                        target == Domain.Drafting.Drafts.DraftExportTarget.WebApp)
                    {
                        explicitOutParent = fullExportDir;
                    }
                    if (string.IsNullOrWhiteSpace(explicitPkgPath) &&
                        target == Domain.Drafting.Drafts.DraftExportTarget.Mbypkg)
                    {
                        var draftRes = await getDraftHandler.HandleAsync(new GetDraftQuery(RpcParams.GetString(parameters, "workspacePath")), cancellationToken);
                        var rawTitle = draftRes.IsSuccess ? draftRes.Value.Draft?.Title : null;
                        var slug = string.IsNullOrWhiteSpace(rawTitle)
                            ? "study"
                            : string.Concat(rawTitle.Trim().Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? char.ToLowerInvariant(ch) : '-')).Trim('-');
                        if (string.IsNullOrWhiteSpace(slug)) slug = "study";
                        explicitPkgPath = Path.Combine(fullExportDir, $"{slug}.mbypkg");
                    }
                }

                var command = new FinalizeDraftCommand(
                    WorkspacePath: RpcParams.GetString(parameters, "workspacePath"),
                    AllowPlaceholders: RpcParams.GetBool(parameters, "allowPlaceholders"),
                    OutputDirectory: explicitOutDir,
                    OutputParentDirectory: explicitOutParent,
                    IncludeAllThemes: RpcParams.GetBool(parameters, "includeAllThemes", defaultValue: true),
                    VerifyWeb: RpcParams.GetBool(parameters, "verifyWeb"),
                    StaticVerifyOnly: RpcParams.GetBool(parameters, "staticVerifyOnly"),
                    ExportTarget: target,
                    PackageOutputPath: explicitPkgPath,
                    TargetPlatform: RpcParams.GetString(parameters, "targetPlatform") ?? "desktop",
                    IncludeLayout: RpcParams.GetBool(parameters, "includeLayout"),
                    ThemeOverride: RpcParams.GetString(parameters, "themeOverride"),
                    SingleFile: RpcParams.GetBool(parameters, "singleFile"));
                return RpcParams.Box(await finalizeDraftHandler.HandleAsync(command, cancellationToken));
            }

            case "preset.list":
                return RpcParams.Box(await listPresetsHandler.HandleAsync(cancellationToken));

            case "preset.save":
            {
                var command = new SavePresetCommand(
                    InputFilePath: RpcParams.GetString(parameters, "inputFilePath"),
                    InlineJson: RpcParams.GetRawJsonOrString(parameters, "preset"));
                return RpcParams.Box(await savePresetHandler.HandleAsync(command, cancellationToken));
            }

            case "preset.delete":
            {
                var presetId = RpcParams.GetString(parameters, "presetId");
                if (string.IsNullOrWhiteSpace(presetId)) return RpcParams.MissingParam("presetId");
                return RpcParams.Box(await deletePresetHandler.HandleAsync(new DeletePresetCommand(presetId), cancellationToken));
            }

            case "preset.apply":
            {
                var presetId = RpcParams.GetString(parameters, "presetId");
                var filePath = RpcParams.GetString(parameters, "filePath");
                if (string.IsNullOrWhiteSpace(presetId) && string.IsNullOrWhiteSpace(filePath))
                    return RpcParams.MissingParam("presetId");
                var command = new ApplyPresetCommand(
                    PresetId: presetId,
                    FilePath: filePath,
                    WorkspacePath: RpcParams.GetString(parameters, "workspacePath"),
                    TargetComponentId: RpcParams.GetString(parameters, "targetComponentId"));
                return RpcParams.Box(await applyPresetHandler.HandleAsync(command, cancellationToken));
            }

            case "preset.import":
            {
                var filePath = RpcParams.GetString(parameters, "filePath");
                if (string.IsNullOrWhiteSpace(filePath)) return RpcParams.MissingParam("filePath");
                return RpcParams.Box(await importPresetHandler.HandleAsync(new ImportPresetCommand(filePath), cancellationToken));
            }

            case "preset.export":
            {
                var outputFilePath = RpcParams.GetString(parameters, "outputFilePath");
                if (string.IsNullOrWhiteSpace(outputFilePath)) return RpcParams.MissingParam("outputFilePath");
                var command = new ExportPresetCommand(
                    OutputFilePath: outputFilePath,
                    WorkspacePath: RpcParams.GetString(parameters, "workspacePath"),
                    ComponentId: RpcParams.GetString(parameters, "componentId"),
                    InputFilePath: RpcParams.GetString(parameters, "inputFilePath"),
                    InlineJson: RpcParams.GetRawJsonOrString(parameters, "preset"),
                    Name: RpcParams.GetString(parameters, "name"),
                    Description: RpcParams.GetString(parameters, "description"),
                    SaveToLibrary: RpcParams.GetBool(parameters, "saveToLibrary"));
                return RpcParams.Box(await exportPresetHandler.HandleAsync(command, cancellationToken));
            }

            default:
                return new Error("Rpc.MethodNotFound", $"Unsupported draft/preset method '{method}'.", ErrorType.NotFound);
        }
    }

    private async Task MarkSessionDraftIfTrackedAsync(string? workspacePath, string? sessionId, CancellationToken cancellationToken)
    {
        if (workspaceRepository is null)
            return;

        var draftRes = await getDraftHandler.HandleAsync(new GetDraftQuery(workspacePath), cancellationToken);
        if (!draftRes.IsSuccess)
            return;

        var snap = draftRes.Value.Draft;
        var resolvedWs = draftRes.Value.WorkspacePath;
        var sid = !string.IsNullOrWhiteSpace(sessionId)
            ? sessionId.Trim()
            : !string.IsNullOrWhiteSpace(snap.PublishedSessionId)
                ? snap.PublishedSessionId.Trim()
                : Path.GetFileName(resolvedWs.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        if (string.IsNullOrWhiteSpace(sid) || !sid.StartsWith("Session_", StringComparison.Ordinal))
            return;

        var entry = await workspaceRepository.GetCatalogEntryAsync(sid, cancellationToken);
        if (entry is null)
            return;

        int articleCount = (snap.Components ?? []).Count(c => c.Kind == BlueprintComponentKind.Article);
        int questionCount = (snap.Components ?? []).Where(c => c.Kind == BlueprintComponentKind.Quiz).Sum(c => c.OrderedItems?.Count ?? 0);
        await workspaceRepository.UpsertDraftSessionCatalogAsync(
            sid,
            snap.Title,
            snap.Description,
            resolvedWs,
            articleCount,
            questionCount,
            subject: snap.Subject,
            topic: snap.Topic,
            forceDraftStatus: true,
            cancellationToken: cancellationToken);
    }

    private static Result<DraftMutation> TryBuildRpcMutation(string rawOp, JsonElement? parameters)
    {
        var op = rawOp.Trim().ToLowerInvariant();
        switch (op)
        {
            case "patch-meta":
            {
                var workflowModeRes = DraftEnumParser.ParseOptionalWorkflowMode(RpcParams.GetString(parameters, "workflowMode"));
                if (!workflowModeRes.IsSuccess) return workflowModeRes.Error!;
                return new DraftMutation.PatchMeta(
                    Title: RpcParams.GetString(parameters, "title"),
                    HasTitle: RpcParams.TryGetProperty(parameters, "title", out _),
                    Description: RpcParams.GetString(parameters, "description"),
                    HasDescription: RpcParams.TryGetProperty(parameters, "description", out _),
                    WorkflowMode: workflowModeRes.Value,
                    UsePdfExtraction: RpcParams.GetNullableBool(parameters, "usePdfExtraction"),
                    AllowPlaceholdersOnFinalize: RpcParams.GetNullableBool(parameters, "allowPlaceholdersOnFinalize"),
                    SourceText: RpcParams.GetString(parameters, "sourceText"),
                    HasSourceText: RpcParams.TryGetProperty(parameters, "sourceText", out _),
                    Subject: RpcParams.GetString(parameters, "subject"),
                    HasSubject: RpcParams.TryGetProperty(parameters, "subject", out _),
                    Topic: RpcParams.GetString(parameters, "topic"),
                    HasTopic: RpcParams.TryGetProperty(parameters, "topic", out _));
            }

            case "add-comp":
            {
                var kindRes = DraftEnumParser.ParseOptionalComponentKind(RpcParams.GetString(parameters, "componentKind"));
                if (!kindRes.IsSuccess) return kindRes.Error!;
                return new DraftMutation.AddComponent(
                    Kind: kindRes.Value ?? Domain.Drafting.Scaffolding.BlueprintComponentKind.Article,
                    Title: RpcParams.GetString(parameters, "title"));
            }

            case "rename-comp":
            {
                var compId = RpcParams.GetString(parameters, "componentId");
                var title = RpcParams.GetString(parameters, "title");
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(title))
                    return DraftErrors.InvalidInput("'rename-comp' requires componentId and a non-empty title.");
                return new DraftMutation.RenameComponent(compId, title);
            }

            case "rm-comp":
            {
                var compId = RpcParams.GetString(parameters, "componentId");
                if (string.IsNullOrWhiteSpace(compId))
                    return DraftErrors.InvalidInput("'rm-comp' requires componentId.");
                return new DraftMutation.RemoveComponent(compId);
            }

            case "move-comp":
            {
                var compId = RpcParams.GetString(parameters, "componentId");
                var targetIndex = RpcParams.GetNullableInt(parameters, "targetIndex");
                if (string.IsNullOrWhiteSpace(compId) || !targetIndex.HasValue)
                    return DraftErrors.InvalidInput("'move-comp' requires componentId and targetIndex (0-based).");
                return new DraftMutation.MoveComponent(compId, targetIndex.Value);
            }

            case "add-spec":
            {
                var compId = RpcParams.GetString(parameters, "componentId");
                var topic = RpcParams.GetString(parameters, "topic");
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(topic))
                    return DraftErrors.InvalidInput("'add-spec' requires componentId and topic.");
                var contentModeRes = DraftEnumParser.ParseOptionalContentMode(RpcParams.GetString(parameters, "contentMode"));
                if (!contentModeRes.IsSuccess) return contentModeRes.Error!;
                JsonElement? data = RpcParams.TryGetProperty(parameters, "data", out var dataEl) && dataEl.ValueKind == JsonValueKind.Object
                    ? dataEl.Clone()
                    : null;
                return new DraftMutation.AddSpec(
                    ComponentId: compId,
                    Topic: topic,
                    Quantity: RpcParams.GetNullableInt(parameters, "quantity") ?? 1,
                    Subtype: RpcParams.GetString(parameters, "subtype"),
                    Modes: RpcParams.GetStringList(parameters, "modes"),
                    Notes: RpcParams.GetString(parameters, "notes"),
                    ContentMode: contentModeRes.Value,
                    Data: data,
                    BodyFile: RpcParams.GetString(parameters, "bodyFile"),
                    SpecId: RpcParams.GetString(parameters, "specId"));
            }

            case "update-spec":
            {
                var compId = RpcParams.GetString(parameters, "componentId");
                var specId = RpcParams.GetString(parameters, "specId");
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(specId))
                    return DraftErrors.InvalidInput("'update-spec' requires componentId and specId.");
                return new DraftMutation.UpdateSpec(
                    ComponentId: compId,
                    SpecId: specId,
                    Subtype: RpcParams.GetString(parameters, "subtype"),
                    HasSubtype: RpcParams.TryGetProperty(parameters, "subtype", out _),
                    Notes: RpcParams.GetString(parameters, "notes"),
                    HasNotes: RpcParams.TryGetProperty(parameters, "notes", out _),
                    Modes: RpcParams.GetStringList(parameters, "modes"),
                    HasModes: RpcParams.TryGetProperty(parameters, "modes", out _));
            }

            case "rm-spec":
            {
                var compId = RpcParams.GetString(parameters, "componentId");
                var specId = RpcParams.GetString(parameters, "specId");
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(specId))
                    return DraftErrors.InvalidInput("'rm-spec' requires componentId and specId.");
                return new DraftMutation.RemoveSpec(compId, specId);
            }

            case "move-spec":
            {
                var compId = RpcParams.GetString(parameters, "componentId");
                var specId = RpcParams.GetString(parameters, "specId");
                var targetIndex = RpcParams.GetNullableInt(parameters, "targetIndex");
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(specId) || !targetIndex.HasValue)
                    return DraftErrors.InvalidInput("'move-spec' requires componentId, specId, and targetIndex (0-based).");
                return new DraftMutation.MoveSpec(compId, specId, targetIndex.Value);
            }

            case "clone-spec":
            {
                var compId = RpcParams.GetString(parameters, "componentId");
                var specId = RpcParams.GetString(parameters, "specId");
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(specId))
                    return DraftErrors.InvalidInput("'clone-spec' requires componentId and specId.");
                return new DraftMutation.CloneSpec(compId, specId);
            }

            case "move-spec-to":
            {
                var compId = RpcParams.GetString(parameters, "componentId");
                var specId = RpcParams.GetString(parameters, "specId");
                var targetCompId = RpcParams.GetString(parameters, "targetComponentId");
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(specId) || string.IsNullOrWhiteSpace(targetCompId))
                    return DraftErrors.InvalidInput("'move-spec-to' requires sourceComponentId, specId, and targetComponentId.");
                return new DraftMutation.MoveSpecTo(compId, specId, targetCompId, RpcParams.GetNullableInt(parameters, "targetIndex"));
            }

            case "set-content":
            {
                var compId = RpcParams.GetString(parameters, "componentId");
                var specId = RpcParams.GetString(parameters, "specId");
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(specId))
                    return DraftErrors.InvalidInput("'set-content' requires componentId and specId.");
                var contentModeRes = DraftEnumParser.ParseOptionalContentMode(RpcParams.GetString(parameters, "contentMode"));
                if (!contentModeRes.IsSuccess) return contentModeRes.Error!;
                JsonElement? data = RpcParams.TryGetProperty(parameters, "data", out var dataEl) && dataEl.ValueKind == JsonValueKind.Object
                    ? dataEl.Clone()
                    : null;
                return new DraftMutation.SetSpecContent(
                    ComponentId: compId,
                    SpecId: specId,
                    ContentMode: contentModeRes.Value ?? Domain.Drafting.Scaffolding.BlueprintContentMode.None,
                    Data: data,
                    BodyFile: RpcParams.GetString(parameters, "bodyFile"));
            }

            default:
                return DraftErrors.InvalidOp(rawOp);
        }
    }
}
