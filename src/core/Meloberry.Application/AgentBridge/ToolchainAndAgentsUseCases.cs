using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.AgentBridge;

public sealed record ToolchainStatusDto(
    bool CliInstalled,
    string? CliPath,
    bool MelomgInstalled,
    bool MelomgRuntimeReady,
    string MelomgEngine,
    string? MelomgDiagnostic,
    PdfRuntimeStatusDto? MelomgStatus = null);

public sealed class GetToolchainStatusHandler(
    ICliExecutableResolver? cliExecutableResolver = null,
    IPdfFigureExtractionPort? pdfExtraction = null)
{
    public async Task<Result<ToolchainStatusDto>> HandleAsync(CancellationToken cancellationToken = default)
    {
        var cliPath = cliExecutableResolver?.ResolveCliExecutablePath();
        bool cliInstalled = !string.IsNullOrWhiteSpace(cliPath);

        bool melomgInstalled = false;
        bool melomgRuntimeReady = false;
        string melomgEngine = "unavailable";
        string? melomgDiagnostic = null;
        PdfRuntimeStatusDto? melomgStatus = null;

        if (pdfExtraction is not null)
        {
            bool exeFound = pdfExtraction.IsAvailable;
            var statusRes = await pdfExtraction.GetRuntimeStatusAsync(cancellationToken);
            if (statusRes.IsSuccess)
            {
                melomgStatus = statusRes.Value;
                melomgInstalled = exeFound &&
                    !string.Equals(melomgStatus.ActiveInferenceEngine, "melomg-cli-missing", StringComparison.OrdinalIgnoreCase);
                melomgRuntimeReady = melomgInstalled && melomgStatus.IsInstalled && melomgStatus.PretrainedModelInstalled;
                melomgEngine = melomgStatus.ActiveInferenceEngine;
                melomgDiagnostic = melomgStatus.DiagnosticMessage;
            }
            else
            {
                melomgInstalled = exeFound;
                melomgEngine = exeFound ? "melomg-error" : "unavailable";
                melomgDiagnostic = statusRes.Error?.Description;
            }
        }

        return Result<ToolchainStatusDto>.Success(new ToolchainStatusDto(
            CliInstalled: cliInstalled,
            CliPath: cliPath,
            MelomgInstalled: melomgInstalled,
            MelomgRuntimeReady: melomgRuntimeReady,
            MelomgEngine: melomgEngine,
            MelomgDiagnostic: melomgDiagnostic,
            MelomgStatus: melomgStatus));
    }
}

public sealed record ReadWorkspaceAgentsContractQuery(
    string? WorkspacePath = null);

public sealed record ReadWorkspaceAgentsContractResponse(
    bool Exists,
    string? Path,
    string Content);

public sealed class ReadWorkspaceAgentsContractHandler(
    ExportWorkspaceDocsHandler exportDocsHandler,
    GetToolchainStatusHandler toolchainStatusHandler,
    IWorkingDirectoryProvider workingDirectoryProvider,
    IAgentBridgeFileStore fileStore)
{
    public async Task<Result<ReadWorkspaceAgentsContractResponse>> HandleAsync(
        ReadWorkspaceAgentsContractQuery query,
        CancellationToken cancellationToken = default)
    {
        var wsDir = string.IsNullOrWhiteSpace(query.WorkspacePath)
            ? workingDirectoryProvider.GetCurrentDirectory()
            : query.WorkspacePath.Trim();

        if (!string.IsNullOrWhiteSpace(wsDir))
        {
            try
            {
                var fullWs = Path.GetFullPath(wsDir);
                var agentsPath = Path.Combine(fullWs, "AGENTS.md");
                if (fileStore.FileExists(agentsPath))
                {
                    var content = await fileStore.ReadAllTextAsync(agentsPath, cancellationToken);
                    return Result<ReadWorkspaceAgentsContractResponse>.Success(
                        new ReadWorkspaceAgentsContractResponse(true, agentsPath, content));
                }
            }
            catch
            {
                // Fall back to regenerated preview below.
            }
        }

        var tcRes = await toolchainStatusHandler.HandleAsync(cancellationToken);
        bool melomgInstalled = tcRes.IsSuccess && tcRes.Value.MelomgInstalled;
        bool melomgRuntimeReady = tcRes.IsSuccess && tcRes.Value.MelomgRuntimeReady;

        var contentPreview = exportDocsHandler.RenderAgentsContractPreview(
            wsDir,
            [AgentsMdRenderer.BuildLiveCliWorkflowSection(melomgInstalled, melomgRuntimeReady)]);

        return Result<ReadWorkspaceAgentsContractResponse>.Success(
            new ReadWorkspaceAgentsContractResponse(
                Exists: false,
                Path: string.IsNullOrWhiteSpace(wsDir) ? null : Path.Combine(wsDir, "AGENTS.md"),
                Content: contentPreview));
    }
}
