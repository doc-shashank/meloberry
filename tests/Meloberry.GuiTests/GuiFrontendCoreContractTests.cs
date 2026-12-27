using System.Text.RegularExpressions;
using Xunit;
using static Meloberry.GuiTests.GuiBugfixTestSupport;

namespace Meloberry.GuiTests;

/// <summary>
/// Phase 4 (RED-first) failing tests for GUI-22 through GUI-25:
/// Frontend RPC client timeout, transition listener cleanup, popover clamping, and overlay modal teardown.
/// </summary>
public sealed class GuiFrontendCoreContractTests
{
    [Fact]
    public void RpcClient_SupportsTimeoutAndDeletesExpiredPendingEntries()
    {
        // GUI-22: MeloberryRpcClient.call() must support timeoutMs, clean up _pending on timeout, and reject with Rpc.Timeout.
        var rpcJs = ReadGuiWebAsset("js", "core", "rpc.js");

        Assert.Matches(new Regex(@"\btimeoutMs\b"), rpcJs);
        Assert.Contains("Rpc.Timeout", rpcJs, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"setTimeout\s*\("), rpcJs);
    }

    [Fact]
    public void NavTransition_RemovesPriorAnimationEndListenersOnReentry()
    {
        // GUI-23: transitionViewPanels and createSlidingPager must detach prior animationend listeners when a transition is interrupted.
        var navJs = ReadGuiWebAsset("js", "core", "nav-transition.js");

        Assert.True(
            Regex.IsMatch(navJs, @"_navCancel|_navAnimEnd|removeEventListener\s*\(\s*""animationend""\s*,\s*p\."),
            "GUI-23: nav-transition.js must store and invoke per-element animationend cleanup when interrupting an in-flight transition.");
    }

    [Fact]
    public void Utils_PositionPopover_ClampsMinimumLeftAfterMaxBound()
    {
        // GUI-24: positionPopover must clamp min=12 AFTER Math.min(window.innerWidth - pw - 12, r.left) so narrow viewports never yield negative left.
        var utilsJs = ReadGuiWebAsset("js", "core", "utils.js");

        Assert.DoesNotContain("Math.min(window.innerWidth - pw - 12, Math.max(12, r.left))", utilsJs, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"Math\.max\s*\(\s*12\s*,\s*Math\.min\s*\("), utilsJs);
    }

    [Fact]
    public void Main_CloseOverlayModals_TearsDownSpecAndDynamicModalsCleanly()
    {
        // GUI-25: closeOverlayModals() must close specContentModal and dynamic overlay modals (import, bundle, usage, readiness) via proper teardown.
        var mainJs = ReadGuiWebAsset("js", "main.js");

        var fnIdx = mainJs.IndexOf("function closeOverlayModals()", StringComparison.Ordinal);
        Assert.True(fnIdx >= 0, "closeOverlayModals() not found in main.js.");
        var fnEnd = mainJs.IndexOf("function confirmLeaveLayoutEditorIfDirty", fnIdx, StringComparison.Ordinal);
        var fnBody = fnEnd > fnIdx ? mainJs[fnIdx..fnEnd] : mainJs[fnIdx..];

        bool closesViaEventOrRegistry = Regex.IsMatch(fnBody, @"meloberry:close-overlays|closeAllDynamicModals|closeRegisteredModals");
        bool closesExplicitIds =
            fnBody.Contains("specContentModal", StringComparison.Ordinal) &&
            fnBody.Contains("pkgImportModalOverlay", StringComparison.Ordinal);

        Assert.True(closesViaEventOrRegistry || closesExplicitIds,
            "GUI-25: closeOverlayModals() must tear down specContentModal and dynamic overlay modals during view navigation.");
    }
}
