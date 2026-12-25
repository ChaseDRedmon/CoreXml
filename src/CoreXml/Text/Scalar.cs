using System.Buffers;
using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using CoreXml.Internal;
using CoreXml.Internal.Platform;
using System.Text;

namespace CoreXml;

internal static class Scalar
{
    internal static bool IsSupported(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsEnum || type == typeof(string) || type == typeof(char) || type == typeof(bool)
            || type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort)
            || type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong)
            || type == typeof(Int128) || type == typeof(UInt128)
            || type == typeof(float) || type == typeof(double) || type == typeof(decimal) || type == typeof(Half)
            || type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(TimeSpan)
            || type == typeof(Guid) || type == typeof(byte[]) || type == typeof(Uri) || type == typeof(XmlHexBinary)
            || type == typeof(Memory<byte>) || type == typeof(ReadOnlyMemory<byte>)
            || type == typeof(DateOnly) || type == typeof(TimeOnly) || type == typeof(Version)
            || type == typeof(System.Xml.XmlQualifiedName) || type == typeof(XmlExpandedName)
            || type == typeof(BigInteger) || type == typeof(Rune)
            || type == typeof(IPAddress) || type == typeof(IPNetwork) || type == typeof(IPEndPoint)
            || type == typeof(TimeZoneInfo) || type == typeof(CultureInfo)
            || type == typeof(Complex) || type == typeof(ArraySegment<byte>)
            || NumericCompat.IsExtendedNumeric(type);
    }

    internal static bool IsQualifiedName(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type == typeof(System.Xml.XmlQualifiedName) || type == typeof(XmlExpandedName);
    }

    internal static bool IsDefault(object value, Type type)
    {
        if (!IsSupported(type)) ThrowHelper.ThrowNotSupportedException($"Default comparison for '{type}' requires a supported XML scalar value type.");
        if (type.IsEnum) return ContractFor(type).ZeroBox.Equals(value);
        if (type == typeof(bool)) return value is false;
        if (type == typeof(int)) return value is 0;
        if (type == typeof(long)) return value is 0L;
        if (type == typeof(double)) return value is double d && d == 0d;
        if (type == typeof(decimal)) return value is decimal m && m == 0m;
        if (type == typeof(byte)) return value is (byte)0;
        if (type == typeof(sbyte)) return value is (sbyte)0;
        if (type == typeof(short)) return value is (short)0;
        if (type == typeof(ushort)) return value is (ushort)0;
        if (type == typeof(uint)) return value is 0U;
        if (type == typeof(ulong)) return value is 0UL;
        if (type == typeof(float)) return value is float f && f == 0f;
        if (type == typeof(char)) return value is '\0';
        if (type == typeof(Int128)) return value is Int128 i128 && i128 == Int128.Zero;
        if (type == typeof(UInt128)) return value is UInt128 u128 && u128 == UInt128.Zero;
        if (type == typeof(Half)) return value is Half h && h == default(Half);
        if (NumericCompat.IsExtendedNumeric(type)) return NumericCompat.IsDefault(value, type);
        if (type == typeof(DateTime)) return value is DateTime dt && dt == default;
        if (type == typeof(DateTimeOffset)) return value is DateTimeOffset dto && dto == default;
        if (type == typeof(TimeSpan)) return value is TimeSpan ts && ts == default;
        if (type == typeof(Guid)) return value is Guid g && g == default;
        if (type == typeof(DateOnly)) return value is DateOnly dOnly && dOnly == default;
        if (type == typeof(TimeOnly)) return value is TimeOnly tOnly && tOnly == default;
        if (type == typeof(XmlHexBinary)) return value is XmlHexBinary hex && hex.Bytes.IsEmpty;
        if (type == typeof(Memory<byte>)) return value is Memory<byte> mem && mem.Equals(default);
        if (type == typeof(ReadOnlyMemory<byte>)) return value is ReadOnlyMemory<byte> rmem && rmem.Equals(default);
        if (type == typeof(BigInteger)) return value is BigInteger bi && bi.IsZero;
        if (type == typeof(Rune)) return value is Rune r && r.Value == 0;
        if (type == typeof(IPNetwork)) return value is IPNetwork net && net.Equals(default);
        if (type == typeof(Complex)) return value is Complex cx && cx.Real == 0.0 && cx.Imaginary == 0.0;
        if (type == typeof(ArraySegment<byte>)) return value is ArraySegment<byte> seg && seg.Array is null;
        if (Nullable.GetUnderlyingType(type) is not null)
        {
            ThrowHelper.ThrowNullReferenceException();
        }
        ThrowHelper.ThrowArgumentException($"Type '{type}' must be a value type.", nameof(type));
        return false;
    }

    internal static string FormatDeclared(object value, Type type)
    {
        var actualType = Nullable.GetUnderlyingType(type) ?? type;
        if (!actualType.IsInstanceOfType(value)) ThrowHelper.ThrowValueNotAssignable(type);
        return Format(value, type);
    }

    internal static bool TryFormatAsciiUtf8(object value, Type actualType, Span<byte> destination, out int written)
    {
        // Only for pure ASCII, XML-escape-free scalar types (destination must be >= 64 bytes).
        if (actualType == typeof(int))
            return Utf8Formatter.TryFormat((int)value, destination, out written);
        if (actualType == typeof(double))
        {
            double v = (double)value;
            if (double.IsNegativeInfinity(v)) return TryCopyLiteral("-INF"u8, destination, out written);
            if (double.IsPositiveInfinity(v)) return TryCopyLiteral("INF"u8, destination, out written);
            if (v == 0 && double.IsNegative(v)) return TryCopyLiteral("-0"u8, destination, out written);
            return v.TryFormat(destination, out written, "R", NumberFormatInfo.InvariantInfo);
        }
        if (actualType == typeof(bool))
            return TryCopyLiteral((bool)value ? "true"u8 : "false"u8, destination, out written);
        if (actualType == typeof(long))
            return Utf8Formatter.TryFormat((long)value, destination, out written);
        if (actualType == typeof(decimal))
            return ((decimal)value).TryFormat(destination, out written, default, NumberFormatInfo.InvariantInfo);
        if (actualType == typeof(DateTime))
        {
            written = FastUtf8Buffer.FormatDateTime(destination, (DateTime)value);
            return true;
        }
        if (actualType == typeof(DateTimeOffset))
        {
            written = FastUtf8Buffer.FormatDateTimeOffset(destination, (DateTimeOffset)value);
            return true;
        }
        if (actualType == typeof(TimeSpan))
        {
            written = FastUtf8Buffer.FormatTimeSpan(destination, (TimeSpan)value);
            return true;
        }
        if (actualType == typeof(Guid))
            return Utf8Formatter.TryFormat((Guid)value, destination, out written);
        if (actualType == typeof(float))
        {
            float v = (float)value;
            if (float.IsNegativeInfinity(v)) return TryCopyLiteral("-INF"u8, destination, out written);
            if (float.IsPositiveInfinity(v)) return TryCopyLiteral("INF"u8, destination, out written);
            if (v == 0 && float.IsNegative(v)) return TryCopyLiteral("-0"u8, destination, out written);
            return v.TryFormat(destination, out written, "R", NumberFormatInfo.InvariantInfo);
        }
        if (actualType == typeof(byte))
            return Utf8Formatter.TryFormat((byte)value, destination, out written);
        if (actualType == typeof(sbyte))
            return Utf8Formatter.TryFormat((sbyte)value, destination, out written);
        if (actualType == typeof(short))
            return Utf8Formatter.TryFormat((short)value, destination, out written);
        if (actualType == typeof(ushort))
            return Utf8Formatter.TryFormat((ushort)value, destination, out written);
        if (actualType == typeof(uint))
            return Utf8Formatter.TryFormat((uint)value, destination, out written);
        if (actualType == typeof(ulong))
            return Utf8Formatter.TryFormat((ulong)value, destination, out written);
        if (actualType == typeof(char))
            return Utf8Formatter.TryFormat((int)(char)value, destination, out written);
        if (actualType == typeof(Int128))
            return ((Int128)value).TryFormat(destination, out written, default, CultureInfo.InvariantCulture);
        if (actualType == typeof(UInt128))
            return ((UInt128)value).TryFormat(destination, out written, default, CultureInfo.InvariantCulture);
        if (actualType == typeof(Half))
        {
            Half v = (Half)value;
            if (Half.IsNegativeInfinity(v)) return TryCopyLiteral("-INF"u8, destination, out written);
            if (Half.IsPositiveInfinity(v)) return TryCopyLiteral("INF"u8, destination, out written);
            if (Half.IsNaN(v)) return TryCopyLiteral("NaN"u8, destination, out written);
            if (v == Half.Zero && Half.IsNegative(v)) return TryCopyLiteral("-0"u8, destination, out written);
            return v.TryFormat(destination, out written, default, NumberFormatInfo.InvariantInfo);
        }
        if (actualType == typeof(DateOnly))
            return ((DateOnly)value).TryFormat(destination, out written, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (actualType == typeof(TimeOnly))
            return ((TimeOnly)value).TryFormat(destination, out written, "HH:mm:ss.fffffff", CultureInfo.InvariantCulture);
        if (actualType == typeof(XmlHexBinary))
            return Convert.TryToHexString(((XmlHexBinary)value).Bytes.Span, destination, out written);
        if (actualType == typeof(BigInteger))
            return ScalarExtended.TryFormatBigIntegerAsciiUtf8((BigInteger)value, destination, out written);
        if (actualType == typeof(IPAddress))
            return ScalarExtended.TryFormatIPAddressAsciiUtf8((IPAddress)value, destination, out written);
        if (actualType == typeof(IPNetwork))
            return ScalarExtended.TryFormatIPNetworkAsciiUtf8((IPNetwork)value, destination, out written);
        if (actualType == typeof(IPEndPoint))
            return ScalarExtended.TryFormatIPEndPointAsciiUtf8((IPEndPoint)value, destination, out written);
        if (actualType == typeof(Complex))
            return ScalarExtended.TryFormatComplexAsciiUtf8((Complex)value, destination, out written);
        if (actualType.IsEnum)
            return TryFormatEnumAsciiUtf8(value, actualType, destination, out written);
        if (NumericCompat.TryFormatAsciiUtf8(value, actualType, destination, out written))
            return true;
        written = 0;
        return false;
    }

    internal static bool TryFormatEnumAsciiUtf8(object value, Type enumType, Span<byte> destination, out int written)
    {
        EnumContract contract = ContractFor(enumType);
        if (contract.OversizedMessage is not null) ThrowHelper.ThrowOverflowException(contract.OversizedMessage);
        long bits = Convert.ToInt64(value, CultureInfo.InvariantCulture);
        long[] values = contract.Values;
        byte[]?[] safeAscii = contract.SafeAsciiUtf8Names;
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i] == bits)
            {
                byte[]? utf8 = safeAscii[i];
                if (utf8 is not null && utf8.Length <= destination.Length)
                {
                    utf8.CopyTo(destination);
                    written = utf8.Length;
                    return true;
                }
                written = 0;
                return false;
            }
        }
        written = 0;
        return false;
    }

    internal static bool TryIsFastPathEligibleEnum(Type enumType)
    {
        if (!enumType.IsEnum) return false;
        try
        {
            return ContractFor(enumType).IsSimpleSafeFastPath;
        }
        catch
        {
            return false;
        }
    }

    internal static bool TryIsExtendedFastPathEnum(Type enumType)
    {
        if (!enumType.IsEnum) return false;
        try
        {
            return ContractFor(enumType).OversizedMessage is null;
        }
        catch
        {
            return false;
        }
    }

    internal static int GetMaxEnumFormattedUtf8Bytes(Type enumType)
    {
        EnumContract contract = ContractFor(enumType);
        long maxBytes = 0;
        for (int i = 0; i < contract.Names.Length; i++)
        {
            long memberBound = contract.SafeAsciiUtf8Names[i] is { } s ? s.Length : (long)contract.Names[i].Length * 6;
            if (contract.IsFlags)
                maxBytes += memberBound + 1;
            else if (memberBound > maxBytes)
                maxBytes = memberBound;
        }
        return (int)Math.Min(maxBytes, int.MaxValue / 2);
    }

    internal static void WriteAllEnumUtf8<T>(ref Internal.FastUtf8Buffer sb, T value, bool isAttribute = false) where T : struct
    {
        EnumContract contract = FastEnumCache<T>.Contract;
        if (contract.OversizedMessage is not null) ThrowHelper.ThrowOverflowException(contract.OversizedMessage);
        long bits = ToEnumInt64(value, FastEnumCache<T>.UnderlyingCode);
        WriteAllEnumBitsUtf8(ref sb, contract, bits, value, isAttribute);
    }

    internal static string FormatUnboxedEnumForWriter<T>(T value, out ReadOnlySpan<byte> safeAsciiUtf8) where T : struct
    {
        EnumContract contract = FastEnumCache<T>.Contract;
        if (contract.OversizedMessage is not null) ThrowHelper.ThrowOverflowException(contract.OversizedMessage);
        long bits = ToEnumInt64(value, FastEnumCache<T>.UnderlyingCode);
        long[] values = contract.Values;
        byte[]?[] safeAscii = contract.SafeAsciiUtf8Names;
        string[] names = contract.Names;
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i] == bits)
            {
                safeAsciiUtf8 = safeAscii[i] is { } utf8 ? utf8 : default;
                return names[i];
            }
        }

        safeAsciiUtf8 = default;
        if (!contract.IsFlags)
            ThrowHelper.ThrowInvalidOperationException($"Instance validation error: '{value}' is not a valid value for {contract.WriteDisplay}.");

        long covered = 0;
        for (int i = 0; i < values.Length; i++)
        {
            long bit = values[i];
            if (bit != 0 && (bits & bit) == bit)
                covered |= bit;
        }
        if (covered != bits)
            ThrowHelper.ThrowInvalidOperationException($"Instance validation error: '{value}' is not a valid value for {contract.WriteDisplay}.");
        if (bits == 0)
            return string.Empty;

        var builder = new StringBuilder();
        for (int i = 0; i < values.Length; i++)
        {
            long bit = values[i];
            if (bit != 0 && (bits & bit) == bit)
            {
                if (builder.Length > 0) builder.Append(' ');
                builder.Append(names[i]);
            }
        }
        return builder.ToString();
    }

    internal static void WriteAllEnumBoxedUtf8(ref Internal.FastUtf8Buffer sb, Type enumType, object value, bool isAttribute = false)
    {
        EnumContract contract = ContractFor(enumType);
        if (contract.OversizedMessage is not null) ThrowHelper.ThrowOverflowException(contract.OversizedMessage);
        long bits = Convert.ToInt64(value, CultureInfo.InvariantCulture);
        WriteAllEnumBitsUtf8(ref sb, contract, bits, value, isAttribute);
    }

    private static void WriteAllEnumBitsUtf8<TDisplay>(
        ref Internal.FastUtf8Buffer sb, EnumContract contract, long bits, TDisplay displayValue, bool isAttribute)
    {
        long[] values = contract.Values;
        byte[]?[] safeAscii = contract.SafeAsciiUtf8Names;
        string[] names = contract.Names;
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i] == bits)
            {
                if (safeAscii[i] is { } utf8)
                    sb.WriteBytes(utf8);
                else if (isAttribute)
                    FastXmlEscape.WriteValidatedAttribute(ref sb, names[i]);
                else
                    FastXmlEscape.WriteValidatedText(ref sb, names[i]);
                return;
            }
        }

        if (!contract.IsFlags)
            ThrowHelper.ThrowInvalidOperationException($"Instance validation error: '{displayValue}' is not a valid value for {contract.WriteDisplay}.");

        long covered = 0;
        for (int i = 0; i < values.Length; i++)
        {
            long bit = values[i];
            if (bit != 0 && (bits & bit) == bit)
                covered |= bit;
        }
        if (covered != bits)
            ThrowHelper.ThrowInvalidOperationException($"Instance validation error: '{displayValue}' is not a valid value for {contract.WriteDisplay}.");
        if (bits == 0)
            return;

        bool any = false;
        for (int i = 0; i < values.Length; i++)
        {
            long bit = values[i];
            if (bit != 0 && (bits & bit) == bit)
            {
                if (any) sb.WriteByte((byte)' ');
                any = true;
                if (safeAscii[i] is { } utf8)
                    sb.WriteBytes(utf8);
                else if (isAttribute)
                    FastXmlEscape.WriteValidatedAttribute(ref sb, names[i]);
                else
                    FastXmlEscape.WriteValidatedText(ref sb, names[i]);
            }
        }
    }

    internal static bool TryParseAllEnumUtf8<T>(ReadOnlySpan<byte> rawUtf8, out T value) where T : struct
    {
        EnumContract contract = FastEnumCache<T>.Contract;
        if (contract.OversizedMessage is not null)
        {
            value = default;
            return false;
        }
        if (!contract.IsFlags)
        {
            byte[][] utf8Names = contract.Utf8Names;
            T[] typedValues = FastEnumCache<T>.TypedValues;
            for (int i = 0; i < utf8Names.Length; i++)
            {
                if (rawUtf8.SequenceEqual(utf8Names[i]))
                {
                    value = typedValues[i];
                    return true;
                }
            }
            value = default;
            return false;
        }

        if (!TryParseFlagsBitsUtf8(contract, rawUtf8, out long bits))
        {
            value = default;
            return false;
        }
        value = FromEnumInt64<T>(bits, FastEnumCache<T>.UnderlyingCode);
        return true;
    }

    internal static bool TryParseAllEnumBoxedUtf8(ReadOnlySpan<byte> rawUtf8, Type enumType, [NotNullWhen(true)] out object? parsed)
    {
        EnumContract contract = ContractFor(enumType);
        if (contract.OversizedMessage is not null)
        {
            parsed = null;
            return false;
        }
        if (!contract.IsFlags)
        {
            byte[][] utf8Names = contract.Utf8Names;
            for (int i = 0; i < utf8Names.Length; i++)
            {
                if (rawUtf8.SequenceEqual(utf8Names[i]))
                {
                    parsed = contract.BoxedValues[i];
                    return true;
                }
            }
            parsed = null;
            return false;
        }

        if (!TryParseFlagsBitsUtf8(contract, rawUtf8, out long bits))
        {
            parsed = null;
            return false;
        }
        parsed = bits == 0 ? contract.ZeroBox : Enum.ToObject(enumType, bits);
        return true;
    }

    internal static bool TryParseAllEnumText<T>(string text, out T value) where T : struct
    {
        EnumContract contract = FastEnumCache<T>.Contract;
        if (contract.OversizedMessage is not null)
        {
            value = default;
            return false;
        }
        if (!contract.IsFlags)
        {
            string[] names = contract.Names;
            T[] typedValues = FastEnumCache<T>.TypedValues;
            for (int i = 0; i < names.Length; i++)
            {
                if (string.Equals(text, names[i], StringComparison.Ordinal))
                {
                    value = typedValues[i];
                    return true;
                }
            }
            value = default;
            return false;
        }

        if (!TryParseFlagsBitsText(contract, text, out long bits))
        {
            value = default;
            return false;
        }
        value = FromEnumInt64<T>(bits, FastEnumCache<T>.UnderlyingCode);
        return true;
    }

    internal static bool TryParseAllEnumBoxedText(string text, Type enumType, [NotNullWhen(true)] out object? parsed)
    {
        EnumContract contract = ContractFor(enumType);
        if (contract.OversizedMessage is not null)
        {
            parsed = null;
            return false;
        }
        if (!contract.IsFlags)
        {
            string[] names = contract.Names;
            for (int i = 0; i < names.Length; i++)
            {
                if (string.Equals(text, names[i], StringComparison.Ordinal))
                {
                    parsed = contract.BoxedValues[i];
                    return true;
                }
            }
            parsed = null;
            return false;
        }

        if (!TryParseFlagsBitsText(contract, text, out long bits))
        {
            parsed = null;
            return false;
        }
        parsed = bits == 0 ? contract.ZeroBox : Enum.ToObject(enumType, bits);
        return true;
    }

    private static bool TryParseFlagsBitsUtf8(EnumContract contract, ReadOnlySpan<byte> rawUtf8, out long result)
    {
        if (!Ascii.IsValid(rawUtf8))
        {
            if (!Utf8XmlPrimitives.TryDecodeXmlUtf8(rawUtf8, out string decoded))
            {
                result = 0;
                return false;
            }
            return TryParseFlagsBitsText(contract, decoded, out result);
        }

        result = 0;
        ReadOnlySpan<byte> input = Utf8XmlPrimitives.TrimXmlSpace(rawUtf8);
        byte[][] utf8Names = contract.Utf8Names;
        long[] values = contract.Values;
        while (!input.IsEmpty)
        {
            int pos = 0;
            while (pos < input.Length && !Utf8XmlPrimitives.IsXmlSpace(input[pos])) pos++;
            ReadOnlySpan<byte> token = input[..pos];
            int match = -1;
            for (int i = 0; i < utf8Names.Length; i++)
            {
                if (token.SequenceEqual(utf8Names[i]))
                {
                    match = i;
                    break;
                }
            }
            if (match < 0)
                return false;
            result |= values[match];
            while (pos < input.Length && Utf8XmlPrimitives.IsXmlSpace(input[pos])) pos++;
            input = input[pos..];
        }
        return true;
    }

    private static bool TryParseFlagsBitsText(EnumContract contract, string text, out long result)
    {
        result = 0;
        ReadOnlySpan<char> input = text.AsSpan().TrimStart();
        string[] names = contract.Names;
        long[] values = contract.Values;
        while (!input.IsEmpty)
        {
            int end = input.IndexOfAnyExceptInRange('!', '~');
            if (end < 0) end = input.Length;
            else
            {
                while (end < input.Length && !char.IsWhiteSpace(input[end])) end++;
            }
            ReadOnlySpan<char> token = input[..end];
            int match = -1;
            for (int i = 0; i < names.Length; i++)
            {
                if (token.SequenceEqual(names[i]))
                {
                    match = i;
                    break;
                }
            }
            if (match < 0)
                return false;
            result |= values[match];
            input = input[end..].TrimStart();
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T FromEnumInt64<T>(long bits, TypeCode code) where T : struct => code switch
    {
        TypeCode.Int32 => (T)(object)unchecked((int)bits),
        TypeCode.Byte => (T)(object)unchecked((byte)bits),
        TypeCode.SByte => (T)(object)unchecked((sbyte)bits),
        TypeCode.Int16 => (T)(object)unchecked((short)bits),
        TypeCode.UInt16 => (T)(object)unchecked((ushort)bits),
        TypeCode.UInt32 => (T)(object)unchecked((uint)bits),
        TypeCode.Int64 => (T)(object)bits,
        TypeCode.UInt64 => (T)(object)unchecked((ulong)bits),
        _ => (T)Enum.ToObject(typeof(T), bits)
    };

    internal static void WriteFastEnumUtf8<T>(ref Internal.FastUtf8Buffer sb, T value) where T : struct
    {
        EnumContract contract = FastEnumCache<T>.Contract;
        if (contract.OversizedMessage is not null) ThrowHelper.ThrowOverflowException(contract.OversizedMessage);
        long bits = ToEnumInt64(value, FastEnumCache<T>.UnderlyingCode);
        long[] values = contract.Values;
        byte[]?[] safeAscii = contract.SafeAsciiUtf8Names;
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i] == bits && safeAscii[i] is { } utf8)
            {
                sb.WriteBytes(utf8);
                return;
            }
        }
        _ = FormatEnum(typeof(T), value);
        ThrowHelper.ThrowInvalidOperationException($"Instance validation error: '{value}' is not a valid value for {contract.WriteDisplay}.");
    }

    internal static bool TryWriteFastEnumAsciiUtf8<T>(T value, Span<byte> destination, out int written) where T : struct
    {
        EnumContract contract = FastEnumCache<T>.Contract;
        if (contract.OversizedMessage is not null) ThrowHelper.ThrowOverflowException(contract.OversizedMessage);
        long bits = ToEnumInt64(value, FastEnumCache<T>.UnderlyingCode);
        long[] values = contract.Values;
        byte[]?[] safeAscii = contract.SafeAsciiUtf8Names;
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i] == bits && safeAscii[i] is { } utf8 && utf8.Length <= destination.Length)
            {
                utf8.CopyTo(destination);
                written = utf8.Length;
                return true;
            }
        }
        written = 0;
        return false;
    }

    internal static void WriteFastEnumBoxedUtf8(ref Internal.FastUtf8Buffer sb, Type enumType, object value)
    {
        EnumContract contract = ContractFor(enumType);
        if (contract.OversizedMessage is not null) ThrowHelper.ThrowOverflowException(contract.OversizedMessage);
        long bits = Convert.ToInt64(value, CultureInfo.InvariantCulture);
        long[] values = contract.Values;
        byte[]?[] safeAscii = contract.SafeAsciiUtf8Names;
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i] == bits && safeAscii[i] is { } utf8)
            {
                sb.WriteBytes(utf8);
                return;
            }
        }
        _ = FormatEnum(enumType, value);
        ThrowHelper.ThrowInvalidOperationException($"Instance validation error: '{value}' is not a valid value for {contract.WriteDisplay}.");
    }

    internal static bool TryParseFastEnumUtf8<T>(ReadOnlySpan<byte> utf8, out T value) where T : struct
    {
        EnumContract contract = FastEnumCache<T>.Contract;
        if (contract.OversizedMessage is not null || contract.IsFlags)
        {
            value = default;
            return false;
        }
        byte[][] utf8Names = contract.Utf8Names;
        T[] typedValues = FastEnumCache<T>.TypedValues;
        for (int i = 0; i < utf8Names.Length; i++)
        {
            if (utf8.SequenceEqual(utf8Names[i]))
            {
                value = typedValues[i];
                return true;
            }
        }
        value = default;
        return false;
    }

    internal static bool TryParseFastEnumText<T>(string text, out T value) where T : struct
    {
        EnumContract contract = FastEnumCache<T>.Contract;
        if (contract.OversizedMessage is not null || contract.IsFlags)
        {
            value = default;
            return false;
        }
        string[] names = contract.Names;
        T[] typedValues = FastEnumCache<T>.TypedValues;
        for (int i = 0; i < names.Length; i++)
        {
            if (string.Equals(text, names[i], StringComparison.Ordinal))
            {
                value = typedValues[i];
                return true;
            }
        }
        value = default;
        return false;
    }

    internal static bool TryParseEnumText(string text, Type enumType, [NotNullWhen(true)] out object? parsed)
    {
        EnumContract contract = ContractFor(enumType);
        if (contract.OversizedMessage is not null || contract.IsFlags)
        {
            parsed = null;
            return false;
        }
        string[] names = contract.Names;
        for (int i = 0; i < names.Length; i++)
        {
            if (string.Equals(text, names[i], StringComparison.Ordinal))
            {
                parsed = contract.BoxedValues[i];
                return true;
            }
        }
        parsed = null;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long ToEnumInt64<T>(T value, TypeCode code) where T : struct => code switch
    {
        TypeCode.Int32 => (int)(object)value,
        TypeCode.Byte => (byte)(object)value,
        TypeCode.SByte => (sbyte)(object)value,
        TypeCode.Int16 => (short)(object)value,
        TypeCode.UInt16 => (ushort)(object)value,
        TypeCode.UInt32 => (uint)(object)value,
        TypeCode.Int64 => (long)(object)value,
        TypeCode.UInt64 => checked((long)(ulong)(object)value),
        _ => Convert.ToInt64(value, CultureInfo.InvariantCulture)
    };

    private static class FastEnumCache<T> where T : struct
    {
        internal static readonly EnumContract Contract = ContractFor(typeof(T));
        internal static readonly TypeCode UnderlyingCode = Type.GetTypeCode(typeof(T));
        internal static readonly T[] TypedValues = BuildTypedValues(Contract);

        private static T[] BuildTypedValues(EnumContract contract)
        {
            object[] boxed = contract.BoxedValues;
            var typed = new T[boxed.Length];
            for (int i = 0; i < boxed.Length; i++)
                typed[i] = (T)boxed[i];
            return typed;
        }
    }

    internal static bool TryParseEnumUtf8(ReadOnlySpan<byte> utf8, Type enumType, [NotNullWhen(true)] out object? parsed)
    {
        EnumContract contract = ContractFor(enumType);
        if (contract.OversizedMessage is not null || contract.IsFlags)
        {
            parsed = null;
            return false;
        }
        byte[][] utf8Names = contract.Utf8Names;
        for (int i = 0; i < utf8Names.Length; i++)
        {
            if (utf8.SequenceEqual(utf8Names[i]))
            {
                parsed = contract.BoxedValues[i];
                return true;
            }
        }
        parsed = null;
        return false;
    }

    internal static string Format(object value, Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsEnum) return FormatEnum(type, value);
        if (NumericCompat.TryFormat(value, type, out string extendedFormatted)) return extendedFormatted;
        string result = value switch
        {
            string v => v, char v => ((int)v).ToString(CultureInfo.InvariantCulture), bool v => v ? "true" : "false",
            byte v => v.ToString(CultureInfo.InvariantCulture), sbyte v => v.ToString(CultureInfo.InvariantCulture),
            short v => v.ToString(CultureInfo.InvariantCulture), ushort v => v.ToString(CultureInfo.InvariantCulture),
            int v => v.ToString(CultureInfo.InvariantCulture), uint v => v.ToString(CultureInfo.InvariantCulture),
            long v => v.ToString(CultureInfo.InvariantCulture), ulong v => v.ToString(CultureInfo.InvariantCulture),
            Int128 v => v.ToString(CultureInfo.InvariantCulture), UInt128 v => v.ToString(CultureInfo.InvariantCulture),
            float v => FormatSingle(v), double v => FormatDouble(v), decimal v => v.ToString(NumberFormatInfo.InvariantInfo),
            Half v => FormatHalf(v),
            DateTime v => ScalarCalendar.Format(v),
            DateTimeOffset v => ScalarCalendar.Format(v), TimeSpan v => ScalarDuration.Format(v),
            Guid v => v.ToString(), byte[] v => Convert.ToBase64String(v), XmlHexBinary v => v.ToString(),
            Memory<byte> v => Convert.ToBase64String(v.Span), ReadOnlyMemory<byte> v => Convert.ToBase64String(v.Span),
            Uri v => v.OriginalString, DateOnly v => v.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TimeOnly v => v.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture), Version v => v.ToString(),
            System.Xml.XmlQualifiedName v => FormatContextFreeQName(v.Name, v.Namespace, v.IsEmpty),
            XmlExpandedName v => FormatContextFreeQName(v.Name, v.Namespace, v.IsEmpty),
            BigInteger v => ScalarExtended.FormatBigInteger(v),
            Rune v => ScalarExtended.FormatRune(v),
            IPAddress v => ScalarExtended.FormatIPAddress(v),
            IPNetwork v => ScalarExtended.FormatIPNetwork(v),
            IPEndPoint v => ScalarExtended.FormatIPEndPoint(v),
            TimeZoneInfo v => ScalarExtended.FormatTimeZoneInfo(v),
            CultureInfo v => ScalarExtended.FormatCultureInfo(v),
            Complex v => ScalarExtended.FormatComplex(v),
            ArraySegment<byte> v => ScalarExtended.FormatArraySegmentByte(v),
            _ => FormatUnsupported(type)
        };
        // Retain a custom memory manager while its borrowed span is encoded.
        GC.KeepAlive(value);
        return result;
    }

    private static string FormatContextFreeQName(string name, string ns, bool isEmpty)
    {
        if (isEmpty) return string.Empty;
        if (ns.Length != 0)
            ThrowHelper.ThrowNotSupportedException("Formatting a namespaced XML qualified name requires an active XML writer namespace scope.");
        if (!XmlName.IsValidNCName(name, Xml10Edition.Fifth))
            ThrowHelper.ThrowArgumentException($"'{name}' is not a valid XML NCName.", nameof(name));
        return name;
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string FormatUnsupported(Type type)
    {
        ThrowHelper.ThrowNotAScalarXmlValue(type);
        return string.Empty;
    }

    // Stock-aligned enum wire contract (#365). Reads accept exact member names only for ordinary
    // enums and whitespace-separated exact member names (OR-combined, duplicates allowed) for
    // [Flags]; numbers, commas, case variants and unknown tokens reject. Writes first match a declared
    // member — stock emits an exact defined composite's name ("ReadWrite") before any decomposition.
    // Otherwise a flag combination decomposes into every member whose bits are fully contained in the
    // value (non-subtractive: stock emits aliases too) in DECLARATION order — stock output is not
    // value-ordered ({Z=4,A=1,M=8,S=2} with 15 writes "Z A M S", oracle run 6) — and is valid only
    // when the collected bits cover the whole value; anything else throws InvalidOperationException in
    // the stock message shape (neither Enum.Parse nor Enum.Format "G" reproduces stock's observed
    // behavior).
    // The #365 item-4 gate measured per-call re-parsing (Enum.Parse per member) as a real tax:
    // +12-15% on ordinary reads and +16% (ordinary)/+68% (flag-combination writes) versus the
    // pre-#369 lenient codec, with int controls showing ~0-3% machine drift (/tmp/stx-365-bdn-*.log).
    // The measured contract below removes the reflection per operation; observable behavior is unchanged.
    internal static string FormatEnum(Type enumType, object value)
    {
        EnumContract contract = ContractFor(enumType);
        if (contract.OversizedMessage is not null) ThrowHelper.ThrowOverflowException(contract.OversizedMessage);
        // Stock converts through IConvertible.ToInt64 too, so ulong-backed values beyond Int64 overflow in both.
        long bits = Convert.ToInt64(value, CultureInfo.InvariantCulture);
        string[] names = contract.Names;
        long[] values = contract.Values;
        for (int i = 0; i < names.Length; i++)
            if (values[i] == bits) return names[i];
        if (!contract.IsFlags)
            ThrowHelper.ThrowInvalidOperationException($"Instance validation error: '{value}' is not a valid value for {contract.WriteDisplay}.");

        var parts = new List<string>();
        long covered = 0;
        for (int i = 0; i < names.Length; i++)
        {
            long bit = values[i];
            if (bit != 0 && (bits & bit) == bit)
            {
                parts.Add(names[i]);
                covered |= bit;
            }
        }
        if (covered != bits)
            ThrowHelper.ThrowInvalidOperationException($"Instance validation error: '{value}' is not a valid value for {contract.WriteDisplay}.");

        // Zero with no zero-valued member formats as empty text; stock serializes that as an empty element.
        return string.Join(' ', parts);
    }

    // Preserve the stock exception type and message. A typed cause lets
    // transport adapters distinguish bad wire values from contract failures.
    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidEnumInput(string message) =>
        throw new InvalidOperationException(message, new XmlProcessingException("Invalid XML enumeration value."));

    internal static object ParseEnum(string text, Type enumType)
    {
        ArgumentNullException.ThrowIfNull(text);
        EnumContract contract = ContractFor(enumType);
        if (contract.OversizedMessage is not null) ThrowHelper.ThrowOverflowException(contract.OversizedMessage); // stock rejects oversized-member ulong enums on reads too (oracle run 7)
        string[] names = contract.Names;
        long[] values = contract.Values;
        if (!contract.IsFlags)
        {
            // Exact member name only: no trimming, no numbers, no commas (stock-observed).
            // Ordinary read errors name the bare type name even for nested enums (stock-observed: "for Inner.").
            for (int i = 0; i < names.Length; i++)
                if (string.Equals(text, names[i], StringComparison.Ordinal)) return contract.BoxedValues[i];
            ThrowInvalidEnumInput($"Instance validation error: XML value is not a valid value for {enumType.Name}.");
        }

        // [Flags]: whitespace-separated exact member names, OR-combined; duplicates and padding fine.
        // Empty or whitespace-only text reads as zero without throwing (stock-observed — stock's token
        // split ignores empty entries). Flags read errors use the global:: symbol display (stock-observed).
        long result = 0;
        // An empty separator set in SplitAny accepts every Unicode whitespace
        // character. Consume a whole run so padding never yields empty tokens.
        ReadOnlySpan<char> input = text.AsSpan().TrimStart();
        while (!input.IsEmpty)
        {
            int end = input.IndexOfAnyExceptInRange('!', '~');
            if (end < 0) end = input.Length;
            else
            {
                // Names need not be ASCII. Preserve ordinal spelling up to the
                // next separator, including controls that are not whitespace.
                while (end < input.Length && !char.IsWhiteSpace(input[end])) end++;
            }
            ReadOnlySpan<char> token = input[..end];
            int match = -1;
            for (int i = 0; i < names.Length; i++)
                if (token.SequenceEqual(names[i])) { match = i; break; }
            if (match < 0)
                ThrowInvalidEnumInput($"Instance validation error: XML value is not a valid value for global::{contract.WriteDisplay}.");
            result |= values[match];
            input = input[end..].TrimStart();
        }
        return Enum.ToObject(enumType, result);
    }

    // Per-type stock contract built once and cached: declaration-order member names with underlying
    // values, the flags attribute, the write display string, and the wholesale oversized-ulong rejection.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, EnumContract> s_enumContracts = new();

    private static EnumContract ContractFor(Type enumType) =>
        s_enumContracts.GetOrAdd(enumType, static t => new EnumContract(t));

    private sealed record EnumContract
    {
        public string[] Names { get; }
        public long[] Values { get; }
        public object[] BoxedValues { get; }
        public byte[][] Utf8Names { get; }
        public byte[]?[] SafeAsciiUtf8Names { get; }
        public bool IsFlags { get; }
        public string WriteDisplay { get; }
        public string? OversizedMessage { get; }
        public object ZeroBox { get; }
        public bool IsSimpleSafeFastPath { get; }

        [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2070",
            Justification = "Source-generated XmlSerializerContext roots PublicFields for all reachable enum types via DynamicDependency; reflection entrypoints carry RequiresUnreferencedCode.")]
        public EnumContract(Type enumType)
        {
            // Stock orders exact-match preference and decomposition by declaration (metadata) order:
            // {B=1,A=1,C=2} writes "B"/"B A C" and equal-value aliases keep their declared sequence
            // (oracle runs 6-7). Enum.GetNames sorts by underlying value and gives no tie guarantee for
            // equal-valued aliases, so literal fields are collected directly; GetFields returns them in
            // metadata order.
            bool isFlags = Attribute.IsDefined(enumType, typeof(FlagsAttribute), inherit: false);
            var names = new List<string>();
            var values = new List<long>(16);
            var boxedValues = new List<object>(16);
            var utf8Names = new List<byte[]>(16);
            var safeAsciiUtf8Names = new List<byte[]?>(16);
            var seenNames = new HashSet<string>(StringComparer.Ordinal);
            string? oversized = null;
            foreach (FieldInfo field in enumType.GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (!field.IsLiteral) continue;
                var stxEnumAttr = field.GetCustomAttribute<Serialization.XmlEnumAttribute>(inherit: false);
                var bclEnumAttr = field.GetCustomAttribute<System.Xml.Serialization.XmlEnumAttribute>(inherit: false);
                if (stxEnumAttr is not null && bclEnumAttr is not null)
                    ThrowHelper.ThrowInvalidOperationException($"Enum member '{enumType.Name}.{field.Name}' cannot declare both CoreXml.Serialization.XmlEnumAttribute and System.Xml.Serialization.XmlEnumAttribute.");
                string wireName = stxEnumAttr is not null
                    ? (stxEnumAttr.Name ?? field.Name)
                    : bclEnumAttr is not null
                        ? (bclEnumAttr.Name ?? field.Name)
                        : field.Name;
                ValidateEnumWireName(enumType, field.Name, wireName, isFlags);
                if (!seenNames.Add(wireName))
                    ThrowHelper.ThrowInvalidOperationException($"Enum '{enumType.Name}' declares duplicate XML wire name '{wireName}'.");
                names.Add(wireName);
                byte[] utf8 = Encoding.UTF8.GetBytes(wireName);
                utf8Names.Add(utf8);
                safeAsciiUtf8Names.Add(IsXmlSafeAscii(utf8) ? utf8 : null);
                try
                {
                    long raw = Convert.ToInt64(field.GetRawConstantValue(), CultureInfo.InvariantCulture);
                    values.Add(raw);
                    boxedValues.Add(Enum.ToObject(enumType, raw));
                }
                catch (OverflowException ex)
                {
                    // Stock rejects ulong-backed enums whose members exceed Int64 at serializer model
                    // construction, so every write and read throws OverflowException regardless of value
                    // (oracle runs 6-7: even a defined low member or the default fails). The runtime's own
                    // message is captured once here and re-thrown with identical type and text.
                    oversized ??= ex.Message;
                    values.Add(0); // placeholder; the rejection fires before any value use
                    boxedValues.Add(Enum.ToObject(enumType, 0));
                }
            }
            Names = names.ToArray();
            Values = values.ToArray();
            BoxedValues = boxedValues.ToArray();
            Utf8Names = utf8Names.ToArray();
            SafeAsciiUtf8Names = safeAsciiUtf8Names.ToArray();
            IsFlags = isFlags;
            // Stock message type displays (oracle runs 4-5): writes use the dot-separated full name
            // ("Ns.Plain"; nested "Outer.Inner"); flags reads prepend C# symbol display "global::";
            // ordinary reads keep the bare type name at their throw site. '+' becomes '.' in both forms.
            WriteDisplay = (enumType.FullName ?? enumType.Name).Replace('+', '.');
            OversizedMessage = oversized;
            ZeroBox = Enum.ToObject(enumType, 0);
            bool simpleSafe = !isFlags && oversized is null && names.Count > 0;
            if (simpleSafe)
            {
                for (int i = 0; i < safeAsciiUtf8Names.Count; i++)
                {
                    if (safeAsciiUtf8Names[i] is not { Length: > 0 and <= 64 })
                    {
                        simpleSafe = false;
                        break;
                    }
                }
            }
            IsSimpleSafeFastPath = simpleSafe;
        }

        private static readonly SearchValues<byte> s_xmlSafeAscii = SearchValues.Create(
            " !#$%()*+,-./0123456789:;=?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_`abcdefghijklmnopqrstuvwxyz{|}~"u8);

        private static void ValidateEnumWireName(Type enumType, string fieldName, string wireName, bool isFlags)
        {
            ReadOnlySpan<char> remaining = wireName.AsSpan();
            while (!remaining.IsEmpty)
            {
                char c = remaining[0];
                if (isFlags && char.IsWhiteSpace(c))
                    ThrowHelper.ThrowInvalidOperationException($"Flags enum member '{enumType.Name}.{fieldName}' cannot use whitespace in [XmlEnum] wire name '{wireName}'.");
                if (Rune.DecodeFromUtf16(remaining, out Rune rune, out int consumed) != OperationStatus.Done)
                {
                    if (char.IsHighSurrogate(c))
                        ThrowHelper.ThrowInvalidOperationException($"Enum member '{enumType.Name}.{fieldName}' has an unpaired surrogate in [XmlEnum] wire name.");
                    ThrowHelper.ThrowInvalidOperationException($"Enum member '{enumType.Name}.{fieldName}' has an invalid XML character in [XmlEnum] wire name.");
                }
                if (!Utf8XmlPrimitives.IsXmlChar(rune.Value))
                    ThrowHelper.ThrowInvalidOperationException($"Enum member '{enumType.Name}.{fieldName}' has an invalid XML character in [XmlEnum] wire name.");
                remaining = remaining[consumed..];
            }
        }

        private static bool IsXmlSafeAscii(byte[] utf8) =>
            !utf8.AsSpan().ContainsAnyExcept(s_xmlSafeAscii);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryCopyLiteral(ReadOnlySpan<byte> literal, Span<byte> destination, out int written)
    {
        if (!literal.TryCopyTo(destination))
        {
            written = 0;
            return false;
        }
        written = literal.Length;
        return true;
    }

    private static string FormatHalf(Half value) => Half.IsNegativeInfinity(value) ? "-INF"
        : Half.IsPositiveInfinity(value) ? "INF"
        : Half.IsNaN(value) ? "NaN"
        : value == Half.Zero && Half.IsNegative(value) ? "-0"
        : value.ToString("G", NumberFormatInfo.InvariantInfo);

    private static string FormatSingle(float value) => float.IsNegativeInfinity(value) ? "-INF"
        : float.IsPositiveInfinity(value) ? "INF"
        : value == 0 && float.IsNegative(value) ? "-0"
        : value.ToString("R", NumberFormatInfo.InvariantInfo);

    internal static string FormatDouble(double value) => double.IsNegativeInfinity(value) ? "-INF"
        : double.IsPositiveInfinity(value) ? "INF"
        : value == 0 && double.IsNegative(value) ? "-0"
        : value.ToString("R", NumberFormatInfo.InvariantInfo);

    private const NumberStyles FloatingStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;

    internal static Half ParseHalf(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        ReadOnlySpan<char> value = text.AsSpan().Trim(" \t\r\n");
        if (value is "-INF") return Half.NegativeInfinity;
        if (value is "INF") return Half.PositiveInfinity;
        if (value is "NaN") return Half.NaN;
        if (!Half.TryParse(value, FloatingStyle, NumberFormatInfo.InvariantInfo, out Half result))
            ThrowHelper.ThrowFormatException("The XML value is not a valid Half.");
        return result == Half.Zero && value.Length > 0 && value[0] == '-' ? Half.NegativeZero : result;
    }

    internal static float ParseSingle(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return ParseSingleToken(text.AsSpan().Trim(" \t\r\n"));
    }

    internal static float ParseSingleToken(ReadOnlySpan<char> value)
    {
        if (value is "-INF") return float.NegativeInfinity;
        if (value is "INF") return float.PositiveInfinity;
        if (!float.TryParse(value, FloatingStyle, NumberFormatInfo.InvariantInfo, out float result))
            ThrowHelper.ThrowFormatException("The XML value is not a valid Single.");
        return result == 0 && value.Length > 0 && value[0] == '-' ? -0f : result;
    }

    internal static double ParseDouble(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return ParseDoubleToken(text.AsSpan().Trim(" \t\r\n"));
    }

    internal static double ParseDoubleToken(ReadOnlySpan<char> value)
    {
        if (value is "-INF") return double.NegativeInfinity;
        if (value is "INF") return double.PositiveInfinity;
        // Preserve the historical double-specific whitespace styles after XML trimming.
        if (!double.TryParse(value, FloatingStyle | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, NumberFormatInfo.InvariantInfo, out double result))
            ThrowHelper.ThrowFormatException("The XML value is not a valid Double.");
        ReadOnlySpan<char> trimmed = value.TrimStart();
        return result == 0 && !trimmed.IsEmpty && trimmed[0] == '-' ? -0d : result;
    }

    internal static bool ParseBoolean(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return ParseBooleanToken(text.AsSpan().Trim(" \t\r\n"));
    }

    internal static bool ParseBooleanToken(ReadOnlySpan<char> trimmed)
    {
        if (trimmed is "true" or "1") return true;
        if (trimmed is "false" or "0") return false;
        ThrowHelper.ThrowInvalidBooleanFormat();
        return false;
    }

    // Preserve the existing fixed-width unsigned lexical contract (no leading sign).
    private const NumberStyles UnsignedStyle = NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;
    private const NumberStyles DecimalStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint
        | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;

    internal static byte ParseByte(string text) => ParseUnsignedInteger<byte>(text, "Byte");
    internal static sbyte ParseSByte(string text) => ParseSignedInteger<sbyte>(text, "SByte");
    internal static short ParseInt16(string text) => ParseSignedInteger<short>(text, "Int16");
    internal static ushort ParseUInt16(string text) => ParseUnsignedInteger<ushort>(text, "UInt16");
    internal static int ParseInt32(string text) => ParseSignedInteger<int>(text, "Int32");
    internal static int ParseInt32Token(ReadOnlySpan<char> span) => ParseSignedIntegerSpan<int>(span, "Int32");
    internal static uint ParseUInt32(string text) => ParseUnsignedInteger<uint>(text, "UInt32");
    internal static long ParseInt64(string text) => ParseSignedInteger<long>(text, "Int64");
    internal static long ParseInt64Token(ReadOnlySpan<char> span) => ParseSignedIntegerSpan<long>(span, "Int64");
    internal static ulong ParseUInt64(string text) => ParseUnsignedInteger<ulong>(text, "UInt64");
    internal static Int128 ParseInt128(string text) => ParseSignedInteger<Int128>(text, "Int128");
    internal static UInt128 ParseUInt128(string text) => ParseSignedInteger<UInt128>(text, "UInt128");
    internal static decimal ParseDecimal(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return ParseDecimalToken(text.AsSpan());
    }

    internal static decimal ParseDecimalToken(ReadOnlySpan<char> value)
    {
        if (decimal.TryParse(value, DecimalStyle, NumberFormatInfo.InvariantInfo, out decimal result))
            return result;
        if (IsValidDecimalSyntax(value))
            ThrowHelper.ThrowOverflowException("The XML value was either too large or too small for Decimal.");
        ThrowHelper.ThrowFormatException("The XML value is not a valid Decimal.");
        return 0m;
    }

    internal static Guid ParseGuid(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Guid.TryParse(text, out Guid result))
            return result;
        ThrowHelper.ThrowFormatException("The XML value is not a valid Guid.");
        return default;
    }

    internal static DateOnly ParseDateOnly(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (DateOnly.TryParseExact(text.AsSpan().Trim(" \t\r\n"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly result))
            return result;
        ThrowHelper.ThrowFormatException("The XML value is not a valid DateOnly.");
        return default;
    }

    internal static Uri ParseUri(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Uri.TryCreate(text, UriKind.RelativeOrAbsolute, out Uri? result))
            return result;
        throw new UriFormatException("The XML value is not a valid URI.");
    }

    internal static Version ParseVersion(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            return Version.Parse(text);
        }
        catch (FormatException)
        {
            ThrowHelper.ThrowFormatException("The XML value is not a valid Version.");
            return null!;
        }
    }

    internal static byte[] ParseBase64(string text) => ScalarExtended.ParseBase64Strict(text);

    private static T ParseSignedInteger<T>(string text, string typeName) where T : struct, System.Numerics.INumberBase<T>
    {
        ArgumentNullException.ThrowIfNull(text);
        return ParseSignedIntegerSpan<T>(text.AsSpan(), typeName);
    }

    private static T ParseSignedIntegerSpan<T>(ReadOnlySpan<char> span, string typeName) where T : struct, System.Numerics.INumberBase<T>
    {
        if (T.TryParse(span, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out T result))
            return result;
        if (IsValidIntegerSyntax(span, allowSign: true))
            ThrowHelper.ThrowOverflowException($"The XML value was either too large or too small for {typeName}.");
        ThrowHelper.ThrowFormatException($"The XML value is not a valid {typeName}.");
        return default;
    }

    private static T ParseUnsignedInteger<T>(string text, string typeName) where T : struct, System.Numerics.INumberBase<T>
    {
        ArgumentNullException.ThrowIfNull(text);
        ReadOnlySpan<char> span = text.AsSpan();
        if (T.TryParse(span, UnsignedStyle, NumberFormatInfo.InvariantInfo, out T result))
            return result;
        if (IsValidIntegerSyntax(span, allowSign: false))
            ThrowHelper.ThrowOverflowException($"The XML value was either too large or too small for {typeName}.");
        ThrowHelper.ThrowFormatException($"The XML value is not a valid {typeName}.");
        return default;
    }

    private static bool IsValidIntegerSyntax(ReadOnlySpan<char> text, bool allowSign)
    {
        ReadOnlySpan<char> trimmed = text.Trim(" \t\n\v\f\r");
        if (trimmed.IsEmpty)
            return false;
        int i = 0;
        if (allowSign && trimmed[0] is '+' or '-')
            i = 1;
        if (i >= trimmed.Length)
            return false;
        for (; i < trimmed.Length; i++)
        {
            if (!char.IsAsciiDigit(trimmed[i]))
                return false;
        }
        return true;
    }

    private static bool IsValidDecimalSyntax(ReadOnlySpan<char> text)
    {
        ReadOnlySpan<char> trimmed = text.Trim(" \t\n\v\f\r");
        if (trimmed.IsEmpty)
            return false;
        int i = 0;
        if (trimmed[0] is '+' or '-')
            i = 1;
        bool sawDigit = false;
        bool sawDot = false;
        for (; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (char.IsAsciiDigit(c))
                sawDigit = true;
            else if (c == '.' && !sawDot)
                sawDot = true;
            else
                return false;
        }
        return sawDigit;
    }

    // Only cache successes. Failed conversions still go through Parse after the end tag
    // so a malformed closing tag takes precedence over a format or overflow error.
    internal static object? TryParseUtf8Number(ReadOnlySpan<byte> text, Type type)
    {
        // Bound speculative work for very long or malformed input.
        if (text.Length > 128) return null;
        if (type == typeof(int) && int.TryParse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out int i))
            return i;
        if (type == typeof(decimal) && decimal.TryParse(text, DecimalStyle, NumberFormatInfo.InvariantInfo, out decimal d))
            return d;
        if (type == typeof(long) && long.TryParse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out long l))
            return l;
        return null;
    }

    internal static object Parse(string text, Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string)) return text;
        if (type == typeof(bool)) return ParseBoolean(text);
        // BCL XmlSerializer parity (#253): char is its decimal Unicode code point on the wire, so it shares
        // the fixed-width unsigned lexical contract; range failure stays OverflowException like byte/ushort
        // siblings (the BCL oracle reports the same UInt16 range error).
        if (type == typeof(char)) return (char)ParseUInt16(text);
        if (type == typeof(byte)) return ParseByte(text);
        if (type == typeof(sbyte)) return ParseSByte(text);
        if (type == typeof(short)) return ParseInt16(text);
        if (type == typeof(ushort)) return ParseUInt16(text);
        if (type == typeof(int)) return ParseInt32(text);
        if (type == typeof(uint)) return ParseUInt32(text);
        if (type == typeof(long)) return ParseInt64(text);
        if (type == typeof(ulong)) return ParseUInt64(text);
        if (type == typeof(Int128)) return ParseInt128(text);
        if (type == typeof(UInt128)) return ParseUInt128(text);
        if (type == typeof(Half)) return ParseHalf(text);
        if (type == typeof(float)) return ParseSingle(text);
        if (type == typeof(double)) return ParseDouble(text);
        if (type == typeof(decimal)) return ParseDecimal(text);
        if (type == typeof(DateTime)) return ScalarCalendar.ParseDateTime(text);
        if (type == typeof(DateTimeOffset)) return ScalarCalendar.ParseDateTimeOffset(text);
        if (type == typeof(TimeSpan)) return ScalarDuration.Parse(text);
        if (type == typeof(Guid)) return ParseGuid(text);
        if (type == typeof(XmlHexBinary)) return new XmlHexBinary(Convert.FromHexString(text.AsSpan().Trim(" \t\r\n")));
        if (type == typeof(byte[])) return Convert.FromBase64String(text);
        if (type == typeof(Memory<byte>)) return new Memory<byte>(Convert.FromBase64String(text));
        if (type == typeof(ReadOnlyMemory<byte>)) return new ReadOnlyMemory<byte>(Convert.FromBase64String(text));
        if (type == typeof(Uri)) return ParseUri(text);
        if (type == typeof(Version)) return ParseVersion(text);
        if (type == typeof(DateOnly)) return ParseDateOnly(text);
        if (type == typeof(TimeOnly)) return ScalarCalendar.ParseTimeOnly(text);
        if (type == typeof(System.Xml.XmlQualifiedName) || type == typeof(XmlExpandedName))
            return ParseContextFreeQName(text, type);
        if (type == typeof(BigInteger)) return ScalarExtended.ParseBigInteger(text);
        if (type == typeof(Rune)) return ScalarExtended.ParseRune(text);
        if (type == typeof(IPAddress)) return ScalarExtended.ParseIPAddress(text);
        if (type == typeof(IPNetwork)) return ScalarExtended.ParseIPNetwork(text);
        if (type == typeof(IPEndPoint)) return ScalarExtended.ParseIPEndPoint(text);
        if (type == typeof(TimeZoneInfo)) return ScalarExtended.ParseTimeZoneInfo(text);
        if (type == typeof(CultureInfo)) return ScalarExtended.ParseCultureInfo(text);
        if (type == typeof(Complex)) return ScalarExtended.ParseComplex(text);
        if (type == typeof(ArraySegment<byte>)) return ScalarExtended.ParseArraySegmentByte(text);
        if (NumericCompat.TryParse(text, type, out object? extendedParsed)) return extendedParsed!;
        if (type.IsEnum) return ParseEnum(text, type);
        ThrowHelper.ThrowNotAScalarXmlValue(type);
        return null!;
    }

    internal static readonly XmlExpandedName EmptyExpandedName = new(string.Empty, string.Empty);

    private static object ParseContextFreeQName(string text, Type type)
    {
        ReadOnlySpan<char> trimmed = text.AsSpan().Trim(" \t\r\n");
        if (trimmed.IsEmpty)
            return type == typeof(XmlExpandedName) ? EmptyExpandedName : System.Xml.XmlQualifiedName.Empty;
        if (trimmed.Contains(':'))
            ThrowHelper.ThrowXmlProcessingException("Undeclared XML namespace prefix in qualified name.");
        if (!XmlName.IsValidNCName(trimmed, Xml10Edition.Fifth))
            ThrowHelper.ThrowXmlProcessingException("The XML value is not a valid XML qualified name.");
        string local = trimmed.Length == text.Length ? text : trimmed.ToString();
        return type == typeof(XmlExpandedName)
            ? new XmlExpandedName(local, string.Empty)
            : new System.Xml.XmlQualifiedName(local, string.Empty);
    }

    internal static T Parse<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] T>(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (typeof(T) == typeof(string))
            return (T)(object)text;
        if (typeof(T) == typeof(bool))
            return (T)(object)ParseBoolean(text);
        if (typeof(T) == typeof(int))
            return (T)(object)ParseInt32(text);
        if (typeof(T) == typeof(long))
            return (T)(object)ParseInt64(text);
        if (typeof(T) == typeof(double))
            return (T)(object)ParseDouble(text);
        if (typeof(T) == typeof(decimal))
            return (T)(object)ParseDecimal(text);
        if (typeof(T) == typeof(float))
            return (T)(object)ParseSingle(text);
        if (typeof(T) == typeof(uint))
            return (T)(object)ParseUInt32(text);
        if (typeof(T) == typeof(ulong))
            return (T)(object)ParseUInt64(text);
        if (typeof(T) == typeof(short))
            return (T)(object)ParseInt16(text);
        if (typeof(T) == typeof(ushort))
            return (T)(object)ParseUInt16(text);
        if (typeof(T) == typeof(byte))
            return (T)(object)ParseByte(text);
        if (typeof(T) == typeof(sbyte))
            return (T)(object)ParseSByte(text);
        if (typeof(T) == typeof(DateTime))
            return (T)(object)ScalarCalendar.ParseDateTime(text);
        if (typeof(T) == typeof(DateTimeOffset))
            return (T)(object)ScalarCalendar.ParseDateTimeOffset(text);
        if (typeof(T) == typeof(TimeSpan))
            return (T)(object)ScalarDuration.Parse(text);
        if (typeof(T) == typeof(Guid))
            return (T)(object)ParseGuid(text);
        if (typeof(T) == typeof(DateOnly))
            return (T)(object)ParseDateOnly(text);
        if (typeof(T) == typeof(TimeOnly))
            return (T)(object)ScalarCalendar.ParseTimeOnly(text);
        if (typeof(T) == typeof(BigInteger))
            return (T)(object)ScalarExtended.ParseBigInteger(text);
        if (typeof(T) == typeof(Rune))
            return (T)(object)ScalarExtended.ParseRune(text);
        if (typeof(T) == typeof(IPAddress))
            return (T)(object)ScalarExtended.ParseIPAddress(text);
        if (typeof(T) == typeof(IPNetwork))
            return (T)(object)ScalarExtended.ParseIPNetwork(text);
        if (typeof(T) == typeof(IPEndPoint))
            return (T)(object)ScalarExtended.ParseIPEndPoint(text);
        if (typeof(T) == typeof(TimeZoneInfo))
            return (T)(object)ScalarExtended.ParseTimeZoneInfo(text);
        if (typeof(T) == typeof(CultureInfo))
            return (T)(object)ScalarExtended.ParseCultureInfo(text);
        if (typeof(T) == typeof(Complex))
            return (T)(object)ScalarExtended.ParseComplex(text);
        if (typeof(T) == typeof(ArraySegment<byte>))
            return (T)(object)ScalarExtended.ParseArraySegmentByte(text);

        Type targetType = typeof(T);
        Type? underlying = Nullable.GetUnderlyingType(targetType);
        if (underlying is not null &&
            (underlying == typeof(Rune) ? text.Length == 0 : text.AsSpan().Trim(" \t\r\n").IsEmpty))
            return default!;

        return (T)Parse(text, underlying ?? targetType);
    }

    internal static bool TryParse<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] T>(
        string text,
        [MaybeNullWhen(false)] out T value)
    {
        try
        {
            value = Parse<T>(text);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException or InvalidOperationException or XmlProcessingException)
        {
            value = default;
            return false;
        }
    }
}
