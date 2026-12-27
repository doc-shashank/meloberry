using System.Net;
using System.Text;
using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.Layouts;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.Kernel;
using Microsoft.Extensions.DependencyInjection;

namespace Meloberry.Infrastructure.Layouts;

internal static class LayoutEditorHttpRouter
{
    private const int MaxLayoutRequestBodyBytes = 64 * 1024;

    public static Result<LayoutTargetResolution> ResolveTarget(string rawTarget)
    {
        if (!TryResolveComponentTarget(rawTarget, out var initialComponent, out var defaultProfile))
        {
            return new Error(
                "Layout.InvalidTargetType",
                $"Invalid target '{rawTarget}'. Use one of the 18 content specs ('text', 'image', 'callout', 'table', 'diagram-explore', 'reveal', 'link', 'mcq', 'flashcard', 'fill-blank', 'assertion-reason', 'spot-error', 'diff', 'mechanism', 'relabel', 'classify', 'match', 'numeric') or base profiles ('article', 'mcq', 'flashcard', 'case-study').",
                ErrorType.Validation);
        }

        return new LayoutTargetResolution(initialComponent, defaultProfile);
    }

    public static async Task<bool> HandleRequestAsync(
        HttpListenerContext ctx,
        string initialComponent,
        HostMetadata toolMeta,
        string csrfToken,
        IServiceScopeFactory scopeFactory,
        ILayoutEditorPageBuilder layoutEditorPageBuilder,
        CancellationToken cancellationToken)
    {
        var path = ctx.Request.Url?.AbsolutePath ?? "/";
        var method = ctx.Request.HttpMethod;

        if (string.Equals(path, "/", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(path, "/index.html", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase))
            {
                await LocalHttpServerLoop.WriteMethodNotAllowedAsync(ctx.Response, "GET", isApi: false, cancellationToken);
                return false;
            }

            ctx.Response.AddHeader("Cache-Control", "no-store");
            var html = layoutEditorPageBuilder.BuildHtml(initialComponent, toolMeta, csrfToken);
            await LocalHttpServerLoop.TryWriteBytesAsync(ctx.Response, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(html), cancellationToken);
            return false;
        }

        if (string.Equals(path, "/favicon.ico", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase))
            {
                await LocalHttpServerLoop.WriteMethodNotAllowedAsync(ctx.Response, "GET, HEAD", isApi: false, cancellationToken);
                return false;
            }

            await LocalHttpServerLoop.TryWriteNoContentAsync(ctx.Response);
            return false;
        }

