using System.Text.Json;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure;
using Meloberry.Infrastructure.Kernel;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests;

public sealed class DomainAndOrderingTests
{
    [Fact]
    public void QuizQuestionReordering_SupportsExchangeShiftUpShiftDownInsertAndDelete()
    {
        var quiz = Quiz.Create("Set_1", "mcq", "C:\\temp\\Set_1").Value;
        for (int i = 1; i <= 6; i++)
            Assert.True(quiz.InsertQuestion(McqQuestion.CreateNew($"Q_{i}", quiz.Id, 1)).IsSuccess);

        // Shift forward: 2 -> 6 shifts 3,4,5,6 up to 2,3,4,5
        Assert.True(quiz.ReorderQuestion("Q_2", 6, ReorderMode.Shift).IsSuccess);
        Assert.Equal(["Q_1", "Q_3", "Q_4", "Q_5", "Q_6", "Q_2"], quiz.Questions.Select(q => q.Id).ToArray());

        // Shift backward: Q_2 (now at 6) -> 1 shifts items 1..5 down to 2..6
        Assert.True(quiz.ReorderQuestion("Q_2", 1, ReorderMode.Shift).IsSuccess);
        Assert.Equal(["Q_2", "Q_1", "Q_3", "Q_4", "Q_5", "Q_6"], quiz.Questions.Select(q => q.Id).ToArray());

        // Exchange: Q_2 (index 1) <-> Q_4 (index 4)
        Assert.True(quiz.ReorderQuestion("Q_2", 4, ReorderMode.Exchange).IsSuccess);
        Assert.Equal(["Q_4", "Q_1", "Q_3", "Q_2", "Q_5", "Q_6"], quiz.Questions.Select(q => q.Id).ToArray());

        // Insert at occupied index 2 -> shifts 2..6 down (n+1)
        Assert.True(quiz.InsertQuestion(McqQuestion.CreateNew("Q_NEW", quiz.Id, 1), 2).IsSuccess);
        Assert.Equal(["Q_4", "Q_NEW", "Q_1", "Q_3", "Q_2", "Q_5", "Q_6"], quiz.Questions.Select(q => q.Id).ToArray());

        // Delete middle item Q_1 (at index 3) -> shifts subsequent items up (n-1)
        Assert.True(quiz.DeleteQuestion("Q_1").IsSuccess);
        Assert.Equal(["Q_4", "Q_NEW", "Q_3", "Q_2", "Q_5", "Q_6"], quiz.Questions.Select(q => q.Id).ToArray());
        Assert.Equal([1, 2, 3, 4, 5, 6], quiz.Questions.Select(q => q.Index).ToArray());
    }

    [Fact]
    public void OutOfIndexBounds_ReturnedForComponentsQuestionsBlocksAndOptions()
    {
        var session = StudySession.Create("Session_1", "C:\\temp\\Session_1").Value;
        Assert.Equal("Index.OutOfIndexBounds", session.AddComponent("Component_1", "article", 2).Error!.Code);

        var comp = session.AddComponent("Component_1", "article").Value;
        Assert.Equal("Index.OutOfIndexBounds", comp.AddTextBlock("ArtComp_1", "Hello", 0).Error!.Code);
        Assert.Equal("Index.OutOfIndexBounds", comp.AddTextBlock("ArtComp_1", "Hello", 2).Error!.Code);

        var mcqComp = session.AddComponent("Component_2", "mcq").Value;
        var q = (McqQuestion)mcqComp.Quiz!.InsertQuestion(McqQuestion.CreateNew("Q_1", mcqComp.Quiz.Id, 1)).Value;
        Assert.Equal(4, q.MaxOptions);
        Assert.Equal("Index.OutOfIndexBounds", q.SetOption(5, "Out of bounds", null).Error!.Code);
    }

