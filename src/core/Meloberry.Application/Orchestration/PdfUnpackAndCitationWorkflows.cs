using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Application.Kernel;
using Meloberry.Application.Pdf;
using Meloberry.Application.Pdf.Analysis;
using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.Pdf.Extraction;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Pdf.Documents;

namespace Meloberry.Application.Orchestration;

public sealed record UnpackSectionSelection(
    string Title,
    int StartPage,
    int EndPage);

public sealed record UnpackPdfToSessionCommand(
    string Target,
    string WorkspaceDirectory,
    IReadOnlyList<UnpackSectionSelection>? Sections = null,
    bool IncludeText = true,
    bool IncludeFigures = true,
    bool IncludeTables = true,
    bool IncludeEquations = true,
    string Format = "png",
    int? Dpi = null,
    string Source = "gui",
    string? OutputSubdirectory = null);

public sealed record UnpackedSectionSummary(
    string Title,
    int StartPage,
    int EndPage,
    string ComponentId,
    int TextBlockCount,
    int FigureCount,
    int TableCount,
    int EquationCount);

public sealed record UnpackPdfToSessionResponse(
    string DocumentId,
    string DocumentTitle,
    int SectionsCreated,
    int SpecsCreated,
    IReadOnlyList<UnpackedSectionSummary> Sections,
    object? Session);

