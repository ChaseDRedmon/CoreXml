using System.Collections;
using System.Globalization;
using System.Net;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml;
using CoreXml.Internal.Platform;

namespace CoreXml.Internal;

internal static partial class ReflectionFastRead
{
    // -------------------------------------------------------------------------
    // Object Dispatch & Interpreted Reader
    // -------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddToCollectionBuilder(CollectionShape shape, object builder, object? item)
    {
        if (shape.Add is not null) shape.Add(builder, item);
        else ((IList)builder).Add(item);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static object CompleteCollectionBuilder(CollectionShape shape, object builder) =>
        shape.Complete is not null ? shape.Complete(builder) : builder;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ApplyDefaultsHelper(FastReadPlan plan, object obj, ulong seenMask)
    {
        DefaultValueEntry[] defaults = plan.DefaultValues;
        for (int i = 0; i < defaults.Length; i++)
        {
            ref readonly DefaultValueEntry d = ref defaults[i];
            if ((seenMask & (1UL << d.PropIndex)) == 0 && d.Setter is not null)
                d.Setter(obj, d.DefaultValue);
        }
    }

    private static object? ExecuteLeafConverterRead(
        FastReadProp prop,
        ReadOnlySpan<byte> utf8Xml,
        int sliceStart,
        int sliceLength,
        KeyValuePair<string, string>[]? ancestorNamespaces,
        int elementDepth,
        XmlSerializerOptions options)
    {
        int remainingMaxDepth = options.MaxDepth - elementDepth;
        object? val = FastConverterBridge.ReadLeafWithConverter(
            prop.LeafConverter!,
            prop.MemberType,
            utf8Xml.Slice(sliceStart, sliceLength),
            ancestorNamespaces,
            remainingMaxDepth,
            options);
        if (val is null && options.RespectNullableAnnotations && !prop.IsSetNullable)
            ThrowHelper.ThrowXmlProcessingException($"Member '{prop.Name}' does not allow a null input.");
        return val;
    }

    private static void ReplayDeferredConverterReads(
        List<DeferredLeafConverterRead> deferred,
        ReadOnlySpan<byte> utf8Xml,
        XmlSerializerOptions options)
    {
        long prevBudget = FastConverterBridge.BeginElementNodeBudget(options.MaxCharactersInDocument);
        try
        {
            for (int i = 0; i < deferred.Count; i++)
            {
                DeferredLeafConverterRead entry = deferred[i];
                object? val = ExecuteLeafConverterRead(
                    entry.Prop, utf8Xml, entry.SliceStart, entry.SliceLength, entry.AncestorNamespaces, entry.ElementDepth, options);
                entry.Prop.Setter!(entry.Target, val);
            }
        }
        finally
        {
            FastConverterBridge.EndElementNodeBudget(prevBudget);
        }
    }

    private static bool TryCaptureLeafConverterElem(FastReadProp p, object target, ref FastXmlReader r)
    {
        if (r.HasAttributes && r.IsNilElement())
        {
            if (r.StructuralError || r.HasDisallowedRoutineElementAttributes())
                return false;
            if (p.MemberType.IsValueType && !p.IsNullableValueType)
                return false;
            if (r.RespectNullableAnnotations && !p.IsSetNullable)
                return false;
            if (!r.TryConsumeNilElementBody())
                return false;
            p.Setter!(target, null);
            return true;
        }
        if (r.StructuralError)
            return false;
        if (!r.TryCaptureCurrentElementSlice(out int sliceStart, out int sliceLength, out KeyValuePair<string, string>[]? ancestorNs, out int elemDepth))
            return false;
        (r.DeferredConverterReads ??= []).Add(new DeferredLeafConverterRead(target, p, sliceStart, sliceLength, ancestorNs, elemDepth));
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ReadObjectDispatch(FastReadPlan plan, ref FastXmlReader r, out object? result)
    {
        if (plan.UnionTable is not null)
            return ReadUnionInterpreted(plan, ref r, out result);
        if (plan.PolymorphicTable is not null)
        {
            if (!TryResolvePolymorphicReadPlan(plan, ref r, out FastReadPlan? selected))
            {
                result = null;
                return false;
            }
            plan = selected!;
        }
        else if (r.DiscriminatorMode == FastDiscriminatorMode.XsiType && r.HasAttributes && !r.IsConsumedXsiTypeAtCurrentDepth && r.HasXsiTypeAttribute())
        {
            result = null;
            return false;
        }

        if (!plan.RequiresDeferredMaterialization)
        {
            CompiledObjectReader? compiled = plan.CompiledReader;
            if (compiled is not null)
                return compiled(plan, ref r, out result);

            if (Volatile.Read(ref plan.CompilationState) != CompilationCompleted && RuntimeFeature.IsDynamicCodeSupported && Interlocked.Increment(ref plan.HitCount) >= 2)
            {
                compiled = TryEnsureCompiledReader(plan);
                if (compiled is not null)
                    return compiled(plan, ref r, out result);
            }
        }
        return ReadObjectInterpreted(plan, ref r, out result);
    }

    private static bool ReadObjectInterpreted(FastReadPlan plan, ref FastXmlReader r, out object? result)
    {
        result = null;
        if (plan.IsParameterized)
            return ReadParameterizedObjectInterpreted(plan, ref r, out result);

        bool disallow = plan.EffectiveDisallow(in r);
        bool ignoreCase = r.PropertyNameCaseInsensitive;
        if (!plan.HasAttributes)
        {
            if (disallow && r.HasAttributes && r.HasDisallowedScalarAttribute())
                return false;
        }
        else if (r.HasAttributes && disallow && r.HasDisallowedPrefixedAttribute(allowXsiType: false))
        {
            return false;
        }

        object obj = plan.CreateObject!();
        ulong seenMask = 0;

        if (plan.HasAttributes && r.HasAttributes)
        {
            FastReadAttr[] attrs = plan.Attributes;
            int attrCursor = r.AttributeStart;
            int nextAttr = 0;
            while (r.TryReadNextUnqualifiedAttribute(ref attrCursor, out ReadOnlySpan<byte> attrName, out ReadOnlySpan<byte> rawVal))
            {
                int matchedAttr = MatchAttributeIndex(attrs, attrName, ignoreCase, ref nextAttr);
                if (matchedAttr < 0)
                {
                    if (disallow) return false;
                    continue;
                }
                FastReadAttr a = attrs[matchedAttr];
                ulong bit = 1UL << a.PropIndex;
                if ((seenMask & bit) != 0) return false;
                if (a.IsIgnoredWhenReading)
                {
                    seenMask |= bit;
                    continue;
                }
                string raw = r.DecodeAttributeValue(rawVal);
                if (r.StructuralError) return false;
                if (!TryParseScalarText(a.Scalar, a.ActualType, raw, ref r, out object? parsed)) return false;
                a.Setter!(obj, parsed);
                seenMask |= bit;
            }
            if (r.StructuralError) return false;
        }

        if (plan.TextProp is { } textProp)
        {
            if (!ReadTextPropHelper(textProp, obj, ref r, ref seenMask)) return false;
        }
        else if (!r.IsSelfClosing)
        {
            FastReadProp[] elems = plan.Elements;
            object?[]? unwrappedBuilders = plan.UnwrappedSlotCount > 0 ? new object?[plan.UnwrappedSlotCount] : null;
            List<object>?[]? choiceIdBuilders = plan.HasChoiceIdentifierCollections ? new List<object>?[plan.UnwrappedSlotCount] : null;
            int nextElem = 0;
            while (true)
            {
                if (!r.NextTag(out ReadOnlySpan<byte> tagName))
                {
                    if (tagName.Length == 0 || r.StructuralError) return false;
                    break;
                }
                if (!r.TryResolveElementTag(tagName, out ReadOnlySpan<byte> localName, out string? elemNs)) return false;
                int matchedIndex = MatchElementIndex(elems, localName, elemNs, ignoreCase, ref nextElem);
                if (matchedIndex < 0)
                {
                    if (disallow || !r.TrySkipElement(tagName)) return false;
                    continue;
                }
                FastReadProp matched = elems[matchedIndex];
                ulong bit = 1UL << matched.PropIndex;
                if (matched.Kind == FastPropKind.IgnoredWhenReading)
                {
                    if (!matched.IsUnwrapped && (seenMask & bit) != 0) return false;
                    seenMask |= bit;
                    if (!r.TrySkipElement(tagName)) return false;
                }
                else if (matched.Kind == FastPropKind.ChoiceCollection)
                {
                    seenMask |= bit;
                    int slot = matched.UnwrappedSlot;
                    if (choiceIdBuilders is not null)
                    {
                        if (!TryReadChoiceCollectionItemInterpreted(matched, ref unwrappedBuilders![slot], ref choiceIdBuilders[slot], ref r)) return false;
                    }
                    else
                    {
                        List<object>? unusedIds = null;
                        if (!TryReadChoiceCollectionItemInterpreted(matched, ref unwrappedBuilders![slot], ref unusedIds, ref r)) return false;
                    }
                }
                else if (matched.IsUnwrapped)
                {
                    seenMask |= bit;
                    if (!TryReadUnwrappedItemInterpreted(matched, ref unwrappedBuilders![matched.UnwrappedSlot], ref r)) return false;
                }
                else
                {
                    if ((seenMask & bit) != 0) return false; // Duplicate member -> decline for exact diagnostic.
                    seenMask |= bit;
                    if (!ReadPropertyInterpreted(matched, obj, ref r)) return false;
                }
            }

            if (unwrappedBuilders is not null)
            {
                FastReadProp[] slotProps = plan.UnwrappedSlotProps;
                for (int slot = 0; slot < unwrappedBuilders.Length; slot++)
                {
                    if (unwrappedBuilders[slot] is { } builder)
                    {
                        FastReadProp p = slotProps[slot];
                        p.Setter!(obj, CompleteCollectionBuilder(p.CollectionShape!, builder));
                        if (choiceIdBuilders is not null &&
                            choiceIdBuilders[slot] is { } idList &&
                            p.ChoiceBranch?.Identifier is { Set: not null, CompleteCollection: not null } idInfo)
                        {
                            idInfo.Set(obj, idInfo.CompleteCollection(idList));
                        }
                    }
                }
            }
        }

        if ((seenMask & plan.RequiredMask) != plan.RequiredMask) return false;
        if (r.ApplyDefaultValuesOnRead && plan.HasExplicitDefaultValues)
            ApplyDefaultsHelper(plan, obj, seenMask);
        result = obj;
        return true;
    }

    private static bool ReadParameterizedObjectInterpreted(FastReadPlan plan, ref FastXmlReader r, out object? result)
    {
        result = null;
        bool disallow = plan.EffectiveDisallow(in r);
        bool ignoreCase = r.PropertyNameCaseInsensitive;
        if (!plan.HasAttributes)
        {
            if (disallow && r.HasAttributes && r.HasDisallowedScalarAttribute())
                return false;
        }
        else if (r.HasAttributes && disallow && r.HasDisallowedPrefixedAttribute(allowXsiType: false))
        {
            return false;
        }

        object?[] args = (object?[])plan.ParamDefaults!.Clone();
        List<(Action<object, object?> Setter, object? Value)>? unboundAssignments = null;
        ulong seenMask = 0;

        if (plan.HasAttributes && r.HasAttributes)
        {
            FastReadAttr[] attrs = plan.Attributes;
            int attrCursor = r.AttributeStart;
            int nextAttr = 0;
            while (r.TryReadNextUnqualifiedAttribute(ref attrCursor, out ReadOnlySpan<byte> attrName, out ReadOnlySpan<byte> rawVal))
            {
                int matchedAttr = MatchAttributeIndex(attrs, attrName, ignoreCase, ref nextAttr);
                if (matchedAttr < 0)
                {
                    if (disallow) return false;
                    continue;
                }
                FastReadAttr a = attrs[matchedAttr];
                ulong bit = 1UL << a.PropIndex;
                if ((seenMask & bit) != 0) return false;
                if (a.IsIgnoredWhenReading)
                {
                    seenMask |= bit;
                    continue;
                }
                string raw = r.DecodeAttributeValue(rawVal);
                if (r.StructuralError || !TryParseScalarText(a.Scalar, a.ActualType, raw, ref r, out object? parsed))
                    return false;
                if (a.ParamSlot >= 0)
                    args[a.ParamSlot] = parsed;
                else
                    (unboundAssignments ??= []).Add((a.Setter!, parsed));
                seenMask |= bit;
            }
            if (r.StructuralError) return false;
        }

        if (plan.TextProp is { } tp)
        {
            if (!TryReadTextPropValueBoxed(tp, ref r, out object? textVal))
                return false;
            if (tp.ParamSlot >= 0)
                args[tp.ParamSlot] = textVal;
            else
                (unboundAssignments ??= []).Add((tp.Setter!, textVal));
            seenMask |= 1UL << tp.PropIndex;
        }
        else if (!r.IsSelfClosing)
        {
            FastReadProp[] elems = plan.Elements;
            object?[]? unwrappedBuilders = plan.UnwrappedSlotCount > 0 ? new object?[plan.UnwrappedSlotCount] : null;
            List<int>? unwrappedOrder = null;
            int nextElem = 0;
            while (true)
            {
                if (!r.NextTag(out ReadOnlySpan<byte> tagName))
                {
                    if (tagName.Length == 0 || r.StructuralError) return false;
                    break;
                }
                if (!r.TryResolveElementTag(tagName, out ReadOnlySpan<byte> localName, out string? elemNs)) return false;
                int matchedIndex = MatchElementIndex(elems, localName, elemNs, ignoreCase, ref nextElem);
                if (matchedIndex < 0)
                {
                    if (disallow || !r.TrySkipElement(tagName)) return false;
                    continue;
                }
                FastReadProp matched = elems[matchedIndex];
                ulong bit = 1UL << matched.PropIndex;
                if (matched.Kind == FastPropKind.IgnoredWhenReading)
                {
                    if (!matched.IsUnwrapped && (seenMask & bit) != 0) return false;
                    seenMask |= bit;
                    if (!r.TrySkipElement(tagName)) return false;
                    continue;
                }
                if (matched.Kind == FastPropKind.ChoiceCollection)
                {
                    seenMask |= bit;
                    int slot = matched.UnwrappedSlot;
                    bool firstTime = unwrappedBuilders![slot] is null;
                    List<object>? unusedIds = null;
                    if (!TryReadChoiceCollectionItemInterpreted(matched, ref unwrappedBuilders![slot], ref unusedIds, ref r)) return false;
                    if (firstTime) (unwrappedOrder ??= []).Add(slot);
                    continue;
                }
                if (matched.IsUnwrapped)
                {
                    seenMask |= bit;
                    int slot = matched.UnwrappedSlot;
                    bool firstTime = unwrappedBuilders![slot] is null;
                    if (!TryReadUnwrappedItemInterpreted(matched, ref unwrappedBuilders![slot], ref r)) return false;
                    if (firstTime) (unwrappedOrder ??= []).Add(slot);
                    continue;
                }

                if ((seenMask & bit) != 0) return false;
                seenMask |= bit;

                if (!TryReadPropertyValueInterpreted(matched, ref r, out object? val))
                    return false;

                if (matched.ParamSlot >= 0)
                    args[matched.ParamSlot] = val;
                else
                    (unboundAssignments ??= []).Add((matched.Setter!, val));
            }

            if (unwrappedOrder is not null)
            {
                FastReadProp[] slotProps = plan.UnwrappedSlotProps;
                for (int u = 0; u < unwrappedOrder.Count; u++)
                {
                    int slot = unwrappedOrder[u];
                    FastReadProp p = slotProps[slot];
                    object completed = CompleteCollectionBuilder(p.CollectionShape!, unwrappedBuilders![slot]!);
                    if (p.ParamSlot >= 0)
                        args[p.ParamSlot] = completed;
                    else
                        (unboundAssignments ??= []).Add((p.Setter!, completed));
                }
            }
        }

        if (r.StructuralError || (seenMask & plan.RequiredMask) != plan.RequiredMask)
            return false;
        if (r.RespectRequiredConstructorParameters && (seenMask & plan.RequiredCtorParamMask) != plan.RequiredCtorParamMask)
            return false;

        if (r.ApplyDefaultValuesOnRead && plan.HasExplicitDefaultValues)
        {
            DefaultValueEntry[] defaults = plan.DefaultValues;
            for (int i = 0; i < defaults.Length; i++)
            {
                ref readonly DefaultValueEntry d = ref defaults[i];
                if ((seenMask & (1UL << d.PropIndex)) != 0) continue;
                if (d.ParamSlot >= 0)
                    args[d.ParamSlot] = d.DefaultValue;
                else if (d.Setter is not null)
                    (unboundAssignments ??= []).Add((d.Setter, d.DefaultValue));
            }
        }

        object created = plan.CreateObjectWithArgs!(args);
        if (created is null || !plan.Type.IsInstanceOfType(created))
            ThrowHelper.ThrowInvalidOperationException("Contract factory produced a null or different type.");
        if (unboundAssignments is not null)
        {
            for (int i = 0; i < unboundAssignments.Count; i++)
            {
                var (setter, val) = unboundAssignments[i];
                setter(created, val);
            }
        }
        result = created;
        return true;
    }

    private static bool TryReadPropertyValueInterpreted(FastReadProp p, ref FastXmlReader r, out object? value)
    {
        value = null;
        if (p.Kind == FastPropKind.ChoiceElement)
        {
            FastReadChoiceBranch branch = p.ChoiceBranch!;
            if (!TryReadValuePropImmediate(branch.ValueProp, branch.IsNullable, ref r, out value))
                return false;
            if (value is null && r.RespectNullableAnnotations && !p.IsSetNullable)
                return false;
            return true;
        }
        if (p.Kind == FastPropKind.LeafConverter)
            return false;

        if (p.Kind != FastPropKind.NestedElement && r.HasDisallowedRoutineElementAttributes())
            return false;
        if (r.HasAttributes && r.IsNilElement())
        {
            if (r.StructuralError || r.HasDisallowedRoutineElementAttributes()) return false;
            if (!p.IsCollectionNullable && p.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList or FastPropKind.NestedArray or FastPropKind.NestedList or FastPropKind.ArrayItemRulesCollection)
                return false;
            if (p.Kind == FastPropKind.NestedElement && p.ChildPlan?.UnionTable is not null)
            {
                if (!TryResolveNilForChildPlan(p.ChildPlan, p.MemberType, p.IsNullableValueType, out value))
                    return false;
                if (value is null && r.RespectNullableAnnotations && !p.IsSetNullable)
                    return false;
                return r.TryConsumeNilElementBody();
            }
            if (p.MemberType.IsValueType && !p.IsNullableValueType)
                return false;
            if (r.RespectNullableAnnotations && !p.IsSetNullable)
                return false;
            if (!r.TryConsumeNilElementBody()) return false;
            value = null;
            return true;
        }
        if (r.StructuralError) return false;

        if (p.Kind == FastPropKind.ScalarElement)
            return TryReadScalarElementBoxed(p.Scalar, p.ActualType, ref r, out value);
        if (p.Kind == FastPropKind.NestedElement)
            return ReadObjectDispatch(p.ChildPlan!, ref r, out value);
        if (p.Kind == FastPropKind.ArrayItemRulesCollection)
            return TryReadArrayItemLevelInterpreted(p.ArrayItemLevel!, ref r, out value);
        if (p.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList)
            return TryReadScalarCollectionWithShape(p, ref r, out value);
        if (ReflectionFastCommon.IsDictionaryPropKind(p.Kind))
            return TryReadDictionaryWithShape(p, ref r, out value);
        return TryReadNestedCollectionWithShape(p, ref r, out value);
    }

    // -------------------------------------------------------------------------
    // NativeAOT / Deferred-Materialization Interpreted Reader (Zero Side Effects on Fallback)
    // -------------------------------------------------------------------------

    private enum PendingAssignmentKind : byte
    {
        Direct = 0,
        NestedObject = 1,
        NestedCollection = 2,
        LeafConverter = 3,
        PendingDictionary = 4,
        UnwrappedNestedItem = 5,
        ChoiceElement = 6,
        ChoiceCollectionItem = 7,
        PendingArrayItemCollection = 8,
    }

    private readonly struct PendingAssignment
    {
        internal readonly PendingAssignmentKind Kind;
        internal readonly Action<object, object?>? Setter;
        internal readonly object? Value;
        internal readonly PendingObject? Child;
        internal readonly CollectionShape? Shape;
        internal readonly List<PendingObject?>? ChildItems;
        internal readonly PendingDictionary? ChildDictionary;
        internal readonly FastReadProp? Prop;
        internal readonly int SliceStart;
        internal readonly int SliceLength;
        internal readonly KeyValuePair<string, string>[]? AncestorNamespaces;
        internal readonly int ElementDepth;
        internal readonly int ParamSlot;
        internal readonly int ElemIndex;

        private PendingAssignment(
            PendingAssignmentKind kind,
            Action<object, object?>? setter = null,
            object? value = null,
            PendingObject? child = null,
            CollectionShape? shape = null,
            List<PendingObject?>? childItems = null,
            PendingDictionary? childDictionary = null,
            FastReadProp? prop = null,
            int sliceStart = 0,
            int sliceLength = 0,
            KeyValuePair<string, string>[]? ancestorNamespaces = null,
            int elementDepth = 0,
            int paramSlot = -1,
            int elemIndex = -1)
        {
            Kind = kind;
            Setter = setter;
            Value = value;
            Child = child;
            Shape = shape;
            ChildItems = childItems;
            ChildDictionary = childDictionary;
            Prop = prop;
            SliceStart = sliceStart;
            SliceLength = sliceLength;
            AncestorNamespaces = ancestorNamespaces;
            ElementDepth = elementDepth;
            ParamSlot = paramSlot;
            ElemIndex = elemIndex;
        }

        internal static PendingAssignment Direct(Action<object, object?> setter, object? value) =>
            new(PendingAssignmentKind.Direct, setter: setter, value: value);

        internal static PendingAssignment Nested(Action<object, object?>? setter, PendingObject child, int paramSlot = -1) =>
            new(PendingAssignmentKind.NestedObject, setter: setter, child: child, paramSlot: paramSlot);

        internal static PendingAssignment NestedCollection(Action<object, object?>? setter, CollectionShape shape, List<PendingObject?> items, int paramSlot = -1) =>
            new(PendingAssignmentKind.NestedCollection, setter: setter, shape: shape, childItems: items, paramSlot: paramSlot);

        internal static PendingAssignment Dictionary(Action<object, object?>? setter, PendingDictionary dictionary, int paramSlot = -1) =>
            new(PendingAssignmentKind.PendingDictionary, setter: setter, childDictionary: dictionary, paramSlot: paramSlot);

        internal static PendingAssignment LeafConverter(
            FastReadProp prop, int sliceStart, int sliceLength, KeyValuePair<string, string>[]? ancestorNamespaces, int elementDepth, int paramSlot) =>
            new(PendingAssignmentKind.LeafConverter, setter: prop.Setter, prop: prop, sliceStart: sliceStart, sliceLength: sliceLength,
                ancestorNamespaces: ancestorNamespaces, elementDepth: elementDepth, paramSlot: paramSlot);

        internal static PendingAssignment UnwrappedNestedItem(FastReadProp prop, PendingObject? child, int elemIndex) =>
            new(PendingAssignmentKind.UnwrappedNestedItem, setter: prop.Setter, child: child, prop: prop, paramSlot: prop.ParamSlot, elemIndex: elemIndex);

        internal static PendingAssignment ChoiceElement(PendingChoiceElementBox box) =>
            new(PendingAssignmentKind.ChoiceElement, value: box);

        internal static PendingAssignment ChoiceCollectionItem(PendingChoiceCollectionItemBox box) =>
            new(PendingAssignmentKind.ChoiceCollectionItem, value: box);

        internal static PendingAssignment ArrayItemCollection(Action<object, object?>? setter, PendingArrayItemCollection col, int paramSlot = -1) =>
            new(PendingAssignmentKind.PendingArrayItemCollection, setter: setter, value: col, paramSlot: paramSlot);
    }

    private sealed class PendingObject
    {
        internal readonly FastReadPlan Plan;
        internal readonly object?[]? Args;
        internal readonly PendingUnion? Union;
        internal List<PendingAssignment>? Assignments;
        internal List<int>? UnwrappedOrder;
        internal object?[]? UnwrappedCompletedScalars;
        internal ulong SeenMask;

        internal PendingObject(FastReadPlan plan, object?[]? args)
        {
            Plan = plan;
            Args = args;
        }

        internal PendingObject(FastReadPlan plan, PendingUnion union)
        {
            Plan = plan;
            Union = union;
        }

        internal void Add(in PendingAssignment assignment) =>
            (Assignments ??= []).Add(assignment);
    }

    private static bool ReadPendingObject(FastReadPlan plan, ref FastXmlReader r, out PendingObject? pending)
    {
        pending = null;
        if (plan.UnionTable is not null)
            return ReadPendingUnion(plan, ref r, out pending);
        if (plan.PolymorphicTable is not null)
        {
            if (!TryResolvePolymorphicReadPlan(plan, ref r, out FastReadPlan? selected))
                return false;
            plan = selected!;
        }
        else if (r.DiscriminatorMode == FastDiscriminatorMode.XsiType && r.HasAttributes && !r.IsConsumedXsiTypeAtCurrentDepth && r.HasXsiTypeAttribute())
        {
            return false;
        }

        bool disallow = plan.EffectiveDisallow(in r);
        bool ignoreCase = r.PropertyNameCaseInsensitive;
        if (!plan.HasAttributes)
        {
            if (disallow && r.HasAttributes && r.HasDisallowedScalarAttribute())
                return false;
        }
        else if (r.HasAttributes && disallow && r.HasDisallowedPrefixedAttribute(allowXsiType: false))
        {
            return false;
        }

        object?[]? args = plan.IsParameterized ? (object?[])plan.ParamDefaults!.Clone() : null;
        var staged = new PendingObject(plan, args);
        ulong seenMask = 0;

        if (plan.HasAttributes && r.HasAttributes)
        {
            FastReadAttr[] attrs = plan.Attributes;
            int attrCursor = r.AttributeStart;
            int nextAttr = 0;
            while (r.TryReadNextUnqualifiedAttribute(ref attrCursor, out ReadOnlySpan<byte> attrName, out ReadOnlySpan<byte> rawVal))
            {
                int matchedAttr = MatchAttributeIndex(attrs, attrName, ignoreCase, ref nextAttr);
                if (matchedAttr < 0)
                {
                    if (disallow) return false;
                    continue;
                }
                FastReadAttr a = attrs[matchedAttr];
                ulong bit = 1UL << a.PropIndex;
                if ((seenMask & bit) != 0) return false;
                if (a.IsIgnoredWhenReading)
                {
                    seenMask |= bit;
                    continue;
                }
                string raw = r.DecodeAttributeValue(rawVal);
                if (r.StructuralError || !TryParseScalarText(a.Scalar, a.ActualType, raw, ref r, out object? parsed))
                    return false;
                if (a.ParamSlot >= 0)
                    args![a.ParamSlot] = parsed;
                else
                    staged.Add(PendingAssignment.Direct(a.Setter!, parsed));
                seenMask |= bit;
            }
            if (r.StructuralError) return false;
        }

        if (plan.TextProp is { } tp)
        {
            if (!TryReadTextPropValueBoxed(tp, ref r, out object? textVal))
                return false;
            if (tp.ParamSlot >= 0)
                args![tp.ParamSlot] = textVal;
            else
                staged.Add(PendingAssignment.Direct(tp.Setter!, textVal));
            seenMask |= 1UL << tp.PropIndex;
        }
        else if (!r.IsSelfClosing)
        {
            FastReadProp[] elems = plan.Elements;
            object?[]? unwrappedScalarBuilders = plan.UnwrappedSlotCount > 0 ? new object?[plan.UnwrappedSlotCount] : null;
            int nextElem = 0;
            while (true)
            {
                if (!r.NextTag(out ReadOnlySpan<byte> tagName))
                {
                    if (tagName.Length == 0 || r.StructuralError) return false;
                    break;
                }
                if (!r.TryResolveElementTag(tagName, out ReadOnlySpan<byte> localName, out string? elemNs)) return false;
                int matchedIndex = MatchElementIndex(elems, localName, elemNs, ignoreCase, ref nextElem);
                if (matchedIndex < 0)
                {
                    if (disallow || !r.TrySkipElement(tagName)) return false;
                    continue;
                }
                FastReadProp matched = elems[matchedIndex];
                ulong bit = 1UL << matched.PropIndex;
                if (matched.Kind == FastPropKind.IgnoredWhenReading)
                {
                    if (!matched.IsUnwrapped && (seenMask & bit) != 0) return false;
                    seenMask |= bit;
                    if (!r.TrySkipElement(tagName)) return false;
                    continue;
                }
                if (matched.Kind == FastPropKind.ChoiceCollection)
                {
                    bool firstTime = (seenMask & bit) == 0;
                    seenMask |= bit;
                    FastReadChoiceBranch branch = matched.ChoiceBranch!;
                    if (!TryReadPendingValueProp(branch.ValueProp, branch.IsNullable, ref r, out PendingValue stagedItem))
                        return false;
                    int slot = matched.UnwrappedSlot;
                    staged.Add(PendingAssignment.ChoiceCollectionItem(new PendingChoiceCollectionItemBox(slot, matched, in stagedItem)));
                    if (firstTime) (staged.UnwrappedOrder ??= []).Add(slot);
                    continue;
                }
                if (matched.IsUnwrapped)
                {
                    bool firstTime = (seenMask & bit) == 0;
                    seenMask |= bit;
                    int slot = matched.UnwrappedSlot;
                    if (matched.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList)
                    {
                        if (!TryReadUnwrappedItemWithShape(matched, ref unwrappedScalarBuilders![slot], ref r))
                            return false;
                    }
                    else
                    {
                        if (!TryReadUnwrappedNestedPendingValue(matched, ref r, out PendingObject? childItem))
                            return false;
                        staged.Add(PendingAssignment.UnwrappedNestedItem(matched, childItem, slot));
                    }
                    if (firstTime) (staged.UnwrappedOrder ??= []).Add(slot);
                    continue;
                }

                if ((seenMask & bit) != 0) return false;
                seenMask |= bit;

                if (!ReadPendingProperty(matched, staged, args, ref r))
                    return false;
            }

            if (unwrappedScalarBuilders is not null && staged.UnwrappedOrder is { } unwrappedOrder)
            {
                FastReadProp[] slotProps = plan.UnwrappedSlotProps;
                for (int u = 0; u < unwrappedOrder.Count; u++)
                {
                    int slot = unwrappedOrder[u];
                    if (unwrappedScalarBuilders[slot] is { } scalarBuilder)
                    {
                        (staged.UnwrappedCompletedScalars ??= new object?[plan.UnwrappedSlotCount])[slot] =
                            CompleteCollectionBuilder(slotProps[slot].CollectionShape!, scalarBuilder);
                    }
                }
            }
        }

        if (r.StructuralError || (seenMask & plan.RequiredMask) != plan.RequiredMask)
            return false;
        if (r.RespectRequiredConstructorParameters && (seenMask & plan.RequiredCtorParamMask) != plan.RequiredCtorParamMask)
            return false;

        staged.SeenMask = seenMask;
        pending = staged;
        return true;
    }

    private static bool ReadPendingProperty(FastReadProp p, PendingObject staged, object?[]? args, ref FastXmlReader r)
    {
        if (p.Kind == FastPropKind.ChoiceElement)
        {
            FastReadChoiceBranch branch = p.ChoiceBranch!;
            if (!TryReadPendingValueProp(branch.ValueProp, branch.IsNullable, ref r, out PendingValue stagedChoiceVal))
                return false;
            if (stagedChoiceVal.Kind == PendingValueKind.Direct && stagedChoiceVal.DirectValue is null &&
                r.RespectNullableAnnotations && !p.IsSetNullable)
            {
                return false;
            }
            staged.Add(PendingAssignment.ChoiceElement(new PendingChoiceElementBox(p, in stagedChoiceVal)));
            return true;
        }

        if (p.Kind == FastPropKind.LeafConverter)
        {
            if (r.HasAttributes && r.IsNilElement())
            {
                if (r.StructuralError || r.HasDisallowedRoutineElementAttributes())
                    return false;
                if (p.MemberType.IsValueType && !p.IsNullableValueType)
                    return false;
                if (r.RespectNullableAnnotations && !p.IsSetNullable)
                    return false;
                if (!r.TryConsumeNilElementBody())
                    return false;
                if (p.ParamSlot >= 0) args![p.ParamSlot] = null;
                else staged.Add(PendingAssignment.Direct(p.Setter!, null));
                return true;
            }
            if (r.StructuralError)
                return false;
            if (!r.TryCaptureCurrentElementSlice(out int sliceStart, out int sliceLength, out KeyValuePair<string, string>[]? ancestorNs, out int elemDepth))
                return false;
            staged.Add(PendingAssignment.LeafConverter(p, sliceStart, sliceLength, ancestorNs, elemDepth, p.ParamSlot));
            return true;
        }

        if (p.Kind != FastPropKind.NestedElement && r.HasDisallowedRoutineElementAttributes())
            return false;

        if (r.HasAttributes && r.IsNilElement())
        {
            if (r.StructuralError || r.HasDisallowedRoutineElementAttributes()) return false;
            if (!p.IsCollectionNullable && p.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList or FastPropKind.NestedArray or FastPropKind.NestedList or FastPropKind.ArrayItemRulesCollection)
                return false;
            if (p.Kind == FastPropKind.NestedElement && p.ChildPlan?.UnionTable is not null)
            {
                if (!TryStageNilForChildPlan(p.ChildPlan, p.MemberType, p.IsNullableValueType, out PendingObject? nilUnionPending))
                    return false;
                if (nilUnionPending is null && r.RespectNullableAnnotations && !p.IsSetNullable)
                    return false;
                if (!r.TryConsumeNilElementBody()) return false;
                if (nilUnionPending is not null)
                    staged.Add(PendingAssignment.Nested(p.Setter, nilUnionPending, p.ParamSlot));
                else if (p.ParamSlot >= 0) args![p.ParamSlot] = null;
                else staged.Add(PendingAssignment.Direct(p.Setter!, null));
                return true;
            }
            if (p.MemberType.IsValueType && !p.IsNullableValueType)
                return false;
            if (r.RespectNullableAnnotations && !p.IsSetNullable)
                return false;
            if (!r.TryConsumeNilElementBody()) return false;
            if (p.ParamSlot >= 0) args![p.ParamSlot] = null;
            else staged.Add(PendingAssignment.Direct(p.Setter!, null));
            return true;
        }
        if (r.StructuralError) return false;

        if (p.Kind == FastPropKind.ScalarElement)
        {
            if (!TryReadScalarElementBoxed(p.Scalar, p.ActualType, ref r, out object? val)) return false;
            if (p.ParamSlot >= 0) args![p.ParamSlot] = val;
            else staged.Add(PendingAssignment.Direct(p.Setter!, val));
            return true;
        }

        if (p.Kind == FastPropKind.NestedElement)
        {
            if (!ReadPendingObject(p.ChildPlan!, ref r, out PendingObject? child)) return false;
            staged.Add(PendingAssignment.Nested(p.Setter, child!, p.ParamSlot));
            return true;
        }

        if (p.Kind == FastPropKind.ArrayItemRulesCollection)
        {
            if (!TryReadPendingArrayItemLevel(p.ArrayItemLevel!, ref r, out PendingArrayItemCollection? pendingCol))
                return false;
            staged.Add(PendingAssignment.ArrayItemCollection(p.Setter, pendingCol!, p.ParamSlot));
            return true;
        }

        if (p.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList)
        {
            if (!TryReadScalarCollectionWithShape(p, ref r, out object? col)) return false;
            if (p.ParamSlot >= 0) args![p.ParamSlot] = col;
            else staged.Add(PendingAssignment.Direct(p.Setter!, col));
            return true;
        }

        if (p.Kind == FastPropKind.ScalarDictionary)
        {
            if (!TryReadDictionaryWithShape(p, ref r, out object? dict)) return false;
            if (p.ParamSlot >= 0) args![p.ParamSlot] = dict;
            else staged.Add(PendingAssignment.Direct(p.Setter!, dict));
            return true;
        }

        if (p.Kind is FastPropKind.NestedDictionary or FastPropKind.CollectionDictionary)
        {
            if (!TryReadPendingDictionary(p, ref r, out PendingDictionary? pendingDict)) return false;
            staged.Add(PendingAssignment.Dictionary(p.Setter, pendingDict!, p.ParamSlot));
            return true;
        }

        if (!TryReadNestedPendingCollection(p, ref r, out List<PendingObject?>? items)) return false;
        staged.Add(PendingAssignment.NestedCollection(p.Setter, p.CollectionShape!, items!, p.ParamSlot));
        return true;
    }

    private static bool TryReadUnwrappedNestedPendingValue(FastReadProp p, ref FastXmlReader r, out PendingObject? child)
    {
        child = null;
        if (r.HasAttributes && r.IsNilElement())
        {
            if (r.StructuralError || r.HasDisallowedRoutineElementAttributes())
                return false;
            if (p.ChildPlan?.UnionTable is not null)
                return TryStageNilForChildPlan(p.ChildPlan, p.ItemType, p.IsNullableValueType, out child) && r.TryConsumeNilElementBody();
            if (p.ItemType.IsValueType && !p.IsNullableValueType)
                return false;
            return r.TryConsumeNilElementBody();
        }
        return !r.StructuralError && ReadPendingObject(p.ChildPlan!, ref r, out child);
    }

    private static bool TryReadNestedPendingCollection(FastReadProp p, ref FastXmlReader r, out List<PendingObject?>? items)
    {
        items = [];
        if (r.IsSelfClosing) return true;
        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        FastReadPlan childPlan = p.ChildPlan!;
        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) { items = null; return false; }
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) { items = null; return false; }
            if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) { items = null; return false; }
                continue;
            }
            if (r.HasAttributes && r.IsNilElement())
            {
                if (r.StructuralError || r.HasDisallowedRoutineElementAttributes())
                {
                    items = null;
                    return false;
                }
                if (childPlan.UnionTable is not null)
                {
                    if (!TryStageNilForChildPlan(childPlan, p.ItemType, p.IsNullableValueType, out PendingObject? nilUnion) || !r.TryConsumeNilElementBody())
                    {
                        items = null;
                        return false;
                    }
                    items.Add(nilUnion);
                    continue;
                }
                if ((p.ItemType.IsValueType && !p.IsNullableValueType) || !r.TryConsumeNilElementBody())
                {
                    items = null;
                    return false;
                }
                items.Add(null);
                continue;
            }
            if (r.StructuralError || !ReadPendingObject(childPlan, ref r, out PendingObject? child))
            {
                items = null;
                return false;
            }
            items.Add(child);
        }
        return true;
    }

    private static object MaterializePendingObject(PendingObject pending, ReadOnlySpan<byte> utf8Xml, XmlSerializerOptions options)
    {
        if (pending.Union is { } pendingUnion)
            return MaterializePendingUnion(pending.Plan, pendingUnion, utf8Xml, options)!;

        FastReadPlan plan = pending.Plan;
        List<PendingAssignment>? assignments = pending.Assignments;
        object?[]? unwrappedBuilders = pending.UnwrappedOrder is not null ? new object?[plan.UnwrappedSlotCount] : null;
        List<object>?[]? choiceIdBuilders = (pending.UnwrappedOrder is not null && plan.HasChoiceIdentifierCollections)
            ? new List<object>?[plan.UnwrappedSlotCount]
            : null;

        if (plan.IsParameterized)
        {
            object?[] args = pending.Args!;
            List<(Action<object, object?> Setter, object? Value)>? unboundValues = null;
            if (assignments is not null)
            {
                for (int i = 0; i < assignments.Count; i++)
                {
                    PendingAssignment a = assignments[i];
                    if (a.Kind == PendingAssignmentKind.UnwrappedNestedItem)
                    {
                        object? item = a.Child is null ? null : MaterializePendingObject(a.Child, utf8Xml, options);
                        CollectionShape shape = a.Prop!.CollectionShape!;
                        object builder = unwrappedBuilders![a.ElemIndex] ??= shape.Create!();
                        AddToCollectionBuilder(shape, builder, item);
                        continue;
                    }
                    if (a.Kind == PendingAssignmentKind.ChoiceElement)
                    {
                        var box = (PendingChoiceElementBox)a.Value!;
                        FastReadProp bp = box.BranchProp;
                        object? choiceVal = MaterializePendingValue(in box.Value, utf8Xml, options);
                        if (choiceVal is null && options.RespectNullableAnnotations && !bp.IsSetNullable)
                            ThrowHelper.ThrowXmlProcessingException($"Member '{bp.Name}' does not allow a null input.");
                        if (bp.ParamSlot >= 0)
                            args[bp.ParamSlot] = choiceVal;
                        else
                            (unboundValues ??= []).Add((bp.Setter!, choiceVal));
                        continue;
                    }
                    if (a.Kind == PendingAssignmentKind.ChoiceCollectionItem)
                    {
                        var box = (PendingChoiceCollectionItemBox)a.Value!;
                        FastReadProp bp = box.BranchProp;
                        object? item = MaterializePendingValue(in box.Value, utf8Xml, options);
                        CollectionShape shape = bp.CollectionShape!;
                        object builder = unwrappedBuilders![box.Slot] ??= shape.Create!();
                        AddToCollectionBuilder(shape, builder, item);
                        continue;
                    }
                    object? val = MaterializePendingAssignmentValue(in a, utf8Xml, options);
                    if (a.ParamSlot >= 0)
                        args[a.ParamSlot] = val;
                    else
                        (unboundValues ??= []).Add((a.Setter!, val));
                }
            }

            if (pending.UnwrappedOrder is { } paramUnwrappedOrder)
            {
                FastReadProp[] slotProps = plan.UnwrappedSlotProps;
                for (int u = 0; u < paramUnwrappedOrder.Count; u++)
                {
                    int slot = paramUnwrappedOrder[u];
                    FastReadProp p = slotProps[slot];
                    object completed = unwrappedBuilders![slot] is { } nestedBuilder
                        ? CompleteCollectionBuilder(p.CollectionShape!, nestedBuilder)
                        : pending.UnwrappedCompletedScalars![slot]!;
                    if (p.ParamSlot >= 0)
                        args[p.ParamSlot] = completed;
                    else
                        (unboundValues ??= []).Add((p.Setter!, completed));
                }
            }

            if (options.ApplyDefaultValuesOnRead && plan.HasExplicitDefaultValues)
            {
                DefaultValueEntry[] defaults = plan.DefaultValues;
                for (int i = 0; i < defaults.Length; i++)
                {
                    ref readonly DefaultValueEntry d = ref defaults[i];
                    if (d.ParamSlot >= 0 && (pending.SeenMask & (1UL << d.PropIndex)) == 0)
                        args[d.ParamSlot] = d.DefaultValue;
                }
            }

            object created = plan.CreateObjectWithArgs!(args);
            if (created is null || !plan.Type.IsInstanceOfType(created))
                ThrowHelper.ThrowInvalidOperationException("Contract factory produced a null or different type.");

            if (unboundValues is not null)
            {
                for (int i = 0; i < unboundValues.Count; i++)
                {
                    var (setter, val) = unboundValues[i];
                    setter(created, val);
                }
            }

            if (options.ApplyDefaultValuesOnRead && plan.HasExplicitDefaultValues)
            {
                DefaultValueEntry[] defaults = plan.DefaultValues;
                for (int i = 0; i < defaults.Length; i++)
                {
                    ref readonly DefaultValueEntry d = ref defaults[i];
                    if (d.ParamSlot < 0 && (pending.SeenMask & (1UL << d.PropIndex)) == 0 && d.Setter is not null)
                        d.Setter(created, d.DefaultValue);
                }
            }
            return created;
        }

        object obj = plan.CreateObject!();
        if (obj is null || !plan.Type.IsInstanceOfType(obj))
            ThrowHelper.ThrowInvalidOperationException("Contract factory produced a null or different type.");

        if (assignments is not null)
        {
            for (int i = 0; i < assignments.Count; i++)
            {
                PendingAssignment a = assignments[i];
                if (a.Kind == PendingAssignmentKind.UnwrappedNestedItem)
                {
                    object? item = a.Child is null ? null : MaterializePendingObject(a.Child, utf8Xml, options);
                    CollectionShape shape = a.Prop!.CollectionShape!;
                    object builder = unwrappedBuilders![a.ElemIndex] ??= shape.Create!();
                    AddToCollectionBuilder(shape, builder, item);
                    continue;
                }
                if (a.Kind == PendingAssignmentKind.ChoiceElement)
                {
                    var box = (PendingChoiceElementBox)a.Value!;
                    FastReadProp bp = box.BranchProp;
                    object? val = MaterializePendingValue(in box.Value, utf8Xml, options);
                    if (val is null && options.RespectNullableAnnotations && !bp.IsSetNullable)
                        ThrowHelper.ThrowXmlProcessingException($"Member '{bp.Name}' does not allow a null input.");
                    bp.Setter!(obj, val);
                    if (bp.ChoiceBranch!.Identifier is { Set: not null } idInfo)
                        idInfo.Set(obj, bp.ChoiceBranch.IdentifierValue!);
                    continue;
                }
                if (a.Kind == PendingAssignmentKind.ChoiceCollectionItem)
                {
                    var box = (PendingChoiceCollectionItemBox)a.Value!;
                    FastReadProp bp = box.BranchProp;
                    object? item = MaterializePendingValue(in box.Value, utf8Xml, options);
                    CollectionShape shape = bp.CollectionShape!;
                    object builder = unwrappedBuilders![box.Slot] ??= shape.Create!();
                    AddToCollectionBuilder(shape, builder, item);
                    if (choiceIdBuilders is not null && bp.ChoiceBranch!.Identifier is not null)
                        (choiceIdBuilders[box.Slot] ??= []).Add(bp.ChoiceBranch.IdentifierValue!);
                    continue;
                }
                ApplyPendingAssignment(obj, in a, utf8Xml, options);
            }
        }

        if (pending.UnwrappedOrder is { } unwrappedOrder)
        {
            FastReadProp[] slotProps = plan.UnwrappedSlotProps;
            for (int u = 0; u < unwrappedOrder.Count; u++)
            {
                int slot = unwrappedOrder[u];
                FastReadProp p = slotProps[slot];
                object completed = unwrappedBuilders![slot] is { } nestedBuilder
                    ? CompleteCollectionBuilder(p.CollectionShape!, nestedBuilder)
                    : pending.UnwrappedCompletedScalars![slot]!;
                p.Setter!(obj, completed);
                if (choiceIdBuilders is not null &&
                    choiceIdBuilders[slot] is { } idList &&
                    p.ChoiceBranch?.Identifier is { Set: not null, CompleteCollection: not null } idInfo)
                {
                    idInfo.Set(obj, idInfo.CompleteCollection(idList));
                }
            }
        }

        if (options.ApplyDefaultValuesOnRead && plan.HasExplicitDefaultValues)
            ApplyDefaultsHelper(plan, obj, pending.SeenMask);

        return obj;
    }

    private static object? MaterializePendingAssignmentValue(in PendingAssignment a, ReadOnlySpan<byte> utf8Xml, XmlSerializerOptions options) => a.Kind switch
    {
        PendingAssignmentKind.Direct => a.Value,
        PendingAssignmentKind.NestedObject => MaterializePendingObject(a.Child!, utf8Xml, options),
        PendingAssignmentKind.NestedCollection => MaterializeNestedCollection(a.Shape!, a.ChildItems!, utf8Xml, options),
        PendingAssignmentKind.PendingDictionary => MaterializePendingDictionary(a.ChildDictionary!, utf8Xml, options),
        PendingAssignmentKind.PendingArrayItemCollection => MaterializePendingArrayItemCollection((PendingArrayItemCollection)a.Value!, utf8Xml, options),
        PendingAssignmentKind.LeafConverter => ExecuteLeafConverterRead(
            a.Prop!, utf8Xml, a.SliceStart, a.SliceLength, a.AncestorNamespaces, a.ElementDepth, options),
        _ => null,
    };

    private static void ApplyPendingAssignment(object target, in PendingAssignment a, ReadOnlySpan<byte> utf8Xml, XmlSerializerOptions options) =>
        a.Setter!(target, MaterializePendingAssignmentValue(in a, utf8Xml, options));

    private static object MaterializeNestedCollection(
        CollectionShape shape, List<PendingObject?> pendingItems, ReadOnlySpan<byte> utf8Xml, XmlSerializerOptions options)
    {
        object builder = shape.Create!();
        for (int i = 0; i < pendingItems.Count; i++)
        {
            PendingObject? itemPending = pendingItems[i];
            object? materialized = itemPending is null ? null : MaterializePendingObject(itemPending, utf8Xml, options);
            AddToCollectionBuilder(shape, builder, materialized);
        }
        return CompleteCollectionBuilder(shape, builder);
    }

    private static bool TryReadUnwrappedItemWithShape(FastReadProp p, ref object? builder, ref FastXmlReader r)
    {
        if (r.HasDisallowedRoutineElementAttributes())
            return false;
        object? item;
        if (r.HasAttributes && r.IsNilElement())
        {
            if (r.StructuralError || r.HasDisallowedRoutineElementAttributes()) return false;
            if (!p.IsNullableValueType && !ReflectionFastCommon.IsReferenceScalar(p.Scalar))
                return false;
            if (!r.TryConsumeNilElementBody()) return false;
            item = null;
        }
        else if (r.StructuralError || !TryReadScalarElementBoxed(p.Scalar, p.ActualType, ref r, out item))
        {
            return false;
        }

        CollectionShape shape = p.CollectionShape!;
        builder ??= shape.Create!();
        AddToCollectionBuilder(shape, builder, item);
        return true;
    }

    private static bool TryReadScalarCollectionWithShape(FastReadProp p, ref FastXmlReader r, out object? result)
    {
        result = null;
        CollectionShape shape = p.CollectionShape!;
        object builder = shape.Create!();
        if (r.IsSelfClosing)
        {
            result = CompleteCollectionBuilder(shape, builder);
            return true;
        }
        byte[] itemName = p.ItemNameUtf8;
        string itemNs = p.ItemNamespace;
        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError) return false;
                break;
            }
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) return false;
            if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) return false;
                continue;
            }
            if (r.HasDisallowedRoutineElementAttributes()) return false;
            if (r.HasAttributes && r.IsNilElement())
            {
                if (r.StructuralError || (!p.IsNullableValueType && !ReflectionFastCommon.IsReferenceScalar(p.Scalar)) || !r.TryConsumeNilElementBody())
                    return false;
                AddToCollectionBuilder(shape, builder, null);
                continue;
            }
            if (r.StructuralError || !TryReadScalarElementBoxed(p.Scalar, p.ActualType, ref r, out object? item)) return false;
            AddToCollectionBuilder(shape, builder, item);
        }
        result = CompleteCollectionBuilder(shape, builder);
        return true;
    }

    private static int MatchAttributeIndex(FastReadAttr[] attrs, ReadOnlySpan<byte> attrName, bool ignoreCase, ref int nextExpected)
    {
        if ((uint)nextExpected < (uint)attrs.Length && SpanEqualsTag(attrName, attrs[nextExpected].NameUtf8, ignoreCase))
            return nextExpected++;
        for (int i = 0; i < attrs.Length; i++)
        {
            if (SpanEqualsTag(attrName, attrs[i].NameUtf8, ignoreCase))
            {
                nextExpected = i + 1;
                return i;
            }
        }
        return -1;
    }

    private static int MatchElementIndex(FastReadProp[] elems, ReadOnlySpan<byte> tagName, string? currentNs, bool ignoreCase, ref int nextExpected)
    {
        if ((uint)nextExpected < (uint)elems.Length)
        {
            FastReadProp hint = elems[nextExpected];
            if (SpanEqualsTag(tagName, hint.NameUtf8, ignoreCase) && NamespaceEquals(currentNs, hint.NamespaceUri))
            {
                int hit = nextExpected;
                if (!hint.IsUnwrapped) nextExpected = hit + 1;
                return hit;
            }
        }
        for (int i = 0; i < elems.Length; i++)
        {
            FastReadProp p = elems[i];
            if (SpanEqualsTag(tagName, p.NameUtf8, ignoreCase) && NamespaceEquals(currentNs, p.NamespaceUri))
            {
                nextExpected = p.IsUnwrapped ? i : i + 1;
                return i;
            }
        }
        return -1;
    }

    private static bool TryReadUnwrappedItemInterpreted(FastReadProp p, ref object? builder, ref FastXmlReader r)
    {
        if (p.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList && r.HasDisallowedRoutineElementAttributes())
            return false;
        object? item;
        if (r.HasAttributes && r.IsNilElement())
        {
            if (r.StructuralError || r.HasDisallowedRoutineElementAttributes()) return false;
            if (p.ChildPlan?.UnionTable is not null)
            {
                if (!TryResolveNilForChildPlan(p.ChildPlan, p.ItemType, p.IsNullableValueType, out item) || !r.TryConsumeNilElementBody())
                    return false;
            }
            else
            {
                if (p.ItemType.IsValueType && !p.IsNullableValueType)
                    return false;
                if (!r.TryConsumeNilElementBody()) return false;
                item = null;
            }
        }
        else if (r.StructuralError)
        {
            return false;
        }
        else if (p.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList)
        {
            if (!TryReadScalarElementBoxed(p.Scalar, p.ActualType, ref r, out item)) return false;
        }
        else
        {
            if (!ReadObjectDispatch(p.ChildPlan!, ref r, out item)) return false;
        }

        CollectionShape shape = p.CollectionShape!;
        builder ??= shape.Create!();
        AddToCollectionBuilder(shape, builder, item);
        return true;
    }

    private static bool ReadPropertyInterpreted(FastReadProp p, object target, ref FastXmlReader r)
    {
        if (p.Kind == FastPropKind.ChoiceElement)
            return ReadChoiceElementInterpreted(p, target, ref r);
        if (p.Kind == FastPropKind.LeafConverter)
            return TryCaptureLeafConverterElem(p, target, ref r);

        if (p.Kind != FastPropKind.NestedElement && r.HasDisallowedRoutineElementAttributes())
            return false;
        if (r.HasAttributes && r.IsNilElement())
        {
            if (r.StructuralError || r.HasDisallowedRoutineElementAttributes()) return false;
            if (!p.IsCollectionNullable && p.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList or FastPropKind.NestedArray or FastPropKind.NestedList or FastPropKind.ArrayItemRulesCollection)
                return false;
            if (p.Kind == FastPropKind.NestedElement && p.ChildPlan?.UnionTable is not null)
            {
                if (!TryResolveNilForChildPlan(p.ChildPlan, p.MemberType, p.IsNullableValueType, out object? nilUnion))
                    return false;
                if (nilUnion is null && r.RespectNullableAnnotations && !p.IsSetNullable)
                    return false;
                if (!r.TryConsumeNilElementBody()) return false;
                p.Setter!(target, nilUnion);
                return true;
            }
            if (p.MemberType.IsValueType && !p.IsNullableValueType)
                return false;
            if (r.RespectNullableAnnotations && !p.IsSetNullable)
                return false;
            if (!r.TryConsumeNilElementBody()) return false;
            p.Setter!(target, null);
            return true;
        }
        if (r.StructuralError) return false;

        if (p.Kind == FastPropKind.ScalarElement)
        {
            if (!TryReadScalarElementBoxed(p.Scalar, p.ActualType, ref r, out object? val)) return false;
            p.Setter!(target, val);
            return true;
        }

        if (p.Kind == FastPropKind.NestedElement)
        {
            if (!ReadObjectDispatch(p.ChildPlan!, ref r, out object? child)) return false;
            p.Setter!(target, child);
            return true;
        }

        if (p.Kind == FastPropKind.ArrayItemRulesCollection)
        {
            if (!TryReadArrayItemLevelInterpreted(p.ArrayItemLevel!, ref r, out object? rulesCol)) return false;
            p.Setter!(target, rulesCol);
            return true;
        }

        if (p.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList)
        {
            if (!TryReadScalarCollectionWithShape(p, ref r, out object? col)) return false;
            p.Setter!(target, col);
            return true;
        }

        if (ReflectionFastCommon.IsDictionaryPropKind(p.Kind))
        {
            if (!TryReadDictionaryWithShape(p, ref r, out object? dict)) return false;
            p.Setter!(target, dict);
            return true;
        }

        // NestedArray / NestedList
        if (!TryReadNestedCollectionWithShape(p, ref r, out object? ncol)) return false;
        p.Setter!(target, ncol);
        return true;
    }

    private static bool TryReadNestedCollectionWithShape(FastReadProp p, ref FastXmlReader r, out object? result)
    {
        result = null;
        CollectionShape shape = p.CollectionShape!;
        object builder = shape.Create!();
        if (r.IsSelfClosing)
        {
            result = CompleteCollectionBuilder(shape, builder);
            return true;
        }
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
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) return false;
            if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) return false;
                continue;
            }
            if (r.HasAttributes && r.IsNilElement())
            {
                if (r.StructuralError || r.HasDisallowedRoutineElementAttributes()) return false;
                if (childPlan.UnionTable is not null)
                {
                    if (!TryResolveNilForChildPlan(childPlan, p.ItemType, p.IsNullableValueType, out object? nilUnion) || !r.TryConsumeNilElementBody())
                        return false;
                    AddToCollectionBuilder(shape, builder, nilUnion);
                    continue;
                }
                if ((p.ItemType.IsValueType && !p.IsNullableValueType) || !r.TryConsumeNilElementBody()) return false;
                AddToCollectionBuilder(shape, builder, null);
                continue;
            }
            if (r.StructuralError || !ReadObjectDispatch(childPlan, ref r, out object? item)) return false;
            AddToCollectionBuilder(shape, builder, item);
        }
        result = CompleteCollectionBuilder(shape, builder);
        return true;
    }

    // -------------------------------------------------------------------------
    // Interpreted Boxed Collection & Scalar Helpers
    // -------------------------------------------------------------------------

    private static bool TryReadScalarElementBoxed(FastScalarKind kind, Type actualType, ref FastXmlReader r, out object? value)
    {
        value = null;
        if (kind == FastScalarKind.String)
        {
            value = r.IsSelfClosing ? "" : r.ReadText();
            return !r.StructuralError;
        }
        if (kind == FastScalarKind.Uri)
        {
            string raw = r.IsSelfClosing ? "" : r.ReadText();
            if (r.StructuralError) return false;
            try
            {
                value = new Uri(raw, UriKind.RelativeOrAbsolute);
                return true;
            }
            catch (UriFormatException)
            {
                return false;
            }
        }
        if (kind == FastScalarKind.ByteArray)
        {
            if (r.IsSelfClosing)
            {
                value = Array.Empty<byte>();
                return !r.StructuralError;
            }
            if (r.TryReadBase64(out byte[] bytes))
            {
                value = bytes;
                return true;
            }
            return false;
        }
        if (kind == FastScalarKind.MemoryByte)
        {
            if (r.IsSelfClosing)
            {
                value = new Memory<byte>([]);
                return !r.StructuralError;
            }
            if (r.TryReadMemoryByte(out Memory<byte> mem))
            {
                value = mem;
                return true;
            }
            return false;
        }
        if (kind == FastScalarKind.ReadOnlyMemoryByte)
        {
            if (r.IsSelfClosing)
            {
                value = new ReadOnlyMemory<byte>([]);
                return !r.StructuralError;
            }
            if (r.TryReadReadOnlyMemoryByte(out ReadOnlyMemory<byte> rom))
            {
                value = rom;
                return true;
            }
            return false;
        }
        if (kind == FastScalarKind.XmlHexBinary)
        {
            if (r.TryReadHexBinary(out XmlHexBinary hex))
            {
                value = hex;
                return true;
            }
            return false;
        }
        if (kind == FastScalarKind.CultureInfo)
        {
            if (r.TryReadCultureInfo(out CultureInfo? ci))
            {
                value = ci;
                return true;
            }
            return false;
        }
        if (kind == FastScalarKind.ArraySegmentByte)
        {
            if (r.TryReadArraySegmentByte(out ArraySegment<byte> seg))
            {
                value = seg;
                return true;
            }
            return false;
        }
        if (kind == FastScalarKind.XmlQualifiedName)
        {
            if (r.TryReadQualifiedName(out XmlQualifiedName? qn))
            {
                value = qn;
                return true;
            }
            return false;
        }
        if (kind == FastScalarKind.XmlExpandedName)
        {
            if (r.TryReadExpandedName(out XmlExpandedName? en))
            {
                value = en;
                return true;
            }
            return false;
        }
        if (kind == FastScalarKind.ExtendedEnum)
            return r.TryReadExtendedEnumBoxed(actualType, out value);
        if (kind == FastScalarKind.DataContractEnum)
            return r.TryReadDataContractEnumBoxed(actualType, out value);
        if (r.IsSelfClosing) return false;
        switch (kind)
        {
            case FastScalarKind.Boolean: if (r.TryReadBoolean(out bool b)) { value = b; return true; } return false;
            case FastScalarKind.Byte: if (r.TryReadByte(out byte u8)) { value = u8; return true; } return false;
            case FastScalarKind.SByte: if (r.TryReadSByte(out sbyte i8)) { value = i8; return true; } return false;
            case FastScalarKind.Int16: if (r.TryReadInt16(out short i16)) { value = i16; return true; } return false;
            case FastScalarKind.UInt16: if (r.TryReadUInt16(out ushort u16)) { value = u16; return true; } return false;
            case FastScalarKind.Int32: if (r.TryReadInt32(out int i32)) { value = i32; return true; } return false;
            case FastScalarKind.UInt32: if (r.TryReadUInt32(out uint u32)) { value = u32; return true; } return false;
            case FastScalarKind.Int64: if (r.TryReadInt64(out long i64)) { value = i64; return true; } return false;
            case FastScalarKind.UInt64: if (r.TryReadUInt64(out ulong u64)) { value = u64; return true; } return false;
            case FastScalarKind.Double: if (r.TryReadDouble(out double d)) { value = d; return true; } return false;
            case FastScalarKind.Single: if (r.TryReadFloat(out float f)) { value = f; return true; } return false;
            case FastScalarKind.Decimal: if (r.TryReadDecimal(out decimal dec)) { value = dec; return true; } return false;
            case FastScalarKind.Guid: if (r.TryReadGuid(out Guid g)) { value = g; return true; } return false;
            case FastScalarKind.DateTime: if (r.TryReadDateTime(out DateTime dt)) { value = dt; return true; } return false;
            case FastScalarKind.DateTimeOffset: if (r.TryReadDateTimeOffset(out DateTimeOffset dto)) { value = dto; return true; } return false;
            case FastScalarKind.DataContractDateTimeOffset: if (DataContractFastHelper.TryReadDataContractDateTimeOffset(ref r, out DateTimeOffset dcDto)) { value = dcDto; return true; } return false;
            case FastScalarKind.TimeSpan: if (r.TryReadTimeSpan(out TimeSpan ts)) { value = ts; return true; } return false;
            case FastScalarKind.Char: if (r.TryReadChar(out char ch)) { value = ch; return true; } return false;
            case FastScalarKind.Half: if (r.TryReadHalf(out Half h)) { value = h; return true; } return false;
            case FastScalarKind.Int128: if (r.TryReadInt128(out Int128 i128)) { value = i128; return true; } return false;
            case FastScalarKind.UInt128: if (r.TryReadUInt128(out UInt128 u128)) { value = u128; return true; } return false;
            case FastScalarKind.DateOnly: if (r.TryReadDateOnly(out DateOnly dOnly)) { value = dOnly; return true; } return false;
            case FastScalarKind.TimeOnly: if (r.TryReadTimeOnly(out TimeOnly tOnly)) { value = tOnly; return true; } return false;
            case FastScalarKind.Version: if (r.TryReadVersion(out Version? ver)) { value = ver; return true; } return false;
            case FastScalarKind.BigInteger: if (r.TryReadBigInteger(out BigInteger bi)) { value = bi; return true; } return false;
            case FastScalarKind.Rune: if (r.TryReadRune(out Rune rn)) { value = rn; return true; } return false;
            case FastScalarKind.IPAddress: if (r.TryReadIPAddress(out IPAddress? ip)) { value = ip; return true; } return false;
            case FastScalarKind.IPNetwork: if (r.TryReadIPNetwork(out IPNetwork net)) { value = net; return true; } return false;
            case FastScalarKind.IPEndPoint: if (r.TryReadIPEndPoint(out IPEndPoint? ep)) { value = ep; return true; } return false;
            case FastScalarKind.TimeZoneInfo: if (r.TryReadTimeZoneInfo(out TimeZoneInfo? tz)) { value = tz; return true; } return false;
            case FastScalarKind.Complex: if (r.TryReadComplex(out Complex cx)) { value = cx; return true; } return false;
            case FastScalarKind.ExtendedNumeric: return r.TryReadExtendedNumericBoxed(actualType, out value);
            case FastScalarKind.Enum: return r.TryReadEnumBoxed(actualType, out value);
            default:
                string text = r.ReadText();
                if (r.StructuralError) return false;
                return TryParseScalarText(kind, actualType, text, ref r, out value);
        }
    }

    private static bool TryParseScalarText(FastScalarKind kind, Type actualType, string text, ref FastXmlReader r, out object? value)
    {
        value = null;
        switch (kind)
        {
            case FastScalarKind.String: value = text; return true;
            case FastScalarKind.Boolean: if (FastScalar.TryParseBoolean(text, out bool b)) { value = b; return true; } return false;
            case FastScalarKind.Byte: if (byte.TryParse(text, UnsignedStyle, NumberFormatInfo.InvariantInfo, out byte u8)) { value = u8; return true; } return false;
            case FastScalarKind.SByte: if (sbyte.TryParse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out sbyte i8)) { value = i8; return true; } return false;
            case FastScalarKind.Int16: if (short.TryParse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out short i16)) { value = i16; return true; } return false;
            case FastScalarKind.UInt16: if (ushort.TryParse(text, UnsignedStyle, NumberFormatInfo.InvariantInfo, out ushort u16)) { value = u16; return true; } return false;
            case FastScalarKind.Int32: if (int.TryParse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out int i32)) { value = i32; return true; } return false;
            case FastScalarKind.UInt32: if (uint.TryParse(text, UnsignedStyle, NumberFormatInfo.InvariantInfo, out uint u32)) { value = u32; return true; } return false;
            case FastScalarKind.Int64: if (long.TryParse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out long i64)) { value = i64; return true; } return false;
            case FastScalarKind.UInt64: if (ulong.TryParse(text, UnsignedStyle, NumberFormatInfo.InvariantInfo, out ulong u64)) { value = u64; return true; } return false;
            case FastScalarKind.Decimal: if (decimal.TryParse(text, DecimalStyle, NumberFormatInfo.InvariantInfo, out decimal dec)) { value = dec; return true; } return false;
            case FastScalarKind.Guid: if (Guid.TryParse(text, out Guid g)) { value = g; return true; } return false;
            case FastScalarKind.Single:
                try { value = Scalar.ParseSingle(text); return true; }
                catch { return false; }
            case FastScalarKind.Double:
                try { value = Scalar.ParseDouble(text); return true; }
                catch { return false; }
            case FastScalarKind.DateTime:
                try { value = ScalarCalendar.ParseDateTime(text); return true; }
                catch { return false; }
            case FastScalarKind.DateTimeOffset:
                try { value = ScalarCalendar.ParseDateTimeOffset(text); return true; }
                catch { return false; }
            case FastScalarKind.TimeSpan:
                try { value = ScalarDuration.Parse(text); return true; }
                catch { return false; }
            case FastScalarKind.ByteArray:
                try { value = Convert.FromBase64String(text); return true; }
                catch (FormatException) { return false; }
            case FastScalarKind.MemoryByte:
                try { value = new Memory<byte>(Convert.FromBase64String(text)); return true; }
                catch (FormatException) { return false; }
            case FastScalarKind.ReadOnlyMemoryByte:
                try { value = new ReadOnlyMemory<byte>(Convert.FromBase64String(text)); return true; }
                catch (FormatException) { return false; }
            case FastScalarKind.Char:
                if (ushort.TryParse(text, UnsignedStyle, NumberFormatInfo.InvariantInfo, out ushort chCode)) { value = (char)chCode; return true; }
                return false;
            case FastScalarKind.Half:
                if (FastXmlReader.TryParseHalfText(text, out Half hVal)) { value = hVal; return true; }
                return false;
            case FastScalarKind.Int128:
                if (Int128.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out Int128 i128)) { value = i128; return true; }
                return false;
            case FastScalarKind.UInt128:
                if (UInt128.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out UInt128 u128)) { value = u128; return true; }
                return false;
            case FastScalarKind.DateOnly:
                if (DateOnly.TryParseExact(text.AsSpan().Trim(" \t\r\n"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly dOnly)) { value = dOnly; return true; }
                return false;
            case FastScalarKind.TimeOnly:
                try { value = ScalarCalendar.ParseTimeOnly(text); return true; }
                catch { return false; }
            case FastScalarKind.XmlHexBinary:
                if (FastXmlReader.TryDecodeHexText(text, out byte[] hexBytes))
                {
                    value = new XmlHexBinary(hexBytes);
                    return true;
                }
                return false;
            case FastScalarKind.Uri:
                try { value = new Uri(text, UriKind.RelativeOrAbsolute); return true; }
                catch (UriFormatException) { return false; }
            case FastScalarKind.Version:
                if (Version.TryParse(text, out Version? ver)) { value = ver; return true; }
                return false;
            case FastScalarKind.BigInteger:
                if (FastScalar.TryParseBigInteger(text, out BigInteger bi)) { value = bi; return true; }
                return false;
            case FastScalarKind.Rune:
                if (FastScalar.TryParseRune(text, out Rune rn)) { value = rn; return true; }
                return false;
            case FastScalarKind.IPAddress:
                if (FastScalar.TryParseIPAddress(text, out IPAddress? ip)) { value = ip; return true; }
                return false;
            case FastScalarKind.IPNetwork:
                if (FastScalar.TryParseIPNetwork(text, out IPNetwork net)) { value = net; return true; }
                return false;
            case FastScalarKind.IPEndPoint:
                if (FastScalar.TryParseIPEndPoint(text, out IPEndPoint? ep)) { value = ep; return true; }
                return false;
            case FastScalarKind.TimeZoneInfo:
                if (FastScalar.TryParseTimeZoneInfo(text, out TimeZoneInfo? tz)) { value = tz; return true; }
                return false;
            case FastScalarKind.CultureInfo:
                if (FastScalar.TryParseCultureInfo(text, out CultureInfo? ci)) { value = ci; return true; }
                return false;
            case FastScalarKind.Complex:
                if (FastScalar.TryParseComplex(text, out Complex cx)) { value = cx; return true; }
                return false;
            case FastScalarKind.ArraySegmentByte:
                if (FastScalar.TryParseArraySegmentByte(text, out ArraySegment<byte> seg)) { value = seg; return true; }
                return false;
            case FastScalarKind.XmlQualifiedName:
                if (r.TryParseQualifiedNameInScope(text, out XmlQualifiedName? qn)) { value = qn; return true; }
                return false;
            case FastScalarKind.XmlExpandedName:
                if (r.TryParseExpandedNameInScope(text, out XmlExpandedName? en)) { value = en; return true; }
                return false;
            case FastScalarKind.Enum:
                return Scalar.TryParseEnumText(text, actualType, out value);
            case FastScalarKind.ExtendedEnum:
                return Scalar.TryParseAllEnumBoxedText(text, actualType, out value);
            case FastScalarKind.DataContractEnum:
                return DataContractFastEnum.TryParseBoxedText(text, actualType, out value);
            case FastScalarKind.ExtendedNumeric:
                return NumericCompat.TryParseBoxedSafe(text, actualType, out value) && value is not null;
            default:
                return false;
        }
    }
}
