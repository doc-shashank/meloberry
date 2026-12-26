using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Workspaces;

public static class TaxonomyStatus
{
    public const string Active = "Active";
    public const string Orphaned = "Orphaned";
}

public sealed record TaxonomyTopicRecord(
    string Id,
    string SubjectId,
    string SubjectName,
    string Name,
    string NormalizedName,
    string Status,
    int ActiveSessionCount,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? OrphanedAtUtc = null);

public sealed record TaxonomySubjectRecord(
    string Id,
    string Name,
    string NormalizedName,
    string Status,
    int ActiveSessionCount,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? OrphanedAtUtc,
    IReadOnlyList<TaxonomyTopicRecord> Topics);

public sealed record ResolvedTaxonomyPair(
    string SubjectId,
    string SubjectName,
    string TopicId,
    string TopicName,
    bool SubjectCreated,
    bool TopicCreated,
    bool SubjectReactivated,
    bool TopicReactivated);

public sealed record TaxonomyPruneResult(
    int RemovedSubjectCount,
    int RemovedTopicCount);

public interface ITaxonomyRegistryStore
{
    Task<Result<ResolvedTaxonomyPair>> EnsureSubjectAndTopicAsync(
        string subject,
        string topic,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TaxonomySubjectRecord>> ListTaxonomyAsync(
        string? subjectFilter = null,
        string? statusFilter = null,
        CancellationToken cancellationToken = default);

    Task RefreshOrphanStatesAsync(CancellationToken cancellationToken = default);

    Task<TaxonomyPruneResult> PruneOrphansAsync(CancellationToken cancellationToken = default);
}
