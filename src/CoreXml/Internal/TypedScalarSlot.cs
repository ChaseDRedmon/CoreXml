using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using CoreXml.Internal.Reader;
using CoreXml.Internal.Writer;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Internal;

/// <summary>
/// Typed, non-boxing property read/write slot used by the general <see cref="XmlSerializer"/> path
/// for models that cannot use the reflection fast path (polymorphic, <c>IsReference</c>,
/// <c>IExtensibleDataObject</c>, <c>[XmlChoice]</c>, wildcards, or lifecycle callbacks).
/// </summary>
internal abstract class TypedScalarSlot
{
    private const string XsiNamespace = "http://www.w3.org/2001/XMLSchema-instance";

    internal abstract bool TryWriteElement(
        CoreXmlWriter writer,
        object instance,
        XmlPropertyInfo prop,
        string memberNs,
        XmlSerializerOptions options,
        int depth,
        bool layoutContent,
        out bool wroteChild);

    internal abstract bool TryWriteAttribute(
        CoreXmlWriter writer,
        object instance,
        XmlPropertyInfo prop,
        XmlSerializerOptions options);

    internal abstract bool TryReadElement(
        CoreXmlReader reader,
        object instance,
        XmlPropertyInfo prop,
        XmlSerializerOptions options);

    internal abstract bool TryReadAttribute(
        CoreXmlReader reader,
        object instance,
        XmlPropertyInfo prop);

    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; closed internal generic slot types are instantiated on JIT only.")]
    [UnconditionalSuppressMessage("Trimming", "IL2081", Justification = "TValue is restricted to 16 built-in primitive value types checked by IsSupportedFastScalarValueType; guarded by RuntimeFeature.IsDynamicCodeSupported.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; boxed general path handles NativeAOT.")]
    internal static TypedScalarSlot? TryCreate(XmlPropertyInfo prop)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported)
            return null;
        if (!prop.IsScalar || !prop.PropertyType.IsValueType)
            return null;
        if (prop.Kind == XmlMemberKind.Attribute &&
            string.Equals(prop.Name, "space", StringComparison.Ordinal) &&
            string.Equals(prop.NamespaceUri, "http://www.w3.org/XML/1998/namespace", StringComparison.Ordinal))
            return null;
        if (prop.ClrProperty is not { DeclaringType: { IsClass: true, IsGenericTypeDefinition: false } ownerType, GetMethod: { IsStatic: false } getMethod })
            return null;
        if (getMethod.GetParameters().Length != 0 || getMethod.ReturnType != prop.PropertyType)
            return null;
        if (!getMethod.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) ||
            (getMethod.IsVirtual && !getMethod.IsFinal && !ownerType.IsSealed))
            return null;

        Type actualType = prop.ActualType;
        if (!IsSupportedFastScalarValueType(actualType))
            return null;

        MethodInfo? setMethod = null;
        if (prop.Set is not null && prop.ClrProperty.SetMethod is { IsStatic: false } sm &&
            sm.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) &&
            (!sm.IsVirtual || sm.IsFinal || ownerType.IsSealed) &&
            sm.GetParameters() is [{ ParameterType: var paramType }] && paramType == prop.PropertyType)
        {
            setMethod = sm;
        }

        try
        {
            MethodInfo factory = (prop.IsNullableValueType
                ? typeof(TypedScalarSlot).GetMethod(nameof(CreateNullable), BindingFlags.NonPublic | BindingFlags.Static)!
                : typeof(TypedScalarSlot).GetMethod(nameof(CreateNonNullable), BindingFlags.NonPublic | BindingFlags.Static)!)
                .MakeGenericMethod(ownerType, actualType);
            return (TypedScalarSlot?)factory.Invoke(null, [getMethod, setMethod]);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsSupportedFastScalarValueType(Type t) =>
        t == typeof(bool) || t == typeof(byte) || t == typeof(sbyte) ||
        t == typeof(short) || t == typeof(ushort) || t == typeof(int) ||
        t == typeof(uint) || t == typeof(long) || t == typeof(ulong) ||
        t == typeof(float) || t == typeof(double) || t == typeof(decimal) ||
        t == typeof(Guid) || t == typeof(DateTime) || t == typeof(DateTimeOffset) ||
        t == typeof(TimeSpan);

    private static NonNullableSlot<TOwner, TValue> CreateNonNullable<TOwner, TValue>(MethodInfo getter, MethodInfo? setter)
        where TOwner : class
        where TValue : struct
    {
        var get = getter.CreateDelegate<Func<TOwner, TValue>>();
        Action<TOwner, TValue>? set = setter?.CreateDelegate<Action<TOwner, TValue>>();
        return new NonNullableSlot<TOwner, TValue>(get, set);
    }

    private static NullableSlot<TOwner, TValue> CreateNullable<TOwner, TValue>(MethodInfo getter, MethodInfo? setter)
        where TOwner : class
        where TValue : struct
    {
        var get = getter.CreateDelegate<Func<TOwner, TValue?>>();
        Action<TOwner, TValue?>? set = setter?.CreateDelegate<Action<TOwner, TValue?>>();
        return new NullableSlot<TOwner, TValue>(get, set);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsDefaultScalar<TValue>(TValue value) where TValue : struct
    {
        if (typeof(TValue) == typeof(bool)) return !Unsafe.As<TValue, bool>(ref value);
        if (typeof(TValue) == typeof(byte)) return Unsafe.As<TValue, byte>(ref value) == 0;
        if (typeof(TValue) == typeof(sbyte)) return Unsafe.As<TValue, sbyte>(ref value) == 0;
        if (typeof(TValue) == typeof(short)) return Unsafe.As<TValue, short>(ref value) == 0;
        if (typeof(TValue) == typeof(ushort)) return Unsafe.As<TValue, ushort>(ref value) == 0;
        if (typeof(TValue) == typeof(int)) return Unsafe.As<TValue, int>(ref value) == 0;
        if (typeof(TValue) == typeof(uint)) return Unsafe.As<TValue, uint>(ref value) == 0;
        if (typeof(TValue) == typeof(long)) return Unsafe.As<TValue, long>(ref value) == 0;
        if (typeof(TValue) == typeof(ulong)) return Unsafe.As<TValue, ulong>(ref value) == 0;
        if (typeof(TValue) == typeof(float)) return Unsafe.As<TValue, float>(ref value) == 0f;
        if (typeof(TValue) == typeof(double)) return Unsafe.As<TValue, double>(ref value) == 0d;
        if (typeof(TValue) == typeof(decimal)) return Unsafe.As<TValue, decimal>(ref value) == 0m;
        if (typeof(TValue) == typeof(Guid)) return Unsafe.As<TValue, Guid>(ref value) == Guid.Empty;
        if (typeof(TValue) == typeof(DateTime)) return Unsafe.As<TValue, DateTime>(ref value) == default;
        if (typeof(TValue) == typeof(DateTimeOffset)) return Unsafe.As<TValue, DateTimeOffset>(ref value) == default;
        if (typeof(TValue) == typeof(TimeSpan)) return Unsafe.As<TValue, TimeSpan>(ref value) == TimeSpan.Zero;
        return EqualityComparer<TValue>.Default.Equals(value, default);
    }

    private static int FormatAsciiUtf8<TValue>(TValue value, Span<byte> dst) where TValue : struct
    {
        if (typeof(TValue) == typeof(bool))
        {
            ReadOnlySpan<byte> literal = Unsafe.As<TValue, bool>(ref value) ? "true"u8 : "false"u8;
            literal.CopyTo(dst);
            return literal.Length;
        }
        if (typeof(TValue) == typeof(byte)) { Utf8Formatter.TryFormat(Unsafe.As<TValue, byte>(ref value), dst, out int w); return w; }
        if (typeof(TValue) == typeof(sbyte)) { Utf8Formatter.TryFormat(Unsafe.As<TValue, sbyte>(ref value), dst, out int w); return w; }
        if (typeof(TValue) == typeof(short)) { Utf8Formatter.TryFormat(Unsafe.As<TValue, short>(ref value), dst, out int w); return w; }
        if (typeof(TValue) == typeof(ushort)) { Utf8Formatter.TryFormat(Unsafe.As<TValue, ushort>(ref value), dst, out int w); return w; }
        if (typeof(TValue) == typeof(int)) { Utf8Formatter.TryFormat(Unsafe.As<TValue, int>(ref value), dst, out int w); return w; }
        if (typeof(TValue) == typeof(uint)) { Utf8Formatter.TryFormat(Unsafe.As<TValue, uint>(ref value), dst, out int w); return w; }
        if (typeof(TValue) == typeof(long)) { Utf8Formatter.TryFormat(Unsafe.As<TValue, long>(ref value), dst, out int w); return w; }
        if (typeof(TValue) == typeof(ulong)) { Utf8Formatter.TryFormat(Unsafe.As<TValue, ulong>(ref value), dst, out int w); return w; }
        if (typeof(TValue) == typeof(float))
        {
            float f = Unsafe.As<TValue, float>(ref value);
            if (float.IsNegativeInfinity(f)) { "-INF"u8.CopyTo(dst); return 4; }
            if (float.IsPositiveInfinity(f)) { "INF"u8.CopyTo(dst); return 3; }
            if (f == 0 && float.IsNegative(f)) { "-0"u8.CopyTo(dst); return 2; }
            f.TryFormat(dst, out int w, "R", NumberFormatInfo.InvariantInfo);
            return w;
        }
        if (typeof(TValue) == typeof(double))
        {
            double d = Unsafe.As<TValue, double>(ref value);
            if (double.IsNegativeInfinity(d)) { "-INF"u8.CopyTo(dst); return 4; }
            if (double.IsPositiveInfinity(d)) { "INF"u8.CopyTo(dst); return 3; }
            if (d == 0 && double.IsNegative(d)) { "-0"u8.CopyTo(dst); return 2; }
            d.TryFormat(dst, out int w, "R", NumberFormatInfo.InvariantInfo);
            return w;
        }
        if (typeof(TValue) == typeof(decimal))
        {
            Unsafe.As<TValue, decimal>(ref value).TryFormat(dst, out int w, default, NumberFormatInfo.InvariantInfo);
            return w;
        }
        if (typeof(TValue) == typeof(Guid)) { Utf8Formatter.TryFormat(Unsafe.As<TValue, Guid>(ref value), dst, out int w); return w; }
        if (typeof(TValue) == typeof(DateTime)) return FastUtf8Buffer.FormatDateTime(dst, Unsafe.As<TValue, DateTime>(ref value));
        if (typeof(TValue) == typeof(DateTimeOffset)) return FastUtf8Buffer.FormatDateTimeOffset(dst, Unsafe.As<TValue, DateTimeOffset>(ref value));
        if (typeof(TValue) == typeof(TimeSpan)) return FastUtf8Buffer.FormatTimeSpan(dst, Unsafe.As<TValue, TimeSpan>(ref value));
        return 0;
    }

    private static void WriteScalarContent<TValue>(CoreXmlWriter writer, TValue value) where TValue : struct
    {
        if (writer is CoreUtf8XmlWriter feWriter)
        {
            Span<byte> buf = stackalloc byte[64];
            int written = FormatAsciiUtf8(value, buf);
            if (written > 0)
                feWriter.WriteValidatedAscii(buf[..written]);
            return;
        }

        if (typeof(TValue) == typeof(int)) { writer.WriteValue(Unsafe.As<TValue, int>(ref value)); return; }
        if (typeof(TValue) == typeof(long)) { writer.WriteValue(Unsafe.As<TValue, long>(ref value)); return; }
        if (typeof(TValue) == typeof(bool)) { writer.WriteValue(Unsafe.As<TValue, bool>(ref value)); return; }
        if (typeof(TValue) == typeof(decimal)) { writer.WriteValue(Unsafe.As<TValue, decimal>(ref value)); return; }

        Span<byte> fallbackBuf = stackalloc byte[64];
        int fallbackWritten = FormatAsciiUtf8(value, fallbackBuf);
        if (fallbackWritten > 0)
            writer.WriteString(Encoding.ASCII.GetString(fallbackBuf[..fallbackWritten]));
    }

    private static void WriteScalarAttribute<TValue>(CoreXmlWriter writer, XmlPropertyInfo prop, TValue value) where TValue : struct
    {
        if (typeof(TValue) == typeof(bool))
        {
            writer.WriteAttributeString(prop.Name, prop.NamespaceUri, Unsafe.As<TValue, bool>(ref value) ? "true" : "false");
            return;
        }
        Span<byte> buf = stackalloc byte[64];
        int written = FormatAsciiUtf8(value, buf);
        writer.WriteAttributeString(prop.Name, prop.NamespaceUri, Encoding.ASCII.GetString(buf[..written]));
    }

    private static bool TryParseScalarUtf8<TValue>(ReadOnlySpan<byte> trimmed, out TValue value) where TValue : struct
    {
        if (typeof(TValue) == typeof(bool)) { bool ok = XmlScalar.TryParseBoolean(trimmed, out bool v); value = Unsafe.As<bool, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(byte)) { bool ok = Utf8Parser.TryParse(trimmed, out byte v, out int c) && c == trimmed.Length; value = Unsafe.As<byte, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(sbyte)) { bool ok = Utf8Parser.TryParse(trimmed, out sbyte v, out int c) && c == trimmed.Length; value = Unsafe.As<sbyte, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(short)) { bool ok = Utf8Parser.TryParse(trimmed, out short v, out int c) && c == trimmed.Length; value = Unsafe.As<short, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(ushort)) { bool ok = Utf8Parser.TryParse(trimmed, out ushort v, out int c) && c == trimmed.Length; value = Unsafe.As<ushort, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(int)) { bool ok = Utf8Parser.TryParse(trimmed, out int v, out int c) && c == trimmed.Length; value = Unsafe.As<int, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(uint)) { bool ok = Utf8Parser.TryParse(trimmed, out uint v, out int c) && c == trimmed.Length; value = Unsafe.As<uint, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(long)) { bool ok = Utf8Parser.TryParse(trimmed, out long v, out int c) && c == trimmed.Length; value = Unsafe.As<long, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(ulong)) { bool ok = Utf8Parser.TryParse(trimmed, out ulong v, out int c) && c == trimmed.Length; value = Unsafe.As<ulong, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(float)) { bool ok = XmlScalar.TryParseSingle(trimmed, out float v); value = Unsafe.As<float, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(double)) { bool ok = XmlScalar.TryParseDouble(trimmed, out double v); value = Unsafe.As<double, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(decimal)) { bool ok = XmlScalar.TryParseDecimal(trimmed, out decimal v); value = Unsafe.As<decimal, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(DateTime)) { bool ok = ScalarCalendar.TryParseDateTimeUtf8(trimmed, out DateTime v); value = Unsafe.As<DateTime, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(DateTimeOffset)) { bool ok = ScalarCalendar.TryParseDateTimeOffsetUtf8(trimmed, out DateTimeOffset v); value = Unsafe.As<DateTimeOffset, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(TimeSpan)) { bool ok = ScalarDuration.TryParseUtf8(trimmed, out TimeSpan v); value = Unsafe.As<TimeSpan, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(Guid))
        {
            if (Utf8Parser.TryParse(trimmed, out Guid g, out int c) && c == trimmed.Length)
            {
                value = Unsafe.As<Guid, TValue>(ref g);
                return true;
            }
            if (trimmed.Length == 32 && Utf8Parser.TryParse(trimmed, out g, out c, 'N') && c == trimmed.Length)
            {
                value = Unsafe.As<Guid, TValue>(ref g);
                return true;
            }
        }
        value = default;
        return false;
    }

    private const NumberStyles UnsignedIntStyles = NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;
    private const NumberStyles DecimalStyles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint
        | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;

    private static TValue ParseScalarString<TValue>(string text) where TValue : struct
    {
        if (typeof(TValue) == typeof(bool)) { bool v = Scalar.ParseBoolean(text); return Unsafe.As<bool, TValue>(ref v); }
        if (typeof(TValue) == typeof(byte)) { byte v = byte.Parse(text, UnsignedIntStyles, NumberFormatInfo.InvariantInfo); return Unsafe.As<byte, TValue>(ref v); }
        if (typeof(TValue) == typeof(sbyte)) { sbyte v = sbyte.Parse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo); return Unsafe.As<sbyte, TValue>(ref v); }
        if (typeof(TValue) == typeof(short)) { short v = short.Parse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo); return Unsafe.As<short, TValue>(ref v); }
        if (typeof(TValue) == typeof(ushort)) { ushort v = ushort.Parse(text, UnsignedIntStyles, NumberFormatInfo.InvariantInfo); return Unsafe.As<ushort, TValue>(ref v); }
        if (typeof(TValue) == typeof(int)) { int v = int.Parse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo); return Unsafe.As<int, TValue>(ref v); }
        if (typeof(TValue) == typeof(uint)) { uint v = uint.Parse(text, UnsignedIntStyles, NumberFormatInfo.InvariantInfo); return Unsafe.As<uint, TValue>(ref v); }
        if (typeof(TValue) == typeof(long)) { long v = long.Parse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo); return Unsafe.As<long, TValue>(ref v); }
        if (typeof(TValue) == typeof(ulong)) { ulong v = ulong.Parse(text, UnsignedIntStyles, NumberFormatInfo.InvariantInfo); return Unsafe.As<ulong, TValue>(ref v); }
        if (typeof(TValue) == typeof(float)) { float v = Scalar.ParseSingle(text); return Unsafe.As<float, TValue>(ref v); }
        if (typeof(TValue) == typeof(double)) { double v = Scalar.ParseDouble(text); return Unsafe.As<double, TValue>(ref v); }
        if (typeof(TValue) == typeof(decimal)) { decimal v = decimal.Parse(text, DecimalStyles, NumberFormatInfo.InvariantInfo); return Unsafe.As<decimal, TValue>(ref v); }
        if (typeof(TValue) == typeof(Guid)) { Guid v = new(text); return Unsafe.As<Guid, TValue>(ref v); }
        if (typeof(TValue) == typeof(DateTime)) { DateTime v = ScalarCalendar.ParseDateTime(text); return Unsafe.As<DateTime, TValue>(ref v); }
        if (typeof(TValue) == typeof(DateTimeOffset)) { DateTimeOffset v = ScalarCalendar.ParseDateTimeOffset(text); return Unsafe.As<DateTimeOffset, TValue>(ref v); }
        if (typeof(TValue) == typeof(TimeSpan)) { TimeSpan v = ScalarDuration.Parse(text); return Unsafe.As<TimeSpan, TValue>(ref v); }
        ThrowHelper.ThrowNotAScalarXmlValue(typeof(TValue));
        return default;
    }

    private static TValue ReadUnboxedAttributeValue<TValue>(CoreXmlReader reader) where TValue : struct
    {
        if (reader is XmlByteReader byteReader && byteReader.TryGetAttributeValueAsciiUtf8(out ReadOnlySpan<byte> rawUtf8))
        {
            ReadOnlySpan<byte> trimmed = Utf8XmlPrimitives.TrimXmlSpace(rawUtf8);
            if (!trimmed.IsEmpty && TryParseScalarUtf8(trimmed, out TValue fastVal))
                return fastVal;
        }
        return ParseScalarString<TValue>(reader.Value);
    }

    private static bool TryReadUnboxedValue<TValue>(CoreXmlReader reader, XmlSerializerOptions options, out TValue value)
        where TValue : struct
    {
        if (reader.HasAttributes)
        {
            string? nil = reader.GetAttribute("nil", XsiNamespace);
            if (nil is not null && Scalar.ParseBoolean(nil))
            {
                value = default;
                return false;
            }
            XmlSerializer.ValidateScalarElementAttributes(reader, options);
        }

        if (reader is XmlByteReader byteReader &&
            byteReader.TryPeekSimpleScalarElementUtf8(out ReadOnlySpan<byte> trimmed, out int closeTagEndPos) &&
            TryParseScalarUtf8(trimmed, out value))
        {
            byteReader.CommitSimpleScalarElement(closeTagEndPos);
            XmlSerializer.ThrowIfReaderFailed(reader);
            return true;
        }

        string text = reader.ReadElementContentAsString();
        XmlSerializer.ThrowIfReaderFailed(reader);
        value = ParseScalarString<TValue>(text);
        return true;
    }

    private sealed class NonNullableSlot<TOwner, TValue>(Func<TOwner, TValue> getter, Action<TOwner, TValue>? setter) : TypedScalarSlot
        where TOwner : class
        where TValue : struct
    {
        internal override bool TryWriteElement(
            CoreXmlWriter writer,
            object instance,
            XmlPropertyInfo prop,
            string memberNs,
            XmlSerializerOptions options,
            int depth,
            bool layoutContent,
            out bool wroteChild)
        {
            wroteChild = false;
            if (instance is not TOwner owner)
                return false;

            TValue val = getter(owner);
            XmlIgnoreCondition condition = prop.IgnoreCondition ?? options.DefaultIgnoreCondition;
            if (!prop.IsRequired)
            {
                if (condition == XmlIgnoreCondition.WhenWriting)
                    return true;
                if (condition == XmlIgnoreCondition.WhenWritingDefault && IsDefaultScalar(val))
                    return true;
            }

            if (depth + 1 >= options.MaxDepth)
                ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
            XmlSerializer.VerifySelectedEditionNameForSlot(prop.Name, options);
            if (layoutContent)
                XmlSerializer.WriteLayoutForSlot(writer, depth + 1, options);
            writer.WriteStartElement(prop.Name, memberNs);
            WriteScalarContent(writer, val);
            writer.WriteEndElement();
            wroteChild = true;
            return true;
        }

        internal override bool TryWriteAttribute(
            CoreXmlWriter writer,
            object instance,
            XmlPropertyInfo prop,
            XmlSerializerOptions options)
        {
            if (instance is not TOwner owner)
                return false;

            TValue val = getter(owner);
            XmlIgnoreCondition condition = prop.IgnoreCondition ?? options.DefaultIgnoreCondition;
            if (!prop.IsRequired)
            {
                if (condition == XmlIgnoreCondition.WhenWriting)
                    return true;
                if (condition == XmlIgnoreCondition.WhenWritingDefault && IsDefaultScalar(val))
                    return true;
            }

            WriteScalarAttribute(writer, prop, val);
            return true;
        }

        internal override bool TryReadElement(
            CoreXmlReader reader,
            object instance,
            XmlPropertyInfo prop,
            XmlSerializerOptions options)
        {
            if (setter is null || instance is not TOwner owner)
                return false;
            if (!TryReadUnboxedValue(reader, options, out TValue val))
                return false;
            setter(owner, val);
            return true;
        }

        internal override bool TryReadAttribute(
            CoreXmlReader reader,
            object instance,
            XmlPropertyInfo prop)
        {
            if (setter is null || instance is not TOwner owner)
                return false;
            setter(owner, ReadUnboxedAttributeValue<TValue>(reader));
            return true;
        }
    }

    private sealed class NullableSlot<TOwner, TValue>(Func<TOwner, TValue?> getter, Action<TOwner, TValue?>? setter) : TypedScalarSlot
        where TOwner : class
        where TValue : struct
    {
        internal override bool TryWriteElement(
            CoreXmlWriter writer,
            object instance,
            XmlPropertyInfo prop,
            string memberNs,
            XmlSerializerOptions options,
            int depth,
            bool layoutContent,
            out bool wroteChild)
        {
            wroteChild = false;
            if (instance is not TOwner owner || options.HasNamespacePrefixes)
                return false;

            TValue? val = getter(owner);
            XmlIgnoreCondition condition = prop.IgnoreCondition ?? options.DefaultIgnoreCondition;
            if (!prop.IsRequired && condition == XmlIgnoreCondition.WhenWriting)
                return true;

            if (!val.HasValue)
            {
                if (!prop.IsRequired && condition is XmlIgnoreCondition.WhenWritingDefault or XmlIgnoreCondition.WhenWritingNull)
                    return true;
                if (options.RespectNullableAnnotations && !prop.IsGetNullable &&
                    (prop.IsRequired || prop.IgnoreCondition is not null || !options.IgnoreNullValues))
                    ThrowHelper.ThrowXmlProcessingException($"Member '{prop.Name}' does not allow a null getter result.");
                if (!prop.IsRequired && (!prop.IsCollectionNullable || (prop.IgnoreCondition is null && options.IgnoreNullValues)))
                    return true;
                if (depth + 1 >= options.MaxDepth)
                    ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
                XmlSerializer.VerifySelectedEditionNameForSlot(prop.Name, options);
                if (layoutContent)
                    XmlSerializer.WriteLayoutForSlot(writer, depth + 1, options);
                writer.WriteStartElement(prop.Name, memberNs);
                writer.WriteAttributeString("xsi", "nil", XsiNamespace, "true");
                writer.WriteEndElement();
                wroteChild = true;
                return true;
            }

            if (depth + 1 >= options.MaxDepth)
                ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
            XmlSerializer.VerifySelectedEditionNameForSlot(prop.Name, options);
            if (layoutContent)
                XmlSerializer.WriteLayoutForSlot(writer, depth + 1, options);
            writer.WriteStartElement(prop.Name, memberNs);
            WriteScalarContent(writer, val.Value);
            writer.WriteEndElement();
            wroteChild = true;
            return true;
        }

        internal override bool TryWriteAttribute(
            CoreXmlWriter writer,
            object instance,
            XmlPropertyInfo prop,
            XmlSerializerOptions options)
        {
            if (instance is not TOwner owner)
                return false;

            TValue? val = getter(owner);
            XmlIgnoreCondition condition = prop.IgnoreCondition ?? options.DefaultIgnoreCondition;
            if (!prop.IsRequired && condition == XmlIgnoreCondition.WhenWriting)
                return true;

            if (!val.HasValue)
            {
                if (!prop.IsRequired && condition is XmlIgnoreCondition.WhenWritingDefault or XmlIgnoreCondition.WhenWritingNull)
                    return true;
                if (options.RespectNullableAnnotations && !prop.IsGetNullable && prop.IsRequired)
                    ThrowHelper.ThrowXmlProcessingException($"Member '{prop.Name}' does not allow a null getter result.");
                if (prop.IsRequired)
                    ThrowHelper.ThrowXmlProcessingException($"Required attribute '{prop.Name}' is null.");
                return true;
            }

            WriteScalarAttribute(writer, prop, val.Value);
            return true;
        }

        internal override bool TryReadElement(
            CoreXmlReader reader,
            object instance,
            XmlPropertyInfo prop,
            XmlSerializerOptions options)
        {
            if (setter is null || instance is not TOwner owner)
                return false;
            if (!TryReadUnboxedValue(reader, options, out TValue val))
                return false;
            setter(owner, val);
            return true;
        }

        internal override bool TryReadAttribute(
            CoreXmlReader reader,
            object instance,
            XmlPropertyInfo prop)
        {
            if (setter is null || instance is not TOwner owner)
                return false;
            setter(owner, ReadUnboxedAttributeValue<TValue>(reader));
            return true;
        }
    }
}
