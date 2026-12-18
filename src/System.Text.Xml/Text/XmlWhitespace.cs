using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text.Xml.Internal;

namespace System.Text.Xml;

/// <summary>
/// General-purpose XML 1.0 whitespace (<c>#x20</c>, <c>#x9</c>, <c>#xA</c>, <c>#xD</c>)
/// classification, trimming, replacement, collapse, and removal helpers.
/// </summary>
public static class XmlWhitespace
{
    /// <summary>Shared vectorized search table for XML 1.0 UTF-8 whitespace bytes (<c>0x20</c>, <c>0x09</c>, <c>0x0A</c>, <c>0x0D</c>).</summary>
    public static SearchValues<byte> Utf8SearchValues => Utf8XmlPrimitives.XmlWhitespaceBytes;

    /// <summary>Shared vectorized search table for XML 1.0 UTF-16 whitespace characters (<c>#x20</c>, <c>#x9</c>, <c>#xA</c>, <c>#xD</c>).</summary>
    public static SearchValues<char> CharSearchValues => Utf8XmlPrimitives.XmlWhitespaceChars;

    /// <summary>Returns <see langword="true"/> if <paramref name="utf8Value"/> is empty or contains only XML 1.0 whitespace bytes.</summary>
    public static bool IsAllXmlWhitespace(ReadOnlySpan<byte> utf8Value) =>
        !utf8Value.ContainsAnyExcept(Utf8XmlPrimitives.XmlWhitespaceBytes);

    /// <summary>Returns <see langword="true"/> if <paramref name="value"/> is empty or contains only XML 1.0 whitespace characters.</summary>
    public static bool IsAllXmlWhitespace(ReadOnlySpan<char> value) =>
        !value.ContainsAnyExcept(Utf8XmlPrimitives.XmlWhitespaceChars);

    /// <summary>Returns <see langword="true"/> if <paramref name="value"/> is an XML 1.0 whitespace character (<c>#x20</c>, <c>#x9</c>, <c>#xA</c>, or <c>#xD</c>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsXmlWhitespace(char value) => value is ' ' or '\t' or '\n' or '\r';

    /// <summary>Returns <see langword="true"/> if <paramref name="value"/> is an XML 1.0 whitespace byte (<c>0x20</c>, <c>0x09</c>, <c>0x0A</c>, or <c>0x0D</c>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsXmlWhitespace(byte value) => value is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r';

    /// <summary>Trims leading and trailing XML 1.0 whitespace characters from <paramref name="value"/>.</summary>
    public static ReadOnlySpan<char> Trim(ReadOnlySpan<char> value) =>
        value.Trim(" \t\r\n");

    /// <summary>Trims leading and trailing XML 1.0 whitespace bytes from <paramref name="utf8Value"/>.</summary>
    public static ReadOnlySpan<byte> Trim(ReadOnlySpan<byte> utf8Value) =>
        Utf8XmlPrimitives.TrimXmlSpace(utf8Value);

    /// <summary>
    /// Replaces XML 1.0 tab (<c>#x9</c>), line feed (<c>#xA</c>), and carriage return (<c>#xD</c>) characters
    /// with space (<c>#x20</c>) without collapsing runs or trimming. Returns <paramref name="value"/> unchanged when no replacement is needed.
    /// </summary>
    public static string Replace(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length == 0)
            return value;

        int first = value.AsSpan().IndexOfAny('\t', '\n', '\r');
        if (first < 0)
            return value;

