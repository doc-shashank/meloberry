using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Presets;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Drafting;

public sealed record GenerateScaffoldCommand(
    string? InputFilePath = null,
    string? InlineJson = null,
    string? OutputPath = null,
    bool AllowPlaceholders = false,
    string? BaseDirectoryOverride = null,
    bool IsPreset = false,
    NormalizedBlueprint? Blueprint = null);

public sealed record GeneratedScaffoldResult(
    string Slug,
    string RawJson,
    string? WrittenPath = null,
    bool RequiresPlaceholderImage = false,
    IReadOnlyList<string>? ReferencedAssetPaths = null,
    IReadOnlyList<string>? PlaceholderSpecsUsed = null,
    IReadOnlyList<string>? Warnings = null);

public sealed class GenerateScaffoldHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IChainTransactionManager? transactionManager = null)
{
    private static readonly JsonSerializerOptions ReadOptions = MeloberryJsonOptions.StrictCamelCase;

    public async Task<Result<GeneratedScaffoldResult>> HandleAsync(GenerateScaffoldCommand command, CancellationToken cancellationToken = default)
    {
        string baseDir = !string.IsNullOrWhiteSpace(command.BaseDirectoryOverride)
            ? workingDirectoryProvider.NormalizeDirectoryPath(command.BaseDirectoryOverride)
            : workingDirectoryProvider.GetCurrentDirectory();

        NormalizedBlueprint blueprint;
        if (command.Blueprint is not null)
        {
            blueprint = command.Blueprint with
            {
                AllowPlaceholders = command.AllowPlaceholders || command.Blueprint.AllowPlaceholders
            };
        }
        else
        {
            var rawRes = await JsonInputLoader.ReadInlineOrWorkspaceFileAsync(
                workingDirectoryProvider,
                command.InlineJson,
                command.InputFilePath,
                entityLabel: "Blueprint",
                missingInputErrorCode: "Json.FileNotFound",
                missingInputMessage: $"Blueprint file '{command.InputFilePath}' was not found.",
                cancellationToken: cancellationToken);
            if (!rawRes.IsSuccess) return rawRes.Error!;

            if (command.InlineJson is null &&
                !string.IsNullOrWhiteSpace(command.InputFilePath) &&
                string.IsNullOrWhiteSpace(command.BaseDirectoryOverride))
            {
                baseDir = Path.GetDirectoryName(Path.GetFullPath(command.InputFilePath)) ?? baseDir;
            }

            var rawInput = rawRes.Value;
            if (string.IsNullOrWhiteSpace(rawInput))
                return new Error("Scaffold.InvalidBlueprint", "Scaffold blueprint JSON cannot be empty.", ErrorType.Validation);

            bool isPreset = command.IsPreset ||
                (!string.IsNullOrWhiteSpace(command.InputFilePath) &&
                 command.InputFilePath.Trim().EndsWith(".mbypreset", StringComparison.OrdinalIgnoreCase));
            var normRes = isPreset
                ? ParsePresetBlueprint(rawInput, command.AllowPlaceholders)
                : ParseDraftBlueprint(rawInput, command.AllowPlaceholders);
            if (!normRes.IsSuccess) return normRes.Error!;
            blueprint = normRes.Value;
        }

        var genRes = ScaffoldGenerator.GenerateSessionIrJson(blueprint, blueprint.AllowPlaceholders);
        if (!genRes.IsSuccess) return genRes.Error!;
        var generated = genRes.Value;

        if (!blueprint.AllowPlaceholders && generated.MissingContentSpecs.Count > 0)
        {
            return new Error(
                "Scaffold.MissingContent",
                $"{generated.MissingContentSpecs.Count} spec(s) are missing content. Provide content or pass --placeholders.",
                ErrorType.Validation,
                Data: generated.MissingContentSpecs);
        }

        string? writtenPath = null;
        if (!string.IsNullOrWhiteSpace(command.OutputPath))
        {
            var outFile = Path.GetFullPath(command.OutputPath);
            if (!outFile.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                outFile = Path.Combine(outFile, $"{generated.Slug}.session.json");
            var parentDir = Path.GetDirectoryName(outFile)!;
            Directory.CreateDirectory(parentDir);

            transactionManager?.NotifyDirectoryMutating(parentDir);
            transactionManager?.BackupFileForRollback(outFile);
            await File.WriteAllTextAsync(outFile, generated.RawJson, cancellationToken);
            if (generated.RequiresPlaceholderImage || generated.ReferencedAssetPaths.Count > 0)
            {
                await DraftAssetMaterializer.MaterializeReferencedAssetsAsync(
                    parentDir,
                    baseDir,
                    generated.ReferencedAssetPaths,
                    generated.RequiresPlaceholderImage,
                    cancellationToken);
            }
            writtenPath = outFile;
        }

        return new GeneratedScaffoldResult(
            Slug: generated.Slug,
            RawJson: generated.RawJson,
            WrittenPath: writtenPath,
            RequiresPlaceholderImage: generated.RequiresPlaceholderImage,
            ReferencedAssetPaths: generated.ReferencedAssetPaths,
            PlaceholderSpecsUsed: generated.PlaceholderSpecsUsed,
            Warnings: generated.Warnings);
    }

    private static Result<NormalizedBlueprint> ParsePresetBlueprint(string rawJson, bool cliAllowPlaceholders)
    {
        var presetRes = JsonInputLoader.Deserialize<MbyPresetFile>(
            rawJson, ReadOptions, entityLabel: "Scaffold preset",
            emptyErrorCode: "Scaffold.InvalidBlueprint",
            nullErrorCode: "Scaffold.InvalidBlueprint");
        if (!presetRes.IsSuccess) return presetRes.Error!;

        var preset = presetRes.Value;
        if (preset.Scope == PresetFileScope.Component)
        {
            if (string.IsNullOrWhiteSpace(preset.Name))
                return new Error("Scaffold.InvalidBlueprint", "Component '.mbypreset' requires a non-empty 'name'.", ErrorType.Validation);
            if (preset.ComponentPreset is null)
                return new Error("Scaffold.InvalidBlueprint", "Component '.mbypreset' requires 'componentPreset'.", ErrorType.Validation);
            return new NormalizedBlueprint(preset.Name, preset.Description, [preset.ComponentPreset], cliAllowPlaceholders);
        }

        if (preset.WorkflowPreset is null)
            return new Error("Scaffold.InvalidBlueprint", "Workflow '.mbypreset' requires 'workflowPreset'.", ErrorType.Validation);
        if (string.IsNullOrWhiteSpace(preset.WorkflowPreset.Name))
            return new Error("Scaffold.InvalidBlueprint", "Workflow '.mbypreset' requires a non-empty 'workflowPreset.name'.", ErrorType.Validation);

        var wf = preset.WorkflowPreset;
        return new NormalizedBlueprint(wf.Name, wf.Description, wf.Components ?? [], cliAllowPlaceholders);
    }

    private static Result<NormalizedBlueprint> ParseDraftBlueprint(string rawJson, bool cliAllowPlaceholders)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return new Error("Scaffold.InvalidBlueprint", "Scaffold blueprint JSON must be an object.", ErrorType.Validation);

            var draft = JsonSerializer.Deserialize<PromptDraftBlueprint>(rawJson, MeloberryJsonOptions.LenientCamelCase);
            if (draft is null)
                return new Error("Scaffold.InvalidBlueprint", "Invalid PromptDraft blueprint JSON.", ErrorType.Validation);

            var title = string.IsNullOrWhiteSpace(draft.Title) ? WorkspaceDraft.DefaultTitle : draft.Title.Trim();
            var comps = draft.Components ?? [];
            return new NormalizedBlueprint(
                title,
                draft.Description,
                comps,
                cliAllowPlaceholders || draft.AllowPlaceholdersOnFinalize);
        }
        catch (JsonException ex)
        {
            return new Error("Json.ParseError", $"Invalid scaffold blueprint JSON: {ex.Message}", ErrorType.Validation, Path: ex.Path);
        }
    }
}
