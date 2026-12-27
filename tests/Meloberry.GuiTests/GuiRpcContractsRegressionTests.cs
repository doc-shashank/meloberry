using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.Workspaces;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Meloberry.GuiTests.GuiBugfixTestSupport;

namespace Meloberry.GuiTests;

/// <summary>
/// Phase 3 (RED-first) failing tests for GUI-13 through GUI-21:
/// C# JSON-RPC controller contracts, wire parameter parity, validation, and active-directory hygiene.
/// </summary>
public sealed class GuiRpcContractsRegressionTests
{
    [Fact]
    public void Frontend_SessionWorkbenchCheckout_UsesCanonicalCopySessionJson()
    {
        // GUI-13: Frontend must send canonical copySessionJson, never retired copyDraftSnapshot.
        var mainJs = ReadGuiWebAsset("js", "main.js");
        Assert.DoesNotContain("copyDraftSnapshot", mainJs, StringComparison.Ordinal);
        Assert.Contains("copySessionJson", mainJs, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Authoring_MoveSpecTo_MissingParamErrorNamesComponentId()
    {
        // GUI-14: move-spec-to error message must name 'componentId' (matching the parsed parameter), not 'sourceComponentId'.
        using var fixture = new WorkspaceTestFixture("mby_gui14_move_spec_to");
        var (provider, router, _, _, _) = CreateHost(fixture);

        await using (provider)
        {
            var res = await CallRpcAsync(router, "session.mutate", new
            {
                op = "move-spec-to",
                specId = "spec_1",
                targetComponentId = "comp_2"
            });

            Assert.False(res.GetProperty("ok").GetBoolean(), res.GetRawText());
            var msg = res.GetProperty("error").GetProperty("message").GetString() ?? string.Empty;
            Assert.DoesNotContain("sourceComponentId", msg, StringComparison.Ordinal);
            Assert.Contains("componentId", msg, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task SessionDelete_WhenDeletingActiveSession_ClearsActiveWorkspaceDirectory()
    {
        // GUI-15: Deleting the active session must reset IMutableWorkingDirectoryProvider so it never points at a deleted folder.
        using var fixture = new WorkspaceTestFixture("mby_gui15_delete_active_dir");
        var (provider, router, _, _, _) = CreateHost(fixture);

        await using (provider)
        {
            var createRes = await CallRpcAsync(router, "session.create", new
            {
                title = "Temporary Session",
                subject = "Biology",
                topic = "Cells"
            });
            Assert.True(createRes.GetProperty("ok").GetBoolean(), createRes.GetRawText());
            var sessionId = createRes.GetProperty("data").GetProperty("sessionId").GetString()!;
            var storageDir = createRes.GetProperty("data").GetProperty("storageDirectory").GetString()!;

            var workingDir = provider.GetRequiredService<IMutableWorkingDirectoryProvider>();
            Assert.Equal(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(storageDir)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(workingDir.ActiveDirectory)),
                ignoreCase: true);

            var delRes = await CallRpcAsync(router, "session.delete", new { sessionId });
            Assert.True(delRes.GetProperty("ok").GetBoolean(), delRes.GetRawText());

            Assert.NotEqual(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(storageDir)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(workingDir.ActiveDirectory)),
                StringComparer.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task SessionRename_ExplicitNullSubjectOrTopic_ReturnsValidationError_WhileOmittedPreserves()
    {
        // GUI-16: Explicitly sending subject: null or topic: null must fail validation rather than silently succeeding.
        using var fixture = new WorkspaceTestFixture("mby_gui16_rename_null_taxonomy");
        var (provider, router, _, _, _) = CreateHost(fixture);

        await using (provider)
        {
            var createRes = await CallRpcAsync(router, "session.create", new
            {
                title = "Original Title",
                subject = "Cardiology",
                topic = "Valves"
            });
            Assert.True(createRes.GetProperty("ok").GetBoolean(), createRes.GetRawText());
            var sessionId = createRes.GetProperty("data").GetProperty("sessionId").GetString()!;

            // Omitting subject/topic preserves existing taxonomy
            var keepRes = await CallRpcAsync(router, "session.rename", new
            {
                sessionId,
                title = "Renamed Title"
            });
            Assert.True(keepRes.GetProperty("ok").GetBoolean(), keepRes.GetRawText());
            Assert.Equal("Cardiology", keepRes.GetProperty("data").GetProperty("subject").GetString());
            Assert.Equal("Valves", keepRes.GetProperty("data").GetProperty("topic").GetString());

            // Explicit null subject must fail validation
            var nullSubjectRes = await CallRpcAsync(router, "session.rename", new
            {
                sessionId,
                title = "Renamed Again",
                subject = (string?)null
            });
            Assert.False(nullSubjectRes.GetProperty("ok").GetBoolean(),
                $"GUI-16: session.rename with explicit subject: null must fail validation, got: {nullSubjectRes.GetRawText()}");
            Assert.Equal("validation", nullSubjectRes.GetProperty("error").GetProperty("type").GetString());

            // Explicit null topic must fail validation
            var nullTopicRes = await CallRpcAsync(router, "session.rename", new
            {
                sessionId,
                title = "Renamed Again",
                topic = (string?)null
            });
            Assert.False(nullTopicRes.GetProperty("ok").GetBoolean(),
                $"GUI-16: session.rename with explicit topic: null must fail validation, got: {nullTopicRes.GetRawText()}");
            Assert.Equal("validation", nullTopicRes.GetProperty("error").GetProperty("type").GetString());
        }
    }

    [Fact]
    public async Task LayoutSet_AcceptsJsonNumberAndBooleanValuesMatchingBoundsCatalog()
    {
        // GUI-17: layout.set must accept JSON numeric and boolean values just like layout.save does.
        using var fixture = new WorkspaceTestFixture("mby_gui17_layout_set_types");
        var (provider, router, _, _, _) = CreateHost(fixture);

        await using (provider)
        {
            var intRes = await CallRpcAsync(router, "layout.set", new
            {
                targetType = "text",
                property = "cardMaxWidthPx",
                value = 720
            });
            Assert.True(intRes.GetProperty("ok").GetBoolean(),
                $"GUI-17: layout.set must accept JSON number for Integer layout property, got: {intRes.GetRawText()}");

            var boolRes = await CallRpcAsync(router, "layout.set", new
            {
                targetType = "text",
                property = "showTypeTab",
                value = false
            });
            Assert.True(boolRes.GetProperty("ok").GetBoolean(),
                $"GUI-17: layout.set must accept JSON boolean for Boolean layout property, got: {boolRes.GetRawText()}");
        }
    }

    [Fact]
    public async Task ExportControllers_InvalidOutputDirectory_ReturnTypedValidationError()
    {
        // GUI-18: session.export, pkg.exportCourse, and review.exportDeck must return typed validation errors (not Rpc.UnhandledException) on invalid export directories.
        using var fixture = new WorkspaceTestFixture("mby_gui18_export_dir_validation");
        var (provider, router, _, _, _) = CreateHost(fixture);

        await using (provider)
        {
            var createRes = await CallRpcAsync(router, "session.create", new
            {
                title = "Export Validation Session",
                subject = "Physics",
                topic = "Optics"
            });
            Assert.True(createRes.GetProperty("ok").GetBoolean(), createRes.GetRawText());
            var sessionId = createRes.GetProperty("data").GetProperty("sessionId").GetString()!;

            const string invalidDir = "bad\0export_dir";

            var sessionExportRes = await CallRpcAsync(router, "session.export", new
            {
                sessionId,
                exportTarget = "webApp",
                outputParentDirectory = invalidDir
            });
            Assert.False(sessionExportRes.GetProperty("ok").GetBoolean(), sessionExportRes.GetRawText());
            Assert.NotEqual("Rpc.UnhandledException", sessionExportRes.GetProperty("error").GetProperty("code").GetString());

            var courseExportRes = await CallRpcAsync(router, "pkg.exportCourse", new
            {
                sessionIds = new[] { sessionId },
                title = "Course",
                defaultExportDirectory = invalidDir
            });
            Assert.False(courseExportRes.GetProperty("ok").GetBoolean(), courseExportRes.GetRawText());
            Assert.NotEqual("Rpc.UnhandledException", courseExportRes.GetProperty("error").GetProperty("code").GetString());

            var reviewExportRes = await CallRpcAsync(router, "review.exportDeck", new
            {
                defaultExportDirectory = invalidDir
            });
            Assert.False(reviewExportRes.GetProperty("ok").GetBoolean(), reviewExportRes.GetRawText());
            Assert.NotEqual("Rpc.UnhandledException", reviewExportRes.GetProperty("error").GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task PdfMaskAdd_TwoPointPolygonWithoutDimensions_ReturnsInvalidParams()
    {
        // GUI-19: pdf.mask.add with < 3 polygon points and no box dimensions must fail with Rpc.InvalidParams instead of silently falling back to (0,0,0,0).
        using var fixture = new WorkspaceTestFixture("mby_gui19_mask_add_polygon");
        var (provider, router, _, _, _) = CreateHost(fixture);

        await using (provider)
        {
            var res = await CallRpcAsync(router, "pdf.mask.add", new
            {
                figureId = "Fig_nonexistent",
                polygon = new[]
                {
                    new[] { 10.0, 10.0 },
                    new[] { 20.0, 20.0 }
                }
            });

            Assert.False(res.GetProperty("ok").GetBoolean(), res.GetRawText());
            Assert.Equal("Rpc.InvalidParams", res.GetProperty("error").GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task PdfBatchApply_EmptyOrMalformedItems_ReturnsInvalidParams()
    {
        // GUI-20: pdf.workbench.batchApplyToSpec must validate items[] instead of silently skipping malformed entries.
        using var fixture = new WorkspaceTestFixture("mby_gui20_batch_items");
        var (provider, router, _, _, _) = CreateHost(fixture);

        await using (provider)
        {
            var malformedRes = await CallRpcAsync(router, "pdf.workbench.batchApplyToSpec", new
            {
                items = new object[]
                {
                    new { specTopic = "image" } // missing figureId
                }
            });

            Assert.False(malformedRes.GetProperty("ok").GetBoolean(), malformedRes.GetRawText());
            Assert.Equal("Rpc.InvalidParams", malformedRes.GetProperty("error").GetProperty("code").GetString());

            var nonObjectRes = await CallRpcAsync(router, "pdf.workbench.batchApplyToSpec", new
            {
                items = new object[] { "not-an-object" }
            });
            Assert.False(nonObjectRes.GetProperty("ok").GetBoolean(), nonObjectRes.GetRawText());
            Assert.Equal("Rpc.InvalidParams", nonObjectRes.GetProperty("error").GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task ReviewReconcile_GlobalScan_SkipsDamagedWorkspacesAndReportsSkippedCount()
    {
        // GUI-21: Global review.reconcile must skip sessions with Status == Damaged and report skippedDamagedWorkspaces.
        using var fixture = new WorkspaceTestFixture("mby_gui21_reconcile_damaged");
        var (provider, router, _, _, _) = CreateHost(fixture);

        await using (provider)
        {
            var healthyRes = await CallRpcAsync(router, "session.create", new
            {
                title = "Healthy Session",
                subject = "Anatomy",
                topic = "Thorax"
            });
            Assert.True(healthyRes.GetProperty("ok").GetBoolean(), healthyRes.GetRawText());

            var damagedRes = await CallRpcAsync(router, "session.create", new
            {
                title = "Damaged Session",
                subject = "Anatomy",
                topic = "Abdomen"
            });
            Assert.True(damagedRes.GetProperty("ok").GetBoolean(), damagedRes.GetRawText());
            var damagedId = damagedRes.GetProperty("data").GetProperty("sessionId").GetString()!;

            using (var scope = provider.CreateScope())
            {
                var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();
                await repo.MarkSessionDamagedAsync(damagedId, "Corrupted DB for test");
            }

            var reconcileRes = await CallRpcAsync(router, "review.reconcile");
            Assert.True(reconcileRes.GetProperty("ok").GetBoolean(), reconcileRes.GetRawText());

            var data = reconcileRes.GetProperty("data");
            Assert.Equal(1, data.GetProperty("scannedWorkspaces").GetInt32());
            Assert.True(data.TryGetProperty("skippedDamagedWorkspaces", out var skippedEl),
                $"GUI-21: Expected skippedDamagedWorkspaces property in review.reconcile response: {data.GetRawText()}");
            Assert.Equal(1, skippedEl.GetInt32());
        }
    }
}
