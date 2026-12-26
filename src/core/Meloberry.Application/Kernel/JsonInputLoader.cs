using System.Text.Json;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Kernel;

internal static class JsonInputLoader
{
    public static async Task<Result<string>> ReadInlineOrFileAsync(
        string jsonOrPath,
        CancellationToken cancellationToken = default,
        string missingFileErrorCode = "File.NotFound",
        IWorkingDirectoryProvider? workingDirectoryProvider = null)
    {
        var trimmed = (jsonOrPath ?? string.Empty).TrimStart('\uFEFF').Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return new Error("Json.EmptyInput", "JSON input cannot be empty.", ErrorType.Validation);

        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
            return trimmed;

        string resolvedPath;
        if (workingDirectoryProvider is not null)
        {
            if (workingDirectoryProvider.DirectoryExists(trimmed))
                return new Error("Cli.InvalidPath", $"Expected a file path, but '{trimmed}' is a directory.", ErrorType.Validation);
            if (!workingDirectoryProvider.FileExists(trimmed))
                return new Error(missingFileErrorCode, $"File '{trimmed}' was not found.", ErrorType.NotFound);
            resolvedPath = workingDirectoryProvider.ResolvePath(trimmed);
        }
        else
        {
            resolvedPath = trimmed;
            if (Directory.Exists(resolvedPath))
                return new Error("Cli.InvalidPath", $"Expected a file path, but '{trimmed}' is a directory.", ErrorType.Validation);
        }

        if (!File.Exists(resolvedPath))
            return new Error(missingFileErrorCode, $"File '{trimmed}' was not found.", ErrorType.NotFound);

        var text = await File.ReadAllTextAsync(resolvedPath, cancellationToken);
        return text.TrimStart('\uFEFF').Trim();
    }

    public static async Task<Result<string>> ReadInlineOrWorkspaceFileAsync(
        IWorkingDirectoryProvider workingDirectoryProvider,
        string? inlineJson,
        string? inputFilePath,
        string entityLabel,
        string missingInputErrorCode,
        string missingInputMessage,
        CancellationToken cancellationToken = default)
    {
        if (inlineJson is not null)
            return inlineJson.TrimStart('\uFEFF');

        if (!string.IsNullOrWhiteSpace(inputFilePath))
        {
            var path = inputFilePath.Trim();
            if (workingDirectoryProvider.DirectoryExists(path))
                return new Error("Cli.InvalidPath", $"Expected a file path, but '{path}' is a directory.", ErrorType.Validation);
            if (!workingDirectoryProvider.FileExists(path))
                return new Error("File.NotFound", $"{entityLabel} file '{path}' was not found.", ErrorType.NotFound);

            var resolvedPath = workingDirectoryProvider.ResolvePath(path);
            return (await File.ReadAllTextAsync(resolvedPath, cancellationToken)).TrimStart('\uFEFF');
        }

        return new Error(missingInputErrorCode, missingInputMessage, ErrorType.Validation);
    }

    public static Result<T> Deserialize<T>(
        string rawJson,
        JsonSerializerOptions options,
        string entityLabel,
        string emptyErrorCode = "Json.ParseError",
        string nullErrorCode = "Json.ParseError")
    {
        if (string.IsNullOrWhiteSpace(rawJson))
            return new Error(emptyErrorCode, $"{entityLabel} JSON payload cannot be empty.", ErrorType.Validation);

        try
        {
            var parsed = JsonSerializer.Deserialize<T>(rawJson, options);
            if (parsed is null)
                return new Error(nullErrorCode, $"{entityLabel} JSON payload cannot be null.", ErrorType.Validation);
            return parsed;
        }
        catch (JsonException ex)
        {
            return new Error("Json.ParseError", $"Invalid {entityLabel.ToLowerInvariant()} JSON: {ex.Message}", ErrorType.Validation, Path: ex.Path);
        }
    }
}