/// <summary>
/// Unpacks selected chapters/sections of an indexed PDF into Article components and specs
/// inside the active session database, stamping page-level <c>sourceCitation</c> metadata
/// onto every generated text, figure, table, and KaTeX equation spec.
/// </summary>
public sealed class UnpackPdfToSessionHandler(
    AddressResolver resolver,
    ExtractTextHandler extractTextHandler,
    ExtractEquationLatexHandler extractEquationLatexHandler,
    ApplyPdfToSpecHandler applyPdfToSpecHandler,
    GetSessionEditorHandler getSessionEditorHandler,
    MutateSessionAuthoringHandler mutateSessionHandler,
    IChainTransactionManager transactionManager,
    IWorkingDirectoryProvider workingDirectoryProvider)
{
    public async Task<Result<UnpackPdfToSessionResponse>> HandleAsync(
        UnpackPdfToSessionCommand command,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command.Target))
            return new Error("Pdf.MissingTarget", "A PDF document ID or path is required.", ErrorType.Validation);

        if (!command.IncludeText && !command.IncludeFigures && !command.IncludeTables && !command.IncludeEquations)
            return new Error("Pdf.NothingSelected", "At least one content type (text, figures, tables, or equations) must be enabled.", ErrorType.Validation);

        var workspaceDir = string.IsNullOrWhiteSpace(command.WorkspaceDirectory)
            ? workingDirectoryProvider.GetCurrentDirectory()
            : command.WorkspaceDirectory;

        var effectiveOutSubdir = string.IsNullOrWhiteSpace(command.OutputSubdirectory)
            ? "assets"
            : command.OutputSubdirectory.Trim();
        if (!PathConfinement.TryResolveInside(workspaceDir, effectiveOutSubdir, out _))
            return new Error("Pdf.InvalidOutputPath", $"Output subdirectory '{effectiveOutSubdir}' must stay inside the active workspace.", ErrorType.Validation);

        var resolved = await resolver.ResolveTargetAsync(command.Target.Trim(), cancellationToken);
        if (!resolved.IsSuccess) return resolved.Error!;

        var doc = resolved.Value.DocumentContext.Document;

        var sections = NormalizeSections(command.Sections, doc);
        if (sections.Count == 0)
            return new Error("Pdf.NoSectionsSelected", "Select at least one chapter or page range to unpack.", ErrorType.Validation);

        using var tx = transactionManager.Begin();
        transactionManager.NotifyWorkspaceMutating(workspaceDir);

        var sessionRes = await getSessionEditorHandler.HandleAsync(new GetSessionEditorQuery(WorkspacePath: workspaceDir), cancellationToken);
        if (!sessionRes.IsSuccess) return sessionRes.Error!;
        object? latestSession = sessionRes.Value.Session;

        var summaries = new List<UnpackedSectionSummary>();
        int totalSpecs = 0;

        foreach (var section in sections)
        {
            string? compId = null;
            async Task<Result<string>> EnsureSectionComponentAsync()
            {
                if (compId is not null)
                    return compId;

                var addCompRes = await mutateSessionHandler.HandleAsync(
                    new MutateSessionAuthoringCommand(
                        Mutation: new SessionMutation.AddComponent(
                            Kind: ComponentKind.Article,
                            Title: section.Title),
                        WorkspacePath: workspaceDir),
                    cancellationToken);
                if (!addCompRes.IsSuccess) return addCompRes.Error!;
                compId = addCompRes.Value.TargetComponentId!;
                latestSession = addCompRes.Value.Session;
                return compId;
            }

            int textCount = 0;
            int figCount = 0;
            int tableCount = 0;
            int eqCount = 0;

            if (command.IncludeText)
            {
                string pageRange = section.StartPage == section.EndPage
                    ? section.StartPage.ToString()
                    : $"{section.StartPage}-{section.EndPage}";

                var textRes = await extractTextHandler.HandleAsync(
                    new ExtractTextCommand(
                        Target: doc.Id,
                        Pages: pageRange,
                        Format: "json",
                        IncludeCaptions: false,
                        ExcludeHeadersFooters: true,
                        DeHyphenate: true,
                        NormalizeLigatures: true,
                        IncludeTables: false),
                    cancellationToken);

                if (textRes.IsSuccess && textRes.Value.Blocks is { Count: > 0 } blocks)
                {
                    foreach (var pageGroup in blocks.GroupBy(b => b.PageNumber).OrderBy(g => g.Key))
                    {
                        var md = FormatPageBlocksAsMarkdown(pageGroup);
                        if (string.IsNullOrWhiteSpace(md)) continue;

                        var ensuredComp = await EnsureSectionComponentAsync();
                        if (!ensuredComp.IsSuccess) return ensuredComp.Error!;

                        var addTextRes = await mutateSessionHandler.HandleAsync(
                            new MutateSessionAuthoringCommand(
                                Mutation: new SessionMutation.AddSpec(ComponentId: ensuredComp.Value, Topic: "text"),
                                WorkspacePath: workspaceDir),
                            cancellationToken);
                        if (!addTextRes.IsSuccess) return addTextRes.Error!;
                        string specId = addTextRes.Value.TargetSpecId!;

                        var dataObj = new JsonObject
                        {
                            ["text"] = md,
                            ["sourceCitation"] = BuildCitationNode(doc, pageGroup.Key, null, null)
                        };
                        using var jsonDoc = JsonDocument.Parse(dataObj.ToJsonString());
                        var saveRes = await mutateSessionHandler.HandleAsync(
                            new MutateSessionAuthoringCommand(
                                Mutation: new SessionMutation.SetSpecContent(
                                    ComponentId: ensuredComp.Value,
                                    SpecId: specId,
                                    ContentMode: SpecContentMode.Data,
                                    Data: jsonDoc.RootElement.Clone()),
                                WorkspacePath: workspaceDir),
                            cancellationToken);
                        if (!saveRes.IsSuccess) return saveRes.Error!;
                        latestSession = saveRes.Value.Session;
                        textCount++;
                        totalSpecs++;
                    }
                }
            }

            var pageFigures = doc.Figures
                .Where(f => f.PageNumber >= section.StartPage && f.PageNumber <= section.EndPage)
                .OrderBy(f => f.PageNumber)
                .ThenBy(f => f.PageFigureIndex)
                .ToList();

            foreach (var fig in pageFigures)
            {
                if (fig.Category == FigureCategory.Table && !command.IncludeTables) continue;
                if (fig.Category == FigureCategory.Formula && !command.IncludeEquations) continue;
                if (fig.Category is not (FigureCategory.Table or FigureCategory.Formula) && !command.IncludeFigures) continue;

                string rawTopic;
                string canonicalTopic;
                string? equationLatex = null;
                bool preferEqImage = false;

                if (fig.Category == FigureCategory.Table)
                {
                    rawTopic = "table";
                    canonicalTopic = "table";
                }
                else if (fig.Category == FigureCategory.Formula)
                {
                    rawTopic = "equation";
                    var eqRes = await extractEquationLatexHandler.HandleAsync(
                        new ExtractEquationLatexCommand(fig.Id), cancellationToken);
                    if (eqRes.IsSuccess && !string.IsNullOrWhiteSpace(eqRes.Value.Latex) && !eqRes.Value.RecommendImageFallback)
                    {
                        equationLatex = eqRes.Value.Latex;
                        canonicalTopic = "text";
                    }
                    else
                    {
                        preferEqImage = true;
                        canonicalTopic = "image";
                    }
                }
                else
                {
                    rawTopic = "image";
                    canonicalTopic = "image";
                }

                var ensuredComp = await EnsureSectionComponentAsync();
                if (!ensuredComp.IsSuccess) return ensuredComp.Error!;

                var addSpecRes = await mutateSessionHandler.HandleAsync(
                    new MutateSessionAuthoringCommand(
                        Mutation: new SessionMutation.AddSpec(ComponentId: ensuredComp.Value, Topic: canonicalTopic),
                        WorkspacePath: workspaceDir),
                    cancellationToken);
                if (!addSpecRes.IsSuccess) return addSpecRes.Error!;
                string specId = addSpecRes.Value.TargetSpecId!;

                var applyRes = await applyPdfToSpecHandler.HandleAsync(
                    new ApplyPdfToSpecCommand(
                        Target: fig.Id,
                        WorkspaceDirectory: workspaceDir,
                        SpecTopic: rawTopic,
                        ComponentId: ensuredComp.Value,
                        SpecId: specId,
                        OutputSubdirectory: effectiveOutSubdir,
                        Format: command.Format,
                        Dpi: command.Dpi,
                        EquationLatex: equationLatex,
                        PreferEquationImage: preferEqImage,
                        SourcePdfPath: doc.SourcePdfPath,
                        SourceDocumentTitle: doc.Title,
                        Source: command.Source),
                    cancellationToken);

                if (!applyRes.IsSuccess && fig.Category == FigureCategory.Table)
                {
                    var fallbackRes = await applyPdfToSpecHandler.HandleAsync(
                        new ApplyPdfToSpecCommand(
                            Target: fig.Id,
                            WorkspaceDirectory: workspaceDir,
                            SpecTopic: "image",
                            ComponentId: ensuredComp.Value,
                            SpecId: specId,
                            OutputSubdirectory: effectiveOutSubdir,
                            Format: command.Format,
                            Dpi: command.Dpi,
                            SourcePdfPath: doc.SourcePdfPath,
                            SourceDocumentTitle: doc.Title,
                            Source: command.Source),
                        cancellationToken);
                    if (!fallbackRes.IsSuccess) return fallbackRes.Error!;
                    latestSession = fallbackRes.Value.Draft;
                    figCount++;
                    totalSpecs++;
                    continue;
                }
                if (!applyRes.IsSuccess) return applyRes.Error!;

                latestSession = applyRes.Value.Draft;
                if (fig.Category == FigureCategory.Table) tableCount++;
                else if (fig.Category == FigureCategory.Formula) eqCount++;
                else figCount++;
                totalSpecs++;
            }

            if (compId is not null)
            {
                summaries.Add(new UnpackedSectionSummary(
                    section.Title,
                    section.StartPage,
                    section.EndPage,
                    compId,
                    textCount,
                    figCount,
                    tableCount,
                    eqCount));
            }
        }

        tx.Commit();
        return Result<UnpackPdfToSessionResponse>.Success(new UnpackPdfToSessionResponse(
            DocumentId: doc.Id,
            DocumentTitle: doc.Title,
            SectionsCreated: summaries.Count,
            SpecsCreated: totalSpecs,
            Sections: summaries,
            Session: latestSession));
    }

    private static List<UnpackSectionSelection> NormalizeSections(
        IReadOnlyList<UnpackSectionSelection>? requested,
        PdfDocument doc)
    {
        int maxPage = Math.Max(1, doc.PageCount);
        if (requested is null || requested.Count == 0)
        {
            return [new UnpackSectionSelection(
                string.IsNullOrWhiteSpace(doc.Title) ? Path.GetFileNameWithoutExtension(doc.SourcePdfPath) : doc.Title,
                1,
                maxPage)];
        }

        var result = new List<UnpackSectionSelection>();
        foreach (var s in requested)
        {
            int start = Math.Clamp(s.StartPage, 1, maxPage);
            int end = Math.Clamp(Math.Max(start, s.EndPage), start, maxPage);
            var title = string.IsNullOrWhiteSpace(s.Title)
                ? (start == end ? $"Page {start}" : $"Pages {start}-{end}")
                : s.Title.Trim();
            result.Add(new UnpackSectionSelection(title, start, end));
        }
        return result;
    }

    private static string FormatPageBlocksAsMarkdown(IEnumerable<DocumentTextBlockDto> blocks)
    {
        var sb = new StringBuilder();
        foreach (var b in blocks)
        {
            var text = (b.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(text)) continue;

            if (sb.Length > 0) sb.AppendLine().AppendLine();
            if (b.Kind == "heading")
            {
                int lvl = Math.Clamp(b.HeadingLevel ?? 2, 1, 4);
                sb.Append('#', lvl).Append(' ').Append(text);
            }
            else if (b.Kind == "listItem")
            {
                sb.Append(text.StartsWith("- ", StringComparison.Ordinal) || text.StartsWith("* ", StringComparison.Ordinal) ? text : "- " + text);
            }
            else
            {
                sb.Append(text);
            }
        }
        return sb.ToString().Trim();
    }

    private static JsonObject BuildCitationNode(PdfDocument doc, int pageNumber, string? figureId, double[]? region)
    {
        var cite = new JsonObject
        {
            ["documentId"] = doc.Id,
            ["sourceTitle"] = doc.Title,
            ["sourcePath"] = doc.SourcePdfPath,
            ["pageNumber"] = pageNumber
        };
        if (!string.IsNullOrWhiteSpace(figureId))
            cite["figureId"] = figureId;
        if (region is { Length: 4 })
            cite["region"] = new JsonArray(region[0], region[1], region[2], region[3]);
        return cite;
    }
}

