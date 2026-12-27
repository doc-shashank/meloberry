using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.Kernel;
using Meloberry.Application.Pdf;
using Meloberry.Application.Pdf.Models;
using Meloberry.Application.Pdf.Analysis;
using Meloberry.Domain.Pdf.Documents;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Pdf.Analysis;

public sealed record IngestPdfCommand(
    string TargetPath,
    string? OutputDirectory = null,
    bool ProjectMode = false,
    bool Refresh = false,
    double? ConfidenceThreshold = null,
    string? ModelPath = null,
    string? Title = null,
    bool Offline = false,
    bool RetainDatabase = false,
    bool Quiet = false,
    bool Verbose = false,
    Action<string, string, int?, int?, int?>? OnProgress = null,
    string? Password = null);

public sealed record IngestPdfResponse(
    string Id,
    string Title,
    string WorkspaceDirectory,
    string StoredPdfPath,
    string? DatabasePath,
    string? Sha256Hash,
    int Pages,
    int FigureCount,
    DocumentVocabularyDto Vocab,
    IReadOnlyList<FigureOutlineDto>? Figures,
    string ModelName,
    double ConfidenceThreshold,
    string InferenceEngine = "managed-fallback",
    bool RetainDatabase = false,
    string WorkspaceMode = "standard",
    bool ReopenedExisting = false,
    int? PreviousFigureCount = null,
    IReadOnlyList<FigureAnomalyDto>? Anomalies = null,
    IReadOnlyList<int>? SuspectPages = null,
    IReadOnlyList<FigureFullDto>? FullFigures = null);

