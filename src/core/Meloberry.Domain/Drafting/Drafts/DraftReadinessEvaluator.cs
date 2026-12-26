using System.Text.Json;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.Drafting.Scaffolding;

namespace Meloberry.Domain.Drafting.Drafts;

public static class DraftReadinessEvaluator
{
    public static DraftReadinessReport Evaluate(IReadOnlyList<BlueprintComponent> components)
    {
        if (components.Count == 0)
            return new DraftReadinessReport(IsReady: false, TotalSpecs: 0, FilledSpecs: 0, MissingSpecs: 1, Components: []);

        var compReports = new List<DraftComponentReadiness>(components.Count);
        int totalSpecs = 0;
        int filledSpecs = 0;
        int missingSpecs = 0;
        bool allReady = true;

        foreach (var comp in components)
        {
            var items = comp.OrderedItems ?? [];

            if (items.Count == 0)
            {
                allReady = false;
                missingSpecs++;
                compReports.Add(new DraftComponentReadiness(
                    comp.Id,
                    comp.Title,
                    comp.Kind,
                    TotalSpecs: 0,
                    FilledSpecs: 0,
                    IsReady: false,
                    Specs: []));
                continue;
            }

            var specReports = new List<DraftSpecReadinessItem>(items.Count);
            int compFilled = 0;

            foreach (var inst in items)
            {
                var (isFilled, reason) = EvaluateSpecContent(inst);

                totalSpecs++;
                if (isFilled)
                {
                    filledSpecs++;
                    compFilled++;
                }
                else
                {
                    missingSpecs++;
                    allReady = false;
                }

                specReports.Add(new DraftSpecReadinessItem(
                    comp.Id,
                    comp.Title,
                    inst.Id,
                    inst.Topic,
                    inst.InstanceNumber,
                    inst.Subtype,
                    isFilled,
                    inst.Content?.Mode ?? BlueprintContentMode.None,
                    reason));
            }

            bool compReady = compFilled == items.Count;
            if (comp.Kind == BlueprintComponentKind.CaseStudy)
            {
                bool hasVignetteBlock = items.Any(i => ContentTopicCatalog.IsArticleBlockTopic(i.Topic));
                bool hasQuestion = items.Any(i => ContentTopicCatalog.IsQuizTopic(i.Topic));
                if (!hasVignetteBlock || !hasQuestion)
                {
                    compReady = false;
                    allReady = false;
                    missingSpecs++;
                }
            }

            compReports.Add(new DraftComponentReadiness(
                comp.Id,
                comp.Title,
                comp.Kind,
                TotalSpecs: items.Count,
                FilledSpecs: compFilled,
                IsReady: compReady,
                Specs: specReports));
        }

        return new DraftReadinessReport(
            IsReady: allReady && missingSpecs == 0,
            TotalSpecs: totalSpecs,
            FilledSpecs: filledSpecs,
            MissingSpecs: missingSpecs,
            Components: compReports);
    }

    public static bool IsSpecFilled(BlueprintSpecInstance inst) =>
        EvaluateSpecContent(inst).IsFilled;

    public static (bool IsFilled, string? Reason) EvaluateSpecContent(BlueprintSpecInstance inst)
    {
        var content = inst.Content;
        var mode = content?.Mode ?? BlueprintContentMode.None;
        var topicLower = inst.Topic.Trim().ToLowerInvariant();

        return mode switch
        {
            BlueprintContentMode.BodyFile => !string.IsNullOrWhiteSpace(content?.BodyFile)
                ? (true, null)
                : (false, "Body Markdown file path is empty."),
            BlueprintContentMode.Data => EvaluateJsonData(topicLower, content?.Data),
            _ => (false, "No content provided.")
        };
    }

    private static (bool IsFilled, string? Reason) EvaluateJsonData(string topicLower, JsonElement? data)
    {
        if (data is not { ValueKind: JsonValueKind.Object } obj)
            return (false, "Structured spec data object is missing.");

        if (!obj.EnumerateObject().Any())
            return (false, "Structured spec data object is empty.");

        return DomainContentSpecRegistry.TryGetByTopic(topicLower, out var descriptor)
            ? descriptor.EvaluateDraftDataReadiness(obj)
            : (true, null);
    }
}