public sealed record ResolvePdfCitationQuery(
    int PageNumber,
    string? DocumentId = null,
    string? SourcePath = null,
    string? FigureId = null,
    double[]? Region = null);

public sealed record ResolvedPdfCitationTarget(
    string? DocumentId,
    string? SourcePdfPath,
    string? SourceTitle,
    int PageNumber,
    string? FigureId,
    double[]? Region,
    bool ExistsInIndex);

/// <summary>
/// Resolves a study card's <c>sourceCitation</c> metadata back to an indexed PDF document
/// (or on-disk PDF path) so Desktop Studio can open the PDF Workbench at the exact page and region.
/// </summary>
public sealed class ResolvePdfCitationTargetHandler(
    IDocumentWorkspaceRepository repository,
    IPdfIngestionEngine? pdfEngine = null)
{
    public async Task<Result<ResolvedPdfCitationTarget>> HandleAsync(
        ResolvePdfCitationQuery query,
        CancellationToken cancellationToken = default)
    {
        if (query.PageNumber < 1)
            return new Error("Pdf.InvalidCitationPage", "Citation pageNumber must be >= 1.", ErrorType.Validation);

        if (query.Region is not null)
        {
            if (query.Region.Length != 4 || query.Region.Any(v => !double.IsFinite(v)))
                return new Error("Pdf.InvalidCitationRegion", "Citation region must contain 4 finite numbers [x, y, w, h].", ErrorType.Validation);

            double rx = query.Region[0], ry = query.Region[1], rw = query.Region[2], rh = query.Region[3];
            if (rx < 0 || ry < 0 || rw <= 0 || rh <= 0 || rx + rw > 1.0001 || ry + rh > 1.0001)
                return new Error("Pdf.InvalidCitationRegion", "Citation region must use normalized [0..1] bounds with x >= 0, y >= 0, w > 0, h > 0, x+w <= 1, y+h <= 1.", ErrorType.Validation);
        }

        PdfDocument? doc = null;
        if (!string.IsNullOrWhiteSpace(query.DocumentId))
        {
            var lookup = await repository.FindDocumentAsync(query.DocumentId.Trim(), cancellationToken);
            doc = lookup?.Document;
        }

        if (doc is null && !string.IsNullOrWhiteSpace(query.SourcePath))
        {
            var rawSource = query.SourcePath.Trim();
            string? sha256 = null;
            long? fileSize = null;
            DateTimeOffset? lastWrite = null;
            string lookupPath = rawSource;
            try
            {
                lookupPath = Path.GetFullPath(rawSource);
                if (pdfEngine is not null)
                {
                    var idRes = await pdfEngine.ComputeSourcePdfIdentityAsync(rawSource, cancellationToken);
                    if (idRes.IsSuccess)
                    {
                        lookupPath = idRes.Value.CanonicalPath;
                        sha256 = idRes.Value.Sha256;
                        fileSize = idRes.Value.FileSizeBytes;
                        lastWrite = idRes.Value.LastWriteTimeUtc;
                    }
                }
            }
            catch { }

            var byPath = await repository.FindDocumentBySourcePdfAsync(
                lookupPath, sha256, fileSize, lastWrite, cancellationToken);
            doc = byPath?.Document;
        }

        if (doc is not null)
        {
            var clampedPage = Math.Clamp(query.PageNumber, 1, Math.Max(1, doc.PageCount));
            string? resolvedFigId = query.FigureId;
            double[]? resolvedRegion = query.Region;

            if (!string.IsNullOrWhiteSpace(resolvedFigId))
            {
                var fig = doc.Figures.FirstOrDefault(f =>
                    string.Equals(f.Id, resolvedFigId.Trim(), StringComparison.Ordinal));
                if (fig is not null)
                {
                    clampedPage = fig.PageNumber;
                    if (resolvedRegion is not { Length: 4 })
                    {
                        var pageInfo = doc.Pages.FirstOrDefault(p => p.PageNumber == fig.PageNumber);
                        if (pageInfo is not null && pageInfo.WidthPts > 0 && pageInfo.HeightPts > 0)
                        {
                            var bb = fig.BoundingBox;
                            resolvedRegion =
                            [
                                Math.Round(Math.Clamp(bb.X / pageInfo.WidthPts, 0, 1), 4),
                                Math.Round(Math.Clamp(bb.Y / pageInfo.HeightPts, 0, 1), 4),
                                Math.Round(Math.Clamp(bb.Width / pageInfo.WidthPts, 0, 1), 4),
                                Math.Round(Math.Clamp(bb.Height / pageInfo.HeightPts, 0, 1), 4)
                            ];
                        }
                    }
                }
            }

            return Result<ResolvedPdfCitationTarget>.Success(new ResolvedPdfCitationTarget(
                DocumentId: doc.Id,
                SourcePdfPath: doc.SourcePdfPath,
                SourceTitle: doc.Title,
                PageNumber: clampedPage,
                FigureId: resolvedFigId,
                Region: resolvedRegion,
                ExistsInIndex: true));
        }

        if (!string.IsNullOrWhiteSpace(query.SourcePath))
        {
            return Result<ResolvedPdfCitationTarget>.Success(new ResolvedPdfCitationTarget(
                DocumentId: query.DocumentId,
                SourcePdfPath: query.SourcePath.Trim(),
                SourceTitle: Path.GetFileNameWithoutExtension(query.SourcePath.Trim()),
                PageNumber: query.PageNumber,
                FigureId: query.FigureId,
                Region: query.Region,
                ExistsInIndex: false));
        }

        return new Error(
            "Pdf.CitationNotFound",
            "Could not locate the source PDF for this citation in the PDF index.",
            ErrorType.NotFound,
            Hint: "Re-open or re-index the source PDF in PDF Workbench to restore citation links.");
    }
}
