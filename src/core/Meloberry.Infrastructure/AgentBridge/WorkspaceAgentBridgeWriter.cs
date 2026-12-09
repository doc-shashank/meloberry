using Meloberry.Application.AgentBridge;
using Meloberry.Infrastructure.Kernel;

namespace Meloberry.Infrastructure.AgentBridge;

public sealed class WorkspaceAgentBridgeWriter(MeloberryStorageOptions storageOptions) : IWorkspaceAgentBridgeWriter
{
    private static readonly string[] WindowsDirectNames = ["mby.exe"];
    private static readonly string[] UnixDirectNames = ["mby", "mby.exe"];
    private static readonly string[] WindowsPathNames = ["mby.exe", "mby.cmd", "mby"];
    private static readonly string[] UnixPathNames = ["mby", "mby.exe", "mby.cmd"];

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
        ResolveCliExecutablePath(
            configuredPath,
            baseDirectory,
            envExecutable,
            pathVariable,
            OperatingSystem.IsWindows());

    public static string? ResolveCliExecutablePath(
        string? configuredPath,
        string? baseDirectory,
        string? envExecutable,
        string? pathVariable,
        bool isWindows) =>
        ExecutableResolver.Resolve(
            configuredPath,
            "CLI",
            isWindows ? WindowsDirectNames : UnixDirectNames,
            isWindows ? "mby-cli-*.exe" : "mby-cli-*",
            isWindows ? WindowsPathNames : UnixPathNames,
            baseDirectory,
            envExecutable,
            pathVariable);
}
