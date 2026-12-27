using Meloberry.Infrastructure.Kernel;

namespace Meloberry.Infrastructure.Pdf;

/// <summary>
/// Configuration and storage paths for the native PDF intelligence engine, ONNX Runtime,
/// DirectML redistributables, and document cache.
/// </summary>
public sealed class PdfInfrastructureOptions
{
    public const string PinnedOnnxRuntimeVersion = "1.20.1";
    public const string PinnedDirectMlVersion = "1.15.2";
    public const string PretrainedModelName = "doclayout_yolo_docstructbench_imgsz1024.onnx";
    public const string DocLayNetModelName = "doclayout_yolo_doclaynet_imgsz1024.onnx";
    public const string DocLayNetDataName = "doclayout_yolo_doclaynet_imgsz1024.onnx.data";
    public const string DocLayNetNamesFileName = "doclayout_yolo_doclaynet_imgsz1024.names.json";
    public const string DynamicAspectModelName = "doclayout_yolo_dynamic.onnx";
    public const string DynamicAspectDataName = "doclayout_yolo_dynamic.onnx.data";
    public const string DynamicAspectNamesFileName = "doclayout_yolo_dynamic.names.json";

    public string AppDataDirectory { get; set; } = MeloberryStorageOptions.ResolveDefaultAppDataDirectory();
    public string? OnnxBaseDirectory { get; set; }
    public string EffectiveOnnxBaseDirectory =>
        !string.IsNullOrWhiteSpace(OnnxBaseDirectory)
            ? OnnxBaseDirectory
            : Path.Combine(AppDataDirectory, "onnx");
    public string PdfCacheDirectory => Path.Combine(AppDataDirectory, "pdf_cache");
    public string PdfCacheIndexDbPath => Path.Combine(PdfCacheDirectory, "index.db");
    public string PdfDocumentCacheDirectory => Path.Combine(PdfCacheDirectory, "docs");
    public string OnnxModelsDirectory => Path.Combine(EffectiveOnnxBaseDirectory, "models");
    public string PretrainedModelPath => Path.Combine(OnnxModelsDirectory, PretrainedModelName);
    public string OnnxRuntimeBaseDirectory => Path.Combine(EffectiveOnnxBaseDirectory, "runtime");
    public static string CurrentRuntimeIdentifier => "win-x64";
    public string OnnxRuntimeRootDirectory => Path.Combine(OnnxRuntimeBaseDirectory, "onnxruntime", CurrentRuntimeIdentifier);
    public string OnnxRuntimeManifestPath => Path.Combine(OnnxRuntimeRootDirectory, "manifest.json");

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

    public string DocLayNetModelDownloadUrl { get; set; } =
        "https://huggingface.co/juliozhao/DocLayout-YOLO-DocLayNet/resolve/8ab23ff0b208d773c3791e38348c40c96aed3c90/doclayout_yolo_doclaynet_imgsz1024.onnx";
    public string DocLayNetDataDownloadUrl { get; set; } =
        "https://huggingface.co/juliozhao/DocLayout-YOLO-DocLayNet/resolve/8ab23ff0b208d773c3791e38348c40c96aed3c90/doclayout_yolo_doclaynet_imgsz1024.onnx.data";
    public string DocLayNetNamesDownloadUrl { get; set; } =
        "https://huggingface.co/juliozhao/DocLayout-YOLO-DocLayNet/resolve/8ab23ff0b208d773c3791e38348c40c96aed3c90/doclayout_yolo_doclaynet_imgsz1024.names.json";

    public string DynamicAspectModelDownloadUrl { get; set; } =
        "https://huggingface.co/juliozhao/DocLayout-YOLO-Dynamic/resolve/8ab23ff0b208d773c3791e38348c40c96aed3c90/doclayout_yolo_dynamic.onnx";
    public string DynamicAspectDataDownloadUrl { get; set; } =
        "https://huggingface.co/juliozhao/DocLayout-YOLO-Dynamic/resolve/8ab23ff0b208d773c3791e38348c40c96aed3c90/doclayout_yolo_dynamic.onnx.data";
    public string DynamicAspectNamesDownloadUrl { get; set; } =
        "https://huggingface.co/juliozhao/DocLayout-YOLO-Dynamic/resolve/8ab23ff0b208d773c3791e38348c40c96aed3c90/doclayout_yolo_dynamic.names.json";

    public string? ExpectedDirectMlRuntimeSha256 { get; set; } =
        "6763468507b7cfc777b1334b3e174c11a540ddacb7bd4354bc2e0ec89e56eec2";
    public string? ExpectedDirectMlRedistSha256 { get; set; } =
        "9f07482559087088a4dba4ae76eeeee1fad3f7077a92ccfbdb439c6bc2964c09";
    public string? ExpectedCpuRuntimeSha256 { get; set; } =
        "9c32108e9a1c78b090a95c2a219f244dd5f067d4caf68fb0f967103f3f20839c";
    public string? ExpectedPretrainedModelSha256 { get; set; } =
        "fece9af02f618b603ff7921ccec6861d13e7e1f9830e091dfb7e8ad9311e5b21";
    public string? ExpectedDocLayNetModelSha256 { get; set; }
    public string? ExpectedDocLayNetDataSha256 { get; set; }
    public string? ExpectedDocLayNetNamesSha256 { get; set; }
    public string? ExpectedDynamicAspectModelSha256 { get; set; }
    public string? ExpectedDynamicAspectDataSha256 { get; set; }
    public string? ExpectedDynamicAspectNamesSha256 { get; set; }
    public bool RequirePinnedSha256 { get; set; } = true;

    public TimeSpan AutoInstallConnectTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public TimeSpan DownloadReadStallTimeout { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan AutoInstallOverallTimeout { get; set; } = TimeSpan.FromMinutes(3);
    public HttpMessageHandler? HttpMessageHandlerOverride { get; set; }
}
