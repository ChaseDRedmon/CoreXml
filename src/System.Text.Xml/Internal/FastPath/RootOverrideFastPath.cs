using System.Collections;
using System.Collections.Concurrent;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml.Internal;

/// <summary>
/// Upstream <see cref="XmlRootOverride"/> fast-path adapter that dispatches eligible
/// <see cref="XmlSerializerContext"/> contracts onto the generated one-pass
/// <see cref="CoreXmlWriter"/>/<see cref="CoreXmlReader"/> methods using lightweight
/// pooled root/namespace rewriting shims.
/// </summary>
internal static class RootOverrideFastPath
{
    private const int MaxPooledShims = 32;
    private const string UnqualifiedMismatchNamespace = "urn:stx:unqualified-mismatch";

    private static readonly ConcurrentQueue<RootOverrideCoreXmlWriter> s_writerPool = new();
    private static int s_writerPoolCount;
    private static readonly ConcurrentQueue<RootOverrideCoreXmlReader> s_readerPool = new();
    private static int s_readerPoolCount;

    internal enum FastMode : byte
    {
        None = 0,
        RootOnly = 1,
        PromoteEmptyElementNamespace = 2,
    }

    internal sealed class FastPlan
    {
        internal static readonly FastPlan Ineligible = new(
            FastMode.None, string.Empty, string.Empty,
            nestedElementDiscriminators: null, hasAmbiguousNestedDiscriminators: false);

        public FastMode Mode { get; }
        public string NativeRootName { get; }
        public string NativeRootNamespace { get; }
        public Dictionary<(string LocalName, string NamespaceUri), XmlExpandedName?>? NestedElementDiscriminators { get; }
        public bool HasAmbiguousNestedDiscriminators { get; }

        public FastPlan(
            FastMode mode,
            string nativeRootName,
            string nativeRootNamespace,
            Dictionary<(string LocalName, string NamespaceUri), XmlExpandedName?>? nestedElementDiscriminators,
            bool hasAmbiguousNestedDiscriminators)
        {
            Mode = mode;
            NativeRootName = nativeRootName;
            NativeRootNamespace = nativeRootNamespace;
            NestedElementDiscriminators = nestedElementDiscriminators;
            HasAmbiguousNestedDiscriminators = hasAmbiguousNestedDiscriminators;
        }
    }

