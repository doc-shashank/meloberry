using System.Text.Json;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.CliTests;

[Collection("CwdTests")]
public sealed class CliPhase1And2RegressionTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_cli_phase1_2");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task Phase1_AppDataEmptyAndDualEnvConflict_FailValidation()
    {
        // VER-07: --app-data "" / --app-data-temp "" must fail rc=2 without touching LocalAppData
        foreach (var argv in new[]
        {
            new[] { "--app-data", "", "--version", "--json" },
            new[] { "--app-data", "   ", "--version", "--json" },
            new[] { "--app-data=", "--version", "--json" },
            new[] { "--app-data-temp", "", "--version", "--json" }
        })
        {
            var c = new TestConsole();
            var exit = await CliApplicationRunner.ExecuteAsync(argv, c);
            Assert.Equal(ExitCodes.ValidationError, exit);
            Assert.Contains("Cli.InvalidArgs", c.StandardError);
        }

        // VER-62 (env): MBY_APP_DATA + MBY_APP_DATA_TEMP set simultaneously fails rc=2 when no CLI override is given
        var prevFull = Environment.GetEnvironmentVariable("MBY_APP_DATA");
        var prevTemp = Environment.GetEnvironmentVariable("MBY_APP_DATA_TEMP");
        try
        {
            Environment.SetEnvironmentVariable("MBY_APP_DATA", _fx.SubDir("env_full"));
            Environment.SetEnvironmentVariable("MBY_APP_DATA_TEMP", _fx.SubDir("env_temp"));

            var cConflict = new TestConsole();
            var exitConflict = await CliApplicationRunner.ExecuteAsync(["--version", "--json"], cConflict);
            Assert.Equal(ExitCodes.ValidationError, exitConflict);
            Assert.Contains("Cli.InvalidArgs", cConflict.StandardError);

            // Explicit CLI override still resolves the dual-env conflict cleanly
            var cOverride = new TestConsole();
            var exitOverride = await CliApplicationRunner.ExecuteAsync(["--app-data", _fx.AppDataDir, "--version", "--json"], cOverride);
            Assert.Equal(ExitCodes.Success, exitOverride);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MBY_APP_DATA", prevFull);
            Environment.SetEnvironmentVariable("MBY_APP_DATA_TEMP", prevTemp);
        }
    }

    [Fact]
    public async Task Phase1_SessionCheckout_And_PathTypeGuards_ReturnValidationError()
    {
        var createC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "create", "--subject", "Security", "--topic", "Path Guards", "--title", "Phase1 CLI Test", "--json"], createC, _fx.AppDataDir));
        var sessionId = JsonDocument.Parse(createC.StandardOutput).RootElement.GetProperty("data").GetProperty("sessionId").GetString()!;

        // VER-04: session checkout into managed sessions dir -> rc=2 Session.ProtectedStorage
        var protectedTarget = Path.Combine(_fx.AppDataDir, "sessions", "checkout_inside_protected");
        var coProtectedC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["session", "checkout", sessionId, "-o", protectedTarget, "--json"], coProtectedC, _fx.AppDataDir));
        Assert.Contains("Session.ProtectedStorage", coProtectedC.StandardError);

        // VER-40: session checkout into existing regular file -> rc=2 Session.InvalidDirectory
        var regularFile = Path.Combine(_fx.SubDir("file_targets"), "existing.txt");
        await File.WriteAllTextAsync(regularFile, "not a directory");

        var checkoutFileC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["session", "checkout", sessionId, "-o", regularFile, "--json"], checkoutFileC, _fx.AppDataDir));
        Assert.Contains("Session.InvalidDirectory", checkoutFileC.StandardError);

        // VER-30: session save <dir> -> rc=2 (directory rejected as file path)
        var existingDir = _fx.SubDir("dir_as_session_json");
        var saveDirC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["session", "save", existingDir, "--json"], saveDirC, _fx.AppDataDir));
        Assert.Contains("Json.Invalid", saveDirC.StandardError);

        // VER-80: InspectPackageHandler (Studio) rejects 0-byte archive -> Validation Package.Invalid
        var emptyPkg = Path.Combine(_fx.SubDir("bad_pkgs"), "empty.mbypkg");
        await File.WriteAllBytesAsync(emptyPkg, []);
        using var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir);
        using var scope = sp.CreateScope();
        var inspectHandler = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Packaging.InspectPackageHandler>();
        var inspectBadRes = await inspectHandler.HandleAsync(new Meloberry.Application.Packaging.InspectPackageQuery(emptyPkg));
        Assert.False(inspectBadRes.IsSuccess);
        Assert.Contains("Package.Invalid", inspectBadRes.Error!.Code);
    }

    [Fact]
    public async Task Phase2_GlobalFlagEquals_QuietVerboseMutex_VersionAndHelpParity()
    {
        // VER-58: global flags with '=' return Cli.ParseError (not Cli.UnsupportedOption)
        foreach (var argv in new[]
        {
            new[] { "--version", "--json=true" },
            new[] { "--version", "--quiet=1", "--json" },
            new[] { "--version", "--verbose=true", "--json" }
        })
        {
            var c = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(argv, c, _fx.AppDataDir));
            Assert.Contains("Cli.ParseError", c.StandardError);
        }

        // VER-62: --quiet and --verbose are mutually exclusive globally
        var qvC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["spec", "--quiet", "--verbose", "--json"], qvC, _fx.AppDataDir));
        Assert.Contains("Cli.InvalidArgs", qvC.StandardError);

        // VER-60: -v / --version conflicts with -h / --help and rejects extra positionals consistently
        var vhC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["-v", "-h", "--json"], vhC, _fx.AppDataDir));
        Assert.Contains("Cli.InvalidArgs", vhC.StandardError);

        var helpVerC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["--help", "--version", "--json"], helpVerC, _fx.AppDataDir));
        Assert.Contains("Cli.InvalidArgs", helpVerC.StandardError);

        var verExtraC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["--version", "extra", "--json"], verExtraC, _fx.AppDataDir));
        Assert.Contains("Cli.InvalidArgs", verExtraC.StandardError);

        var shortVerExtraC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["-v", "extra", "--json"], shortVerExtraC, _fx.AppDataDir));
        Assert.Contains("Cli.InvalidArgs", shortVerExtraC.StandardError);

        // VER-59: --help rejects extra args and <cmd> <unknownSubcmd> --help returns Cli.UnknownCommand
        var helpExtraC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["session", "list", "extra_arg", "--help", "--json"], helpExtraC, _fx.AppDataDir));
        Assert.Contains("Cli.InvalidArgs", helpExtraC.StandardError);

        var unknownSubHelpC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["session", "unknown", "--help", "--json"], unknownSubHelpC, _fx.AppDataDir));
        Assert.Contains("Cli.UnknownCommand", unknownSubHelpC.StandardError);

        var presetUnknownHelpC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["preset", "bogus", "--help", "--json"], presetUnknownHelpC, _fx.AppDataDir));
        Assert.Contains("Cli.UnknownCommand", presetUnknownHelpC.StandardError);
    }

    [Fact]
    public async Task Phase2_LegacyAliasesRemoved_PerActionOptionScoping_PositionalArity_And_EmptyNumericOptions()
    {
        // VER-38, VER-82, VER-86: removed legacy aliases & GUI-only subcommands are rejected
        foreach (var argv in new[]
        {
            new[] { "session", "delete", "Session_000", "--json" },
            new[] { "session", "rename", "Session_000", "--title", "X", "--json" },
            new[] { "session", "pull", "Session_000", "-o", _fx.SubDir("p"), "--json" },
            new[] { "session", "rm", "Session_000", "--json" },
            new[] { "session", "census", "Session_000", "--json" },
            new[] { "session", "preset", "list", "--json" },
            new[] { "review", "exam", "ls", "--json" },
            new[] { "review", "exam", "delete", "Session_000", "--json" },
            new[] { "review", "exams", "--json" },
            new[] { "review", "status", "--json" },
            new[] { "pdf", "list", "--json" },
            new[] { "pdf", "delete", "Doc_000", "--json" },
            new[] { "pdf", "lint", "Doc_000", "--json" },
            new[] { "pdf", "masks", "list", "Fig_000", "--json" },
            new[] { "pdf", "index", "sample.pdf", "--json" },
            new[] { "pdf", "ocr", "Fig_000", "--json" },
            new[] { "pdf", "latex", "Fig_000", "--json" },
            new[] { "pdf", "config", "get", "--json" },
            new[] { "pdf", "model", "info", "--json" },
            new[] { "pdf", "cache", "status", "--json" }
        })
        {
            var c = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(argv, c, _fx.AppDataDir));
        }

        // VER-76, VER-86: per-action SubcommandDocs reject cross-subcommand options with Cli.UnsupportedOption
        foreach (var argv in new[]
        {
            new[] { "session", "list", "--title", "ignored", "--json" },
            new[] { "session", "update", "Session_000", "--all", "--json" },
            new[] { "preset", "list", "--force", "--json" },
            new[] { "pdf", "runtime", "status", "--provider", "cpu", "--json" }
        })
        {
            var c = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(argv, c, _fx.AppDataDir));
            Assert.Contains("Cli.UnsupportedOption", c.StandardError);
        }

        // VER-47, VER-75, VER-82, VER-86: strict positional arity checks
        foreach (var argv in new[]
        {
            new[] { "prime", "extra_arg", "--json" },
            new[] { "session", "taxonomy", "extra_arg", "--json" },
            new[] { "preset", "list", "extra_arg", "--json" },
            new[] { "pdf", "render", "Doc_000", "extra_arg", "--json" }
        })
        {
            var c = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(argv, c, _fx.AppDataDir));
            Assert.Contains("Cli.InvalidArgs", c.StandardError);
        }

        // Empty-string numeric options fail validation
        foreach (var argv in new[]
        {
            new[] { "session", "list", "--limit", "", "--json" },
            new[] { "review", "dashboard", "--days", "", "--json" }
        })
        {
            var c = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(argv, c, _fx.AppDataDir));
            Assert.Contains("Cli.InvalidArgs", c.StandardError);
        }
    }
}
