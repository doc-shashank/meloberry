using Meloberry.Domain.Common;

namespace Meloberry.Application.UseCases.Common;

internal static class JsonInputLoader
{
    public static async Task<Result<string>> ReadInlineOrFileAsync(
        string jsonOrPath,
        CancellationToken cancellationToken = default,
        string missingFileErrorCode = "Json.FileNotFound")
    {
        var trimmed = (jsonOrPath ?? string.Empty).TrimStart('\uFEFF').Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return new Error("Json.EmptyInput", "JSON input cannot be empty.", ErrorType.Validation);

        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
            return trimmed;

        if (!File.Exists(trimmed))
            return new Error(missingFileErrorCode, $"File '{trimmed}' was not found.", ErrorType.NotFound);

        var text = await File.ReadAllTextAsync(trimmed, cancellationToken);
        return text.TrimStart('\uFEFF').Trim();
    }
}