    /// <summary>
    /// Determines whether <paramref name="options"/> is behaviorally compatible with
    /// <paramref name="context"/>'s emitted <see cref="CoreXmlWriter"/>/<see cref="CoreXmlReader"/>
    /// fast paths for non-polymorphic object graphs.
    /// </summary>
    internal static bool IsOptionsCompatible(XmlSerializerOptions options, XmlSerializerContext context)
    {
        XmlSerializerOptions ctxOpts = context.Options;
        if (options.TypeDiscriminatorAttribute is not null ||
            ctxOpts.TypeDiscriminatorAttribute is not null)
        {
            return false;
        }

        if (ReferenceEquals(options, ctxOpts))
        {
            return true;
        }

        if (options.WriteIndented != ctxOpts.WriteIndented ||
            options.DefaultIgnoreCondition != ctxOpts.DefaultIgnoreCondition ||
            options.IgnoreNullValues != ctxOpts.IgnoreNullValues ||
            options.IgnoreReferenceCycles != ctxOpts.IgnoreReferenceCycles ||
            options.PreservesReferences ||
            ctxOpts.PreservesReferences ||
            !ReferenceEquals(options.ReferenceHandler, ctxOpts.ReferenceHandler) ||
            options.PropertyNameCaseInsensitive != ctxOpts.PropertyNameCaseInsensitive ||
            options.UnmappedMemberHandling != ctxOpts.UnmappedMemberHandling ||
            options.RespectNullableAnnotations != ctxOpts.RespectNullableAnnotations ||
            options.RespectRequiredConstructorParameters != ctxOpts.RespectRequiredConstructorParameters ||
            options.UseCollectionPropertyNameAsItemName != ctxOpts.UseCollectionPropertyNameAsItemName ||
            options.PreserveInitOnlyPropertyDefaults != ctxOpts.PreserveInitOnlyPropertyDefaults ||
            options.ApplyDefaultValuesOnRead != ctxOpts.ApplyDefaultValuesOnRead ||
            options.InferClosedTypePolymorphism != ctxOpts.InferClosedTypePolymorphism ||
            options.XmlEdition != ctxOpts.XmlEdition ||
            options.XmlVersion != ctxOpts.XmlVersion ||
            (ctxOpts.UseXsiTypeDiscriminator && !options.UseXsiTypeDiscriminator) ||
            !ReferenceEquals(options.PropertyNamingPolicy, ctxOpts.PropertyNamingPolicy) ||
            !ReferenceEquals(options.DictionaryKeyPolicy, ctxOpts.DictionaryKeyPolicy) ||
            options.MaxDepth != ctxOpts.MaxDepth ||
            options.MaxCharactersInDocument != ctxOpts.MaxCharactersInDocument ||
            options.MaxCharactersFromEntities != ctxOpts.MaxCharactersFromEntities ||
            options.Converters.Count != 0 ||
            ctxOpts.Converters.Count != 0 ||
            options.UnionClassifiers.Count != 0 ||
            ctxOpts.UnionClassifiers.Count != 0 ||
            options.Namespaces is { Count: > 0 } ||
            ctxOpts.Namespaces is { Count: > 0 } ||
            options.XopResolver is not null ||
            ctxOpts.XopResolver is not null)
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Verifies that <paramref name="rootType"/> has an eligible non-polymorphic contract graph
    /// for direct <see cref="XmlSerializerContext"/> fast-path dispatch under <paramref name="defaultElementNamespace"/>.
    /// </summary>
    internal static bool IsEligibleForContextFastPath(
        XmlSerializerContext context,
        Type rootType,
        string? defaultElementNamespace = null) =>
        GetPlan(context, rootType, defaultElementNamespace).Mode != FastMode.None;

    /// <summary>
    /// Returns the cached fast plan when <paramref name="rootType"/> is safe for direct read dispatch
    /// under <c>options.UseXsiTypeDiscriminator == true</c> (eligible non-polymorphic graph without
    /// ambiguous nested discriminator element names), or <see langword="null"/> otherwise.
    /// </summary>
    internal static FastPlan? TryGetXsiTypeReadPlan(
        XmlSerializerContext context,
        Type rootType,
        string? defaultElementNamespace = null)
    {
        FastPlan plan = GetPlan(context, rootType, defaultElementNamespace);
        return plan.Mode != FastMode.None && !plan.HasAmbiguousNestedDiscriminators ? plan : null;
    }

    internal static RootOverrideCoreXmlReader RentXsiTypeGuard(
        CoreXmlReader inner,
        Dictionary<(string LocalName, string NamespaceUri), XmlExpandedName?>? nestedElementDiscriminators)
    {
        RootOverrideCoreXmlReader shim = RentReaderCore();
        shim.ResetAsXsiTypeGuard(inner, nestedElementDiscriminators);
        return shim;
    }

    internal static void ReturnXsiTypeGuard(RootOverrideCoreXmlReader shim) => ReturnReader(shim);

    internal static bool TrySerialize(
        XmlSerializerContext context,
        Type type,
        object? value,
        CoreXmlWriter writer,
        XmlRootOverride rootOverride)
    {
        if (value is null || value.GetType() != type)
        {
            return false;
        }

        if (rootOverride.RootName is not null &&
            !XmlName.IsValidNCName(rootOverride.RootName, context.Options.XmlEdition))
        {
            return false;
        }

        if (rootOverride.Namespaces is { Count: > 0 } ||
            context.Options.Namespaces is { Count: > 0 } ||
            context.Options.PreservesReferences ||
            context.Options.XopResolver is not null ||
            writer.XopResolver is not null)
        {
            return false;
        }

        FastPlan plan = GetPlan(context, type, rootOverride.DefaultElementNamespace);
        if (plan.Mode == FastMode.None)
        {
            return false;
        }

        string effectiveRootName = rootOverride.RootName ?? plan.NativeRootName;
        string effectiveRootNs = rootOverride.RootNamespace ?? plan.NativeRootNamespace;
        string? promoteEmptyNs = plan.Mode == FastMode.PromoteEmptyElementNamespace
            ? rootOverride.DefaultElementNamespace
            : null;

        if (!rootOverride.OmitRootElement &&
            promoteEmptyNs is null &&
            string.Equals(effectiveRootName, plan.NativeRootName, StringComparison.Ordinal) &&
            string.Equals(effectiveRootNs, plan.NativeRootNamespace, StringComparison.Ordinal))
        {
            return context.TrySerialize(type, value, writer);
        }

        RootOverrideCoreXmlWriter shim = RentWriter(writer, effectiveRootName, effectiveRootNs, promoteEmptyNs, rootOverride.OmitRootElement);
        try
        {
            return context.TrySerialize(type, value, shim);
        }
        finally
        {
            ReturnWriter(shim);
        }
    }

    internal static bool TryDeserialize(
        XmlSerializerContext context,
        Type type,
        CoreXmlReader reader,
        XmlRootOverride rootOverride,
        out object? value)
    {
        value = null;
        if (rootOverride.OmitRootElement ||
            rootOverride.Namespaces is { Count: > 0 } ||
            (rootOverride.RootName is not null &&
             !XmlName.IsValidNCName(rootOverride.RootName, context.Options.XmlEdition)) ||
            reader.ReadState is CoreXmlReadState.Error or CoreXmlReadState.Closed ||
            reader.NodeType != CoreXmlNodeType.Element ||
            context.Options.Namespaces is { Count: > 0 } ||
            context.Options.PreservesReferences ||
            context.Options.XopResolver is not null ||
            reader.XopResolver is not null)
        {
            return false;
        }

        FastPlan plan = GetPlan(context, type, rootOverride.DefaultElementNamespace);
        if (plan.Mode == FastMode.None)
        {
            return false;
        }

        string effectiveRootName = rootOverride.RootName ?? plan.NativeRootName;
        string effectiveRootNs = rootOverride.RootNamespace ?? plan.NativeRootNamespace;
        if (!string.Equals(reader.LocalName, effectiveRootName, StringComparison.Ordinal) ||
            !string.Equals(reader.NamespaceURI, effectiveRootNs, StringComparison.Ordinal))
        {
            return false;
        }

        string? stripDefaultNs = plan.Mode == FastMode.PromoteEmptyElementNamespace
            ? rootOverride.DefaultElementNamespace
            : null;
        bool needsRootRewrite =
            !string.Equals(effectiveRootName, plan.NativeRootName, StringComparison.Ordinal) ||
            !string.Equals(effectiveRootNs, plan.NativeRootNamespace, StringComparison.Ordinal);

        if (!needsRootRewrite && stripDefaultNs is null)
        {
            return context.TryDeserialize(type, reader, out value);
        }

        if (reader is RootOverrideCoreXmlReader existingGuard && existingGuard.IsNilDiscriminatorGuardOnly)
        {
            existingGuard.ConfigureRootOverride(plan.NativeRootName, plan.NativeRootNamespace, stripDefaultNs);
            return context.TryDeserialize(type, existingGuard, out value);
        }

        RootOverrideCoreXmlReader shim = RentReader(reader, plan.NativeRootName, plan.NativeRootNamespace, stripDefaultNs);
        try
        {
            return context.TryDeserialize(type, shim, out value);
        }
        finally
        {
            ReturnReader(shim);
        }
    }

    private static FastPlan GetPlan(XmlSerializerContext context, Type rootType, string? defaultElementNamespace)
    {
        bool hasDefaultElementNamespace = !string.IsNullOrEmpty(defaultElementNamespace);
        ConcurrentDictionary<(Type, bool), FastPlan> cache = context.GetRootOverrideFastPlanCache();
        return cache.GetOrAdd(
            (rootType, hasDefaultElementNamespace),
            static (key, ctx) => BuildPlan(key.Item1, key.Item2, ctx),
            context);
    }

    private static FastPlan BuildPlan(Type rootType, bool hasDefaultElementNamespace, XmlSerializerContext context)
    {
        if (context.Options.Namespaces is { Count: > 0 } ||
            IsScalarOrCollectionForPlan(rootType) ||
            !rootType.IsClass ||
            rootType == typeof(object) ||
            rootType.IsAbstract)
        {
            return FastPlan.Ineligible;
        }

        XmlTypeInfo? rootInfo;
        try
        {
            rootInfo = context.GetTypeInfo(rootType);
        }
        catch
        {
            return FastPlan.Ineligible;
        }

        if (rootInfo is null)
        {
            return FastPlan.Ineligible;
        }

        string nativeRootName = rootInfo.RootName.Name;
        string nativeRootNs = rootInfo.RootName.Namespace ?? string.Empty;

        if (!hasDefaultElementNamespace)
        {
            var visiting = new HashSet<Type>();
            Dictionary<(string LocalName, string NamespaceUri), XmlExpandedName?>? nestedDiscriminators = null;
            bool hasAmbiguous = false;
            return IsGraphEligible(rootInfo, context, hasDefaultElementNamespace: false, FastMode.RootOnly, visiting, ref nestedDiscriminators, ref hasAmbiguous)
                ? new FastPlan(FastMode.RootOnly, nativeRootName, nativeRootNs, nestedDiscriminators, hasAmbiguous)
                : FastPlan.Ineligible;
        }

        // First try RootOnly (all element members are already explicitly qualified, so defaultElementNamespace
        // does not alter any child element). Otherwise try PromoteEmptyElementNamespace (all element members
        // are unqualified and no collection members exist).
        var visitingQualified = new HashSet<Type>();
        Dictionary<(string LocalName, string NamespaceUri), XmlExpandedName?>? nestedQualified = null;
        bool hasAmbiguousQualified = false;
        if (IsGraphEligible(rootInfo, context, hasDefaultElementNamespace: true, FastMode.RootOnly, visitingQualified, ref nestedQualified, ref hasAmbiguousQualified))
        {
            return new FastPlan(FastMode.RootOnly, nativeRootName, nativeRootNs, nestedQualified, hasAmbiguousQualified);
        }

        var visitingUnqualified = new HashSet<Type>();
        Dictionary<(string LocalName, string NamespaceUri), XmlExpandedName?>? nestedUnqualified = null;
        bool hasAmbiguousUnqualified = false;
        if (IsGraphEligible(rootInfo, context, hasDefaultElementNamespace: true, FastMode.PromoteEmptyElementNamespace, visitingUnqualified, ref nestedUnqualified, ref hasAmbiguousUnqualified))
        {
            return new FastPlan(FastMode.PromoteEmptyElementNamespace, nativeRootName, nativeRootNs, nestedUnqualified, hasAmbiguousUnqualified);
        }

        return FastPlan.Ineligible;
    }

    private static void RecordNestedDiscriminator(
        ref Dictionary<(string LocalName, string NamespaceUri), XmlExpandedName?>? map,
        ref bool hasAmbiguous,
        string localName,
        string namespaceUri,
        XmlExpandedName? expectedRootName)
    {
        map ??= new();
        (string, string) key = (localName, namespaceUri);
        if (map.TryGetValue(key, out XmlExpandedName? existing))
        {
            if (existing != expectedRootName)
            {
                hasAmbiguous = true;
            }
            return;
        }
        map[key] = expectedRootName;
    }

    private static bool IsGraphEligible(
        XmlTypeInfo? info,
        IXmlTypeInfoResolver baseResolver,
        bool hasDefaultElementNamespace,
        FastMode mode,
        HashSet<Type> visiting,
        ref Dictionary<(string LocalName, string NamespaceUri), XmlExpandedName?>? nestedDiscriminators,
        ref bool hasAmbiguousNestedDiscriminators)
    {
        if (info is null ||
            info.PolymorphicBase is not null ||
            info.DerivedTypes is { Count: > 0 } ||
            info.Converter is not null ||
            info.MixedContent is not null ||
            info.IsUnion ||
            info.Wildcards is not null ||
            info.ExtensionData is not null)
        {
            return false;
        }

        if (!visiting.Add(info.Type))
        {
            return true;
        }

        foreach (XmlPropertyInfo p in info.Properties)
        {
            if (p.HasDefaultValue ||
                p.Converter is not null ||
                !p.IsCollectionNullable ||
                !string.IsNullOrEmpty(p.CollectionItemNamespace) ||
                p.ChoiceBranches is { Count: > 0 })
            {
                return false;
            }

            if (p.Kind == XmlMemberKind.Element && hasDefaultElementNamespace)
            {
                if (mode == FastMode.RootOnly)
                {
                    if (p.NamespaceUri.Length == 0)
                    {
                        return false;
                    }
                }
                else if (p.NamespaceUri.Length != 0)
                {
                    return false;
                }
            }

            Type memberType = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
            if (memberType == typeof(System.Xml.XmlQualifiedName) || memberType == typeof(XmlExpandedName))
            {
                return false;
            }
            if (IsScalarTypeForPlan(memberType))
            {
                continue;
            }

            if (memberType == typeof(object) || memberType.IsAbstract || memberType.IsInterface)
            {
                return false;
            }

            if (typeof(IEnumerable).IsAssignableFrom(memberType))
            {
                if (mode == FastMode.PromoteEmptyElementNamespace && hasDefaultElementNamespace)
                {
                    return false;
                }

                Type? itemType = TryGetCollectionElementType(memberType);
                if (itemType is null)
                {
                    return false;
                }

                if (!p.IsUnwrappedCollection && p.Kind == XmlMemberKind.Element)
                {
                    RecordNestedDiscriminator(ref nestedDiscriminators, ref hasAmbiguousNestedDiscriminators, p.Name, p.NamespaceUri, expectedRootName: null);
                }

                Type actualItem = Nullable.GetUnderlyingType(itemType) ?? itemType;
                if (!IsScalarTypeForPlan(actualItem))
                {
                    if (actualItem == typeof(object) || actualItem.IsAbstract || actualItem.IsInterface || typeof(IEnumerable).IsAssignableFrom(actualItem))
                    {
                        return false;
                    }

                    XmlTypeInfo? itemInfo;
                    try
                    {
                        itemInfo = baseResolver.GetTypeInfo(actualItem);
                    }
                    catch
                    {
                        return false;
                    }

                    if (!IsGraphEligible(itemInfo, baseResolver, hasDefaultElementNamespace, mode, visiting, ref nestedDiscriminators, ref hasAmbiguousNestedDiscriminators))
                    {
                        return false;
                    }

                    if (p.Kind == XmlMemberKind.Element && itemInfo is not null)
                    {
                        string itemElemName = p.IsUnwrappedCollection ? p.Name : (p.CollectionItemName ?? "Item");
                        string itemElemNs = p.IsUnwrappedCollection ? p.NamespaceUri : (p.CollectionItemNamespace ?? string.Empty);
                        RecordNestedDiscriminator(ref nestedDiscriminators, ref hasAmbiguousNestedDiscriminators, itemElemName, itemElemNs, itemInfo.RootName);
                    }
                }
                continue;
            }

            XmlTypeInfo? childInfo;
            try
            {
                childInfo = baseResolver.GetTypeInfo(memberType);
            }
            catch
            {
                return false;
            }

            if (!IsGraphEligible(childInfo, baseResolver, hasDefaultElementNamespace, mode, visiting, ref nestedDiscriminators, ref hasAmbiguousNestedDiscriminators))
            {
                return false;
            }

            if (p.Kind == XmlMemberKind.Element && childInfo is not null)
            {
                RecordNestedDiscriminator(ref nestedDiscriminators, ref hasAmbiguousNestedDiscriminators, p.Name, p.NamespaceUri, childInfo.RootName);
            }
        }

        return true;
    }

    private static bool IsScalarTypeForPlan(Type t) =>
        t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal)
        || t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(TimeSpan)
        || t == typeof(Guid) || t == typeof(byte[]) || t == typeof(Uri) || t == typeof(XmlHexBinary)
        || t == typeof(Memory<byte>) || t == typeof(ReadOnlyMemory<byte>)
        || t == typeof(DateOnly) || t == typeof(TimeOnly) || t == typeof(Version)
        || t == typeof(Half) || t == typeof(Int128) || t == typeof(UInt128);

