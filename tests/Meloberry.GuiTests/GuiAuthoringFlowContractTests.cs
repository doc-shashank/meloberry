using System.Text.RegularExpressions;
using Xunit;
using static Meloberry.GuiTests.GuiBugfixTestSupport;

namespace Meloberry.GuiTests;

/// <summary>
/// Phase 7 (RED-first) failing tests for GUI-37 through GUI-43:
/// Create flow crash, Organize Export button guard, PDF Workbench cancel closure, Export modal leak, Canvas CaseStudy &amp; rail drag.
/// </summary>
public sealed class GuiAuthoringFlowContractTests
{
    [Fact]
    public void CreateFlow_HasNoUndefinedTriggerAutoLocalSyncReference()
    {
        // GUI-37 [P0]: create-flow.js setStage() calls undefined triggerAutoLocalSync(true), throwing ReferenceError when leaving Organize.
        var createJs = ReadGuiWebAsset("js", "domains", "home-library", "create-flow.js");
        Assert.DoesNotContain("triggerAutoLocalSync", createJs, StringComparison.Ordinal);
    }

    [Fact]
    public void OrganizeBoard_ExportButtonClick_MatchesEnabledCondition()
    {
        // GUI-38: #org-next-finalize is enabled when components.length > 0; its click handler must NOT silently abort via isDraftReadyForFinalize().
        var orgJs = ReadGuiWebAsset("js", "domains", "authoring", "organize-board.js");

        var clickIdx = orgJs.IndexOf("#org-next-finalize", StringComparison.Ordinal);
        Assert.True(clickIdx >= 0, "#org-next-finalize not found in organize-board.js.");
        var listenerIdx = orgJs.IndexOf("querySelector(\"#org-next-finalize\")", StringComparison.Ordinal);
        Assert.True(listenerIdx >= 0, "#org-next-finalize click listener not found in organize-board.js.");
        var listenerSlice = orgJs.Substring(listenerIdx, Math.Min(220, orgJs.Length - listenerIdx));

        Assert.DoesNotContain("isDraftReadyForFinalize", listenerSlice, StringComparison.Ordinal);
    }

    [Fact]
    public void SpecModal_PdfWorkbenchCancel_ReopensViaLiveControllerNotStaleMutate()
    {
        // GUI-39: Canceling PDF Workbench from spec-modal must NOT call openSpecContentModal(..., mutate, onClosed) with the disposed Organize board's mutate closure.
        var specModalJs = ReadGuiWebAsset("js", "domains", "authoring", "spec-modal.js");

        var wbIdx = specModalJs.IndexOf("appState.openPdfWorkbench({", StringComparison.Ordinal);
        Assert.True(wbIdx >= 0, "appState.openPdfWorkbench call not found in spec-modal.js.");
        var wbSlice = specModalJs.Substring(wbIdx, Math.Min(700, specModalJs.Length - wbIdx));

        Assert.DoesNotContain("openSpecContentModal(targetCompId, targetSpecId, mutate, onClosed)", wbSlice, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportView_ReadinessModal_CleansUpCaptureKeydownListenerOnRemountAndDispose()
    {
        // GUI-40: openReadinessBlockingModal must invoke prior close() instead of raw existing.remove(), and renderExportView cleanup must tear it down.
        var exportJs = ReadGuiWebAsset("js", "domains", "authoring", "export-view.js");

        Assert.DoesNotMatch(new Regex(@"if\s*\(\s*existing\s*\)\s*existing\.remove\(\)"), exportJs);
    }

    [Fact]
    public void OrganizeCanvas_SupportsCaseStudyKindInAddRenameAndLabels()
    {
        // GUI-41: Canvas mode must support case-study/casestudy in onAddComponent (organize-board.js) and in organize-canvas.js labels/rename.
        var orgJs = ReadGuiWebAsset("js", "domains", "authoring", "organize-board.js");
        var canvasJs = ReadGuiWebAsset("js", "domains", "authoring", "organize-canvas.js");

        var addCompIdx = orgJs.IndexOf("onAddComponent: async (kind)", StringComparison.Ordinal);
        Assert.True(addCompIdx >= 0, "onAddComponent callback not found in organize-board.js.");
        var addCompSlice = orgJs.Substring(addCompIdx, Math.Min(380, orgJs.Length - addCompIdx));
        Assert.Matches(new Regex(@"case-?study", RegexOptions.IgnoreCase), addCompSlice);

        Assert.Matches(new Regex(@"case-?study", RegexOptions.IgnoreCase), canvasJs);
    }

    [Fact]
    public void OrganizeCanvas_RailDrag_CleansUpGhostAndListenersOnBlurAndDispose()
    {
        // GUI-42: attachRailDrag must handle window blur and register cleanup with dispose() so ghosts/listeners never leak.
        var canvasJs = ReadGuiWebAsset("js", "domains", "authoring", "organize-canvas.js");

        var dragIdx = canvasJs.IndexOf("const attachRailDrag", StringComparison.Ordinal);
        Assert.True(dragIdx >= 0, "attachRailDrag not found in organize-canvas.js.");
        var dragEnd = canvasJs.IndexOf("const renderRail", dragIdx, StringComparison.Ordinal);
        var dragSlice = dragEnd > dragIdx ? canvasJs[dragIdx..dragEnd] : canvasJs[dragIdx..];

        Assert.Contains("\"blur\"", dragSlice, StringComparison.Ordinal);
    }

    [Fact]
    public void OrganizeBoard_EmptyHint_ReferencesCanonicalCliNotRetiredMbyDraft()
    {
        // GUI-43: Empty card hint must not instruct users to run retired `mby draft`.
        var orgJs = ReadGuiWebAsset("js", "domains", "authoring", "organize-board.js");
        Assert.DoesNotContain("mby draft", orgJs, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PresetsMenu_WarnsWithConfirmModalBeforeOverwritingAuthoredContent()
    {
        var presetsJs = ReadGuiWebAsset("js", "domains", "authoring", "presets-menu.js");
        Assert.Contains("openConfirmModal", presetsJs, StringComparison.Ordinal);
        Assert.Contains("danger: true", presetsJs, StringComparison.Ordinal);
        Assert.Contains("Preset.OverwriteRequiresForce", presetsJs, StringComparison.Ordinal);
        Assert.Contains("force: true", presetsJs, StringComparison.Ordinal);
    }
}
