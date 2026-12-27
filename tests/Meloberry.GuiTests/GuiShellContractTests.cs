using System.Text.RegularExpressions;
using Xunit;
using static Meloberry.GuiTests.GuiBugfixTestSupport;

namespace Meloberry.GuiTests;

/// <summary>
/// Phase 5 (RED-first) failing tests for GUI-26 through GUI-32:
/// Shell chrome, analytics badge, settings modal lifecycle, workspace menu races, and notifications.
/// </summary>
public sealed class GuiShellContractTests
{
    [Fact]
    public void IndexHtml_TopbarAnalyticsButton_ContainsTopbarAnalyticsBadge()
    {
        // GUI-26: chrome.js updates $("topbarAnalyticsBadge"), which must exist inside #btnTopbarAnalytics in index.html.
        var html = ReadGuiWebAsset("index.html");
        Assert.Contains("id=\"topbarAnalyticsBadge\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void SettingsModal_ExportsCloseCleanupAndGuardsAllAsyncReopens()
    {
        // GUI-27 & GUI-32: settings-modal.js must export/use closeSettingsModal() cleaning up settingsUnsub,
        // guard async reopen() calls against closed/stale modal state, avoid reopen() on canceled file picker, and preserve scroll/details state.
        var js = ReadGuiWebAsset("js", "domains", "shell", "settings-modal.js");

        Assert.Matches(new Regex(@"\bfunction\s+closeSettingsModal\b|\bconst\s+closeSettingsModal\b"), js);

        // Canceling custom .onnx file dialog must not call reopen() unconditionally.
        var pickIdx = js.IndexOf("const pickCustomModel", StringComparison.Ordinal);
        Assert.True(pickIdx >= 0, "pickCustomModel not found in settings-modal.js.");
        var pickSlice = js.Substring(pickIdx, Math.Min(900, js.Length - pickIdx));
        Assert.DoesNotMatch(new Regex(@"if\s*\(\s*!res\?\.path\s*\)\s*\{\s*reopen\s*\(\s*\)\s*;"), pickSlice);

        // Close button / backdrop click must clean up settingsUnsub rather than only adding 'hidden'.
        var bindIdx = js.IndexOf("export function bindSettingsModalControls", StringComparison.Ordinal);
        Assert.True(bindIdx >= 0, "bindSettingsModalControls not found in settings-modal.js.");
        var bindSlice = js[bindIdx..];
        Assert.Contains("closeSettingsModal", bindSlice, StringComparison.Ordinal);

        // Preserve scroll position or <details> state across settings refresh (GUI-32).
        Assert.True(
            js.Contains("scrollTop", StringComparison.Ordinal) || js.Contains("settingsPdfAdvancedDetails", StringComparison.Ordinal) && js.Contains(".open", StringComparison.Ordinal),
            "GUI-32: settings-modal.js must preserve scrollTop and/or <details>.open state on refresh.");
    }

    [Fact]
    public void WorkspaceMenu_ReloadDraft_AwaitsSessionOpenBeforeToasting()
    {
        // GUI-28: main.js openManagedSessionForEdit must return a result and workspace-menu.js must await it before showing success toast.
        var mainJs = ReadGuiWebAsset("js", "main.js");
        var wsMenuJs = ReadGuiWebAsset("js", "domains", "shell", "workspace-menu.js");

        // main.js must not discard the Promise with `void openManagedSessionForEdit(id)` when wiring bindWorkspaceMenuControls.
        var bindIdx = mainJs.IndexOf("bindWorkspaceMenuControls(", StringComparison.Ordinal);
        Assert.True(bindIdx >= 0, "bindWorkspaceMenuControls call not found in main.js.");
        var bindSlice = mainJs.Substring(bindIdx, Math.Min(260, mainJs.Length - bindIdx));
        Assert.DoesNotContain("void openManagedSessionForEdit", bindSlice, StringComparison.Ordinal);

        var reloadIdx = wsMenuJs.IndexOf("btnMenuReloadDraft", StringComparison.Ordinal);
        Assert.True(reloadIdx >= 0, "btnMenuReloadDraft handler not found in workspace-menu.js.");
        var reloadSlice = wsMenuJs.Substring(reloadIdx, Math.Min(450, wsMenuJs.Length - reloadIdx));
        Assert.Matches(new Regex(@"await\s+onOpenSessionForEdit\s*\("), reloadSlice);
    }

    [Fact]
    public void WorkspaceMenu_SwitchSessionSubmenu_UsesSeqGuardAndClampsViewport()
    {
        // GUI-29: renderSwitchSessionMenu must guard async session.list with a sequence counter and clamp submenu left within window.innerWidth.
        var wsMenuJs = ReadGuiWebAsset("js", "domains", "shell", "workspace-menu.js");

        var renderIdx = wsMenuJs.IndexOf("const renderSwitchSessionMenu", StringComparison.Ordinal);
        Assert.True(renderIdx >= 0, "renderSwitchSessionMenu not found in workspace-menu.js.");
        var renderEnd = wsMenuJs.IndexOf("btnWorkspaceMenu", renderIdx, StringComparison.Ordinal);
        var renderSlice = renderEnd > renderIdx ? wsMenuJs[renderIdx..renderEnd] : wsMenuJs[renderIdx..];

        Assert.Matches(new Regex(@"\b(seq|reqId|switchSeq|menuSeq)\b"), renderSlice);

        var subIdx = wsMenuJs.IndexOf("btnMenuRecentWorkspaces", StringComparison.Ordinal);
        Assert.True(subIdx >= 0, "btnMenuRecentWorkspaces handler not found.");
        var subSlice = wsMenuJs.Substring(subIdx, Math.Min(900, wsMenuJs.Length - subIdx));
        Assert.Contains("window.innerWidth", subSlice, StringComparison.Ordinal);
    }

    [Fact]
    public void Chrome_UpdateChrome_SkipsNotificationRerenderOnPdfProgress()
    {
        // GUI-30: updateChrome must accept reason and skip rebuilding #notifList on high-frequency pdf-progress updates.
        var chromeJs = ReadGuiWebAsset("js", "domains", "shell", "chrome.js");

        var fnIdx = chromeJs.IndexOf("export function updateChrome(", StringComparison.Ordinal);
        Assert.True(fnIdx >= 0, "updateChrome not found in chrome.js.");
        var fnEnd = chromeJs.IndexOf("export function bindTitlebarDragAndMaximize", fnIdx, StringComparison.Ordinal);
        var fnBody = fnEnd > fnIdx ? chromeJs[fnIdx..fnEnd] : chromeJs[fnIdx..];

        Assert.Contains("pdf-progress", fnBody, StringComparison.Ordinal);
        Assert.Contains("notifications", fnBody, StringComparison.Ordinal);
    }

    [Fact]
    public void Notifications_OpeningPopover_PreservesUnreadState()
    {
        // GUI-31: Clicking #btnNotifications must not immediately mark all notifications read on open (keeping unread styling, per-item clicks, and Mark read functional).
        var notifJs = ReadGuiWebAsset("js", "domains", "shell", "notifications.js");

        var btnIdx = notifJs.IndexOf("btnNotifications", StringComparison.Ordinal);
        Assert.True(btnIdx >= 0, "btnNotifications handler not found in notifications.js.");
        var btnEnd = notifJs.IndexOf("btnNotifReadAll", btnIdx, StringComparison.Ordinal);
        var btnSlice = btnEnd > btnIdx ? notifJs[btnIdx..btnEnd] : notifJs[btnIdx..];

        Assert.DoesNotContain("unread: false", btnSlice, StringComparison.Ordinal);
    }
}