    private static bool IsScalarOrCollectionForPlan(Type type)
    {
        Type t = Nullable.GetUnderlyingType(type) ?? type;
        return IsScalarTypeForPlan(t) || t == typeof(System.Xml.XmlQualifiedName) || t == typeof(XmlExpandedName) || typeof(IEnumerable).IsAssignableFrom(t);
    }

    private static Type? TryGetCollectionElementType(Type collectionType)
    {
        if (collectionType.IsArray)
        {
            return collectionType.GetArrayRank() == 1 ? collectionType.GetElementType() : null;
        }

        if (collectionType.IsGenericType)
        {
            Type def = collectionType.GetGenericTypeDefinition();
            if (def == typeof(List<>) || def == typeof(IList<>) || def == typeof(ICollection<>) || def == typeof(IEnumerable<>))
            {
                return collectionType.GetGenericArguments()[0];
            }
        }

        return null;
    }

    private static RootOverrideCoreXmlWriter RentWriter(
        CoreXmlWriter inner,
        string rootName,
        string rootNamespace,
        string? promoteEmptyElementNamespace,
        bool omitRootElement)
    {
        if (s_writerPool.TryDequeue(out RootOverrideCoreXmlWriter? shim))
        {
            Interlocked.Decrement(ref s_writerPoolCount);
        }
        else
        {
            shim = new RootOverrideCoreXmlWriter();
        }
        shim.Reset(inner, rootName, rootNamespace, promoteEmptyElementNamespace, omitRootElement);
        return shim;
    }

