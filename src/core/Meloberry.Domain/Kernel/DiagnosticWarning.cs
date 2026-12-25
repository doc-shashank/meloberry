using System.Text.Json.Serialization;

namespace Meloberry.Domain.Kernel;

/// <summary>
/// Canonical structured warning emitted across draft sync, draft finalize, check, and build workflows.
/// </summary>
public sealed record DiagnosticWarning(
    string Code,
    string Message,
    string Severity = "Warning",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? TargetId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? ComponentId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? SpecId = null);