        return string.Create(value.Length, (value, first), static (dest, state) =>
        {
            ReadOnlySpan<char> src = state.value.AsSpan();
            int pos = state.first;
            if (pos > 0)
                src[..pos].CopyTo(dest);

            while (pos < src.Length)
            {
                while (pos < src.Length && src[pos] is '\t' or '\n' or '\r')
                    dest[pos++] = ' ';

                if (pos >= src.Length)
                    return;

                int next = src[pos..].IndexOfAny('\t', '\n', '\r');
                if (next < 0)
                {
                    src[pos..].CopyTo(dest[pos..]);
                    return;
                }

                src.Slice(pos, next).CopyTo(dest.Slice(pos));
                pos += next;
            }
        });
    }

    /// <summary>
    /// Collapses XML 1.0 whitespace per XML 1.0 §3.3.3, XSD <c>whiteSpace="collapse"</c>, and XPath <c>normalize-space()</c>:
    /// replaces <c>#x9</c>/<c>#xA</c>/<c>#xD</c> with <c>#x20</c>, strips leading and trailing whitespace, and collapses
    /// internal runs to a single <c>#x20</c>. Returns <paramref name="value"/> unchanged when already normalized.
    /// </summary>
    public static string Collapse(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length == 0)
            return string.Empty;

        ReadOnlySpan<char> trimmed = Trim(value.AsSpan());
        if (trimmed.IsEmpty)
            return string.Empty;

        if (trimmed.IndexOfAny('\t', '\n', '\r') < 0 && trimmed.IndexOf("  ") < 0)
            return trimmed.Length == value.Length ? value : trimmed.ToString();

        return CollapseTrimmed(trimmed);
    }

    /// <summary>
    /// Copies <paramref name="source"/> into <paramref name="destination"/>, removing XML 1.0 whitespace characters
    /// (<c>#x20</c>, <c>#x9</c>, <c>#xA</c>, <c>#xD</c>). Overlapping buffers are supported only when
    /// <paramref name="destination"/> starts at or before <paramref name="source"/>.
    /// </summary>
    /// <returns>The number of non-whitespace characters written to <paramref name="destination"/>.</returns>
    public static int Remove(ReadOnlySpan<char> source, Span<char> destination)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(destination.Length, source.Length, nameof(destination));
        if (source.Overlaps(destination, out int elementOffset) && elementOffset > 0)
            throw new ArgumentException("Destination cannot overlap source at a higher offset.", nameof(destination));

        int written = 0;
        while (!source.IsEmpty)
        {
            int ws = source.IndexOfAny(Utf8XmlPrimitives.XmlWhitespaceChars);
            if (ws < 0)
            {
                source.CopyTo(destination[written..]);
                return written + source.Length;
            }

            if (ws > 0)
            {
                source[..ws].CopyTo(destination[written..]);
                written += ws;
            }

            int skip = ws + 1;
            while (skip < source.Length && IsXmlWhitespace(source[skip]))
                skip++;

            source = source[skip..];
        }

        return written;
    }

    /// <summary>
    /// Copies <paramref name="source"/> into <paramref name="destination"/>, removing XML 1.0 whitespace bytes
    /// (<c>0x20</c>, <c>0x09</c>, <c>0x0A</c>, <c>0x0D</c>) in a single SIMD pass.
    /// </summary>
    /// <returns>The number of non-whitespace bytes written to <paramref name="destination"/>.</returns>
    public static int Remove(ReadOnlySpan<byte> source, Span<byte> destination) =>
        XmlEncoding.RemoveXmlWhitespace(source, destination);

    private static string CollapseTrimmed(ReadOnlySpan<char> trimmed)
    {
        char[]? rented = null;
        try
        {
            Span<char> buf = trimmed.Length <= 256
                ? stackalloc char[256]
                : (rented = ArrayPool<char>.Shared.Rent(trimmed.Length));

            int written = 0;
            bool lastWasSpace = false;
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                if (IsXmlWhitespace(c))
                {
                    if (!lastWasSpace)
                    {
                        buf[written++] = ' ';
                        lastWasSpace = true;
                    }
                }
                else
                {
                    buf[written++] = c;
                    lastWasSpace = false;
                }
            }

            return new string(buf[..written]);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<char>.Shared.Return(rented, clearArray: true);
        }
    }
}
