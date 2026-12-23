using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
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
        if (typeof(TValue) == typeof(char)) return Unsafe.As<TValue, char>(ref value) == '\0';
        if (typeof(TValue) == typeof(Half)) return Unsafe.As<TValue, Half>(ref value) == default(Half);
        if (typeof(TValue) == typeof(Int128)) return Unsafe.As<TValue, Int128>(ref value) == Int128.Zero;
        if (typeof(TValue) == typeof(UInt128)) return Unsafe.As<TValue, UInt128>(ref value) == UInt128.Zero;
        if (typeof(TValue) == typeof(DateOnly)) return Unsafe.As<TValue, DateOnly>(ref value) == default;
        if (typeof(TValue) == typeof(TimeOnly)) return Unsafe.As<TValue, TimeOnly>(ref value) == default;
        if (typeof(TValue) == typeof(XmlHexBinary)) return Unsafe.As<TValue, XmlHexBinary>(ref value).Bytes.IsEmpty;
        return EqualityComparer<TValue>.Default.Equals(value, default);
    }

    internal static void WriteScalarUtf8ToBuffer<TValue>(ref FastUtf8Buffer sb, TValue value) where TValue : struct
    {
        if (typeof(TValue) == typeof(bool)) sb.Write(Unsafe.As<TValue, bool>(ref value) ? "true"u8 : "false"u8);
        else if (typeof(TValue) == typeof(byte)) sb.WriteFormat(Unsafe.As<TValue, byte>(ref value));
        else if (typeof(TValue) == typeof(sbyte)) sb.WriteFormat(Unsafe.As<TValue, sbyte>(ref value));
        else if (typeof(TValue) == typeof(short)) sb.WriteFormat(Unsafe.As<TValue, short>(ref value));
        else if (typeof(TValue) == typeof(ushort)) sb.WriteFormat(Unsafe.As<TValue, ushort>(ref value));
        else if (typeof(TValue) == typeof(int)) sb.WriteFormat(Unsafe.As<TValue, int>(ref value));
        else if (typeof(TValue) == typeof(uint)) sb.WriteFormat(Unsafe.As<TValue, uint>(ref value));
        else if (typeof(TValue) == typeof(long)) sb.WriteFormat(Unsafe.As<TValue, long>(ref value));
        else if (typeof(TValue) == typeof(ulong)) sb.WriteFormat(Unsafe.As<TValue, ulong>(ref value));
        else if (typeof(TValue) == typeof(float)) sb.WriteFormat(Unsafe.As<TValue, float>(ref value));
        else if (typeof(TValue) == typeof(double)) sb.WriteFormat(Unsafe.As<TValue, double>(ref value));
        else if (typeof(TValue) == typeof(decimal)) sb.WriteFormat(Unsafe.As<TValue, decimal>(ref value));
        else if (typeof(TValue) == typeof(Guid)) sb.WriteFormat(Unsafe.As<TValue, Guid>(ref value));
        else if (typeof(TValue) == typeof(DateTime)) sb.WriteFormat(Unsafe.As<TValue, DateTime>(ref value));
        else if (typeof(TValue) == typeof(DateTimeOffset)) sb.WriteFormat(Unsafe.As<TValue, DateTimeOffset>(ref value));
        else if (typeof(TValue) == typeof(TimeSpan)) sb.WriteFormat(Unsafe.As<TValue, TimeSpan>(ref value));
        else if (typeof(TValue) == typeof(char)) sb.WriteFormat(Unsafe.As<TValue, char>(ref value));
        else if (typeof(TValue) == typeof(Half)) sb.WriteFormat(Unsafe.As<TValue, Half>(ref value));
        else if (typeof(TValue) == typeof(Int128)) sb.WriteFormat(Unsafe.As<TValue, Int128>(ref value));
        else if (typeof(TValue) == typeof(UInt128)) sb.WriteFormat(Unsafe.As<TValue, UInt128>(ref value));
        else if (typeof(TValue) == typeof(DateOnly)) sb.WriteFormat(Unsafe.As<TValue, DateOnly>(ref value));
        else if (typeof(TValue) == typeof(TimeOnly)) sb.WriteFormat(Unsafe.As<TValue, TimeOnly>(ref value));
        else if (typeof(TValue) == typeof(XmlHexBinary)) sb.WriteHex(Unsafe.As<TValue, XmlHexBinary>(ref value).Bytes);
        else if (typeof(TValue).IsEnum) Scalar.WriteAllEnumUtf8(ref sb, value);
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
        if (typeof(TValue) == typeof(char)) { Utf8Formatter.TryFormat((ushort)Unsafe.As<TValue, char>(ref value), dst, out int w); return w; }
        if (typeof(TValue) == typeof(Half))
        {
            Half h = Unsafe.As<TValue, Half>(ref value);
            if (Half.IsNegativeInfinity(h)) { "-INF"u8.CopyTo(dst); return 4; }
            if (Half.IsPositiveInfinity(h)) { "INF"u8.CopyTo(dst); return 3; }
            if (h == default(Half) && Half.IsNegative(h)) { "-0"u8.CopyTo(dst); return 2; }
            h.TryFormat(dst, out int w, "R", NumberFormatInfo.InvariantInfo);
            return w;
        }
        if (typeof(TValue) == typeof(Int128)) { Unsafe.As<TValue, Int128>(ref value).TryFormat(dst, out int w, default, NumberFormatInfo.InvariantInfo); return w; }
        if (typeof(TValue) == typeof(UInt128)) { Unsafe.As<TValue, UInt128>(ref value).TryFormat(dst, out int w, default, NumberFormatInfo.InvariantInfo); return w; }
        if (typeof(TValue) == typeof(DateOnly)) { Unsafe.As<TValue, DateOnly>(ref value).TryFormat(dst, out int w, "yyyy-MM-dd", CultureInfo.InvariantCulture); return w; }
        if (typeof(TValue) == typeof(TimeOnly)) return FastUtf8Buffer.FormatTimeOnly(dst, Unsafe.As<TValue, TimeOnly>(ref value));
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

        if (typeof(TValue) == typeof(int)) { writer.WriteValue(Unsafe.As<TValue, int>(ref value)); return; }
        if (typeof(TValue) == typeof(long)) { writer.WriteValue(Unsafe.As<TValue, long>(ref value)); return; }
        if (typeof(TValue) == typeof(bool)) { writer.WriteValue(Unsafe.As<TValue, bool>(ref value)); return; }
        if (typeof(TValue) == typeof(decimal)) { writer.WriteValue(Unsafe.As<TValue, decimal>(ref value)); return; }

        StackBuffer128<byte> sbInitStorage = default;
        Span<byte> sbInit = sbInitStorage.AsSpan();
        var sb = new FastUtf8Buffer(sbInit);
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
            writer.WriteAttributeString(prop.Name, prop.NamespaceUri, Unsafe.As<TValue, bool>(ref value) ? "true" : "false");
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
        var sb = new FastUtf8Buffer(sbInit);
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
        if (typeof(TValue) == typeof(bool)) { bool ok = XmlScalar.TryParseBoolean(trimmed, out bool v); value = Unsafe.As<bool, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(byte)) { byte v = 0; bool ok = !trimmed.IsEmpty && trimmed[0] != (byte)'+' && Utf8Parser.TryParse(trimmed, out v, out int c) && c == trimmed.Length; value = Unsafe.As<byte, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(sbyte)) { bool ok = Utf8Parser.TryParse(trimmed, out sbyte v, out int c) && c == trimmed.Length; value = Unsafe.As<sbyte, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(short)) { bool ok = Utf8Parser.TryParse(trimmed, out short v, out int c) && c == trimmed.Length; value = Unsafe.As<short, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(ushort)) { ushort v = 0; bool ok = !trimmed.IsEmpty && trimmed[0] != (byte)'+' && Utf8Parser.TryParse(trimmed, out v, out int c) && c == trimmed.Length; value = Unsafe.As<ushort, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(int)) { bool ok = Utf8Parser.TryParse(trimmed, out int v, out int c) && c == trimmed.Length; value = Unsafe.As<int, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(uint)) { uint v = 0; bool ok = !trimmed.IsEmpty && trimmed[0] != (byte)'+' && Utf8Parser.TryParse(trimmed, out v, out int c) && c == trimmed.Length; value = Unsafe.As<uint, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(long)) { bool ok = Utf8Parser.TryParse(trimmed, out long v, out int c) && c == trimmed.Length; value = Unsafe.As<long, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(ulong)) { ulong v = 0; bool ok = !trimmed.IsEmpty && trimmed[0] != (byte)'+' && Utf8Parser.TryParse(trimmed, out v, out int c) && c == trimmed.Length; value = Unsafe.As<ulong, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(float)) { bool ok = XmlScalar.TryParseSingle(trimmed, out float v); value = Unsafe.As<float, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(double)) { bool ok = XmlScalar.TryParseDouble(trimmed, out double v); value = Unsafe.As<double, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(decimal)) { bool ok = XmlScalar.TryParseDecimal(trimmed, out decimal v); value = Unsafe.As<decimal, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(DateTime)) { bool ok = ScalarCalendar.TryParseDateTimeUtf8(trimmed, out DateTime v); value = Unsafe.As<DateTime, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(DateTimeOffset)) { bool ok = ScalarCalendar.TryParseDateTimeOffsetUtf8(trimmed, out DateTimeOffset v); value = Unsafe.As<DateTimeOffset, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(TimeSpan)) { bool ok = ScalarDuration.TryParseUtf8(trimmed, out TimeSpan v); value = Unsafe.As<TimeSpan, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(DateOnly)) { bool ok = XmlScalar.TryParseDateOnly(trimmed, out DateOnly v); value = Unsafe.As<DateOnly, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(TimeOnly)) { bool ok = ScalarCalendar.TryParseTimeOnlyUtf8(trimmed, out TimeOnly v); value = Unsafe.As<TimeOnly, TValue>(ref v); return ok; }
        if (typeof(TValue) == typeof(Half))
        {
            if (!trimmed.Contains((byte)0) && FastXmlReader.TryParseHalfUtf8(trimmed, out Half v))
            {
                value = Unsafe.As<Half, TValue>(ref v);
                return true;
            }
            value = default;
            return false;
        }
        if (typeof(TValue) == typeof(Int128))
        {
            if (!trimmed.Contains((byte)0) && Int128.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out Int128 v))
            {
                value = Unsafe.As<Int128, TValue>(ref v);
                return true;
            }
            value = default;
            return false;
        }
        if (typeof(TValue) == typeof(UInt128))
        {
            if (!trimmed.Contains((byte)0) && UInt128.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out UInt128 v))
            {
                value = Unsafe.As<UInt128, TValue>(ref v);
                return true;
            }
            value = default;
            return false;
        }
        if (typeof(TValue) == typeof(XmlHexBinary))
        {
            if (FastXmlReader.TryDecodeHexUtf8(trimmed, out byte[] bytes))
            {
                XmlHexBinary hb = new(bytes);
                value = Unsafe.As<XmlHexBinary, TValue>(ref hb);
                return true;
            }
            value = default;
            return false;
        }
        if (typeof(TValue) == typeof(char))
        {
            if (!trimmed.IsEmpty && trimmed[0] != (byte)'+' && Utf8Parser.TryParse(trimmed, out ushort us, out int c) && c == trimmed.Length)
            {
                char ch = (char)us;
                value = Unsafe.As<char, TValue>(ref ch);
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

    [UnconditionalSuppressMessage("Trimming", "IL2091", Justification = "TypedScalarSlot and fast string-dictionary slots are only bound when RuntimeFeature.IsDynamicCodeSupported is true, and enum contracts are pre-cached during eligibility inspection.")]
    internal static TValue ParseScalarString<TValue>(string text) where TValue : struct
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
        if (typeof(TValue) == typeof(char)) { char v = (char)ushort.Parse(text, UnsignedIntStyles, NumberFormatInfo.InvariantInfo); return Unsafe.As<char, TValue>(ref v); }
        if (typeof(TValue) == typeof(Half)) { Half v = Scalar.ParseHalf(text); return Unsafe.As<Half, TValue>(ref v); }
        if (typeof(TValue) == typeof(Int128)) { Int128 v = Scalar.Parse<Int128>(text); return Unsafe.As<Int128, TValue>(ref v); }
        if (typeof(TValue) == typeof(UInt128)) { UInt128 v = Scalar.Parse<UInt128>(text); return Unsafe.As<UInt128, TValue>(ref v); }
        if (typeof(TValue) == typeof(DateOnly)) { DateOnly v = DateOnly.ParseExact(text.AsSpan().Trim(" \t\r\n"), "yyyy-MM-dd", CultureInfo.InvariantCulture); return Unsafe.As<DateOnly, TValue>(ref v); }
        if (typeof(TValue) == typeof(TimeOnly)) { TimeOnly v = ScalarCalendar.ParseTimeOnly(text); return Unsafe.As<TimeOnly, TValue>(ref v); }
        if (typeof(TValue) == typeof(XmlHexBinary)) { XmlHexBinary v = Scalar.Parse<XmlHexBinary>(text); return Unsafe.As<XmlHexBinary, TValue>(ref v); }
        if (typeof(TValue).IsEnum) { return Scalar.Parse<TValue>(text); }
        ThrowHelper.ThrowNotAScalarXmlValue(typeof(TValue));
        return default;
    }

    private static TValue ReadUnboxedAttributeValue<TValue>(CoreXmlReader reader) where TValue : struct
    {
        if (reader is XmlByteReader byteReader && byteReader.TryGetAttributeValueAsciiUtf8(out ReadOnlySpan<byte> rawUtf8))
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
            reader is XmlByteReader byteReader &&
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

            if (reader is XmlByteReader byteReader && byteReader.TryReadSimpleStringElementUtf8(out string fastStr))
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

            if (reader is XmlByteReader byteReader &&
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
