using System.Text;
using System.Text.Json;
using Meloberry.Application.AgentBridge;
using Meloberry.Application.Kernel;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Packaging;

namespace Meloberry.Infrastructure.AgentBridge;

public sealed class FileBuildSignalWriter(
    IHostMetadataProvider metadataProvider,
    IChainTransactionManager? transactionManager = null,
    IWorkingDirectoryProvider? workingDirectoryProvider = null) : IBuildSignalWriter
{
    public const string EventsRelativePath = ".meloberry/events.jsonl";
    public const int TrimThresholdLines = 250;
    public const int RetainLineCount = 200;

    public static string ResolveEventsFilePath(string signalDirectory) =>
        Path.Combine(signalDirectory, EventsRelativePath.Replace('/', Path.DirectorySeparatorChar));

    public async Task<string> WriteWebAppBuiltSignalAsync(
        BuildSignalRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var signalDir = !string.IsNullOrWhiteSpace(request.SignalDirectory)
            ? (workingDirectoryProvider?.NormalizeDirectoryPath(request.SignalDirectory.Trim()) ?? Path.GetFullPath(request.SignalDirectory.Trim()))
            : !string.IsNullOrWhiteSpace(request.StorageDirectory)
                ? MbypkgExporter.ResolveDefaultOutputBaseDirectory(request.StorageDirectory, workingDirectoryProvider)
                : workingDirectoryProvider?.GetCurrentDirectory() ?? Directory.GetCurrentDirectory();

        var meta = metadataProvider.GetMetadata();
        var fullWebOut = workingDirectoryProvider?.NormalizeDirectoryPath(request.WebOutputDirectory) ?? Path.GetFullPath(request.WebOutputDirectory);

        var entry = new WorkspaceEventLogEntry(
            Version: 1,
            Id: Guid.NewGuid().ToString("N"),
            Timestamp: DateTimeOffset.UtcNow.ToString("O"),
            Event: "webapp_built",
            Source: NormalizeOptional(request.Source),
            Producer: $"{meta.ExecutableName}/{meta.Version}",
            WorkspacePath: null,
            Op: null,
            Summary: null,
            TargetComponentId: null,
            TargetSpecId: null,
            ChangedIds: null,
            WorkspaceId: SanitizeValue(request.WorkspaceId),
            WebOutputPath: SanitizeValue(fullWebOut),
            Title: SanitizeValue(request.Title),
            ChangedAssets: null);

        return await AppendEventEntryAsync(signalDir, entry, cancellationToken);
    }

    public async Task<string> WriteDraftUpdatedSignalAsync(
        DraftSignalRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var effectiveWorkspacePath = !string.IsNullOrWhiteSpace(request.WorkspacePath)
            ? (workingDirectoryProvider?.NormalizeDirectoryPath(request.WorkspacePath.Trim()) ?? Path.GetFullPath(request.WorkspacePath.Trim()))
            : workingDirectoryProvider?.GetCurrentDirectory() ?? Directory.GetCurrentDirectory();

        var signalDir = !string.IsNullOrWhiteSpace(request.SignalDirectory)
            ? (workingDirectoryProvider?.NormalizeDirectoryPath(request.SignalDirectory.Trim()) ?? Path.GetFullPath(request.SignalDirectory.Trim()))
            : effectiveWorkspacePath;

        var meta = metadataProvider.GetMetadata();
        var entry = new WorkspaceEventLogEntry(
            Version: 1,
            Id: Guid.NewGuid().ToString("N"),
            Timestamp: DateTimeOffset.UtcNow.ToString("O"),
            Event: "draft_updated",
            Source: NormalizeOptional(request.Source),
            Producer: $"{meta.ExecutableName}/{meta.Version}",
            WorkspacePath: SanitizeValue(effectiveWorkspacePath),
            Op: SanitizeValue(request.Op),
            Summary: SanitizeValue(request.Summary),
            TargetComponentId: NormalizeOptional(request.TargetComponentId),
            TargetSpecId: NormalizeOptional(request.TargetSpecId),
            ChangedIds: request.ChangedIds is { Count: > 0 } ? request.ChangedIds : null,
            WorkspaceId: null,
            WebOutputPath: null,
            Title: null,
            ChangedAssets: null);

        return await AppendEventEntryAsync(signalDir, entry, cancellationToken);
    }

    public async Task<string> WriteAssetsUpdatedSignalAsync(
        AssetsSignalRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var effectiveWorkspacePath = !string.IsNullOrWhiteSpace(request.WorkspacePath)
            ? (workingDirectoryProvider?.NormalizeDirectoryPath(request.WorkspacePath.Trim()) ?? Path.GetFullPath(request.WorkspacePath.Trim()))
            : workingDirectoryProvider?.GetCurrentDirectory() ?? Directory.GetCurrentDirectory();

        var signalDir = !string.IsNullOrWhiteSpace(request.SignalDirectory)
            ? (workingDirectoryProvider?.NormalizeDirectoryPath(request.SignalDirectory.Trim()) ?? Path.GetFullPath(request.SignalDirectory.Trim()))
            : effectiveWorkspacePath;

        var meta = metadataProvider.GetMetadata();
        var entry = new WorkspaceEventLogEntry(
            Version: 1,
            Id: Guid.NewGuid().ToString("N"),
            Timestamp: DateTimeOffset.UtcNow.ToString("O"),
            Event: "assets_updated",
            Source: NormalizeOptional(request.Source),
            Producer: $"{meta.ExecutableName}/{meta.Version}",
            WorkspacePath: SanitizeValue(effectiveWorkspacePath),
            Op: null,
            Summary: null,
            TargetComponentId: null,
            TargetSpecId: null,
            ChangedIds: null,
            WorkspaceId: null,
            WebOutputPath: null,
            Title: null,
            ChangedAssets: request.ChangedRelativePaths is { Count: > 0 } ? request.ChangedRelativePaths : []);

        return await AppendEventEntryAsync(signalDir, entry, cancellationToken);
    }

    private async Task<string> AppendEventEntryAsync(
        string signalDir,
        WorkspaceEventLogEntry entry,
        CancellationToken cancellationToken)
    {
        var targetPath = ResolveEventsFilePath(signalDir);
        var parentDir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
            Directory.CreateDirectory(parentDir);

        transactionManager?.BackupFileForRollback(targetPath);

        var jsonLine = JsonSerializer.Serialize(entry, MeloberryJsonOptions.CompactCamelCaseIgnoreNull) + "\n";
        var lineBytes = new UTF8Encoding(false).GetBytes(jsonLine);

        var lockPath = targetPath + ".lock";
        FileStream? lockStream = await TryAcquireEventsLockAsync(lockPath, cancellationToken);
        try
        {
            for (int attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    await using (var fs = new FileStream(targetPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true))
                    {
                        await fs.WriteAsync(lineBytes, cancellationToken);
                        await fs.FlushAsync(cancellationToken);
                    }

                    if (lockStream is not null)
                        await TrimIfNeededLockedAsync(targetPath, cancellationToken);
                    return targetPath;
                }
                catch (IOException) when (attempt < 5)
                {
                    await Task.Delay(25, cancellationToken);
                }
            }

            return targetPath;
        }
        finally
        {
            if (lockStream is not null)
            {
                try { await lockStream.DisposeAsync(); } catch { }
            }
        }
    }

    private static async Task<FileStream?> TryAcquireEventsLockAsync(string lockPath, CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException) when (attempt < 7)
            {
                await Task.Delay(25, cancellationToken);
            }
            catch (UnauthorizedAccessException) when (attempt < 7)
            {
                await Task.Delay(25, cancellationToken);
            }
            catch
            {
                return null;
            }
        }
        return null;
    }

    private static async Task TrimIfNeededLockedAsync(string targetPath, CancellationToken cancellationToken)
    {
        try
        {
            var lines = await File.ReadAllLinesAsync(targetPath, cancellationToken);
            if (lines.Length <= TrimThresholdLines)
                return;

            var retained = lines
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .TakeLast(RetainLineCount)
                .ToArray();

            var content = string.Join('\n', retained) + "\n";
            await Meloberry.Infrastructure.Kernel.AtomicFileWriter.WriteUtf8Async(targetPath, content, cancellationToken);
        }
        catch
        {
            // Non-fatal: trimming is best-effort housekeeping.
        }
    }

    private static string? NormalizeOptional(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return SanitizeValue(value);
    }

    private static string SanitizeValue(string? value) =>
        (value ?? string.Empty).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Trim();

    internal sealed record WorkspaceEventLogEntry(
        int Version,
        string Id,
        string Timestamp,
        string Event,
        string? Source,
        string? Producer,
        string? WorkspacePath,
        string? Op,
        string? Summary,
        string? TargetComponentId,
        string? TargetSpecId,
        IReadOnlyList<string>? ChangedIds,
        string? WorkspaceId,
        string? WebOutputPath,
        string? Title,
        IReadOnlyList<string>? ChangedAssets);
}
