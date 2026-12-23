using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Unicode;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Internal;

/// <summary>
/// Direct UTF-8 reflection and metadata deserialization engine (#458): reads directly from a UTF-8
/// span via <see cref="FastXmlReader"/> without virtual <see cref="CoreXmlReader"/> dispatch or
/// intermediate <c>XmlByteReader</c> copies, strictly gated on pure parameterless constructors and
/// compiler-generated auto-property setters so any fallback preserves the single-execution invariant.
/// Lazily compiles JIT-only <see cref="System.Reflection.Emit.DynamicMethod"/> readers behind
/// <see cref="RuntimeFeature.IsDynamicCodeSupported"/>.
/// </summary>
internal static partial class ReflectionFastRead
{
    private const NumberStyles UnsignedStyle = NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;
    private const NumberStyles DecimalStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;
    private static readonly object s_ineligibleSentinel = new();

    internal delegate bool CompiledObjectReader(FastReadPlan plan, ref FastXmlReader reader, out object? result);

    internal sealed class FastReadPlan
    {
        internal readonly Type Type;
        internal readonly ConstructorInfo Ctor;
        internal readonly Func<object> CreateObject;
        internal readonly string RootName;
        internal readonly byte[] RootNameUtf8;
        internal readonly string RootNamespace;
        internal readonly bool ValidForFourthEdition;
        internal readonly int RequiredMaxDepth;
        internal readonly bool HasAttributes;
        internal readonly bool HasNestedChildren;
        internal readonly bool HasUnwrappedCollections;
        internal readonly bool HasDateTimeOffset;
        internal readonly bool HasEnums;
        internal readonly bool UseDataContractEnums;
        internal readonly bool HasIsReference;
        internal readonly ulong RequiredMask;
        internal readonly FastReadAttr? TextProp;
        internal readonly FastReadAttr[] Attributes;
        internal readonly byte[][] AttributeNames;
        internal readonly FastReadProp[] Elements;
        internal readonly byte[][] ElementNames;
        internal readonly string[] ElementNamespaces;
        internal readonly bool AllEmptyElementNamespaces;
        internal readonly FastReadPlan?[] ChildPlans;
        internal int HitCount;
        internal volatile CompiledObjectReader? CompiledReader;
        internal int CompilationState;

        internal FastReadPlan(
            Type type, ConstructorInfo ctor, Func<object> createObject,
            string rootName, string rootNamespace, bool valid4e, int requiredMaxDepth,
            bool hasNestedChildren, bool hasDateTimeOffset, bool hasEnums, bool useDataContractEnums, bool hasIsReference,
            ulong requiredMask, FastReadAttr? textProp, FastReadAttr[] attributes, FastReadProp[] elements)
        {
            Type = type;
            Ctor = ctor;
            CreateObject = createObject;
            RootName = rootName;
            RootNameUtf8 = Encoding.UTF8.GetBytes(rootName);
            RootNamespace = rootNamespace;
            ValidForFourthEdition = valid4e;
            RequiredMaxDepth = requiredMaxDepth;
            HasAttributes = attributes.Length > 0;
            HasNestedChildren = hasNestedChildren;
            HasDateTimeOffset = hasDateTimeOffset;
            HasEnums = hasEnums;
            UseDataContractEnums = useDataContractEnums;
            HasIsReference = hasIsReference;
            bool hasUnwrapped = false;
            for (int i = 0; i < elements.Length; i++)
                if (elements[i].IsUnwrapped) { hasUnwrapped = true; break; }
            HasUnwrappedCollections = hasUnwrapped;
            RequiredMask = requiredMask;
            TextProp = textProp;
            Attributes = attributes;
            AttributeNames = new byte[attributes.Length][];
            for (int i = 0; i < attributes.Length; i++)
                AttributeNames[i] = attributes[i].NameUtf8;
            Elements = elements;
            ElementNames = new byte[elements.Length][];
            ElementNamespaces = new string[elements.Length];
            ChildPlans = new FastReadPlan?[elements.Length];
            bool allEmptyNs = true;
            for (int i = 0; i < elements.Length; i++)
            {
                ElementNames[i] = elements[i].NameUtf8;
                string ns = elements[i].NamespaceUri;
                ElementNamespaces[i] = ns;
                if (ns.Length != 0) allEmptyNs = false;
                ChildPlans[i] = elements[i].ChildPlan;
            }
            AllEmptyElementNamespaces = allEmptyNs;
        }
    }

