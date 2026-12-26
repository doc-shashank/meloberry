using System.Globalization;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.Kernel;
using Microsoft.Data.Sqlite;

namespace Meloberry.Infrastructure.Workspaces;

public sealed class SqliteTaxonomyRegistryStore(SqliteAppSettingsStore appRegistry) : ITaxonomyRegistryStore
{
    public async Task<Result<ResolvedTaxonomyPair>> EnsureSubjectAndTopicAsync(
        string subject,
        string topic,
        CancellationToken cancellationToken = default)
    {
        var subjectRes = TaxonomyNameValidator.ValidateRequired(subject, "Subject");
        if (!subjectRes.IsSuccess)
            return subjectRes.Error!;

        var topicRes = TaxonomyNameValidator.ValidateRequired(topic, "Topic");
        if (!topicRes.IsSuccess)
            return topicRes.Error!;

        string canonicalSubject = subjectRes.Value;
        string subjectKey = TaxonomyNameValidator.NormalizeKey(canonicalSubject);
        string canonicalTopic = topicRes.Value;
        string topicKey = TaxonomyNameValidator.NormalizeKey(canonicalTopic);
        string now = DateTimeOffset.UtcNow.ToString("O");

        await appRegistry.EnsureInitializedAsync(cancellationToken);
        await using var conn = await appRegistry.OpenConfiguredAppConnectionAsync(cancellationToken);
        await ExecAsync(conn, null, "PRAGMA synchronous = NORMAL;", cancellationToken);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);

        string subjectId;
        string resolvedSubjectName;
        bool subjectCreated = false;
        bool subjectReactivated = false;

