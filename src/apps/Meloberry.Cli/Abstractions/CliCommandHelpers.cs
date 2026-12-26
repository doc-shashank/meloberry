using System.Globalization;
using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Kernel;

namespace Meloberry.Cli.Abstractions;

internal static class CliCommandHelpers
{
    public static async Task<(string? FilePath, string? InlineJson, int? ErrorExit)> ReadJsonInputAsync(
        CliInvocationContext context,
        string fileOrDash)
    {
        if (string.Equals(fileOrDash, "-", StringComparison.Ordinal))
        {
            var text = (await context.Console.In.ReadToEndAsync(context.CancellationToken)).TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(text))
            {
                int err = CliResultExtensions.WriteValidationError(
                    context.Console,
                    "Cli.EmptyStdin",
                    "Expected JSON payload on stdin when passing '-'.",
                    context.GlobalOptions.Json);
                return (null, null, err);
            }
            return (null, text, null);
        }

        return (fileOrDash, null, null);
    }

    public static async Task<(string? FilePath, string? InlineJson, int? ErrorExit)> ReadOptionalJsonOptionAsync(
        CliInvocationContext context,
        string optionName)
    {
        var raw = context.GetOptionValue(optionName);
        if (string.IsNullOrWhiteSpace(raw))
            return (null, null, null);

        return await ReadJsonInputAsync(context, raw);
    }

    public static async Task<int> FinishAsync<T>(
        CliInvocationContext context, Task<Result<T>> task, Func<T, string> formatText)
    {
        var result = await task;
        if (!result.IsSuccess) return result.ToExitCode(context.Console, context.GlobalOptions.Json);
        WriteOutput(context, result.Value, formatText(result.Value));
        return ExitCodes.Success;
    }

    public static void WriteOutput<T>(CliInvocationContext context, T payload, string humanReadableText)
    {
        context.Console.Out.WriteLine(context.GlobalOptions.Json
            ? JsonSerializer.Serialize(new { success = true, data = payload }, MeloberryJsonOptions.CompactCamelCaseIgnoreNull)
            : humanReadableText);
    }

    public static bool TryGetOptionalNonEmptyOption(
        CliInvocationContext context,
        string optionName,
        out string? value,
        out int? errorExit)
    {
        value = null;
        errorExit = null;
        if (!context.NamedOptions.ContainsKey(optionName))
            return true;

        var raw = context.GetOptionValue(optionName);
        if (string.IsNullOrWhiteSpace(raw))
        {
            errorExit = CliResultExtensions.WriteValidationError(
                context.Console,
                "Cli.InvalidArgs",
                $"Option '--{optionName}' cannot be empty or whitespace.",
                context.GlobalOptions.Json);
            return false;
        }

        value = raw.Trim();
        return true;
    }

    public static bool RejectExplicitEmptyOption(
        CliInvocationContext context,
        string optionName,
        out int? errorExit) =>
        TryGetOptionalNonEmptyOption(context, optionName, out _, out errorExit);

    public static bool TryParseTimeoutOption(CliInvocationContext context, out int timeout, out int? errorExit)
    {
        timeout = 30;
        errorExit = null;
        if (!context.NamedOptions.ContainsKey("timeout"))
            return true;

        var rawTimeout = context.GetOptionValue("timeout");
        if (string.IsNullOrWhiteSpace(rawTimeout) || !int.TryParse(rawTimeout, NumberStyles.Integer, CultureInfo.InvariantCulture, out timeout) || timeout is < 5 or > 180)
        {
            errorExit = CliResultExtensions.WriteValidationError(
                context.Console,
                "Cli.InvalidArgs",
                $"Invalid --timeout '{rawTimeout}'. Pass integer seconds between 5 and 180.",
                context.GlobalOptions.Json);
            return false;
        }
        return true;
    }

    public static bool TryParsePositiveIntOption(CliInvocationContext context, string optionName, out int? value, out int? errorExit)
    {
        value = null;
        errorExit = null;
        if (!context.NamedOptions.ContainsKey(optionName))
            return true;

        var raw = context.GetOptionValue(optionName);
        if (string.IsNullOrWhiteSpace(raw) || !int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) || parsed < 1)
        {
            errorExit = CliResultExtensions.WriteValidationError(
                context.Console,
                "Cli.InvalidArgs",
                $"Invalid --{optionName} value '{raw}'. Pass a 1-based integer.",
                context.GlobalOptions.Json);
            return false;
        }

        value = parsed;
        return true;
    }

    public static bool TryParseBoundedIntOption(
        CliInvocationContext context,
        string optionName,
        int min,
        int max,
        int defaultValue,
        out int value,
        out int? errorExit)
    {
        value = defaultValue;
        errorExit = null;
        if (!context.NamedOptions.ContainsKey(optionName))
            return true;

        var raw = context.GetOptionValue(optionName);
        if (string.IsNullOrWhiteSpace(raw) || !int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) || value < min || value > max)
        {
            errorExit = CliResultExtensions.WriteValidationError(
                context.Console,
                "Cli.InvalidArgs",
                $"Invalid --{optionName} '{raw}'. Pass an integer between {min} and {max}.",
                context.GlobalOptions.Json);
            return false;
        }

        return true;
    }

    public static bool TryParseOptionalIntOption(
        CliInvocationContext context,
        string optionName,
        int min,
        int max,
        out int? value,
        out int? errorExit)
    {
        value = null;
        errorExit = null;
        if (!context.NamedOptions.ContainsKey(optionName))
            return true;

        var raw = context.GetOptionValue(optionName);
        if (string.IsNullOrWhiteSpace(raw) || !int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) || parsed < min || parsed > max)
        {
            errorExit = CliResultExtensions.WriteValidationError(
                context.Console,
                "Cli.InvalidArgs",
                $"Invalid --{optionName} '{raw}'. Pass an integer between {min} and {max}.",
                context.GlobalOptions.Json);
            return false;
        }

        value = parsed;
        return true;
    }

    public static bool TryParseOptionalDoubleOption(
        CliInvocationContext context,
        string optionName,
        double min,
        double max,
        out double? value,
        out int? errorExit)
    {
        value = null;
        errorExit = null;
        if (!context.NamedOptions.ContainsKey(optionName))
            return true;

        var raw = context.GetOptionValue(optionName);
        if (string.IsNullOrWhiteSpace(raw) || !double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) || !double.IsFinite(parsed) || parsed < min || parsed > max)
        {
            errorExit = CliResultExtensions.WriteValidationError(
                context.Console,
                "Cli.InvalidArgs",
                $"Invalid --{optionName} '{raw}'. Pass a number between {min} and {max}.",
                context.GlobalOptions.Json);
            return false;
        }

        value = parsed;
        return true;
    }

    public static bool TryParseConfidenceOption(CliInvocationContext context, out double? confidence, out int? errorExit)
    {
        confidence = null;
        errorExit = null;
        if (!context.NamedOptions.ContainsKey("confidence"))
            return true;

        var raw = context.GetOptionValue("confidence");
        if (string.IsNullOrWhiteSpace(raw) || !double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) || !double.IsFinite(parsed) || parsed < 0.05 || parsed > 0.99)
        {
            errorExit = CliResultExtensions.WriteValidationError(
                context.Console,
                "Cli.InvalidArgs",
                "Option '--confidence' must be a number between 0.05 and 0.99.",
                context.GlobalOptions.Json);
            return false;
        }

        confidence = parsed;
        return true;
    }
}