    private static void ReturnWriter(RootOverrideCoreXmlWriter shim)
    {
        shim.Detach();
        if (Interlocked.Increment(ref s_writerPoolCount) <= MaxPooledShims)
        {
            s_writerPool.Enqueue(shim);
            return;
        }
        Interlocked.Decrement(ref s_writerPoolCount);
    }

    private static RootOverrideCoreXmlReader RentReaderCore()
    {
        if (s_readerPool.TryDequeue(out RootOverrideCoreXmlReader? shim))
        {
            Interlocked.Decrement(ref s_readerPoolCount);
            return shim;
        }
        return new RootOverrideCoreXmlReader();
    }

    private static RootOverrideCoreXmlReader RentReader(
        CoreXmlReader inner,
        string nativeRootName,
        string nativeRootNamespace,
        string? stripDefaultNamespace)
    {
        RootOverrideCoreXmlReader shim = RentReaderCore();
        shim.Reset(inner, nativeRootName, nativeRootNamespace, stripDefaultNamespace);
        return shim;
    }

    private static void ReturnReader(RootOverrideCoreXmlReader shim)
    {
        shim.Detach();
        if (Interlocked.Increment(ref s_readerPoolCount) <= MaxPooledShims)
        {
            s_readerPool.Enqueue(shim);
            return;
        }
        Interlocked.Decrement(ref s_readerPoolCount);
    }

