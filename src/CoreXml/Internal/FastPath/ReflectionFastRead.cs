using System.Buffers;
using System.Collections.Concurrent;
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
/// intermediate <c>Utf8CoreXmlReader</c> copies, strictly gated on pure parameterless constructors and
/// compiler-generated auto-property setters so any fallback preserves the single-execution invariant.
/// Lazily compiles JIT-only <see cref="System.Reflection.Emit.DynamicMethod"/> readers behind
/// <see cref="RuntimeFeature.IsDynamicCodeSupported"/>.
/// </summary>
internal static partial class ReflectionFastRead
{
    private const NumberStyles UnsignedStyle = NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;
    private const NumberStyles DecimalStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;
    private static readonly object s_ineligibleSentinel = new();
    private static readonly ConditionalWeakTable<XmlSerializerOptions, ConcurrentDictionary<XmlTypeInfo, object>> s_optionsScopedReadPlans = [];

    // Internal test inspection helpers to verify bounded options-scoped caching without leaks.
    internal static int GetOptionsScopedPlanCacheCountForTest(XmlSerializerOptions options) =>
        s_optionsScopedReadPlans.TryGetValue(options, out ConcurrentDictionary<XmlTypeInfo, object>? cache) ? cache.Count : 0;

    internal delegate bool CompiledObjectReader(FastReadPlan plan, ref FastXmlReader reader, out object? result);

    internal delegate bool CompiledTypedReader<T>(FastReadPlan plan, ref FastXmlReader reader, out T result);

    internal readonly struct DeferredLeafConverterRead(
        object target,
        FastReadProp prop,
        int sliceStart,
        int sliceLength,
        KeyValuePair<string, string>[]? ancestorNamespaces,
        int elementDepth)
    {
        internal readonly object Target = target;
        internal readonly FastReadProp Prop = prop;
        internal readonly int SliceStart = sliceStart;
        internal readonly int SliceLength = sliceLength;
        internal readonly KeyValuePair<string, string>[]? AncestorNamespaces = ancestorNamespaces;
        internal readonly int ElementDepth = elementDepth;
    }

    internal readonly struct DefaultValueEntry(
        int propIndex,
        int paramSlot,
        object? defaultValue,
        Action<object, object?>? setter)
    {
        internal readonly int PropIndex = propIndex;
        internal readonly int ParamSlot = paramSlot;
        internal readonly object? DefaultValue = defaultValue;
        internal readonly Action<object, object?>? Setter = setter;
    }

    internal sealed class FastReadPlan
    {
        internal readonly Type Type;
        internal readonly ConstructorInfo? Ctor;
        internal readonly bool IsImplicitStructDefault;
        internal readonly Func<object>? CreateObject;
        internal readonly bool IsParameterized;
        internal readonly int CtorParamCount;
        internal readonly object?[]? ParamDefaults;
        internal readonly PropertyInfo[]? InitializerProps;
        internal readonly Func<object?[], object>? CreateObjectWithArgs;
        internal readonly int TotalPropertyCount;
        internal readonly XmlUnmappedMemberHandling? UnmappedMemberHandling;
        internal readonly string RootName;
        internal readonly byte[] RootNameUtf8;
        internal readonly string RootNamespace;
        internal readonly bool UseDataContractDateTimeOffset;
        internal readonly bool UseDataContractEnums;

        // Populated during single-threaded PlanBuildSession before publication via Interlocked.CompareExchange / ConcurrentDictionary.TryAdd.
        internal bool HasDisallowInGraph;
        internal bool RequiresDeferredMaterialization;
        internal bool HasLeafConverters;
        internal bool HasExplicitDefaultValues;
        internal DefaultValueEntry[] DefaultValues = [];
        internal bool HasCaseInsensitiveCollisionInGraph;
        internal bool AllAsciiAttributeNames;
        internal bool AllAsciiElementNames;
        internal bool ValidForFourthEdition;
        internal int RequiredMaxDepth = 1;
        internal bool HasAttributes;
        internal bool HasNestedChildren;
        internal bool HasUnwrappedCollections;
        internal bool HasDateTimeOffset;
        internal bool HasEnums;
        internal bool HasIsReference;
        internal FastPolymorphicReadTable? PolymorphicTable;
        internal FastUnionReadTable? UnionTable;
        internal bool HasPolymorphismInGraph;
        internal bool HasUnionInGraph;
        internal bool HasXsiTypeUnionInGraph;
        internal bool HasChoiceOrArrayItemRules;
        internal bool HasChoiceIdentifierCollections;
        internal int UnwrappedSlotCount;
        internal FastReadProp[] UnwrappedSlotProps = [];
        internal bool IsCyclicGraph;
        internal bool HasDiscriminatorCaseInsensitiveCollision;
        internal ulong RequiredMask;
        internal ulong RequiredCtorParamMask;
        internal FastReadAttr? TextProp;
        internal FastReadAttr[] Attributes = [];
        internal byte[][] AttributeNames = [];
        internal FastReadProp[] Elements = [];
        internal byte[][] ElementNames = [];
        internal string[] ElementNamespaces = [];
        internal bool AllEmptyElementNamespaces = true;
        internal FastReadPlan?[] ChildPlans = [];
        internal int HitCount;
        internal volatile CompiledObjectReader? CompiledReader;
        internal int CompilationState; // 0 = CompilationUncompiled, 1 = CompilationInProgress, 2 = CompilationCompleted
        internal volatile object? CompiledTypedStructReader;
        internal int TypedStructCompilationState; // 0 = CompilationUncompiled, 1 = CompilationInProgress, 2 = CompilationCompleted
        internal volatile object? CompiledTypedNullableStructReader;
        internal int TypedNullableStructCompilationState; // 0 = CompilationUncompiled, 1 = CompilationInProgress, 2 = CompilationCompleted

        internal FastReadPlan(
            Type type, ConstructorInfo? ctor, Func<object>? createObject,
            bool isParameterized, int ctorParamCount, object?[]? paramDefaults, PropertyInfo[]? initializerProps, Func<object?[], object>? createObjectWithArgs,
            int totalPropertyCount, XmlUnmappedMemberHandling? unmappedMemberHandling,
            string rootName, string rootNamespace, bool valid4e,
            bool useDataContractDateTimeOffset, bool useDataContractEnums, bool hasIsReference,
            bool isImplicitStructDefault = false)
        {
            Type = type;
            Ctor = ctor;
            IsImplicitStructDefault = isImplicitStructDefault;
            CreateObject = createObject;
            IsParameterized = isParameterized;
            CtorParamCount = ctorParamCount;
            ParamDefaults = paramDefaults;
            InitializerProps = initializerProps;
            CreateObjectWithArgs = createObjectWithArgs;
            TotalPropertyCount = totalPropertyCount;
            UnmappedMemberHandling = unmappedMemberHandling;
            RootName = rootName;
            RootNameUtf8 = Encoding.UTF8.GetBytes(rootName);
            RootNamespace = rootNamespace;
            ValidForFourthEdition = valid4e;
            UseDataContractDateTimeOffset = useDataContractDateTimeOffset;
            UseDataContractEnums = useDataContractEnums;
            HasIsReference = hasIsReference;
            HasDisallowInGraph = unmappedMemberHandling == XmlUnmappedMemberHandling.Disallow;
        }

        internal FastReadPlan(
            Type baseType,
            string rootName,
            string rootNamespace,
            bool valid4e,
            bool useDataContractDateTimeOffset,
            bool useDataContractEnums,
            bool hasIsReference,
            XmlUnmappedMemberHandling? unmappedMemberHandling,
            bool hasDiscriminatorCaseInsensitiveCollision,
            bool isUnion = false)
        {
            Type = baseType;
            UnmappedMemberHandling = unmappedMemberHandling;
            RootName = rootName;
            RootNameUtf8 = Encoding.UTF8.GetBytes(rootName);
            RootNamespace = rootNamespace;
            ValidForFourthEdition = valid4e;
            UseDataContractDateTimeOffset = useDataContractDateTimeOffset;
            UseDataContractEnums = useDataContractEnums;
            HasIsReference = hasIsReference;
            HasDisallowInGraph = unmappedMemberHandling == XmlUnmappedMemberHandling.Disallow;
            HasPolymorphismInGraph = !isUnion;
            HasUnionInGraph = isUnion;
            HasDiscriminatorCaseInsensitiveCollision = hasDiscriminatorCaseInsensitiveCollision;
        }

        internal void FinalizeUnionTable(
            FastUnionReadTable table,
            bool valid4e,
            int requiredMaxDepth,
            bool hasNestedChildren,
            bool hasDateTimeOffset,
            bool hasEnums,
            bool hasIsReference,
            bool hasDisallowInGraph,
            bool requiresDeferredMaterialization,
            bool hasLeafConverters,
            bool hasCaseInsensitiveCollisionInGraph,
            bool hasPolymorphismInGraph,
            bool hasXsiTypeUnionInGraph,
            bool isCyclicGraph,
            bool hasDiscriminatorCaseInsensitiveCollision)
        {
            UnionTable = table;
            HasUnionInGraph = true;
            ValidForFourthEdition &= valid4e;
            RequiredMaxDepth = requiredMaxDepth;
            HasNestedChildren |= hasNestedChildren;
            HasDateTimeOffset |= hasDateTimeOffset;
            HasEnums |= hasEnums;
            HasIsReference |= hasIsReference;
            HasDisallowInGraph |= hasDisallowInGraph;
            RequiresDeferredMaterialization |= requiresDeferredMaterialization;
            HasLeafConverters |= hasLeafConverters;
            HasCaseInsensitiveCollisionInGraph |= hasCaseInsensitiveCollisionInGraph;
            HasPolymorphismInGraph |= hasPolymorphismInGraph;
            HasXsiTypeUnionInGraph |= hasXsiTypeUnionInGraph;
            IsCyclicGraph |= isCyclicGraph;
            HasDiscriminatorCaseInsensitiveCollision |= hasDiscriminatorCaseInsensitiveCollision;
        }

        internal void FinalizePolymorphicTable(
            FastPolymorphicReadTable table,
            bool valid4e,
            bool hasDiscriminatorCaseInsensitiveCollision)
        {
            PolymorphicTable = table;
            HasPolymorphismInGraph = true;
            HasDiscriminatorCaseInsensitiveCollision |= hasDiscriminatorCaseInsensitiveCollision;
            ValidForFourthEdition &= valid4e;
            int reqMaxDepth = 1;

            if (table.BasePlan is { } bp)
                MergePolymorphicMemberFlags(bp, ref reqMaxDepth);
            FastPolymorphicReadEntry[] entries = table.Entries;
            for (int i = 0; i < entries.Length; i++)
                MergePolymorphicMemberFlags(entries[i].DerivedPlan, ref reqMaxDepth);
            RequiredMaxDepth = reqMaxDepth;
        }

        private void MergePolymorphicMemberFlags(FastReadPlan member, ref int reqMaxDepth)
        {
            ValidForFourthEdition &= member.ValidForFourthEdition;
            if (member.RequiredMaxDepth > reqMaxDepth) reqMaxDepth = member.RequiredMaxDepth;
            HasNestedChildren |= member.HasNestedChildren;
            HasDateTimeOffset |= member.HasDateTimeOffset;
            HasEnums |= member.HasEnums;
            HasIsReference |= member.HasIsReference;
            HasDisallowInGraph |= member.HasDisallowInGraph;
            RequiresDeferredMaterialization |= member.RequiresDeferredMaterialization;
            HasLeafConverters |= member.HasLeafConverters;
            HasCaseInsensitiveCollisionInGraph |= member.HasCaseInsensitiveCollisionInGraph;
            HasPolymorphismInGraph |= member.HasPolymorphismInGraph;
            HasUnionInGraph |= member.HasUnionInGraph;
            HasXsiTypeUnionInGraph |= member.HasXsiTypeUnionInGraph;
            HasChoiceOrArrayItemRules |= member.HasChoiceOrArrayItemRules;
            IsCyclicGraph |= member.IsCyclicGraph;
            HasDiscriminatorCaseInsensitiveCollision |= member.HasDiscriminatorCaseInsensitiveCollision;
        }

