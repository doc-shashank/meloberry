using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Drafting.Presets;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.Kernel;

namespace Meloberry.Infrastructure.Drafting;

public sealed class JsonPresetRepository(MeloberryStorageOptions options) : IPresetRepository
{
    private static readonly JsonSerializerOptions JsonOptions = MeloberryJsonOptions.StrictCamelCase;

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

                var wf = readRes.Value.WorkflowPreset with { IsBuiltIn = false };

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
        var targetId = presetId.Trim();

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!Directory.Exists(PresetsDirectory))
                return null;

            // Fast-path: check deterministic sanitized filename first before scanning directory
            var candidatePath = GetDefaultFilePath(targetId);
            if (File.Exists(candidatePath))
            {
                var fastRead = await ReadPresetFileCoreAsync(candidatePath, cancellationToken);
                if (fastRead.IsSuccess &&
                    fastRead.Value.Scope == PresetFileScope.Workflow &&
                    fastRead.Value.WorkflowPreset is { } fastWf &&
                    string.Equals(fastWf.Id, targetId, StringComparison.OrdinalIgnoreCase))
                {
                    return fastWf with { IsBuiltIn = false };
                }
            }

            // Fallback scan for manually renamed preset files
            var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            foreach (var file in Directory.EnumerateFiles(PresetsDirectory, "*.mbypreset", SearchOption.TopDirectoryOnly)
                         .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                if (string.Equals(Path.GetFullPath(file), candidatePath, cmp))
                    continue;

                var readRes = await ReadPresetFileCoreAsync(file, cancellationToken);
                if (readRes.IsSuccess &&
                    readRes.Value.Scope == PresetFileScope.Workflow &&
                    readRes.Value.WorkflowPreset is { } wf &&
                    string.Equals(wf.Id, targetId, StringComparison.OrdinalIgnoreCase))
                {
                    return wf with { IsBuiltIn = false };
                }
            }

            return null;
        }
        finally
        {
            _gate.Release();
        }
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
                : GetDefaultFilePath(cleanPreset.Id);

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
                FormatVersion: 0,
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
            var candidatePath = GetDefaultFilePath(targetId);

            // Fast-path: check deterministic sanitized filename first
            if (File.Exists(candidatePath))
            {
                var fastRead = await ReadPresetFileCoreAsync(candidatePath, cancellationToken);
                if (fastRead.IsSuccess &&
                    fastRead.Value.Scope == PresetFileScope.Workflow &&
                    fastRead.Value.WorkflowPreset is not null &&
                    string.Equals(fastRead.Value.WorkflowPreset.Id, targetId, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(candidatePath);
                    deletedAny = true;
                }
            }

            // Fallback scan only if fast-path didn't find/delete it
            if (!deletedAny)
            {
                var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                foreach (var file in Directory.EnumerateFiles(PresetsDirectory, "*.mbypreset", SearchOption.TopDirectoryOnly).ToArray())
                {
                    if (string.Equals(Path.GetFullPath(file), candidatePath, cmp))
                        continue;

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

    private string GetDefaultFilePath(string presetId) =>
        Path.GetFullPath(Path.Combine(PresetsDirectory, $"{SanitizeFileName(presetId)}.mbypreset"));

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

            if (parsed.FormatVersion != 0)
                return PresetErrors.InvalidFile($"Unsupported formatVersion '{parsed.FormatVersion}'. Expected 0.");

            if (parsed.Scope == PresetFileScope.Workflow)
            {
                if (parsed.WorkflowPreset is null)
                    return PresetErrors.InvalidFile("Workflow preset file is missing 'workflowPreset'.");
                if (string.IsNullOrWhiteSpace(parsed.WorkflowPreset.Name))
                    return PresetErrors.InvalidFile("Workflow preset is missing required 'workflowPreset.name'.");
            }
            else if (parsed.Scope == PresetFileScope.Component)
            {
                if (string.IsNullOrWhiteSpace(parsed.Name))
                    return PresetErrors.InvalidFile("Component preset file is missing required 'name'.");
                if (parsed.ComponentPreset is null)
                    return PresetErrors.InvalidFile("Component preset file is missing 'componentPreset'.");
            }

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

    private static Task WriteAtomicAsync(string targetPath, MbyPresetFile model, CancellationToken cancellationToken) =>
        AtomicFileWriter.WriteUtf8Async(targetPath, JsonSerializer.Serialize(model, JsonOptions), cancellationToken);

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
