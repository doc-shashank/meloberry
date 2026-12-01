using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Application.Abstractions;
using Meloberry.Application.UseCases.Drafts;
using Meloberry.Domain.Common;
using Meloberry.Domain.Drafts;
using Meloberry.Domain.Presets;
using Meloberry.Domain.Scaffolding;

namespace Meloberry.Application.UseCases.Presets;

public sealed record ListPresetsResponse(IReadOnlyList<WorkflowPreset> Presets);

public sealed record SavePresetCommand(string? InputFilePath = null, string? InlineJson = null);
public sealed record DeletePresetCommand(string PresetId);
public sealed record DeletePresetResponse(string PresetId, bool Deleted);
public sealed record ImportPresetCommand(string FilePath);

public sealed record ExportPresetCommand(
    string OutputFilePath,
    string? WorkspacePath = null,
    string? ComponentId = null,
    string? InputFilePath = null,
    string? InlineJson = null,
    string? Name = null,
    string? Description = null,
    bool SaveToLibrary = false);

public sealed record ExportPresetResponse(
    string SavedPath,
    PresetFileScope Scope,
    string Name,
    WorkflowPreset? Preset = null);

public sealed record ApplyPresetCommand(
    string PresetIdOrFilePath,
    string? WorkspacePath = null,
    string? TargetComponentId = null,
    bool EmitSignal = false,
    string? SignalDirectory = null,
    string? Source = null);

public sealed record ApplyPresetResponse(
    string WorkspacePath,
    string PresetName,
    PresetFileScope Scope,
    WorkspaceDraftSnapshot Draft,
    string? SignalPath = null);

internal static class PresetNormalizationHelpers
{
    public static WorkflowPreset NormalizeWorkflowPreset(WorkflowPreset preset, bool isBuiltIn)
    {
        var id = string.IsNullOrWhiteSpace(preset.Id)
            ? $"custom-{ScaffoldGenerator.Slugify(preset.Name, "preset")}-{Guid.NewGuid().ToString("N")[..6]}"
            : preset.Id.Trim();
        var name = string.IsNullOrWhiteSpace(preset.Name) ? "Untitled Preset" : preset.Name.Trim();
        var desc = (preset.Description ?? string.Empty).Trim();

        IReadOnlyList<BlueprintComponent> comps;
        if (preset.Components is { Count: > 0 })
        {
            comps = preset.Components.Select(NormalizeComponent).ToList();
        }
        else if (preset.Selections is { Count: > 0 })
        {
            bool isQuiz = preset.Container == BlueprintContainerKind.StandaloneQuiz;
            comps =
            [
                NormalizeComponent(new BlueprintComponent(
                    isQuiz ? "q1" : "a1",
                    isQuiz ? BlueprintComponentKind.Quiz : BlueprintComponentKind.Article,
                    name,
                    preset.Selections))
            ];
        }
        else
        {
            comps = [];
        }

        return new WorkflowPreset(
            Id: id,
            Name: name,
            Description: desc,
            Container: preset.Container,
            Selections: null,
            Components: comps,
            IsBuiltIn: isBuiltIn);
    }

    public static BlueprintComponent NormalizeComponent(BlueprintComponent comp)
    {
        var items = comp.OrderedItems is { Count: > 0 }
            ? comp.OrderedItems
            : SpecOrderExpander.Expand(comp, useGlobalIndexInId: true);
        return comp with { OrderedItems = items };
    }

    public static BlueprintComponent StripContent(BlueprintComponent comp) =>
        comp with
        {
            OrderedItems = (comp.OrderedItems ?? [])
                .Select(i => i with { Content = null })
                .ToList()
        };

    public static bool IsSameDirectory(string filePath, string targetDirectory)
    {
        var fileDir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (string.IsNullOrWhiteSpace(fileDir)) return false;
        var normFileDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fileDir));
        var normTargetDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDirectory));
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(normFileDir, normTargetDir, cmp);
    }
}

