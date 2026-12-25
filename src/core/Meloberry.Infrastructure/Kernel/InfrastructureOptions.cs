using Meloberry.Application.Kernel;
using Meloberry.Domain.Kernel;

namespace Meloberry.Infrastructure.Kernel;

public sealed class MeloberryStorageOptions : IStoragePathProvider
{
    public const string PinnedOnnxRuntimeVersion = "1.20.1";
    public const string PinnedDirectMlVersion = "1.15.2";
    public const string PretrainedModelName = "doclayout_yolo_docstructbench_imgsz1024.onnx";

    public string AppDataDirectory { get; set; } = ResolveDefaultAppDataDirectory();
    public string SessionsDirectory => Path.Combine(AppDataDirectory, "sessions");
    public string UploadsDirectory => Path.Combine(AppDataDirectory, "uploads");
    public string AppSettingsDbPath => Path.Combine(AppDataDirectory, "app_settings.db");
    public string ReviewScheduleDbPath => Path.Combine(AppDataDirectory, "review_schedule.db");
    public string PdfSettingsDbPath => Path.Combine(AppDataDirectory, "pdf_settings.db");
    public string PdfCacheDirectory => Path.Combine(AppDataDirectory, "pdf_cache");
    public string PdfDocumentCacheDirectory => Path.Combine(PdfCacheDirectory, "docs");
    public string OnnxModelsDirectory => Path.Combine(AppDataDirectory, "onnx", "models");
    public string PretrainedModelPath => Path.Combine(OnnxModelsDirectory, PretrainedModelName);
    public string OnnxRuntimeBaseDirectory => Path.Combine(AppDataDirectory, "onnx", "runtime");
    public static string CurrentRuntimeIdentifier => "win-x64";
    public string OnnxRuntimeRootDirectory => Path.Combine(OnnxRuntimeBaseDirectory, "onnxruntime", CurrentRuntimeIdentifier);
    public string OnnxRuntimeManifestPath => Path.Combine(OnnxRuntimeRootDirectory, "manifest.json");
    public string? CliExecutablePath { get; set; }

    /// <summary>
    /// Optional inactivity timeout after which idle ONNX InferenceSessions and native GPU handles
    /// are automatically unloaded (e.g., 2 minutes in GUI Studio; null in CLI).
    /// </summary>
    public TimeSpan? OnnxSessionIdleTimeout { get; set; }

    public bool AutoInstallRuntime { get; set; } =
        !string.Equals(Environment.GetEnvironmentVariable("MBY_OFFLINE"), "1", StringComparison.OrdinalIgnoreCase);
    public string DefaultRuntimeProvider { get; set; } = "directml";
    public bool VerifyNativeLoadOnInstall { get; set; } = true;

    public string DirectMlRuntimePackageUrl { get; set; } =
        "https://api.nuget.org/v3-flatcontainer/microsoft.ml.onnxruntime.directml/1.20.1/microsoft.ml.onnxruntime.directml.1.20.1.nupkg";
    public string DirectMlRedistPackageUrl { get; set; } =
        "https://api.nuget.org/v3-flatcontainer/microsoft.ai.directml/1.15.2/microsoft.ai.directml.1.15.2.nupkg";
    public string CpuRuntimePackageUrl { get; set; } =
        "https://api.nuget.org/v3-flatcontainer/microsoft.ml.onnxruntime/1.20.1/microsoft.ml.onnxruntime.1.20.1.nupkg";
    public string PretrainedModelDownloadUrl { get; set; } =
        "https://huggingface.co/wybxc/DocLayout-YOLO-DocStructBench-onnx/resolve/8ab23ff0b208d773c3791e38348c40c96aed3c90/doclayout_yolo_docstructbench_imgsz1024.onnx";

    public string? ExpectedDirectMlRuntimeSha256 { get; set; } =
        "6763468507b7cfc777b1334b3e174c11a540ddacb7bd4354bc2e0ec89e56eec2";
    public string? ExpectedDirectMlRedistSha256 { get; set; } =
        "9f07482559087088a4dba4ae76eeeee1fad3f7077a92ccfbdb439c6bc2964c09";
    public string? ExpectedCpuRuntimeSha256 { get; set; } =
        "9c32108e9a1c78b090a95c2a219f244dd5f067d4caf68fb0f967103f3f20839c";
    public string? ExpectedPretrainedModelSha256 { get; set; } =
        "fece9af02f618b603ff7921ccec6861d13e7e1f9830e091dfb7e8ad9311e5b21";
    public bool RequirePinnedSha256 { get; set; } = true;

    public TimeSpan AutoInstallConnectTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public HttpMessageHandler? HttpMessageHandlerOverride { get; set; }

    private static string ResolveDefaultAppDataDirectory()
    {
        var overrideDir = Environment.GetEnvironmentVariable("MBY_APP_DATA");
        return !string.IsNullOrWhiteSpace(overrideDir)
            ? Path.GetFullPath(overrideDir)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Meloberry", "studio");
    }
}

public sealed class WorkingDirectoryProvider : IWorkingDirectoryProvider
{
    public string GetCurrentDirectory() => Directory.GetCurrentDirectory();
    public string NormalizeDirectoryPath(string? explicitPath) =>
        string.IsNullOrWhiteSpace(explicitPath) ? Directory.GetCurrentDirectory() : Path.GetFullPath(explicitPath.Trim());
    public bool DirectoryExists(string path) => Directory.Exists(path);
    public bool FileExists(string path) => File.Exists(path);
}

public sealed class MutableWorkingDirectoryProvider : IMutableWorkingDirectoryProvider
{
    private readonly Lock _gate = new();
    private string _activeDirectory;

    public MutableWorkingDirectoryProvider(string? initialDirectory = null)
    {
        _activeDirectory = !string.IsNullOrWhiteSpace(initialDirectory)
            ? Path.GetFullPath(initialDirectory.Trim())
            : Directory.GetCurrentDirectory();
    }

    public string ActiveDirectory
    {
        get
        {
            lock (_gate) return _activeDirectory;
        }
    }

    public Result<string> SetActiveDirectory(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
            return SessionErrors.InvalidWorkingDirectory(directoryPath ?? string.Empty);

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(directoryPath.Trim());
        }
        catch
        {
            return SessionErrors.InvalidWorkingDirectory(directoryPath);
        }

        if (!Directory.Exists(fullPath))
            return SessionErrors.InvalidWorkingDirectory(fullPath);

        lock (_gate) _activeDirectory = fullPath;
        return fullPath;
    }

    public string GetCurrentDirectory() => ActiveDirectory;

    public string NormalizeDirectoryPath(string? explicitPath)
    {
        if (string.IsNullOrWhiteSpace(explicitPath))
            return ActiveDirectory;

        var trimmed = explicitPath.Trim();
        return Path.IsPathRooted(trimmed)
            ? Path.GetFullPath(trimmed)
            : Path.GetFullPath(Path.Combine(ActiveDirectory, trimmed));
    }

    public bool DirectoryExists(string path) => Directory.Exists(path);
    public bool FileExists(string path) => File.Exists(path);
}
