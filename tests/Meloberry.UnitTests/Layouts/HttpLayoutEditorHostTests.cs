using System.Net;
using System.Text;
using Meloberry.Application.Layouts;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Layouts;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests.Layouts;

public sealed class HttpLayoutEditorHostTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    [Fact]
    public void ReserveEphemeralPreviewUri_ReturnsLoopbackUriWithNonZeroPort()
    {
        using var sp = _fx.CreateProvider();
        var host = sp.GetRequiredService<ILayoutEditorHost>();

        var uri = host.ReserveEphemeralPreviewUri();

        Assert.Equal("http", uri.Scheme);
        Assert.Equal("127.0.0.1", uri.Host);
        Assert.True(uri.Port > 0);
    }

    [Fact]
    public async Task StartLayoutEditorAsync_InvalidTarget_ReturnsValidationFailure()
    {
        using var sp = _fx.CreateProvider();
        var host = sp.GetRequiredService<ILayoutEditorHost>();

        var res = await host.StartLayoutEditorAsync("nonexistent_component_xyz");

        Assert.False(res.IsSuccess);
        Assert.NotNull(res.Error);
    }

    [Fact]
    public async Task StartLayoutEditorAsync_ServesEditorHtmlAndRejectsUnauthenticatedPostWithoutCsrf()
    {
        using var sp = _fx.CreateProvider();
        var host = sp.GetRequiredService<ILayoutEditorHost>();

        var startRes = await host.StartLayoutEditorAsync("mcq");
        Assert.True(startRes.IsSuccess, startRes.Error?.Description);

        await using var handle = startRes.Value;
        using var http = new HttpClient { BaseAddress = handle.BaseUrl, Timeout = TimeSpan.FromSeconds(5) };

        var htmlResp = await http.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, htmlResp.StatusCode);
        var html = await htmlResp.Content.ReadAsStringAsync();
        Assert.Contains("<!DOCTYPE html>", html, StringComparison.OrdinalIgnoreCase);

        var profilesResp = await http.GetAsync("/api/layout");
        Assert.Equal(HttpStatusCode.OK, profilesResp.StatusCode);
        var profilesJson = await profilesResp.Content.ReadAsStringAsync();
        Assert.Contains("mcq", profilesJson, StringComparison.OrdinalIgnoreCase);

        using var postContent = new StringContent("""{"target":"mcq","properties":{}}""", Encoding.UTF8, "application/json");
        var postResp = await http.PostAsync("/api/layout", postContent);
        Assert.Equal(HttpStatusCode.Forbidden, postResp.StatusCode);
    }

    [Fact]
    public async Task SqliteLayoutRepository_RoundTripsCustomProfileAndResetRestoresDefaults()
    {
        using var sp = _fx.CreateProvider();
        var repo = sp.GetRequiredService<ILayoutRepository>();

        var initial = await repo.GetAllProfilesAsync();
        Assert.True(initial.ContainsKey(LayoutBoundsCatalog.GlobalTarget));
        Assert.True(initial.ContainsKey("mcq"));

        var profile = initial["mcq"];
        var updated = profile.SetProperty("cardMaxWidthPx", "960");
        Assert.True(updated.IsSuccess, updated.Error?.Description);
        await repo.SaveProfilesAsync([profile]);

        var reloaded = await repo.GetAllProfilesAsync();
        Assert.Equal("960", reloaded["mcq"].Values["cardMaxWidthPx"]);

        await repo.DeleteProfileAsync("mcq");
        var afterReset = await repo.GetAllProfilesAsync();
        Assert.Equal(LayoutProfile.CreateDefault("mcq").Value.Values["cardMaxWidthPx"], afterReset["mcq"].Values["cardMaxWidthPx"]);
    }
}
