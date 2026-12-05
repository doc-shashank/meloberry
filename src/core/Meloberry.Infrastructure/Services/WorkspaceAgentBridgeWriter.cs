using System.Text;
using Meloberry.Application.Abstractions;
using Meloberry.Domain.Common;

namespace Meloberry.Infrastructure.Services;

public sealed class WorkspaceAgentBridgeWriter(MeloberryStorageOptions storageOptions) : IWorkspaceAgentBridgeWriter
{
    public string? ResolveCliExecutablePath() =>
        ResolveCliExecutablePath(
            storageOptions.CliExecutablePath,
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
        var candidateDirs = new List<string> { trimmedBase, Path.Combine(trimmedBase, "CLI") };

        var parentDir = Directory.GetParent(trimmedBase)?.FullName;
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            candidateDirs.Add(parentDir);
            candidateDirs.Add(Path.Combine(parentDir, "app"));
            candidateDirs.Add(Path.Combine(parentDir, "CLI"));
        }

        foreach (var dir in candidateDirs)
        {
            var found = FindCliBinaryInDirectory(dir);
            if (!string.IsNullOrWhiteSpace(found))
                return found;
        }

        if (!string.IsNullOrWhiteSpace(pathVariable))
        {
            foreach (var rawEntry in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    foreach (var exeName in new[] { "mby.exe", "mby.cmd", "mby" })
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

    public Task<Result<WorkspaceAgentBridgeWriteResult>> WriteControlShimAsync(
        string workspaceDirectory,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workspaceDirectory))
            return Task.FromResult(Result<WorkspaceAgentBridgeWriteResult>.Failure(
                new Error("Workspace.InvalidDirectory", "Workspace directory cannot be empty.", ErrorType.Validation)));

        try
        {
            var fullWs = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceDirectory.Trim()));
            Directory.CreateDirectory(fullWs);
        }
        catch (Exception ex)
        {
            return Task.FromResult(Result<WorkspaceAgentBridgeWriteResult>.Failure(
                new Error("Workspace.InvalidDirectory", $"Invalid workspace directory '{workspaceDirectory}': {ex.Message}", ErrorType.Validation)));
        }

        var resolvedCli = ResolveCliExecutablePath();
        return Task.FromResult(Result<WorkspaceAgentBridgeWriteResult>.Success(
            new WorkspaceAgentBridgeWriteResult(
                ControlBatPath: null,
                CliResolved: !string.IsNullOrWhiteSpace(resolvedCli),
                CliPath: resolvedCli)));
    }

    private static string? FindCliBinaryInDirectory(string dir)
    {
        if (!Directory.Exists(dir))
            return null;

        var direct = Path.Combine(dir, "mby.exe");
        if (File.Exists(direct))
            return Path.GetFullPath(direct);

        var versioned = Directory.GetFiles(dir, "mby-cli-*.exe", SearchOption.TopDirectoryOnly)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
        return !string.IsNullOrWhiteSpace(versioned) ? Path.GetFullPath(versioned) : null;
    }
}
