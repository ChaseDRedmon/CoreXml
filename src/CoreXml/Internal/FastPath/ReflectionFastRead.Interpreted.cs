using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using CoreXml.Internal.Platform;

namespace CoreXml.Internal;

internal static partial class ReflectionFastRead
{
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
        if (plan.IsParameterized)
            return ReadParameterizedObjectInterpreted(plan, ref r, out result);

        bool disallow = plan.EffectiveDisallow(in r);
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
                int matchedAttr = MatchAttributeIndex(attrs, attrName, ref nextAttr);
                if (matchedAttr < 0)
                {
                    if (disallow) return false;
                    continue;
                }
                FastReadAttr a = attrs[matchedAttr];
                ulong bit = 1UL << a.PropIndex;
                if ((seenMask & bit) != 0) return false;
                string raw = r.DecodeAttributeValue(rawVal);
                if (r.StructuralError) return false;
                if (!TryParseScalarText(a.Scalar, a.ActualType, raw, out object? parsed)) return false;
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
            object?[]? unwrappedBuilders = plan.HasUnwrappedCollections ? new object?[elems.Length] : null;
            int nextElem = 0;
            while (true)
            {
                if (!r.NextTag(out ReadOnlySpan<byte> tagName))
                {
                    if (tagName.Length == 0 || r.StructuralError) return false;
                    break;
                }
                if (!r.TryResolveElementTag(tagName, out ReadOnlySpan<byte> localName, out string? elemNs)) return false;
                int matchedIndex = MatchElementIndex(elems, localName, elemNs, ref nextElem);
                if (matchedIndex < 0)
                {
                    if (disallow || !r.TrySkipElement(tagName)) return false;
                    continue;
                }
                FastReadProp matched = elems[matchedIndex];
                ulong bit = 1UL << matched.PropIndex;
                if (matched.IsUnwrapped)
                {
                    seenMask |= bit;
                    if (!TryReadUnwrappedItemInterpreted(matched, ref unwrappedBuilders![matchedIndex], ref r)) return false;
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
                for (int i = 0; i < unwrappedBuilders.Length; i++)
                {
                    if (unwrappedBuilders[i] is { } builder)
                    {
                        FinalizeUnwrappedBuilder(elems[i], obj, builder);
                    }
                }
            }
        }

