using System.Buffers;
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text.Unicode;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml.Internal;

/// <summary>
/// Direct UTF-8 reflection and metadata deserialization engine (#458): reads directly from a UTF-8
/// span via <see cref="FastXmlReader"/> without virtual <see cref="CoreXmlReader"/> dispatch or
/// intermediate <c>XmlByteReader</c> copies, strictly gated on pure parameterless constructors and
/// compiler-generated auto-property setters so any fallback preserves the single-execution invariant.
/// Lazily compiles JIT-only <see cref="DynamicMethod"/> readers behind
/// <see cref="RuntimeFeature.IsDynamicCodeSupported"/>.
/// </summary>
internal static class ReflectionFastRead
{
    private const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";
    private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";
    private const NumberStyles UnsignedStyle = NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;
    private const NumberStyles DecimalStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;
    private static readonly object s_ineligibleSentinel = new();

    internal delegate bool CompiledObjectReader(FastReadPlan plan, ref FastXmlReader reader, out object? result);

    internal enum ScalarKind : byte
    {
        None = 0,
        String,
        Boolean,
        Byte,
        SByte,
        Int16,
        UInt16,
        Int32,
        UInt32,
        Int64,
        UInt64,
        Single,
        Double,
        Decimal,
        Guid,
        DateTime,
        DateTimeOffset,
        TimeSpan
    }

    internal enum PropKind : byte
    {
        ScalarElement,
        NestedElement,
        ScalarArray,
        ScalarList,
        NestedArray,
        NestedList
    }

    internal sealed class FastReadPlan
    {
        internal readonly Type Type;
        internal readonly ConstructorInfo Ctor;
        internal readonly Func<object> CreateObject;
        internal readonly byte[] RootNameUtf8;
        internal readonly string RootNamespace;
        internal readonly bool ValidForFourthEdition;
        internal readonly int RequiredMaxDepth;
        internal readonly bool HasAttributes;
        internal readonly bool HasNestedChildren;
        internal readonly ulong RequiredMask;
        internal readonly FastReadAttr[] Attributes;
        internal readonly FastReadProp[] Elements;
        internal readonly byte[][] ElementNames;
        internal readonly FastReadPlan?[] ChildPlans;
        internal int HitCount;
        internal volatile CompiledObjectReader? CompiledReader;
        internal int CompilationState;

        internal FastReadPlan(
            Type type, ConstructorInfo ctor, Func<object> createObject,
            string rootName, string rootNamespace, bool valid4e, int requiredMaxDepth,
            bool hasNestedChildren, ulong requiredMask, FastReadAttr[] attributes, FastReadProp[] elements)
        {
            Type = type;
            Ctor = ctor;
            CreateObject = createObject;
            RootNameUtf8 = Encoding.UTF8.GetBytes(rootName);
            RootNamespace = rootNamespace;
            ValidForFourthEdition = valid4e;
            RequiredMaxDepth = requiredMaxDepth;
            HasAttributes = attributes.Length > 0;
            HasNestedChildren = hasNestedChildren;
            RequiredMask = requiredMask;
            Attributes = attributes;
            Elements = elements;
            ElementNames = new byte[elements.Length][];
            ChildPlans = new FastReadPlan?[elements.Length];
            for (int i = 0; i < elements.Length; i++)
            {
                ElementNames[i] = elements[i].NameUtf8;
                ChildPlans[i] = elements[i].ChildPlan;
            }
        }
    }

    internal sealed class FastReadAttr
    {
        internal readonly string Name;
        internal readonly ScalarKind Scalar;
        internal readonly bool IsNullableValueType;
        internal readonly Action<object, object?> Setter;
        internal readonly PropertyInfo AutoProp;
        internal readonly int PropIndex;

        internal FastReadAttr(string name, ScalarKind scalar, bool isNullable, Action<object, object?> setter, PropertyInfo autoProp, int propIndex)
        {
            Name = name;
            Scalar = scalar;
            IsNullableValueType = isNullable;
            Setter = setter;
            AutoProp = autoProp;
            PropIndex = propIndex;
        }
    }

    internal sealed class FastReadProp
    {
        internal readonly PropKind Kind;
        internal readonly ScalarKind Scalar;
        internal readonly bool IsNullableValueType;
        internal readonly byte[] NameUtf8;
        internal readonly string NamespaceUri;
        internal readonly Action<object, object?> Setter;
        internal readonly PropertyInfo AutoProp;
        internal readonly Type ItemType;
        internal readonly FastReadPlan? ChildPlan;
        internal readonly byte[] ItemNameUtf8;
        internal readonly string ItemNamespace;
        internal readonly int PropIndex;

