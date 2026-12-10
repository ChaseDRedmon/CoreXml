using System.Buffers;
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml.Internal;

/// <summary>
/// Direct UTF-8 reflection and metadata serialization engine (#458): writes pre-encoded UTF-8
/// tag literals straight into <see cref="FastUtf8Buffer"/> without virtual <c>CoreXmlWriter</c>
/// dispatch, and lazily compiles lightweight JIT-only <see cref="DynamicMethod"/> body writers
/// behind <see cref="RuntimeFeature.IsDynamicCodeSupported"/>.
/// </summary>
internal static class ReflectionFastWrite
{
    private const string XsiNamespace = "http://www.w3.org/2001/XMLSchema-instance";
    private const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";
    private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";
    private static readonly object s_ineligibleSentinel = new();

    internal delegate void CompiledBodyWriter(FastWritePlan plan, object instance, ref FastUtf8Buffer sb, string parentNs, bool ignoreNull, bool ignoreDefault);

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

    internal sealed class FastWritePlan
    {
        internal readonly Type Type;
        internal readonly string RootName;
        internal readonly string RootNamespace;
        internal readonly bool ValidForFourthEdition;
        internal readonly int RequiredMaxDepth;
        internal readonly bool HasAttributes;
        internal readonly bool HasNamespaces;
        internal readonly bool HasNestedChildren;
        internal readonly bool HasCollections;
        internal readonly bool AllAutoProperties;
        internal readonly FastWriteProp[] StringElements;
        internal readonly byte[] RootOpenTag;         // "<Root>" or "<Root xmlns=\"...\">"
        internal readonly byte[] RootOpenPrefix;      // "<Root"
        internal readonly byte[] RootNsSuffix;        // "" or " xmlns=\"...\""
        internal readonly byte[] RootCloseTag;        // "</Root>"
        internal readonly byte[] RootSelfCloseTag;    // "<Root />" or "<Root xmlns=\"...\" />"
        internal readonly FastWriteAttr[] Attributes;
        internal readonly FastWriteProp[] Elements;
        internal readonly byte[][] Literals;          // Indexed by compiled IL
        internal readonly FastWritePlan?[] ChildPlans;
        internal int HitCount;
        internal volatile CompiledBodyWriter? CompiledBody;
        internal int CompilationState;

        internal FastWritePlan(
            Type type, string rootName, string rootNamespace, bool valid4e, int requiredMaxDepth,
            bool hasNamespaces, bool hasNestedChildren, bool hasCollections, bool allAutoProperties,
            FastWriteAttr[] attributes, FastWriteProp[] elements, FastWriteProp[] stringElements,
            byte[][] literals, FastWritePlan?[] childPlans)
        {
            Type = type;
            RootName = rootName;
            RootNamespace = rootNamespace;
            ValidForFourthEdition = valid4e;
            RequiredMaxDepth = requiredMaxDepth;
            HasAttributes = attributes.Length > 0;
            HasNamespaces = hasNamespaces;
            HasNestedChildren = hasNestedChildren;
            HasCollections = hasCollections;
            AllAutoProperties = allAutoProperties;
            Attributes = attributes;
            Elements = elements;
            StringElements = stringElements;
            Literals = literals;
            ChildPlans = childPlans;

            string nsSuffix = rootNamespace.Length == 0 ? "" : " xmlns=\"" + EscapeAttr(rootNamespace) + "\"";
            RootOpenTag = Encoding.UTF8.GetBytes("<" + rootName + nsSuffix + ">");
            RootOpenPrefix = Encoding.UTF8.GetBytes("<" + rootName);
            RootNsSuffix = nsSuffix.Length == 0 ? [] : Encoding.UTF8.GetBytes(nsSuffix);
            RootCloseTag = Encoding.UTF8.GetBytes("</" + rootName + ">");
            RootSelfCloseTag = Encoding.UTF8.GetBytes("<" + rootName + nsSuffix + " />");
        }
    }

    internal sealed class FastWriteAttr
    {
        internal readonly Func<object, object?> Getter;
        internal readonly PropertyInfo? AutoProp;
        internal readonly Type ActualType;
        internal readonly Type PropertyType;
        internal readonly ScalarKind Scalar;
        internal readonly bool IsNullableValueType;
        internal readonly byte[] Prefix; // " name=\""

        internal FastWriteAttr(Func<object, object?> getter, PropertyInfo? autoProp, Type actualType, Type propertyType, ScalarKind scalar, bool isNullable, string name)
        {
            Getter = getter;
            AutoProp = autoProp;
            ActualType = actualType;
            PropertyType = propertyType;
            Scalar = scalar;
            IsNullableValueType = isNullable;
            Prefix = Encoding.UTF8.GetBytes(" " + name + "=\"");
        }
    }

    internal sealed class FastWriteProp
    {
        internal readonly PropKind Kind;
        internal readonly ScalarKind Scalar;
        internal readonly bool IsNullableValueType;
        internal readonly Func<object, object?> Getter;
        internal readonly PropertyInfo? AutoProp;
        internal readonly Type ActualType;
        internal readonly Type MemberType;
        internal readonly string NamespaceUri;
        internal readonly FastWritePlan? ChildPlan;
        internal readonly byte[] OpenTag;           // "<Name>"
        internal readonly byte[] OpenPrefix;        // "<Name"
        internal readonly byte[] CloseTag;          // "</Name>"
        internal readonly byte[] EmptyTag;          // "<Name />"
        internal readonly byte[] NilTag;            // "<Name xsi:nil=\"true\" xmlns:xsi=\"...\" />"
        internal readonly byte[] NsDecl;            // " xmlns=\"...\"" (or " xmlns=\"\"")
        internal readonly byte[] NilWithNsTag;      // "<Name xsi:nil=\"true\" xmlns:xsi=\"...\" xmlns=\"...\" />"
        internal readonly byte[] EmptyWithNsTag;    // "<Name xmlns=\"...\" />"
        internal readonly byte[] ItemOpenTag;       // "<Item>"
        internal readonly byte[] ItemOpenPrefix;    // "<Item"
        internal readonly byte[] ItemCloseTag;      // "</Item>"
        internal readonly byte[] ItemEmptyTag;      // "<Item />"
        internal readonly byte[] ItemNilTag;        // "<Item xsi:nil=\"true\" xmlns:xsi=\"...\" />"
        internal readonly byte[] ItemNilWithNsTag;  // "<Item xsi:nil=\"true\" xmlns:xsi=\"...\" xmlns=\"...\" />"
        internal readonly string ItemNamespace;
        internal readonly byte[] ItemNsDecl;
        internal readonly int LiteralBase;          // Index into FastWritePlan.Literals for DynamicMethod

