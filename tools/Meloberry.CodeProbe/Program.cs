using System.Text;

namespace Meloberry.CodeProbe;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("[error] Missing subcommand. Expected 'vars' or 'rel'.");
            return 1;
        }

        var subcommand = args[0].Trim().ToLowerInvariant();
        var options = ParseOptions(args.Skip(1).ToArray(), out var error);
        if (error is not null)
        {
            Console.Error.WriteLine($"[error] {error}");
            return 1;
        }

        var repoRoot = options.TryGetValue("repo-root", out var rr) && !string.IsNullOrWhiteSpace(rr)
            ? Path.GetFullPath(rr)
            : Directory.GetCurrentDirectory();

        return subcommand switch
        {
            "vars" => SymbolProber.Run(repoRoot, options),
            "rel" => RelationshipProber.Run(repoRoot, options),
            _ => Fail($"Unknown subcommand: '{args[0]}'. Expected 'vars' or 'rel'.")
        };
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine($"[error] {message}");
        return 1;
    }

    private static Dictionary<string, string?> ParseOptions(string[] args, out string? error)
    {
        var map = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        error = null;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                error = $"Unexpected argument: '{arg}'";
                return map;
            }

            var key = arg[2..];
            if (key.Equals("json", StringComparison.OrdinalIgnoreCase))
            {
                map["json"] = "true";
                continue;
            }

            if (i + 1 >= args.Length)
            {
                error = $"Missing value for option '--{key}'.";
                return map;
            }

            map[key] = args[++i];
        }

        return map;
    }
}

internal static class ProbePathHelper
{
    public static string ResolveTargetPath(string repoRoot, string target)
    {
        var norm = target.Trim().ToLowerInvariant();
        return norm switch
        {
            "all" => Path.Combine(repoRoot, "src"),
            "domain" => Path.Combine(repoRoot, "src", "core", "Meloberry.Domain"),
            "application" => Path.Combine(repoRoot, "src", "core", "Meloberry.Application"),
            "infrastructure" => Path.Combine(repoRoot, "src", "core", "Meloberry.Infrastructure"),
            "cli" => Path.Combine(repoRoot, "src", "apps", "Meloberry.Cli"),
            "gui" => Path.Combine(repoRoot, "src", "apps", "Meloberry.Gui"),
            "melomg" => Path.Combine(repoRoot, "modules", "melomg", "src"),
            _ => Path.IsPathRooted(target) ? target : Path.Combine(repoRoot, target)
        };
    }

    public static List<string> EnumerateCsFiles(string targetPath)
    {
        if (File.Exists(targetPath))
        {
            return [Path.GetFullPath(targetPath)];
        }

        if (!Directory.Exists(targetPath))
        {
            return [];
        }

        var files = new List<string>();
        foreach (var file in Directory.EnumerateFiles(targetPath, "*.cs", SearchOption.AllDirectories))
        {
            if (IsExcludedBuildPath(file))
            {
                continue;
            }

            files.Add(Path.GetFullPath(file));
        }

        files.Sort(StringComparer.OrdinalIgnoreCase);
        return files;
    }

    public static bool IsExcludedBuildPath(string fullPath)
    {
        var normalized = fullPath.Replace('\\', '/');
        return normalized.Contains("/bin/", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("/obj/", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("/artifacts/", StringComparison.OrdinalIgnoreCase);
    }

    public static string ToRelativePath(string repoRoot, string fullPath)
    {
        var prefix = repoRoot.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        if (fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return fullPath[prefix.Length..].Replace('\\', '/');
        }

        return fullPath.Replace('\\', '/');
    }

    public static void WriteOutput(
        string repoRoot,
        string? outputPath,
        string content,
        bool wrapMermaidIfMd,
        string label)
    {
        if (!string.IsNullOrWhiteSpace(outputPath))
        {
            var resolvedOut = Path.IsPathRooted(outputPath)
                ? outputPath
                : Path.Combine(repoRoot, outputPath);
            var parent = Path.GetDirectoryName(resolvedOut);
            if (!string.IsNullOrWhiteSpace(parent))
            {
                Directory.CreateDirectory(parent);
            }

            var finalText = wrapMermaidIfMd && resolvedOut.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
                ? $"```mermaid\n{content}\n```"
                : content;

            File.WriteAllText(resolvedOut, finalText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Console.WriteLine($"[ok] Wrote {label} to: {resolvedOut}");
        }
        else
        {
            Console.WriteLine(content);
        }
    }
}
