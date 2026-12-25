namespace Meloberry.Infrastructure.AgentBridge;

/// <summary>
/// Configuration for locating and interacting with external Meloberry CLI / agent bridge processes.
/// </summary>
public sealed class AgentBridgeOptions
{
    public string? CliExecutablePath { get; set; }
}
