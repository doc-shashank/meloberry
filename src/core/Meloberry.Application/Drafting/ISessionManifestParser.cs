using Meloberry.Domain.Drafting.Drafts;

namespace Meloberry.Application.Drafting;

public sealed record SessionManifestParseResult(
    WorkspaceDraft? Draft,
    IReadOnlyList<DraftSpecValidationIssue> Issues);

public interface ISessionManifestParser
{
    Task<SessionManifestParseResult> ParseFileAsync(
        string manifestPath,
        string workspaceDirectory,
        CancellationToken cancellationToken = default);
}
