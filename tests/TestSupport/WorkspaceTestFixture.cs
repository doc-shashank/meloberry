using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meloberry.Application;
using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Meloberry.TestSupport;

public sealed class WorkspaceTestFixture : IDisposable
{
    public string TempRoot { get; }
    public string AppDataDir { get; }
    public string WorkDir { get; }

    public WorkspaceTestFixture(string prefix = "mby_test")
    {
        TempRoot = Path.Combine(Path.GetTempPath(), $"{prefix}_{Guid.NewGuid():N}");
        AppDataDir = Path.Combine(TempRoot, "appdata");
        WorkDir = Path.Combine(TempRoot, "work");
        Directory.CreateDirectory(TempRoot);
        Directory.CreateDirectory(WorkDir);
    }

    public ServiceProvider CreateProvider(string subDir = "appdata", Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddApplication();
        services.AddInfrastructure(opts => opts.AppDataDirectory = Path.Combine(TempRoot, subDir));
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    public IDisposable PushCwd(string dir) => new CwdScope(dir);

    public string SubDir(params string[] parts)
    {
        var path = Path.Combine([TempRoot, .. parts]);
        Directory.CreateDirectory(path);
        return path;
    }

    public static async Task<string> WritePackageAsync(
        string pkgPath,
        string kind,
        string id,
        string workspaceJson,
        string packageVersion = "0.0",
        string? layoutsJson = null,
        IEnumerable<(string EntryName, string Content)>? extraEntries = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(pkgPath)!);
        using var za = ZipFile.Open(pkgPath, ZipArchiveMode.Create);

        var integrity = new Dictionary<string, string>(StringComparer.Ordinal);
        long totalBytes = 0;

        async Task WriteTrackedAsync(string entryName, string content)
        {
            var bytes = Encoding.UTF8.GetBytes(content);
            await using var s = za.CreateEntry(entryName).Open();
            await s.WriteAsync(bytes);
            integrity[entryName.Replace('\\', '/')] = Convert.ToHexStringLower(SHA256.HashData(bytes));
            totalBytes += bytes.Length;
        }

        await WriteTrackedAsync("workspace.json", workspaceJson);
        if (layoutsJson is not null)
            await WriteTrackedAsync("layouts.json", layoutsJson);
        if (extraEntries is not null)
        {
            foreach (var (entryName, content) in extraEntries)
                await WriteTrackedAsync(entryName, content);
        }

        var manifestObj = new
        {
            packageVersion,
            kind,
            id,
            exportedAtUtc = "2026-01-01T00:00:00Z",
            assets = Array.Empty<string>(),
            targetPlatform = "desktop",
            preview = new
            {
                title = id,
                description = string.Empty,
                sessionCount = 1,
                articleCount = 0,
                questionCount = 0,
                assetCount = 0,
                totalContentBytes = totalBytes
            },
            sessions = new[]
            {
                new
                {
                    id,
                    title = id,
                    description = string.Empty,
                    entryPath = "workspace.json",
                    assetPrefix = "assets/",
                    articleCount = 0,
                    questionCount = 0
                }
            },
            integrity
        };

        var preliminaryManifestJson = JsonSerializer.Serialize(manifestObj);
        var manifestDigest = Meloberry.Infrastructure.Packaging.MbypkgExporter.ComputeCanonicalManifestDigest(preliminaryManifestJson);
        if (!string.IsNullOrWhiteSpace(manifestDigest))
            integrity["manifest.json"] = manifestDigest;

        using (var w = new StreamWriter(za.CreateEntry("manifest.json").Open()))
            await w.WriteAsync(JsonSerializer.Serialize(manifestObj));

        return pkgPath;
    }

    public static async Task RecomputeManifestIntegrityAsync(ZipArchive zip, bool prependUtf8Bom = false)
    {
        var integrity = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            var norm = entry.FullName.Replace('\\', '/');
            if (string.Equals(norm, "manifest.json", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(entry.Name) || norm.EndsWith('/'))
                continue;
            await using var s = entry.Open();
            using var ms = new MemoryStream();
            await s.CopyToAsync(ms);
            integrity[norm] = Convert.ToHexStringLower(SHA256.HashData(ms.ToArray()));
        }

        var rawManifest = await ReadZipEntryTextAsync(zip, "manifest.json");
        var manifestDigest = Meloberry.Infrastructure.Packaging.MbypkgExporter.ComputeCanonicalManifestDigest(rawManifest);
        if (!string.IsNullOrWhiteSpace(manifestDigest))
            integrity["manifest.json"] = manifestDigest;

        var manifestNode = System.Text.Json.Nodes.JsonNode.Parse(rawManifest)!.AsObject();
        var intObj = new System.Text.Json.Nodes.JsonObject();
        foreach (var kv in integrity)
            intObj[kv.Key] = kv.Value;
        manifestNode["integrity"] = intObj;

        await ReplaceZipEntryTextAsync(zip, "manifest.json", manifestNode.ToJsonString(), prependUtf8Bom);
    }

    public static async Task MutateZipAsync(
        string srcPkg,
        string dstPkg,
        Func<ZipArchive, Task> mutate)
    {
        File.Copy(srcPkg, dstPkg, overwrite: true);
        using var zip = ZipFile.Open(dstPkg, ZipArchiveMode.Update);
        await mutate(zip);
    }

    public static async Task ReplaceZipEntryTextAsync(ZipArchive zip, string entryName, string content, bool prependUtf8Bom = false)
    {
        zip.GetEntry(entryName)?.Delete();
        await using var s = zip.CreateEntry(entryName).Open();
        if (prependUtf8Bom)
            await s.WriteAsync(new byte[] { 0xEF, 0xBB, 0xBF });
        await s.WriteAsync(Encoding.UTF8.GetBytes(content));
    }

    public static async Task<string> ReadZipEntryTextAsync(ZipArchive zip, string entryName)
    {
        using var sr = new StreamReader(zip.GetEntry(entryName)!.Open(), Encoding.UTF8);
        return await sr.ReadToEndAsync();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(TempRoot))
            Directory.Delete(TempRoot, recursive: true);
    }

    private sealed class CwdScope : IDisposable
    {
        private readonly string _previous = Directory.GetCurrentDirectory();

        public CwdScope(string next)
        {
            Directory.CreateDirectory(next);
            Directory.SetCurrentDirectory(next);
        }

        public void Dispose() => Directory.SetCurrentDirectory(_previous);
    }
}

public sealed class StubSpecLoader : ISessionIrLoader
{
    public DeclarativeApplySpec? NextSpec { get; set; }

    public Task<SessionIrLoadResult> LoadFileAsync(string sessionJsonPath, string? workspaceDirectory = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(new SessionIrLoadResult(NextSpec, null, []));

    public Task<SessionIrLoadResult> LoadJsonAsync(string rawJson, string baseDirectory, string sourceLabel = "<json>", CancellationToken cancellationToken = default) =>
        Task.FromResult(new SessionIrLoadResult(NextSpec, null, []));

    public Task<Result<DeclarativeApplySpec>> ParseSpecDataAsync(
        string topic,
        System.Text.Json.JsonElement? data,
        string? bodyFile = null,
        string? baseDirectory = null,
        string? refKey = null,
        Dictionary<string, string>? layoutOverrides = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<DeclarativeApplySpec>.Success(NextSpec!));
}
