namespace Meloberry.Domain.Drafting.Scaffolding;

public static class SpecOrderExpander
{
    public static IReadOnlyList<BlueprintSpecInstance> Expand(
        BlueprintComponent comp,
        IReadOnlyDictionary<string, IReadOnlySet<string>>? primarySubtypesByTopic = null,
        bool useGlobalIndexInId = false)
    {
        ArgumentNullException.ThrowIfNull(comp);

        var expanded = new List<BlueprintSpecInstance>();
        int globalIndex = 0;

        foreach (var sel in comp.Selections.Where(s => s.Enabled && !string.IsNullOrWhiteSpace(s.Topic)))
        {
            var topic = sel.Topic.Trim().ToLowerInvariant();
            int qty = Math.Clamp(sel.DesiredCount ?? 1, 1, 50);
            var subtypes = new List<string?>(qty);

            IReadOnlySet<string>? primarySet = null;
            primarySubtypesByTopic?.TryGetValue(topic, out primarySet);

            if (sel.ModeCounts is { Count: > 0 })
            {
                var orderedQuotas = primarySet is not null
                    ? sel.ModeCounts
                        .Where(kv => kv.Value > 0 && !string.IsNullOrWhiteSpace(kv.Key))
                        .OrderByDescending(kv => primarySet.Contains(kv.Key.Trim()))
                        .ToList()
                    : sel.ModeCounts
                        .Where(kv => kv.Value > 0 && !string.IsNullOrWhiteSpace(kv.Key))
                        .ToList();

                foreach (var kv in orderedQuotas)
                {
                    var sub = kv.Key.Trim();
                    for (int k = 0; k < kv.Value && subtypes.Count < qty; k++)
                        subtypes.Add(sub);
                }
            }

            if (subtypes.Count < qty && sel.Modes is { Count: > 0 })
            {
                var cleanModes = sel.Modes
                    .Where(m => !string.IsNullOrWhiteSpace(m))
                    .Select(m => m.Trim())
                    .ToList();

                if (primarySet is not null && cleanModes.Any(primarySet.Contains))
                    cleanModes = cleanModes.Where(primarySet.Contains).ToList();

                if (cleanModes.Count > 0)
                {
                    int idx = 0;
                    while (subtypes.Count < qty)
                    {
                        subtypes.Add(cleanModes[idx % cleanModes.Count]);
                        idx++;
                    }
                }
            }

            while (subtypes.Count < qty)
                subtypes.Add(null);

            for (int n = 1; n <= qty; n++)
            {
                globalIndex++;
                var idSuffix = useGlobalIndexInId ? globalIndex : n;
                expanded.Add(new BlueprintSpecInstance($"{topic}_{idSuffix}", topic, n, subtypes[n - 1]));
            }
        }

        return expanded;
    }
}