        internal FastWriteProp(
            PropKind kind, ScalarKind scalar, bool isNullable,
            Func<object, object?> getter, PropertyInfo? autoProp, Type actualType, Type memberType,
            string name, string namespaceUri, FastWritePlan? childPlan,
            string itemName, string itemNs, int literalBase)
        {
            Kind = kind;
            Scalar = scalar;
            IsNullableValueType = isNullable;
            Getter = getter;
            AutoProp = autoProp;
            ActualType = actualType;
            MemberType = memberType;
            NamespaceUri = namespaceUri;
            ChildPlan = childPlan;
            ItemNamespace = itemNs;
            LiteralBase = literalBase;

            string nsAttr = " xmlns=\"" + EscapeAttr(namespaceUri) + "\"";
            OpenTag = Encoding.UTF8.GetBytes("<" + name + ">");
            OpenPrefix = Encoding.UTF8.GetBytes("<" + name);
            CloseTag = Encoding.UTF8.GetBytes("</" + name + ">");
            EmptyTag = Encoding.UTF8.GetBytes("<" + name + " />");
            NilTag = Encoding.UTF8.GetBytes("<" + name + " xsi:nil=\"true\" xmlns:xsi=\"" + XsiNamespace + "\" />");
            NsDecl = Encoding.UTF8.GetBytes(nsAttr);
            NilWithNsTag = Encoding.UTF8.GetBytes("<" + name + " xsi:nil=\"true\" xmlns:xsi=\"" + XsiNamespace + "\"" + nsAttr + " />");
            EmptyWithNsTag = Encoding.UTF8.GetBytes("<" + name + nsAttr + " />");

            string itemNsAttr = " xmlns=\"" + EscapeAttr(itemNs) + "\"";
            ItemOpenTag = Encoding.UTF8.GetBytes("<" + itemName + ">");
            ItemOpenPrefix = Encoding.UTF8.GetBytes("<" + itemName);
            ItemCloseTag = Encoding.UTF8.GetBytes("</" + itemName + ">");
            ItemEmptyTag = Encoding.UTF8.GetBytes("<" + itemName + " />");
            ItemNilTag = Encoding.UTF8.GetBytes("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"" + XsiNamespace + "\" />");
            ItemNilWithNsTag = Encoding.UTF8.GetBytes("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"" + XsiNamespace + "\"" + itemNsAttr + " />");
            ItemNsDecl = Encoding.UTF8.GetBytes(itemNsAttr);
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TrySerializeToBytes(object? value, Type type, XmlSerializerOptions? options, XmlTypeInfo? rootInfo, out byte[]? bytes)
    {
        options ??= XmlSerializer.DefaultOptions;
        options.MakeReadOnly();
        if (!TryGetEligiblePlan(value, type, options, rootInfo, out FastWritePlan? plan))
        {
            bytes = null;
            return false;
        }
        Span<byte> init = stackalloc byte[512];
        var sb = new FastUtf8Buffer(init);
        try
        {
            WriteRoot(plan!, value!, options, ref sb);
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
    internal static bool TrySerializeToString(object? value, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo, out string? xml)
    {
        if (!TryGetEligiblePlan(value, type, options, rootInfo, out FastWritePlan? plan))
        {
            xml = null;
            return false;
        }
        Span<byte> init = stackalloc byte[512];
        var sb = new FastUtf8Buffer(init);
        try
        {
            WriteRoot(plan!, value!, options, ref sb);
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
    internal static bool TrySerializeToStream(Stream stream, object? value, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo)
    {
        // Only buffer into FastUtf8Buffer for plain BCL MemoryStream with pure compiler-generated auto-property
        // getters, so custom Stream subclasses and throwing getters preserve incremental partial-output and
        // writer-cleanup contracts on the general FifthEditionXmlWriter path.
        if (stream.GetType() != typeof(MemoryStream))
            return false;
        if (!TryGetEligiblePlan(value, type, options, rootInfo, out FastWritePlan? plan) || !plan!.AllAutoProperties)
            return false;
        Span<byte> init = stackalloc byte[512];
        var sb = new FastUtf8Buffer(init);
        try
        {
            WriteRoot(plan, value!, options, ref sb);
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
    internal static bool TryGetStreamingPlan(object? value, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo, out FastWritePlan? plan) =>
        TryGetEligiblePlan(value, type, options, rootInfo, out plan);

    internal static bool IsPlanWithinBudget(FastWritePlan plan, object value, int maxBytes)
    {
        if (maxBytes <= 0) return false;
        int remaining = maxBytes;
        return EstimateWithinBudget(plan, value, ref remaining);
    }

    internal static bool TrySerializePlanToBufferWriterBounded(FastWritePlan plan, object value, XmlSerializerOptions options, IBufferWriter<byte> destination, int maxBytes)
    {
        Span<byte> init = stackalloc byte[512];
        var sb = new FastUtf8Buffer(init);
        try
        {
            WriteRoot(plan, value, options, ref sb);
            int len = sb.Length;
            if (len > maxBytes)
                return false;
            Span<byte> target = destination.GetSpan(len);
            sb.WrittenSpan.CopyTo(target);
            destination.Advance(len);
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
        if (maxBytes <= 0 || options.WriteIndented)
            return false;
        if (!TryGetEligiblePlan(value, type, options, rootInfo, out FastWritePlan? plan) || !plan!.AllAutoProperties)
            return false;
        if (!IsPlanWithinBudget(plan, value!, maxBytes))
            return false;
        return TrySerializePlanToBufferWriterBounded(plan, value!, options, destination, maxBytes);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool IsBoundedFastWriteCandidate(object? value, Type type, XmlSerializerOptions options, int maxBytes)
    {
        if (maxBytes <= 0 || options.WriteIndented)
            return false;
        if (!TryGetEligiblePlan(value, type, options, rootInfo: null, out FastWritePlan? plan) || !plan!.AllAutoProperties)
            return false;
        int remaining = maxBytes;
        return EstimateWithinBudget(plan, value!, ref remaining);
    }

    private static bool EstimateWithinBudget(FastWritePlan plan, object instance, ref int remaining)
    {
        int rootOverhead = Math.Max(plan.RootOpenTag.Length + plan.RootCloseTag.Length, plan.RootSelfCloseTag.Length);
        if (rootOverhead > remaining) return false;
        remaining -= rootOverhead;

        FastWriteAttr[] attrs = plan.Attributes;
        for (int i = 0; i < attrs.Length; i++)
        {
            FastWriteAttr a = attrs[i];
            int attrOverhead = a.Prefix.Length + 1;
            if (attrOverhead > remaining) return false;
            remaining -= attrOverhead;
            if (a.Scalar == ScalarKind.String)
            {
                if (a.Getter(instance) is string s)
                {
                    // Worst-case attribute escaping: '"' -> "&quot;" (6 UTF-8 bytes per UTF-16 char).
                    if (s.Length > remaining / 6) return false;
                    remaining -= s.Length * 6;
                }
            }
            else
            {
                if (64 > remaining) return false;
                remaining -= 64;
            }
        }

        FastWriteProp[] elems = plan.Elements;
        for (int i = 0; i < elems.Length; i++)
        {
            FastWriteProp p = elems[i];
            int elemOpenClose = Math.Max(p.OpenTag.Length, p.OpenPrefix.Length + p.NsDecl.Length + 1) + p.CloseTag.Length;
            int elemNil = Math.Max(p.NilTag.Length, p.NilWithNsTag.Length);
            int elemOverhead = Math.Max(elemOpenClose, elemNil);
            if (elemOverhead > remaining) return false;
            remaining -= elemOverhead;

            switch (p.Kind)
            {
                case PropKind.ScalarElement:
                    if (p.Scalar == ScalarKind.String)
                    {
                        if (p.Getter(instance) is string s)
                        {
                            // Worst-case element text escaping: '&' -> "&amp;" / '\r' -> "&#xD;" (5 bytes per char).
                            if (s.Length > remaining / 5) return false;
                            remaining -= s.Length * 5;
                        }
                    }
                    else
                    {
                        if (64 > remaining) return false;
                        remaining -= 64;
                    }
                    break;
                case PropKind.NestedElement:
                    object? child = p.Getter(instance);
                    if (child is not null)
                    {
                        if (p.ChildPlan is null || !EstimateWithinBudget(p.ChildPlan, child, ref remaining))
                            return false;
                    }
                    break;
                case PropKind.ScalarArray:
                case PropKind.ScalarList:
                    if (p.Getter(instance) is ICollection scalarCol)
                    {
                        int count = scalarCol.Count;
                        if (count > 256) return false;
                        int itemOverhead = Math.Max(
                            Math.Max(p.ItemOpenTag.Length, p.ItemOpenPrefix.Length + p.ItemNsDecl.Length + 1) + p.ItemCloseTag.Length,
                            Math.Max(p.ItemNilTag.Length, p.ItemNilWithNsTag.Length));
                        if (p.Scalar == ScalarKind.String)
                        {
                            foreach (object? item in scalarCol)
                            {
                                if (itemOverhead > remaining) return false;
                                remaining -= itemOverhead;
                                if (item is string s)
                                {
                                    if (s.Length > remaining / 5) return false;
                                    remaining -= s.Length * 5;
                                }
                            }
                        }
                        else
                        {
                            int perItem = itemOverhead + 64;
                            if (count > remaining / perItem) return false;
                            remaining -= count * perItem;
                        }
                    }
                    break;
                case PropKind.NestedArray:
                case PropKind.NestedList:
                    if (p.Getter(instance) is ICollection nestedCol)
                    {
                        int count = nestedCol.Count;
                        if (count > 256 || p.ChildPlan is null) return false;
                        int itemOverhead = Math.Max(
                            Math.Max(p.ItemOpenTag.Length, p.ItemOpenPrefix.Length + p.ItemNsDecl.Length + 1) + p.ItemCloseTag.Length,
                            Math.Max(p.ItemNilTag.Length, p.ItemNilWithNsTag.Length));
                        foreach (object? item in nestedCol)
                        {
                            if (itemOverhead > remaining) return false;
                            remaining -= itemOverhead;
                            if (item is not null && !EstimateWithinBudget(p.ChildPlan, item, ref remaining))
                                return false;
                        }
                    }
                    break;
            }
        }
        return true;
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static bool TryGetEligiblePlan(object? value, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo, out FastWritePlan? plan)
    {
        plan = null;
        if (value is null ||
            options.Converters.Count != 0 ||
            options.IgnoreReferenceCycles ||
            options.UseXsiTypeDiscriminator ||
            options.UseCollectionPropertyNameAsItemName ||
            options.RespectNullableAnnotations ||
            options.DictionaryKeyPolicy is not null ||
            options.DefaultIgnoreCondition is not (XmlIgnoreCondition.Never or XmlIgnoreCondition.WhenWritingNull or XmlIgnoreCondition.WhenWritingDefault))
            return false;

        if (value.GetType() != type || !type.IsClass || type == typeof(object) || type.IsAbstract ||
            Scalar.IsSupported(type) || typeof(IEnumerable).IsAssignableFrom(type))
            return false;

        XmlTypeInfo info = rootInfo is not null && rootInfo.Type == type ? rootInfo : options.GetTypeInfoCore(type);
        if (info.PolymorphicBase is not null || info.SerializeHandler is not null) return false;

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
    private static FastWritePlan? GetOrBuildPlan(XmlTypeInfo info, XmlSerializerOptions options, bool allowNested, HashSet<Type>? visiting)
    {
        object? cached = Volatile.Read(ref info.FastWritePlan);
        if (cached is FastWritePlan existing) return existing;
        if (ReferenceEquals(cached, s_ineligibleSentinel)) return null;

        FastWritePlan? built = BuildPlan(info, options, allowNested, visiting ?? new HashSet<Type>());
        // Only cache negative results when not mid-cycle detection and not restricted by operation-local rootInfo.
        if (built is not null)
        {
            Volatile.Write(ref info.FastWritePlan, built);
        }
        else if (visiting is null && allowNested)
        {
            Volatile.Write(ref info.FastWritePlan, s_ineligibleSentinel);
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
    private static FastWritePlan? BuildPlan(XmlTypeInfo info, XmlSerializerOptions options, bool allowNested, HashSet<Type> visiting)
    {
        Type type = info.Type;
        if (!type.IsClass || type == typeof(object) || type.IsAbstract ||
            info.PolymorphicBase is not null || info.HasCallbacks ||
            Scalar.IsSupported(type) || typeof(IEnumerable).IsAssignableFrom(type))
            return null;

        if (!visiting.Add(type)) return null; // Cyclic type graph: fall back to general writer with active-set cycle check.
        try
        {
            string rootName = info.RootName.Name;
            string rootNs = info.RootName.Namespace;
            if (!IsSafeName(rootName, out bool valid4e) || !IsSafeNamespace(rootNs))
                return null;

            bool hasNamespaces = rootNs.Length != 0;
            bool hasNestedChildren = false;
            bool hasCollections = false;
            bool allAutoProps = true;
            int requiredMaxDepth = 1;
            var attrs = new List<FastWriteAttr>();
            var elems = new List<FastWriteProp>();
            var stringElems = new List<FastWriteProp>();
            var literals = new List<byte[]>();
            var childPlans = new List<FastWritePlan?>();

            XmlPropertyInfo[] props = info.PropertyArray;
            for (int i = 0; i < props.Length; i++)
            {
                XmlPropertyInfo p = props[i];
                if (p.ShouldSerialize is not null || p.IsRequired || p.DefaultValueTest is not null) return null;
                if (p.IgnoreCondition is not null) return null;

                PropertyInfo? autoProp = ResolveAutoProperty(type, p);
                if (autoProp is null) allAutoProps = false;

                if (p.Kind == XmlMemberKind.Attribute)
                {
                    if (p.NamespaceUri.Length != 0) return null;
                    if (!IsSafeName(p.Name, out bool attr4e)) return null;
                    valid4e &= attr4e;
                    ScalarKind sk = GetScalarKind(p.ActualType);
                    if (sk == ScalarKind.None) return null;
                    attrs.Add(new FastWriteAttr(p.Get, autoProp, p.ActualType, p.PropertyType, sk, p.IsNullableValueType, p.Name));
                    continue;
                }

                if (p.Kind != XmlMemberKind.Element) return null;
                if (!IsSafeName(p.Name, out bool elem4e) || !IsSafeNamespace(p.NamespaceUri)) return null;
                valid4e &= elem4e;
                if (p.NamespaceUri.Length != 0) hasNamespaces = true;

                int litBase = literals.Count;
                ScalarKind scalarKind = GetScalarKind(p.ActualType);
                if (scalarKind != ScalarKind.None)
                {
                    if (requiredMaxDepth < 2) requiredMaxDepth = 2;
                    var fp = new FastWriteProp(PropKind.ScalarElement, scalarKind, p.IsNullableValueType,
                        p.Get, autoProp, p.ActualType, p.PropertyType, p.Name, p.NamespaceUri, null, "Item", "", litBase);
                    AddPropLiterals(literals, fp);
                    childPlans.Add(null);
                    elems.Add(fp);
                    if (scalarKind == ScalarKind.String) stringElems.Add(fp);
                    continue;
                }

                Type propType = p.PropertyType;
                // Built-in scalars outside ScalarKind (byte[], Uri, DateOnly, TimeOnly, Half, Memory<byte>, enums)
                // must never be misclassified as arrays or nested POCO objects.
                if (Scalar.IsSupported(propType) || Scalar.IsSupported(p.ActualType))
                    return null;

                if (propType.IsSZArray)
                {
                    Type elemType = propType.GetElementType()!;
                    string itemName = p.CollectionItemName ?? "Item";
                    string itemNs = p.CollectionItemNamespace ?? "";
                    if (!IsSafeName(itemName, out bool item4e) || !IsSafeNamespace(itemNs)) return null;
                    valid4e &= item4e;
                    if (itemNs.Length != 0) hasNamespaces = true;

                    Type actualItem = Nullable.GetUnderlyingType(elemType) ?? elemType;
                    bool nullableItem = Nullable.GetUnderlyingType(elemType) is not null;
                    ScalarKind itemScalar = GetScalarKind(actualItem);
                    if (itemScalar != ScalarKind.None)
                    {
                        if (requiredMaxDepth < 3) requiredMaxDepth = 3;
                        hasCollections = true;
                        var fp = new FastWriteProp(PropKind.ScalarArray, itemScalar, nullableItem,
                            p.Get, autoProp, propType, propType, p.Name, p.NamespaceUri, null, itemName, itemNs, litBase);
                        AddPropLiterals(literals, fp);
                        childPlans.Add(null);
                        elems.Add(fp);
                        continue;
                    }
                    if (!allowNested || Scalar.IsSupported(elemType) || Scalar.IsSupported(actualItem)) return null;
                    if (elemType.IsClass && elemType != typeof(object) && !elemType.IsAbstract && !typeof(IEnumerable).IsAssignableFrom(elemType))
                    {
                        XmlTypeInfo? childInfo = TryResolveChildTypeInfoNoSideEffects(elemType, options);
                        if (childInfo is null) return null;
                        FastWritePlan? cp = GetOrBuildPlan(childInfo, options, allowNested: true, visiting);
                        if (cp is null) return null;
                        valid4e &= cp.ValidForFourthEdition;
                        hasNamespaces |= cp.HasNamespaces;
                        hasNestedChildren = true;
                        hasCollections = true;
                        allAutoProps &= cp.AllAutoProperties;
                        int depthNeeded = 2 + cp.RequiredMaxDepth;
                        if (requiredMaxDepth < depthNeeded) requiredMaxDepth = depthNeeded;
                        var fp = new FastWriteProp(PropKind.NestedArray, ScalarKind.None, false,
                            p.Get, autoProp, propType, propType, p.Name, p.NamespaceUri, cp, itemName, itemNs, litBase);
                        AddPropLiterals(literals, fp);
                        childPlans.Add(cp);
                        elems.Add(fp);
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
                    if (itemNs.Length != 0) hasNamespaces = true;

                    Type actualItem = Nullable.GetUnderlyingType(elemType) ?? elemType;
                    bool nullableItem = Nullable.GetUnderlyingType(elemType) is not null;
                    ScalarKind itemScalar = GetScalarKind(actualItem);
                    if (itemScalar != ScalarKind.None)
                    {
                        if (requiredMaxDepth < 3) requiredMaxDepth = 3;
                        hasCollections = true;
                        var fp = new FastWriteProp(PropKind.ScalarList, itemScalar, nullableItem,
                            p.Get, autoProp, propType, propType, p.Name, p.NamespaceUri, null, itemName, itemNs, litBase);
                        AddPropLiterals(literals, fp);
                        childPlans.Add(null);
                        elems.Add(fp);
                        continue;
                    }
                    if (!allowNested || Scalar.IsSupported(elemType) || Scalar.IsSupported(actualItem)) return null;
                    if (elemType.IsClass && elemType != typeof(object) && !elemType.IsAbstract && !typeof(IEnumerable).IsAssignableFrom(elemType))
                    {
                        XmlTypeInfo? childInfo = TryResolveChildTypeInfoNoSideEffects(elemType, options);
                        if (childInfo is null) return null;
                        FastWritePlan? cp = GetOrBuildPlan(childInfo, options, allowNested: true, visiting);
                        if (cp is null) return null;
                        valid4e &= cp.ValidForFourthEdition;
                        hasNamespaces |= cp.HasNamespaces;
                        hasNestedChildren = true;
                        hasCollections = true;
                        allAutoProps &= cp.AllAutoProperties;
                        int depthNeeded = 2 + cp.RequiredMaxDepth;
                        if (requiredMaxDepth < depthNeeded) requiredMaxDepth = depthNeeded;
                        var fp = new FastWriteProp(PropKind.NestedList, ScalarKind.None, false,
                            p.Get, autoProp, propType, propType, p.Name, p.NamespaceUri, cp, itemName, itemNs, litBase);
                        AddPropLiterals(literals, fp);
                        childPlans.Add(cp);
                        elems.Add(fp);
                        continue;
                    }
                    return null;
                }

                if (!allowNested) return null;
                if (propType.IsClass && propType != typeof(object) && !propType.IsAbstract && !typeof(IEnumerable).IsAssignableFrom(propType))
                {
                    XmlTypeInfo? childInfo = TryResolveChildTypeInfoNoSideEffects(propType, options);
                    if (childInfo is null) return null;
                    FastWritePlan? cp = GetOrBuildPlan(childInfo, options, allowNested: true, visiting);
                    if (cp is null) return null;
                    valid4e &= cp.ValidForFourthEdition;
                    hasNamespaces |= cp.HasNamespaces;
                    hasNestedChildren = true;
                    hasCollections |= cp.HasCollections;
                    allAutoProps &= cp.AllAutoProperties;
                    int depthNeeded = 1 + cp.RequiredMaxDepth;
                    if (requiredMaxDepth < depthNeeded) requiredMaxDepth = depthNeeded;
                    var fp = new FastWriteProp(PropKind.NestedElement, ScalarKind.None, false,
                        p.Get, autoProp, propType, propType, p.Name, p.NamespaceUri, cp, "Item", "", litBase);
                    AddPropLiterals(literals, fp);
                    childPlans.Add(cp);
                    elems.Add(fp);
                    continue;
                }

                return null;
            }

            return new FastWritePlan(type, rootName, rootNs, valid4e, requiredMaxDepth, hasNamespaces,
                hasNestedChildren, hasCollections, allAutoProps, attrs.ToArray(), elems.ToArray(),
                stringElems.Count == 0 ? [] : stringElems.ToArray(), literals.ToArray(), childPlans.ToArray());
        }
        finally
        {
            visiting.Remove(type);
        }
    }

    private static void AddPropLiterals(List<byte[]> literals, FastWriteProp fp)
    {
        literals.Add(fp.OpenTag);       // +0
        literals.Add(fp.CloseTag);      // +1
        literals.Add(fp.EmptyTag);      // +2
        literals.Add(fp.NilTag);        // +3
    }

    private static PropertyInfo? ResolveAutoProperty(Type ownerType, XmlPropertyInfo p)
    {
        if (p.ClrProperty is { GetMethod: { } gm } direct)
        {
            return gm.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) ? direct : null;
        }
        // For source-generated MetadataContext (no ClrProperty), extract the exact target getter MethodInfo
        // directly from the static delegate's IL (`static o => ((T)o).Prop`) so hand-written XmlSerializerContext
        // custom lambdas and [XmlIgnore]/shadowed properties can never be bypassed or misbound.
        if (p.Get.Target is not null) return null;
        MethodInfo? calledGetter = TryExtractDirectAutoGetter(p.Get.Method, ownerType, p.PropertyType);
        if (calledGetter is null || !calledGetter.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
            return null;
        foreach (PropertyInfo candidate in ownerType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (candidate.GetMethod == calledGetter)
                return candidate;
        }
        return null;
    }

    private static MethodInfo? TryExtractDirectAutoGetter(MethodInfo delMethod, Type ownerType, Type propType)
    {
        byte[]? il = delMethod.GetMethodBody()?.GetILAsByteArray();
        if (il is null || il.Length < 11) return null;
        Module module = delMethod.Module;
        int i = 0;
        while (i < il.Length && il[i] == 0x00) i++; // nop
        if (i >= il.Length || il[i++] != 0x02) return null; // ldarg.0
        if (i + 5 > il.Length || il[i++] != 0x74) return null; // castclass T
        int castToken = BitConverter.ToInt32(il, i); i += 4;
        try { if (module.ResolveType(castToken) != ownerType) return null; }
        catch { return null; }
        if (i + 5 > il.Length || (il[i] != 0x6F && il[i] != 0x28)) return null; // callvirt or call
        i++;
        int callToken = BitConverter.ToInt32(il, i); i += 4;
        MethodBase? target;
        try { target = module.ResolveMethod(callToken); }
        catch { return null; }
        if (target is not MethodInfo getter || getter.IsStatic || getter.GetParameters().Length != 0 ||
            getter.ReturnType != propType || getter.DeclaringType is null || !getter.DeclaringType.IsAssignableFrom(ownerType))
            return null;
        if (i < il.Length && il[i] == 0x8C) // optional box (value type)
        {
            if (i + 5 > il.Length) return null;
            i += 5;
        }
        while (i < il.Length && il[i] == 0x00) i++; // nop
        if (i + 1 != il.Length || il[i] != 0x2A) return null; // ret
        return getter;
    }

    private static void WriteRoot(FastWritePlan plan, object value, XmlSerializerOptions options, ref FastUtf8Buffer sb)
    {
        bool ignoreNull = options.IgnoreNullValues || options.DefaultIgnoreCondition != XmlIgnoreCondition.Never;
        bool ignoreDefault = options.DefaultIgnoreCondition == XmlIgnoreCondition.WhenWritingDefault;
        bool indented = options.WriteIndented;

        if (plan.HasAttributes)
        {
            sb.WriteBytes(plan.RootOpenPrefix);
            WriteAttributes(plan, value, ref sb, ignoreDefault);
            if (plan.RootNsSuffix.Length != 0) sb.WriteBytes(plan.RootNsSuffix);
            int tagEnd = sb.Length;
            sb.WriteByte((byte)'>');
            WriteBodyDispatch(plan, value, ref sb, plan.RootNamespace, depth: 0, options, indented, ignoreNull, ignoreDefault);
            if (sb.Length > tagEnd + 1) sb.WriteBytes(plan.RootCloseTag);
            else { sb.Length = tagEnd; sb.Write(" />"u8); }
            return;
        }

        sb.WriteBytes(plan.RootOpenTag);
        int bodyStart = sb.Length;
        WriteBodyDispatch(plan, value, ref sb, plan.RootNamespace, depth: 0, options, indented, ignoreNull, ignoreDefault);
        if (sb.Length > bodyStart) sb.WriteBytes(plan.RootCloseTag);
        else { sb.Length = bodyStart - 1; sb.Write(" />"u8); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteBodyDispatch(FastWritePlan plan, object value, ref FastUtf8Buffer sb, string parentNs,
        int depth, XmlSerializerOptions? options, bool indented, bool ignoreNull, bool ignoreDefault)
    {
        if (!indented && string.Equals(parentNs, plan.RootNamespace, StringComparison.Ordinal))
        {
            CompiledBodyWriter? compiled = plan.CompiledBody;
            if (compiled is not null)
            {
                compiled(plan, value, ref sb, parentNs, ignoreNull, ignoreDefault);
                return;
            }
            if (Volatile.Read(ref plan.CompilationState) == 0 && RuntimeFeature.IsDynamicCodeSupported && Interlocked.Increment(ref plan.HitCount) >= 2)
            {
                compiled = TryEnsureCompiledWriter(plan);
                if (compiled is not null)
                {
                    compiled(plan, value, ref sb, parentNs, ignoreNull, ignoreDefault);
                    return;
                }
            }
        }
        WriteBodyInterpreted(plan, value, ref sb, parentNs, depth, options, indented, ignoreNull, ignoreDefault);
    }

    private static void WriteBodyInterpreted(FastWritePlan plan, object value, ref FastUtf8Buffer sb, string parentNs,
        int depth, XmlSerializerOptions? options, bool indented, bool ignoreNull, bool ignoreDefault)
    {
        if (value.GetType() != plan.Type)
            throw new NotSupportedException("Polymorphism requires an explicit converter (not implicit type truncation).");

        bool wrote = false;
        FastWriteProp[] elems = plan.Elements;
        for (int i = 0; i < elems.Length; i++)
        {
            FastWriteProp p = elems[i];
            object? member = p.Getter(value);
            if (member is null)
            {
                // Legacy IgnoreNullValues omits null before non-nullable value checks (XmlSerializer.cs:1370),
                // whereas DefaultIgnoreCondition (WhenWritingNull/WhenWritingDefault) does not skip null for
                // non-nullable value types and must throw InvalidOperationException (XmlSerializer.cs:1504-1505).
                if (options is not null && options.IgnoreNullValues) continue;
                if (p.MemberType.IsValueType && !p.IsNullableValueType)
                    throw new InvalidOperationException($"Null cannot represent '{p.MemberType}'.");
                if (ignoreNull) continue;
                if (indented) AppendLayout(ref sb, options, depth + 1);
                sb.WriteBytes(string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal) ? p.NilTag : p.NilWithNsTag);
                wrote = true;
                continue;
            }

            if (p.Kind == PropKind.ScalarElement)
            {
                if (p.AutoProp is null && !p.ActualType.IsInstanceOfType(member))
                {
#pragma warning disable MA0015 // Contract pins ParamName == null for malformed getter assignability failures.
                    throw new ArgumentException($"Value is not assignable to '{p.MemberType}'.");
#pragma warning restore MA0015
                }
                if (ignoreDefault && !p.IsNullableValueType && IsDefaultScalar(p.Scalar, member)) continue;
                if (indented) AppendLayout(ref sb, options, depth + 1);
                bool sameNs = string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
                if (p.Scalar == ScalarKind.String)
                {
                    string str = (string)member;
                    if (str.Length == 0)
                    {
                        sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
                    }
                    else
                    {
                        WriteOpenTag(ref sb, p, sameNs);
                        FastWriteValidation.Validate(str);
                        FastXmlEscape.WriteText(ref sb, str);
                        sb.WriteBytes(p.CloseTag);
                    }
                }
                else
                {
                    WriteOpenTag(ref sb, p, sameNs);
                    WriteScalarValue(p.Scalar, member, ref sb);
                    sb.WriteBytes(p.CloseTag);
                }
                wrote = true;
                continue;
            }

            if (p.Kind == PropKind.NestedElement)
            {
                FastWritePlan child = p.ChildPlan!;
                if (p.AutoProp is null && !child.Type.IsInstanceOfType(member))
                    throw new ArgumentException($"Value is not assignable to '{p.MemberType}'.", nameof(value));
                if (member.GetType() != child.Type)
                    throw new NotSupportedException("Polymorphism requires an explicit converter (not implicit type truncation).");
                if (indented) AppendLayout(ref sb, options, depth + 1);
                bool sameNs = string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
                sb.WriteBytes(p.OpenPrefix);
                if (child.HasAttributes) WriteAttributes(child, member, ref sb, ignoreDefault);
                if (!sameNs) sb.WriteBytes(p.NsDecl);
                int tagEnd = sb.Length;
                sb.WriteByte((byte)'>');
                WriteBodyDispatch(child, member, ref sb, p.NamespaceUri, depth + 1, options, indented, ignoreNull, ignoreDefault);
                if (sb.Length > tagEnd + 1) sb.WriteBytes(p.CloseTag);
                else { sb.Length = tagEnd; sb.Write(" />"u8); }
                wrote = true;
                continue;
            }

            // Collections: ScalarArray, ScalarList, NestedArray, NestedList
            if (p.AutoProp is null && !p.MemberType.IsInstanceOfType(member))
                throw new ArgumentException($"Value is not assignable to '{p.MemberType}'.", nameof(value));
            WriteCollectionProperty(p, member, ref sb, parentNs, depth, options, indented, ignoreNull, ignoreDefault);
            wrote = true;
        }

        if (indented && wrote) AppendLayout(ref sb, options, depth);
    }

    private static void WriteCollectionProperty(FastWriteProp p, object collectionObj, ref FastUtf8Buffer sb, string parentNs,
        int depth, XmlSerializerOptions? options, bool indented, bool ignoreNull, bool ignoreDefault)
    {
        bool sameNs = string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        bool itemSameNs = string.Equals(p.ItemNamespace, p.NamespaceUri, StringComparison.Ordinal);
        if (indented) AppendLayout(ref sb, options, depth + 1);

        if (p.Kind is PropKind.ScalarArray or PropKind.NestedArray)
        {
            var arr = (Array)collectionObj;
            int count = arr.Length;
            if (count == 0)
            {
                sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
                return;
            }
            WriteOpenTag(ref sb, p, sameNs);
            if (p.Kind == PropKind.ScalarArray)
            {
                for (int i = 0; i < count; i++)
                {
                    if (indented) AppendLayout(ref sb, options, depth + 2);
                    WriteScalarItem(p, arr.GetValue(i), itemSameNs, ref sb);
                }
            }
            else
            {
                FastWritePlan child = p.ChildPlan!;
                for (int i = 0; i < count; i++)
                {
                    if (indented) AppendLayout(ref sb, options, depth + 2);
                    WriteNestedItem(p, child, arr.GetValue(i), itemSameNs, depth + 2, options, indented, ignoreNull, ignoreDefault, ref sb);
                }
            }
            if (indented) AppendLayout(ref sb, options, depth + 1);
            sb.WriteBytes(p.CloseTag);
            return;
        }

        // ScalarList or NestedList
        var list = (IList)collectionObj;
        int listCount = list.Count;
        if (listCount == 0)
        {
            sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }
        WriteOpenTag(ref sb, p, sameNs);
        if (p.Kind == PropKind.ScalarList)
        {
            for (int i = 0; i < listCount; i++)
            {
                if (indented) AppendLayout(ref sb, options, depth + 2);
                WriteScalarItem(p, list[i], itemSameNs, ref sb);
            }
        }
        else
        {
            FastWritePlan child = p.ChildPlan!;
            for (int i = 0; i < listCount; i++)
            {
                if (indented) AppendLayout(ref sb, options, depth + 2);
                WriteNestedItem(p, child, list[i], itemSameNs, depth + 2, options, indented, ignoreNull, ignoreDefault, ref sb);
            }
        }
        if (indented) AppendLayout(ref sb, options, depth + 1);
        sb.WriteBytes(p.CloseTag);
    }

    private static void WriteScalarItem(FastWriteProp p, object? item, bool itemSameNs, ref FastUtf8Buffer sb)
    {
        if (item is null)
        {
            sb.WriteBytes(itemSameNs ? p.ItemNilTag : p.ItemNilWithNsTag);
            return;
        }
        if (p.Scalar == ScalarKind.String)
        {
            string s = (string)item;
            if (s.Length == 0)
            {
                if (itemSameNs) sb.WriteBytes(p.ItemEmptyTag);
                else { sb.WriteBytes(p.ItemOpenPrefix); sb.WriteBytes(p.ItemNsDecl); sb.Write(" />"u8); }
                return;
            }
            if (itemSameNs) sb.WriteBytes(p.ItemOpenTag);
            else { sb.WriteBytes(p.ItemOpenPrefix); sb.WriteBytes(p.ItemNsDecl); sb.WriteByte((byte)'>'); }
            FastWriteValidation.Validate(s);
            FastXmlEscape.WriteText(ref sb, s);
            sb.WriteBytes(p.ItemCloseTag);
            return;
        }
        if (itemSameNs) sb.WriteBytes(p.ItemOpenTag);
        else { sb.WriteBytes(p.ItemOpenPrefix); sb.WriteBytes(p.ItemNsDecl); sb.WriteByte((byte)'>'); }
        WriteScalarValue(p.Scalar, item, ref sb);
        sb.WriteBytes(p.ItemCloseTag);
    }

    private static void WriteNestedItem(FastWriteProp p, FastWritePlan child, object? item, bool itemSameNs,
        int depth, XmlSerializerOptions? options, bool indented, bool ignoreNull, bool ignoreDefault, ref FastUtf8Buffer sb)
    {
        if (item is null)
        {
            sb.WriteBytes(itemSameNs ? p.ItemNilTag : p.ItemNilWithNsTag);
            return;
        }
        if (item.GetType() != child.Type)
            throw new NotSupportedException("Polymorphism requires an explicit converter (not implicit type truncation).");
        sb.WriteBytes(p.ItemOpenPrefix);
        if (child.HasAttributes) WriteAttributes(child, item, ref sb, ignoreDefault);
        if (!itemSameNs) sb.WriteBytes(p.ItemNsDecl);
        int tagEnd = sb.Length;
        sb.WriteByte((byte)'>');
        WriteBodyDispatch(child, item, ref sb, p.ItemNamespace, depth, options, indented, ignoreNull, ignoreDefault);
        if (sb.Length > tagEnd + 1) sb.WriteBytes(p.ItemCloseTag);
        else { sb.Length = tagEnd; sb.Write(" />"u8); }
    }

    private static void WriteAttributes(FastWritePlan plan, object value, ref FastUtf8Buffer sb, bool ignoreDefault)
    {
        FastWriteAttr[] attrs = plan.Attributes;
        for (int i = 0; i < attrs.Length; i++)
        {
            FastWriteAttr a = attrs[i];
            object? val = a.Getter(value);
            if (val is null) continue;
            if (a.AutoProp is null && !a.ActualType.IsInstanceOfType(val))
            {
#pragma warning disable MA0015 // Contract pins ParamName == null for malformed getter assignability failures.
                throw new ArgumentException($"Value is not assignable to '{a.PropertyType}'.");
#pragma warning restore MA0015
            }
            if (ignoreDefault && !a.IsNullableValueType && IsDefaultScalar(a.Scalar, val)) continue;
            sb.WriteBytes(a.Prefix);
            if (a.Scalar == ScalarKind.String)
            {
                string s = (string)val;
                FastWriteValidation.Validate(s);
                FastXmlEscape.WriteAttribute(ref sb, s);
            }
            else
            {
                WriteScalarValue(a.Scalar, val, ref sb);
            }
            sb.WriteByte((byte)'"');
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteOpenTag(ref FastUtf8Buffer sb, FastWriteProp p, bool sameNs)
    {
        if (sameNs)
        {
            sb.WriteBytes(p.OpenTag);
        }
        else
        {
            sb.WriteBytes(p.OpenPrefix);
            sb.WriteBytes(p.NsDecl);
            sb.WriteByte((byte)'>');
        }
    }

    private static void AppendLayout(ref FastUtf8Buffer sb, XmlSerializerOptions? options, int depth)
    {
        XmlSerializerOptions opt = options!;
        if (opt.IndentSize == 0 || depth == 0)
        {
            sb.WriteNewLine(opt.NewLine);
            return;
        }
        sb.WriteNewLineAndIndent(opt.NewLine, opt.IndentCharacter, depth * opt.IndentSize);
    }

    // -------------------------------------------------------------------------
    // JIT-Only DynamicMethod Compiled Body Writer (RuntimeFeature.IsDynamicCodeSupported)
    // -------------------------------------------------------------------------

    private static readonly MethodInfo s_getTypeMethod = typeof(object).GetMethod(nameof(object.GetType))!;
    private static readonly MethodInfo s_getTypeFromHandle = typeof(Type).GetMethod(nameof(Type.GetTypeFromHandle))!;
    private static readonly MethodInfo s_throwPoly = typeof(ReflectionFastWrite).GetMethod(nameof(ThrowPolymorphism), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeBytes = typeof(FastUtf8Buffer).GetMethod(nameof(FastUtf8Buffer.WriteBytes), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly MethodInfo s_writeStringElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteStringElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeBoolElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteBoolElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeInt32Elem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteInt32ElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeInt64Elem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteInt64ElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeDoubleElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteDoubleElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeSingleElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteSingleElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeDecimalElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteDecimalElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeDateTimeElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteDateTimeElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeGuidElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteGuidElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeStringArrayElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteStringArrayElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNestedElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_writeNestedListElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedListElementHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly FieldInfo s_literalsField = typeof(FastWritePlan).GetField(nameof(FastWritePlan.Literals), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo s_elementsField = typeof(FastWritePlan).GetField(nameof(FastWritePlan.Elements), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly FieldInfo s_childPlansField = typeof(FastWritePlan).GetField(nameof(FastWritePlan.ChildPlans), BindingFlags.NonPublic | BindingFlags.Instance)!;

    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fallback handles AOT.")]
    private static CompiledBodyWriter? TryEnsureCompiledWriter(FastWritePlan plan)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported) return null;
        if (Interlocked.CompareExchange(ref plan.CompilationState, 1, 0) != 0)
            return plan.CompiledBody;

        // Only compile when all elements match plan.RootNamespace and are auto-properties of fast-supported shapes.
        if (plan.Elements.Length == 0) return null;
        for (int i = 0; i < plan.Elements.Length; i++)
        {
            FastWriteProp p = plan.Elements[i];
            if (p.AutoProp?.GetMethod is null) return null;
            if (!string.Equals(p.NamespaceUri, plan.RootNamespace, StringComparison.Ordinal)) return null;
            if (p.Kind == PropKind.ScalarElement)
            {
                if (p.IsNullableValueType) return null;
                if (GetCompiledScalarHelper(p.Scalar) is null) return null;
            }
            else if (p.Kind == PropKind.ScalarArray)
            {
                if (p.Scalar != ScalarKind.String || !string.Equals(p.ItemNamespace, p.NamespaceUri, StringComparison.Ordinal)) return null;
            }
            else if (p.Kind == PropKind.NestedElement)
            {
                if (p.ChildPlan is null || p.ChildPlan.HasAttributes) return null;
            }
            else if (p.Kind == PropKind.NestedList)
            {
                if (p.ChildPlan is null || p.ChildPlan.HasAttributes || !string.Equals(p.ItemNamespace, p.NamespaceUri, StringComparison.Ordinal)) return null;
            }
            else
            {
                return null;
            }
        }

        // Pre-compile child plans so nested calls dispatch directly without re-checking.
        for (int i = 0; i < plan.ChildPlans.Length; i++)
        {
            if (plan.ChildPlans[i] is { } cp && Volatile.Read(ref cp.CompilationState) == 0)
                TryEnsureCompiledWriter(cp);
        }

        var dm = new DynamicMethod(
            "StxFastWrite_" + plan.Type.Name,
            typeof(void),
            [typeof(FastWritePlan), typeof(object), typeof(FastUtf8Buffer).MakeByRefType(), typeof(string), typeof(bool), typeof(bool)],
            typeof(ReflectionFastWrite).Module,
            skipVisibility: true);

        ILGenerator il = dm.GetILGenerator();
        LocalBuilder typedLocal = il.DeclareLocal(plan.Type);
        LocalBuilder literalsLocal = il.DeclareLocal(typeof(byte[][]));

        // Exact runtime type check: if (instance.GetType() != typeof(T)) ThrowPolymorphism();
        Label typeOk = il.DefineLabel();
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, s_getTypeMethod);
        il.Emit(OpCodes.Ldtoken, plan.Type);
        il.Emit(OpCodes.Call, s_getTypeFromHandle);
        il.Emit(OpCodes.Beq_S, typeOk);
        il.Emit(OpCodes.Call, s_throwPoly);
        il.MarkLabel(typeOk);

        // var o = (T)instance;
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Castclass, plan.Type);
        il.Emit(OpCodes.Stloc, typedLocal);

        // byte[][] lits = plan.Literals;
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, s_literalsField);
        il.Emit(OpCodes.Stloc, literalsLocal);

        for (int i = 0; i < plan.Elements.Length; i++)
        {
            FastWriteProp p = plan.Elements[i];
            MethodInfo getter = p.AutoProp!.GetMethod!;
            int litBase = p.LiteralBase;

            if (p.Kind == PropKind.ScalarElement)
            {
                MethodInfo helper = GetCompiledScalarHelper(p.Scalar)!;
                il.Emit(OpCodes.Ldarg_2); // ref sb
                il.Emit(OpCodes.Ldloc, typedLocal);
                il.Emit(OpCodes.Callvirt, getter);
                EmitLoadLiteral(il, literalsLocal, litBase);     // OpenTag
                EmitLoadLiteral(il, literalsLocal, litBase + 1); // CloseTag
                if (p.Scalar == ScalarKind.String)
                {
                    EmitLoadLiteral(il, literalsLocal, litBase + 2); // EmptyTag
                    EmitLoadLiteral(il, literalsLocal, litBase + 3); // NilTag
                    il.Emit(OpCodes.Ldarg, 4); // ignoreNull
                }
                else
                {
                    il.Emit(OpCodes.Ldarg, 5); // ignoreDefault
                }
                il.Emit(OpCodes.Call, helper);
            }
            else if (p.Kind == PropKind.ScalarArray)
            {
                il.Emit(OpCodes.Ldarg_2); // ref sb
                il.Emit(OpCodes.Ldloc, typedLocal);
                il.Emit(OpCodes.Callvirt, getter);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, s_elementsField);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldarg, 4); // ignoreNull
                il.Emit(OpCodes.Call, s_writeStringArrayElem);
            }
            else if (p.Kind == PropKind.NestedElement)
            {
                il.Emit(OpCodes.Ldarg_2); // ref sb
                il.Emit(OpCodes.Ldloc, typedLocal);
                il.Emit(OpCodes.Callvirt, getter);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, s_childPlansField);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                EmitLoadLiteral(il, literalsLocal, litBase);     // OpenTag
                EmitLoadLiteral(il, literalsLocal, litBase + 1); // CloseTag
                EmitLoadLiteral(il, literalsLocal, litBase + 3); // NilTag
                il.Emit(OpCodes.Ldarg_3); // parentNs
                il.Emit(OpCodes.Ldarg, 4); // ignoreNull
                il.Emit(OpCodes.Ldarg, 5); // ignoreDefault
                il.Emit(OpCodes.Call, s_writeNestedElem);
            }
            else if (p.Kind == PropKind.NestedList)
            {
                MethodInfo genericHelper = s_writeNestedListElem.MakeGenericMethod(p.ChildPlan!.Type);
                il.Emit(OpCodes.Ldarg_2); // ref sb
                il.Emit(OpCodes.Ldloc, typedLocal);
                il.Emit(OpCodes.Callvirt, getter);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, s_elementsField);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, s_childPlansField);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldarg, 4); // ignoreNull
                il.Emit(OpCodes.Ldarg, 5); // ignoreDefault
                il.Emit(OpCodes.Call, genericHelper);
            }
        }

        il.Emit(OpCodes.Ret);
        var compiled = dm.CreateDelegate<CompiledBodyWriter>();
        plan.CompiledBody = compiled;
        return compiled;
    }

    private static void EmitLoadLiteral(ILGenerator il, LocalBuilder literalsLocal, int index)
    {
        il.Emit(OpCodes.Ldloc, literalsLocal);
        il.Emit(OpCodes.Ldc_I4, index);
        il.Emit(OpCodes.Ldelem_Ref);
    }

    private static MethodInfo? GetCompiledScalarHelper(ScalarKind kind) => kind switch
    {
        ScalarKind.String => s_writeStringElem,
        ScalarKind.Boolean => s_writeBoolElem,
        ScalarKind.Int32 => s_writeInt32Elem,
        ScalarKind.Int64 => s_writeInt64Elem,
        ScalarKind.Double => s_writeDoubleElem,
        ScalarKind.Single => s_writeSingleElem,
        ScalarKind.Decimal => s_writeDecimalElem,
        ScalarKind.DateTime => s_writeDateTimeElem,
        ScalarKind.Guid => s_writeGuidElem,
        _ => null
    };

    [DoesNotReturn]
    private static void ThrowPolymorphism() =>
        throw new NotSupportedException("Polymorphism requires an explicit converter (not implicit type truncation).");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteStringElementHelper(ref FastUtf8Buffer sb, string? value, byte[] openTag, byte[] closeTag, byte[] emptyTag, byte[] nilTag, bool ignoreNull)
    {
        if (value is null)
        {
            if (!ignoreNull) sb.WriteBytes(nilTag);
            return;
        }
        if (value.Length == 0)
        {
            sb.WriteBytes(emptyTag);
            return;
        }
        sb.WriteBytes(openTag);
        FastWriteValidation.Validate(value);
        FastXmlEscape.WriteText(ref sb, value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteBoolElementHelper(ref FastUtf8Buffer sb, bool value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && !value) return;
        sb.WriteBytes(openTag);
        sb.Write(value ? "true"u8 : "false"u8);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteInt32ElementHelper(ref FastUtf8Buffer sb, int value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == 0) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteInt64ElementHelper(ref FastUtf8Buffer sb, long value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == 0) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteDoubleElementHelper(ref FastUtf8Buffer sb, double value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == 0.0) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteSingleElementHelper(ref FastUtf8Buffer sb, float value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == 0.0f) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteDecimalElementHelper(ref FastUtf8Buffer sb, decimal value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == 0m) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteDateTimeElementHelper(ref FastUtf8Buffer sb, DateTime value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == default) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteGuidElementHelper(ref FastUtf8Buffer sb, Guid value, byte[] openTag, byte[] closeTag, bool ignoreDefault)
    {
        if (ignoreDefault && value == Guid.Empty) return;
        sb.WriteBytes(openTag);
        sb.WriteFormat(value);
        sb.WriteBytes(closeTag);
    }

    private static void WriteStringArrayElementHelper(ref FastUtf8Buffer sb, string?[]? array, FastWriteProp p, bool ignoreNull)
    {
        if (array is null)
        {
            if (!ignoreNull) sb.WriteBytes(p.NilTag);
            return;
        }
        if (array.Length == 0)
        {
            sb.WriteBytes(p.EmptyTag);
            return;
        }
        sb.WriteBytes(p.OpenTag);
        for (int i = 0; i < array.Length; i++)
        {
            string? item = array[i];
            if (item is null) sb.WriteBytes(p.ItemNilTag);
            else if (item.Length == 0) sb.WriteBytes(p.ItemEmptyTag);
            else
            {
                sb.WriteBytes(p.ItemOpenTag);
                FastWriteValidation.Validate(item);
                FastXmlEscape.WriteText(ref sb, item);
                sb.WriteBytes(p.ItemCloseTag);
            }
        }
        sb.WriteBytes(p.CloseTag);
    }

    private static void WriteNestedElementHelper(ref FastUtf8Buffer sb, object? value, FastWritePlan childPlan,
        byte[] openTag, byte[] closeTag, byte[] nilTag, string parentNs, bool ignoreNull, bool ignoreDefault)
    {
        if (value is null)
        {
            if (!ignoreNull) sb.WriteBytes(nilTag);
            return;
        }
        sb.WriteBytes(openTag);
        int bodyStart = sb.Length;
        CompiledBodyWriter? childCompiled = childPlan.CompiledBody;
        if (childCompiled is not null && string.Equals(parentNs, childPlan.RootNamespace, StringComparison.Ordinal))
        {
            childCompiled(childPlan, value, ref sb, parentNs, ignoreNull, ignoreDefault);
        }
        else
        {
            WriteBodyInterpreted(childPlan, value, ref sb, parentNs, 0, options: null, indented: false, ignoreNull, ignoreDefault);
        }
        if (sb.Length > bodyStart) sb.WriteBytes(closeTag);
        else { sb.Length = bodyStart - 1; sb.Write(" />"u8); }
    }

    private static void WriteNestedListElementHelper<TItem>(ref FastUtf8Buffer sb, List<TItem>? list, FastWriteProp p,
        FastWritePlan childPlan, bool ignoreNull, bool ignoreDefault) where TItem : class
    {
        if (list is null)
        {
            if (!ignoreNull) sb.WriteBytes(p.NilTag);
            return;
        }
        ReadOnlySpan<TItem> span = CollectionsMarshal.AsSpan(list);
        if (span.Length == 0)
        {
            sb.WriteBytes(p.EmptyTag);
            return;
        }
        sb.WriteBytes(p.OpenTag);
        byte[] itemOpen = p.ItemOpenTag;
        byte[] itemClose = p.ItemCloseTag;
        byte[] itemNil = p.ItemNilTag;
        string itemNs = p.ItemNamespace;
        CompiledBodyWriter? childCompiled = childPlan.CompiledBody;
        if (childCompiled is not null && string.Equals(itemNs, childPlan.RootNamespace, StringComparison.Ordinal))
        {
            for (int i = 0; i < span.Length; i++)
            {
                TItem? item = span[i];
                if (item is null) { sb.WriteBytes(itemNil); continue; }
                sb.WriteBytes(itemOpen);
                int bodyStart = sb.Length;
                childCompiled(childPlan, item, ref sb, itemNs, ignoreNull, ignoreDefault);
                if (sb.Length > bodyStart) sb.WriteBytes(itemClose);
                else { sb.Length = bodyStart - 1; sb.Write(" />"u8); }
            }
        }
        else
        {
            for (int i = 0; i < span.Length; i++)
            {
                TItem? item = span[i];
                if (item is null) { sb.WriteBytes(itemNil); continue; }
                sb.WriteBytes(itemOpen);
                int bodyStart = sb.Length;
                WriteBodyInterpreted(childPlan, item, ref sb, itemNs, 0, options: null, indented: false, ignoreNull, ignoreDefault);
                if (sb.Length > bodyStart) sb.WriteBytes(itemClose);
                else { sb.Length = bodyStart - 1; sb.Write(" />"u8); }
            }
        }
        sb.WriteBytes(p.CloseTag);
    }

    // -------------------------------------------------------------------------
    // Scalar & Validation Helpers
    // -------------------------------------------------------------------------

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

    private static bool IsDefaultScalar(ScalarKind kind, object value) => kind switch
    {
        ScalarKind.Boolean => !(bool)value,
        ScalarKind.Byte => (byte)value == 0,
        ScalarKind.SByte => (sbyte)value == 0,
        ScalarKind.Int16 => (short)value == 0,
        ScalarKind.UInt16 => (ushort)value == 0,
        ScalarKind.Int32 => (int)value == 0,
        ScalarKind.UInt32 => (uint)value == 0,
        ScalarKind.Int64 => (long)value == 0,
        ScalarKind.UInt64 => (ulong)value == 0,
        ScalarKind.Single => (float)value == 0f,
        ScalarKind.Double => (double)value == 0d,
        ScalarKind.Decimal => (decimal)value == 0m,
        ScalarKind.Guid => (Guid)value == Guid.Empty,
        ScalarKind.DateTime => (DateTime)value == default,
        ScalarKind.DateTimeOffset => (DateTimeOffset)value == default,
        ScalarKind.TimeSpan => (TimeSpan)value == TimeSpan.Zero,
        _ => false
    };

    private static void WriteScalarValue(ScalarKind kind, object value, ref FastUtf8Buffer sb)
    {
        switch (kind)
        {
            case ScalarKind.String:
                string s = (string)value;
                FastWriteValidation.Validate(s);
                FastXmlEscape.WriteText(ref sb, s);
                break;
            case ScalarKind.Boolean: sb.Write((bool)value ? "true"u8 : "false"u8); break;
            case ScalarKind.Byte: sb.WriteFormat((byte)value); break;
            case ScalarKind.SByte: sb.WriteFormat((sbyte)value); break;
            case ScalarKind.Int16: sb.WriteFormat((short)value); break;
            case ScalarKind.UInt16: sb.WriteFormat((ushort)value); break;
            case ScalarKind.Int32: sb.WriteFormat((int)value); break;
            case ScalarKind.UInt32: sb.WriteFormat((uint)value); break;
            case ScalarKind.Int64: sb.WriteFormat((long)value); break;
            case ScalarKind.UInt64: sb.WriteFormat((ulong)value); break;
            case ScalarKind.Single: sb.WriteFormat((float)value); break;
            case ScalarKind.Double: sb.WriteFormat((double)value); break;
            case ScalarKind.Decimal: sb.WriteFormat((decimal)value); break;
            case ScalarKind.Guid: sb.WriteFormat((Guid)value); break;
            case ScalarKind.DateTime: sb.WriteFormat((DateTime)value); break;
            case ScalarKind.DateTimeOffset: sb.WriteFormat((DateTimeOffset)value); break;
            case ScalarKind.TimeSpan: sb.WriteFormat((TimeSpan)value); break;
        }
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

    private static string EscapeAttr(string s) =>
        s.Replace("&", "&amp;", StringComparison.Ordinal)
         .Replace("\"", "&quot;", StringComparison.Ordinal)
         .Replace("<", "&lt;", StringComparison.Ordinal)
         .Replace(">", "&gt;", StringComparison.Ordinal);

    // -------------------------------------------------------------------------
    // Chunked Streaming UTF-8 Fast Writer (#475): PipeWriter & Stream (>16 KiB)
    // -------------------------------------------------------------------------

    private const int StreamingStringChunkChars = 4096;
    private static readonly byte[] s_defaultItemOpenTag = "<Item>"u8.ToArray();
    private static readonly byte[] s_defaultItemOpenPrefix = "<Item"u8.ToArray();
    private static readonly byte[] s_defaultItemCloseTag = "</Item>"u8.ToArray();
    private static readonly byte[] s_defaultItemEmptyTag = "<Item />"u8.ToArray();
    private static readonly byte[] s_defaultItemNilTag = Encoding.UTF8.GetBytes("<Item xsi:nil=\"true\" xmlns:xsi=\"" + XsiNamespace + "\" />");
    private static readonly byte[] s_defaultItemNilWithEmptyNsTag = Encoding.UTF8.GetBytes("<Item xsi:nil=\"true\" xmlns:xsi=\"" + XsiNamespace + "\" xmlns=\"\" />");
    private static readonly byte[] s_emptyNsDecl = " xmlns=\"\""u8.ToArray();

    internal readonly struct StreamingCollectionPlan
    {
        internal readonly bool IsArray;
        internal readonly ScalarKind Scalar;
        internal readonly FastWritePlan? ChildPlan;
        internal readonly string RootName;
        internal readonly string RootNamespace;

        internal StreamingCollectionPlan(bool isArray, ScalarKind scalar, FastWritePlan? childPlan, string rootName, string rootNamespace)
        {
            IsArray = isArray;
            Scalar = scalar;
            ChildPlan = childPlan;
            RootName = rootName;
            RootNamespace = rootNamespace;
        }
    }

    private sealed class StreamingStage : IDisposable
    {
        internal byte[] Buffer;
        internal int Pos;
        internal readonly int FlushThreshold;
        internal readonly XmlSerializer.StreamingBufferSink Sink;

        internal StreamingStage(XmlSerializer.StreamingBufferSink sink, int flushThreshold)
        {
            Sink = sink;
            FlushThreshold = flushThreshold;
            Buffer = ArrayPool<byte>.Shared.Rent(Math.Clamp(flushThreshold, 4096, 65536));
        }

        internal bool ShouldFlush => Pos >= FlushThreshold || Sink.ShouldFlush;
        internal Span<byte> RemainingSpan => Buffer.AsSpan(Pos);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void WriteBytes(byte[] bytes)
        {
            EnsureCapacity(bytes.Length);
            bytes.AsSpan().CopyTo(Buffer.AsSpan(Pos));
            Pos += bytes.Length;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void WriteSpan(ReadOnlySpan<byte> bytes)
        {
            EnsureCapacity(bytes.Length);
            bytes.CopyTo(Buffer.AsSpan(Pos));
            Pos += bytes.Length;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void WriteByte(byte value)
        {
            EnsureCapacity(1);
            Buffer[Pos++] = value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void EnsureCapacity(int additional)
        {
            long required = (long)Pos + additional;
            if (required <= Buffer.Length) return;
            GrowBuffer(required);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void GrowBuffer(long required)
        {
            if (required > Array.MaxLength)
                throw new InvalidOperationException("Streaming XML buffer capacity exceeded.");
            long doubled = (long)Buffer.Length * 2;
            int next = (int)Math.Min(Math.Max(doubled, required), Array.MaxLength);
            byte[] rented = ArrayPool<byte>.Shared.Rent(next);
            Buffer.AsSpan(0, Pos).CopyTo(rented);
            ArrayPool<byte>.Shared.Return(Buffer);
            Buffer = rented;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void CommitFrom(ref FastUtf8Buffer sb)
        {
            if (!sb.HasGrown)
            {
                Pos += sb.Length;
                return;
            }
            CommitGrown(ref sb);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void CommitGrown(ref FastUtf8Buffer sb)
        {
            ReadOnlySpan<byte> written = sb.WrittenSpan;
            EnsureCapacity(written.Length);
            written.CopyTo(Buffer.AsSpan(Pos));
            Pos += written.Length;
        }

        internal ValueTask FlushIfThresholdAsync(CancellationToken cancellationToken)
        {
            if (Pos >= FlushThreshold)
            {
                int count = Pos;
                Pos = 0;
                return Sink.WriteAndFlushChunkAsync(Buffer.AsMemory(0, count), cancellationToken);
            }
            if (Sink.ShouldFlush)
            {
                return Sink.FlushThresholdAsync(cancellationToken);
            }
            return default;
        }

        internal ValueTask FlushFinalAsync(CancellationToken cancellationToken)
        {
            if (Pos > 0)
            {
                int count = Pos;
                Pos = 0;
                return Sink.WriteAndFlushFinalAsync(Buffer.AsMemory(0, count), cancellationToken);
            }
            return Sink.FlushFinalAsync(cancellationToken);
        }

        public void Dispose()
        {
            byte[] buf = Buffer;
            Buffer = [];
            Pos = 0;
            if (buf.Length > 0)
                ArrayPool<byte>.Shared.Return(buf);
            Sink.Dispose();
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TryGetStreamingCollectionPlan(
        object? value, Type type, string rootName, string rootNs,
        XmlSerializerOptions options, XmlTypeInfo? rootInfo, out StreamingCollectionPlan plan)
    {
        plan = default;
        if (value is null ||
            value.GetType() != type ||
            options.Converters.Count != 0 ||
            options.IgnoreReferenceCycles ||
            options.UseXsiTypeDiscriminator ||
            options.UseCollectionPropertyNameAsItemName ||
            options.RespectNullableAnnotations ||
            options.DictionaryKeyPolicy is not null ||
            options.DefaultIgnoreCondition is not (XmlIgnoreCondition.Never or XmlIgnoreCondition.WhenWritingNull or XmlIgnoreCondition.WhenWritingDefault))
            return false;

        if (rootInfo is not null && (rootInfo.PolymorphicBase is not null || rootInfo.SerializeHandler is not null))
            return false;

        if (!IsSafeName(rootName, out bool valid4e) || !IsSafeNamespace(rootNs))
            return false;
        if (options.XmlEdition == Xml10Edition.Fourth && !valid4e)
            return false;

        bool isArray;
        Type elemType;
        if (type.IsSZArray)
        {
            if (type == typeof(byte[])) return false;
            isArray = true;
            elemType = type.GetElementType()!;
        }
        else if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
        {
            isArray = false;
            elemType = type.GetGenericArguments()[0];
        }
        else
        {
            return false;
        }

        Type actualItem = Nullable.GetUnderlyingType(elemType) ?? elemType;
        ScalarKind scalar = GetScalarKind(actualItem);
        if (scalar != ScalarKind.None)
        {
            if (options.MaxDepth < 2) return false;
            plan = new StreamingCollectionPlan(isArray, scalar, null, rootName, rootNs);
            return true;
        }

        if (Scalar.IsSupported(elemType) || Scalar.IsSupported(actualItem))
            return false;

        bool allowNested = rootInfo is null &&
            options.TypeInfoResolver is null or ReflectionXmlTypeInfoResolver or XmlSerializerContext;
        if (!allowNested || !elemType.IsClass || elemType == typeof(object) || elemType.IsAbstract ||
            typeof(IEnumerable).IsAssignableFrom(elemType))
            return false;

        XmlTypeInfo? childInfo = TryResolveChildTypeInfoNoSideEffects(elemType, options);
        if (childInfo is null) return false;
        FastWritePlan? cp = GetOrBuildPlan(childInfo, options, allowNested: true, visiting: null);
        if (cp is null) return false;
        if (options.MaxDepth < 1 + cp.RequiredMaxDepth) return false;
        if (options.XmlEdition == Xml10Edition.Fourth && !cp.ValidForFourthEdition) return false;

        plan = new StreamingCollectionPlan(isArray, ScalarKind.None, cp, rootName, rootNs);
        return true;
    }

    internal static async Task WriteStreamingRootAsync(
        FastWritePlan plan, object value, XmlSerializerOptions options,
        XmlSerializer.StreamingBufferSink sink, CancellationToken cancellationToken)
    {
        bool ignoreNull = options.IgnoreNullValues || options.DefaultIgnoreCondition != XmlIgnoreCondition.Never;
        bool ignoreDefault = options.DefaultIgnoreCondition == XmlIgnoreCondition.WhenWritingDefault;
        bool indented = options.WriteIndented;

        using var stage = new StreamingStage(sink, options.DefaultBufferSize);
        if (plan.HasAttributes)
        {
            WriteStartPrefixWithAttributesToStage(stage, plan, value, plan.RootOpenPrefix, plan.RootNsSuffix, includeNs: plan.RootNsSuffix.Length != 0, ignoreDefault);
        }
        else
        {
            stage.WriteBytes(plan.RootOpenPrefix);
            if (plan.RootNsSuffix.Length != 0) stage.WriteBytes(plan.RootNsSuffix);
        }

        bool wrote = await WriteBodyStreamingAsync(
            stage, plan, value, plan.RootNamespace, depth: 0, options, indented, ignoreNull, ignoreDefault, cancellationToken).ConfigureAwait(false);
        if (stage.Sink.IsCompleted) return;
        cancellationToken.ThrowIfCancellationRequested();

        if (wrote)
        {
            if (indented) WriteLayoutToStage(stage, options, depth: 0);
            stage.WriteBytes(plan.RootCloseTag);
        }
        else
        {
            stage.WriteSpan(" />"u8);
        }

        await stage.FlushFinalAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
    }

    internal static async Task WriteStreamingCollectionAsync(
        StreamingCollectionPlan col, object value, XmlSerializerOptions options,
        XmlSerializer.StreamingBufferSink sink, CancellationToken cancellationToken)
    {
        bool ignoreNull = options.IgnoreNullValues || options.DefaultIgnoreCondition != XmlIgnoreCondition.Never;
        bool ignoreDefault = options.DefaultIgnoreCondition == XmlIgnoreCondition.WhenWritingDefault;
        bool indented = options.WriteIndented;
        bool itemSameNs = col.RootNamespace.Length == 0;

        using var stage = new StreamingStage(sink, options.DefaultBufferSize);
        int count = col.IsArray ? ((Array)value).Length : ((IList)value).Count;
        if (count == 0)
        {
            WriteUtf8RootOpenPrefix(stage, col.RootName, col.RootNamespace);
            stage.WriteSpan(" />"u8);
            await stage.FlushFinalAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return;
        }

        WriteUtf8RootOpenPrefix(stage, col.RootName, col.RootNamespace);
        stage.WriteByte((byte)'>');

        if (col.Scalar != ScalarKind.None)
        {
            await WriteScalarItemsStreamingAsync(
                stage, col.IsArray, value, count, col.Scalar,
                s_defaultItemOpenTag, s_defaultItemOpenPrefix, s_emptyNsDecl, s_defaultItemCloseTag,
                s_defaultItemEmptyTag, s_defaultItemNilTag, s_defaultItemNilWithEmptyNsTag,
                itemSameNs, itemDepth: 1, options, indented, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await WriteNestedItemsStreamingAsync(
                stage, col.IsArray, value, count, col.ChildPlan!,
                s_defaultItemOpenPrefix, s_emptyNsDecl, s_defaultItemCloseTag,
                s_defaultItemNilTag, s_defaultItemNilWithEmptyNsTag,
                itemNamespace: "", itemSameNs, itemDepth: 1, options, indented, ignoreNull, ignoreDefault, cancellationToken).ConfigureAwait(false);
        }

        if (stage.Sink.IsCompleted) return;
        cancellationToken.ThrowIfCancellationRequested();

        if (indented) WriteLayoutToStage(stage, options, depth: 0);
        stage.WriteSpan("</"u8);
        WriteUtf8StringToStage(stage, col.RootName);
        stage.WriteByte((byte)'>');

        await stage.FlushFinalAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static async ValueTask<bool> WriteBodyStreamingAsync(
        StreamingStage stage, FastWritePlan plan, object value, string parentNs,
        int depth, XmlSerializerOptions options, bool indented, bool ignoreNull, bool ignoreDefault,
        CancellationToken cancellationToken)
    {
        if (value.GetType() != plan.Type)
            throw new NotSupportedException("Polymorphism requires an explicit converter (not implicit type truncation).");

        bool wrote = false;
        FastWriteProp[] elems = plan.Elements;
        for (int i = 0; i < elems.Length; i++)
        {
            if (stage.Sink.IsCompleted) return wrote;
            cancellationToken.ThrowIfCancellationRequested();

            FastWriteProp p = elems[i];
            object? member = p.Getter(value);
            if (member is null)
            {
                if (options.IgnoreNullValues) continue;
                if (p.MemberType.IsValueType && !p.IsNullableValueType)
                    throw new InvalidOperationException($"Null cannot represent '{p.MemberType}'.");
                if (ignoreNull) continue;
                if (!wrote) { stage.WriteByte((byte)'>'); wrote = true; }
                if (indented) WriteLayoutToStage(stage, options, depth + 1);
                stage.WriteBytes(string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal) ? p.NilTag : p.NilWithNsTag);
                if (stage.ShouldFlush)
                {
                    await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
                    if (stage.Sink.IsCompleted) return wrote;
                }
                continue;
            }

            if (p.Kind == PropKind.ScalarElement)
            {
                if (p.AutoProp is null && !p.ActualType.IsInstanceOfType(member))
                {
#pragma warning disable MA0015 // Contract pins ParamName == null for malformed getter assignability failures.
                    throw new ArgumentException($"Value is not assignable to '{p.MemberType}'.");
#pragma warning restore MA0015
                }
                if (ignoreDefault && !p.IsNullableValueType && IsDefaultScalar(p.Scalar, member)) continue;
                if (!wrote) { stage.WriteByte((byte)'>'); wrote = true; }
                if (indented) WriteLayoutToStage(stage, options, depth + 1);
                bool sameNs = string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
                if (p.Scalar == ScalarKind.String)
                {
                    string str = (string)member;
                    if (str.Length == 0)
                    {
                        stage.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
                    }
                    else if (str.Length > StreamingStringChunkChars)
                    {
                        await WriteLargeStringElementAsync(
                            stage, p.OpenTag, p.OpenPrefix, p.NsDecl, p.CloseTag, sameNs, str, cancellationToken).ConfigureAwait(false);
                        if (stage.Sink.IsCompleted) return wrote;
                    }
                    else
                    {
                        WriteShortStringElementToStage(stage, p, sameNs, str);
                    }
                }
                else
                {
                    WriteScalarElementToStage(stage, p, sameNs, member);
                }
                if (stage.ShouldFlush)
                {
                    await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
                    if (stage.Sink.IsCompleted) return wrote;
                }
                continue;
            }

            if (p.Kind == PropKind.NestedElement)
            {
                FastWritePlan child = p.ChildPlan!;
                if (p.AutoProp is null && !child.Type.IsInstanceOfType(member))
                    throw new ArgumentException($"Value is not assignable to '{p.MemberType}'.", nameof(value));
                if (member.GetType() != child.Type)
                    throw new NotSupportedException("Polymorphism requires an explicit converter (not implicit type truncation).");
                if (!wrote) { stage.WriteByte((byte)'>'); wrote = true; }
                if (indented) WriteLayoutToStage(stage, options, depth + 1);
                bool sameNs = string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
                if (CanWriteFlatSynchronously(child, member))
                {
                    WriteFlatNestedElementToStage(stage, child, member, p.OpenPrefix, p.NsDecl, p.CloseTag, p.NamespaceUri, sameNs, depth + 1, options, indented, ignoreNull, ignoreDefault);
                }
                else
                {
                    await WriteNestedElementStreamingAsync(
                        stage, child, member, p.OpenPrefix, p.NsDecl, p.CloseTag, p.NamespaceUri, sameNs,
                        depth + 1, options, indented, ignoreNull, ignoreDefault, cancellationToken).ConfigureAwait(false);
                    if (stage.Sink.IsCompleted) return wrote;
                }
                if (stage.ShouldFlush)
                {
                    await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
                    if (stage.Sink.IsCompleted) return wrote;
                }
                continue;
            }

            // Collections: ScalarArray, ScalarList, NestedArray, NestedList
            if (p.AutoProp is null && !p.MemberType.IsInstanceOfType(member))
                throw new ArgumentException($"Value is not assignable to '{p.MemberType}'.", nameof(value));
            if (!wrote) { stage.WriteByte((byte)'>'); wrote = true; }
            await WriteCollectionStreamingAsync(stage, p, member, parentNs, depth, options, indented, ignoreNull, ignoreDefault, cancellationToken).ConfigureAwait(false);
            if (stage.Sink.IsCompleted) return wrote;
            if (stage.ShouldFlush)
            {
                await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
                if (stage.Sink.IsCompleted) return wrote;
            }
        }

        return wrote;
    }

    private static async ValueTask WriteNestedElementStreamingAsync(
        StreamingStage stage, FastWritePlan child, object member,
        byte[] openPrefix, byte[] nsDecl, byte[] closeTag, string elemNs, bool sameNs,
        int depth, XmlSerializerOptions options, bool indented, bool ignoreNull, bool ignoreDefault,
        CancellationToken cancellationToken)
    {
        if (child.HasAttributes)
        {
            WriteStartPrefixWithAttributesToStage(stage, child, member, openPrefix, nsDecl, includeNs: !sameNs, ignoreDefault);
        }
        else
        {
            stage.WriteBytes(openPrefix);
            if (!sameNs) stage.WriteBytes(nsDecl);
        }

        bool childWrote = await WriteBodyStreamingAsync(
            stage, child, member, elemNs, depth, options, indented, ignoreNull, ignoreDefault, cancellationToken).ConfigureAwait(false);
        if (stage.Sink.IsCompleted) return;
        if (childWrote)
        {
            if (indented) WriteLayoutToStage(stage, options, depth);
            stage.WriteBytes(closeTag);
        }
        else
        {
            stage.WriteSpan(" />"u8);
        }
    }

    private static async ValueTask WriteCollectionStreamingAsync(
        StreamingStage stage, FastWriteProp p, object collectionObj, string parentNs,
        int depth, XmlSerializerOptions options, bool indented, bool ignoreNull, bool ignoreDefault,
        CancellationToken cancellationToken)
    {
        bool sameNs = string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        bool itemSameNs = string.Equals(p.ItemNamespace, p.NamespaceUri, StringComparison.Ordinal);
        if (indented) WriteLayoutToStage(stage, options, depth + 1);

        bool isArray = p.Kind is PropKind.ScalarArray or PropKind.NestedArray;
        int count = isArray ? ((Array)collectionObj).Length : ((IList)collectionObj).Count;
        if (count == 0)
        {
            stage.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return;
        }

        if (sameNs)
        {
            stage.WriteBytes(p.OpenTag);
        }
        else
        {
            stage.WriteBytes(p.OpenPrefix);
            stage.WriteBytes(p.NsDecl);
            stage.WriteByte((byte)'>');
        }

        if (p.Kind is PropKind.ScalarArray or PropKind.ScalarList)
        {
            await WriteScalarItemsStreamingAsync(
                stage, isArray, collectionObj, count, p.Scalar,
                p.ItemOpenTag, p.ItemOpenPrefix, p.ItemNsDecl, p.ItemCloseTag,
                p.ItemEmptyTag, p.ItemNilTag, p.ItemNilWithNsTag,
                itemSameNs, depth + 2, options, indented, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await WriteNestedItemsStreamingAsync(
                stage, isArray, collectionObj, count, p.ChildPlan!,
                p.ItemOpenPrefix, p.ItemNsDecl, p.ItemCloseTag,
                p.ItemNilTag, p.ItemNilWithNsTag,
                p.ItemNamespace, itemSameNs, depth + 2, options, indented, ignoreNull, ignoreDefault, cancellationToken).ConfigureAwait(false);
        }

        if (stage.Sink.IsCompleted) return;
        if (indented) WriteLayoutToStage(stage, options, depth + 1);
        stage.WriteBytes(p.CloseTag);
    }

    private static async ValueTask WriteScalarItemsStreamingAsync(
        StreamingStage stage, bool isArray, object collectionObj, int count, ScalarKind scalar,
        byte[] itemOpenTag, byte[] itemOpenPrefix, byte[] itemNsDecl, byte[] itemCloseTag,
        byte[] itemEmptyTag, byte[] itemNilTag, byte[] itemNilWithNsTag,
        bool itemSameNs, int itemDepth, XmlSerializerOptions options, bool indented,
        CancellationToken cancellationToken)
    {
        int index = 0;
        Array? arr = isArray ? (Array)collectionObj : null;
        IList? list = isArray ? null : (IList)collectionObj;

        while (index < count)
        {
            if (stage.Sink.IsCompleted) return;
            cancellationToken.ThrowIfCancellationRequested();

            index = WriteScalarItemsBatch(
                stage, arr, list, index, count, scalar,
                itemOpenTag, itemOpenPrefix, itemNsDecl, itemCloseTag,
                itemEmptyTag, itemNilTag, itemNilWithNsTag,
                itemSameNs, itemDepth, options, indented);

            if (stage.ShouldFlush)
            {
                await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
                if (stage.Sink.IsCompleted) return;
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (index < count && scalar == ScalarKind.String)
            {
                object? nextItem = arr is not null ? arr.GetValue(index) : list![index];
                if (nextItem is string largeStr && largeStr.Length > StreamingStringChunkChars)
                {
                    if (indented) WriteLayoutToStage(stage, options, itemDepth);
                    await WriteLargeStringElementAsync(
                        stage, itemOpenTag, itemOpenPrefix, itemNsDecl, itemCloseTag, itemSameNs, largeStr, cancellationToken).ConfigureAwait(false);
                    index++;
                    if (stage.Sink.IsCompleted) return;
                    if (stage.ShouldFlush)
                    {
                        await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
                        if (stage.Sink.IsCompleted) return;
                    }
                }
            }
        }
    }

    private static int WriteScalarItemsBatch(
        StreamingStage stage, Array? arr, IList? list, int startIndex, int count, ScalarKind scalar,
        byte[] itemOpenTag, byte[] itemOpenPrefix, byte[] itemNsDecl, byte[] itemCloseTag,
        byte[] itemEmptyTag, byte[] itemNilTag, byte[] itemNilWithNsTag,
        bool itemSameNs, int itemDepth, XmlSerializerOptions options, bool indented)
    {
        int threshold = stage.FlushThreshold;
        int basePos = stage.Pos;
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        int i = startIndex;
        try
        {
            for (; i < count; i++)
            {
                object? item = arr is not null ? arr.GetValue(i) : list![i];
                if (scalar == ScalarKind.String && item is string largeStr && largeStr.Length > StreamingStringChunkChars)
                    break;

                if (indented) AppendLayout(ref sb, options, itemDepth);
                if (item is null)
                {
                    sb.WriteBytes(itemSameNs ? itemNilTag : itemNilWithNsTag);
                }
                else if (scalar == ScalarKind.String)
                {
                    string s = (string)item;
                    if (s.Length == 0)
                    {
                        if (itemSameNs) sb.WriteBytes(itemEmptyTag);
                        else { sb.WriteBytes(itemOpenPrefix); sb.WriteBytes(itemNsDecl); sb.Write(" />"u8); }
                    }
                    else
                    {
                        if (itemSameNs) sb.WriteBytes(itemOpenTag);
                        else { sb.WriteBytes(itemOpenPrefix); sb.WriteBytes(itemNsDecl); sb.WriteByte((byte)'>'); }
                        FastWriteValidation.Validate(s);
                        FastXmlEscape.WriteText(ref sb, s.AsSpan());
                        sb.WriteBytes(itemCloseTag);
                    }
                }
                else
                {
                    if (itemSameNs) sb.WriteBytes(itemOpenTag);
                    else { sb.WriteBytes(itemOpenPrefix); sb.WriteBytes(itemNsDecl); sb.WriteByte((byte)'>'); }
                    WriteScalarValue(scalar, item, ref sb);
                    sb.WriteBytes(itemCloseTag);
                }

                if (basePos + sb.Length >= threshold)
                {
                    i++;
                    break;
                }
            }
            stage.CommitFrom(ref sb);
            return i;
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static async ValueTask WriteNestedItemsStreamingAsync(
        StreamingStage stage, bool isArray, object collectionObj, int count, FastWritePlan child,
        byte[] itemOpenPrefix, byte[] itemNsDecl, byte[] itemCloseTag,
        byte[] itemNilTag, byte[] itemNilWithNsTag,
        string itemNamespace, bool itemSameNs, int itemDepth,
        XmlSerializerOptions options, bool indented, bool ignoreNull, bool ignoreDefault,
        CancellationToken cancellationToken)
    {
        Array? arr = isArray ? (Array)collectionObj : null;
        IList? list = isArray ? null : (IList)collectionObj;

        if (!child.HasCollections && !child.HasNestedChildren && (child.AllAutoProperties || child.StringElements.Length == 0))
        {
            int index = 0;
            while (index < count)
            {
                if (stage.Sink.IsCompleted) return;
                cancellationToken.ThrowIfCancellationRequested();

                index = WriteFlatNestedItemsBatch(
                    stage, arr, list, index, count, child,
                    itemOpenPrefix, itemNsDecl, itemCloseTag, itemNilTag, itemNilWithNsTag,
                    itemNamespace, itemSameNs, itemDepth, options, indented, ignoreNull, ignoreDefault);

                if (stage.ShouldFlush)
                {
                    await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
                    if (stage.Sink.IsCompleted) return;
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (index < count && child.StringElements.Length != 0)
                {
                    object? largeItem = arr is not null ? arr.GetValue(index) : list![index];
                    if (largeItem is not null && largeItem.GetType() == child.Type && HasLargeStringElement(child, largeItem))
                    {
                        if (indented) WriteLayoutToStage(stage, options, itemDepth);
                        await WriteNestedElementStreamingAsync(
                            stage, child, largeItem, itemOpenPrefix, itemNsDecl, itemCloseTag, itemNamespace, itemSameNs,
                            itemDepth, options, indented, ignoreNull, ignoreDefault, cancellationToken).ConfigureAwait(false);
                        index++;
                        if (stage.Sink.IsCompleted) return;
                        if (stage.ShouldFlush)
                        {
                            await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
                            if (stage.Sink.IsCompleted) return;
                        }
                    }
                }
            }
            return;
        }

        for (int i = 0; i < count; i++)
        {
            if (stage.Sink.IsCompleted) return;
            cancellationToken.ThrowIfCancellationRequested();

            if (indented) WriteLayoutToStage(stage, options, itemDepth);
            object? item = arr is not null ? arr.GetValue(i) : list![i];
            if (item is null)
            {
                stage.WriteBytes(itemSameNs ? itemNilTag : itemNilWithNsTag);
            }
            else
            {
                if (item.GetType() != child.Type)
                    throw new NotSupportedException("Polymorphism requires an explicit converter (not implicit type truncation).");
                await WriteNestedElementStreamingAsync(
                    stage, child, item, itemOpenPrefix, itemNsDecl, itemCloseTag, itemNamespace, itemSameNs,
                    itemDepth, options, indented, ignoreNull, ignoreDefault, cancellationToken).ConfigureAwait(false);
                if (stage.Sink.IsCompleted) return;
            }

            if (stage.ShouldFlush)
            {
                await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
                if (stage.Sink.IsCompleted) return;
            }
        }
    }

    private static int WriteFlatNestedItemsBatch(
        StreamingStage stage, Array? arr, IList? list, int startIndex, int count, FastWritePlan child,
        byte[] itemOpenPrefix, byte[] itemNsDecl, byte[] itemCloseTag,
        byte[] itemNilTag, byte[] itemNilWithNsTag,
        string itemNamespace, bool itemSameNs, int itemDepth,
        XmlSerializerOptions options, bool indented, bool ignoreNull, bool ignoreDefault)
    {
        int threshold = stage.FlushThreshold;
        int basePos = stage.Pos;
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        int i = startIndex;
        try
        {
            for (; i < count; i++)
            {
                object? item = arr is not null ? arr.GetValue(i) : list![i];
                if (item is not null && child.StringElements.Length != 0 && item.GetType() == child.Type && HasLargeStringElement(child, item))
                    break;

                if (indented) AppendLayout(ref sb, options, itemDepth);
                if (item is null)
                {
                    sb.WriteBytes(itemSameNs ? itemNilTag : itemNilWithNsTag);
                }
                else
                {
                    if (item.GetType() != child.Type)
                        throw new NotSupportedException("Polymorphism requires an explicit converter (not implicit type truncation).");
                    sb.WriteBytes(itemOpenPrefix);
                    if (child.HasAttributes) WriteAttributes(child, item, ref sb, ignoreDefault);
                    if (!itemSameNs) sb.WriteBytes(itemNsDecl);
                    int tagEnd = sb.Length;
                    sb.WriteByte((byte)'>');
                    WriteBodyDispatch(child, item, ref sb, itemNamespace, itemDepth, options, indented, ignoreNull, ignoreDefault);
                    if (sb.Length > tagEnd + 1) sb.WriteBytes(itemCloseTag);
                    else { sb.Length = tagEnd; sb.Write(" />"u8); }
                }

                if (basePos + sb.Length >= threshold)
                {
                    i++;
                    break;
                }
            }
            stage.CommitFrom(ref sb);
            return i;
        }
        finally
        {
            sb.Dispose();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CanWriteFlatSynchronously(FastWritePlan child, object instance)
    {
        if (child.HasCollections || child.HasNestedChildren) return false;
        if (child.StringElements.Length == 0) return true;
        if (!child.AllAutoProperties) return false;
        return !HasLargeStringElement(child, instance);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasLargeStringElement(FastWritePlan plan, object instance)
    {
        FastWriteProp[] stringElems = plan.StringElements;
        for (int i = 0; i < stringElems.Length; i++)
        {
            if (stringElems[i].Getter(instance) is string s && s.Length > StreamingStringChunkChars)
                return true;
        }
        return false;
    }

    private static async ValueTask WriteLargeStringElementAsync(
        StreamingStage stage, byte[] openTag, byte[] openPrefix, byte[] nsDecl, byte[] closeTag,
        bool sameNs, string text, CancellationToken cancellationToken)
    {
        FastWriteValidation.Validate(text);
        if (sameNs)
        {
            stage.WriteBytes(openTag);
        }
        else
        {
            stage.WriteBytes(openPrefix);
            stage.WriteBytes(nsDecl);
            stage.WriteByte((byte)'>');
        }

        int offset = 0;
        while (offset < text.Length)
        {
            if (stage.Sink.IsCompleted) return;
            cancellationToken.ThrowIfCancellationRequested();
            int chunkCount = Math.Min(StreamingStringChunkChars, text.Length - offset);
            if (offset + chunkCount < text.Length && char.IsHighSurrogate(text[offset + chunkCount - 1]))
                chunkCount--;
            WriteEscapedChunkToStage(stage, text.AsSpan(offset, chunkCount));
            offset += chunkCount;
            if (stage.ShouldFlush)
            {
                await stage.FlushIfThresholdAsync(cancellationToken).ConfigureAwait(false);
                if (stage.Sink.IsCompleted) return;
            }
        }
        stage.WriteBytes(closeTag);
    }

    private static void WriteEscapedChunkToStage(StreamingStage stage, ReadOnlySpan<char> chunk)
    {
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        try
        {
            FastXmlEscape.WriteText(ref sb, chunk);
            stage.CommitFrom(ref sb);
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static void WriteStartPrefixWithAttributesToStage(
        StreamingStage stage, FastWritePlan plan, object instance,
        byte[] openPrefix, byte[] nsDecl, bool includeNs, bool ignoreDefault)
    {
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        try
        {
            sb.WriteBytes(openPrefix);
            WriteAttributes(plan, instance, ref sb, ignoreDefault);
            if (includeNs) sb.WriteBytes(nsDecl);
            stage.CommitFrom(ref sb);
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static void WriteShortStringElementToStage(StreamingStage stage, FastWriteProp p, bool sameNs, string str)
    {
        FastWriteValidation.Validate(str);
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        try
        {
            WriteOpenTag(ref sb, p, sameNs);
            FastXmlEscape.WriteText(ref sb, str.AsSpan());
            sb.WriteBytes(p.CloseTag);
            stage.CommitFrom(ref sb);
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static void WriteScalarElementToStage(StreamingStage stage, FastWriteProp p, bool sameNs, object member)
    {
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        try
        {
            WriteOpenTag(ref sb, p, sameNs);
            WriteScalarValue(p.Scalar, member, ref sb);
            sb.WriteBytes(p.CloseTag);
            stage.CommitFrom(ref sb);
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static void WriteFlatNestedElementToStage(
        StreamingStage stage, FastWritePlan child, object member,
        byte[] openPrefix, byte[] nsDecl, byte[] closeTag, string elemNs, bool sameNs,
        int depth, XmlSerializerOptions options, bool indented, bool ignoreNull, bool ignoreDefault)
    {
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        try
        {
            sb.WriteBytes(openPrefix);
            if (child.HasAttributes) WriteAttributes(child, member, ref sb, ignoreDefault);
            if (!sameNs) sb.WriteBytes(nsDecl);
            int tagEnd = sb.Length;
            sb.WriteByte((byte)'>');
            WriteBodyDispatch(child, member, ref sb, elemNs, depth, options, indented, ignoreNull, ignoreDefault);
            if (sb.Length > tagEnd + 1) sb.WriteBytes(closeTag);
            else { sb.Length = tagEnd; sb.Write(" />"u8); }
            stage.CommitFrom(ref sb);
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static void WriteLayoutToStage(StreamingStage stage, XmlSerializerOptions options, int depth)
    {
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        try
        {
            AppendLayout(ref sb, options, depth);
            stage.CommitFrom(ref sb);
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static void WriteUtf8RootOpenPrefix(StreamingStage stage, string rootName, string rootNamespace)
    {
        stage.WriteByte((byte)'<');
        WriteUtf8StringToStage(stage, rootName);
        if (rootNamespace.Length != 0)
        {
            stage.WriteSpan(" xmlns=\""u8);
            WriteUtf8StringToStage(stage, EscapeAttr(rootNamespace));
            stage.WriteByte((byte)'"');
        }
    }

    private static void WriteUtf8StringToStage(StreamingStage stage, string text)
    {
        int byteCount = Encoding.UTF8.GetByteCount(text);
        stage.EnsureCapacity(byteCount);
        stage.Pos += Encoding.UTF8.GetBytes(text, stage.RemainingSpan);
    }
}
