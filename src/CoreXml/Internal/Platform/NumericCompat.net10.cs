using System.Runtime.CompilerServices;

namespace CoreXml.Internal.Platform;

internal static partial class NumericCompat
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool IsExtendedNumeric(Type type) => false;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool IsDefault(object value, Type type) => false;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool IsDefaultValue<T>(T value) where T : struct => false;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool TryFormatAsciiUtf8(object value, Type actualType, Span<byte> destination, out int written)
    {
        written = 0;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool TryWriteUtf8<T>(ref FastUtf8Buffer sb, T value) where T : struct => false;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool TryWriteBoxedUtf8(ref FastUtf8Buffer sb, Type actualType, object value) => false;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool TryFormat(object value, Type actualType, out string formatted)
    {
        formatted = string.Empty;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool TryParse(string text, Type actualType, out object? parsed)
    {
        parsed = null;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool TryParseUtf8<T>(ReadOnlySpan<byte> trimmedUtf8, out T value) where T : struct
    {
        value = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool TryParseBoxedUtf8(ReadOnlySpan<byte> trimmedUtf8, Type actualType, out object? parsed)
    {
        parsed = null;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool TryParseValue<T>(string text, out T value) where T : struct
    {
        value = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial T ParseValue<T>(string text) where T : struct
    {
        ArgumentNullException.ThrowIfNull(text);
        ThrowHelper.ThrowNotAScalarXmlValue(typeof(T));
        return default;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool TryParseBoxedSafe(string text, Type actualType, out object? parsed)
    {
        parsed = null;
        return false;
    }
}
