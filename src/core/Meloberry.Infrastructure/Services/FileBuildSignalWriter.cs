using System.Text;
using Meloberry.Application.Abstractions;
using Meloberry.Infrastructure.Packaging;

namespace Meloberry.Infrastructure.Services;

public sealed class FileBuildSignalWriter(
    IHostMetadataProvider metadataProvider,
    IChainTransactionManager? transactionManager = null,
    IWorkingDirectoryProvider? workingDirectoryProvider = null) : IBuildSignalWriter
{
    public const string SignalFileName = ".mby-signal.txt";

    public async Task<string> WriteWebAppBuiltSignalAsync(
        BuildSignalRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var signalDir = !string.IsNullOrWhiteSpace(request.SignalDirectory)
            ? Path.GetFullPath(request.SignalDirectory.Trim())
            : !string.IsNullOrWhiteSpace(request.StorageDirectory)
                ? MbypkgExporter.ResolveDefaultOutputBaseDirectory(request.StorageDirectory, workingDirectoryProvider)
                : workingDirectoryProvider?.GetCurrentDirectory() ?? Directory.GetCurrentDirectory();

        Directory.CreateDirectory(signalDir);

        var targetPath = Path.Combine(signalDir, SignalFileName);
        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        var meta = metadataProvider.GetMetadata();

        var sb = new StringBuilder();
        sb.AppendLine("version=1");
        sb.AppendLine("event=webapp_built");
        sb.AppendLine($"id={Guid.NewGuid():N}");
        sb.AppendLine($"timestamp={DateTimeOffset.UtcNow:O}");
        sb.AppendLine($"workspace_id={SanitizeLineValue(request.WorkspaceId)}");
        sb.AppendLine($"path={SanitizeLineValue(Path.GetFullPath(request.WebOutputDirectory))}");
        sb.AppendLine($"title={SanitizeLineValue(request.Title)}");
        if (!string.IsNullOrWhiteSpace(request.Source))
            sb.AppendLine($"source={SanitizeLineValue(request.Source)}");
        sb.AppendLine($"producer={SanitizeLineValue($"{meta.ExecutableName}/{meta.Version}")}");

        transactionManager?.BackupFileForRollback(targetPath);
        await WriteAtomicAsync(tempPath, targetPath, sb.ToString(), cancellationToken);
        return targetPath;
    }

    public async Task<string> WriteDraftUpdatedSignalAsync(
        DraftSignalRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var signalDir = !string.IsNullOrWhiteSpace(request.SignalDirectory)
            ? Path.GetFullPath(request.SignalDirectory.Trim())
            : !string.IsNullOrWhiteSpace(request.WorkspacePath)
                ? Path.GetFullPath(request.WorkspacePath.Trim())
                : workingDirectoryProvider?.GetCurrentDirectory() ?? Directory.GetCurrentDirectory();

        Directory.CreateDirectory(signalDir);

        var targetPath = Path.Combine(signalDir, SignalFileName);
        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        var meta = metadataProvider.GetMetadata();

        var sb = new StringBuilder();
        sb.AppendLine("version=1");
        sb.AppendLine("event=draft_updated");
        sb.AppendLine($"id={Guid.NewGuid():N}");
        sb.AppendLine($"timestamp={DateTimeOffset.UtcNow:O}");
        sb.AppendLine($"workspace_path={SanitizeLineValue(Path.GetFullPath(request.WorkspacePath))}");
        sb.AppendLine($"op={SanitizeLineValue(request.Op)}");
        sb.AppendLine($"summary={SanitizeLineValue(request.Summary)}");
        if (!string.IsNullOrWhiteSpace(request.TargetComponentId))
            sb.AppendLine($"target_component_id={SanitizeLineValue(request.TargetComponentId)}");
        if (!string.IsNullOrWhiteSpace(request.TargetSpecId))
            sb.AppendLine($"target_spec_id={SanitizeLineValue(request.TargetSpecId)}");
        if (!string.IsNullOrWhiteSpace(request.Source))
            sb.AppendLine($"source={SanitizeLineValue(request.Source)}");
        sb.AppendLine($"producer={SanitizeLineValue($"{meta.ExecutableName}/{meta.Version}")}");

        transactionManager?.BackupFileForRollback(targetPath);
        await WriteAtomicAsync(tempPath, targetPath, sb.ToString(), cancellationToken);
        return targetPath;
    }

    private static async Task WriteAtomicAsync(
        string tempPath,
        string targetPath,
        string content,
        CancellationToken cancellationToken)
    {
        await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
        await using (var writer = new StreamWriter(fs, new UTF8Encoding(false)))
        {
            await writer.WriteAsync(content);
            await writer.FlushAsync(cancellationToken);
            await fs.FlushAsync(cancellationToken);
        }

        File.Move(tempPath, targetPath, overwrite: true);
    }

    private static string SanitizeLineValue(string? value) =>
        (value ?? string.Empty).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Trim();
}
