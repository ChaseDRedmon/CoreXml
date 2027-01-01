using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace CoreXml.SourceGeneration;

/// <summary>
/// Per-<see cref="Compilation"/> weak cache of resolved Core contracts and lazy syntax-tree indices.
/// Automatically reclaimed when Roslyn collects the immutable <see cref="Compilation"/>.
/// </summary>
internal sealed class CompilationSymbolCache
{
    private static readonly ConditionalWeakTable<Compilation, CompilationSymbolCache> s_byCompilation = [];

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
            if (assembly.GetTypeByMetadataName("CoreXml.XmlSerializer") is not { DeclaredAccessibility: Accessibility.Public })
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
        var cc = coreCache.GetType("CoreXml.Serialization.XmlSerializerContext");
        var rc = coreCache.GetType("CoreXml.Serialization.XmlSerializableAttribute");
        var sc = coreCache.GetType("CoreXml.Serialization.XmlSourceGenerationOptionsAttribute");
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
    private static readonly ConditionalWeakTable<IModuleSymbol, ModuleTypeCache> s_byModule = [];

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
    private static readonly ConditionalWeakTable<IAssemblySymbol, CoreAssemblyCache> s_byAssembly = [];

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
            return SymbolEqualityComparer.Default.Equals(type, GetType("CoreXml.XmlHexBinary"));
        if (type.MetadataName is "XmlExpandedName")
            return SymbolEqualityComparer.Default.Equals(type, GetType("CoreXml.XmlExpandedName"));
        if (type.MetadataName is "XmlQualifiedName" &&
            type.ContainingNamespace is { Name: "Xml", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } })
            return MatchesReferencedType(type, "System.Xml.XmlQualifiedName");
        if (IsModernBclScalar(type))
            return true;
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

    public bool IsBaseExtendedFastScalar(INamedTypeSymbol type)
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

    public bool IsUriType(INamedTypeSymbol type) =>
        type.ContainingType is null &&
        string.Equals(type.MetadataName, "Uri", StringComparison.Ordinal) &&
        type.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true } &&
        MatchesReferencedType(type, "System.Uri");

    public bool IsDateTimeOffsetType(INamedTypeSymbol type) =>
        type.ContainingType is null &&
        string.Equals(type.MetadataName, "DateTimeOffset", StringComparison.Ordinal) &&
        type.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true } &&
        MatchesReferencedType(type, "System.DateTimeOffset");

    public bool IsVersionType(INamedTypeSymbol type) =>
        type.ContainingType is null &&
        string.Equals(type.MetadataName, "Version", StringComparison.Ordinal) &&
        type.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true } &&
        MatchesReferencedType(type, "System.Version");

    public bool IsXmlHexBinaryType(INamedTypeSymbol type) =>
        type.ContainingType is null &&
        string.Equals(type.MetadataName, "XmlHexBinary", StringComparison.Ordinal) &&
        SymbolEqualityComparer.Default.Equals(type, GetType("CoreXml.XmlHexBinary"));

    public bool IsMemoryByteType(INamedTypeSymbol type) =>
        type.TypeArguments is [{ SpecialType: SpecialType.System_Byte }] &&
        string.Equals(type.OriginalDefinition.MetadataName, "Memory`1", StringComparison.Ordinal) &&
        IsByteMemoryDefinition(type.OriginalDefinition);

    public bool IsReadOnlyMemoryByteType(INamedTypeSymbol type) =>
        type.TypeArguments is [{ SpecialType: SpecialType.System_Byte }] &&
        string.Equals(type.OriginalDefinition.MetadataName, "ReadOnlyMemory`1", StringComparison.Ordinal) &&
        IsByteMemoryDefinition(type.OriginalDefinition);

    public bool IsBigIntegerType(INamedTypeSymbol type) =>
        type.ContainingType is null &&
        type.Arity == 0 &&
        string.Equals(type.MetadataName, "BigInteger", StringComparison.Ordinal) &&
        type.ContainingNamespace is { Name: "Numerics", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } &&
        MatchesReferencedType(type, "System.Numerics.BigInteger");

    public bool IsRuneType(INamedTypeSymbol type) =>
        type.ContainingType is null &&
        type.Arity == 0 &&
        string.Equals(type.MetadataName, "Rune", StringComparison.Ordinal) &&
        type.ContainingNamespace is { Name: "Text", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } &&
        MatchesReferencedType(type, "System.Text.Rune");

    public bool IsIPAddressType(INamedTypeSymbol type) =>
        type.ContainingType is null &&
        type.Arity == 0 &&
        string.Equals(type.MetadataName, "IPAddress", StringComparison.Ordinal) &&
        type.ContainingNamespace is { Name: "Net", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } &&
        MatchesReferencedType(type, "System.Net.IPAddress");

    public bool IsIPNetworkType(INamedTypeSymbol type) =>
        type.ContainingType is null &&
        type.Arity == 0 &&
        string.Equals(type.MetadataName, "IPNetwork", StringComparison.Ordinal) &&
        type.ContainingNamespace is { Name: "Net", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } &&
        MatchesReferencedType(type, "System.Net.IPNetwork");

    public bool IsIPEndPointType(INamedTypeSymbol type) =>
        type.ContainingType is null &&
        type.Arity == 0 &&
        string.Equals(type.MetadataName, "IPEndPoint", StringComparison.Ordinal) &&
        type.ContainingNamespace is { Name: "Net", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } &&
        MatchesReferencedType(type, "System.Net.IPEndPoint");

    public bool IsTimeZoneInfoType(INamedTypeSymbol type) =>
        type.ContainingType is null &&
        type.Arity == 0 &&
        string.Equals(type.MetadataName, "TimeZoneInfo", StringComparison.Ordinal) &&
        type.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true } &&
        MatchesReferencedType(type, "System.TimeZoneInfo");

    public bool IsCultureInfoType(INamedTypeSymbol type) =>
        type.ContainingType is null &&
        type.Arity == 0 &&
        string.Equals(type.MetadataName, "CultureInfo", StringComparison.Ordinal) &&
        type.ContainingNamespace is { Name: "Globalization", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } &&
        MatchesReferencedType(type, "System.Globalization.CultureInfo");

    public bool IsComplexType(INamedTypeSymbol type) =>
        type.ContainingType is null &&
        type.Arity == 0 &&
        string.Equals(type.MetadataName, "Complex", StringComparison.Ordinal) &&
        type.ContainingNamespace is { Name: "Numerics", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } &&
        MatchesReferencedType(type, "System.Numerics.Complex");

    public bool IsArraySegmentByteType(INamedTypeSymbol type) =>
        type.TypeArguments is [{ SpecialType: SpecialType.System_Byte }] &&
        string.Equals(type.OriginalDefinition.MetadataName, "ArraySegment`1", StringComparison.Ordinal) &&
        IsArraySegmentDefinition(type.OriginalDefinition);

    public bool IsArraySegmentDefinition(INamedTypeSymbol originalDefinition) =>
        originalDefinition.ContainingType is null &&
        originalDefinition.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true } &&
        string.Equals(originalDefinition.MetadataName, "ArraySegment`1", StringComparison.Ordinal) &&
        MatchesReferencedType(originalDefinition, "System.ArraySegment`1");

    public bool IsModernBclScalar(INamedTypeSymbol type) =>
        IsBigIntegerType(type) || IsRuneType(type) || IsIPAddressType(type) ||
        IsIPNetworkType(type) || IsIPEndPointType(type) || IsTimeZoneInfoType(type) ||
        IsCultureInfoType(type) || IsComplexType(type) || IsArraySegmentByteType(type);

    public bool IsFixedBoundedModernBclScalar(INamedTypeSymbol type) =>
        IsRuneType(type) || IsIPAddressType(type) || IsIPNetworkType(type) ||
        IsIPEndPointType(type) || IsComplexType(type);

    public bool IsXmlQualifiedNameType(INamedTypeSymbol type) =>
        type.ContainingType is null &&
        type.Arity == 0 &&
        string.Equals(type.MetadataName, "XmlQualifiedName", StringComparison.Ordinal) &&
        type.ContainingNamespace is { Name: "Xml", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } &&
        MatchesReferencedType(type, "System.Xml.XmlQualifiedName");

    public bool IsXmlExpandedNameType(INamedTypeSymbol type) =>
        type.ContainingType is null &&
        type.Arity == 0 &&
        string.Equals(type.MetadataName, "XmlExpandedName", StringComparison.Ordinal) &&
        SymbolEqualityComparer.Default.Equals(type, GetType("CoreXml.XmlExpandedName"));

    public bool IsQualifiedNameType(INamedTypeSymbol type) =>
        IsXmlQualifiedNameType(type) || IsXmlExpandedNameType(type);

    public bool IsVariableLengthModernOrQNameScalar(INamedTypeSymbol type) =>
        IsBigIntegerType(type) || IsArraySegmentByteType(type) ||
        IsTimeZoneInfoType(type) || IsCultureInfoType(type) || IsQualifiedNameType(type);

    public bool IsNet11ExtendedNumeric(INamedTypeSymbol type)
    {
        if (type.ContainingType is not null ||
            type.ContainingNamespace is not { Name: "Numerics", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } })
            return false;
        string? fullName = type.MetadataName switch
        {
            "BFloat16" => "System.Numerics.BFloat16",
            "Decimal32" => "System.Numerics.Decimal32",
            "Decimal64" => "System.Numerics.Decimal64",
            "Decimal128" => "System.Numerics.Decimal128",
            _ => null,
        };
        return fullName is not null && MatchesReferencedType(type, fullName);
    }

    public bool IsVariableLengthExtendedFastScalar(INamedTypeSymbol type) =>
        IsUriType(type) || IsXmlHexBinaryType(type) || IsMemoryByteType(type) || IsReadOnlyMemoryByteType(type);

    public bool IsExtendedFastScalar(INamedTypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_Char)
            return true;
        if (IsXmlHexBinaryType(type) || IsMemoryByteType(type) || IsReadOnlyMemoryByteType(type) || IsNet11ExtendedNumeric(type))
            return true;
        if (type.ContainingType is not null ||
            type.ContainingNamespace is not { Name: "System", ContainingNamespace.IsGlobalNamespace: true })
            return false;
        string? fullName = type.MetadataName switch
        {
            "DateTime" => "System.DateTime",
            "DateTimeOffset" => "System.DateTimeOffset",
            "TimeSpan" => "System.TimeSpan",
            "Guid" => "System.Guid",
            "Half" => "System.Half",
            "Int128" => "System.Int128",
            "UInt128" => "System.UInt128",
            "DateOnly" => "System.DateOnly",
            "TimeOnly" => "System.TimeOnly",
            "Uri" => "System.Uri",
            "Version" => "System.Version",
            _ => null,
        };
        return fullName is not null && MatchesReferencedType(type, fullName);
    }

    public bool CanEmitExtendedFastWriteScalars =>
        GetCapability("CanEmitExtendedFastWriteScalars", static asm =>
        {
            var buf = Get(asm).GetType("CoreXml.Internal.FastUtf8Buffer");
            if (buf is not INamedTypeSymbol bufType) return false;
            var writeFormats = bufType.GetMembers("WriteFormat").OfType<IMethodSymbol>()
                .Where(m => !m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public && m.Parameters.Length == 1)
                .Select(m => m.Parameters[0].Type)
                .ToArray();
            bool hasFormats =
                writeFormats.Any(t => t.SpecialType == SpecialType.System_Char) &&
                writeFormats.Any(t => t is INamedTypeSymbol n && BindingCache.HasMetadataName(n, "System", "Half")) &&
                writeFormats.Any(t => t is INamedTypeSymbol n && BindingCache.HasMetadataName(n, "System", "Int128")) &&
                writeFormats.Any(t => t is INamedTypeSymbol n && BindingCache.HasMetadataName(n, "System", "UInt128")) &&
                writeFormats.Any(t => t is INamedTypeSymbol n && BindingCache.HasMetadataName(n, "System", "DateOnly")) &&
                writeFormats.Any(t => t is INamedTypeSymbol n && BindingCache.HasMetadataName(n, "System", "TimeOnly")) &&
                writeFormats.Any(t => t is INamedTypeSymbol n && BindingCache.HasMetadataName(n, "System", "Version"));
            if (!hasFormats) return false;

            bool hasBase64Memory = bufType.GetMembers("WriteBase64").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public && m.Parameters.Length == 1 &&
                m.Parameters[0].Type is INamedTypeSymbol rom &&
                BindingCache.HasMetadataName(rom.OriginalDefinition, "System", "ReadOnlyMemory`1") &&
                rom.TypeArguments is [{ SpecialType: SpecialType.System_Byte }]);
            if (!hasBase64Memory) return false;

            var writeHex = bufType.GetMembers("WriteHex").OfType<IMethodSymbol>()
                .Where(m => !m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public && m.Parameters.Length == 1)
                .ToArray();
            bool hasHexSpan = writeHex.Any(m =>
                m.Parameters[0].Type is INamedTypeSymbol span &&
                BindingCache.HasMetadataName(span.OriginalDefinition, "System", "ReadOnlySpan`1") &&
                span.TypeArguments is [{ SpecialType: SpecialType.System_Byte }]);
            bool hasHexMemory = writeHex.Any(m =>
                m.Parameters[0].Type is INamedTypeSymbol rom &&
                BindingCache.HasMetadataName(rom.OriginalDefinition, "System", "ReadOnlyMemory`1") &&
                rom.TypeArguments is [{ SpecialType: SpecialType.System_Byte }]);
            if (!hasHexSpan || !hasHexMemory) return false;

            return bufType.GetMembers("WriteExtendedNumeric").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m.Arity == 1 && m.Parameters.Length == 1);
        });

    public bool CanEmitExtendedFastReadScalars =>
        GetCapability("CanEmitExtendedFastReadScalars", static asm =>
        {
            var cache = Get(asm);
            if (cache.GetType("CoreXml.Internal.FastXmlReader") is not INamedTypeSymbol readerType) return false;
            if (cache.GetType("CoreXml.Internal.FastScalar") is not INamedTypeSymbol scalarType) return false;

            static bool HasReaderTry(INamedTypeSymbol owner, string name, int arity = 0) =>
                owner.GetMembers(name).OfType<IMethodSymbol>().Any(m =>
                    !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public &&
                    m.Arity == arity &&
                    m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                    m.Parameters.Length == 1 && m.Parameters[0].RefKind == RefKind.Out);

            static bool HasStaticScalar(INamedTypeSymbol owner, string name, int paramCount, int arity = 0) =>
                owner.GetMembers(name).OfType<IMethodSymbol>().Any(m =>
                    m.IsStatic && m.DeclaredAccessibility == Accessibility.Public &&
                    m.Arity == arity &&
                    m.Parameters.Length == paramCount);

            return HasReaderTry(readerType, "TryReadByte") &&
                   HasReaderTry(readerType, "TryReadSByte") &&
                   HasReaderTry(readerType, "TryReadInt16") &&
                   HasReaderTry(readerType, "TryReadUInt16") &&
                   HasReaderTry(readerType, "TryReadUInt32") &&
                   HasReaderTry(readerType, "TryReadUInt64") &&
                   HasReaderTry(readerType, "TryReadTimeSpan") &&
                   HasReaderTry(readerType, "TryReadChar") &&
                   HasReaderTry(readerType, "TryReadHalf") &&
                   HasReaderTry(readerType, "TryReadInt128") &&
                   HasReaderTry(readerType, "TryReadUInt128") &&
                   HasReaderTry(readerType, "TryReadDateOnly") &&
                   HasReaderTry(readerType, "TryReadTimeOnly") &&
                   HasReaderTry(readerType, "TryReadHexBinary") &&
                   HasReaderTry(readerType, "TryReadMemoryByte") &&
                   HasReaderTry(readerType, "TryReadReadOnlyMemoryByte") &&
                   HasReaderTry(readerType, "TryReadVersion") &&
                   HasReaderTry(readerType, "TryReadExtendedNumeric", arity: 1) &&
                   HasStaticScalar(scalarType, "ParseChar", 1) &&
                   HasStaticScalar(scalarType, "ParseHalf", 1) &&
                   HasStaticScalar(scalarType, "ParseInt128", 1) &&
                   HasStaticScalar(scalarType, "ParseUInt128", 1) &&
                   HasStaticScalar(scalarType, "ParseDateOnly", 1) &&
                   HasStaticScalar(scalarType, "ParseTimeOnly", 1) &&
                   HasStaticScalar(scalarType, "ParseUri", 1) &&
                   HasStaticScalar(scalarType, "TryParseUri", 2) &&
                   HasStaticScalar(scalarType, "ParseVersion", 1) &&
                   HasStaticScalar(scalarType, "TryParseVersion", 2) &&
                   HasStaticScalar(scalarType, "ParseHexBinary", 1) &&
                   HasStaticScalar(scalarType, "ParseMemoryByte", 1) &&
                   HasStaticScalar(scalarType, "ParseReadOnlyMemoryByte", 1) &&
                   HasStaticScalar(scalarType, "ParseExtendedNumeric", 1, arity: 1) &&
                   HasStaticScalar(scalarType, "TryParseExtendedNumeric", 2, arity: 1);
        });

    public bool CanEmitModernBclFastWriteScalars =>
        GetCapability("CanEmitModernBclFastWriteScalars", static asm =>
        {
            var buf = Get(asm).GetType("CoreXml.Internal.FastUtf8Buffer");
            if (buf is not INamedTypeSymbol bufType) return false;
            var writeFormats1 = bufType.GetMembers("WriteFormat").OfType<IMethodSymbol>()
                .Where(m => !m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public && m.Parameters.Length == 1)
                .Select(m => m.Parameters[0].Type)
                .ToArray();
            bool hasFormats1 =
                writeFormats1.Any(t => t is INamedTypeSymbol n && n.Arity == 0 && BindingCache.HasFullMetadataName(n, "System.Numerics.BigInteger")) &&
                writeFormats1.Any(t => t is INamedTypeSymbol n && n.Arity == 0 && BindingCache.HasFullMetadataName(n, "System.Text.Rune")) &&
                writeFormats1.Any(t => t is INamedTypeSymbol n && n.Arity == 0 && BindingCache.HasFullMetadataName(n, "System.Net.IPAddress")) &&
                writeFormats1.Any(t => t is INamedTypeSymbol n && n.Arity == 0 && BindingCache.HasFullMetadataName(n, "System.Net.IPNetwork")) &&
                writeFormats1.Any(t => t is INamedTypeSymbol n && n.Arity == 0 && BindingCache.HasFullMetadataName(n, "System.Net.IPEndPoint")) &&
                writeFormats1.Any(t => t is INamedTypeSymbol n && n.Arity == 0 && BindingCache.HasMetadataName(n, "System", "TimeZoneInfo")) &&
                writeFormats1.Any(t => t is INamedTypeSymbol n && n.Arity == 0 && BindingCache.HasFullMetadataName(n, "System.Globalization.CultureInfo")) &&
                writeFormats1.Any(t => t is INamedTypeSymbol n && n.Arity == 0 && BindingCache.HasFullMetadataName(n, "System.Numerics.Complex"));
            if (!hasFormats1) return false;

            var writeFormats2 = bufType.GetMembers("WriteFormat").OfType<IMethodSymbol>()
                .Where(m => !m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                            m.Parameters.Length == 2 && m.Parameters[1].Type.SpecialType == SpecialType.System_Boolean)
                .Select(m => m.Parameters[0].Type)
                .ToArray();
            bool hasFormats2 =
                writeFormats2.Any(t => t is INamedTypeSymbol n && n.Arity == 0 && BindingCache.HasFullMetadataName(n, "System.Text.Rune")) &&
                writeFormats2.Any(t => t is INamedTypeSymbol n && n.Arity == 0 && BindingCache.HasMetadataName(n, "System", "TimeZoneInfo")) &&
                writeFormats2.Any(t => t is INamedTypeSymbol n && n.Arity == 0 && BindingCache.HasFullMetadataName(n, "System.Globalization.CultureInfo"));
            if (!hasFormats2) return false;

            return bufType.GetMembers("WriteBase64").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public && m.Parameters.Length == 1 &&
                m.Parameters[0].Type is INamedTypeSymbol seg &&
                BindingCache.HasMetadataName(seg.OriginalDefinition, "System", "ArraySegment`1") &&
                seg.TypeArguments is [{ SpecialType: SpecialType.System_Byte }]);
        });

    public bool CanEmitModernBclFastReadScalars =>
        GetCapability("CanEmitModernBclFastReadScalars", static asm =>
        {
            var cache = Get(asm);
            if (cache.GetType("CoreXml.Internal.FastXmlReader") is not INamedTypeSymbol readerType) return false;
            if (cache.GetType("CoreXml.Internal.FastScalar") is not INamedTypeSymbol scalarType) return false;

            static bool HasReaderTry(INamedTypeSymbol owner, string name) =>
                owner.GetMembers(name).OfType<IMethodSymbol>().Any(m =>
                    !m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                    m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                    m.Parameters.Length == 1 && m.Parameters[0].RefKind == RefKind.Out);

            static bool HasStaticScalar(INamedTypeSymbol owner, string name, int paramCount) =>
                owner.GetMembers(name).OfType<IMethodSymbol>().Any(m =>
                    m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                    m.Parameters.Length == paramCount);

            return HasReaderTry(readerType, "TryReadBigInteger") &&
                   HasReaderTry(readerType, "TryReadRune") &&
                   HasReaderTry(readerType, "TryReadIPAddress") &&
                   HasReaderTry(readerType, "TryReadIPNetwork") &&
                   HasReaderTry(readerType, "TryReadIPEndPoint") &&
                   HasReaderTry(readerType, "TryReadTimeZoneInfo") &&
                   HasReaderTry(readerType, "TryReadCultureInfo") &&
                   HasReaderTry(readerType, "TryReadComplex") &&
                   HasReaderTry(readerType, "TryReadArraySegmentByte") &&
                   HasStaticScalar(scalarType, "ParseBigInteger", 1) &&
                   HasStaticScalar(scalarType, "TryParseBigInteger", 2) &&
                   HasStaticScalar(scalarType, "ParseRune", 1) &&
                   HasStaticScalar(scalarType, "TryParseRune", 2) &&
                   HasStaticScalar(scalarType, "ParseIPAddress", 1) &&
                   HasStaticScalar(scalarType, "TryParseIPAddress", 2) &&
                   HasStaticScalar(scalarType, "ParseIPNetwork", 1) &&
                   HasStaticScalar(scalarType, "TryParseIPNetwork", 2) &&
                   HasStaticScalar(scalarType, "ParseIPEndPoint", 1) &&
                   HasStaticScalar(scalarType, "TryParseIPEndPoint", 2) &&
                   HasStaticScalar(scalarType, "ParseTimeZoneInfo", 1) &&
                   HasStaticScalar(scalarType, "TryParseTimeZoneInfo", 2) &&
                   HasStaticScalar(scalarType, "ParseCultureInfo", 1) &&
                   HasStaticScalar(scalarType, "TryParseCultureInfo", 2) &&
                   HasStaticScalar(scalarType, "ParseComplex", 1) &&
                   HasStaticScalar(scalarType, "TryParseComplex", 2) &&
                   HasStaticScalar(scalarType, "ParseArraySegmentByte", 1) &&
                   HasStaticScalar(scalarType, "TryParseArraySegmentByte", 2);
        });

    public bool CanEmitQNameFastWrite =>
        GetCapability("CanEmitQNameFastWrite", static asm =>
        {
            var cache = Get(asm);
            if (cache.GetType("CoreXml.Internal.FastUtf8Buffer") is not INamedTypeSymbol bufType) return false;
            if (cache.GetType("CoreXml.Xml10Edition") is not INamedTypeSymbol editionType) return false;
            if (cache.GetType("CoreXml.XmlName") is not INamedTypeSymbol xmlNameType) return false;
            if (cache.GetType("CoreXml.XmlSerializerOptions") is not INamedTypeSymbol optType) return false;
            if (cache.GetType("CoreXml.Internal.FastXmlEscape") is not INamedTypeSymbol escapeType) return false;

            bool hasWriteQName = bufType.GetMembers("WriteQualifiedNameElement").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.Parameters.Length == 8 && SymbolEqualityComparer.Default.Equals(m.Parameters[7].Type, editionType));
            bool hasWriteExpanded = bufType.GetMembers("WriteExpandedNameElement").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.Parameters.Length == 8 && SymbolEqualityComparer.Default.Equals(m.Parameters[7].Type, editionType));
            bool hasValidNcName = xmlNameType.GetMembers("IsValidNCName").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.Parameters.Length == 2 && m.Parameters[0].Type.SpecialType == SpecialType.System_String &&
                SymbolEqualityComparer.Default.Equals(m.Parameters[1].Type, editionType));
            bool hasEditionProp = optType.GetMembers("XmlEdition").OfType<IPropertySymbol>().Any(p =>
                !p.IsStatic && p.DeclaredAccessibility == Accessibility.Public &&
                SymbolEqualityComparer.Default.Equals(p.Type, editionType));
            bool hasEscapeAttr = escapeType.GetMembers("WriteAttribute").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.Parameters.Length == 2 && m.Parameters[0].RefKind == RefKind.Ref &&
                SymbolEqualityComparer.Default.Equals(m.Parameters[0].Type, bufType) &&
                m.Parameters[1].Type.SpecialType == SpecialType.System_String);
            bool hasEscapeText = escapeType.GetMembers("WriteText").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.Parameters.Length == 2 && m.Parameters[0].RefKind == RefKind.Ref &&
                SymbolEqualityComparer.Default.Equals(m.Parameters[0].Type, bufType) &&
                m.Parameters[1].Type.SpecialType == SpecialType.System_String);

            return hasWriteQName && hasWriteExpanded && hasValidNcName && hasEditionProp && hasEscapeAttr && hasEscapeText;
        });

    public bool CanEmitQNameFastRead =>
        GetCapability("CanEmitQNameFastRead", static asm =>
        {
            var cache = Get(asm);
            if (cache.GetType("CoreXml.Internal.FastXmlReader") is not INamedTypeSymbol readerType) return false;
            if (cache.GetType("CoreXml.Xml10Edition") is not INamedTypeSymbol editionType) return false;
            if (cache.GetType("CoreXml.XmlName") is not INamedTypeSymbol xmlNameType) return false;
            if (cache.GetType("CoreXml.XmlSerializerOptions") is not INamedTypeSymbol optType) return false;

            static bool HasReaderTryOut(INamedTypeSymbol owner, string name) =>
                owner.GetMembers(name).OfType<IMethodSymbol>().Any(m =>
                    !m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                    m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                    m.Parameters.Length == 1 && m.Parameters[0].RefKind == RefKind.Out);

            static bool HasReaderTryParseString(INamedTypeSymbol owner, string name) =>
                owner.GetMembers(name).OfType<IMethodSymbol>().Any(m =>
                    !m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                    m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                    m.Parameters.Length == 2 && m.Parameters[0].Type.SpecialType == SpecialType.System_String &&
                    m.Parameters[1].RefKind == RefKind.Out);

            bool hasSpanNcName = xmlNameType.GetMembers("IsValidNCName").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.Parameters.Length == 2 &&
                m.Parameters[0].Type is INamedTypeSymbol sp &&
                BindingCache.HasMetadataName(sp.OriginalDefinition, "System", "ReadOnlySpan`1") &&
                sp.TypeArguments is [{ SpecialType: SpecialType.System_Char }] &&
                SymbolEqualityComparer.Default.Equals(m.Parameters[1].Type, editionType));

            bool hasEditionProp = optType.GetMembers("XmlEdition").OfType<IPropertySymbol>().Any(p =>
                !p.IsStatic && p.DeclaredAccessibility == Accessibility.Public &&
                SymbolEqualityComparer.Default.Equals(p.Type, editionType));

            return HasReaderTryOut(readerType, "TryReadQualifiedName") &&
                   HasReaderTryOut(readerType, "TryReadExpandedName") &&
                   HasReaderTryParseString(readerType, "TryParseQualifiedNameInScope") &&
                   HasReaderTryParseString(readerType, "TryParseExpandedNameInScope") &&
                   hasSpanNcName &&
                   hasEditionProp;
        });

    public bool CanEmitDataContractDateTimeOffset =>
        GetCapability("CanEmitDataContractDateTimeOffset", static asm =>
        {
            var helper = Get(asm).GetType("CoreXml.Internal.DataContractFastHelper");
            if (helper is not INamedTypeSymbol helperType) return false;
            bool hasWrite = helperType.GetMembers("WriteDataContractDateTimeOffset").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.Parameters.Length == 6 && m.Parameters[0].RefKind == RefKind.Ref);
            bool hasRead = helperType.GetMembers("TryReadDataContractDateTimeOffset").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 2 && m.Parameters[0].RefKind == RefKind.Ref && m.Parameters[1].RefKind == RefKind.Out);
            return hasWrite && hasRead;
        });

    public bool CanEmitLeafConverterBridge =>
        GetCapability("CanEmitLeafConverterBridge", static asm =>
        {
            var cache = Get(asm);
            if (cache.GetType("CoreXml.Internal.FastConverterBridge") is not INamedTypeSymbol bridgeType) return false;
            if (cache.GetType("CoreXml.Internal.FastXmlReader") is not INamedTypeSymbol readerType) return false;

            bool hasWriteLeaf = bridgeType.GetMembers("WriteLeafWithConverter").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.Parameters.Length == 9 && m.Parameters[0].RefKind == RefKind.Ref);
            bool hasTryWriteLeaf = bridgeType.GetMembers("TryWriteLeafWithConverter").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 16 && m.Parameters[0].RefKind == RefKind.Ref);
            bool hasReadLeaf = bridgeType.GetMembers("ReadLeafWithConverter").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.Parameters.Length == 6);
            bool hasCapture = readerType.GetMembers("TryCaptureCurrentElementSlice").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 4 &&
                m.Parameters[0].RefKind == RefKind.Out &&
                m.Parameters[1].RefKind == RefKind.Out &&
                m.Parameters[2].RefKind == RefKind.Out &&
                m.Parameters[3].RefKind == RefKind.Out);
            bool hasGetSlice = readerType.GetMembers("GetSlice").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.Parameters.Length == 2);
            return hasWriteLeaf && hasTryWriteLeaf && hasReadLeaf && hasCapture && hasGetSlice;
        });

    public bool CanEmitCoreLeafConverterBridge =>
        GetCapability("CanEmitCoreLeafConverterBridge", static asm =>
        {
            var cache = Get(asm);
            if (cache.GetType("CoreXml.Internal.FastConverterBridge") is not INamedTypeSymbol bridgeType) return false;
            bool hasWriteGeneric = bridgeType.GetMembers("WriteCoreLeafWithConverter").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m.Arity == 1 && m.Parameters.Length == 5);
            bool hasWriteNonGeneric = bridgeType.GetMembers("WriteCoreLeafWithConverter").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m.Arity == 0 && m.Parameters.Length == 5);
            bool hasReadGeneric = bridgeType.GetMembers("ReadCoreLeafWithConverter").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m.Arity == 1 && m.Parameters.Length == 4);
            bool hasReadNonGeneric = bridgeType.GetMembers("ReadCoreLeafWithConverter").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m.Arity == 0 && m.Parameters.Length == 4);
            return hasWriteGeneric && hasWriteNonGeneric && hasReadGeneric && hasReadNonGeneric;
        });

    public bool CanEmitElementNodeFastBridge =>
        GetCapability("CanEmitElementNodeFastBridge", static asm =>
        {
            var cache = Get(asm);
            if (cache.GetType("CoreXml.Internal.FastConverterBridge") is not INamedTypeSymbol bridgeType) return false;
            bool hasWriteCoreElem = bridgeType.GetMembers("WriteCoreElementNode").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public && m.Parameters.Length == 6);
            bool hasBeginBudget = bridgeType.GetMembers("BeginElementNodeBudget").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public && m.Parameters.Length == 1);
            bool hasEndBudget = bridgeType.GetMembers("EndElementNodeBudget").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public && m.Parameters.Length == 1);
            return hasWriteCoreElem && hasBeginBudget && hasEndBudget;
        });

    public bool CanEmitFastDictionaryEntryTags =>
        GetCapability("CanEmitFastDictionaryEntryTags", static asm =>
        {
            var reader = Get(asm).GetType("CoreXml.Internal.FastXmlReader");
            if (reader is not INamedTypeSymbol readerType) return false;
            bool hasOpen = readerType.GetMembers("TryReadFastDictionaryEntryOpenTag").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && !m.IsGenericMethod &&
                m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 1 &&
                m.Parameters[0].RefKind == RefKind.Out &&
                m.Parameters[0].Type.SpecialType == SpecialType.System_String);
            bool hasVal = readerType.GetMembers("TryReadSimpleDictionaryValueOpenTag").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && !m.IsGenericMethod &&
                m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 0);
            bool hasClose = readerType.GetMembers("TryReadSimpleDictionaryEntryCloseTag").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && !m.IsGenericMethod &&
                m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 0);
            return hasOpen && hasVal && hasClose;
        });

    public bool CanEmitDictionaryEntryKeyFastRead =>
        GetCapability("CanEmitDictionaryEntryKeyFastRead", static asm =>
        {
            var reader = Get(asm).GetType("CoreXml.Internal.FastXmlReader");
            if (reader is not INamedTypeSymbol readerType) return false;
            return readerType.GetMembers("TryReadDictionaryEntryKey").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && !m.IsGenericMethod &&
                m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 2 &&
                m.Parameters[0].RefKind == RefKind.Out &&
                m.Parameters[0].Type.SpecialType == SpecialType.System_String &&
                m.Parameters[1].RefKind == RefKind.None &&
                m.Parameters[1].Type.SpecialType == SpecialType.System_Boolean);
        });

    public bool CanEmitDictionaryKeyPolicyFastWrite =>
        GetCapability("CanEmitDictionaryKeyPolicyFastWrite", static asm =>
        {
            var cache = Get(asm);
            if (cache.GetType("CoreXml.XmlNamingPolicy") is not INamedTypeSymbol policyType) return false;
            if (cache.GetType("CoreXml.XmlSerializerOptions") is not INamedTypeSymbol optType) return false;
            bool hasConvert = policyType.GetMembers("ConvertName").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_String &&
                m.Parameters.Length == 1 && m.Parameters[0].Type.SpecialType == SpecialType.System_String);
            bool hasProp = optType.GetMembers("DictionaryKeyPolicy").OfType<IPropertySymbol>().Any(p =>
                !p.IsStatic && p.DeclaredAccessibility == Accessibility.Public &&
                SymbolEqualityComparer.Default.Equals(p.Type, policyType));
            return hasConvert && hasProp;
        });

    public bool CanEmitTypedFastPathInterface =>
        GetCapability("CanEmitTypedFastPathInterface", static asm =>
        {
            var iface = Get(asm).GetType("CoreXml.Internal.IXmlTypedFastPath`1");
            if (iface is not { TypeKind: TypeKind.Interface, DeclaredAccessibility: Accessibility.Public, Arity: 1 })
                return false;
            var methods = iface.GetMembers().OfType<IMethodSymbol>().ToArray();
            int trySerializeCount = 0;
            int trySerializeToStringCount = 0;
            int tryDeserializeCount = 0;
            for (int i = 0; i < methods.Length; i++)
            {
                IMethodSymbol m = methods[i];
                if (m.IsStatic || m.IsGenericMethod || m.ReturnType.SpecialType != SpecialType.System_Boolean || m.Parameters.Length != 2)
                    continue;
                if (string.Equals(m.Name, "TrySerialize", StringComparison.Ordinal) && m.Parameters[0].RefKind == RefKind.In)
                    trySerializeCount++;
                else if (string.Equals(m.Name, "TrySerializeToString", StringComparison.Ordinal) &&
                         m.Parameters[0].RefKind == RefKind.In && m.Parameters[1].RefKind == RefKind.Out &&
                         m.Parameters[1].Type.SpecialType == SpecialType.System_String)
                    trySerializeToStringCount++;
                else if (string.Equals(m.Name, "TryDeserialize", StringComparison.Ordinal) && m.Parameters[1].RefKind == RefKind.Out)
                    tryDeserializeCount++;
            }
            bool hasSupportsFastDeserialize = iface.GetMembers("SupportsFastDeserialize").OfType<IPropertySymbol>().Any(p =>
                !p.IsStatic && p.Type.SpecialType == SpecialType.System_Boolean && p.GetMethod is not null);
            return hasSupportsFastDeserialize && trySerializeCount == 4 && trySerializeToStringCount == 1 && tryDeserializeCount == 2;
        });

    public bool CanEmitCaseInsensitiveFastRead =>
        GetCapability("CanEmitCaseInsensitiveFastRead", static asm =>
        {
            var reader = Get(asm).GetType("CoreXml.Internal.FastXmlReader");
            if (reader is not INamedTypeSymbol readerType) return false;
            bool hasReadAttrIc = readerType.GetMembers("ReadAttributeIgnoreCase").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.Parameters.Length == 1 && m.Parameters[0].Type.SpecialType == SpecialType.System_String);
            bool hasIsNameSpanIc = readerType.GetMembers("IsNameIgnoreCase").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 2 &&
                m.Parameters[1].Type is INamedTypeSymbol span &&
                BindingCache.HasMetadataName(span.OriginalDefinition, "System", "ReadOnlySpan`1") &&
                span.TypeArguments[0].SpecialType == SpecialType.System_Byte);
            bool hasIsNameStringIc = readerType.GetMembers("IsNameIgnoreCase").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 2 &&
                m.Parameters[1].Type.SpecialType == SpecialType.System_String);
            return hasReadAttrIc && hasIsNameSpanIc && hasIsNameStringIc;
        });

    public bool CanEmitPolymorphicFastWrite =>
        GetCapability("CanEmitPolymorphicFastWrite", static asm =>
        {
            var cache = Get(asm);
            if (cache.GetType("CoreXml.Internal.FastUtf8Buffer") is not INamedTypeSymbol bufType) return false;
            if (cache.GetType("CoreXml.Internal.FastXmlEscape") is not INamedTypeSymbol escapeType) return false;
            if (cache.GetType("CoreXml.Internal.XmlThrowHelper") is not INamedTypeSymbol throwHelperType) return false;
            if (cache.GetType("CoreXml.XmlSerializerOptions") is not INamedTypeSymbol optType) return false;
            if (cache.GetType("CoreXml.XmlExpandedName") is not INamedTypeSymbol expType) return false;
            if (cache.GetType("CoreXml.XmlName") is not INamedTypeSymbol xmlNameType) return false;
            if (cache.GetType("CoreXml.Xml10Edition") is not INamedTypeSymbol editionType) return false;
            if (cache.GetType("CoreXml.XmlProcessingException") is null) return false;

            static bool HasPublicProp(INamedTypeSymbol owner, string name) =>
                owner.GetMembers(name).OfType<IPropertySymbol>().Any(p =>
                    !p.IsStatic && !p.IsIndexer && p.DeclaredAccessibility == Accessibility.Public &&
                    p.GetMethod is { IsStatic: false, DeclaredAccessibility: Accessibility.Public });

            bool hasEscapeAttr = escapeType.GetMembers("WriteAttribute").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.Parameters.Length == 2 && m.Parameters[0].RefKind == RefKind.Ref &&
                SymbolEqualityComparer.Default.Equals(m.Parameters[0].Type, bufType) &&
                m.Parameters[1].Type.SpecialType == SpecialType.System_String);
            bool hasEscapeText = escapeType.GetMembers("WriteText").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.Parameters.Length == 2 && m.Parameters[0].RefKind == RefKind.Ref &&
                SymbolEqualityComparer.Default.Equals(m.Parameters[0].Type, bufType) &&
                m.Parameters[1].Type.SpecialType == SpecialType.System_String);
            bool hasStringNcName = xmlNameType.GetMembers("IsValidNCName").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 2 &&
                m.Parameters[0].RefKind == RefKind.None && m.Parameters[0].Type.SpecialType == SpecialType.System_String &&
                m.Parameters[1].RefKind == RefKind.None && SymbolEqualityComparer.Default.Equals(m.Parameters[1].Type, editionType));
            bool hasThrowPoly = throwHelperType.GetMembers("ThrowPolymorphismNotSupported").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.Parameters.Length == 0);
            bool hasThrowNullText = throwHelperType.GetMembers("ThrowNullTextMember").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.Parameters.Length == 1 && m.Parameters[0].RefKind == RefKind.None &&
                m.Parameters[0].Type.SpecialType == SpecialType.System_String);
            bool hasEditionProp = optType.GetMembers("XmlEdition").OfType<IPropertySymbol>().Any(p =>
                !p.IsStatic && p.DeclaredAccessibility == Accessibility.Public &&
                SymbolEqualityComparer.Default.Equals(p.Type, editionType));

            return hasEscapeAttr && hasEscapeText && hasStringNcName && hasThrowPoly && hasThrowNullText && hasEditionProp &&
                   HasPublicProp(optType, "UseXsiTypeDiscriminator") &&
                   HasPublicProp(optType, "TypeDiscriminatorAttribute") &&
                   HasPublicProp(optType, "PropertyNameCaseInsensitive") &&
                   HasPublicProp(optType, "IgnoreReferenceCycles") &&
                   HasPublicProp(expType, "Name") &&
                   HasPublicProp(expType, "Namespace");
        });

    public bool CanEmitPolymorphicFastRead =>
        GetCapability("CanEmitPolymorphicFastRead", static asm =>
        {
            var cache = Get(asm);
            if (cache.GetType("CoreXml.Internal.FastXmlReader") is not INamedTypeSymbol readerType) return false;
            if (cache.GetType("CoreXml.XmlSerializerOptions") is not INamedTypeSymbol optType) return false;
            if (cache.GetType("CoreXml.XmlExpandedName") is not INamedTypeSymbol expType) return false;
            if (cache.GetType("CoreXml.XmlName") is not INamedTypeSymbol xmlNameType) return false;
            if (cache.GetType("CoreXml.Xml10Edition") is not INamedTypeSymbol editionType) return false;

            static bool HasPublicProp(INamedTypeSymbol owner, string name) =>
                owner.GetMembers(name).OfType<IPropertySymbol>().Any(p =>
                    !p.IsStatic && !p.IsIndexer && p.DeclaredAccessibility == Accessibility.Public &&
                    p.GetMethod is { IsStatic: false, DeclaredAccessibility: Accessibility.Public });

            static bool IsReadOnlySpanOf(ITypeSymbol type, SpecialType elem) =>
                type is INamedTypeSymbol sp &&
                BindingCache.HasMetadataName(sp.OriginalDefinition, "System", "ReadOnlySpan`1") &&
                sp.TypeArguments.Length == 1 &&
                sp.TypeArguments[0].SpecialType == elem;

            bool hasCurrentElemNs = readerType.GetMembers("CurrentElementNamespaceUri").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.Parameters.Length == 0 && m.ReturnType.SpecialType == SpecialType.System_String);
            bool hasXsiTypeAttr = readerType.GetMembers("HasXsiTypeAttribute").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.Parameters.Length == 0 && m.ReturnType.SpecialType == SpecialType.System_Boolean);
            bool hasForbiddenNil = readerType.GetMembers("HasForbiddenNilDiscriminator").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 4 &&
                m.Parameters[0].RefKind == RefKind.None && m.Parameters[0].Type.SpecialType == SpecialType.System_Boolean &&
                m.Parameters[1].RefKind == RefKind.None && IsReadOnlySpanOf(m.Parameters[1].Type, SpecialType.System_Byte) &&
                m.Parameters[2].RefKind == RefKind.None && m.Parameters[2].Type.SpecialType == SpecialType.System_String &&
                m.Parameters[3].RefKind == RefKind.None && m.Parameters[3].Type.SpecialType == SpecialType.System_Boolean);
            bool hasOtherAttrs = readerType.GetMembers("HasOtherAttributes").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 4 &&
                m.Parameters[0].RefKind == RefKind.None && m.Parameters[0].Type.SpecialType == SpecialType.System_Boolean &&
                m.Parameters[1].RefKind == RefKind.None && m.Parameters[1].Type.SpecialType == SpecialType.System_Boolean &&
                m.Parameters[2].RefKind == RefKind.None && IsReadOnlySpanOf(m.Parameters[2].Type, SpecialType.System_Byte) &&
                m.Parameters[3].RefKind == RefKind.None && m.Parameters[3].Type.SpecialType == SpecialType.System_String);
            bool hasUnmappedAttrs = readerType.GetMembers("HasUnmappedAttributes").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 6 &&
                m.Parameters[0].RefKind == RefKind.None && IsReadOnlySpanOf(m.Parameters[0].Type, SpecialType.System_String) &&
                m.Parameters[1].RefKind == RefKind.None && m.Parameters[1].Type.SpecialType == SpecialType.System_Boolean &&
                m.Parameters[2].RefKind == RefKind.None && m.Parameters[2].Type.SpecialType == SpecialType.System_Boolean &&
                m.Parameters[3].RefKind == RefKind.None && m.Parameters[3].Type.SpecialType == SpecialType.System_Boolean &&
                m.Parameters[4].RefKind == RefKind.None && IsReadOnlySpanOf(m.Parameters[4].Type, SpecialType.System_Byte) &&
                m.Parameters[5].RefKind == RefKind.None && m.Parameters[5].Type.SpecialType == SpecialType.System_String);
            bool hasTryReadXsi = readerType.GetMembers("TryReadXsiTypeDiscriminator").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 3 &&
                m.Parameters[0].RefKind == RefKind.Out && m.Parameters[0].Type.SpecialType == SpecialType.System_Boolean &&
                m.Parameters[1].RefKind == RefKind.Out && m.Parameters[1].Type.SpecialType == SpecialType.System_String &&
                m.Parameters[2].RefKind == RefKind.Out && m.Parameters[2].Type.SpecialType == SpecialType.System_String);
            bool hasTryReadCustom = readerType.GetMembers("TryReadCustomDiscriminator").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 5 &&
                m.Parameters[0].RefKind == RefKind.None && IsReadOnlySpanOf(m.Parameters[0].Type, SpecialType.System_Byte) &&
                m.Parameters[1].RefKind == RefKind.None && m.Parameters[1].Type.SpecialType == SpecialType.System_String &&
                m.Parameters[2].RefKind == RefKind.None && m.Parameters[2].Type.SpecialType == SpecialType.System_Boolean &&
                m.Parameters[3].RefKind == RefKind.Out && m.Parameters[3].Type.SpecialType == SpecialType.System_Boolean &&
                m.Parameters[4].RefKind == RefKind.Out && m.Parameters[4].Type.SpecialType == SpecialType.System_String);
            bool hasSpanNcName = xmlNameType.GetMembers("IsValidNCName").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 2 &&
                m.Parameters[0].RefKind == RefKind.None && IsReadOnlySpanOf(m.Parameters[0].Type, SpecialType.System_Char) &&
                m.Parameters[1].RefKind == RefKind.None && SymbolEqualityComparer.Default.Equals(m.Parameters[1].Type, editionType));
            bool hasStringNcName = xmlNameType.GetMembers("IsValidNCName").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 2 &&
                m.Parameters[0].RefKind == RefKind.None && m.Parameters[0].Type.SpecialType == SpecialType.System_String &&
                m.Parameters[1].RefKind == RefKind.None && SymbolEqualityComparer.Default.Equals(m.Parameters[1].Type, editionType));
            bool hasEditionProp = optType.GetMembers("XmlEdition").OfType<IPropertySymbol>().Any(p =>
                !p.IsStatic && p.DeclaredAccessibility == Accessibility.Public &&
                SymbolEqualityComparer.Default.Equals(p.Type, editionType));

            return hasCurrentElemNs && hasXsiTypeAttr && hasForbiddenNil && hasOtherAttrs &&
                   hasUnmappedAttrs && hasTryReadXsi && hasTryReadCustom && hasSpanNcName && hasStringNcName &&
                   hasEditionProp &&
                   HasPublicProp(optType, "UseXsiTypeDiscriminator") &&
                   HasPublicProp(optType, "TypeDiscriminatorAttribute") &&
                   HasPublicProp(expType, "Name") &&
                   HasPublicProp(expType, "Namespace");
        });

    private static bool HasPublicIntCountProperty(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol named) return false;
        if (HasDirectPublicIntCount(named)) return true;
        foreach (var iface in named.AllInterfaces)
        {
            if (HasDirectPublicIntCount(iface)) return true;
        }
        for (var cur = named.BaseType; cur is not null; cur = cur.BaseType)
        {
            if (HasDirectPublicIntCount(cur)) return true;
        }
        return false;

        static bool HasDirectPublicIntCount(INamedTypeSymbol t) =>
            t.GetMembers("Count").OfType<IPropertySymbol>().Any(p =>
                !p.IsStatic && !p.IsIndexer &&
                p.DeclaredAccessibility == Accessibility.Public &&
                p.Type.SpecialType == SpecialType.System_Int32 &&
                p.GetMethod is { IsStatic: false, DeclaredAccessibility: Accessibility.Public });
    }

    public bool CanEmitUnionClassifiersOptionGuard =>
        GetCapability("CanEmitUnionClassifiersOptionGuard", static asm =>
        {
            var cache = Get(asm);
            if (cache.GetType("CoreXml.XmlSerializerOptions") is not INamedTypeSymbol optType) return false;
            return optType.GetMembers("UnionClassifiers").OfType<IPropertySymbol>().Any(p =>
                !p.IsStatic && !p.IsIndexer && p.DeclaredAccessibility == Accessibility.Public &&
                p.GetMethod is { IsStatic: false, DeclaredAccessibility: Accessibility.Public } &&
                HasPublicIntCountProperty(p.Type));
        });

    public bool CanEmitTrySkipElement =>
        GetCapability("CanEmitTrySkipElement", static asm =>
        {
            var reader = Get(asm).GetType("CoreXml.Internal.FastXmlReader");
            if (reader is not INamedTypeSymbol readerType) return false;
            return readerType.GetMembers("TrySkipElement").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 1 &&
                m.Parameters[0].Type is INamedTypeSymbol { Name: "ReadOnlySpan", TypeArguments.Length: 1 } span &&
                BindingCache.HasMetadataName(span.OriginalDefinition, "System", "ReadOnlySpan`1") &&
                span.TypeArguments[0].SpecialType == SpecialType.System_Byte);
        });

    public bool CanEmitUnionFastWrite =>
        GetCapability("CanEmitUnionFastWrite", static asm =>
        {
            var cache = Get(asm);
            return cache.CanEmitPolymorphicFastWrite && cache.CanEmitUnionClassifiersOptionGuard;
        });

    public bool CanEmitUnionFastRead =>
        GetCapability("CanEmitUnionFastRead", static asm =>
        {
            var cache = Get(asm);
            if (!cache.CanEmitPolymorphicFastRead || !cache.CanEmitTrySkipElement || !cache.CanEmitUnionClassifiersOptionGuard)
                return false;
            if (cache.GetType("CoreXml.Internal.FastXmlReader") is not INamedTypeSymbol readerType) return false;

            return readerType.GetMembers("TryReadUnionDiscriminatorAttribute").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && !m.IsGenericMethod && m.DeclaredAccessibility == Accessibility.Public &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 4 &&
                m.Parameters[0].RefKind == RefKind.None && m.Parameters[0].Type.SpecialType == SpecialType.System_Boolean &&
                m.Parameters[1].RefKind == RefKind.None && m.Parameters[1].Type is IArrayTypeSymbol { IsSZArray: true, ElementType.SpecialType: SpecialType.System_Byte } &&
                m.Parameters[2].RefKind == RefKind.None && m.Parameters[2].Type.SpecialType == SpecialType.System_String &&
                m.Parameters[3].RefKind == RefKind.Out && m.Parameters[3].Type.SpecialType == SpecialType.System_String);
        });

    public bool CanEmitChoiceFastWrite =>
        GetCapability("CanEmitChoiceFastWrite", static asm =>
        {
            var cache = Get(asm);
            if (!cache.CanEmitPolymorphicFastWrite) return false;
            var propInfo = cache.GetType("CoreXml.Serialization.Metadata.XmlPropertyInfo");
            return propInfo is INamedTypeSymbol propInfoType &&
                propInfoType.GetMembers("WithChoice").OfType<IMethodSymbol>().Any(m =>
                    !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public);
        });

    public bool CanEmitChoiceFastRead =>
        GetCapability("CanEmitChoiceFastRead", static asm =>
        {
            var cache = Get(asm);
            if (!cache.CanEmitPolymorphicFastRead || !cache.CanEmitTrySkipElement) return false;
            var propInfo = cache.GetType("CoreXml.Serialization.Metadata.XmlPropertyInfo");
            return propInfo is INamedTypeSymbol propInfoType &&
                propInfoType.GetMembers("WithChoice").OfType<IMethodSymbol>().Any(m =>
                    !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public);
        });

    public bool CanEmitComplexArrayFastWrite =>
        GetCapability("CanEmitComplexArrayFastWrite", static asm =>
        {
            var cache = Get(asm);
            if (!cache.CanEmitPolymorphicFastWrite) return false;
            var propInfo = cache.GetType("CoreXml.Serialization.Metadata.XmlPropertyInfo");
            return propInfo is INamedTypeSymbol propInfoType &&
                propInfoType.GetMembers("WithCollectionNullability").OfType<IMethodSymbol>().Any(m =>
                    !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public);
        });

    public bool CanEmitComplexArrayFastRead =>
        GetCapability("CanEmitComplexArrayFastRead", static asm =>
        {
            var cache = Get(asm);
            if (!cache.CanEmitPolymorphicFastRead || !cache.CanEmitTrySkipElement) return false;
            var propInfo = cache.GetType("CoreXml.Serialization.Metadata.XmlPropertyInfo");
            return propInfo is INamedTypeSymbol propInfoType &&
                propInfoType.GetMembers("WithCollectionNullability").OfType<IMethodSymbol>().Any(m =>
                    !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public);
        });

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
        return [.. list];
    }
}
