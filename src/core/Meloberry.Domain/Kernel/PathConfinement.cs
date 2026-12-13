namespace Meloberry.Domain.Kernel;

public static class PathConfinement
{
    public static bool TryResolveInside(string rootDirectory, string? relativePath, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rootDirectory) || string.IsNullOrWhiteSpace(relativePath) || relativePath.Contains('\0'))
            return false;

        var trimmed = relativePath.Trim();
        if (Path.IsPathRooted(trimmed) || EscapesRootBySegments(trimmed))
            return false;

        try
        {
            var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory.Trim()));
            var rootPrefix = rootFull.EndsWith(Path.DirectorySeparatorChar)
                ? rootFull
                : rootFull + Path.DirectorySeparatorChar;
            var normalizedRel = trimmed.Replace('/', Path.DirectorySeparatorChar);
            var candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(rootFull, normalizedRel)));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (string.Equals(candidate, rootFull, comparison) || !candidate.StartsWith(rootPrefix, comparison))
                return false;

            fullPath = candidate;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryResolveInsideAllowingAbsolute(string rootDirectory, string? path, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rootDirectory) || string.IsNullOrWhiteSpace(path) || path.Contains('\0'))
            return false;

        var trimmed = path.Trim();
        if (!Path.IsPathRooted(trimmed))
            return TryResolveInside(rootDirectory, trimmed, out fullPath);

        try
        {
            var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory.Trim()));
            var rootPrefix = rootFull.EndsWith(Path.DirectorySeparatorChar)
                ? rootFull
                : rootFull + Path.DirectorySeparatorChar;
            var candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(trimmed));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (string.Equals(candidate, rootFull, comparison) || !candidate.StartsWith(rootPrefix, comparison))
                return false;

            fullPath = candidate;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryResolveRelativeInsideRoot(string baseDir, string rawPath, string rootDir, out string resolvedPath)
    {
        resolvedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.Contains('\0')) return false;
        var trimmed = rawPath.Trim();
        if (Path.IsPathRooted(trimmed)) return false;
        try
        {
            var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDir.Trim()));
            var baseFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDir.Trim()));
            var rootPrefix = rootFull.EndsWith(Path.DirectorySeparatorChar)
                ? rootFull
                : rootFull + Path.DirectorySeparatorChar;
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

            // Compute starting depth of baseFull relative to rootFull so ".." never clamps at a drive root
            int baseDepth = 0;
            if (!string.Equals(baseFull, rootFull, comparison))
            {
                if (!baseFull.StartsWith(rootPrefix, comparison))
                    return false;
                var relBase = baseFull[rootPrefix.Length..];
                baseDepth = relBase.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Length;
            }
            if (EscapesRootBySegments(trimmed, baseDepth))
                return false;

            var candidateFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(baseFull, trimmed.Replace('/', Path.DirectorySeparatorChar))));
            if (!string.Equals(candidateFull, rootFull, comparison) && candidateFull.StartsWith(rootPrefix, comparison))
            {
                resolvedPath = candidateFull;
                return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    public static bool StartsWithParentTraversal(string rawPath)
    {
        var normalized = rawPath.Trim().Replace('/', '\\');
        return normalized.Equals("..", StringComparison.Ordinal) ||
               normalized.StartsWith("..\\", StringComparison.Ordinal);
    }

    public const string PlaceholderAssetPath = "assets/placeholder.png";

    public static bool IsPlaceholderAssetPath(string? relPath) =>
        !string.IsNullOrWhiteSpace(relPath) &&
        string.Equals(NormalizeRelativeAssetPath(relPath), PlaceholderAssetPath, StringComparison.OrdinalIgnoreCase);

    public static string? NormalizeRelativeAssetPath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return null;

        var normalized = rawPath.Trim().Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized[2..];

        return string.IsNullOrWhiteSpace(normalized) ? null : normalized;
    }

    private static bool EscapesRootBySegments(string relativePath, int initialDepth = 0)
    {
        int depth = initialDepth;
        foreach (var seg in relativePath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg == ".")
                continue;
            if (seg == "..")
            {
                depth--;
                if (depth < 0)
                    return true;
            }
            else
            {
                depth++;
            }
        }
        return false;
    }
}