    internal sealed class FastReadAttr
    {
        internal readonly string Name;
        internal readonly byte[] NameUtf8;
        internal readonly FastScalarKind Scalar;
        internal readonly bool IsNullableValueType;
        internal readonly Type ActualType;
        internal readonly Action<object, object?> Setter;
        internal readonly PropertyInfo AutoProp;
        internal readonly int PropIndex;

        internal FastReadAttr(string name, FastScalarKind scalar, bool isNullable, Type actualType, Action<object, object?> setter, PropertyInfo autoProp, int propIndex)
        {
            Name = name;
            NameUtf8 = Encoding.UTF8.GetBytes(name);
            Scalar = scalar;
            IsNullableValueType = isNullable;
            ActualType = actualType;
            Setter = setter;
            AutoProp = autoProp;
            PropIndex = propIndex;
        }
    }

    internal sealed class FastReadProp
    {
        internal readonly FastPropKind Kind;
        internal readonly FastScalarKind Scalar;
        internal readonly bool IsNullableValueType;
        internal readonly bool IsUnwrapped;
        internal readonly string Name;
        internal readonly byte[] NameUtf8;
        internal readonly string NamespaceUri;
        internal readonly Action<object, object?> Setter;
        internal readonly PropertyInfo AutoProp;
        internal readonly Type ItemType;
        internal readonly Type ActualType;
        internal readonly FastReadPlan? ChildPlan;
        internal readonly string ItemName;
        internal readonly byte[] ItemNameUtf8;
        internal readonly string ItemNamespace;
        internal readonly int PropIndex;

