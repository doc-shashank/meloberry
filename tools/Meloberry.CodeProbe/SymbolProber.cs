using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Meloberry.CodeProbe;

internal static class SymbolProber
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static int Run(string repoRoot, Dictionary<string, string?> options)
    {
        var target = options.TryGetValue("target", out var t) && !string.IsNullOrWhiteSpace(t) ? t : "all";
        var kindFilter = options.TryGetValue("kind", out var k) && !string.IsNullOrWhiteSpace(k) ? k.ToLowerInvariant() : "all";
        var visFilter = options.TryGetValue("visibility", out var v) && !string.IsNullOrWhiteSpace(v) ? v.ToLowerInvariant() : "all";
        var nameFilter = options.TryGetValue("filter", out var f) ? f : null;
        var asJson = options.ContainsKey("json");
        var outputPath = options.TryGetValue("output", out var o) ? o : null;

        var targetPath = ProbePathHelper.ResolveTargetPath(repoRoot, target);
        if (!File.Exists(targetPath) && !Directory.Exists(targetPath))
        {
            Console.Error.WriteLine($"[error] Target path not found: '{targetPath}'");
            return 1;
        }

        var csFiles = ProbePathHelper.EnumerateCsFiles(targetPath);
        var fileResults = new List<FileSymbolResult>();
        var totalSymbols = 0;

        foreach (var file in csFiles)
        {
            var relPath = ProbePathHelper.ToRelativePath(repoRoot, file);
            var text = File.ReadAllText(file);
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            var tree = CSharpSyntaxTree.ParseText(text);
            var walker = new SymbolWalker(relPath, kindFilter, visFilter, nameFilter);
            walker.Visit(tree.GetRoot());

            if (walker.Symbols.Count > 0)
            {
                fileResults.Add(new FileSymbolResult(relPath, walker.Symbols));
                totalSymbols += walker.Symbols.Count;
            }
        }

        string outputText;
        if (asJson)
        {
            var payload = new SymbolProbePayload(
                target,
                csFiles.Count,
                fileResults.Count,
                totalSymbols,
                fileResults);
            outputText = JsonSerializer.Serialize(payload, JsonOptions);
        }
        else
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Probe Codebase Symbols | Target: {target} | Files: {csFiles.Count} ({fileResults.Count} matched) | Symbols: {totalSymbols}");
            sb.AppendLine();
            foreach (var fr in fileResults)
            {
                sb.AppendLine(fr.File);
                foreach (var s in fr.Symbols)
                {
                    sb.AppendLine($"  L{s.Line,-4} [{s.Kind,-13}] {s.Visibility,-9} {s.Name}");
                }
            }

            outputText = sb.ToString().TrimEnd();
        }

        ProbePathHelper.WriteOutput(repoRoot, outputPath, outputText, wrapMermaidIfMd: false, label: "symbol probe output");
        return 0;
    }

    private sealed record SymbolEntry(int Line, string Kind, string Visibility, string Name);
    private sealed record FileSymbolResult(string File, List<SymbolEntry> Symbols);
    private sealed record SymbolProbePayload(string Target, int FilesScanned, int MatchedFiles, int TotalSymbols, List<FileSymbolResult> Files);

    private sealed class SymbolWalker(string relPath, string kindFilter, string visFilter, string? nameFilter)
        : CSharpSyntaxWalker(SyntaxWalkerDepth.Node)
    {
        private readonly Stack<string> _enclosingTypeKinds = new();

        public List<SymbolEntry> Symbols { get; } = [];

        public override void VisitClassDeclaration(ClassDeclarationSyntax node)
            => VisitTypeDeclaration(node, "class", node.Identifier, node.Modifiers, base.VisitClassDeclaration);

        public override void VisitStructDeclaration(StructDeclarationSyntax node)
            => VisitTypeDeclaration(node, "struct", node.Identifier, node.Modifiers, base.VisitStructDeclaration);

        public override void VisitInterfaceDeclaration(InterfaceDeclarationSyntax node)
            => VisitTypeDeclaration(node, "interface", node.Identifier, node.Modifiers, base.VisitInterfaceDeclaration);

        public override void VisitEnumDeclaration(EnumDeclarationSyntax node)
            => VisitTypeDeclaration(node, "enum", node.Identifier, node.Modifiers, base.VisitEnumDeclaration);

        public override void VisitRecordDeclaration(RecordDeclarationSyntax node)
        {
            var subKind = node.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword)
                ? "record struct"
                : node.ClassOrStructKeyword.IsKind(SyntaxKind.ClassKeyword)
                    ? "record class"
                    : "record";
            VisitTypeDeclaration(node, subKind, node.Identifier, node.Modifiers, base.VisitRecordDeclaration);
        }

        public override void VisitConstructorDeclaration(ConstructorDeclarationSyntax node)
        {
            var vis = ResolveMemberVisibility(node.Modifiers);
            TryAdd("methods", "ctor", vis, node.Identifier);
            // Do not descend into method/ctor bodies for local declarations
        }

        public override void VisitMethodDeclaration(MethodDeclarationSyntax node)
        {
            var vis = ResolveMemberVisibility(node.Modifiers);
            TryAdd("methods", "method", vis, node.Identifier);
        }

        public override void VisitPropertyDeclaration(PropertyDeclarationSyntax node)
        {
            var vis = ResolveMemberVisibility(node.Modifiers);
            TryAdd("props", "prop", vis, node.Identifier);
        }

        public override void VisitFieldDeclaration(FieldDeclarationSyntax node)
        {
            var isConst = node.Modifiers.Any(SyntaxKind.ConstKeyword);
            var symKind = isConst ? "consts" : "fields";
            var symSub = isConst ? "const" : "field";
            var vis = ResolveMemberVisibility(node.Modifiers);

            foreach (var variable in node.Declaration.Variables)
            {
                TryAdd(symKind, symSub, vis, variable.Identifier);
            }
        }

        private void VisitTypeDeclaration<TNode>(
            TNode node,
            string subKind,
            SyntaxToken identifier,
            SyntaxTokenList modifiers,
            Action<TNode> baseVisit)
            where TNode : SyntaxNode
        {
            var defaultVis = _enclosingTypeKinds.Count == 0 ? "internal" : "private";
            var vis = ResolveVisibility(modifiers, defaultVis);
            TryAdd("types", subKind, vis, identifier);

            _enclosingTypeKinds.Push(subKind);
            try
            {
                baseVisit(node);
            }
            finally
            {
                _enclosingTypeKinds.Pop();
            }
        }

        private string ResolveMemberVisibility(SyntaxTokenList modifiers)
        {
            var inInterface = _enclosingTypeKinds.Count > 0 && _enclosingTypeKinds.Peek() == "interface";
            return ResolveVisibility(modifiers, inInterface ? "public" : "private");
        }

        private static string ResolveVisibility(SyntaxTokenList modifiers, string defaultVisibility)
        {
            var hasPublic = modifiers.Any(SyntaxKind.PublicKeyword);
            var hasInternal = modifiers.Any(SyntaxKind.InternalKeyword);
            var hasProtected = modifiers.Any(SyntaxKind.ProtectedKeyword);
            var hasPrivate = modifiers.Any(SyntaxKind.PrivateKeyword);

            if (hasProtected && hasInternal) return "protected internal";
            if (hasPrivate && hasProtected) return "private protected";
            if (hasPublic) return "public";
            if (hasInternal) return "internal";
            if (hasProtected) return "protected";
            if (hasPrivate) return "private";
            return defaultVisibility;
        }

        private void TryAdd(string symKind, string symSub, string vis, SyntaxToken identifier)
        {
            var name = identifier.ValueText;
            if (string.IsNullOrEmpty(name))
            {
                return;
            }

            if (kindFilter != "all" && !string.Equals(symKind, kindFilter, StringComparison.Ordinal))
            {
                return;
            }

            if (visFilter == "public" && !string.Equals(vis, "public", StringComparison.Ordinal))
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(nameFilter) &&
                relPath.IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) < 0 &&
                name.IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) < 0)
            {
                return;
            }

            var line = identifier.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            Symbols.Add(new SymbolEntry(line, symSub, vis, name));
        }
    }
}
