namespace Meloberry.Infrastructure.Kernel;

internal static class ExecutableResolver
{
    public static string? Resolve(
        string? configuredPath,
        string appSubdirectory,
        string directExeName,
        string versionedPattern,
        IReadOnlyList<string> pathCandidateNames,
        string? baseDirectory = null,
        string? envExecutable = null,
        string? pathVariable = null) =>
        Resolve(
            configuredPath,
            appSubdirectory,
            [directExeName],
            versionedPattern,
            pathCandidateNames,
            baseDirectory,
            envExecutable,
            pathVariable);

    public static string? Resolve(
        string? configuredPath,
        string appSubdirectory,
        IReadOnlyList<string> directExeNames,
        string versionedPattern,
        IReadOnlyList<string> pathCandidateNames,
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
        var candidateDirs = new List<string> { trimmedBase, Path.Combine(trimmedBase, appSubdirectory) };

        var parentDir = Directory.GetParent(trimmedBase)?.FullName;
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            candidateDirs.Add(parentDir);
            candidateDirs.Add(Path.Combine(parentDir, "app"));
            candidateDirs.Add(Path.Combine(parentDir, appSubdirectory));
        }

        foreach (var dir in candidateDirs)
        {
            var found = FindBinaryInDirectory(dir, directExeNames, versionedPattern);
            if (!string.IsNullOrWhiteSpace(found))
                return found;
        }

        if (!string.IsNullOrWhiteSpace(pathVariable))
        {
            foreach (var rawEntry in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    foreach (var exeName in pathCandidateNames)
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

    private static string? FindBinaryInDirectory(string dir, IReadOnlyList<string> directExeNames, string versionedPattern)
    {
        if (!Directory.Exists(dir))
            return null;

        foreach (var directExeName in directExeNames)
        {
            var direct = Path.Combine(dir, directExeName);
            if (File.Exists(direct))
                return Path.GetFullPath(direct);
        }

        var versioned = Directory.GetFiles(dir, versionedPattern, SearchOption.TopDirectoryOnly)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
        return !string.IsNullOrWhiteSpace(versioned) ? Path.GetFullPath(versioned) : null;
    }
}
