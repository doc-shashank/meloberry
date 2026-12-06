using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Meloberry.CodeProbe;

internal static class RelationshipProber
{
    public static int Run(string repoRoot, Dictionary<string, string?> options)
    {
        var target = options.TryGetValue("target", out var t) && !string.IsNullOrWhiteSpace(t) ? t : "all";
        var format = options.TryGetValue("format", out var fm) && !string.IsNullOrWhiteSpace(fm) ? fm : "flowchart";
        var focus = options.TryGetValue("focus", out var fc) ? fc : null;
        var outputPath = options.TryGetValue("output", out var o) ? o : null;

        var maxEdges = 120;
        if (options.TryGetValue("max-edges", out var me) && !string.IsNullOrWhiteSpace(me))
        {
            if (!int.TryParse(me, out maxEdges) || maxEdges < 0)
            {
                Console.Error.WriteLine($"[error] Invalid --max-edges value: '{me}'");
                return 1;
            }
        }

        var targetPath = ProbePathHelper.ResolveTargetPath(repoRoot, target);
        if (!File.Exists(targetPath) && !Directory.Exists(targetPath))
        {
            Console.Error.WriteLine($"[error] Target path not found: '{targetPath}'");
            return 1;
        }

        var targetFull = Path.GetFullPath(targetPath);
        var melomgRoot = Path.GetFullPath(Path.Combine(repoRoot, "modules", "melomg")).TrimEnd('\\', '/');
        var isMelomgTarget = target.Trim().Equals("melomg", StringComparison.OrdinalIgnoreCase)
            || targetFull.Equals(melomgRoot, StringComparison.OrdinalIgnoreCase)
            || targetFull.StartsWith(melomgRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        var scanRoot = isMelomgTarget
            ? Path.Combine(repoRoot, "modules", "melomg", "src")
            : Path.Combine(repoRoot, "src");

        var targetFiles = ProbePathHelper.EnumerateCsFiles(targetPath);
        var allKnownFiles = new List<string>();
        var knownSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (Directory.Exists(scanRoot))
        {
            foreach (var f in ProbePathHelper.EnumerateCsFiles(scanRoot))
            {
                if (knownSet.Add(f))
                {
                    allKnownFiles.Add(f);
                }
            }
        }

        foreach (var f in targetFiles)
        {
            if (knownSet.Add(f))
            {
                allKnownFiles.Add(f);
            }
        }

        // Pass 1: Parse all known files in parallel
        var parsedFiles = new ConcurrentDictionary<string, ParsedFileInfo>(StringComparer.OrdinalIgnoreCase);
        Parallel.ForEach(allKnownFiles, file =>
        {
            var rel = ProbePathHelper.ToRelativePath(repoRoot, file);
            var layer = ResolveLayerName(rel);
            var text = File.ReadAllText(file);
            var tree = CSharpSyntaxTree.ParseText(text);
            var root = tree.GetRoot();
            var collector = new TypeDeclarationCollector();
            collector.Visit(root);
            parsedFiles[file] = new ParsedFileInfo(file, layer, collector.Types);
        });

        // Detect top-level/nested QualifiedName collisions across different namespaces
        var nameToNamespaces = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var file in allKnownFiles)
        {
            foreach (var ti in parsedFiles[file].Types)
            {
                if (!nameToNamespaces.TryGetValue(ti.QualifiedName, out var nsSet))
                {
                    nsSet = new HashSet<string>(StringComparer.Ordinal);
                    nameToNamespaces[ti.QualifiedName] = nsSet;
                }

                nsSet.Add(ti.Namespace);
            }
        }

        var typeLayerMap = new Dictionary<string, string>(StringComparer.Ordinal);
        var typeKindMap = new Dictionary<string, string>(StringComparer.Ordinal);
        var shortToQualified = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var file in allKnownFiles)
        {
            var pf = parsedFiles[file];
            foreach (var ti in pf.Types)
            {
                if (nameToNamespaces[ti.QualifiedName].Count > 1)
                {
                    var nsTail = !string.IsNullOrEmpty(ti.Namespace)
                        ? ti.Namespace.Split('.')[^1]
                        : pf.Layer;
                    ti.QualifiedName = $"{nsTail}.{ti.QualifiedName}";
                }

                typeLayerMap.TryAdd(ti.QualifiedName, pf.Layer);
                typeKindMap.TryAdd(ti.QualifiedName, ti.Kind);

                if (!shortToQualified.TryGetValue(ti.ShortName, out var list))
                {
                    list = [];
                    shortToQualified[ti.ShortName] = list;
                }

                if (!list.Contains(ti.QualifiedName, StringComparer.Ordinal))
                {
                    list.Add(ti.QualifiedName);
                }
            }
        }

