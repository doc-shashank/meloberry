using System.Net;
using System.Net.Sockets;
using Meloberry.Application.Abstractions;

namespace Meloberry.Infrastructure.Web;

public static class WebHostUtilities
{
    private static readonly Dictionary<string, string> MimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".js"] = "application/javascript; charset=utf-8",
        [".json"] = "application/json; charset=utf-8",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".svg"] = "image/svg+xml",
        [".bmp"] = "image/bmp",
        [".woff2"] = "font/woff2",
        [".woff"] = "font/woff",
        [".ttf"] = "font/ttf"
    };

    public static string GetMimeType(string ext) =>
        MimeTypes.TryGetValue(ext, out var mime) ? mime : "application/octet-stream";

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

    public static bool IsImmutableHashedAsset(string relativePath)
    {
        var norm = relativePath.Replace('\\', '/').TrimStart('/');
        return norm.StartsWith("assets/", StringComparison.OrdinalIgnoreCase) ||
               norm.StartsWith("katex/fonts/", StringComparison.OrdinalIgnoreCase);
    }

    public static async Task<bool> TryServeStaticFileAsync(
        HttpListenerResponse response,
        string rootDir,
        string relativePath,
        bool addSvgSandboxHeader = false,
        CancellationToken cancellationToken = default)
    {
        var normalizedRel = relativePath.Replace('/', Path.DirectorySeparatorChar);
        if (!PathConfinement.TryResolveInside(rootDir, normalizedRel, out var safePath) || !File.Exists(safePath))
            return false;

        var ext = Path.GetExtension(safePath);
        if (addSvgSandboxHeader && string.Equals(ext, ".svg", StringComparison.OrdinalIgnoreCase))
            response.AddHeader("Content-Security-Policy", "default-src 'none'; style-src 'unsafe-inline'; sandbox");
        if (IsImmutableHashedAsset(relativePath))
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