    [Fact]
    public void McqRules_Default4Options_ErrorOnShrink_AutoUnmarkPreviousOnSingleCorrect()
    {
        var q = McqQuestion.CreateNew("Q_1", "Set_1", 1);
        Assert.Equal(4, q.MaxOptions);

        Assert.True(q.SetOption(1, "A", null).IsSuccess);
        Assert.True(q.SetOption(2, "B", null).IsSuccess);
        Assert.True(q.SetOption(3, "C", null).IsSuccess);

        // Decreasing max options below populated option 3 must error (Conflict)
        var shrinkFail = q.SetMaxOptions(2);
        Assert.False(shrinkFail.IsSuccess);
        Assert.Equal(ErrorType.Conflict, shrinkFail.Error!.Type);

        // Single-correct markcorrect replaces previous selection
        Assert.True(q.MarkCorrect(1).IsSuccess);
        Assert.True(q.Options.Single(o => o.Index == 1).IsCorrect);

        Assert.True(q.MarkCorrect(2).IsSuccess);
        Assert.False(q.Options.Single(o => o.Index == 1).IsCorrect);
        Assert.True(q.Options.Single(o => o.Index == 2).IsCorrect);

        // tomultiple enables multiple correct answers
        q.ConvertToMultiple();
        Assert.True(q.MarkCorrect(1).IsSuccess);
        Assert.True(q.Options.Single(o => o.Index == 1).IsCorrect);
        Assert.True(q.Options.Single(o => o.Index == 2).IsCorrect);

        // Reverting to single while 2 correct fails
        Assert.Equal(ErrorType.Conflict, q.ConvertToSingle().Error!.Type);
    }

    [Fact]
    public void FlashcardAndLayoutBounds_EnforceDefaultsAndAllowedRanges()
    {
        var card = FlashcardQuestion.CreateNew("Q_1", "Set_1", 1);
        Assert.Equal(MediaPosition.TextBelowImage, card.Front.Position);
        Assert.Equal(MediaPosition.TextBelowImage, card.Back.Position);

        Assert.Equal(MediaPosition.TextAboveImage, card.SetSidePosition(FlashcardFace.Front, MediaPosition.TextAboveImage));
        Assert.Equal(MediaPosition.TextBelowImage, card.Back.Position);

        var profile = LayoutProfile.CreateDefault("mcq").Value;
        Assert.Equal("840", profile.GetValue("cardMaxWidthPx"));
        Assert.Equal("Layout.OutOfBounds", profile.SetProperty("cardMaxWidthPx", "5000").Error!.Code);
        Assert.Equal("Layout.OutOfBounds", profile.SetProperty("optionColumns", "3").Error!.Code);
        Assert.Equal("2", profile.SetProperty("optionColumns", "2").Value);
    }

    [Fact]
    public void QuizReplaceQuestionAt_ReassignsContainerIdOnReplacementQuestion()
    {
        var quiz = Quiz.Create("Set_Target", "mixed", "C:\\temp\\Set_Target").Value;
        Assert.True(quiz.InsertQuestion(McqQuestion.CreateNew("Q_Orig", quiz.Id, 1)).IsSuccess);

        var replacement = McqQuestion.CreateNew("Q_Replacement", "Set_ForeignContainer", 1);
        Assert.Equal("Set_ForeignContainer", replacement.ContainerId);

        var res = quiz.ReplaceQuestionAt("Q_Orig", replacement);
        Assert.True(res.IsSuccess, res.Error?.Description);
        var stored = Assert.Single(quiz.Questions);
        Assert.Equal("Q_Replacement", stored.Id);
        Assert.Equal("Set_Target", stored.ContainerId);
    }
}

public sealed class MonotonicIdGeneratorTests
{
    [Fact]
    public void RapidSequentialGeneration_ProducesZeroCollisionsAndExpectedPrefixes()
    {
        var generator = new MonotonicTimestampIdGenerator();
        var ids = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < 200; i++)
        {
            var sId = generator.NewSessionId();
            var cId = generator.NewComponentId();
            var aId = generator.NewArticleBlockId();
            var qzId = generator.NewQuizId();
            var qId = generator.NewQuestionId();

            Assert.StartsWith("Session_", sId);
            Assert.StartsWith("Component_", cId);
            Assert.StartsWith("ArtComp_", aId);
            Assert.StartsWith("Set_", qzId);
            Assert.StartsWith("Q_", qId);

            Assert.True(ids.Add(sId));
            Assert.True(ids.Add(cId));
            Assert.True(ids.Add(aId));
            Assert.True(ids.Add(qzId));
            Assert.True(ids.Add(qId));
        }

        Assert.Equal(1000, ids.Count);
    }

    [Fact]
    public async Task ConcurrentMultiInstanceGeneration_WithSharedAppDataLease_ProducesZeroCollisions()
    {
        var appDataDir = Path.Combine(Path.GetTempPath(), $"mby_lease_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(appDataDir);
        try
        {
            var opts = new MeloberryStorageOptions { AppDataDirectory = appDataDir };
            var generators = Enumerable.Range(0, 4)
                .Select(_ => new MonotonicTimestampIdGenerator(opts))
                .ToArray();

            var tasks = generators.Select(gen => Task.Run(() =>
            {
                var local = new List<string>(150);
                for (int i = 0; i < 150; i++)
                    local.Add(gen.NewQuestionId());
                return local;
            })).ToArray();

            var results = await Task.WhenAll(tasks);
            var allIds = results.SelectMany(x => x).ToList();
            Assert.Equal(600, allIds.Count);
            Assert.Equal(600, allIds.Distinct(StringComparer.Ordinal).Count());
            Assert.True(File.Exists(Path.Combine(appDataDir, ".mby_id_clock")));
        }
        finally
        {
            if (Directory.Exists(appDataDir))
                Directory.Delete(appDataDir, recursive: true);
        }
    }
}

