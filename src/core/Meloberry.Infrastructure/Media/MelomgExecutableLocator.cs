using System.Runtime.InteropServices;
using Meloberry.Infrastructure.Kernel;

namespace Meloberry.Infrastructure.Media;

/// <summary>
/// Locates standalone <c>melomg.exe</c> using deterministic precedence:
/// configured path / <c>MELOMG_EXE</c> / local &amp; sibling folders -> Windows registry -> <c>PATH</c>.
/// </summary>
internal static class MelomgExecutableLocator
{
    public const string MelomgExeName = "melomg.exe";
    private static readonly string[] MelomgPathNames = [MelomgExeName];

    private const string MelomgRegistryDiscoverySubKey = @"Software\Quartz Technologies\Melomg";
    private static readonly nint HkeyCurrentUser = new(unchecked((int)0x80000001));
    private static readonly nint HkeyLocalMachine = new(unchecked((int)0x80000002));
    private const uint RrfRtRegSz = 0x00000002u;
    private const uint RrfRtRegExpandSz = 0x00000004u;
    private const uint RrfSubkeyWow6464Key = 0x00010000u;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegGetValueW(
        nint hkey,
        string lpSubKey,
        string lpValue,
        uint dwFlags,
        out uint pdwType,
        char[]? pvData,
        ref uint pcbData);

    public static string? ResolveExecutablePath(
        string? configuredPath,
        string? baseDirectory = null,
        string? envExecutable = null,
        string? pathVariable = null,
        IReadOnlyList<string>? registryInstallDirectories = null)
    {
        // 1. Explicit configured path, MELOMG_EXE, and local/sibling MELOMG directories (before registry & PATH).
        var found = ExecutableResolver.Resolve(
            configuredPath,
            "MELOMG",
            MelomgExeName,
            MelomgPathNames,
            baseDirectory,
            envExecutable,
            pathVariable: null);

        if (found is not null)
            return found;

        // 2. Windows registry discovery (Software\Quartz Technologies\Melomg -> InstallDir).
        var candidateRegDirs = registryInstallDirectories ?? QueryWindowsRegistryInstallDirectories();
        foreach (var rawDir in candidateRegDirs)
        {
            if (string.IsNullOrWhiteSpace(rawDir))
                continue;

            var trimmed = rawDir.Trim().Trim('"');
            if (!Directory.Exists(trimmed))
                continue;

            var regExe = Path.Combine(trimmed, MelomgExeName);
            if (File.Exists(regExe))
                return Path.GetFullPath(regExe);
        }

        // 3. Fall back to PATH lookup.
        if (!string.IsNullOrWhiteSpace(pathVariable))
        {
            found = ExecutableResolver.Resolve(
                configuredPath: null,
                "MELOMG",
                MelomgExeName,
                MelomgPathNames,
                baseDirectory: baseDirectory,
                envExecutable: null,
                pathVariable: pathVariable);
        }

        return found;
    }

    private static IReadOnlyList<string> QueryWindowsRegistryInstallDirectories()
    {
        if (!OperatingSystem.IsWindows())
            return [];

        var dirs = new List<string>(2);
        AddIfPresent(dirs, TryReadRegistryString(HkeyCurrentUser, MelomgRegistryDiscoverySubKey, "InstallDir"));
        AddIfPresent(dirs, TryReadRegistryString(HkeyLocalMachine, MelomgRegistryDiscoverySubKey, "InstallDir"));
        return dirs;
    }

    private static void AddIfPresent(List<string> dirs, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            dirs.Add(value.Trim());
    }

    private static string? TryReadRegistryString(nint rootKey, string subKey, string valueName)
    {
        try
        {
            const uint flags = RrfRtRegSz | RrfRtRegExpandSz | RrfSubkeyWow6464Key;
            uint sizeBytes = 0;
            int status = RegGetValueW(rootKey, subKey, valueName, flags, out _, null, ref sizeBytes);
            if (status != 0 || sizeBytes < 2 || sizeBytes > 65536)
                return null;

            var buffer = new char[(sizeBytes / 2) + 1];
            status = RegGetValueW(rootKey, subKey, valueName, flags, out _, buffer, ref sizeBytes);
            if (status != 0)
                return null;

            int charCount = (int)(sizeBytes / 2);
            if (charCount > buffer.Length)
                charCount = buffer.Length;
            while (charCount > 0 && buffer[charCount - 1] == '\0')
                charCount--;

            return charCount > 0 ? new string(buffer, 0, charCount) : null;
        }
        catch
        {
            return null;
        }
    }
}