public sealed class ListPresetsHandler(IPresetRepository presetRepository)
{
    public async Task<Result<ListPresetsResponse>> HandleAsync(CancellationToken cancellationToken = default)
    {
        var custom = await presetRepository.ListCustomPresetsAsync(cancellationToken);
        var normalizedCustom = custom
            .Where(p => !BuiltInPresetsCatalog.IsBuiltInId(p.Id))
            .Select(p => PresetNormalizationHelpers.NormalizeWorkflowPreset(p, isBuiltIn: false))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var all = new List<WorkflowPreset>(BuiltInPresetsCatalog.All.Count + normalizedCustom.Count);
        all.AddRange(BuiltInPresetsCatalog.All);
        all.AddRange(normalizedCustom);

        return new ListPresetsResponse(all);
    }
}

public sealed class SavePresetHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IPresetRepository presetRepository)
{
    public async Task<Result<WorkflowPreset>> HandleAsync(SavePresetCommand command, CancellationToken cancellationToken = default)
    {
        string rawJson;
        if (command.InlineJson is not null)
        {
            rawJson = command.InlineJson.TrimStart('\uFEFF');
        }
        else if (!string.IsNullOrWhiteSpace(command.InputFilePath))
        {
            if (!workingDirectoryProvider.FileExists(command.InputFilePath))
                return new Error("Json.FileNotFound", $"Preset file '{command.InputFilePath}' was not found.", ErrorType.NotFound);
            rawJson = (await File.ReadAllTextAsync(command.InputFilePath, cancellationToken)).TrimStart('\uFEFF');
        }
        else
        {
            return new Error("Cli.InvalidArgs", "Provide a preset JSON file path or '-' for stdin.", ErrorType.Validation);
        }

        WorkflowPreset? parsed;
        try
        {
            var node = JsonNode.Parse(rawJson, documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
            if (node is not JsonObject obj)
                return PresetErrors.InvalidInput("Preset JSON must be an object.");

            if (obj.ContainsKey("workflowPreset") || obj.ContainsKey("formatVersion"))
            {
                var wrapper = JsonSerializer.Deserialize<MbyPresetFile>(rawJson, DraftValidationHelpers.JsonOptions);
                if (wrapper?.Scope != PresetFileScope.Workflow || wrapper.WorkflowPreset is null)
                    return PresetErrors.InvalidFile("Only workflow presets can be saved into the preset library.");
                parsed = wrapper.WorkflowPreset with
                {
                    Name = string.IsNullOrWhiteSpace(wrapper.WorkflowPreset.Name) ? wrapper.Name : wrapper.WorkflowPreset.Name,
                    Description = string.IsNullOrWhiteSpace(wrapper.WorkflowPreset.Description) ? (wrapper.Description ?? string.Empty) : wrapper.WorkflowPreset.Description
                };
            }
            else
            {
                parsed = JsonSerializer.Deserialize<WorkflowPreset>(rawJson, DraftValidationHelpers.JsonOptions);
            }
        }
        catch (JsonException ex)
        {
            return new Error("Json.ParseError", $"Invalid preset JSON: {ex.Message}", ErrorType.Validation, Path: ex.Path);
        }

        if (parsed is null || string.IsNullOrWhiteSpace(parsed.Name))
            return PresetErrors.InvalidInput("Preset requires a non-empty 'name'.");

        if (BuiltInPresetsCatalog.IsBuiltInId(parsed.Id))
            return PresetErrors.BuiltInProtected(parsed.Id);

        var normalized = PresetNormalizationHelpers.NormalizeWorkflowPreset(parsed, isBuiltIn: false);
        if (normalized.Components is { Count: > 0 })
        {
            normalized = normalized with
            {
                Components = normalized.Components
                    .Select(PresetNormalizationHelpers.StripContent)
                    .ToList()
            };
        }
        var saved = await presetRepository.SaveCustomPresetAsync(normalized, explicitTargetFilePath: null, cancellationToken);
        return saved;
    }
}

public sealed class DeletePresetHandler(IPresetRepository presetRepository)
{
    public async Task<Result<DeletePresetResponse>> HandleAsync(DeletePresetCommand command, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command.PresetId))
            return new Error("Cli.InvalidArgs", "Preset ID is required.", ErrorType.Validation);

