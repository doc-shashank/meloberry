using Meloberry.Application.Kernel;

namespace Meloberry.Infrastructure.Kernel;

internal static class WorkspaceOutputPaths
{
    public static string ResolveDefaultOutputBaseDirectory(string storageDirectory, IWorkingDirectoryProvider? workingDirectoryProvider = null)
    {
        var parent = Directory.GetParent(storageDirectory);
        if (parent is not null &&
            string.Equals(parent.Name, "workspaces", StringComparison.OrdinalIgnoreCase) &&
            parent.Parent is not null &&
            string.Equals(parent.Parent.Name, ".meloberry", StringComparison.OrdinalIgnoreCase) &&
            parent.Parent.Parent is not null)
        {
            return parent.Parent.Parent.FullName;
        }

        return parent?.FullName ?? workingDirectoryProvider?.GetCurrentDirectory() ?? Directory.GetCurrentDirectory();
    }
}
