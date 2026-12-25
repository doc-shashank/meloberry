using Meloberry.Application.Kernel;
using Meloberry.Domain.Kernel;

namespace Meloberry.Infrastructure.Kernel;

public sealed class MeloberryStorageOptions : IStoragePathProvider
{
    public string AppDataDirectory { get; set; } = ResolveDefaultAppDataDirectory();
    public string SessionsDirectory => Path.Combine(AppDataDirectory, "sessions");
    public string UploadsDirectory => Path.Combine(AppDataDirectory, "uploads");
    public string AppSettingsDbPath => Path.Combine(AppDataDirectory, "app_settings.db");
    public string PdfCacheDirectory => Path.Combine(AppDataDirectory, "pdf_cache");
    public string LogsDirectory => Path.Combine(AppDataDirectory, "logs");

    internal static string ResolveDefaultAppDataDirectory()
    {
        var overrideDir = Environment.GetEnvironmentVariable("MBY_APP_DATA");
        return !string.IsNullOrWhiteSpace(overrideDir)
            ? Path.GetFullPath(overrideDir)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Meloberry", "studio");
    }
}

public sealed class WorkingDirectoryProvider : IWorkingDirectoryProvider
{
    public string GetCurrentDirectory() => Directory.GetCurrentDirectory();

    public string NormalizeDirectoryPath(string? explicitPath) =>
        string.IsNullOrWhiteSpace(explicitPath) ? Directory.GetCurrentDirectory() : Path.GetFullPath(explicitPath.Trim());

    public string ResolvePath(string path) => NormalizeDirectoryPath(path);

    public bool DirectoryExists(string path) => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path);

    public bool FileExists(string path) => !string.IsNullOrWhiteSpace(path) && File.Exists(path);
}

public sealed class MutableWorkingDirectoryProvider : IMutableWorkingDirectoryProvider
{
    private readonly Lock _gate = new();
    private string _activeDirectory;

    public MutableWorkingDirectoryProvider(string? initialDirectory = null)
    {
        _activeDirectory = !string.IsNullOrWhiteSpace(initialDirectory)
            ? Path.GetFullPath(initialDirectory.Trim())
            : Directory.GetCurrentDirectory();
    }

    public string ActiveDirectory
    {
        get
        {
            lock (_gate) return _activeDirectory;
        }
    }

    public Result<string> SetActiveDirectory(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
            return SessionErrors.InvalidWorkingDirectory(directoryPath ?? string.Empty);

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(directoryPath.Trim());
        }
        catch
        {
            return SessionErrors.InvalidWorkingDirectory(directoryPath);
        }

        if (!Directory.Exists(fullPath))
            return SessionErrors.InvalidWorkingDirectory(fullPath);

        lock (_gate) _activeDirectory = fullPath;
        return fullPath;
    }

    public string GetCurrentDirectory() => ActiveDirectory;

    public string NormalizeDirectoryPath(string? explicitPath)
    {
        if (string.IsNullOrWhiteSpace(explicitPath))
            return ActiveDirectory;

        var trimmed = explicitPath.Trim();
        return Path.IsPathRooted(trimmed)
            ? Path.GetFullPath(trimmed)
            : Path.GetFullPath(Path.Combine(ActiveDirectory, trimmed));
    }

    public string ResolvePath(string path) => NormalizeDirectoryPath(path);

    public bool DirectoryExists(string path) =>
        TryResolve(path, out var full) && Directory.Exists(full);

    public bool FileExists(string path) =>
        TryResolve(path, out var full) && File.Exists(full);

    private bool TryResolve(string? path, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
            return false;

        try
        {
            var trimmed = path.Trim();
            fullPath = Path.IsPathRooted(trimmed)
                ? Path.GetFullPath(trimmed)
                : Path.GetFullPath(Path.Combine(ActiveDirectory, trimmed));
            return true;
        }
        catch
        {
            return false;
        }
    }
}