        string? ResolveTargetType(string ident, string currentType, string enclosingType)
        {
            var childCandidate = $"{currentType}.{ident}";
            if (typeLayerMap.ContainsKey(childCandidate)) return childCandidate;

            if (!string.IsNullOrEmpty(enclosingType))
            {
                var siblingCandidate = $"{enclosingType}.{ident}";
                if (typeLayerMap.ContainsKey(siblingCandidate)) return siblingCandidate;
            }

            if (typeLayerMap.ContainsKey(ident)) return ident;

            if (shortToQualified.TryGetValue(ident, out var matches) && matches.Count == 1)
            {
                return matches[0];
            }

            return null;
        }

        // Pass 2: Extract edges from target files
        var edges = new List<Edge>();
        var edgeSet = new HashSet<string>(StringComparer.Ordinal);

        foreach (var file in targetFiles)
        {
            var pf = parsedFiles[file];
            foreach (var ti in pf.Types)
            {
                var srcType = ti.QualifiedName;
                var outerType = ti.EnclosingName;
                var depNodes = new List<SyntaxNode>();

                // 1. Base / interface relationships
                if (ti.Node.BaseList is not null)
                {
                    foreach (var baseType in ti.Node.BaseList.Types)
                    {
                        var directIdent = ExtractDirectTypeName(baseType.Type);
                        if (!string.IsNullOrEmpty(directIdent))
                        {
                            var dst = ResolveTargetType(directIdent, srcType, outerType);
                            if (dst is not null && !string.Equals(dst, srcType, StringComparison.Ordinal))
                            {
                                var targetIsInterface = typeKindMap.TryGetValue(dst, out var tk) && tk == "interface";
                                var relKind = targetIsInterface && ti.Kind != "interface" ? "impl" : "extends";
                                var key = $"{srcType}|{relKind}|{dst}";
                                if (edgeSet.Add(key))
                                {
                                    edges.Add(new Edge(srcType, dst, relKind));
                                }
                            }
                        }

                        // Collect generic type arguments and primary-ctor base arguments as dep subtrees
                        foreach (var typeArgs in baseType.Type.DescendantNodesAndSelf().OfType<TypeArgumentListSyntax>())
                        {
                            depNodes.Add(typeArgs);
                        }

                        if (baseType is PrimaryConstructorBaseTypeSyntax pcBase)
                        {
                            depNodes.Add(pcBase.ArgumentList);
                        }
                    }
                }

                // 2. Primary constructor parameters & own members (excluding nested types)
                var depIdentifiers = new HashSet<string>(StringComparer.Ordinal);
                var depWalker = new DependencyIdentifierWalker(depIdentifiers, ti.Node);
                foreach (var dn in depNodes)
                {
                    depWalker.Visit(dn);
                }

                if (ti.Node is TypeDeclarationSyntax typeDecl)
                {
                    if (typeDecl.ParameterList is not null)
                    {
                        depWalker.Visit(typeDecl.ParameterList);
                    }

                    foreach (var member in typeDecl.Members)
                    {
                        if (member is BaseTypeDeclarationSyntax)
                        {
                            continue;
                        }

                        depWalker.Visit(member);
                    }
                }

                foreach (var ident in depIdentifiers)
                {
                    var dst = ResolveTargetType(ident, srcType, outerType);
                    if (dst is null || string.Equals(dst, srcType, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (edgeSet.Contains($"{srcType}|impl|{dst}") || edgeSet.Contains($"{srcType}|extends|{dst}"))
                    {
                        continue;
                    }

                    var key = $"{srcType}|dep|{dst}";
                    if (edgeSet.Add(key))
                    {
                        edges.Add(new Edge(srcType, dst, "dep"));
                    }
                }
            }
        }

        // Remove any dep edge superseded by impl/extends (e.g. partial classes)
        var deduped = edges.Where(e =>
            e.Kind != "dep" ||
            (!edgeSet.Contains($"{e.From}|impl|{e.To}") && !edgeSet.Contains($"{e.From}|extends|{e.To}"))).ToList();

        // Optional focus filter
        var filtered = string.IsNullOrWhiteSpace(focus)
            ? deduped
            : deduped.Where(e =>
                e.From.IndexOf(focus, StringComparison.OrdinalIgnoreCase) >= 0 ||
                e.To.IndexOf(focus, StringComparison.OrdinalIgnoreCase) >= 0).ToList();

        var truncated = false;
        if (maxEdges > 0 && filtered.Count > maxEdges)
        {
            filtered = filtered.GetRange(0, maxEdges);
            truncated = true;
        }

        var usedNodes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in filtered)
        {
            usedNodes.Add(e.From);
            usedNodes.Add(e.To);
        }

        var sb = new StringBuilder();
        var truncNote = truncated ? $" (truncated at {maxEdges})" : string.Empty;

        if (format.Equals("classDiagram", StringComparison.OrdinalIgnoreCase))
        {
            sb.AppendLine("classDiagram");
            sb.AppendLine($"  %% Target: {target} | Nodes: {usedNodes.Count} | Edges: {filtered.Count}{truncNote}");
            foreach (var e in filtered)
            {
                var a = SanitizeId(e.From);
                var b = SanitizeId(e.To);
                if (e.Kind == "impl") sb.AppendLine($"  {b} <|.. {a}");
                else if (e.Kind == "extends") sb.AppendLine($"  {b} <|-- {a}");
                else sb.AppendLine($"  {a} --> {b}");
            }
        }
        else
        {
            sb.AppendLine("flowchart LR");
            sb.AppendLine($"  %% Target: {target} | Nodes: {usedNodes.Count} | Edges: {filtered.Count}{truncNote}");

            var byLayer = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var node in usedNodes.OrderBy(n => n, StringComparer.Ordinal))
            {
                var layer = typeLayerMap.TryGetValue(node, out var l) ? l : "Other";
                if (!byLayer.TryGetValue(layer, out var list))
                {
                    list = [];
                    byLayer[layer] = list;
                }

                list.Add(node);
            }

            foreach (var (layer, nodes) in byLayer)
            {
                var sgId = SanitizeId(layer);
                sb.AppendLine($"  subgraph sg_{sgId}[\"{layer}\"]");
                foreach (var node in nodes)
                {
                    var nId = SanitizeId(node);
                    sb.AppendLine($"    {nId}[\"{node}\"]");
                }

                sb.AppendLine("  end");
            }

            foreach (var e in filtered)
            {
                var a = SanitizeId(e.From);
                var b = SanitizeId(e.To);
                if (e.Kind == "impl") sb.AppendLine($"  {a} -.->|implements| {b}");
                else if (e.Kind == "extends") sb.AppendLine($"  {a} -->|extends| {b}");
                else sb.AppendLine($"  {a} --> {b}");
            }
        }