public sealed class ReorganizationTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_reorg");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public void DomainTransferBlockAndQuestion_EnforceTypeSafetyBoundsAndExactOrder()
    {
        var session = StudySession.Create("Session_1", "C:\\temp\\Session_1").Value;
        var art1 = session.AddComponent("Component_1", "article").Value;
        var art2 = session.AddComponent("Component_2", "article").Value;
        var qzMcq = session.AddComponent("Component_3", "mcq").Value;
        var qzMixed = session.AddComponent("Component_4", "mixed").Value;

        var b1 = art1.AddTextBlock("ArtComp_1", "One").Value;
        var b2 = art1.AddTextBlock("ArtComp_2", "Two").Value;
        var b3 = art2.AddTextBlock("ArtComp_3", "Three").Value;

        var sameRes = session.TransferBlock(b1.Id, art1.Id, art1.Id, art1.ArticleBlocks.Count + 1);
        Assert.True(sameRes.IsSuccess);
        Assert.Equal([b2.Id, b1.Id], art1.ArticleBlocks.Select(b => b.Id).ToArray());

        var xferBlock = session.TransferBlock(b1.Id, art1.Id, art2.Id, 1);
        Assert.True(xferBlock.IsSuccess);
        Assert.Equal(1, xferBlock.Value);
        Assert.Equal([b2.Id], art1.ArticleBlocks.Select(b => b.Id).ToArray());
        Assert.Equal([b1.Id, b3.Id], art2.ArticleBlocks.Select(b => b.Id).ToArray());
        Assert.Equal(art2.Id, b1.ComponentId);

        var fc = qzMixed.Quiz!.InsertQuestion(FlashcardQuestion.CreateNew("Q_1", qzMixed.Quiz.Id, 1)).Value;
        var mcq = qzMixed.Quiz!.InsertQuestion(McqQuestion.CreateNew("Q_2", qzMixed.Quiz.Id, 1)).Value;
        var mismatch = session.TransferQuestion(fc.Id, qzMixed.Id, qzMcq.Id);
        Assert.False(mismatch.IsSuccess);
        Assert.Equal("Quiz.QuestionTypeMismatch", mismatch.Error!.Code);
        Assert.Equal(2, qzMixed.Quiz.Questions.Count);
        Assert.Empty(qzMcq.Quiz!.Questions);

        var okQ = session.TransferQuestion(mcq.Id, qzMixed.Id, qzMcq.Id, 1);
        Assert.True(okQ.IsSuccess);
        Assert.Equal(qzMcq.Quiz.Id, mcq.ContainerId);
        Assert.Single(qzMcq.Quiz.Questions);
        Assert.Single(qzMixed.Quiz.Questions);

        Assert.Equal("Reorder.CountMismatch", session.ReorderComponentsExact([art1.Id]).Error!.Code);
        Assert.Equal("Reorder.DuplicateId", session.ReorderComponentsExact([art1.Id, art1.Id, qzMcq.Id, qzMixed.Id]).Error!.Code);
        Assert.Equal("Reorder.UnknownId", session.ReorderComponentsExact([art1.Id, art2.Id, qzMcq.Id, "Component_999"]).Error!.Code);
        Assert.True(session.ReorderComponentsExact([qzMixed.Id, art2.Id, art1.Id, qzMcq.Id]).IsSuccess);
        Assert.Equal([1, 2, 3, 4], session.Components.Select(c => c.Index).ToArray());
    }

    [Fact]
    public async Task ApplyAt_InsertsBlockAtRequestedIndex_EndToEnd()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        var initialJson = """
        {
          "kind": "session",
          "name": "Reorg Lab",
          "components": [
            {
              "kind": "article",
              "ref": "art-a",
              "title": "Article A",
              "blocks": [
                { "kind": "text", "ref": "blk-1", "text": "Block 1" },
                { "kind": "text", "ref": "blk-2", "text": "Block 2" }
              ]
            }
          ]
        }
        """;

        var createRes = await apply.HandleAsync(new ApplySpecCommand(null, null, initialJson, _fx.WorkDir));
        Assert.True(createRes.IsSuccess);
        var wsId = createRes.Value.TargetId;

        var appendBlock = """{"blocks":[{"kind":"text","ref":"blk-inserted","text":"Inserted at 2"}]}""";
        var applyAtRes = await apply.HandleAsync(new ApplySpecCommand($"{wsId}#art-a", null, appendBlock, InsertAtIndex: 2));
        Assert.True(applyAtRes.IsSuccess);

        var loaded = (await repo.FindSessionAsync(wsId))!.Session;
        var artA = loaded.Components.Single(c => c.RefKey == "art-a");
        Assert.Equal(["blk-1", "blk-inserted", "blk-2"], artA.ArticleBlocks.Select(b => b.RefKey!).ToArray());
    }

    [Fact]
    public void CriticalHighRegressions_DomainInvariantsAndScaffolding()
    {
        // 1. IndexedListReorderer: null ID returns Reorder.UnknownId without mutating indices
        var session = StudySession.Create("Session_reorder_test", "C:\\temp\\Session_reorder_test").Value;
        var c1 = session.AddComponent("Component_1", "article").Value;
        var c2 = session.AddComponent("Component_2", "article").Value;
        var nullRes = session.ReorderComponentsExact(["Component_2", null!]);
        Assert.False(nullRes.IsSuccess);
        Assert.Equal("Reorder.UnknownId", nullRes.Error!.Code);
        Assert.Equal(1, c1.Index);
        Assert.Equal(2, c2.Index);

        // 2. SessionComponent: Tier-2 per-spec overrides accepted on Article & Quiz
        var artOverride = c1.SetLayoutOverride("hotspotPinSizePx", "30");
        Assert.True(artOverride.IsSuccess, artOverride.Error?.Description);
        var quizComp = session.AddComponent("Component_3", "mixed").Value;
        var quizOverride = quizComp.SetLayoutOverride("bucketColumns", "3");
        Assert.True(quizOverride.IsSuccess, quizOverride.Error?.Description);

        // 3. Phase3Payloads.ResolveHotspotsFromSidecar: blank sidecar label does not wildcard-match
        var blankBox = new Meloberry.Domain.ContentSpecs.Payloads.RelabelBox(0, "", [], 0.1, 0.1, 0.2, 0.2);
        var matchRes = Meloberry.Domain.ContentSpecs.Payloads.Phase3PayloadRules.ResolveHotspotsFromSidecar(
            [blankBox],
            [new Meloberry.Domain.ContentSpecs.Payloads.DiagramHotspotAnnotation("Aorta", "Main artery")]);
        Assert.False(matchRes.IsSuccess);
        Assert.Equal("DiagramExplore.UnmatchedHotspot", matchRes.Error!.Code);

        // 4. MarkdownSmartWrapper: {{blank}} template is not treated as raw JSON
        var wrapped = Meloberry.Domain.ContentSpecs.MarkdownSmartWrapper.SmartWrapSingleFragment(
            "fill-blank", null, "{{Mitral}} valve separates LA and LV.", null, null, null, out _);
        Assert.StartsWith(":::fill-blank", wrapped, StringComparison.Ordinal);

        // 5. Plan 2 Domain regressions: currency math spans, :: colon skip, ! match pairs, backtick fence
        var pipeCells = Meloberry.Domain.ContentSpecs.Payloads.Phase1PayloadRules.SplitPipeRow("| Item | Cost $50 | Discount <$100 |");
        Assert.Equal(3, pipeCells.Count);

        var annotations = Meloberry.Domain.ContentSpecs.Payloads.Phase3PayloadRules.ParseDiagramHotspotAnnotations("- std::vector: Dynamic array");
        Assert.True(annotations.IsSuccess, annotations.Error?.Description);
        Assert.Equal("std::vector", annotations.Value[0].Label);

        var matchPairs = Meloberry.Domain.ContentSpecs.Payloads.Phase3PayloadRules.ParseMatchLines("- !A :: Negation\n- B :: Value\n! Distractor");
        Assert.True(matchPairs.IsSuccess, matchPairs.Error?.Description);
        Assert.Equal(2, matchPairs.Value.Pairs.Count);
        Assert.Single(matchPairs.Value.Distractors);

        Assert.False(Meloberry.Domain.Kernel.MarkdownFenceHelper.TryOpenCodeFence("```inline code```", out _));
        Assert.True(Meloberry.Domain.Kernel.MarkdownFenceHelper.TryOpenCodeFence("```csharp", out _));
    }
}
