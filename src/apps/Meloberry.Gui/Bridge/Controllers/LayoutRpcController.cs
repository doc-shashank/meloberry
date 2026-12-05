using System.Text.Json;
using Meloberry.Application.Abstractions;
using Meloberry.Application.UseCases.Layouts;
using Meloberry.Domain.Common;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class LayoutRpcController(
    GetLayoutBoundsHandler getLayoutBoundsHandler,
    SetLayoutPropertyHandler setLayoutPropertyHandler,
    SaveLayoutProfilesHandler saveLayoutProfilesHandler,
    ResetLayoutProfileHandler resetLayoutProfileHandler,
    ILocalWebHost localWebHost,
    LocalServerSessionStore serverStore) : IRpcController
{
    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "layout.get",
        "layout.set",
        "layout.save",
        "layout.reset",
        "layout.editor.start",
        "layout.editor.stop"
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
                var value = RpcParams.GetString(parameters, "value");
                if (string.IsNullOrWhiteSpace(targetType)) return RpcParams.MissingParam("targetType");
                if (string.IsNullOrWhiteSpace(property)) return RpcParams.MissingParam("property");
                if (value is null) return RpcParams.MissingParam("value");

                return RpcParams.Box(await setLayoutPropertyHandler.HandleAsync(
                    new SetLayoutPropertyCommand(targetType, property, value),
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
                        continue;

                    var propMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in targetProp.Value.EnumerateObject())
                    {
                        propMap[kv.Name] = kv.Value.ValueKind == JsonValueKind.String
                            ? kv.Value.GetString() ?? string.Empty
                            : kv.Value.GetRawText();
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

            case "layout.editor.start":
            {
                var targetComponent = RpcParams.GetString(parameters, "targetComponent")
                    ?? RpcParams.GetString(parameters, "target")
                    ?? "text";
                var startRes = await localWebHost.StartLayoutEditorAsync(targetComponent, cancellationToken);
                if (!startRes.IsSuccess) return startRes.Error!;

                var handle = await serverStore.SetLayoutEditorHandleAsync(startRes.Value);
                return Result<object?>.Success(new
                {
                    url = handle.BaseUrl.ToString(),
                    targetComponent
                });
            }

            case "layout.editor.stop":
            {
                bool stopped = await serverStore.StopLayoutEditorAsync();
                return Result<object?>.Success(new { stopped });
            }

            default:
                return new Error("Rpc.MethodNotFound", $"Unsupported layout method '{method}'.", ErrorType.NotFound);
        }
    }
}