public sealed class IngestPdfHandler(
    IIdGenerator idGenerator,
    IWorkingDirectoryProvider workingDirectoryProvider,
    IPdfWorkspaceFileSystem workspaceFileSystem,
    IModelSettingsRepository modelSettings,
    IOnnxModelInspector modelInspector,
    IPdfIngestionEngine pdfEngine,
    IDocumentWorkspaceRepository repository,
    IOnnxRuntimeManager runtimeManager,
    IDocumentCacheStore cacheStore)
{
    public async Task<Result<IngestPdfResponse>> HandleAsync(IngestPdfCommand command, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command.TargetPath))
            return DocumentErrors.PdfFileNotFound(string.Empty);

        string target = command.TargetPath.Trim();

        // 1. Refresh existing workspace by Doc_* ID (only when not an existing file or directory on disk)
        if (!workingDirectoryProvider.FileExists(target) &&
            !workingDirectoryProvider.DirectoryExists(target) &&
            AddressResolver.LooksLikeEntityIdAddress(target))
        {
            var parsedAddr = AddressResolver.Parse(target);
            if (!parsedAddr.IsSuccess) return parsedAddr.Error!;
            if (parsedAddr.Value.Kind != AddressKind.Document)
                return FigureErrors.InvalidAddress(target, "Ingest expects a PDF file path, project directory, or bare Doc_<id> without a figure selector.");

            var lookup = await repository.FindDocumentAsync(parsedAddr.Value.DocumentId!, cancellationToken);
            if (lookup is null) return DocumentErrors.NotFound(parsedAddr.Value.DocumentId!);
            return await RefreshExistingAsync(lookup, command, cancellationToken);
        }

        var fullTarget = Path.GetFullPath(target);

        // 2. Re-open existing project directory (or refresh if --refresh)
        if (workingDirectoryProvider.DirectoryExists(fullTarget))
        {
            var existing = await repository.FindDocumentInDirectoryAsync(fullTarget, cancellationToken);
            if (existing is null) return DocumentErrors.ProjectNotFound(fullTarget);

            if (command.Refresh)
                return await RefreshExistingAsync(existing, command, cancellationToken);

            var existingDoc = existing.Document;
            return BuildIngestResponse(
                existingDoc, existing.StorageDirectory, existing.DatabasePath, "cached",
                reopenedExisting: true, previousFigureCount: null, command.Quiet, command.Verbose);
        }

        // 3. Project mode: move PDF into project directory & persist DB
        if (command.ProjectMode)
            return await IngestAsProjectAsync(fullTarget, command, cancellationToken);

        // 4. Standard ingest: deduplicate against existing indexed document when not refreshing
        if (!command.Refresh &&
            string.IsNullOrWhiteSpace(command.ModelPath) &&
            string.IsNullOrWhiteSpace(command.OutputDirectory) &&
            workingDirectoryProvider.FileExists(fullTarget))
        {
            var idRes = await pdfEngine.ComputeSourcePdfIdentityAsync(fullTarget, cancellationToken);
            if (idRes.IsSuccess)
            {
                var activeModel = await modelSettings.GetActiveModelProfileAsync(cancellationToken);
                var existing = await repository.FindDocumentBySourcePdfAsync(
                    idRes.Value.CanonicalPath,
                    idRes.Value.Sha256,
                    idRes.Value.FileSizeBytes,
                    idRes.Value.LastWriteTimeUtc,
                    activeModel.ModelName,
                    cancellationToken);
                if (existing is not null &&
                    workingDirectoryProvider.FileExists(existing.Document.StoredPdfPath) &&
                    string.Equals(existing.Document.ModelName, activeModel.ModelName, StringComparison.OrdinalIgnoreCase) &&
                    (!command.ConfidenceThreshold.HasValue ||
                     Math.Abs(existing.Document.ConfidenceThreshold - command.ConfidenceThreshold.Value) <= 1e-4))
                {
                    command.OnProgress?.Invoke("cache.hit", $"Reused existing document '{existing.Document.Id}'.", existing.Document.PageCount, existing.Document.PageCount, 100);
                    return BuildIngestResponse(
                        existing.Document, existing.StorageDirectory, existing.DatabasePath, "cached",
                        reopenedExisting: true, previousFigureCount: null, command.Quiet, command.Verbose);
                }
            }
        }

        // Reference source PDF in-place without copying
        command.OnProgress?.Invoke("parse", $"Analyzing '{Path.GetFileName(fullTarget)}'...", null, null, 5);
        var analysisResult = await PdfAnalysisOrchestratorHelper.PrepareAndAnalyzePdfAsync(
            fullTarget, command.ModelPath, command.ConfidenceThreshold, command.Offline,
            runtimeManager, modelSettings, modelInspector, pdfEngine, workingDirectoryProvider, command.OnProgress, cancellationToken, command.Password);
        if (!analysisResult.IsSuccess) return analysisResult.Error!;
        command.OnProgress?.Invoke("infer", $"Detected {analysisResult.Value.Candidates.Count} figure(s).", analysisResult.Value.Pages.Count, analysisResult.Value.Pages.Count, 100);

        var analysis = analysisResult.Value;
        var docId = idGenerator.NewDocumentId();
        string baseWorkspaceRoot = string.IsNullOrWhiteSpace(command.OutputDirectory)
            ? cacheStore.GetDocumentCacheRootDirectory()
            : workingDirectoryProvider.NormalizeDirectoryPath(command.OutputDirectory);
        var workspaceDir = Path.Combine(baseWorkspaceRoot, docId);

        var resolvedTitle = string.IsNullOrWhiteSpace(command.Title) ? analysis.SuggestedTitle : command.Title.Trim();
        var docResult = PdfDocument.Create(
            docId, resolvedTitle, fullTarget, fullTarget, analysis.Sha256Hash, workspaceDir,
            analysis.ModelUsed.ModelName, analysis.EffectiveConfidenceThreshold, TimeProvider.System.GetUtcNow(),
            analysis.Pages, WorkspaceMode.Standard, command.RetainDatabase, analysis.ScannedVocabPrefixes,
            analysis.SourceCanonicalPath ?? fullTarget, analysis.Sha256Hash,
            analysis.SourceFileSizeBytes, analysis.SourceLastWriteTimeUtc);
        if (!docResult.IsSuccess) return docResult.Error!;

        var document = docResult.Value;
        var popRes = PdfAnalysisOrchestratorHelper.PopulateFigures(document, analysis.Candidates, idGenerator);
        if (!popRes.IsSuccess) return popRes.Error!;

        bool workspaceExisted = workingDirectoryProvider.DirectoryExists(workspaceDir);
        bool persisted = false;
        try
        {
            var workspaceInit = await pdfEngine.InitializeWorkspaceAsync(workspaceDir, cancellationToken);
            if (!workspaceInit.IsSuccess) return workspaceInit.Error!;

            await repository.CreateDocumentAsync(document, cancellationToken);
            persisted = true;
        }
        finally
        {
            if (!persisted && !workspaceExisted)
            {
                workspaceFileSystem.TryDeleteDirectoryRecursive(workspaceDir);
            }
        }

        return BuildIngestResponse(
            document, document.WorkingDirectory, Path.Combine(document.WorkingDirectory, $"{document.Id}.db"),
            analysis.InferenceEngine, reopenedExisting: false, previousFigureCount: null, command.Quiet, command.Verbose);
    }

    private static IngestPdfResponse BuildIngestResponse(
        PdfDocument document,
        string workspaceDirectory,
        string? databasePath,
        string inferenceEngine,
        bool reopenedExisting,
        int? previousFigureCount,
        bool quiet,
        bool verbose)
    {
        var anomalyReport = FigureSequenceAnalyzer.Analyze(document);
        var anomalies = anomalyReport.Anomalies.Count > 0
            ? anomalyReport.Anomalies.Select(a => new FigureAnomalyDto(a.Code, a.Severity, a.Message, a.ExpectedNumber, a.SuspectPages, a.FigureIds)).ToList()
            : null;
        var suspectPages = anomalyReport.SuspectPages.Count > 0 ? anomalyReport.SuspectPages : null;

        return new IngestPdfResponse(
            document.Id,
            document.Title,
            workspaceDirectory,
            document.StoredPdfPath,
            databasePath,
            quiet ? null : document.Sha256Hash,
            document.PageCount,
            document.Figures.Count,
            DocumentVocabularyDto.FromDomain(document.Vocabulary),
            quiet ? null : DocumentFigureMappingHelper.ToOutlines(document.Figures),
            document.ModelName,
            document.ConfidenceThreshold,
            inferenceEngine,
            document.RetainDatabase,
            document.Mode == WorkspaceMode.Project ? "project" : "standard",
            reopenedExisting,
            previousFigureCount,
            anomalies,
            suspectPages,
            verbose ? DocumentFigureMappingHelper.ToFulls(document.Figures) : null);
    }

    private async Task<Result<IngestPdfResponse>> IngestAsProjectAsync(
        string fullPdfPath, IngestPdfCommand command, CancellationToken cancellationToken)
    {
        string projectDir = !string.IsNullOrWhiteSpace(command.OutputDirectory)
            ? workingDirectoryProvider.NormalizeDirectoryPath(command.OutputDirectory)
            : Path.Combine(workingDirectoryProvider.GetCurrentDirectory(), $"project_{SanitizeProjectFolderSegment(Path.GetFileNameWithoutExtension(fullPdfPath))}");

        var existingProject = await repository.FindDocumentInDirectoryAsync(projectDir, cancellationToken);
        if (existingProject is not null)
        {
            return new Error(
                "Project.AlreadyExists",
                $"Project directory '{projectDir}' already contains workspace '{existingProject.Document.Id}'.",
                ErrorType.Conflict,
                Hint: $"Reopen or refresh with 'mby pdf index \"{projectDir}\"' or choose a different -o directory.");
        }

        string expectedDestPdf = Path.Combine(projectDir, Path.GetFileName(fullPdfPath));
        if (!string.Equals(fullPdfPath, expectedDestPdf, StringComparison.OrdinalIgnoreCase) &&
            workingDirectoryProvider.FileExists(expectedDestPdf))
        {
            return DocumentErrors.ProjectPdfAlreadyExists(expectedDestPdf);
        }

        command.OnProgress?.Invoke("parse", $"Analyzing '{Path.GetFileName(fullPdfPath)}'...", null, null, 5);
        var analysisResult = await PdfAnalysisOrchestratorHelper.PrepareAndAnalyzePdfAsync(
            fullPdfPath, command.ModelPath, command.ConfidenceThreshold, command.Offline,
            runtimeManager, modelSettings, modelInspector, pdfEngine, workingDirectoryProvider, command.OnProgress, cancellationToken, command.Password);
        if (!analysisResult.IsSuccess) return analysisResult.Error!;
        command.OnProgress?.Invoke("infer", $"Detected {analysisResult.Value.Candidates.Count} figure(s).", analysisResult.Value.Pages.Count, analysisResult.Value.Pages.Count, 100);

        bool projectDirExisted = workingDirectoryProvider.DirectoryExists(projectDir);
        var moveResult = await pdfEngine.MovePdfToProjectDirectoryAsync(fullPdfPath, projectDir, cancellationToken);
        if (!moveResult.IsSuccess) return moveResult.Error!;

        string movedPdfPath = moveResult.Value;
        bool movedFromSource = !string.Equals(fullPdfPath, movedPdfPath, StringComparison.OrdinalIgnoreCase);

        void TryRollbackMovedPdf()
        {
            if (movedFromSource || !projectDirExisted)
                workspaceFileSystem.TryRollbackMovedProjectPdf(fullPdfPath, movedPdfPath, projectDir, projectDirExisted);
        }

        try
        {
            var analysis = analysisResult.Value;
            var docId = idGenerator.NewDocumentId();
            var resolvedTitle = string.IsNullOrWhiteSpace(command.Title) ? analysis.SuggestedTitle : command.Title.Trim();

            var docResult = PdfDocument.Create(
                docId, resolvedTitle, movedPdfPath, movedPdfPath, analysis.Sha256Hash, projectDir,
                analysis.ModelUsed.ModelName, analysis.EffectiveConfidenceThreshold, TimeProvider.System.GetUtcNow(),
                analysis.Pages, WorkspaceMode.Project, retainDatabase: true, analysis.ScannedVocabPrefixes,
                movedPdfPath, analysis.Sha256Hash, analysis.SourceFileSizeBytes, analysis.SourceLastWriteTimeUtc);
            if (!docResult.IsSuccess)
            {
                TryRollbackMovedPdf();
                return docResult.Error!;
            }

            var document = docResult.Value;
            var popRes = PdfAnalysisOrchestratorHelper.PopulateFigures(document, analysis.Candidates, idGenerator);
            if (!popRes.IsSuccess)
            {
                TryRollbackMovedPdf();
                return popRes.Error!;
            }

            await repository.CreateDocumentAsync(document, cancellationToken);

            return BuildIngestResponse(
                document, projectDir, Path.Combine(projectDir, $"{document.Id}.db"),
                analysis.InferenceEngine, reopenedExisting: false, previousFigureCount: null, command.Quiet, command.Verbose);
        }
        catch
        {
            TryRollbackMovedPdf();
            throw;
        }
    }

    private async Task<Result<IngestPdfResponse>> RefreshExistingAsync(
        DocumentLookupContext lookup, IngestPdfCommand command, CancellationToken cancellationToken)
    {
        var doc = lookup.Document;
        command.OnProgress?.Invoke("parse", $"Refreshing '{Path.GetFileName(doc.StoredPdfPath)}'...", null, null, 5);
        var analysisResult = await PdfAnalysisOrchestratorHelper.PrepareAndAnalyzePdfAsync(
            doc.StoredPdfPath, command.ModelPath, command.ConfidenceThreshold, command.Offline,
            runtimeManager, modelSettings, modelInspector, pdfEngine, workingDirectoryProvider, command.OnProgress, cancellationToken, command.Password);
        if (!analysisResult.IsSuccess) return analysisResult.Error!;
        command.OnProgress?.Invoke("infer", $"Refreshed {analysisResult.Value.Candidates.Count} figure(s).", analysisResult.Value.Pages.Count, analysisResult.Value.Pages.Count, 100);

        var analysis = analysisResult.Value;
        var snapRes = doc.RefreshDocumentSnapshot(
            analysis.Sha256Hash,
            analysis.Pages,
            TimeProvider.System.GetUtcNow(),
            analysis.SourceCanonicalPath,
            analysis.SourceFileSizeBytes,
            analysis.SourceLastWriteTimeUtc);
        if (!snapRes.IsSuccess) return snapRes.Error!;
        int previousCount = doc.Figures.Count;
        var createdFigures = new List<DocumentFigure>(analysis.Candidates.Count);

        foreach (var c in analysis.Candidates)
        {
            var page = doc.GetPage(c.PageNumber);
            if (page is null) continue;

            var figResult = DocumentFigure.Create(
                idGenerator.NewFigureId(), doc.Id, c.PageNumber, c.Category, c.BoundingBox,
                page, c.Confidence, c.Caption, c.Label, c.Source, c.CaptionBoundingBox,
                labelMasks: null, vocabPrefix: c.VocabPrefix, figureNumber: c.FigureNumber);
            if (!figResult.IsSuccess) return figResult.Error!;
            createdFigures.Add(figResult.Value);
        }

        doc.SetScannedVocabPrefixes(analysis.ScannedVocabPrefixes);
        var replaceResult = doc.ReplaceDetectedFigures(createdFigures, analysis.ModelUsed.ModelName, analysis.EffectiveConfidenceThreshold);
        if (!replaceResult.IsSuccess) return replaceResult.Error!;

        if (!string.IsNullOrWhiteSpace(command.Title))
        {
            var titleRes = doc.SetTitle(command.Title);
            if (!titleRes.IsSuccess) return titleRes.Error!;
        }

        if (command.RetainDatabase && !doc.RetainDatabase)
            doc.EnableDatabaseRetention();

        await repository.SaveDocumentAsync(doc, cancellationToken);

        return BuildIngestResponse(
            doc, lookup.StorageDirectory, lookup.DatabasePath,
            analysis.InferenceEngine, reopenedExisting: false, previousFigureCount: previousCount, command.Quiet, command.Verbose);
    }

    private static string SanitizeProjectFolderSegment(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "document";
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(raw.Trim().Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return string.IsNullOrWhiteSpace(cleaned) ? "document" : cleaned;
    }
}