    private sealed class RootOverrideCoreXmlWriter : CoreXmlWriter
    {
        private CoreXmlWriter? _inner;
        private string? _rootName;
        private string? _rootNamespace;
        private string? _promoteEmptyElementNamespace;
        private bool _omitRootElement;
        private int _depth;

        internal void Reset(
            CoreXmlWriter inner,
            string rootName,
            string rootNamespace,
            string? promoteEmptyElementNamespace,
            bool omitRootElement)
        {
            _inner = inner;
            _rootName = rootName;
            _rootNamespace = rootNamespace;
            _promoteEmptyElementNamespace = promoteEmptyElementNamespace;
            _omitRootElement = omitRootElement;
            _depth = 0;
        }

        internal void Detach()
        {
            _inner = null;
            _rootName = null;
            _rootNamespace = null;
            _promoteEmptyElementNamespace = null;
            _omitRootElement = false;
            _depth = 0;
        }

        public override CoreXmlWriterSettings? Settings => _inner!.Settings;
        public override Mtom.XmlXopResolver? XopResolver => _inner!.XopResolver;
        public override int MtomThresholdBytes => _inner!.MtomThresholdBytes;
        public override CoreXmlWriteState WriteState => _inner is null ? CoreXmlWriteState.Closed : _inner.WriteState;
        public override CoreXmlSpace XmlSpace => _inner!.XmlSpace;
        public override string? XmlLang => _inner!.XmlLang;

