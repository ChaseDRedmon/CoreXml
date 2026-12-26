namespace CoreXml.Internal.Platform;

/// <summary>
/// Target-framework shim for .NET 11 IEEE 754-2019 extended numeric codecs
/// (<c>BFloat16</c>, <c>Decimal32</c>, <c>Decimal64</c>, <c>Decimal128</c>).
/// On <c>net10.0</c>, all checks constant-fold to <see langword="false"/>.
/// </summary>
internal static partial class NumericCompat
{
    internal static partial bool IsExtendedNumeric(Type type);

    internal static partial bool IsDefault(object value, Type type);

    internal static partial bool IsDefaultValue<T>(T value) where T : struct;

    internal static partial bool TryFormatAsciiUtf8(object value, Type actualType, Span<byte> destination, out int written);

    internal static partial bool TryWriteUtf8<T>(ref FastUtf8Buffer sb, T value) where T : struct;

    internal static partial bool TryWriteBoxedUtf8(ref FastUtf8Buffer sb, Type actualType, object value);

    internal static partial bool TryFormat(object value, Type actualType, out string formatted);

    internal static partial bool TryParse(string text, Type actualType, out object? parsed);

    internal static partial bool TryParseUtf8<T>(ReadOnlySpan<byte> trimmedUtf8, out T value) where T : struct;

    internal static partial bool TryParseBoxedUtf8(ReadOnlySpan<byte> trimmedUtf8, Type actualType, out object? parsed);

    internal static partial bool TryParseValue<T>(string text, out T value) where T : struct;

    internal static partial T ParseValue<T>(string text) where T : struct;

    internal static partial bool TryParseBoxedSafe(string text, Type actualType, out object? parsed);
}
