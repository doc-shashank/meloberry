using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Meloberry.Application.Abstractions;
using Meloberry.Domain.Common;
using Meloberry.Domain.Presets;

namespace Meloberry.Infrastructure.Persistence;

public sealed class JsonPresetRepository(MeloberryStorageOptions options) : IPresetRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private readonly SemaphoreSlim _gate = new(1, 1);

    public string PresetsDirectory => Path.Combine(options.AppDataDirectory, "presets");

    public async Task<IReadOnlyList<WorkflowPreset>> ListCustomPresetsAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var results = new List<WorkflowPreset>();
            if (!Directory.Exists(PresetsDirectory))
                return results;

            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.EnumerateFiles(PresetsDirectory, "*.mbypreset", SearchOption.TopDirectoryOnly)
                         .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var readRes = await ReadPresetFileCoreAsync(file, cancellationToken);
                if (!readRes.IsSuccess || readRes.Value.Scope != PresetFileScope.Workflow || readRes.Value.WorkflowPreset is null)
                    continue;

                var wf = readRes.Value.WorkflowPreset with
                {
                    Name = string.IsNullOrWhiteSpace(readRes.Value.WorkflowPreset.Name) ? readRes.Value.Name : readRes.Value.WorkflowPreset.Name,
                    Description = string.IsNullOrWhiteSpace(readRes.Value.WorkflowPreset.Description)
                        ? (readRes.Value.Description ?? string.Empty)
                        : readRes.Value.WorkflowPreset.Description,
                    IsBuiltIn = false
                };

                if (!string.IsNullOrWhiteSpace(wf.Id) && seenIds.Add(wf.Id))
                    results.Add(wf);
            }

            return results;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<WorkflowPreset?> FindCustomByIdAsync(string presetId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(presetId)) return null;
        var all = await ListCustomPresetsAsync(cancellationToken);
        return all.FirstOrDefault(p => string.Equals(p.Id, presetId.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public async Task<WorkflowPreset> SaveCustomPresetAsync(
        WorkflowPreset preset,
        string? explicitTargetFilePath = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preset);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            Directory.CreateDirectory(PresetsDirectory);

            var cleanPreset = preset with { IsBuiltIn = false };
            var targetPath = !string.IsNullOrWhiteSpace(explicitTargetFilePath)
                ? Path.GetFullPath(explicitTargetFilePath.Trim())
                : Path.Combine(PresetsDirectory, $"{SanitizeFileName(cleanPreset.Id)}.mbypreset");

            // Remove any existing library file with the same preset ID (prevents duplicates on rename or explicit-path save)
            if (Directory.Exists(PresetsDirectory))
            {
                var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                foreach (var existingFile in Directory.EnumerateFiles(PresetsDirectory, "*.mbypreset", SearchOption.TopDirectoryOnly).ToArray())
                {
                    if (string.Equals(Path.GetFullPath(existingFile), targetPath, cmp))
                        continue;

                    var readRes = await ReadPresetFileCoreAsync(existingFile, cancellationToken);
                    if (readRes.IsSuccess &&
                        readRes.Value.Scope == PresetFileScope.Workflow &&
                        readRes.Value.WorkflowPreset is not null &&
                        string.Equals(readRes.Value.WorkflowPreset.Id, cleanPreset.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(existingFile); } catch { }
                    }
                }
            }

            var fileModel = new MbyPresetFile(
                FormatVersion: 1,
                Scope: PresetFileScope.Workflow,
                Name: cleanPreset.Name,
                Description: string.IsNullOrWhiteSpace(cleanPreset.Description) ? null : cleanPreset.Description,
                WorkflowPreset: cleanPreset,
                ComponentPreset: null);

            await WriteAtomicAsync(targetPath, fileModel, cancellationToken);
            return cleanPreset;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> DeleteCustomPresetAsync(string presetId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(presetId)) return false;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!Directory.Exists(PresetsDirectory))
                return false;

            bool deletedAny = false;
            var targetId = presetId.Trim();
            foreach (var file in Directory.EnumerateFiles(PresetsDirectory, "*.mbypreset", SearchOption.TopDirectoryOnly).ToArray())
            {
                var readRes = await ReadPresetFileCoreAsync(file, cancellationToken);
                if (readRes.IsSuccess &&
                    readRes.Value.Scope == PresetFileScope.Workflow &&
                    readRes.Value.WorkflowPreset is not null &&
                    string.Equals(readRes.Value.WorkflowPreset.Id, targetId, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(file);
                    deletedAny = true;
                }
            }

            return deletedAny;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task WritePresetFileAsync(string filePath, MbyPresetFile presetFile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(presetFile);
        await WriteAtomicAsync(Path.GetFullPath(filePath.Trim()), presetFile, cancellationToken);
    }

    public Task<Result<MbyPresetFile>> ReadPresetFileAsync(string filePath, CancellationToken cancellationToken = default) =>
        ReadPresetFileCoreAsync(filePath, cancellationToken);

    private static async Task<Result<MbyPresetFile>> ReadPresetFileCoreAsync(string filePath, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return PresetErrors.NotFound(filePath ?? string.Empty);

        try
        {
            var raw = (await File.ReadAllTextAsync(filePath, cancellationToken)).TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(raw))
                return PresetErrors.InvalidFile("File is empty.");

            var parsed = JsonSerializer.Deserialize<MbyPresetFile>(raw, JsonOptions);
            if (parsed is null)
                return PresetErrors.InvalidFile("Could not parse '.mbypreset' payload.");

            if (parsed.FormatVersion != 1)
                return PresetErrors.InvalidFile($"Unsupported formatVersion '{parsed.FormatVersion}'. Expected 1.");

            if (string.IsNullOrWhiteSpace(parsed.Name))
                return PresetErrors.InvalidFile("Missing required 'name' field.");

            if (parsed.Scope == PresetFileScope.Workflow && parsed.WorkflowPreset is null)
                return PresetErrors.InvalidFile("Workflow preset file is missing 'workflowPreset'.");

            if (parsed.Scope == PresetFileScope.Component && parsed.ComponentPreset is null)
                return PresetErrors.InvalidFile("Component preset file is missing 'componentPreset'.");

            return parsed;
        }
        catch (JsonException ex)
        {
            return PresetErrors.InvalidFile(ex.Message);
        }
        catch (IOException ex)
        {
            return new Error("Preset.IoError", $"Failed to read preset file '{filePath}': {ex.Message}", ErrorType.Failure);
        }
    }

    private static async Task WriteAtomicAsync(string targetPath, MbyPresetFile model, CancellationToken cancellationToken)
    {
        var parentDir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
            Directory.CreateDirectory(parentDir);

        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        var json = JsonSerializer.Serialize(model, JsonOptions);

        await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
        await using (var writer = new StreamWriter(fs, new UTF8Encoding(false)))
        {
            await writer.WriteAsync(json);
            await writer.FlushAsync(cancellationToken);
            await fs.FlushAsync(cancellationToken);
        }

        File.Move(tempPath, targetPath, overwrite: true);
    }

    private static string SanitizeFileName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "preset";

        var trimmed = raw.Trim();
        var chars = trimmed.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_').ToArray();
        var collapsed = new string(chars);
        while (collapsed.Contains("__", StringComparison.Ordinal))
            collapsed = collapsed.Replace("__", "_", StringComparison.Ordinal);
        collapsed = collapsed.Trim('_', '-');
        if (string.IsNullOrWhiteSpace(collapsed))
            return "preset";

        if (collapsed.Length <= 80)
            return collapsed;

        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(trimmed.ToLowerInvariant()));
        var hash8 = Convert.ToHexString(hashBytes)[..8].ToLowerInvariant();
        var prefix = collapsed[..64].TrimEnd('_', '-');
        return string.IsNullOrWhiteSpace(prefix) ? $"preset_{hash8}" : $"{prefix}_{hash8}";
    }
}
