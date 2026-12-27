using Meloberry.Application.Kernel;
using Meloberry.Domain.Kernel;
using Microsoft.Data.Sqlite;

namespace Meloberry.Infrastructure.Kernel;

public interface IAppSettingsSchemaContributor
{
    Task EnsureSchemaAsync(SqliteConnection conn, CancellationToken cancellationToken = default);
}

public sealed class SqliteAppSettingsStore(
    MeloberryStorageOptions options,
    IEnumerable<IAppSettingsSchemaContributor>? schemaContributors = null,
    IKernelDiagnostics? diagnostics = null)
{
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly IReadOnlyList<IAppSettingsSchemaContributor> _contributors =
        schemaContributors?.ToArray() ?? [];
    private volatile bool _initialized;

    public async Task EnsureInitializedAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized && File.Exists(options.AppSettingsDbPath))
            return;

        await _initLock.WaitAsync(cancellationToken);
        try
        {
            if (_initialized && File.Exists(options.AppSettingsDbPath))
                return;

            Directory.CreateDirectory(options.AppDataDirectory);
            await using var conn = OpenAppConnection();
            await conn.OpenAsync(cancellationToken);
            await ConfigureBusyTimeoutAsync(conn, cancellationToken);

            foreach (var contributor in _contributors)
            {
                await contributor.EnsureSchemaAsync(conn, cancellationToken);
            }

            _initialized = true;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 11 or 26)
        {
            diagnostics?.Record(
                KernelDiagnosticSeverity.Error,
                nameof(SqliteAppSettingsStore),
                $"App settings database at '{options.AppSettingsDbPath}' is corrupted or not a valid SQLite database.",
                ex);
            throw new StorageCorruptionException(options.AppSettingsDbPath, $"Database '{options.AppSettingsDbPath}' is corrupted or not a valid SQLite database: {ex.Message}", ex);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            diagnostics?.Record(
                KernelDiagnosticSeverity.Error,
                nameof(SqliteAppSettingsStore),
                $"Failed to initialize app settings database at '{options.AppSettingsDbPath}'.",
                ex);
            throw;
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task<SqliteConnection> OpenConfiguredAppConnectionAsync(CancellationToken ct = default)
    {
        var conn = OpenAppConnection();
        try
        {
            await conn.OpenAsync(ct);
            await ConfigureBusyTimeoutAsync(conn, ct);
            return conn;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 11 or 26)
        {
            await conn.DisposeAsync();
            throw new StorageCorruptionException(options.AppSettingsDbPath, $"Database '{options.AppSettingsDbPath}' is corrupted or not a valid SQLite database: {ex.Message}", ex);
        }
        catch
        {
            await conn.DisposeAsync();
            throw;
        }
    }

    public SqliteConnection OpenAppConnection() => new($"Data Source={options.AppSettingsDbPath};Pooling=False");

    private static async Task ConfigureBusyTimeoutAsync(SqliteConnection conn, CancellationToken ct)
    {
        await using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 5000;";
        await pragma.ExecuteNonQueryAsync(ct);
    }
}
