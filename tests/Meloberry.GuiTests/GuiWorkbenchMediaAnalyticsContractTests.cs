using System.Text.RegularExpressions;
using Xunit;
using static Meloberry.GuiTests.GuiBugfixTestSupport;

namespace Meloberry.GuiTests;

/// <summary>
/// Phase 8 (RED-first) failing tests for GUI-44 through GUI-56:
/// PDF Workbench response parity, duplicate IDs, progress thrashing, sequence guards, drag cleanup, Ctrl+Enter scoping,
/// Media Library modal/search/delete hygiene, and Analytics button/lifecycle/date guards.
/// </summary>
public sealed class GuiWorkbenchMediaAnalyticsContractTests
{
    [Fact]
    public void PdfWorkbench_ApplyToSpec_UpdatesStateFromResponseSessionProperty()
    {
        // GUI-44: PdfRpcController.HandleApplyToSpecAsync returns { session = ... }, so workbench-controller.js must read res?.session (not only res?.draft).
        var wbJs = ReadGuiWebAsset("js", "domains", "pdf-workbench", "workbench-controller.js");

        var applyIdx = wbJs.IndexOf("pdf.workbench.applyToSpec", StringComparison.Ordinal);
        Assert.True(applyIdx >= 0, "pdf.workbench.applyToSpec call not found in workbench-controller.js.");
        var applySlice = wbJs.Substring(applyIdx, Math.Min(1100, wbJs.Length - applyIdx));

        Assert.Contains("res?.session", applySlice, StringComparison.Ordinal);
    }

    [Fact]
    public void PdfWorkbench_OptionsPopoverAndMaskInspector_HaveNoDuplicateElementIds()
    {
        // GUI-45: workbench-controller.js options popover and mask-stage.js inspector must not both render id="wbOptMask" and id="wbOptTightMasks".
        var wbJs = ReadGuiWebAsset("js", "domains", "pdf-workbench", "workbench-controller.js");
        var maskJs = ReadGuiWebAsset("js", "domains", "pdf-workbench", "mask-stage.js");

        bool wbHasOptMask = wbJs.Contains("id=\"wbOptMask\"", StringComparison.Ordinal);
        bool maskHasOptMask = maskJs.Contains("id=\"wbOptMask\"", StringComparison.Ordinal);
        Assert.False(wbHasOptMask && maskHasOptMask,
            "GUI-45: Duplicate id=\"wbOptMask\" rendered by both workbench-controller.js and mask-stage.js.");

        bool wbHasTight = wbJs.Contains("id=\"wbOptTightMasks\"", StringComparison.Ordinal);
        bool maskHasTight = maskJs.Contains("id=\"wbOptTightMasks\"", StringComparison.Ordinal);
        Assert.False(wbHasTight && maskHasTight,
            "GUI-45: Duplicate id=\"wbOptTightMasks\" rendered by both workbench-controller.js and mask-stage.js.");
    }

    [Fact]
    public void PdfWorkbench_ProgressEvent_UpdatesProgressInPlaceWithoutDoubleRender()
    {
        // GUI-46: live-events.js must not trigger duplicate setProgress() alongside setState("pdf-progress"),
        // and workbench-controller.js must update progress text in place without full-DOM render() thrashing.
        var liveJs = ReadGuiWebAsset("js", "domains", "shell", "live-events.js");
        var wbJs = ReadGuiWebAsset("js", "domains", "pdf-workbench", "workbench-controller.js");

        Assert.DoesNotContain("setProgress?.(payload)", liveJs, StringComparison.Ordinal);

        var subIdx = wbJs.IndexOf("reason === \"pdf-progress\"", StringComparison.Ordinal);
        Assert.True(subIdx >= 0, "pdf-progress subscriber branch not found in workbench-controller.js.");
        var subEnd = wbJs.IndexOf("const applyPresetFromContext", subIdx, StringComparison.Ordinal);
        var subSlice = subEnd > subIdx ? wbJs[subIdx..subEnd] : wbJs[subIdx..];

        Assert.DoesNotContain("render();", subSlice, StringComparison.Ordinal);
    }

