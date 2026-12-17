using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace System.Text.Xml.SourceGeneration;

/// <summary>
/// Per-<see cref="Compilation"/> weak cache of resolved Core contracts and lazy syntax-tree indices.
/// Automatically reclaimed when Roslyn collects the immutable <see cref="Compilation"/>.
/// </summary>
internal sealed class CompilationSymbolCache
{
    private static readonly ConditionalWeakTable<Compilation, CompilationSymbolCache> s_byCompilation = new();

    private readonly Compilation _compilation;
    private readonly Lazy<CoreContractsResolution> _coreContracts;
    private readonly Lazy<Dictionary<SyntaxTree, int>> _syntaxTreeIndices;

    private CompilationSymbolCache(Compilation compilation)
    {
        _compilation = compilation;
        _coreContracts = new Lazy<CoreContractsResolution>(ResolveCoreContractsCore, LazyThreadSafetyMode.ExecutionAndPublication);
        _syntaxTreeIndices = new Lazy<Dictionary<SyntaxTree, int>>(BuildSyntaxTreeIndices, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public static CompilationSymbolCache Get(Compilation compilation) =>
        s_byCompilation.GetValue(compilation, static c => new CompilationSymbolCache(c));

    public bool TryGetCoreContracts(
        out IAssemblySymbol coreAssembly,
        out INamedTypeSymbol contextContract,
        out INamedTypeSymbol registrationContract,
        out INamedTypeSymbol settingsContract)
    {
        var resolved = _coreContracts.Value;
        if (resolved.Success)
        {
            coreAssembly = resolved.CoreAssembly!;
            contextContract = resolved.ContextContract!;
            registrationContract = resolved.RegistrationContract!;
            settingsContract = resolved.SettingsContract!;
            return true;
        }

        coreAssembly = null!;
        contextContract = null!;
        registrationContract = null!;
        settingsContract = null!;
        return false;
    }

    public int GetSyntaxTreeIndex(SyntaxTree tree) =>
        _syntaxTreeIndices.Value.TryGetValue(tree, out int index) ? index : -1;

    private CoreContractsResolution ResolveCoreContractsCore()
    {
        IAssemblySymbol? single = null;
        foreach (var assembly in _compilation.SourceModule.ReferencedAssemblySymbols)
        {
            if (assembly.GetTypeByMetadataName("System.Text.Xml.XmlSerializer") is not { DeclaredAccessibility: Accessibility.Public })
                continue;
            if (single is null)
            {
                single = assembly;
            }
            else if (!SymbolEqualityComparer.Default.Equals(single, assembly))
            {
                return default;
            }
        }

        if (single is null)
            return default;

        var coreCache = CoreAssemblyCache.Get(single);
        var cc = coreCache.GetType("System.Text.Xml.Serialization.XmlSerializerContext");
        var rc = coreCache.GetType("System.Text.Xml.Serialization.XmlSerializableAttribute");
        var sc = coreCache.GetType("System.Text.Xml.Serialization.XmlSourceGenerationOptionsAttribute");
        if (cc is null || rc is null || sc is null)
            return default;

        return new CoreContractsResolution(true, single, cc, rc, sc);
    }

    private Dictionary<SyntaxTree, int> BuildSyntaxTreeIndices()
    {
        var map = new Dictionary<SyntaxTree, int>();
        int idx = 0;
        foreach (var tree in _compilation.SyntaxTrees)
        {
            map[tree] = idx++;
        }
        return map;
    }

    private readonly record struct CoreContractsResolution(
        bool Success,
        IAssemblySymbol? CoreAssembly,
        INamedTypeSymbol? ContextContract,
        INamedTypeSymbol? RegistrationContract,
        INamedTypeSymbol? SettingsContract);
}

/// <summary>
/// Per-<see cref="IModuleSymbol"/> weak cache for unique public framework type lookups and
/// compilation-scoped scalar-constructor analysis. Automatically reclaimed when Roslyn collects the
/// owning <see cref="Compilation"/> (never pins old <see cref="IModuleSymbol"/> instances on shared PE symbols).
/// </summary>
internal sealed class ModuleTypeCache
{
    private static readonly ConditionalWeakTable<IModuleSymbol, ModuleTypeCache> s_byModule = new();

    private readonly IModuleSymbol _module;
    private readonly ConcurrentDictionary<string, INamedTypeSymbol?> _uniqueFrameworkTypes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(INamedTypeSymbol Model, IAssemblySymbol Core, bool PreserveInitOnly), (IMethodSymbol? Constructor, string? Error)> _scalarCtors = new(ModelCoreKeyComparer.Instance);

    private ModuleTypeCache(IModuleSymbol module) => _module = module;

    public static ModuleTypeCache Get(IModuleSymbol module) =>
        s_byModule.GetValue(module, static m => new ModuleTypeCache(m));

    public INamedTypeSymbol? GetUniqueFrameworkType(string metadataName) =>
        _uniqueFrameworkTypes.GetOrAdd(metadataName, static (name, mod) => ResolveUniqueFrameworkType(mod, name), _module);

    public bool IsFrameworkType(INamedTypeSymbol type, string metadataName)
    {
        if (!BindingCache.HasFullMetadataName(type, metadataName))
            return false;
        return GetUniqueFrameworkType(metadataName) is { } expected && SymbolEqualityComparer.Default.Equals(type, expected);
    }

    public (IMethodSymbol? Constructor, string? Error) GetOrAddScalarConstructor(
        INamedTypeSymbol model,
        IAssemblySymbol coreAssembly,
        bool preserveInitOnly,
        Func<(IMethodSymbol? Constructor, string? Error)> compute) =>
        _scalarCtors.GetOrAdd((model, coreAssembly, preserveInitOnly), static (_, fn) => fn(), compute);

    private static INamedTypeSymbol? ResolveUniqueFrameworkType(IModuleSymbol module, string metadataName)
    {
        INamedTypeSymbol? found = null;
        foreach (var assembly in module.ReferencedAssemblySymbols)
        {
            var candidate = assembly.GetTypeByMetadataName(metadataName) ?? assembly.ResolveForwardedType(metadataName);
            if (candidate is not { DeclaredAccessibility: Accessibility.Public } || candidate.TypeKind == TypeKind.Error)
                continue;
            if (found is null)
            {
                found = candidate;
            }
            else if (!SymbolEqualityComparer.Default.Equals(found, candidate))
            {
                return null;
            }
        }
        return found;
    }

    private sealed class ModelCoreKeyComparer : IEqualityComparer<(INamedTypeSymbol Model, IAssemblySymbol Core, bool PreserveInitOnly)>
    {
        public static readonly ModelCoreKeyComparer Instance = new();

        public bool Equals((INamedTypeSymbol Model, IAssemblySymbol Core, bool PreserveInitOnly) x, (INamedTypeSymbol Model, IAssemblySymbol Core, bool PreserveInitOnly) y) =>
            x.PreserveInitOnly == y.PreserveInitOnly &&
            SymbolEqualityComparer.Default.Equals(x.Model, y.Model) &&
            SymbolEqualityComparer.Default.Equals(x.Core, y.Core);

        public int GetHashCode((INamedTypeSymbol Model, IAssemblySymbol Core, bool PreserveInitOnly) obj) =>
            HashCode.Combine(
                SymbolEqualityComparer.Default.GetHashCode(obj.Model),
                SymbolEqualityComparer.Default.GetHashCode(obj.Core),
                obj.PreserveInitOnly);
    }
}

/// <summary>
/// Per-<see cref="IAssemblySymbol"/> weak cache for Core library types, capability probes,
/// and referenced BCL scalar / framework type identities.
/// </summary>
internal sealed class CoreAssemblyCache
{
    private static readonly ConditionalWeakTable<IAssemblySymbol, CoreAssemblyCache> s_byAssembly = new();

    private readonly IAssemblySymbol _coreAssembly;
    private readonly ConcurrentDictionary<string, INamedTypeSymbol?> _coreTypes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> _capabilities = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, INamedTypeSymbol?> _uniqueCoreReferencedTypes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, HashSet<INamedTypeSymbol>> _referencedTypesByName = new(StringComparer.Ordinal);
    private readonly Lazy<IAssemblySymbol[]> _referencedAssemblies;

    private CoreAssemblyCache(IAssemblySymbol coreAssembly)
    {
        _coreAssembly = coreAssembly;
        _referencedAssemblies = new Lazy<IAssemblySymbol[]>(CollectReferencedAssemblies, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public static CoreAssemblyCache Get(IAssemblySymbol coreAssembly) =>
        s_byAssembly.GetValue(coreAssembly, static a => new CoreAssemblyCache(a));

    public INamedTypeSymbol? GetType(string metadataName) =>
        _coreTypes.GetOrAdd(metadataName, static (name, asm) => asm.GetTypeByMetadataName(name), _coreAssembly);

    public bool GetCapability(string key, Func<IAssemblySymbol, bool> probe) =>
        _capabilities.GetOrAdd(key, static (_, state) => state.probe(state.asm), (asm: _coreAssembly, probe));

    public INamedTypeSymbol? GetUniqueReferencedFrameworkType(string metadataName) =>
        _uniqueCoreReferencedTypes.GetOrAdd(metadataName, static (name, self) =>
        {
            INamedTypeSymbol? found = null;
            foreach (var assembly in self._referencedAssemblies.Value)
            {
                var candidate = assembly.GetTypeByMetadataName(name) ?? assembly.ResolveForwardedType(name);
                if (candidate is null)
                    continue;
                if (found is null)
                {
                    found = candidate;
                }
                else if (!SymbolEqualityComparer.Default.Equals(found, candidate))
                {
                    return null;
                }
            }
            return found;
        }, this);

    public bool IsNamedScalar(INamedTypeSymbol type)
    {
        if (type.ContainingType is not null)
            return false;
        if (type.MetadataName is "XmlHexBinary")
            return SymbolEqualityComparer.Default.Equals(type, GetType("System.Text.Xml.XmlHexBinary"));
        if (type.MetadataName is "XmlExpandedName")
            return SymbolEqualityComparer.Default.Equals(type, GetType("System.Text.Xml.XmlExpandedName"));
        if (type.MetadataName is "XmlQualifiedName" &&
            type.ContainingNamespace is { Name: "Xml", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } })
            return MatchesReferencedType(type, "System.Xml.XmlQualifiedName");
        if (type.ContainingNamespace is { Name: "Numerics", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } })
        {
            string? numericFullName = type.MetadataName switch
            {
                "BFloat16" => "System.Numerics.BFloat16",
                "Decimal32" => "System.Numerics.Decimal32",
                "Decimal64" => "System.Numerics.Decimal64",
                "Decimal128" => "System.Numerics.Decimal128",
                _ => null,
            };
            return numericFullName is not null && MatchesReferencedType(type, numericFullName);
        }
        if (type.ContainingNamespace is not { Name: "System", ContainingNamespace.IsGlobalNamespace: true })
            return false;
        string? fullName = type.MetadataName switch
        {
            "DateTime" => "System.DateTime",
            "DateTimeOffset" => "System.DateTimeOffset",
            "TimeSpan" => "System.TimeSpan",
            "Guid" => "System.Guid",
            "Uri" => "System.Uri",
            "DateOnly" => "System.DateOnly",
            "TimeOnly" => "System.TimeOnly",
            "Int128" => "System.Int128",
            "UInt128" => "System.UInt128",
            "Version" => "System.Version",
            "Half" => "System.Half",
            _ => null,
        };
        return fullName is not null && MatchesReferencedType(type, fullName);
    }

    public bool IsExtendedFastScalar(INamedTypeSymbol type)
    {
        if (type.ContainingType is not null ||
            type.ContainingNamespace is not { Name: "System", ContainingNamespace.IsGlobalNamespace: true })
            return false;
        string? fullName = type.MetadataName switch
        {
            "DateTime" => "System.DateTime",
            "DateTimeOffset" => "System.DateTimeOffset",
            "TimeSpan" => "System.TimeSpan",
            "Guid" => "System.Guid",
            _ => null,
        };
        return fullName is not null && MatchesReferencedType(type, fullName);
    }

    public bool IsByteMemoryDefinition(INamedTypeSymbol originalDefinition)
    {
        if (originalDefinition.ContainingType is not null ||
            originalDefinition.ContainingNamespace is not { Name: "System", ContainingNamespace.IsGlobalNamespace: true })
            return false;
        string? fullName = originalDefinition.MetadataName switch
        {
            "Memory`1" => "System.Memory`1",
            "ReadOnlyMemory`1" => "System.ReadOnlyMemory`1",
            _ => null,
        };
        return fullName is not null && MatchesReferencedType(originalDefinition, fullName);
    }

    private bool MatchesReferencedType(INamedTypeSymbol symbol, string fullMetadataName)
    {
        var set = _referencedTypesByName.GetOrAdd(fullMetadataName, static (name, self) =>
        {
            var result = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            var refs = self._referencedAssemblies.Value;
            for (int r = 0; r < refs.Length; r++)
            {
                var candidate = refs[r].GetTypeByMetadataName(name) ?? refs[r].ResolveForwardedType(name);
                if (candidate is not null)
                    result.Add(candidate);
            }
            return result;
        }, this);
        return set.Contains(symbol);
    }

    private IAssemblySymbol[] CollectReferencedAssemblies()
    {
        var seen = new HashSet<IAssemblySymbol>(SymbolEqualityComparer.Default);
        var list = new List<IAssemblySymbol>();
        foreach (var module in _coreAssembly.Modules)
        {
            foreach (var referenced in module.ReferencedAssemblySymbols)
            {
                if (seen.Add(referenced))
                    list.Add(referenced);
            }
        }
        return list.ToArray();
    }
}