        internal FastReadProp(
            PropKind kind, ScalarKind scalar, bool isNullable,
            string name, string namespaceUri,
            Action<object, object?> setter, PropertyInfo autoProp,
            Type itemType, FastReadPlan? childPlan,
            string itemName, string itemNamespace, int propIndex)
        {
            Kind = kind;
            Scalar = scalar;
            IsNullableValueType = isNullable;
            NameUtf8 = Encoding.UTF8.GetBytes(name);
            NamespaceUri = namespaceUri;
            Setter = setter;
            AutoProp = autoProp;
            ItemType = itemType;
            ChildPlan = childPlan;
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

        // Strip optional UTF-8 BOM and leading XML whitespace.
        int start = 0;
        if (utf8Xml.Length >= 3 && utf8Xml[0] == 0xEF && utf8Xml[1] == 0xBB && utf8Xml[2] == 0xBF)
            start = 3;
        while (start < utf8Xml.Length && utf8Xml[start] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            start++;
        if (start >= utf8Xml.Length || utf8Xml[start] != (byte)'<')
            return false;
        if (start > 0) utf8Xml = utf8Xml.Slice(start);

        var r = new FastXmlReader(utf8Xml);
        ReadOnlySpan<byte> rootName = r.SkipRootOpenTag();
        if (r.StructuralError || r.HasNamespacePrefix ||
            !rootName.SequenceEqual(plan!.RootNameUtf8) ||
            !NamespaceEquals(r.NamespaceUri, plan.RootNamespace))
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
            return TryDeserializeSpanWithPlan(buf.Slice(0, written), plan!, out value);
        }

        int maxBytes = Encoding.UTF8.GetMaxByteCount(xml.Length);
        byte[] rented = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            if (Utf8.FromUtf16(xml, rented, out _, out int written, replaceInvalidSequences: false) != OperationStatus.Done)
                return false;
            return TryDeserializeSpanWithPlan(rented.AsSpan(0, written), plan!, out value);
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
            return false;

        if (xml.GetType() == typeof(MemoryStream) && ((MemoryStream)xml).TryGetBuffer(out ArraySegment<byte> seg))
        {
            var ms = (MemoryStream)xml;
            long pos = ms.Position;
            if (pos < 0 || pos >= seg.Count) return false;
            int len = seg.Count - (int)pos;
            if (len > options.MaxCharactersInDocument) return false;
            if (!TryDeserializeSpanWithPlan(seg.AsSpan((int)pos, len), plan!, out value))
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
        byte[] rented = ArrayPool<byte>.Shared.Rent(expected);
        try
        {
            int total = 0;
            while (total < expected)
            {
                int read = xml.Read(rented, total, expected - total);
                if (read == 0) break;
                total += read;
            }
            if (TryDeserializeSpanWithPlan(rented.AsSpan(0, total), plan!, out value))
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

    private static bool TryDeserializeSpanWithPlan(ReadOnlySpan<byte> utf8Xml, FastReadPlan plan, out object? value)
    {
        value = null;
        int start = 0;
        if (utf8Xml.Length >= 3 && utf8Xml[0] == 0xEF && utf8Xml[1] == 0xBB && utf8Xml[2] == 0xBF)
            start = 3;
        while (start < utf8Xml.Length && utf8Xml[start] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            start++;
        if (start >= utf8Xml.Length || utf8Xml[start] != (byte)'<')
            return false;
        if (start > 0) utf8Xml = utf8Xml.Slice(start);

        var r = new FastXmlReader(utf8Xml);
        ReadOnlySpan<byte> rootName = r.SkipRootOpenTag();
        if (r.StructuralError || r.HasNamespacePrefix ||
            !rootName.SequenceEqual(plan.RootNameUtf8) ||
            !NamespaceEquals(r.NamespaceUri, plan.RootNamespace))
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

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static bool TryGetEligiblePlan(Type returnType, XmlSerializerOptions options, XmlTypeInfo? rootInfo, out FastReadPlan? plan, bool requireCachedPlan = false)
    {
        plan = null;
        if (options.Converters.Count != 0 ||
            options.PropertyNameCaseInsensitive ||
            options.UseXsiTypeDiscriminator ||
            options.UseCollectionPropertyNameAsItemName ||
            options.RespectNullableAnnotations ||
            options.RespectRequiredConstructorParameters ||
            options.UnmappedMemberHandling != XmlUnmappedMemberHandling.Skip ||
            options.MaxDepth != 64 ||
            options.AllowDtd)
            return false;

        if (!returnType.IsClass || returnType == typeof(object) || returnType.IsAbstract ||
            Scalar.IsSupported(returnType) || typeof(IEnumerable).IsAssignableFrom(returnType))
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
        if (info.PolymorphicBase is not null) return false;

        bool allowNested = rootInfo is null &&
            options.TypeInfoResolver is null or ReflectionXmlTypeInfoResolver or XmlSerializerContext;
        plan = GetOrBuildPlan(info, options, allowNested, visiting: null);
        if (plan is null) return false;
        if (plan.HasNestedChildren && !allowNested) return false;
        if (options.MaxDepth < plan.RequiredMaxDepth) return false;
        if (options.XmlEdition == Xml10Edition.Fourth && !plan.ValidForFourthEdition) return false;
        return true;
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastReadPlan? GetOrBuildPlan(XmlTypeInfo info, XmlSerializerOptions options, bool allowNested, HashSet<Type>? visiting)
    {
        object? cached = Volatile.Read(ref info.FastReadPlan);
        if (cached is FastReadPlan existing) return existing;
        if (ReferenceEquals(cached, s_ineligibleSentinel)) return null;

        FastReadPlan? built = BuildPlan(info, options, allowNested, visiting ?? new HashSet<Type>());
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
    private static XmlTypeInfo? TryResolveChildTypeInfoNoSideEffects(Type childType, XmlSerializerOptions options)
    {
        if (options.TryGetCachedTypeInfo(childType, out XmlTypeInfo? cached))
            return cached;
        if (options.TypeInfoResolver is XmlSerializerContext ctx)
        {
            try { return ctx.GetTypeInfo(childType); }
            catch { return null; }
        }
        if (options.TypeInfoResolver is null)
        {
            if (!XmlSerializerOptions.IsReflectionContractDiscoveryEnabled) return null;
            try { return ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(childType); }
            catch { return null; }
        }
        if (options.TypeInfoResolver is ReflectionXmlTypeInfoResolver r)
        {
            try { return r.GetTypeInfo(childType); }
            catch { return null; }
        }
        return null;
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastReadPlan? BuildPlan(XmlTypeInfo info, XmlSerializerOptions options, bool allowNested, HashSet<Type> visiting)
    {
        Type type = info.Type;
        if (!type.IsClass || type == typeof(object) || type.IsAbstract ||
            info.PolymorphicBase is not null || info.HasCallbacks ||
            info.ConstructorParameterIndices is not null || info.UnmappedMemberHandling is not null ||
            info.CreateObject is null ||
            Scalar.IsSupported(type) || typeof(IEnumerable).IsAssignableFrom(type))
            return null;

        ConstructorInfo? ctor = type.GetConstructor(BindingFlags.Public | BindingFlags.Instance, binder: null, Type.EmptyTypes, modifiers: null);
        if (ctor is null || !IsDirectConstructorDelegate(info.CreateObject, ctor)) return null;
        if (!IsPureConstructor(ctor, new HashSet<Type>())) return null;

        if (!visiting.Add(type)) return null;
        try
        {
            string rootName = info.RootName.Name;
            string rootNs = info.RootName.Namespace;
            if (!IsSafeName(rootName, out bool valid4e) || !IsSafeNamespace(rootNs))
                return null;

            XmlPropertyInfo[] props = info.PropertyArray;
            if (props.Length > 64) return null;

            int requiredMaxDepth = 1;
            bool hasNestedChildren = false;
            ulong requiredMask = 0;
            var attrs = new List<FastReadAttr>();
            var elems = new List<FastReadProp>();

            for (int i = 0; i < props.Length; i++)
            {
                XmlPropertyInfo p = props[i];
                if (p.IgnoreCondition == XmlIgnoreCondition.WhenReading) return null;
                if (p.ObjectCreationHandling == XmlObjectCreationHandling.Populate) return null;
                if (p.Set is null) return null;

                PropertyInfo? autoProp = ResolvePureAutoSetter(type, p);
                if (autoProp is null) return null;

                if (p.IsRequired) requiredMask |= 1UL << i;

                if (p.Kind == XmlMemberKind.Attribute)
                {
                    if (p.NamespaceUri.Length != 0) return null;
                    if (!IsSafeName(p.Name, out bool attr4e)) return null;
                    valid4e &= attr4e;
                    ScalarKind sk = GetScalarKind(p.ActualType);
                    if (sk == ScalarKind.None) return null;
                    attrs.Add(new FastReadAttr(p.Name, sk, p.IsNullableValueType, p.Set, autoProp, i));
                    continue;
                }

                if (p.Kind != XmlMemberKind.Element) return null;
                if (!IsSafeName(p.Name, out bool elem4e) || !IsSafeNamespace(p.NamespaceUri)) return null;
                valid4e &= elem4e;

                ScalarKind scalarKind = GetScalarKind(p.ActualType);
                if (scalarKind != ScalarKind.None)
                {
                    if (requiredMaxDepth < 2) requiredMaxDepth = 2;
                    elems.Add(new FastReadProp(PropKind.ScalarElement, scalarKind, p.IsNullableValueType,
                        p.Name, p.NamespaceUri, p.Set, autoProp, p.PropertyType, null, "Item", "", i));
                    continue;
                }

                Type propType = p.PropertyType;
                // Built-in scalars outside ScalarKind (byte[], Uri, DateOnly, TimeOnly, Half, Memory<byte>, enums)
                // must never be misclassified as arrays or nested POCO objects.
                if (Scalar.IsSupported(propType) || Scalar.IsSupported(p.ActualType))
                    return null;

                if (propType.IsArray && propType.GetArrayRank() == 1)
                {
                    Type elemType = propType.GetElementType()!;
                    string itemName = p.CollectionItemName ?? "Item";
                    string itemNs = p.CollectionItemNamespace ?? "";
                    if (!IsSafeName(itemName, out bool item4e) || !IsSafeNamespace(itemNs)) return null;
                    valid4e &= item4e;

                    Type actualItem = Nullable.GetUnderlyingType(elemType) ?? elemType;
                    bool nullableItem = Nullable.GetUnderlyingType(elemType) is not null;
                    ScalarKind itemScalar = GetScalarKind(actualItem);
                    if (itemScalar != ScalarKind.None)
                    {
                        if (requiredMaxDepth < 3) requiredMaxDepth = 3;
                        elems.Add(new FastReadProp(PropKind.ScalarArray, itemScalar, nullableItem,
                            p.Name, p.NamespaceUri, p.Set, autoProp, elemType, null, itemName, itemNs, i));
                        continue;
                    }
                    if (!allowNested || Scalar.IsSupported(elemType) || Scalar.IsSupported(actualItem)) return null;
                    if (elemType.IsClass && elemType != typeof(object) && !elemType.IsAbstract && !typeof(IEnumerable).IsAssignableFrom(elemType))
                    {
                        XmlTypeInfo? childInfo = TryResolveChildTypeInfoNoSideEffects(elemType, options);
                        if (childInfo is null) return null;
                        FastReadPlan? cp = GetOrBuildPlan(childInfo, options, allowNested: true, visiting);
                        if (cp is null) return null;
                        valid4e &= cp.ValidForFourthEdition;
                        hasNestedChildren = true;
                        int depthNeeded = 2 + cp.RequiredMaxDepth;
                        if (requiredMaxDepth < depthNeeded) requiredMaxDepth = depthNeeded;
                        elems.Add(new FastReadProp(PropKind.NestedArray, ScalarKind.None, false,
                            p.Name, p.NamespaceUri, p.Set, autoProp, elemType, cp, itemName, itemNs, i));
                        continue;
                    }
                    return null;
                }

                if (propType.IsGenericType && propType.GetGenericTypeDefinition() == typeof(List<>))
                {
                    Type elemType = propType.GetGenericArguments()[0];
                    string itemName = p.CollectionItemName ?? "Item";
                    string itemNs = p.CollectionItemNamespace ?? "";
                    if (!IsSafeName(itemName, out bool item4e) || !IsSafeNamespace(itemNs)) return null;
                    valid4e &= item4e;

                    Type actualItem = Nullable.GetUnderlyingType(elemType) ?? elemType;
                    bool nullableItem = Nullable.GetUnderlyingType(elemType) is not null;
                    ScalarKind itemScalar = GetScalarKind(actualItem);
                    if (itemScalar != ScalarKind.None)
                    {
                        if (requiredMaxDepth < 3) requiredMaxDepth = 3;
                        elems.Add(new FastReadProp(PropKind.ScalarList, itemScalar, nullableItem,
                            p.Name, p.NamespaceUri, p.Set, autoProp, elemType, null, itemName, itemNs, i));
                        continue;
                    }
                    if (!allowNested || Scalar.IsSupported(elemType) || Scalar.IsSupported(actualItem)) return null;
                    if (elemType.IsClass && elemType != typeof(object) && !elemType.IsAbstract && !typeof(IEnumerable).IsAssignableFrom(elemType))
                    {
                        XmlTypeInfo? childInfo = TryResolveChildTypeInfoNoSideEffects(elemType, options);
                        if (childInfo is null) return null;
                        FastReadPlan? cp = GetOrBuildPlan(childInfo, options, allowNested: true, visiting);
                        if (cp is null) return null;
                        valid4e &= cp.ValidForFourthEdition;
                        hasNestedChildren = true;
                        int depthNeeded = 2 + cp.RequiredMaxDepth;
                        if (requiredMaxDepth < depthNeeded) requiredMaxDepth = depthNeeded;
                        elems.Add(new FastReadProp(PropKind.NestedList, ScalarKind.None, false,
                            p.Name, p.NamespaceUri, p.Set, autoProp, elemType, cp, itemName, itemNs, i));
                        continue;
                    }
                    return null;
                }

                if (!allowNested) return null;
                if (propType.IsClass && propType != typeof(object) && !propType.IsAbstract && !typeof(IEnumerable).IsAssignableFrom(propType))
                {
                    XmlTypeInfo? childInfo = TryResolveChildTypeInfoNoSideEffects(propType, options);
                    if (childInfo is null) return null;
                    FastReadPlan? cp = GetOrBuildPlan(childInfo, options, allowNested: true, visiting);
                    if (cp is null) return null;
                    valid4e &= cp.ValidForFourthEdition;
                    hasNestedChildren = true;
                    int depthNeeded = 1 + cp.RequiredMaxDepth;
                    if (requiredMaxDepth < depthNeeded) requiredMaxDepth = depthNeeded;
                    elems.Add(new FastReadProp(PropKind.NestedElement, ScalarKind.None, false,
                        p.Name, p.NamespaceUri, p.Set, autoProp, propType, cp, "Item", "", i));
                    continue;
                }

                return null;
            }

            return new FastReadPlan(type, ctor, info.CreateObject, rootName, rootNs, valid4e, requiredMaxDepth,
                hasNestedChildren, requiredMask, attrs.ToArray(), elems.ToArray());
        }
        finally
        {
            visiting.Remove(type);
        }
    }

    // -------------------------------------------------------------------------
    // Runtime Purity Verification (Single-Execution Invariant)
    // -------------------------------------------------------------------------

    private static bool IsDirectConstructorDelegate(Func<object> del, ConstructorInfo expectedCtor)
    {
        // ReflectionXmlTypeInfoResolver owns its own internal Activator/NewExpression factory.
        Type? decl = del.Method.DeclaringType;
        if (decl is not null && decl.Assembly == typeof(ReflectionFastRead).Assembly)
            return true;
        // For generated contexts (e.g. MetadataContext), verify the delegate IL is strictly `static () => new T()`
        // so a hand-written XmlSerializerContext custom factory with side effects can never be bypassed or double-run.
        if (del.Target is not null) return false;
        byte[]? il = del.Method.GetMethodBody()?.GetILAsByteArray();
        if (il is null || il.Length < 6) return false;
        int i = 0;
        while (i < il.Length && il[i] == 0x00) i++; // nop
        if (i + 5 > il.Length || il[i++] != 0x73) return false; // newobj
        int token = BitConverter.ToInt32(il, i); i += 4;
        try
        {
            if (del.Method.Module.ResolveMethod(token) != expectedCtor) return false;
        }
        catch
        {
            return false;
        }
        while (i < il.Length && il[i] == 0x00) i++; // nop
        return i + 1 == il.Length && il[i] == 0x2A; // ret
    }

    private static PropertyInfo? ResolvePureAutoSetter(Type ownerType, XmlPropertyInfo p)
    {
        if (p.ClrProperty is { SetMethod: { } sm } direct)
        {
            return sm.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) ? direct : null;
        }
        // For source-generated MetadataContext (no ClrProperty), extract the exact target setter MethodInfo
        // directly from the static delegate's IL (`static (o, v) => ((T)o).Prop = (P)v!`) so hand-written
        // XmlSerializerContext custom lambdas and [XmlIgnore]/shadowed properties can never be bypassed.
        if (p.Set is null || p.Set.Target is not null) return null;
        MethodInfo? calledSetter = TryExtractDirectAutoSetter(p.Set.Method, ownerType, p.PropertyType);
        if (calledSetter is null || !calledSetter.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
            return null;
        foreach (PropertyInfo candidate in ownerType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (candidate.SetMethod == calledSetter)
                return candidate;
        }
        return null;
    }

    private static MethodInfo? TryExtractDirectAutoSetter(MethodInfo delMethod, Type ownerType, Type propType)
    {
        byte[]? il = delMethod.GetMethodBody()?.GetILAsByteArray();
        if (il is null || il.Length < 12) return null;
        Module module = delMethod.Module;
        int i = 0;
        while (i < il.Length && il[i] == 0x00) i++; // nop
        if (i >= il.Length || il[i++] != 0x02) return null; // ldarg.0
        if (i + 5 > il.Length || il[i++] != 0x74) return null; // castclass T
        int castToken = BitConverter.ToInt32(il, i); i += 4;
        try { if (module.ResolveType(castToken) != ownerType) return null; }
        catch { return null; }
        if (i >= il.Length || il[i++] != 0x03) return null; // ldarg.1
        // Expect unbox.any (0xA5) for value types or castclass (0x74) for reference types (omitted only if propType == typeof(object))
        if (i < il.Length && (il[i] == 0xA5 || il[i] == 0x74))
        {
            if (i + 5 > il.Length) return null;
            i++;
            int valToken = BitConverter.ToInt32(il, i); i += 4;
            try { if (module.ResolveType(valToken) != propType) return null; }
            catch { return null; }
        }
        else if (propType != typeof(object))
        {
            return null;
        }
        if (i + 5 > il.Length || (il[i] != 0x6F && il[i] != 0x28)) return null; // callvirt or call
        i++;
        int callToken = BitConverter.ToInt32(il, i); i += 4;
        MethodBase? target;
        try { target = module.ResolveMethod(callToken); }
        catch { return null; }
        if (target is not MethodInfo setter || setter.IsStatic || setter.ReturnType != typeof(void))
            return null;
        ParameterInfo[] pars = setter.GetParameters();
        if (pars.Length != 1 || pars[0].ParameterType != propType || setter.DeclaringType is null || !setter.DeclaringType.IsAssignableFrom(ownerType))
            return null;
        while (i < il.Length && il[i] == 0x00) i++; // nop
        if (i + 1 != il.Length || il[i] != 0x2A) return null; // ret
        return setter;
    }

    /// <summary>
    /// Verifies that <paramref name="ctor"/> contains only side-effect-free field/auto-property initialization
    /// (no arbitrary calls, static writes, branches, or throws) so discarding a partially-read instance on
    /// fallback never violates the single-execution invariant.
    /// </summary>
    private static bool IsPureConstructor(ConstructorInfo ctor, HashSet<Type> ctorVisiting)
    {
        Type? ownerType = ctor.DeclaringType;
        if (ownerType is null || !ctorVisiting.Add(ownerType)) return false;
        try
        {
            MethodBody? body = ctor.GetMethodBody();
            byte[]? il = body?.GetILAsByteArray();
            if (il is null || il.Length == 0) return false;
            Module module = ctor.Module;
            Type[] typeArgs = ownerType.IsGenericType ? ownerType.GetGenericArguments() : Type.EmptyTypes;

            int i = 0;
            while (i < il.Length)
            {
                byte op = il[i++];
                switch (op)
                {
                    case 0x00: // nop
                    case 0x02: // ldarg.0
                    case 0x06: // ldloc.0
                    case 0x07: // ldloc.1
                    case 0x08: // ldloc.2
                    case 0x09: // ldloc.3
                    case 0x0A: // stloc.0
                    case 0x0B: // stloc.1
                    case 0x0C: // stloc.2
                    case 0x0D: // stloc.3
                    case 0x14: // ldnull
                    case 0x15: // ldc.i4.m1
                    case 0x16: // ldc.i4.0
                    case 0x17: // ldc.i4.1
                    case 0x18: // ldc.i4.2
                    case 0x19: // ldc.i4.3
                    case 0x1A: // ldc.i4.4
                    case 0x1B: // ldc.i4.5
                    case 0x1C: // ldc.i4.6
                    case 0x1D: // ldc.i4.7
                    case 0x1E: // ldc.i4.8
                    case 0x25: // dup
                    case 0x26: // pop
                    case 0x2A: // ret
                        break;

                    case 0x11: // ldloc.s
                    case 0x12: // ldloca.s
                    case 0x13: // stloc.s
                    case 0x1F: // ldc.i4.s
                        i += 1;
                        break;

                    case 0x20: // ldc.i4
                    case 0x22: // ldc.r4
                    case 0x72: // ldstr
                    case 0x8D: // newarr
                        i += 4;
                        break;

                    case 0x21: // ldc.i8
                    case 0x23: // ldc.r8
                        i += 8;
                        break;

                    case 0x7D: // stfld
                    {
                        if (i + 4 > il.Length) return false;
                        int token = BitConverter.ToInt32(il, i);
                        i += 4;
                        FieldInfo? field = ResolveFieldSafe(module, token, typeArgs);
                        if (field is null || field.DeclaringType != ownerType) return false;
                        break;
                    }

                    case 0x7E: // ldsfld
                    {
                        if (i + 4 > il.Length) return false;
                        int token = BitConverter.ToInt32(il, i);
                        i += 4;
                        FieldInfo? field = ResolveFieldSafe(module, token, typeArgs);
                        if (field is null || !field.IsInitOnly) return false;
                        Type? dt = field.DeclaringType;
                        if (dt != typeof(string) && dt != typeof(Guid) && dt != typeof(TimeSpan) && dt != typeof(DateTime) && dt != typeof(DateTimeOffset))
                            return false;
                        break;
                    }

                    case 0x28: // call
                    {
                        if (i + 4 > il.Length) return false;
                        int token = BitConverter.ToInt32(il, i);
                        i += 4;
                        MethodBase? target = ResolveMethodSafe(module, token, typeArgs);
                        if (target is null) return false;
                        if (target is ConstructorInfo baseCtor)
                        {
                            if (baseCtor.DeclaringType == typeof(object)) break;
                            if (baseCtor.DeclaringType == ownerType.BaseType && baseCtor.GetParameters().Length == 0 &&
                                IsPureConstructor(baseCtor, ctorVisiting))
                                break;
                            return false;
                        }
                        if (target.DeclaringType == typeof(Array) && string.Equals(target.Name, nameof(Array.Empty), StringComparison.Ordinal))
                            break;
                        return false;
                    }

                    case 0x73: // newobj
                    {
                        if (i + 4 > il.Length) return false;
                        int token = BitConverter.ToInt32(il, i);
                        i += 4;
                        MethodBase? target = ResolveMethodSafe(module, token, typeArgs);
                        if (target is not ConstructorInfo targetCtor) return false;
                        Type? dt = targetCtor.DeclaringType;
                        if (dt is null) return false;
                        if (dt.IsGenericType && dt.GetGenericTypeDefinition() == typeof(List<>)) break;
                        if (dt == typeof(decimal) || dt == typeof(DateTime) || dt == typeof(DateTimeOffset) || dt == typeof(TimeSpan) || dt == typeof(Guid)) break;
                        if (dt.IsClass && targetCtor.GetParameters().Length == 0 && IsPureConstructor(targetCtor, ctorVisiting))
                            break;
                        return false;
                    }

                    case 0xFE: // two-byte prefix
                    {
                        if (i >= il.Length) return false;
                        byte op2 = il[i++];
                        if (op2 == 0x15) // initobj
                        {
                            i += 4;
                            break;
                        }
                        return false;
                    }

                    default:
                        return false;
                }
            }
            return i == il.Length;
        }
        finally
        {
            ctorVisiting.Remove(ownerType);
        }
    }

    private static MethodBase? ResolveMethodSafe(Module module, int token, Type[] typeArgs)
    {
        try { return module.ResolveMethod(token, typeArgs, Type.EmptyTypes); }
        catch { return null; }
    }

    private static FieldInfo? ResolveFieldSafe(Module module, int token, Type[] typeArgs)
    {
        try { return module.ResolveField(token, typeArgs, Type.EmptyTypes); }
        catch { return null; }
    }

    // -------------------------------------------------------------------------
    // Object Dispatch & Interpreted Reader
    // -------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ReadObjectDispatch(FastReadPlan plan, ref FastXmlReader r, out object? result)
    {
        CompiledObjectReader? compiled = plan.CompiledReader;
        if (compiled is not null)
            return compiled(plan, ref r, out result);

        if (Volatile.Read(ref plan.CompilationState) == 0 && RuntimeFeature.IsDynamicCodeSupported && Interlocked.Increment(ref plan.HitCount) >= 2)
        {
            compiled = TryEnsureCompiledReader(plan);
            if (compiled is not null)
                return compiled(plan, ref r, out result);
        }
        return ReadObjectInterpreted(plan, ref r, out result);
    }

    private static bool ReadObjectInterpreted(FastReadPlan plan, ref FastXmlReader r, out object? result)
    {
        result = null;
        object obj = plan.CreateObject();
        ulong seenMask = 0;

        if (plan.HasAttributes && r.HasAttributes)
        {
            FastReadAttr[] attrs = plan.Attributes;
            for (int i = 0; i < attrs.Length; i++)
            {
                FastReadAttr a = attrs[i];
                string? raw = r.ReadAttribute(a.Name);
                if (r.StructuralError) return false;
                if (raw is null) continue;
                if (!TryParseScalarText(a.Scalar, raw, out object? parsed)) return false;
                a.Setter(obj, parsed);
                seenMask |= 1UL << a.PropIndex;
            }
        }

        if (!r.IsSelfClosing)
        {
            FastReadProp[] elems = plan.Elements;
            while (true)
            {
                if (!r.NextTag(out ReadOnlySpan<byte> tagName))
                {
                    if (tagName.Length == 0 || r.StructuralError) return false;
                    break;
                }
                if (r.StructuralError || r.HasNamespacePrefix) return false;
                FastReadProp? matched = MatchElement(elems, tagName, r.NamespaceUri);
                if (matched is null)
                {
                    if (!r.TrySkipElement(tagName)) return false;
                    continue;
                }
                ulong bit = 1UL << matched.PropIndex;
                if ((seenMask & bit) != 0) return false; // Duplicate member -> decline for exact diagnostic.
                seenMask |= bit;

                if (!ReadPropertyInterpreted(matched, obj, ref r)) return false;
            }
        }

        if ((seenMask & plan.RequiredMask) != plan.RequiredMask) return false;
        result = obj;
        return true;
    }

    private static FastReadProp? MatchElement(FastReadProp[] elems, ReadOnlySpan<byte> tagName, string? currentNs)
    {
        for (int i = 0; i < elems.Length; i++)
        {
            FastReadProp p = elems[i];
            if (tagName.SequenceEqual(p.NameUtf8) && NamespaceEquals(currentNs, p.NamespaceUri))
                return p;
        }
        return null;
    }

    private static bool ReadPropertyInterpreted(FastReadProp p, object target, ref FastXmlReader r)
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            if (r.StructuralError) return false;
            if (p.Kind == PropKind.ScalarElement && p.Scalar != ScalarKind.String && !p.IsNullableValueType)
                return false;
            if (!r.TryConsumeNilElementBody()) return false;
            p.Setter(target, null);
            return true;
        }
        if (r.StructuralError) return false;

        if (p.Kind == PropKind.ScalarElement)
        {
            if (!TryReadScalarElementBoxed(p.Scalar, ref r, out object? val)) return false;
            p.Setter(target, val);
            return true;
        }

        if (p.Kind == PropKind.NestedElement)
        {
            if (!ReadObjectDispatch(p.ChildPlan!, ref r, out object? child)) return false;
            p.Setter(target, child);
            return true;
        }

        if (p.Kind == PropKind.ScalarArray)
        {
            if (!TryReadScalarArrayBoxed(p, ref r, out object? arr)) return false;
            p.Setter(target, arr);
            return true;
        }

        if (p.Kind == PropKind.ScalarList)
        {
            if (!TryReadScalarListBoxed(p, ref r, out object? list)) return false;
            p.Setter(target, list);
            return true;
        }

        if (p.Kind == PropKind.NestedArray)
        {
            if (!TryReadNestedArrayBoxed(p, ref r, out object? arr)) return false;
            p.Setter(target, arr);
            return true;
        }

        // NestedList
        if (!TryReadNestedListBoxed(p, ref r, out object? nlist)) return false;
        p.Setter(target, nlist);
        return true;
    }

    // -------------------------------------------------------------------------
    // JIT-Only DynamicMethod Compiled Object Reader
    // -------------------------------------------------------------------------

    private static readonly MethodInfo s_nextTag = typeof(FastXmlReader).GetMethod(nameof(FastXmlReader.NextTag))!;
    private static readonly MethodInfo s_getIsSelfClosing = typeof(FastXmlReader).GetProperty(nameof(FastXmlReader.IsSelfClosing))!.GetMethod!;
    private static readonly MethodInfo s_getStructuralError = typeof(FastXmlReader).GetProperty(nameof(FastXmlReader.StructuralError))!.GetMethod!;
    private static readonly MethodInfo s_getHasNamespacePrefix = typeof(FastXmlReader).GetProperty(nameof(FastXmlReader.HasNamespacePrefix))!.GetMethod!;
    private static readonly MethodInfo s_getNamespaceUri = typeof(FastXmlReader).GetProperty(nameof(FastXmlReader.NamespaceUri))!.GetMethod!;
    private static readonly MethodInfo s_trySkipElement = typeof(FastXmlReader).GetMethod(nameof(FastXmlReader.TrySkipElement))!;
    private static readonly MethodInfo s_spanSeqEqual = typeof(ReflectionFastRead).GetMethod(nameof(SpanEqualsBytes), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_spanIsEmpty = typeof(ReadOnlySpan<byte>).GetProperty(nameof(ReadOnlySpan<byte>.IsEmpty))!.GetMethod!;
    private static readonly MethodInfo s_nsEquals = typeof(ReflectionFastRead).GetMethod(nameof(NamespaceEquals), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readAttrsHelper = typeof(ReflectionFastRead).GetMethod(nameof(ReadAttributesHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readStringElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadStringElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readBoolElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadBoolElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readInt32Elem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadInt32Elem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readInt64Elem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadInt64Elem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readDoubleElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadDoubleElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readSingleElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadSingleElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readDecimalElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadDecimalElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readDateTimeElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadDateTimeElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readDateTimeOffsetElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadDateTimeOffsetElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readGuidElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadGuidElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readStringArrayElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadStringArrayElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNestedElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNestedElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_readNestedListElem = typeof(ReflectionFastRead).GetMethod(nameof(TryReadNestedListElem), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly FieldInfo s_elementNamesField = typeof(FastReadPlan).GetField(nameof(FastReadPlan.ElementNames), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo s_elementsField = typeof(FastReadPlan).GetField(nameof(FastReadPlan.Elements), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo s_childPlansField = typeof(FastReadPlan).GetField(nameof(FastReadPlan.ChildPlans), BindingFlags.NonPublic | BindingFlags.Instance)!;

    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fallback handles AOT.")]
    private static CompiledObjectReader? TryEnsureCompiledReader(FastReadPlan plan)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported) return null;
        if (Interlocked.CompareExchange(ref plan.CompilationState, 1, 0) != 0)
            return plan.CompiledReader;

        for (int i = 0; i < plan.Elements.Length; i++)
        {
            FastReadProp p = plan.Elements[i];
            if (p.AutoProp.SetMethod is null) return null;
            if (p.Kind == PropKind.ScalarElement)
            {
                if (p.IsNullableValueType) return null;
                if (GetCompiledScalarReader(p.Scalar) is null) return null;
            }
            else if (p.Kind == PropKind.ScalarArray)
            {
                if (p.Scalar != ScalarKind.String) return null;
            }
            else if (p.Kind is not (PropKind.NestedElement or PropKind.NestedList))
            {
                return null;
            }
        }

        // Pre-compile child plans so nested calls dispatch directly.
        for (int i = 0; i < plan.ChildPlans.Length; i++)
        {
            if (plan.ChildPlans[i] is { } cp && Volatile.Read(ref cp.CompilationState) == 0)
                TryEnsureCompiledReader(cp);
        }

        var dm = new DynamicMethod(
            "StxFastRead_" + plan.Type.Name,
            typeof(bool),
            [typeof(FastReadPlan), typeof(FastXmlReader).MakeByRefType(), typeof(object).MakeByRefType()],
            typeof(ReflectionFastRead).Module,
            skipVisibility: true);

        ILGenerator il = dm.GetILGenerator();
        LocalBuilder objLocal = il.DeclareLocal(plan.Type);
        LocalBuilder seenLocal = il.DeclareLocal(typeof(ulong));
        LocalBuilder tagLocal = il.DeclareLocal(typeof(ReadOnlySpan<byte>));
        LocalBuilder namesLocal = il.DeclareLocal(typeof(byte[][]));

        Label failLabel = il.DefineLabel();
        Label loopHead = il.DefineLabel();
        Label loopClosed = il.DefineLabel();
        Label loopDone = il.DefineLabel();

        // result = null;
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Stind_Ref);

        // var obj = new T();
        il.Emit(OpCodes.Newobj, plan.Ctor);
        il.Emit(OpCodes.Stloc, objLocal);

        // ulong seen = 0;
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Conv_I8);
        il.Emit(OpCodes.Stloc, seenLocal);

        // Attributes if present on plan
        if (plan.HasAttributes)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldloc, objLocal);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldloca, seenLocal);
            il.Emit(OpCodes.Call, s_readAttrsHelper);
            il.Emit(OpCodes.Brfalse, failLabel);
        }

        // if (r.IsSelfClosing) goto loopDone;
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, s_getIsSelfClosing);
        il.Emit(OpCodes.Brtrue, loopDone);

        // byte[][] names = plan.ElementNames;
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, s_elementNamesField);
        il.Emit(OpCodes.Stloc, namesLocal);

        // while (r.NextTag(out tagName))
        il.MarkLabel(loopHead);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldloca, tagLocal);
        il.Emit(OpCodes.Call, s_nextTag);
        il.Emit(OpCodes.Brfalse, loopClosed);

        // if (r.StructuralError || r.HasNamespacePrefix) goto failLabel;
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, s_getStructuralError);
        il.Emit(OpCodes.Brtrue, failLabel);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, s_getHasNamespacePrefix);
        il.Emit(OpCodes.Brtrue, failLabel);

        // Linear match across plan.Elements (fast for typical DTO member counts; zero allocations).
        for (int i = 0; i < plan.Elements.Length; i++)
        {
            FastReadProp p = plan.Elements[i];
            Label nextProp = il.DefineLabel();

            // if (!SpanEqualsBytes(tagLocal, namesLocal[i])) goto nextProp;
            il.Emit(OpCodes.Ldloc, tagLocal);
            il.Emit(OpCodes.Ldloc, namesLocal);
            il.Emit(OpCodes.Ldc_I4, i);
            il.Emit(OpCodes.Ldelem_Ref);
            il.Emit(OpCodes.Call, s_spanSeqEqual);
            il.Emit(OpCodes.Brfalse, nextProp);

            // if (!NamespaceEquals(r.NamespaceUri, p.NamespaceUri)) goto nextProp;
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, s_getNamespaceUri);
            il.Emit(OpCodes.Ldstr, p.NamespaceUri);
            il.Emit(OpCodes.Call, s_nsEquals);
            il.Emit(OpCodes.Brfalse, nextProp);

            // Duplicate check: if ((seen & (1UL << p.PropIndex)) != 0) goto failLabel;
            ulong bit = 1UL << p.PropIndex;
            il.Emit(OpCodes.Ldloc, seenLocal);
            il.Emit(OpCodes.Ldc_I8, unchecked((long)bit));
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Brtrue, failLabel);

            // seen |= bit;
            il.Emit(OpCodes.Ldloc, seenLocal);
            il.Emit(OpCodes.Ldc_I8, unchecked((long)bit));
            il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Stloc, seenLocal);

