using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CoreXml.Internal.Platform;

internal static partial class NumericCompat
{
    private const NumberStyles FloatingStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool IsExtendedNumeric(Type type) =>
        type == typeof(BFloat16) || type == typeof(Decimal32) || type == typeof(Decimal64) || type == typeof(Decimal128);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool IsDefault(object value, Type type)
    {
        if (type == typeof(BFloat16)) return value is BFloat16 bf && bf == default(BFloat16);
        if (type == typeof(Decimal32)) return value is Decimal32 d32 && d32 == default(Decimal32);
        if (type == typeof(Decimal64)) return value is Decimal64 d64 && d64 == default(Decimal64);
        if (type == typeof(Decimal128)) return value is Decimal128 d128 && d128 == default(Decimal128);
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool IsDefaultValue<T>(T value) where T : struct
    {
        if (typeof(T) == typeof(BFloat16)) return (BFloat16)(object)value == default(BFloat16);
        if (typeof(T) == typeof(Decimal32)) return (Decimal32)(object)value == default(Decimal32);
        if (typeof(T) == typeof(Decimal64)) return (Decimal64)(object)value == default(Decimal64);
        if (typeof(T) == typeof(Decimal128)) return (Decimal128)(object)value == default(Decimal128);
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool TryFormatAsciiUtf8(object value, Type actualType, Span<byte> destination, out int written)
    {
        if (actualType == typeof(BFloat16))
            return TryFormatIeeeUtf8((BFloat16)value, destination, out written);
        if (actualType == typeof(Decimal32))
            return TryFormatIeeeUtf8((Decimal32)value, destination, out written);
        if (actualType == typeof(Decimal64))
            return TryFormatIeeeUtf8((Decimal64)value, destination, out written);
        if (actualType == typeof(Decimal128))
            return TryFormatIeeeUtf8((Decimal128)value, destination, out written);
        written = 0;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool TryWriteUtf8<T>(ref FastUtf8Buffer sb, T value) where T : struct
    {
        if (typeof(T) == typeof(BFloat16)) { WriteIeeeToBuffer(ref sb, (BFloat16)(object)value); return true; }
        if (typeof(T) == typeof(Decimal32)) { WriteIeeeToBuffer(ref sb, (Decimal32)(object)value); return true; }
        if (typeof(T) == typeof(Decimal64)) { WriteIeeeToBuffer(ref sb, (Decimal64)(object)value); return true; }
        if (typeof(T) == typeof(Decimal128)) { WriteIeeeToBuffer(ref sb, (Decimal128)(object)value); return true; }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool TryWriteBoxedUtf8(ref FastUtf8Buffer sb, Type actualType, object value)
    {
        if (actualType == typeof(BFloat16)) { WriteIeeeToBuffer(ref sb, (BFloat16)value); return true; }
        if (actualType == typeof(Decimal32)) { WriteIeeeToBuffer(ref sb, (Decimal32)value); return true; }
        if (actualType == typeof(Decimal64)) { WriteIeeeToBuffer(ref sb, (Decimal64)value); return true; }
        if (actualType == typeof(Decimal128)) { WriteIeeeToBuffer(ref sb, (Decimal128)value); return true; }
        return false;
    }

    private static void WriteIeeeToBuffer<T>(ref FastUtf8Buffer sb, T value)
        where T : struct, IFloatingPointIeee754<T>, IUtf8SpanFormattable
    {
        Span<byte> dst = sb.GetSpan(64);
        int written;
        while (!TryFormatIeeeUtf8(value, dst, out written))
            dst = sb.GetSpan(dst.Length * 2);
        sb.Advance(written);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool TryFormat(object value, Type actualType, out string formatted)
    {
        if (actualType == typeof(BFloat16)) { formatted = FormatIeee((BFloat16)value); return true; }
        if (actualType == typeof(Decimal32)) { formatted = FormatIeee((Decimal32)value); return true; }
        if (actualType == typeof(Decimal64)) { formatted = FormatIeee((Decimal64)value); return true; }
        if (actualType == typeof(Decimal128)) { formatted = FormatIeee((Decimal128)value); return true; }
        formatted = string.Empty;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool TryParse(string text, Type actualType, out object? parsed)
    {
        if (actualType == typeof(BFloat16)) { parsed = ParseIeee<BFloat16>(text); return true; }
        if (actualType == typeof(Decimal32)) { parsed = ParseIeee<Decimal32>(text); return true; }
        if (actualType == typeof(Decimal64)) { parsed = ParseIeee<Decimal64>(text); return true; }
        if (actualType == typeof(Decimal128)) { parsed = ParseIeee<Decimal128>(text); return true; }
        parsed = null;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool TryParseUtf8<T>(ReadOnlySpan<byte> trimmedUtf8, out T value) where T : struct
    {
        if (typeof(T) == typeof(BFloat16)) { bool ok = TryParseIeeeUtf8(trimmedUtf8, out BFloat16 v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(Decimal32)) { bool ok = TryParseIeeeUtf8(trimmedUtf8, out Decimal32 v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(Decimal64)) { bool ok = TryParseIeeeUtf8(trimmedUtf8, out Decimal64 v); value = (T)(object)v; return ok; }
        if (typeof(T) == typeof(Decimal128)) { bool ok = TryParseIeeeUtf8(trimmedUtf8, out Decimal128 v); value = (T)(object)v; return ok; }
        value = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool TryParseBoxedUtf8(ReadOnlySpan<byte> trimmedUtf8, Type actualType, out object? parsed)
    {
        if (actualType == typeof(BFloat16)) { bool ok = TryParseIeeeUtf8(trimmedUtf8, out BFloat16 v); parsed = ok ? v : null; return ok; }
        if (actualType == typeof(Decimal32)) { bool ok = TryParseIeeeUtf8(trimmedUtf8, out Decimal32 v); parsed = ok ? v : null; return ok; }
        if (actualType == typeof(Decimal64)) { bool ok = TryParseIeeeUtf8(trimmedUtf8, out Decimal64 v); parsed = ok ? v : null; return ok; }
        if (actualType == typeof(Decimal128)) { bool ok = TryParseIeeeUtf8(trimmedUtf8, out Decimal128 v); parsed = ok ? v : null; return ok; }
        parsed = null;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool TryParseValue<T>(string text, out T value) where T : struct
    {
        if (typeof(T) == typeof(BFloat16)) { bool ok = TryParseIeeeText(text, out BFloat16 v); value = Reinterpret<BFloat16, T>(in v); return ok; }
        if (typeof(T) == typeof(Decimal32)) { bool ok = TryParseIeeeText(text, out Decimal32 v); value = Reinterpret<Decimal32, T>(in v); return ok; }
        if (typeof(T) == typeof(Decimal64)) { bool ok = TryParseIeeeText(text, out Decimal64 v); value = Reinterpret<Decimal64, T>(in v); return ok; }
        if (typeof(T) == typeof(Decimal128)) { bool ok = TryParseIeeeText(text, out Decimal128 v); value = Reinterpret<Decimal128, T>(in v); return ok; }
        value = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial T ParseValue<T>(string text) where T : struct
    {
        ArgumentNullException.ThrowIfNull(text);
        if (typeof(T) == typeof(BFloat16)) { BFloat16 v = ParseIeee<BFloat16>(text); return Reinterpret<BFloat16, T>(in v); }
        if (typeof(T) == typeof(Decimal32)) { Decimal32 v = ParseIeee<Decimal32>(text); return Reinterpret<Decimal32, T>(in v); }
        if (typeof(T) == typeof(Decimal64)) { Decimal64 v = ParseIeee<Decimal64>(text); return Reinterpret<Decimal64, T>(in v); }
        if (typeof(T) == typeof(Decimal128)) { Decimal128 v = ParseIeee<Decimal128>(text); return Reinterpret<Decimal128, T>(in v); }
        ThrowHelper.ThrowNotAScalarXmlValue(typeof(T));
        return default;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TTo Reinterpret<TFrom, TTo>(in TFrom value)
        where TFrom : struct
        where TTo : struct =>
        MemoryMarshal.Cast<TFrom, TTo>(new ReadOnlySpan<TFrom>(in value))[0];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool TryParseBoxedSafe(string text, Type actualType, out object? parsed)
    {
        if (actualType == typeof(BFloat16)) { bool ok = TryParseIeeeText(text, out BFloat16 v); parsed = ok ? v : null; return ok; }
        if (actualType == typeof(Decimal32)) { bool ok = TryParseIeeeText(text, out Decimal32 v); parsed = ok ? v : null; return ok; }
        if (actualType == typeof(Decimal64)) { bool ok = TryParseIeeeText(text, out Decimal64 v); parsed = ok ? v : null; return ok; }
        if (actualType == typeof(Decimal128)) { bool ok = TryParseIeeeText(text, out Decimal128 v); parsed = ok ? v : null; return ok; }
        parsed = null;
        return false;
    }

    private static bool TryParseIeeeUtf8<T>(ReadOnlySpan<byte> value, out T result)
        where T : struct, IFloatingPointIeee754<T>, IUtf8SpanParsable<T>
    {
        if (value.IsEmpty || value[^1] == 0) { result = default; return false; }
        if (value.SequenceEqual("-INF"u8)) { result = T.NegativeInfinity; return true; }
        if (value.SequenceEqual("INF"u8)) { result = T.PositiveInfinity; return true; }
        if (value.SequenceEqual("NaN"u8)) { result = T.NaN; return true; }
        if (IsNonFinitePrefix(value)) { result = default; return false; }
        if (!T.TryParse(value, FloatingStyle, NumberFormatInfo.InvariantInfo, out result))
            return false;
        if (result == T.Zero && value[0] == (byte)'-')
            result = T.NegativeZero;
        return true;
    }

    private static bool TryParseIeeeText<T>(string text, out T result)
        where T : struct, IFloatingPointIeee754<T>
    {
        ReadOnlySpan<char> value = text.AsSpan().Trim(" \t\r\n");
        if (value.IsEmpty) { result = default; return false; }
        if (value is "-INF") { result = T.NegativeInfinity; return true; }
        if (value is "INF") { result = T.PositiveInfinity; return true; }
        if (value is "NaN") { result = T.NaN; return true; }
        if (value[0] is 'I' or 'i' or 'N' or 'n' or '\u221E' ||
            (value.Length > 1 && value[0] is '+' or '-' && value[1] is 'I' or 'i' or 'N' or 'n' or '\u221E'))
        {
            result = default;
            return false;
        }
        if (!T.TryParse(value, FloatingStyle, NumberFormatInfo.InvariantInfo, out result))
            return false;
        if (result == T.Zero && value[0] == '-')
            result = T.NegativeZero;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsNonFinitePrefix(ReadOnlySpan<byte> trimmed) =>
        trimmed[0] is (byte)'I' or (byte)'i' or (byte)'N' or (byte)'n' ||
        (trimmed.Length > 1 && trimmed[0] is (byte)'+' or (byte)'-' && trimmed[1] is (byte)'I' or (byte)'i' or (byte)'N' or (byte)'n');

    private static bool TryFormatIeeeUtf8<T>(T value, Span<byte> destination, out int written)
        where T : struct, IFloatingPointIeee754<T>, IUtf8SpanFormattable
    {
        if (T.IsNegativeInfinity(value)) return TryCopyLiteral("-INF"u8, destination, out written);
        if (T.IsPositiveInfinity(value)) return TryCopyLiteral("INF"u8, destination, out written);
        if (T.IsNaN(value)) return TryCopyLiteral("NaN"u8, destination, out written);
        if (value == T.Zero && T.IsNegative(value)) return TryCopyLiteral("-0"u8, destination, out written);
        return value.TryFormat(destination, out written, default, NumberFormatInfo.InvariantInfo);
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

    private static string FormatIeee<T>(T value) where T : struct, IFloatingPointIeee754<T>
    {
        if (T.IsNegativeInfinity(value)) return "-INF";
        if (T.IsPositiveInfinity(value)) return "INF";
        if (T.IsNaN(value)) return "NaN";
        if (value == T.Zero && T.IsNegative(value)) return "-0";
        return value.ToString(null, NumberFormatInfo.InvariantInfo);
    }

    private static T ParseIeee<T>(string text) where T : struct, IFloatingPointIeee754<T>
    {
        ArgumentNullException.ThrowIfNull(text);
        ReadOnlySpan<char> value = text.AsSpan().Trim(" \t\r\n");
        if (value is "-INF") return T.NegativeInfinity;
        if (value is "INF") return T.PositiveInfinity;
        if (value is "NaN") return T.NaN;
        if (!T.TryParse(value, FloatingStyle, NumberFormatInfo.InvariantInfo, out T result))
            ThrowHelper.ThrowFormatException($"The XML value is not a valid {typeof(T).Name}.");
        return result == T.Zero && value.Length > 0 && value[0] == '-' ? T.NegativeZero : result;
    }
}
