using Meloberry.Domain.Pdf.Configuration;

namespace Meloberry.Application.Pdf.Configuration;

public interface IPdfDefaultsRepository
{
    Task<PdfExtractionDefaultsProfile> GetDefaultsAsync(CancellationToken cancellationToken = default);
    Task SaveDefaultsAsync(PdfExtractionDefaultsProfile profile, CancellationToken cancellationToken = default);
    Task<PdfExtractionDefaultsProfile> ResetDefaultsAsync(CancellationToken cancellationToken = default);
}
