using System.Collections.Concurrent;
using System.Text;

namespace Meloberry.Infrastructure.WebApp;

internal static class WebAppRuntimeAssetLoader
{
    private const string ResourcePrefix = "Meloberry.Infrastructure.WebApp.RuntimeAssets.";
    private static readonly ConcurrentDictionary<string, string> Cache = new(StringComparer.Ordinal);

    public static string Load(string category, string fileName)
    {
        var resourceName = $"{ResourcePrefix}{category}.{fileName}";
        return Cache.GetOrAdd(resourceName, static name =>
        {
            using var stream = typeof(WebAppRuntimeAssetLoader).Assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException($"Embedded WebApp runtime asset '{name}' was not found.");
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var text = reader.ReadToEnd();
            if (text.EndsWith("\r\n", StringComparison.Ordinal))
                return text[..^2];
            if (text.EndsWith('\n'))
                return text[..^1];
            return text;
        });
    }
}
