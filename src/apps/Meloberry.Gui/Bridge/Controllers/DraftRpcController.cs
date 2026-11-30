using System.Text.Json;
using Meloberry.Application.UseCases.Drafts;
using Meloberry.Application.UseCases.Presets;
using Meloberry.Domain.Common;
using Meloberry.Domain.Drafts;
using Meloberry.Domain.Scaffolding;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class DraftRpcController(
    GetDraftHandler getDraftHandler,
    ReplaceDraftHandler replaceDraftHandler,
    MutateDraftHandler mutateDraftHandler,
    CheckDraftReadinessHandler checkDraftReadinessHandler,
    FinalizeDraftHandler finalizeDraftHandler,
    ListPresetsHandler listPresetsHandler,
    SavePresetHandler savePresetHandler,
    DeletePresetHandler deletePresetHandler,
    ImportPresetHandler importPresetHandler,
    ExportPresetHandler exportPresetHandler,
    ApplyPresetHandler applyPresetHandler) : IRpcController
{
    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "draft.get",
        "draft.replace",
        "draft.mutate",
        "draft.readiness",
        "draft.finalize",
        "preset.list",
        "preset.save",
        "preset.delete",
        "preset.import",
        "preset.export",
        "preset.apply"
    ];

    public async Task<Result<object?>> InvokeAsync(string method, JsonElement? parameters, CancellationToken cancellationToken)
    {
        switch (method.ToLowerInvariant())
        {
            case "draft.get":
                return RpcParams.Box(await getDraftHandler.HandleAsync(
                    new GetDraftQuery(RpcParams.GetString(parameters, "workspacePath")),
                    cancellationToken));

            case "draft.replace":
            {
                var command = new ReplaceDraftCommand(
                    WorkspacePath: RpcParams.GetString(parameters, "workspacePath"),
                    InputFilePath: RpcParams.GetString(parameters, "inputFilePath"),
                    InlineJson: RpcParams.GetRawJsonOrString(parameters, "draft") ?? RpcParams.GetRawJsonOrString(parameters, "inlineJson"),
                    EmitSignal: RpcParams.GetBool(parameters, "emitSignal", defaultValue: true),
                    Source: "gui");
                return RpcParams.Box(await replaceDraftHandler.HandleAsync(command, cancellationToken));
            }

            case "draft.mutate":
            {
                var op = RpcParams.GetString(parameters, "op");
                if (string.IsNullOrWhiteSpace(op)) return RpcParams.MissingParam("op");

                var command = new MutateDraftCommand(
                    Op: op,
                    WorkspacePath: RpcParams.GetString(parameters, "workspacePath"),
                    Title: RpcParams.GetString(parameters, "title"),
                    HasTitle: RpcParams.TryGetProperty(parameters, "title", out _),
                    Description: RpcParams.GetString(parameters, "description"),
                    HasDescription: RpcParams.TryGetProperty(parameters, "description", out _),
                    Container: ParseEnum<BlueprintContainerKind>(RpcParams.GetString(parameters, "container")),
                    AuthoringFormat: ParseEnum<DraftAuthoringFormat>(RpcParams.GetString(parameters, "authoringFormat")),
                    WorkflowMode: ParseEnum<DraftWorkflowMode>(RpcParams.GetString(parameters, "workflowMode")),
                    UseMelomgForPdfs: RpcParams.GetNullableBool(parameters, "useMelomgForPdfs"),
                    AllowPlaceholdersOnFinalize: RpcParams.GetNullableBool(parameters, "allowPlaceholdersOnFinalize"),
                    SourceText: RpcParams.GetString(parameters, "sourceText"),
                    HasSourceText: RpcParams.TryGetProperty(parameters, "sourceText", out _),
                    ComponentKind: ParseEnum<BlueprintComponentKind>(RpcParams.GetString(parameters, "componentKind")),
                    ComponentId: RpcParams.GetString(parameters, "componentId"),
                    TargetComponentId: RpcParams.GetString(parameters, "targetComponentId"),
                    TargetIndex: RpcParams.GetNullableInt(parameters, "targetIndex"),
                    SpecId: RpcParams.GetString(parameters, "specId"),
                    Topic: RpcParams.GetString(parameters, "topic"),
                    Quantity: RpcParams.GetNullableInt(parameters, "quantity") ?? 1,
                    Subtype: RpcParams.GetString(parameters, "subtype"),
                    HasSubtype: RpcParams.TryGetProperty(parameters, "subtype", out _),
                    Notes: RpcParams.GetString(parameters, "notes"),
                    HasNotes: RpcParams.TryGetProperty(parameters, "notes", out _),
                    Modes: RpcParams.GetStringList(parameters, "modes"),
                    HasModes: RpcParams.TryGetProperty(parameters, "modes", out _),
                    ContentMode: ParseEnum<BlueprintContentMode>(RpcParams.GetString(parameters, "contentMode")),
                    RawText: RpcParams.GetString(parameters, "rawText"),
                    MarkdownFilePath: RpcParams.GetString(parameters, "markdownFilePath"),
                    ImagePath: RpcParams.GetString(parameters, "imagePath"),
                    Caption: RpcParams.GetString(parameters, "caption"),
                    AltText: RpcParams.GetString(parameters, "altText"),
                    EmitSignal: RpcParams.GetBool(parameters, "emitSignal", defaultValue: true),
                    Source: "gui");
                return RpcParams.Box(await mutateDraftHandler.HandleAsync(command, cancellationToken));
            }

            case "draft.readiness":
            {
                var query = new CheckDraftReadinessQuery(
                    WorkspacePath: RpcParams.GetString(parameters, "workspacePath"),
                    BlueprintFilePath: RpcParams.GetString(parameters, "blueprintFilePath"),
                    InlineBlueprintJson: RpcParams.GetRawJsonOrString(parameters, "blueprint"));
                return RpcParams.Box(await checkDraftReadinessHandler.HandleAsync(query, cancellationToken));
            }

            case "draft.finalize":
            {
                var command = new FinalizeDraftCommand(
                    WorkspacePath: RpcParams.GetString(parameters, "workspacePath"),
                    AllowPlaceholders: RpcParams.GetBool(parameters, "allowPlaceholders"),
                    OutputDirectory: RpcParams.GetString(parameters, "outputDirectory"),
                    OutputParentDirectory: RpcParams.GetString(parameters, "outputParentDirectory"),
                    IncludeAllThemes: RpcParams.GetBool(parameters, "includeAllThemes"),
                    VerifyWeb: RpcParams.GetBool(parameters, "verifyWeb"),
                    StaticVerifyOnly: RpcParams.GetBool(parameters, "staticVerifyOnly"),
                    EmitSignal: RpcParams.GetBool(parameters, "emitSignal", defaultValue: true));
                return RpcParams.Box(await finalizeDraftHandler.HandleAsync(command, cancellationToken));
            }

            case "preset.list":
                return RpcParams.Box(await listPresetsHandler.HandleAsync(cancellationToken));

            case "preset.save":
            {
                var command = new SavePresetCommand(
                    InputFilePath: RpcParams.GetString(parameters, "inputFilePath"),
                    InlineJson: RpcParams.GetRawJsonOrString(parameters, "preset") ?? RpcParams.GetRawJsonOrString(parameters, "inlineJson"));
                return RpcParams.Box(await savePresetHandler.HandleAsync(command, cancellationToken));
            }

            case "preset.delete":
            {
                var presetId = RpcParams.GetString(parameters, "presetId");
                if (string.IsNullOrWhiteSpace(presetId)) return RpcParams.MissingParam("presetId");
                return RpcParams.Box(await deletePresetHandler.HandleAsync(new DeletePresetCommand(presetId), cancellationToken));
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

            case "preset.apply":
            {
                var presetIdOrPath = RpcParams.GetString(parameters, "presetIdOrFilePath")
                    ?? RpcParams.GetString(parameters, "presetId");
                if (string.IsNullOrWhiteSpace(presetIdOrPath)) return RpcParams.MissingParam("presetIdOrFilePath");
                var command = new ApplyPresetCommand(
                    PresetIdOrFilePath: presetIdOrPath,
                    WorkspacePath: RpcParams.GetString(parameters, "workspacePath"),
                    TargetComponentId: RpcParams.GetString(parameters, "targetComponentId"),
                    EmitSignal: RpcParams.GetBool(parameters, "emitSignal", defaultValue: true),
                    Source: "gui");
                return RpcParams.Box(await applyPresetHandler.HandleAsync(command, cancellationToken));
            }

            default:
                return new Error("Rpc.MethodNotFound", $"Unsupported draft/preset method '{method}'.", ErrorType.NotFound);
        }
    }

    private static TEnum? ParseEnum<TEnum>(string? raw) where TEnum : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var normalized = raw.Trim().Replace("-", string.Empty).Replace("_", string.Empty);
        return Enum.TryParse<TEnum>(normalized, ignoreCase: true, out var value) ? value : null;
    }
}
