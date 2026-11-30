using Meloberry.Application.Abstractions;

namespace Meloberry.Cli.Hosting;

public sealed class EnvironmentSignalPolicy : ISignalPolicy
{
    public bool IsAutoSignalEnabled
    {
        get
        {
            var raw = Environment.GetEnvironmentVariable("MBY_SIGNAL");
            return string.Equals(raw, "1", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase);
        }
    }

    public string? DefaultSignalDirectory => null;
}
