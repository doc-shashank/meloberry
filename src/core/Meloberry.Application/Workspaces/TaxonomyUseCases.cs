using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Workspaces;

public sealed record ListTaxonomyQuery(
    string? SubjectFilter = null,
    string? StatusFilter = null);

public sealed class ListTaxonomyHandler(ITaxonomyRegistryStore store)
{
    public async Task<Result<IReadOnlyList<TaxonomySubjectRecord>>> HandleAsync(
        ListTaxonomyQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        string? status = string.IsNullOrWhiteSpace(query.StatusFilter)
            ? null
            : query.StatusFilter.Trim().ToLowerInvariant();
        if (status is not (null or "all" or "active" or "orphaned"))
        {
            return new Error(
                "Taxonomy.InvalidStatusFilter",
                $"Invalid taxonomy status filter '{query.StatusFilter}'. Allowed values: active, orphaned, all.",
                ErrorType.Validation);
        }

        await store.RefreshOrphanStatesAsync(cancellationToken);
        var items = await store.ListTaxonomyAsync(
            string.IsNullOrWhiteSpace(query.SubjectFilter) ? null : query.SubjectFilter.Trim(),
            status is "all" ? null : status,
            cancellationToken);
        return Result<IReadOnlyList<TaxonomySubjectRecord>>.Success(items);
    }
}

public sealed class PruneOrphanTaxonomyHandler(ITaxonomyRegistryStore store)
{
    public async Task<Result<TaxonomyPruneResult>> HandleAsync(CancellationToken cancellationToken = default)
    {
        await store.RefreshOrphanStatesAsync(cancellationToken);
        var res = await store.PruneOrphansAsync(cancellationToken);
        return Result<TaxonomyPruneResult>.Success(res);
    }
}
