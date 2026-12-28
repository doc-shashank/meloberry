using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using Meloberry.Application.Pdf.Analysis;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Pdf.Documents;
using PDFiumCore;

namespace Meloberry.Infrastructure.Pdf.Analysis;

public sealed record PdfiumDocumentMetadata(
    string SuggestedTitle,
    int PageCount,
    IReadOnlyList<PdfPageInfo> Pages);

public sealed class InMemoryPdfPasswordVault : IPdfPasswordVault
{
    private readonly ConcurrentDictionary<string, string> _passwords = new(StringComparer.OrdinalIgnoreCase);

    public void SetPassword(string pdfPath, string password)
    {
        if (string.IsNullOrWhiteSpace(pdfPath) || string.IsNullOrEmpty(password))
            return;
        _passwords[NormalizeKey(pdfPath)] = password;
    }

    public string? GetPassword(string pdfPath)
    {
        if (string.IsNullOrWhiteSpace(pdfPath))
            return null;
        return _passwords.TryGetValue(NormalizeKey(pdfPath), out var pw) ? pw : null;
    }

    public void ClearPassword(string pdfPath)
    {
        if (string.IsNullOrWhiteSpace(pdfPath))
            return;
        _passwords.TryRemove(NormalizeKey(pdfPath), out _);
    }

    private static string NormalizeKey(string path)
    {
        try { return Path.GetFullPath(path.Trim()); }
        catch { return path.Trim(); }
    }
}

public sealed class PdfiumOutlineExtractor(IPdfPasswordVault? passwordVault = null) : IPdfOutlineExtractor
{
    public async Task<Result<IReadOnlyList<PdfBookmarkNode>>> ExtractBookmarksAsync(
        string pdfPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(pdfPath) || !File.Exists(pdfPath))
            return DocumentErrors.PdfFileNotFound(pdfPath ?? string.Empty);

        byte[] pdfBytes = await File.ReadAllBytesAsync(pdfPath, cancellationToken);
        string? password = passwordVault?.GetPassword(pdfPath);
        return PdfiumDocumentReader.ExtractBookmarks(pdfBytes, pdfPath, password);
    }
}

/// <summary>
/// Unified PDFium-backed PDF document reader providing metadata, page geometry,
/// vector/image page-object extraction, Unicode glyph/text-span extraction,
/// bookmark/outline trees, and password-protected PDF support without custom raw PDF parsing.
/// </summary>
internal static class PdfiumDocumentReader
{
    private const ulong FpdfErrPassword = 4;
    private const int PageObjPath = 2;
    private const int PageObjImage = 3;
    private const int PageObjForm = 5;

    private const int SegmentLineTo = 0;
    private const int SegmentBezierTo = 1;
    private const int SegmentMoveTo = 2;

    private const double DeviceCoordScale = 100.0;

    internal static Error MapLoadError(string pdfPath, string? password)
    {
        ulong err = fpdfview.FPDF_GetLastError();
        if (err == FpdfErrPassword)
            return string.IsNullOrEmpty(password)
                ? DocumentErrors.PasswordRequired(pdfPath)
                : DocumentErrors.InvalidPassword(pdfPath);

        return DocumentErrors.InvalidPdfFormat(pdfPath, "Unable to open PDF document: file is corrupted or unsupported.");
    }

    public static Result<PdfiumDocumentMetadata> ReadDocumentMetadata(
        byte[] pdfBytes,
        string pdfPath,
        string? password = null)
    {
        if (pdfBytes is null || pdfBytes.Length == 0)
            return DocumentErrors.InvalidPdfFormat(pdfPath, "PDF file is empty.");

        GCHandle pinned = default;
        FpdfDocumentT? doc = null;
        try
        {
            pinned = GCHandle.Alloc(pdfBytes, GCHandleType.Pinned);
            IntPtr ptr = pinned.AddrOfPinnedObject();

            lock (PdfiumPageRenderer.PdfiumLock)
            {
                PdfiumPageRenderer.EnsureInitializedLocked();
                doc = fpdfview.FPDF_LoadMemDocument(ptr, pdfBytes.Length, password);
                if (doc is null || doc.__Instance == IntPtr.Zero)
                    return MapLoadError(pdfPath, password);

                int pageCount = fpdfview.FPDF_GetPageCount(doc);
                if (pageCount <= 0)
                    return DocumentErrors.InvalidPdfFormat(pdfPath, "PDF document contains 0 readable pages.");

                string title = ReadMetaString(doc, "Title");
                if (string.IsNullOrWhiteSpace(title))
                    title = Path.GetFileNameWithoutExtension(pdfPath);
                if (string.IsNullOrWhiteSpace(title))
                    title = "Untitled Document";

                var pages = new List<PdfPageInfo>(pageCount);
                for (int i = 0; i < pageCount; i++)
                {
                    double w = 0.0, h = 0.0;
                    if (fpdfview.FPDF_GetPageSizeByIndex(doc, i, ref w, ref h) == 0 ||
                        !double.IsFinite(w) || !double.IsFinite(h) || w <= 0 || h <= 0)
                    {
                        return DocumentErrors.InvalidPdfFormat(pdfPath, $"Page {i + 1} has invalid or zero-area dimensions.");
                    }
                    int rot = 0;
                    var pg = fpdfview.FPDF_LoadPage(doc, i);
                    if (pg is not null && pg.__Instance != IntPtr.Zero)
                    {
                        try
                        {
                            float mbLeft = 0f, mbBottom = 0f, mbRight = 0f, mbTop = 0f;
                            if (fpdf_transformpage.FPDFPageGetMediaBox(pg, ref mbLeft, ref mbBottom, ref mbRight, ref mbTop) != 0)
                            {
                                double mbW = Math.Abs((double)mbRight - mbLeft);
                                double mbH = Math.Abs((double)mbTop - mbBottom);
                                if (!double.IsFinite(mbW) || !double.IsFinite(mbH) || mbW <= 0 || mbH <= 0)
                                    return DocumentErrors.InvalidPdfFormat(pdfPath, $"Page {i + 1} has invalid or zero-area dimensions.");
                            }

                            rot = (fpdf_edit.FPDFPageGetRotation(pg) & 3) * 90;
                        }
                        finally
                        {
                            fpdfview.FPDF_ClosePage(pg);
                        }
                    }
                    pages.Add(new PdfPageInfo(i + 1, Math.Round(w, 2), Math.Round(h, 2), rot));
                }

                return new PdfiumDocumentMetadata(title, pageCount, pages);
            }
        }
        finally
        {
            if (doc is not null && doc.__Instance != IntPtr.Zero)
            {
                lock (PdfiumPageRenderer.PdfiumLock)
                {
                    try { fpdfview.FPDF_CloseDocument(doc); } catch { }
                }
            }
            if (pinned.IsAllocated)
                pinned.Free();
        }
    }

