using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text;
using CoreXml.Internal.Reader;
using CoreXml.Internal.Writer;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Internal;

/// <summary>
/// Typed, non-boxing property and field read/write slot used by the general <see cref="XmlSerializer"/> path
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
    [UnconditionalSuppressMessage("Trimming", "IL2081", Justification = "TValue is restricted to built-in primitive/enum types checked by IsSupportedFastScalarValueType; guarded by RuntimeFeature.IsDynamicCodeSupported.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported; boxed general path handles NativeAOT.")]
    internal static TypedScalarSlot? TryCreate(XmlPropertyInfo prop)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported)
            return null;
        if (!prop.IsScalar)
            return null;
        if (prop.Kind == XmlMemberKind.Attribute &&
            string.Equals(prop.Name, "space", StringComparison.Ordinal) &&
            string.Equals(prop.NamespaceUri, "http://www.w3.org/XML/1998/namespace", StringComparison.Ordinal))
            return null;

        Type? ownerType = null;
        MethodInfo? getMethod = null;
        MethodInfo? setMethod = null;
        FieldInfo? clrField = null;

        if (prop.ClrField is { IsStatic: false, IsLiteral: false, DeclaringType: { IsClass: true, IsGenericTypeDefinition: false } fieldOwner } directField)
        {
            ownerType = fieldOwner;
            clrField = directField;
        }
        else if (prop.ClrProperty is { DeclaringType: { IsClass: true, IsGenericTypeDefinition: false } propOwner, GetMethod: { IsStatic: false } gm })
        {
            if (gm.GetParameters().Length != 0 || gm.ReturnType != prop.PropertyType)
                return null;
            if (!gm.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) ||
                (gm.IsVirtual && !gm.IsFinal && !propOwner.IsSealed))
                return null;
            ownerType = propOwner;
            getMethod = gm;

            if (prop.Set is not null && prop.ClrProperty.SetMethod is { IsStatic: false } sm &&
                sm.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) &&
                (!sm.IsVirtual || sm.IsFinal || propOwner.IsSealed) &&
                sm.GetParameters() is [{ ParameterType: var paramType }] && paramType == prop.PropertyType)
            {
                setMethod = sm;
            }
        }
        else
        {
            return null;
        }

        try
        {
            if (prop.PropertyType == typeof(string))
            {
                MethodInfo strFactory = typeof(TypedScalarSlot)
                    .GetMethod(nameof(CreateStringSlot), BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(ownerType);
                return (TypedScalarSlot?)strFactory.Invoke(null, [getMethod, setMethod, clrField, prop.Set is not null]);
            }

            if (prop.PropertyType == typeof(byte[]))
            {
                MethodInfo bytesFactory = typeof(TypedScalarSlot)
                    .GetMethod(nameof(CreateByteArraySlot), BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(ownerType);
                return (TypedScalarSlot?)bytesFactory.Invoke(null, [getMethod, setMethod, clrField, prop.Set is not null]);
            }

            if (!prop.PropertyType.IsValueType)
                return null;

            Type actualType = prop.ActualType;
            if (!IsSupportedFastScalarValueType(actualType))
                return null;

            MethodInfo factory = (prop.IsNullableValueType
                ? typeof(TypedScalarSlot).GetMethod(nameof(CreateNullable), BindingFlags.NonPublic | BindingFlags.Static)!
                : typeof(TypedScalarSlot).GetMethod(nameof(CreateNonNullable), BindingFlags.NonPublic | BindingFlags.Static)!)
                .MakeGenericMethod(ownerType, actualType);
            return (TypedScalarSlot?)factory.Invoke(null, [getMethod, setMethod, clrField, prop.Set is not null]);
        }
        catch
        {
            return null;
        }
    }

    internal static bool IsSupportedFastScalarValueType(Type t) =>
        t == typeof(bool) || t == typeof(byte) || t == typeof(sbyte) ||
        t == typeof(short) || t == typeof(ushort) || t == typeof(int) ||
        t == typeof(uint) || t == typeof(long) || t == typeof(ulong) ||
        t == typeof(float) || t == typeof(double) || t == typeof(decimal) ||
        t == typeof(Guid) || t == typeof(DateTime) || t == typeof(DateTimeOffset) ||
        t == typeof(TimeSpan) || t == typeof(char) || t == typeof(Half) ||
        t == typeof(Int128) || t == typeof(UInt128) || t == typeof(DateOnly) ||
        t == typeof(TimeOnly) || t == typeof(XmlHexBinary) ||
        t == typeof(IPNetwork) || t == typeof(Complex) ||
        (t.IsEnum && !t.IsDefined(typeof(XmlConverterAttribute), inherit: false) &&
         (Scalar.TryIsFastPathEligibleEnum(t) || Scalar.TryIsExtendedFastPathEnum(t)));

    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported in TryCreate.")]
    private static Func<TOwner, TValue> BindGetter<TOwner, TValue>(MethodInfo? getter, FieldInfo? field)
        where TOwner : class
    {
        if (getter is { IsPublic: true })
            return getter.CreateDelegate<Func<TOwner, TValue>>();

        var dm = new DynamicMethod(
            "StxSlotGet_" + (field?.Name ?? getter!.Name),
            typeof(TValue),
            [typeof(TOwner)],
            typeof(TypedScalarSlot).Module,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        if (field is not null) il.Emit(OpCodes.Ldfld, field);
        else il.Emit(OpCodes.Callvirt, getter!);
        il.Emit(OpCodes.Ret);
        return dm.CreateDelegate<Func<TOwner, TValue>>();
    }

    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Guarded by RuntimeFeature.IsDynamicCodeSupported in TryCreate.")]
    private static Action<TOwner, TValue>? BindSetter<TOwner, TValue>(MethodInfo? setter, FieldInfo? field, bool canSet)
        where TOwner : class
    {
        if (!canSet) return null;
        if (setter is { IsPublic: true })
            return setter.CreateDelegate<Action<TOwner, TValue>>();
        if (setter is null && (field is null || field.IsInitOnly))
            return null;

        var dm = new DynamicMethod(
            "StxSlotSet_" + (field?.Name ?? setter!.Name),
            typeof(void),
            [typeof(TOwner), typeof(TValue)],
            typeof(TypedScalarSlot).Module,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        if (field is not null) il.Emit(OpCodes.Stfld, field);
        else il.Emit(OpCodes.Callvirt, setter!);
        il.Emit(OpCodes.Ret);
        return dm.CreateDelegate<Action<TOwner, TValue>>();
    }

    private static StringSlot<TOwner> CreateStringSlot<TOwner>(MethodInfo? getter, MethodInfo? setter, FieldInfo? field, bool canSet)
        where TOwner : class =>
        new(BindGetter<TOwner, string?>(getter, field), BindSetter<TOwner, string?>(setter, field, canSet));

    private static ByteArraySlot<TOwner> CreateByteArraySlot<TOwner>(MethodInfo? getter, MethodInfo? setter, FieldInfo? field, bool canSet)
        where TOwner : class =>
        new(BindGetter<TOwner, byte[]?>(getter, field), BindSetter<TOwner, byte[]?>(setter, field, canSet));

    private static NonNullableSlot<TOwner, TValue> CreateNonNullable<TOwner, TValue>(MethodInfo? getter, MethodInfo? setter, FieldInfo? field, bool canSet)
        where TOwner : class
        where TValue : struct =>
        new(BindGetter<TOwner, TValue>(getter, field), BindSetter<TOwner, TValue>(setter, field, canSet));

    private static NullableSlot<TOwner, TValue> CreateNullable<TOwner, TValue>(MethodInfo? getter, MethodInfo? setter, FieldInfo? field, bool canSet)
        where TOwner : class
        where TValue : struct =>
        new(BindGetter<TOwner, TValue?>(getter, field), BindSetter<TOwner, TValue?>(setter, field, canSet));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsDefaultScalar<TValue>(TValue value) where TValue : struct
    {
        if (typeof(TValue) == typeof(bool)) return !(bool)(object)value;
        if (typeof(TValue) == typeof(byte)) return (byte)(object)value == 0;
        if (typeof(TValue) == typeof(sbyte)) return (sbyte)(object)value == 0;
        if (typeof(TValue) == typeof(short)) return (short)(object)value == 0;
        if (typeof(TValue) == typeof(ushort)) return (ushort)(object)value == 0;
        if (typeof(TValue) == typeof(int)) return (int)(object)value == 0;
        if (typeof(TValue) == typeof(uint)) return (uint)(object)value == 0;
        if (typeof(TValue) == typeof(long)) return (long)(object)value == 0;
        if (typeof(TValue) == typeof(ulong)) return (ulong)(object)value == 0;
        if (typeof(TValue) == typeof(float)) return (float)(object)value == 0f;
        if (typeof(TValue) == typeof(double)) return (double)(object)value == 0d;
        if (typeof(TValue) == typeof(decimal)) return (decimal)(object)value == 0m;
        if (typeof(TValue) == typeof(Guid)) return (Guid)(object)value == Guid.Empty;
        if (typeof(TValue) == typeof(DateTime)) return (DateTime)(object)value == default;
        if (typeof(TValue) == typeof(DateTimeOffset)) return (DateTimeOffset)(object)value == default;
        if (typeof(TValue) == typeof(TimeSpan)) return (TimeSpan)(object)value == TimeSpan.Zero;
        if (typeof(TValue) == typeof(char)) return (char)(object)value == '\0';
        if (typeof(TValue) == typeof(Half)) return (Half)(object)value == default;
        if (typeof(TValue) == typeof(Int128)) return (Int128)(object)value == Int128.Zero;
        if (typeof(TValue) == typeof(UInt128)) return (UInt128)(object)value == UInt128.Zero;
        if (typeof(TValue) == typeof(DateOnly)) return (DateOnly)(object)value == default;
        if (typeof(TValue) == typeof(TimeOnly)) return (TimeOnly)(object)value == default;
        if (typeof(TValue) == typeof(XmlHexBinary)) return ((XmlHexBinary)(object)value).Bytes.IsEmpty;
        if (typeof(TValue) == typeof(IPNetwork)) return ((IPNetwork)(object)value).Equals(default);
        if (typeof(TValue) == typeof(Complex)) { Complex cx = (Complex)(object)value; return cx.Real == 0.0 && cx.Imaginary == 0.0; }
        return EqualityComparer<TValue>.Default.Equals(value, default);
    }

    internal static void WriteScalarUtf8ToBuffer<TValue>(ref FastUtf8Buffer sb, TValue value) where TValue : struct
    {
        if (typeof(TValue) == typeof(bool)) sb.Write((bool)(object)value ? "true"u8 : "false"u8);
        else if (typeof(TValue) == typeof(byte)) sb.WriteFormat((byte)(object)value);
        else if (typeof(TValue) == typeof(sbyte)) sb.WriteFormat((sbyte)(object)value);
        else if (typeof(TValue) == typeof(short)) sb.WriteFormat((short)(object)value);
        else if (typeof(TValue) == typeof(ushort)) sb.WriteFormat((ushort)(object)value);
        else if (typeof(TValue) == typeof(int)) sb.WriteFormat((int)(object)value);
        else if (typeof(TValue) == typeof(uint)) sb.WriteFormat((uint)(object)value);
        else if (typeof(TValue) == typeof(long)) sb.WriteFormat((long)(object)value);
        else if (typeof(TValue) == typeof(ulong)) sb.WriteFormat((ulong)(object)value);
        else if (typeof(TValue) == typeof(float)) sb.WriteFormat((float)(object)value);
        else if (typeof(TValue) == typeof(double)) sb.WriteFormat((double)(object)value);
        else if (typeof(TValue) == typeof(decimal)) sb.WriteFormat((decimal)(object)value);
        else if (typeof(TValue) == typeof(Guid)) sb.WriteFormat((Guid)(object)value);
        else if (typeof(TValue) == typeof(DateTime)) sb.WriteFormat((DateTime)(object)value);
        else if (typeof(TValue) == typeof(DateTimeOffset)) sb.WriteFormat((DateTimeOffset)(object)value);
        else if (typeof(TValue) == typeof(TimeSpan)) sb.WriteFormat((TimeSpan)(object)value);
        else if (typeof(TValue) == typeof(char)) sb.WriteFormat((char)(object)value);
        else if (typeof(TValue) == typeof(Half)) sb.WriteFormat((Half)(object)value);
        else if (typeof(TValue) == typeof(Int128)) sb.WriteFormat((Int128)(object)value);
        else if (typeof(TValue) == typeof(UInt128)) sb.WriteFormat((UInt128)(object)value);
        else if (typeof(TValue) == typeof(DateOnly)) sb.WriteFormat((DateOnly)(object)value);
        else if (typeof(TValue) == typeof(TimeOnly)) sb.WriteFormat((TimeOnly)(object)value);
        else if (typeof(TValue) == typeof(XmlHexBinary)) sb.WriteHex(((XmlHexBinary)(object)value).Bytes);
        else if (typeof(TValue) == typeof(IPNetwork))
        {
            Span<byte> dst = sb.GetSpan(ScalarExtended.MaxIPNetworkLength);
            if (ScalarExtended.TryFormatIPNetworkAsciiUtf8((IPNetwork)(object)value, dst, out int written))
                sb.Advance(written);
            else
                sb.WriteBytes(Encoding.UTF8.GetBytes(ScalarExtended.FormatIPNetwork((IPNetwork)(object)value)));
        }
        else if (typeof(TValue) == typeof(Complex))
        {
            Span<byte> dst = sb.GetSpan(ScalarExtended.MaxComplexLength);
            if (ScalarExtended.TryFormatComplexAsciiUtf8((Complex)(object)value, dst, out int written))
                sb.Advance(written);
            else
                sb.WriteBytes(Encoding.UTF8.GetBytes(ScalarExtended.FormatComplex((Complex)(object)value)));
        }
        else if (typeof(TValue).IsEnum) Scalar.WriteAllEnumUtf8(ref sb, value);
    }

    private static int FormatAsciiUtf8<TValue>(TValue value, Span<byte> dst) where TValue : struct
    {
        if (typeof(TValue) == typeof(bool))
        {
            ReadOnlySpan<byte> literal = (bool)(object)value ? "true"u8 : "false"u8;
            literal.CopyTo(dst);
            return literal.Length;
        }
        if (typeof(TValue) == typeof(byte)) { Utf8Formatter.TryFormat((byte)(object)value, dst, out int w); return w; }
        if (typeof(TValue) == typeof(sbyte)) { Utf8Formatter.TryFormat((sbyte)(object)value, dst, out int w); return w; }
        if (typeof(TValue) == typeof(short)) { Utf8Formatter.TryFormat((short)(object)value, dst, out int w); return w; }
        if (typeof(TValue) == typeof(ushort)) { Utf8Formatter.TryFormat((ushort)(object)value, dst, out int w); return w; }
        if (typeof(TValue) == typeof(int)) { Utf8Formatter.TryFormat((int)(object)value, dst, out int w); return w; }
        if (typeof(TValue) == typeof(uint)) { Utf8Formatter.TryFormat((uint)(object)value, dst, out int w); return w; }
        if (typeof(TValue) == typeof(long)) { Utf8Formatter.TryFormat((long)(object)value, dst, out int w); return w; }
        if (typeof(TValue) == typeof(ulong)) { Utf8Formatter.TryFormat((ulong)(object)value, dst, out int w); return w; }
        if (typeof(TValue) == typeof(float))
        {
            float f = (float)(object)value;
            if (float.IsNegativeInfinity(f)) { "-INF"u8.CopyTo(dst); return 4; }
            if (float.IsPositiveInfinity(f)) { "INF"u8.CopyTo(dst); return 3; }
            if (f == 0 && float.IsNegative(f)) { "-0"u8.CopyTo(dst); return 2; }
            f.TryFormat(dst, out int w, "R", NumberFormatInfo.InvariantInfo);
            return w;
        }
        if (typeof(TValue) == typeof(double))
        {
            double d = (double)(object)value;
            if (double.IsNegativeInfinity(d)) { "-INF"u8.CopyTo(dst); return 4; }
            if (double.IsPositiveInfinity(d)) { "INF"u8.CopyTo(dst); return 3; }
            if (d == 0 && double.IsNegative(d)) { "-0"u8.CopyTo(dst); return 2; }
            d.TryFormat(dst, out int w, "R", NumberFormatInfo.InvariantInfo);
            return w;
        }
        if (typeof(TValue) == typeof(decimal))
        {
            ((decimal)(object)value).TryFormat(dst, out int w, default, NumberFormatInfo.InvariantInfo);
            return w;
        }
        if (typeof(TValue) == typeof(Guid)) { Utf8Formatter.TryFormat((Guid)(object)value, dst, out int w); return w; }
        if (typeof(TValue) == typeof(DateTime)) return FastUtf8Buffer.FormatDateTime(dst, (DateTime)(object)value);
        if (typeof(TValue) == typeof(DateTimeOffset)) return FastUtf8Buffer.FormatDateTimeOffset(dst, (DateTimeOffset)(object)value);
        if (typeof(TValue) == typeof(TimeSpan)) return FastUtf8Buffer.FormatTimeSpan(dst, (TimeSpan)(object)value);
        if (typeof(TValue) == typeof(char)) { Utf8Formatter.TryFormat((char)(object)value, dst, out int w); return w; }
        if (typeof(TValue) == typeof(Half))
        {
            Half h = (Half)(object)value;
            if (Half.IsNegativeInfinity(h)) { "-INF"u8.CopyTo(dst); return 4; }
            if (Half.IsPositiveInfinity(h)) { "INF"u8.CopyTo(dst); return 3; }
            if (h == default && Half.IsNegative(h)) { "-0"u8.CopyTo(dst); return 2; }
            h.TryFormat(dst, out int w, "R", NumberFormatInfo.InvariantInfo);
            return w;
        }
        if (typeof(TValue) == typeof(Int128)) { ((Int128)(object)value).TryFormat(dst, out int w, default, NumberFormatInfo.InvariantInfo); return w; }
        if (typeof(TValue) == typeof(UInt128)) { ((UInt128)(object)value).TryFormat(dst, out int w, default, NumberFormatInfo.InvariantInfo); return w; }
        if (typeof(TValue) == typeof(DateOnly)) { ((DateOnly)(object)value).TryFormat(dst, out int w, "yyyy-MM-dd", CultureInfo.InvariantCulture); return w; }
        if (typeof(TValue) == typeof(TimeOnly)) return FastUtf8Buffer.FormatTimeOnly(dst, (TimeOnly)(object)value);
        if (typeof(TValue) == typeof(IPNetwork)) return ScalarExtended.TryFormatIPNetworkAsciiUtf8((IPNetwork)(object)value, dst, out int w) ? w : -1;
        if (typeof(TValue) == typeof(Complex)) return ScalarExtended.TryFormatComplexAsciiUtf8((Complex)(object)value, dst, out int w) ? w : -1;
        return -1;
    }

    private static void WriteScalarContent<TValue>(CoreXmlWriter writer, TValue value) where TValue : struct
    {
        if (typeof(TValue).IsEnum)
        {
            string unescaped = Scalar.FormatUnboxedEnumForWriter(value, out ReadOnlySpan<byte> safeAsciiUtf8);
            if (!safeAsciiUtf8.IsEmpty && writer is CoreUtf8XmlWriter feEnumWriter)
            {
                feEnumWriter.WriteValidatedAscii(safeAsciiUtf8);
                return;
            }
            if (unescaped.Length > 0)
                writer.WriteString(unescaped);
            return;
        }

        if (writer is CoreUtf8XmlWriter feWriter &&
            typeof(TValue) != typeof(XmlHexBinary))
        {
            StackBuffer64<byte> bufStorage = default;
            Span<byte> buf = bufStorage.AsSpan();
            int written = FormatAsciiUtf8(value, buf);
            if (written > 0)
            {
                feWriter.WriteValidatedAscii(buf[..written]);
                return;
            }
        }

        if (typeof(TValue) == typeof(int)) { writer.WriteValue((int)(object)value); return; }
        if (typeof(TValue) == typeof(long)) { writer.WriteValue((long)(object)value); return; }
        if (typeof(TValue) == typeof(bool)) { writer.WriteValue((bool)(object)value); return; }
        if (typeof(TValue) == typeof(decimal)) { writer.WriteValue((decimal)(object)value); return; }

        StackBuffer128<byte> sbInitStorage = default;
        Span<byte> sbInit = sbInitStorage.AsSpan();
        var sb = new FastUtf8Buffer(sbInit, zeroInitialBufferOnDispose: true);
        try
        {
            WriteScalarUtf8ToBuffer(ref sb, value);
            if (sb.Length > 0)
                writer.WriteString(sb.ToUtf16String());
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static void WriteScalarAttribute<TValue>(CoreXmlWriter writer, XmlPropertyInfo prop, TValue value) where TValue : struct
    {
        if (typeof(TValue) == typeof(bool))
        {
            writer.WriteAttributeString(prop.Name, prop.NamespaceUri, (bool)(object)value ? "true" : "false");
            return;
        }
        if (typeof(TValue).IsEnum)
        {
            string unescaped = Scalar.FormatUnboxedEnumForWriter(value, out _);
            writer.WriteAttributeString(prop.Name, prop.NamespaceUri, unescaped);
            return;
        }
        if (typeof(TValue) != typeof(XmlHexBinary))
        {
            StackBuffer64<byte> bufStorage = default;
            Span<byte> buf = bufStorage.AsSpan();
            int written = FormatAsciiUtf8(value, buf);
            if (written >= 0)
            {
                writer.WriteAttributeString(prop.Name, prop.NamespaceUri, Encoding.ASCII.GetString(buf[..written]));
                return;
            }
        }

        StackBuffer128<byte> sbInitStorage = default;
        Span<byte> sbInit = sbInitStorage.AsSpan();
        var sb = new FastUtf8Buffer(sbInit, zeroInitialBufferOnDispose: true);
        try
        {
            WriteScalarUtf8ToBuffer(ref sb, value);
            string formatted = sb.ToUtf16String();
            writer.WriteAttributeString(prop.Name, prop.NamespaceUri, formatted);
        }
        finally
        {
            sb.Dispose();
        }
    }

    internal static bool TryParseScalarUtf8<TValue>(ReadOnlySpan<byte> trimmed, out TValue value) where TValue : struct
    {
        if (typeof(TValue) == typeof(bool)) { bool ok = XmlScalar.TryParseBoolean(trimmed, out bool v); value = (TValue)(object)v; return ok; }
        if (typeof(TValue) == typeof(byte)) { byte v = 0; bool ok = !trimmed.IsEmpty && trimmed[0] != (byte)'+' && Utf8Parser.TryParse(trimmed, out v, out int c) && c == trimmed.Length; value = (TValue)(object)v; return ok; }
        if (typeof(TValue) == typeof(sbyte)) { bool ok = Utf8Parser.TryParse(trimmed, out sbyte v, out int c) && c == trimmed.Length; value = (TValue)(object)v; return ok; }
        if (typeof(TValue) == typeof(short)) { bool ok = Utf8Parser.TryParse(trimmed, out short v, out int c) && c == trimmed.Length; value = (TValue)(object)v; return ok; }
        if (typeof(TValue) == typeof(ushort)) { ushort v = 0; bool ok = !trimmed.IsEmpty && trimmed[0] != (byte)'+' && Utf8Parser.TryParse(trimmed, out v, out int c) && c == trimmed.Length; value = (TValue)(object)v; return ok; }
        if (typeof(TValue) == typeof(int)) { bool ok = Utf8Parser.TryParse(trimmed, out int v, out int c) && c == trimmed.Length; value = (TValue)(object)v; return ok; }
        if (typeof(TValue) == typeof(uint)) { uint v = 0; bool ok = !trimmed.IsEmpty && trimmed[0] != (byte)'+' && Utf8Parser.TryParse(trimmed, out v, out int c) && c == trimmed.Length; value = (TValue)(object)v; return ok; }
        if (typeof(TValue) == typeof(long)) { bool ok = Utf8Parser.TryParse(trimmed, out long v, out int c) && c == trimmed.Length; value = (TValue)(object)v; return ok; }
        if (typeof(TValue) == typeof(ulong)) { ulong v = 0; bool ok = !trimmed.IsEmpty && trimmed[0] != (byte)'+' && Utf8Parser.TryParse(trimmed, out v, out int c) && c == trimmed.Length; value = (TValue)(object)v; return ok; }
        if (typeof(TValue) == typeof(float)) { bool ok = XmlScalar.TryParseSingle(trimmed, out float v); value = (TValue)(object)v; return ok; }
        if (typeof(TValue) == typeof(double)) { bool ok = XmlScalar.TryParseDouble(trimmed, out double v); value = (TValue)(object)v; return ok; }
        if (typeof(TValue) == typeof(decimal)) { bool ok = XmlScalar.TryParseDecimal(trimmed, out decimal v); value = (TValue)(object)v; return ok; }
        if (typeof(TValue) == typeof(DateTime)) { bool ok = ScalarCalendar.TryParseDateTimeUtf8(trimmed, out DateTime v); value = (TValue)(object)v; return ok; }
        if (typeof(TValue) == typeof(DateTimeOffset)) { bool ok = ScalarCalendar.TryParseDateTimeOffsetUtf8(trimmed, out DateTimeOffset v); value = (TValue)(object)v; return ok; }
        if (typeof(TValue) == typeof(TimeSpan)) { bool ok = ScalarDuration.TryParseUtf8(trimmed, out TimeSpan v); value = (TValue)(object)v; return ok; }
        if (typeof(TValue) == typeof(DateOnly)) { bool ok = XmlScalar.TryParseDateOnly(trimmed, out DateOnly v); value = (TValue)(object)v; return ok; }
        if (typeof(TValue) == typeof(TimeOnly)) { bool ok = ScalarCalendar.TryParseTimeOnlyUtf8(trimmed, out TimeOnly v); value = (TValue)(object)v; return ok; }
        if (typeof(TValue) == typeof(Half))
        {
            if (!trimmed.Contains((byte)0) && FastXmlReader.TryParseHalfUtf8(trimmed, out Half v))
            {
                value = (TValue)(object)v;
                return true;
            }
            value = default;
            return false;
        }
        if (typeof(TValue) == typeof(Int128))
        {
            if (!trimmed.Contains((byte)0) && Int128.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out Int128 v))
            {
                value = (TValue)(object)v;
                return true;
            }
            value = default;
            return false;
        }
        if (typeof(TValue) == typeof(UInt128))
        {
            if (!trimmed.Contains((byte)0) && UInt128.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out UInt128 v))
            {
                value = (TValue)(object)v;
                return true;
            }
            value = default;
            return false;
        }
        if (typeof(TValue) == typeof(XmlHexBinary))
        {
            if (FastXmlReader.TryDecodeHexUtf8(trimmed, out byte[] bytes))
            {
                value = (TValue)(object)new XmlHexBinary(bytes);
                return true;
            }
            value = default;
            return false;
        }
        if (typeof(TValue) == typeof(IPNetwork))
        {
            if (ScalarExtended.TryParseIPNetworkUtf8(trimmed, out IPNetwork net))
            {
                value = (TValue)(object)net;
                return true;
            }
            value = default;
            return false;
        }
        if (typeof(TValue) == typeof(Complex))
        {
            if (ScalarExtended.TryParseComplexUtf8(trimmed, out Complex cx))
            {
                value = (TValue)(object)cx;
                return true;
            }
            value = default;
            return false;
        }
        if (typeof(TValue) == typeof(char))
        {
            if (!trimmed.IsEmpty && trimmed[0] != (byte)'+' && Utf8Parser.TryParse(trimmed, out ushort us, out int c) && c == trimmed.Length)
            {
                value = (TValue)(object)(char)us;
                return true;
            }
            value = default;
            return false;
        }
        if (typeof(TValue).IsEnum)
        {
            return Scalar.TryParseAllEnumUtf8(trimmed, out value);
        }
        if (typeof(TValue) == typeof(Guid))
        {
            if (Utf8Parser.TryParse(trimmed, out Guid g, out int c) && c == trimmed.Length)
            {
                value = (TValue)(object)g;
                return true;
            }
            if (trimmed.Length == 32 && Utf8Parser.TryParse(trimmed, out g, out c, 'N') && c == trimmed.Length)
            {
                value = (TValue)(object)g;
                return true;
            }
        }
        value = default;
        return false;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2091", Justification = "TypedScalarSlot and fast string-dictionary slots are only bound when RuntimeFeature.IsDynamicCodeSupported is true, and enum contracts are pre-cached during eligibility inspection.")]
    internal static TValue ParseScalarString<TValue>(string text) where TValue : struct
    {
        if (typeof(TValue) == typeof(bool)) return (TValue)(object)Scalar.ParseBoolean(text);
        if (typeof(TValue) == typeof(byte)) return (TValue)(object)Scalar.ParseByte(text);
        if (typeof(TValue) == typeof(sbyte)) return (TValue)(object)Scalar.ParseSByte(text);
        if (typeof(TValue) == typeof(short)) return (TValue)(object)Scalar.ParseInt16(text);
        if (typeof(TValue) == typeof(ushort)) return (TValue)(object)Scalar.ParseUInt16(text);
        if (typeof(TValue) == typeof(int)) return (TValue)(object)Scalar.ParseInt32(text);
        if (typeof(TValue) == typeof(uint)) return (TValue)(object)Scalar.ParseUInt32(text);
        if (typeof(TValue) == typeof(long)) return (TValue)(object)Scalar.ParseInt64(text);
        if (typeof(TValue) == typeof(ulong)) return (TValue)(object)Scalar.ParseUInt64(text);
        if (typeof(TValue) == typeof(float)) return (TValue)(object)Scalar.ParseSingle(text);
        if (typeof(TValue) == typeof(double)) return (TValue)(object)Scalar.ParseDouble(text);
        if (typeof(TValue) == typeof(decimal)) return (TValue)(object)Scalar.ParseDecimal(text);
        if (typeof(TValue) == typeof(Guid)) return (TValue)(object)Scalar.ParseGuid(text);
        if (typeof(TValue) == typeof(DateTime)) return (TValue)(object)ScalarCalendar.ParseDateTime(text);
        if (typeof(TValue) == typeof(DateTimeOffset)) return (TValue)(object)ScalarCalendar.ParseDateTimeOffset(text);
        if (typeof(TValue) == typeof(TimeSpan)) return (TValue)(object)ScalarDuration.Parse(text);
        if (typeof(TValue) == typeof(char)) return (TValue)(object)(char)Scalar.ParseUInt16(text);
        if (typeof(TValue) == typeof(Half)) return (TValue)(object)Scalar.ParseHalf(text);
        if (typeof(TValue) == typeof(Int128)) return (TValue)(object)Scalar.Parse<Int128>(text);
        if (typeof(TValue) == typeof(UInt128)) return (TValue)(object)Scalar.Parse<UInt128>(text);
        if (typeof(TValue) == typeof(DateOnly)) return (TValue)(object)Scalar.ParseDateOnly(text);
        if (typeof(TValue) == typeof(TimeOnly)) return (TValue)(object)ScalarCalendar.ParseTimeOnly(text);
        if (typeof(TValue) == typeof(XmlHexBinary)) return (TValue)(object)Scalar.Parse<XmlHexBinary>(text);
        if (typeof(TValue) == typeof(IPNetwork)) return (TValue)(object)ScalarExtended.ParseIPNetwork(text);
        if (typeof(TValue) == typeof(Complex)) return (TValue)(object)ScalarExtended.ParseComplex(text);
        if (typeof(TValue).IsEnum) { return Scalar.Parse<TValue>(text); }
        ThrowHelper.ThrowNotAScalarXmlValue(typeof(TValue));
        return default;
    }

    private static TValue ReadUnboxedAttributeValue<TValue>(CoreXmlReader reader) where TValue : struct
    {
        if (reader is Utf8CoreXmlReader byteReader && byteReader.TryGetAttributeValueAsciiUtf8(out ReadOnlySpan<byte> rawUtf8))
        {
            if (typeof(TValue).IsEnum)
            {
                if (!rawUtf8.IsEmpty && TryParseScalarUtf8(rawUtf8, out TValue fastEnum))
                    return fastEnum;
            }
            else
            {
                ReadOnlySpan<byte> trimmed = Utf8XmlPrimitives.TrimXmlSpace(rawUtf8);
                if (!trimmed.IsEmpty && TryParseScalarUtf8(trimmed, out TValue fastVal))
                    return fastVal;
            }
        }
        return ParseScalarString<TValue>(reader.Value);
    }

    internal static bool TryReadUnboxedValue<TValue>(CoreXmlReader reader, XmlSerializerOptions options, out TValue value)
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

        if (!typeof(TValue).IsEnum &&
            reader is Utf8CoreXmlReader byteReader &&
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

    private sealed class StringSlot<TOwner>(Func<TOwner, string?> getter, Action<TOwner, string?>? setter) : TypedScalarSlot
        where TOwner : class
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

            string? val = getter(owner);
            XmlIgnoreCondition condition = prop.IgnoreCondition ?? options.DefaultIgnoreCondition;
            if (!prop.IsRequired && condition == XmlIgnoreCondition.WhenWriting)
                return true;

            if (val is null)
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
            if (val.Length > 0)
                writer.WriteString(val);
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

            string? val = getter(owner);
            XmlIgnoreCondition condition = prop.IgnoreCondition ?? options.DefaultIgnoreCondition;
            if (!prop.IsRequired && condition == XmlIgnoreCondition.WhenWriting)
                return true;

            if (val is null)
            {
                if (!prop.IsRequired && condition is XmlIgnoreCondition.WhenWritingDefault or XmlIgnoreCondition.WhenWritingNull)
                    return true;
                if (options.RespectNullableAnnotations && !prop.IsGetNullable && prop.IsRequired)
                    ThrowHelper.ThrowXmlProcessingException($"Member '{prop.Name}' does not allow a null getter result.");
                if (prop.IsRequired)
                    ThrowHelper.ThrowXmlProcessingException($"Required attribute '{prop.Name}' is null.");
                return true;
            }

            // xml:space requires NormalizeAttributeText validation in XmlSerializer.Write.
            if (string.Equals(prop.Name, "space", StringComparison.Ordinal) &&
                string.Equals(prop.NamespaceUri, "http://www.w3.org/XML/1998/namespace", StringComparison.Ordinal))
                return false;
            writer.WriteAttributeString(prop.Name, prop.NamespaceUri, val);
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

            if (reader.HasAttributes)
            {
                string? nil = reader.GetAttribute("nil", XsiNamespace);
                if (nil is not null && Scalar.ParseBoolean(nil))
                    return false; // Let general Assign handle nil + RespectNullableAnnotations + PreservesReferences checks.
                if (options.PreservesReferences)
                    return false;
                XmlSerializer.ValidateScalarElementAttributes(reader, options);
            }

            if (reader is Utf8CoreXmlReader byteReader && byteReader.TryReadSimpleStringElementUtf8(out string fastStr))
            {
                XmlSerializer.ThrowIfReaderFailed(reader);
                setter(owner, fastStr);
                return true;
            }

            string text = reader.ReadElementContentAsString();
            XmlSerializer.ThrowIfReaderFailed(reader);
            setter(owner, text);
            return true;
        }

        internal override bool TryReadAttribute(
            CoreXmlReader reader,
            object instance,
            XmlPropertyInfo prop)
        {
            if (setter is null || instance is not TOwner owner)
                return false;
            setter(owner, reader.Value);
            return true;
        }
    }

    private sealed class ByteArraySlot<TOwner>(Func<TOwner, byte[]?> getter, Action<TOwner, byte[]?>? setter) : TypedScalarSlot
        where TOwner : class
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
            if (instance is not TOwner owner || options.HasNamespacePrefixes || options.XopResolver is not null || writer.XopResolver is not null)
                return false;

            byte[]? val = getter(owner);
            XmlIgnoreCondition condition = prop.IgnoreCondition ?? options.DefaultIgnoreCondition;
            if (!prop.IsRequired && condition == XmlIgnoreCondition.WhenWriting)
                return true;

            if (val is null)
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
            if (val.Length > 0)
                writer.WriteBase64(val, 0, val.Length);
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

            byte[]? val = getter(owner);
            XmlIgnoreCondition condition = prop.IgnoreCondition ?? options.DefaultIgnoreCondition;
            if (!prop.IsRequired && condition == XmlIgnoreCondition.WhenWriting)
                return true;

            if (val is null)
            {
                if (!prop.IsRequired && condition is XmlIgnoreCondition.WhenWritingDefault or XmlIgnoreCondition.WhenWritingNull)
                    return true;
                if (options.RespectNullableAnnotations && !prop.IsGetNullable && prop.IsRequired)
                    ThrowHelper.ThrowXmlProcessingException($"Member '{prop.Name}' does not allow a null getter result.");
                if (prop.IsRequired)
                    ThrowHelper.ThrowXmlProcessingException($"Required attribute '{prop.Name}' is null.");
                return true;
            }

            writer.WriteAttributeString(prop.Name, prop.NamespaceUri, Convert.ToBase64String(val));
            return true;
        }

        internal override bool TryReadElement(
            CoreXmlReader reader,
            object instance,
            XmlPropertyInfo prop,
            XmlSerializerOptions options)
        {
            if (setter is null || instance is not TOwner owner || options.XopResolver is not null || reader.XopResolver is not null)
                return false;

            if (reader.HasAttributes)
            {
                string? nil = reader.GetAttribute("nil", XsiNamespace);
                if (nil is not null && Scalar.ParseBoolean(nil))
                    return false;
                if (options.PreservesReferences)
                    return false;
                XmlSerializer.ValidateScalarElementAttributes(reader, options);
            }

            if (reader is Utf8CoreXmlReader byteReader &&
                byteReader.TryPeekSimpleScalarElementUtf8(out ReadOnlySpan<byte> trimmed, out int closeTagEndPos) &&
                FastXmlReader.TryDecodeCompactBase64Utf8(trimmed, out byte[] fastBytes))
            {
                byteReader.CommitSimpleScalarElement(closeTagEndPos);
                XmlSerializer.ThrowIfReaderFailed(reader);
                setter(owner, fastBytes);
                return true;
            }

            return false;
        }

        internal override bool TryReadAttribute(
            CoreXmlReader reader,
            object instance,
            XmlPropertyInfo prop)
        {
            if (setter is null || instance is not TOwner owner)
                return false;
            setter(owner, Scalar.Parse<byte[]>(reader.Value));
            return true;
        }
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
