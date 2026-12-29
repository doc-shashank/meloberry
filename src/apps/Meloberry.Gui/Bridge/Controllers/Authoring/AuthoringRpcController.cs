using System.Text.Json;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Packaging;
using Meloberry.Application.Workspaces;
using Meloberry.Application.Workspaces.Presets;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class AuthoringRpcController(
    GetSessionEditorHandler getSessionEditorHandler,
    GetSessionCanvasHtmlHandler getSessionCanvasHtmlHandler,
    MutateSessionAuthoringHandler mutateSessionHandler,
    BuildWebAppHandler buildWebAppHandler,
    ExportPackageHandler exportPackageHandler,
    ListPresetsHandler listPresetsHandler,
    SavePresetHandler savePresetHandler,
    DeletePresetHandler deletePresetHandler,
    ApplyPresetHandler applyPresetHandler,
    ImportPresetHandler importPresetHandler,
    ExportPresetHandler exportPresetHandler,
    ISessionIrLoader sessionIrLoader) : IRpcController
{
    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "session.editor.get",
        "session.canvas.html",
        "session.mutate",
        "session.spec.validate",
        "session.export",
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
            case "session.editor.get":
                return RpcParams.Box(await getSessionEditorHandler.HandleAsync(
                    new GetSessionEditorQuery(
                        SessionId: RpcParams.GetString(parameters, "sessionId"),
                        WorkspacePath: RpcParams.GetString(parameters, "workspacePath")),
                    cancellationToken));

            case "session.canvas.html":
                return RpcParams.Box(await getSessionCanvasHtmlHandler.HandleAsync(
                    new GetSessionCanvasHtmlQuery(
                        SessionId: RpcParams.GetString(parameters, "sessionId"),
                        WorkspacePath: RpcParams.GetString(parameters, "workspacePath"),
                        ComponentId: RpcParams.GetString(parameters, "componentId"),
                        QuestionSpecId: RpcParams.GetString(parameters, "questionSpecId"),
                        AppTheme: RpcParams.GetString(parameters, "appTheme")),
                    cancellationToken));

            case "session.mutate":
            {
                var op = RpcParams.GetString(parameters, "op");
                if (string.IsNullOrWhiteSpace(op)) return RpcParams.MissingParam("op");

                var mutationRes = TryBuildRpcMutation(op, parameters);
                if (!mutationRes.IsSuccess) return mutationRes.Error!;

                var command = new MutateSessionAuthoringCommand(
                    Mutation: mutationRes.Value,
                    SessionId: RpcParams.GetString(parameters, "sessionId"),
                    WorkspacePath: RpcParams.GetString(parameters, "workspacePath"));
                return RpcParams.Box(await mutateSessionHandler.HandleAsync(command, cancellationToken));
            }

            case "session.spec.validate":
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

            case "session.export":
                return await HandleExportAsync(parameters, cancellationToken);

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
                    SessionId: RpcParams.GetString(parameters, "sessionId"),
                    WorkspacePath: RpcParams.GetString(parameters, "workspacePath"),
                    TargetComponentId: RpcParams.GetString(parameters, "targetComponentId"),
                    Force: RpcParams.GetBool(parameters, "force", defaultValue: false));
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
                    SessionId: RpcParams.GetString(parameters, "sessionId"),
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
                return new Error("Rpc.MethodNotFound", $"Unsupported authoring/preset method '{method}'.", ErrorType.NotFound);
        }
    }

    private async Task<Result<object?>> HandleExportAsync(JsonElement? parameters, CancellationToken cancellationToken)
    {
        var sessionId = RpcParams.GetString(parameters, "sessionId");
        var workspacePath = RpcParams.GetString(parameters, "workspacePath");
        var editorRes = await getSessionEditorHandler.HandleAsync(
            new GetSessionEditorQuery(sessionId, workspacePath),
            cancellationToken);
        if (!editorRes.IsSuccess) return editorRes.Error!;

        var resolvedSessionId = editorRes.Value.SessionId;
        var rawTitle = editorRes.Value.Session.Title;
        var slug = BuildSafeSlug(rawTitle);

        var rawTarget = (RpcParams.GetString(parameters, "exportTarget") ?? "webApp").Trim().ToLowerInvariant();
        if (rawTarget is not ("webapp" or "mbypkg"))
            return new Error("Export.InvalidTarget", $"Invalid exportTarget '{rawTarget}'. Use 'webApp' or 'mbypkg'.", ErrorType.Validation);

        bool skipInvalid = RpcParams.GetBool(parameters, "skipInvalid", defaultValue: false);
        var explicitOutDir = RpcParams.GetString(parameters, "outputDirectory");
        var explicitOutParent = RpcParams.GetString(parameters, "outputParentDirectory");
        var explicitPkgPath = RpcParams.GetString(parameters, "packageOutputPath");
        var defaultExportDir = RpcParams.GetString(parameters, "defaultExportDirectory");

        string? baseExportDir = null;
        var rawBaseExportDir = !string.IsNullOrWhiteSpace(explicitOutParent)
            ? explicitOutParent
            : defaultExportDir;
        if (!string.IsNullOrWhiteSpace(rawBaseExportDir))
        {
            var ensureDirRes = GuiControllerHelpers.TryEnsureExportDirectory(rawBaseExportDir);
            if (!ensureDirRes.IsSuccess) return ensureDirRes.Error!;
            baseExportDir = ensureDirRes.Value;
        }

        if (rawTarget == "mbypkg")
        {
            var pkgOut = explicitPkgPath;
            if (string.IsNullOrWhiteSpace(pkgOut) && !string.IsNullOrWhiteSpace(baseExportDir))
                pkgOut = Path.Combine(baseExportDir, $"{slug}.mbypkg");

            var expRes = await exportPackageHandler.HandleAsync(
                new ExportPackageCommand(
                    Address: resolvedSessionId,
                    OutputPath: pkgOut,
                    TargetPlatform: RpcParams.GetString(parameters, "targetPlatform") ?? "desktop",
                    IncludeLayout: RpcParams.GetBool(parameters, "includeLayout"),
                    SkipInvalid: skipInvalid),
                cancellationToken);
            if (!expRes.IsSuccess) return expRes.Error!;

            return Result<object?>.Success(new
            {
                targetId = expRes.Value.TargetId,
                exportTarget = "mbypkg",
                packagePath = expRes.Value.PackagePath,
                targetPlatform = expRes.Value.TargetPlatform,
                includedLayout = expRes.Value.IncludedLayout,
                lint = expRes.Value.LintReport,
                warnings = expRes.Value.Warnings,
                skippedItems = expRes.Value.SkippedItems ?? []
            });
        }

        bool singleFile = RpcParams.GetBool(parameters, "singleFile");
        string? webOut = explicitOutDir;
        if (string.IsNullOrWhiteSpace(webOut) && !string.IsNullOrWhiteSpace(baseExportDir))
        {
            webOut = singleFile
                ? Path.Combine(baseExportDir, $"{slug}.html")
                : Path.Combine(baseExportDir, $"{slug}_web");
        }

        var buildRes = await buildWebAppHandler.HandleAsync(
            new BuildWebAppCommand(
                Address: resolvedSessionId,
                OutputDirectory: webOut,
                Verify: RpcParams.GetBool(parameters, "verifyWeb"),
                StaticVerifyOnly: RpcParams.GetBool(parameters, "staticVerifyOnly"),
                IncludeAllThemes: RpcParams.GetBool(parameters, "includeAllThemes", defaultValue: true),
                ThemeOverride: RpcParams.GetString(parameters, "themeOverride"),
                SingleFile: singleFile,
                SkipInvalid: skipInvalid),
            cancellationToken);
        if (!buildRes.IsSuccess) return buildRes.Error!;

        return Result<object?>.Success(new
        {
            targetId = buildRes.Value.TargetId,
            exportTarget = "webApp",
            webAppDirectory = buildRes.Value.OutputDirectory,
            indexHtmlPath = buildRes.Value.IndexHtmlPath,
            singleFile = buildRes.Value.SingleFile,
            lint = buildRes.Value.Lint,
            verify = buildRes.Value.Verify,
            warnings = buildRes.Value.Warnings,
            skippedItems = buildRes.Value.SkippedItems ?? []
        });
    }

    private static string BuildSafeSlug(string? rawTitle)
    {
        if (string.IsNullOrWhiteSpace(rawTitle)) return "study";
        var slug = string.Concat(rawTitle.Trim().Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? char.ToLowerInvariant(ch) : '-')).Trim('-');
        return string.IsNullOrWhiteSpace(slug) ? "study" : slug;
    }

    private static Result<SessionMutation> TryBuildRpcMutation(string rawOp, JsonElement? parameters)
    {
        var op = rawOp.Trim().ToLowerInvariant();
        switch (op)
        {
            case "patch-meta":
            {
                var workflowModeRes = SessionEnumParser.ParseOptionalWorkflowMode(RpcParams.GetString(parameters, "workflowMode"));
                if (!workflowModeRes.IsSuccess) return workflowModeRes.Error!;
                return new SessionMutation.PatchMeta(
                    Title: RpcParams.GetString(parameters, "title"),
                    HasTitle: RpcParams.TryGetProperty(parameters, "title", out _),
                    Description: RpcParams.GetString(parameters, "description"),
                    HasDescription: RpcParams.TryGetProperty(parameters, "description", out _),
                    WorkflowMode: workflowModeRes.Value,
                    UsePdfExtraction: RpcParams.GetNullableBool(parameters, "usePdfExtraction"),
                    SourceText: RpcParams.GetString(parameters, "sourceText"),
                    HasSourceText: RpcParams.TryGetProperty(parameters, "sourceText", out _),
                    Subject: RpcParams.GetString(parameters, "subject"),
                    HasSubject: RpcParams.TryGetProperty(parameters, "subject", out _),
                    Topic: RpcParams.GetString(parameters, "topic"),
                    HasTopic: RpcParams.TryGetProperty(parameters, "topic", out _));
            }

            case "add-comp":
            {
                var kindRes = SessionEnumParser.ParseOptionalComponentKind(RpcParams.GetString(parameters, "componentKind"));
                if (!kindRes.IsSuccess) return kindRes.Error!;
                return new SessionMutation.AddComponent(
                    Kind: kindRes.Value ?? ComponentKind.Article,
                    Title: RpcParams.GetString(parameters, "title"));
            }

            case "rename-comp":
            {
                var compId = RpcParams.GetString(parameters, "componentId");
                var title = RpcParams.GetString(parameters, "title");
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(title))
                    return SessionAuthoringErrors.InvalidInput("'rename-comp' requires componentId and a non-empty title.");
                return new SessionMutation.RenameComponent(compId, title);
            }

            case "rm-comp":
            {
                var compId = RpcParams.GetString(parameters, "componentId");
                if (string.IsNullOrWhiteSpace(compId))
                    return SessionAuthoringErrors.InvalidInput("'rm-comp' requires componentId.");
                return new SessionMutation.RemoveComponent(compId);
            }

            case "move-comp":
            {
                var compId = RpcParams.GetString(parameters, "componentId");
                var targetIndex = RpcParams.GetNullableInt(parameters, "targetIndex");
                if (string.IsNullOrWhiteSpace(compId) || !targetIndex.HasValue)
                    return SessionAuthoringErrors.InvalidInput("'move-comp' requires componentId and targetIndex (0-based).");
                return new SessionMutation.MoveComponent(compId, targetIndex.Value);
            }

            case "add-spec":
            {
                var compId = RpcParams.GetString(parameters, "componentId");
                var topic = RpcParams.GetString(parameters, "topic");
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(topic))
                    return SessionAuthoringErrors.InvalidInput("'add-spec' requires componentId and topic.");
                var contentModeRes = SessionEnumParser.ParseOptionalContentMode(RpcParams.GetString(parameters, "contentMode"));
                if (!contentModeRes.IsSuccess) return contentModeRes.Error!;
                JsonElement? data = RpcParams.TryGetProperty(parameters, "data", out var dataEl) && dataEl.ValueKind == JsonValueKind.Object
                    ? dataEl.Clone()
                    : null;
                return new SessionMutation.AddSpec(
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
                    return SessionAuthoringErrors.InvalidInput("'update-spec' requires componentId and specId.");
                return new SessionMutation.UpdateSpec(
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
                    return SessionAuthoringErrors.InvalidInput("'rm-spec' requires componentId and specId.");
                return new SessionMutation.RemoveSpec(compId, specId);
            }

            case "move-spec":
            {
                var compId = RpcParams.GetString(parameters, "componentId");
                var specId = RpcParams.GetString(parameters, "specId");
                var targetIndex = RpcParams.GetNullableInt(parameters, "targetIndex");
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(specId) || !targetIndex.HasValue)
                    return SessionAuthoringErrors.InvalidInput("'move-spec' requires componentId, specId, and targetIndex (0-based).");
                return new SessionMutation.MoveSpec(compId, specId, targetIndex.Value);
            }

            case "clone-spec":
            {
                var compId = RpcParams.GetString(parameters, "componentId");
                var specId = RpcParams.GetString(parameters, "specId");
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(specId))
                    return SessionAuthoringErrors.InvalidInput("'clone-spec' requires componentId and specId.");
                return new SessionMutation.CloneSpec(compId, specId);
            }

            case "move-spec-to":
            {
                var compId = RpcParams.GetString(parameters, "componentId");
                var specId = RpcParams.GetString(parameters, "specId");
                var targetCompId = RpcParams.GetString(parameters, "targetComponentId");
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(specId) || string.IsNullOrWhiteSpace(targetCompId))
                    return SessionAuthoringErrors.InvalidInput("'move-spec-to' requires componentId, specId, and targetComponentId.");
                return new SessionMutation.MoveSpecTo(compId, specId, targetCompId, RpcParams.GetNullableInt(parameters, "targetIndex"));
            }

            case "set-content":
            {
                var compId = RpcParams.GetString(parameters, "componentId");
                var specId = RpcParams.GetString(parameters, "specId");
                if (string.IsNullOrWhiteSpace(compId) || string.IsNullOrWhiteSpace(specId))
                    return SessionAuthoringErrors.InvalidInput("'set-content' requires componentId and specId.");
                var contentModeRes = SessionEnumParser.ParseOptionalContentMode(RpcParams.GetString(parameters, "contentMode"));
                if (!contentModeRes.IsSuccess) return contentModeRes.Error!;
                JsonElement? data = RpcParams.TryGetProperty(parameters, "data", out var dataEl) && dataEl.ValueKind == JsonValueKind.Object
                    ? dataEl.Clone()
                    : null;
                return new SessionMutation.SetSpecContent(
                    ComponentId: compId,
                    SpecId: specId,
                    ContentMode: contentModeRes.Value ?? SpecContentMode.None,
                    Data: data,
                    BodyFile: RpcParams.GetString(parameters, "bodyFile"));
            }

            default:
                return SessionAuthoringErrors.InvalidOp(rawOp);
        }
    }
}
