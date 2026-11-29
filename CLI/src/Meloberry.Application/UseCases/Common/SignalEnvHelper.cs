namespace Meloberry.Application.UseCases.Common;

internal static class SignalEnvHelper
{
    public static bool IsSignalEnvEnabled()
    {
        var raw = Environment.GetEnvironmentVariable("MBY_SIGNAL");
        return string.Equals(raw, "1", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase);
    }
}