        if (string.Equals(path, "/api/layout", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase))
            {
                using var scope = scopeFactory.CreateScope();
                var handler = scope.ServiceProvider.GetRequiredService<GetLayoutBoundsHandler>();
                var res = await handler.HandleAsync(new GetLayoutBoundsQuery(null), cancellationToken);
                if (!res.IsSuccess)
                {
                    await LocalHttpServerLoop.TryWriteJsonAsync(ctx.Response, 400, res.Error, cancellationToken);
                    return false;
                }

                var grouped = res.Value.Properties
                    .GroupBy(p => p.TargetType, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

                await LocalHttpServerLoop.TryWriteJsonAsync(ctx.Response, 200, new { tool = toolMeta, initialComponent, profiles = grouped }, cancellationToken);
                return false;
            }

            if (string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
            {
                if (!LocalHttpServerLoop.IsValidCsrfToken(ctx.Request, csrfToken))
                {
                    await LocalHttpServerLoop.TryWriteJsonAsync(ctx.Response, 403, new { saved = false, errors = new[] { "Invalid or missing editor CSRF token." } }, cancellationToken);
                    return false;
                }

                await HandleLayoutSaveAsync(ctx, scopeFactory, cancellationToken);
                return false;
            }

            await LocalHttpServerLoop.WriteMethodNotAllowedAsync(ctx.Response, "GET, POST", isApi: true, cancellationToken);
            return false;
        }

        if (string.Equals(path, "/api/layout/reset", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
            {
                await LocalHttpServerLoop.WriteMethodNotAllowedAsync(ctx.Response, "POST", isApi: true, cancellationToken);
                return false;
            }

            if (!LocalHttpServerLoop.IsValidCsrfToken(ctx.Request, csrfToken))
            {
                await LocalHttpServerLoop.TryWriteJsonAsync(ctx.Response, 403, new { reset = false, errors = new[] { "Invalid or missing editor CSRF token." } }, cancellationToken);
                return false;
            }

            await HandleLayoutResetAsync(ctx, scopeFactory, cancellationToken);
            return false;
        }

        if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
        {
            await LocalHttpServerLoop.TryWriteJsonAsync(ctx.Response, 404, new { error = $"Endpoint '{path}' not found." }, cancellationToken);
            return false;
        }

        await LocalHttpServerLoop.TryWriteBytesAsync(ctx.Response, 404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not Found"), cancellationToken);
        return false;
    }

    private static async Task HandleLayoutSaveAsync(
        HttpListenerContext ctx,
        IServiceScopeFactory scopeFactory,
        CancellationToken cancellationToken)
    {
        var (tooLarge, body) = await LocalHttpServerLoop.ReadRequestBodyBoundedAsync(
            ctx.Request, MaxLayoutRequestBodyBytes, cancellationToken);
        if (tooLarge)
        {
            await LocalHttpServerLoop.TryWriteJsonAsync(ctx.Response, 413, new { saved = false, errors = new[] { "Request body exceeds 64 KB limit." } }, cancellationToken);
            return;
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            await LocalHttpServerLoop.TryWriteJsonAsync(ctx.Response, 400, new { saved = false, errors = new[] { "Request body must be a non-empty JSON object." } }, cancellationToken);
            return;
        }

        var errors = new List<string>();
        var parsedProfiles = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                errors.Add("Request body must be a JSON object.");
            }
            else if (!root.TryGetProperty("profiles", out var profilesEl) || profilesEl.ValueKind != JsonValueKind.Object)
            {
                errors.Add("Request body must contain a 'profiles' JSON object.");
            }
            else
            {
                foreach (var profileProp in profilesEl.EnumerateObject())
                {
                    if (profileProp.Value.ValueKind != JsonValueKind.Object)
                    {
                        errors.Add($"Profile '{profileProp.Name}' must be a JSON object.");
                        continue;
                    }

                    var propMap = ExtractScalarPropertyMap(profileProp.Name, profileProp.Value, errors);
                    if (propMap.Count == 0 && errors.Count == 0)
                        errors.Add($"Profile '{profileProp.Name}' must contain at least one property update.");
                    else
                        parsedProfiles[profileProp.Name] = propMap;
                }

                if (parsedProfiles.Count == 0 && errors.Count == 0)
                    errors.Add("Field 'profiles' must contain at least one profile update.");
            }
        }
        catch (JsonException ex)
        {
            errors.Add($"Invalid JSON payload: {ex.Message}");
        }

        if (errors.Count > 0)
        {
            await LocalHttpServerLoop.TryWriteJsonAsync(ctx.Response, 400, new { saved = false, errors }, cancellationToken);
            return;
        }

        using var scope = scopeFactory.CreateScope();
        var saveHandler = scope.ServiceProvider.GetRequiredService<SaveLayoutProfilesHandler>();
        var saveRes = await saveHandler.HandleAsync(new SaveLayoutProfilesCommand(parsedProfiles), cancellationToken);
        if (!saveRes.IsSuccess)
        {
            await LocalHttpServerLoop.TryWriteJsonAsync(ctx.Response, 400, new { saved = false, errors = new[] { saveRes.Error!.Description } }, cancellationToken);
            return;
        }

        if (!saveRes.Value.Saved)
        {
            await LocalHttpServerLoop.TryWriteJsonAsync(ctx.Response, 400, new { saved = false, errors = saveRes.Value.Errors }, cancellationToken);
            return;
        }

        await LocalHttpServerLoop.TryWriteJsonAsync(ctx.Response, 200, new
        {
            saved = true,
            updatedTargets = saveRes.Value.UpdatedTargets,
            errors = Array.Empty<string>()
        }, cancellationToken);
    }

