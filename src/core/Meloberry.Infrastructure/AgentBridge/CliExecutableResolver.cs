using Meloberry.Application.AgentBridge;

namespace Meloberry.Infrastructure.AgentBridge;

public sealed class CliExecutableResolver(AgentBridgeOptions? options = null) : ICliExecutableResolver
{
    private const string AppSubdirectory = "CLI";
    private const string WindowsDirectName = "mby.exe";
    private static readonly string[] WindowsPathNames = ["mby.exe", "mby.cmd", "mby"];

    public string? ResolveCliExecutablePath() =>
        ResolveCliExecutablePath(
            options?.CliExecutablePath,
            AppContext.BaseDirectory,
            Environment.GetEnvironmentVariable("MBY_CLI_EXE"),
            Environment.GetEnvironmentVariable("PATH"));

    public static string? ResolveCliExecutablePath(
        string? configuredPath,
        string? baseDirectory = null,
        string? envExecutable = null,
        string? pathVariable = null)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath))
            return Path.GetFullPath(configuredPath);

        if (!string.IsNullOrWhiteSpace(envExecutable) && File.Exists(envExecutable))
            return Path.GetFullPath(envExecutable);

        var baseDir = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
        var trimmedBase = baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var candidateDirs = new List<string> { trimmedBase, Path.Combine(trimmedBase, AppSubdirectory) };

        var parentDir = Directory.GetParent(trimmedBase)?.FullName;
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            candidateDirs.Add(parentDir);
            candidateDirs.Add(Path.Combine(parentDir, AppSubdirectory));
        }

        foreach (var dir in candidateDirs)
        {
            var found = FindBinaryInDirectory(dir, WindowsDirectName);
            if (!string.IsNullOrWhiteSpace(found))
                return found;
        }

        if (!string.IsNullOrWhiteSpace(pathVariable))
        {
            foreach (var rawEntry in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    foreach (var exeName in WindowsPathNames)
                    {
                        var candidate = Path.Combine(rawEntry, exeName);
                        if (File.Exists(candidate))
                            return Path.GetFullPath(candidate);
                    }
                }
                catch
                {
                }
            }
        }

        return null;
    }

    private static string? FindBinaryInDirectory(string dir, string directExeName)
    {
        if (!Directory.Exists(dir))
            return null;

        var direct = Path.Combine(dir, directExeName);
        return File.Exists(direct) ? Path.GetFullPath(direct) : null;
    }
}
