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

            if (!IsRealPathStrictlyInside(rootFull, candidate, comparison))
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

            if (!IsRealPathStrictlyInside(rootFull, candidate, comparison))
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
            if (!string.Equals(candidateFull, rootFull, comparison) &&
                candidateFull.StartsWith(rootPrefix, comparison) &&
                IsRealPathStrictlyInside(rootFull, candidateFull, comparison))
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

    public static bool IsSameOrInsideDirectory(string rootDirectory, string? candidatePath)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory) || string.IsNullOrWhiteSpace(candidatePath) || candidatePath.Contains('\0'))
            return false;

        try
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory.Trim()));
            var candidateFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidatePath.Trim()));
            var rootPrefix = rootFull.EndsWith(Path.DirectorySeparatorChar)
                ? rootFull
                : rootFull + Path.DirectorySeparatorChar;

            if (string.Equals(candidateFull, rootFull, comparison) ||
                candidateFull.StartsWith(rootPrefix, comparison))
            {
                return true;
            }

            if (TryResolveRealPathAllowingMissingTail(rootFull, out var rootReal) &&
                TryResolveRealPathAllowingMissingTail(candidateFull, out var candidateReal))
            {
                var realPrefix = rootReal.EndsWith(Path.DirectorySeparatorChar)
                    ? rootReal
                    : rootReal + Path.DirectorySeparatorChar;
                if (string.Equals(candidateReal, rootReal, comparison) ||
                    candidateReal.StartsWith(realPrefix, comparison))
                {
                    return true;
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryResolveRealPathAllowingMissingTail(string path, out string resolvedPath)
    {
        resolvedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0'))
            return false;

        const int maxReparseHops = 32;
        try
        {
            var current = NormalizeDevicePrefix(Path.GetFullPath(path.Trim()));
            for (int hop = 0; hop <= maxReparseHops; hop++)
            {
                var root = Path.GetPathRoot(current);
                if (string.IsNullOrEmpty(root))
                    return false;

                var remainder = current[root.Length..];
                var segments = remainder.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
                var walked = root;
                bool redirected = false;

                for (int i = 0; i < segments.Length; i++)
                {
                    var next = Path.Combine(walked, segments[i]);
                    if (!TryGetPathAttributes(next, out var attrs, out var isFatalError))
                    {
                        if (isFatalError)
                            return false;

                        for (int j = i; j < segments.Length; j++)
                            walked = Path.Combine(walked, segments[j]);
                        resolvedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(walked));
                        return true;
                    }

                    if ((attrs & FileAttributes.ReparsePoint) != 0)
                    {
                        FileSystemInfo fsi = (attrs & FileAttributes.Directory) != 0
                            ? new DirectoryInfo(next)
                            : new FileInfo(next);

                        if (fsi.LinkTarget is not null)
                        {
                            if (hop == maxReparseHops)
                                return false;

                            var target = fsi.ResolveLinkTarget(returnFinalTarget: true);
                            if (target is null)
                                return false;

                            var targetPath = NormalizeDevicePrefix(Path.GetFullPath(target.FullName));
                            for (int j = i + 1; j < segments.Length; j++)
                                targetPath = Path.Combine(targetPath, segments[j]);
                            current = NormalizeDevicePrefix(Path.GetFullPath(targetPath));
                            redirected = true;
                            break;
                        }
                    }

                    walked = next;
                }

                if (!redirected)
                {
                    resolvedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(walked));
                    return true;
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsRealPathStrictlyInside(string rootFull, string candidateFull, StringComparison comparison)
    {
        if (!TryResolveRealPathAllowingMissingTail(rootFull, out var rootReal) ||
            !TryResolveRealPathAllowingMissingTail(candidateFull, out var candidateReal))
        {
            return false;
        }

        var realRootPrefix = rootReal.EndsWith(Path.DirectorySeparatorChar)
            ? rootReal
            : rootReal + Path.DirectorySeparatorChar;
        return !string.Equals(candidateReal, rootReal, comparison) &&
               candidateReal.StartsWith(realRootPrefix, comparison);
    }

    private static string NormalizeDevicePrefix(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            return @"\\" + path[8..];
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\??\", StringComparison.Ordinal))
            return path[4..];
        return path;
    }

    private static bool TryGetPathAttributes(string path, out FileAttributes attrs, out bool isFatalError)
    {
        attrs = default;
        isFatalError = false;
        try
        {
            attrs = File.GetAttributes(path);
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or DriveNotFoundException)
        {
            return false;
        }
        catch
        {
            isFatalError = true;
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
