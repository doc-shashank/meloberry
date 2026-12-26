using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs;

public sealed record GetSessionCensusQuery(string Address);

public sealed record SessionCensusResponse(
    string SessionId,
    string Title,
    StudySessionCensus Census);

public sealed class GetSessionCensusHandler(IWorkspaceEntityLintResolver entityResolver)
{
    public async Task<Result<SessionCensusResponse>> HandleAsync(
        GetSessionCensusQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (string.IsNullOrWhiteSpace(query.Address))
            return new Error("Census.InvalidAddress", "Session address cannot be empty.", ErrorType.Validation);

        var resolved = await entityResolver.ResolveEntityAsync(query.Address, cancellationToken);
        if (!resolved.IsSuccess)
        {
            if (await entityResolver.IsDraftOnlySessionAsync(query.Address, cancellationToken))
            {
                var baseSessionId = query.Address.Split('#')[0].Trim();
                return new Error(
                    "Session.NotPublished",
                    $"Session '{baseSessionId}' is still a draft and has not been finalized yet.",
                    ErrorType.Validation,
                    Hint: "Run 'mby draft finalize' first, or use 'mby check draft'.");
            }
            return new Error("Census.TargetNotFound", $"Target '{query.Address}' was not found.", ErrorType.NotFound);
        }

        var session = resolved.Value.Session ?? await entityResolver.FindSessionAsync(resolved.Value.WorkspaceId, cancellationToken);
        if (session is null)
            return new Error("Census.TargetNotFound", $"Session '{resolved.Value.WorkspaceId}' was not found.", ErrorType.NotFound);

        return Result<SessionCensusResponse>.Success(ComputeForSession(session));
    }

    public static SessionCensusResponse ComputeForSession(StudySession session) =>
        new(session.Id, session.Name, StudySessionCensusCalculator.Compute(session));
}
