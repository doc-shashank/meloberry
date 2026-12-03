using System.Text.Json;
using Meloberry.Domain.Common;
using Meloberry.Gui.Mcp;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class McpRpcController(IMcpServerStatusProvider mcpServer) : IRpcController
{
    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "mcp.status"
    ];

    public Task<Result<object?>> InvokeAsync(string method, JsonElement? parameters, CancellationToken cancellationToken)
    {
        if (string.Equals(method, "mcp.status", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(Result<object?>.Success(new
            {
                enabled = mcpServer.Enabled,
                running = mcpServer.IsRunning,
                port = mcpServer.Port,
                url = mcpServer.EndpointUrl,
                error = mcpServer.LastError,
                clientConfigJson = mcpServer.BuildClientConfigJson()
            }));
        }

        return Task.FromResult(Result<object?>.Failure(
            new Error("Rpc.MethodNotFound", $"Unsupported MCP method '{method}'.", ErrorType.NotFound)));
    }
}