            MethodInfo setter = p.AutoProp.SetMethod!;
            if (p.Kind == PropKind.ScalarElement)
            {
                LocalBuilder valLocal = il.DeclareLocal(p.AutoProp.PropertyType);
                MethodInfo helper = GetCompiledScalarReader(p.Scalar)!;
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldloca, valLocal);
                il.Emit(OpCodes.Call, helper);
                il.Emit(OpCodes.Brfalse, failLabel);
                il.Emit(OpCodes.Ldloc, objLocal);
                il.Emit(OpCodes.Ldloc, valLocal);
                il.Emit(OpCodes.Callvirt, setter);
            }
            else if (p.Kind == PropKind.ScalarArray)
            {
                LocalBuilder arrLocal = il.DeclareLocal(typeof(string[]));
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, s_elementsField);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldloca, arrLocal);
                il.Emit(OpCodes.Call, s_readStringArrayElem);
                il.Emit(OpCodes.Brfalse, failLabel);
                il.Emit(OpCodes.Ldloc, objLocal);
                il.Emit(OpCodes.Ldloc, arrLocal);
                il.Emit(OpCodes.Callvirt, setter);
            }
            else if (p.Kind == PropKind.NestedElement)
            {
                Type childType = p.ChildPlan!.Type;
                LocalBuilder childLocal = il.DeclareLocal(childType);
                MethodInfo genericHelper = s_readNestedElem.MakeGenericMethod(childType);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, s_childPlansField);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldloca, childLocal);
                il.Emit(OpCodes.Call, genericHelper);
                il.Emit(OpCodes.Brfalse, failLabel);
                il.Emit(OpCodes.Ldloc, objLocal);
                il.Emit(OpCodes.Ldloc, childLocal);
                il.Emit(OpCodes.Callvirt, setter);
            }
            else // NestedList
            {
                Type itemType = p.ChildPlan!.Type;
                Type listType = typeof(List<>).MakeGenericType(itemType);
                LocalBuilder listLocal = il.DeclareLocal(listType);
                MethodInfo genericHelper = s_readNestedListElem.MakeGenericMethod(itemType);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, s_elementsField);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, s_childPlansField);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldloca, listLocal);
                il.Emit(OpCodes.Call, genericHelper);
                il.Emit(OpCodes.Brfalse, failLabel);
                il.Emit(OpCodes.Ldloc, objLocal);
                il.Emit(OpCodes.Ldloc, listLocal);
                il.Emit(OpCodes.Callvirt, setter);
            }

            il.Emit(OpCodes.Br, loopHead);
            il.MarkLabel(nextProp);
        }

        // Unknown child element -> TrySkipElement(tagLocal)
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldloc, tagLocal);
        il.Emit(OpCodes.Call, s_trySkipElement);
        il.Emit(OpCodes.Brfalse, failLabel);
        il.Emit(OpCodes.Br, loopHead);

        // loopClosed: NextTag returned false; tagLocal must be non-empty (matching close tag, not EOF/text).
        il.MarkLabel(loopClosed);
        il.Emit(OpCodes.Ldloca, tagLocal);
        il.Emit(OpCodes.Call, s_spanIsEmpty);
        il.Emit(OpCodes.Brtrue, failLabel);

        // loopDone:
        il.MarkLabel(loopDone);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, s_getStructuralError);
        il.Emit(OpCodes.Brtrue, failLabel);

        if (plan.RequiredMask != 0)
        {
            il.Emit(OpCodes.Ldloc, seenLocal);
            il.Emit(OpCodes.Ldc_I8, unchecked((long)plan.RequiredMask));
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Ldc_I8, unchecked((long)plan.RequiredMask));
            il.Emit(OpCodes.Bne_Un, failLabel);
        }

        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldloc, objLocal);
        il.Emit(OpCodes.Stind_Ref);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(failLabel);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);

        var compiled = dm.CreateDelegate<CompiledObjectReader>();
        plan.CompiledReader = compiled;
        return compiled;
    }

    private static MethodInfo? GetCompiledScalarReader(ScalarKind kind) => kind switch
    {
        ScalarKind.String => s_readStringElem,
        ScalarKind.Boolean => s_readBoolElem,
        ScalarKind.Int32 => s_readInt32Elem,
        ScalarKind.Int64 => s_readInt64Elem,
        ScalarKind.Double => s_readDoubleElem,
        ScalarKind.Single => s_readSingleElem,
        ScalarKind.Decimal => s_readDecimalElem,
        ScalarKind.DateTime => s_readDateTimeElem,
        ScalarKind.DateTimeOffset => s_readDateTimeOffsetElem,
        ScalarKind.Guid => s_readGuidElem,
        _ => null
    };

    // -------------------------------------------------------------------------
    // Typed Element & Collection Helpers (Called by Compiled & Interpreted Paths)
    // -------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool SpanEqualsBytes(ReadOnlySpan<byte> span, byte[] expected) =>
        span.SequenceEqual(expected);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool NamespaceEquals(string? readerNs, string expectedNs) =>
        expectedNs.Length == 0 ? readerNs is null : string.Equals(readerNs, expectedNs, StringComparison.Ordinal);

    private static bool ReadAttributesHelper(FastReadPlan plan, object obj, ref FastXmlReader r, ref ulong seenMask)
    {
        if (!r.HasAttributes) return true;
        FastReadAttr[] attrs = plan.Attributes;
        for (int i = 0; i < attrs.Length; i++)
        {
            FastReadAttr a = attrs[i];
            string? raw = r.ReadAttribute(a.Name);
            if (r.StructuralError) return false;
            if (raw is null) continue;
            if (!TryParseScalarText(a.Scalar, raw, out object? parsed)) return false;
            a.Setter(obj, parsed);
            seenMask |= 1UL << a.PropIndex;
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadStringElem(ref FastXmlReader r, out string? value)
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            value = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { value = null; return false; }
        if (r.IsSelfClosing) { value = ""; return true; }
        value = r.ReadText();
        return !r.StructuralError;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadBoolElem(ref FastXmlReader r, out bool value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = false;
            return false;
        }
        return r.TryReadBoolean(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadInt32Elem(ref FastXmlReader r, out int value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadInt32(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadInt64Elem(ref FastXmlReader r, out long value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadInt64(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadDoubleElem(ref FastXmlReader r, out double value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadDouble(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadSingleElem(ref FastXmlReader r, out float value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadFloat(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadDecimalElem(ref FastXmlReader r, out decimal value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = 0;
            return false;
        }
        return r.TryReadDecimal(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadDateTimeElem(ref FastXmlReader r, out DateTime value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadDateTime(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadDateTimeOffsetElem(ref FastXmlReader r, out DateTimeOffset value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadDateTimeOffset(out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadGuidElem(ref FastXmlReader r, out Guid value)
    {
        if (r.IsSelfClosing || (r.HasAttributes && r.IsNilElement()) || r.StructuralError)
        {
            value = default;
            return false;
        }
        return r.TryReadGuid(out value);
    }

    private static bool TryReadStringArrayElem(FastReadProp p, ref FastXmlReader r, out string?[]? result)
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        if (r.IsSelfClosing) { result = Array.Empty<string?>(); return true; }

        var buf = new PendingBuffer<string?>();
        try
        {
            byte[] itemName = p.ItemNameUtf8;
            string itemNs = p.ItemNamespace;
            while (true)
            {
                if (!r.NextTag(out ReadOnlySpan<byte> tag))
                {
                    if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                    break;
                }
                if (r.StructuralError || r.HasNamespacePrefix) { result = null; return false; }
                if (!tag.SequenceEqual(itemName) || !NamespaceEquals(r.NamespaceUri, itemNs))
                {
                    if (!r.TrySkipElement(tag)) { result = null; return false; }
                    continue;
                }
                if (!TryReadStringElem(ref r, out string? s)) { result = null; return false; }
                buf.AddSlot() = s;
            }
            result = buf.Count == 0 ? Array.Empty<string?>() : buf.Span.ToArray();
            return true;
        }
        finally
        {
            buf.Dispose();
        }
    }

    private static bool TryReadNestedElem<TChild>(FastReadPlan childPlan, ref FastXmlReader r, out TChild? result)
        where TChild : class
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        if (!ReadObjectDispatch(childPlan, ref r, out object? obj))
        {
            result = null;
            return false;
        }
        result = (TChild?)obj;
        return true;
    }

    private static bool TryReadNestedListElem<TItem>(FastReadProp p, FastReadPlan childPlan, ref FastXmlReader r, out List<TItem>? result)
        where TItem : class
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            result = null;
            return !r.StructuralError && r.TryConsumeNilElementBody();
        }
        if (r.StructuralError) { result = null; return false; }
        var list = new List<TItem>();
        if (r.IsSelfClosing) { result = list; return true; }

        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        CompiledObjectReader? compiled = childPlan.CompiledReader;
        if (compiled is null && Volatile.Read(ref childPlan.CompilationState) == 0 && RuntimeFeature.IsDynamicCodeSupported && Interlocked.Increment(ref childPlan.HitCount) >= 2)
            compiled = TryEnsureCompiledReader(childPlan);

        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { result = null; return false; }
                break;
            }
            if (r.StructuralError || r.HasNamespacePrefix) { result = null; return false; }
            if (!tag.SequenceEqual(itemName) || !NamespaceEquals(r.NamespaceUri, itemNs))
            {
                if (!r.TrySkipElement(tag)) { result = null; return false; }
                continue;
            }
            if (r.HasAttributes && r.IsNilElement())
            {
                if (r.StructuralError || !r.TryConsumeNilElementBody()) { result = null; return false; }
                list.Add(null!);
                continue;
            }
            if (r.StructuralError) { result = null; return false; }
            object? itemObj;
            bool ok = compiled is not null
                ? compiled(childPlan, ref r, out itemObj)
                : ReadObjectInterpreted(childPlan, ref r, out itemObj);
            if (!ok) { result = null; return false; }
            list.Add((TItem)itemObj!);
        }
        result = list;
        return true;
    }

    // -------------------------------------------------------------------------
    // Interpreted Boxed Collection & Scalar Helpers
    // -------------------------------------------------------------------------

    private static bool TryReadScalarElementBoxed(ScalarKind kind, ref FastXmlReader r, out object? value)
    {
        value = null;
        if (kind == ScalarKind.String)
        {
            value = r.IsSelfClosing ? "" : r.ReadText();
            return !r.StructuralError;
        }
        if (r.IsSelfClosing) return false;
        switch (kind)
        {
            case ScalarKind.Boolean: if (r.TryReadBoolean(out bool b)) { value = b; return true; } return false;
            case ScalarKind.Int32: if (r.TryReadInt32(out int i32)) { value = i32; return true; } return false;
            case ScalarKind.Int64: if (r.TryReadInt64(out long i64)) { value = i64; return true; } return false;
            case ScalarKind.Double: if (r.TryReadDouble(out double d)) { value = d; return true; } return false;
            case ScalarKind.Single: if (r.TryReadFloat(out float f)) { value = f; return true; } return false;
            case ScalarKind.Decimal: if (r.TryReadDecimal(out decimal dec)) { value = dec; return true; } return false;
            case ScalarKind.Guid: if (r.TryReadGuid(out Guid g)) { value = g; return true; } return false;
            case ScalarKind.DateTime: if (r.TryReadDateTime(out DateTime dt)) { value = dt; return true; } return false;
            case ScalarKind.DateTimeOffset: if (r.TryReadDateTimeOffset(out DateTimeOffset dto)) { value = dto; return true; } return false;
            default:
                string text = r.ReadText();
                if (r.StructuralError) return false;
                return TryParseScalarText(kind, text, out value);
        }
    }

    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Array.CreateInstance on reflection path is already annotated with RequiresDynamicCode at entry points.")]
    private static bool TryReadScalarArrayBoxed(FastReadProp p, ref FastXmlReader r, out object? result)
    {
        if (p.Scalar == ScalarKind.String)
        {
            bool ok = TryReadStringArrayElem(p, ref r, out string?[]? sarr);
            result = sarr;
            return ok;
        }
        result = null;
        if (r.IsSelfClosing) { result = Array.CreateInstance(p.ItemType, 0); return true; }
        var items = new List<object?>();
        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) return false;
                break;
            }
            if (r.StructuralError || r.HasNamespacePrefix) return false;
            if (!tag.SequenceEqual(itemName) || !NamespaceEquals(r.NamespaceUri, itemNs))
            {
                if (!r.TrySkipElement(tag)) return false;
                continue;
            }
            if (r.HasAttributes && r.IsNilElement())
            {
                if (r.StructuralError || (!p.IsNullableValueType && p.Scalar != ScalarKind.String) || !r.TryConsumeNilElementBody())
                    return false;
                items.Add(null);
                continue;
            }
            if (r.StructuralError || !TryReadScalarElementBoxed(p.Scalar, ref r, out object? item)) return false;
            items.Add(item);
        }
        Array arr = Array.CreateInstance(p.ItemType, items.Count);
        for (int i = 0; i < items.Count; i++) arr.SetValue(items[i], i);
        result = arr;
        return true;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Entry points carry RequiresUnreferencedCode.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Entry points carry RequiresDynamicCode.")]
    private static bool TryReadScalarListBoxed(FastReadProp p, ref FastXmlReader r, out object? result)
    {
        result = null;
        Type listType = typeof(List<>).MakeGenericType(p.ItemType);
        var list = (IList)Activator.CreateInstance(listType)!;
        if (r.IsSelfClosing) { result = list; return true; }
        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) return false;
                break;
            }
            if (r.StructuralError || r.HasNamespacePrefix) return false;
            if (!tag.SequenceEqual(itemName) || !NamespaceEquals(r.NamespaceUri, itemNs))
            {
                if (!r.TrySkipElement(tag)) return false;
                continue;
            }
            if (r.HasAttributes && r.IsNilElement())
            {
                if (r.StructuralError || (!p.IsNullableValueType && p.Scalar != ScalarKind.String) || !r.TryConsumeNilElementBody())
                    return false;
                list.Add(null);
                continue;
            }
            if (r.StructuralError || !TryReadScalarElementBoxed(p.Scalar, ref r, out object? item)) return false;
            list.Add(item);
        }
        result = list;
        return true;
    }

    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Entry points carry RequiresDynamicCode.")]
    private static bool TryReadNestedArrayBoxed(FastReadProp p, ref FastXmlReader r, out object? result)
    {
        result = null;
        if (r.IsSelfClosing) { result = Array.CreateInstance(p.ItemType, 0); return true; }
        var items = new List<object?>();
        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        FastReadPlan childPlan = p.ChildPlan!;
        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) return false;
                break;
            }
            if (r.StructuralError || r.HasNamespacePrefix) return false;
            if (!tag.SequenceEqual(itemName) || !NamespaceEquals(r.NamespaceUri, itemNs))
            {
                if (!r.TrySkipElement(tag)) return false;
                continue;
            }
            if (r.HasAttributes && r.IsNilElement())
            {
                if (r.StructuralError || !r.TryConsumeNilElementBody()) return false;
                items.Add(null);
                continue;
            }
            if (r.StructuralError || !ReadObjectDispatch(childPlan, ref r, out object? item)) return false;
            items.Add(item);
        }
        Array arr = Array.CreateInstance(p.ItemType, items.Count);
        for (int i = 0; i < items.Count; i++) arr.SetValue(items[i], i);
        result = arr;
        return true;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Entry points carry RequiresUnreferencedCode.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Entry points carry RequiresDynamicCode.")]
    private static bool TryReadNestedListBoxed(FastReadProp p, ref FastXmlReader r, out object? result)
    {
        result = null;
        Type listType = typeof(List<>).MakeGenericType(p.ItemType);
        var list = (IList)Activator.CreateInstance(listType)!;
        if (r.IsSelfClosing) { result = list; return true; }
        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        FastReadPlan childPlan = p.ChildPlan!;
        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) return false;
                break;
            }
            if (r.StructuralError || r.HasNamespacePrefix) return false;
            if (!tag.SequenceEqual(itemName) || !NamespaceEquals(r.NamespaceUri, itemNs))
            {
                if (!r.TrySkipElement(tag)) return false;
                continue;
            }
            if (r.HasAttributes && r.IsNilElement())
            {
                if (r.StructuralError || !r.TryConsumeNilElementBody()) return false;
                list.Add(null);
                continue;
            }
            if (r.StructuralError || !ReadObjectDispatch(childPlan, ref r, out object? item)) return false;
            list.Add(item);
        }
        result = list;
        return true;
    }

    private static bool TryParseScalarText(ScalarKind kind, string text, out object? value)
    {
        value = null;
        switch (kind)
        {
            case ScalarKind.String: value = text; return true;
            case ScalarKind.Boolean: if (FastScalar.TryParseBoolean(text, out bool b)) { value = b; return true; } return false;
            case ScalarKind.Byte: if (byte.TryParse(text, UnsignedStyle, NumberFormatInfo.InvariantInfo, out byte u8)) { value = u8; return true; } return false;
            case ScalarKind.SByte: if (sbyte.TryParse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out sbyte i8)) { value = i8; return true; } return false;
            case ScalarKind.Int16: if (short.TryParse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out short i16)) { value = i16; return true; } return false;
            case ScalarKind.UInt16: if (ushort.TryParse(text, UnsignedStyle, NumberFormatInfo.InvariantInfo, out ushort u16)) { value = u16; return true; } return false;
            case ScalarKind.Int32: if (int.TryParse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out int i32)) { value = i32; return true; } return false;
            case ScalarKind.UInt32: if (uint.TryParse(text, UnsignedStyle, NumberFormatInfo.InvariantInfo, out uint u32)) { value = u32; return true; } return false;
            case ScalarKind.Int64: if (long.TryParse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out long i64)) { value = i64; return true; } return false;
            case ScalarKind.UInt64: if (ulong.TryParse(text, UnsignedStyle, NumberFormatInfo.InvariantInfo, out ulong u64)) { value = u64; return true; } return false;
            case ScalarKind.Decimal: if (decimal.TryParse(text, DecimalStyle, NumberFormatInfo.InvariantInfo, out decimal dec)) { value = dec; return true; } return false;
            case ScalarKind.Guid: if (Guid.TryParse(text, out Guid g)) { value = g; return true; } return false;
            case ScalarKind.Single:
                try { value = Scalar.ParseSingle(text); return true; }
                catch { return false; }
            case ScalarKind.Double:
                try { value = Scalar.ParseDouble(text); return true; }
                catch { return false; }
            case ScalarKind.DateTime:
                try { value = ScalarCalendar.ParseDateTime(text); return true; }
                catch { return false; }
            case ScalarKind.DateTimeOffset:
                try { value = ScalarCalendar.ParseDateTimeOffset(text); return true; }
                catch { return false; }
            case ScalarKind.TimeSpan:
                try { value = ScalarDuration.Parse(text); return true; }
                catch { return false; }
            default:
                return false;
        }
    }

    private static ScalarKind GetScalarKind(Type type)
    {
        if (type == typeof(string)) return ScalarKind.String;
        if (type == typeof(bool)) return ScalarKind.Boolean;
        if (type == typeof(byte)) return ScalarKind.Byte;
        if (type == typeof(sbyte)) return ScalarKind.SByte;
        if (type == typeof(short)) return ScalarKind.Int16;
        if (type == typeof(ushort)) return ScalarKind.UInt16;
        if (type == typeof(int)) return ScalarKind.Int32;
        if (type == typeof(uint)) return ScalarKind.UInt32;
        if (type == typeof(long)) return ScalarKind.Int64;
        if (type == typeof(ulong)) return ScalarKind.UInt64;
        if (type == typeof(float)) return ScalarKind.Single;
        if (type == typeof(double)) return ScalarKind.Double;
        if (type == typeof(decimal)) return ScalarKind.Decimal;
        if (type == typeof(Guid)) return ScalarKind.Guid;
        if (type == typeof(DateTime)) return ScalarKind.DateTime;
        if (type == typeof(DateTimeOffset)) return ScalarKind.DateTimeOffset;
        if (type == typeof(TimeSpan)) return ScalarKind.TimeSpan;
        return ScalarKind.None;
    }

    private static bool IsSafeName(string name, out bool valid4e)
    {
        valid4e = false;
        if (string.IsNullOrEmpty(name) || !XmlNameCharacters.IsNCName(name.AsSpan())) return false;
        valid4e = IsFourthEditionNCName(name);
        return true;
    }

    private static bool IsFourthEditionNCName(string name)
    {
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (c == ':' || !(i == 0 ? XmlNameCharacters.IsFourthEditionStart(c) : XmlNameCharacters.IsFourthEditionCharacter(c)))
                return false;
        }
        return true;
    }

    private static bool IsSafeNamespace(string ns)
    {
        if (ns.Length == 0) return true;
        if (string.Equals(ns, XmlnsNamespace, StringComparison.Ordinal) ||
            string.Equals(ns, XmlNamespace, StringComparison.Ordinal))
            return false;
        for (int i = 0; i < ns.Length; i++)
        {
            char c = ns[i];
            if (c < 0x20 || char.IsSurrogate(c) || c is '\uFFFE' or '\uFFFF') return false;
        }
        return true;
    }
}