        await using (var findSub = conn.CreateCommand())
        {
            findSub.Transaction = tx;
            findSub.CommandText = "SELECT Id, Name, Status FROM TaxonomySubjects WHERE NormalizedName = $key LIMIT 1;";
            findSub.Parameters.AddWithValue("$key", subjectKey);
            await using var r = await findSub.ExecuteReaderAsync(cancellationToken);
            if (await r.ReadAsync(cancellationToken))
            {
                subjectId = r.GetString(0);
                resolvedSubjectName = r.GetString(1);
                var existingStatus = r.GetString(2);
                subjectReactivated = string.Equals(existingStatus, TaxonomyStatus.Orphaned, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                subjectId = $"subj_{Guid.NewGuid():N}"[..17];
                resolvedSubjectName = canonicalSubject;
                subjectCreated = true;
            }
        }

        if (subjectCreated)
        {
            await ExecAsync(
                conn,
                tx,
                """
                INSERT INTO TaxonomySubjects (Id, Name, NormalizedName, Status, CreatedAtUtc, UpdatedAtUtc, OrphanedAtUtc)
                VALUES ($id, $name, $key, $status, $now, $now, NULL);
                """,
                cancellationToken,
                ("$id", subjectId),
                ("$name", resolvedSubjectName),
                ("$key", subjectKey),
                ("$status", TaxonomyStatus.Active),
                ("$now", now));
        }
        else if (subjectReactivated)
        {
            await ExecAsync(
                conn,
                tx,
                """
                UPDATE TaxonomySubjects
                SET Status = $status,
                    UpdatedAtUtc = $now,
                    OrphanedAtUtc = NULL
                WHERE Id = $id;
                """,
                cancellationToken,
                ("$id", subjectId),
                ("$status", TaxonomyStatus.Active),
                ("$now", now));
        }

        string topicId;
        string resolvedTopicName;
        bool topicCreated = false;
        bool topicReactivated = false;

        await using (var findTopic = conn.CreateCommand())
        {
            findTopic.Transaction = tx;
            findTopic.CommandText = """
                SELECT Id, Name, Status
                FROM TaxonomyTopics
                WHERE SubjectId = $sid AND NormalizedName = $key
                LIMIT 1;
                """;
            findTopic.Parameters.AddWithValue("$sid", subjectId);
            findTopic.Parameters.AddWithValue("$key", topicKey);
            await using var r = await findTopic.ExecuteReaderAsync(cancellationToken);
            if (await r.ReadAsync(cancellationToken))
            {
                topicId = r.GetString(0);
                resolvedTopicName = r.GetString(1);
                var existingStatus = r.GetString(2);
                topicReactivated = string.Equals(existingStatus, TaxonomyStatus.Orphaned, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                topicId = $"top_{Guid.NewGuid():N}"[..16];
                resolvedTopicName = canonicalTopic;
                topicCreated = true;
            }
        }

        if (topicCreated)
        {
            await ExecAsync(
                conn,
                tx,
                """
                INSERT INTO TaxonomyTopics (Id, SubjectId, Name, NormalizedName, Status, CreatedAtUtc, UpdatedAtUtc, OrphanedAtUtc)
                VALUES ($id, $sid, $name, $key, $status, $now, $now, NULL);
                """,
                cancellationToken,
                ("$id", topicId),
                ("$sid", subjectId),
                ("$name", resolvedTopicName),
                ("$key", topicKey),
                ("$status", TaxonomyStatus.Active),
                ("$now", now));
        }
        else if (topicReactivated)
        {
            await ExecAsync(
                conn,
                tx,
                """
                UPDATE TaxonomyTopics
                SET Status = $status,
                    UpdatedAtUtc = $now,
                    OrphanedAtUtc = NULL
                WHERE Id = $id;
                """,
                cancellationToken,
                ("$id", topicId),
                ("$status", TaxonomyStatus.Active),
                ("$now", now));
        }

        await tx.CommitAsync(cancellationToken);

        return new ResolvedTaxonomyPair(
            SubjectId: subjectId,
            SubjectName: resolvedSubjectName,
            TopicId: topicId,
            TopicName: resolvedTopicName,
            SubjectCreated: subjectCreated,
            TopicCreated: topicCreated,
            SubjectReactivated: subjectReactivated,
            TopicReactivated: topicReactivated);
    }

    public async Task<IReadOnlyList<TaxonomySubjectRecord>> ListTaxonomyAsync(
        string? subjectFilter = null,
        string? statusFilter = null,
        CancellationToken cancellationToken = default)
    {
        await appRegistry.EnsureInitializedAsync(cancellationToken);
        await using var conn = await appRegistry.OpenConfiguredAppConnectionAsync(cancellationToken);

        var subjectCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var topicCounts = new Dictionary<(string SubjectKey, string TopicKey), int>();

        await using (var countCmd = conn.CreateCommand())
        {
            countCmd.CommandText = "SELECT Subject, Topic FROM WorkspaceRegistry WHERE Subject != '' OR Topic != '';";
            await using var r = await countCmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                var rawSub = r.IsDBNull(0) ? string.Empty : r.GetString(0);
                var rawTop = r.IsDBNull(1) ? string.Empty : r.GetString(1);
                var sk = TaxonomyNameValidator.NormalizeKey(rawSub);
                if (string.IsNullOrEmpty(sk))
                    continue;

                subjectCounts[sk] = subjectCounts.GetValueOrDefault(sk) + 1;
                var tk = TaxonomyNameValidator.NormalizeKey(rawTop);
                if (!string.IsNullOrEmpty(tk))
                {
                    var pair = (sk, tk);
                    topicCounts[pair] = topicCounts.GetValueOrDefault(pair) + 1;
                }
            }
        }

        string? normalizedSubjectFilter = string.IsNullOrWhiteSpace(subjectFilter)
            ? null
            : TaxonomyNameValidator.NormalizeKey(subjectFilter);

        string? normalizedStatusFilter = string.IsNullOrWhiteSpace(statusFilter) ||
                                         string.Equals(statusFilter.Trim(), "all", StringComparison.OrdinalIgnoreCase)
            ? null
            : statusFilter.Trim();

        var topicsBySubjectId = new Dictionary<string, List<TaxonomyTopicRecord>>(StringComparer.Ordinal);
        var subjectMetaById = new Dictionary<string, (string Name, string NormalizedName)>(StringComparer.Ordinal);

        var rawSubjects = new List<(string Id, string Name, string NormalizedName, string Status, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? OrphanedAt)>();
        await using (var subCmd = conn.CreateCommand())
        {
            subCmd.CommandText = """
                SELECT Id, Name, NormalizedName, Status, CreatedAtUtc, UpdatedAtUtc, OrphanedAtUtc
                FROM TaxonomySubjects
                ORDER BY Name COLLATE NOCASE ASC;
                """;
            await using var r = await subCmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                var id = r.GetString(0);
                var name = r.GetString(1);
                var norm = r.GetString(2);
                subjectMetaById[id] = (name, norm);
                rawSubjects.Add((
                    id,
                    name,
                    norm,
                    r.GetString(3),
                    ParseTimestamp(r.GetString(4)),
                    ParseTimestamp(r.GetString(5)),
                    r.IsDBNull(6) ? null : ParseTimestamp(r.GetString(6))));
            }
        }