        public override void WriteStartDocument() => _inner!.WriteStartDocument();
        public override void WriteStartDocument(bool standalone) => _inner!.WriteStartDocument(standalone);
        public override void WriteEndDocument() => _inner!.WriteEndDocument();
        public override void WriteDocType(string name, string? pubid, string? sysid, string? subset) =>
            _inner!.WriteDocType(name, pubid, sysid, subset);

        public override void WriteStartElement(string? prefix, string localName, string? ns)
        {
            if (_depth == 0)
            {
                _depth = 1;
                if (_omitRootElement)
                {
                    return;
                }

                string outName = _rootName ?? localName;
                string outNs = _rootNamespace
                    ?? (string.IsNullOrEmpty(ns) && _promoteEmptyElementNamespace is not null
                        ? _promoteEmptyElementNamespace
                        : (ns ?? string.Empty));
                string? outPrefix = _rootName is not null || _rootNamespace is not null ? null : prefix;
                _inner!.WriteStartElement(outPrefix, outName, outNs);
                return;
            }

            _depth++;
            string effNs = string.IsNullOrEmpty(ns) && _promoteEmptyElementNamespace is not null
                ? _promoteEmptyElementNamespace
                : (ns ?? string.Empty);
            _inner!.WriteStartElement(prefix, localName, effNs);
        }

        public override void WriteEndElement()
        {
            _depth--;
            if (_omitRootElement && _depth == 0)
            {
                return;
            }
            _inner!.WriteEndElement();
        }

        public override void WriteFullEndElement()
        {
            _depth--;
            if (_omitRootElement && _depth == 0)
            {
                return;
            }
            _inner!.WriteFullEndElement();
        }

        public override void WriteStartAttribute(string? prefix, string localName, string? ns) =>
            _inner!.WriteStartAttribute(prefix, localName, ns);
        public override void WriteEndAttribute() => _inner!.WriteEndAttribute();
        public override void WriteCData(string? text) => _inner!.WriteCData(text);
        public override void WriteComment(string? text) => _inner!.WriteComment(text);
        public override void WriteProcessingInstruction(string name, string? text) =>
            _inner!.WriteProcessingInstruction(name, text);
        public override void WriteEntityRef(string name) => _inner!.WriteEntityRef(name);
        public override void WriteCharEntity(char ch) => _inner!.WriteCharEntity(ch);
        public override void WriteWhitespace(string? ws) => _inner!.WriteWhitespace(ws);
        public override void WriteString(string? text) => _inner!.WriteString(text);
        public override void WriteSurrogateCharEntity(char lowChar, char highChar) =>
            _inner!.WriteSurrogateCharEntity(lowChar, highChar);
        public override void WriteChars(char[] buffer, int index, int count) =>
            _inner!.WriteChars(buffer, index, count);
        public override void WriteRaw(char[] buffer, int index, int count) =>
            _inner!.WriteRaw(buffer, index, count);
        public override void WriteRaw(string data) => _inner!.WriteRaw(data);
        public override void WriteBase64(byte[] buffer, int index, int count) =>
            _inner!.WriteBase64(buffer, index, count);
        public override void WriteBase64Stream(Stream source) => _inner!.WriteBase64Stream(source);
        public override void WriteBinHex(byte[] buffer, int index, int count) =>
            _inner!.WriteBinHex(buffer, index, count);
        public override void WriteNmToken(string name) => _inner!.WriteNmToken(name);
        public override void WriteName(string name) => _inner!.WriteName(name);
        public override void WriteQualifiedName(string localName, string? ns) =>
            _inner!.WriteQualifiedName(localName, ns);
        public override void Flush() => _inner!.Flush();
        public override string? LookupPrefix(string ns) => _inner!.LookupPrefix(ns);
        internal override void WriteLayoutWhitespace(string data) => _inner!.WriteLayoutWhitespace(data);

        public override void WriteValue(object value) => _inner!.WriteValue(value);
        public override void WriteValue(string? value) => _inner!.WriteValue(value);
        public override void WriteValue(bool value) => _inner!.WriteValue(value);
        public override void WriteValue(DateTime value) => _inner!.WriteValue(value);
        public override void WriteValue(DateTimeOffset value) => _inner!.WriteValue(value);
        public override void WriteValue(double value) => _inner!.WriteValue(value);
        public override void WriteValue(float value) => _inner!.WriteValue(value);
        public override void WriteValue(decimal value) => _inner!.WriteValue(value);
        public override void WriteValue(int value) => _inner!.WriteValue(value);
        public override void WriteValue(long value) => _inner!.WriteValue(value);

        public override void Close()
        {
            // Never close the caller-owned writer.
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
        }
    }

