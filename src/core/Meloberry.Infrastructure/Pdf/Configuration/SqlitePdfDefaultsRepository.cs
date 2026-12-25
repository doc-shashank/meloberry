using System.Text.Json;
using Meloberry.Application.Pdf.Configuration;
using Meloberry.Domain.Pdf.Configuration;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Pdf;

namespace Meloberry.Infrastructure.Pdf.Configuration;

public sealed class SqlitePdfDefaultsRepository(PdfSettingsDatabase settingsDb) : IPdfDefaultsRepository
{
    public async Task<PdfExtractionDefaultsProfile> GetDefaultsAsync(CancellationToken cancellationToken = default)
    {
        await settingsDb.EnsureInitializedAsync(cancellationToken);
        await using var conn = settingsDb.OpenSettingsConnection();
        await conn.OpenAsync(cancellationToken);
        await PdfSettingsDatabase.ConfigurePragmasAsync(conn, cancellationToken, enableWal: false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT SettingsJson FROM DefaultSettings WHERE Id = 1 LIMIT 1;";
        var raw = await cmd.ExecuteScalarAsync(cancellationToken) as string;
        if (string.IsNullOrWhiteSpace(raw))
            return PdfExtractionDefaultsProfile.CreateDefault();

        try
        {
            var dto = JsonSerializer.Deserialize(raw, DefaultsSettingsJsonContext.Default.PdfDefaultsDto);
            if (dto is null)
                return PdfExtractionDefaultsProfile.CreateDefault();

            return PdfExtractionDefaultsProfile.Rehydrate(
                dto.Format, dto.Dpi, dto.Quality, dto.PaddingPx,
                dto.IncludeCaption, dto.IncludeMetadata, dto.EmitManifest, dto.TightBounds, dto.ExtractContour,
                dto.MaskStyle, dto.MaskColorHex, dto.MaskMode, dto.PreferPolygonMasks,
                dto.DefaultProvider, dto.AutoInstallRuntime, dto.OfflineByDefault,
                dto.TextFormat, dto.ExcludeHeadersFooters, dto.DeHyphenate, dto.NormalizeLigatures,
                dto.TightLabelMasks, dto.MaskPaddingPx, dto.EmitCoords, dto.TableFormat, dto.SplitPanels, dto.PreserveVectors);
        }
        catch
        {
            return PdfExtractionDefaultsProfile.CreateDefault();
        }
    }

    public async Task SaveDefaultsAsync(PdfExtractionDefaultsProfile profile, CancellationToken cancellationToken = default)
    {
        await settingsDb.EnsureInitializedAsync(cancellationToken);
        await using var conn = settingsDb.OpenSettingsConnection();
        await conn.OpenAsync(cancellationToken);
        await PdfSettingsDatabase.ConfigurePragmasAsync(conn, cancellationToken, enableWal: true);
        var dto = PdfDefaultsDto.FromDomain(profile);
        string json = JsonSerializer.Serialize(dto, DefaultsSettingsJsonContext.Default.PdfDefaultsDto);
        const string sql =
            """
            INSERT INTO DefaultSettings (Id, SettingsJson, UpdatedAtUtc)
            VALUES (1, $json, $ts)
            ON CONFLICT(Id) DO UPDATE SET SettingsJson = excluded.SettingsJson, UpdatedAtUtc = excluded.UpdatedAtUtc;
            """;
        await PdfSettingsDatabase.ExecuteNonQueryAsync(conn, null, sql, cancellationToken,
            ("$json", json),
            ("$ts", TimeProvider.System.GetUtcNow().ToString("O")));
    }

    public async Task<PdfExtractionDefaultsProfile> ResetDefaultsAsync(CancellationToken cancellationToken = default)
    {
        var defaults = PdfExtractionDefaultsProfile.CreateDefault();
        await SaveDefaultsAsync(defaults, cancellationToken);
        return defaults;
    }
}
