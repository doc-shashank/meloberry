using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Kernel;

public static class ConfinedFileResolver
{
    public static bool TryResolveConfinedInputFile(
        string rawPath,
        string componentBaseDir,
        string? specRootDir,
        string? cwdDir,
        out string resolvedPath)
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

        if (!File.Exists(resolvedPath) && !PathConfinement.StartsWithParentTraversal(rawPath))
        {
            if (!string.IsNullOrWhiteSpace(specRootDir) && PathConfinement.TryResolveInside(specRootDir, rawPath, out var rootFallback) && File.Exists(rootFallback))
                resolvedPath = rootFallback;
            else if (!string.IsNullOrWhiteSpace(cwdDir) && PathConfinement.TryResolveInside(cwdDir, rawPath, out var cwdFallback) && File.Exists(cwdFallback))
                resolvedPath = cwdFallback;
        }

        return true;
    }
}