    internal sealed class RootOverrideCoreXmlReader : CoreXmlReader
    {
        private CoreXmlReader? _inner;
        private int _baseDepth;
        private string? _nativeRootName;
        private string? _nativeRootNamespace;
        private string? _stripDefaultNamespace;
        private bool _rejectNilXsiType;
        private Dictionary<(string LocalName, string NamespaceUri), XmlExpandedName?>? _nestedElementDiscriminators;

        internal bool RejectsNilXsiType => _rejectNilXsiType;

        internal bool IsNilDiscriminatorGuardOnly => _rejectNilXsiType && _nativeRootName is null && _stripDefaultNamespace is null;

        internal void Reset(
            CoreXmlReader inner,
            string nativeRootName,
            string nativeRootNamespace,
            string? stripDefaultNamespace)
        {
            _inner = inner;
            _baseDepth = inner.Depth;
            _nativeRootName = nativeRootName;
            _nativeRootNamespace = nativeRootNamespace;
            _stripDefaultNamespace = stripDefaultNamespace;
            _rejectNilXsiType = false;
            _nestedElementDiscriminators = null;
        }

        internal void ResetAsXsiTypeGuard(
            CoreXmlReader inner,
            Dictionary<(string LocalName, string NamespaceUri), XmlExpandedName?>? nestedElementDiscriminators)
        {
            _inner = inner;
            _baseDepth = inner.Depth;
            _nativeRootName = null;
            _nativeRootNamespace = null;
            _stripDefaultNamespace = null;
            _rejectNilXsiType = true;
            _nestedElementDiscriminators = nestedElementDiscriminators;
        }

        internal void ConfigureRootOverride(
            string nativeRootName,
            string nativeRootNamespace,
            string? stripDefaultNamespace)
        {
            _nativeRootName = nativeRootName;
            _nativeRootNamespace = nativeRootNamespace;
            _stripDefaultNamespace = stripDefaultNamespace;
        }

        internal void Detach()
        {
            _inner = null;
            _baseDepth = 0;
            _nativeRootName = null;
            _nativeRootNamespace = null;
            _stripDefaultNamespace = null;
            _rejectNilXsiType = false;
            _nestedElementDiscriminators = null;
        }

        public override CoreXmlNodeType NodeType => _inner!.NodeType;

        public override string Name
        {
            get
            {
                if (_nativeRootName is not null &&
                    _inner!.Depth == _baseDepth &&
                    _inner.NodeType is CoreXmlNodeType.Element or CoreXmlNodeType.EndElement)
                {
                    return _nativeRootName;
                }
                return _inner!.Name;
            }
        }

        public override string LocalName
        {
            get
            {
                if (_nativeRootName is not null &&
                    _inner!.Depth == _baseDepth &&
                    _inner.NodeType is CoreXmlNodeType.Element or CoreXmlNodeType.EndElement)
                {
                    return _nativeRootName;
                }
                return _inner!.LocalName;
            }
        }

        public override string Prefix
        {
            get
            {
                if (_nativeRootName is not null &&
                    _inner!.Depth == _baseDepth &&
                    _inner.NodeType is CoreXmlNodeType.Element or CoreXmlNodeType.EndElement)
                {
                    return string.Empty;
                }
                return _inner!.Prefix;
            }
        }

        public override string NamespaceURI
        {
            get
            {
                CoreXmlNodeType nodeType = _inner!.NodeType;
                if (_nativeRootNamespace is not null &&
                    _inner.Depth == _baseDepth &&
                    nodeType is CoreXmlNodeType.Element or CoreXmlNodeType.EndElement)
                {
                    return _nativeRootNamespace;
                }

                string rawNs = _inner.NamespaceURI;
                if (_stripDefaultNamespace is null || nodeType == CoreXmlNodeType.Attribute)
                {
                    return rawNs;
                }
                if (ReferenceEquals(rawNs, _stripDefaultNamespace) ||
                    string.Equals(rawNs, _stripDefaultNamespace, StringComparison.Ordinal))
                {
                    return string.Empty;
                }
                if (rawNs.Length == 0 && _stripDefaultNamespace.Length != 0)
                {
                    return UnqualifiedMismatchNamespace;
                }
                return rawNs;
            }
        }

        public override string Value => _inner!.Value;
        public override string BaseURI => _inner!.BaseURI;
        public override int Depth => _inner!.Depth;
        public override int AttributeCount => _inner!.AttributeCount;
        public override bool HasAttributes => _inner!.HasAttributes;
        public override bool HasValue => _inner!.HasValue;
        public override bool IsEmptyElement => _inner!.IsEmptyElement;
        public override bool IsDefault => _inner!.IsDefault;
        public override char QuoteChar => _inner!.QuoteChar;
        public override string XmlLang => _inner!.XmlLang;
        public override CoreXmlSpace XmlSpace => _inner!.XmlSpace;
        public override bool EOF => _inner!.EOF;
        public override CoreXmlReadState ReadState => _inner is null ? CoreXmlReadState.Closed : _inner.ReadState;
        public override CoreXmlNameTable NameTable => _inner!.NameTable;
        public override CoreXmlReaderSettings? Settings => _inner!.Settings;
        public override XmlDtdMetadata? DtdMetadata => _inner!.DtdMetadata;
        public override Mtom.XmlXopResolver? XopResolver => _inner!.XopResolver;
        public override Type ValueType => _inner!.ValueType;
        public override int LineNumber => _inner!.LineNumber;
        public override int LinePosition => _inner!.LinePosition;
        public override bool HasLineInfo() => _inner!.HasLineInfo();
        public override bool CanResolveEntity => _inner!.CanResolveEntity;
        public override bool CanReadValueChunk => _inner!.CanReadValueChunk;
        public override bool CanReadBinaryContent => _inner!.CanReadBinaryContent;

