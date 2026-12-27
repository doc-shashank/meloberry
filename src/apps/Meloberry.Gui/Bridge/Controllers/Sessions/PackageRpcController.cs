using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Packaging;
using Meloberry.Domain.Kernel;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class PackageRpcController(
    InspectPackageHandler inspectPackageHandler,
    ImportPackageHandler importPackageHandler,
    ExportCoursePackHandler exportCoursePackHandler,
    IStoragePathProvider storagePathProvider) : IRpcController
{
    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "pkg.inspect",
        "pkg.import",
        "pkg.exportCourse"
    ];

    public async Task<Result<object?>> InvokeAsync(string method, JsonElement? parameters, CancellationToken cancellationToken)
    {
        switch (method.ToLowerInvariant())
        {
            case "pkg.inspect":
            {
                var packagePath = RpcParams.GetString(parameters, "packagePath");
                if (string.IsNullOrWhiteSpace(packagePath)) return RpcParams.MissingParam("packagePath");

                bool includeCover = RpcParams.GetBool(parameters, "includeCoverThumbnail", defaultValue: true);
                bool checkConflicts = RpcParams.GetBool(parameters, "checkConflicts", defaultValue: true);
                var destDir = RpcParams.GetString(parameters, "destinationDirectory") ?? storagePathProvider.SessionsDirectory;

                var res = await inspectPackageHandler.HandleAsync(
                    new InspectPackageQuery(packagePath, includeCover, checkConflicts, destDir),
                    cancellationToken);
                return RpcParams.Box(res);
            }

            case "pkg.import":
            {
                var packagePath = RpcParams.GetString(parameters, "packagePath");
                if (string.IsNullOrWhiteSpace(packagePath)) return RpcParams.MissingParam("packagePath");

                var policyRaw = (RpcParams.GetString(parameters, "conflictPolicy") ?? "fail").Trim().ToLowerInvariant();
                PackageConflictPolicy policy;
                switch (policyRaw)
                {
                    case "" or "fail":
                        policy = PackageConflictPolicy.Fail;
                        break;
                    case "copy":
                        policy = PackageConflictPolicy.Copy;
                        break;
                    case "overwrite":
                        policy = PackageConflictPolicy.Overwrite;
                        break;
                    default:
                        return new Error("Package.InvalidConflictPolicy", $"Unsupported conflictPolicy '{policyRaw}'. Use 'fail', 'copy', or 'overwrite'.", ErrorType.Validation);
                }

                var destDir = RpcParams.GetString(parameters, "destinationDirectory") ?? storagePathProvider.SessionsDirectory;
                bool applyLayouts = RpcParams.GetBool(parameters, "applyGlobalLayouts", defaultValue: true);

                var res = await importPackageHandler.HandleAsync(
                    new ImportPackageCommand(packagePath, destDir, policy, applyLayouts),
                    cancellationToken);
                return RpcParams.Box(res);
            }

            case "pkg.exportcourse":
            {
                var sessionIds = RpcParams.GetStringList(parameters, "sessionIds");
                if (sessionIds is not { Count: > 0 })
                    return RpcParams.MissingParam("sessionIds");

                var title = RpcParams.GetString(parameters, "title");
                var outputPath = RpcParams.GetString(parameters, "outputPath");
                if (string.IsNullOrWhiteSpace(outputPath))
                {
                    var rawExportDir = RpcParams.GetString(parameters, "defaultExportDirectory")
                        ?? ShellRpcController.ResolveDefaultExportDirectory();
                    var dirRes = GuiControllerHelpers.TryEnsureExportDirectory(rawExportDir);
                    if (!dirRes.IsSuccess) return dirRes.Error!;
                    var exportDir = dirRes.Value;
                    var rawSlug = string.IsNullOrWhiteSpace(title) ? "course-pack" : title.Trim();
                    var safeSlug = string.Concat(rawSlug.Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? char.ToLowerInvariant(ch) : '-')).Trim('-');
                    if (string.IsNullOrWhiteSpace(safeSlug)) safeSlug = "course-pack";
                    outputPath = Path.Combine(exportDir, $"{safeSlug}.mbypkg");
                }

                var cmd = new ExportCoursePackCommand(
                    SessionIds: sessionIds,
                    Title: title,
                    Description: RpcParams.GetString(parameters, "description"),
                    OutputPath: outputPath,
                    TargetPlatform: RpcParams.GetString(parameters, "targetPlatform") ?? "desktop",
                    IncludeLayout: RpcParams.GetBool(parameters, "includeLayout"));

                var res = await exportCoursePackHandler.HandleAsync(cmd, cancellationToken);
                return RpcParams.Box(res);
            }

            default:
                return new Error("Rpc.MethodNotFound", $"Unsupported package method '{method}'.", ErrorType.NotFound);
        }
    }
}
