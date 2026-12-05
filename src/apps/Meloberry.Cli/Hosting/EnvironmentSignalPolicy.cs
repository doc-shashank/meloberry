using Meloberry.Application.Abstractions;

namespace Meloberry.Cli.Hosting;

public sealed class EnvironmentSignalPolicy : ISignalPolicy
{
    public bool IsAutoSignalEnabled
    {
        get
        {
            var raw = Environment.GetEnvironmentVariable("MBY_SIGNAL");
            if (string.IsNullOrWhiteSpace(raw))
                return true;
            return !string.Equals(raw.Trim(), "0", StringComparison.OrdinalIgnoreCase) &&
                   !string.Equals(raw.Trim(), "false", StringComparison.OrdinalIgnoreCase);
        }
    }

    public string? DefaultSignalDirectory
    {
        get
        {
            var raw = Environment.GetEnvironmentVariable("MBY_SIGNAL_DIR");
            return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
        }
    }
}
