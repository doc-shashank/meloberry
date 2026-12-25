namespace Meloberry.Application.Kernel;

public enum KernelDiagnosticSeverity
{
    Info,
    Warning,
    Error
}

public sealed record KernelDiagnosticEvent(
    DateTimeOffset TimestampUtc,
    KernelDiagnosticSeverity Severity,
    string Source,
    string Message,
    string? ExceptionType = null,
    string? ExceptionMessage = null);

public interface IKernelDiagnostics
{
    void Record(
        KernelDiagnosticSeverity severity,
        string source,
        string message,
        Exception? exception = null);

    IReadOnlyList<KernelDiagnosticEvent> GetRecentEvents();
}

public sealed class NullKernelDiagnostics : IKernelDiagnostics
{
    public static readonly NullKernelDiagnostics Instance = new();

    public void Record(
        KernelDiagnosticSeverity severity,
        string source,
        string message,
        Exception? exception = null)
    {
    }

    public IReadOnlyList<KernelDiagnosticEvent> GetRecentEvents() => [];
}