        var id = command.PresetId.Trim();
        if (BuiltInPresetsCatalog.IsBuiltInId(id))
            return PresetErrors.BuiltInProtected(id);

        bool deleted = await presetRepository.DeleteCustomPresetAsync(id, cancellationToken);
        if (!deleted)
            return PresetErrors.NotFound(id);

        return new DeletePresetResponse(id, true);
    }
}

public sealed class ImportPresetHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IPresetRepository presetRepository)
{
    public async Task<Result<WorkflowPreset>> HandleAsync(ImportPresetCommand command, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command.FilePath))
            return new Error("Cli.InvalidArgs", "Preset file path is required.", ErrorType.Validation);

        if (!workingDirectoryProvider.FileExists(command.FilePath))
            return PresetErrors.NotFound(command.FilePath);

        var readRes = await presetRepository.ReadPresetFileAsync(command.FilePath, cancellationToken);
        if (!readRes.IsSuccess) return readRes.Error!;

        var file = readRes.Value;
        if (file.Scope != PresetFileScope.Workflow || file.WorkflowPreset is null)
            return PresetErrors.InvalidFile("Only workflow '.mbypreset' files can be imported into the workflow preset library.");

        var candidate = file.WorkflowPreset with
        {
            Id = BuiltInPresetsCatalog.IsBuiltInId(file.WorkflowPreset.Id) ? string.Empty : file.WorkflowPreset.Id,
            Name = string.IsNullOrWhiteSpace(file.WorkflowPreset.Name) ? file.Name : file.WorkflowPreset.Name,
            Description = string.IsNullOrWhiteSpace(file.WorkflowPreset.Description) ? (file.Description ?? string.Empty) : file.WorkflowPreset.Description
        };

        var normalized = PresetNormalizationHelpers.NormalizeWorkflowPreset(candidate, isBuiltIn: false);
        return await presetRepository.SaveCustomPresetAsync(normalized, explicitTargetFilePath: null, cancellationToken);
    }
}

