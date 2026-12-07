using Meloberry.Domain.Drafts;

namespace Meloberry.Application.Abstractions;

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
