using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace System.Text.Xml.SourceGeneration;

/// <summary>
/// Per-<c>(SemanticModel, Position)</c> weak cache for speculative binding results and
/// zero-allocation metadata-name helpers. Reclaimed automatically when Roslyn collects the <see cref="SemanticModel"/>.
/// </summary>
internal sealed class BindingCache
{
    private static readonly ConditionalWeakTable<SemanticModel, ConcurrentDictionary<int, BindingCache>> s_byModel = new();

    private readonly ConcurrentDictionary<ITypeSymbol, bool> _canEmitType = new(SymbolEqualityComparer.Default);
    private readonly ConcurrentDictionary<(IAssemblySymbol Core, string Key), bool> _coreChecks = new(CoreKeyComparer.Instance);

    private BindingCache()
    {
    }

    public static BindingCache Get((SemanticModel Model, int Position) binding)
    {
        var byPos = s_byModel.GetValue(binding.Model, static _ => new ConcurrentDictionary<int, BindingCache>());
        return byPos.GetOrAdd(binding.Position, static _ => new BindingCache());
    }

    public bool GetOrAddCanEmitType(ITypeSymbol expected, Func<ITypeSymbol, bool> probe) =>
        _canEmitType.GetOrAdd(expected, probe);

    public bool GetOrAddCoreCheck(IAssemblySymbol coreAssembly, string key, Func<bool> probe) =>
        _coreChecks.GetOrAdd((coreAssembly, key), static (_, p) => p(), probe);

    /// <summary>
    /// Zero-allocation check for a non-nested metadata type's full namespace and name (e.g. <c>("System", "ObsoleteAttribute")</c>).
    /// </summary>
    public static bool HasMetadataName(INamedTypeSymbol? symbol, string expectedNamespace, string expectedName)
    {
        if (symbol is null || symbol.ContainingType is not null || !string.Equals(symbol.MetadataName, expectedName, StringComparison.Ordinal))
            return false;
        return MatchesNamespace(symbol.ContainingNamespace, expectedNamespace.AsSpan());
    }

    /// <summary>
    /// Zero-allocation check against a combined non-nested metadata name (e.g. <c>"System.Collections.Generic.List`1"</c>).
    /// </summary>
    public static bool HasFullMetadataName(INamedTypeSymbol? symbol, string fullMetadataName)
    {
        if (symbol is null || symbol.ContainingType is not null)
            return false;
        int lastDot = fullMetadataName.LastIndexOf('.');
        ReadOnlySpan<char> expectedType = lastDot < 0 ? fullMetadataName.AsSpan() : fullMetadataName.AsSpan(lastDot + 1);
        if (!expectedType.Equals(symbol.MetadataName.AsSpan(), StringComparison.Ordinal))
            return false;
        ReadOnlySpan<char> expectedNs = lastDot < 0 ? ReadOnlySpan<char>.Empty : fullMetadataName.AsSpan(0, lastDot);
        return MatchesNamespace(symbol.ContainingNamespace, expectedNs);
    }

    private static bool MatchesNamespace(INamespaceSymbol? ns, ReadOnlySpan<char> expected)
    {
        while (true)
        {
            if (ns is null || ns.IsGlobalNamespace)
                return expected.IsEmpty;
            if (expected.IsEmpty)
                return false;

            int dot = expected.LastIndexOf('.');
            ReadOnlySpan<char> segment = dot < 0 ? expected : expected.Slice(dot + 1);
            if (!segment.Equals(ns.Name.AsSpan(), StringComparison.Ordinal))
                return false;

            expected = dot < 0 ? ReadOnlySpan<char>.Empty : expected.Slice(0, dot);
            ns = ns.ContainingNamespace;
        }
    }

    private sealed class CoreKeyComparer : IEqualityComparer<(IAssemblySymbol Core, string Key)>
    {
        public static readonly CoreKeyComparer Instance = new();

        public bool Equals((IAssemblySymbol Core, string Key) x, (IAssemblySymbol Core, string Key) y) =>
            string.Equals(x.Key, y.Key, StringComparison.Ordinal) &&
            SymbolEqualityComparer.Default.Equals(x.Core, y.Core);

        public int GetHashCode((IAssemblySymbol Core, string Key) obj) =>
            HashCode.Combine(SymbolEqualityComparer.Default.GetHashCode(obj.Core), StringComparer.Ordinal.GetHashCode(obj.Key));
    }
}
