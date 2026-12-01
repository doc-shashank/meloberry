using System.Text.Json;
using Meloberry.Application.Abstractions;
using Meloberry.Application.UseCases.Diagnostics;
using Meloberry.Application.UseCases.Packaging;
using Meloberry.Domain.Common;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class BuildRpcController(
    BuildWebAppHandler buildWebAppHandler,
    ExportPackageHandler exportPackageHandler,
    ImportPackageHandler importPackageHandler,
    AnalyzeWebAppHandler analyzeWebAppHandler,
    VerifyWebAppHandler verifyWebAppHandler,
    ILocalWebHost localWebHost,
    LocalServerSessionStore serverStore,
    IWebMessageTransport transport) : IRpcController
{
    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "build.webapp",
        "build.preview.start",
        "build.preview.stop",
        "pkg.export",
        "pkg.import",
        "analyze.query",
        "analyze.ingest",
        "analyze.verify"
    ];

    public async Task<Result<object?>> InvokeAsync(string method, JsonElement? parameters, CancellationToken cancellationToken)
    {
        switch (method.ToLowerInvariant())
        {
            case "build.webapp":
            {
                var address = RpcParams.GetString(parameters, "address");
                if (string.IsNullOrWhiteSpace(address)) return RpcParams.MissingParam("address");

                var command = new BuildWebAppCommand(
                    Address: address,
                    OutputDirectory: RpcParams.GetString(parameters, "outputDirectory"),
                    Verify: RpcParams.GetBool(parameters, "verify"),
                    Verbose: RpcParams.GetBool(parameters, "verbose"),
                    Quiet: RpcParams.GetBool(parameters, "quiet"),
                    StaticVerifyOnly: RpcParams.GetBool(parameters, "staticVerifyOnly"),
                    VerifyTimeoutSeconds: RpcParams.GetNullableInt(parameters, "verifyTimeoutSeconds") ?? 30,
                    WorkspaceParentDirectory: RpcParams.GetString(parameters, "workspaceParentDirectory"),
                    IncludeAllThemes: RpcParams.GetBool(parameters, "includeAllThemes"),
                    EmitSignal: RpcParams.GetBool(parameters, "emitSignal", defaultValue: true),
                    Source: "gui");
                return RpcParams.Box(await buildWebAppHandler.HandleAsync(command, cancellationToken));
            }

            case "build.preview.start":
            {
                var directoryPath = RpcParams.GetString(parameters, "directoryPath");
                if (string.IsNullOrWhiteSpace(directoryPath)) return RpcParams.MissingParam("directoryPath");

                bool exitAfterFirstAnalysis = RpcParams.GetBool(parameters, "exitAfterFirstAnalysis");
                var startRes = await localWebHost.StartWebAppPreviewAsync(
                    directoryPath,
                    exitAfterFirstAnalysis,
                    evt => transport.PostEvent("analysis.captured", new
                    {
                        jsonPath = evt.Files.JsonPath,
                        markdownPath = evt.Files.MarkdownPath,
                        workspaceId = evt.Files.Report.WorkspaceId
                    }),
                    cancellationToken);

                if (!startRes.IsSuccess) return startRes.Error!;
                var handle = await serverStore.SetPreviewHandleAsync(startRes.Value);
                return Result<object?>.Success(new
                {
                    url = handle.BaseUrl.ToString(),
                    rootPath = handle.RootPath
                });
            }

            case "build.preview.stop":
            {
                bool stopped = await serverStore.StopPreviewAsync();
                return Result<object?>.Success(new { stopped });
            }

            case "pkg.export":
            {
                var address = RpcParams.GetString(parameters, "address");
                if (string.IsNullOrWhiteSpace(address)) return RpcParams.MissingParam("address");

                var command = new ExportPackageCommand(
                    Address: address,
                    OutputPath: RpcParams.GetString(parameters, "outputPath"),
                    TargetPlatform: RpcParams.GetString(parameters, "targetPlatform") ?? "desktop",
                    IncludeLayout: RpcParams.GetBool(parameters, "includeLayout"));
                return RpcParams.Box(await exportPackageHandler.HandleAsync(command, cancellationToken));
            }

            case "pkg.import":
            {
                var packagePath = RpcParams.GetString(parameters, "packagePath");
                if (string.IsNullOrWhiteSpace(packagePath)) return RpcParams.MissingParam("packagePath");

                var command = new ImportPackageCommand(packagePath, RpcParams.GetString(parameters, "destinationDirectory"));
                return RpcParams.Box(await importPackageHandler.HandleAsync(command, cancellationToken));
            }

            case "analyze.query":
            {
                var path = RpcParams.GetString(parameters, "path");
                if (string.IsNullOrWhiteSpace(path)) return RpcParams.MissingParam("path");

                var query = new AnalyzeWebAppQuery(path, RpcParams.GetBool(parameters, "includeAllRuns"));
                return RpcParams.Box(await analyzeWebAppHandler.HandleAsync(query, cancellationToken));
            }

            case "analyze.ingest":
            {
                var webAppDirectory = RpcParams.GetString(parameters, "webAppDirectory");
                if (string.IsNullOrWhiteSpace(webAppDirectory)) return RpcParams.MissingParam("webAppDirectory");

                var command = new IngestAnalysisCommand(
                    WebAppDirectory: webAppDirectory,
                    SourceFilePath: RpcParams.GetString(parameters, "sourceFilePath"),
                    InlineJson: RpcParams.GetRawJsonOrString(parameters, "report") ?? RpcParams.GetRawJsonOrString(parameters, "inlineJson"));
                return RpcParams.Box(await analyzeWebAppHandler.IngestAsync(command, cancellationToken));
            }

            case "analyze.verify":
            {
                var webDirectory = RpcParams.GetString(parameters, "webDirectory") ?? RpcParams.GetString(parameters, "directoryPath");
                if (string.IsNullOrWhiteSpace(webDirectory)) return RpcParams.MissingParam("webDirectory");

                var command = new VerifyWebAppCommand(
                    WebDirectory: webDirectory,
                    StaticOnly: RpcParams.GetBool(parameters, "staticOnly"),
                    TimeoutSeconds: RpcParams.GetNullableInt(parameters, "timeoutSeconds") ?? 30);
                return RpcParams.Box(await verifyWebAppHandler.HandleAsync(command, cancellationToken));
            }

            default:
                return new Error("Rpc.MethodNotFound", $"Unsupported build/package method '{method}'.", ErrorType.NotFound);
        }
    }
}
