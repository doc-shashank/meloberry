using System.Text.Json;
using Meloberry.Application.Layouts;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class LayoutRpcController(
    GetLayoutBoundsHandler getLayoutBoundsHandler,
    SetLayoutPropertyHandler setLayoutPropertyHandler,
    SaveLayoutProfilesHandler saveLayoutProfilesHandler,
    ResetLayoutProfileHandler resetLayoutProfileHandler,
    GetLayoutEditorHtmlHandler getLayoutEditorHtmlHandler) : IRpcController
{
    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "layout.get",
        "layout.set",
        "layout.save",
        "layout.reset",
        "layout.editor.html"
    ];

    public async Task<Result<object?>> InvokeAsync(string method, JsonElement? parameters, CancellationToken cancellationToken)
    {
        switch (method.ToLowerInvariant())
        {
            case "layout.get":
                return RpcParams.Box(await getLayoutBoundsHandler.HandleAsync(
                    new GetLayoutBoundsQuery(RpcParams.GetString(parameters, "targetType")),
                    cancellationToken));

            case "layout.set":
            {
                var targetType = RpcParams.GetString(parameters, "targetType");
                var property = RpcParams.GetString(parameters, "property");
                if (string.IsNullOrWhiteSpace(targetType)) return RpcParams.MissingParam("targetType");
                if (string.IsNullOrWhiteSpace(property)) return RpcParams.MissingParam("property");
                if (!RpcParams.TryGetProperty(parameters, "value", out var valueEl) || valueEl.ValueKind == JsonValueKind.Null)
                    return RpcParams.MissingParam("value");

                var parsedRes = TryParseLayoutPropertyValue(targetType, property, valueEl);
                if (!parsedRes.IsSuccess) return parsedRes.Error!;

                return RpcParams.Box(await setLayoutPropertyHandler.HandleAsync(
                    new SetLayoutPropertyCommand(targetType, property, parsedRes.Value),
                    cancellationToken));
            }

            case "layout.save":
            {
                if (!RpcParams.TryGetProperty(parameters, "profiles", out var profilesEl) ||
                    profilesEl.ValueKind != JsonValueKind.Object)
                {
                    return RpcParams.MissingParam("profiles");
                }

                var profiles = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var targetProp in profilesEl.EnumerateObject())
                {
                    if (targetProp.Value.ValueKind != JsonValueKind.Object)
                        return new Error("Rpc.InvalidParams", $"Profile '{targetProp.Name}' must be a JSON object.", ErrorType.Validation);

                    var propMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in targetProp.Value.EnumerateObject())
                    {
                        var parsedRes = TryParseLayoutPropertyValue(targetProp.Name, kv.Name, kv.Value);
                        if (!parsedRes.IsSuccess) return parsedRes.Error!;
                        propMap[kv.Name] = parsedRes.Value;
                    }
                    profiles[targetProp.Name] = propMap;
                }

                return RpcParams.Box(await saveLayoutProfilesHandler.HandleAsync(
                    new SaveLayoutProfilesCommand(profiles),
                    cancellationToken));
            }

            case "layout.reset":
            {
                var targetType = RpcParams.GetString(parameters, "targetType");
                if (string.IsNullOrWhiteSpace(targetType)) return RpcParams.MissingParam("targetType");

                return RpcParams.Box(await resetLayoutProfileHandler.HandleAsync(
                    new ResetLayoutProfileCommand(targetType, RpcParams.GetStringList(parameters, "keys")),
                    cancellationToken));
            }

            case "layout.editor.html":
            {
                var targetComponent = RpcParams.GetString(parameters, "targetComponent") ?? "text";
                var appTheme = RpcParams.GetString(parameters, "appTheme");
                return RpcParams.Box(await getLayoutEditorHtmlHandler.HandleAsync(
                    new GetLayoutEditorHtmlQuery(targetComponent, LayoutEditorTransportMode.HostBridge, appTheme),
                    cancellationToken));
            }

            default:
                return new Error("Rpc.MethodNotFound", $"Unsupported layout method '{method}'.", ErrorType.NotFound);
        }
    }

    private static Result<string> TryParseLayoutPropertyValue(string targetType, string property, JsonElement valueEl)
    {
        var spec = LayoutBoundsCatalog.FindSpec(targetType, property);
        if (valueEl.ValueKind == JsonValueKind.String)
            return Result<string>.Success(valueEl.GetString() ?? string.Empty);
        if (spec?.ValueType == LayoutPropertyType.Integer && valueEl.ValueKind == JsonValueKind.Number)
            return Result<string>.Success(valueEl.GetRawText());
        if (spec?.ValueType == LayoutPropertyType.Boolean && valueEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return Result<string>.Success(valueEl.ValueKind == JsonValueKind.True ? "true" : "false");

        return new Error(
            "Rpc.InvalidParams",
            $"{targetType}.{property}: Value has incompatible JSON type '{valueEl.ValueKind}'.",
            ErrorType.Validation);
    }
}