        public override string? GetAttribute(string name) => _inner!.GetAttribute(name);
        public override string? GetAttribute(string name, string? namespaceURI) => _inner!.GetAttribute(name, namespaceURI);
        public override string GetAttribute(int i) => _inner!.GetAttribute(i);
        public override bool MoveToAttribute(string name) => _inner!.MoveToAttribute(name);
        public override bool MoveToAttribute(string name, string? ns) => _inner!.MoveToAttribute(name, ns);
        public override void MoveToAttribute(int i) => _inner!.MoveToAttribute(i);
        public override bool MoveToFirstAttribute() => _inner!.MoveToFirstAttribute();
        public override bool MoveToNextAttribute() => _inner!.MoveToNextAttribute();
        public override bool MoveToElement() => _inner!.MoveToElement();
        public override bool ReadAttributeValue() => _inner!.ReadAttributeValue();
        public override bool Read() => _inner!.Read();
        public override Task<bool> ReadAsync() => _inner!.ReadAsync();
        public override ValueTask<bool> ReadAsync(CancellationToken cancellationToken) => _inner!.ReadAsync(cancellationToken);
        public override void ResolveEntity() => _inner!.ResolveEntity();
        public override string? LookupNamespace(string prefix) => _inner!.LookupNamespace(prefix);
        public override string? LookupPrefix(string namespaceName) => _inner!.LookupPrefix(namespaceName);
        public override IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) =>
            _inner!.GetNamespacesInScope(scope);

        public override void Skip() => _inner!.Skip();
        public override CoreXmlNodeType MoveToContent() => _inner!.MoveToContent();
        public override void ReadStartElement()
        {
            if (_rejectNilXsiType &&
                _nestedElementDiscriminators is not null &&
                _inner!.Depth > _baseDepth &&
                _inner.NodeType == CoreXmlNodeType.Element &&
                _inner.HasAttributes &&
                _inner.GetAttribute("type", CoreXmlFastHelper.XsiNamespace) is { } token &&
                _nestedElementDiscriminators.TryGetValue((LocalName, NamespaceURI), out XmlExpandedName? expectedRoot) &&
                expectedRoot is { } expected &&
                !XmlSerializer.MatchesExpandedDiscriminator(_inner, token, expected))
            {
                CoreXmlFastHelper.ThrowError(_inner, "Unknown root discriminator.");
            }
            _inner!.ReadStartElement();
        }
        public override void ReadEndElement() => _inner!.ReadEndElement();
        public override string ReadString() => _inner!.ReadString();
        public override string ReadElementString() => _inner!.ReadElementString();
        public override string ReadElementContentAsString() => _inner!.ReadElementContentAsString();
        public override bool ReadElementContentAsBoolean() => _inner!.ReadElementContentAsBoolean();
        public override int ReadElementContentAsInt() => _inner!.ReadElementContentAsInt();
        public override long ReadElementContentAsLong() => _inner!.ReadElementContentAsLong();
        public override decimal ReadElementContentAsDecimal() => _inner!.ReadElementContentAsDecimal();
        public override double ReadElementContentAsDouble() => _inner!.ReadElementContentAsDouble();
        public override float ReadElementContentAsFloat() => _inner!.ReadElementContentAsFloat();
        public override DateTime ReadElementContentAsDateTime() => _inner!.ReadElementContentAsDateTime();
        public override int ReadValueChunk(char[] buffer, int index, int count) =>
            _inner!.ReadValueChunk(buffer, index, count);
        public override int ReadContentAsBase64(byte[] buffer, int index, int count) =>
            _inner!.ReadContentAsBase64(buffer, index, count);
        public override int ReadElementContentAsBase64(byte[] buffer, int index, int count) =>
            _inner!.ReadElementContentAsBase64(buffer, index, count);
        public override int ReadContentAsBinHex(byte[] buffer, int index, int count) =>
            _inner!.ReadContentAsBinHex(buffer, index, count);
        public override int ReadElementContentAsBinHex(byte[] buffer, int index, int count) =>
            _inner!.ReadElementContentAsBinHex(buffer, index, count);

        public override void Close()
        {
            // Never close the caller-owned reader.
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
        }
    }
}
