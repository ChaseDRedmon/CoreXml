using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace System.Text.Xml.Internal.Platform;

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
        T result = T.Parse(value, FloatingStyle, NumberFormatInfo.InvariantInfo);
        return result == T.Zero && value.Length > 0 && value[0] == '-' ? T.NegativeZero : result;
    }
}