    [Fact]
    public void PdfWorkbench_AsyncLoaders_UseMonotonicSequenceGuards()
    {
        // GUI-47: loadDocument, renderCurrentPage, and refreshFigureMaskStage must guard against stale out-of-order RPC responses.
        var wbJs = ReadGuiWebAsset("js", "domains", "pdf-workbench", "workbench-controller.js");

        var renderPageIdx = wbJs.IndexOf("const renderCurrentPage", StringComparison.Ordinal);
        Assert.True(renderPageIdx >= 0, "renderCurrentPage not found.");
        var renderPageSlice = wbJs.Substring(renderPageIdx, Math.Min(650, wbJs.Length - renderPageIdx));
        Assert.Matches(new Regex(@"\+\+\w*(seq|Seq|reqId|ReqId|token|Token)"), renderPageSlice);

        var maskStageIdx = wbJs.IndexOf("const refreshFigureMaskStage", StringComparison.Ordinal);
        Assert.True(maskStageIdx >= 0, "refreshFigureMaskStage not found.");
        var maskStageSlice = wbJs.Substring(maskStageIdx, Math.Min(700, wbJs.Length - maskStageIdx));
        Assert.Matches(new Regex(@"\+\+\w*(seq|Seq|reqId|ReqId|token|Token)"), maskStageSlice);
    }

    [Fact]
    public void PdfWorkbench_PageAndMaskDrawing_CleanUpWindowListenersOnBlurAndDeactivate()
    {
        // GUI-48: page-stage.js and mask-stage.js draw drags must bind window blur cleanup so listeners/ghosts do not leak.
        var pageJs = ReadGuiWebAsset("js", "domains", "pdf-workbench", "page-stage.js");
        var maskJs = ReadGuiWebAsset("js", "domains", "pdf-workbench", "mask-stage.js");

        Assert.Contains("\"blur\"", pageJs, StringComparison.Ordinal);
        Assert.Contains("\"blur\"", maskJs, StringComparison.Ordinal);
    }

    [Fact]
    public void PdfWorkbench_CtrlEnterShortcut_IgnoresTextInputsAndOpenModals()
    {
        // GUI-49: Global Ctrl+Enter in workbench-controller.js must ignore events targeting textarea/input or when a modal is open.
        var wbJs = ReadGuiWebAsset("js", "domains", "pdf-workbench", "workbench-controller.js");

        var keyIdx = wbJs.IndexOf("onKeyDownHandler = (e) =>", StringComparison.Ordinal);
        Assert.True(keyIdx >= 0, "onKeyDownHandler not found in workbench-controller.js.");
        var keyEnd = wbJs.IndexOf("onDocClickHandler = (e) =>", keyIdx, StringComparison.Ordinal);
        var keySlice = keyEnd > keyIdx ? wbJs[keyIdx..keyEnd] : wbJs.Substring(keyIdx, Math.Min(300, wbJs.Length - keyIdx));

        Assert.Matches(new Regex(@"TEXTAREA|INPUT|isContentEditable|modal-backdrop|closest\s*\(", RegexOptions.IgnoreCase), keySlice);
    }

    [Fact]
    public void MediaLibrary_UsageModal_TearsDownCaptureListener_AndRefreshUsesSeqGuard()
    {
        // GUI-50 & GUI-51: openAssetUsageModal must clean up prior capture keydown listener; refreshLibrary must use a monotonic sequence guard.
        var mediaJs = ReadGuiWebAsset("js", "domains", "media", "media-library.js");

        Assert.DoesNotMatch(new Regex(@"if\s*\(\s*existing\s*\)\s*existing\.remove\(\)"), mediaJs);

        var refreshIdx = mediaJs.IndexOf("const refreshLibrary", StringComparison.Ordinal);
        Assert.True(refreshIdx >= 0, "refreshLibrary not found in media-library.js.");
        var refreshSlice = mediaJs.Substring(refreshIdx, Math.Min(600, mediaJs.Length - refreshIdx));
        Assert.Matches(new Regex(@"\+\+\w*(seq|Seq|reqId|ReqId|token|Token)"), refreshSlice);
    }