public sealed class ExportPresetHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository,
    IPresetRepository presetRepository)
{
    public async Task<Result<ExportPresetResponse>> HandleAsync(ExportPresetCommand command, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command.OutputFilePath))
            return new Error("Cli.InvalidArgs", "Output file path (-o / --out) is required for 'preset export'.", ErrorType.Validation);

        var outPath = Path.GetFullPath(command.OutputFilePath.Trim());
        if (!outPath.EndsWith(".mbypreset", StringComparison.OrdinalIgnoreCase))
            outPath += ".mbypreset";

        MbyPresetFile presetFile;
        WorkflowPreset? savedWorkflowPreset = null;

        if (command.InlineJson is not null || !string.IsNullOrWhiteSpace(command.InputFilePath))
        {
            string rawJson;
            if (command.InlineJson is not null)
            {
                rawJson = command.InlineJson.TrimStart('\uFEFF');
            }
            else
            {
                if (!workingDirectoryProvider.FileExists(command.InputFilePath!))
                    return new Error("Json.FileNotFound", $"Input preset file '{command.InputFilePath}' was not found.", ErrorType.NotFound);
                rawJson = (await File.ReadAllTextAsync(command.InputFilePath!, cancellationToken)).TrimStart('\uFEFF');
            }

            var parseRes = ParseInlineExportInput(rawJson, command.Name, command.Description);
            if (!parseRes.IsSuccess) return parseRes.Error!;
            presetFile = parseRes.Value;
        }
        else
        {
            var wsRes = DraftValidationHelpers.ResolveExistingWorkspace(workingDirectoryProvider, command.WorkspacePath);
            if (!wsRes.IsSuccess) return wsRes.Error!;
            var draft = await draftRepository.LoadOrCreateDefaultAsync(wsRes.Value, cancellationToken);
            var snapshot = draft.ToSnapshot();

            if (!string.IsNullOrWhiteSpace(command.ComponentId))
            {
                var comp = (snapshot.Components ?? [])
                    .FirstOrDefault(c => string.Equals(c.Id, command.ComponentId.Trim(), StringComparison.OrdinalIgnoreCase));
                if (comp is null)
                    return DraftErrors.ComponentNotFound(command.ComponentId);

                var compName = !string.IsNullOrWhiteSpace(command.Name) ? command.Name.Trim() : comp.Title;
                var strippedComp = StripContent(PresetNormalizationHelpers.NormalizeComponent(comp));
                presetFile = new MbyPresetFile(
                    FormatVersion: 1,
                    Scope: PresetFileScope.Component,
                    Name: compName,
                    Description: string.IsNullOrWhiteSpace(command.Description) ? null : command.Description.Trim(),
                    WorkflowPreset: null,
                    ComponentPreset: strippedComp);
            }
            else
            {
                var wfName = !string.IsNullOrWhiteSpace(command.Name) ? command.Name.Trim() : (snapshot.Title ?? "Custom Preset");
                var wfDesc = !string.IsNullOrWhiteSpace(command.Description) ? command.Description.Trim() : (snapshot.Description ?? string.Empty);
                var strippedComps = (snapshot.Components ?? [])
                    .Select(c => StripContent(PresetNormalizationHelpers.NormalizeComponent(c)))
                    .ToList();

                var wfPreset = PresetNormalizationHelpers.NormalizeWorkflowPreset(
                    new WorkflowPreset(string.Empty, wfName, wfDesc, snapshot.Container, null, strippedComps, false),
                    isBuiltIn: false);

                presetFile = new MbyPresetFile(
                    FormatVersion: 1,
                    Scope: PresetFileScope.Workflow,
                    Name: wfPreset.Name,
                    Description: string.IsNullOrWhiteSpace(wfPreset.Description) ? null : wfPreset.Description,
                    WorkflowPreset: wfPreset,
                    ComponentPreset: null);
            }
        }

        if (command.SaveToLibrary && presetFile.Scope == PresetFileScope.Workflow && presetFile.WorkflowPreset is not null)
        {
            if (BuiltInPresetsCatalog.IsBuiltInId(presetFile.WorkflowPreset.Id))
                return PresetErrors.BuiltInProtected(presetFile.WorkflowPreset.Id);

            var normalizedWf = PresetNormalizationHelpers.NormalizeWorkflowPreset(presetFile.WorkflowPreset, isBuiltIn: false);
            presetFile = presetFile with { WorkflowPreset = normalizedWf, Name = normalizedWf.Name };

            if (PresetNormalizationHelpers.IsSameDirectory(outPath, presetRepository.PresetsDirectory))
            {
                // In-library deduplication: write once directly to outPath while replacing any existing file with the same preset ID
                savedWorkflowPreset = await presetRepository.SaveCustomPresetAsync(normalizedWf, explicitTargetFilePath: outPath, cancellationToken);
            }
            else
            {
                await presetRepository.WritePresetFileAsync(outPath, presetFile, cancellationToken);
                savedWorkflowPreset = await presetRepository.SaveCustomPresetAsync(normalizedWf, explicitTargetFilePath: null, cancellationToken);
            }
        }
        else
        {
            await presetRepository.WritePresetFileAsync(outPath, presetFile, cancellationToken);
            if (presetFile.Scope == PresetFileScope.Workflow)
                savedWorkflowPreset = presetFile.WorkflowPreset;
        }

        return new ExportPresetResponse(outPath, presetFile.Scope, presetFile.Name, savedWorkflowPreset);
    }

    private static Result<MbyPresetFile> ParseInlineExportInput(string rawJson, string? nameOverride, string? descOverride)
    {
        try
        {
            var node = JsonNode.Parse(rawJson, documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
            if (node is not JsonObject obj)
                return PresetErrors.InvalidInput("Input preset JSON must be an object.");

            if (obj.ContainsKey("formatVersion") || obj.ContainsKey("scope") || obj.ContainsKey("workflowPreset") || obj.ContainsKey("componentPreset"))
            {
                var file = JsonSerializer.Deserialize<MbyPresetFile>(rawJson, DraftValidationHelpers.JsonOptions);
                if (file is null) return PresetErrors.InvalidFile("Input '.mbypreset' JSON cannot be null.");

                var name = !string.IsNullOrWhiteSpace(nameOverride) ? nameOverride.Trim() : file.Name;
                if (string.IsNullOrWhiteSpace(name))
                    return PresetErrors.InvalidFile("Preset requires a non-empty 'name'.");

                var desc = !string.IsNullOrWhiteSpace(descOverride) ? descOverride.Trim() : file.Description;

                if (file.Scope == PresetFileScope.Component)
                {
                    if (file.ComponentPreset is null)
                        return PresetErrors.InvalidFile("Component preset requires 'componentPreset'.");
                    return new MbyPresetFile(1, PresetFileScope.Component, name, desc, null, PresetNormalizationHelpers.NormalizeComponent(file.ComponentPreset));
                }

                if (file.WorkflowPreset is null)
                    return PresetErrors.InvalidFile("Workflow preset requires 'workflowPreset'.");

                var wf = PresetNormalizationHelpers.NormalizeWorkflowPreset(
                    file.WorkflowPreset with { Name = name, Description = desc ?? file.WorkflowPreset.Description },
                    isBuiltIn: false);
                return new MbyPresetFile(1, PresetFileScope.Workflow, wf.Name, string.IsNullOrWhiteSpace(wf.Description) ? null : wf.Description, wf, null);
            }

            var directWf = JsonSerializer.Deserialize<WorkflowPreset>(rawJson, DraftValidationHelpers.JsonOptions);
            if (directWf is null)
                return PresetErrors.InvalidInput("WorkflowPreset JSON cannot be null.");

            var finalName = !string.IsNullOrWhiteSpace(nameOverride) ? nameOverride.Trim() : directWf.Name;
            if (string.IsNullOrWhiteSpace(finalName))
                return PresetErrors.InvalidInput("WorkflowPreset requires a non-empty 'name'.");

            var finalDesc = !string.IsNullOrWhiteSpace(descOverride) ? descOverride.Trim() : directWf.Description;
            var normalized = PresetNormalizationHelpers.NormalizeWorkflowPreset(
                directWf with { Name = finalName, Description = finalDesc },
                isBuiltIn: false);

            return new MbyPresetFile(1, PresetFileScope.Workflow, normalized.Name, string.IsNullOrWhiteSpace(normalized.Description) ? null : normalized.Description, normalized, null);
        }
        catch (JsonException ex)
        {
            return new Error("Json.ParseError", $"Invalid preset input JSON: {ex.Message}", ErrorType.Validation, Path: ex.Path);
        }
    }

    private static BlueprintComponent StripContent(BlueprintComponent comp) =>
        comp with
        {
            OrderedItems = (comp.OrderedItems ?? [])
                .Select(i => i with { Content = null })
                .ToList()
        };
}

