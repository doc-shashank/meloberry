using System.Text;
using Meloberry.Application.Kernel;

namespace Meloberry.Infrastructure.Kernel;

internal static class AtomicFileWriter
{
    public static async Task WriteUtf8Async(
        string targetPath,
        string content,
        CancellationToken cancellationToken = default,
        IKernelDiagnostics? diagnostics = null)
    {
        var parentDir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
            Directory.CreateDirectory(parentDir);

        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            await using (var writer = new StreamWriter(fs, new UTF8Encoding(false)))
            {
                await writer.WriteAsync(content.AsMemory(), cancellationToken);
                await writer.FlushAsync(cancellationToken);
                await fs.FlushAsync(cancellationToken);
            }

            FileIoRetry.MoveFileWithRetry(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            FileIoRetry.TryDeleteFileWithRetry(tempPath, diagnostics, nameof(AtomicFileWriter));
        }
    }

    public static async Task WriteBytesAsync(
        string targetPath,
        byte[] content,
        bool restrictToCurrentUserOnUnix = false,
        CancellationToken cancellationToken = default,
        IKernelDiagnostics? diagnostics = null)
    {
        var parentDir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
            Directory.CreateDirectory(parentDir);

        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await fs.WriteAsync(content, cancellationToken);
                await fs.FlushAsync(cancellationToken);
            }

            if (restrictToCurrentUserOnUnix && !OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(tempPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            FileIoRetry.MoveFileWithRetry(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            FileIoRetry.TryDeleteFileWithRetry(tempPath, diagnostics, nameof(AtomicFileWriter));
        }
    }
}
