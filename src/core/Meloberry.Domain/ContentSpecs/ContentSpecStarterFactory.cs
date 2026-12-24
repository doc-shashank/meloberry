using System.Text.Json.Nodes;

namespace Meloberry.Domain.ContentSpecs;

public static class ContentSpecStarterFactory
{
    public static JsonObject BuildPlaceholderData(
        string topic,
        string? subtype,
        string specId,
        ref bool requiresPlaceholderImage)
    {
        var t = (topic ?? string.Empty).Trim().ToLowerInvariant();
        string[] tokens = string.IsNullOrWhiteSpace(subtype)
            ? []
            : subtype.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return DomainContentSpecRegistry.TryGetByTopic(t, out var descriptor)
            ? descriptor.BuildPlaceholderData(specId, tokens, ref requiresPlaceholderImage)
            : new JsonObject { ["text"] = "Placeholder content." };
    }
}
