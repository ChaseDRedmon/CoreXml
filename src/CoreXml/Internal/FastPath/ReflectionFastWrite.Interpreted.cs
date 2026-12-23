using System.Collections;
using System.Runtime.CompilerServices;
using CoreXml.Serialization;

namespace CoreXml.Internal;

internal static partial class ReflectionFastWrite
{
    private static void WriteRoot(FastWritePlan plan, object value, XmlSerializerOptions options, ref FastUtf8Buffer sb)
    {
        bool ignoreNull = options.IgnoreNullValues || options.DefaultIgnoreCondition != XmlIgnoreCondition.Never;
        bool ignoreDefault = options.DefaultIgnoreCondition == XmlIgnoreCondition.WhenWritingDefault;
        bool indented = options.WriteIndented;

        if (plan.TextProp is not null)
        {
            sb.WriteBytes(plan.RootOpenPrefix);
            if (plan.RootHoistedNsPrefix.Length != 0) sb.WriteBytes(plan.RootHoistedNsPrefix);
            if (plan.HasAttributes) WriteAttributes(plan, value, ref sb, ignoreDefault);
            if (plan.RootNsSuffix.Length != 0) sb.WriteBytes(plan.RootNsSuffix);
            if (WriteTextPropOrSelfClose(plan.TextProp, value, ref sb, ignoreNull, ignoreDefault))
                sb.WriteBytes(plan.RootCloseTag);
            return;
        }

        if (plan.HasAttributes)
        {
            sb.WriteBytes(plan.RootOpenPrefix);
            if (plan.RootHoistedNsPrefix.Length != 0) sb.WriteBytes(plan.RootHoistedNsPrefix);
            WriteAttributes(plan, value, ref sb, ignoreDefault);
            if (plan.RootNsSuffix.Length != 0) sb.WriteBytes(plan.RootNsSuffix);
            int tagEnd = sb.Length;
            sb.WriteByte((byte)'>');
            WriteBodyDispatch(plan, value, ref sb, plan.BodyDefaultNamespace, depth: 0, options, indented, ignoreNull, ignoreDefault);
            if (sb.Length > tagEnd + 1) sb.WriteBytes(plan.RootCloseTag);
            else { sb.Length = tagEnd; sb.Write(" />"u8); }
            return;
        }

        sb.WriteBytes(plan.RootOpenTag);
        int bodyStart = sb.Length;
        WriteBodyDispatch(plan, value, ref sb, plan.BodyDefaultNamespace, depth: 0, options, indented, ignoreNull, ignoreDefault);
        if (sb.Length > bodyStart) sb.WriteBytes(plan.RootCloseTag);
        else { sb.Length = bodyStart - 1; sb.Write(" />"u8); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteBodyDispatch(FastWritePlan plan, object value, ref FastUtf8Buffer sb, string parentNs,
        int depth, XmlSerializerOptions? options, bool indented, bool ignoreNull, bool ignoreDefault)
    {
        if (!indented && string.Equals(parentNs, plan.BodyDefaultNamespace, StringComparison.Ordinal))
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
            XmlThrowHelper.ThrowPolymorphismNotSupported();

        bool wrote = false;
        FastWriteProp[] elems = plan.Elements;
        for (int i = 0; i < elems.Length; i++)
        {
            FastWriteProp p = elems[i];
            object? member = p.Getter(value);
            if (member is null)
            {
                if (p.IsUnwrapped) continue;
                // Legacy IgnoreNullValues omits null before non-nullable value checks (XmlSerializer.cs:1370),
                // whereas DefaultIgnoreCondition (WhenWritingNull/WhenWritingDefault) does not skip null for
                // non-nullable value types and must throw InvalidOperationException (XmlSerializer.cs:1504-1505).
                if (options is not null && options.IgnoreNullValues) continue;
                if (p.MemberType.IsValueType && !p.IsNullableValueType)
                    ThrowHelper.ThrowNullCannotRepresentInvalidOp(p.MemberType);
                if (ignoreNull) continue;
                if (indented) AppendLayout(ref sb, options, depth + 1);
                sb.WriteBytes(p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal) ? p.NilTag : p.NilWithNsTag);
                wrote = true;
                continue;
            }

            if (p.Kind == FastPropKind.ScalarElement)
            {
                if (p.AutoProp is null && !p.ActualType.IsInstanceOfType(member))
                {
                    ThrowHelper.ThrowValueNotAssignable(p.MemberType);
                }
                if (ignoreDefault && !p.IsNullableValueType && IsDefaultScalar(p.Scalar, member)) continue;
                if (indented) AppendLayout(ref sb, options, depth + 1);
                bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
                if (p.Scalar == FastScalarKind.String)
                {
                    string str = (string)member;
                    if (str.Length == 0)
                    {
                        sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
                    }
                    else
                    {
                        WriteOpenTag(ref sb, p, sameNs);
                        FastXmlEscape.WriteValidatedText(ref sb, str);
                        sb.WriteBytes(p.CloseTag);
                    }
                }
                else if (p.Scalar == FastScalarKind.ByteArray)
                {
                    byte[] bytes = (byte[])member;
                    if (bytes.Length == 0)
                    {
                        sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
                    }
                    else
                    {
                        WriteOpenTag(ref sb, p, sameNs);
                        sb.WriteBase64(bytes);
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

            if (p.Kind == FastPropKind.NestedElement)
            {
                FastWritePlan child = p.ChildPlan!;
                if (p.AutoProp is null && !child.Type.IsInstanceOfType(member))
                    ThrowHelper.ThrowValueNotAssignable(p.MemberType, nameof(value));
                if (member.GetType() != child.Type)
                    XmlThrowHelper.ThrowPolymorphismNotSupported();
                if (indented) AppendLayout(ref sb, options, depth + 1);
                bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
                string childDefaultNs = p.HasPrefix ? parentNs : p.NamespaceUri;
                sb.WriteBytes(p.OpenPrefix);
                if (child.HasAttributes) WriteAttributes(child, member, ref sb, ignoreDefault);
                if (!sameNs) sb.WriteBytes(p.NsDecl);
                if (child.TextProp is not null)
                {
                    if (WriteTextPropOrSelfClose(child.TextProp, member, ref sb, ignoreNull, ignoreDefault))
                        sb.WriteBytes(p.CloseTag);
                    wrote = true;
                    continue;
                }
                int tagEnd = sb.Length;
                sb.WriteByte((byte)'>');
                WriteBodyDispatch(child, member, ref sb, childDefaultNs, depth + 1, options, indented, ignoreNull, ignoreDefault);
                if (sb.Length > tagEnd + 1) sb.WriteBytes(p.CloseTag);
                else { sb.Length = tagEnd; sb.Write(" />"u8); }
                wrote = true;
                continue;
            }

            // Collections: ScalarArray, ScalarList, NestedArray, NestedList
            if (p.AutoProp is null && !p.MemberType.IsInstanceOfType(member))
                ThrowHelper.ThrowValueNotAssignable(p.MemberType, nameof(value));
            if (WriteCollectionProperty(p, member, ref sb, parentNs, depth, options, indented, ignoreNull, ignoreDefault))
                wrote = true;
        }

        if (indented && wrote) AppendLayout(ref sb, options, depth);
    }

    private static bool WriteCollectionProperty(FastWriteProp p, object collectionObj, ref FastUtf8Buffer sb, string parentNs,
        int depth, XmlSerializerOptions? options, bool indented, bool ignoreNull, bool ignoreDefault)
    {
        bool sameNs = p.HasPrefix || string.Equals(p.NamespaceUri, parentNs, StringComparison.Ordinal);
        string containerDefaultNs = p.IsUnwrapped ? parentNs : (p.HasPrefix ? parentNs : p.NamespaceUri);
        bool itemSameNs = p.IsUnwrapped ? sameNs : (p.ItemHasPrefix || string.Equals(p.ItemNamespace, containerDefaultNs, StringComparison.Ordinal));
        string itemDefaultNs = p.ItemHasPrefix ? containerDefaultNs : p.ItemNamespace;

        if (p.Kind is FastPropKind.ScalarArray or FastPropKind.NestedArray)
        {
            var arr = (Array)collectionObj;
            int count = arr.Length;
            if (count == 0)
            {
                if (p.IsUnwrapped) return false;
                if (indented) AppendLayout(ref sb, options, depth + 1);
                sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
                return true;
            }
            if (!p.IsUnwrapped)
            {
                if (indented) AppendLayout(ref sb, options, depth + 1);
                WriteOpenTag(ref sb, p, sameNs);
            }
            int itemDepth = p.IsUnwrapped ? depth + 1 : depth + 2;
            if (p.Kind == FastPropKind.ScalarArray)
            {
                for (int i = 0; i < count; i++)
                {
                    if (indented) AppendLayout(ref sb, options, itemDepth);
                    WriteScalarItem(p, arr.GetValue(i), itemSameNs, ref sb);
                }
            }
            else
            {
                FastWritePlan child = p.ChildPlan!;
                for (int i = 0; i < count; i++)
                {
                    if (indented) AppendLayout(ref sb, options, itemDepth);
                    WriteNestedItem(p, child, arr.GetValue(i), itemSameNs, itemDefaultNs, itemDepth, options, indented, ignoreNull, ignoreDefault, ref sb);
                }
            }
            if (!p.IsUnwrapped)
            {
                if (indented) AppendLayout(ref sb, options, depth + 1);
                sb.WriteBytes(p.CloseTag);
            }
            return true;
        }

        // ScalarList or NestedList
        if (p.IsDerivedList(collectionObj))
        {
            Type itemType = p.MemberType.GetGenericArguments()[0];
            bool any = false;
            foreach (object? item in (IEnumerable)collectionObj)
            {
                ValidateListItem(itemType, item);
                if (!any && !p.IsUnwrapped)
                {
                    if (indented) AppendLayout(ref sb, options, depth + 1);
                    WriteOpenTag(ref sb, p, sameNs);
                }
                any = true;
                int itemDepth = p.IsUnwrapped ? depth + 1 : depth + 2;
                if (indented) AppendLayout(ref sb, options, itemDepth);
                if (p.Kind == FastPropKind.ScalarList)
                    WriteScalarItem(p, item, itemSameNs, ref sb);
                else
                    WriteNestedItem(p, p.ChildPlan!, item, itemSameNs, itemDefaultNs, itemDepth, options, indented, ignoreNull, ignoreDefault, ref sb);
            }
            if (p.IsUnwrapped) return any;
            if (indented) AppendLayout(ref sb, options, depth + 1);
            sb.WriteBytes(any ? p.CloseTag : sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return true;
        }
        var list = (IList)collectionObj;
        int listCount = list.Count;
        if (listCount == 0)
        {
            if (p.IsUnwrapped) return false;
            if (indented) AppendLayout(ref sb, options, depth + 1);
            sb.WriteBytes(sameNs ? p.EmptyTag : p.EmptyWithNsTag);
            return true;
        }
        if (!p.IsUnwrapped)
        {
            if (indented) AppendLayout(ref sb, options, depth + 1);
            WriteOpenTag(ref sb, p, sameNs);
        }
        int listItemDepth = p.IsUnwrapped ? depth + 1 : depth + 2;
        if (p.Kind == FastPropKind.ScalarList)
        {
            for (int i = 0; i < listCount; i++)
            {
                if (indented) AppendLayout(ref sb, options, listItemDepth);
                WriteScalarItem(p, list[i], itemSameNs, ref sb);
            }
        }
        else
        {
            FastWritePlan child = p.ChildPlan!;
            for (int i = 0; i < listCount; i++)
            {
                if (indented) AppendLayout(ref sb, options, listItemDepth);
                WriteNestedItem(p, child, list[i], itemSameNs, itemDefaultNs, listItemDepth, options, indented, ignoreNull, ignoreDefault, ref sb);
            }
        }
        if (!p.IsUnwrapped)
        {
            if (indented) AppendLayout(ref sb, options, depth + 1);
            sb.WriteBytes(p.CloseTag);
        }
        return true;
    }

    private static void WriteScalarItem(FastWriteProp p, object? item, bool itemSameNs, ref FastUtf8Buffer sb)
    {
        if (item is null)
        {
            sb.WriteBytes(itemSameNs ? p.ItemNilTag : p.ItemNilWithNsTag);
            return;
        }
        if (p.Scalar == FastScalarKind.String)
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
            FastXmlEscape.WriteValidatedText(ref sb, s);
            sb.WriteBytes(p.ItemCloseTag);
            return;
        }
        if (p.Scalar == FastScalarKind.ByteArray)
        {
            byte[] b = (byte[])item;
            if (b.Length == 0)
            {
                if (itemSameNs) sb.WriteBytes(p.ItemEmptyTag);
                else { sb.WriteBytes(p.ItemOpenPrefix); sb.WriteBytes(p.ItemNsDecl); sb.Write(" />"u8); }
                return;
            }
            if (itemSameNs) sb.WriteBytes(p.ItemOpenTag);
            else { sb.WriteBytes(p.ItemOpenPrefix); sb.WriteBytes(p.ItemNsDecl); sb.WriteByte((byte)'>'); }
            sb.WriteBase64(b);
            sb.WriteBytes(p.ItemCloseTag);
            return;
        }
        if (itemSameNs) sb.WriteBytes(p.ItemOpenTag);
        else { sb.WriteBytes(p.ItemOpenPrefix); sb.WriteBytes(p.ItemNsDecl); sb.WriteByte((byte)'>'); }
        WriteScalarValue(p.Scalar, item, ref sb);
        sb.WriteBytes(p.ItemCloseTag);
    }

    private static void WriteNestedItem(FastWriteProp p, FastWritePlan child, object? item, bool itemSameNs, string itemDefaultNs,
        int depth, XmlSerializerOptions? options, bool indented, bool ignoreNull, bool ignoreDefault, ref FastUtf8Buffer sb)
    {
        if (item is null)
        {
            sb.WriteBytes(itemSameNs ? p.ItemNilTag : p.ItemNilWithNsTag);
            return;
        }
        if (item.GetType() != child.Type)
            XmlThrowHelper.ThrowPolymorphismNotSupported();
        sb.WriteBytes(p.ItemOpenPrefix);
        if (child.HasAttributes) WriteAttributes(child, item, ref sb, ignoreDefault);
        if (!itemSameNs) sb.WriteBytes(p.ItemNsDecl);
        if (child.TextProp is not null)
        {
            if (WriteTextPropOrSelfClose(child.TextProp, item, ref sb, ignoreNull, ignoreDefault))
                sb.WriteBytes(p.ItemCloseTag);
            return;
        }
        int tagEnd = sb.Length;
        sb.WriteByte((byte)'>');
        WriteBodyDispatch(child, item, ref sb, itemDefaultNs, depth, options, indented, ignoreNull, ignoreDefault);
        if (sb.Length > tagEnd + 1) sb.WriteBytes(p.ItemCloseTag);
        else { sb.Length = tagEnd; sb.Write(" />"u8); }
    }

    private static bool WriteTextPropOrSelfClose(FastWriteAttr tp, object instance, ref FastUtf8Buffer sb, bool ignoreNull, bool ignoreDefault)
    {
        _ = ignoreNull;
        _ = ignoreDefault;
        object? val = tp.Getter(instance);
        if (val is null)
        {
            if (tp.IsNullableValueType)
            {
                sb.Write(" />"u8);
                return false;
            }
            XmlThrowHelper.ThrowNullTextMember(tp.Name);
        }
        if (tp.AutoProp is null && !tp.ActualType.IsInstanceOfType(val))
        {
            ThrowHelper.ThrowValueNotAssignable(tp.PropertyType);
        }
        sb.WriteByte((byte)'>');
        if (tp.Scalar == FastScalarKind.String)
        {
            string s = (string)val;
            if (s.Length > 0)
            {
                FastXmlEscape.WriteValidatedText(ref sb, s);
            }
        }
        else if (tp.Scalar == FastScalarKind.ByteArray)
        {
            byte[] b = (byte[])val;
            if (b.Length > 0) sb.WriteBase64(b);
        }
        else
        {
            WriteScalarValue(tp.Scalar, val, ref sb);
        }
        return true;
    }

    private static void WriteAttributes(FastWritePlan plan, object value, ref FastUtf8Buffer sb, bool ignoreDefault)
    {
        FastWriteAttr[] attrs = plan.Attributes;
        for (int i = 0; i < attrs.Length; i++)
        {
            FastWriteAttr a = attrs[i];
            if (a.WriteDirect is { } direct)
            {
                direct(value, a.Prefix, ref sb, ignoreDefault);
                continue;
            }
            object? val = a.GetAttributeValue(value, ignoreDefault);
            if (val is null) continue;
            sb.WriteBytes(a.Prefix);
            if (a.Scalar == FastScalarKind.String)
            {
                string s = (string)val;
                FastXmlEscape.WriteValidatedAttribute(ref sb, s);
            }
            else
            {
                WriteScalarValue(a.Scalar, val, ref sb);
            }
            sb.WriteByte((byte)'"');
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteOpenTag(ref FastUtf8Buffer sb, FastWriteProp p, bool sameNs) =>
        sb.WriteBytes(sameNs ? p.OpenTag : p.OpenWithNsTag);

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

    private static bool IsDefaultScalar(FastScalarKind kind, object value) => kind switch
    {
        FastScalarKind.Boolean => !(bool)value,
        FastScalarKind.Byte => (byte)value == 0,
        FastScalarKind.SByte => (sbyte)value == 0,
        FastScalarKind.Int16 => (short)value == 0,
        FastScalarKind.UInt16 => (ushort)value == 0,
        FastScalarKind.Int32 => (int)value == 0,
        FastScalarKind.UInt32 => (uint)value == 0,
        FastScalarKind.Int64 => (long)value == 0,
        FastScalarKind.UInt64 => (ulong)value == 0,
        FastScalarKind.Single => (float)value == 0f,
        FastScalarKind.Double => (double)value == 0d,
        FastScalarKind.Decimal => (decimal)value == 0m,
        FastScalarKind.Guid => (Guid)value == Guid.Empty,
        FastScalarKind.DateTime => (DateTime)value == default,
        FastScalarKind.DateTimeOffset => (DateTimeOffset)value == default,
        FastScalarKind.TimeSpan => (TimeSpan)value == TimeSpan.Zero,
        FastScalarKind.Enum => Scalar.IsDefault(value, value.GetType()),
        _ => false
    };

    private static void WriteScalarValue(FastScalarKind kind, object value, ref FastUtf8Buffer sb)
    {
        switch (kind)
        {
            case FastScalarKind.String:
                FastXmlEscape.WriteValidatedText(ref sb, (string)value);
                break;
            case FastScalarKind.Boolean: sb.Write((bool)value ? "true"u8 : "false"u8); break;
            case FastScalarKind.Byte: sb.WriteFormat((byte)value); break;
            case FastScalarKind.SByte: sb.WriteFormat((sbyte)value); break;
            case FastScalarKind.Int16: sb.WriteFormat((short)value); break;
            case FastScalarKind.UInt16: sb.WriteFormat((ushort)value); break;
            case FastScalarKind.Int32: sb.WriteFormat((int)value); break;
            case FastScalarKind.UInt32: sb.WriteFormat((uint)value); break;
            case FastScalarKind.Int64: sb.WriteFormat((long)value); break;
            case FastScalarKind.UInt64: sb.WriteFormat((ulong)value); break;
            case FastScalarKind.Single: sb.WriteFormat((float)value); break;
            case FastScalarKind.Double: sb.WriteFormat((double)value); break;
            case FastScalarKind.Decimal: sb.WriteFormat((decimal)value); break;
            case FastScalarKind.Guid: sb.WriteFormat((Guid)value); break;
            case FastScalarKind.DateTime: sb.WriteFormat((DateTime)value); break;
            case FastScalarKind.DateTimeOffset: sb.WriteFormat((DateTimeOffset)value); break;
            case FastScalarKind.TimeSpan: sb.WriteFormat((TimeSpan)value); break;
            case FastScalarKind.ByteArray: sb.WriteBase64((byte[])value); break;
            case FastScalarKind.Enum: Scalar.WriteFastEnumBoxedUtf8(ref sb, value.GetType(), value); break;
        }
    }
}
