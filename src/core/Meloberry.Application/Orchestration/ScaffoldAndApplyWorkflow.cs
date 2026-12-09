using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Orchestration;

public sealed record ScaffoldCommand(
    string? InputFilePath = null,
    string? InlineJson = null,
    string Format = "md",
    string? OutputPath = null,
    bool Apply = false,
    bool AllowPlaceholders = false,
    string? ApplyWorkingDirectory = null,
    string? BaseDirectoryOverride = null);

public sealed record ScaffoldResponse(
    string Format,
    string Slug,
    string? RawJson = null,
    IReadOnlyDictionary<string, string>? MarkdownFiles = null,
    string? WrittenPath = null,
    bool RequiresPlaceholderImage = false,
    IReadOnlyList<string>? ReferencedAssetPaths = null,
    IReadOnlyList<string>? PlaceholderSpecsUsed = null,
    IReadOnlyList<string>? Warnings = null,
    ApplySpecResponse? Applied = null);

public sealed class ScaffoldHandler(
    GenerateScaffoldHandler generateScaffoldHandler,
    ApplySpecHandler applyHandler)
{
    public async Task<Result<ScaffoldResponse>> HandleAsync(ScaffoldCommand command, CancellationToken cancellationToken = default)
    {
        var genRes = await generateScaffoldHandler.HandleAsync(
            new GenerateScaffoldCommand(
                InputFilePath: command.InputFilePath,
                InlineJson: command.InlineJson,
                Format: command.Format,
                OutputPath: command.OutputPath,
                StageForApply: command.Apply,
                AllowPlaceholders: command.AllowPlaceholders,
                BaseDirectoryOverride: command.BaseDirectoryOverride),
            cancellationToken);
        if (!genRes.IsSuccess) return genRes.Error!;

        var staged = genRes.Value;
        try
        {
            ApplySpecResponse? applied = null;
            if (command.Apply)
            {
                var applyCmd = string.Equals(staged.Format, "md", StringComparison.OrdinalIgnoreCase)
                    ? new ApplySpecCommand(null, staged.ApplySourcePath, WorkingDirectory: command.ApplyWorkingDirectory, AssetBaseDirectoryOverride: staged.ApplyAssetBaseDirectory)
                    : new ApplySpecCommand(null, null, staged.RawJson, WorkingDirectory: command.ApplyWorkingDirectory, AssetBaseDirectoryOverride: staged.ApplyAssetBaseDirectory);

                var applyRes = await applyHandler.HandleAsync(applyCmd, cancellationToken);
                if (!applyRes.IsSuccess) return applyRes.Error!;
                applied = applyRes.Value;
            }

            return new ScaffoldResponse(
                Format: staged.Format,
                Slug: staged.Slug,
                RawJson: staged.RawJson,
                MarkdownFiles: staged.MarkdownFiles,
                WrittenPath: staged.WrittenPath,
                RequiresPlaceholderImage: staged.RequiresPlaceholderImage,
                ReferencedAssetPaths: staged.ReferencedAssetPaths,
                PlaceholderSpecsUsed: staged.PlaceholderSpecsUsed,
                Warnings: staged.Warnings,
                Applied: applied);
        }
        finally
        {
            TemporaryWorkspaceCleanup.TryDeleteDirectory(staged.TempStageDirectory);
        }
    }
}
