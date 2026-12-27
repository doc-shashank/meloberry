using System.Diagnostics;
using Meloberry.Application.AgentBridge;
using Meloberry.Application.Kernel;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Packaging;
using Meloberry.Application.Workspaces;
using Meloberry.Application.Workspaces.Presets;
using Meloberry.Domain.Kernel;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests;

public sealed class Phase1SecurityAndIoGuardsTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_phase1_guards");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task PathConfinement_RejectsNtfsJunctionEscape_AcrossAllResolutionMethods()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var ws = _fx.SubDir("junction_ws");
        var outside = _fx.SubDir("outside_secret");
        var secretFile = Path.Combine(outside, "secret.md");
        await File.WriteAllTextAsync(secretFile, "TOP_SECRET_OUTSIDE_CONTENT");

        var junctionPath = Path.Combine(ws, "linked_out");
        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junctionPath}\" \"{outside}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using (var proc = Process.Start(psi)!)
        {
            await proc.WaitForExitAsync();
            Assert.Equal(0, proc.ExitCode);
        }

        try
        {
            Assert.False(PathConfinement.TryResolveInside(ws, "linked_out/secret.md", out _));
            Assert.False(PathConfinement.TryResolveInside(ws, "linked_out/nonexistent_tail.md", out _));
            Assert.False(PathConfinement.TryResolveInsideAllowingAbsolute(ws, Path.Combine(junctionPath, "secret.md"), out _));
            Assert.False(PathConfinement.TryResolveRelativeInsideRoot(ws, "linked_out/secret.md", ws, out _));

            // Junction targeting protected directory is also detected by IsSameOrInsideDirectory
            Assert.True(PathConfinement.IsSameOrInsideDirectory(outside, junctionPath));
            Assert.True(PathConfinement.IsSameOrInsideDirectory(outside, Path.Combine(junctionPath, "sub")));
        }
        finally
        {
            if (Directory.Exists(junctionPath))
                Directory.Delete(junctionPath, recursive: false);
        }
    }

    [Fact]
    public async Task JsonInputLoader_And_ExportPresetHandler_RejectDirectoriesAsFilePaths()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();

        var existingDir = _fx.SubDir("dir_as_file");

        // VER-30: JsonInputLoader (via CheckSessionReadinessHandler) rejects existing directory with Cli.InvalidPath (Validation)
        var readiness = scope.ServiceProvider.GetRequiredService<CheckSessionReadinessHandler>();
        var readRes = await readiness.HandleAsync(new CheckSessionReadinessQuery(Target: existingDir));
        Assert.False(readRes.IsSuccess);
        Assert.Equal("Cli.InvalidPath", readRes.Error!.Code);
        Assert.Equal(ErrorType.Validation, readRes.Error.Type);

        // VER-74: ExportPresetHandler rejects existing directory without writing <dir>.mbypreset
        var exportHandler = scope.ServiceProvider.GetRequiredService<ExportPresetHandler>();
        var ws = _fx.SubDir("ws_preset");
        var exportRes = await exportHandler.HandleAsync(new ExportPresetCommand(
            OutputFilePath: existingDir,
            WorkspacePath: ws));
        Assert.False(exportRes.IsSuccess);
        Assert.Equal(ErrorType.Validation, exportRes.Error!.Type);
        Assert.False(File.Exists(existingDir + ".mbypreset"));
    }

    [Fact]
    public async Task MbypkgReader_RejectsZeroByteCorruptArchives_DirectoryPackage_And_FileDestination()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();

        var inspect = scope.ServiceProvider.GetRequiredService<InspectPackageHandler>();
        var import = scope.ServiceProvider.GetRequiredService<ImportPackageHandler>();

        var ioDir = _fx.SubDir("pkg_io");
        var zeroFile = Path.Combine(ioDir, "empty.mbypkg");
        await File.WriteAllBytesAsync(zeroFile, []);
        var corruptFile = Path.Combine(ioDir, "corrupt.mbypkg");
        await File.WriteAllTextAsync(corruptFile, "not a zip archive at all");
        var existingFile = Path.Combine(ioDir, "blocker.txt");
        await File.WriteAllTextAsync(existingFile, "i am a regular file");

        var rZero = await inspect.HandleAsync(new InspectPackageQuery(zeroFile));
        Assert.False(rZero.IsSuccess);
        Assert.Equal("Package.Invalid", rZero.Error!.Code);
        Assert.Equal(ErrorType.Validation, rZero.Error.Type);

        var rCorrupt = await inspect.HandleAsync(new InspectPackageQuery(corruptFile));
        Assert.False(rCorrupt.IsSuccess);
        Assert.Equal("Package.Invalid", rCorrupt.Error!.Code);
        Assert.Equal(ErrorType.Validation, rCorrupt.Error.Type);

        var rDir = await inspect.HandleAsync(new InspectPackageQuery(ioDir));
        Assert.False(rDir.IsSuccess);
        Assert.Equal("Package.Invalid", rDir.Error!.Code);
        Assert.Equal(ErrorType.Validation, rDir.Error.Type);

        var rImpCorrupt = await import.HandleAsync(new ImportPackageCommand(corruptFile, existingFile));
        Assert.False(rImpCorrupt.IsSuccess);
        Assert.Equal(ErrorType.Validation, rImpCorrupt.Error!.Type);
    }

    [Fact]
    public async Task PullAndCheckout_RejectProtectedSessionsStorage_And_ExistingRegularFile()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();

        var createSession = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var checkout = scope.ServiceProvider.GetRequiredService<CheckoutAgentWorkbenchHandler>();
        var pull = scope.ServiceProvider.GetRequiredService<PullSessionMetadataHandler>();
        var storagePaths = scope.ServiceProvider.GetRequiredService<IStoragePathProvider>();

        var created = (await createSession.HandleAsync(new CreateManagedSessionCommand(Title: "Guard Test", Subject: "Security", Topic: "Guards"))).Value;

        // VER-04: pull into managed SessionsDirectory must fail with Session.ProtectedStorage
        var badPullProtected = await pull.HandleAsync(new PullSessionMetadataCommand(
            created.SessionId,
            Path.Combine(storagePaths.SessionsDirectory, "nested_pull")));
        Assert.False(badPullProtected.IsSuccess);
        Assert.Equal("Session.ProtectedStorage", badPullProtected.Error!.Code);
        Assert.Equal(ErrorType.Validation, badPullProtected.Error.Type);

        // VER-40: checkout & pull into existing regular file must return Session.InvalidDirectory (Validation, not IOException)
        var blockerFile = Path.Combine(_fx.SubDir("file_targets"), "existing.txt");
        await File.WriteAllTextAsync(blockerFile, "not a dir");

        var badCheckoutFile = await checkout.HandleAsync(new CheckoutAgentWorkbenchCommand(created.SessionId, blockerFile));
        Assert.False(badCheckoutFile.IsSuccess);
        Assert.Equal("Session.InvalidDirectory", badCheckoutFile.Error!.Code);
        Assert.Equal(ErrorType.Validation, badCheckoutFile.Error.Type);

        var badPullFile = await pull.HandleAsync(new PullSessionMetadataCommand(created.SessionId, blockerFile));
        Assert.False(badPullFile.IsSuccess);
        Assert.Equal("Session.InvalidDirectory", badPullFile.Error!.Code);
        Assert.Equal(ErrorType.Validation, badPullFile.Error.Type);
    }
}
