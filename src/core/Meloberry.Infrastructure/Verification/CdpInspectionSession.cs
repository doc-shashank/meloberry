using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Meloberry.Infrastructure.Verification;

internal sealed record CdpInspectionOutcome(
    int SlidesChecked,
    int ImagesChecked,
    List<string> ConsoleErrors,
    List<string> BrokenAssets,
    List<string> OverflowIssues,
    List<string> KatexErrors,
    List<string> OverlayScreenshots);

internal sealed class CdpInspectionSession
{
    private static readonly Lazy<string> EmbeddedVerifyScript = new(LoadEmbeddedVerifyScript);

    private static string LoadEmbeddedVerifyScript()
    {
        const string resourceName = "Meloberry.Infrastructure.Verification.Assets.cdp-verify.js";
        using var stream = typeof(CdpInspectionSession).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{resourceName}' was not found.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public static bool IsOptionalProbeUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl)) return false;
        var clean = rawUrl.Split('?', '#')[0];
        return clean.EndsWith("/favicon.ico", StringComparison.OrdinalIgnoreCase) ||
               clean.EndsWith("/preview-index.js", StringComparison.OrdinalIgnoreCase) ||
               clean.EndsWith("/preview-index.json", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<CdpInspectionOutcome> InspectAsync(
        string wsUrl,
        string targetUrl,
        string webDir,
        bool captureOverlayScreenshots,
        CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri(wsUrl), ct);

        int nextMsgId = 1;
        var pending = new ConcurrentDictionary<int, TaskCompletionSource<JsonElement>>();
        var requestUrls = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        var consoleErrors = new ConcurrentQueue<string>();
        var brokenAssets = new ConcurrentQueue<string>();
        var pageLoadedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        void FailPending(Exception ex)
        {
            pageLoadedTcs.TrySetException(ex);
            foreach (var key in pending.Keys)
            {
                if (pending.TryRemove(key, out var tcs))
                    tcs.TrySetException(ex);
            }
        }

        using var recvCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var recvLoop = Task.Run(async () =>
        {
            var buffer = new byte[64 * 1024];
            var ms = new MemoryStream();
            try
            {
                while (ws.State == WebSocketState.Open && !recvCts.IsCancellationRequested)
                {
                    WebSocketReceiveResult res;
                    ms.SetLength(0);
                    do
                    {
                        res = await ws.ReceiveAsync(buffer, recvCts.Token);
                        if (res.MessageType == WebSocketMessageType.Close) return;
                        ms.Write(buffer, 0, res.Count);
                    } while (!res.EndOfMessage);

                    try
                    {
                        var msgJson = Encoding.UTF8.GetString(ms.GetBuffer().AsSpan(0, (int)ms.Length));
                        using var doc = JsonDocument.Parse(msgJson);
                        var root = doc.RootElement.Clone();

                        if (root.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out int msgId))
                        {
                            if (pending.TryRemove(msgId, out var tcs))
                                tcs.TrySetResult(root);
                        }
                        else if (root.TryGetProperty("method", out var methodEl) && methodEl.ValueKind == JsonValueKind.String)
                        {
                            HandleCdpEvent(
                                methodEl.GetString(),
                                root,
                                pageLoadedTcs,
                                requestUrls,
                                consoleErrors,
                                brokenAssets);
                        }
                    }
                    catch (Exception ex)
                    {
                        consoleErrors.Enqueue($"CDP event parse error: {ex.Message}");
                    }
                }
            }
            catch (OperationCanceledException) when (recvCts.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                FailPending(ex);
            }
            finally
            {
                if (!recvCts.IsCancellationRequested)
                    FailPending(new IOException("CDP WebSocket closed before receiving expected response."));
            }
        }, recvCts.Token);

        async Task<JsonElement> SendCdpAsync(string method, object? @params = null)
        {
            int id = Interlocked.Increment(ref nextMsgId);
            var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending[id] = tcs;
            try
            {
                var payload = JsonSerializer.Serialize(new { id, method, @params });
                await ws.SendAsync(Encoding.UTF8.GetBytes(payload), WebSocketMessageType.Text, true, ct);
                return await tcs.Task.WaitAsync(ct);
            }
            catch
            {
                pending.TryRemove(id, out _);
                throw;
            }
        }

        await SendCdpAsync("Page.enable");
        await SendCdpAsync("Runtime.enable");
        await SendCdpAsync("Log.enable");
        await SendCdpAsync("Network.enable");
        await SendCdpAsync("Page.navigate", new { url = targetUrl });
        await pageLoadedTcs.Task.WaitAsync(ct);

        var evalResp = await SendCdpAsync("Runtime.evaluate", new
        {
            expression = EmbeddedVerifyScript.Value,
            awaitPromise = true,
            returnByValue = true
        });

        var overlayScreenshots = captureOverlayScreenshots
            ? await CaptureOverlayScreenshotsAsync(evalResp, webDir, SendCdpAsync, ct)
            : [];

        recvCts.Cancel();
        try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None); } catch { }
        try { await recvLoop.WaitAsync(TimeSpan.FromMilliseconds(300), CancellationToken.None); } catch { }

        int slidesChecked = 0;
        int imagesChecked = 0;
        var finalConsoleErrors = new List<string>();
        while (consoleErrors.TryDequeue(out var ce)) finalConsoleErrors.Add(ce);
        var finalBrokenAssets = new List<string>();
        while (brokenAssets.TryDequeue(out var ba)) finalBrokenAssets.Add(ba);
        var overflowIssues = new List<string>();
        var katexErrors = new List<string>();

        if (evalResp.TryGetProperty("result", out var r1) &&
            r1.TryGetProperty("result", out var r2) &&
            r2.TryGetProperty("value", out var val))
        {
            if (val.TryGetProperty("slidesChecked", out var sc) && sc.TryGetInt32(out int scVal)) slidesChecked = scVal;
            if (val.TryGetProperty("imagesChecked", out var ic) && ic.TryGetInt32(out int icVal)) imagesChecked = icVal;
            AppendStrings(val, "brokenAssets", finalBrokenAssets);
            AppendStrings(val, "overflowIssues", overflowIssues);
            AppendStrings(val, "katexErrors", katexErrors);
            AppendStrings(val, "consoleErrors", finalConsoleErrors);
        }
        else if (evalResp.TryGetProperty("result", out var errOuter) &&
                 errOuter.TryGetProperty("exceptionDetails", out var exDet))
        {
            finalConsoleErrors.Add($"Verification script exception: {exDet}");
        }
        else if (evalResp.TryGetProperty("error", out var cdpErr))
        {
            finalConsoleErrors.Add($"CDP Runtime.evaluate protocol error: {cdpErr}");
        }
        else
        {
            finalConsoleErrors.Add($"CDP Runtime.evaluate returned unexpected payload without value: {evalResp}");
        }

        return new CdpInspectionOutcome(slidesChecked, imagesChecked, finalConsoleErrors, finalBrokenAssets, overflowIssues, katexErrors, overlayScreenshots);
    }

    private static void HandleCdpEvent(
        string? method,
        JsonElement root,
        TaskCompletionSource pageLoadedTcs,
        ConcurrentDictionary<string, string> requestUrls,
        ConcurrentQueue<string> consoleErrors,
        ConcurrentQueue<string> brokenAssets)
    {
        bool hasParams = root.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.Object;
        switch (method)
        {
            case "Page.loadEventFired":
                pageLoadedTcs.TrySetResult();
                break;

            case "Runtime.exceptionThrown":
                if (hasParams && p.TryGetProperty("exceptionDetails", out var ed) && ed.ValueKind == JsonValueKind.Object)
                {
                    var rawText = ed.TryGetProperty("text", out var txtEl) && txtEl.ValueKind == JsonValueKind.String
                        ? txtEl.GetString()
                        : null;
                    var desc = ed.TryGetProperty("exception", out var excEl) &&
                               excEl.ValueKind == JsonValueKind.Object &&
                               excEl.TryGetProperty("description", out var descEl) &&
                               descEl.ValueKind == JsonValueKind.String
                        ? descEl.GetString()
                        : null;
                    string message = !string.IsNullOrWhiteSpace(desc) &&
                                     (string.IsNullOrWhiteSpace(rawText) || string.Equals(rawText.Trim(), "Uncaught", StringComparison.OrdinalIgnoreCase))
                        ? desc
                        : (!string.IsNullOrWhiteSpace(rawText) ? rawText : (desc ?? "Uncaught exception"));
                    consoleErrors.Enqueue($"Uncaught exception: {message}");
                }
                break;

            case "Runtime.consoleAPICalled":
                if (hasParams &&
                    p.TryGetProperty("type", out var tEl) &&
                    tEl.ValueKind == JsonValueKind.String &&
                    tEl.GetString() == "error")
                {
                    var argsText = p.TryGetProperty("args", out var aEl) && aEl.ValueKind == JsonValueKind.Array
                        ? string.Join(" ", aEl.EnumerateArray().Select(a => a.TryGetProperty("value", out var v) ? v.ToString() : a.ToString()))
                        : "console.error";
                    consoleErrors.Enqueue($"console.error: {argsText}");
                }
                break;

            case "Log.entryAdded":
                if (hasParams &&
                    p.TryGetProperty("entry", out var le) &&
                    le.ValueKind == JsonValueKind.Object &&
                    le.TryGetProperty("level", out var lvl) &&
                    lvl.ValueKind == JsonValueKind.String &&
                    lvl.GetString() == "error")
                {
                    var entryUrl = le.TryGetProperty("url", out var urlEl) && urlEl.ValueKind == JsonValueKind.String
                        ? urlEl.GetString()
                        : null;
                    if (IsOptionalProbeUrl(entryUrl))
                        break;
                    var text = le.TryGetProperty("text", out var txtEl) && txtEl.ValueKind == JsonValueKind.String
                        ? txtEl.GetString()
                        : "Browser error";
                    consoleErrors.Enqueue($"Log.error: {text}");
                }
                break;

            case "Network.requestWillBeSent":
                if (hasParams &&
                    p.TryGetProperty("requestId", out var reqSentIdEl) &&
                    reqSentIdEl.ValueKind == JsonValueKind.String &&
                    p.TryGetProperty("request", out var reqObj) &&
                    reqObj.ValueKind == JsonValueKind.Object &&
                    reqObj.TryGetProperty("url", out var reqUrlEl) &&
                    reqUrlEl.ValueKind == JsonValueKind.String)
                {
                    var reqIdStr = reqSentIdEl.GetString();
                    var reqUrlStr = reqUrlEl.GetString();
                    if (!string.IsNullOrEmpty(reqIdStr) && !string.IsNullOrEmpty(reqUrlStr))
                        requestUrls[reqIdStr] = reqUrlStr;
                }
                break;

            case "Network.loadingFailed":
                var failedReqId = hasParams && p.TryGetProperty("requestId", out var failIdEl) && failIdEl.ValueKind == JsonValueKind.String
                    ? failIdEl.GetString()
                    : null;
                if (!string.IsNullOrEmpty(failedReqId) &&
                    requestUrls.TryGetValue(failedReqId, out var failedUrl) &&
                    IsOptionalProbeUrl(failedUrl))
                {
                    break;
                }
                var errText = hasParams && p.TryGetProperty("errorText", out var etEl) && etEl.ValueKind == JsonValueKind.String
                    ? etEl.GetString()
                    : "Failed";
                brokenAssets.Enqueue($"Network load failed: {errText}");
                break;

            case "Network.responseReceived":
                if (hasParams &&
                    p.TryGetProperty("response", out var resp) &&
                    resp.ValueKind == JsonValueKind.Object &&
                    resp.TryGetProperty("status", out var st) &&
                    st.TryGetInt32(out int statusCode) &&
                    statusCode >= 400)
                {
                    var u = resp.TryGetProperty("url", out var uEl) && uEl.ValueKind == JsonValueKind.String
                        ? uEl.GetString()
                        : "";
                    if (IsOptionalProbeUrl(u))
                        break;
                    brokenAssets.Enqueue($"HTTP {statusCode}: {u}");
                }
                break;
        }
    }

    private static async Task<List<string>> CaptureOverlayScreenshotsAsync(
        JsonElement evalResp,
        string webDir,
        Func<string, object?, Task<JsonElement>> sendCdpAsync,
        CancellationToken ct)
    {
        var overlayScreenshots = new List<string>();
        if (!evalResp.TryGetProperty("result", out var ovR1) ||
            !ovR1.TryGetProperty("result", out var ovR2) ||
            !ovR2.TryGetProperty("value", out var ovVal) ||
            !ovVal.TryGetProperty("overlayTargets", out var targetsEl) ||
            targetsEl.ValueKind != JsonValueKind.Array ||
            targetsEl.GetArrayLength() == 0)
        {
            return overlayScreenshots;
        }

        var overlaysDir = Path.Combine(webDir, "reports", "overlays");
        Directory.CreateDirectory(overlaysDir);
        int shotIdx = 0;
        foreach (var target in targetsEl.EnumerateArray())
        {
            if (shotIdx >= 20) break;
            int sIdx = target.TryGetProperty("slideIndex", out var sEl) ? sEl.GetInt32() : 0;
            int? qIdx = target.TryGetProperty("questionIndex", out var qEl) && qEl.ValueKind == JsonValueKind.Number ? qEl.GetInt32() : null;
            string kind = target.TryGetProperty("kind", out var kEl) ? (kEl.GetString() ?? "overlay") : "overlay";
            var navExpr = $$"""
                (async () => {
                  const settle = () => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)));
                  if (typeof goToSlide === 'function') goToSlide({{sIdx}});
                  await settle();
                  const slideEl = document.getElementById('slidesTrack')?.children?.[{{sIdx}}];
                  {{(qIdx.HasValue ? $"const pill = slideEl?.querySelectorAll('.mby-q-pill')?.[{qIdx.Value}]; if (pill) {{ pill.click(); await settle(); }}" : "")}}
                  const stage = slideEl?.querySelector('.mby-diagram-stage, .mby-relabel-stage');
                  if (stage) {
                    stage.scrollIntoView({ block: 'center', behavior: 'instant' });
                    for (const box of stage.querySelectorAll('.mby-diagram-hotspot, .mby-mask-box')) {
                      box.style.outline = '2px solid #ef4444';
                    }
                    await settle();
                  }
                  return true;
                })()
                """;
            try
            {
                await sendCdpAsync("Runtime.evaluate", new { expression = navExpr, awaitPromise = true, returnByValue = true });
                var shotResp = await sendCdpAsync("Page.captureScreenshot", new { format = "png" });
                if (shotResp.TryGetProperty("result", out var sr) &&
                    sr.TryGetProperty("data", out var dataEl) &&
                    dataEl.ValueKind == JsonValueKind.String)
                {
                    var b64 = dataEl.GetString();
                    if (!string.IsNullOrWhiteSpace(b64))
                    {
                        shotIdx++;
                        var suffix = qIdx.HasValue ? $"s{sIdx + 1}_q{qIdx.Value + 1}" : $"s{sIdx + 1}";
                        var fileName = $"{kind}_{suffix}.png";
                        var fullShotPath = Path.Combine(overlaysDir, fileName);
                        await File.WriteAllBytesAsync(fullShotPath, Convert.FromBase64String(b64), ct);
                        overlayScreenshots.Add($"reports/overlays/{fileName}");
                    }
                }
            }
            catch
            {
                // Best-effort visual overlay capture; never fail functional verification
            }
        }

        return overlayScreenshots;
    }

    private static void AppendStrings(JsonElement obj, string propName, List<string> target)
    {
        if (!obj.TryGetProperty(propName, out var arr) || arr.ValueKind != JsonValueKind.Array) return;
        foreach (var item in arr.EnumerateArray())
        {
            var s = item.GetString();
            if (!string.IsNullOrWhiteSpace(s)) target.Add(s);
        }
    }
}
