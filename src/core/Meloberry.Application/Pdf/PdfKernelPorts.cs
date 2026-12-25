namespace Meloberry.Application.Pdf;

public sealed record RenderedRgbBitmap(int Width, int Height, int Dpi, byte[] RgbPixels, string RenderEngine);

public interface IPdfWorkspaceFileSystem
{
    void EnsureDirectoryExists(string directoryPath);
    void TryDeleteDirectoryRecursive(string directoryPath);
    void TryRollbackMovedProjectPdf(string sourcePdfPath, string movedPdfPath, string projectDirectory, bool projectDirExisted);
    Task WriteTextFileAsync(string outputPath, string content, CancellationToken cancellationToken = default);
}