        await using (var topCmd = conn.CreateCommand())
        {
            topCmd.CommandText = """
                SELECT Id, SubjectId, Name, NormalizedName, Status, CreatedAtUtc, UpdatedAtUtc, OrphanedAtUtc
                FROM TaxonomyTopics
                ORDER BY Name COLLATE NOCASE ASC;
                """;
            await using var r = await topCmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                var id = r.GetString(0);
                var sid = r.GetString(1);
                var name = r.GetString(2);
                var norm = r.GetString(3);
                var status = r.GetString(4);
                var created = ParseTimestamp(r.GetString(5));
                var updated = ParseTimestamp(r.GetString(6));
                DateTimeOffset? orphaned = r.IsDBNull(7) ? null : ParseTimestamp(r.GetString(7));

                if (!subjectMetaById.TryGetValue(sid, out var sMeta))
                    continue;

                int activeCount = topicCounts.GetValueOrDefault((sMeta.NormalizedName, norm));
                if (normalizedStatusFilter is not null &&
                    !string.Equals(status, normalizedStatusFilter, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!topicsBySubjectId.TryGetValue(sid, out var list))
                {
                    list = [];
                    topicsBySubjectId[sid] = list;
                }

                list.Add(new TaxonomyTopicRecord(
                    Id: id,
                    SubjectId: sid,
                    SubjectName: sMeta.Name,
                    Name: name,
                    NormalizedName: norm,
                    Status: status,
                    ActiveSessionCount: activeCount,
                    CreatedAtUtc: created,
                    UpdatedAtUtc: updated,
                    OrphanedAtUtc: orphaned));
            }
        }

        var result = new List<TaxonomySubjectRecord>(rawSubjects.Count);
        foreach (var s in rawSubjects)
        {
            if (normalizedSubjectFilter is not null &&
                !string.Equals(s.NormalizedName, normalizedSubjectFilter, StringComparison.Ordinal))
                continue;

            var topics = topicsBySubjectId.TryGetValue(s.Id, out var tList) ? tList : [];
            if (normalizedStatusFilter is not null &&
                !string.Equals(s.Status, normalizedStatusFilter, StringComparison.OrdinalIgnoreCase) &&
                topics.Count == 0)
                continue;

            int activeCount = subjectCounts.GetValueOrDefault(s.NormalizedName);
            result.Add(new TaxonomySubjectRecord(
                Id: s.Id,
                Name: s.Name,
                NormalizedName: s.NormalizedName,
                Status: s.Status,
                ActiveSessionCount: activeCount,
                CreatedAtUtc: s.CreatedAt,
                UpdatedAtUtc: s.UpdatedAt,
                OrphanedAtUtc: s.OrphanedAt,
                Topics: topics));
        }