        internal void FinalizeMembers(
            bool hasDisallowInGraph,
            bool requiresDeferredMaterialization,
            bool hasLeafConverters,
            DefaultValueEntry[] defaultValues,
            bool hasCaseInsensitiveCollisionInGraph,
            bool valid4e,
            int requiredMaxDepth,
            bool hasNestedChildren,
            bool hasDateTimeOffset,
            bool hasEnums,
            bool hasIsReference,
            bool hasPolymorphismInGraph,
            bool hasUnionInGraph,
            bool hasXsiTypeUnionInGraph,
            bool hasChoiceOrArrayItemRules,
            bool hasChoiceIdentifierCollections,
            int unwrappedSlotCount,
            bool isCyclicGraph,
            bool hasDiscriminatorCaseInsensitiveCollision,
            ulong requiredMask,
            ulong requiredCtorParamMask,
            FastReadAttr? textProp,
            FastReadAttr[] attributes,
            FastReadProp[] elements)
        {
            HasDisallowInGraph = hasDisallowInGraph;
            RequiresDeferredMaterialization = requiresDeferredMaterialization;
            HasLeafConverters = hasLeafConverters;
            DefaultValues = defaultValues;
            HasExplicitDefaultValues = defaultValues.Length > 0;
            HasCaseInsensitiveCollisionInGraph = hasCaseInsensitiveCollisionInGraph;
            ValidForFourthEdition = valid4e;
            RequiredMaxDepth = requiredMaxDepth;
            HasAttributes = attributes.Length > 0;
            HasNestedChildren = hasNestedChildren;
            HasDateTimeOffset = hasDateTimeOffset;
            HasEnums = hasEnums;
            HasIsReference = hasIsReference;
            HasPolymorphismInGraph |= hasPolymorphismInGraph;
            HasUnionInGraph |= hasUnionInGraph;
            HasXsiTypeUnionInGraph |= hasXsiTypeUnionInGraph;
            HasChoiceOrArrayItemRules |= hasChoiceOrArrayItemRules;
            HasChoiceIdentifierCollections = hasChoiceIdentifierCollections;
            UnwrappedSlotCount = unwrappedSlotCount;
            IsCyclicGraph |= isCyclicGraph;
            HasDiscriminatorCaseInsensitiveCollision |= hasDiscriminatorCaseInsensitiveCollision;
            HasUnwrappedCollections = unwrappedSlotCount > 0;
            if (unwrappedSlotCount > 0)
            {
                var slotProps = new FastReadProp[unwrappedSlotCount];
                for (int i = 0; i < elements.Length; i++)
                {
                    int slot = elements[i].UnwrappedSlot;
                    if (slot >= 0 && slotProps[slot] is null)
                        slotProps[slot] = elements[i];
                }
                UnwrappedSlotProps = slotProps;
            }
            RequiredMask = requiredMask;
            RequiredCtorParamMask = requiredCtorParamMask;
            TextProp = textProp;
            Attributes = attributes;
            AttributeNames = new byte[attributes.Length][];
            bool allAsciiAttrs = true;
            for (int i = 0; i < attributes.Length; i++)
            {
                byte[] nameBytes = attributes[i].NameUtf8;
                AttributeNames[i] = nameBytes;
                if (allAsciiAttrs && !Ascii.IsValid(nameBytes)) allAsciiAttrs = false;
            }
            AllAsciiAttributeNames = allAsciiAttrs;
            Elements = elements;
            ElementNames = new byte[elements.Length][];
            ElementNamespaces = new string[elements.Length];
            ChildPlans = new FastReadPlan?[elements.Length];
            bool allEmptyNs = true;
            bool allAsciiElems = true;
            for (int i = 0; i < elements.Length; i++)
            {
                byte[] nameBytes = elements[i].NameUtf8;
                ElementNames[i] = nameBytes;
                if (allAsciiElems && !Ascii.IsValid(nameBytes)) allAsciiElems = false;
                string ns = elements[i].NamespaceUri;
                ElementNamespaces[i] = ns;
                if (ns.Length != 0) allEmptyNs = false;
                ChildPlans[i] = elements[i].ChildPlan;
            }
            AllAsciiElementNames = allAsciiElems;
            AllEmptyElementNamespaces = allEmptyNs;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool EffectiveDisallow(in FastXmlReader r) =>
            UnmappedMemberHandling.HasValue
                ? UnmappedMemberHandling.Value == XmlUnmappedMemberHandling.Disallow
                : r.DisallowUnmappedOptions;
    }

    private sealed class PlanBuildSession(
        bool useDataContractEnums,
        bool useDataContractDateTimeOffset,
        bool optionsScoped,
        bool forceDeferred)
    {
        internal readonly bool UseDataContractEnums = useDataContractEnums;
        internal readonly bool UseDataContractDateTimeOffset = useDataContractDateTimeOffset;
        internal readonly bool OptionsScoped = optionsScoped;
        internal readonly bool ForceDeferred = forceDeferred;
        internal readonly Dictionary<Type, FastReadPlan> InProgress = [];
        internal readonly Dictionary<Type, FastReadPlan> Completed = [];
        internal readonly Dictionary<Type, FastReadPlan> PolyInProgress = [];
        internal readonly Dictionary<Type, FastReadPlan> PolyCompleted = [];
        internal readonly Dictionary<Type, FastReadPlan> UnionInProgress = [];
        internal readonly Dictionary<Type, FastReadPlan> UnionCompleted = [];
        internal readonly List<FastReadPlan> AllPlans = [];
        internal bool HasCycles;

        internal void PropagateCycles()
        {
            if (!HasCycles || AllPlans.Count == 0)
                return;

            bool changed;
            do
            {
                changed = false;
                for (int idx = 0; idx < AllPlans.Count; idx++)
                {
                    FastReadPlan p = AllPlans[idx];
                    if (p.PolymorphicTable is { } table)
                    {
                        if (table.BasePlan is { } bp)
                            changed |= PropagateFromChild(p, bp);
                        FastPolymorphicReadEntry[] entries = table.Entries;
                        for (int i = 0; i < entries.Length; i++)
                            changed |= PropagateFromChild(p, entries[i].DerivedPlan);
                    }
                    if (p.UnionTable is { } unionTable)
                        changed |= PropagateUnionReadFlags(p, unionTable, PropagateFromChild);
                    FastReadProp[] elems = p.Elements;
                    for (int i = 0; i < elems.Length; i++)
                        changed |= PropagatePropReadFlags(p, elems[i], PropagateFromChild);
                    if ((p.IsParameterized || p.Type.IsValueType) && p.HasLeafConverters && !p.RequiresDeferredMaterialization)
                    {
                        p.RequiresDeferredMaterialization = true;
                        changed = true;
                    }
                }
            } while (changed);
        }

        private static bool PropagateFromChild(FastReadPlan parent, FastReadPlan child)
        {
            bool changed = false;
            if (parent.ValidForFourthEdition && !child.ValidForFourthEdition) { parent.ValidForFourthEdition = false; changed = true; }
            if (!parent.HasDateTimeOffset && child.HasDateTimeOffset) { parent.HasDateTimeOffset = true; changed = true; }
            if (!parent.HasEnums && child.HasEnums) { parent.HasEnums = true; changed = true; }
            if (!parent.HasIsReference && child.HasIsReference) { parent.HasIsReference = true; changed = true; }
            if (!parent.HasDisallowInGraph && child.HasDisallowInGraph) { parent.HasDisallowInGraph = true; changed = true; }
            if (!parent.RequiresDeferredMaterialization && child.RequiresDeferredMaterialization) { parent.RequiresDeferredMaterialization = true; changed = true; }
            if (!parent.HasLeafConverters && child.HasLeafConverters) { parent.HasLeafConverters = true; changed = true; }
            if (!parent.HasCaseInsensitiveCollisionInGraph && child.HasCaseInsensitiveCollisionInGraph) { parent.HasCaseInsensitiveCollisionInGraph = true; changed = true; }
            if (!parent.HasPolymorphismInGraph && child.HasPolymorphismInGraph) { parent.HasPolymorphismInGraph = true; changed = true; }
            if (!parent.HasUnionInGraph && child.HasUnionInGraph) { parent.HasUnionInGraph = true; changed = true; }
            if (!parent.HasXsiTypeUnionInGraph && child.HasXsiTypeUnionInGraph) { parent.HasXsiTypeUnionInGraph = true; changed = true; }
            if (!parent.HasChoiceOrArrayItemRules && child.HasChoiceOrArrayItemRules) { parent.HasChoiceOrArrayItemRules = true; changed = true; }
            if (!parent.IsCyclicGraph && child.IsCyclicGraph) { parent.IsCyclicGraph = true; changed = true; }
            if (!parent.HasDiscriminatorCaseInsensitiveCollision && child.HasDiscriminatorCaseInsensitiveCollision) { parent.HasDiscriminatorCaseInsensitiveCollision = true; changed = true; }
            return changed;
        }
    }

    internal sealed class FastReadAttr
    {
        internal readonly string Name;
        internal readonly byte[] NameUtf8;
        internal readonly FastScalarKind Scalar;
        internal readonly bool IsNullableValueType;
        internal readonly bool IsSetNullable;
        internal readonly bool HasDefaultValue;
        internal readonly object? DefaultValue;
        internal readonly bool IsIgnoredWhenReading;
        internal readonly Type ActualType;
        internal readonly Type MemberType;
        internal readonly Action<object, object?>? Setter;
        internal readonly PropertyInfo? AutoProp;
        internal readonly FieldInfo? ClrField;
        internal readonly int PropIndex;
        internal readonly int ParamSlot;

        internal FastReadAttr(
            string name, FastScalarKind scalar, bool isNullable, Type actualType, Type memberType,
            Action<object, object?>? setter, PropertyInfo? autoProp, FieldInfo? clrField, int propIndex, int paramSlot = -1,
            bool isSetNullable = true, bool hasDefaultValue = false, object? defaultValue = null,
            bool isIgnoredWhenReading = false)
        {
            Name = name;
            NameUtf8 = Encoding.UTF8.GetBytes(name);
            Scalar = scalar;
            IsNullableValueType = isNullable;
            IsSetNullable = isSetNullable;
            HasDefaultValue = hasDefaultValue;
            DefaultValue = defaultValue;
            IsIgnoredWhenReading = isIgnoredWhenReading;
            ActualType = actualType;
            MemberType = memberType;
            Setter = setter;
            AutoProp = autoProp;
            ClrField = clrField;
            PropIndex = propIndex;
            ParamSlot = paramSlot;
        }
    }

    internal sealed class FastReadProp
    {
        internal readonly FastPropKind Kind;
        internal readonly FastCollectionKind CollectionKind;
        internal readonly FastScalarKind Scalar;
        internal readonly bool IsNullableValueType;
        internal readonly bool IsSetNullable;
        internal readonly bool HasDefaultValue;
        internal readonly object? DefaultValue;
        internal readonly XmlConverter? LeafConverter;
        internal readonly CollectionShape? CollectionShape;
        internal readonly FastReadProp? ValueProp;
        internal readonly bool IsUnwrapped;
        internal readonly string Name;
        internal readonly byte[] NameUtf8;
        internal readonly string NamespaceUri;
        internal readonly Action<object, object?>? Setter;
        internal readonly PropertyInfo? AutoProp;
        internal readonly FieldInfo? ClrField;
        internal readonly Type MemberType;
        internal readonly Type ItemType;
        internal readonly Type ActualType;
        internal readonly FastReadPlan? ChildPlan;
        internal readonly string ItemName;
        internal readonly byte[] ItemNameUtf8;
        internal readonly string ItemNamespace;
        internal readonly int PropIndex;
        internal readonly int ParamSlot;
        internal readonly bool IsCollectionNullable;
        internal readonly int UnwrappedSlot;
        internal readonly FastReadChoiceBranch? ChoiceBranch;
        internal readonly FastReadArrayItemLevel? ArrayItemLevel;