    public static Result<ParsedPageScene> ParseSinglePageScene(
        byte[] pdfBytes,
        int pageNumber,
        string pdfPath,
        string? password = null)
    {
        var batch = ParsePageScenes(pdfBytes, [pageNumber], pdfPath, password);
        if (!batch.IsSuccess) return batch.Error!;
        return batch.Value[0];
    }

    public static Result<List<ParsedPageScene>> ParsePageScenes(
        byte[] pdfBytes,
        IReadOnlyList<int> pageNumbers,
        string pdfPath,
        string? password = null)
    {
        if (pdfBytes is null || pdfBytes.Length == 0)
            return DocumentErrors.InvalidPdfFormat(pdfPath, "PDF file is empty.");

        GCHandle pinned = default;
        FpdfDocumentT? doc = null;
        try
        {
            pinned = GCHandle.Alloc(pdfBytes, GCHandleType.Pinned);
            IntPtr ptr = pinned.AddrOfPinnedObject();

            lock (PdfiumPageRenderer.PdfiumLock)
            {
                PdfiumPageRenderer.EnsureInitializedLocked();
                doc = fpdfview.FPDF_LoadMemDocument(ptr, pdfBytes.Length, password);
                if (doc is null || doc.__Instance == IntPtr.Zero)
                    return MapLoadError(pdfPath, password);

                int pageCount = fpdfview.FPDF_GetPageCount(doc);
                if (pageCount <= 0)
                    return DocumentErrors.InvalidPdfFormat(pdfPath, "PDF document contains 0 readable pages.");

                var scenes = new List<ParsedPageScene>(pageNumbers.Count);
                foreach (int pageNum in pageNumbers)
                {
                    if (pageNum < 1 || pageNum > pageCount)
                        return DocumentErrors.InvalidPageNumber(pageNum, pageCount);

                    FpdfPageT? page = fpdfview.FPDF_LoadPage(doc, pageNum - 1);
                    if (page is null || page.__Instance == IntPtr.Zero)
                        return DocumentErrors.PdfRenderFailed(pdfPath, pageNum, $"Failed to load page {pageNum}.");

                    try
                    {
                        scenes.Add(ExtractPageSceneLocked(page, pageNum));
                    }
                    finally
                    {
                        fpdfview.FPDF_ClosePage(page);
                    }
                }

                return scenes;
            }
        }
        finally
        {
            if (doc is not null && doc.__Instance != IntPtr.Zero)
            {
                lock (PdfiumPageRenderer.PdfiumLock)
                {
                    try { fpdfview.FPDF_CloseDocument(doc); } catch { }
                }
            }
            if (pinned.IsAllocated)
                pinned.Free();
        }
    }

    public static Result<IReadOnlyList<PdfBookmarkNode>> ExtractBookmarks(
        byte[] pdfBytes,
        string pdfPath,
        string? password = null)
    {
        if (pdfBytes is null || pdfBytes.Length == 0)
            return DocumentErrors.InvalidPdfFormat(pdfPath, "PDF file is empty.");

        GCHandle pinned = default;
        FpdfDocumentT? doc = null;
        try
        {
            pinned = GCHandle.Alloc(pdfBytes, GCHandleType.Pinned);
            IntPtr ptr = pinned.AddrOfPinnedObject();

            lock (PdfiumPageRenderer.PdfiumLock)
            {
                PdfiumPageRenderer.EnsureInitializedLocked();
                doc = fpdfview.FPDF_LoadMemDocument(ptr, pdfBytes.Length, password);
                if (doc is null || doc.__Instance == IntPtr.Zero)
                    return MapLoadError(pdfPath, password);

                var visited = new HashSet<IntPtr>();
                var roots = ReadBookmarkSiblingsLocked(doc, parent: null, level: 1, visited);
                return Result<IReadOnlyList<PdfBookmarkNode>>.Success(roots);
            }
        }
        finally
        {
            if (doc is not null && doc.__Instance != IntPtr.Zero)
            {
                lock (PdfiumPageRenderer.PdfiumLock)
                {
                    try { fpdfview.FPDF_CloseDocument(doc); } catch { }
                }
            }
            if (pinned.IsAllocated)
                pinned.Free();
        }
    }

