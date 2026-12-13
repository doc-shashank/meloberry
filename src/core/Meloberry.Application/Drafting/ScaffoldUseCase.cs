using System.Text.Json;
using Meloberry.Application.Kernel;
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
    bool IsPreset = false);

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
        string rawInput;
        string baseDir = !string.IsNullOrWhiteSpace(command.BaseDirectoryOverride)
            ? workingDirectoryProvider.NormalizeDirectoryPath(command.BaseDirectoryOverride)
            : workingDirectoryProvider.GetCurrentDirectory();

        if (command.InlineJson is not null)
        {
            rawInput = command.InlineJson.TrimStart('\uFEFF');
        }
        else if (!string.IsNullOrWhiteSpace(command.InputFilePath) && File.Exists(command.InputFilePath))
        {
            rawInput = (await File.ReadAllTextAsync(command.InputFilePath, cancellationToken)).TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(command.BaseDirectoryOverride))
                baseDir = Path.GetDirectoryName(Path.GetFullPath(command.InputFilePath)) ?? baseDir;
        }
        else
        {
            return new Error("Json.FileNotFound", $"Blueprint file '{command.InputFilePath}' was not found.", ErrorType.NotFound);
        }

        if (string.IsNullOrWhiteSpace(rawInput))
            return new Error("Scaffold.InvalidBlueprint", "Scaffold blueprint JSON cannot be empty.", ErrorType.Validation);

        bool isPreset = command.IsPreset ||
            (!string.IsNullOrWhiteSpace(command.InputFilePath) &&
             command.InputFilePath.Trim().EndsWith(".mbypreset", StringComparison.OrdinalIgnoreCase));
        var normRes = isPreset
            ? ParsePresetBlueprint(rawInput, command.AllowPlaceholders)
            : ParseDraftBlueprint(rawInput, command.AllowPlaceholders);
        if (!normRes.IsSuccess) return normRes.Error!;
        var blueprint = normRes.Value;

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
                await MaterializeAssetsIntoDirectoryAsync(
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
        try
        {
            var preset = JsonSerializer.Deserialize<MbyPresetFile>(rawJson, ReadOptions);
            if (preset is null)
                return new Error("Scaffold.InvalidBlueprint", "Invalid '.mbypreset' blueprint JSON.", ErrorType.Validation);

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
        catch (JsonException ex)
        {
            return new Error("Json.ParseError", $"Invalid scaffold preset JSON: {ex.Message}", ErrorType.Validation, Path: ex.Path);
        }
    }

    private static Result<NormalizedBlueprint> ParseDraftBlueprint(string rawJson, bool cliAllowPlaceholders)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new Error("Scaffold.InvalidBlueprint", "Scaffold blueprint JSON must be an object.", ErrorType.Validation);

            var draft = JsonSerializer.Deserialize<PromptDraftBlueprint>(rawJson, MeloberryJsonOptions.LenientCamelCase);
            if (draft is null)
                return new Error("Scaffold.InvalidBlueprint", "Invalid PromptDraft blueprint JSON.", ErrorType.Validation);

            var title = string.IsNullOrWhiteSpace(draft.Title) ? "Study Module" : draft.Title.Trim();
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

    private static async Task MaterializeAssetsIntoDirectoryAsync(
        string destDir,
        string sourceBaseDir,
        IReadOnlyList<string> relativeAssets,
        bool requiresPlaceholderImage,
        CancellationToken ct)
    {
        if (requiresPlaceholderImage)
        {
            var phPath = Path.Combine(destDir, "assets", "placeholder.png");
            Directory.CreateDirectory(Path.GetDirectoryName(phPath)!);
            if (!File.Exists(phPath))
                await File.WriteAllBytesAsync(phPath, ScaffoldGenerator.PlaceholderPngBytes, ct);
        }

        foreach (var rel in relativeAssets)
        {
            if (PathConfinement.TryResolveInside(sourceBaseDir, rel, out var srcFull) && File.Exists(srcFull) &&
                PathConfinement.TryResolveInside(destDir, rel, out var dstFull))
            {
                if (string.Equals(srcFull, dstFull, StringComparison.OrdinalIgnoreCase))
                    continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dstFull)!);
                File.Copy(srcFull, dstFull, overwrite: true);
            }
        }
    }
}