        if ((seenMask & plan.RequiredMask) != plan.RequiredMask) return false;
        result = obj;
        return true;
    }

    private static bool ReadParameterizedObjectInterpreted(FastReadPlan plan, ref FastXmlReader r, out object? result)
    {
        result = null;
        bool disallow = plan.EffectiveDisallow(in r);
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
                int matchedAttr = MatchAttributeIndex(attrs, attrName, ref nextAttr);
                if (matchedAttr < 0)
                {
                    if (disallow) return false;
                    continue;
                }
                FastReadAttr a = attrs[matchedAttr];
                ulong bit = 1UL << a.PropIndex;
                if ((seenMask & bit) != 0) return false;
                string raw = r.DecodeAttributeValue(rawVal);
                if (r.StructuralError || !TryParseScalarText(a.Scalar, a.ActualType, raw, out object? parsed))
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
            int nextElem = 0;
            while (true)
            {
                if (!r.NextTag(out ReadOnlySpan<byte> tagName))
                {
                    if (tagName.Length == 0 || r.StructuralError) return false;
                    break;
                }
                if (!r.TryResolveElementTag(tagName, out ReadOnlySpan<byte> localName, out string? elemNs)) return false;
                int matchedIndex = MatchElementIndex(elems, localName, elemNs, ref nextElem);
                if (matchedIndex < 0)
                {
                    if (disallow || !r.TrySkipElement(tagName)) return false;
                    continue;
                }
                FastReadProp matched = elems[matchedIndex];
                ulong bit = 1UL << matched.PropIndex;
                if ((seenMask & bit) != 0) return false;
                seenMask |= bit;

                if (r.HasDisallowedRoutineElementAttributes()) return false;

                object? val;
                if (r.HasAttributes && r.IsNilElement())
                {
                    if (r.StructuralError) return false;
                    if (!ReflectionFastCommon.IsReferenceScalar(matched.Scalar) && !matched.IsNullableValueType)
                        return false;
                    if (!r.TryConsumeNilElementBody()) return false;
                    val = null;
                }
                else
                {
                    if (r.StructuralError || !TryReadScalarElementBoxed(matched.Scalar, matched.ActualType, ref r, out val))
                        return false;
                }

                if (matched.ParamSlot >= 0)
                    args[matched.ParamSlot] = val;
                else
                    (unboundAssignments ??= []).Add((matched.Setter!, val));
            }
        }

        if (r.StructuralError || (seenMask & plan.RequiredMask) != plan.RequiredMask)
            return false;

        object created = plan.CreateObjectWithArgs!(args);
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

    private static int MatchAttributeIndex(FastReadAttr[] attrs, ReadOnlySpan<byte> attrName, ref int nextExpected)
    {
        if ((uint)nextExpected < (uint)attrs.Length && attrName.SequenceEqual(attrs[nextExpected].NameUtf8))
            return nextExpected++;
        for (int i = 0; i < attrs.Length; i++)
        {
            if (attrName.SequenceEqual(attrs[i].NameUtf8))
            {
                nextExpected = i + 1;
                return i;
            }
        }
        return -1;
    }

    private static int MatchElementIndex(FastReadProp[] elems, ReadOnlySpan<byte> tagName, string? currentNs, ref int nextExpected)
    {
        if ((uint)nextExpected < (uint)elems.Length)
        {
            FastReadProp hint = elems[nextExpected];
            if (tagName.SequenceEqual(hint.NameUtf8) && NamespaceEquals(currentNs, hint.NamespaceUri))
            {
                int hit = nextExpected;
                if (!hint.IsUnwrapped) nextExpected = hit + 1;
                return hit;
            }
        }
        for (int i = 0; i < elems.Length; i++)
        {
            FastReadProp p = elems[i];
            if (tagName.SequenceEqual(p.NameUtf8) && NamespaceEquals(currentNs, p.NamespaceUri))
            {
                nextExpected = p.IsUnwrapped ? i : i + 1;
                return i;
            }
        }
        return -1;
    }

    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Reflection fast-read is already annotated with RequiresDynamicCode at entry points.")]
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection fast-read is already annotated with RequiresUnreferencedCode at entry points.")]
    private static bool TryReadUnwrappedItemInterpreted(FastReadProp p, ref object? builder, ref FastXmlReader r)
    {
        if (p.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList && r.HasDisallowedRoutineElementAttributes())
            return false;
        object? item;
        if (r.HasAttributes && r.IsNilElement())
        {
            if (r.StructuralError || r.HasDisallowedRoutineElementAttributes()) return false;
            if (p.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList &&
                !p.IsNullableValueType && !ReflectionFastCommon.IsReferenceScalar(p.Scalar))
                return false;
            if (!r.TryConsumeNilElementBody()) return false;
            item = null;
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

        if (p.Kind is FastPropKind.ScalarArray or FastPropKind.NestedArray)
        {
            var list = (List<object?>?)(builder) ?? (List<object?>)(builder = new List<object?>());
            list.Add(item);
        }
        else
        {
            var list = (IList?)(builder) ?? (IList)(builder = Activator.CreateInstance(typeof(List<>).MakeGenericType(p.ItemType))!);
            list.Add(item);
        }
        return true;
    }

    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Reflection fast-read is already annotated with RequiresDynamicCode at entry points.")]
    private static void FinalizeUnwrappedBuilder(FastReadProp p, object target, object builder)
    {
        if (p.Kind is FastPropKind.ScalarArray or FastPropKind.NestedArray)
        {
            var items = (List<object?>)builder;
            Array arr = Array.CreateInstance(p.ItemType, items.Count);
            for (int i = 0; i < items.Count; i++) arr.SetValue(items[i], i);
            p.Setter!(target, arr);
        }
        else
        {
            p.Setter!(target, ConvertListBuilderBoxed(p.CollectionKind, p.ItemType, builder));
        }
    }

    private static bool ReadPropertyInterpreted(FastReadProp p, object target, ref FastXmlReader r)
    {
        if (p.Kind != FastPropKind.NestedElement && r.HasDisallowedRoutineElementAttributes())
            return false;
        if (r.HasAttributes && r.IsNilElement())
        {
            if (r.StructuralError || r.HasDisallowedRoutineElementAttributes()) return false;
            if (p.Kind == FastPropKind.ScalarElement && !ReflectionFastCommon.IsReferenceScalar(p.Scalar) && !p.IsNullableValueType)
                return false;
            if (p.CollectionKind == FastCollectionKind.ImmutableArray)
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

        if (p.Kind == FastPropKind.ScalarArray)
        {
            if (!TryReadScalarArrayBoxed(p, ref r, out object? arr)) return false;
            p.Setter!(target, arr);
            return true;
        }

        if (p.Kind == FastPropKind.ScalarList)
        {
            if (!TryReadScalarListBoxed(p, ref r, out object? list)) return false;
            p.Setter!(target, ConvertListBuilderBoxed(p.CollectionKind, p.ItemType, list!));
            return true;
        }

        if (p.Kind == FastPropKind.NestedArray)
        {
            if (!TryReadNestedArrayBoxed(p, ref r, out object? arr)) return false;
            p.Setter!(target, arr);
            return true;
        }

        // NestedList
        if (!TryReadNestedListBoxed(p, ref r, out object? nlist)) return false;
        p.Setter!(target, ConvertListBuilderBoxed(p.CollectionKind, p.ItemType, nlist!));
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
                value = new Memory<byte>(Array.Empty<byte>());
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
                value = new ReadOnlyMemory<byte>(Array.Empty<byte>());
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
            case FastScalarKind.ExtendedNumeric: return r.TryReadExtendedNumericBoxed(actualType, out value);
            case FastScalarKind.Enum: return r.TryReadEnumBoxed(actualType, out value);
            default:
                string text = r.ReadText();
                if (r.StructuralError) return false;
                return TryParseScalarText(kind, actualType, text, out value);
        }
    }

    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Array.CreateInstance on reflection path is already annotated with RequiresDynamicCode at entry points.")]
    private static bool TryReadScalarArrayBoxed(FastReadProp p, ref FastXmlReader r, out object? result)
    {
        if (p.Scalar == FastScalarKind.String)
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
                items.Add(null);
                continue;
            }
            if (r.StructuralError || !TryReadScalarElementBoxed(p.Scalar, p.ActualType, ref r, out object? item)) return false;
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
                list.Add(null);
                continue;
            }
            if (r.StructuralError || !TryReadScalarElementBoxed(p.Scalar, p.ActualType, ref r, out object? item)) return false;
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
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) return false;
            if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) return false;
                continue;
            }
            if (r.HasAttributes && r.IsNilElement())
            {
                if (r.StructuralError || r.HasDisallowedRoutineElementAttributes() || !r.TryConsumeNilElementBody()) return false;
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
            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs)) return false;
            if (!localName.SequenceEqual(itemName) || !NamespaceEquals(elemNs, itemNs))
            {
                if (!r.TrySkipCollectionUnknownElement(tag)) return false;
                continue;
            }
            if (r.HasAttributes && r.IsNilElement())
            {
                if (r.StructuralError || r.HasDisallowedRoutineElementAttributes() || !r.TryConsumeNilElementBody()) return false;
                list.Add(null);
                continue;
            }
            if (r.StructuralError || !ReadObjectDispatch(childPlan, ref r, out object? item)) return false;
            list.Add(item);
        }
        result = list;
        return true;
    }

    private static bool TryParseScalarText(FastScalarKind kind, Type actualType, string text, out object? value)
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
