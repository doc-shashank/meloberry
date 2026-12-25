using Meloberry.Application.Pdf;

namespace Meloberry.Infrastructure.Pdf;

public sealed class PdfWorkspaceFileSystem : IPdfWorkspaceFileSystem
{
    public void EnsureDirectoryExists(string directoryPath)
    {
        if (!string.IsNullOrWhiteSpace(directoryPath))
            Directory.CreateDirectory(directoryPath);
    }

    public void TryDeleteDirectoryRecursive(string directoryPath)
    {
        try
        {
            if (Directory.Exists(directoryPath))
                Directory.Delete(directoryPath, recursive: true);
        }
        catch { }
    }

    public void TryRollbackMovedProjectPdf(string sourcePdfPath, string movedPdfPath, string projectDirectory, bool projectDirExisted)
    {
        if (!string.Equals(sourcePdfPath, movedPdfPath, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (File.Exists(movedPdfPath) && !File.Exists(sourcePdfPath))
                    File.Move(movedPdfPath, sourcePdfPath);
            }
            catch { }
        }

        if (!projectDirExisted && Directory.Exists(projectDirectory))
        {
            try
            {
                foreach (var dbFile in Directory.EnumerateFiles(projectDirectory, "Doc_*.db*"))
                {
                    try { File.Delete(dbFile); } catch { }
                }
                string figsDir = Path.Combine(projectDirectory, "figures");
                if (Directory.Exists(figsDir) && !Directory.EnumerateFileSystemEntries(figsDir).Any())
                    Directory.Delete(figsDir, recursive: false);
                if (!Directory.EnumerateFileSystemEntries(projectDirectory).Any())
                    Directory.Delete(projectDirectory, recursive: false);
            }
            catch { }
        }
    }

    public async Task WriteTextFileAsync(string outputPath, string content, CancellationToken cancellationToken = default)
    {
        string? parentDir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
            Directory.CreateDirectory(parentDir);

        await File.WriteAllTextAsync(outputPath, content, cancellationToken);
    }
}

internal static class PathFileHelpers
{
    public static string ResolveCanonicalFilePath(string path)
    {
        string full = Path.GetFullPath(path.Trim());
        try
        {
            var info = new FileInfo(full);
            if (info.Exists && info.ResolveLinkTarget(returnFinalTarget: true) is { } resolved)
                return Path.GetFullPath(resolved.FullName);
        }
        catch { }
        return full;
    }

    public static bool IsPathInsideDirectory(string candidatePath, string rootDirectory)
    {
        string fullRoot = Path.GetFullPath(rootDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string fullCand = Path.GetFullPath(candidatePath);
        return fullCand.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
    }

    public static void TryDeleteFileSilent(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        }
        catch { }
    }
}