    [Fact]
    public void MediaLibrary_DeleteRequiresConfirmation_AndSearchUpdatesGalleryOnly()
    {
        // GUI-52 & GUI-53: Destructive vault delete must confirm first; #ml-search input must not invoke full render().
        var mediaJs = ReadGuiWebAsset("js", "domains", "media", "media-library.js");

        var delIdx = mediaJs.IndexOf("[data-ml-del]", StringComparison.Ordinal);
        Assert.True(delIdx >= 0, "[data-ml-del] handler not found in media-library.js.");
        var delSlice = mediaJs.Substring(delIdx, Math.Min(600, mediaJs.Length - delIdx));
        Assert.Matches(new Regex(@"openConfirmModal|confirmDelete|confirm\s*\(", RegexOptions.IgnoreCase), delSlice);

        var searchIdx = mediaJs.IndexOf("#ml-search", StringComparison.Ordinal);
        var listenerIdx = mediaJs.IndexOf("querySelector(\"#ml-search\")?.addEventListener(\"input\"", StringComparison.Ordinal);
        Assert.True(listenerIdx >= 0 && searchIdx >= 0, "#ml-search input listener not found in media-library.js.");
        var listenerSlice = mediaJs.Substring(listenerIdx, Math.Min(350, mediaJs.Length - listenerIdx));
        Assert.DoesNotMatch(new Regex(@"\brender\s*\(\s*\)\s*;"), listenerSlice);
    }

    [Fact]
    public void Analytics_ExamExportMatchesDueGuard_LoadChecksActive_AndHandlesInvalidTargetDate()
    {
        // GUI-54, GUI-55, GUI-56:
        // - #btnExportReviewPackExam must disable when dueTodayCount === 0 (not totalCards === 0).
        // - loadData() must guard render() with `if (active)` after async RPCs.
        // - Exam target countdown must guard against NaN targetMs.
        var anJs = ReadGuiWebAsset("js", "domains", "analytics", "analytics-view.js");

        // GUI-54
        var examBtnIdx = anJs.IndexOf("id=\"btnExportReviewPackExam\"", StringComparison.Ordinal);
        Assert.True(examBtnIdx >= 0, "btnExportReviewPackExam not found in analytics-view.js.");
        var examBtnLine = anJs.Substring(Math.Max(0, examBtnIdx - 40), Math.Min(220, anJs.Length - Math.Max(0, examBtnIdx - 40)));
        Assert.DoesNotContain("totalCards === 0", examBtnLine, StringComparison.Ordinal);
        Assert.Contains("dueTodayCount", examBtnLine, StringComparison.Ordinal);

        // GUI-55
        var loadIdx = anJs.IndexOf("const loadData", StringComparison.Ordinal);
        Assert.True(loadIdx >= 0, "loadData not found in analytics-view.js.");
        var loadEnd = anJs.IndexOf("const handleImportFilesPicker", loadIdx, StringComparison.Ordinal);
        var loadSlice = loadEnd > loadIdx ? anJs[loadIdx..loadEnd] : anJs[loadIdx..];
        Assert.Matches(new Regex(@"if\s*\(\s*!active\b|if\s*\(\s*active\s*&&|if\s*\(\s*active\s*\)\s*render"), loadSlice);

        // GUI-56
        var targetMsIdx = anJs.IndexOf("const targetMs = new Date(t.targetDateUtc).getTime()", StringComparison.Ordinal);
        Assert.True(targetMsIdx >= 0, "targetMs calculation not found in analytics-view.js.");
        var targetSlice = anJs.Substring(targetMsIdx, Math.Min(420, anJs.Length - targetMsIdx));
        Assert.Matches(new Regex(@"Number\.isFinite\s*\(\s*targetMs\s*\)|Number\.isNaN\s*\(\s*targetMs\s*\)|isNaN\s*\(\s*targetMs\s*\)"), targetSlice);
    }
}
