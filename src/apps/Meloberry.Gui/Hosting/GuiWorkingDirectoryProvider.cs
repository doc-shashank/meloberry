using Meloberry.Application.Abstractions;
using Meloberry.Domain.Common;
using Meloberry.Domain.Errors;
using Meloberry.Gui.Bridge.Controllers;

namespace Meloberry.Gui.Hosting;

public sealed class GuiWorkingDirectoryProvider : IWorkingDirectoryProvider, IActiveWorkspaceDirectory
{
    private readonly Lock _gate = new();
    private string _activeDirectory;

    public GuiWorkingDirectoryProvider(string? initialDirectory = null)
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

    public bool DirectoryExists(string path) => Directory.Exists(path);
    public bool FileExists(string path) => File.Exists(path);
}
