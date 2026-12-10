using Meloberry.Application.AgentBridge;
using Meloberry.Infrastructure.Kernel;

namespace Meloberry.Infrastructure.AgentBridge;

public sealed class WorkspaceAgentBridgeWriter(MeloberryStorageOptions storageOptions) : IWorkspaceAgentBridgeWriter
{
    private const string WindowsDirectName = "mby.exe";
    private static readonly string[] WindowsPathNames = ["mby.exe", "mby.cmd", "mby"];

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
            WindowsDirectName,
            WindowsPathNames,
            baseDirectory,
            envExecutable,
            pathVariable);
}