    private static List<PdfBookmarkNode> ReadBookmarkSiblingsLocked(
        FpdfDocumentT doc,
        FpdfBookmarkT? parent,
        int level,
        HashSet<IntPtr> visited)
    {
        var list = new List<PdfBookmarkNode>();
        if (level > 10) return list;

        var current = fpdf_doc.FPDFBookmarkGetFirstChild(doc, parent);
        int guard = 0;
        while (current is not null && current.__Instance != IntPtr.Zero && guard++ < 2000)
        {
            if (!visited.Add(current.__Instance))
                break;

            string title = ReadBookmarkTitleLocked(current);
            int pageNum = ResolveBookmarkPageLocked(doc, current);
            var children = ReadBookmarkSiblingsLocked(doc, current, level + 1, visited);

            if (!string.IsNullOrWhiteSpace(title))
                list.Add(new PdfBookmarkNode(title.Trim(), pageNum, level, children));

            current = fpdf_doc.FPDFBookmarkGetNextSibling(doc, current);
        }

        return list;
    }

    private static string ReadBookmarkTitleLocked(FpdfBookmarkT bookmark)
    {
        ulong byteLen = fpdf_doc.FPDFBookmarkGetTitle(bookmark, IntPtr.Zero, 0);
        if (byteLen <= 2 || byteLen > 65536) return string.Empty;

        IntPtr buf = Marshal.AllocHGlobal((int)byteLen);
        try
        {
            ulong written = fpdf_doc.FPDFBookmarkGetTitle(bookmark, buf, byteLen);
            if (written <= 2) return string.Empty;
            var raw = new byte[written];
            Marshal.Copy(buf, raw, 0, (int)written);
            return Encoding.Unicode.GetString(raw).TrimEnd('\0').Trim();
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static int ResolveBookmarkPageLocked(FpdfDocumentT doc, FpdfBookmarkT bookmark)
    {
        var dest = fpdf_doc.FPDFBookmarkGetDest(doc, bookmark);
        if (dest is null || dest.__Instance == IntPtr.Zero)
        {
            var action = fpdf_doc.FPDFBookmarkGetAction(bookmark);
            if (action is not null && action.__Instance != IntPtr.Zero)
                dest = fpdf_doc.FPDFActionGetDest(doc, action);
        }

        if (dest is null || dest.__Instance == IntPtr.Zero)
            return 0;

        int pageIdx = fpdf_doc.FPDFDestGetDestPageIndex(doc, dest);
        return pageIdx >= 0 ? pageIdx + 1 : 0;
    }

    private static string ReadMetaString(FpdfDocumentT doc, string tag)
    {
        ulong byteLen = fpdf_doc.FPDF_GetMetaText(doc, tag, IntPtr.Zero, 0);
        if (byteLen <= 2 || byteLen > 65536) return string.Empty;

        IntPtr buf = Marshal.AllocHGlobal((int)byteLen);
        try
        {
            ulong written = fpdf_doc.FPDF_GetMetaText(doc, tag, buf, byteLen);
            if (written <= 2) return string.Empty;
            var raw = new byte[written];
            Marshal.Copy(buf, raw, 0, (int)written);
            return Encoding.Unicode.GetString(raw).TrimEnd('\0').Trim();
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private readonly record struct Affine2D(double A, double B, double C, double D, double E, double F)
    {
        public static readonly Affine2D Identity = new(1, 0, 0, 1, 0, 0);

        public (double X, double Y) Transform(double x, double y) =>
            (A * x + C * y + E, B * x + D * y + F);

        public Affine2D Multiply(Affine2D parent) =>
            new(
                parent.A * A + parent.C * B,
                parent.B * A + parent.D * B,
                parent.A * C + parent.C * D,
                parent.B * C + parent.D * D,
                parent.A * E + parent.C * F + parent.E,
                parent.B * E + parent.D * F + parent.F);
    }

    private static ParsedPageScene ExtractPageSceneLocked(FpdfPageT page, int pageNumber)
    {
        double pageW = Math.Max(1.0, fpdfview.FPDF_GetPageWidth(page));
        double pageH = Math.Max(1.0, fpdfview.FPDF_GetPageHeight(page));
        int devW = Math.Max(1, (int)Math.Round(pageW * DeviceCoordScale));
        int devH = Math.Max(1, (int)Math.Round(pageH * DeviceCoordScale));

        int rotation = (fpdf_edit.FPDFPageGetRotation(page) & 3) * 90;
        var pageInfo = new PdfPageInfo(pageNumber, Math.Round(pageW, 2), Math.Round(pageH, 2), rotation);
        var images = new List<ParsedImagePlacement>();
        var shapes = new List<ParsedVectorShape>();

        int objCount = fpdf_edit.FPDFPageCountObjects(page);
        for (int i = 0; i < objCount; i++)
        {
            var obj = fpdf_edit.FPDFPageGetObject(page, i);
            if (obj is null || obj.__Instance == IntPtr.Zero) continue;
            InspectPageObjectLocked(page, devW, devH, pageW, pageH, obj, Affine2D.Identity, isInsideForm: false, depth: 0, images, shapes);
        }

        var textSpans = ExtractTextSpansLocked(page, devW, devH, pageW, pageH);
        return new ParsedPageScene(pageInfo, images, shapes, textSpans);
    }

    private static (double X, double Y) MapPagePointToTopLeft(FpdfPageT page, int devW, int devH, double px, double py)
    {
        int dx = 0, dy = 0;
        fpdfview.FPDF_PageToDevice(page, 0, 0, devW, devH, 0, px, py, ref dx, ref dy);
        return (dx / DeviceCoordScale, dy / DeviceCoordScale);
    }

    private static BoundingBox? MapPageRectToTopLeft(
        FpdfPageT page, int devW, int devH, double pageW, double pageH,
        double left, double bottom, double right, double top, Affine2D formTransform)
    {
        var (x1, y1) = formTransform.Transform(left, bottom);
        var (x2, y2) = formTransform.Transform(right, bottom);
        var (x3, y3) = formTransform.Transform(right, top);
        var (x4, y4) = formTransform.Transform(left, top);

        var p1 = MapPagePointToTopLeft(page, devW, devH, x1, y1);
        var p2 = MapPagePointToTopLeft(page, devW, devH, x2, y2);
        var p3 = MapPagePointToTopLeft(page, devW, devH, x3, y3);
        var p4 = MapPagePointToTopLeft(page, devW, devH, x4, y4);

        double minX = Math.Clamp(Math.Min(Math.Min(p1.X, p2.X), Math.Min(p3.X, p4.X)), 0, pageW);
        double minY = Math.Clamp(Math.Min(Math.Min(p1.Y, p2.Y), Math.Min(p3.Y, p4.Y)), 0, pageH);
        double maxX = Math.Clamp(Math.Max(Math.Max(p1.X, p2.X), Math.Max(p3.X, p4.X)), 0, pageW);
        double maxY = Math.Clamp(Math.Max(Math.Max(p1.Y, p2.Y), Math.Max(p3.Y, p4.Y)), 0, pageH);

        double w = maxX - minX;
        double h = maxY - minY;
        if (w < 0.25 || h < 0.25) return null;
        return new BoundingBox(minX, minY, w, h);
    }

    private static Affine2D ReadObjectMatrixLocked(FpdfPageobjectT obj)
    {
        using var mat = new FS_MATRIX_();
        if (fpdf_edit.FPDFPageObjGetMatrix(obj, mat) == 0)
            return Affine2D.Identity;
        return new Affine2D(mat.A, mat.B, mat.C, mat.D, mat.E, mat.F);
    }

    private static void InspectPageObjectLocked(
        FpdfPageT page, int devW, int devH, double pageW, double pageH,
        FpdfPageobjectT obj, Affine2D parentTransform, bool isInsideForm, int depth,
        List<ParsedImagePlacement> images, List<ParsedVectorShape> shapes)
    {
        if (depth > 8) return;
        int objType = fpdf_edit.FPDFPageObjGetType(obj);

        if (objType == PageObjForm)
        {
            var formMat = ReadObjectMatrixLocked(obj);
            var combined = formMat.Multiply(parentTransform);
            int childCount = fpdf_edit.FPDFFormObjCountObjects(obj);
            for (int c = 0; c < childCount; c++)
            {
                var child = fpdf_edit.FPDFFormObjGetObject(obj, (ulong)c);
                if (child is null || child.__Instance == IntPtr.Zero) continue;
                InspectPageObjectLocked(page, devW, devH, pageW, pageH, child, combined, isInsideForm: true, depth + 1, images, shapes);
            }
            return;
        }

        if (objType == PageObjImage)
        {
            float l = 0, b = 0, r = 0, t = 0;
            if (fpdf_edit.FPDFPageObjGetBounds(obj, ref l, ref b, ref r, ref t) != 0)
            {
                var transform = isInsideForm ? parentTransform : Affine2D.Identity;
                var box = MapPageRectToTopLeft(page, devW, devH, pageW, pageH, l, b, r, t, transform);
                if (box is not null && box.Width >= 4 && box.Height >= 4)
                    images.Add(new ParsedImagePlacement(box));
            }
            return;
        }

        if (objType == PageObjPath)
        {
            int fillMode = 0, stroke = 0;
            if (fpdf_edit.FPDFPathGetDrawMode(obj, ref fillMode, ref stroke) == 0)
                return;
            if (fillMode == 0 && stroke == 0)
                return; // Invisible clipping path

            var objMat = ReadObjectMatrixLocked(obj);
            var totalMat = objMat.Multiply(parentTransform);

            int segCount = fpdf_edit.FPDFPathCountSegments(obj);
            var segments = new List<ParsedVectorSegment>(Math.Min(segCount, 256));
            double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
            double curX = 0, curY = 0, subStartX = 0, subStartY = 0;
            bool hasCurrent = false;
            int bezierCtrlIdx = 0;

            for (int s = 0; s < segCount; s++)
            {
                var seg = fpdf_edit.FPDFPathGetPathSegment(obj, s);
                if (seg is null || seg.__Instance == IntPtr.Zero) continue;
                int segType = fpdf_edit.FPDFPathSegmentGetType(seg);
                float sx = 0, sy = 0;
                if (fpdf_edit.FPDFPathSegmentGetPoint(seg, ref sx, ref sy) == 0) continue;

                var (px, py) = totalMat.Transform(sx, sy);
                var (tx, ty) = MapPagePointToTopLeft(page, devW, devH, px, py);

                if (tx < minX) minX = tx;
                if (ty < minY) minY = ty;
                if (tx > maxX) maxX = tx;
                if (ty > maxY) maxY = ty;

                if (segType == SegmentMoveTo)
                {
                    curX = tx; curY = ty;
                    subStartX = tx; subStartY = ty;
                    hasCurrent = true;
                    bezierCtrlIdx = 0;
                }
                else if (segType == SegmentLineTo)
                {
                    if (hasCurrent && segments.Count < 512)
                        segments.Add(new ParsedVectorSegment(curX, curY, tx, ty));
                    curX = tx; curY = ty;
                    hasCurrent = true;
                    bezierCtrlIdx = 0;
                }
                else if (segType == SegmentBezierTo)
                {
                    bezierCtrlIdx++;
                    if (bezierCtrlIdx == 3)
                    {
                        if (hasCurrent && segments.Count < 512)
                            segments.Add(new ParsedVectorSegment(curX, curY, tx, ty));
                        curX = tx; curY = ty;
                        bezierCtrlIdx = 0;
                    }
                }

                if (fpdf_edit.FPDFPathSegmentGetClose(seg) != 0 && hasCurrent)
                {
                    if ((Math.Abs(curX - subStartX) > 0.05 || Math.Abs(curY - subStartY) > 0.05) && segments.Count < 512)
                        segments.Add(new ParsedVectorSegment(curX, curY, subStartX, subStartY));
                    curX = subStartX; curY = subStartY;
                }
            }

            if (!double.IsFinite(minX) || !double.IsFinite(minY))
            {
                float l = 0, b = 0, r = 0, t = 0;
                if (fpdf_edit.FPDFPageObjGetBounds(obj, ref l, ref b, ref r, ref t) == 0) return;
                var fallbackBox = MapPageRectToTopLeft(page, devW, devH, pageW, pageH, l, b, r, t, isInsideForm ? parentTransform : Affine2D.Identity);
                if (fallbackBox is null) return;
                shapes.Add(new ParsedVectorShape(false, fallbackBox, segCount, segments.Count > 0 ? segments : null, fillMode != 0));
                return;
            }

            minX = Math.Clamp(minX, 0, pageW);
            minY = Math.Clamp(minY, 0, pageH);
            maxX = Math.Clamp(maxX, 0, pageW);
            maxY = Math.Clamp(maxY, 0, pageH);
            double bw = Math.Max(0.5, maxX - minX);
            double bh = Math.Max(0.5, maxY - minY);
            if (maxX - minX < 0.2 && maxY - minY < 0.2) return;

            // Ignore full-page white background fill rectangles that span >= 98% of page
            if (fillMode != 0 && stroke == 0 && bw >= pageW * 0.98 && bh >= pageH * 0.98)
                return;

            bool isRect = IsAxisAlignedRectangle(segments, minX, minY, maxX, maxY);
            shapes.Add(new ParsedVectorShape(
                IsRectangle: isRect,
                Bounds: new BoundingBox(minX, minY, bw, bh),
                SegmentCount: Math.Max(segCount, segments.Count),
                Segments: segments.Count > 0 ? segments : null,
                IsFilled: fillMode != 0));
        }
    }

    private static bool IsAxisAlignedRectangle(List<ParsedVectorSegment> segs, double minX, double minY, double maxX, double maxY)
    {
        if (segs.Count is < 4 or > 5) return false;
        double w = maxX - minX, h = maxY - minY;
        if (w < 1.0 || h < 1.0) return false;
        int horiz = 0, vert = 0;
        foreach (var s in segs)
        {
            double dx = Math.Abs(s.X2 - s.X1);
            double dy = Math.Abs(s.Y2 - s.Y1);
            if (dx < 0.2 && dy < 0.2) continue;
            if (dy < 0.5 && dx > 0.5) horiz++;
            else if (dx < 0.5 && dy > 0.5) vert++;
            else return false;
        }
        return horiz == 2 && vert == 2;
    }

    private static List<ParsedTextSpan> ExtractTextSpansLocked(
        FpdfPageT page, int devW, int devH, double pageW, double pageH)
    {
        var spans = new List<ParsedTextSpan>();
        var textPage = fpdf_text.FPDFTextLoadPage(page);
        if (textPage is null || textPage.__Instance == IntPtr.Zero)
            return spans;

        IntPtr fontNameBuf = Marshal.AllocHGlobal(256);
        try
        {
            int charCount = fpdf_text.FPDFTextCountChars(textPage);
            if (charCount <= 0) return spans;

            var sb = new StringBuilder(64);
            // Track span geometry in PDF user space (bottom-left origin) so /Rotate 90/180/270 pages group cleanly!
            double pdfMinX = 0, pdfMinY = 0, pdfMaxX = 0, pdfMaxY = 0;
            double firstOriginX = 0, firstOriginY = 0, lastOriginX = 0, lastOriginY = 0;
            double lastCharLeft = 0, lastCharRight = 0;
            double curFontSize = 0;
            double curAngle = 0;
            string? curFontName = null;
            bool curBold = false, curItalic = false;
            bool hasSpan = false;
            bool pendingSpace = false;

            static double NormalizeAngleDiff(double a, double b)
            {
                double d = Math.Abs(a - b) % (Math.PI * 2.0);
                return d > Math.PI ? (Math.PI * 2.0 - d) : d;
            }

            void FlushSpan()
            {
                if (!hasSpan) return;
                string txt = sb.ToString().Trim();
                sb.Clear();
                hasSpan = false;
                pendingSpace = false;

                if (txt.Length == 0) return;

                var mapped = MapPageRectToTopLeft(page, devW, devH, pageW, pageH, pdfMinX, pdfMinY, pdfMaxX, pdfMaxY, Affine2D.Identity);
                if (mapped is null) return;

                double fs = curFontSize > 0.5 ? curFontSize : Math.Max(6.0, mapped.Height * 0.85);

                PdfQuad? quad = null;
                double modHalfPi = Math.Abs(curAngle) % (Math.PI / 2.0);
                bool isOblique = modHalfPi > 0.08 && Math.Abs(modHalfPi - Math.PI / 2.0) > 0.08;
                if (isOblique)
                {
                    double cos = Math.Cos(curAngle);
                    double sin = Math.Sin(curAngle);
                    double asc = fs * 0.85;
                    double desc = fs * 0.2;
                    double endAdvance = fs * 0.55;

                    double p0x = firstOriginX + sin * desc;
                    double p0y = firstOriginY - cos * desc;
                    double p1x = lastOriginX + cos * endAdvance + sin * desc;
                    double p1y = lastOriginY + sin * endAdvance - cos * desc;
                    double p2x = lastOriginX + cos * endAdvance - sin * asc;
                    double p2y = lastOriginY + sin * endAdvance + cos * asc;
                    double p3x = firstOriginX - sin * asc;
                    double p3y = firstOriginY + cos * asc;

                    var q0 = MapPagePointToTopLeft(page, devW, devH, p3x, p3y);
                    var q1 = MapPagePointToTopLeft(page, devW, devH, p2x, p2y);
                    var q2 = MapPagePointToTopLeft(page, devW, devH, p1x, p1y);
                    var q3 = MapPagePointToTopLeft(page, devW, devH, p0x, p0y);

                    quad = new PdfQuad(
                        new PdfPoint(q0.X, q0.Y),
                        new PdfPoint(q1.X, q1.Y),
                        new PdfPoint(q2.X, q2.Y),
                        new PdfPoint(q3.X, q3.Y));
                }

                spans.Add(new ParsedTextSpan(
                    X: mapped.X,
                    Y: mapped.Y,
                    Width: mapped.Width,
                    FontSize: fs,
                    Text: txt,
                    Height: mapped.Height,
                    Quad: quad,
                    FontName: curFontName,
                    IsBold: curBold,
                    IsItalic: curItalic));
            }

            for (int i = 0; i < charCount; i++)
            {
                uint uc = fpdf_text.FPDFTextGetUnicode(textPage, i);
                if (uc == 0 || uc == 0xFFFE || uc == 0xFFFF)
                    continue;

                if (uc == '\r' || uc == '\n')
                {
                    FlushSpan();
                    continue;
                }

                if (uc == ' ' || uc == '\t')
                {
                    if (hasSpan) pendingSpace = true;
                    continue;
                }

                double cl = 0, cr = 0, cb = 0, ct = 0;
                if (fpdf_text.FPDFTextGetCharBox(textPage, i, ref cl, ref cr, ref cb, ref ct) == 0)
                    continue;

                double ox = cl, oy = cb;
                fpdf_text.FPDFTextGetCharOrigin(textPage, i, ref ox, ref oy);

                double fs = fpdf_text.FPDFTextGetFontSize(textPage, i);
                if (fs <= 0.5) fs = Math.Max(6.0, Math.Abs(ct - cb));
                double angle = fpdf_text.FPDFTextGetCharAngle(textPage, i);
                int weight = fpdf_text.FPDFTextGetFontWeight(textPage, i);

                int fontFlags = 0;
                string? fontName = null;
                ulong fnLen = fpdf_text.FPDFTextGetFontInfo(textPage, i, fontNameBuf, 255, ref fontFlags);
                if (fnLen > 1 && fnLen < 256)
                    fontName = Marshal.PtrToStringUTF8(fontNameBuf)?.Trim();

                bool explicitlyBoldName = fontName is not null && (
                    fontName.Contains("Bold", StringComparison.OrdinalIgnoreCase) ||
                    fontName.Contains("Black", StringComparison.OrdinalIgnoreCase) ||
                    fontName.Contains("Heavy", StringComparison.OrdinalIgnoreCase) ||
                    fontName.Contains("Demi", StringComparison.OrdinalIgnoreCase) ||
                    fontName.Contains("SemiBd", StringComparison.OrdinalIgnoreCase));

                bool explicitlyRegularName = fontName is not null && (
                    fontName.Contains("Regular", StringComparison.OrdinalIgnoreCase) ||
                    fontName.Contains("Light", StringComparison.OrdinalIgnoreCase) ||
                    fontName.Contains("Book", StringComparison.OrdinalIgnoreCase) ||
                    fontName.Contains("Roman", StringComparison.OrdinalIgnoreCase) ||
                    fontName.Contains("Thin", StringComparison.OrdinalIgnoreCase));

                bool isBold = explicitlyBoldName || (!explicitlyRegularName && weight >= 600);

                bool isItalic = (fontFlags & 64) != 0 ||
                    (fontName is not null && (
                        fontName.Contains("Italic", StringComparison.OrdinalIgnoreCase) ||
                        fontName.Contains("Oblique", StringComparison.OrdinalIgnoreCase)));

                if (uc == 0x0002 || uc == 0x00AD || fpdf_text.FPDFTextIsHyphen(textPage, i) != 0)
                    uc = '-';
                string chStr = NormalizeSymbolFontChar(uc, fontName);
                bool isSymbolFont = IsSymbolOrMathFont(fontName);

                if (hasSpan)
                {
                    bool sameAngle = NormalizeAngleDiff(angle, curAngle) < 0.12;
                    bool sameStyle = ((isBold == curBold && isItalic == curItalic) || isSymbolFont) &&
                        Math.Abs(fs - curFontSize) <= Math.Max(0.8, curFontSize * 0.12);

                    bool contiguous;
                    if (Math.Abs(curAngle) <= 0.08)
                    {
                        // Decomposed OpenType ligature glyphs (e.g., Th, ff, fi, fl, ffi) emit multiple Unicode
                        // characters that share the exact same glyph origin and bounding box in PDFium.
                        double charLeft = Math.Min(cl, cr);
                        double charRight = Math.Max(cl, cr);
                        bool isSameGlyphLigature =
                            Math.Abs(ox - lastOriginX) <= 0.75 &&
                            Math.Abs(oy - lastOriginY) <= 0.75 &&
                            Math.Abs(charLeft - lastCharLeft) <= 1.0 &&
                            Math.Abs(charRight - lastCharRight) <= 1.0;

                        if (isSameGlyphLigature)
                        {
                            contiguous = true;
                            pendingSpace = false;
                        }
                        else
                        {
                            double yTol = Math.Max(3.0, curFontSize * 0.48);
                            bool sameBaseline = Math.Abs(oy - lastOriginY) <= yTol;
                            double dx = cl - lastCharRight;
                            double maxGap = Math.Max(curFontSize * 0.95, 6.5);
                            contiguous = sameBaseline && dx >= -curFontSize * 0.5 && dx <= maxGap;
                            if (contiguous && !pendingSpace && dx > Math.Max(curFontSize * 0.45, 3.2))
                                pendingSpace = true;
                        }
                    }
                    else
                    {
                        double stepX = ox - lastOriginX;
                        double stepY = oy - lastOriginY;
                        double dist = Math.Sqrt(stepX * stepX + stepY * stepY);
                        double proj = stepX * Math.Cos(curAngle) + stepY * Math.Sin(curAngle);
                        double perp = Math.Abs(-stepX * Math.Sin(curAngle) + stepY * Math.Cos(curAngle));
                        contiguous = proj >= -curFontSize * 0.35 && dist <= curFontSize * 2.2 && perp <= curFontSize * 0.75;
                    }

                    if (!sameAngle || !sameStyle || !contiguous)
                        FlushSpan();
                }

                if (!hasSpan)
                {
                    hasSpan = true;
                    pendingSpace = false;
                    pdfMinX = Math.Min(cl, cr);
                    pdfMaxX = Math.Max(cl, cr);
                    pdfMinY = Math.Min(cb, ct);
                    pdfMaxY = Math.Max(cb, ct);
                    firstOriginX = ox;
                    firstOriginY = oy;
                    lastOriginX = ox;
                    lastOriginY = oy;
                    lastCharLeft = Math.Min(cl, cr);
                    lastCharRight = Math.Max(cl, cr);
                    curFontSize = fs;
                    curAngle = angle;
                    curFontName = fontName;
                    curBold = isBold;
                    curItalic = isItalic;
                    sb.Append(chStr);
                }
                else
                {
                    if (pendingSpace)
                    {
                        sb.Append(' ');
                        pendingSpace = false;
                    }
                    sb.Append(chStr);
                    pdfMinX = Math.Min(pdfMinX, Math.Min(cl, cr));
                    pdfMaxX = Math.Max(pdfMaxX, Math.Max(cl, cr));
                    pdfMinY = Math.Min(pdfMinY, Math.Min(cb, ct));
                    pdfMaxY = Math.Max(pdfMaxY, Math.Max(cb, ct));
                    lastOriginX = ox;
                    lastOriginY = oy;
                    lastCharLeft = Math.Min(cl, cr);
                    lastCharRight = Math.Max(cl, cr);
                }
            }

            FlushSpan();
            return spans;
        }
        finally
        {
            Marshal.FreeHGlobal(fontNameBuf);
            fpdf_text.FPDFTextClosePage(textPage);
        }
    }

    private static bool IsSymbolOrMathFont(string? fontName)
    {
        if (string.IsNullOrWhiteSpace(fontName))
            return false;

        return fontName.Contains("Symbol", StringComparison.OrdinalIgnoreCase) ||
               fontName.Contains("Greek", StringComparison.OrdinalIgnoreCase) ||
               fontName.Contains("MathPi", StringComparison.OrdinalIgnoreCase) ||
               fontName.Contains("MathematicalPi", StringComparison.OrdinalIgnoreCase) ||
               fontName.Contains("ChemistryPi", StringComparison.OrdinalIgnoreCase) ||
               fontName.Contains("MTSY", StringComparison.OrdinalIgnoreCase) ||
               fontName.Contains("AdvMath", StringComparison.OrdinalIgnoreCase) ||
               fontName.Contains("AdvEls", StringComparison.OrdinalIgnoreCase) ||
               fontName.Contains("Universal", StringComparison.OrdinalIgnoreCase) ||
               fontName.Contains("AdvP4C4E", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsMathOperatorPiFont(string? fontName)
    {
        if (string.IsNullOrWhiteSpace(fontName))
            return false;

        return fontName.Contains("MathPi", StringComparison.OrdinalIgnoreCase) ||
               fontName.Contains("MathematicalPi", StringComparison.OrdinalIgnoreCase) ||
               fontName.Contains("MTSY", StringComparison.OrdinalIgnoreCase) ||
               fontName.Contains("AdvMath", StringComparison.OrdinalIgnoreCase) ||
               fontName.Contains("AdvEls", StringComparison.OrdinalIgnoreCase) ||
               fontName.Contains("Universal", StringComparison.OrdinalIgnoreCase) ||
               fontName.Contains("AdvP4C4E", StringComparison.OrdinalIgnoreCase);
    }

    internal static string NormalizeSymbolFontChar(uint uc, string? fontName)
    {
        if (fontName is not null && fontName.Contains("ChemistryPi", StringComparison.OrdinalIgnoreCase))
        {
            return uc switch
            {
                'n' => "→",
                'm' => "←",
                'o' => "⇌",
                _ => uc <= 0xFFFF ? ((char)uc).ToString() : char.ConvertFromUtf32((int)uc)
            };
        }

        if (uc is >= 0xF020 and <= 0xF0FF)
        {
            uint low = uc & 0xFF;
            string? puaMapped = MapSymbolByte(low, includeMathPiOperators: false);
            if (puaMapped is not null)
                return puaMapped;
        }

        if (IsSymbolOrMathFont(fontName) && uc <= 0xFF)
        {
            string? mapped = MapSymbolByte(uc, includeMathPiOperators: IsMathOperatorPiFont(fontName));
            if (mapped is not null)
                return mapped;
        }

        return uc <= 0xFFFF ? ((char)uc).ToString() : char.ConvertFromUtf32((int)uc);
    }

    private static string? MapSymbolByte(uint code, bool includeMathPiOperators)
    {
        if (includeMathPiOperators)
        {
            switch (code)
            {
                case '1': return "+";
                case '2': return "−";
                case '3': return "=";
                case '4': return "×";
                case '6': return "±";
            }
        }

        return code switch
        {
            'a' => "α",
            'b' => "β",
            'g' => "γ",
            'd' => "δ",
            'e' => "ε",
            'z' => "ζ",
            'h' => "η",
            'q' => "θ",
            'i' => "ι",
            'k' => "κ",
            'l' => "λ",
            'm' => "μ",
            'n' => "ν",
            'x' => "ξ",
            'p' => "π",
            'r' => "ρ",
            's' => "σ",
            't' => "τ",
            'u' => "υ",
            'f' => "φ",
            'c' => "χ",
            'y' => "ψ",
            'w' => "ω",
            'A' => "Α",
            'B' => "Β",
            'G' => "Γ",
            'D' => "Δ",
            'E' => "Ε",
            'Q' => "Θ",
            'L' => "Λ",
            'P' => "Π",
            'S' => "Σ",
            'F' => "Φ",
            'Y' => "Ψ",
            'W' => "Ω",
            0x2B => "+",
            0x2D => "−",
            0xA3 => "≤",
            0xAB => "↔",
            0xAC => "←",
            0xAE => "→",
            0xB0 => "°",
            0xB1 => "±",
            0xB3 => "≥",
            0xB4 => "×",
            0xB7 => "•",
            0xB9 => "≠",
            _ => null
        };
    }
}
