using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using Meloberry.Application;
using Meloberry.Cli.Commands;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.LanSync;
using Meloberry.Domain.Pdf.Configuration;
using Meloberry.Domain.Pdf.Documents;
using Meloberry.Domain.Pdf.Models;
using Meloberry.Infrastructure;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Media;
using Xunit;

namespace Meloberry.ArchitectureTests;

public sealed class CleanCliDependencyRuleTests
{
    private static readonly OpCode[] SingleByteOpCodes = new OpCode[0x100];
    private static readonly OpCode[] MultiByteOpCodes = new OpCode[0x100];

    static CleanCliDependencyRuleTests()
    {
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is not OpCode op) continue;
            var value = (ushort)op.Value;
            if (value < 0x100) SingleByteOpCodes[value] = op;
            else if ((value & 0xFF00) == 0xFE00) MultiByteOpCodes[value & 0xFF] = op;
        }
    }

    [Fact]
    public void Domain_DependsOnNoOtherLayerOrThirdPartyPackages()
    {
        var domainAssembly = typeof(Result).Assembly;
        var referencedNames = domainAssembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();

        Assert.DoesNotContain(referencedNames, n =>
            n.StartsWith("Meloberry.Application", StringComparison.Ordinal) ||
            n.StartsWith("Meloberry.Infrastructure", StringComparison.Ordinal) ||
            n.StartsWith("mby", StringComparison.Ordinal) ||
            n.StartsWith("Microsoft.Data.Sqlite", StringComparison.Ordinal) ||
            n.StartsWith("Microsoft.Extensions", StringComparison.Ordinal) ||
            n.StartsWith("Markdig", StringComparison.Ordinal) ||
            n.StartsWith("PDFiumCore", StringComparison.Ordinal) ||
            n.StartsWith("Microsoft.ML.OnnxRuntime", StringComparison.Ordinal) ||
            n.StartsWith("SkiaSharp", StringComparison.Ordinal));

        AssertNoConsoleUsage(domainAssembly);
    }

    [Fact]
    public void Application_DoesNotDependOnInfrastructureOrCliOrSqliteOrConsole()
    {
        var appAssembly = typeof(Meloberry.Application.DependencyInjection).Assembly;
        var referencedNames = appAssembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();

        Assert.DoesNotContain(referencedNames, n =>
            n.StartsWith("Meloberry.Infrastructure", StringComparison.Ordinal) ||
            n.StartsWith("mby", StringComparison.Ordinal) ||
            n.StartsWith("Microsoft.Data.Sqlite", StringComparison.Ordinal) ||
            n.StartsWith("Markdig", StringComparison.Ordinal) ||
            n.StartsWith("PDFiumCore", StringComparison.Ordinal) ||
            n.StartsWith("Microsoft.ML.OnnxRuntime", StringComparison.Ordinal) ||
            n.StartsWith("SkiaSharp", StringComparison.Ordinal));

        AssertNoConsoleUsage(appAssembly);
    }

    [Fact]
    public void Application_HasNoEnvironmentGetEnvironmentVariableOrDirectCwdCalls()
    {
        var appAssembly = typeof(Meloberry.Application.DependencyInjection).Assembly;
        var violations = new List<string>();

        foreach (var type in appAssembly.GetTypes())
        {
            foreach (var member in GetExecutableMembers(type))
            {
                foreach (var referenced in EnumerateIlReferencedMembers(member))
                {
                    if (referenced.DeclaringType == typeof(Environment) &&
                        string.Equals(referenced.Name, nameof(Environment.GetEnvironmentVariable), StringComparison.Ordinal))
                    {
                        violations.Add($"{type.FullName}.{member.Name} calls Environment.GetEnvironmentVariable");
                    }

                    if (referenced.DeclaringType == typeof(Directory) &&
                        string.Equals(referenced.Name, nameof(Directory.GetCurrentDirectory), StringComparison.Ordinal))
                    {
                        violations.Add($"{type.FullName}.{member.Name} calls Directory.GetCurrentDirectory");
                    }
                }
            }
        }

        Assert.True(violations.Count == 0,
            "Meloberry.Application must not read environment variables or process CWD directly:\n" + string.Join('\n', violations));
    }

    [Fact]
    public void CliCommands_DoNotDependOnInfrastructureOrSqliteOrSystemConsoleDirectly()
    {
        var cliAssembly = typeof(BuildCliCommand).Assembly;
        var commandTypes = cliAssembly.GetTypes()
            .Where(t => string.Equals(t.Namespace, "Meloberry.Cli.Commands", StringComparison.Ordinal) ||
                        (t.DeclaringType?.Namespace == "Meloberry.Cli.Commands"))
            .ToList();

        Assert.NotEmpty(commandTypes);

        foreach (var type in commandTypes)
        {
            foreach (var ctor in type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                foreach (var param in ctor.GetParameters())
                {
                    Assert.False(IsForbiddenInfraType(param.ParameterType),
                        $"CLI Command '{type.FullName}' injects forbidden type '{param.ParameterType.FullName}'.");
                }
            }

            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
            {
                Assert.False(IsForbiddenInfraType(field.FieldType),
                    $"CLI Command '{type.FullName}' holds forbidden field '{field.FieldType.FullName}'.");
            }

            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                var il = method.GetMethodBody()?.GetILAsByteArray();
                if (il is null) continue;
                Assert.False(IsForbiddenInfraType(method.ReturnType),
                    $"CLI Command '{type.FullName}.{method.Name}' returns forbidden type.");
            }
        }
    }

    [Fact]
    public void CliOutsideHosting_DoesNotReferenceInfrastructure()
    {
        var cliAssembly = typeof(BuildCliCommand).Assembly;
        var infraAssembly = typeof(MeloberryStorageOptions).Assembly;
        var violations = new List<string>();

        foreach (var type in cliAssembly.GetTypes())
        {
            var effectiveNs = GetRootNamespace(type);
            if (string.Equals(effectiveNs, "Meloberry.Cli.Hosting", StringComparison.Ordinal) ||
                effectiveNs?.StartsWith("Meloberry.Cli.Hosting.", StringComparison.Ordinal) == true)
            {
                continue;
            }

            // Skip compiler-generated top-level Program entry point if it delegates directly to CliApplicationRunner
            if (string.Equals(type.Name, "Program", StringComparison.Ordinal))
                continue;

            bool IsForbiddenCliNonHosting(Type t) =>
                ReferencesAssembly(t, infraAssembly) ||
                t.FullName?.StartsWith("PDFiumCore", StringComparison.Ordinal) == true ||
                t.FullName?.StartsWith("Microsoft.ML.OnnxRuntime", StringComparison.Ordinal) == true ||
                t.FullName?.StartsWith("SkiaSharp", StringComparison.Ordinal) == true;

            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (IsForbiddenCliNonHosting(field.FieldType))
                    violations.Add($"{type.FullName}.{field.Name} field references {field.FieldType.FullName}");
            }

            foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (IsForbiddenCliNonHosting(prop.PropertyType))
                    violations.Add($"{type.FullName}.{prop.Name} property references {prop.PropertyType.FullName}");
            }

            foreach (var member in GetExecutableMembers(type))
            {
                foreach (var param in member.GetParameters())
                {
                    if (IsForbiddenCliNonHosting(param.ParameterType))
                        violations.Add($"{type.FullName}.{member.Name} param '{param.Name}' references {param.ParameterType.FullName}");
                }

                if (member is MethodInfo mi && IsForbiddenCliNonHosting(mi.ReturnType))
                    violations.Add($"{type.FullName}.{member.Name} return type references {mi.ReturnType.FullName}");

                foreach (var referenced in EnumerateIlReferencedMembers(member))
                {
                    if (referenced.DeclaringType is not null && IsForbiddenCliNonHosting(referenced.DeclaringType))
                        violations.Add($"{type.FullName}.{member.Name} IL references {referenced.DeclaringType.FullName}.{referenced.Name}");
                }

                foreach (var referencedType in EnumerateIlReferencedTypes(member))
                {
                    if (IsForbiddenCliNonHosting(referencedType))
                        violations.Add($"{type.FullName}.{member.Name} IL references type {referencedType.FullName}");
                }
            }
        }

        Assert.True(violations.Count == 0,
            "No type in Meloberry.Cli outside Meloberry.Cli.Hosting may reference Meloberry.Infrastructure:\n" + string.Join('\n', violations));
    }

    [Fact]
    public void MeloberryAssemblies_DoNotReferenceAnyRetiredMelomgAssembly()
    {
        Assembly[] allAssemblies =
        [
            typeof(Result).Assembly,
            typeof(Meloberry.Application.DependencyInjection).Assembly,
            typeof(MeloberryStorageOptions).Assembly,
            typeof(BuildCliCommand).Assembly,
            typeof(Meloberry.Gui.Bridge.RpcRouter).Assembly
        ];

        var violations = new List<string>();
        foreach (var assembly in allAssemblies)
        {
            foreach (var referenced in assembly.GetReferencedAssemblies())
            {
                var name = referenced.Name ?? string.Empty;
                if (name.StartsWith("Melomg.", StringComparison.Ordinal) ||
                    string.Equals(name, "melomg", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("Meloberry.Integrations.Melomg", StringComparison.Ordinal))
                {
                    violations.Add($"{assembly.GetName().Name} references {name}");
                }
            }
        }

        Assert.True(violations.Count == 0,
            "No Meloberry assembly may reference any retired Melomg.* assembly:\n" +
            string.Join('\n', violations));
    }

    [Fact]
    public void GuiOutsideHosting_DoesNotReferenceInfrastructureOrSqliteOrPdfNative()
    {
        var guiAssembly = typeof(Meloberry.Gui.Bridge.RpcRouter).Assembly;
        var forbiddenAssemblies = new[]
        {
            typeof(MeloberryStorageOptions).Assembly
        };

        var violations = new List<string>();
        foreach (var type in guiAssembly.GetTypes())
        {
            var effectiveNs = GetRootNamespace(type);
            if (string.Equals(effectiveNs, "Meloberry.Gui.Hosting", StringComparison.Ordinal) ||
                effectiveNs?.StartsWith("Meloberry.Gui.Hosting.", StringComparison.Ordinal) == true)
            {
                continue;
            }

            if (string.Equals(type.Name, "Program", StringComparison.Ordinal))
                continue;

            bool IsForbidden(Type t) =>
                forbiddenAssemblies.Any(a => ReferencesAssembly(t, a)) ||
                t.FullName?.StartsWith("Microsoft.Data.Sqlite", StringComparison.Ordinal) == true ||
                t.FullName?.StartsWith("PDFiumCore", StringComparison.Ordinal) == true ||
                t.FullName?.StartsWith("Microsoft.ML.OnnxRuntime", StringComparison.Ordinal) == true ||
                t.FullName?.StartsWith("SkiaSharp", StringComparison.Ordinal) == true;

            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (IsForbidden(field.FieldType))
                    violations.Add($"{type.FullName}.{field.Name} field references {field.FieldType.FullName}");
            }

            foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (IsForbidden(prop.PropertyType))
                    violations.Add($"{type.FullName}.{prop.Name} property references {prop.PropertyType.FullName}");
            }

            foreach (var member in GetExecutableMembers(type))
            {
                foreach (var param in member.GetParameters())
                {
                    if (IsForbidden(param.ParameterType))
                        violations.Add($"{type.FullName}.{member.Name} param '{param.Name}' references {param.ParameterType.FullName}");
                }

                if (member is MethodInfo mi && IsForbidden(mi.ReturnType))
                    violations.Add($"{type.FullName}.{member.Name} return type references {mi.ReturnType.FullName}");

                foreach (var referenced in EnumerateIlReferencedMembers(member))
                {
                    if (referenced.DeclaringType is not null && IsForbidden(referenced.DeclaringType))
                        violations.Add($"{type.FullName}.{member.Name} IL references {referenced.DeclaringType.FullName}.{referenced.Name}");
                }

                foreach (var referencedType in EnumerateIlReferencedTypes(member))
                {
                    if (IsForbidden(referencedType))
                        violations.Add($"{type.FullName}.{member.Name} IL references type {referencedType.FullName}");
                }
            }
        }

        Assert.True(violations.Count == 0,
            "Only Meloberry.Gui.Hosting may reference Infrastructure, SQLite, PDFiumCore, Microsoft.ML.OnnxRuntime, or SkiaSharp:\n" +
            string.Join('\n', violations));
    }

    [Fact]
    public void Infrastructure_UsesSkiaSharp_AndDoesNotPInvokeGdiPlus()
    {
        var infraAssembly = typeof(MeloberryStorageOptions).Assembly;
        var referencedNames = infraAssembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();
        Assert.Contains(referencedNames, n => string.Equals(n, "SkiaSharp", StringComparison.Ordinal));

        var gdiViolations = new List<string>();
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var type in infraAssembly.GetTypes())
        {
            foreach (var method in type.GetMethods(flags))
            {
                var dllImport = method.GetCustomAttribute<DllImportAttribute>();
                if (dllImport is not null && string.Equals(dllImport.Value, "gdiplus.dll", StringComparison.OrdinalIgnoreCase))
                    gdiViolations.Add($"{type.FullName}.{method.Name}");
            }
        }

        Assert.True(gdiViolations.Count == 0,
            "Meloberry.Infrastructure must use SkiaSharp instead of raw gdiplus.dll P/Invoke:\n" +
            string.Join('\n', gdiViolations));
    }

    [Fact]
    public void GuiAssembly_DoesNotReferenceWinRtAssemblies()
    {
        var guiAssembly = typeof(Meloberry.Gui.Bridge.RpcRouter).Assembly;
        var forbiddenPrefixes = new[]
        {
            "Meloberry.Integrations.Melomg",
            "Melomg.",
            "Microsoft.Windows.SDK.NET",
            "WinRT.Runtime"
        };

        var violations = guiAssembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(name => forbiddenPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        Assert.True(violations.Count == 0,
            "Meloberry.Gui must remain decoupled from WinRT and retired Melomg assemblies:\n" +
            string.Join('\n', violations));
    }

    [Fact]
    public void DomainEntities_HaveNoPublicConstructorsAndNoPublicPropertySetters()
    {
        var domainAssembly = typeof(Result).Assembly;
        var entityTypes = domainAssembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && t.IsSealed &&
                        t.Namespace?.StartsWith("Meloberry.Domain.ContentSpecs.Ir", StringComparison.Ordinal) == true)
            .Where(t => !t.IsNested && !typeof(Delegate).IsAssignableFrom(t))
            .Append(typeof(PendingSpecItem))
            .Append(typeof(PdfDocument))
            .Append(typeof(DocumentFigure))
            .Append(typeof(OnnxModelProfile))
            .Append(typeof(PdfExtractionDefaultsProfile))
            .Append(typeof(PairedCompanionDevice))
            .Append(typeof(LanSyncConfiguration))
            .Append(typeof(PairingTicket))
            .Distinct()
            .ToList();

        Assert.True(entityTypes.Count >= 13, $"Expected at least 13 domain entities (IR + PendingSpecItem + Pdf entities), found {entityTypes.Count}.");

        foreach (var entity in entityTypes)
        {
            var publicCtors = entity.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
            Assert.True(publicCtors.Length == 0, $"Entity '{entity.FullName}' must not expose public constructors.");

            foreach (var prop in entity.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (prop.SetMethod is not null)
                {
                    Assert.False(prop.SetMethod.IsPublic,
                        $"Entity property '{entity.FullName}.{prop.Name}' must not have a public setter.");
                }
            }
        }
    }

    private static readonly HashSet<string> VerticalDomains = new(StringComparer.Ordinal)
    {
        "Kernel",
        "ContentSpecs",
        "Workspaces",
        "Layouts",
        "WebApp",
        "Packaging",
        "Pdf",
        "Media",
        "Analytics",
        "Verification",
        "AgentBridge",
        "LanSync"
    };

    private static readonly Dictionary<string, HashSet<string>> AllowedDomainDependencies = new(StringComparer.Ordinal)
    {
        ["Kernel"] = ["Kernel"],
        ["ContentSpecs"] = ["Kernel", "ContentSpecs"],
        ["Workspaces"] = ["Kernel", "ContentSpecs", "Workspaces", "Media"],
        ["Layouts"] = ["Kernel", "ContentSpecs", "Layouts"],
        ["WebApp"] = ["Kernel", "ContentSpecs", "Layouts", "WebApp"],
        ["Packaging"] = ["Kernel", "ContentSpecs", "Layouts", "Media", "Packaging"],
        ["Pdf"] = ["Kernel", "Pdf"],
        ["Media"] = ["Kernel", "Media"],
        ["Analytics"] = ["Kernel", "Analytics"],
        ["Verification"] = ["Kernel", "Verification"],
        ["AgentBridge"] = ["Kernel", "ContentSpecs", "Workspaces", "Media", "AgentBridge"],
        ["LanSync"] = ["Kernel", "LanSync"]
    };

    [Fact]
    public void VerticalDomainIsolation_CoreLayersRespectAllowedDomainDependencies()
    {
        Assembly[] coreAssemblies =
        [
            typeof(Result).Assembly,
            typeof(Meloberry.Application.DependencyInjection).Assembly,
            typeof(MeloberryStorageOptions).Assembly
        ];

        var coreAssemblySet = coreAssemblies.ToHashSet();
        var observedDisallowedEdges = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var assembly in coreAssemblies)
        {
            foreach (var type in assembly.GetTypes())
            {
                var rootType = GetRootDeclaringType(type);
                var sourceDomain = TryGetVerticalDomain(rootType.Namespace);
                if (sourceDomain is null || string.Equals(sourceDomain, "Orchestration", StringComparison.Ordinal))
                    continue;

                var allowedTargets = AllowedDomainDependencies[sourceDomain];
                var referencedTypes = CollectReferencedCoreTypes(type, coreAssemblySet);

                foreach (var targetType in referencedTypes)
                {
                    var targetRoot = GetRootDeclaringType(targetType);
                    var targetDomain = TryGetVerticalDomain(targetRoot.Namespace);
                    if (targetDomain is null || allowedTargets.Contains(targetDomain))
                        continue;

                    observedDisallowedEdges.Add($"{rootType.FullName} -> {targetDomain}");
                }
            }
        }

        Assert.True(observedDisallowedEdges.Count == 0,
            "Vertical domain isolation violation(s) detected:\n" +
            string.Join('\n', observedDisallowedEdges));
    }

    private static Type GetRootDeclaringType(Type type)
    {
        var current = type;
        while (current.DeclaringType is not null)
            current = current.DeclaringType;
        return current;
    }

    private static string? TryGetVerticalDomain(string? ns)
    {
        if (string.IsNullOrWhiteSpace(ns))
            return null;

        var parts = ns.Split('.');
        if (parts.Length < 3 || !string.Equals(parts[0], "Meloberry", StringComparison.Ordinal))
            return null;

        if (parts[1] is not ("Domain" or "Application" or "Infrastructure"))
            return null;

        var segment = parts[2];
        if (string.Equals(segment, "Orchestration", StringComparison.Ordinal))
            return "Orchestration";

        return VerticalDomains.Contains(segment) ? segment : null;
    }

    private static IEnumerable<Type> CollectReferencedCoreTypes(Type type, HashSet<Assembly> coreAssemblies)
    {
        var collected = new HashSet<Type>();

        void AddTypeRecursive(Type? t)
        {
            if (t is null) return;
            if (coreAssemblies.Contains(t.Assembly))
                collected.Add(t);
            if (t.IsGenericType)
            {
                foreach (var arg in t.GetGenericArguments())
                    AddTypeRecursive(arg);
            }
            if (t.HasElementType)
                AddTypeRecursive(t.GetElementType());
        }

        AddTypeRecursive(type.BaseType);
        foreach (var iface in type.GetInterfaces())
            AddTypeRecursive(iface);

        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        foreach (var field in type.GetFields(flags))
            AddTypeRecursive(field.FieldType);

        foreach (var prop in type.GetProperties(flags))
            AddTypeRecursive(prop.PropertyType);

        foreach (var member in GetExecutableMembers(type))
        {
            foreach (var param in member.GetParameters())
                AddTypeRecursive(param.ParameterType);

            if (member is MethodInfo mi)
                AddTypeRecursive(mi.ReturnType);

            foreach (var referenced in EnumerateIlReferencedMembers(member))
            {
                AddTypeRecursive(referenced.DeclaringType);
                if (referenced is FieldInfo fi)
                    AddTypeRecursive(fi.FieldType);
                else if (referenced is MethodInfo rmi)
                {
                    AddTypeRecursive(rmi.ReturnType);
                    foreach (var p in rmi.GetParameters())
                        AddTypeRecursive(p.ParameterType);
                }
            }

            foreach (var referencedType in EnumerateIlReferencedTypes(member))
                AddTypeRecursive(referencedType);
        }

        return collected;
    }

    private static string? GetRootNamespace(Type type)
    {
        var current = type;
        while (current.DeclaringType is not null)
            current = current.DeclaringType;
        return current.Namespace;
    }

    private static bool ReferencesAssembly(Type type, Assembly targetAssembly)
    {
        if (type.Assembly == targetAssembly)
            return true;
        if (type.IsGenericType)
            return type.GetGenericArguments().Any(arg => ReferencesAssembly(arg, targetAssembly));
        if (type.HasElementType && type.GetElementType() is { } elem)
            return ReferencesAssembly(elem, targetAssembly);
        return false;
    }

    private static bool IsForbiddenInfraType(Type type) =>
        type.Assembly == typeof(MeloberryStorageOptions).Assembly ||
        type.FullName?.StartsWith("Microsoft.Data.Sqlite", StringComparison.Ordinal) == true ||
        type == typeof(Console);

    private static void AssertNoConsoleUsage(Assembly assembly)
    {
        foreach (var type in assembly.GetTypes())
        {
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
                Assert.NotEqual(typeof(Console), field.FieldType);

            foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
                Assert.NotEqual(typeof(Console), prop.PropertyType);

            foreach (var member in GetExecutableMembers(type))
            {
                foreach (var referenced in EnumerateIlReferencedMembers(member))
                {
                    Assert.NotEqual(typeof(Console), referenced.DeclaringType);
                }
            }
        }
    }

    private static IEnumerable<MethodBase> GetExecutableMembers(Type type)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var ctor in type.GetConstructors(flags))
            yield return ctor;
        foreach (var method in type.GetMethods(flags))
            yield return method;
    }

    private static IEnumerable<MemberInfo> EnumerateIlReferencedMembers(MethodBase method)
    {
        var body = method.GetMethodBody();
        var il = body?.GetILAsByteArray();
        if (il is null || il.Length == 0)
            yield break;

        var module = method.Module;
        var genericTypeArgs = method.DeclaringType?.IsGenericType == true ? method.DeclaringType.GetGenericArguments() : Type.EmptyTypes;
        var genericMethodArgs = method is MethodInfo mi && mi.IsGenericMethod ? mi.GetGenericArguments() : Type.EmptyTypes;

        foreach (var (op, token) in WalkIlMetadataTokens(il))
        {
            if (op.OperandType is OperandType.InlineMethod or OperandType.InlineField or OperandType.InlineTok)
            {
                MemberInfo? resolved = null;
                try { resolved = module.ResolveMember(token, genericTypeArgs, genericMethodArgs); }
                catch { /* ignore unresolvable generic specs */ }
                if (resolved is not null)
                    yield return resolved;
            }
        }
    }

    private static IEnumerable<Type> EnumerateIlReferencedTypes(MethodBase method)
    {
        var body = method.GetMethodBody();
        var il = body?.GetILAsByteArray();
        if (il is null || il.Length == 0)
            yield break;

        var module = method.Module;
        var genericTypeArgs = method.DeclaringType?.IsGenericType == true ? method.DeclaringType.GetGenericArguments() : Type.EmptyTypes;
        var genericMethodArgs = method is MethodInfo mi && mi.IsGenericMethod ? mi.GetGenericArguments() : Type.EmptyTypes;

        foreach (var (op, token) in WalkIlMetadataTokens(il))
        {
            if (op.OperandType is OperandType.InlineType or OperandType.InlineTok)
            {
                Type? resolved = null;
                try { resolved = module.ResolveType(token, genericTypeArgs, genericMethodArgs); }
                catch { /* ignore non-type tokens */ }
                if (resolved is not null)
                    yield return resolved;
            }
        }
    }

    private static IEnumerable<(OpCode Op, int Token)> WalkIlMetadataTokens(byte[] il)
    {
        int i = 0;
        while (i < il.Length)
        {
            OpCode op;
            byte b = il[i++];
            if (b == 0xFE && i < il.Length)
                op = MultiByteOpCodes[il[i++]];
            else
                op = SingleByteOpCodes[b];

            switch (op.OperandType)
            {
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar:
                    i += 1;
                    break;
                case OperandType.InlineVar:
                    i += 2;
                    break;
                case OperandType.InlineBrTarget:
                case OperandType.InlineI:
                case OperandType.ShortInlineR:
                case OperandType.InlineSig:
                case OperandType.InlineString:
                    i += 4;
                    break;
                case OperandType.InlineI8:
                case OperandType.InlineR:
                    i += 8;
                    break;
                case OperandType.InlineSwitch:
                    if (i + 4 <= il.Length)
                    {
                        int count = BitConverter.ToInt32(il, i);
                        i += 4 + (count * 4);
                    }
                    else
                    {
                        yield break;
                    }
                    break;
                case OperandType.InlineMethod:
                case OperandType.InlineField:
                case OperandType.InlineType:
                case OperandType.InlineTok:
                    if (i + 4 <= il.Length)
                    {
                        int token = BitConverter.ToInt32(il, i);
                        i += 4;
                        yield return (op, token);
                    }
                    else
                    {
                        yield break;
                    }
                    break;
            }
        }
    }
}
