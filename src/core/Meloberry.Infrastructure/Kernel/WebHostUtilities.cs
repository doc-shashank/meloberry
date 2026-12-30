using System.Net;
using System.Net.Sockets;
using Meloberry.Domain.Kernel;

namespace Meloberry.Infrastructure.Kernel;

public static class WebHostUtilities
{
    public static string GetMimeType(string ext) => MediaAssetTypes.GetMimeType(ext);

    public static int FindFreeLoopbackPort()
    {
        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        var port = ((IPEndPoint)socket.LocalEndpoint).Port;
        socket.Stop();
        return port;
    }

    public static (int Port1, int Port2) FindFreeLoopbackPortPair()
    {
        using var tcp1 = new TcpListener(IPAddress.Loopback, 0);
        tcp1.Start();
        using var tcp2 = new TcpListener(IPAddress.Loopback, 0);
        tcp2.Start();
        return (((IPEndPoint)tcp1.LocalEndpoint).Port, ((IPEndPoint)tcp2.LocalEndpoint).Port);
    }

    public static async Task<bool> TryServeStaticFileAsync(
        HttpListenerResponse response,
        string rootDir,
        string relativePath,
        bool addSvgSandboxHeader = false,
        CancellationToken cancellationToken = default,
        Func<string, bool>? isImmutableAsset = null)
    {
        var normalizedRel = relativePath.Replace('/', Path.DirectorySeparatorChar);
        if (!PathConfinement.TryResolveInside(rootDir, normalizedRel, out var safePath) || !File.Exists(safePath))
            return false;

        var ext = Path.GetExtension(safePath);
        if (addSvgSandboxHeader && string.Equals(ext, ".svg", StringComparison.OrdinalIgnoreCase))
            response.AddHeader("Content-Security-Policy", "default-src 'none'; style-src 'unsafe-inline'; sandbox");
        if (isImmutableAsset is not null && isImmutableAsset(relativePath))
            response.AddHeader("Cache-Control", "public, max-age=31536000, immutable");

        await using var fs = new FileStream(
            safePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        response.StatusCode = 200;
        response.ContentType = GetMimeType(ext);
        response.ContentLength64 = fs.Length;
        if (fs.Length > 0)
            await fs.CopyToAsync(response.OutputStream, 81920, cancellationToken);
        response.Close();
        return true;
    }
}
