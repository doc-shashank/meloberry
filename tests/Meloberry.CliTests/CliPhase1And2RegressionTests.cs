using System.Text.Json;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.TestSupport;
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
            new[] { "--app-data", "", "version", "--json" },
            new[] { "--app-data", "   ", "version", "--json" },
            new[] { "--app-data=", "version", "--json" },
            new[] { "--app-data-temp", "", "version", "--json" }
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
            var exitConflict = await CliApplicationRunner.ExecuteAsync(["version", "--json"], cConflict);
            Assert.Equal(ExitCodes.ValidationError, exitConflict);
            Assert.Contains("Cli.InvalidArgs", cConflict.StandardError);

            // Explicit CLI override still resolves the dual-env conflict cleanly
            var cOverride = new TestConsole();
            var exitOverride = await CliApplicationRunner.ExecuteAsync(["--app-data", _fx.AppDataDir, "version", "--json"], cOverride);
            Assert.Equal(ExitCodes.Success, exitOverride);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MBY_APP_DATA", prevFull);
            Environment.SetEnvironmentVariable("MBY_APP_DATA_TEMP", prevTemp);
        }
    }

    [Fact]
    public async Task Phase1_MediaAssetsPruneInUnrelatedCwd_FailsValidationAndPreservesAssets()
    {
        // VER-03: running media assets prune/list in an unrelated directory must NOT delete ./assets/*
        var unrelatedDir = _fx.SubDir("unrelated_cwd");
        var assetsDir = Path.Combine(unrelatedDir, "assets");
        Directory.CreateDirectory(assetsDir);
        var preciousFile = Path.Combine(assetsDir, "precious.png");
        await TestAssets.WritePngAsync(preciousFile);

        using var cwd = _fx.PushCwd(unrelatedDir);

        var listC = new TestConsole();
        var listExit = await CliApplicationRunner.ExecuteAsync(["media", "assets", "list", "--json"], listC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.ValidationError, listExit);
        Assert.Contains("Session.TargetRequired", listC.StandardError);

        var pruneC = new TestConsole();
        var pruneExit = await CliApplicationRunner.ExecuteAsync(["media", "assets", "prune", "--json"], pruneC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.ValidationError, pruneExit);
        Assert.Contains("Session.TargetRequired", pruneC.StandardError);
        Assert.True(File.Exists(preciousFile), "Precious file in unrelated CWD must never be deleted.");
    }

    [Fact]
    public async Task Phase1_SessionPullAndCheckout_And_PathTypeGuards_ReturnValidationError()
    {
        var createC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "create", "--subject", "Security", "--topic", "Path Guards", "--title", "Phase1 CLI Test", "--json"], createC, _fx.AppDataDir));
        var sessionId = JsonDocument.Parse(createC.StandardOutput).RootElement.GetProperty("data").GetProperty("sessionId").GetString()!;

        // VER-04: session pull into managed sessions dir -> rc=2 Session.ProtectedStorage
        var protectedTarget = Path.Combine(_fx.AppDataDir, "sessions", "pull_inside_protected");
        var pullProtectedC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["session", "pull", sessionId, "-o", protectedTarget, "--json"], pullProtectedC, _fx.AppDataDir));
        Assert.Contains("Session.ProtectedStorage", pullProtectedC.StandardError);

        // VER-40: session pull & checkout into existing regular file -> rc=2 Session.InvalidDirectory
        var regularFile = Path.Combine(_fx.SubDir("file_targets"), "existing.txt");
        await File.WriteAllTextAsync(regularFile, "not a directory");

        var pullFileC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["session", "pull", sessionId, "-o", regularFile, "--json"], pullFileC, _fx.AppDataDir));
        Assert.Contains("Session.InvalidDirectory", pullFileC.StandardError);

        var checkoutFileC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["session", "checkout", sessionId, "-o", regularFile, "--json"], checkoutFileC, _fx.AppDataDir));
        Assert.Contains("Session.InvalidDirectory", checkoutFileC.StandardError);

        // VER-30: prime prompt --blueprint <dir> -> rc=2 Cli.InvalidPath
        var existingDir = _fx.SubDir("blueprint_dir");
        var primeDirC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["prime", "prompt", "--blueprint", existingDir, "--json"], primeDirC, _fx.AppDataDir));
        Assert.Contains("Cli.InvalidPath", primeDirC.StandardError);

        // VER-74: preset export -o <dir> -> rc=2 Preset.InvalidInput (and no <dir>.mbypreset created)
        var presetOutDir = _fx.SubDir("preset_out_dir");
        var presetDirC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["preset", "export", "-o", presetOutDir, "--workspace", _fx.SubDir("ws_for_preset"), "--json"], presetDirC, _fx.AppDataDir));
        Assert.False(File.Exists(presetOutDir + ".mbypreset"));

        // VER-80: pkg inspect 0-byte archive -> rc=2 Package.Invalid
        var emptyPkg = Path.Combine(_fx.SubDir("bad_pkgs"), "empty.mbypkg");
        await File.WriteAllBytesAsync(emptyPkg, []);
        var inspectBadC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["pkg", "inspect", emptyPkg, "--json"], inspectBadC, _fx.AppDataDir));
        Assert.Contains("Package.Invalid", inspectBadC.StandardError);
    }

    [Fact]
    public async Task Phase2_GlobalFlagEquals_QuietVerboseMutex_VersionAndHelpParity()
    {
        // VER-58: global flags with '=' return Cli.ParseError (not Cli.UnsupportedOption)
        foreach (var argv in new[]
        {
            new[] { "version", "--json=true" },
            new[] { "version", "--quiet=1", "--json" },
            new[] { "version", "--verbose=true", "--json" }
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

        // VER-60: -v / --version conflicts with -h / help and rejects extra positionals & unsupported options consistently
        var vhC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["-v", "-h", "--json"], vhC, _fx.AppDataDir));
        Assert.Contains("Cli.InvalidArgs", vhC.StandardError);

        var helpVerC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["help", "--version", "--json"], helpVerC, _fx.AppDataDir));
        Assert.Contains("Cli.InvalidArgs", helpVerC.StandardError);

        var verExtraC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["version", "extra", "--json"], verExtraC, _fx.AppDataDir));
        Assert.Contains("Cli.InvalidArgs", verExtraC.StandardError);

        var shortVerExtraC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["-v", "extra", "--json"], shortVerExtraC, _fx.AppDataDir));
        Assert.Contains("Cli.InvalidArgs", shortVerExtraC.StandardError);

        // VER-59: help rejects extra args and <cmd> <unknownSubcmd> --help returns Cli.UnknownCommand
        var helpExtraC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["help", "prime", "docs", "extra_arg", "--json"], helpExtraC, _fx.AppDataDir));
        Assert.Contains("Cli.InvalidArgs", helpExtraC.StandardError);

        var unknownSubHelpC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["prime", "unknown", "--help", "--json"], unknownSubHelpC, _fx.AppDataDir));
        Assert.Contains("Cli.UnknownCommand", unknownSubHelpC.StandardError);

        var nestedUnknownHelpC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["pdf", "masks", "bogus", "--help", "--json"], nestedUnknownHelpC, _fx.AppDataDir));
        Assert.Contains("Cli.UnknownCommand", nestedUnknownHelpC.StandardError);
    }

    [Fact]
    public async Task Phase2_LegacyAliasesRemoved_PerActionOptionScoping_PositionalArity_And_EmptyNumericOptions()
    {
        // VER-38, VER-82, VER-86: removed legacy aliases are rejected
        foreach (var argv in new[]
        {
            new[] { "session", "delete", "Session_000", "--json" },
            new[] { "review", "exam", "ls", "--json" },
            new[] { "review", "exam", "delete", "Session_000", "--json" },
            new[] { "pdf", "list", "--json" },
            new[] { "pdf", "delete", "Doc_000", "--json" },
            new[] { "pdf", "lint", "Doc_000", "--json" },
            new[] { "pdf", "masks", "ls", "Fig_000", "--json" },
            new[] { "pdf", "masks", "remove", "Fig_000", "1", "--json" },
            new[] { "pdf", "masks", "delete", "Fig_000", "1", "--json" },
            new[] { "pdf", "config", "show", "--json" },
            new[] { "pdf", "model", "status", "--json" }
        })
        {
            var c = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(argv, c, _fx.AppDataDir));
        }

        // VER-76, VER-86: per-action SubcommandDocs reject inapplicable options on multi-level subcommands
        foreach (var argv in new[]
        {
            new[] { "draft", "comp", "rm", "a1", "--title", "ignored", "--json" },
            new[] { "draft", "spec", "rm", "a1", "s1", "--qty", "2", "--json" },
            new[] { "draft", "spec", "clone", "a1", "s1", "--clear", "--json" },
            new[] { "pdf", "model", "info", "--confidence", "0.5", "--json" },
            new[] { "pdf", "model", "reset", "--iou", "0.4", "--json" },
            new[] { "pdf", "config", "get", "--dpi", "200", "--json" },
            new[] { "pdf", "config", "reset", "--dpi", "200", "--json" },
            new[] { "pdf", "cache", "status", "--include-projects", "--json" }
        })
        {
            var c = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(argv, c, _fx.AppDataDir));
            Assert.Contains("Cli.UnsupportedOption", c.StandardError);
        }

        // VER-47, VER-75, VER-82, VER-86: strict positional arity checks
        var ws = _fx.SubDir("arity_ws");
        foreach (var argv in new[]
        {
            new[] { "draft", "spec", "add", "a1", "text", "extra_arg", "--workspace", ws, "--json" },
            new[] { "preset", "list", "extra_arg", "--json" },
            new[] { "review", "exam", "list", "extra_arg", "--json" },
            new[] { "review", "exam", "rm", "Session_000", "extra_arg", "--json" },
            new[] { "pdf", "ls", "extra_arg", "--json" },
            new[] { "pdf", "model", "info", "extra_arg", "--json" },
            new[] { "pdf", "model", "reset", "extra_arg", "--json" },
            new[] { "pdf", "config", "get", "extra_arg", "--json" },
            new[] { "pdf", "config", "reset", "extra_arg", "--json" },
            new[] { "pdf", "cache", "status", "extra_arg", "--json" },
            new[] { "pdf", "cache", "clear", "extra_arg", "--json" },
            new[] { "pdf", "masks", "list", "Fig_000", "extra_arg", "--json" },
            new[] { "pdf", "masks", "clear", "Fig_000", "extra_arg", "--json" },
            new[] { "pdf", "render", "Doc_000", "extra_arg", "--json" }
        })
        {
            var c = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(argv, c, _fx.AppDataDir));
            Assert.Contains("Cli.InvalidArgs", c.StandardError);
        }

        // Empty-string numeric options (VER-69 foundation in CliCommandHelpers) fail validation
        foreach (var argv in new[]
        {
            new[] { "session", "list", "--limit", "", "--json" },
            new[] { "media", "library", "--limit", "", "--json" },
            new[] { "pdf", "ls", "--limit", "", "--json" }
        })
        {
            var c = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(argv, c, _fx.AppDataDir));
            Assert.Contains("Cli.InvalidArgs", c.StandardError);
        }
    }
}