        internal FastReadProp(
            FastPropKind kind, FastScalarKind scalar, bool isNullable,
            string name, string namespaceUri,
            Action<object, object?>? setter, PropertyInfo? autoProp, FieldInfo? clrField, Type memberType,
            Type itemType, FastReadPlan? childPlan,
            string itemName, string itemNamespace, int propIndex, bool isUnwrapped = false, int paramSlot = -1,
            FastCollectionKind collectionKind = FastCollectionKind.None,
            bool isSetNullable = true, bool hasDefaultValue = false, object? defaultValue = null,
            XmlConverter? leafConverter = null, CollectionShape? collectionShape = null, FastReadProp? valueProp = null,
            bool isCollectionNullable = true, int unwrappedSlot = -1,
            FastReadChoiceBranch? choiceBranch = null, FastReadArrayItemLevel? arrayItemLevel = null)
        {
            Kind = kind;
            CollectionKind = collectionKind;
            Scalar = scalar;
            IsNullableValueType = isNullable;
            IsSetNullable = isSetNullable;
            HasDefaultValue = hasDefaultValue;
            DefaultValue = defaultValue;
            LeafConverter = leafConverter;
            CollectionShape = collectionShape;
            ValueProp = valueProp;
            IsUnwrapped = isUnwrapped;
            Name = name;
            NameUtf8 = Encoding.UTF8.GetBytes(name);
            NamespaceUri = namespaceUri;
            Setter = setter;
            AutoProp = autoProp;
            ClrField = clrField;
            MemberType = memberType;
            ItemType = itemType;
            ActualType = Nullable.GetUnderlyingType(itemType) ?? itemType;
            ChildPlan = childPlan;
            ItemName = itemName;
            ItemNameUtf8 = Encoding.UTF8.GetBytes(itemName);
            ItemNamespace = itemNamespace;
            PropIndex = propIndex;
            ParamSlot = paramSlot;
            IsCollectionNullable = isCollectionNullable;
            UnwrappedSlot = unwrappedSlot;
            ChoiceBranch = choiceBranch;
            ArrayItemLevel = arrayItemLevel;
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TryDeserializeSpan<T>(
        ReadOnlySpan<byte> utf8Xml,
        XmlSerializerOptions options,
        XmlTypeInfo? rootInfo,
        out T? value,
        bool allowLeafConverters = true)
    {
        if (!typeof(T).IsValueType)
        {
            if (TryDeserializeSpan(utf8Xml, typeof(T), options, rootInfo, out object? boxed, allowLeafConverters))
            {
                value = (T?)boxed;
                return true;
            }
            value = default;
            return false;
        }

        if (!ReflectionFastCommon.TypedStructInfo<T>.IsSupportedStruct)
        {
            if (TryDeserializeSpan(utf8Xml, typeof(T), options, rootInfo, out object? boxed, allowLeafConverters))
            {
                value = (T?)boxed;
                return true;
            }
            value = default;
            return false;
        }

        value = default;
        if (utf8Xml.IsEmpty || utf8Xml.Length > options.MaxCharactersInDocument)
            return false;
        if (!TryGetEligibleStructPlan(ReflectionFastCommon.TypedStructInfo<T>.ActualType, typeof(T), options, rootInfo, out FastReadPlan? plan))
            return false;
        if (!allowLeafConverters && plan!.HasLeafConverters)
            return false;
        return TryDeserializeSpanWithTypedPlan(utf8Xml, plan!, options, allowNil: ReflectionFastCommon.TypedStructInfo<T>.IsNullable, out value);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TryDeserializeSpan(
        ReadOnlySpan<byte> utf8Xml,
        Type returnType,
        XmlSerializerOptions options,
        XmlTypeInfo? rootInfo,
        out object? value,
        bool allowLeafConverters = true)
    {
        value = null;
        if (utf8Xml.IsEmpty || utf8Xml.Length > options.MaxCharactersInDocument)
            return false;
        if (!TryGetEligiblePlan(returnType, options, rootInfo, out FastReadPlan? plan))
            return TryDeserializeRootScalarOrCollectionSpan(utf8Xml, returnType, options, rootInfo, out value, allowLeafConverters);
        if (!allowLeafConverters && plan!.HasLeafConverters)
            return false;
        bool allowNil = !returnType.IsValueType || Nullable.GetUnderlyingType(returnType) is not null;
        return TryDeserializeSpanWithPlan(utf8Xml, plan!, options, allowNil, out value);
    }

    // Internal test entrypoint to exercise the NativeAOT deferred-materialization interpreted read path explicitly on JIT.
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TryDeserializeSpanInterpretedDeferred(ReadOnlySpan<byte> utf8Xml, Type returnType, XmlSerializerOptions options, XmlTypeInfo? rootInfo, out object? value)
    {
        value = null;
        if (!options.IsReadOnly)
            options.MakeReadOnly();
        if (utf8Xml.IsEmpty || utf8Xml.Length > options.MaxCharactersInDocument)
            return false;
        if (!ReflectionFastCommon.CanUseFastReadOptions(options, out bool hasDcDto, out bool hasDcEnum, out _))
            return false;
        Type actualType = Nullable.GetUnderlyingType(returnType) ?? returnType;
        if (!ReflectionFastCommon.IsEligibleFastObjectOrPolymorphicType(actualType, options))
            return TryDeserializeRootCollectionSpanInterpretedDeferred(utf8Xml, returnType, options, rootInfo, hasDcDto, hasDcEnum, out value);
        if (rootInfo is not null && rootInfo.Type != actualType)
            return false;
        if (actualType != returnType && !ReflectionFastCommon.TryHasNoRootConverter(returnType, options, rootInfo))
            return false;
        XmlTypeInfo info;
        if (rootInfo is not null && rootInfo.Type == actualType)
        {
            info = rootInfo;
        }
        else if (actualType.IsAbstract || actualType.IsInterface)
        {
            try { info = options.GetTypeInfoCore(actualType); }
            catch { return false; }
        }
        else
        {
            info = options.GetTypeInfoCore(actualType);
        }
        if (!ReflectionFastCommon.IsEligibleFastTypeInfo(info, actualType, options, rootInfo, checkCallbacks: true, skipRootConverterLookup: info.PolymorphicBase is not null, allowPolymorphic: true, allowUnion: true))
            return false;
        bool allowNested = ReflectionFastCommon.AllowsNestedFastResolution(rootInfo, options, allowDataContractResolver: true);
        FastReadPlan? plan = BuildPlan(info, options, allowNested, hasDcEnum, hasDcDto, optionsScoped: true, forceDeferred: true, isDocumentRoot: true);
        if (plan is null || !ReflectionFastCommon.CanUseFastReadPlan(plan, options, allowNested, hasDcDto, hasDcEnum))
            return false;
        bool allowNil = !returnType.IsValueType || actualType != returnType;
        return TryDeserializeSpanWithPlan(utf8Xml, plan, options, allowNil, out value);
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

        bool allowNil = !returnType.IsValueType || Nullable.GetUnderlyingType(returnType) is not null;
        return TryDeserializeSpanWithPlan(utf8Xml, plan!, options, expectedRootName, expectedRootNs, allowNil, out value);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TryDeserializeString<T>(string? xml, XmlSerializerOptions? options, XmlTypeInfo? rootInfo, out T? value)
    {
        if (xml is null)
        {
            value = default;
            return false;
        }
        return TryDeserializeChars(xml.AsSpan(), options, rootInfo, out value);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TryDeserializeCharsWithExplicitInfo<T>(ReadOnlySpan<char> xml, XmlSerializerOptions? options, XmlTypeInfo? rootInfo, out T? value)
    {
        if (options is null || rootInfo is null)
        {
            value = default;
            return false;
        }
        return TryDeserializeChars(xml, options, rootInfo, out value, requireCachedPlan: true);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TryDeserializeChars<T>(ReadOnlySpan<char> xml, XmlSerializerOptions? options, XmlTypeInfo? rootInfo, out T? value, bool requireCachedPlan = false)
    {
        if (!typeof(T).IsValueType)
        {
            if (TryDeserializeChars(xml, typeof(T), options, rootInfo, out object? boxed, requireCachedPlan))
            {
                value = (T?)boxed;
                return true;
            }
            value = default;
            return false;
        }

        if (!ReflectionFastCommon.TypedStructInfo<T>.IsSupportedStruct)
        {
            if (TryDeserializeChars(xml, typeof(T), options, rootInfo, out object? boxed, requireCachedPlan))
            {
                value = (T?)boxed;
                return true;
            }
            value = default;
            return false;
        }

        value = default;
        options ??= XmlSerializer.DefaultOptions;
        options.MakeReadOnly();
        if (!XmlInputRouteClassifier.IsFastCharHeaderEligible(xml, options))
            return false;
        if (!TryGetEligibleStructPlan(ReflectionFastCommon.TypedStructInfo<T>.ActualType, typeof(T), options, rootInfo, out FastReadPlan? plan, requireCachedPlan))
            return false;

        bool allowNil = ReflectionFastCommon.TypedStructInfo<T>.IsNullable;
        if (xml.Length <= 680)
            return TryDeserializeCharsSmall(xml, plan!, options, allowNil, out value);

        int maxBytes = Encoding.UTF8.GetMaxByteCount(xml.Length);
        byte[] rented = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            if (Utf8.FromUtf16(xml, rented, out _, out int written, replaceInvalidSequences: false) != OperationStatus.Done)
                return false;
            return TryDeserializeSpanWithTypedPlan(rented.AsSpan(0, written), plan!, options, allowNil, out value);
        }
        finally
        {
            ZeroingArrayPool.Return(rented);
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TryDeserializeChars(ReadOnlySpan<char> xml, Type returnType, XmlSerializerOptions? options, XmlTypeInfo? rootInfo, out object? value, bool requireCachedPlan = false)
    {
        value = null;
        options ??= XmlSerializer.DefaultOptions;
        options.MakeReadOnly();
        if (!XmlInputRouteClassifier.IsFastCharHeaderEligible(xml, options))
            return false;
        FastRootReadEntry? rootEntry = null;
        if (!TryGetEligiblePlan(returnType, options, rootInfo, out FastReadPlan? plan, requireCachedPlan) &&
            !TryGetEligibleRootReadEntry(returnType, options, rootInfo, requireCachedPlan, out rootEntry))
        {
            return false;
        }

        bool allowNil = !returnType.IsValueType || Nullable.GetUnderlyingType(returnType) is not null;
        if (xml.Length <= 680)
            return TryDeserializeCharsSmall(xml, plan, rootEntry, options, allowNil, out value);

        int maxBytes = Encoding.UTF8.GetMaxByteCount(xml.Length);
        byte[] rented = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            if (Utf8.FromUtf16(xml, rented, out _, out int written, replaceInvalidSequences: false) != OperationStatus.Done)
                return false;
            return plan is not null
                ? TryDeserializeSpanWithPlan(rented.AsSpan(0, written), plan, options, allowNil, out value)
                : TryDeserializeSpanWithRootEntry(rented.AsSpan(0, written), rootEntry!, options, out value);
        }
        finally
        {
            ZeroingArrayPool.Return(rented);
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TryDeserializeStream<T>(Stream xml, XmlSerializerOptions options, XmlTypeInfo? rootInfo, out T? value)
    {
        if (!typeof(T).IsValueType)
        {
            if (TryDeserializeStream(xml, typeof(T), options, rootInfo, out object? boxed))
            {
                value = (T?)boxed;
                return true;
            }
            value = default;
            return false;
        }

        if (!ReflectionFastCommon.TypedStructInfo<T>.IsSupportedStruct)
        {
            if (TryDeserializeStream(xml, typeof(T), options, rootInfo, out object? boxed))
            {
                value = (T?)boxed;
                return true;
            }
            value = default;
            return false;
        }

        value = default;
        if (!TryGetEligibleStructPlan(ReflectionFastCommon.TypedStructInfo<T>.ActualType, typeof(T), options, rootInfo, out FastReadPlan? plan))
        {
            if (XmlSerializer.TryDeserializeStreamWithByteReader(xml, typeof(T), options, rootInfo, out object? boxed))
            {
                value = (T?)boxed;
                return true;
            }
            return false;
        }

        bool allowNil = ReflectionFastCommon.TypedStructInfo<T>.IsNullable;
        if (Platform.StreamCompat.IsDirectMemoryReadStream(xml) && xml is MemoryStream ms && ms.TryGetBuffer(out ArraySegment<byte> seg))
        {
            long pos = ms.Position;
            if (pos < 0 || pos >= seg.Count) return false;
            int len = seg.Count - (int)pos;
            if (len > options.MaxCharactersInDocument) return false;
            ReadOnlySpan<byte> span = seg.AsSpan((int)pos, len);
            XmlByteRouteKind route = XmlInputRouteClassifier.ClassifyUtf8ByteHeader(span, options);
            if (route == XmlByteRouteKind.FastUtf8Eligible &&
                TryDeserializeSpanWithTypedPlan(span, plan!, options, allowNil, out value))
            {
                ms.Position = seg.Count;
                return true;
            }
            if (route != XmlByteRouteKind.ConformanceFallback &&
                XmlSerializer.TryDeserializeStreamWithByteReader(xml, typeof(T), options, rootInfo, out object? boxed))
            {
                value = (T?)boxed;
                return true;
            }
            return false;
        }

        if (!xml.CanSeek || !xml.CanRead) return false;
        long startPos = xml.Position;
        long remaining = xml.Length - startPos;
        if (remaining <= 0 || remaining > 16 * 1024 * 1024 || remaining > options.MaxCharactersInDocument)
            return false;

        int expected = (int)remaining;
        if (expected <= 2048)
            return TryDeserializeSeekableStreamSmall(xml, startPos, expected, plan!, options, allowNil, out value);

        byte[] rented = ArrayPool<byte>.Shared.Rent(expected);
        try
        {
            int total = xml.ReadAtLeast(rented.AsSpan(0, expected), expected, throwOnEndOfStream: false);
            if (TryDeserializeSpanWithTypedPlan(rented.AsSpan(0, total), plan!, options, allowNil, out value))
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
            ZeroingArrayPool.Return(rented);
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TryDeserializeStream(Stream xml, Type returnType, XmlSerializerOptions options, XmlTypeInfo? rootInfo, out object? value)
    {
        value = null;
        FastRootReadEntry? rootEntry = null;
        if (!TryGetEligiblePlan(returnType, options, rootInfo, out FastReadPlan? plan) &&
            !TryGetEligibleRootReadEntry(returnType, options, rootInfo, requireCachedPlan: false, out rootEntry))
        {
            return XmlSerializer.TryDeserializeStreamWithByteReader(xml, returnType, options, rootInfo, out value);
        }

        bool allowNil = !returnType.IsValueType || Nullable.GetUnderlyingType(returnType) is not null;
        if (Platform.StreamCompat.IsDirectMemoryReadStream(xml) && xml is MemoryStream ms && ms.TryGetBuffer(out ArraySegment<byte> seg))
        {
            long pos = ms.Position;
            if (pos < 0 || pos >= seg.Count) return false;
            int len = seg.Count - (int)pos;
            if (len > options.MaxCharactersInDocument) return false;
            ReadOnlySpan<byte> span = seg.AsSpan((int)pos, len);
            XmlByteRouteKind route = XmlInputRouteClassifier.ClassifyUtf8ByteHeader(span, options);
            if (route == XmlByteRouteKind.FastUtf8Eligible)
            {
                bool ok = plan is not null
                    ? TryDeserializeSpanWithPlan(span, plan, options, allowNil, out value)
                    : TryDeserializeSpanWithRootEntry(span, rootEntry!, options, out value);
                if (ok)
                {
                    ms.Position = seg.Count;
                    return true;
                }
            }
            if (route != XmlByteRouteKind.ConformanceFallback &&
                XmlSerializer.TryDeserializeStreamWithByteReader(xml, returnType, options, rootInfo, out value))
                return true;
            return false;
        }

        if (!xml.CanSeek || !xml.CanRead) return false;
        long startPos = xml.Position;
        long remaining = xml.Length - startPos;
        if (remaining <= 0 || remaining > 16 * 1024 * 1024 || remaining > options.MaxCharactersInDocument)
            return false;

        int expected = (int)remaining;
        if (expected <= 2048)
            return TryDeserializeSeekableStreamSmall(xml, startPos, expected, plan, rootEntry, options, allowNil, out value);

        byte[] rented = ArrayPool<byte>.Shared.Rent(expected);
        try
        {
            int total = xml.ReadAtLeast(rented.AsSpan(0, expected), expected, throwOnEndOfStream: false);
            bool ok = plan is not null
                ? TryDeserializeSpanWithPlan(rented.AsSpan(0, total), plan, options, allowNil, out value)
                : TryDeserializeSpanWithRootEntry(rented.AsSpan(0, total), rootEntry!, options, out value);
            if (ok) return true;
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
            ZeroingArrayPool.Return(rented);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryDeserializeCharsSmall<T>(
        ReadOnlySpan<char> xml, FastReadPlan plan, XmlSerializerOptions options, bool allowNil, out T? value)
    {
        StackBuffer2048<byte> bufStorage = default;
        Span<byte> buf = bufStorage.AsSpan();
        if (Utf8.FromUtf16(xml, buf, out _, out int written, replaceInvalidSequences: false) != OperationStatus.Done)
        {
            value = default;
            return false;
        }
        return TryDeserializeSpanWithTypedPlan(buf[..written], plan, options, allowNil, out value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryDeserializeCharsSmall(
        ReadOnlySpan<char> xml, FastReadPlan? plan, FastRootReadEntry? rootEntry, XmlSerializerOptions options, bool allowNil, out object? value)
    {
        if (xml.Length <= 85)
            return TryDeserializeCharsTiny(xml, plan, rootEntry, options, allowNil, out value);
        StackBuffer2048<byte> bufStorage = default;
        Span<byte> buf = bufStorage.AsSpan();
        if (Utf8.FromUtf16(xml, buf, out _, out int written, replaceInvalidSequences: false) != OperationStatus.Done)
        {
            value = null;
            return false;
        }
        return plan is not null
            ? TryDeserializeSpanWithPlan(buf[..written], plan, options, allowNil, out value)
            : TryDeserializeSpanWithRootEntry(buf[..written], rootEntry!, options, out value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryDeserializeCharsTiny(
        ReadOnlySpan<char> xml, FastReadPlan? plan, FastRootReadEntry? rootEntry, XmlSerializerOptions options, bool allowNil, out object? value)
    {
        StackBuffer256<byte> bufStorage = default;
        Span<byte> buf = bufStorage.AsSpan();
        if (Utf8.FromUtf16(xml, buf, out _, out int written, replaceInvalidSequences: false) != OperationStatus.Done)
        {
            value = null;
            return false;
        }
        return plan is not null
            ? TryDeserializeSpanWithPlan(buf[..written], plan, options, allowNil, out value)
            : TryDeserializeSpanWithRootEntry(buf[..written], rootEntry!, options, out value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryDeserializeSeekableStreamSmall<T>(
        Stream xml, long startPos, int expected, FastReadPlan plan, XmlSerializerOptions options, bool allowNil, out T? value)
    {
        StackBuffer2048<byte> stackStorage = default;
        Span<byte> stackBuf = stackStorage.AsSpan(expected);
        try
        {
            int total = xml.ReadAtLeast(stackBuf, expected, throwOnEndOfStream: false);
            if (TryDeserializeSpanWithTypedPlan(stackBuf[..total], plan, options, allowNil, out value))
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

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryDeserializeSeekableStreamSmall(
        Stream xml, long startPos, int expected, FastReadPlan? plan, FastRootReadEntry? rootEntry, XmlSerializerOptions options, bool allowNil, out object? value)
    {
        if (expected <= 256)
            return TryDeserializeSeekableStreamTiny(xml, startPos, expected, plan, rootEntry, options, allowNil, out value);
        StackBuffer2048<byte> stackStorage = default;
        Span<byte> stackBuf = stackStorage.AsSpan(expected);
        try
        {
            int total = xml.ReadAtLeast(stackBuf, expected, throwOnEndOfStream: false);
            bool ok = plan is not null
                ? TryDeserializeSpanWithPlan(stackBuf[..total], plan, options, allowNil, out value)
                : TryDeserializeSpanWithRootEntry(stackBuf[..total], rootEntry!, options, out value);
            if (ok) return true;
            xml.Position = startPos;
            return false;
        }
        catch
        {
            xml.Position = startPos;
            throw;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryDeserializeSeekableStreamTiny(
        Stream xml, long startPos, int expected, FastReadPlan? plan, FastRootReadEntry? rootEntry, XmlSerializerOptions options, bool allowNil, out object? value)
    {
        StackBuffer256<byte> stackStorage = default;
        Span<byte> stackBuf = stackStorage.AsSpan(expected);
        try
        {
            int total = xml.ReadAtLeast(stackBuf, expected, throwOnEndOfStream: false);
            bool ok = plan is not null
                ? TryDeserializeSpanWithPlan(stackBuf[..total], plan, options, allowNil, out value)
                : TryDeserializeSpanWithRootEntry(stackBuf[..total], rootEntry!, options, out value);
            if (ok) return true;
            xml.Position = startPos;
            return false;
        }
        catch
        {
            xml.Position = startPos;
            throw;
        }
    }

    private static bool TryDeserializeSpanWithTypedPlan<T>(
        ReadOnlySpan<byte> utf8Xml, FastReadPlan plan, XmlSerializerOptions options, bool allowNil, out T? value)
    {
        value = default;
        if (XmlInputRouteClassifier.ClassifyUtf8ByteHeader(utf8Xml, options) != XmlByteRouteKind.FastUtf8Eligible)
            return false;
        if (utf8Xml.Length > options.MaxCharactersFromEntities && utf8Xml.IndexOf((byte)'&') >= 0)
            return false;
        if (!(plan.HasPolymorphismInGraph || plan.HasXsiTypeUnionInGraph) && options.UseXsiTypeDiscriminator && ContainsPrefixedAttributeName(utf8Xml, ":type"u8))
            return false;
        if (options.PreservesReferences &&
            (ContainsPrefixedAttributeName(utf8Xml, ":Id"u8) || ContainsPrefixedAttributeName(utf8Xml, ":Ref"u8)))
            return false;

        FastDiscriminatorMode discMode = ReflectionFastCommon.GetDiscriminatorMode(options);
        var r = new FastXmlReader(
            utf8Xml,
            options.MaxDepth,
            disallowUnmappedOptions: options.UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow,
            propertyNameCaseInsensitive: options.PropertyNameCaseInsensitive,
            respectNullableAnnotations: options.RespectNullableAnnotations,
            applyDefaultValuesOnRead: options.ApplyDefaultValuesOnRead,
            respectRequiredConstructorParameters: options.RespectRequiredConstructorParameters,
            discriminatorMode: discMode,
            discriminatorLocalUtf8: options.DiscriminatorLocalUtf8,
            discriminatorNamespace: options.TypeDiscriminatorAttribute?.Namespace);
        ReadOnlySpan<byte> rawRootName = r.SkipRootOpenTag();
        if (!r.TryResolveElementTag(rawRootName, out ReadOnlySpan<byte> rootName, out string? rootNs))
            return false;
        if (!rootName.SequenceEqual(plan.RootNameUtf8) || !NamespaceEquals(rootNs, plan.RootNamespace))
            return false;

        if (r.HasAttributes && r.IsNilElement())
        {
            if (r.StructuralError || r.HasDisallowedRoutineElementAttributes() || !r.TryConsumeNilElementBody() || !r.AtDocumentEnd())
                return false;
            if (plan.UnionTable is not null)
            {
                bool isNullableStruct = allowNil && plan.Type.IsValueType;
                if (!TryResolveNilForChildPlan(plan, typeof(T), isNullableStruct, out object? nilUnionVal))
                    return false;
                value = (T?)nilUnionVal;
                return true;
            }
            if (!allowNil)
                return false;
            value = default;
            return true;
        }
        if (r.StructuralError) return false;
        if (plan.UnionTable is null && r.DiscriminatorMode == FastDiscriminatorMode.XsiType && r.HasAttributes && r.HasXsiTypeAttribute())
            return false;

        if (plan.RequiresDeferredMaterialization)
        {
            if (!ReadPendingObject(plan, ref r, out PendingObject? pending) || r.StructuralError || !r.AtDocumentEnd())
                return false;
            if (plan.HasLeafConverters)
            {
                long prevBudget = FastConverterBridge.BeginElementNodeBudget(options.MaxCharactersInDocument);
                try { value = (T)MaterializePendingObject(pending!, utf8Xml, options); }
                finally { FastConverterBridge.EndElementNodeBudget(prevBudget); }
            }
            else
            {
                value = (T)MaterializePendingObject(pending!, utf8Xml, options);
            }
            return true;
        }

        if (!ReadStructTypedDispatch<T>(plan, allowNil, ref r, out T parsed) || r.StructuralError || !r.AtDocumentEnd())
            return false;

        if (r.DeferredConverterReads is { Count: > 0 } deferred)
            ReplayDeferredConverterReads(deferred, utf8Xml, options);

        value = parsed;
        return true;
    }

    private static bool TryDeserializeSpanWithPlan(
        ReadOnlySpan<byte> utf8Xml, FastReadPlan plan, XmlSerializerOptions options, bool allowNil, out object? value) =>
        TryDeserializeSpanWithPlan(utf8Xml, plan, options, expectedRootName: null, expectedRootNs: null, allowNil, out value);

    private static bool TryDeserializeSpanWithPlan(
        ReadOnlySpan<byte> utf8Xml, FastReadPlan plan, XmlSerializerOptions options,
        string? expectedRootName, string? expectedRootNs, bool allowNil, out object? value)
    {
        value = null;
        if (XmlInputRouteClassifier.ClassifyUtf8ByteHeader(utf8Xml, options) != XmlByteRouteKind.FastUtf8Eligible)
            return false;
        if (utf8Xml.Length > options.MaxCharactersFromEntities && utf8Xml.IndexOf((byte)'&') >= 0)
            return false;
        if (!(plan.HasPolymorphismInGraph || plan.HasXsiTypeUnionInGraph) && options.UseXsiTypeDiscriminator && ContainsPrefixedAttributeName(utf8Xml, ":type"u8))
            return false;
        if (options.PreservesReferences &&
            (ContainsPrefixedAttributeName(utf8Xml, ":Id"u8) || ContainsPrefixedAttributeName(utf8Xml, ":Ref"u8)))
            return false;

        FastDiscriminatorMode discMode = ReflectionFastCommon.GetDiscriminatorMode(options);
        var r = new FastXmlReader(
            utf8Xml,
            options.MaxDepth,
            disallowUnmappedOptions: options.UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow,
            propertyNameCaseInsensitive: options.PropertyNameCaseInsensitive,
            respectNullableAnnotations: options.RespectNullableAnnotations,
            applyDefaultValuesOnRead: options.ApplyDefaultValuesOnRead,
            respectRequiredConstructorParameters: options.RespectRequiredConstructorParameters,
            discriminatorMode: discMode,
            discriminatorLocalUtf8: options.DiscriminatorLocalUtf8,
            discriminatorNamespace: options.TypeDiscriminatorAttribute?.Namespace);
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
            if (r.StructuralError ||
                (plan.PolymorphicTable is not null && r.HasForbiddenNilDiscriminator(isPolymorphicRoot: true)) ||
                r.HasDisallowedRoutineElementAttributes() || !r.TryConsumeNilElementBody() || !r.AtDocumentEnd())
                return false;
            if (plan.UnionTable is not null)
            {
                bool isNullableStruct = allowNil && plan.Type.IsValueType;
                return TryResolveNilForChildPlan(plan, plan.Type, isNullableStruct, out value);
            }
            if (!allowNil)
                return false;
            value = null;
            return true;
        }
        if (r.StructuralError) return false;

        if (plan.RequiresDeferredMaterialization)
        {
            if (!ReadPendingObject(plan, ref r, out PendingObject? pending) || r.StructuralError || !r.AtDocumentEnd())
                return false;
            if (plan.HasLeafConverters)
            {
                long prevBudget = FastConverterBridge.BeginElementNodeBudget(options.MaxCharactersInDocument);
                try { value = MaterializePendingObject(pending!, utf8Xml, options); }
                finally { FastConverterBridge.EndElementNodeBudget(prevBudget); }
            }
            else
            {
                value = MaterializePendingObject(pending!, utf8Xml, options);
            }
            return true;
        }

        if (!ReadObjectDispatch(plan, ref r, out object? parsed) || r.StructuralError || !r.AtDocumentEnd())
            return false;

        if (r.DeferredConverterReads is { Count: > 0 } deferred)
            ReplayDeferredConverterReads(deferred, utf8Xml, options);

        value = parsed;
        return true;
    }

    private static bool ContainsPrefixedAttributeName(ReadOnlySpan<byte> utf8Xml, ReadOnlySpan<byte> colonLocalName)
    {
        int offset = 0;
        while (offset < utf8Xml.Length)
        {
            int rel = utf8Xml[offset..].IndexOf(colonLocalName);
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
    internal static bool TryGetEligibleStructPlan(Type structType, Type declaredType, XmlSerializerOptions options, XmlTypeInfo? rootInfo, out FastReadPlan? plan, bool requireCachedPlan = false) =>
        TryGetEligiblePlanCore(structType, declaredType, options, rootInfo, out plan, requireCachedPlan);

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TryGetEligiblePlan(Type returnType, XmlSerializerOptions options, XmlTypeInfo? rootInfo, out FastReadPlan? plan, bool requireCachedPlan = false)
    {
        // Fast-cache short-circuit for already-warmed concrete reference types under simple options:
        // avoids Nullable.GetUnderlyingType, GetCollection, FindConverter, and GetTypeInfoCore lookups.
        if (rootInfo is null &&
            !returnType.IsValueType &&
            (options.FastPathFlags & XmlFastPathOptionFlags.SimpleFastReadCacheEligible) != 0 &&
            options.TryGetCachedTypeInfo(returnType, out XmlTypeInfo? cachedInfo) &&
            Volatile.Read(ref cachedInfo.FastReadPlan) is FastReadPlan cachedPlan &&
            cachedInfo.Converter is null &&
            cachedInfo.PolymorphicBase is null &&
            !cachedInfo.IsUnion &&
            !cachedInfo.HasCallbacks &&
            !cachedInfo.HasOverflowMembers &&
            !cachedInfo.HasMixedContent &&
            IsCompatibleCachedReadPlan(cachedPlan, false, false))
        {
            bool allowNestedFast = ReflectionFastCommon.AllowsNestedFastResolution(rootInfo: null, options, allowDataContractResolver: true);
            if (ReflectionFastCommon.CanUseFastReadPlan(cachedPlan, options, allowNestedFast, hasDataContractDateTimeOffsetConverter: false, hasDataContractEnumConverter: false))
            {
                plan = cachedPlan;
                return true;
            }
        }
        Type actualType = returnType.IsValueType ? (Nullable.GetUnderlyingType(returnType) ?? returnType) : returnType;
        return TryGetEligiblePlanCore(actualType, returnType, options, rootInfo, out plan, requireCachedPlan);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static bool TryGetEligiblePlanCore(Type actualType, Type returnType, XmlSerializerOptions options, XmlTypeInfo? rootInfo, out FastReadPlan? plan, bool requireCachedPlan = false)
    {
        plan = null;
        if (!ReflectionFastCommon.CanUseFastReadOptions(options, out bool hasDataContractDateTimeOffsetConverter, out bool hasDataContractEnumConverter, out bool hasCustomConverters))
            return false;

        if (!ReflectionFastCommon.IsEligibleFastObjectOrPolymorphicType(actualType, options))
            return false;

        XmlTypeInfo info;
        if (rootInfo is not null && rootInfo.Type == actualType)
        {
            if (!ReflectionFastCommon.IsEligibleFastTypeInfoCore(rootInfo, checkCallbacks: true, allowPolymorphic: true, allowUnion: true))
                return false;
            if (rootInfo.PolymorphicBase is null && !ReflectionFastCommon.TryHasNoRootConverter(actualType, options, rootInfo))
                return false;
            if (actualType != returnType && options.Converters.Count > 0 && !ReflectionFastCommon.TryHasNoRootConverter(returnType, options, rootInfo))
                return false;
            info = rootInfo;
        }
        else if (rootInfo is not null)
        {
            return false;
        }
        else
        {
            if (!ReflectionFastCommon.TryHasNoRootConverter(actualType, options, converterLookupInfo: null))
                return false;
            if (actualType != returnType && options.Converters.Count > 0 && !ReflectionFastCommon.TryHasNoRootConverter(returnType, options, converterLookupInfo: null))
                return false;
            if (requireCachedPlan)
            {
                // Never invoke a custom resolver or factory before copying a mutable caller ReadOnlySpan<char>.
                if (!options.TryGetCachedTypeInfo(actualType, out XmlTypeInfo? cached))
                    return false;
                info = cached;
            }
            else if (actualType.IsAbstract || actualType.IsInterface)
            {
                try { info = options.GetTypeInfoCore(actualType); }
                catch { return false; }
            }
            else
            {
                info = options.GetTypeInfoCore(actualType);
            }
            if (!ReflectionFastCommon.IsEligibleFastTypeInfoCore(info, checkCallbacks: true, allowPolymorphic: true, allowUnion: true))
                return false;
        }

        bool isPolymorphicRoot = info.PolymorphicBase is not null;
        bool isUnionRoot = info.IsUnion;
        if (!isPolymorphicRoot && !isUnionRoot && (actualType.IsAbstract || actualType.IsInterface))
            return false;

        bool allowNested = ReflectionFastCommon.AllowsNestedFastResolution(rootInfo, options, allowDataContractResolver: true);
        bool strictOptionsScoped = hasCustomConverters ||
            options.UseCollectionPropertyNameAsItemName ||
            options.PreserveInitOnlyPropertyDefaults ||
            options.InferClosedTypePolymorphism ||
            options.UnionClassifiers.Count > 0 ||
            options.PropertyNameCaseInsensitive ||
            isPolymorphicRoot ||
            isUnionRoot;
        bool optionsScoped = strictOptionsScoped || options.UsesNestedDiscriminator;
        if (optionsScoped)
        {
            bool allowOptionsCache = options.IsReadOnly &&
                (rootInfo is null ||
                 (options.TryGetCachedTypeInfo(actualType, out XmlTypeInfo? cachedInfo) && ReferenceEquals(cachedInfo, info)));
            plan = GetOrBuildOptionsScopedPlan(info, options, allowNested, hasDataContractEnumConverter, hasDataContractDateTimeOffsetConverter, allowOptionsCache, isDocumentRoot: true, publishNonPolymorphicToInfo: !strictOptionsScoped);
        }
        else
        {
            plan = GetOrBuildPlan(info, options, allowNested, hasDataContractEnumConverter, hasDataContractDateTimeOffsetConverter, isDocumentRoot: true);
        }
        if (plan is null) return false;
        return ReflectionFastCommon.CanUseFastReadPlan(plan, options, allowNested, hasDataContractDateTimeOffsetConverter, hasDataContractEnumConverter);
    }

    private static bool IsCompatibleCachedReadPlan(
        FastReadPlan existing,
        bool useDataContractEnums,
        bool useDataContractDateTimeOffset) =>
        (!existing.HasEnums || existing.UseDataContractEnums == useDataContractEnums) &&
        (!existing.HasDateTimeOffset || existing.UseDataContractDateTimeOffset == useDataContractDateTimeOffset);

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastReadPlan? GetOrBuildOptionsScopedPlan(
        XmlTypeInfo info, XmlSerializerOptions options, bool allowNested,
        bool useDataContractEnums = false, bool useDataContractDateTimeOffset = false,
        bool allowOptionsCache = true, bool isDocumentRoot = true,
        bool publishNonPolymorphicToInfo = false)
    {
        if (!options.IsReadOnly || !allowOptionsCache)
            return BuildPlan(info, options, allowNested, useDataContractEnums, useDataContractDateTimeOffset, optionsScoped: true, isDocumentRoot: isDocumentRoot);

        ConcurrentDictionary<XmlTypeInfo, object> cache = s_optionsScopedReadPlans.GetOrCreateValue(options);
        if (cache.TryGetValue(info, out object? cached))
        {
            if (cached is FastReadPlan existing)
                return existing;
            if (ReferenceEquals(cached, s_ineligibleSentinel))
                return null;
        }

        FastReadPlan? built = BuildPlan(info, options, allowNested, useDataContractEnums, useDataContractDateTimeOffset, optionsScoped: true, isDocumentRoot: isDocumentRoot);
        if (built is not null)
        {
            if (publishNonPolymorphicToInfo && !built.HasPolymorphismInGraph && !built.HasUnionInGraph)
            {
                if (Interlocked.CompareExchange(ref info.FastReadPlan, built, null) is FastReadPlan infoWinner &&
                    IsCompatibleCachedReadPlan(infoWinner, useDataContractEnums, useDataContractDateTimeOffset))
                {
                    built = infoWinner;
                }
            }
            if (!cache.TryAdd(info, built) && cache.TryGetValue(info, out object? winner))
                return winner as FastReadPlan;
        }
        else if (allowNested)
        {
            cache.TryAdd(info, s_ineligibleSentinel);
        }
        return built;
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastReadPlan? GetOrBuildPlan(
        XmlTypeInfo info, XmlSerializerOptions options, bool allowNested,
        bool useDataContractEnums = false, bool useDataContractDateTimeOffset = false, bool isDocumentRoot = true)
    {
        object? cached = Volatile.Read(ref info.FastReadPlan);
        if (cached is FastReadPlan existing)
        {
            if ((existing.HasEnums && existing.UseDataContractEnums != useDataContractEnums) ||
                (existing.HasDateTimeOffset && existing.UseDataContractDateTimeOffset != useDataContractDateTimeOffset))
                return BuildPlan(info, options, allowNested, useDataContractEnums, useDataContractDateTimeOffset, optionsScoped: false, isDocumentRoot: isDocumentRoot);
            return existing;
        }
        if (ReferenceEquals(cached, s_ineligibleSentinel)) return null;

        if (options.IsReadOnly &&
            s_optionsScopedReadPlans.TryGetValue(options, out ConcurrentDictionary<XmlTypeInfo, object>? optCache) &&
            optCache.TryGetValue(info, out object? optCached))
        {
            if (optCached is FastReadPlan optExisting) return optExisting;
            if (ReferenceEquals(optCached, s_ineligibleSentinel)) return null;
        }

        FastReadPlan? built = BuildPlan(info, options, allowNested, useDataContractEnums, useDataContractDateTimeOffset, optionsScoped: false, isDocumentRoot: isDocumentRoot);
        if (built is not null)
        {
            if (!built.HasUnionInGraph && !built.HasPolymorphismInGraph)
            {
                object? prior = Interlocked.CompareExchange(ref info.FastReadPlan, built, null);
                if (prior is FastReadPlan winner &&
                    IsCompatibleCachedReadPlan(winner, useDataContractEnums, useDataContractDateTimeOffset))
                {
                    return winner;
                }
            }
            else if (options.IsReadOnly &&
                     options.TryGetCachedTypeInfo(info.Type, out XmlTypeInfo? cachedInfo) &&
                     ReferenceEquals(cachedInfo, info))
            {
                ConcurrentDictionary<XmlTypeInfo, object> scopedCache = s_optionsScopedReadPlans.GetOrCreateValue(options);
                if (!scopedCache.TryAdd(info, built) && scopedCache.TryGetValue(info, out object? optWinner))
                    return optWinner as FastReadPlan;
            }
        }
        else if (allowNested)
        {
            Interlocked.CompareExchange(ref info.FastReadPlan, s_ineligibleSentinel, null);
        }
        return built;
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastReadPlan? ResolveChildPlan(Type childType, XmlSerializerOptions options, PlanBuildSession session)
    {
        XmlTypeInfo? childInfo = ReflectionFastCommon.TryResolveChildTypeInfoNoSideEffects(childType, options, allowPreserveInitOnly: true);
        if (childInfo is null)
            return null;

        if (childInfo.IsUnion)
        {
            if (session.UnionInProgress.TryGetValue(childType, out FastReadPlan? activeUnion))
            {
                session.HasCycles = true;
                activeUnion.IsCyclicGraph = true;
                return activeUnion;
            }
            if (session.UnionCompleted.TryGetValue(childType, out FastReadPlan? doneUnion))
                return doneUnion;
            return BuildUnionReadPlan(childInfo, options, allowNested: true, session);
        }

        if (childInfo.PolymorphicBase is not null && options.UsesNestedDiscriminator)
        {
            if (session.PolyInProgress.TryGetValue(childType, out FastReadPlan? activePoly))
            {
                session.HasCycles = true;
                activePoly.IsCyclicGraph = true;
                return activePoly;
            }
            if (session.PolyCompleted.TryGetValue(childType, out FastReadPlan? donePoly))
                return donePoly;
            return BuildPolymorphicReadPlan(childInfo, options, allowNested: true, session);
        }

        if (childInfo.PolymorphicBase is { } concreteBase)
        {
            // Root-only polymorphism (!options.UsesNestedDiscriminator): never reuse a root polymorphic
            // plan for nested children; abstract/interface bases decline cleanly to the general engine.
            childInfo = concreteBase;
            if (childInfo.Type.IsAbstract || childInfo.Type.IsInterface)
                return null;
        }

        if (session.InProgress.TryGetValue(childType, out FastReadPlan? active))
        {
            session.HasCycles = true;
            active.IsCyclicGraph = true;
            return active;
        }
        if (session.Completed.TryGetValue(childType, out FastReadPlan? done))
            return done;

        if (!session.ForceDeferred)
        {
            if (session.OptionsScoped)
            {
                if (options.IsReadOnly &&
                    s_optionsScopedReadPlans.TryGetValue(options, out ConcurrentDictionary<XmlTypeInfo, object>? cache) &&
                    cache.TryGetValue(childInfo, out object? cached))
                {
                    if (cached is FastReadPlan existing) return existing;
                    if (ReferenceEquals(cached, s_ineligibleSentinel)) return null;
                }
            }
            else
            {
                object? cached = Volatile.Read(ref childInfo.FastReadPlan);
                if (cached is FastReadPlan existing)
                {
                    if ((!existing.HasEnums || existing.UseDataContractEnums == session.UseDataContractEnums) &&
                        (!existing.HasDateTimeOffset || existing.UseDataContractDateTimeOffset == session.UseDataContractDateTimeOffset))
                        return existing;
                }
                else if (ReferenceEquals(cached, s_ineligibleSentinel))
                {
                    return null;
                }
            }
        }

        return BuildConcretePlanCore(childInfo, options, allowNested: true, session, isRootOfSession: false, registerInSession: true);
    }

    private static CollectionShape? TryGetCollectionShapeSafe(XmlSerializerOptions options, Type collectionType)
    {
        try
        {
            CollectionShape shape = options.GetCollection(collectionType);
            return shape.ItemType is not null && shape.Create is not null ? shape : null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
        catch (MissingMethodException)
        {
            return null;
        }
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastReadPlan? BuildPlan(
        XmlTypeInfo info, XmlSerializerOptions options, bool allowNested,
        bool useDataContractEnums, bool useDataContractDateTimeOffset, bool optionsScoped, bool forceDeferred = false, bool isDocumentRoot = true)
    {
        var session = new PlanBuildSession(useDataContractEnums, useDataContractDateTimeOffset, optionsScoped, forceDeferred);
        FastReadPlan? root = BuildPlanCore(info, options, allowNested, session, isDocumentRoot);
        if (root is not null && session.HasCycles)
            session.PropagateCycles();
        return root;
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastReadPlan? BuildPlanCore(
        XmlTypeInfo info, XmlSerializerOptions options, bool allowNested, PlanBuildSession session, bool isDocumentRoot)
    {
        if (info.IsUnion)
            return BuildUnionReadPlan(info, options, allowNested, session);
        if (info.PolymorphicBase is not null)
        {
            if (isDocumentRoot || options.UsesNestedDiscriminator)
                return BuildPolymorphicReadPlan(info, options, allowNested, session);
            info = info.PolymorphicBase;
            if (info.Type.IsAbstract || info.Type.IsInterface)
                return null;
        }
        return BuildConcretePlanCore(info, options, allowNested, session, isRootOfSession: isDocumentRoot, registerInSession: true);
    }

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastReadPlan? BuildConcretePlanCore(
        XmlTypeInfo info, XmlSerializerOptions options, bool allowNested, PlanBuildSession session,
        bool isRootOfSession, bool registerInSession)
    {
        bool useDataContractEnums = session.UseDataContractEnums;
        bool useDataContractDateTimeOffset = session.UseDataContractDateTimeOffset;
        bool aotInterpreted = !RuntimeFeature.IsDynamicCodeSupported || session.ForceDeferred;
        bool requiresDeferredMaterialization = aotInterpreted;
        Type type = info.Type;
        if (!ReflectionFastCommon.IsEligibleFastObjectType(type, options) ||
            !ReflectionFastCommon.IsEligibleFastTypeInfo(info, type, options, info, checkCallbacks: true, skipRootConverterLookup: isRootOfSession))
            return null;

        if (info.UnmappedMemberHandling is not (null or XmlUnmappedMemberHandling.Skip or XmlUnmappedMemberHandling.Disallow))
            return null;

        bool isParameterized = info.ConstructorParameterIndices is not null;
        ConstructorInfo? ctor = null;
        bool isImplicitStructDefault = false;
        int ctorParamCount = 0;
        object?[]? paramDefaults = null;
        PropertyInfo[]? initializerProps = null;
        Func<object?[], object>? createObjectWithArgs = null;

        if (isParameterized)
        {
            if (info.CreateObjectWithArgs is null)
                return null;
            int paramSlotCount = info.ConstructorParameterIndices!.Length;
            if (info.ConstructorParameterDefaults.Count != paramSlotCount)
                return null;
            createObjectWithArgs = info.CreateObjectWithArgs;
            paramDefaults = new object?[paramSlotCount];
            for (int d = 0; d < paramSlotCount; d++)
                paramDefaults[d] = info.ConstructorParameterDefaults[d];
            if (!aotInterpreted && !TryResolvePureParameterizedCreator(info, out ctor, out isImplicitStructDefault, out ctorParamCount, out initializerProps))
            {
                // Non-pure constructor, PreserveInitOnlyPropertyDefaults closure, or custom CreateObjectWithArgs:
                // execute via deferred materialization so zero side effects can leak on fallback.
                requiresDeferredMaterialization = true;
            }
        }
        else
        {
            if (info.CreateObject is null)
                return null;
            if (!aotInterpreted)
            {
                ctor = type.GetConstructor(BindingFlags.Public | BindingFlags.Instance, binder: null, Type.EmptyTypes, modifiers: null);
                if (type.IsValueType)
                {
                    Delegate createDel = info.UnwrappedCreateObject ?? info.CreateObject;
                    if (IsDataContractResolverFactory(createDel))
                    {
                        // DataContractXmlTypeInfoResolver always instantiates value types via RuntimeHelpers.GetUninitializedObject
                        // without invoking C# 10+ explicit parameterless struct constructors; emit initobj for exact parity.
                        ctor = null;
                        isImplicitStructDefault = true;
                    }
                    else
                    {
                        bool hasNonPublicZeroCtor = ctor is null &&
                            type.GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, binder: null, Type.EmptyTypes, modifiers: null) is not null;
                        bool hasOtherXmlCtor = false;
                        foreach (ConstructorInfo candidate in type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                        {
                            if (candidate != ctor && candidate.IsDefined(typeof(XmlConstructorAttribute), inherit: false))
                            {
                                hasOtherXmlCtor = true;
                                break;
                            }
                        }
                        bool hasSinglePublicOutOnlyCtor = false;
                        if (ctor is null)
                        {
                            ConstructorInfo[] publicCtors = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
                            if (publicCtors.Length == 1)
                            {
                                ParameterInfo[] pars = publicCtors[0].GetParameters();
                                if (pars.Length > 0)
                                {
                                    bool allOut = true;
                                    for (int pi = 0; pi < pars.Length; pi++)
                                    {
                                        if (!pars[pi].ParameterType.IsByRef || !pars[pi].IsOut)
                                        {
                                            allOut = false;
                                            break;
                                        }
                                    }
                                    hasSinglePublicOutOnlyCtor = allOut;
                                }
                            }
                        }
                        if (hasNonPublicZeroCtor || hasOtherXmlCtor || hasSinglePublicOutOnlyCtor ||
                            !IsDirectConstructorDelegate(createDel, ctor, type) ||
                            (ctor is not null && !IsPureConstructor(ctor, [])))
                        {
                            ctor = null;
                            requiresDeferredMaterialization = true;
                        }
                        else if (ctor is null)
                        {
                            isImplicitStructDefault = true;
                        }
                    }
                }
                else
                {
                    if (ctor is null || !IsDirectConstructorDelegate(info.UnwrappedCreateObject ?? info.CreateObject, ctor, type)) return null;
                    foreach (ConstructorInfo candidate in type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                    {
                        if (candidate != ctor && candidate.IsDefined(typeof(XmlConstructorAttribute), inherit: false))
                            return null;
                    }
                    if (!IsPureConstructor(ctor, [])) return null;
                }
            }
        }

        string rootName = info.RootName.Name;
        string rootNs = info.RootName.Namespace;
        if (!ReflectionFastCommon.IsSafeName(rootName, out bool valid4e) || !ReflectionFastCommon.IsSafeNamespace(rootNs))
            return null;

        XmlPropertyInfo[] props = info.PropertyArray;
        if (props.Length > 64) return null;

        var plan = new FastReadPlan(
            type, ctor, info.CreateObject,
            isParameterized, ctorParamCount, paramDefaults, initializerProps, createObjectWithArgs,
            props.Length, info.UnmappedMemberHandling,
            rootName, rootNs, valid4e,
            useDataContractDateTimeOffset, useDataContractEnums, info.IsReference,
            isImplicitStructDefault);

        if (registerInSession && !session.InProgress.TryAdd(type, plan))
        {
            session.HasCycles = true;
            FastReadPlan existing = session.InProgress[type];
            existing.IsCyclicGraph = true;
            return existing;
        }

        try
        {
            bool usePropNameAsItem = options.UseCollectionPropertyNameAsItemName;
            int[]? paramIndices = info.ConstructorParameterIndices;
            int requiredMaxDepth = 1;
            bool hasNestedChildren = false;
            bool hasDateTimeOffset = false;
            bool hasEnums = false;
            bool hasIsReference = info.IsReference;
            bool hasDisallowInGraph = info.UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow;
            bool hasLeafConverters = false;
            bool hasCaseInsensitiveCollision = false;
            bool hasPolymorphismInGraph = false;
            bool hasUnionInGraph = false;
            bool hasXsiTypeUnionInGraph = false;
            bool hasChoiceOrArrayItemRules = false;
            bool hasChoiceIdentifierCollections = false;
            int unwrappedSlotCount = 0;
            bool isCyclicGraph = false;
            bool hasDiscriminatorCiCollision = false;
            ulong requiredMask = 0;
            ulong requiredCtorParamMask = 0;
            if (isParameterized)
            {
                int[] reqCtorIndices = info.RequiredConstructorParameterIndices;
                for (int rIdx = 0; rIdx < reqCtorIndices.Length; rIdx++)
                    requiredCtorParamMask |= 1UL << reqCtorIndices[rIdx];
            }
            var attrs = new List<FastReadAttr>();
            var elems = new List<FastReadProp>();
            List<DefaultValueEntry>? defaultValues = null;
            HashSet<string>? attrNamesCI = null;
            Dictionary<string, HashSet<string>>? elemNamesByNsCI = null;
            FastReadAttr? textProp = null;
            HashSet<MemberInfo>? seenUnboundTargets = (isParameterized && !aotInterpreted && !requiresDeferredMaterialization) ? [] : null;

            for (int i = 0; i < props.Length; i++)
            {
                XmlPropertyInfo p = props[i];
                if (p.ObjectCreationHandling == XmlObjectCreationHandling.Populate) return null;

                int paramSlot = -1;
                if (paramIndices is not null)
                {
                    for (int s = 0; s < paramIndices.Length; s++)
                    {
                        if (paramIndices[s] == i)
                        {
                            paramSlot = s;
                            break;
                        }
                    }
                }

                if (p.IgnoreCondition == XmlIgnoreCondition.WhenReading)
                {
                    if (paramSlot >= 0) return null;
                    if (p.Kind == XmlMemberKind.Attribute)
                    {
                        if (p.NamespaceUri.Length != 0) return null;
                        if (!ReflectionFastCommon.IsSafeName(p.Name, out bool ignoreAttr4e)) return null;
                        valid4e &= ignoreAttr4e;
                        if (!(attrNamesCI ??= [with(StringComparer.OrdinalIgnoreCase)]).Add(p.Name))
                            hasCaseInsensitiveCollision = true;
                        attrs.Add(new FastReadAttr(p.Name, FastScalarKind.None, false, p.ActualType, p.PropertyType, null, null, null, i, paramSlot: -1,
                            isSetNullable: true, hasDefaultValue: false, defaultValue: null, isIgnoredWhenReading: true));
                        continue;
                    }
                    if (p.Kind == XmlMemberKind.Element)
                    {
                        elemNamesByNsCI ??= [with(StringComparer.Ordinal)];
                        if (p.ChoiceInfo is { } ignoredChoice)
                        {
                            XmlChoiceBranch[] ignoredBranches = ignoredChoice.Branches;
                            for (int b = 0; b < ignoredBranches.Length; b++)
                            {
                                XmlChoiceBranch ib = ignoredBranches[b];
                                if (!ReflectionFastCommon.IsSafeName(ib.Name, out bool ib4e) || !ReflectionFastCommon.IsSafeNamespace(ib.NamespaceUri)) return null;
                                valid4e &= ib4e;
                                if (!elemNamesByNsCI.TryGetValue(ib.NamespaceUri, out HashSet<string>? ibSet))
                                {
                                    ibSet = [with(StringComparer.OrdinalIgnoreCase)];
                                    elemNamesByNsCI[ib.NamespaceUri] = ibSet;
                                }
                                if (!ibSet.Add(ib.Name))
                                    hasCaseInsensitiveCollision = true;
                                elems.Add(new FastReadProp(FastPropKind.IgnoredWhenReading, FastScalarKind.None, false,
                                    ib.Name, ib.NamespaceUri, null, null, null, p.PropertyType, p.PropertyType, null, "Item", "", i,
                                    isUnwrapped: ignoredChoice.IsCollection, paramSlot: -1));
                            }
                            continue;
                        }
                        if (!ReflectionFastCommon.IsSafeName(p.Name, out bool ignoreElem4e) || !ReflectionFastCommon.IsSafeNamespace(p.NamespaceUri)) return null;
                        valid4e &= ignoreElem4e;
                        if (!elemNamesByNsCI.TryGetValue(p.NamespaceUri, out HashSet<string>? ignoreNsSet))
                        {
                            ignoreNsSet = [with(StringComparer.OrdinalIgnoreCase)];
                            elemNamesByNsCI[p.NamespaceUri] = ignoreNsSet;
                        }
                        if (!ignoreNsSet.Add(p.Name))
                            hasCaseInsensitiveCollision = true;
                        elems.Add(new FastReadProp(FastPropKind.IgnoredWhenReading, FastScalarKind.None, false,
                            p.Name, p.NamespaceUri, null, null, null, p.PropertyType, p.PropertyType, null, "Item", "", i,
                            isUnwrapped: p.IsUnwrappedCollection, paramSlot: -1));
                        continue;
                    }
                    return null;
                }

                PropertyInfo? autoProp = null;
                FieldInfo? clrField = null;
                if (paramSlot >= 0)
                {
                    if (!aotInterpreted && !requiresDeferredMaterialization && paramSlot >= ctorParamCount)
                        autoProp = initializerProps![paramSlot - ctorParamCount];
                }
                else
                {
                    if (p.Set is null)
                        return null;
                    if (!aotInterpreted)
                    {
                        if (!isParameterized && !type.IsValueType)
                        {
                            if (!TryResolvePureMemberTarget(type, p, out autoProp, out clrField))
                                return null;
                        }
                        else if (!requiresDeferredMaterialization)
                        {
                            if (!TryResolvePureMemberTarget(type, p, out autoProp, out clrField) ||
                                (seenUnboundTargets is not null && !seenUnboundTargets.Add((MemberInfo?)autoProp ?? clrField!)))
                            {
                                requiresDeferredMaterialization = true;
                            }
                        }
                    }
                }

                if (p.IsRequired) requiredMask |= 1UL << i;
                if (p.HasDefaultValue)
                    (defaultValues ??= []).Add(new DefaultValueEntry(i, paramSlot, p.DefaultValue, paramSlot >= 0 ? null : p.Set));

                if (p.Kind == XmlMemberKind.Attribute)
                {
                    if (p.NamespaceUri.Length != 0) return null;
                    if (!ReflectionFastCommon.IsSafeName(p.Name, out bool attr4e)) return null;
                    valid4e &= attr4e;
                    if (!(attrNamesCI ??= [with(StringComparer.OrdinalIgnoreCase)]).Add(p.Name))
                        hasCaseInsensitiveCollision = true;
                    // XmlConverters (including DataContractEnumConverterFactory) apply only to XML elements;
                    // attributes and [XmlText] always use the standard Scalar codec.
                    FastScalarKind sk = ReflectionFastCommon.GetScalarKind(p.ActualType, useDataContractEnums: false, useDataContractDateTimeOffset: false);
                    if (sk == FastScalarKind.None) return null;
                    attrs.Add(new FastReadAttr(p.Name, sk, p.IsNullableValueType, p.ActualType, p.PropertyType, p.Set, autoProp, clrField, i, paramSlot,
                        isSetNullable: p.IsSetNullable, hasDefaultValue: p.HasDefaultValue, defaultValue: p.DefaultValue));
                    continue;
                }

                if (p.Kind == XmlMemberKind.Text)
                {
                    if (textProp is not null || p.NamespaceUri.Length != 0) return null;
                    FastScalarKind sk = ReflectionFastCommon.GetScalarKind(p.ActualType, useDataContractEnums: false, useDataContractDateTimeOffset: false);
                    if (sk == FastScalarKind.None) return null;
                    textProp = new FastReadAttr(p.Name, sk, p.IsNullableValueType, p.ActualType, p.PropertyType, p.Set, autoProp, clrField, i, paramSlot,
                        isSetNullable: p.IsSetNullable, hasDefaultValue: p.HasDefaultValue, defaultValue: p.DefaultValue);
                    continue;
                }

                if (p.Kind != XmlMemberKind.Element) return null;

                elemNamesByNsCI ??= [with(StringComparer.Ordinal)];
                if (p.ChoiceInfo is not null)
                {
                    int choiceSlot = p.ChoiceInfo.IsCollection ? unwrappedSlotCount++ : -1;
                    if (!TryBuildChoiceReadProps(
                        p, i, paramSlot, choiceSlot, isParameterized, autoProp, clrField, type, options, allowNested, session,
                        elems, elemNamesByNsCI,
                        ref valid4e, ref requiredMaxDepth, ref hasNestedChildren, ref hasDateTimeOffset, ref hasEnums,
                        ref hasIsReference, ref hasDisallowInGraph, ref requiresDeferredMaterialization,
                        ref hasLeafConverters, ref hasCaseInsensitiveCollision,
                        ref hasPolymorphismInGraph, ref hasUnionInGraph, ref hasXsiTypeUnionInGraph,
                        ref isCyclicGraph, ref hasDiscriminatorCiCollision, ref hasChoiceIdentifierCollections))
                    {
                        return null;
                    }
                    hasChoiceOrArrayItemRules = true;
                    continue;
                }

                if (!ReflectionFastCommon.IsSafeName(p.Name, out bool elem4e) || !ReflectionFastCommon.IsSafeNamespace(p.NamespaceUri)) return null;
                valid4e &= elem4e;

                if (!elemNamesByNsCI.TryGetValue(p.NamespaceUri, out HashSet<string>? nsSet))
                {
                    nsSet = [with(StringComparer.OrdinalIgnoreCase)];
                    elemNamesByNsCI[p.NamespaceUri] = nsSet;
                }
                if (!nsSet.Add(p.Name))
                    hasCaseInsensitiveCollision = true;

                if (p.CollectionItemRules is not null)
                {
                    FastReadProp? rulesProp = TryBuildArrayItemRulesReadProp(
                        p, i, paramSlot, autoProp, clrField, usePropNameAsItem, options, allowNested, session,
                        ref valid4e, ref requiredMaxDepth, ref hasNestedChildren, ref hasDateTimeOffset, ref hasEnums,
                        ref hasIsReference, ref hasDisallowInGraph, ref requiresDeferredMaterialization,
                        ref hasLeafConverters, ref hasCaseInsensitiveCollision,
                        ref hasPolymorphismInGraph, ref hasUnionInGraph, ref hasXsiTypeUnionInGraph,
                        ref isCyclicGraph, ref hasDiscriminatorCiCollision);
                    if (rulesProp is null) return null;
                    hasChoiceOrArrayItemRules = true;
                    elems.Add(rulesProp);
                    continue;
                }

                // Leaf converter delegation: member [XmlConverter], options.Converters, or type-level [XmlConverter].
                if (!allowNested && p.ActualType == type && p.Converter is null)
                    return null;
                if (!ReflectionFastCommon.TryFindLeafConverter(p, options, allowNested, out XmlConverter? leafConverter))
                    return null;
                if (leafConverter is not null)
                {
                    if (p.IsUnwrappedCollection || !ReflectionFastCommon.IsEligibleLeafConverter(leafConverter, allowElementNode: true))
                        return null;
                    hasLeafConverters = true;
                    if (isParameterized || type.IsValueType)
                        requiresDeferredMaterialization = true;
                    if (requiredMaxDepth < 2) requiredMaxDepth = 2;
                    elems.Add(new FastReadProp(FastPropKind.LeafConverter, FastScalarKind.None, p.IsNullableValueType,
                        p.Name, p.NamespaceUri, p.Set, autoProp, clrField, p.PropertyType, p.PropertyType, null, "Item", "", i,
                        paramSlot: paramSlot, isSetNullable: p.IsSetNullable, hasDefaultValue: p.HasDefaultValue, defaultValue: p.DefaultValue,
                        leafConverter: leafConverter));
                    continue;
                }

                FastScalarKind scalarKind = ReflectionFastCommon.GetScalarKind(p.ActualType, useDataContractEnums, useDataContractDateTimeOffset);
                if (scalarKind != FastScalarKind.None)
                {
                    if (p.IsUnwrappedCollection) return null;
                    if (scalarKind == FastScalarKind.DataContractDateTimeOffset)
                    {
                        hasDateTimeOffset = true;
                        if (requiredMaxDepth < 3) requiredMaxDepth = 3;
                    }
                    else
                    {
                        if (scalarKind == FastScalarKind.DateTimeOffset) hasDateTimeOffset = true;
                        if (requiredMaxDepth < 2) requiredMaxDepth = 2;
                    }
                    if (scalarKind is FastScalarKind.Enum or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum) hasEnums = true;
                    elems.Add(new FastReadProp(FastPropKind.ScalarElement, scalarKind, p.IsNullableValueType,
                        p.Name, p.NamespaceUri, p.Set, autoProp, clrField, p.PropertyType, p.PropertyType, null, "Item", "", i,
                        paramSlot: paramSlot, isSetNullable: p.IsSetNullable, hasDefaultValue: p.HasDefaultValue, defaultValue: p.DefaultValue));
                    continue;
                }

                Type propType = p.PropertyType;
                // Context-dependent scalars outside FastScalarKind (custom-converter enums)
                // must never be misclassified as arrays or nested POCO objects.
                if (Scalar.IsSupported(propType) || Scalar.IsSupported(p.ActualType))
                    return null;

                if (ReflectionFastCommon.TryClassifyCollectionType(propType, out FastCollectionKind colKind, out Type elemType))
                {
                    if (!ReflectionFastCommon.TryFindNonFastElementConverter(elemType, options, out bool hasElemConverter, allowNested) || hasElemConverter)
                        return null;
                    CollectionShape? colShape = TryGetCollectionShapeSafe(options, propType);
                    if (colShape is null)
                        return null;

                    bool isArrayKind = colKind == FastCollectionKind.Array;
                    bool isUnwrapped = p.IsUnwrappedCollection;
                    string itemName = isUnwrapped ? p.Name : p.CollectionItemName ?? (usePropNameAsItem ? p.Name : "Item");
                    string itemNs = isUnwrapped ? p.NamespaceUri : p.CollectionItemNamespace ?? (usePropNameAsItem ? p.NamespaceUri : "");
                    if (!ReflectionFastCommon.IsSafeName(itemName, out bool item4e) || !ReflectionFastCommon.IsSafeNamespace(itemNs)) return null;
                    valid4e &= item4e;

                    Type actualItem = Nullable.GetUnderlyingType(elemType) ?? elemType;
                    bool nullableItem = Nullable.GetUnderlyingType(elemType) is not null;
                    FastScalarKind itemScalar = ReflectionFastCommon.GetScalarKind(actualItem, useDataContractEnums, useDataContractDateTimeOffset);
                    if (itemScalar != FastScalarKind.None)
                    {
                        int depthNeeded = isUnwrapped ? 2 : 3;
                        if (itemScalar == FastScalarKind.DataContractDateTimeOffset)
                        {
                            hasDateTimeOffset = true;
                            depthNeeded++;
                        }
                        else if (itemScalar == FastScalarKind.DateTimeOffset)
                        {
                            hasDateTimeOffset = true;
                        }
                        if (itemScalar is FastScalarKind.Enum or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum) hasEnums = true;
                        if (requiredMaxDepth < depthNeeded) requiredMaxDepth = depthNeeded;
                        int unwrappedSlot = isUnwrapped ? unwrappedSlotCount++ : -1;
                        elems.Add(new FastReadProp(
                            isArrayKind ? FastPropKind.ScalarArray : FastPropKind.ScalarList,
                            itemScalar, nullableItem,
                            p.Name, p.NamespaceUri, p.Set, autoProp, clrField, propType, elemType, null, itemName, itemNs, i, isUnwrapped,
                            paramSlot: paramSlot, collectionKind: colKind, isSetNullable: p.IsSetNullable, hasDefaultValue: p.HasDefaultValue, defaultValue: p.DefaultValue,
                            collectionShape: colShape, isCollectionNullable: p.IsCollectionNullable, unwrappedSlot: unwrappedSlot));
                        continue;
                    }
                    if (!allowNested || Scalar.IsSupported(elemType) || Scalar.IsSupported(actualItem)) return null;
                    if (ReflectionFastCommon.IsEligibleNestedObjectOrPolymorphicType(actualItem, options))
                    {
                        FastReadPlan? cp = ResolveChildPlan(actualItem, options, session);
                        if (cp is null) return null;
                        if (!aotInterpreted &&
                            colKind is FastCollectionKind.FrozenSet or FastCollectionKind.HashSet &&
                            !ReflectionFastCommon.HasDefaultObjectEquality(elemType))
                            requiresDeferredMaterialization = true;
                        MergeChildPlanReadFlags(
                            cp,
                            ref valid4e, ref hasNestedChildren, ref hasDateTimeOffset, ref hasEnums,
                            ref hasIsReference, ref hasDisallowInGraph, ref requiresDeferredMaterialization,
                            ref hasLeafConverters, ref hasCaseInsensitiveCollision,
                            ref hasPolymorphismInGraph, ref hasUnionInGraph, ref hasXsiTypeUnionInGraph,
                            ref isCyclicGraph, ref hasDiscriminatorCiCollision);
                        int depthNeeded = (isUnwrapped ? 1 : 2) + cp.RequiredMaxDepth;
                        if (requiredMaxDepth < depthNeeded) requiredMaxDepth = depthNeeded;
                        int unwrappedSlot = isUnwrapped ? unwrappedSlotCount++ : -1;
                        elems.Add(new FastReadProp(
                            isArrayKind ? FastPropKind.NestedArray : FastPropKind.NestedList,
                            FastScalarKind.None, nullableItem,
                            p.Name, p.NamespaceUri, p.Set, autoProp, clrField, propType, elemType, cp, itemName, itemNs, i, isUnwrapped,
                            paramSlot: paramSlot, collectionKind: colKind, isSetNullable: p.IsSetNullable, hasDefaultValue: p.HasDefaultValue, defaultValue: p.DefaultValue,
                            collectionShape: colShape, isCollectionNullable: p.IsCollectionNullable, unwrappedSlot: unwrappedSlot));
                        continue;
                    }
                    return null;
                }

                if (p.IsUnwrappedCollection) return null;

                if (ReflectionFastCommon.TryClassifyDictionaryType(propType, out FastCollectionKind dictKind, out Type dictValType))
                {
                    FastReadProp? dictProp = TryBuildDictionaryReadProp(
                        propType, dictKind, dictValType, p.Name, p.NamespaceUri,
                        p.Set, autoProp, clrField, i, paramSlot, p.IsSetNullable, p.HasDefaultValue, p.DefaultValue,
                        options, allowNested, session,
                        baseDepth: 2, nestingDepth: 0,
                        ref valid4e, ref requiredMaxDepth, ref hasNestedChildren, ref hasDateTimeOffset, ref hasEnums,
                        ref hasIsReference, ref hasDisallowInGraph, ref requiresDeferredMaterialization,
                        ref hasLeafConverters, ref hasCaseInsensitiveCollision,
                        ref hasPolymorphismInGraph, ref hasUnionInGraph, ref hasXsiTypeUnionInGraph,
                        ref isCyclicGraph, ref hasDiscriminatorCiCollision);
                    if (dictProp is null) return null;
                    elems.Add(dictProp);
                    continue;
                }

                if (!allowNested) return null;
                if (ReflectionFastCommon.IsEligibleNestedObjectOrPolymorphicType(p.ActualType, options))
                {
                    FastReadPlan? cp = ResolveChildPlan(p.ActualType, options, session);
                    if (cp is null) return null;
                    MergeChildPlanReadFlags(
                        cp,
                        ref valid4e, ref hasNestedChildren, ref hasDateTimeOffset, ref hasEnums,
                        ref hasIsReference, ref hasDisallowInGraph, ref requiresDeferredMaterialization,
                        ref hasLeafConverters, ref hasCaseInsensitiveCollision,
                        ref hasPolymorphismInGraph, ref hasUnionInGraph, ref hasXsiTypeUnionInGraph,
                        ref isCyclicGraph, ref hasDiscriminatorCiCollision);
                    int depthNeeded = 1 + cp.RequiredMaxDepth;
                    if (requiredMaxDepth < depthNeeded) requiredMaxDepth = depthNeeded;
                    elems.Add(new FastReadProp(FastPropKind.NestedElement, FastScalarKind.None, p.IsNullableValueType,
                        p.Name, p.NamespaceUri, p.Set, autoProp, clrField, propType, propType, cp, "Item", "", i,
                        paramSlot: paramSlot, isSetNullable: p.IsSetNullable, hasDefaultValue: p.HasDefaultValue, defaultValue: p.DefaultValue));
                    continue;
                }

                return null;
            }

            if (textProp is not null && elems.Count > 0) return null;
            if ((isParameterized || type.IsValueType) && hasLeafConverters)
                requiresDeferredMaterialization = true;

            plan.FinalizeMembers(
                hasDisallowInGraph,
                requiresDeferredMaterialization,
                hasLeafConverters,
                defaultValues is null ? [] : [.. defaultValues],
                hasCaseInsensitiveCollision,
                valid4e,
                requiredMaxDepth,
                hasNestedChildren,
                hasDateTimeOffset,
                hasEnums,
                hasIsReference,
                hasPolymorphismInGraph,
                hasUnionInGraph,
                hasXsiTypeUnionInGraph,
                hasChoiceOrArrayItemRules,
                hasChoiceIdentifierCollections,
                unwrappedSlotCount,
                isCyclicGraph,
                hasDiscriminatorCiCollision,
                requiredMask,
                requiredCtorParamMask,
                textProp,
                [.. attrs],
                [.. elems]);
            if (registerInSession)
            {
                session.Completed[type] = plan;
                session.AllPlans.Add(plan);
            }
            return plan;
        }
        finally
        {
            if (registerInSession)
                session.InProgress.Remove(type);
        }
    }
}
