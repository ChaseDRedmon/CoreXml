using System.Buffers;
using System.Buffers.Text;
using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Internal;

/// <summary>
/// Direct UTF-8 reflection and metadata serialization engine (#458): writes pre-encoded UTF-8
/// tag literals straight into <see cref="FastUtf8Buffer"/> without virtual <c>CoreXmlWriter</c>
/// dispatch, and lazily compiles lightweight JIT-only <see cref="System.Reflection.Emit.DynamicMethod"/> body writers
/// behind <see cref="RuntimeFeature.IsDynamicCodeSupported"/>.
/// </summary>
internal static partial class ReflectionFastWrite
{
    private const string XsiNamespace = "http://www.w3.org/2001/XMLSchema-instance";
    private static readonly object s_ineligibleSentinel = new();
    private static readonly ConditionalWeakTable<XmlSerializerOptions, ConcurrentDictionary<XmlTypeInfo, object>> s_optionsScopedWritePlans = [];

    internal delegate void CompiledBodyWriter(FastWritePlan plan, object instance, ref FastUtf8Buffer sb, string parentNs, int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault);
    internal delegate void CompiledCoreBodyWriter(FastWritePlan plan, object instance, CoreXmlWriter writer, bool ignoreNull, bool ignoreDefault);
    internal delegate void CompiledTypedBodyWriter<T>(FastWritePlan plan, in T instance, ref FastUtf8Buffer sb, string parentNs, int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault);
    internal delegate void CompiledTypedAttrWriter<T>(FastWritePlan plan, in T instance, ref FastUtf8Buffer sb, string elemDefaultNs, bool ignoreDefault, bool respectNullable, ref QNameWriteScope scope, ref int attrSynIdx);
    internal delegate bool CompiledTypedTextWriter<T>(FastWritePlan plan, in T instance, byte[] nsSuffix, bool includeNsSuffix, string elemDefaultNs, ref FastUtf8Buffer sb, bool respectNullable, ref QNameWriteScope scope, ref int attrSynIdx);
    internal delegate bool CompiledTypedRootWriter<T>(FastWritePlan plan, in T instance, XmlSerializerOptions options, ref FastUtf8Buffer sb);

    internal enum NullWriteAction : byte
    {
        Omit = 0,
        WriteNil = 1,
        ThrowNullable = 2,
        ThrowValueNull = 3,
    }

    internal sealed class PrefixBindingTable
    {
        internal readonly KeyValuePair<string, string>[] History;
        internal readonly string RootStartPrefix;
        internal readonly string RootHoistedDecls;
        internal readonly string RootDeferredDecl;
        internal readonly string RootDefaultNamespace;
        internal readonly bool XsiPrebound;
        internal readonly bool ValidForFourthEdition;

        private PrefixBindingTable(
            KeyValuePair<string, string>[] history,
            string rootStartPrefix,
            string rootHoistedDecls,
            string rootDeferredDecl,
            string rootDefaultNamespace,
            bool xsiPrebound,
            bool validForFourthEdition)
        {
            History = history;
            RootStartPrefix = rootStartPrefix;
            RootHoistedDecls = rootHoistedDecls;
            RootDeferredDecl = rootDeferredDecl;
            RootDefaultNamespace = rootDefaultNamespace;
            XsiPrebound = xsiPrebound;
            ValidForFourthEdition = validForFourthEdition;
        }

        internal static PrefixBindingTable? TryCreate(XmlSerializerNamespaces namespaces, string rootNamespace)
        {
            ReadOnlySpan<KeyValuePair<string, string>> entries = namespaces.AsSpan();
            if (entries.Length == 0) return null;

            bool xsiPrebound = false;
            bool valid4e = true;
            for (int i = 0; i < entries.Length; i++)
            {
                string pfx = entries[i].Key;
                string uri = entries[i].Value;
                if (string.Equals(pfx, "xsi", StringComparison.Ordinal))
                {
                    if (!string.Equals(uri, XsiNamespace, StringComparison.Ordinal))
                        return null;
                    xsiPrebound = true;
                }
                if (!ReflectionFastCommon.IsSafeNamespace(uri))
                    return null;
                if (pfx.Length != 0)
                {
                    if (!ReflectionFastCommon.IsSafeName(pfx, out bool pfx4e))
                        return null;
                    valid4e &= pfx4e;
                }
            }

            // Match SelectStartElementPrefix(rootNamespace, optionsNs, null, null)
            string startPrefix = string.Empty;
            if (rootNamespace.Length != 0)
            {
                for (int i = 0; i < entries.Length; i++)
                {
                    if (string.Equals(entries[i].Value, rootNamespace, StringComparison.Ordinal))
                    {
                        startPrefix = entries[i].Key;
                        break;
                    }
                }
            }

            // Simulate CoreUtf8XmlWriter._namespaceHistory order:
            // 1. Root element's own binding (deferred automatic declaration emitted after attributes)
            var history = new List<KeyValuePair<string, string>>(entries.Length + 1)
            {
                new(startPrefix, rootNamespace)
            };
            string rootDeferredDecl = startPrefix.Length != 0
                ? " xmlns:" + startPrefix + "=\"" + EscapeAttr(rootNamespace) + "\""
                : rootNamespace.Length != 0
                    ? " xmlns=\"" + EscapeAttr(rootNamespace) + "\""
                    : string.Empty;

            string activeDefaultNs = startPrefix.Length == 0 ? rootNamespace : string.Empty;
            var hoistedBuilder = new StringBuilder();

            // 2. WriteHoistedNamespaces loop over optionsNs in insertion order (emitted before attributes)
            for (int i = 0; i < entries.Length; i++)
            {
                string pfx = entries[i].Key;
                string uri = entries[i].Value;
                if (TryLookupActive(history, pfx, out string? existingUri) &&
                    string.Equals(existingUri, uri, StringComparison.Ordinal))
                {
                    continue;
                }
                if (pfx.Length == 0 && startPrefix.Length == 0 &&
                    !string.Equals(rootNamespace, uri, StringComparison.Ordinal))
                {
                    // Conflicts with unprefixed root element namespace -> decline so general path throws ArgumentException.
                    return null;
                }

                if (pfx.Length == 0)
                {
                    hoistedBuilder.Append(" xmlns=\"").Append(EscapeAttr(uri)).Append('"');
                    activeDefaultNs = uri;
                }
                else
                {
                    hoistedBuilder.Append(" xmlns:").Append(pfx).Append("=\"").Append(EscapeAttr(uri)).Append('"');
                }
                history.Add(new KeyValuePair<string, string>(pfx, uri));
            }

            return new PrefixBindingTable(
                [.. history],
                startPrefix,
                hoistedBuilder.ToString(),
                rootDeferredDecl,
                activeDefaultNs,
                xsiPrebound,
                valid4e);
        }

        private static bool TryLookupActive(List<KeyValuePair<string, string>> history, string prefix, out string? uri)
        {
            for (int i = history.Count - 1; i >= 0; i--)
            {
                if (string.Equals(history[i].Key, prefix, StringComparison.Ordinal))
                {
                    uri = history[i].Value;
                    return true;
                }
            }
            if (prefix.Length == 0)
            {
                uri = string.Empty;
                return true;
            }
            uri = null;
            return false;
        }

        // Matches CoreUtf8XmlWriter.LookupPrefixCore(ns) for a child element inside active default namespace parentDefaultNs.
        internal string ResolveElementPrefix(string ns, string parentDefaultNs)
        {
            if (ns.Length == 0) return string.Empty;
            if (string.Equals(ns, parentDefaultNs, StringComparison.Ordinal) &&
                !string.Equals(parentDefaultNs, RootDefaultNamespace, StringComparison.Ordinal))
            {
                return string.Empty;
            }
            for (int i = History.Length - 1; i >= 0; i--)
            {
                if (string.Equals(History[i].Value, ns, StringComparison.Ordinal))
                {
                    string candidate = History[i].Key;
                    if (candidate.Length == 0 && !string.Equals(parentDefaultNs, RootDefaultNamespace, StringComparison.Ordinal))
                        return string.Empty;
                    return candidate;
                }
            }
            return string.Empty;
        }

        // Matches CoreUtf8XmlWriter.LookupPrefixCore(qnameNs) for QName content inside active default namespace currentDefaultNs.
        internal string? ResolveQNamePrefix(string qnameNs, string currentDefaultNs)
        {
            if (qnameNs.Length == 0) return string.Empty;
            if (string.Equals(qnameNs, ReflectionFastCommon.XmlNamespace, StringComparison.Ordinal)) return "xml";

            bool defaultChanged = !string.Equals(currentDefaultNs, RootDefaultNamespace, StringComparison.Ordinal);
            if (defaultChanged && currentDefaultNs.Length != 0 &&
                string.Equals(qnameNs, currentDefaultNs, StringComparison.Ordinal))
            {
                return string.Empty;
            }

            bool sawEmpty = defaultChanged;
            for (int i = History.Length - 1; i >= 0; i--)
            {
                KeyValuePair<string, string> entry = History[i];
                bool visible = entry.Key.Length != 0 || !sawEmpty;
                if (entry.Key.Length == 0) sawEmpty = true;
                if (string.Equals(entry.Value, qnameNs, StringComparison.Ordinal))
                    return visible ? entry.Key : null;
            }
            return null;
        }

        internal bool IsPrefixBound(string prefix)
        {
            for (int i = 0; i < History.Length; i++)
            {
                if (string.Equals(History[i].Key, prefix, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }
    }

    internal struct QNameWriteScope
    {
        internal readonly PrefixBindingTable? RootPrefixes;
        internal readonly Xml10Edition Edition;
        internal List<KeyValuePair<string, string>>? SyntheticBindings;
        internal bool DeclinedCollision;
        internal bool XsiInScope;
        internal int HistoryCount;
        internal List<object>? ActiveCycleRefs;

        internal QNameWriteScope(PrefixBindingTable? rootPrefixes, Xml10Edition edition, bool xsiInScope = false, int historyCount = 1)
        {
            RootPrefixes = rootPrefixes;
            Edition = edition;
            SyntheticBindings = null;
            DeclinedCollision = false;
            XsiInScope = xsiInScope || (rootPrefixes is not null && rootPrefixes.XsiPrebound);
            HistoryCount = historyCount;
            ActiveCycleRefs = null;
        }

        internal readonly bool HasSyntheticBindings => SyntheticBindings is { Count: > 0 };
        internal readonly int SyntheticCount => SyntheticBindings?.Count ?? 0;

        internal readonly void RestoreSyntheticCount(int savedCount)
        {
            if (SyntheticBindings is not null && SyntheticBindings.Count > savedCount)
                SyntheticBindings.RemoveRange(savedCount, SyntheticBindings.Count - savedCount);
        }

        internal void PushActiveCycleRef(object instance)
        {
            if (ActiveCycleRefs is { } list)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (ReferenceEquals(list[i], instance))
                        ThrowHelper.ThrowXmlProcessingException("A reference cycle was detected.");
                }
            }
            (ActiveCycleRefs ??= []).Add(instance);
        }

        internal readonly void PopActiveCycleRef()
        {
            if (ActiveCycleRefs is { Count: > 0 } list)
                list.RemoveAt(list.Count - 1);
        }

        internal readonly string? TryLookupNonEmptyPrefix(string ns)
        {
            if (ns.Length == 0) return null;
            if (string.Equals(ns, ReflectionFastCommon.XmlNamespace, StringComparison.Ordinal)) return "xml";
            if (SyntheticBindings is { Count: > 0 } syn)
            {
                for (int i = syn.Count - 1; i >= 0; i--)
                {
                    if (syn[i].Key.Length != 0 && string.Equals(syn[i].Value, ns, StringComparison.Ordinal))
                    {
                        string cand = syn[i].Key;
                        bool shadowed = false;
                        for (int j = syn.Count - 1; j > i; j--)
                        {
                            if (string.Equals(syn[j].Key, cand, StringComparison.Ordinal))
                            {
                                shadowed = true;
                                break;
                            }
                        }
                        if (!shadowed) return cand;
                    }
                }
            }
            if (RootPrefixes is not null)
            {
                KeyValuePair<string, string>[] hist = RootPrefixes.History;
                for (int i = hist.Length - 1; i >= 0; i--)
                {
                    if (hist[i].Key.Length != 0 && string.Equals(hist[i].Value, ns, StringComparison.Ordinal))
                    {
                        string cand = hist[i].Key;
                        bool shadowed = false;
                        if (SyntheticBindings is { Count: > 0 } synCheck)
                        {
                            for (int j = synCheck.Count - 1; j >= 0; j--)
                            {
                                if (string.Equals(synCheck[j].Key, cand, StringComparison.Ordinal))
                                {
                                    shadowed = true;
                                    break;
                                }
                            }
                        }
                        for (int j = hist.Length - 1; !shadowed && j > i; j--)
                        {
                            if (string.Equals(hist[j].Key, cand, StringComparison.Ordinal))
                            {
                                shadowed = true;
                                break;
                            }
                        }
                        if (!shadowed) return cand;
                    }
                }
            }
            return null;
        }

        internal readonly string AllocateNativePrefix()
        {
            string stem = "p" + HistoryCount.ToString(CultureInfo.InvariantCulture);
            string candidate = stem;
            int suffix = 0;
            while (IsPrefixBound(candidate))
            {
                candidate = stem + suffix.ToString(CultureInfo.InvariantCulture);
                suffix = checked(suffix + 1);
            }
            return candidate;
        }

        internal readonly string AllocateD2PPrefix(bool isRoot)
        {
            if (!isRoot || RootPrefixes is null)
                return "d2p1";
            for (int i = 1; ; i++)
            {
                string candidate = i == 1 ? "d2p1" : string.Create(CultureInfo.InvariantCulture, $"d2p{i}");
                if (!RootPrefixes.IsPrefixBound(candidate))
                    return candidate;
            }
        }

        internal readonly string? TryLookupPrefix(string qnameNs, string currentDefaultNs)
        {
            if (qnameNs.Length == 0) return string.Empty;
            if (string.Equals(qnameNs, ReflectionFastCommon.XmlNamespace, StringComparison.Ordinal)) return "xml";
            if (SyntheticBindings is { Count: > 0 } syn)
            {
                for (int i = syn.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(syn[i].Value, qnameNs, StringComparison.Ordinal))
                    {
                        string cand = syn[i].Key;
                        bool shadowed = false;
                        for (int j = syn.Count - 1; j > i; j--)
                        {
                            if (string.Equals(syn[j].Key, cand, StringComparison.Ordinal))
                            {
                                shadowed = true;
                                break;
                            }
                        }
                        if (!shadowed) return cand;
                    }
                }
            }
            if (RootPrefixes is not null)
            {
                bool defaultChanged = !string.Equals(currentDefaultNs, RootPrefixes.RootDefaultNamespace, StringComparison.Ordinal);
                if (defaultChanged && currentDefaultNs.Length != 0 &&
                    string.Equals(qnameNs, currentDefaultNs, StringComparison.Ordinal))
                {
                    return string.Empty;
                }
                bool sawEmpty = defaultChanged;
                KeyValuePair<string, string>[] hist = RootPrefixes.History;
                for (int i = hist.Length - 1; i >= 0; i--)
                {
                    KeyValuePair<string, string> entry = hist[i];
                    bool visible = entry.Key.Length != 0 || !sawEmpty;
                    if (entry.Key.Length == 0) sawEmpty = true;
                    if (!visible || !string.Equals(entry.Value, qnameNs, StringComparison.Ordinal))
                        continue;
                    string cand = entry.Key;
                    bool shadowed = false;
                    if (cand.Length != 0)
                    {
                        if (SyntheticBindings is { Count: > 0 } synCheck)
                        {
                            for (int j = synCheck.Count - 1; j >= 0; j--)
                            {
                                if (string.Equals(synCheck[j].Key, cand, StringComparison.Ordinal))
                                {
                                    shadowed = true;
                                    break;
                                }
                            }
                        }
                        for (int j = hist.Length - 1; !shadowed && j > i; j--)
                        {
                            if (string.Equals(hist[j].Key, cand, StringComparison.Ordinal))
                            {
                                shadowed = true;
                                break;
                            }
                        }
                    }
                    if (!shadowed) return cand;
                }
                return null;
            }
            return currentDefaultNs.Length != 0 && string.Equals(qnameNs, currentDefaultNs, StringComparison.Ordinal)
                ? string.Empty
                : null;
        }

        internal readonly bool IsPrefixBound(string prefix)
        {
            if (SyntheticBindings is { Count: > 0 } syn)
            {
                for (int i = syn.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(syn[i].Key, prefix, StringComparison.Ordinal))
                        return true;
                }
            }
            return RootPrefixes is not null && RootPrefixes.IsPrefixBound(prefix);
        }

        internal readonly string AllocateSyntheticPrefix(ref int syntheticIndex)
        {
            while (true)
            {
                syntheticIndex = checked(syntheticIndex + 1);
                string candidate = "q" + syntheticIndex.ToString(CultureInfo.InvariantCulture);
                if (IsPrefixBound(candidate)) continue;
                return candidate;
            }
        }

        internal readonly bool IsPrefixShadowed(string prefix, string expectedNamespace)
        {
            if (SyntheticBindings is not { Count: > 0 } syn || prefix.Length == 0)
                return false;
            for (int i = syn.Count - 1; i >= 0; i--)
            {
                if (string.Equals(syn[i].Key, prefix, StringComparison.Ordinal))
                    return !string.Equals(syn[i].Value, expectedNamespace, StringComparison.Ordinal);
            }
            return false;
        }