public sealed class ApplyPresetHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository,
    IPresetRepository presetRepository,
    IBuildSignalWriter? signalWriter = null,
    IWorkspaceEventBus? eventBus = null)
{
    public async Task<Result<ApplyPresetResponse>> HandleAsync(ApplyPresetCommand command, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command.PresetIdOrFilePath))
            return new Error("Cli.InvalidArgs", "Preset ID or '.mbypreset' file path is required.", ErrorType.Validation);

        var wsRes = DraftValidationHelpers.ResolveExistingWorkspace(workingDirectoryProvider, command.WorkspacePath);
        if (!wsRes.IsSuccess) return wsRes.Error!;
        var fullWs = wsRes.Value;

        var idOrPath = command.PresetIdOrFilePath.Trim();
        MbyPresetFile? resolvedFile = null;

        if (workingDirectoryProvider.FileExists(idOrPath))
        {
            var fileRes = await presetRepository.ReadPresetFileAsync(idOrPath, cancellationToken);
            if (!fileRes.IsSuccess) return fileRes.Error!;
            resolvedFile = fileRes.Value;
        }
        else
        {
            var builtIn = BuiltInPresetsCatalog.FindById(idOrPath);
            var wf = builtIn ?? await presetRepository.FindCustomByIdAsync(idOrPath, cancellationToken);
            if (wf is null)
                return PresetErrors.NotFound(idOrPath);

            resolvedFile = new MbyPresetFile(1, PresetFileScope.Workflow, wf.Name, wf.Description, wf, null);
        }

        var draft = await draftRepository.LoadOrCreateDefaultAsync(fullWs, cancellationToken);
        var currentSnap = draft.ToSnapshot();

        string summary;
        string? targetCompId = null;

        if (resolvedFile.Scope == PresetFileScope.Component)
        {
            if (resolvedFile.ComponentPreset is null)
                return PresetErrors.InvalidFile("Component preset is missing 'componentPreset'.");
            if (string.IsNullOrWhiteSpace(command.TargetComponentId))
                return PresetErrors.ScopeMismatch("Applying a component preset requires '--comp <componentId>'.");

            var applyCompRes = draft.ApplyComponentBlueprint(command.TargetComponentId, resolvedFile.ComponentPreset);
            if (!applyCompRes.IsSuccess) return applyCompRes.Error!;
            summary = applyCompRes.Value.Summary;
            targetCompId = applyCompRes.Value.TargetComponentId;
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(command.TargetComponentId))
                return PresetErrors.ScopeMismatch("Workflow presets apply to the entire draft and cannot be used with '--comp'.");
            if (resolvedFile.WorkflowPreset is null)
                return PresetErrors.InvalidFile("Workflow preset is missing 'workflowPreset'.");

            var wf = PresetNormalizationHelpers.NormalizeWorkflowPreset(resolvedFile.WorkflowPreset, resolvedFile.WorkflowPreset.IsBuiltIn);
            var replacedSnapshot = currentSnap with
            {
                Container = wf.Container,
                Title = string.IsNullOrWhiteSpace(currentSnap.Title) || string.Equals(currentSnap.Title, BuiltInPresetsCatalog.All[0].Name, StringComparison.Ordinal)
                    ? wf.Name
                    : currentSnap.Title,
                Components = wf.Components,
                Selections = null
            };
            draft = WorkspaceDraft.Rehydrate(replacedSnapshot, workingDirectoryOverride: fullWs);
            summary = $"Applied workflow preset '{wf.Name}'.";
        }

        await draftRepository.SaveAsync(fullWs, draft, cancellationToken);

        string? signalPath = null;
        bool shouldEmit = command.EmitSignal || !string.IsNullOrWhiteSpace(command.SignalDirectory);
        if (shouldEmit && signalWriter is not null)
        {
            signalPath = await signalWriter.WriteDraftUpdatedSignalAsync(
                new DraftSignalRequest(
                    WorkspacePath: fullWs,
                    Op: "apply-preset",
                    Summary: summary,
                    TargetComponentId: targetCompId,
                    Source: command.Source,
                    SignalDirectory: command.SignalDirectory ?? fullWs),
                cancellationToken);
        }

        eventBus?.PublishDraftUpdated(new DraftUpdatedEvent(
            WorkspacePath: fullWs,
            Op: "apply-preset",
            Summary: summary,
            TargetComponentId: targetCompId,
            Source: command.Source,
            SignalPath: signalPath));

        bool agentsExists = workingDirectoryProvider.FileExists(Path.Combine(fullWs, "AGENTS.md"));
        var finalSnap = draft.ToSnapshot(agentsMdExistsOverride: agentsExists) with { WorkingDirectory = fullWs };

        return new ApplyPresetResponse(fullWs, resolvedFile.Name, resolvedFile.Scope, finalSnap, signalPath);
    }
}
