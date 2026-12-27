using System.Text.Json;
using Meloberry.Application.Pdf.Models;
using Meloberry.Domain.Pdf.Models;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Pdf;

namespace Meloberry.Infrastructure.Pdf.Models;

public sealed class SqliteModelSettingsRepository(
    SqliteAppSettingsStore appSettings,
    IOnnxModelInspector modelInspector) : IModelSettingsRepository
{
    public async Task<OnnxModelProfile> GetActiveModelProfileAsync(CancellationToken cancellationToken = default)
    {
        await appSettings.EnsureInitializedAsync(cancellationToken);

        await using var conn = await appSettings.OpenConfiguredAppConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            SELECT ModelName, ModelPath, IsBuiltIn, ConfidenceThreshold, IouThreshold,
                   InputWidth, InputHeight, OpsetVersion, IrVersion, SupportedClassesJson, CatalogModelId
            FROM PdfModelConfig WHERE Id = 1 LIMIT 1;
            """;

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            return await modelInspector.GetBuiltInDefaultProfileAsync(cancellationToken);

        bool isBuiltIn = reader.GetInt32(2) != 0;
        string modelName = reader.GetString(0);
        string modelPath = isBuiltIn ? string.Empty : reader.GetString(1);
        var classes = reader.IsDBNull(9)
            ? ["figure", "diagram", "chart"]
            : JsonSerializer.Deserialize(reader.GetString(9), KernelJsonContext.Default.ListString)
                ?? ["figure", "diagram", "chart"];
        string? catalogModelId = reader.IsDBNull(10) ? null : reader.GetString(10);

        return OnnxModelProfile.Rehydrate(
            modelName, modelPath, isBuiltIn, reader.GetDouble(3), reader.GetDouble(4),
            reader.GetInt32(5), reader.GetInt32(6), reader.GetInt32(7), reader.GetInt64(8), classes, catalogModelId);
    }

    public async Task SaveModelProfileAsync(OnnxModelProfile profile, CancellationToken cancellationToken = default)
    {
        await appSettings.EnsureInitializedAsync(cancellationToken);

        await using var conn = await appSettings.OpenConfiguredAppConnectionAsync(cancellationToken);
        const string sql =
            """
            INSERT INTO PdfModelConfig (
                Id, ModelName, ModelPath, IsBuiltIn, ConfidenceThreshold, IouThreshold,
                InputWidth, InputHeight, OpsetVersion, IrVersion, SupportedClassesJson, CatalogModelId, UpdatedAtUtc
            )
            VALUES (1, $name, $path, $builtIn, $conf, $iou, $w, $h, $opset, $ir, $classes, $catalogId, $ts)
            ON CONFLICT(Id) DO UPDATE SET
                ModelName = excluded.ModelName, ModelPath = excluded.ModelPath, IsBuiltIn = excluded.IsBuiltIn,
                ConfidenceThreshold = excluded.ConfidenceThreshold, IouThreshold = excluded.IouThreshold,
                InputWidth = excluded.InputWidth, InputHeight = excluded.InputHeight,
                OpsetVersion = excluded.OpsetVersion, IrVersion = excluded.IrVersion,
                SupportedClassesJson = excluded.SupportedClassesJson, CatalogModelId = excluded.CatalogModelId, UpdatedAtUtc = excluded.UpdatedAtUtc;
            """;

        await PdfSettingsDatabase.ExecuteNonQueryAsync(conn, null, sql, cancellationToken,
            ("$name", profile.ModelName),
            ("$path", profile.ModelPath),
            ("$builtIn", profile.IsBuiltIn ? 1 : 0),
            ("$conf", profile.ConfidenceThreshold),
            ("$iou", profile.IouThreshold),
            ("$w", profile.InputWidth),
            ("$h", profile.InputHeight),
            ("$opset", profile.OpsetVersion),
            ("$ir", profile.IrVersion),
            ("$classes", JsonSerializer.Serialize(profile.SupportedClasses.ToList(), KernelJsonContext.Default.ListString)),
            ("$catalogId", profile.CatalogModelId),
            ("$ts", TimeProvider.System.GetUtcNow().ToString("O")));
    }

    public async Task<OnnxModelProfile> ResetModelProfileAsync(CancellationToken cancellationToken = default)
    {
        var builtIn = await modelInspector.GetBuiltInDefaultProfileAsync(cancellationToken);
        await SaveModelProfileAsync(builtIn, cancellationToken);
        return builtIn;
    }
}
