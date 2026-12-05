using Meloberry.Application.Abstractions;
using Meloberry.Application.UseCases.Diagnostics;
using Meloberry.Application.UseCases.Drafts;
using Meloberry.Domain.Common;

namespace Meloberry.Application.UseCases.Diagnostics;

public sealed record ToolchainStatusDto(
    bool CliInstalled,
    string? CliPath,
    bool MelomgInstalled,
    bool MelomgRuntimeReady,
    string MelomgEngine,
    string? MelomgDiagnostic,
    PdfRuntimeStatusDto? MelomgStatus = null);

public sealed class GetToolchainStatusHandler(
    IWorkspaceAgentBridgeWriter? agentBridgeWriter = null,
    IPdfFigureExtractionPort? pdfExtraction = null)
{
    public async Task<Result<ToolchainStatusDto>> HandleAsync(CancellationToken cancellationToken = default)
    {
        var cliPath = agentBridgeWriter?.ResolveCliExecutablePath();
        bool cliInstalled = !string.IsNullOrWhiteSpace(cliPath);

        bool melomgInstalled = false;
        bool melomgRuntimeReady = false;
        string melomgEngine = "unavailable";
        string? melomgDiagnostic = null;
        PdfRuntimeStatusDto? melomgStatus = null;

        if (pdfExtraction is not null)
        {
            var statusRes = await pdfExtraction.GetRuntimeStatusAsync(cancellationToken);
            if (statusRes.IsSuccess)
            {
                melomgStatus = statusRes.Value;
                melomgInstalled = pdfExtraction.IsAvailable &&
                    !string.Equals(melomgStatus.ActiveInferenceEngine, "melomg-cli-missing", StringComparison.OrdinalIgnoreCase);
                melomgRuntimeReady = melomgInstalled && melomgStatus.IsInstalled && melomgStatus.PretrainedModelInstalled;
                melomgEngine = melomgStatus.ActiveInferenceEngine;
                melomgDiagnostic = melomgStatus.DiagnosticMessage;
            }
            else
            {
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
    string? WorkspacePath = null,
    string? Container = null,
    string CliPrefix = "mby");

public sealed record ReadWorkspaceAgentsContractResponse(
    bool Exists,
    string? Path,
    string Content);

public sealed class ReadWorkspaceAgentsContractHandler(
    GetPrimeGuideHandler getPrimeGuideHandler,
    GetToolchainStatusHandler toolchainStatusHandler,
    IWorkingDirectoryProvider workingDirectoryProvider)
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
                if (File.Exists(agentsPath))
                {
                    var content = await File.ReadAllTextAsync(agentsPath, cancellationToken);
                    return Result<ReadWorkspaceAgentsContractResponse>.Success(
                        new ReadWorkspaceAgentsContractResponse(true, agentsPath, content));
                }
            }
            catch
            {
                // Fall back to regenerated preview below.
            }
        }

        var container = string.IsNullOrWhiteSpace(query.Container) ? "session" : query.Container;
        var containerWire = container.Trim().ToLowerInvariant() switch
        {
            "standalonearticle" or "standalone-article" or "standalone_article" or "article" => "article",
            "standalonequiz" or "standalone-quiz" or "standalone_quiz" or "quiz" => "quiz",
            _ => "session"
        };
        var cliPrefix = string.IsNullOrWhiteSpace(query.CliPrefix) ? "mby" : query.CliPrefix;

        var tcRes = await toolchainStatusHandler.HandleAsync(cancellationToken);
        bool melomgInstalled = tcRes.IsSuccess && tcRes.Value.MelomgInstalled;
        bool melomgRuntimeReady = tcRes.IsSuccess && tcRes.Value.MelomgRuntimeReady;

        var fallback = await getPrimeGuideHandler.HandleAsync(
            new GetPrimeGuideQuery(
                Container: containerWire,
                Format: "agents-md",
                CliPrefix: cliPrefix,
                WorkspacePath: wsDir,
                WrapperShim: false,
                ExtraSections: [ActivateWorkspaceHandler.BuildLiveCliWorkflowSection(cliPrefix, containerWire, melomgInstalled, melomgRuntimeReady)],
                IncludeMelomgGuidance: melomgInstalled,
                MelomgRuntimeReady: melomgRuntimeReady),
            cancellationToken);
        if (!fallback.IsSuccess) return fallback.Error!;

        return Result<ReadWorkspaceAgentsContractResponse>.Success(
            new ReadWorkspaceAgentsContractResponse(
                Exists: false,
                Path: string.IsNullOrWhiteSpace(wsDir) ? null : Path.Combine(wsDir, "AGENTS.md"),
                Content: fallback.Value.Guide));
    }
}
