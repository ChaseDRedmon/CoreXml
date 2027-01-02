using System.Buffers.Text;
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CoreXml.Internal.Writer;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Internal;

internal static partial class ReflectionFastWrite
{
    private static readonly MethodInfo s_cwWriteStringAttr = typeof(CoreXmlFastHelper).GetMethod(nameof(CoreXmlFastHelper.WriteStringAttribute))!;
    private static readonly MethodInfo s_cwWriteStringElem = typeof(CoreXmlFastHelper).GetMethod(nameof(CoreXmlFastHelper.WriteStringElement))!;
    private static readonly MethodInfo s_cwWriteBase64Elem = typeof(CoreXmlFastHelper).GetMethod(nameof(CoreXmlFastHelper.WriteBase64Element))!;
    private static readonly MethodInfo s_cwWriteInt32Elem = typeof(CoreXmlFastHelper).GetMethod(nameof(CoreXmlFastHelper.WriteInt32Element))!;
    private static readonly MethodInfo s_cwWriteInt64Elem = typeof(CoreXmlFastHelper).GetMethod(nameof(CoreXmlFastHelper.WriteInt64Element))!;
    private static readonly MethodInfo s_cwWriteBoolElem = typeof(CoreXmlFastHelper).GetMethod(nameof(CoreXmlFastHelper.WriteBooleanElement))!;
    private static readonly MethodInfo s_cwWriteDecElem = typeof(CoreXmlFastHelper).GetMethod(nameof(CoreXmlFastHelper.WriteDecimalElement))!;
    private static readonly MethodInfo s_cwWriteNestedElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedElementToCoreWriterHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_cwWriteNestedListElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedListToCoreWriterHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_cwWriteNestedArrayElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNestedArrayToCoreWriterHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_cwWriteStringListElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteStringListToCoreWriterHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_cwWriteStringArrayElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteStringArrayToCoreWriterHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_cwWriteByteArrayListElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteByteArrayListToCoreWriterHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_cwWriteByteArrayArrayElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteByteArrayArrayToCoreWriterHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_cwWriteScalarListElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteScalarListToCoreWriterHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_cwWriteScalarArrayElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteScalarArrayToCoreWriterHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_cwWriteNullableScalarListElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNullableScalarListToCoreWriterHelper), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_cwWriteNullableScalarArrayElem = typeof(ReflectionFastWrite).GetMethod(nameof(WriteNullableScalarArrayToCoreWriterHelper), BindingFlags.NonPublic | BindingFlags.Static)!;

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static bool TrySerializeToCoreWriter(CoreXmlWriter writer, object? value, Type type, XmlSerializerOptions options, XmlTypeInfo? rootInfo)
    {
        if (writer.XopResolver is not null || options.XopResolver is not null || options.HasNamespacePrefixes)
            return false;
        if (rootInfo is null && options.TypeInfoResolver is XmlSerializerContext ctx &&
            ReferenceEquals(options, ctx.Options) && ctx.TrySerialize(type, value, writer))
            return true;
        if (value is null)
        {
            if (Nullable.GetUnderlyingType(type) is { } underlying &&
                ReflectionFastCommon.IsSupportedStructTypeCached(underlying) &&
                TryGetEligibleStructPlan(underlying, type, options, rootInfo, out FastWritePlan? nilPlan))
            {
                CoreXmlFastHelper.WriteNilElement(writer, nilPlan!.RootName, nilPlan.RootNamespace);
                return true;
            }
            return false;
        }
        if (!TryGetEligiblePlan(value, type, options, rootInfo, out FastWritePlan? plan))
            return false;

        bool ignoreNull = options.IgnoreNullValues || options.DefaultIgnoreCondition != XmlIgnoreCondition.Never;
        bool ignoreDefault = options.DefaultIgnoreCondition == XmlIgnoreCondition.WhenWritingDefault;
        List<object>? activeCycles = null;
        WriteObjectToCoreWriter(plan!, plan!.RootName, plan.RootNamespace, value!, writer, depth: 0, options, ignoreNull, ignoreDefault, options.IgnoreNullValues, ref activeCycles);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteObjectToCoreWriter(
        FastWritePlan plan, string elemName, string elemNs, object value,
        CoreXmlWriter writer, int depth, XmlSerializerOptions? options, bool ignoreNull, bool ignoreDefault, bool legacyIgnoreNull,
        ref List<object>? activeCycles)
    {
        if (plan.PolymorphicTable is not null)
        {
            WritePolymorphicToCoreWriter(plan, elemName, elemNs, value, writer, depth, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles);
            return;
        }
        if (plan.UnionTable is not null)
        {
            WriteUnionToCoreWriter(plan, elemName, elemNs, value, writer, depth, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles);
            return;
        }
        if (options is not null && depth >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
        if (value.GetType() != plan.Type)
            XmlThrowHelper.ThrowPolymorphismNotSupported();

        bool trackCycle = plan.IsCyclicGraph && !plan.Type.IsValueType && plan.HasNonScalarMembers;
        if (trackCycle)
        {
            if (activeCycles is not null)
            {
                for (int i = 0; i < activeCycles.Count; i++)
                {
                    if (ReferenceEquals(activeCycles[i], value))
                        ThrowHelper.ThrowXmlProcessingException("A reference cycle was detected.");
                }
            }
            (activeCycles ??= []).Add(value);
        }

        try
        {
            writer.WriteStartElement(elemName, elemNs);

            bool indented = options is { WriteIndented: true };
            bool canUseCompiled = !indented && !plan.IsCyclicGraph && !plan.HasPolymorphismInGraph && !plan.HasUnionInGraph && !plan.HasChoiceOrArrayItemRules &&
                (options is null || (!options.RespectNullableAnnotations && options.XmlEdition == Xml10Edition.Fifth)) &&
                !plan.HasDefaultValues && !plan.HasLeafConverters &&
                (!legacyIgnoreNull || plan.AllAutoProperties);
            if (canUseCompiled)
            {
                CompiledCoreBodyWriter? compiled = plan.CompiledCoreWriter;
                if (compiled is not null)
                {
                    compiled(plan, value, writer, ignoreNull, ignoreDefault);
                    writer.WriteEndElement();
                    return;
                }

                if (Volatile.Read(ref plan.CoreWriterCompilationState) != CompilationCompleted &&
                    RuntimeFeature.IsDynamicCodeSupported &&
                    Interlocked.Increment(ref plan.CoreWriterHitCount) >= 2)
                {
                    compiled = TryEnsureCompiledCoreWriter(plan);
                    if (compiled is not null)
                    {
                        compiled(plan, value, writer, ignoreNull, ignoreDefault);
                        writer.WriteEndElement();
                        return;
                    }
                }
            }

            bool wroteChild = WriteBodyToCoreWriterInterpreted(plan, value, writer, depth, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles);
            if (indented && wroteChild)
                XmlSerializer.WriteLayoutForSlot(writer, depth, options!);
            writer.WriteEndElement();
        }
        finally
        {
            if (trackCycle)
                activeCycles!.RemoveAt(activeCycles.Count - 1);
        }
    }

    private static bool WriteBodyToCoreWriterInterpreted(
        FastWritePlan plan, object value, CoreXmlWriter writer, int depth, XmlSerializerOptions? options, bool ignoreNull, bool ignoreDefault, bool legacyIgnoreNull,
        ref List<object>? activeCycles)
    {
        bool respectNullable = options is not null && options.RespectNullableAnnotations;
        int syntheticQNamePrefixIndex = 0;
        if (plan.HasAttributes)
        {
            FastWriteAttr[] attrs = plan.Attributes;
            for (int i = 0; i < attrs.Length; i++)
            {
                FastWriteAttr a = attrs[i];
                object? val = a.GetAttributeValue(value, ignoreDefault, respectNullable);
                if (val is null) continue;
                if (a.Scalar == FastScalarKind.String)
                {
                    CoreXmlFastHelper.WriteStringAttribute(writer, a.Name, (string)val);
                }
                else if (a.Scalar == FastScalarKind.DataContractEnum)
                {
                    CoreXmlFastHelper.WriteStringAttribute(writer, a.Name, FormatDataContractEnumToString(a.ActualType, val));
                }
                else if (ReflectionFastCommon.IsQualifiedNameScalar(a.Scalar))
                {
                    WriteQualifiedNameAttributeToCoreWriter(writer, a.Name, val, options, ref syntheticQNamePrefixIndex);
                }
                else
                {
                    CoreXmlFastHelper.WriteFormattedAttribute(writer, a.Name, val, a.ActualType);
                }
            }
        }

        if (plan.TextProp is { } tp)
        {
            object? val = tp.Getter(value);
            if (tp.IgnoreMode == FastMemberIgnoreMode.AlwaysOmit) return false;
            if (val is null)
            {
                if (respectNullable && !tp.IsGetNullable)
                    ThrowHelper.ThrowXmlProcessingException($"Member '{tp.Name}' does not allow a null getter result.");
                if (tp.IsNullableValueType && !tp.IsRequired) return false;
                XmlThrowHelper.ThrowNullTextMember(tp.Name);
            }
            if (!tp.IsPureDirect && !tp.ActualType.IsInstanceOfType(val))
            {
                ThrowHelper.ThrowValueNotAssignable(tp.PropertyType);
            }
            if (tp.Scalar == FastScalarKind.String)
            {
                CoreXmlFastHelper.WriteTextString(writer, (string)val);
            }
            else if (tp.Scalar == FastScalarKind.ByteArray)
            {
                CoreXmlFastHelper.WriteTextBase64(writer, (byte[])val);
            }
            else if (tp.Scalar is FastScalarKind.MemoryByte or FastScalarKind.ReadOnlyMemoryByte)
            {
                ReadOnlyMemory<byte> rom = tp.Scalar == FastScalarKind.MemoryByte
                    ? (Memory<byte>)val
                    : (ReadOnlyMemory<byte>)val;
                if (rom.IsEmpty)
                {
                    if (tp.IsNullableValueType)
                        ThrowHelper.ThrowXmlProcessingException($"Empty nullable text '{tp.Name}' would read as null; use an element member.");
                    CoreXmlFastHelper.WriteTextString(writer, string.Empty);
                }
                else
                {
                    XmlSerializer.WriteBase64Memory(writer, rom);
                }
            }
            else if (tp.Scalar == FastScalarKind.ArraySegmentByte)
            {
                ArraySegment<byte> seg = (ArraySegment<byte>)val;
                if (seg.Count == 0)
                {
                    if (tp.IsNullableValueType)
                        ThrowHelper.ThrowXmlProcessingException($"Empty nullable text '{tp.Name}' would read as null; use an element member.");
                    CoreXmlFastHelper.WriteTextString(writer, string.Empty);
                }
                else
                {
                    writer.WriteBase64(seg.Array!, seg.Offset, seg.Count);
                }
            }
            else if (ReflectionFastCommon.IsQualifiedNameScalar(tp.Scalar))
            {
                WriteQualifiedNameTextToCoreWriter(writer, val, options, ref syntheticQNamePrefixIndex);
            }
            else if (tp.Scalar == FastScalarKind.DataContractEnum)
            {
                string dcText = FormatDataContractEnumToString(tp.ActualType, val);
                if (dcText.Length == 0 && tp.IsNullableValueType)
                    ThrowHelper.ThrowXmlProcessingException($"Empty nullable text '{tp.Name}' would read as null; use an element member.");
                CoreXmlFastHelper.WriteTextString(writer, dcText);
            }
            else
            {
                string text = Scalar.Format(val, tp.ActualType);
                if (text.Length == 0 && tp.IsNullableValueType)
                    ThrowHelper.ThrowXmlProcessingException($"Empty nullable text '{tp.Name}' would read as null; use an element member.");
                CoreXmlFastHelper.WriteTextString(writer, text);
            }
            return false;
        }

        bool wroteChild = false;
        FastWriteProp[] elems = plan.Elements;
        for (int i = 0; i < elems.Length; i++)
        {
            FastWriteProp p = elems[i];
            object? member = p.Getter(value);
            if (WriteSingleElementToCoreWriter(p, value, member, writer, depth, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles))
                wroteChild = true;
        }
        return wroteChild;
    }

    private static bool WriteSingleElementToCoreWriter(
        FastWriteProp p, object owner, object? member, CoreXmlWriter writer, int depth,
        XmlSerializerOptions? options, bool ignoreNull, bool ignoreDefault, bool legacyIgnoreNull,
        ref List<object>? activeCycles)
    {
        if (p.Kind is FastPropKind.ChoiceElement or FastPropKind.ChoiceCollection)
            return WriteChoicePropertyToCoreWriter(p, owner, member, writer, depth, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles);
        if (p.IgnoreMode == FastMemberIgnoreMode.AlwaysOmit) return false;
        bool indented = options is { WriteIndented: true };
        if (member is null)
        {
            switch (p.EvaluateNullAction(options, ignoreNull, ignoreDefault))
            {
                case NullWriteAction.Omit:
                    return false;
                case NullWriteAction.ThrowNullable:
                    ThrowHelper.ThrowXmlProcessingException($"Member '{p.Name}' does not allow a null getter result.");
                    return false;
                case NullWriteAction.ThrowValueNull:
                    ThrowHelper.ThrowNullCannotRepresentInvalidOp(p.MemberType);
                    return false;
                default:
                    if (options is not null && depth + 1 >= options.MaxDepth)
                        ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                    if (indented) XmlSerializer.WriteLayoutForSlot(writer, depth + 1, options!);
                    CoreXmlFastHelper.WriteNilElement(writer, p.Name, p.NamespaceUri);
                    return true;
            }
        }

        if (p.Kind == FastPropKind.LeafConverter)
        {
            if (p.ShouldOmitNonNull(member, ignoreDefault)) return false;
            XmlSerializerOptions convOptions = options ?? XmlSerializer.DefaultOptions;
            if (depth + 1 >= convOptions.MaxDepth)
                ThrowHelper.ThrowXmlProcessingException(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {convOptions.MaxDepth}."));
            if (!p.ActualType.IsInstanceOfType(member))
                ThrowHelper.ThrowValueNotAssignable(p.MemberType, "value");
            if (indented) XmlSerializer.WriteLayoutForSlot(writer, depth + 1, options!);
            if (p.LeafConverter is Nodes.XmlElementNodeConverter && member is Nodes.XmlElementNode snapshot)
            {
                FastConverterBridge.WriteCoreElementNode(writer, snapshot, p.Name, p.NamespaceUri, depth + 1, convOptions);
            }
            else
            {
                writer.WriteStartElement(p.Name, p.NamespaceUri);
                XmlSerializer.WriteWithConverterContext(p.LeafConverter!, writer, member, convOptions, depth + 1);
                writer.WriteEndElement();
            }
            return true;
        }

        if (p.Kind == FastPropKind.ScalarElement)
        {
            if (!p.IsPureDirect && !p.ActualType.IsInstanceOfType(member))
            {
                ThrowHelper.ThrowValueNotAssignable(p.MemberType);
            }
            if (p.ShouldOmitNonNull(member, ignoreDefault)) return false;
            if (options is not null && depth + 1 >= options.MaxDepth)
                ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
            if (indented) XmlSerializer.WriteLayoutForSlot(writer, depth + 1, options!);
            WriteScalarElementToCoreWriter(writer, p.Name, p.NamespaceUri, p.Scalar, p.ActualType, member, options);
            return true;
        }

        if (p.Kind == FastPropKind.NestedElement)
        {
            if ((p.HasDefaultValue || p.DefaultValueTest is not null) && p.ShouldOmitNonNull(member, ignoreDefault)) return false;
            FastWritePlan child = p.ChildPlan!;
            if (!p.IsPureDirect && !child.Type.IsInstanceOfType(member))
                ThrowHelper.ThrowValueNotAssignable(p.MemberType, "value");
            if (indented) XmlSerializer.WriteLayoutForSlot(writer, depth + 1, options!);
            WriteObjectToCoreWriter(child, p.Name, p.NamespaceUri, member, writer, depth + 1, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles);
            return true;
        }

        if (p.HasDefaultValue && p.ShouldOmitNonNull(member, ignoreDefault)) return false;
        if (!p.IsPureDirect && !p.MemberType.IsInstanceOfType(member))
            ThrowHelper.ThrowValueNotAssignable(p.MemberType, "value");
        if (p.Kind == FastPropKind.ArrayItemRulesCollection)
        {
            WriteArrayItemRulesCollectionToCoreWriter(p, member, writer, depth, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles);
            return true;
        }
        if (ReflectionFastCommon.IsDictionaryPropKind(p.Kind))
        {
            WriteDictionaryToCoreWriter(p, member, writer, depth, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles);
            return true;
        }
        return WriteCollectionToCoreWriter(p, member, writer, depth, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles);
    }

    private static string FormatDataContractEnumToString(Type enumType, object value)
    {
        StackBuffer128<byte> initStorage = default;
        Span<byte> init = initStorage.AsSpan();
        var sb = new FastUtf8Buffer(init, zeroInitialBufferOnDispose: true);
        try
        {
            DataContractFastEnum.WriteBoxedUtf8(ref sb, enumType, value);
            return sb.ToUtf16String();
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static void EnsureQualifiedNamePrefixBoundForCoreWriter(
        CoreXmlWriter writer,
        string ns,
        ref int syntheticPrefixIndex,
        XmlSerializerNamespaces? optionsNs)
    {
        if (ns.Length == 0) return;
        if (writer.LookupPrefix(ns) is not null) return;
        var coreUtf8 = writer as CoreUtf8XmlWriter;
        while (true)
        {
            syntheticPrefixIndex = checked(syntheticPrefixIndex + 1);
            string candidate = "q" + syntheticPrefixIndex.ToString(CultureInfo.InvariantCulture);
            if (coreUtf8 is not null)
            {
                if (coreUtf8.TryLookupActiveNamespace(candidate, out _))
                    continue;
            }
            else if (optionsNs is not null && optionsNs.TryGetNamespace(candidate, out _))
            {
                continue;
            }
            writer.WriteAttributeString("xmlns", candidate, ReflectionFastCommon.XmlnsNamespace, ns);
            return;
        }
    }

    private static void WriteQualifiedNameAttributeToCoreWriter(
        CoreXmlWriter writer, string attrLocalName, object value, XmlSerializerOptions? options, ref int syntheticPrefixIndex)
    {
        UnpackQualifiedName(value, out string localName, out string ns, out bool isEmpty);
        if (isEmpty)
        {
            writer.WriteAttributeString(null, attrLocalName, string.Empty, string.Empty);
            return;
        }
        FastUtf8Buffer.ValidateQualifiedNameForWrite(localName, ns, options?.XmlEdition ?? Xml10Edition.Fifth);
        EnsureQualifiedNamePrefixBoundForCoreWriter(writer, ns, ref syntheticPrefixIndex, options?.FrozenNamespaces);
        writer.WriteStartAttribute(null, attrLocalName, string.Empty);
        writer.WriteQualifiedName(localName, ns);
        writer.WriteEndAttribute();
    }

    private static void WriteQualifiedNameTextToCoreWriter(
        CoreXmlWriter writer, object value, XmlSerializerOptions? options, ref int syntheticPrefixIndex)
    {
        UnpackQualifiedName(value, out string localName, out string ns, out bool isEmpty);
        if (isEmpty)
        {
            writer.WriteString(string.Empty);
            return;
        }
        FastUtf8Buffer.ValidateQualifiedNameForWrite(localName, ns, options?.XmlEdition ?? Xml10Edition.Fifth);
        EnsureQualifiedNamePrefixBoundForCoreWriter(writer, ns, ref syntheticPrefixIndex, options?.FrozenNamespaces);
        writer.WriteQualifiedName(localName, ns);
    }

    private static void WriteScalarElementToCoreWriter(
        CoreXmlWriter writer, string name, string ns, FastScalarKind kind, Type actualType, object value, XmlSerializerOptions? options)
    {
        switch (kind)
        {
            case FastScalarKind.String:
                CoreXmlFastHelper.WriteStringElement(writer, name, ns, (string)value, ignoreNull: false);
                break;
            case FastScalarKind.ByteArray:
                CoreXmlFastHelper.WriteBase64Element(writer, name, ns, (byte[])value, ignoreNull: false);
                break;
            case FastScalarKind.MemoryByte:
            {
                Memory<byte> mem = (Memory<byte>)value;
                writer.WriteStartElement(name, ns);
                XmlSerializer.WriteBase64Memory(writer, mem);
                writer.WriteEndElement();
                break;
            }
            case FastScalarKind.ReadOnlyMemoryByte:
            {
                ReadOnlyMemory<byte> rom = (ReadOnlyMemory<byte>)value;
                writer.WriteStartElement(name, ns);
                XmlSerializer.WriteBase64Memory(writer, rom);
                writer.WriteEndElement();
                break;
            }
            case FastScalarKind.ArraySegmentByte:
            {
                ArraySegment<byte> seg = (ArraySegment<byte>)value;
                writer.WriteStartElement(name, ns);
                if (seg.Count > 0)
                    writer.WriteBase64(seg.Array!, seg.Offset, seg.Count);
                writer.WriteEndElement();
                break;
            }
            case FastScalarKind.XmlQualifiedName:
            case FastScalarKind.XmlExpandedName:
            {
                writer.WriteStartElement(name, ns);
                UnpackQualifiedName(value, out string localName, out string qns, out bool isEmpty);
                if (!isEmpty)
                {
                    FastUtf8Buffer.ValidateQualifiedNameForWrite(localName, qns, options?.XmlEdition ?? Xml10Edition.Fifth);
                    int synIdx = 0;
                    EnsureQualifiedNamePrefixBoundForCoreWriter(writer, qns, ref synIdx, options?.FrozenNamespaces);
                    writer.WriteQualifiedName(localName, qns);
                }
                writer.WriteEndElement();
                break;
            }
            case FastScalarKind.DataContractEnum:
            {
                string dcText = FormatDataContractEnumToString(actualType, value);
                writer.WriteStartElement(name, ns);
                if (dcText.Length > 0)
                    writer.WriteString(dcText);
                writer.WriteEndElement();
                break;
            }
            case FastScalarKind.DataContractDateTimeOffset:
            {
                writer.WriteStartElement(name, ns);
                DataContractDateTimeOffsetConverter.WriteCoreDateTimeOffset(writer, (DateTimeOffset)value);
                writer.WriteEndElement();
                break;
            }
            case FastScalarKind.Int32:
                CoreXmlFastHelper.WriteInt32Element(writer, name, ns, (int)value);
                break;
            case FastScalarKind.Int64:
                CoreXmlFastHelper.WriteInt64Element(writer, name, ns, (long)value);
                break;
            case FastScalarKind.Boolean:
                CoreXmlFastHelper.WriteBooleanElement(writer, name, ns, (bool)value);
                break;
            case FastScalarKind.Decimal:
                CoreXmlFastHelper.WriteDecimalElement(writer, name, ns, (decimal)value);
                break;
            default:
            {
                string formatted = Scalar.Format(value, actualType);
                writer.WriteStartElement(name, ns);
                if (formatted.Length > 0)
                    writer.WriteString(formatted);
                writer.WriteEndElement();
                break;
            }
        }
    }

    private static bool WriteCollectionToCoreWriter(
        FastWriteProp p, object collectionObj, CoreXmlWriter writer, int depth, XmlSerializerOptions? options, bool ignoreNull, bool ignoreDefault, bool legacyIgnoreNull,
        ref List<object>? activeCycles)
    {
        if (!p.IsUnwrapped && options is not null && depth + 1 >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
        bool indented = options is { WriteIndented: true };
        int itemDepth = p.IsUnwrapped ? depth + 1 : depth + 2;
        if (p.Kind is FastPropKind.ScalarArray or FastPropKind.NestedArray)
        {
            var arr = (Array)collectionObj;
            int count = arr.Length;
            if (count == 0)
            {
                if (!p.IsUnwrapped)
                {
                    if (indented) XmlSerializer.WriteLayoutForSlot(writer, depth + 1, options!);
                    writer.WriteStartElement(p.Name, p.NamespaceUri);
                    writer.WriteEndElement();
                    return true;
                }
                return false;
            }
            if (!p.IsUnwrapped)
            {
                if (indented) XmlSerializer.WriteLayoutForSlot(writer, depth + 1, options!);
                writer.WriteStartElement(p.Name, p.NamespaceUri);
            }

            if (p.Kind == FastPropKind.ScalarArray)
            {
                Type itemActual = p.MemberType.GetElementType()!;
                itemActual = Nullable.GetUnderlyingType(itemActual) ?? itemActual;
                for (int i = 0; i < count; i++)
                {
                    if (options is not null && itemDepth >= options.MaxDepth)
                        ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                    if (indented) XmlSerializer.WriteLayoutForSlot(writer, itemDepth, options!);
                    object? item = arr.GetValue(i);
                    if (item is null) CoreXmlFastHelper.WriteNilElement(writer, p.ItemName, p.ItemNamespace);
                    else WriteScalarElementToCoreWriter(writer, p.ItemName, p.ItemNamespace, p.Scalar, itemActual, item, options);
                }
            }
            else
            {
                FastWritePlan child = p.ChildPlan!;
                for (int i = 0; i < count; i++)
                {
                    object? item = arr.GetValue(i);
                    if (item is null)
                    {
                        if (options is not null && itemDepth >= options.MaxDepth)
                            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                        if (indented) XmlSerializer.WriteLayoutForSlot(writer, itemDepth, options!);
                        CoreXmlFastHelper.WriteNilElement(writer, p.ItemName, p.ItemNamespace);
                    }
                    else
                    {
                        if (indented) XmlSerializer.WriteLayoutForSlot(writer, itemDepth, options!);
                        WriteObjectToCoreWriter(child, p.ItemName, p.ItemNamespace, item, writer, itemDepth, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles);
                    }
                }
            }
            if (!p.IsUnwrapped)
            {
                if (indented) XmlSerializer.WriteLayoutForSlot(writer, depth + 1, options!);
                writer.WriteEndElement();
            }
            return true;
        }

        if (p.IsDerivedList(collectionObj))
        {
            if (!p.IsUnwrapped)
            {
                if (indented) XmlSerializer.WriteLayoutForSlot(writer, depth + 1, options!);
                writer.WriteStartElement(p.Name, p.NamespaceUri);
            }
            bool wroteItem = false;
            Type itemType = p.ItemType;
            Type itemActual = Nullable.GetUnderlyingType(itemType) ?? itemType;
            foreach (object? item in (IEnumerable)collectionObj)
            {
                ValidateListItem(itemType, item);
                if (item is null)
                {
                    if (options is not null && itemDepth >= options.MaxDepth)
                        ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                    if (indented) XmlSerializer.WriteLayoutForSlot(writer, itemDepth, options!);
                    CoreXmlFastHelper.WriteNilElement(writer, p.ItemName, p.ItemNamespace);
                }
                else if (p.Kind == FastPropKind.ScalarList)
                {
                    if (options is not null && itemDepth >= options.MaxDepth)
                        ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                    if (indented) XmlSerializer.WriteLayoutForSlot(writer, itemDepth, options!);
                    WriteScalarElementToCoreWriter(writer, p.ItemName, p.ItemNamespace, p.Scalar, itemActual, item, options);
                }
                else
                {
                    if (indented) XmlSerializer.WriteLayoutForSlot(writer, itemDepth, options!);
                    WriteObjectToCoreWriter(p.ChildPlan!, p.ItemName, p.ItemNamespace, item, writer, itemDepth, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles);
                }
                wroteItem = true;
            }
            if (!p.IsUnwrapped)
            {
                if (indented && wroteItem) XmlSerializer.WriteLayoutForSlot(writer, depth + 1, options!);
                writer.WriteEndElement();
                return true;
            }
            return wroteItem;
        }

        var list = (IList)collectionObj;
        int listCount = list.Count;
        if (listCount == 0)
        {
            if (!p.IsUnwrapped)
            {
                if (indented) XmlSerializer.WriteLayoutForSlot(writer, depth + 1, options!);
                writer.WriteStartElement(p.Name, p.NamespaceUri);
                writer.WriteEndElement();
                return true;
            }
            return false;
        }
        if (!p.IsUnwrapped)
        {
            if (indented) XmlSerializer.WriteLayoutForSlot(writer, depth + 1, options!);
            writer.WriteStartElement(p.Name, p.NamespaceUri);
        }

        if (p.Kind == FastPropKind.ScalarList)
        {
            Type itemActual = Nullable.GetUnderlyingType(p.ItemType) ?? p.ItemType;
            for (int i = 0; i < listCount; i++)
            {
                if (options is not null && itemDepth >= options.MaxDepth)
                    ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                if (indented) XmlSerializer.WriteLayoutForSlot(writer, itemDepth, options!);
                object? item = list[i];
                if (item is null) CoreXmlFastHelper.WriteNilElement(writer, p.ItemName, p.ItemNamespace);
                else WriteScalarElementToCoreWriter(writer, p.ItemName, p.ItemNamespace, p.Scalar, itemActual, item, options);
            }
        }
        else
        {
            FastWritePlan child = p.ChildPlan!;
            for (int i = 0; i < listCount; i++)
            {
                object? item = list[i];
                if (item is null)
                {
                    if (options is not null && itemDepth >= options.MaxDepth)
                        ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                    if (indented) XmlSerializer.WriteLayoutForSlot(writer, itemDepth, options!);
                    CoreXmlFastHelper.WriteNilElement(writer, p.ItemName, p.ItemNamespace);
                }
                else
                {
                    if (indented) XmlSerializer.WriteLayoutForSlot(writer, itemDepth, options!);
                    WriteObjectToCoreWriter(child, p.ItemName, p.ItemNamespace, item, writer, itemDepth, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles);
                }
            }
        }
        if (!p.IsUnwrapped)
        {
            if (indented) XmlSerializer.WriteLayoutForSlot(writer, depth + 1, options!);
            writer.WriteEndElement();
        }
        return true;
    }

    // ---- JIT-Compiled DynamicMethod CoreXmlWriter body emitter ----

    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; only closed internal write helpers are instantiated on JIT.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fallback handles AOT.")]
    private static CompiledCoreBodyWriter? TryEnsureCompiledCoreWriter(FastWritePlan plan)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported) return null;
        if (Volatile.Read(ref plan.CoreWriterCompilationState) == CompilationCompleted)
            return plan.CompiledCoreWriter;

        lock (s_compileLock)
        {
            if (plan.CoreWriterCompilationState != CompilationUncompiled)
                return plan.CompiledCoreWriter;

            int nextState = CompilationUncompiled;
            plan.CoreWriterCompilationState = CompilationInProgress;
            try
            {
                CompiledCoreBodyWriter? compiled = TryCompileCoreWriterCore(plan);
                if (compiled is not null)
                    plan.CompiledCoreWriter = compiled;
                nextState = CompilationCompleted;
                return compiled;
            }
            finally
            {
                Volatile.Write(ref plan.CoreWriterCompilationState, nextState);
            }
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; only closed internal write helpers are instantiated on JIT.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; interpreted fallback handles AOT.")]
    private static CompiledCoreBodyWriter? TryCompileCoreWriterCore(FastWritePlan plan)
    {
        if (plan.Type.IsValueType || plan.TextProp is not null || !plan.CanPrecompute || plan.UseDataContractEnums || plan.UseDataContractDateTimeOffset || plan.HasDefaultValues || plan.HasLeafConverters || plan.HasDictionaries || plan.IsCyclicGraph || plan.HasPolymorphismInGraph || plan.HasUnionInGraph || plan.HasChoiceOrArrayItemRules) return null;
        if (plan.Attributes.Length == 0 && plan.Elements.Length == 0) return null;

        for (int i = 0; i < plan.Attributes.Length; i++)
        {
            FastWriteAttr a = plan.Attributes[i];
            if ((a.AutoProp?.GetMethod is null && a.ClrField is null) || a.Scalar != FastScalarKind.String || a.IsRequired) return null;
        }

        for (int i = 0; i < plan.Elements.Length; i++)
        {
            FastWriteProp p = plan.Elements[i];
            if (!p.IsCollectionNullable) return null;
            if (p.AutoProp?.GetMethod is null && p.ClrField is null) return null;
            if (p.Kind == FastPropKind.ScalarElement)
            {
                if (p.IsNullableValueType) return null;
                if (p.Scalar is not (FastScalarKind.String or FastScalarKind.ByteArray or FastScalarKind.Int32
                    or FastScalarKind.Int64 or FastScalarKind.Boolean or FastScalarKind.Decimal))
                    return null;
            }
            else if (p.Kind is FastPropKind.ScalarArray or FastPropKind.ScalarList)
            {
                if (p.CollectionKind is not (FastCollectionKind.Array or FastCollectionKind.ExactList))
                    return null;
                if (p.Scalar is FastScalarKind.None or FastScalarKind.Uri or FastScalarKind.Version
                    or FastScalarKind.MemoryByte or FastScalarKind.ReadOnlyMemoryByte or FastScalarKind.XmlHexBinary
                    or FastScalarKind.ExtendedEnum or FastScalarKind.DataContractEnum or FastScalarKind.DataContractDateTimeOffset or FastScalarKind.ExtendedNumeric
                    or FastScalarKind.BigInteger or FastScalarKind.Rune or FastScalarKind.IPAddress or FastScalarKind.IPNetwork
                    or FastScalarKind.IPEndPoint or FastScalarKind.TimeZoneInfo or FastScalarKind.CultureInfo or FastScalarKind.Complex
                    or FastScalarKind.ArraySegmentByte or FastScalarKind.XmlQualifiedName or FastScalarKind.XmlExpandedName)
                    return null;
            }
            else if (p.Kind is FastPropKind.NestedList or FastPropKind.NestedArray)
            {
                if (p.CollectionKind is not (FastCollectionKind.Array or FastCollectionKind.ExactList) || p.ItemType.IsValueType)
                    return null;
            }
            else if (p.Kind == FastPropKind.NestedElement)
            {
                if (p.MemberType.IsValueType)
                    return null;
            }
            else
            {
                return null;
            }
        }

        var dm = new DynamicMethod(
            "StxCW_" + plan.Type.Name,
            typeof(void),
            [typeof(FastWritePlan), typeof(object), typeof(CoreXmlWriter), typeof(bool), typeof(bool)],
            typeof(ReflectionFastWrite).Module,
            skipVisibility: true);

        ILGenerator il = dm.GetILGenerator();
        LocalBuilder typed = il.DeclareLocal(plan.Type);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Castclass, plan.Type);
        il.Emit(OpCodes.Stloc, typed);

        // Emit string attributes first
        for (int i = 0; i < plan.Attributes.Length; i++)
        {
            FastWriteAttr a = plan.Attributes[i];
            if (a.IgnoreMode == FastMemberIgnoreMode.AlwaysOmit)
                continue;
            LocalBuilder attrVal = il.DeclareLocal(typeof(string));
            Label skipAttr = il.DefineLabel();
            il.Emit(OpCodes.Ldloc, typed);
            if (a.ClrField is not null)
                il.Emit(OpCodes.Ldfld, a.ClrField);
            else
                il.Emit(OpCodes.Callvirt, a.AutoProp!.GetMethod!);
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Stloc, attrVal);
            il.Emit(OpCodes.Brfalse, skipAttr);

            il.Emit(OpCodes.Ldarg_2); // writer
            il.Emit(OpCodes.Ldstr, a.Name);
            il.Emit(OpCodes.Ldloc, attrVal);
            il.Emit(OpCodes.Call, s_cwWriteStringAttr);
            il.MarkLabel(skipAttr);
        }

        // Emit elements
        LocalBuilder? childPlansLocal = plan.HasNestedChildren ? il.DeclareLocal(typeof(FastWritePlan[])) : null;
        if (childPlansLocal is not null)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, s_childPlansField);
            il.Emit(OpCodes.Stloc, childPlansLocal);
        }

        LocalBuilder? elemsLocal = (plan.HasCollections || plan.HasNestedChildren) ? il.DeclareLocal(typeof(FastWriteProp[])) : null;
        if (elemsLocal is not null)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, s_elementsField);
            il.Emit(OpCodes.Stloc, elemsLocal);
        }

        for (int i = 0; i < plan.Elements.Length; i++)
        {
            FastWriteProp p = plan.Elements[i];
            if (p.IgnoreMode == FastMemberIgnoreMode.AlwaysOmit)
                continue;

            if (p.Kind == FastPropKind.ScalarElement)
            {
                if (p.Scalar == FastScalarKind.String)
                {
                    il.Emit(OpCodes.Ldarg_2); // writer
                    il.Emit(OpCodes.Ldstr, p.Name);
                    il.Emit(OpCodes.Ldstr, p.NamespaceUri);
                    EmitLoadPropMember(il, typed, p);
                    EmitEffectiveIgnoreNull(il, p.IgnoreMode, optIgnoreNullArg: 3);
                    il.Emit(OpCodes.Call, s_cwWriteStringElem);
                }
                else if (p.Scalar == FastScalarKind.ByteArray)
                {
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Ldstr, p.Name);
                    il.Emit(OpCodes.Ldstr, p.NamespaceUri);
                    EmitLoadPropMember(il, typed, p);
                    EmitEffectiveIgnoreNull(il, p.IgnoreMode, optIgnoreNullArg: 3);
                    il.Emit(OpCodes.Call, s_cwWriteBase64Elem);
                }
                else if (p.Scalar is FastScalarKind.Int32 or FastScalarKind.Boolean)
                {
                    LocalBuilder vLoc = il.DeclareLocal(p.ActualType);
                    Label skip = il.DefineLabel();
                    Label write = il.DefineLabel();
                    EmitLoadPropMember(il, typed, p);
                    il.Emit(OpCodes.Stloc, vLoc);
                    if (p.IgnoreMode == FastMemberIgnoreMode.WhenWritingDefault)
                    {
                        il.Emit(OpCodes.Ldloc, vLoc);
                        il.Emit(OpCodes.Brfalse_S, skip);
                    }
                    else if (p.IgnoreMode == FastMemberIgnoreMode.InheritOptions)
                    {
                        il.Emit(OpCodes.Ldarg_S, (byte)4); // ignoreDefault
                        il.Emit(OpCodes.Brfalse_S, write);
                        il.Emit(OpCodes.Ldloc, vLoc);
                        il.Emit(OpCodes.Brfalse_S, skip);
                    }
                    il.MarkLabel(write);
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Ldstr, p.Name);
                    il.Emit(OpCodes.Ldstr, p.NamespaceUri);
                    il.Emit(OpCodes.Ldloc, vLoc);
                    il.Emit(OpCodes.Call, p.Scalar == FastScalarKind.Int32 ? s_cwWriteInt32Elem : s_cwWriteBoolElem);
                    il.MarkLabel(skip);
                }
                else if (p.Scalar == FastScalarKind.Int64)
                {
                    LocalBuilder vLoc = il.DeclareLocal(typeof(long));
                    Label skip = il.DefineLabel();
                    Label write = il.DefineLabel();
                    EmitLoadPropMember(il, typed, p);
                    il.Emit(OpCodes.Stloc, vLoc);
                    if (p.IgnoreMode == FastMemberIgnoreMode.WhenWritingDefault)
                    {
                        il.Emit(OpCodes.Ldloc, vLoc);
                        il.Emit(OpCodes.Ldc_I4_0);
                        il.Emit(OpCodes.Conv_I8);
                        il.Emit(OpCodes.Beq_S, skip);
                    }
                    else if (p.IgnoreMode == FastMemberIgnoreMode.InheritOptions)
                    {
                        il.Emit(OpCodes.Ldarg_S, (byte)4);
                        il.Emit(OpCodes.Brfalse_S, write);
                        il.Emit(OpCodes.Ldloc, vLoc);
                        il.Emit(OpCodes.Ldc_I4_0);
                        il.Emit(OpCodes.Conv_I8);
                        il.Emit(OpCodes.Beq_S, skip);
                    }
                    il.MarkLabel(write);
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Ldstr, p.Name);
                    il.Emit(OpCodes.Ldstr, p.NamespaceUri);
                    il.Emit(OpCodes.Ldloc, vLoc);
                    il.Emit(OpCodes.Call, s_cwWriteInt64Elem);
                    il.MarkLabel(skip);
                }
                else if (p.Scalar == FastScalarKind.Decimal)
                {
                    LocalBuilder vLoc = il.DeclareLocal(typeof(decimal));
                    Label skip = il.DefineLabel();
                    Label write = il.DefineLabel();
                    EmitLoadPropMember(il, typed, p);
                    il.Emit(OpCodes.Stloc, vLoc);
                    if (p.IgnoreMode == FastMemberIgnoreMode.WhenWritingDefault)
                    {
                        il.Emit(OpCodes.Ldloc, vLoc);
                        il.Emit(OpCodes.Ldsfld, typeof(decimal).GetField(nameof(decimal.Zero))!);
                        il.Emit(OpCodes.Call, typeof(decimal).GetMethod("op_Equality", [typeof(decimal), typeof(decimal)])!);
                        il.Emit(OpCodes.Brtrue_S, skip);
                    }
                    else if (p.IgnoreMode == FastMemberIgnoreMode.InheritOptions)
                    {
                        il.Emit(OpCodes.Ldarg_S, (byte)4);
                        il.Emit(OpCodes.Brfalse_S, write);
                        il.Emit(OpCodes.Ldloc, vLoc);
                        il.Emit(OpCodes.Ldsfld, typeof(decimal).GetField(nameof(decimal.Zero))!);
                        il.Emit(OpCodes.Call, typeof(decimal).GetMethod("op_Equality", [typeof(decimal), typeof(decimal)])!);
                        il.Emit(OpCodes.Brtrue_S, skip);
                    }
                    il.MarkLabel(write);
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Ldstr, p.Name);
                    il.Emit(OpCodes.Ldstr, p.NamespaceUri);
                    il.Emit(OpCodes.Ldloc, vLoc);
                    il.Emit(OpCodes.Call, s_cwWriteDecElem);
                    il.MarkLabel(skip);
                }
            }
            else if (p.Kind == FastPropKind.NestedElement)
            {
                il.Emit(OpCodes.Ldloc, childPlansLocal!);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldloc, elemsLocal!);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                EmitLoadPropMember(il, typed, p);
                il.Emit(OpCodes.Ldarg_2); // writer
                il.Emit(OpCodes.Ldarg_3); // ignoreNull
                il.Emit(OpCodes.Ldarg_S, (byte)4); // ignoreDefault
                il.Emit(OpCodes.Call, s_cwWriteNestedElem);
            }
            else if (p.Kind == FastPropKind.NestedList)
            {
                il.Emit(OpCodes.Ldloc, childPlansLocal!);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldloc, elemsLocal!);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                EmitLoadPropMember(il, typed, p);
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ldarg_3);
                il.Emit(OpCodes.Ldarg_S, (byte)4);
                il.Emit(OpCodes.Call, s_cwWriteNestedListElem);
            }
            else if (p.Kind == FastPropKind.NestedArray)
            {
                il.Emit(OpCodes.Ldloc, childPlansLocal!);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Ldloc, elemsLocal!);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                EmitLoadPropMember(il, typed, p);
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ldarg_3);
                il.Emit(OpCodes.Ldarg_S, (byte)4);
                il.Emit(OpCodes.Call, s_cwWriteNestedArrayElem);
            }
            else if (p.Kind is FastPropKind.ScalarList or FastPropKind.ScalarArray)
            {
                MethodInfo helper;
                if (p.Scalar == FastScalarKind.String)
                {
                    helper = p.Kind == FastPropKind.ScalarArray ? s_cwWriteStringArrayElem : s_cwWriteStringListElem;
                }
                else if (p.Scalar == FastScalarKind.ByteArray)
                {
                    helper = p.Kind == FastPropKind.ScalarArray ? s_cwWriteByteArrayArrayElem : s_cwWriteByteArrayListElem;
                }
                else
                {
                    Type elemType = p.Kind == FastPropKind.ScalarArray
                        ? p.MemberType.GetElementType()!
                        : p.MemberType.GetGenericArguments()[0];
                    if (p.IsNullableValueType)
                    {
                        Type underlying = Nullable.GetUnderlyingType(elemType)!;
                        helper = (p.Kind == FastPropKind.ScalarArray ? s_cwWriteNullableScalarArrayElem : s_cwWriteNullableScalarListElem)
                            .MakeGenericMethod(underlying);
                    }
                    else
                    {
                        helper = (p.Kind == FastPropKind.ScalarArray ? s_cwWriteScalarArrayElem : s_cwWriteScalarListElem)
                            .MakeGenericMethod(elemType);
                    }
                }
                il.Emit(OpCodes.Ldloc, elemsLocal!);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem_Ref);
                EmitLoadPropMember(il, typed, p);
                il.Emit(OpCodes.Ldarg_2);
                EmitEffectiveIgnoreNull(il, p.IgnoreMode, optIgnoreNullArg: 3);
                il.Emit(OpCodes.Call, helper);
            }
        }

        il.Emit(OpCodes.Ret);
        return dm.CreateDelegate<CompiledCoreBodyWriter>();
    }

    private static void WriteNestedElementToCoreWriterHelper(
        FastWritePlan child, FastWriteProp p, object? val, CoreXmlWriter writer, bool ignoreNull, bool ignoreDefault)
    {
        if (val is null)
        {
            if (!p.EffectiveIgnoreNull(ignoreNull)) CoreXmlFastHelper.WriteNilElement(writer, p.Name, p.NamespaceUri);
            return;
        }
        List<object>? activeCycles = null;
        WriteObjectToCoreWriter(child, p.Name, p.NamespaceUri, val, writer, depth: 0, options: null, ignoreNull, ignoreDefault, legacyIgnoreNull: false, ref activeCycles);
    }

    private static void WriteNestedListToCoreWriterHelper(
        FastWritePlan child, FastWriteProp p, object? listObj, CoreXmlWriter writer, bool ignoreNull, bool ignoreDefault)
    {
        if (listObj is null)
        {
            if (!p.IsUnwrapped && !p.EffectiveIgnoreNull(ignoreNull)) CoreXmlFastHelper.WriteNilElement(writer, p.Name, p.NamespaceUri);
            return;
        }
        List<object>? activeCycles = null;
        if (p.IsDerivedList(listObj))
        {
            WriteCollectionToCoreWriter(p, listObj, writer, depth: 0, options: null, ignoreNull, ignoreDefault, legacyIgnoreNull: false, ref activeCycles);
            return;
        }
        var list = (IList)listObj;
        int count = list.Count;
        if (count == 0)
        {
            if (!p.IsUnwrapped)
            {
                writer.WriteStartElement(p.Name, p.NamespaceUri);
                writer.WriteEndElement();
            }
            return;
        }
        if (!p.IsUnwrapped)
            writer.WriteStartElement(p.Name, p.NamespaceUri);
        for (int i = 0; i < count; i++)
        {
            object? item = list[i];
            if (item is null) CoreXmlFastHelper.WriteNilElement(writer, p.ItemName, p.ItemNamespace);
            else WriteObjectToCoreWriter(child, p.ItemName, p.ItemNamespace, item, writer, depth: 0, options: null, ignoreNull, ignoreDefault, legacyIgnoreNull: false, ref activeCycles);
        }
        if (!p.IsUnwrapped)
            writer.WriteEndElement();
    }

    private static void WriteNestedArrayToCoreWriterHelper(
        FastWritePlan child, FastWriteProp p, object? arrObj, CoreXmlWriter writer, bool ignoreNull, bool ignoreDefault)
    {
        if (arrObj is null)
        {
            if (!p.IsUnwrapped && !p.EffectiveIgnoreNull(ignoreNull)) CoreXmlFastHelper.WriteNilElement(writer, p.Name, p.NamespaceUri);
            return;
        }
        var arr = (object?[])arrObj;
        int count = arr.Length;
        if (count == 0)
        {
            if (!p.IsUnwrapped)
            {
                writer.WriteStartElement(p.Name, p.NamespaceUri);
                writer.WriteEndElement();
            }
            return;
        }
        List<object>? activeCycles = null;
        if (!p.IsUnwrapped)
            writer.WriteStartElement(p.Name, p.NamespaceUri);
        for (int i = 0; i < count; i++)
        {
            object? item = arr[i];
            if (item is null) CoreXmlFastHelper.WriteNilElement(writer, p.ItemName, p.ItemNamespace);
            else WriteObjectToCoreWriter(child, p.ItemName, p.ItemNamespace, item, writer, depth: 0, options: null, ignoreNull, ignoreDefault, legacyIgnoreNull: false, ref activeCycles);
        }
        if (!p.IsUnwrapped)
            writer.WriteEndElement();
    }

    private static void WriteStringListToCoreWriterHelper(
        FastWriteProp p, object? listObj, CoreXmlWriter writer, bool ignoreNull)
    {
        if (listObj is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) CoreXmlFastHelper.WriteNilElement(writer, p.Name, p.NamespaceUri);
            return;
        }
        if (p.IsDerivedList(listObj))
        {
            List<object>? activeCycles = null;
            WriteCollectionToCoreWriter(p, listObj, writer, depth: 0, options: null, ignoreNull, false, legacyIgnoreNull: false, ref activeCycles);
            return;
        }
        var list = (List<string?>)listObj;
        int count = list.Count;
        if (count == 0)
        {
            if (!p.IsUnwrapped)
            {
                writer.WriteStartElement(p.Name, p.NamespaceUri);
                writer.WriteEndElement();
            }
            return;
        }
        if (!p.IsUnwrapped)
            writer.WriteStartElement(p.Name, p.NamespaceUri);
        for (int i = 0; i < count; i++)
        {
            CoreXmlFastHelper.WriteStringElement(writer, p.ItemName, p.ItemNamespace, list[i], ignoreNull: false);
        }
        if (!p.IsUnwrapped)
            writer.WriteEndElement();
    }

    private static void WriteStringArrayToCoreWriterHelper(
        FastWriteProp p, object? arrObj, CoreXmlWriter writer, bool ignoreNull)
    {
        if (arrObj is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) CoreXmlFastHelper.WriteNilElement(writer, p.Name, p.NamespaceUri);
            return;
        }
        var arr = (string?[])arrObj;
        int count = arr.Length;
        if (count == 0)
        {
            if (!p.IsUnwrapped)
            {
                writer.WriteStartElement(p.Name, p.NamespaceUri);
                writer.WriteEndElement();
            }
            return;
        }
        if (!p.IsUnwrapped)
            writer.WriteStartElement(p.Name, p.NamespaceUri);
        for (int i = 0; i < count; i++)
        {
            CoreXmlFastHelper.WriteStringElement(writer, p.ItemName, p.ItemNamespace, arr[i], ignoreNull: false);
        }
        if (!p.IsUnwrapped)
            writer.WriteEndElement();
    }

    private static void WriteByteArrayListToCoreWriterHelper(
        FastWriteProp p, object? listObj, CoreXmlWriter writer, bool ignoreNull)
    {
        if (listObj is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) CoreXmlFastHelper.WriteNilElement(writer, p.Name, p.NamespaceUri);
            return;
        }
        if (p.IsDerivedList(listObj))
        {
            List<object>? activeCycles = null;
            WriteCollectionToCoreWriter(p, listObj, writer, depth: 0, options: null, ignoreNull, false, legacyIgnoreNull: false, ref activeCycles);
            return;
        }
        var list = (List<byte[]?>)listObj;
        WriteByteArraySpanToCoreWriter(p, CollectionsMarshal.AsSpan(list), writer);
    }

    private static void WriteByteArrayArrayToCoreWriterHelper(
        FastWriteProp p, object? arrObj, CoreXmlWriter writer, bool ignoreNull)
    {
        if (arrObj is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) CoreXmlFastHelper.WriteNilElement(writer, p.Name, p.NamespaceUri);
            return;
        }
        WriteByteArraySpanToCoreWriter(p, ((byte[]?[])arrObj).AsSpan(), writer);
    }

    private static void WriteByteArraySpanToCoreWriter(FastWriteProp p, ReadOnlySpan<byte[]?> span, CoreXmlWriter writer)
    {
        if (span.Length == 0)
        {
            if (!p.IsUnwrapped)
            {
                writer.WriteStartElement(p.Name, p.NamespaceUri);
                writer.WriteEndElement();
            }
            return;
        }
        if (!p.IsUnwrapped)
            writer.WriteStartElement(p.Name, p.NamespaceUri);
        for (int i = 0; i < span.Length; i++)
            CoreXmlFastHelper.WriteBase64Element(writer, p.ItemName, p.ItemNamespace, span[i], ignoreNull: false);
        if (!p.IsUnwrapped)
            writer.WriteEndElement();
    }

    private static void WriteScalarListToCoreWriterHelper<T>(
        FastWriteProp p, object? listObj, CoreXmlWriter writer, bool ignoreNull)
        where T : struct
    {
        if (listObj is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) CoreXmlFastHelper.WriteNilElement(writer, p.Name, p.NamespaceUri);
            return;
        }
        if (p.IsDerivedList(listObj))
        {
            List<object>? activeCycles = null;
            WriteCollectionToCoreWriter(p, listObj, writer, depth: 0, options: null, ignoreNull, false, legacyIgnoreNull: false, ref activeCycles);
            return;
        }
        var list = (List<T>)listObj;
        WriteScalarSpanToCoreWriter(p, CollectionsMarshal.AsSpan(list), writer);
    }

    private static void WriteScalarArrayToCoreWriterHelper<T>(
        FastWriteProp p, object? arrObj, CoreXmlWriter writer, bool ignoreNull)
        where T : struct
    {
        if (arrObj is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) CoreXmlFastHelper.WriteNilElement(writer, p.Name, p.NamespaceUri);
            return;
        }
        WriteScalarSpanToCoreWriter(p, ((T[])arrObj).AsSpan(), writer);
    }

    private static void WriteScalarSpanToCoreWriter<T>(FastWriteProp p, ReadOnlySpan<T> span, CoreXmlWriter writer)
        where T : struct
    {
        if (span.Length == 0)
        {
            if (!p.IsUnwrapped)
            {
                writer.WriteStartElement(p.Name, p.NamespaceUri);
                writer.WriteEndElement();
            }
            return;
        }
        if (!p.IsUnwrapped)
            writer.WriteStartElement(p.Name, p.NamespaceUri);
        for (int i = 0; i < span.Length; i++)
            WriteScalarItemToCoreWriter(writer, p.ItemName, p.ItemNamespace, p.Scalar, span[i]);
        if (!p.IsUnwrapped)
            writer.WriteEndElement();
    }

    private static void WriteNullableScalarListToCoreWriterHelper<T>(
        FastWriteProp p, object? listObj, CoreXmlWriter writer, bool ignoreNull)
        where T : struct
    {
        if (listObj is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) CoreXmlFastHelper.WriteNilElement(writer, p.Name, p.NamespaceUri);
            return;
        }
        if (p.IsDerivedList(listObj))
        {
            List<object>? activeCycles = null;
            WriteCollectionToCoreWriter(p, listObj, writer, depth: 0, options: null, ignoreNull, false, legacyIgnoreNull: false, ref activeCycles);
            return;
        }
        var list = (List<T?>)listObj;
        WriteNullableScalarSpanToCoreWriter(p, CollectionsMarshal.AsSpan(list), writer);
    }

    private static void WriteNullableScalarArrayToCoreWriterHelper<T>(
        FastWriteProp p, object? arrObj, CoreXmlWriter writer, bool ignoreNull)
        where T : struct
    {
        if (arrObj is null)
        {
            if (!p.IsUnwrapped && !ignoreNull) CoreXmlFastHelper.WriteNilElement(writer, p.Name, p.NamespaceUri);
            return;
        }
        WriteNullableScalarSpanToCoreWriter(p, ((T?[])arrObj).AsSpan(), writer);
    }

    private static void WriteNullableScalarSpanToCoreWriter<T>(FastWriteProp p, ReadOnlySpan<T?> span, CoreXmlWriter writer)
        where T : struct
    {
        if (span.Length == 0)
        {
            if (!p.IsUnwrapped)
            {
                writer.WriteStartElement(p.Name, p.NamespaceUri);
                writer.WriteEndElement();
            }
            return;
        }
        if (!p.IsUnwrapped)
            writer.WriteStartElement(p.Name, p.NamespaceUri);
        for (int i = 0; i < span.Length; i++)
        {
            T? item = span[i];
            if (!item.HasValue)
                CoreXmlFastHelper.WriteNilElement(writer, p.ItemName, p.ItemNamespace);
            else
                WriteScalarItemToCoreWriter(writer, p.ItemName, p.ItemNamespace, p.Scalar, item.Value);
        }
        if (!p.IsUnwrapped)
            writer.WriteEndElement();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void WriteDataContractEnumItemToCoreWriter<T>(CoreXmlWriter writer, string name, string ns, T value)
        where T : struct
    {
        writer.WriteStartElement(name, ns);
        StackBuffer128<byte> initStorage = default;
        var sb = new FastUtf8Buffer(initStorage.AsSpan(), zeroInitialBufferOnDispose: true);
        string dcText;
        try
        {
            DataContractFastEnum.WriteUtf8(ref sb, value);
            dcText = sb.ToUtf16String();
        }
        finally
        {
            sb.Dispose();
        }
        if (dcText.Length > 0)
            writer.WriteString(dcText);
        writer.WriteEndElement();
    }

    private static void WriteScalarItemToCoreWriter<T>(CoreXmlWriter writer, string name, string ns, FastScalarKind scalar, T value)
        where T : struct
    {
        if (typeof(T) == typeof(int)) { CoreXmlFastHelper.WriteInt32Element(writer, name, ns, (int)(object)value); return; }
        if (typeof(T) == typeof(long)) { CoreXmlFastHelper.WriteInt64Element(writer, name, ns, (long)(object)value); return; }
        if (typeof(T) == typeof(bool)) { CoreXmlFastHelper.WriteBooleanElement(writer, name, ns, (bool)(object)value); return; }
        if (typeof(T) == typeof(decimal)) { CoreXmlFastHelper.WriteDecimalElement(writer, name, ns, (decimal)(object)value); return; }
        if (typeof(T) == typeof(byte)) { CoreXmlFastHelper.WriteInt32Element(writer, name, ns, (byte)(object)value); return; }
        if (typeof(T) == typeof(sbyte)) { CoreXmlFastHelper.WriteInt32Element(writer, name, ns, (sbyte)(object)value); return; }
        if (typeof(T) == typeof(short)) { CoreXmlFastHelper.WriteInt32Element(writer, name, ns, (short)(object)value); return; }
        if (typeof(T) == typeof(ushort)) { CoreXmlFastHelper.WriteInt32Element(writer, name, ns, (ushort)(object)value); return; }
        if (typeof(T) == typeof(uint)) { CoreXmlFastHelper.WriteInt64Element(writer, name, ns, (uint)(object)value); return; }
        if (typeof(T) == typeof(Memory<byte>))
        {
            writer.WriteStartElement(name, ns);
            XmlSerializer.WriteBase64Memory(writer, (Memory<byte>)(object)value);
            writer.WriteEndElement();
            return;
        }
        if (typeof(T) == typeof(ReadOnlyMemory<byte>))
        {
            writer.WriteStartElement(name, ns);
            XmlSerializer.WriteBase64Memory(writer, (ReadOnlyMemory<byte>)(object)value);
            writer.WriteEndElement();
            return;
        }
        if (scalar == FastScalarKind.DataContractEnum)
        {
            WriteDataContractEnumItemToCoreWriter(writer, name, ns, value);
            return;
        }
        if (scalar == FastScalarKind.DataContractDateTimeOffset)
        {
            writer.WriteStartElement(name, ns);
            DataContractDateTimeOffsetConverter.WriteCoreDateTimeOffset(writer, (DateTimeOffset)(object)value);
            writer.WriteEndElement();
            return;
        }
        writer.WriteStartElement(name, ns);
        if (writer is Writer.CoreUtf8XmlWriter feWriter)
        {
            StackBuffer64<byte> utf8Storage = default;
            Span<byte> utf8 = utf8Storage.AsSpan();
            int written;
            if (typeof(T) == typeof(ulong))
            {
                Utf8Formatter.TryFormat((ulong)(object)value, utf8, out written);
            }
            else if (typeof(T) == typeof(Guid))
            {
                Utf8Formatter.TryFormat((Guid)(object)value, utf8, out written);
            }
            else if (typeof(T) == typeof(double))
            {
                double d = (double)(object)value;
                if (double.IsNegativeInfinity(d)) { feWriter.WriteValidatedAscii("-INF"u8); writer.WriteEndElement(); return; }
                if (double.IsPositiveInfinity(d)) { feWriter.WriteValidatedAscii("INF"u8); writer.WriteEndElement(); return; }
                if (d == 0 && double.IsNegative(d)) { feWriter.WriteValidatedAscii("-0"u8); writer.WriteEndElement(); return; }
                d.TryFormat(utf8, out written, "R", System.Globalization.NumberFormatInfo.InvariantInfo);
            }
            else if (typeof(T) == typeof(float))
            {
                float f = (float)(object)value;
                if (float.IsNegativeInfinity(f)) { feWriter.WriteValidatedAscii("-INF"u8); writer.WriteEndElement(); return; }
                if (float.IsPositiveInfinity(f)) { feWriter.WriteValidatedAscii("INF"u8); writer.WriteEndElement(); return; }
                if (f == 0 && float.IsNegative(f)) { feWriter.WriteValidatedAscii("-0"u8); writer.WriteEndElement(); return; }
                f.TryFormat(utf8, out written, "R", System.Globalization.NumberFormatInfo.InvariantInfo);
            }
            else if (typeof(T) == typeof(DateTime))
            {
                written = FastUtf8Buffer.FormatDateTime(utf8, (DateTime)(object)value);
            }
            else if (typeof(T) == typeof(DateTimeOffset))
            {
                written = FastUtf8Buffer.FormatDateTimeOffset(utf8, (DateTimeOffset)(object)value);
            }
            else if (typeof(T) == typeof(TimeSpan))
            {
                written = FastUtf8Buffer.FormatTimeSpan(utf8, (TimeSpan)(object)value);
            }
            else
            {
                string formatted = Scalar.Format(value, typeof(T));
                if (formatted.Length > 0)
                    writer.WriteString(formatted);
                writer.WriteEndElement();
                return;
            }
            if (written > 0)
                feWriter.WriteValidatedAscii(utf8[..written]);
        }
        else
        {
            string formatted = Scalar.Format(value, typeof(T));
            if (formatted.Length > 0)
                writer.WriteString(formatted);
        }
        writer.WriteEndElement();
    }
}
