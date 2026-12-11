namespace System.Text.Xml.Internal.Platform;

/// <summary>
/// Target-framework shim for .NET 11 IEEE 754-2019 extended numeric codecs
/// (<c>BFloat16</c>, <c>Decimal32</c>, <c>Decimal64</c>, <c>Decimal128</c>).
/// On <c>net10.0</c>, all checks constant-fold to <see langword="false"/>.
/// </summary>
internal static partial class NumericCompat
{
    internal static partial bool IsExtendedNumeric(Type type);

    internal static partial bool IsDefault(object value, Type type);

    internal static partial bool TryFormatAsciiUtf8(object value, Type actualType, Span<byte> destination, out int written);

    internal static partial bool TryFormat(object value, Type actualType, out string formatted);

    internal static partial bool TryParse(string text, Type actualType, out object? parsed);
}
