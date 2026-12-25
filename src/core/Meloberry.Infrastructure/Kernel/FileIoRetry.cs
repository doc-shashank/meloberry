using Meloberry.Application.Kernel;

namespace Meloberry.Infrastructure.Kernel;

/// <summary>
/// Bounded retry helpers for transient Windows file/directory locking (antivirus scanners,
/// search indexers, brief handle release races).
/// </summary>
internal static class FileIoRetry
{
    private const int DefaultMaxAttempts = 5;
    private static readonly int[] BackoffMs = [15, 30, 60, 120, 200];

    public static void ExecuteWithRetry(Action action, int maxAttempts = DefaultMaxAttempts)
    {
        ArgumentNullException.ThrowIfNull(action);
        int attempts = Math.Max(1, maxAttempts);
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (attempt + 1 < attempts && IsTransientIoException(ex))
            {
                Thread.Sleep(GetDelayMs(attempt));
            }
        }
    }

    public static T ExecuteWithRetry<T>(Func<T> action, int maxAttempts = DefaultMaxAttempts)
    {
        ArgumentNullException.ThrowIfNull(action);
        int attempts = Math.Max(1, maxAttempts);
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            try
            {
                return action();
            }
            catch (Exception ex) when (attempt + 1 < attempts && IsTransientIoException(ex))
            {
                Thread.Sleep(GetDelayMs(attempt));
            }
        }

        return action();
    }

    public static void MoveFileWithRetry(string source, string destination, bool overwrite = true) =>
        ExecuteWithRetry(() => File.Move(source, destination, overwrite));

    public static void CopyFileWithRetry(string source, string destination, bool overwrite = true) =>
        ExecuteWithRetry(() => File.Copy(source, destination, overwrite));

    public static void WriteAllTextWithRetry(string path, string content) =>
        ExecuteWithRetry(() => File.WriteAllText(path, content));

    public static bool TryDeleteFileWithRetry(
        string path,
        IKernelDiagnostics? diagnostics = null,
        string source = nameof(FileIoRetry))
    {
        if (string.IsNullOrWhiteSpace(path))
            return true;

        try
        {
            ExecuteWithRetry(() =>
            {
                if (File.Exists(path))
                    File.Delete(path);
            });
            return true;
        }
        catch (Exception ex)
        {
            diagnostics?.Record(
                KernelDiagnosticSeverity.Warning,
                source,
                $"Failed to delete file '{path}'.",
                ex);
            return false;
        }
    }

    public static bool TryDeleteDirectoryWithRetry(
        string path,
        IKernelDiagnostics? diagnostics = null,
        string source = nameof(FileIoRetry))
    {
        if (string.IsNullOrWhiteSpace(path))
            return true;

        try
        {
            ExecuteWithRetry(() =>
            {
                if (Directory.Exists(path))
                    Directory.Delete(path, recursive: true);
            });
            return true;
        }
        catch (Exception ex)
        {
            diagnostics?.Record(
                KernelDiagnosticSeverity.Warning,
                source,
                $"Failed to delete directory '{path}'.",
                ex);
            return false;
        }
    }

    public static void MoveDirectoryAcrossVolumesWithRetry(
        string sourceDir,
        string destinationDir,
        IKernelDiagnostics? diagnostics = null)
    {
        try
        {
            ExecuteWithRetry(() => Directory.Move(sourceDir, destinationDir));
        }
        catch (IOException)
        {
            CopyDirectoryContentsWithRetry(sourceDir, destinationDir);
            TryDeleteDirectoryWithRetry(sourceDir, diagnostics, nameof(FileIoRetry));
        }
    }

    public static void CopyDirectoryContentsWithRetry(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
            CopyFileWithRetry(file, Path.Combine(destinationDir, Path.GetFileName(file)), overwrite: true);

        foreach (var subDir in Directory.EnumerateDirectories(sourceDir))
            CopyDirectoryContentsWithRetry(subDir, Path.Combine(destinationDir, Path.GetFileName(subDir)));
    }

    public static void ClearDirectoryContentsWithRetry(
        string directory,
        IKernelDiagnostics? diagnostics = null,
        string source = nameof(FileIoRetry))
    {
        foreach (var file in Directory.EnumerateFiles(directory))
            ExecuteWithRetry(() => File.Delete(file));

        foreach (var subDir in Directory.EnumerateDirectories(directory))
        {
            try
            {
                ExecuteWithRetry(() => Directory.Delete(subDir, recursive: true));
            }
            catch (Exception ex)
            {
                diagnostics?.Record(
                    KernelDiagnosticSeverity.Warning,
                    source,
                    $"Failed to clear subdirectory '{subDir}'.",
                    ex);
                throw;
            }
        }
    }

    private static bool IsTransientIoException(Exception ex) =>
        (ex is IOException and not FileNotFoundException and not DirectoryNotFoundException and not PathTooLongException)
        || ex is UnauthorizedAccessException;

    private static int GetDelayMs(int attempt) =>
        attempt < BackoffMs.Length ? BackoffMs[attempt] : BackoffMs[^1];
}