        var mermaidOut = sb.ToString().TrimEnd();
        ProbePathHelper.WriteOutput(repoRoot, outputPath, mermaidOut, wrapMermaidIfMd: true, label: "Mermaid relationship diagram");
        return 0;
    }

    private static string ResolveLayerName(string relPath)
    {
        if (relPath.Contains("Meloberry.Domain", StringComparison.OrdinalIgnoreCase)) return "Domain";
        if (relPath.Contains("Meloberry.Application", StringComparison.OrdinalIgnoreCase)) return "Application";
        if (relPath.Contains("Meloberry.Infrastructure", StringComparison.OrdinalIgnoreCase)) return "Infrastructure";
        if (relPath.Contains("Meloberry.Cli", StringComparison.OrdinalIgnoreCase)) return "CLI";
        if (relPath.Contains("Meloberry.Gui", StringComparison.OrdinalIgnoreCase)) return "GUI";
        if (relPath.Contains("Melomg.Domain", StringComparison.OrdinalIgnoreCase)) return "MelomgDomain";
        if (relPath.Contains("Melomg.Application", StringComparison.OrdinalIgnoreCase)) return "MelomgApplication";
        if (relPath.Contains("Melomg.Infrastructure", StringComparison.OrdinalIgnoreCase)) return "MelomgInfrastructure";
        if (relPath.Contains("Melomg.Cli", StringComparison.OrdinalIgnoreCase)) return "MelomgCLI";
        return "Other";
    }

    private static string? ExtractDirectTypeName(TypeSyntax typeSyntax) =>
        typeSyntax switch
        {
            SimpleNameSyntax simple => simple.Identifier.ValueText,
            QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
            AliasQualifiedNameSyntax aliasQualified => aliasQualified.Name.Identifier.ValueText,
            _ => null
        };

    private static string SanitizeId(string name) => Regex.Replace(name, "[^A-Za-z0-9_]", "_");

    private sealed record Edge(string From, string To, string Kind);
    private sealed record ParsedFileInfo(string FullPath, string Layer, List<TypeInfoEntry> Types);

    private sealed class TypeInfoEntry(
        string shortName,
        string qualifiedName,
        string enclosingName,
        string @namespace,
        string kind,
        BaseTypeDeclarationSyntax node)
    {
        public string ShortName { get; } = shortName;
        public string QualifiedName { get; set; } = qualifiedName;
        public string EnclosingName { get; } = enclosingName;
        public string Namespace { get; } = @namespace;
        public string Kind { get; } = kind;
        public BaseTypeDeclarationSyntax Node { get; } = node;
    }

    private sealed class TypeDeclarationCollector : CSharpSyntaxWalker
    {
        private readonly Stack<string> _namespaces = new();
        private readonly Stack<string> _enclosingTypes = new();

        public List<TypeInfoEntry> Types { get; } = [];

        public override void VisitNamespaceDeclaration(NamespaceDeclarationSyntax node)
        {
            _namespaces.Push(node.Name.ToString());
            try { base.VisitNamespaceDeclaration(node); }
            finally { _namespaces.Pop(); }
        }

        public override void VisitFileScopedNamespaceDeclaration(FileScopedNamespaceDeclarationSyntax node)
        {
            _namespaces.Push(node.Name.ToString());
            try { base.VisitFileScopedNamespaceDeclaration(node); }
            finally { _namespaces.Pop(); }
        }

        public override void VisitClassDeclaration(ClassDeclarationSyntax node)
            => RecordType(node, "class", base.VisitClassDeclaration);

        public override void VisitStructDeclaration(StructDeclarationSyntax node)
            => RecordType(node, "struct", base.VisitStructDeclaration);

        public override void VisitInterfaceDeclaration(InterfaceDeclarationSyntax node)
            => RecordType(node, "interface", base.VisitInterfaceDeclaration);

        public override void VisitEnumDeclaration(EnumDeclarationSyntax node)
            => RecordType(node, "enum", base.VisitEnumDeclaration);

        public override void VisitRecordDeclaration(RecordDeclarationSyntax node)
        {
            var kind = node.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword)
                ? "record struct"
                : node.ClassOrStructKeyword.IsKind(SyntaxKind.ClassKeyword)
                    ? "record class"
                    : "record";
            RecordType(node, kind, base.VisitRecordDeclaration);
        }

        private void RecordType<TNode>(TNode node, string kind, Action<TNode> baseVisit)
            where TNode : BaseTypeDeclarationSyntax
        {
            var shortName = node.Identifier.ValueText;
            var enclosing = _enclosingTypes.Count > 0
                ? string.Join('.', _enclosingTypes.Reverse())
                : string.Empty;
            var qualified = string.IsNullOrEmpty(enclosing) ? shortName : $"{enclosing}.{shortName}";
            var ns = _namespaces.Count > 0 ? string.Join('.', _namespaces.Reverse()) : string.Empty;

            Types.Add(new TypeInfoEntry(shortName, qualified, enclosing, ns, kind, node));

            _enclosingTypes.Push(shortName);
            try { baseVisit(node); }
            finally { _enclosingTypes.Pop(); }
        }
    }

    private sealed class DependencyIdentifierWalker(HashSet<string> identifiers, SyntaxNode ownerType)
        : CSharpSyntaxWalker(SyntaxWalkerDepth.Node)
    {
        public override void Visit(SyntaxNode? node)
        {
            if (node is null)
            {
                return;
            }

            if (node is BaseTypeDeclarationSyntax && !ReferenceEquals(node, ownerType))
            {
                return;
            }

            base.Visit(node);
        }

        public override void VisitIdentifierName(IdentifierNameSyntax node)
        {
            var id = node.Identifier.ValueText;
            if (id.Length >= 3 && char.IsUpper(id[0]))
            {
                identifiers.Add(id);
            }

            base.VisitIdentifierName(node);
        }

        public override void VisitGenericName(GenericNameSyntax node)
        {
            var id = node.Identifier.ValueText;
            if (id.Length >= 3 && char.IsUpper(id[0]))
            {
                identifiers.Add(id);
            }

            base.VisitGenericName(node);
        }
    }
}
