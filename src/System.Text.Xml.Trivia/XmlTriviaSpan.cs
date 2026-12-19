using System.Globalization;
using System.Runtime.InteropServices;

namespace System.Text.Xml.Trivia;

/// <summary>
/// Represents a contiguous UTF-8 byte range <c>[Start, End)</c> within an <see cref="XmlTriviaDocument"/>'s source buffer.
/// </summary>
[StructLayout(LayoutKind.Auto)]
public readonly record struct XmlTriviaSpan
{
    /// <summary>An empty span at byte offset 0.</summary>
    public static readonly XmlTriviaSpan Empty;

    /// <summary>
    /// Initializes a new instance of <see cref="XmlTriviaSpan"/> with the specified byte start offset and length.
    /// </summary>
    /// <param name="start">The zero-based starting UTF-8 byte offset. Must be non-negative.</param>
    /// <param name="length">The length in UTF-8 bytes. Must be non-negative.</param>
    public XmlTriviaSpan(int start, int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (start > int.MaxValue - length)
        {
            throw new ArgumentOutOfRangeException(nameof(length), length, "Span end offset overflows Int32.");
        }

        Start = start;
        Length = length;
    }

    /// <summary>Gets the zero-based starting UTF-8 byte offset.</summary>
    public int Start { get; }

    /// <summary>Gets the length in UTF-8 bytes.</summary>
    public int Length { get; }

    /// <summary>Gets the exclusive ending UTF-8 byte offset (<c>Start + Length</c>).</summary>
    public int End => Start + Length;

    /// <summary>Gets a value indicating whether <see cref="Length"/> is zero.</summary>
    public bool IsEmpty => Length == 0;

    /// <summary>Slices <paramref name="source"/> to the byte range represented by this span.</summary>
    public ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> source) => source.Slice(Start, Length);

    /// <summary>Slices <paramref name="source"/> to the byte range represented by this span.</summary>
    public ReadOnlyMemory<byte> Slice(ReadOnlyMemory<byte> source) => source.Slice(Start, Length);

    /// <summary>Decodes the UTF-8 byte slice of <paramref name="source"/> represented by this span into a string.</summary>
    public string DecodeUtf8(ReadOnlySpan<byte> source) =>
        Length == 0 ? string.Empty : XmlTriviaTextCodec.DecodeStrictUtf8(source.Slice(Start, Length));

    /// <summary>Returns <see langword="true"/> if this span overlaps <paramref name="other"/> (strict non-empty byte intersection).</summary>
    public bool Overlaps(XmlTriviaSpan other) => Start < other.End && other.Start < End;

    /// <inheritdoc />
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"[{Start}..{End})");
}