        return result;
    }

    public async Task RefreshOrphanStatesAsync(CancellationToken cancellationToken = default)
    {
        await appRegistry.EnsureInitializedAsync(cancellationToken);
        string now = DateTimeOffset.UtcNow.ToString("O");

        await using var conn = await appRegistry.OpenConfiguredAppConnectionAsync(cancellationToken);
        await ExecAsync(conn, null, "PRAGMA synchronous = NORMAL;", cancellationToken);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);

        var activeSubjects = new HashSet<string>(StringComparer.Ordinal);
        var activeTopics = new HashSet<(string SubjectKey, string TopicKey)>();

        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT Subject, Topic FROM WorkspaceRegistry WHERE Subject != '' OR Topic != '';";
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                var sk = TaxonomyNameValidator.NormalizeKey(r.IsDBNull(0) ? string.Empty : r.GetString(0));
                if (string.IsNullOrEmpty(sk))
                    continue;
                activeSubjects.Add(sk);

                var tk = TaxonomyNameValidator.NormalizeKey(r.IsDBNull(1) ? string.Empty : r.GetString(1));
                if (!string.IsNullOrEmpty(tk))
                    activeTopics.Add((sk, tk));
            }
        }

        var subjectRows = new List<(string Id, string NormalizedName, string Status)>();
        await using (var subCmd = conn.CreateCommand())
        {
            subCmd.Transaction = tx;
            subCmd.CommandText = "SELECT Id, NormalizedName, Status FROM TaxonomySubjects;";
            await using var r = await subCmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
                subjectRows.Add((r.GetString(0), r.GetString(1), r.GetString(2)));
        }

        var subjectNormById = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (id, norm, status) in subjectRows)
        {
            subjectNormById[id] = norm;
            bool isActive = activeSubjects.Contains(norm);
            string targetStatus = isActive ? TaxonomyStatus.Active : TaxonomyStatus.Orphaned;
            if (!string.Equals(status, targetStatus, StringComparison.OrdinalIgnoreCase))
            {
                await ExecAsync(
                    conn,
                    tx,
                    """
                    UPDATE TaxonomySubjects
                    SET Status = $status,
                        UpdatedAtUtc = $now,
                        OrphanedAtUtc = $orphanedAt
                    WHERE Id = $id;
                    """,
                    cancellationToken,
                    ("$id", id),
                    ("$status", targetStatus),
                    ("$now", now),
                    ("$orphanedAt", isActive ? null : now));
            }
        }

        var topicRows = new List<(string Id, string SubjectId, string NormalizedName, string Status)>();
        await using (var topCmd = conn.CreateCommand())
        {
            topCmd.Transaction = tx;
            topCmd.CommandText = "SELECT Id, SubjectId, NormalizedName, Status FROM TaxonomyTopics;";
            await using var r = await topCmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
                topicRows.Add((r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)));
        }

        foreach (var (id, sid, norm, status) in topicRows)
        {
            bool isActive = subjectNormById.TryGetValue(sid, out var subNorm) && activeTopics.Contains((subNorm, norm));
            string targetStatus = isActive ? TaxonomyStatus.Active : TaxonomyStatus.Orphaned;
            if (!string.Equals(status, targetStatus, StringComparison.OrdinalIgnoreCase))
            {
                await ExecAsync(
                    conn,
                    tx,
                    """
                    UPDATE TaxonomyTopics
                    SET Status = $status,
                        UpdatedAtUtc = $now,
                        OrphanedAtUtc = $orphanedAt
                    WHERE Id = $id;
                    """,
                    cancellationToken,
                    ("$id", id),
                    ("$status", targetStatus),
                    ("$now", now),
                    ("$orphanedAt", isActive ? null : now));
            }
        }

        await tx.CommitAsync(cancellationToken);
    }

    public async Task<TaxonomyPruneResult> PruneOrphansAsync(CancellationToken cancellationToken = default)
    {
        await RefreshOrphanStatesAsync(cancellationToken);
        await using var conn = await appRegistry.OpenConfiguredAppConnectionAsync(cancellationToken);
        await ExecAsync(conn, null, "PRAGMA synchronous = NORMAL;", cancellationToken);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);

        int removedTopics;
        await using (var delTopics = conn.CreateCommand())
        {
            delTopics.Transaction = tx;
            delTopics.CommandText = "DELETE FROM TaxonomyTopics WHERE Status = $orphaned;";
            delTopics.Parameters.AddWithValue("$orphaned", TaxonomyStatus.Orphaned);
            removedTopics = await delTopics.ExecuteNonQueryAsync(cancellationToken);
        }

        int removedSubjects;
        await using (var delSubjects = conn.CreateCommand())
        {
            delSubjects.Transaction = tx;
            delSubjects.CommandText = """
                DELETE FROM TaxonomySubjects
                WHERE Status = $orphaned
                  AND NOT EXISTS (SELECT 1 FROM TaxonomyTopics t WHERE t.SubjectId = TaxonomySubjects.Id);
                """;
            delSubjects.Parameters.AddWithValue("$orphaned", TaxonomyStatus.Orphaned);
            removedSubjects = await delSubjects.ExecuteNonQueryAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
        return new TaxonomyPruneResult(removedSubjects, removedTopics);
    }

    private static DateTimeOffset ParseTimestamp(string raw) =>
        DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto)
            ? dto
            : DateTimeOffset.UtcNow;

    private static async Task ExecAsync(
        SqliteConnection conn,
        SqliteTransaction? tx,
        string sql,
        CancellationToken ct,
        params (string Name, object? Value)[] parameters)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, val) in parameters)
            cmd.Parameters.AddWithValue(name, val ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
