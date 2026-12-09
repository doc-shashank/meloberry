using Meloberry.Application.AgentBridge;
using Meloberry.Infrastructure.Kernel;

namespace Meloberry.Infrastructure.AgentBridge;

public sealed class WorkspaceAgentBridgeWriter(MeloberryStorageOptions storageOptions) : IWorkspaceAgentBridgeWriter
{
    private static readonly string[] CliPathNames = ["mby.exe", "mby.cmd", "mby"];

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
        string? pathVariable = null) =>
        ExecutableResolver.Resolve(
            configuredPath,
            "CLI",
            "mby.exe",
            "mby-cli-*.exe",
            CliPathNames,
            baseDirectory,
            envExecutable,
            pathVariable);
}
