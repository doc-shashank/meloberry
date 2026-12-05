using System.Text.Json;
using System.Text.Json.Serialization;
using Meloberry.Application.UseCases.Diagnostics;
using Meloberry.Application.UseCases.Drafts;
using Meloberry.Domain.Common;
using Meloberry.Domain.Drafts;
using Meloberry.Domain.Scaffolding;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests;

public sealed class PrimePromptAndReadinessTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_prime_prompt");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task PrimeAgentsMd_FiltersContainerCategories_And_DefaultsStandaloneQuizToMcq()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var prime = scope.ServiceProvider.GetRequiredService<GetPrimeGuideHandler>();

        // Standalone article filters out question topics (mcq), keeps blocks (link) and formats (markdown)
        var articleRes = await prime.HandleAsync(new GetPrimeGuideQuery(
            Topics: ["mcq", "link", "markdown"],
            Container: "article",
            Format: "agents-md"));
        Assert.True(articleRes.IsSuccess, articleRes.Error?.Description);
        Assert.NotNull(articleRes.Value.IncludedTopics);
        Assert.DoesNotContain("mcq", articleRes.Value.IncludedTopics);
        Assert.Contains("link", articleRes.Value.IncludedTopics);
        Assert.Contains("markdown", articleRes.Value.IncludedTopics);

        // Standalone quiz with omitted topics defaults to ["mcq"]
        var quizEmptyRes = await prime.HandleAsync(new GetPrimeGuideQuery(
            Topics: null,
            Container: "standaloneQuiz",
            Format: "agents-md"));
        Assert.True(quizEmptyRes.IsSuccess, quizEmptyRes.Error?.Description);
        Assert.Equal(["mcq"], quizEmptyRes.Value.IncludedTopics);

        // Standalone quiz with only block topics filters blocks out and falls back to mcq
        var quizOnlyBlocksRes = await prime.HandleAsync(new GetPrimeGuideQuery(
            Topics: ["text", "callout"],
            Container: "quiz",
            Format: "agents-md"));
        Assert.True(quizOnlyBlocksRes.IsSuccess, quizOnlyBlocksRes.Error?.Description);
        Assert.DoesNotContain("text", quizOnlyBlocksRes.Value.IncludedTopics!);
        Assert.DoesNotContain("callout", quizOnlyBlocksRes.Value.IncludedTopics!);
        Assert.Contains("mcq", quizOnlyBlocksRes.Value.IncludedTopics!);
    }

    [Fact]
    public async Task PrimePrompt_RendersAllThreeWorkflowModes_MelomgHint_AgentsMdNotice_And_5McqFallback()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var prime = scope.ServiceProvider.GetRequiredService<GetPrimeGuideHandler>();

        var ws = _fx.SubDir("prompt_ws");
        await File.WriteAllTextAsync(Path.Combine(ws, "AGENTS.md"), "# AGENTS");

        var jsonOpts = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
        };

        var blueprint = new WorkspaceDraftSnapshot(
            Container: BlueprintContainerKind.Session,
            Title: "Renal Physiology",
            Description: "GFR and tubular transport",
            WorkflowMode: DraftWorkflowMode.ClassicPrompt,
            WorkingDirectory: ws,
            UseMelomgForPdfs: true,
            Components:
            [
                new BlueprintComponent("a1", BlueprintComponentKind.Article, "Filtration",
                    [new BlueprintSelection("text", true, 1), new BlueprintSelection("callout", true, 1, Modes: ["clinical"])],
                    [
                        new BlueprintSpecInstance("text_1", "text", 1, null, new BlueprintContentSource(BlueprintContentMode.RawText, "Body")),
                        new BlueprintSpecInstance("callout_1", "callout", 1, "clinical", null)
                    ]),
                new BlueprintComponent("q1", BlueprintComponentKind.Quiz, "Empty Quiz", [], [])
            ]);

        var rawJson = JsonSerializer.Serialize(blueprint, jsonOpts);

        // ClassicPrompt
        var classic = await prime.HandleAsync(new GetPrimeGuideQuery(
            Format: "prompt",
            InlineBlueprintJson: rawJson,
            Mode: "classicPrompt"));
        Assert.True(classic.IsSuccess, classic.Error?.Description);
        Assert.Contains("AGENTS.md Ready", classic.Value.Guide);
        Assert.Contains("mby pdf extract <pdf>", classic.Value.Guide);
        Assert.Contains("Exact Sequence", classic.Value.Guide);
        Assert.Contains("5 `mcq`", classic.Value.Guide);
        Assert.False(string.IsNullOrWhiteSpace(classic.Value.PlainText));
        Assert.DoesNotContain("**", classic.Value.PlainText);
        Assert.NotNull(classic.Value.Readiness);
        Assert.False(classic.Value.Readiness!.IsReady);

        // Direct
        var direct = await prime.HandleAsync(new GetPrimeGuideQuery(
            Format: "prompt",
            InlineBlueprintJson: rawJson,
            Mode: "direct"));
        Assert.True(direct.IsSuccess, direct.Error?.Description);
        Assert.Contains("Direct Build Readiness", direct.Value.Guide);
        Assert.Contains("draft finalize", direct.Value.Guide);

        // LiveAgent (CLI-first mby draft + mby pdf)
        var live = await prime.HandleAsync(new GetPrimeGuideQuery(
            Format: "prompt",
            InlineBlueprintJson: rawJson,
            Mode: "liveAgent",
            CliPrefix: "mby",
            IncludeMelomgGuidance: true,
            MelomgRuntimeReady: false));
        Assert.True(live.IsSuccess, live.Error?.Description);
        Assert.Contains("Meloberry Live Agent Task", live.Value.Guide);
        Assert.Contains("mby draft batch", live.Value.Guide);
        Assert.Contains("mby check --readiness", live.Value.Guide);
        Assert.Contains("mby pdf install", live.Value.Guide);
        Assert.DoesNotContain("mby-pc.bat", live.Value.Guide);
        Assert.DoesNotContain("meloberry_apply_plan", live.Value.Guide);

        // When MELOMG is unavailable, prompt omits mby pdf instructions
        var liveNoMelomg = await prime.HandleAsync(new GetPrimeGuideQuery(
            Format: "prompt",
            InlineBlueprintJson: rawJson,
            Mode: "liveAgent",
            CliPrefix: "mby",
            IncludeMelomgGuidance: false));
        Assert.True(liveNoMelomg.IsSuccess);
        Assert.DoesNotContain("mby pdf", liveNoMelomg.Value.Guide);
    }

    [Fact]
    public async Task PrimePrompt_And_CheckReadiness_ReturnExactErrorTypesForMissingOrMalformedBlueprint()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var prime = scope.ServiceProvider.GetRequiredService<GetPrimeGuideHandler>();
        var readiness = scope.ServiceProvider.GetRequiredService<CheckDraftReadinessHandler>();

        var missingPath = Path.Combine(_fx.WorkDir, "does_not_exist.json");
        var pMissing = await prime.HandleAsync(new GetPrimeGuideQuery(Format: "prompt", BlueprintFilePath: missingPath));
        Assert.False(pMissing.IsSuccess);
        Assert.Equal("Json.FileNotFound", pMissing.Error!.Code);
        Assert.Equal(ErrorType.NotFound, pMissing.Error.Type);

        var pBad = await prime.HandleAsync(new GetPrimeGuideQuery(Format: "prompt", InlineBlueprintJson: "{bad json"));
        Assert.False(pBad.IsSuccess);
        Assert.Equal("Json.ParseError", pBad.Error!.Code);
        Assert.Equal(ErrorType.Validation, pBad.Error.Type);

        var rMissing = await readiness.HandleAsync(new CheckDraftReadinessQuery(BlueprintFilePath: missingPath));
        Assert.False(rMissing.IsSuccess);
        Assert.Equal(ErrorType.NotFound, rMissing.Error!.Type);

        var rBad = await readiness.HandleAsync(new CheckDraftReadinessQuery(InlineBlueprintJson: "{bad json"));
        Assert.False(rBad.IsSuccess);
        Assert.Equal(ErrorType.Validation, rBad.Error!.Type);
    }

    [Fact]
    public void PromptRenderer_ToPlainText_StripsMultiBacktickFencesWithoutLeavingLanguageTag()
    {
        const string md = """
            # Title

            ````markdown
            Inner ```code``` block
            ````
            """;

        var plain = Meloberry.Domain.Diagnostics.PromptRenderer.ToPlainText(md);
        Assert.DoesNotContain("````", plain);
        Assert.DoesNotContain("markdown", plain);
        Assert.Contains("Title", plain);
        Assert.Contains("Inner code block", plain);
    }
}
