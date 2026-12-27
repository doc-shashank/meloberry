using System.Text.RegularExpressions;
using Xunit;
using static Meloberry.GuiTests.GuiBugfixTestSupport;

namespace Meloberry.GuiTests;

/// <summary>
/// Phase 6 (RED-first) failing tests for GUI-33 through GUI-36:
/// Home view activation, Sessions modal listener teardown, active-session delete cleanup, and search/confirm UX.
/// </summary>
public sealed class GuiHomeLibraryContractTests
{
    [Fact]
    public void DynamicModals_HomeLibrary_InvokePriorCloseBeforeRemount()
    {
        // GUI-33: package-import-modal.js and sessions-view.js must call prior close() (removing capture keydown listener) instead of raw existing.remove().
        var pkgJs = ReadGuiWebAsset("js", "domains", "home-library", "package-import-modal.js");
        var sessJs = ReadGuiWebAsset("js", "domains", "home-library", "sessions-view.js");

        Assert.DoesNotMatch(new Regex(@"if\s*\(\s*existing\s*\)\s*existing\.remove\(\)"), pkgJs);
        Assert.DoesNotMatch(new Regex(@"if\s*\(\s*existing\s*\)\s*existing\.remove\(\)"), sessJs);
    }

    [Fact]
    public void SessionsView_DeleteActiveSession_ResetsWorkspaceDirAndAgentsState()
    {
        // GUI-34: Deleting the active session must also clear activeWorkspaceDir, agentsContract, and activation in appState.
        var sessJs = ReadGuiWebAsset("js", "domains", "home-library", "sessions-view.js");

        var delIdx = sessJs.IndexOf("const handleDeleteSession", StringComparison.Ordinal);
        Assert.True(delIdx >= 0, "handleDeleteSession not found in sessions-view.js.");
        var delSlice = sessJs.Substring(delIdx, Math.Min(900, sessJs.Length - delIdx));

        Assert.Contains("activeWorkspaceDir", delSlice, StringComparison.Ordinal);
        Assert.Contains("agentsContract", delSlice, StringComparison.Ordinal);
    }

    [Fact]
    public void SessionsView_UsesThemedConfirmNotWindowConfirm_AndUpdatesListOnlyOnSearch()
    {
        // GUI-35: sessions-view.js must not call blocking unthemed window.confirm(), and #sessionsSearchInput must update only the list region rather than calling full render().
        var sessJs = ReadGuiWebAsset("js", "domains", "home-library", "sessions-view.js");

        Assert.DoesNotContain("window.confirm(", sessJs, StringComparison.Ordinal);

        var searchIdx = sessJs.IndexOf("#sessionsSearchInput", StringComparison.Ordinal);
        Assert.True(searchIdx >= 0, "#sessionsSearchInput binding not found in sessions-view.js.");
        // Find the event listener slice for #sessionsSearchInput
        var listenerIdx = sessJs.IndexOf("searchEl?.addEventListener(\"input\"", StringComparison.Ordinal);
        if (listenerIdx < 0) listenerIdx = searchIdx;
        var listenerSlice = sessJs.Substring(listenerIdx, Math.Min(450, sessJs.Length - listenerIdx));

        Assert.DoesNotMatch(new Regex(@"\brender\s*\(\s*\)\s*;"), listenerSlice);
    }

    [Fact]
    public void HomeView_DoesNotDoubleRenderOnActivation()
    {
        // GUI-36: Switching to Home landing must not invoke home-view render() twice back-to-back (once in switchViewImmediate + again in onActivate).
        var mainJs = ReadGuiWebAsset("js", "main.js");
        var homeJs = ReadGuiWebAsset("js", "domains", "home-library", "home-view.js");

        // Either switchViewImmediate calls onActivate before render (with home-view.onActivate not calling render), OR home-view.onActivate updates .home-sub without calling render().
        var actIdx = homeJs.IndexOf("onActivate:", StringComparison.Ordinal);
        Assert.True(actIdx >= 0, "onActivate not found in home-view.js.");
        var actEnd = homeJs.IndexOf("onDeactivate:", actIdx, StringComparison.Ordinal);
        var actBody = actEnd > actIdx ? homeJs[actIdx..actEnd] : homeJs[actIdx..];

        bool homeOnActivateCallsRender = Regex.IsMatch(actBody, @"\brender\s*\(\s*\)");
        bool mainCallsRenderThenActivate = Regex.IsMatch(mainJs, @"controllers\[viewName\]\?\.render\?\.\(\);\s*if\s*\(prevView\s*!==\s*viewName\)\s*\{\s*controllers\[viewName\]\?\.onActivate\?\.\(\);");

        Assert.False(homeOnActivateCallsRender && mainCallsRenderThenActivate,
            "GUI-36: Landing activation currently calls render() twice back-to-back (switchViewImmediate + home-view.onActivate).");
    }
}
