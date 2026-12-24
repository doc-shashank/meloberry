using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Kernel;

public static class ConfinedFileResolver
{
    public static bool TryResolveConfinedInputFile(
        string rawPath,
        string componentBaseDir,
        string? specRootDir,
        out string resolvedPath,
        Func<string, bool>? fileExists = null)
    {
        resolvedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath)) return false;

        if (PathConfinement.TryResolveInside(componentBaseDir, rawPath, out var compCandidate))
            resolvedPath = compCandidate;
        else if (!string.IsNullOrWhiteSpace(specRootDir) && PathConfinement.TryResolveRelativeInsideRoot(componentBaseDir, rawPath, specRootDir, out var nestedCandidate))
            resolvedPath = nestedCandidate;
        else if (!string.IsNullOrWhiteSpace(specRootDir) && PathConfinement.TryResolveInside(specRootDir, rawPath, out var rootCandidate))
            resolvedPath = rootCandidate;
        else
            return false;

        var existsCheck = fileExists ?? File.Exists;
        if (!existsCheck(resolvedPath) && !PathConfinement.StartsWithParentTraversal(rawPath))
        {
            if (!string.IsNullOrWhiteSpace(specRootDir) && PathConfinement.TryResolveInside(specRootDir, rawPath, out var rootFallback) && existsCheck(rootFallback))
                resolvedPath = rootFallback;
        }

        return true;
    }
}
