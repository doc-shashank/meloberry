using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.AgentBridge;

public sealed record ToolchainStatusDto(
    bool CliInstalled,
    string? CliPath,
    bool PdfRuntimeReady,
    string PdfEngine,
    string? PdfDiagnostic,
    PdfRuntimeStatusDto? PdfStatus = null);

public sealed class GetToolchainStatusHandler(
    ICliExecutableResolver? cliExecutableResolver = null,
    IPdfFigureExtractionPort? pdfExtraction = null)
{
    public async Task<Result<ToolchainStatusDto>> HandleAsync(CancellationToken cancellationToken = default)
    {
        var cliPath = cliExecutableResolver?.ResolveCliExecutablePath();
        bool cliInstalled = !string.IsNullOrWhiteSpace(cliPath);

        bool pdfRuntimeReady = false;
        string pdfEngine = "managed-fallback";
        string? pdfDiagnostic = null;
        PdfRuntimeStatusDto? pdfStatus = null;

        if (pdfExtraction is not null)
        {
            var statusRes = await pdfExtraction.GetRuntimeStatusAsync(cancellationToken);
            if (statusRes.IsSuccess)
            {
                pdfStatus = statusRes.Value;
                pdfRuntimeReady = pdfStatus.IsInstalled && pdfStatus.PretrainedModelInstalled;
                pdfEngine = pdfStatus.ActiveInferenceEngine;
                pdfDiagnostic = pdfStatus.DiagnosticMessage;
            }
            else
            {
                pdfEngine = "unavailable";
                pdfDiagnostic = statusRes.Error?.Description;
            }
        }

        return Result<ToolchainStatusDto>.Success(new ToolchainStatusDto(
            CliInstalled: cliInstalled,
            CliPath: cliPath,
            PdfRuntimeReady: pdfRuntimeReady,
            PdfEngine: pdfEngine,
            PdfDiagnostic: pdfDiagnostic,
            PdfStatus: pdfStatus));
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
        bool pdfRuntimeReady = tcRes.IsSuccess && tcRes.Value.PdfRuntimeReady;

        var contentPreview = exportDocsHandler.RenderAgentsContractPreview(
            wsDir,
            [AgentsMdRenderer.BuildLiveCliWorkflowSection(pdfRuntimeReady)]);

        return Result<ReadWorkspaceAgentsContractResponse>.Success(
            new ReadWorkspaceAgentsContractResponse(
                Exists: false,
                Path: string.IsNullOrWhiteSpace(wsDir) ? null : Path.Combine(wsDir, "AGENTS.md"),
                Content: contentPreview));
    }
}
