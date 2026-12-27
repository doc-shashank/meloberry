using System.IO.Compression;
using System.Security.Cryptography;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Pdf;

namespace Meloberry.Infrastructure.Pdf.Models;

internal static class RuntimePackageDownloader
{
    private const long MaxArchiveEntryBytes = 250L * 1024 * 1024;

    internal static HttpClient CreateHttpClient(PdfInfrastructureOptions options, TimeSpan connectTimeout)
    {
        var client = options.HttpMessageHandlerOverride is not null
            ? new HttpClient(options.HttpMessageHandlerOverride, disposeHandler: false)
            : new HttpClient(new SocketsHttpHandler { ConnectTimeout = connectTimeout });
        client.Timeout = TimeSpan.FromMinutes(5);
        var ver = typeof(RuntimePackageDownloader).Assembly.GetName().Version?.ToString(3) ?? "0.4.1";
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Meloberry/{ver}");
        return client;
    }

    internal static async Task DownloadToFileAsync(
        PdfInfrastructureOptions options,
        string url,
        string destinationPath,
        TimeSpan connectTimeout,
        string? expectedSha256,
        Action<string>? onProgress,
        string label,
        CancellationToken cancellationToken,
        HttpClient? sharedClient = null)
    {
        HttpClient? ownedClient = sharedClient is null ? CreateHttpClient(options, connectTimeout) : null;
        var client = sharedClient ?? ownedClient!;
        try
        {
            var stallTimeout = options.DownloadReadStallTimeout;
            bool enforceStallTimeout = stallTimeout > TimeSpan.Zero && stallTimeout != Timeout.InfiniteTimeSpan;

            HttpResponseMessage response;
            if (enforceStallTimeout)
            {
                using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                headerCts.CancelAfter(stallTimeout);
                try
                {
                    response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, headerCts.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && headerCts.IsCancellationRequested)
                {
                    throw new TimeoutException($"Download of '{label}' stalled waiting for server response headers ({stallTimeout.TotalSeconds:F0}s).");
                }
            }
            else
            {
                response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            }

            using (response)
            {
                response.EnsureSuccessStatusCode();

                long? totalLength = response.Content.Headers.ContentLength;
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

                var buffer = new byte[65536];
                long downloaded = 0;
                int lastPercentReported = -1, read;
                await using (var fs = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                {
                    while (true)
                    {
                        if (enforceStallTimeout)
                        {
                            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                            readCts.CancelAfter(stallTimeout);
                            try
                            {
                                read = await stream.ReadAsync(buffer, readCts.Token);
                            }
                            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && readCts.IsCancellationRequested)
                            {
                                throw new TimeoutException($"Download of '{label}' stalled (no data received for {stallTimeout.TotalSeconds:F0}s).");
                            }
                        }
                        else
                        {
                            read = await stream.ReadAsync(buffer, cancellationToken);
                        }

                        if (read <= 0)
                            break;

                        await fs.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                        hasher.AppendData(buffer, 0, read);
                        downloaded += read;
                        if (onProgress is not null && totalLength > 0)
                        {
                            int pct = (int)(downloaded * 100 / totalLength.Value);
                            if (pct >= lastPercentReported + 25 || pct == 100)
                            {
                                lastPercentReported = pct;
                                onProgress($"  {label}: {pct}% ({downloaded / 1024.0 / 1024.0:F1} MB)");
                            }
                        }
                    }
                }

                string actualSha = Convert.ToHexStringLower(hasher.GetHashAndReset());
                if (string.IsNullOrWhiteSpace(expectedSha256))
                {
                    if (options.RequirePinnedSha256)
                        throw new InvalidDataException($"{label} SHA-256 digest is not configured; refusing unverified download.");
                }
                else if (!string.Equals(actualSha, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"{label} SHA-256 verification failed (got {actualSha}).");
                }
            }
        }
        finally
        {
            ownedClient?.Dispose();
        }
    }

    internal static void ExtractMatchingFilesFromZip(string zipFilePath, Func<ZipArchiveEntry, bool> predicate, string destDirectory)
    {
        using var fs = File.OpenRead(zipFilePath);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
        var buf = new byte[65536];
        foreach (var entry in zip.Entries)
        {
            if (entry.Length == 0 || !predicate(entry)) continue;
            string fileName = Path.GetFileName(entry.FullName);
            if (string.IsNullOrWhiteSpace(fileName)) continue;

            string destPath = Path.Combine(destDirectory, fileName);
            using var entryStream = entry.Open();
            using var outFs = File.Create(destPath);
            long totalWritten = 0;
            int read;
            while ((read = entryStream.Read(buf, 0, buf.Length)) > 0)
            {
                totalWritten += read;
                if (totalWritten > MaxArchiveEntryBytes)
                    throw new InvalidDataException($"Archive entry '{fileName}' exceeded maximum uncompressed size limit ({MaxArchiveEntryBytes} bytes).");
                outFs.Write(buf, 0, read);
            }
        }
    }

    internal static bool HasNativeBinaryMagic(string filePath)
    {
        Span<byte> hdr = stackalloc byte[2];
        using var fs = File.OpenRead(filePath);
        return fs.Read(hdr) >= 2 && hdr[0] == (byte)'M' && hdr[1] == (byte)'Z';
    }

    internal static string ComputeSha256Hex(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        return Convert.ToHexStringLower(SHA256.HashData(fs));
    }
}
