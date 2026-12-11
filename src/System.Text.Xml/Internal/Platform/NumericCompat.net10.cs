using System.Runtime.CompilerServices;

namespace System.Text.Xml.Internal.Platform;

internal static partial class NumericCompat
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool IsExtendedNumeric(Type type) => false;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool IsDefault(object value, Type type) => false;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static partial bool TryFormatAsciiUtf8(object value, Type actualType, Span<byte> destination, out int written)
    {
        written = 0;
        return false;
    }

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
}