        internal FastReadProp(
            FastPropKind kind, FastScalarKind scalar, bool isNullable,
            string name, string namespaceUri,
            Action<object, object?> setter, PropertyInfo autoProp,
            Type itemType, FastReadPlan? childPlan,
            string itemName, string itemNamespace, int propIndex, bool isUnwrapped = false)
        {
            Kind = kind;
            Scalar = scalar;
            IsNullableValueType = isNullable;
            IsUnwrapped = isUnwrapped;
            Name = name;
            NameUtf8 = Encoding.UTF8.GetBytes(name);
            NamespaceUri = namespaceUri;
            Setter = setter;
            AutoProp = autoProp;
            ItemType = itemType;
            ActualType = Nullable.GetUnderlyingType(itemType) ?? itemType;
            ChildPlan = childPlan;
            ItemName = itemName;
            ItemNameUtf8 = Encoding.UTF8.GetBytes(itemName);
            ItemNamespace = itemNamespace;
            PropIndex = propIndex;
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TryDeserializeSpan(ReadOnlySpan<byte> utf8Xml, Type returnType, XmlSerializerOptions options, XmlTypeInfo? rootInfo, out object? value)
    {
        value = null;
        if (utf8Xml.IsEmpty || utf8Xml.Length > options.MaxCharactersInDocument)
            return false;
        if (!TryGetEligiblePlan(returnType, options, rootInfo, out FastReadPlan? plan))
            return false;
        return TryDeserializeSpanWithPlan(utf8Xml, plan!, options, out value);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TryDeserializeSpanWithRootOverride(
        ReadOnlySpan<byte> utf8Xml, Type returnType, XmlRootOverride rootOverride, XmlSerializerOptions options, out object? value)
    {
        if (rootOverride.IsDefault)
            return TryDeserializeSpan(utf8Xml, returnType, options, rootInfo: null, out value);

        value = null;
        if (rootOverride.DefaultElementNamespace is not null || rootOverride.OmitRootElement)
            return false;
        if (utf8Xml.IsEmpty || utf8Xml.Length > options.MaxCharactersInDocument)
            return false;
        if (!TryGetEligiblePlan(returnType, options, rootInfo: null, out FastReadPlan? plan))
            return false;

        string expectedRootName = rootOverride.RootName ?? plan!.RootName;
        string expectedRootNs = rootOverride.RootNamespace ?? plan!.RootNamespace;
        if (!ReflectionFastCommon.IsSafeName(expectedRootName, out bool valid4e) || !ReflectionFastCommon.IsSafeNamespace(expectedRootNs))
            return false;
        if (options.XmlEdition == Xml10Edition.Fourth && !valid4e)
            return false;

        return TryDeserializeSpanWithPlan(utf8Xml, plan!, options, expectedRootName, expectedRootNs, out value);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TryDeserializeChars(ReadOnlySpan<char> xml, Type returnType, XmlSerializerOptions? options, XmlTypeInfo? rootInfo, out object? value, bool requireCachedPlan = false)
    {
        value = null;
        options ??= XmlSerializer.DefaultOptions;
        options.MakeReadOnly();
        if (xml.IsEmpty || xml[0] == '\uFEFF' || xml.Length > options.MaxCharactersInDocument)
            return false;
        if (!TryGetEligiblePlan(returnType, options, rootInfo, out FastReadPlan? plan, requireCachedPlan))
            return false;

        if (xml.Length <= 680)
        {
            Span<byte> buf = stackalloc byte[2048];
            if (Utf8.FromUtf16(xml, buf, out _, out int written, replaceInvalidSequences: false) != OperationStatus.Done)
                return false;
            return TryDeserializeSpanWithPlan(buf.Slice(0, written), plan!, options, out value);
        }

        int maxBytes = Encoding.UTF8.GetMaxByteCount(xml.Length);
        byte[] rented = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            if (Utf8.FromUtf16(xml, rented, out _, out int written, replaceInvalidSequences: false) != OperationStatus.Done)
                return false;
            return TryDeserializeSpanWithPlan(rented.AsSpan(0, written), plan!, options, out value);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TryDeserializeStream(Stream xml, Type returnType, XmlSerializerOptions options, XmlTypeInfo? rootInfo, out object? value)
    {
        value = null;
        if (!TryGetEligiblePlan(returnType, options, rootInfo, out FastReadPlan? plan))
            return XmlSerializer.TryDeserializeStreamWithByteReader(xml, returnType, options, rootInfo, out value);

        if (Platform.StreamCompat.IsDirectMemoryReadStream(xml) && xml is MemoryStream ms && ms.TryGetBuffer(out ArraySegment<byte> seg))
        {
            long pos = ms.Position;
            if (pos < 0 || pos >= seg.Count) return false;
            int len = seg.Count - (int)pos;
            if (len > options.MaxCharactersInDocument) return false;
            if (!TryDeserializeSpanWithPlan(seg.AsSpan((int)pos, len), plan!, options, out value))
                return false;
            ms.Position = seg.Count;
            return true;
        }

        if (!xml.CanSeek || !xml.CanRead) return false;
        long startPos = xml.Position;
        long remaining = xml.Length - startPos;
        if (remaining <= 0 || remaining > 16 * 1024 * 1024 || remaining > options.MaxCharactersInDocument)
            return false;

        int expected = (int)remaining;
        if (expected <= 2048)
        {
            Span<byte> stackBuf = stackalloc byte[expected];
            try
            {
                int total = xml.ReadAtLeast(stackBuf, expected, throwOnEndOfStream: false);
                if (TryDeserializeSpanWithPlan(stackBuf[..total], plan!, options, out value))
                    return true;
                xml.Position = startPos;
                return false;
            }
            catch
            {
                xml.Position = startPos;
                throw;
            }
        }

        byte[] rented = ArrayPool<byte>.Shared.Rent(expected);
        try
        {
            int total = xml.ReadAtLeast(rented.AsSpan(0, expected), expected, throwOnEndOfStream: false);
            if (TryDeserializeSpanWithPlan(rented.AsSpan(0, total), plan!, options, out value))
                return true;
            xml.Position = startPos;
            return false;
        }
        catch
        {
            xml.Position = startPos;
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static bool TryDeserializeSpanWithPlan(
        ReadOnlySpan<byte> utf8Xml, FastReadPlan plan, XmlSerializerOptions options, out object? value) =>
        TryDeserializeSpanWithPlan(utf8Xml, plan, options, expectedRootName: null, expectedRootNs: null, out value);

    private static bool TryDeserializeSpanWithPlan(
        ReadOnlySpan<byte> utf8Xml, FastReadPlan plan, XmlSerializerOptions options,
        string? expectedRootName, string? expectedRootNs, out object? value)
    {
        value = null;
        if (options.TypeDiscriminatorAttribute is not null && utf8Xml.IndexOf(":nil"u8) >= 0)
            return false;
        if (options.UseXsiTypeDiscriminator && ContainsPrefixedAttributeName(utf8Xml, ":type"u8))
            return false;
        if (options.PreservesReferences &&
            (ContainsPrefixedAttributeName(utf8Xml, ":Id"u8) || ContainsPrefixedAttributeName(utf8Xml, ":Ref"u8)))
            return false;
        if (utf8Xml is [0xEF, 0xBB, 0xBF, ..])
            utf8Xml = utf8Xml[3..];
        utf8Xml = utf8Xml.TrimStart(" \t\r\n"u8);
        if (utf8Xml.IsEmpty || utf8Xml[0] != (byte)'<')
            return false;

        var r = new FastXmlReader(utf8Xml);
        ReadOnlySpan<byte> rawRootName = r.SkipRootOpenTag();
        if (!r.TryResolveElementTag(rawRootName, out ReadOnlySpan<byte> rootName, out string? rootNs))
            return false;
        bool nameMatches = expectedRootName is null
            ? rootName.SequenceEqual(plan.RootNameUtf8)
            : FastXmlReader.IsName(rootName, expectedRootName);
        if (!nameMatches || !NamespaceEquals(rootNs, expectedRootNs ?? plan.RootNamespace))
            return false;

        if (r.HasAttributes && r.IsNilElement())
        {
            if (r.StructuralError || !r.TryConsumeNilElementBody() || !r.AtDocumentEnd())
                return false;
            value = null;
            return true;
        }
        if (r.StructuralError) return false;

        if (!ReadObjectDispatch(plan, ref r, out object? parsed) || r.StructuralError || !r.AtDocumentEnd())
            return false;

        value = parsed;
        return true;
    }

    private static bool ContainsPrefixedAttributeName(ReadOnlySpan<byte> utf8Xml, ReadOnlySpan<byte> colonLocalName)
    {
        int offset = 0;
        while (offset < utf8Xml.Length)
        {
            int rel = utf8Xml.Slice(offset).IndexOf(colonLocalName);
            if (rel < 0)
                return false;
            int after = offset + rel + colonLocalName.Length;
            while (after < utf8Xml.Length && Utf8XmlPrimitives.IsXmlSpace(utf8Xml[after]))
                after++;
            if (after < utf8Xml.Length && utf8Xml[after] == (byte)'=')
                return true;
            offset = after;
        }
        return false;
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static bool TryGetEligiblePlan(Type returnType, XmlSerializerOptions options, XmlTypeInfo? rootInfo, out FastReadPlan? plan, bool requireCachedPlan = false)
    {
        plan = null;
        if (!ReflectionFastCommon.CanUseFastReadOptions(options, out bool hasDataContractDateTimeOffsetConverter, out bool hasDataContractEnumConverter))
            return false;

        if (!ReflectionFastCommon.IsEligibleFastObjectType(returnType, options))
            return false;

        XmlTypeInfo info;
        if (rootInfo is not null && rootInfo.Type == returnType)
        {
            info = rootInfo;
        }
        else if (requireCachedPlan)
        {
            // Never invoke a custom resolver or factory before copying a mutable caller ReadOnlySpan<char>.
            if (!options.TryGetCachedTypeInfo(returnType, out XmlTypeInfo? cached))
                return false;
            info = cached;
        }
        else
        {
            info = options.GetTypeInfoCore(returnType);
        }
        if (!ReflectionFastCommon.IsEligibleFastTypeInfo(info, returnType, options, rootInfo))
            return false;

        bool allowNested = ReflectionFastCommon.AllowsNestedFastResolution(rootInfo, options, allowDataContractResolver: true);
        plan = GetOrBuildPlan(info, options, allowNested, visiting: null, hasDataContractEnumConverter);
        if (plan is null) return false;
        return ReflectionFastCommon.CanUseFastReadPlan(plan, options, allowNested, hasDataContractDateTimeOffsetConverter, hasDataContractEnumConverter);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastReadPlan? GetOrBuildPlan(XmlTypeInfo info, XmlSerializerOptions options, bool allowNested, HashSet<Type>? visiting, bool useDataContractEnums = false)
    {
        object? cached = Volatile.Read(ref info.FastReadPlan);
        if (cached is FastReadPlan existing)
        {
            if (existing.HasEnums && existing.UseDataContractEnums != useDataContractEnums)
                return BuildPlan(info, options, allowNested, visiting ?? new HashSet<Type>(), useDataContractEnums);
            return existing;
        }
        if (ReferenceEquals(cached, s_ineligibleSentinel)) return null;

        FastReadPlan? built = BuildPlan(info, options, allowNested, visiting ?? new HashSet<Type>(), useDataContractEnums);
        if (built is not null)
        {
            Volatile.Write(ref info.FastReadPlan, built);
        }
        else if (visiting is null && allowNested)
        {
            Volatile.Write(ref info.FastReadPlan, s_ineligibleSentinel);
        }
        return built;
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastReadPlan? BuildPlan(XmlTypeInfo info, XmlSerializerOptions options, bool allowNested, HashSet<Type> visiting, bool useDataContractEnums)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported) return null;
        Type type = info.Type;
        if (!ReflectionFastCommon.IsEligibleFastObjectType(type, options) ||
            !ReflectionFastCommon.IsEligibleFastTypeInfo(info, type, options, info, checkCallbacks: true) ||
            info.ConstructorParameterIndices is not null || info.UnmappedMemberHandling is not null ||
            info.CreateObject is null)
            return null;

        ConstructorInfo? ctor = type.GetConstructor(BindingFlags.Public | BindingFlags.Instance, binder: null, Type.EmptyTypes, modifiers: null);
        if (ctor is null || !IsDirectConstructorDelegate(info.CreateObject, ctor)) return null;
        foreach (ConstructorInfo candidate in type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        {
            if (candidate != ctor && candidate.IsDefined(typeof(XmlConstructorAttribute), inherit: false))
                return null;
        }
        if (!IsPureConstructor(ctor, new HashSet<Type>())) return null;

        if (!visiting.Add(type)) return null;
        try
        {
            string rootName = info.RootName.Name;
            string rootNs = info.RootName.Namespace;
            if (!ReflectionFastCommon.IsSafeName(rootName, out bool valid4e) || !ReflectionFastCommon.IsSafeNamespace(rootNs))
                return null;

            XmlPropertyInfo[] props = info.PropertyArray;
            if (props.Length > 64) return null;

            int requiredMaxDepth = 1;
            bool hasNestedChildren = false;
            bool hasDateTimeOffset = false;
            bool hasEnums = false;
            bool hasIsReference = info.IsReference;
            ulong requiredMask = 0;
            var attrs = new List<FastReadAttr>();
            var elems = new List<FastReadProp>();
            FastReadAttr? textProp = null;

            for (int i = 0; i < props.Length; i++)
            {
                XmlPropertyInfo p = props[i];
                if (p.IgnoreCondition == XmlIgnoreCondition.WhenReading) return null;
                if (p.ObjectCreationHandling == XmlObjectCreationHandling.Populate) return null;
                if (p.Converter is not null || !p.IsCollectionNullable || p.CollectionItemRules is not null) return null;
                if (p.Set is null) return null;

                PropertyInfo? autoProp = ResolvePureAutoSetter(type, p);
                if (autoProp is null) return null;

                if (p.IsRequired) requiredMask |= 1UL << i;

                if (p.Kind == XmlMemberKind.Attribute)
                {
                    if (p.NamespaceUri.Length != 0) return null;
                    if (!ReflectionFastCommon.IsSafeName(p.Name, out bool attr4e)) return null;
                    valid4e &= attr4e;
                    // XmlConverters (including DataContractEnumConverterFactory) apply only to XML elements;
                    // attributes and [XmlText] always use the standard Scalar codec.
                    FastScalarKind sk = ReflectionFastCommon.GetScalarKind(p.ActualType, useDataContractEnums: false);
                    if (sk == FastScalarKind.None) return null;
                    if (sk == FastScalarKind.DateTimeOffset) hasDateTimeOffset = true;
                    attrs.Add(new FastReadAttr(p.Name, sk, p.IsNullableValueType, p.ActualType, p.Set, autoProp, i));
                    continue;
                }

                if (p.Kind == XmlMemberKind.Text)
                {
                    if (textProp is not null || p.NamespaceUri.Length != 0 || p.IsRequired) return null;
                    FastScalarKind sk = ReflectionFastCommon.GetScalarKind(p.ActualType, useDataContractEnums: false);
                    if (sk == FastScalarKind.None) return null;
                    if (sk == FastScalarKind.DateTimeOffset) hasDateTimeOffset = true;
                    textProp = new FastReadAttr(p.Name, sk, p.IsNullableValueType, p.ActualType, p.Set, autoProp, i);
                    continue;
                }

                if (p.Kind != XmlMemberKind.Element) return null;
                if (!ReflectionFastCommon.IsSafeName(p.Name, out bool elem4e) || !ReflectionFastCommon.IsSafeNamespace(p.NamespaceUri)) return null;
                valid4e &= elem4e;

                FastScalarKind scalarKind = ReflectionFastCommon.GetScalarKind(p.ActualType, useDataContractEnums);
                if (scalarKind != FastScalarKind.None)
                {
                    if (p.IsUnwrappedCollection) return null;
                    if (scalarKind == FastScalarKind.DateTimeOffset) hasDateTimeOffset = true;
                    if (scalarKind is FastScalarKind.Enum or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum) hasEnums = true;
                    if (requiredMaxDepth < 2) requiredMaxDepth = 2;
                    elems.Add(new FastReadProp(FastPropKind.ScalarElement, scalarKind, p.IsNullableValueType,
                        p.Name, p.NamespaceUri, p.Set, autoProp, p.PropertyType, null, "Item", "", i));
                    continue;
                }

                Type propType = p.PropertyType;
                // Context-dependent scalars outside FastScalarKind (XmlQualifiedName, XmlExpandedName, custom-converter enums)
                // must never be misclassified as arrays or nested POCO objects.
                if (Scalar.IsSupported(propType) || Scalar.IsSupported(p.ActualType))
                    return null;

                if (propType.IsArray && propType.GetArrayRank() == 1)
                {
                    Type elemType = propType.GetElementType()!;
                    bool isUnwrapped = p.IsUnwrappedCollection;
                    string itemName = isUnwrapped ? p.Name : p.CollectionItemName ?? "Item";
                    string itemNs = isUnwrapped ? p.NamespaceUri : p.CollectionItemNamespace ?? "";
                    if (!ReflectionFastCommon.IsSafeName(itemName, out bool item4e) || !ReflectionFastCommon.IsSafeNamespace(itemNs)) return null;
                    valid4e &= item4e;

                    Type actualItem = Nullable.GetUnderlyingType(elemType) ?? elemType;
                    bool nullableItem = Nullable.GetUnderlyingType(elemType) is not null;
                    FastScalarKind itemScalar = ReflectionFastCommon.GetScalarKind(actualItem, useDataContractEnums);
                    if (itemScalar != FastScalarKind.None)
                    {
                        if (itemScalar == FastScalarKind.DateTimeOffset) hasDateTimeOffset = true;
                        if (itemScalar is FastScalarKind.Enum or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum) hasEnums = true;
                        int depthNeeded = isUnwrapped ? 2 : 3;
                        if (requiredMaxDepth < depthNeeded) requiredMaxDepth = depthNeeded;
                        elems.Add(new FastReadProp(FastPropKind.ScalarArray, itemScalar, nullableItem,
                            p.Name, p.NamespaceUri, p.Set, autoProp, elemType, null, itemName, itemNs, i, isUnwrapped));
                        continue;
                    }
                    if (!allowNested || Scalar.IsSupported(elemType) || Scalar.IsSupported(actualItem)) return null;
                    if (ReflectionFastCommon.IsEligibleNestedObjectType(elemType, options))
                    {
                        XmlTypeInfo? childInfo = ReflectionFastCommon.TryResolveChildTypeInfoNoSideEffects(elemType, options);
                        if (childInfo is null) return null;
                        FastReadPlan? cp = GetOrBuildPlan(childInfo, options, allowNested: true, visiting, useDataContractEnums);
                        if (cp is null) return null;
                        valid4e &= cp.ValidForFourthEdition;
                        hasNestedChildren = true;
                        hasDateTimeOffset |= cp.HasDateTimeOffset;
                        hasEnums |= cp.HasEnums;
                        hasIsReference |= cp.HasIsReference;
                        int depthNeeded = (isUnwrapped ? 1 : 2) + cp.RequiredMaxDepth;
                        if (requiredMaxDepth < depthNeeded) requiredMaxDepth = depthNeeded;
                        elems.Add(new FastReadProp(FastPropKind.NestedArray, FastScalarKind.None, false,
                            p.Name, p.NamespaceUri, p.Set, autoProp, elemType, cp, itemName, itemNs, i, isUnwrapped));
                        continue;
                    }
                    return null;
                }

                if (propType.IsGenericType && propType.GetGenericTypeDefinition() == typeof(List<>))
                {
                    Type elemType = propType.GetGenericArguments()[0];
                    bool isUnwrapped = p.IsUnwrappedCollection;
                    string itemName = isUnwrapped ? p.Name : p.CollectionItemName ?? "Item";
                    string itemNs = isUnwrapped ? p.NamespaceUri : p.CollectionItemNamespace ?? "";
                    if (!ReflectionFastCommon.IsSafeName(itemName, out bool item4e) || !ReflectionFastCommon.IsSafeNamespace(itemNs)) return null;
                    valid4e &= item4e;

                    Type actualItem = Nullable.GetUnderlyingType(elemType) ?? elemType;
                    bool nullableItem = Nullable.GetUnderlyingType(elemType) is not null;
                    FastScalarKind itemScalar = ReflectionFastCommon.GetScalarKind(actualItem, useDataContractEnums);
                    if (itemScalar != FastScalarKind.None)
                    {
                        if (itemScalar == FastScalarKind.DateTimeOffset) hasDateTimeOffset = true;
                        if (itemScalar is FastScalarKind.Enum or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum) hasEnums = true;
                        int depthNeeded = isUnwrapped ? 2 : 3;
                        if (requiredMaxDepth < depthNeeded) requiredMaxDepth = depthNeeded;
                        elems.Add(new FastReadProp(FastPropKind.ScalarList, itemScalar, nullableItem,
                            p.Name, p.NamespaceUri, p.Set, autoProp, elemType, null, itemName, itemNs, i, isUnwrapped));
                        continue;
                    }
                    if (!allowNested || Scalar.IsSupported(elemType) || Scalar.IsSupported(actualItem)) return null;
                    if (ReflectionFastCommon.IsEligibleNestedObjectType(elemType, options))
                    {
                        XmlTypeInfo? childInfo = ReflectionFastCommon.TryResolveChildTypeInfoNoSideEffects(elemType, options);
                        if (childInfo is null) return null;
                        FastReadPlan? cp = GetOrBuildPlan(childInfo, options, allowNested: true, visiting, useDataContractEnums);
                        if (cp is null) return null;
                        valid4e &= cp.ValidForFourthEdition;
                        hasNestedChildren = true;
                        hasDateTimeOffset |= cp.HasDateTimeOffset;
                        hasEnums |= cp.HasEnums;
                        hasIsReference |= cp.HasIsReference;
                        int depthNeeded = (isUnwrapped ? 1 : 2) + cp.RequiredMaxDepth;
                        if (requiredMaxDepth < depthNeeded) requiredMaxDepth = depthNeeded;
                        elems.Add(new FastReadProp(FastPropKind.NestedList, FastScalarKind.None, false,
                            p.Name, p.NamespaceUri, p.Set, autoProp, elemType, cp, itemName, itemNs, i, isUnwrapped));
                        continue;
                    }
                    return null;
                }

                if (p.IsUnwrappedCollection) return null;

                if (!allowNested) return null;
                if (ReflectionFastCommon.IsEligibleNestedObjectType(propType, options))
                {
                    XmlTypeInfo? childInfo = ReflectionFastCommon.TryResolveChildTypeInfoNoSideEffects(propType, options);
                    if (childInfo is null) return null;
                    FastReadPlan? cp = GetOrBuildPlan(childInfo, options, allowNested: true, visiting, useDataContractEnums);
                    if (cp is null) return null;
                    valid4e &= cp.ValidForFourthEdition;
                    hasNestedChildren = true;
                    hasDateTimeOffset |= cp.HasDateTimeOffset;
                    hasEnums |= cp.HasEnums;
                    hasIsReference |= cp.HasIsReference;
                    int depthNeeded = 1 + cp.RequiredMaxDepth;
                    if (requiredMaxDepth < depthNeeded) requiredMaxDepth = depthNeeded;
                    elems.Add(new FastReadProp(FastPropKind.NestedElement, FastScalarKind.None, false,
                        p.Name, p.NamespaceUri, p.Set, autoProp, propType, cp, "Item", "", i));
                    continue;
                }

                return null;
            }

            if (textProp is not null && elems.Count > 0) return null;

            return new FastReadPlan(type, ctor, info.CreateObject, rootName, rootNs, valid4e, requiredMaxDepth,
                hasNestedChildren, hasDateTimeOffset, hasEnums, useDataContractEnums, hasIsReference, requiredMask, textProp, attrs.ToArray(), elems.ToArray());
        }
        finally
        {
            visiting.Remove(type);
        }
    }
}