        internal void PushSyntheticBinding(string prefix, string ns)
        {
            (SyntheticBindings ??= []).Add(new KeyValuePair<string, string>(prefix, ns));
            HistoryCount++;
        }
    }

    internal sealed class FastWritePlan
    {
        internal readonly Type Type;
        internal readonly string RootName;
        internal readonly string RootNamespace;
        internal readonly string BodyDefaultNamespace;
        internal bool ValidForFourthEdition;
        internal int RequiredMaxDepth;
        internal bool HasAttributes;
        internal bool HasNamespaces;
        internal bool HasNestedChildren;
        internal bool HasCollections;
        internal bool HasDictionaries;
        internal bool HasTextProp;
        internal bool AllAutoProperties;
        internal bool HasRequiredAttributes;
        internal bool HasExplicitNeverIgnoreCondition;
        internal bool HasDateTimeOffset;
        internal readonly bool UseDataContractDateTimeOffset;
        internal bool HasEnums;
        internal readonly bool UseDataContractEnums;
        internal bool HasIsReference;
        internal bool HasImmutableArray;
        internal bool HasNonNullableStructProperty;
        internal bool HasLeafConverters;
        internal bool HasDefaultValues;
        internal bool HasQNameAttributes;
        internal bool HasNonEmptyChildElementNamespaces;
        internal readonly bool XsiPrebound;
        internal FastPolymorphicWriteTable? PolymorphicTable;
        internal FastUnionWriteTable? UnionTable;
        internal bool HasPolymorphismInGraph;
        internal bool HasUnionInGraph;
        internal bool IsCyclicGraph;
        internal bool HasDiscriminatorCaseInsensitiveCollision;
        internal bool HasDeclinableCollisionRisk;
        internal bool HasChoiceOrArrayItemRules;
        internal bool CanUseCompiledBodyDirect => !IsCyclicGraph && !HasChoiceOrArrayItemRules && !(HasQNameAttributes && HasNonEmptyChildElementNamespaces);
        internal bool HasNonScalarMembers => HasNestedChildren || HasCollections || HasDictionaries || HasChoiceOrArrayItemRules;
        internal readonly PrefixBindingTable? ActiveRootPrefixes;
        internal bool CanPrecompute => AllAutoProperties && !HasRequiredAttributes && !HasLeafConverters && !IsCyclicGraph;
        internal WeakReference<XmlSerializerContext>? ContextOwner;
        internal FastWriteAttr? TextProp;
        internal FastWriteProp[] StringElements;
        internal readonly byte[] RootOpenTag;         // "<Root>" or "<a:Root xmlns:b=\"...\" xmlns:a=\"...\">"
        internal readonly byte[] RootOpenPrefix;      // "<Root" or "<a:Root"
        internal readonly byte[] RootHoistedNsPrefix; // "" or " xmlns:b=\"...\"" (emitted before user attributes)
        internal readonly byte[] RootNsSuffix;        // "" or " xmlns=\"...\"" / " xmlns:a=\"...\"" (deferred after user attributes)
        internal readonly byte[] RootCloseTag;        // "</Root>" or "</a:Root>"
        internal readonly byte[] RootSelfCloseTag;    // "<Root />" or "<a:Root ... />"
        internal readonly byte[] RootNilTag;          // "<Root xsi:nil=\"true\" xmlns:xsi=\"...\" />"
        internal FastWriteAttr[] Attributes;
        internal FastWriteProp[] Elements;
        internal byte[][] Literals;          // Indexed by compiled IL
        internal FastWritePlan?[] ChildPlans;
        internal int HitCount;
        internal volatile CompiledBodyWriter? CompiledBody;
        internal int CompilationState; // 0 = CompilationUncompiled, 1 = CompilationInProgress, 2 = CompilationCompleted
        internal volatile object? CompiledStructBody;
        internal volatile object? CompiledStructAttrs;
        internal volatile object? CompiledStructText;
        internal volatile object? CompiledStructRoot;
        internal volatile object? CompiledNullableStructRoot;
        internal int StructCompilationState; // 0 = CompilationUncompiled, 1 = CompilationInProgress, 2 = CompilationCompleted
        internal int NullableStructCompilationState; // 0 = CompilationUncompiled, 1 = CompilationInProgress, 2 = CompilationCompleted
        internal int CoreWriterHitCount;
        internal volatile CompiledCoreBodyWriter? CompiledCoreWriter;
        internal int CoreWriterCompilationState; // 0 = CompilationUncompiled, 1 = CompilationInProgress, 2 = CompilationCompleted

        internal FastWritePlan(
            Type type, string rootName, string rootNamespace, string bodyDefaultNamespace, bool valid4e, int requiredMaxDepth,
            bool hasNamespaces, bool hasNestedChildren, bool hasCollections, bool hasDictionaries, bool hasTextProp, bool allAutoProperties,
            bool hasRequiredAttributes, bool hasExplicitNeverIgnoreCondition, bool hasDateTimeOffset, bool useDataContractDateTimeOffset, bool hasEnums, bool useDataContractEnums, bool hasIsReference,
            bool hasImmutableArray, bool hasNonNullableStructProperty, bool hasLeafConverters, bool hasDefaultValues,
            bool hasQNameAttributes, bool hasNonEmptyChildElementNamespaces,
            XmlSerializerOptions options,
            FastWriteAttr? textProp, FastWriteAttr[] attributes, FastWriteProp[] elements, FastWriteProp[] stringElements,
            byte[][] literals, FastWritePlan?[] childPlans,
            PrefixBindingTable? rootPrefixes = null,
            PrefixBindingTable? activeRootPrefixes = null,
            bool xsiPrebound = false,
            bool hasPolymorphismInGraph = false,
            bool isCyclicGraph = false,
            bool hasDiscriminatorCaseInsensitiveCollision = false,
            bool hasUnionInGraph = false,
            bool hasChoiceOrArrayItemRules = false)
        {
            Type = type;
            RootName = rootName;
            RootNamespace = rootNamespace;
            BodyDefaultNamespace = bodyDefaultNamespace;
            ValidForFourthEdition = valid4e;
            RequiredMaxDepth = requiredMaxDepth;
            HasAttributes = attributes.Length > 0;
            HasNamespaces = hasNamespaces;
            HasNestedChildren = hasNestedChildren;
            HasCollections = hasCollections;
            HasDictionaries = hasDictionaries;
            HasTextProp = hasTextProp;
            AllAutoProperties = allAutoProperties;
            HasRequiredAttributes = hasRequiredAttributes;
            HasExplicitNeverIgnoreCondition = hasExplicitNeverIgnoreCondition;
            HasDateTimeOffset = hasDateTimeOffset;
            UseDataContractDateTimeOffset = useDataContractDateTimeOffset;
            HasEnums = hasEnums;
            UseDataContractEnums = useDataContractEnums;
            HasIsReference = hasIsReference;
            HasImmutableArray = hasImmutableArray;
            HasNonNullableStructProperty = hasNonNullableStructProperty;
            HasLeafConverters = hasLeafConverters;
            HasDefaultValues = hasDefaultValues;
            HasQNameAttributes = hasQNameAttributes;
            HasNonEmptyChildElementNamespaces = hasNonEmptyChildElementNamespaces;
            XsiPrebound = xsiPrebound || (activeRootPrefixes is not null && activeRootPrefixes.XsiPrebound);
            HasPolymorphismInGraph = hasPolymorphismInGraph;
            HasUnionInGraph = hasUnionInGraph;
            IsCyclicGraph = isCyclicGraph;
            HasDiscriminatorCaseInsensitiveCollision = hasDiscriminatorCaseInsensitiveCollision;
            HasChoiceOrArrayItemRules = hasChoiceOrArrayItemRules;
            ActiveRootPrefixes = activeRootPrefixes;
            if (hasNestedChildren && options.TypeInfoResolver is XmlSerializerContext ctxOwner)
                ContextOwner = new WeakReference<XmlSerializerContext>(ctxOwner);
            TextProp = textProp;
            Attributes = attributes;
            Elements = elements;
            StringElements = stringElements;
            Literals = literals;
            ChildPlans = childPlans;

            string rootQName = rootPrefixes is not null && rootPrefixes.RootStartPrefix.Length != 0
                ? rootPrefixes.RootStartPrefix + ":" + rootName
                : rootName;
            string hoistedDecls = rootPrefixes is not null ? rootPrefixes.RootHoistedDecls : string.Empty;
            string nsSuffix = rootPrefixes is not null
                ? rootPrefixes.RootDeferredDecl
                : rootNamespace.Length == 0 ? "" : " xmlns=\"" + EscapeAttr(rootNamespace) + "\"";
            string rootNilAttrs = rootPrefixes is not null && rootPrefixes.XsiPrebound
                ? " xsi:nil=\"true\""
                : " xsi:nil=\"true\" xmlns:xsi=\"" + XsiNamespace + "\"";
            RootOpenTag = Encoding.UTF8.GetBytes("<" + rootQName + hoistedDecls + nsSuffix + ">");
            RootOpenPrefix = Encoding.UTF8.GetBytes("<" + rootQName);
            RootHoistedNsPrefix = hoistedDecls.Length == 0 ? [] : Encoding.UTF8.GetBytes(hoistedDecls);
            RootNsSuffix = nsSuffix.Length == 0 ? [] : Encoding.UTF8.GetBytes(nsSuffix);
            RootCloseTag = Encoding.UTF8.GetBytes("</" + rootQName + ">");
            RootSelfCloseTag = Encoding.UTF8.GetBytes("<" + rootQName + hoistedDecls + nsSuffix + " />");
            RootNilTag = Encoding.UTF8.GetBytes("<" + rootQName + hoistedDecls + rootNilAttrs + nsSuffix + " />");
        }

        internal void FinalizePolymorphicTable(FastPolymorphicWriteTable table, bool valid4e, bool hasCiDiscCollision)
        {
            PolymorphicTable = table;
            ValidForFourthEdition = valid4e;
            HasDiscriminatorCaseInsensitiveCollision = hasCiDiscCollision;
            HasPolymorphismInGraph = true;

            void Merge(FastWritePlan sub)
            {
                ValidForFourthEdition &= sub.ValidForFourthEdition;
                if (sub.RequiredMaxDepth > RequiredMaxDepth) RequiredMaxDepth = sub.RequiredMaxDepth;
                HasNamespaces |= sub.HasNamespaces;
                HasNestedChildren |= sub.HasNestedChildren;
                HasCollections |= sub.HasCollections;
                HasDictionaries |= sub.HasDictionaries;
                HasTextProp |= sub.HasTextProp;
                AllAutoProperties &= sub.AllAutoProperties;
                HasRequiredAttributes |= sub.HasRequiredAttributes;
                HasExplicitNeverIgnoreCondition |= sub.HasExplicitNeverIgnoreCondition;
                HasDateTimeOffset |= sub.HasDateTimeOffset;
                HasEnums |= sub.HasEnums;
                HasIsReference |= sub.HasIsReference;
                HasImmutableArray |= sub.HasImmutableArray;
                HasNonNullableStructProperty |= sub.HasNonNullableStructProperty;
                HasLeafConverters |= sub.HasLeafConverters;
                HasDefaultValues |= sub.HasDefaultValues;
                HasQNameAttributes |= sub.HasQNameAttributes;
                HasNonEmptyChildElementNamespaces |= sub.HasNonEmptyChildElementNamespaces;
                HasUnionInGraph |= sub.HasUnionInGraph;
                HasChoiceOrArrayItemRules |= sub.HasChoiceOrArrayItemRules;
                IsCyclicGraph |= sub.IsCyclicGraph;
                HasDiscriminatorCaseInsensitiveCollision |= sub.HasDiscriminatorCaseInsensitiveCollision;
            }

            if (table.BasePlan is { } bp)
                Merge(bp);
            FastPolymorphicWriteEntry[] entries = table.Entries;
            for (int i = 0; i < entries.Length; i++)
                Merge(entries[i].DerivedPlan);
        }

        internal void FinalizeUnionTable(
            FastUnionWriteTable table,
            bool valid4e,
            int requiredMaxDepth,
            bool hasNamespaces,
            bool hasNestedChildren,
            bool hasCollections,
            bool hasDictionaries,
            bool hasTextProp,
            bool allAutoProperties,
            bool hasRequiredAttributes,
            bool hasExplicitNeverIgnoreCondition,
            bool hasDateTimeOffset,
            bool hasEnums,
            bool hasIsReference,
            bool hasImmutableArray,
            bool hasNonNullableStructProperty,
            bool hasLeafConverters,
            bool hasDefaultValues,
            bool hasQNameAttributes,
            bool hasNonEmptyChildElementNamespaces,
            bool hasPolymorphismInGraph,
            bool isCyclicGraph,
            bool hasDiscriminatorCiCollision)
        {
            UnionTable = table;
            HasUnionInGraph = true;
            ValidForFourthEdition = valid4e;
            RequiredMaxDepth = requiredMaxDepth;
            HasNamespaces = hasNamespaces;
            HasNestedChildren = hasNestedChildren;
            HasCollections = hasCollections;
            HasDictionaries = hasDictionaries;
            HasTextProp = hasTextProp;
            AllAutoProperties = allAutoProperties;
            HasRequiredAttributes = hasRequiredAttributes;
            HasExplicitNeverIgnoreCondition = hasExplicitNeverIgnoreCondition;
            HasDateTimeOffset = hasDateTimeOffset;
            HasEnums = hasEnums;
            HasIsReference = hasIsReference;
            HasImmutableArray = hasImmutableArray;
            HasNonNullableStructProperty = hasNonNullableStructProperty;
            HasLeafConverters = hasLeafConverters;
            HasDefaultValues = hasDefaultValues;
            HasQNameAttributes = hasQNameAttributes;
            HasNonEmptyChildElementNamespaces = hasNonEmptyChildElementNamespaces;
            HasPolymorphismInGraph = hasPolymorphismInGraph;
            IsCyclicGraph |= isCyclicGraph;
            HasDiscriminatorCaseInsensitiveCollision = hasDiscriminatorCiCollision;
        }

        internal void FinalizeConcretePlan(
            bool valid4e,
            int requiredMaxDepth,
            bool hasNamespaces,
            bool hasNestedChildren,
            bool hasCollections,
            bool hasDictionaries,
            bool hasTextProp,
            bool allAutoProperties,
            bool hasRequiredAttributes,
            bool hasExplicitNeverIgnoreCondition,
            bool hasDateTimeOffset,
            bool hasEnums,
            bool hasIsReference,
            bool hasImmutableArray,
            bool hasNonNullableStructProperty,
            bool hasLeafConverters,
            bool hasDefaultValues,
            bool hasQNameAttributes,
            bool hasNonEmptyChildElementNamespaces,
            bool hasPolymorphismInGraph,
            bool isCyclicGraph,
            bool hasDiscriminatorCiCollision,
            bool hasUnionInGraph,
            bool hasChoiceOrArrayItemRules,
            XmlSerializerOptions options,
            FastWriteAttr? textProp,
            FastWriteAttr[] attributes,
            FastWriteProp[] elements,
            FastWriteProp[] stringElements,
            byte[][] literals,
            FastWritePlan?[] childPlans)
        {
            ValidForFourthEdition = valid4e;
            RequiredMaxDepth = requiredMaxDepth;
            HasAttributes = attributes.Length > 0;
            HasNamespaces = hasNamespaces;
            HasNestedChildren = hasNestedChildren;
            HasCollections = hasCollections;
            HasDictionaries = hasDictionaries;
            HasTextProp = hasTextProp;
            AllAutoProperties = allAutoProperties;
            HasRequiredAttributes = hasRequiredAttributes;
            HasExplicitNeverIgnoreCondition = hasExplicitNeverIgnoreCondition;
            HasDateTimeOffset = hasDateTimeOffset;
            HasEnums = hasEnums;
            HasIsReference = hasIsReference;
            HasImmutableArray = hasImmutableArray;
            HasNonNullableStructProperty = hasNonNullableStructProperty;
            HasLeafConverters = hasLeafConverters;
            HasDefaultValues = hasDefaultValues;
            HasQNameAttributes = hasQNameAttributes;
            HasNonEmptyChildElementNamespaces = hasNonEmptyChildElementNamespaces;
            HasPolymorphismInGraph = hasPolymorphismInGraph;
            IsCyclicGraph |= isCyclicGraph;
            HasDiscriminatorCaseInsensitiveCollision = hasDiscriminatorCiCollision;
            HasUnionInGraph = hasUnionInGraph;
            HasChoiceOrArrayItemRules = hasChoiceOrArrayItemRules;
            if (hasNestedChildren && options.TypeInfoResolver is XmlSerializerContext ctxOwner)
                ContextOwner = new WeakReference<XmlSerializerContext>(ctxOwner);
            TextProp = textProp;
            Attributes = attributes;
            Elements = elements;
            StringElements = stringElements;
            Literals = literals;
            ChildPlans = childPlans;
        }
    }

    internal sealed class FastWriteAttr
    {
        internal readonly string Name;
        internal readonly Func<object, object?> Getter;
        internal readonly PropertyInfo? AutoProp;
        internal readonly FieldInfo? ClrField;
        internal readonly Type ActualType;
        internal readonly Type PropertyType;
        internal readonly FastScalarKind Scalar;
        internal readonly bool IsNullableValueType;
        internal readonly FastMemberIgnoreMode IgnoreMode;
        internal readonly bool IsRequired;
        internal readonly bool IsGetNullable;
        internal readonly bool HasDefaultValue;
        internal readonly object? DefaultValue;
        internal readonly Func<object, bool>? DefaultValueTest;
        internal AttributeWriter? WriteDirect { get; init; }
        internal TextContentWriter? WriteTextDirect { get; init; }
        internal readonly byte[] Prefix; // " name=\""

        internal bool IsPureDirect => AutoProp is not null || ClrField is not null;

        internal FastWriteAttr(
            Func<object, object?> getter,
            PropertyInfo? autoProp,
            FieldInfo? clrField,
            Type actualType,
            Type propertyType,
            FastScalarKind scalar,
            bool isNullable,
            string name,
            bool isRequired = false,
            FastMemberIgnoreMode ignoreMode = FastMemberIgnoreMode.InheritOptions,
            bool isGetNullable = true,
            bool hasDefaultValue = false,
            object? defaultValue = null,
            Func<object, bool>? defaultValueTest = null)
        {
            Name = name;
            Getter = getter;
            AutoProp = autoProp;
            ClrField = clrField;
            ActualType = actualType;
            PropertyType = propertyType;
            Scalar = scalar;
            IsNullableValueType = isNullable;
            IsRequired = isRequired;
            IgnoreMode = ignoreMode;
            IsGetNullable = isGetNullable;
            HasDefaultValue = hasDefaultValue;
            DefaultValue = defaultValue;
            DefaultValueTest = defaultValueTest;
            Prefix = Encoding.UTF8.GetBytes(" " + name + "=\"");
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool EffectiveIgnoreDefault(bool optIgnoreDefault) => IgnoreMode switch
        {
            FastMemberIgnoreMode.WhenWritingDefault => true,
            FastMemberIgnoreMode.InheritOptions => optIgnoreDefault,
            _ => false,
        };

        internal object? GetAttributeValue(object instance, bool optIgnoreDefault, bool respectNullable = false)
        {
            object? value = Getter(instance);
            if (IgnoreMode == FastMemberIgnoreMode.AlwaysOmit)
                return null;
            if (value is null)
            {
                if (IsRequired)
                {
                    if (respectNullable && !IsGetNullable)
                        ThrowHelper.ThrowXmlProcessingException($"Member '{Name}' does not allow a null getter result.");
                    ThrowHelper.ThrowXmlProcessingException($"Required attribute '{Name}' is null.");
                }
                return null;
            }
            if (!IsPureDirect && !ActualType.IsInstanceOfType(value))
                ThrowHelper.ThrowValueNotAssignable(PropertyType);
            if (EffectiveIgnoreDefault(optIgnoreDefault))
            {
                if (HasDefaultValue)
                {
                    if (DefaultValueTest!(value)) return null;
                }
                else if (!IsNullableValueType && PropertyType.IsValueType)
                {
                    if (DefaultValueTest is not null ? DefaultValueTest(value) : IsDefaultScalar(Scalar, value))
                        return null;
                }
            }
            return value;
        }
    }

    internal sealed class FastWriteProp
    {
        internal readonly string Name;
        internal readonly string ItemName;
        internal readonly FastPropKind Kind;
        internal readonly FastCollectionKind CollectionKind;
        internal readonly FastScalarKind Scalar;
        internal readonly bool IsNullableValueType;
        internal readonly bool IsUnwrapped;
        internal readonly bool HasPrefix;
        internal readonly bool ItemHasPrefix;
        internal readonly string PropPrefix;
        internal readonly string ItemPrefix;
        internal readonly bool XsiPrebound;
        internal readonly bool IsRequired;
        internal readonly bool IsGetNullable;
        internal readonly bool IsCollectionNullable;
        internal readonly bool HasDefaultValue;
        internal readonly object? DefaultValue;
        internal readonly Func<object, bool>? DefaultValueTest;
        internal readonly XmlConverter? LeafConverter;
        internal readonly CollectionShape? CollectionShape;
        internal readonly FastWriteProp? ValueProp;
        internal readonly FastWriteChoiceInfo? ChoiceInfo;
        internal readonly FastWriteArrayItemLevel? ArrayItemLevel;
        internal readonly FastMemberIgnoreMode IgnoreMode;
        internal readonly Func<object, object?> Getter;
        internal readonly PropertyInfo? AutoProp;
        internal readonly FieldInfo? ClrField;
        internal readonly Type ActualType;
        internal readonly Type MemberType;
        internal readonly Type ItemType;
        internal readonly string NamespaceUri;
        internal readonly FastWritePlan? ChildPlan;
        internal readonly byte[] OpenTag;           // "<Name>"
        internal readonly byte[] OpenWithNsTag;     // "<Name xmlns=\"...\">"
        internal readonly byte[] OpenPrefix;        // "<Name"
        internal readonly byte[] CloseTag;          // "</Name>"
        internal readonly byte[] EmptyTag;          // "<Name />"
        internal readonly byte[] NilTag;            // "<Name xsi:nil=\"true\" xmlns:xsi=\"...\" />"
        internal readonly byte[] NsDecl;            // " xmlns=\"...\"" (or " xmlns=\"\"")
        internal readonly byte[] NilWithNsTag;      // "<Name xsi:nil=\"true\" xmlns:xsi=\"...\" xmlns=\"...\" />"
        internal readonly byte[] EmptyWithNsTag;    // "<Name xmlns=\"...\" />"
        internal readonly byte[] ItemOpenTag;       // "<Item>"
        internal readonly byte[] ItemOpenWithNsTag; // "<Item xmlns=\"...\">"
        internal readonly byte[] ItemOpenPrefix;    // "<Item"
        internal readonly byte[] ItemCloseTag;      // "</Item>"
        internal readonly byte[] ItemEmptyTag;      // "<Item />"
        internal readonly byte[] ItemEmptyWithNsTag;// "<Item xmlns=\"...\" />"
        internal readonly byte[] ItemNilTag;        // "<Item xsi:nil=\"true\" xmlns:xsi=\"...\" />"
        internal readonly byte[] ItemNilWithNsTag;  // "<Item xsi:nil=\"true\" xmlns:xsi=\"...\" xmlns=\"...\" />"
        internal readonly string ItemNamespace;
        internal readonly byte[] ItemNsDecl;
        internal readonly int LiteralBase;          // Index into FastWritePlan.Literals for DynamicMethod

        internal bool IsPureDirect => AutoProp is not null || ClrField is not null;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool EffectiveIgnoreNull(bool optIgnoreNull) => IgnoreMode switch
        {
            FastMemberIgnoreMode.WhenWritingNull or FastMemberIgnoreMode.WhenWritingDefault => true,
            FastMemberIgnoreMode.NeverIgnore => false,
            _ => optIgnoreNull,
        };

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool EffectiveIgnoreDefault(bool optIgnoreDefault) => IgnoreMode switch
        {
            FastMemberIgnoreMode.WhenWritingDefault => true,
            FastMemberIgnoreMode.InheritOptions => optIgnoreDefault,
            _ => false,
        };

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool EffectiveLegacyIgnoreNull(bool optLegacyIgnoreNull) =>
            IgnoreMode == FastMemberIgnoreMode.InheritOptions && optLegacyIgnoreNull;

        internal NullWriteAction EvaluateNullAction(XmlSerializerOptions? options, bool optIgnoreNull, bool optIgnoreDefault)
        {
            if (IgnoreMode == FastMemberIgnoreMode.AlwaysOmit)
                return NullWriteAction.Omit;
            bool canBeNull = !MemberType.IsValueType || IsNullableValueType;
            bool condWhenWritingDefault = IgnoreMode == FastMemberIgnoreMode.WhenWritingDefault ||
                (IgnoreMode == FastMemberIgnoreMode.InheritOptions && optIgnoreDefault);
            bool condWhenWritingNull = IgnoreMode == FastMemberIgnoreMode.WhenWritingNull ||
                (IgnoreMode == FastMemberIgnoreMode.InheritOptions &&
                 (options is not null
                     ? options.DefaultIgnoreCondition == XmlIgnoreCondition.WhenWritingNull
                     : (optIgnoreNull && !optIgnoreDefault)));
            if (condWhenWritingDefault)
            {
                if (HasDefaultValue)
                {
                    if (DefaultValue is null) return NullWriteAction.Omit;
                }
                else if (canBeNull)
                {
                    return NullWriteAction.Omit;
                }
            }
            else if (condWhenWritingNull)
            {
                if (canBeNull) return NullWriteAction.Omit;
            }

            bool legacyIgnoreNull = options is not null && options.IgnoreNullValues;
            if (options is not null && options.RespectNullableAnnotations && !IsGetNullable &&
                (IsRequired || IgnoreMode != FastMemberIgnoreMode.InheritOptions || !legacyIgnoreNull))
            {
                return NullWriteAction.ThrowNullable;
            }

            if (IsUnwrapped)
                return NullWriteAction.Omit;

            if (!IsCollectionNullable && !IsRequired)
                return NullWriteAction.Omit;

            if (EffectiveLegacyIgnoreNull(legacyIgnoreNull))
                return NullWriteAction.Omit;

            if (!canBeNull)
                return NullWriteAction.ThrowValueNull;

            return NullWriteAction.WriteNil;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool ShouldOmitNonNull(object member, bool optIgnoreDefault)
        {
            if (!EffectiveIgnoreDefault(optIgnoreDefault))
                return false;
            if (HasDefaultValue)
                return DefaultValueTest!(member);
            if (MemberType.IsValueType && !IsNullableValueType)
            {
                if (DefaultValueTest is not null)
                    return DefaultValueTest(member);
                if (Kind == FastPropKind.LeafConverter)
                {
                    if (!CoreXml.Scalar.IsSupported(MemberType))
                    {
                        if (!MemberType.IsInstanceOfType(member))
                            ThrowHelper.ThrowValueNotAssignable(MemberType);
                        return LeafConverter!.IsDefaultValue(member);
                    }
                    return CoreXml.Scalar.IsDefault(member, MemberType);
                }
                if (Kind == FastPropKind.ChoiceElement)
                    return CoreXml.Scalar.IsDefault(member, MemberType);
                return IsDefaultScalar(Scalar, member);
            }
            return false;
        }

        // Only exact List<T> guarantees that indexing or borrowing the backing
        // span yields the same items as the non-generic IEnumerable contract.
        internal bool IsExactList(object value) =>
            CollectionKind == FastCollectionKind.ExactList && value.GetType() == MemberType;

        internal bool IsDerivedList(object value) =>
            Kind is FastPropKind.ScalarList or FastPropKind.NestedList && !IsExactList(value);

        internal bool IsExactCountableCollection(object value) => CollectionKind switch
        {
            FastCollectionKind.Array => true,
            FastCollectionKind.ExactList => value.GetType() == MemberType,
            FastCollectionKind.HashSet => value.GetType().IsGenericType && value.GetType().GetGenericTypeDefinition() == typeof(HashSet<>),
            FastCollectionKind.ImmutableArray => true,
            FastCollectionKind.ListInterface => value.GetType().IsSZArray ||
                (value.GetType().IsGenericType &&
                 (value.GetType().GetGenericTypeDefinition() == typeof(List<>) ||
                  value.GetType().GetGenericTypeDefinition() == typeof(HashSet<>))),
            FastCollectionKind.Dictionary or FastCollectionKind.DictionaryInterface
                or FastCollectionKind.FrozenDictionary or FastCollectionKind.ImmutableDictionary =>
                ReflectionFastCommon.IsGenuineFastRuntimeDictionary(value),
            _ => false,
        };

        internal FastWriteProp(
            FastPropKind kind, FastScalarKind scalar, bool isNullable,
            Func<object, object?> getter, PropertyInfo? autoProp, FieldInfo? clrField, Type actualType, Type memberType,
            string name, string namespaceUri, FastWritePlan? childPlan,
            string itemName, string itemNs, int literalBase, bool isUnwrapped = false,
            string propPrefix = "", string itemPrefix = "", bool xsiPrebound = false,
            FastMemberIgnoreMode ignoreMode = FastMemberIgnoreMode.InheritOptions,
            FastCollectionKind collectionKind = FastCollectionKind.None,
            Type? itemType = null,
            bool isRequired = false,
            bool isGetNullable = true,
            bool hasDefaultValue = false,
            object? defaultValue = null,
            Func<object, bool>? defaultValueTest = null,
            XmlConverter? leafConverter = null,
            CollectionShape? collectionShape = null,
            FastWriteProp? valueProp = null,
            bool isCollectionNullable = true,
            FastWriteChoiceInfo? choiceInfo = null,
            FastWriteArrayItemLevel? arrayItemLevel = null)
        {
            Name = name;
            ItemName = itemName;
            Kind = kind;
            CollectionKind = collectionKind;
            Scalar = scalar;
            IsNullableValueType = isNullable;
            IsUnwrapped = isUnwrapped;
            HasPrefix = propPrefix.Length != 0;
            ItemHasPrefix = itemPrefix.Length != 0;
            PropPrefix = propPrefix;
            ItemPrefix = itemPrefix;
            XsiPrebound = xsiPrebound;
            IsRequired = isRequired;
            IsGetNullable = isGetNullable;
            IsCollectionNullable = isCollectionNullable;
            HasDefaultValue = hasDefaultValue;
            DefaultValue = defaultValue;
            DefaultValueTest = defaultValueTest;
            LeafConverter = leafConverter;
            CollectionShape = collectionShape;
            ValueProp = valueProp;
            ChoiceInfo = choiceInfo;
            ArrayItemLevel = arrayItemLevel;
            IgnoreMode = ignoreMode;
            Getter = getter;
            AutoProp = autoProp;
            ClrField = clrField;
            ActualType = actualType;
            MemberType = memberType;
            ItemType = itemType ?? actualType;
            NamespaceUri = namespaceUri;
            ChildPlan = childPlan;
            ItemNamespace = itemNs;
            LiteralBase = literalBase;

            string qName = HasPrefix ? propPrefix + ":" + name : name;
            string itemQName = ItemHasPrefix ? itemPrefix + ":" + itemName : itemName;
            string nilAttrs = xsiPrebound ? " xsi:nil=\"true\"" : " xsi:nil=\"true\" xmlns:xsi=\"" + XsiNamespace + "\"";

            string nsAttr = " xmlns=\"" + EscapeAttr(namespaceUri) + "\"";
            OpenTag = Encoding.UTF8.GetBytes("<" + qName + ">");
            OpenWithNsTag = Encoding.UTF8.GetBytes("<" + qName + nsAttr + ">");
            OpenPrefix = Encoding.UTF8.GetBytes("<" + qName);
            CloseTag = Encoding.UTF8.GetBytes("</" + qName + ">");
            EmptyTag = Encoding.UTF8.GetBytes("<" + qName + " />");
            NilTag = Encoding.UTF8.GetBytes("<" + qName + nilAttrs + " />");
            NsDecl = Encoding.UTF8.GetBytes(nsAttr);
            NilWithNsTag = Encoding.UTF8.GetBytes("<" + qName + nilAttrs + nsAttr + " />");
            EmptyWithNsTag = Encoding.UTF8.GetBytes("<" + qName + nsAttr + " />");

            string itemNsAttr = " xmlns=\"" + EscapeAttr(itemNs) + "\"";
            ItemOpenTag = Encoding.UTF8.GetBytes("<" + itemQName + ">");
            ItemOpenWithNsTag = Encoding.UTF8.GetBytes("<" + itemQName + itemNsAttr + ">");
            ItemOpenPrefix = Encoding.UTF8.GetBytes("<" + itemQName);
            ItemCloseTag = Encoding.UTF8.GetBytes("</" + itemQName + ">");
            ItemEmptyTag = Encoding.UTF8.GetBytes("<" + itemQName + " />");
            ItemEmptyWithNsTag = Encoding.UTF8.GetBytes("<" + itemQName + itemNsAttr + " />");
            ItemNilTag = Encoding.UTF8.GetBytes("<" + itemQName + nilAttrs + " />");
            ItemNilWithNsTag = Encoding.UTF8.GetBytes("<" + itemQName + nilAttrs + itemNsAttr + " />");
            ItemNsDecl = Encoding.UTF8.GetBytes(itemNsAttr);
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool TrySerializeToBytes<T>(in T value, XmlSerializerOptions? options, XmlTypeInfo? rootInfo, out byte[]? bytes)
    {
        if (!typeof(T).IsValueType)
            return TrySerializeToBytes(value, typeof(T), options, rootInfo, out bytes);

        options ??= XmlSerializer.DefaultOptions;
        options.MakeReadOnly();
        if (!ReflectionFastCommon.TypedStructInfo<T>.IsSupportedStruct)
            return TrySerializeToBytes(value, typeof(T), options, rootInfo, out bytes);

        if (!TryGetEligibleStructPlan(ReflectionFastCommon.TypedStructInfo<T>.ActualType, typeof(T), options, rootInfo, out FastWritePlan? plan))
        {
            bytes = null;
            return false;
        }

        StackBuffer512<byte> initStorage = default;
        Span<byte> init = initStorage.AsSpan();
        var sb = new FastUtf8Buffer(init, zeroInitialBufferOnDispose: true);
        try
        {
            if (!TryWriteRootTyped(plan!, in value, ReflectionFastCommon.TypedStructInfo<T>.IsNullable, options, ref sb))
            {
                bytes = null;
                return false;
            }
            bytes = sb.ToArray();
            return true;
        }
        finally
        {
            sb.Dispose();
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TrySerializeToBytes(object? value, Type type, XmlSerializerOptions? options, XmlTypeInfo? rootInfo, out byte[]? bytes)
    {
        options ??= XmlSerializer.DefaultOptions;
        options.MakeReadOnly();
        if (value is null)
        {
            if (Nullable.GetUnderlyingType(type) is { } underlying &&
                ReflectionFastCommon.IsSupportedStructTypeCached(underlying) &&
                TryGetEligibleStructPlan(underlying, type, options, rootInfo, out FastWritePlan? nilPlan))
            {
                bytes = (byte[])nilPlan!.RootNilTag.Clone();
                return true;
            }
            if (TrySerializeRootScalarOrCollectionToBytes(value, type, options, rootInfo, out bytes))
                return true;
            bytes = null;
            return false;
        }
        if (!TryGetEligiblePlan(value, type, options, rootInfo, out FastWritePlan? plan))
        {
            if (TrySerializeRootScalarOrCollectionToBytes(value, type, options, rootInfo, out bytes))
                return true;
            bytes = null;
            return false;
        }
        StackBuffer512<byte> initStorage = default;
        Span<byte> init = initStorage.AsSpan();
        var sb = new FastUtf8Buffer(init, zeroInitialBufferOnDispose: true);
        try
        {
            if (!TryWriteRoot(plan!, value!, options, ref sb))
            {
                bytes = null;
                return false;
            }
            bytes = sb.ToArray();
            return true;
        }
        finally
        {
            sb.Dispose();
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool TrySerializeToString<T>(in T value, XmlSerializerOptions? options, XmlTypeInfo? rootInfo, out string? xml)
    {
        if (!typeof(T).IsValueType)
        {
            options ??= XmlSerializer.DefaultOptions;
            options.MakeReadOnly();
            return TrySerializeToString(value, typeof(T), options, rootInfo, out xml);
        }

        options ??= XmlSerializer.DefaultOptions;
        options.MakeReadOnly();
        if (!ReflectionFastCommon.TypedStructInfo<T>.IsSupportedStruct)
            return TrySerializeToString(value, typeof(T), options, rootInfo, out xml);

        if (!TryGetEligibleStructPlan(ReflectionFastCommon.TypedStructInfo<T>.ActualType, typeof(T), options, rootInfo, out FastWritePlan? plan))
        {
            xml = null;
            return false;
        }

        StackBuffer512<byte> initStorage = default;
        Span<byte> init = initStorage.AsSpan();
        var sb = new FastUtf8Buffer(init, zeroInitialBufferOnDispose: true);
        try
        {
            if (!TryWriteRootTyped(plan!, in value, ReflectionFastCommon.TypedStructInfo<T>.IsNullable, options, ref sb))
            {
                xml = null;
                return false;
            }
            xml = sb.ToUtf16String();
            return true;
        }
        finally
        {
            sb.Dispose();
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TrySerializeToString(object? value, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo, out string? xml)
    {
        if (value is null)
        {
            if (Nullable.GetUnderlyingType(type) is { } underlying &&
                ReflectionFastCommon.IsSupportedStructTypeCached(underlying) &&
                TryGetEligibleStructPlan(underlying, type, options, rootInfo, out FastWritePlan? nilPlan))
            {
                xml = Encoding.UTF8.GetString(nilPlan!.RootNilTag);
                return true;
            }
            if (TrySerializeRootScalarOrCollectionToString(value, type, options, rootInfo, out xml))
                return true;
            xml = null;
            return false;
        }
        if (!TryGetEligiblePlan(value, type, options, rootInfo, out FastWritePlan? plan))
        {
            if (TrySerializeRootScalarOrCollectionToString(value, type, options, rootInfo, out xml))
                return true;
            xml = null;
            return false;
        }
        StackBuffer512<byte> initStorage = default;
        Span<byte> init = initStorage.AsSpan();
        var sb = new FastUtf8Buffer(init, zeroInitialBufferOnDispose: true);
        try
        {
            if (!TryWriteRoot(plan!, value!, options, ref sb))
            {
                xml = null;
                return false;
            }
            xml = sb.ToUtf16String();
            return true;
        }
        finally
        {
            sb.Dispose();
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool TrySerializeToStream<T>(Stream stream, in T value, XmlSerializerOptions options,
        XmlTypeInfo? rootInfo, bool allowCollections = true)
    {
        if (!typeof(T).IsValueType)
            return TrySerializeToStream(stream, value, typeof(T), options, rootInfo, allowCollections);

        bool isDirectMemory = Platform.StreamCompat.IsDirectMemoryWriteStream(stream);
        if (!isDirectMemory && (!stream.CanWrite || options.WriteIndented))
            return false;
        if (!ReflectionFastCommon.TypedStructInfo<T>.IsSupportedStruct)
            return TrySerializeToStream(stream, value, typeof(T), options, rootInfo, allowCollections);

        if (!TryGetEligibleStructPlan(ReflectionFastCommon.TypedStructInfo<T>.ActualType, typeof(T), options, rootInfo, out FastWritePlan? plan) || !plan!.CanPrecompute)
            return false;
        if (plan.HasDictionaries && options.DictionaryKeyPolicy is not null)
            return false;
        if (!allowCollections && plan.HasCollections)
            return false;
        if (!isDirectMemory)
        {
            object? boxed = value;
            if (boxed is null)
            {
                if (plan.RootNilTag.Length > options.DefaultBufferSize) return false;
            }
            else if (!IsPlanWithinBudget(plan, boxed, options.DefaultBufferSize))
            {
                return false;
            }
        }

        StackBuffer512<byte> initStorage = default;
        Span<byte> init = initStorage.AsSpan();
        var sb = new FastUtf8Buffer(init, zeroInitialBufferOnDispose: true);
        try
        {
            if (!TryWriteRootTyped(plan, in value, ReflectionFastCommon.TypedStructInfo<T>.IsNullable, options, ref sb))
                return false;
            if (!isDirectMemory && sb.Length > options.DefaultBufferSize)
                return false;
            stream.Write(sb.WrittenSpan);
            return true;
        }
        finally
        {
            sb.Dispose();
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TrySerializeToStream(Stream stream, object? value, Type type, XmlSerializerOptions options,
        XmlTypeInfo? rootInfo, bool allowCollections = true)
    {
        // Unbounded FastUtf8Buffer writes are restricted to exact BCL in-memory writable streams
        // (MemoryStream, and WritableMemoryStream on net11.0+). For other writable streams (FileStream,
        // NetworkStream, BufferedStream, custom Stream subclasses), only pure CanPrecompute payloads
        // proven to fit within a single options.DefaultBufferSize flush use FastUtf8Buffer, preserving
        // incremental flushing, bounded memory, and partial-output / fault contracts identically to
        // CoreUtf8XmlWriter.
        bool isDirectMemory = Platform.StreamCompat.IsDirectMemoryWriteStream(stream);
        if (!isDirectMemory && (!stream.CanWrite || options.WriteIndented))
            return false;
        if (value is null)
        {
            if (Nullable.GetUnderlyingType(type) is { } underlying &&
                ReflectionFastCommon.IsSupportedStructTypeCached(underlying) &&
                TryGetEligibleStructPlan(underlying, type, options, rootInfo, out FastWritePlan? nilPlan) &&
                nilPlan!.CanPrecompute &&
                (isDirectMemory || nilPlan.RootNilTag.Length <= options.DefaultBufferSize))
            {
                stream.Write(nilPlan.RootNilTag);
                return true;
            }
            return isDirectMemory && TrySerializeRootScalarOrCollectionToStream(stream, value, type, options, rootInfo, allowCollections);
        }
        if (!TryGetEligiblePlan(value, type, options, rootInfo, out FastWritePlan? plan) ||
            (!plan!.CanPrecompute && !(isDirectMemory && plan.IsCyclicGraph && plan.AllAutoProperties && !plan.HasRequiredAttributes && !plan.HasLeafConverters)))
            return isDirectMemory && TrySerializeRootScalarOrCollectionToStream(stream, value, type, options, rootInfo, allowCollections);
        // Preserve partial stream output when a user DictionaryKeyPolicy throws or collides mid-serialization.
        if (plan.HasDictionaries && options.DictionaryKeyPolicy is not null)
            return false;
        // A List<T> property may hold a subclass whose enumerator cancels the
        // operation. Let the async writer check its token between items.
        if (!allowCollections && plan.HasCollections) return false;
        if (!isDirectMemory && !IsPlanWithinBudget(plan, value!, options.DefaultBufferSize))
            return false;
        StackBuffer512<byte> initStorage = default;
        Span<byte> init = initStorage.AsSpan();
        var sb = new FastUtf8Buffer(init, zeroInitialBufferOnDispose: true);
        try
        {
            if (!TryWriteRoot(plan, value!, options, ref sb))
                return false;
            if (!isDirectMemory && sb.Length > options.DefaultBufferSize)
                return false;
            stream.Write(sb.WrittenSpan);
            return true;
        }
        finally
        {
            sb.Dispose();
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TryGetStreamingPlan(object? value, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo, out FastWritePlan? plan)
    {
        if (!TryGetEligiblePlan(value, type, options, rootInfo, out plan) || plan!.HasTextProp ||
            (plan.HasRequiredAttributes && !plan.AllAutoProperties) ||
            (plan.HasQNameAttributes && plan.HasNonEmptyChildElementNamespaces) ||
            plan.HasDeclinableCollisionRisk)
        {
            plan = null;
            return false;
        }
        return true;
    }

    internal static bool IsPlanWithinBudget(FastWritePlan plan, object value, int maxBytes)
    {
        if (maxBytes <= 0) return false;
        int remaining = maxBytes;
        return EstimateWithinBudget(plan, value, ref remaining, budgetDepth: 0);
    }

    internal static bool TrySerializePlanToBufferWriterBounded(FastWritePlan plan, object value, XmlSerializerOptions options, IBufferWriter<byte> destination, int maxBytes)
    {
        if (maxBytes != int.MaxValue && plan.HasDictionaries && options.DictionaryKeyPolicy is not null)
            return false;
        int initialHint = destination is ArrayBufferWriter<byte> { Capacity: 0 } ? Math.Min(4096, maxBytes) : 0;
        Span<byte> destSpan = destination.GetSpan(initialHint);
        if (destSpan.IsEmpty)
            return TrySerializePlanToBufferWriterBoundedFallback(plan, value, options, destination, maxBytes);
        if (destination is XmlPooledBufferWriter { ZeroBuffersOnDispose: true } pooled)
            pooled.RecordScratchExtent(destSpan.Length);
        var sb = new FastUtf8Buffer(destSpan);
        bool committed = false;
        try
        {
            if (!TryWriteRoot(plan, value, options, ref sb))
                return false;
            int len = sb.Length;
            if (len > maxBytes)
                return false;
            if (!sb.HasGrown)
                destination.Advance(len);
            else
                sb.CopyTo(destination);
            committed = true;
            return true;
        }
        finally
        {
            if (committed) sb.Dispose();
            else sb.AbortAndDispose();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TrySerializePlanToBufferWriterBoundedFallback(
        FastWritePlan plan, object value, XmlSerializerOptions options, IBufferWriter<byte> destination, int maxBytes)
    {
        StackBuffer512<byte> fallbackStorage = default;
        var sb = new FastUtf8Buffer(fallbackStorage.AsSpan(), zeroInitialBufferOnDispose: true);
        try
        {
            if (!TryWriteRoot(plan, value, options, ref sb))
                return false;
            if (sb.Length > maxBytes)
                return false;
            sb.CopyTo(destination);
            return true;
        }
        finally
        {
            sb.Dispose();
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TrySerializeRootOverrideToBufferWriter(
        object? value, Type type, XmlRootOverride rootOverride, XmlSerializerOptions options, IBufferWriter<byte> destination)
    {
        if (rootOverride.IsDefault)
            return TrySerializeToBufferWriterBounded(value, type, options, rootInfo: null, destination, int.MaxValue);
        if (rootOverride.OmitRootElement ||
            rootOverride.DefaultElementNamespace is not null ||
            rootOverride.Namespaces is { Count: > 0 } ||
            options.HasNamespacePrefixes)
            return false;
        if (!TryGetEligiblePlan(value, type, options, rootInfo: null, out FastWritePlan? plan) || !plan!.CanPrecompute || plan.PolymorphicTable is not null || plan.UnionTable is not null)
            return false;
        if (plan.HasQNameAttributes && plan.HasNonEmptyChildElementNamespaces)
            return false;

        string rootName = rootOverride.RootName ?? plan.RootName;
        string rootNs = rootOverride.RootNamespace ?? plan.RootNamespace;
        if (!ReflectionFastCommon.IsSafeName(rootName, out bool valid4e) || !ReflectionFastCommon.IsSafeNamespace(rootNs))
            return false;
        if (options.XmlEdition == Xml10Edition.Fourth && !valid4e)
            return false;

        int initialHint = destination is ArrayBufferWriter<byte> { Capacity: 0 } ? 4096 : 0;
        Span<byte> destSpan = destination.GetSpan(initialHint);
        if (destSpan.IsEmpty)
            return TrySerializeRootOverrideToBufferWriterFallback(plan, value!, rootName, rootNs, options, destination);
        if (destination is XmlPooledBufferWriter { ZeroBuffersOnDispose: true } pooled)
            pooled.RecordScratchExtent(destSpan.Length);
        var sb = new FastUtf8Buffer(destSpan);
        bool committed = false;
        try
        {
            if (!TryWriteRootWithOverride(plan, value!, rootName, rootNs, options, ref sb))
                return false;
            if (!sb.HasGrown)
                destination.Advance(sb.Length);
            else
                sb.CopyTo(destination);
            committed = true;
            return true;
        }
        finally
        {
            if (committed) sb.Dispose();
            else sb.AbortAndDispose();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TrySerializeRootOverrideToBufferWriterFallback(
        FastWritePlan plan, object value, string rootName, string rootNs, XmlSerializerOptions options, IBufferWriter<byte> destination)
    {
        StackBuffer512<byte> fallbackStorage = default;
        var sb = new FastUtf8Buffer(fallbackStorage.AsSpan(), zeroInitialBufferOnDispose: true);
        try
        {
            if (!TryWriteRootWithOverride(plan, value, rootName, rootNs, options, ref sb))
                return false;
            sb.CopyTo(destination);
            return true;
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static bool TryWriteRootWithOverride(
        FastWritePlan plan, object value, string rootName, string rootNs, XmlSerializerOptions options, ref FastUtf8Buffer sb)
    {
        bool ignoreNull = options.IgnoreNullValues || options.DefaultIgnoreCondition != XmlIgnoreCondition.Never;
        bool ignoreDefault = options.DefaultIgnoreCondition == XmlIgnoreCondition.WhenWritingDefault;
        var scope = new QNameWriteScope(plan.ActiveRootPrefixes, options.XmlEdition);
        int attrSynIdx = 0;

        sb.WriteByte((byte)'<');
        WriteUtf8String(ref sb, rootName);
        if (plan.HasAttributes)
        {
            WriteAttributes(plan, value, ref sb, rootNs, ignoreDefault, options.RespectNullableAnnotations, ref scope, ref attrSynIdx);
            if (scope.DeclinedCollision) return false;
        }

        if (plan.TextProp is { } tp)
        {
            if (ReflectionFastCommon.IsQualifiedNameScalar(tp.Scalar))
            {
                byte[] nsDeclBytes = rootNs.Length == 0 ? [] : Encoding.UTF8.GetBytes(" xmlns=\"" + EscapeAttr(rootNs) + "\"");
                if (WriteQualifiedNameTextPropOrSelfClose(tp, value, nsDeclBytes, rootNs.Length != 0, rootNs, ref sb, options.RespectNullableAnnotations, ref scope, ref attrSynIdx))
                {
                    sb.Write("</"u8);
                    WriteUtf8String(ref sb, rootName);
                    sb.WriteByte((byte)'>');
                }
                return true;
            }
            if (rootNs.Length != 0)
            {
                sb.Write(" xmlns=\""u8);
                WriteUtf8String(ref sb, EscapeAttr(rootNs));
                sb.WriteByte((byte)'"');
            }
            if (WriteTextPropOrSelfClose(tp, value, ref sb, options.RespectNullableAnnotations))
            {
                sb.Write("</"u8);
                WriteUtf8String(ref sb, rootName);
                sb.WriteByte((byte)'>');
            }
            return true;
        }

        if (rootNs.Length != 0)
        {
            sb.Write(" xmlns=\""u8);
            WriteUtf8String(ref sb, EscapeAttr(rootNs));
            sb.WriteByte((byte)'"');
        }

        bool indented = options.WriteIndented;
        int tagEnd = sb.Length;
        sb.WriteByte((byte)'>');
        WriteBodyDispatch(plan, value, ref sb, rootNs, depth: 0, options, indented: indented, ignoreNull, ignoreDefault, ref scope);
        if (scope.DeclinedCollision || sb.Declined) return false;
        if (sb.Length > tagEnd + 1)
        {
            sb.Write("</"u8);
            WriteUtf8String(ref sb, rootName);
            sb.WriteByte((byte)'>');
        }
        else
        {
            sb.Length = tagEnd;
            sb.Write(" />"u8);
        }
        return true;
    }

    private static void WriteUtf8String(ref FastUtf8Buffer sb, string text)
    {
        int byteCount = Encoding.UTF8.GetByteCount(text);
        Span<byte> dst = sb.GetSpan(byteCount);
        sb.Advance(Encoding.UTF8.GetBytes(text, dst));
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TrySerializeToBufferWriterBounded<T>(in T value, XmlSerializerOptions options, XmlTypeInfo? rootInfo, IBufferWriter<byte> destination, int maxBytes)
    {
        if (!typeof(T).IsValueType)
            return TrySerializeToBufferWriterBounded(value, typeof(T), options, rootInfo, destination, maxBytes);

        if (maxBytes <= 0 || (options.WriteIndented && maxBytes != int.MaxValue))
            return false;
        if (!ReflectionFastCommon.TypedStructInfo<T>.IsSupportedStruct)
            return TrySerializeToBufferWriterBounded(value, typeof(T), options, rootInfo, destination, maxBytes);

        if (!TryGetEligibleStructPlan(ReflectionFastCommon.TypedStructInfo<T>.ActualType, typeof(T), options, rootInfo, out FastWritePlan? plan) || !plan!.CanPrecompute)
            return false;
        if (maxBytes != int.MaxValue)
        {
            object? boxed = value;
            if (boxed is null)
            {
                if (plan.RootNilTag.Length > maxBytes) return false;
                Span<byte> nilDest = destination.GetSpan(plan.RootNilTag.Length);
                plan.RootNilTag.CopyTo(nilDest);
                destination.Advance(plan.RootNilTag.Length);
                return true;
            }
            if (!IsPlanWithinBudget(plan, boxed, maxBytes))
                return false;
            return TrySerializePlanToBufferWriterBounded(plan, boxed, options, destination, maxBytes);
        }

        int initialHint = destination is ArrayBufferWriter<byte> { Capacity: 0 } ? 4096 : 0;
        Span<byte> destSpan = destination.GetSpan(initialHint);
        if (destSpan.IsEmpty)
            return TrySerializeTypedPlanToBufferWriterFallback(plan, in value, ReflectionFastCommon.TypedStructInfo<T>.IsNullable, options, destination);
        if (destination is XmlPooledBufferWriter { ZeroBuffersOnDispose: true } pooled)
            pooled.RecordScratchExtent(destSpan.Length);
        var sb = new FastUtf8Buffer(destSpan);
        bool committed = false;
        try
        {
            if (!TryWriteRootTyped(plan, in value, ReflectionFastCommon.TypedStructInfo<T>.IsNullable, options, ref sb))
                return false;
            int len = sb.Length;
            if (!sb.HasGrown)
                destination.Advance(len);
            else
                sb.CopyTo(destination);
            committed = true;
            return true;
        }
        finally
        {
            if (committed) sb.Dispose();
            else sb.AbortAndDispose();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TrySerializeTypedPlanToBufferWriterFallback<T>(
        FastWritePlan plan, in T value, bool isNullable, XmlSerializerOptions options, IBufferWriter<byte> destination)
    {
        StackBuffer512<byte> fallbackStorage = default;
        var sb = new FastUtf8Buffer(fallbackStorage.AsSpan(), zeroInitialBufferOnDispose: true);
        try
        {
            if (!TryWriteRootTyped(plan, in value, isNullable, options, ref sb))
                return false;
            sb.CopyTo(destination);
            return true;
        }
        finally
        {
            sb.Dispose();
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TrySerializeToBufferWriterBounded(object? value, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo, IBufferWriter<byte> destination, int maxBytes)
    {
        if (maxBytes <= 0 || (options.WriteIndented && maxBytes != int.MaxValue))
            return false;
        if (value is null)
        {
            if (Nullable.GetUnderlyingType(type) is { } underlying &&
                ReflectionFastCommon.IsSupportedStructTypeCached(underlying) &&
                TryGetEligibleStructPlan(underlying, type, options, rootInfo, out FastWritePlan? nilPlan) &&
                nilPlan!.CanPrecompute)
            {
                if (nilPlan.RootNilTag.Length > maxBytes)
                    return false;
                Span<byte> nilDest = destination.GetSpan(nilPlan.RootNilTag.Length);
                nilPlan.RootNilTag.CopyTo(nilDest);
                destination.Advance(nilPlan.RootNilTag.Length);
                return true;
            }
            return maxBytes == int.MaxValue &&
                   TrySerializeRootScalarOrCollectionToBufferWriter(value, type, options, rootInfo, destination);
        }
        if (!TryGetEligiblePlan(value, type, options, rootInfo, out FastWritePlan? plan) || !plan!.CanPrecompute)
        {
            return maxBytes == int.MaxValue &&
                   TrySerializeRootScalarOrCollectionToBufferWriter(value, type, options, rootInfo, destination);
        }
        if (maxBytes != int.MaxValue && !IsPlanWithinBudget(plan, value!, maxBytes))
            return false;
        return TrySerializePlanToBufferWriterBounded(plan, value!, options, destination, maxBytes);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool IsBoundedFastWriteCandidate(object? value, Type type, XmlSerializerOptions options, int maxBytes)
    {
        if (maxBytes <= 0 || options.WriteIndented)
            return false;
        if (!TryGetEligiblePlan(value, type, options, rootInfo: null, out FastWritePlan? plan) || !plan!.CanPrecompute || plan.PolymorphicTable is not null || plan.UnionTable is not null)
            return false;
        int remaining = maxBytes;
        return EstimateWithinBudget(plan, value!, ref remaining, budgetDepth: 0);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int FixedScalarMaxBytes(FastScalarKind kind) => kind switch
    {
        FastScalarKind.DataContractDateTimeOffset => 200,
        FastScalarKind.IPNetwork or FastScalarKind.IPEndPoint or FastScalarKind.Complex => 128,
        _ => 64
    };

    private static bool TryEstimateScalarMaxBytes(FastScalarKind kind, Type actualType, object? val, bool isAttribute, ref int remaining)
    {
        if (val is null) return true;
        int escapeFactor = isAttribute ? 6 : 5;
        switch (kind)
        {
            case FastScalarKind.String:
            {
                string s = (string)val;
                if (s.Length > remaining / escapeFactor) return false;
                remaining -= s.Length * escapeFactor;
                return true;
            }
            case FastScalarKind.Uri:
            {
                string s = ((Uri)val).OriginalString;
                if (s.Length > remaining / escapeFactor) return false;
                remaining -= s.Length * escapeFactor;
                return true;
            }
            case FastScalarKind.ByteArray:
            {
                byte[] b = (byte[])val;
                if (b.Length > 0)
                {
                    if (b.Length > (remaining / 4) * 3) return false;
                    remaining -= Base64.GetMaxEncodedToUtf8Length(b.Length);
                }
                return true;
            }
            case FastScalarKind.MemoryByte:
            {
                int len = ((Memory<byte>)val).Length;
                if (len > 0)
                {
                    if (len > (remaining / 4) * 3) return false;
                    remaining -= Base64.GetMaxEncodedToUtf8Length(len);
                }
                return true;
            }
            case FastScalarKind.ReadOnlyMemoryByte:
            {
                int len = ((ReadOnlyMemory<byte>)val).Length;
                if (len > 0)
                {
                    if (len > (remaining / 4) * 3) return false;
                    remaining -= Base64.GetMaxEncodedToUtf8Length(len);
                }
                return true;
            }
            case FastScalarKind.ArraySegmentByte:
            {
                int len = ((ArraySegment<byte>)val).Count;
                if (len > 0)
                {
                    if (len > (remaining / 4) * 3) return false;
                    remaining -= Base64.GetMaxEncodedToUtf8Length(len);
                }
                return true;
            }
            case FastScalarKind.BigInteger:
            {
                long bits = ((BigInteger)val).GetBitLength();
                if (bits > 1_000_000) return false;
                int maxDigits = (int)((bits * 30103L) / 100000L) + 4;
                if (maxDigits > remaining) return false;
                remaining -= maxDigits;
                return true;
            }
            case FastScalarKind.TimeZoneInfo:
            {
                string id = ((TimeZoneInfo)val).Id;
                if (id.Length > remaining / escapeFactor) return false;
                remaining -= id.Length * escapeFactor;
                return true;
            }
            case FastScalarKind.CultureInfo:
            {
                string name = ((CultureInfo)val).Name;
                if (name.Length > remaining / escapeFactor) return false;
                remaining -= name.Length * escapeFactor;
                return true;
            }
            case FastScalarKind.XmlQualifiedName:
            case FastScalarKind.XmlExpandedName:
            {
                UnpackQualifiedName(val, out string localName, out string ns, out bool isEmpty);
                if (isEmpty) return true;
                long est = localName.Length * 3L + ns.Length * 6L + 48L;
                if (est > remaining) return false;
                remaining -= (int)est;
                return true;
            }
            case FastScalarKind.XmlHexBinary:
            {
                int len = ((XmlHexBinary)val).Bytes.Length;
                if (len > remaining / 2) return false;
                remaining -= len * 2;
                return true;
            }
            case FastScalarKind.ExtendedEnum:
            {
                int bound = Scalar.GetMaxEnumFormattedUtf8Bytes(actualType);
                if (bound > remaining) return false;
                remaining -= bound;
                return true;
            }
            case FastScalarKind.DataContractEnum:
            {
                int bound = DataContractFastEnum.GetContract(actualType).MaxFormattedUtf8Bytes;
                if (bound > remaining) return false;
                remaining -= bound;
                return true;
            }
            default:
            {
                int bound = FixedScalarMaxBytes(kind);
                if (bound > remaining) return false;
                remaining -= bound;
                return true;
            }
        }
    }

    private static bool EstimateWithinBudget(FastWritePlan plan, object instance, ref int remaining, int budgetDepth = 0)
    {
        if (budgetDepth > 64) return false;
        if (plan.PolymorphicTable is not null)
            return EstimatePolymorphicWithinBudget(plan, instance, ref remaining, budgetDepth);
        if (plan.UnionTable is not null)
            return EstimateUnionWithinBudget(plan, instance, ref remaining, budgetDepth);
        if (plan.HasLeafConverters) return false;
        int rootOverhead = Math.Max(plan.RootOpenTag.Length + plan.RootCloseTag.Length, plan.RootSelfCloseTag.Length);
        if (rootOverhead > remaining) return false;
        remaining -= rootOverhead;

        FastWriteAttr[] attrs = plan.Attributes;
        for (int i = 0; i < attrs.Length; i++)
        {
            FastWriteAttr a = attrs[i];
            if (a.IgnoreMode == FastMemberIgnoreMode.AlwaysOmit) continue;
            int attrOverhead = a.Prefix.Length + 1;
            if (attrOverhead > remaining) return false;
            remaining -= attrOverhead;
            if (ReflectionFastCommon.IsVariableLengthScalar(a.Scalar))
            {
                if (!TryEstimateScalarMaxBytes(a.Scalar, a.ActualType, a.Getter(instance), isAttribute: true, ref remaining))
                    return false;
            }
            else
            {
                int bound = FixedScalarMaxBytes(a.Scalar);
                if (bound > remaining) return false;
                remaining -= bound;
            }
        }

        if (plan.TextProp is { } tp)
        {
            if (tp.IgnoreMode == FastMemberIgnoreMode.AlwaysOmit) return true;
            return TryEstimateScalarMaxBytes(tp.Scalar, tp.ActualType, tp.Getter(instance), isAttribute: false, ref remaining);
        }

        FastWriteProp[] elems = plan.Elements;
        for (int i = 0; i < elems.Length; i++)
        {
            FastWriteProp p = elems[i];
            if (p.IgnoreMode == FastMemberIgnoreMode.AlwaysOmit) continue;
            int elemOpenClose = Math.Max(p.OpenTag.Length, p.OpenPrefix.Length + p.NsDecl.Length + 1) + p.CloseTag.Length;
            int elemNil = Math.Max(p.NilTag.Length, p.NilWithNsTag.Length);
            int elemOverhead = Math.Max(elemOpenClose, elemNil);
            if (elemOverhead > remaining) return false;
            remaining -= elemOverhead;

            switch (p.Kind)
            {
                case FastPropKind.ScalarElement:
                    if (ReflectionFastCommon.IsVariableLengthScalar(p.Scalar))
                    {
                        if (!TryEstimateScalarMaxBytes(p.Scalar, p.ActualType, p.Getter(instance), isAttribute: false, ref remaining))
                            return false;
                    }
                    else
                    {
                        int scalarBound = FixedScalarMaxBytes(p.Scalar);
                        if (scalarBound > remaining) return false;
                        remaining -= scalarBound;
                    }
                    break;
                case FastPropKind.NestedElement:
                    object? child = p.Getter(instance);
                    if (child is not null)
                    {
                        if (p.ChildPlan is null ||
                            (p.ChildPlan.PolymorphicTable is null && p.ChildPlan.UnionTable is null && child.GetType() != p.ChildPlan.Type) ||
                            !EstimateWithinBudget(p.ChildPlan, child, ref remaining, budgetDepth + 1))
                            return false;
                    }
                    break;
                case FastPropKind.ScalarArray:
                case FastPropKind.ScalarList:
                    object? rawScalarCol = p.Getter(instance);
                    if (rawScalarCol is not null)
                    {
                        if (!p.IsExactCountableCollection(rawScalarCol) || rawScalarCol is not ICollection scalarCol)
                            return false;
                        int count;
                        try { count = scalarCol.Count; }
                        catch (InvalidOperationException) { return false; } // default(ImmutableArray<T>)
                        if (count > 256) return false;
                        int itemOverhead = Math.Max(
                            Math.Max(p.ItemOpenTag.Length, p.ItemOpenPrefix.Length + p.ItemNsDecl.Length + 1) + p.ItemCloseTag.Length,
                            Math.Max(p.ItemNilTag.Length, p.ItemNilWithNsTag.Length));
                        if (ReflectionFastCommon.IsVariableLengthScalar(p.Scalar))
                        {
                            Type itemActual = Nullable.GetUnderlyingType(p.ItemType) ?? p.ItemType;
                            foreach (object? item in scalarCol)
                            {
                                if (itemOverhead > remaining) return false;
                                remaining -= itemOverhead;
                                if (!TryEstimateScalarMaxBytes(p.Scalar, itemActual, item, isAttribute: false, ref remaining))
                                    return false;
                            }
                        }
                        else
                        {
                            int perItem = itemOverhead + FixedScalarMaxBytes(p.Scalar);
                            if (count > remaining / perItem) return false;
                            remaining -= count * perItem;
                        }
                    }
                    break;
                case FastPropKind.NestedArray:
                case FastPropKind.NestedList:
                    object? rawNestedCol = p.Getter(instance);
                    if (rawNestedCol is not null)
                    {
                        if (!p.IsExactCountableCollection(rawNestedCol) || rawNestedCol is not ICollection nestedCol)
                            return false;
                        int count;
                        try { count = nestedCol.Count; }
                        catch (InvalidOperationException) { return false; } // default(ImmutableArray<T>)
                        if (count > 256 || p.ChildPlan is null) return false;
                        int itemOverhead = Math.Max(
                            Math.Max(p.ItemOpenTag.Length, p.ItemOpenPrefix.Length + p.ItemNsDecl.Length + 1) + p.ItemCloseTag.Length,
                            Math.Max(p.ItemNilTag.Length, p.ItemNilWithNsTag.Length));
                        foreach (object? item in nestedCol)
                        {
                            if (itemOverhead > remaining) return false;
                            remaining -= itemOverhead;
                            if (item is not null &&
                                ((p.ChildPlan.PolymorphicTable is null && p.ChildPlan.UnionTable is null && item.GetType() != p.ChildPlan.Type) ||
                                 !EstimateWithinBudget(p.ChildPlan, item, ref remaining, budgetDepth + 1)))
                                return false;
                        }
                    }
                    break;
                case FastPropKind.ScalarDictionary:
                case FastPropKind.NestedDictionary:
                {
                    object? rawDict = p.Getter(instance);
                    if (rawDict is not null)
                    {
                        if (!p.IsExactCountableCollection(rawDict) || rawDict is not IDictionary idict)
                            return false;
                        int count = idict.Count;
                        if (count > 256) return false;
                        const int entryOverhead = 112; // <Entry key="" xmlns=""><Value xsi:nil="true" xmlns:xsi="..." /></Entry>
                        Type valActual = Nullable.GetUnderlyingType(p.ItemType) ?? p.ItemType;
                        foreach (DictionaryEntry de in idict)
                        {
                            if (entryOverhead > remaining) return false;
                            remaining -= entryOverhead;
                            if (de.Key is string keyStr)
                            {
                                if (keyStr.Length > remaining / 6) return false;
                                remaining -= keyStr.Length * 6;
                            }
                            if (p.Kind == FastPropKind.ScalarDictionary)
                            {
                                if (!TryEstimateScalarMaxBytes(p.Scalar, valActual, de.Value, isAttribute: false, ref remaining))
                                    return false;
                            }
                            else if (de.Value is not null)
                            {
                                if (p.ChildPlan is null ||
                                    (p.ChildPlan.PolymorphicTable is null && p.ChildPlan.UnionTable is null && de.Value.GetType() != p.ChildPlan.Type) ||
                                    !EstimateWithinBudget(p.ChildPlan, de.Value, ref remaining, budgetDepth + 1))
                                    return false;
                            }
                        }
                    }
                    break;
                }
                case FastPropKind.CollectionDictionary:
                    return false;
                case FastPropKind.ChoiceElement:
                case FastPropKind.ChoiceCollection:
                    if (!EstimateChoiceWithinBudget(p, instance, ref remaining, budgetDepth + 1))
                        return false;
                    break;
                case FastPropKind.ArrayItemRulesCollection:
                {
                    object? rawRuledCol = p.Getter(instance);
                    if (rawRuledCol is not null &&
                        !EstimateArrayItemRulesWithinBudget(p, rawRuledCol, ref remaining, budgetDepth + 1))
                        return false;
                    break;
                }
            }
        }
        return true;
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TryGetEligibleStructPlan(Type structType, Type declaredType, XmlSerializerOptions options, XmlTypeInfo? rootInfo, out FastWritePlan? plan)
    {
        plan = null;
        if (!ReflectionFastCommon.CanUseFastWriteOptions(options, allowDataContractModes: true, rejectNamespacePrefixes: false, out bool hasDataContractDateTimeOffsetConverter, out bool hasDataContractEnumConverter, out bool hasCustomConverters))
            return false;

        if (declaredType != structType)
        {
            if (rootInfo is not null)
                return false;
            if (options.Converters.Count > 0 &&
                !ReflectionFastCommon.TryHasNoRootConverter(declaredType, options, converterLookupInfo: null))
                return false;
        }

        if (!ReflectionFastCommon.IsEligibleFastObjectType(structType, options))
            return false;

        return TryGetEligiblePlanCore(structType, value: null, options, rootInfo, hasDataContractDateTimeOffsetConverter, hasDataContractEnumConverter, hasCustomConverters, out plan);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TryGetEligiblePlan(object? value, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo, out FastWritePlan? plan)
    {
        plan = null;
        if (value is null ||
            !ReflectionFastCommon.CanUseFastWriteOptions(options, allowDataContractModes: true, rejectNamespacePrefixes: false, out bool hasDataContractDateTimeOffsetConverter, out bool hasDataContractEnumConverter, out bool hasCustomConverters))
            return false;

        // Fast-cache short-circuit for already-warmed concrete reference types under simple options:
        // avoids Nullable.GetUnderlyingType, IsInstanceOfType, GetCollection, FindConverter, and GetTypeInfoCore lookups.
        if (rootInfo is null &&
            !type.IsValueType &&
            value.GetType() == type &&
            (options.FastPathFlags & XmlFastPathOptionFlags.SimpleFastWriteCacheEligible) != 0 &&
            options.TryGetCachedTypeInfo(type, out XmlTypeInfo? cachedInfo) &&
            Volatile.Read(ref cachedInfo.FastWritePlan) is FastWritePlan cachedPlan &&
            cachedInfo.Converter is null &&
            cachedInfo.PolymorphicBase is null &&
            !cachedInfo.IsUnion &&
            cachedInfo.SerializeHandler is null &&
            !cachedInfo.HasCallbacks &&
            !cachedInfo.HasOverflowMembers &&
            !cachedInfo.HasMixedContent &&
            !cachedPlan.HasDeclinableCollisionRisk &&
            IsCompatibleCachedWritePlan(cachedPlan, options, hasDataContractEnumConverter, hasDataContractDateTimeOffsetConverter))
        {
            bool allowNestedFast = ReflectionFastCommon.AllowsNestedFastResolution(rootInfo: null, options, allowDataContractResolver: true);
            if (!(cachedPlan.HasDictionaries && options.DictionaryKeyPolicy is not null &&
                  cachedPlan.HasQNameAttributes && cachedPlan.HasNonEmptyChildElementNamespaces) &&
                ReflectionFastCommon.CanUseFastWritePlan(cachedPlan, options, allowNestedFast, hasDataContractDateTimeOffsetConverter, hasDataContractEnumConverter))
            {
                plan = cachedPlan;
                return true;
            }
        }

        Type? nullableUnderlying = type.IsValueType ? Nullable.GetUnderlyingType(type) : null;
        Type actualType = nullableUnderlying ?? type;
        if (nullableUnderlying is not null)
        {
            if (rootInfo is not null || !ReflectionFastCommon.IsSupportedStructTypeCached(actualType))
                return false;
            if (!ReflectionFastCommon.TryHasNoRootConverter(type, options, converterLookupInfo: null))
                return false;
        }

        if ((value.GetType() != actualType && !actualType.IsInstanceOfType(value)) ||
            !ReflectionFastCommon.IsEligibleFastObjectOrPolymorphicType(actualType, options))
            return false;

        return TryGetEligiblePlanCore(actualType, value, options, rootInfo, hasDataContractDateTimeOffsetConverter, hasDataContractEnumConverter, hasCustomConverters, out plan);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static bool TryGetEligiblePlanCore(
        Type type,
        object? value,
        XmlSerializerOptions options,
        XmlTypeInfo? rootInfo,
        bool hasDataContractDateTimeOffsetConverter,
        bool hasDataContractEnumConverter,
        bool hasCustomConverters,
        out FastWritePlan? plan)
    {
        plan = null;
        // Check explicit rootInfo metadata flags BEFORE any converter queries, and check
        // opaque root converters BEFORE triggering GetTypeInfoCore reflection/resolver discovery.
        XmlTypeInfo info;
        if (rootInfo is not null && rootInfo.Type == type)
        {
            if (!ReflectionFastCommon.IsEligibleFastTypeInfoCore(rootInfo, checkSerializeHandler: true, checkCallbacks: true, allowPolymorphic: true, allowUnion: true))
                return false;
            if (rootInfo.PolymorphicBase is null && !ReflectionFastCommon.TryHasNoRootConverter(type, options, rootInfo))
                return false;
            info = rootInfo;
        }
        else if (rootInfo is not null)
        {
            return false;
        }
        else
        {
            if (!ReflectionFastCommon.TryHasNoRootConverter(type, options, converterLookupInfo: null))
                return false;
            if (type.IsAbstract || type.IsInterface)
            {
                try { info = options.GetTypeInfoCore(type); }
                catch { return false; }
            }
            else
            {
                try { info = options.GetTypeInfoCore(type); }
                catch (NotSupportedException) when (type.IsClass || type.IsValueType)
                {
                    return false;
                }
            }
            if (!ReflectionFastCommon.IsEligibleFastTypeInfoCore(info, checkSerializeHandler: true, checkCallbacks: true, allowPolymorphic: true, allowUnion: true))
                return false;
        }

        bool isPolymorphicRoot = info.PolymorphicBase is not null;
        bool isUnionRoot = info.IsUnion;
        if (value is not null)
        {
            Type runtimeType = value.GetType();
            if (isUnionRoot)
            {
                if (!type.IsInstanceOfType(value))
                    return false;
            }
            else if (!isPolymorphicRoot)
            {
                if (runtimeType != type)
                    return false;
            }
            else
            {
                if (runtimeType != type && !ReflectionFastCommon.HasRegisteredDerivedType(info, runtimeType))
                    return false;
                if (runtimeType == type && (type.IsAbstract || type.IsInterface))
                    return false;
            }
        }
        else if (!isPolymorphicRoot && !isUnionRoot && (type.IsAbstract || type.IsInterface))
        {
            return false;
        }

        bool allowNested = ReflectionFastCommon.AllowsNestedFastResolution(rootInfo, options, allowDataContractResolver: true);
        bool strictOptionsScoped = hasCustomConverters ||
            options.UseCollectionPropertyNameAsItemName ||
            options.InferClosedTypePolymorphism ||
            options.UnionClassifiers.Count > 0 ||
            isPolymorphicRoot ||
            isUnionRoot;
        bool useOptionsScopedCache = strictOptionsScoped || options.UsesNestedDiscriminator;
        if (options.HasNamespacePrefixes)
        {
            if (options.FrozenNamespaces is not { Count: > 0 } frozenNs)
                return false;
            bool allowOptionsCache = rootInfo is null ||
                (options.TryGetCachedTypeInfo(type, out XmlTypeInfo? cachedInfo) && ReferenceEquals(cachedInfo, info));
            plan = GetOrBuildPrefixedPlan(info, options, frozenNs, allowNested, allowOptionsCache, hasDataContractEnumConverter, hasDataContractDateTimeOffsetConverter, useOptionsScopedCache);
        }
        else if (useOptionsScopedCache)
        {
            bool allowOptionsCache = options.IsReadOnly &&
                (rootInfo is null ||
                 (options.TryGetCachedTypeInfo(type, out XmlTypeInfo? cachedInfo) && ReferenceEquals(cachedInfo, info)));
            plan = GetOrBuildOptionsScopedPlan(info, options, allowNested, allowOptionsCache, hasDataContractEnumConverter, hasDataContractDateTimeOffsetConverter, publishNonPolymorphicToInfo: !strictOptionsScoped);
        }
        else
        {
            plan = GetOrBuildPlan(info, options, allowNested, session: null, hasDataContractEnumConverter, hasDataContractDateTimeOffsetConverter);
        }
        if (plan is null || plan.HasDeclinableCollisionRisk) return false;
        if (plan.HasDictionaries && options.DictionaryKeyPolicy is not null &&
            plan.HasQNameAttributes && plan.HasNonEmptyChildElementNamespaces)
            return false;
        return ReflectionFastCommon.CanUseFastWritePlan(plan, options, allowNested, hasDataContractDateTimeOffsetConverter, hasDataContractEnumConverter);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastWritePlan? GetOrBuildOptionsScopedPlan(
        XmlTypeInfo info, XmlSerializerOptions options, bool allowNested, bool allowOptionsCache, bool useDataContractEnums, bool useDataContractDateTimeOffset,
        bool publishNonPolymorphicToInfo = false)
    {
        if (!allowOptionsCache)
            return BuildPlanEntry(info, options, allowNested, prefixes: null, bodyDefaultNs: info.RootName.Namespace, isDocumentRoot: true, useDataContractEnums, useDataContractDateTimeOffset, optionsScoped: true);

        ConcurrentDictionary<XmlTypeInfo, object> cache = s_optionsScopedWritePlans.GetOrCreateValue(options);
        if (cache.TryGetValue(info, out object? cached))
        {
            if (cached is FastWritePlan existing)
            {
                if (existing.HasRequiredAttributes && options.TypeInfoResolver is not (null or ReflectionXmlTypeInfoResolver))
                    return null;
                return existing;
            }
            return null;
        }

        FastWritePlan? built = BuildPlanEntry(info, options, allowNested, prefixes: null, bodyDefaultNs: info.RootName.Namespace, isDocumentRoot: true, useDataContractEnums, useDataContractDateTimeOffset, optionsScoped: true);
        if (built is not null)
        {
            if (publishNonPolymorphicToInfo && !built.HasPolymorphismInGraph && !built.HasUnionInGraph)
            {
                if (Interlocked.CompareExchange(ref info.FastWritePlan, built, null) is FastWritePlan infoWinner &&
                    IsCompatibleCachedWritePlan(infoWinner, options, useDataContractEnums, useDataContractDateTimeOffset))
                {
                    built = infoWinner;
                }
            }
            if (!cache.TryAdd(info, built) && cache.TryGetValue(info, out object? winner))
                return winner as FastWritePlan;
        }
        else if (allowNested)
        {
            cache.TryAdd(info, s_ineligibleSentinel);
        }
        return built;
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastWritePlan? GetOrBuildPrefixedPlan(
        XmlTypeInfo info, XmlSerializerOptions options, XmlSerializerNamespaces frozenNs, bool allowNested, bool allowOptionsCache, bool useDataContractEnums, bool useDataContractDateTimeOffset, bool optionsScoped)
    {
        if (!allowOptionsCache)
        {
            PrefixBindingTable? ephemeralPrefixes = PrefixBindingTable.TryCreate(frozenNs, info.RootName.Namespace);
            if (ephemeralPrefixes is null) return null;
            return BuildPlanEntry(info, options, allowNested, ephemeralPrefixes, ephemeralPrefixes.RootDefaultNamespace, isDocumentRoot: true, useDataContractEnums, useDataContractDateTimeOffset, optionsScoped);
        }

        var cache = Volatile.Read(ref options.PrefixedFastWritePlans);
        if (cache is null)
        {
            var created = new System.Collections.Concurrent.ConcurrentDictionary<XmlTypeInfo, object>(ReferenceEqualityComparer.Instance);
            cache = Interlocked.CompareExchange(ref options.PrefixedFastWritePlans, created, null) ?? created;
        }
        if (cache.TryGetValue(info, out object? cached))
        {
            if (cached is FastWritePlan existing)
            {
                if (existing.HasRequiredAttributes && options.TypeInfoResolver is not (null or ReflectionXmlTypeInfoResolver))
                    return null;
                return existing;
            }
            return null;
        }

        PrefixBindingTable? prefixes = PrefixBindingTable.TryCreate(frozenNs, info.RootName.Namespace);
        FastWritePlan? built = prefixes is null
            ? null
            : BuildPlanEntry(info, options, allowNested, prefixes, prefixes.RootDefaultNamespace, isDocumentRoot: true, useDataContractEnums, useDataContractDateTimeOffset, optionsScoped);
        if (built is not null)
        {
            if (!cache.TryAdd(info, built) && cache.TryGetValue(info, out object? winner))
                return winner as FastWritePlan;
        }
        else if (allowNested)
        {
            cache.TryAdd(info, s_ineligibleSentinel);
        }
        return built;
    }

    private static bool IsCompatibleCachedWritePlan(
        FastWritePlan existing,
        XmlSerializerOptions options,
        bool useDataContractEnums,
        bool useDataContractDateTimeOffset)
    {
        if (existing.ContextOwner is { } owner)
        {
            if (options.TypeInfoResolver is not XmlSerializerContext currentCtx ||
                !owner.TryGetTarget(out var sourceCtx) ||
                !ReferenceEquals(sourceCtx, currentCtx))
            {
                return false;
            }
        }
        else if (existing.HasNestedChildren && options.TypeInfoResolver is XmlSerializerContext)
        {
            return false;
        }
        if (existing.HasRequiredAttributes && options.TypeInfoResolver is not (null or ReflectionXmlTypeInfoResolver))
            return false;
        if ((existing.HasEnums && existing.UseDataContractEnums != useDataContractEnums) ||
            (existing.HasDateTimeOffset && existing.UseDataContractDateTimeOffset != useDataContractDateTimeOffset))
            return false;
        return true;
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastWritePlan? GetOrBuildPlan(
        XmlTypeInfo info, XmlSerializerOptions options, bool allowNested, PlanWriteBuildSession? session,
        bool useDataContractEnums = false, bool useDataContractDateTimeOffset = false, bool isDocumentRoot = true)
    {
        if (info.PolymorphicBase is not null && !isDocumentRoot && !options.UsesNestedDiscriminator)
        {
            info = info.PolymorphicBase;
            if (info.Type.IsAbstract || info.Type.IsInterface)
                return null;
        }

        object? cached = Volatile.Read(ref info.FastWritePlan);
        if (cached is FastWritePlan existing)
        {
            // Two contexts can share the same root definition and map its children
            // differently. Never inherit another context's nested member rules.
            if (existing.ContextOwner is { } owner)
            {
                if (options.TypeInfoResolver is not XmlSerializerContext currentCtx ||
                    !owner.TryGetTarget(out var sourceCtx) ||
                    !ReferenceEquals(sourceCtx, currentCtx))
                {
                    return null;
                }
            }
            else if (existing.HasNestedChildren && options.TypeInfoResolver is XmlSerializerContext) return null;
            if (existing.HasRequiredAttributes && options.TypeInfoResolver is not (null or ReflectionXmlTypeInfoResolver))
                return null;
            if ((existing.HasEnums && existing.UseDataContractEnums != useDataContractEnums) ||
                (existing.HasDateTimeOffset && existing.UseDataContractDateTimeOffset != useDataContractDateTimeOffset))
                return BuildPlanEntry(info, options, allowNested, prefixes: null, bodyDefaultNs: info.RootName.Namespace, isDocumentRoot, useDataContractEnums, useDataContractDateTimeOffset, optionsScoped: false);
            return existing;
        }
        if (ReferenceEquals(cached, s_ineligibleSentinel)) return null;

        FastWritePlan? built = session is not null
            ? BuildPlan(info, options, allowNested, session, bodyDefaultNs: info.RootName.Namespace, isDocumentRoot, xsiPrebound: false)
            : BuildPlanEntry(info, options, allowNested, prefixes: null, bodyDefaultNs: info.RootName.Namespace, isDocumentRoot, useDataContractEnums, useDataContractDateTimeOffset, optionsScoped: false);
        // Only cache negative results when not mid-cycle detection and not restricted by operation-local rootInfo.
        if (built is not null)
        {
            if ((session is null || !session.HasCycles) && !built.HasUnionInGraph)
            {
                object? prior = Interlocked.CompareExchange(ref info.FastWritePlan, built, null);
                if (prior is FastWritePlan winner &&
                    IsCompatibleCachedWritePlan(winner, options, useDataContractEnums, useDataContractDateTimeOffset))
                {
                    return winner;
                }
            }
        }
        else if (session is null && allowNested)
        {
            Interlocked.CompareExchange(ref info.FastWritePlan, s_ineligibleSentinel, null);
        }
        return built;
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastWritePlan? BuildPlanEntry(
        XmlTypeInfo info,
        XmlSerializerOptions options,
        bool allowNested,
        PrefixBindingTable? prefixes,
        string bodyDefaultNs,
        bool isDocumentRoot,
        bool useDataContractEnums,
        bool useDataContractDateTimeOffset,
        bool optionsScoped)
    {
        var session = new PlanWriteBuildSession(prefixes, useDataContractEnums, useDataContractDateTimeOffset, optionsScoped);
        bool xsiPrebound = prefixes is not null && prefixes.XsiPrebound;
        FastWritePlan? root = BuildPlan(info, options, allowNested, session, bodyDefaultNs, isDocumentRoot, xsiPrebound);
        if (root is not null)
        {
            if (session.HasCycles)
            {
                session.PropagateCycles();
                if (!root.AllAutoProperties && root.HasQNameAttributes && root.HasNonEmptyChildElementNamespaces)
                    return null;
            }
            if (root.HasPolymorphismInGraph || root.HasUnionInGraph || root.HasQNameAttributes)
                root.HasDeclinableCollisionRisk = HasPolymorphicDeclinableCollisionRisk(root);
        }
        return root;
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastWritePlan? BuildPlan(
        XmlTypeInfo info, XmlSerializerOptions options, bool allowNested, PlanWriteBuildSession session,
        string bodyDefaultNs, bool isDocumentRoot, bool xsiPrebound)
    {
        if (info.IsUnion)
            return BuildUnionWritePlan(info, options, allowNested, session, bodyDefaultNs, isDocumentRoot, xsiPrebound);
        if (info.PolymorphicBase is not null)
        {
            if (isDocumentRoot || options.UsesNestedDiscriminator)
                return BuildPolymorphicWritePlan(info, options, allowNested, session, bodyDefaultNs, isDocumentRoot, xsiPrebound);
            info = info.PolymorphicBase;
            if (info.Type.IsAbstract || info.Type.IsInterface)
                return null;
        }
        return BuildConcretePlanCore(info, options, allowNested, session, bodyDefaultNs, isDocumentRoot, xsiPrebound, registerInSession: true);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastWritePlan? BuildConcretePlanCore(
        XmlTypeInfo info, XmlSerializerOptions options, bool allowNested, PlanWriteBuildSession session,
        string bodyDefaultNs, bool isRoot, bool xsiPrebound, bool registerInSession)
    {
        PrefixBindingTable? prefixes = session.Prefixes;
        bool useDataContractEnums = session.UseDataContractEnums;
        bool useDataContractDateTimeOffset = session.UseDataContractDateTimeOffset;
        bool optionsScoped = session.OptionsScoped;
        Type type = info.Type;
        var memoKey = (type, bodyDefaultNs, xsiPrebound);

        if (registerInSession)
        {
            if (session.InProgress.TryGetValue(memoKey, out FastWritePlan? active))
            {
                if (active is not null)
                {
                    session.HasCycles = true;
                    active.IsCyclicGraph = true;
                    return active;
                }
                return null;
            }
            if (!isRoot && session.Completed.TryGetValue(memoKey, out FastWritePlan? memoized))
                return memoized;
        }

        if (!ReflectionFastCommon.IsEligibleFastObjectType(type, options) ||
            !ReflectionFastCommon.IsEligibleFastTypeInfo(info, type, options, info, checkCallbacks: true, skipRootConverterLookup: isRoot))
            return null;

        string rootName = info.RootName.Name;
        string rootNs = info.RootName.Namespace;
        if (!ReflectionFastCommon.IsSafeName(rootName, out bool valid4e) || !ReflectionFastCommon.IsSafeNamespace(rootNs))
            return null;
        if (prefixes is not null)
            valid4e &= prefixes.ValidForFourthEdition;

        bool effectiveXsiPrebound = xsiPrebound || (prefixes is not null && prefixes.XsiPrebound);
        var placeholder = new FastWritePlan(
            type, rootName, rootNs, bodyDefaultNs, valid4e, requiredMaxDepth: 1,
            hasNamespaces: rootNs.Length != 0 || prefixes is not null,
            hasNestedChildren: false, hasCollections: false, hasDictionaries: false, hasTextProp: false,
            allAutoProperties: true, hasRequiredAttributes: false, hasExplicitNeverIgnoreCondition: false,
            hasDateTimeOffset: false, useDataContractDateTimeOffset: useDataContractDateTimeOffset,
            hasEnums: false, useDataContractEnums: useDataContractEnums, hasIsReference: info.IsReference,
            hasImmutableArray: false, hasNonNullableStructProperty: false, hasLeafConverters: false,
            hasDefaultValues: false, hasQNameAttributes: false, hasNonEmptyChildElementNamespaces: false,
            options, textProp: null, attributes: [], elements: [], stringElements: [], literals: [], childPlans: [],
            rootPrefixes: isRoot ? prefixes : null, activeRootPrefixes: prefixes,
            xsiPrebound: effectiveXsiPrebound);

        bool registeredPlaceholder = false;
        if (registerInSession)
        {
            if (!session.InProgress.TryAdd(memoKey, placeholder))
                return null;
            registeredPlaceholder = true;
        }
        try
        {
            bool usePropNameAsItem = options.UseCollectionPropertyNameAsItemName;
            bool hasNamespaces = rootNs.Length != 0 || prefixes is not null;
            bool hasNestedChildren = false;
            bool hasCollections = false;
            bool hasDictionaries = false;
            bool hasTextProp = false;
            bool allAutoProps = true;
            bool ownAllAutoProps = true;
            bool hasRequiredAttributes = false;
            bool ownHasRequiredAttributes = false;
            bool hasExplicitNeverIgnoreCondition = false;
            bool hasDateTimeOffset = false;
            bool hasEnums = false;
            bool hasIsReference = info.IsReference;
            bool hasImmutableArray = false;
            bool hasNonNullableStructProp = false;
            bool hasLeafConverters = false;
            bool hasDefaultValues = false;
            bool hasQNameAttributes = false;
            bool hasNonEmptyChildElementNamespaces = false;
            bool hasPolymorphismInGraph = false;
            bool hasUnionInGraph = false;
            bool hasChoiceOrArrayItemRules = false;
            bool isCyclicGraph = false;
            bool hasDiscriminatorCiCollision = false;
            int requiredMaxDepth = 1;
            FastWriteAttr? textProp = null;
            var attrs = new List<FastWriteAttr>();
            var elems = new List<FastWriteProp>();
            var stringElems = new List<FastWriteProp>();
            var literals = new List<byte[]>();
            var childPlans = new List<FastWritePlan?>();

            XmlPropertyInfo[] props = info.PropertyArray;
            for (int i = 0; i < props.Length; i++)
            {
                XmlPropertyInfo p = props[i];
                if (p.ShouldSerialize is not null) return null;
                if (p.HasDefaultValue || p.DefaultValueTest is not null)
                    hasDefaultValues = true;

                if (p.IsRequired)
                {
                    if (p.Kind is XmlMemberKind.Attribute or XmlMemberKind.Text)
                    {
                        if ((p.ClrProperty is null && p.ClrField is null) || options.TypeInfoResolver is not (null or ReflectionXmlTypeInfoResolver))
                            return null;
                        hasRequiredAttributes = true;
                        ownHasRequiredAttributes = true;
                    }
                    else if (p.Kind == XmlMemberKind.Element && (!p.IsUnwrappedCollection || p.ChoiceInfo is not null))
                    {
                        hasExplicitNeverIgnoreCondition = true;
                    }
                    else
                    {
                        return null;
                    }
                }
                else if (p.IgnoreCondition is XmlIgnoreCondition.Never or XmlIgnoreCondition.WhenReading)
                {
                    hasExplicitNeverIgnoreCondition = true;
                }
                else if (p.IgnoreCondition is not (null or XmlIgnoreCondition.WhenWriting or XmlIgnoreCondition.WhenWritingNull or XmlIgnoreCondition.WhenWritingDefault))
                {
                    return null;
                }

                FastMemberIgnoreMode ignoreMode = ResolveMemberIgnoreMode(p);

                PropertyInfo? autoProp = null;
                FieldInfo? clrField = null;
                if (RuntimeFeature.IsDynamicCodeSupported)
                    ResolvePureMemberGetter(type, p, out autoProp, out clrField);
                if (autoProp is null && clrField is null)
                {
                    allAutoProps = false;
                    ownAllAutoProps = false;
                }

                if (p.Kind == XmlMemberKind.Attribute)
                {
                    if (p.NamespaceUri.Length != 0) return null;
                    if (!ReflectionFastCommon.IsSafeName(p.Name, out bool attr4e)) return null;
                    valid4e &= attr4e;
                    // XmlConverters (including DataContractEnumConverterFactory) apply only to XML elements;
                    // attributes and [XmlText] always use the standard Scalar codec.
                    FastScalarKind sk = ReflectionFastCommon.GetScalarKind(p.ActualType, useDataContractEnums: false, useDataContractDateTimeOffset: false);
                    if (sk == FastScalarKind.None) return null;
                    if (ReflectionFastCommon.IsQualifiedNameScalar(sk)) hasQNameAttributes = true;
                    bool canUseDirectAttr = !p.IsRequired && !p.HasDefaultValue && p.DefaultValueTest is null && RuntimeFeature.IsDynamicCodeSupported;
                    attrs.Add(new FastWriteAttr(p.Get, autoProp, clrField, p.ActualType, p.PropertyType, sk, p.IsNullableValueType, p.Name, p.IsRequired, ignoreMode,
                        isGetNullable: p.IsGetNullable, hasDefaultValue: p.HasDefaultValue, defaultValue: p.DefaultValue, defaultValueTest: p.DefaultValueTest)
                    {
                        WriteDirect = canUseDirectAttr
                            ? TryCreateAttributeWriter(type, autoProp, clrField, p.PropertyType, p.ActualType, p.IsNullableValueType, ignoreMode)
                            : null
                    });
                    continue;
                }

                if (p.Kind == XmlMemberKind.Text)
                {
                    if (textProp is not null || p.NamespaceUri.Length != 0) return null;
                    FastScalarKind sk = ReflectionFastCommon.GetScalarKind(p.ActualType, useDataContractEnums: false, useDataContractDateTimeOffset: false);
                    if (sk == FastScalarKind.None) return null;
                    hasTextProp = true;
                    FastMemberIgnoreMode textIgnoreMode = !p.IsRequired && p.IgnoreCondition == XmlIgnoreCondition.WhenWriting
                        ? FastMemberIgnoreMode.AlwaysOmit
                        : FastMemberIgnoreMode.NeverIgnore;
                    textProp = new FastWriteAttr(p.Get, autoProp, clrField, p.ActualType, p.PropertyType, sk, p.IsNullableValueType, p.Name, p.IsRequired, textIgnoreMode,
                        isGetNullable: p.IsGetNullable, hasDefaultValue: p.HasDefaultValue, defaultValue: p.DefaultValue, defaultValueTest: p.DefaultValueTest)
                    {
                        WriteTextDirect = RuntimeFeature.IsDynamicCodeSupported
                            ? TryCreateTextWriter(type, autoProp, clrField, p.PropertyType, p.ActualType, p.IsNullableValueType, p.Name, p.IsRequired, textIgnoreMode)
                            : null
                    };
                    continue;
                }

                if (p.Kind != XmlMemberKind.Element) return null;

                if (p.ChoiceInfo is { } choiceInfo)
                {
                    int choiceLitBase = literals.Count;
                    FastWriteProp? choiceProp = TryBuildChoiceWriteProp(
                        p, choiceInfo, autoProp, clrField, bodyDefaultNs, choiceLitBase, effectiveXsiPrebound, ignoreMode,
                        options, allowNested, session,
                        ref valid4e, ref hasNamespaces, ref hasNestedChildren, ref hasCollections, ref hasDictionaries,
                        ref hasTextProp, ref allAutoProps, ref hasRequiredAttributes, ref hasExplicitNeverIgnoreCondition,
                        ref hasDateTimeOffset, ref hasEnums, ref hasIsReference, ref hasImmutableArray, ref hasNonNullableStructProp,
                        ref hasLeafConverters, ref hasDefaultValues, ref hasQNameAttributes, ref hasNonEmptyChildElementNamespaces,
                        ref hasPolymorphismInGraph, ref hasUnionInGraph, ref isCyclicGraph, ref hasDiscriminatorCiCollision, ref requiredMaxDepth);
                    if (choiceProp is null) return null;
                    hasChoiceOrArrayItemRules = true;
                    AddPropLiterals(literals, choiceProp, bodyDefaultNs);
                    childPlans.Add(null);
                    elems.Add(choiceProp);
                    continue;
                }

                if (!ReflectionFastCommon.IsSafeName(p.Name, out bool elem4e) || !ReflectionFastCommon.IsSafeNamespace(p.NamespaceUri)) return null;
                valid4e &= elem4e;
                if (p.NamespaceUri.Length != 0)
                {
                    hasNamespaces = true;
                    hasNonEmptyChildElementNamespaces = true;
                }

                string propPrefix = prefixes?.ResolveElementPrefix(p.NamespaceUri, bodyDefaultNs) ?? string.Empty;
                string propChildDefaultNs = propPrefix.Length != 0 ? bodyDefaultNs : p.NamespaceUri;

                int litBase = literals.Count;

                if (p.CollectionItemRules is { } itemRules)
                {
                    if (ignoreMode != FastMemberIgnoreMode.AlwaysOmit && p.Converter is not null)
                        return null;
                    if (ignoreMode != FastMemberIgnoreMode.AlwaysOmit &&
                        (!ReflectionFastCommon.TryFindNonFastElementConverter(p.PropertyType, options, out bool hasColConv, allowNested) || hasColConv))
                        return null;
                    FastWriteProp? ruledProp = TryBuildArrayItemRulesWriteProp(
                        p, itemRules, autoProp, clrField, propPrefix, propChildDefaultNs, litBase, effectiveXsiPrebound, ignoreMode,
                        options, allowNested, session,
                        ref valid4e, ref hasNamespaces, ref hasNestedChildren, ref hasCollections, ref hasDictionaries,
                        ref hasTextProp, ref allAutoProps, ref hasRequiredAttributes, ref hasExplicitNeverIgnoreCondition,
                        ref hasDateTimeOffset, ref hasEnums, ref hasIsReference, ref hasImmutableArray, ref hasNonNullableStructProp,
                        ref hasLeafConverters, ref hasDefaultValues, ref hasQNameAttributes, ref hasNonEmptyChildElementNamespaces,
                        ref hasPolymorphismInGraph, ref hasUnionInGraph, ref isCyclicGraph, ref hasDiscriminatorCiCollision, ref requiredMaxDepth);
                    if (ruledProp is null) return null;
                    hasChoiceOrArrayItemRules = true;
                    AddPropLiterals(literals, ruledProp, bodyDefaultNs);
                    childPlans.Add(null);
                    elems.Add(ruledProp);
                    continue;
                }

                // Leaf converter delegation: member [XmlConverter], options.Converters, or type-level [XmlConverter].
                // Never probe converters for AlwaysOmit (WhenWriting) members.
                if (ignoreMode != FastMemberIgnoreMode.AlwaysOmit)
                {
                    if (!allowNested && p.ActualType == type && p.Converter is null)
                        return null;
                    if (!ReflectionFastCommon.TryFindLeafConverter(p, options, allowNested, out XmlConverter? leafConverter))
                        return null;
                    if (leafConverter is not null)
                    {
                        if (p.IsUnwrappedCollection || !ReflectionFastCommon.IsEligibleLeafConverter(leafConverter, allowElementNode: true))
                            return null;
                        hasLeafConverters = true;
                        if (requiredMaxDepth < 2) requiredMaxDepth = 2;
                        var fp = new FastWriteProp(FastPropKind.LeafConverter, FastScalarKind.None, p.IsNullableValueType,
                            p.Get, autoProp, clrField, p.ActualType, p.PropertyType, p.Name, p.NamespaceUri, null, "Item", "", litBase,
                            isUnwrapped: false, propPrefix: propPrefix, itemPrefix: "", xsiPrebound: effectiveXsiPrebound, ignoreMode: ignoreMode,
                            isRequired: p.IsRequired, isGetNullable: p.IsGetNullable,
                            hasDefaultValue: p.HasDefaultValue, defaultValue: p.DefaultValue, defaultValueTest: p.DefaultValueTest,
                            leafConverter: leafConverter);
                        AddPropLiterals(literals, fp, bodyDefaultNs);
                        childPlans.Add(null);
                        elems.Add(fp);
                        continue;
                    }
                }

                FastScalarKind scalarKind = ReflectionFastCommon.GetScalarKind(p.ActualType, useDataContractEnums, useDataContractDateTimeOffset);
                if (scalarKind != FastScalarKind.None)
                {
                    if (p.IsUnwrappedCollection) return null;
                    if (scalarKind == FastScalarKind.DataContractDateTimeOffset)
                    {
                        if (prefixes is not null && prefixes.ResolveElementPrefix(DataContractFastHelper.SystemDataContractNamespace, propChildDefaultNs).Length != 0)
                            return null;
                        hasDateTimeOffset = true;
                        hasNamespaces = true;
                        hasNonEmptyChildElementNamespaces = true;
                        if (requiredMaxDepth < 3) requiredMaxDepth = 3;
                    }
                    else
                    {
                        if (scalarKind == FastScalarKind.DateTimeOffset) hasDateTimeOffset = true;
                        if (requiredMaxDepth < 2) requiredMaxDepth = 2;
                    }
                    if (scalarKind is FastScalarKind.Enum or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum) hasEnums = true;
                    var fp = new FastWriteProp(FastPropKind.ScalarElement, scalarKind, p.IsNullableValueType,
                        p.Get, autoProp, clrField, p.ActualType, p.PropertyType, p.Name, p.NamespaceUri, null, "Item", "", litBase,
                        isUnwrapped: false, propPrefix: propPrefix, itemPrefix: "", xsiPrebound: effectiveXsiPrebound, ignoreMode: ignoreMode,
                        isRequired: p.IsRequired, isGetNullable: p.IsGetNullable,
                        hasDefaultValue: p.HasDefaultValue, defaultValue: p.DefaultValue, defaultValueTest: p.DefaultValueTest);
                    AddPropLiterals(literals, fp, bodyDefaultNs);
                    childPlans.Add(null);
                    elems.Add(fp);
                    if (ignoreMode != FastMemberIgnoreMode.AlwaysOmit && ReflectionFastCommon.IsVariableLengthScalar(scalarKind))
                        stringElems.Add(fp);
                    continue;
                }

                Type propType = p.PropertyType;
                // Context-dependent scalars outside FastScalarKind (custom-converter enums)
                // must never be misclassified as arrays or nested POCO objects.
                if (Scalar.IsSupported(propType) || Scalar.IsSupported(p.ActualType))
                    return null;

                if (ReflectionFastCommon.TryClassifyCollectionType(propType, out FastCollectionKind colKind, out Type elemType))
                {
                    if (ignoreMode != FastMemberIgnoreMode.AlwaysOmit &&
                        (!ReflectionFastCommon.TryFindNonFastElementConverter(elemType, options, out bool hasElemConverter, allowNested) || hasElemConverter))
                        return null;
                    if (colKind == FastCollectionKind.ImmutableArray)
                    {
                        if (ignoreMode == FastMemberIgnoreMode.WhenWritingDefault)
                            return null;
                        hasImmutableArray = true;
                    }
                    bool isArrayKind = colKind == FastCollectionKind.Array;
                    bool isUnwrapped = p.IsUnwrappedCollection;
                    string itemName = isUnwrapped
                        ? p.Name
                        : p.CollectionItemName ?? (usePropNameAsItem ? p.Name : "Item");
                    string itemNs = isUnwrapped
                        ? p.NamespaceUri
                        : p.CollectionItemNamespace ?? (usePropNameAsItem ? p.NamespaceUri : "");
                    if (!ReflectionFastCommon.IsSafeName(itemName, out bool item4e) || !ReflectionFastCommon.IsSafeNamespace(itemNs)) return null;
                    valid4e &= item4e;
                    if (itemNs.Length != 0)
                    {
                        hasNamespaces = true;
                        hasNonEmptyChildElementNamespaces = true;
                    }
                    string itemParentDefaultNs = isUnwrapped ? bodyDefaultNs : propChildDefaultNs;
                    string itemPrefix = isUnwrapped ? propPrefix : (prefixes?.ResolveElementPrefix(itemNs, itemParentDefaultNs) ?? string.Empty);
                    string itemChildDefaultNs = itemPrefix.Length != 0 ? itemParentDefaultNs : itemNs;

                    Type actualItem = Nullable.GetUnderlyingType(elemType) ?? elemType;
                    bool nullableItem = Nullable.GetUnderlyingType(elemType) is not null;
                    FastScalarKind itemScalar = ReflectionFastCommon.GetScalarKind(actualItem, useDataContractEnums, useDataContractDateTimeOffset);
                    if (itemScalar != FastScalarKind.None)
                    {
                        int depthNeeded = isUnwrapped ? 2 : 3;
                        if (itemScalar == FastScalarKind.DataContractDateTimeOffset)
                        {
                            if (prefixes is not null && prefixes.ResolveElementPrefix(DataContractFastHelper.SystemDataContractNamespace, itemChildDefaultNs).Length != 0)
                                return null;
                            hasDateTimeOffset = true;
                            hasNamespaces = true;
                            hasNonEmptyChildElementNamespaces = true;
                            depthNeeded++;
                        }
                        else if (itemScalar == FastScalarKind.DateTimeOffset)
                        {
                            hasDateTimeOffset = true;
                        }
                        if (itemScalar is FastScalarKind.Enum or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum) hasEnums = true;
                        if (requiredMaxDepth < depthNeeded) requiredMaxDepth = depthNeeded;
                        hasCollections = true;
                        var fp = new FastWriteProp(
                            isArrayKind ? FastPropKind.ScalarArray : FastPropKind.ScalarList,
                            itemScalar, nullableItem,
                            p.Get, autoProp, clrField, propType, propType, p.Name, p.NamespaceUri, null, itemName, itemNs, litBase, isUnwrapped,
                            propPrefix, itemPrefix, effectiveXsiPrebound, ignoreMode, colKind, elemType,
                            isRequired: p.IsRequired, isGetNullable: p.IsGetNullable,
                            hasDefaultValue: p.HasDefaultValue, defaultValue: p.DefaultValue, defaultValueTest: p.DefaultValueTest,
                            isCollectionNullable: p.IsCollectionNullable);
                        AddPropLiterals(literals, fp, bodyDefaultNs);
                        childPlans.Add(null);
                        elems.Add(fp);
                        continue;
                    }
                    if (!allowNested || Scalar.IsSupported(elemType) || Scalar.IsSupported(actualItem)) return null;
                    if (ReflectionFastCommon.IsEligibleNestedObjectOrPolymorphicType(actualItem, options))
                    {
                        XmlTypeInfo? childInfo = ReflectionFastCommon.TryResolveChildTypeInfoNoSideEffects(actualItem, options);
                        if (childInfo is null) return null;
                        FastWritePlan? cp = (prefixes is not null || optionsScoped || effectiveXsiPrebound || session.PolymorphicDepth > 0 || session.UnionDepth > 0 || childInfo.IsUnion)
                            ? BuildPlan(childInfo, options, allowNested: true, session, itemChildDefaultNs, isDocumentRoot: false, effectiveXsiPrebound)
                            : GetOrBuildPlan(childInfo, options, allowNested: true, session, useDataContractEnums, useDataContractDateTimeOffset, isDocumentRoot: false);
                        if (cp is null) return null;
                        MergeChildWriteFlags(cp, (isUnwrapped ? 1 : 2) + cp.RequiredMaxDepth,
                            ref valid4e, ref hasNamespaces, ref hasNestedChildren, ref hasCollections, ref hasDictionaries,
                            ref hasTextProp, ref allAutoProps, ref hasRequiredAttributes, ref hasExplicitNeverIgnoreCondition,
                            ref hasDateTimeOffset, ref hasEnums, ref hasIsReference, ref hasImmutableArray, ref hasNonNullableStructProp,
                            ref hasLeafConverters, ref hasDefaultValues, ref hasQNameAttributes, ref hasNonEmptyChildElementNamespaces,
                            ref hasPolymorphismInGraph, ref hasUnionInGraph, ref isCyclicGraph, ref hasDiscriminatorCiCollision, ref requiredMaxDepth);
                        hasCollections = true;
                        var fp = new FastWriteProp(
                            isArrayKind ? FastPropKind.NestedArray : FastPropKind.NestedList,
                            FastScalarKind.None, nullableItem,
                            p.Get, autoProp, clrField, propType, propType, p.Name, p.NamespaceUri, cp, itemName, itemNs, litBase, isUnwrapped,
                            propPrefix, itemPrefix, effectiveXsiPrebound, ignoreMode, colKind, elemType,
                            isRequired: p.IsRequired, isGetNullable: p.IsGetNullable,
                            hasDefaultValue: p.HasDefaultValue, defaultValue: p.DefaultValue, defaultValueTest: p.DefaultValueTest,
                            isCollectionNullable: p.IsCollectionNullable);
                        AddPropLiterals(literals, fp, bodyDefaultNs);
                        childPlans.Add(cp);
                        elems.Add(fp);
                        continue;
                    }
                    return null;
                }

                if (p.IsUnwrappedCollection) return null;

                if (ReflectionFastCommon.TryClassifyDictionaryType(propType, out FastCollectionKind dictKind, out Type dictValType))
                {
                    FastWriteProp? dictProp = TryBuildDictionaryWriteProp(
                        propType, dictKind, dictValType, p.Get, autoProp, clrField,
                        p.Name, p.NamespaceUri, propPrefix, propChildDefaultNs, litBase, effectiveXsiPrebound, ignoreMode,
                        p.IsRequired, p.IsGetNullable, p.HasDefaultValue, p.DefaultValue, p.DefaultValueTest,
                        options, allowNested, session,
                        baseDepth: 2, nestingDepth: 0,
                        ref valid4e, ref hasNamespaces, ref hasNestedChildren, ref hasCollections, ref hasDictionaries,
                        ref hasTextProp, ref allAutoProps, ref hasRequiredAttributes, ref hasExplicitNeverIgnoreCondition,
                        ref hasDateTimeOffset, ref hasEnums, ref hasIsReference, ref hasImmutableArray, ref hasNonNullableStructProp, ref hasLeafConverters,
                        ref hasDefaultValues, ref hasQNameAttributes, ref hasNonEmptyChildElementNamespaces,
                        ref hasPolymorphismInGraph, ref hasUnionInGraph, ref isCyclicGraph, ref hasDiscriminatorCiCollision, ref requiredMaxDepth);
                    if (dictProp is null) return null;
                    if (!p.IsCollectionNullable) return null;
                    AddPropLiterals(literals, dictProp, bodyDefaultNs);
                    childPlans.Add(dictProp.ChildPlan);
                    elems.Add(dictProp);
                    continue;
                }

                if (!allowNested) return null;
                Type actualPropType = p.ActualType;
                bool nullableProp = p.IsNullableValueType;
                if (ReflectionFastCommon.IsEligibleNestedObjectOrPolymorphicType(actualPropType, options))
                {
                    if (actualPropType.IsValueType && !nullableProp && !p.HasDefaultValue && p.DefaultValueTest is null)
                    {
                        if (ignoreMode == FastMemberIgnoreMode.WhenWritingDefault)
                            return null;
                        if (ignoreMode == FastMemberIgnoreMode.InheritOptions)
                            hasNonNullableStructProp = true;
                    }
                    if (!p.IsCollectionNullable) return null;
                    XmlTypeInfo? childInfo = ReflectionFastCommon.TryResolveChildTypeInfoNoSideEffects(actualPropType, options);
                    if (childInfo is null) return null;
                    FastWritePlan? cp = (prefixes is not null || optionsScoped || effectiveXsiPrebound || session.PolymorphicDepth > 0 || session.UnionDepth > 0 || childInfo.IsUnion)
                        ? BuildPlan(childInfo, options, allowNested: true, session, propChildDefaultNs, isDocumentRoot: false, effectiveXsiPrebound)
                        : GetOrBuildPlan(childInfo, options, allowNested: true, session, useDataContractEnums, useDataContractDateTimeOffset, isDocumentRoot: false);
                    if (cp is null) return null;
                    MergeChildWriteFlags(cp, 1 + cp.RequiredMaxDepth,
                        ref valid4e, ref hasNamespaces, ref hasNestedChildren, ref hasCollections, ref hasDictionaries,
                        ref hasTextProp, ref allAutoProps, ref hasRequiredAttributes, ref hasExplicitNeverIgnoreCondition,
                        ref hasDateTimeOffset, ref hasEnums, ref hasIsReference, ref hasImmutableArray, ref hasNonNullableStructProp,
                        ref hasLeafConverters, ref hasDefaultValues, ref hasQNameAttributes, ref hasNonEmptyChildElementNamespaces,
                        ref hasPolymorphismInGraph, ref hasUnionInGraph, ref isCyclicGraph, ref hasDiscriminatorCiCollision, ref requiredMaxDepth);
                    var fp = new FastWriteProp(FastPropKind.NestedElement, FastScalarKind.None, nullableProp,
                        p.Get, autoProp, clrField, actualPropType, propType, p.Name, p.NamespaceUri, cp, "Item", "", litBase,
                        isUnwrapped: false, propPrefix: propPrefix, itemPrefix: "", xsiPrebound: effectiveXsiPrebound, ignoreMode: ignoreMode,
                        isRequired: p.IsRequired, isGetNullable: p.IsGetNullable,
                        hasDefaultValue: p.HasDefaultValue, defaultValue: p.DefaultValue, defaultValueTest: p.DefaultValueTest);
                    AddPropLiterals(literals, fp, bodyDefaultNs);
                    childPlans.Add(cp);
                    elems.Add(fp);
                    continue;
                }

                return null;
            }

            if (textProp is not null && elems.Count > 0) return null;
            // Custom getters can cancel or throw between attributes. Preserve the
            // general writer's ordering and cancellation checks for those graphs.
            if (ownHasRequiredAttributes && !ownAllAutoProps) return null;
            if (!allAutoProps && hasQNameAttributes && hasNonEmptyChildElementNamespaces) return null;

            placeholder.FinalizeConcretePlan(
                valid4e, requiredMaxDepth, hasNamespaces,
                hasNestedChildren, hasCollections, hasDictionaries, hasTextProp, allAutoProps, hasRequiredAttributes,
                hasExplicitNeverIgnoreCondition, hasDateTimeOffset, hasEnums, hasIsReference, hasImmutableArray, hasNonNullableStructProp,
                hasLeafConverters, hasDefaultValues, hasQNameAttributes, hasNonEmptyChildElementNamespaces,
                hasPolymorphismInGraph, isCyclicGraph, hasDiscriminatorCiCollision, hasUnionInGraph, hasChoiceOrArrayItemRules,
                options, textProp, [.. attrs], [.. elems],
                stringElems.Count == 0 ? [] : [.. stringElems], [.. literals], [.. childPlans]);
            if (registerInSession && !isRoot)
                session.Completed[memoKey] = placeholder;
            session.AllPlans.Add(placeholder);
            return placeholder;
        }
        finally
        {
            if (registeredPlaceholder)
                session.InProgress.Remove(memoKey);
        }
    }

    // An explicit non-generic enumerator can yield values outside its declared T.
    private static void ValidateListItem(Type itemType, object? value)
    {
        if (value is null)
        {
            if (itemType.IsValueType && Nullable.GetUnderlyingType(itemType) is null)
                ThrowHelper.ThrowInvalidOperationException($"Null cannot represent '{itemType}'.");
        }
        else if (!itemType.IsInstanceOfType(value))
        {
            ThrowHelper.ThrowValueNotAssignable(itemType, nameof(value));
        }
    }

    private static void AddPropLiterals(List<byte[]> literals, FastWriteProp fp, string bodyDefaultNs)
    {
        bool sameNs = fp.HasPrefix || string.Equals(fp.NamespaceUri, bodyDefaultNs, StringComparison.Ordinal);
        literals.Add(sameNs ? fp.OpenTag : fp.OpenWithNsTag);       // +0
        literals.Add(fp.CloseTag);                                  // +1
        literals.Add(sameNs ? fp.EmptyTag : fp.EmptyWithNsTag);     // +2
        literals.Add(sameNs ? fp.NilTag : fp.NilWithNsTag);         // +3
    }

    private static FastMemberIgnoreMode ResolveMemberIgnoreMode(XmlPropertyInfo p)
    {
        if (p.IsRequired)
            return FastMemberIgnoreMode.NeverIgnore;
        return p.IgnoreCondition switch
        {
            null => FastMemberIgnoreMode.InheritOptions,
            XmlIgnoreCondition.Never or XmlIgnoreCondition.WhenReading => FastMemberIgnoreMode.NeverIgnore,
            XmlIgnoreCondition.WhenWritingNull => FastMemberIgnoreMode.WhenWritingNull,
            XmlIgnoreCondition.WhenWritingDefault => FastMemberIgnoreMode.WhenWritingDefault,
            XmlIgnoreCondition.WhenWriting => FastMemberIgnoreMode.AlwaysOmit,
            _ => FastMemberIgnoreMode.InheritOptions,
        };
    }

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fast write handles AOT without method reflection.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fast write handles AOT without base-type method reflection.")]
    private static bool IsPureAutoPropertyGetterOnOwner(Type ownerType, MethodInfo getter)
    {
        if (!getter.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
            return false;
        if (!getter.IsVirtual || getter.IsFinal || (ownerType.IsSealed && getter.DeclaringType == ownerType))
            return true;

        // Guard against a derived class overriding a virtual auto-property with a custom getter.
        MethodInfo baseDef = getter.GetBaseDefinition();
        for (Type? cur = ownerType; cur is not null && cur != typeof(object); cur = cur.BaseType)
        {
            foreach (MethodInfo m in cur.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (m.GetBaseDefinition() == baseDef)
                    return m.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false);
            }
        }
        return false;
    }

    private static PropertyInfo? ResolveAutoProperty(Type ownerType, XmlPropertyInfo p)
    {
        ResolvePureMemberGetter(ownerType, p, out PropertyInfo? autoProp, out _);
        return autoProp;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fast write handles AOT without IL inspection.")]
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fast write handles AOT without property reflection.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fast write handles AOT without base-type property reflection.")]
    private static void ResolvePureMemberGetter(Type ownerType, XmlPropertyInfo p, out PropertyInfo? autoProp, out FieldInfo? clrField)
    {
        autoProp = null;
        clrField = null;

        if (p.ClrField is { IsStatic: false, IsLiteral: false } directField &&
            directField.DeclaringType is { } fieldDecl &&
            (fieldDecl == ownerType || (!fieldDecl.IsValueType && fieldDecl.IsAssignableFrom(ownerType))))
        {
            clrField = directField;
            return;
        }

        if (p.ClrProperty is { GetMethod: { } gm } directProp)
        {
            if (ownerType.IsValueType
                ? IsPureFieldReturningGetterOnOwner(ownerType, gm)
                : (IsPureAutoPropertyGetterOnOwner(ownerType, gm) || IsPureFieldReturningGetterOnOwner(ownerType, gm)))
            {
                autoProp = directProp;
            }
            return;
        }

        // For source-generated MetadataContext (no ClrProperty/ClrField), extract the exact target getter MethodInfo
        // or FieldInfo directly from the static delegate's IL (`static o => ((T)o).Member`) so hand-written
        // XmlSerializerContext custom lambdas and [XmlIgnore]/shadowed members can never be bypassed or misbound.
        if (p.Get.Target is not null && !IsStatelessCompilerLambdaTarget(p.Get.Target)) return;
        if (p.Get.Method.IsStatic != (p.Get.Target is null) || p.Get.GetInvocationList().Length != 1) return;
        if (!TryExtractDirectAutoGetterOrField(p.Get.Method, ownerType, p.PropertyType, out MethodInfo? calledGetter, out FieldInfo? extractedField))
            return;
        if (extractedField is not null)
        {
            clrField = extractedField;
            return;
        }
        if (calledGetter is null ||
            !(ownerType.IsValueType
                ? IsPureFieldReturningGetterOnOwner(ownerType, calledGetter)
                : IsPureAutoPropertyGetterOnOwner(ownerType, calledGetter)))
            return;
        for (Type? cur = ownerType; cur is not null && cur != typeof(object); cur = cur.BaseType)
        {
            foreach (PropertyInfo candidate in cur.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (candidate.GetMethod == calledGetter)
                {
                    autoProp = candidate;
                    return;
                }
            }
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported via ResolvePureMemberGetter.")]
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported via ResolvePureMemberGetter.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported via ResolvePureMemberGetter.")]
    private static bool IsPureFieldReturningGetterOnOwner(Type ownerType, MethodInfo getter)
    {
        if (getter.IsStatic || getter.IsAbstract || getter.GetParameters().Length != 0)
            return false;
        if (getter.IsVirtual && !getter.IsFinal && !(ownerType.IsSealed && getter.DeclaringType == ownerType))
            return false;
        byte[]? il = getter.GetMethodBody()?.GetILAsByteArray();
        if (il is null || il.Length < 7) return false;
        int i = 0;
        while (i < il.Length && il[i] == 0x00) i++; // nop
        if (i >= il.Length || il[i++] != 0x02) return false; // ldarg.0
        if (i + 5 > il.Length || il[i++] != 0x7B) return false; // ldfld
        int fieldToken = BitConverter.ToInt32(il, i); i += 4;
        while (i < il.Length && il[i] == 0x00) i++; // nop
        if (i + 1 != il.Length || il[i] != 0x2A) return false; // ret
        Type? decl = getter.DeclaringType;
        if (decl is null) return false;
        Type[] typeArgs = decl.IsGenericType ? decl.GetGenericArguments() : Type.EmptyTypes;
        FieldInfo? field;
        try { field = getter.Module.ResolveField(fieldToken, typeArgs, Type.EmptyTypes); }
        catch { return false; }
        return field is not null && !field.IsStatic && !field.IsLiteral &&
               field.FieldType == getter.ReturnType &&
               field.DeclaringType == decl;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported via ResolvePureMemberGetter.")]
    private static bool IsStatelessCompilerLambdaTarget(object target)
    {
        Type t = target.GetType();
        return t.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) &&
               t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Length == 0;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported via ResolvePureMemberGetter.")]
    private static bool TryExtractDirectAutoGetterOrField(
        MethodInfo delMethod,
        Type ownerType,
        Type propType,
        out MethodInfo? getter,
        out FieldInfo? field)
    {
        getter = null;
        field = null;
        byte[]? il = delMethod.GetMethodBody()?.GetILAsByteArray();
        if (il is null || il.Length < 11) return false;
        Module module = delMethod.Module;
        int i = 0;
        while (i < il.Length && il[i] == 0x00) i++; // nop
        // Static lambdas can be emitted as cached methods on the compiler's singleton.
        byte argument = !delMethod.IsStatic ? (byte)0x03 : (byte)0x02;
        if (i >= il.Length || il[i++] != argument) return false;
        if (i + 5 > il.Length || il[i++] != 0x74) return false; // castclass TDeclaring
        int castToken = BitConverter.ToInt32(il, i); i += 4;
        Type? receiverType;
        try { receiverType = module.ResolveType(castToken); }
        catch { return false; }
        if (receiverType is null || receiverType.IsValueType || !receiverType.IsAssignableFrom(ownerType))
            return false;

        if (i + 5 > il.Length) return false;
        byte loadOp = il[i++];
        int memberToken = BitConverter.ToInt32(il, i); i += 4;

        if (loadOp == 0x6F || loadOp == 0x28) // callvirt or call
        {
            MethodBase? target;
            try { target = module.ResolveMethod(memberToken); }
            catch { return false; }
            if (target is not MethodInfo m || m.IsStatic || m.GetParameters().Length != 0 ||
                m.ReturnType != propType || m.DeclaringType is null || !m.DeclaringType.IsAssignableFrom(ownerType))
            {
                return false;
            }
            if (i < il.Length && il[i] == 0x8C) // optional box (value type)
            {
                if (i + 5 > il.Length) return false;
                i += 5;
            }
            while (i < il.Length && il[i] == 0x00) i++; // nop
            if (i + 1 != il.Length || il[i] != 0x2A) return false; // ret
            getter = m;
            return true;
        }

        if (loadOp == 0x7B) // ldfld
        {
            FieldInfo? f;
            try { f = module.ResolveField(memberToken); }
            catch { return false; }
            if (f is null || f.IsStatic || f.IsLiteral || f.FieldType != propType ||
                f.DeclaringType is null || f.DeclaringType.IsValueType || !f.DeclaringType.IsAssignableFrom(ownerType))
            {
                return false;
            }
            if (i < il.Length && il[i] == 0x8C) // optional box (value type)
            {
                if (i + 5 > il.Length) return false;
                i += 5;
            }
            while (i < il.Length && il[i] == 0x00) i++; // nop
            if (i + 1 != il.Length || il[i] != 0x2A) return false; // ret
            field = f;
            return true;
        }

        return false;
    }

    private static readonly SearchValues<char> s_attrEscapeChars = SearchValues.Create("&\"<>");

    private static string EscapeAttr(string s)
    {
        int first = s.AsSpan().IndexOfAny(s_attrEscapeChars);
        if (first < 0)
            return s;

        ReadOnlySpan<char> src = s.AsSpan();
        int extra = 0;
        for (int i = first; i < src.Length; i++)
        {
            extra += src[i] switch
            {
                '&' => 4,
                '"' => 5,
                '<' or '>' => 3,
                _ => 0,
            };
        }

        return string.Create(src.Length + extra, (s, first), static (dst, state) =>
        {
            ReadOnlySpan<char> input = state.s.AsSpan();
            input[..state.first].CopyTo(dst);
            int w = state.first;
            for (int i = state.first; i < input.Length; i++)
            {
                switch (input[i])
                {
                    case '&': "&amp;".CopyTo(dst[w..]); w += 5; break;
                    case '"': "&quot;".CopyTo(dst[w..]); w += 6; break;
                    case '<': "&lt;".CopyTo(dst[w..]); w += 4; break;
                    case '>': "&gt;".CopyTo(dst[w..]); w += 4; break;
                    default: dst[w++] = input[i]; break;
                }
            }
        });
    }
}