    private static Dictionary<string, string> ExtractScalarPropertyMap(string targetLabel, JsonElement objEl, List<string> errors)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in objEl.EnumerateObject())
        {
            var spec = LayoutBoundsCatalog.FindSpec(targetLabel, prop.Name);
            if (prop.Value.ValueKind == JsonValueKind.String)
            {
                map[prop.Name] = prop.Value.GetString() ?? string.Empty;
            }
            else if (spec?.ValueType == LayoutPropertyType.Integer && prop.Value.ValueKind == JsonValueKind.Number)
            {
                map[prop.Name] = prop.Value.GetRawText();
            }
            else if (spec?.ValueType == LayoutPropertyType.Boolean && prop.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                map[prop.Name] = prop.Value.ValueKind == JsonValueKind.True ? "true" : "false";
            }
            else
            {
                errors.Add($"{targetLabel}.{prop.Name}: Value has incompatible JSON type '{prop.Value.ValueKind}'.");
            }
        }
        return map;
    }

    private static async Task HandleLayoutResetAsync(
        HttpListenerContext ctx,
        IServiceScopeFactory scopeFactory,
        CancellationToken cancellationToken)
    {
        var (tooLarge, body) = await LocalHttpServerLoop.ReadRequestBodyBoundedAsync(
            ctx.Request, MaxLayoutRequestBodyBytes, cancellationToken);
        if (tooLarge)
        {
            await LocalHttpServerLoop.TryWriteJsonAsync(ctx.Response, 413, new { reset = false, errors = new[] { "Request body exceeds 64 KB limit." } }, cancellationToken);
            return;
        }

        var targetsToReset = new List<string>();
        List<string>? keysToReset = null;

        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    await LocalHttpServerLoop.TryWriteJsonAsync(ctx.Response, 400, new { reset = false, errors = new[] { "Request body must be a JSON object." } }, cancellationToken);
                    return;
                }

                if (doc.RootElement.TryGetProperty("targetType", out var tEl))
                {
                    if (tEl.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(tEl.GetString()))
                    {
                        await LocalHttpServerLoop.TryWriteJsonAsync(ctx.Response, 400, new { reset = false, errors = new[] { $"Field 'targetType' must be a non-empty valid target string ({string.Join(", ", LayoutBoundsCatalog.AllValidTargets)})." } }, cancellationToken);
                        return;
                    }

                    var tVal = tEl.GetString()!.Trim();
                    if (!LayoutBoundsCatalog.IsValidTargetType(tVal))
                    {
                        await LocalHttpServerLoop.TryWriteJsonAsync(ctx.Response, 400, new { reset = false, errors = new[] { $"Invalid layout target type '{tVal}'." } }, cancellationToken);
                        return;
                    }

                    targetsToReset.Add(tVal.ToLowerInvariant());
                }

                if (doc.RootElement.TryGetProperty("keys", out var kEl))
                {
                    if (kEl.ValueKind != JsonValueKind.Array)
                    {
                        await LocalHttpServerLoop.TryWriteJsonAsync(ctx.Response, 400, new { reset = false, errors = new[] { "Field 'keys' must be a non-empty array of property names." } }, cancellationToken);
                        return;
                    }

                    var parsedKeys = new List<string>();
                    foreach (var item in kEl.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
                        {
                            await LocalHttpServerLoop.TryWriteJsonAsync(ctx.Response, 400, new { reset = false, errors = new[] { "Every entry in 'keys' must be a non-empty property name string." } }, cancellationToken);
                            return;
                        }

                        parsedKeys.Add(item.GetString()!.Trim());
                    }

                    if (parsedKeys.Count == 0)
                    {
                        await LocalHttpServerLoop.TryWriteJsonAsync(ctx.Response, 400, new { reset = false, errors = new[] { "Field 'keys' must contain at least one property name, or omit 'keys' to reset the whole profile." } }, cancellationToken);
                        return;
                    }

                    keysToReset = parsedKeys;
                }
            }
            catch (JsonException ex)
            {
                await LocalHttpServerLoop.TryWriteJsonAsync(ctx.Response, 400, new { reset = false, errors = new[] { $"Invalid JSON payload: {ex.Message}" } }, cancellationToken);
                return;
            }
        }

        if (targetsToReset.Count == 0)
            targetsToReset.AddRange(LayoutBoundsCatalog.AllValidTargets);

        var preErrors = new List<string>();
        if (keysToReset is not null)
        {
            foreach (var target in targetsToReset)
            {
                foreach (var key in keysToReset)
                {
                    if (!LayoutBoundsCatalog.IsValidPropertyForTarget(target, key))
                        preErrors.Add($"Layout property '{key}' is not valid for target '{target}'.");
                }
            }
        }

        if (preErrors.Count > 0)
        {
            await LocalHttpServerLoop.TryWriteJsonAsync(ctx.Response, 400, new { reset = false, errors = preErrors }, cancellationToken);
            return;
        }

        using var scope = scopeFactory.CreateScope();
        var resetHandler = scope.ServiceProvider.GetRequiredService<ResetLayoutProfileHandler>();
        var errors = new List<string>();

        foreach (var target in targetsToReset)
        {
            var r = await resetHandler.HandleAsync(new ResetLayoutProfileCommand(target, keysToReset), cancellationToken);
            if (!r.IsSuccess)
                errors.Add(r.Error!.Description);
        }

        await LocalHttpServerLoop.TryWriteJsonAsync(ctx.Response, errors.Count == 0 ? 200 : 400, new { reset = errors.Count == 0, errors }, cancellationToken);
    }

    private static bool TryResolveComponentTarget(string rawTarget, out string initialComponent, out string defaultProfile)
    {
        var normalized = rawTarget.Trim().ToLowerInvariant();
        if (LayoutBoundsCatalog.AllSpecTargets.Contains(normalized, StringComparer.OrdinalIgnoreCase))
        {
            initialComponent = normalized;
            defaultProfile = normalized;
            return true;
        }

        switch (normalized)
        {
            case "case-study":
                initialComponent = "case-study";
                defaultProfile = "case-study";
                return true;
            case "article":
            case "article-text":
                initialComponent = "text";
                defaultProfile = "text";
                return true;
            case "mcq-question":
            case "mcq-options":
                initialComponent = "mcq";
                defaultProfile = "mcq";
                return true;
            default:
                initialComponent = string.Empty;
                defaultProfile = string.Empty;
                return false;
        }
    }
}
