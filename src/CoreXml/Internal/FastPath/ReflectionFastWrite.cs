using System.Buffers;
using System.Buffers.Text;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Text;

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
    private static readonly ConditionalWeakTable<XmlSerializerOptions, ConcurrentDictionary<XmlTypeInfo, object>> s_optionsScopedWritePlans = new();

    internal delegate void CompiledBodyWriter(FastWritePlan plan, object instance, ref FastUtf8Buffer sb, string parentNs, int depth, XmlSerializerOptions options, bool ignoreNull, bool ignoreDefault);
    internal delegate void CompiledCoreBodyWriter(FastWritePlan plan, object instance, CoreXmlWriter writer, bool ignoreNull, bool ignoreDefault);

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
                history.ToArray(),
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
    }

    internal sealed class FastWritePlan
    {
        internal readonly Type Type;
        internal readonly string RootName;
        internal readonly string RootNamespace;
        internal readonly string BodyDefaultNamespace;
        internal readonly bool ValidForFourthEdition;
        internal readonly int RequiredMaxDepth;
        internal readonly bool HasAttributes;
        internal readonly bool HasNamespaces;
        internal readonly bool HasNestedChildren;
        internal readonly bool HasCollections;
        internal readonly bool HasTextProp;
        internal readonly bool AllAutoProperties;
        internal readonly bool HasRequiredAttributes;
        internal readonly bool HasExplicitNeverIgnoreCondition;
        internal readonly bool HasDateTimeOffset;
        internal readonly bool UseDataContractDateTimeOffset;
        internal readonly bool HasEnums;
        internal readonly bool UseDataContractEnums;
        internal readonly bool HasIsReference;
        internal readonly bool HasImmutableArray;
        internal readonly bool HasLeafConverters;
        internal readonly bool HasDefaultValues;
        internal bool CanPrecompute => AllAutoProperties && !HasRequiredAttributes && !HasLeafConverters;
        internal readonly WeakReference<XmlSerializerContext>? ContextOwner;
        internal readonly FastWriteAttr? TextProp;
        internal readonly FastWriteProp[] StringElements;
        internal readonly byte[] RootOpenTag;         // "<Root>" or "<a:Root xmlns:b=\"...\" xmlns:a=\"...\">"
        internal readonly byte[] RootOpenPrefix;      // "<Root" or "<a:Root"
        internal readonly byte[] RootHoistedNsPrefix; // "" or " xmlns:b=\"...\"" (emitted before user attributes)
        internal readonly byte[] RootNsSuffix;        // "" or " xmlns=\"...\"" / " xmlns:a=\"...\"" (deferred after user attributes)
        internal readonly byte[] RootCloseTag;        // "</Root>" or "</a:Root>"
        internal readonly byte[] RootSelfCloseTag;    // "<Root />" or "<a:Root ... />"
        internal readonly FastWriteAttr[] Attributes;
        internal readonly FastWriteProp[] Elements;
        internal readonly byte[][] Literals;          // Indexed by compiled IL
        internal readonly FastWritePlan?[] ChildPlans;
        internal int HitCount;
        internal volatile CompiledBodyWriter? CompiledBody;
        internal int CompilationState;
        internal int CoreWriterHitCount;
        internal volatile CompiledCoreBodyWriter? CompiledCoreWriter;
        internal int CoreWriterCompilationState;

        internal FastWritePlan(
            Type type, string rootName, string rootNamespace, string bodyDefaultNamespace, bool valid4e, int requiredMaxDepth,
            bool hasNamespaces, bool hasNestedChildren, bool hasCollections, bool hasTextProp, bool allAutoProperties,
            bool hasRequiredAttributes, bool hasExplicitNeverIgnoreCondition, bool hasDateTimeOffset, bool useDataContractDateTimeOffset, bool hasEnums, bool useDataContractEnums, bool hasIsReference,
            bool hasImmutableArray, bool hasLeafConverters, bool hasDefaultValues,
            XmlSerializerOptions options,
            FastWriteAttr? textProp, FastWriteAttr[] attributes, FastWriteProp[] elements, FastWriteProp[] stringElements,
            byte[][] literals, FastWritePlan?[] childPlans,
            PrefixBindingTable? rootPrefixes = null)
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
            HasLeafConverters = hasLeafConverters;
            HasDefaultValues = hasDefaultValues;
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
            RootOpenTag = Encoding.UTF8.GetBytes("<" + rootQName + hoistedDecls + nsSuffix + ">");
            RootOpenPrefix = Encoding.UTF8.GetBytes("<" + rootQName);
            RootHoistedNsPrefix = hoistedDecls.Length == 0 ? [] : Encoding.UTF8.GetBytes(hoistedDecls);
            RootNsSuffix = nsSuffix.Length == 0 ? [] : Encoding.UTF8.GetBytes(nsSuffix);
            RootCloseTag = Encoding.UTF8.GetBytes("</" + rootQName + ">");
            RootSelfCloseTag = Encoding.UTF8.GetBytes("<" + rootQName + hoistedDecls + nsSuffix + " />");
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
        internal readonly bool IsRequired;
        internal readonly bool IsGetNullable;
        internal readonly bool HasDefaultValue;
        internal readonly object? DefaultValue;
        internal readonly Func<object, bool>? DefaultValueTest;
        internal readonly XmlConverter? LeafConverter;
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
            bool canBeNull = !MemberType.IsValueType ||
                (Kind is FastPropKind.ScalarElement or FastPropKind.LeafConverter && IsNullableValueType);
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
            XmlConverter? leafConverter = null)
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
            IsRequired = isRequired;
            IsGetNullable = isGetNullable;
            HasDefaultValue = hasDefaultValue;
            DefaultValue = defaultValue;
            DefaultValueTest = defaultValueTest;
            LeafConverter = leafConverter;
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
    internal static bool TrySerializeToBytes(object? value, Type type, XmlSerializerOptions? options, XmlTypeInfo? rootInfo, out byte[]? bytes)
    {
        options ??= XmlSerializer.DefaultOptions;
        options.MakeReadOnly();
        if (!TryGetEligiblePlan(value, type, options, rootInfo, out FastWritePlan? plan))
        {
            if (TrySerializeRootScalarOrCollectionToBytes(value, type, options, rootInfo, out bytes))
                return true;
            bytes = null;
            return false;
        }
        StackBuffer512<byte> initStorage = default;
        Span<byte> init = initStorage.AsSpan();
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
            if (TrySerializeRootScalarOrCollectionToString(value, type, options, rootInfo, out xml))
                return true;
            xml = null;
            return false;
        }
        StackBuffer512<byte> initStorage = default;
        Span<byte> init = initStorage.AsSpan();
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
    internal static bool TrySerializeToStream(Stream stream, object? value, Type type, XmlSerializerOptions options,
        XmlTypeInfo? rootInfo, bool allowCollections = true)
    {
        // Only buffer into FastUtf8Buffer for exact BCL in-memory writable streams (MemoryStream, and
        // WritableMemoryStream on net11.0+) with pure compiler-generated auto-property getters, so custom
        // Stream subclasses and throwing getters preserve incremental partial-output and writer-cleanup
        // contracts on the general CoreUtf8XmlWriter path.
        if (!Platform.StreamCompat.IsDirectMemoryWriteStream(stream))
            return false;
        if (!TryGetEligiblePlan(value, type, options, rootInfo, out FastWritePlan? plan) || !plan!.CanPrecompute)
            return TrySerializeRootScalarOrCollectionToStream(stream, value, type, options, rootInfo, allowCollections);
        // A List<T> property may hold a subclass whose enumerator cancels the
        // operation. Let the async writer check its token between items.
        if (!allowCollections && plan.HasCollections) return false;
        StackBuffer512<byte> initStorage = default;
        Span<byte> init = initStorage.AsSpan();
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
    internal static bool TryGetStreamingPlan(object? value, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo, out FastWritePlan? plan)
    {
        if (!TryGetEligiblePlan(value, type, options, rootInfo, out plan) || plan!.HasTextProp)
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
        return EstimateWithinBudget(plan, value, ref remaining);
    }

    internal static bool TrySerializePlanToBufferWriterBounded(FastWritePlan plan, object value, XmlSerializerOptions options, IBufferWriter<byte> destination, int maxBytes)
    {
        int initialHint = destination is ArrayBufferWriter<byte> { Capacity: 0 } ? Math.Min(4096, maxBytes) : 0;
        Span<byte> destSpan = destination.GetSpan(initialHint);
        if (destSpan.IsEmpty)
            return TrySerializePlanToBufferWriterBoundedFallback(plan, value, options, destination, maxBytes);
        if (destination is XmlPooledBufferWriter { ZeroBuffersOnDispose: true } pooled)
            pooled.RecordScratchExtent(destSpan.Length);
        var sb = new FastUtf8Buffer(destSpan);
        try
        {
            WriteRoot(plan, value, options, ref sb);
            int len = sb.Length;
            if (len > maxBytes)
                return false;
            if (!sb.HasGrown)
                destination.Advance(len);
            else
                sb.CopyTo(destination);
            return true;
        }
        finally
        {
            sb.Dispose();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TrySerializePlanToBufferWriterBoundedFallback(
        FastWritePlan plan, object value, XmlSerializerOptions options, IBufferWriter<byte> destination, int maxBytes)
    {
        StackBuffer512<byte> fallbackStorage = default;
        var sb = new FastUtf8Buffer(fallbackStorage.AsSpan());
        try
        {
            WriteRoot(plan, value, options, ref sb);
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
            options.WriteIndented ||
            options.HasNamespacePrefixes)
            return false;
        if (!TryGetEligiblePlan(value, type, options, rootInfo: null, out FastWritePlan? plan) || !plan!.CanPrecompute)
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
        try
        {
            WriteRootWithOverride(plan, value!, rootName, rootNs, options, ref sb);
            if (!sb.HasGrown)
                destination.Advance(sb.Length);
            else
                sb.CopyTo(destination);
            return true;
        }
        finally
        {
            sb.Dispose();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TrySerializeRootOverrideToBufferWriterFallback(
        FastWritePlan plan, object value, string rootName, string rootNs, XmlSerializerOptions options, IBufferWriter<byte> destination)
    {
        StackBuffer512<byte> fallbackStorage = default;
        var sb = new FastUtf8Buffer(fallbackStorage.AsSpan());
        try
        {
            WriteRootWithOverride(plan, value, rootName, rootNs, options, ref sb);
            sb.CopyTo(destination);
            return true;
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static void WriteRootWithOverride(
        FastWritePlan plan, object value, string rootName, string rootNs, XmlSerializerOptions options, ref FastUtf8Buffer sb)
    {
        bool ignoreNull = options.IgnoreNullValues || options.DefaultIgnoreCondition != XmlIgnoreCondition.Never;
        bool ignoreDefault = options.DefaultIgnoreCondition == XmlIgnoreCondition.WhenWritingDefault;

        sb.WriteByte((byte)'<');
        WriteUtf8String(ref sb, rootName);
        if (plan.HasAttributes)
            WriteAttributes(plan, value, ref sb, ignoreDefault, options.RespectNullableAnnotations);
        if (rootNs.Length != 0)
        {
            sb.Write(" xmlns=\""u8);
            WriteUtf8String(ref sb, EscapeAttr(rootNs));
            sb.WriteByte((byte)'"');
        }

        if (plan.TextProp is not null)
        {
            if (WriteTextPropOrSelfClose(plan.TextProp, value, ref sb, options.RespectNullableAnnotations))
            {
                sb.Write("</"u8);
                WriteUtf8String(ref sb, rootName);
                sb.WriteByte((byte)'>');
            }
            return;
        }

        int tagEnd = sb.Length;
        sb.WriteByte((byte)'>');
        WriteBodyDispatch(plan, value, ref sb, rootNs, depth: 0, options, indented: false, ignoreNull, ignoreDefault);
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
    }

    private static void WriteUtf8String(ref FastUtf8Buffer sb, string text)
    {
        int byteCount = Encoding.UTF8.GetByteCount(text);
        Span<byte> dst = sb.GetSpan(byteCount);
        sb.Advance(Encoding.UTF8.GetBytes(text, dst));
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TrySerializeToBufferWriterBounded(object? value, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo, IBufferWriter<byte> destination, int maxBytes)
    {
        if (maxBytes <= 0 || options.WriteIndented)
            return false;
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
        if (!TryGetEligiblePlan(value, type, options, rootInfo: null, out FastWritePlan? plan) || !plan!.CanPrecompute)
            return false;
        int remaining = maxBytes;
        return EstimateWithinBudget(plan, value!, ref remaining);
    }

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
                if (64 > remaining) return false;
                remaining -= 64;
                return true;
            }
        }
    }

    private static bool EstimateWithinBudget(FastWritePlan plan, object instance, ref int remaining)
    {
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
                if (64 > remaining) return false;
                remaining -= 64;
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
                        int scalarBound = p.Scalar == FastScalarKind.DataContractDateTimeOffset ? 200 : 64;
                        if (scalarBound > remaining) return false;
                        remaining -= scalarBound;
                    }
                    break;
                case FastPropKind.NestedElement:
                    object? child = p.Getter(instance);
                    if (child is not null)
                    {
                        if (p.ChildPlan is null || !EstimateWithinBudget(p.ChildPlan, child, ref remaining))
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
                            int perItem = itemOverhead + (p.Scalar == FastScalarKind.DataContractDateTimeOffset ? 200 : 64);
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
    internal static bool TryGetEligiblePlan(object? value, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo, out FastWritePlan? plan)
    {
        plan = null;
        if (value is null ||
            !ReflectionFastCommon.CanUseFastWriteOptions(options, allowDataContractModes: true, rejectNamespacePrefixes: false, out bool hasDataContractDateTimeOffsetConverter, out bool hasDataContractEnumConverter, out bool hasCustomConverters))
            return false;

        if (value.GetType() != type || !ReflectionFastCommon.IsEligibleFastObjectType(type, options))
            return false;

        // Check explicit rootInfo metadata flags BEFORE any converter queries, and check
        // opaque root converters BEFORE triggering GetTypeInfoCore reflection/resolver discovery.
        XmlTypeInfo info;
        if (rootInfo is not null && rootInfo.Type == type)
        {
            if (!ReflectionFastCommon.IsEligibleFastTypeInfoCore(rootInfo, checkSerializeHandler: true, checkCallbacks: true))
                return false;
            if (!ReflectionFastCommon.TryHasNoRootConverter(type, options, rootInfo))
                return false;
            info = rootInfo;
        }
        else
        {
            if (!ReflectionFastCommon.TryHasNoRootConverter(type, options, converterLookupInfo: null))
                return false;
            info = options.GetTypeInfoCore(type);
            if (!ReflectionFastCommon.IsEligibleFastTypeInfoCore(info, checkSerializeHandler: true, checkCallbacks: true))
                return false;
        }

        bool allowNested = ReflectionFastCommon.AllowsNestedFastResolution(rootInfo, options, allowDataContractResolver: true);
        bool useOptionsScopedCache = hasCustomConverters || options.UseCollectionPropertyNameAsItemName;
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
            plan = GetOrBuildOptionsScopedPlan(info, options, allowNested, allowOptionsCache, hasDataContractEnumConverter, hasDataContractDateTimeOffsetConverter);
        }
        else
        {
            plan = GetOrBuildPlan(info, options, allowNested, visiting: null, hasDataContractEnumConverter, hasDataContractDateTimeOffsetConverter);
        }
        if (plan is null) return false;
        return ReflectionFastCommon.CanUseFastWritePlan(plan, options, allowNested, hasDataContractDateTimeOffsetConverter, hasDataContractEnumConverter);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastWritePlan? GetOrBuildOptionsScopedPlan(
        XmlTypeInfo info, XmlSerializerOptions options, bool allowNested, bool allowOptionsCache, bool useDataContractEnums, bool useDataContractDateTimeOffset)
    {
        if (!allowOptionsCache)
        {
            var ephemeralMemo = new Dictionary<(XmlTypeInfo, string), FastWritePlan>();
            return BuildPlan(info, options, allowNested, new HashSet<Type>(), prefixes: null, bodyDefaultNs: info.RootName.Namespace, isRoot: true, ephemeralMemo, useDataContractEnums, useDataContractDateTimeOffset, optionsScoped: true);
        }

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

        var memo = new Dictionary<(XmlTypeInfo, string), FastWritePlan>();
        FastWritePlan? built = BuildPlan(info, options, allowNested, new HashSet<Type>(), prefixes: null, bodyDefaultNs: info.RootName.Namespace, isRoot: true, memo, useDataContractEnums, useDataContractDateTimeOffset, optionsScoped: true);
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

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastWritePlan? GetOrBuildPrefixedPlan(
        XmlTypeInfo info, XmlSerializerOptions options, XmlSerializerNamespaces frozenNs, bool allowNested, bool allowOptionsCache, bool useDataContractEnums, bool useDataContractDateTimeOffset, bool optionsScoped)
    {
        if (!allowOptionsCache)
        {
            PrefixBindingTable? ephemeralPrefixes = PrefixBindingTable.TryCreate(frozenNs, info.RootName.Namespace);
            if (ephemeralPrefixes is null) return null;
            var ephemeralMemo = new Dictionary<(XmlTypeInfo, string), FastWritePlan>();
            return BuildPlan(info, options, allowNested, new HashSet<Type>(), ephemeralPrefixes, ephemeralPrefixes.RootDefaultNamespace, isRoot: true, ephemeralMemo, useDataContractEnums, useDataContractDateTimeOffset, optionsScoped);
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
        var memo = new Dictionary<(XmlTypeInfo, string), FastWritePlan>();
        FastWritePlan? built = prefixes is null
            ? null
            : BuildPlan(info, options, allowNested, new HashSet<Type>(), prefixes, prefixes.RootDefaultNamespace, isRoot: true, memo, useDataContractEnums, useDataContractDateTimeOffset, optionsScoped);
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

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastWritePlan? GetOrBuildPlan(XmlTypeInfo info, XmlSerializerOptions options, bool allowNested, HashSet<Type>? visiting, bool useDataContractEnums = false, bool useDataContractDateTimeOffset = false)
    {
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
                return BuildPlan(info, options, allowNested, visiting ?? new HashSet<Type>(), prefixes: null, bodyDefaultNs: info.RootName.Namespace, isRoot: true, prefixedMemo: null, useDataContractEnums, useDataContractDateTimeOffset, optionsScoped: false);
            return existing;
        }
        if (ReferenceEquals(cached, s_ineligibleSentinel)) return null;

        FastWritePlan? built = BuildPlan(info, options, allowNested, visiting ?? new HashSet<Type>(), prefixes: null, bodyDefaultNs: info.RootName.Namespace, isRoot: true, prefixedMemo: null, useDataContractEnums, useDataContractDateTimeOffset, optionsScoped: false);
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
    private static FastWritePlan? BuildPlan(
        XmlTypeInfo info, XmlSerializerOptions options, bool allowNested, HashSet<Type> visiting,
        PrefixBindingTable? prefixes, string bodyDefaultNs, bool isRoot,
        Dictionary<(XmlTypeInfo, string), FastWritePlan>? prefixedMemo,
        bool useDataContractEnums,
        bool useDataContractDateTimeOffset,
        bool optionsScoped)
    {
        if (!isRoot && prefixedMemo is not null && prefixedMemo.TryGetValue((info, bodyDefaultNs), out FastWritePlan? memoized))
            return memoized;

        Type type = info.Type;
        if (!ReflectionFastCommon.IsEligibleFastObjectType(type, options) ||
            !ReflectionFastCommon.IsEligibleFastTypeInfo(info, type, options, info, checkCallbacks: true, skipRootConverterLookup: isRoot))
            return null;

        if (!visiting.Add(type)) return null; // Cyclic type graph: fall back to general writer with active-set cycle check.
        try
        {
            string rootName = info.RootName.Name;
            string rootNs = info.RootName.Namespace;
            if (!ReflectionFastCommon.IsSafeName(rootName, out bool valid4e) || !ReflectionFastCommon.IsSafeNamespace(rootNs))
                return null;
            if (prefixes is not null)
                valid4e &= prefixes.ValidForFourthEdition;

            bool xsiPrebound = prefixes is not null && prefixes.XsiPrebound;
            bool usePropNameAsItem = options.UseCollectionPropertyNameAsItemName;
            bool hasNamespaces = rootNs.Length != 0 || prefixes is not null;
            bool hasNestedChildren = false;
            bool hasCollections = false;
            bool hasTextProp = false;
            bool allAutoProps = true;
            bool hasRequiredAttributes = false;
            bool hasExplicitNeverIgnoreCondition = false;
            bool hasDateTimeOffset = false;
            bool hasEnums = false;
            bool hasIsReference = info.IsReference;
            bool hasImmutableArray = false;
            bool hasLeafConverters = false;
            bool hasDefaultValues = false;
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
                if (p.ShouldSerialize is not null || !p.IsCollectionNullable || p.CollectionItemRules is not null) return null;
                if (p.HasDefaultValue || p.DefaultValueTest is not null)
                    hasDefaultValues = true;

                if (p.IsRequired)
                {
                    if (p.Kind is XmlMemberKind.Attribute or XmlMemberKind.Text)
                    {
                        if ((p.ClrProperty is null && p.ClrField is null) || options.TypeInfoResolver is not (null or ReflectionXmlTypeInfoResolver))
                            return null;
                        hasRequiredAttributes = true;
                    }
                    else if (p.Kind == XmlMemberKind.Element && !p.IsUnwrappedCollection)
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
                if (autoProp is null && clrField is null) allAutoProps = false;

                if (p.Kind == XmlMemberKind.Attribute)
                {
                    if (p.NamespaceUri.Length != 0) return null;
                    if (!ReflectionFastCommon.IsSafeName(p.Name, out bool attr4e)) return null;
                    valid4e &= attr4e;
                    // XmlConverters (including DataContractEnumConverterFactory) apply only to XML elements;
                    // attributes and [XmlText] always use the standard Scalar codec.
                    FastScalarKind sk = ReflectionFastCommon.GetScalarKind(p.ActualType, useDataContractEnums: false, useDataContractDateTimeOffset: false);
                    if (sk == FastScalarKind.None) return null;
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
                if (!ReflectionFastCommon.IsSafeName(p.Name, out bool elem4e) || !ReflectionFastCommon.IsSafeNamespace(p.NamespaceUri)) return null;
                valid4e &= elem4e;
                if (p.NamespaceUri.Length != 0) hasNamespaces = true;

                string propPrefix = prefixes?.ResolveElementPrefix(p.NamespaceUri, bodyDefaultNs) ?? string.Empty;
                string propChildDefaultNs = propPrefix.Length != 0 ? bodyDefaultNs : p.NamespaceUri;

                int litBase = literals.Count;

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
                        if (p.IsUnwrappedCollection || !ReflectionFastCommon.IsEligibleLeafConverter(leafConverter))
                            return null;
                        hasLeafConverters = true;
                        if (requiredMaxDepth < 2) requiredMaxDepth = 2;
                        var fp = new FastWriteProp(FastPropKind.LeafConverter, FastScalarKind.None, p.IsNullableValueType,
                            p.Get, autoProp, clrField, p.ActualType, p.PropertyType, p.Name, p.NamespaceUri, null, "Item", "", litBase,
                            isUnwrapped: false, propPrefix: propPrefix, itemPrefix: "", xsiPrebound: xsiPrebound, ignoreMode: ignoreMode,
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
                        isUnwrapped: false, propPrefix: propPrefix, itemPrefix: "", xsiPrebound: xsiPrebound, ignoreMode: ignoreMode,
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
                // Context-dependent scalars outside FastScalarKind (XmlQualifiedName, XmlExpandedName, custom-converter enums)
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
                    if (itemNs.Length != 0) hasNamespaces = true;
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
                            propPrefix, itemPrefix, xsiPrebound, ignoreMode, colKind, elemType,
                            isRequired: p.IsRequired, isGetNullable: p.IsGetNullable,
                            hasDefaultValue: p.HasDefaultValue, defaultValue: p.DefaultValue, defaultValueTest: p.DefaultValueTest);
                        AddPropLiterals(literals, fp, bodyDefaultNs);
                        childPlans.Add(null);
                        elems.Add(fp);
                        continue;
                    }
                    if (!allowNested || Scalar.IsSupported(elemType) || Scalar.IsSupported(actualItem)) return null;
                    if (ReflectionFastCommon.IsEligibleNestedObjectType(elemType, options))
                    {
                        XmlTypeInfo? childInfo = ReflectionFastCommon.TryResolveChildTypeInfoNoSideEffects(elemType, options);
                        if (childInfo is null) return null;
                        FastWritePlan? cp = (prefixes is not null || optionsScoped)
                            ? BuildPlan(childInfo, options, allowNested: true, visiting, prefixes, itemChildDefaultNs, isRoot: false, prefixedMemo, useDataContractEnums, useDataContractDateTimeOffset, optionsScoped)
                            : GetOrBuildPlan(childInfo, options, allowNested: true, visiting, useDataContractEnums, useDataContractDateTimeOffset);
                        if (cp is null) return null;
                        valid4e &= cp.ValidForFourthEdition;
                        hasNamespaces |= cp.HasNamespaces;
                        hasNestedChildren = true;
                        hasCollections = true;
                        hasTextProp |= cp.HasTextProp;
                        allAutoProps &= cp.AllAutoProperties;
                        hasRequiredAttributes |= cp.HasRequiredAttributes;
                        hasExplicitNeverIgnoreCondition |= cp.HasExplicitNeverIgnoreCondition;
                        hasDateTimeOffset |= cp.HasDateTimeOffset;
                        hasEnums |= cp.HasEnums;
                        hasIsReference |= cp.HasIsReference;
                        hasImmutableArray |= cp.HasImmutableArray;
                        hasLeafConverters |= cp.HasLeafConverters;
                        hasDefaultValues |= cp.HasDefaultValues;
                        int depthNeeded = (isUnwrapped ? 1 : 2) + cp.RequiredMaxDepth;
                        if (requiredMaxDepth < depthNeeded) requiredMaxDepth = depthNeeded;
                        var fp = new FastWriteProp(
                            isArrayKind ? FastPropKind.NestedArray : FastPropKind.NestedList,
                            FastScalarKind.None, false,
                            p.Get, autoProp, clrField, propType, propType, p.Name, p.NamespaceUri, cp, itemName, itemNs, litBase, isUnwrapped,
                            propPrefix, itemPrefix, xsiPrebound, ignoreMode, colKind, elemType,
                            isRequired: p.IsRequired, isGetNullable: p.IsGetNullable,
                            hasDefaultValue: p.HasDefaultValue, defaultValue: p.DefaultValue, defaultValueTest: p.DefaultValueTest);
                        AddPropLiterals(literals, fp, bodyDefaultNs);
                        childPlans.Add(cp);
                        elems.Add(fp);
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
                    FastWritePlan? cp = (prefixes is not null || optionsScoped)
                        ? BuildPlan(childInfo, options, allowNested: true, visiting, prefixes, propChildDefaultNs, isRoot: false, prefixedMemo, useDataContractEnums, useDataContractDateTimeOffset, optionsScoped)
                        : GetOrBuildPlan(childInfo, options, allowNested: true, visiting, useDataContractEnums, useDataContractDateTimeOffset);
                    if (cp is null) return null;
                    valid4e &= cp.ValidForFourthEdition;
                    hasNamespaces |= cp.HasNamespaces;
                    hasNestedChildren = true;
                    hasCollections |= cp.HasCollections;
                    hasTextProp |= cp.HasTextProp;
                    allAutoProps &= cp.AllAutoProperties;
                    hasRequiredAttributes |= cp.HasRequiredAttributes;
                    hasExplicitNeverIgnoreCondition |= cp.HasExplicitNeverIgnoreCondition;
                    hasDateTimeOffset |= cp.HasDateTimeOffset;
                    hasEnums |= cp.HasEnums;
                    hasIsReference |= cp.HasIsReference;
                    hasImmutableArray |= cp.HasImmutableArray;
                    hasLeafConverters |= cp.HasLeafConverters;
                    hasDefaultValues |= cp.HasDefaultValues;
                    int depthNeeded = 1 + cp.RequiredMaxDepth;
                    if (requiredMaxDepth < depthNeeded) requiredMaxDepth = depthNeeded;
                    var fp = new FastWriteProp(FastPropKind.NestedElement, FastScalarKind.None, false,
                        p.Get, autoProp, clrField, propType, propType, p.Name, p.NamespaceUri, cp, "Item", "", litBase,
                        isUnwrapped: false, propPrefix: propPrefix, itemPrefix: "", xsiPrebound: xsiPrebound, ignoreMode: ignoreMode,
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
            if (hasRequiredAttributes && !allAutoProps) return null;

            var result = new FastWritePlan(type, rootName, rootNs, bodyDefaultNs, valid4e, requiredMaxDepth, hasNamespaces,
                hasNestedChildren, hasCollections, hasTextProp, allAutoProps, hasRequiredAttributes,
                hasExplicitNeverIgnoreCondition, hasDateTimeOffset, useDataContractDateTimeOffset, hasEnums, useDataContractEnums, hasIsReference, hasImmutableArray,
                hasLeafConverters, hasDefaultValues, options,
                textProp, attrs.ToArray(), elems.ToArray(),
                stringElems.Count == 0 ? [] : stringElems.ToArray(), literals.ToArray(), childPlans.ToArray(),
                isRoot ? prefixes : null);
            if (!isRoot && prefixedMemo is not null)
                prefixedMemo[(info, bodyDefaultNs)] = result;
            return result;
        }
        finally
        {
            visiting.Remove(type);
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
            directField.DeclaringType is { IsValueType: false } fieldDecl &&
            fieldDecl.IsAssignableFrom(ownerType))
        {
            clrField = directField;
            return;
        }

        if (p.ClrProperty is { GetMethod: { } gm } directProp)
        {
            if (IsPureAutoPropertyGetterOnOwner(ownerType, gm))
                autoProp = directProp;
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
        if (calledGetter is null || !IsPureAutoPropertyGetterOnOwner(ownerType, calledGetter))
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
