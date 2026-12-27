using Meloberry.Application.Pdf.Analysis;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Pdf.Documents;

namespace Meloberry.Application.Pdf.Documents;

public sealed record DocumentOutlineNodeDto(
    string Id,
    string Title,
    int Level,
    int StartPage,
    int EndPage,
    string Source,
    int FigureCount,
    int TableCount,
    int EquationCount,
    IReadOnlyList<DocumentOutlineNodeDto> Children);

public sealed record DocumentOutlineResponse(
    string DocumentId,
    string Title,
    int PageCount,
    bool HasNativeBookmarks,
    IReadOnlyList<DocumentOutlineNodeDto> Nodes);

public sealed record GetDocumentOutlineQuery(
    string Target,
    bool IncludeHeadingsFallback = true,
    string? Source = null,
    string? Pages = null);

public sealed class GetDocumentOutlineHandler(
    AddressResolver addressResolver,
    IPdfOutlineExtractor outlineExtractor,
    IPdfTextExtractor textExtractor)
{
    public async Task<Result<DocumentOutlineResponse>> HandleAsync(
        GetDocumentOutlineQuery query,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query.Target))
            return DocumentErrors.PdfFileNotFound(string.Empty);

        var source = string.IsNullOrWhiteSpace(query.Source)
            ? (query.IncludeHeadingsFallback ? "auto" : "bookmarks")
            : query.Source.Trim().ToLowerInvariant();
        if (source is not ("auto" or "bookmarks" or "headings"))
        {
            return new Error(
                "Pdf.InvalidOutlineSource",
                $"Invalid outline source '{query.Source}'. Use 'auto', 'bookmarks', or 'headings'.",
                ErrorType.Validation);
        }

        var resolvedRes = await addressResolver.ResolveTargetAsync(query.Target.Trim(), cancellationToken);
        if (!resolvedRes.IsSuccess) return resolvedRes.Error!;

        var doc = resolvedRes.Value.DocumentContext.Document;
        var pdfPath = doc.StoredPdfPath;

        HashSet<int>? pageFilter = null;
        if (!string.IsNullOrWhiteSpace(query.Pages) &&
            !string.Equals(query.Pages.Trim(), "all", StringComparison.OrdinalIgnoreCase))
        {
            pageFilter = ParsePageFilter(query.Pages);
            if (pageFilter.Count == 0)
            {
                return new Error(
                    "Cli.InvalidArgs",
                    $"Invalid --pages range '{query.Pages}'. Use e.g. '1', '1-3', '2,4-6', or 'all'.",
                    ErrorType.Validation);
            }
        }

        IReadOnlyList<PdfBookmarkNode> bookmarks = [];
        if (source is "auto" or "bookmarks")
        {
            var bmRes = await outlineExtractor.ExtractBookmarksAsync(pdfPath, cancellationToken);
            if (bmRes.IsSuccess && bmRes.Value.Count > 0)
                bookmarks = bmRes.Value;
        }

        bool hasNativeBookmarks = false;
        List<DocumentOutlineNodeDto> nodes = [];

        if (source is "auto" or "bookmarks" && bookmarks.Count > 0)
        {
            int seq = 0;
            nodes = BuildBookmarkNodes(bookmarks, doc, doc.PageCount, ref seq);
            hasNativeBookmarks = nodes.Count > 0;
        }

        if (source == "headings" || (source == "auto" && nodes.Count == 0 && query.IncludeHeadingsFallback))
        {
            nodes = await BuildHeadingOutlineAsync(doc, pageFilter?.Order().ToList(), cancellationToken);
        }

        if (pageFilter is not null && nodes.Count > 0)
        {
            nodes = FilterNodesByPages(nodes, pageFilter);
        }

        if (nodes.Count == 0 && doc.PageCount > 0 && pageFilter is null && source == "auto")
        {
            var (figs, tables, eqs) = CountFiguresInRange(doc, 1, doc.PageCount);
            nodes.Add(new DocumentOutlineNodeDto(
                Id: "sec_1",
                Title: string.IsNullOrWhiteSpace(doc.Title) ? "Full Document" : doc.Title,
                Level: 1,
                StartPage: 1,
                EndPage: doc.PageCount,
                Source: "document",
                FigureCount: figs,
                TableCount: tables,
                EquationCount: eqs,
                Children: []));
        }

        return new DocumentOutlineResponse(
            DocumentId: doc.Id,
            Title: doc.Title,
            PageCount: doc.PageCount,
            HasNativeBookmarks: hasNativeBookmarks,
            Nodes: nodes);
    }

    private static List<DocumentOutlineNodeDto> BuildBookmarkNodes(
        IReadOnlyList<PdfBookmarkNode> siblings,
        PdfDocument doc,
        int parentEndPage,
        ref int seq)
    {
        var result = new List<DocumentOutlineNodeDto>(siblings.Count);
        for (int i = 0; i < siblings.Count; i++)
        {
            var cur = siblings[i];
            bool isOutOfRange = cur.PageNumber <= 0 || cur.PageNumber > doc.PageCount;
            if (isOutOfRange)
            {
                // Prune book-wide bookmarks pointing outside this extracted PDF's page range,
                // while promoting any nested children that do point to valid in-range pages.
                if (cur.Children.Count > 0)
                    result.AddRange(BuildBookmarkNodes(cur.Children, doc, parentEndPage, ref seq));
                continue;
            }

            int startPage = cur.PageNumber;
            int endPage = parentEndPage;
            for (int j = i + 1; j < siblings.Count; j++)
            {
                if (siblings[j].PageNumber >= 1 && siblings[j].PageNumber <= doc.PageCount)
                {
                    int nextStart = siblings[j].PageNumber;
                    endPage = nextStart > startPage ? nextStart - 1 : startPage;
                    break;
                }
            }
            if (endPage < startPage) endPage = startPage;

            string id = $"bm_{++seq}";
            var children = cur.Children.Count > 0
                ? BuildBookmarkNodes(cur.Children, doc, endPage, ref seq)
                : [];

            var (figs, tables, eqs) = CountFiguresInRange(doc, startPage, endPage);
            result.Add(new DocumentOutlineNodeDto(
                Id: id,
                Title: cur.Title,
                Level: Math.Clamp(cur.Level, 1, 6),
                StartPage: startPage,
                EndPage: endPage,
                Source: "bookmark",
                FigureCount: figs,
                TableCount: tables,
                EquationCount: eqs,
                Children: children));
        }

        return result;
    }

    private async Task<List<DocumentOutlineNodeDto>> BuildHeadingOutlineAsync(
        PdfDocument doc,
        IReadOnlyList<int>? pages,
        CancellationToken cancellationToken)
    {
        var textRes = await textExtractor.ExtractTextAsync(
            doc.StoredPdfPath,
            doc.Id,
            doc.Figures,
            new DocumentTextExtractionOptions(
                Pages: pages,
                Format: "blocks",
                IncludeCaptions: false,
                ExcludeHeadersFooters: true,
                DeHyphenate: true,
                NormalizeLigatures: true,
                IncludeTables: false),
            cancellationToken);

        if (!textRes.IsSuccess || textRes.Value.Blocks.Count == 0)
            return [];

        var headings = textRes.Value.Blocks
            .Where(b => b.Kind == TextBlockKind.Heading && !string.IsNullOrWhiteSpace(b.Text))
            .Select(b => (Title: b.Text.Trim(), Level: Math.Clamp(b.HeadingLevel ?? 1, 1, 4), Page: Math.Clamp(b.PageNumber, 1, Math.Max(1, doc.PageCount))))
            .ToList();

        if (headings.Count == 0)
            return [];

        var flat = new List<(string Id, string Title, int Level, int StartPage, int EndPage)>(headings.Count);
        for (int i = 0; i < headings.Count; i++)
        {
            var h = headings[i];
            int endPage = doc.PageCount;
            for (int j = i + 1; j < headings.Count; j++)
            {
                if (headings[j].Level <= h.Level)
                {
                    endPage = headings[j].Page > h.Page ? headings[j].Page - 1 : h.Page;
                    break;
                }
            }
            if (endPage < h.Page) endPage = h.Page;
            flat.Add(($"hd_{i + 1}", h.Title, h.Level, h.Page, endPage));
        }

        int idx = 0;
        return NestHeadings(flat, ref idx, 0, doc);
    }

    private static List<DocumentOutlineNodeDto> NestHeadings(
        List<(string Id, string Title, int Level, int StartPage, int EndPage)> flat,
        ref int idx,
        int parentLevel,
        PdfDocument doc)
    {
        var nodes = new List<DocumentOutlineNodeDto>();
        while (idx < flat.Count)
        {
            var cur = flat[idx];
            if (parentLevel > 0 && cur.Level <= parentLevel)
                break;

            idx++;
            var children = NestHeadings(flat, ref idx, cur.Level, doc);
            var (figs, tables, eqs) = CountFiguresInRange(doc, cur.StartPage, cur.EndPage);
            nodes.Add(new DocumentOutlineNodeDto(
                Id: cur.Id,
                Title: cur.Title,
                Level: cur.Level,
                StartPage: cur.StartPage,
                EndPage: cur.EndPage,
                Source: "heading",
                FigureCount: figs,
                TableCount: tables,
                EquationCount: eqs,
                Children: children));
        }
        return nodes;
    }

    private static (int Figures, int Tables, int Equations) CountFiguresInRange(PdfDocument doc, int startPage, int endPage)
    {
        int figs = 0, tables = 0, eqs = 0;
        foreach (var f in doc.Figures)
        {
            if (f.PageNumber < startPage || f.PageNumber > endPage) continue;
            if (f.Category == FigureCategory.Table) tables++;
            else if (f.Category == FigureCategory.Formula) eqs++;
            else figs++;
        }
        return (figs, tables, eqs);
    }

    private static List<DocumentOutlineNodeDto> FilterNodesByPages(
        IReadOnlyList<DocumentOutlineNodeDto> nodes,
        HashSet<int> pageFilter)
    {
        var result = new List<DocumentOutlineNodeDto>();
        foreach (var n in nodes)
        {
            var filteredChildren = n.Children.Count > 0
                ? FilterNodesByPages(n.Children, pageFilter)
                : [];
            bool overlaps = false;
            for (int p = n.StartPage; p <= n.EndPage; p++)
            {
                if (pageFilter.Contains(p))
                {
                    overlaps = true;
                    break;
                }
            }
            if (overlaps || filteredChildren.Count > 0)
                result.Add(n with { Children = filteredChildren });
        }
        return result;
    }

    private static HashSet<int> ParsePageFilter(string raw)
    {
        var pages = new HashSet<int>();
        foreach (var seg in raw.Split(',', StringSplitOptions.TrimEntries))
        {
            if (string.IsNullOrWhiteSpace(seg))
                return [];
            var dash = seg.IndexOf('-');
            if (dash > 0)
            {
                if (int.TryParse(seg[..dash], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int a) &&
                    int.TryParse(seg[(dash + 1)..], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int b) &&
                    a >= 1 && b >= a && b - a < 2000)
                {
                    for (int p = a; p <= b; p++) pages.Add(p);
                }
                else return [];
            }
            else if (int.TryParse(seg, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int single) && single >= 1)
            {
                pages.Add(single);
            }
            else return [];
        }
        return pages;
    }
}
