namespace Meloberry.Domain.ContentSpecs;

public enum SpecContentMode
{
    None,
    Data,
    BodyFile
}

public sealed record SkippedSessionItem(
    string ComponentId,
    string? SpecId,
    string? Topic,
    string Code,
    string Reason);
