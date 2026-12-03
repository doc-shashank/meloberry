namespace Meloberry.Gui.Mcp;

public interface IMcpServerStatusProvider
{
    bool Enabled { get; }
    bool IsRunning { get; }
    int Port { get; }
    string EndpointUrl { get; }
    string? LastError { get; }
    string BuildClientConfigJson();
}
