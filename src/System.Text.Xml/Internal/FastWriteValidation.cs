using System.Numerics;
using System.Runtime.InteropServices;

namespace System.Text.Xml.Internal;

/// <summary>
/// String-legality validation plumbing for source-generated fast-path writers (issue #385).
/// The generated escape helpers call <see cref="Validate"/> once per string member so their
/// per-character loops stay at the pre-validation shape; ordinary content is cleared by a
/// vectorized band scan - well-formed surrogate pairs included, via overlapping +-1 unit
/// windows - and anything the scan cannot prove legal is handed to the serializer's
/// reflection-side validator, so diagnostics (type, message and parameter) stay byte-identical.
/// </summary>
public static class FastWriteValidation
{
    /// <summary>
    /// Throws the serializer's XML-character diagnostics unless every unit of <paramref name="value"/>
    /// is a legal XML character. Mirrors <c>Utf8XmlWriter.ValidateCharacters</c> exactly: legal units
    /// are 0x9, 0xA, 0xD, 0x20–0xD7FF, 0xE000–0xFFFD and surrogate pairs encoding 0x10000–0x10FFFF.
    /// </summary>
    public static void Validate(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var span = value.AsSpan();
        int suspicious = FirstSuspicious(span);
        if (suspicious < 0) return;
        // A pair straddling the handoff to the oracle is legal only when both units are visible,
        // so a proven high surrogate immediately before a suspect low drags itself along.
        if (suspicious > 0 && IsHigh(span[suspicious - 1]) && IsLow(span[suspicious])) suspicious--;
        Utf8XmlWriter.ValidateCharacters(span[suspicious..]);
    }

    // ponytail: chunks that cannot build the +1 window fall through to the scalar oracle; a single
    // globally pair-aware SIMD pass would only matter for exotic shapes (issue #385 follow-up).
    private static int FirstSuspicious(ReadOnlySpan<char> span)
    {
        int width = Vector<ushort>.Count;
        if (span.Length < width) return TailSuspicious(span, 0);

        Span<ushort> a = stackalloc ushort[width];
        Span<ushort> b = stackalloc ushort[width];
        Span<ushort> c = stackalloc ushort[width];
        int offset = 0;
        while (span.Length - offset >= width)
        {
            MemoryMarshal.Cast<char, ushort>(span.Slice(offset, width)).CopyTo(a);
            var v = new Vector<ushort>(a);
            if (!Vector.EqualsAny<ushort>(Vector.GreaterThanOrEqual<ushort>(v, B(0xD800)), B(0xFFFF)))
            {
                // No unit reaches the surrogate zone: only the low bands and controls matter.
                var lowBand = RangeMask(v, 0x20, 0xD7FF) |
                    (Vector.Equals(v, B(9)) | Vector.Equals(v, B(10)) | Vector.Equals(v, B(13)));
                if (Vector.EqualsAny<ushort>(lowBand, Vector<ushort>.Zero)) return offset;
                offset += width;
                continue;
            }
            var high = RangeMask(v, 0xD800, 0xDBFF);
            var low = RangeMask(v, 0xDC00, 0xDFFF);
            if (!Vector.EqualsAny<ushort>(high | low, B(0xFFFF)))
            {
                // No surrogate lanes: band membership alone decides this chunk.
                if (Vector.EqualsAny<ushort>(BandMask(v), Vector<ushort>.Zero)) return offset;
                offset += width;
                continue;
            }
            // A non-surrogate lane outside the bands is unconditionally illegal.
            if (Vector.EqualsAny<ushort>(BandMask(v) | high | low, Vector<ushort>.Zero)) return offset;
            bool anyHigh = Vector.EqualsAny<ushort>(high, B(0xFFFF));
            bool anyLow = Vector.EqualsAny<ushort>(low, B(0xFFFF));
            if (anyHigh)
            {
                // Every high surrogate must be immediately followed by a low one in the string.
                if (offset + width + 1 > span.Length) return offset;
                MemoryMarshal.Cast<char, ushort>(span.Slice(offset + 1, width)).CopyTo(b);
                var lowNext = RangeMask(new Vector<ushort>(b), 0xDC00, 0xDFFF);
                if (Vector.EqualsAny<ushort>(high & ~lowNext, B(0xFFFF))) return offset;
            }
            if (anyLow)
            {
                // Every low surrogate must be immediately preceded by a high one.
                if (offset >= 1)
                {
                    MemoryMarshal.Cast<char, ushort>(span.Slice(offset - 1, width)).CopyTo(c);
                    var highPrev = RangeMask(new Vector<ushort>(c), 0xD800, 0xDBFF);
                    if (Vector.EqualsAny<ushort>(low & ~highPrev, B(0xFFFF))) return offset;
                }
                else
                {
                    for (int i = 0; i < width; i++)
                        if (IsLow((char)a[i]) && !(i > 0 && IsHigh((char)a[i - 1]))) return offset;
                }
            }
            offset += width;
        }
        return TailSuspicious(span, offset);
    }

    // Conservative tail: the first non-band unit (surrogates included) goes to the oracle, which
    // revalidates the suffix exactly; everything before it was proven by the vector bands.
    private static int TailSuspicious(ReadOnlySpan<char> span, int from)
    {
        for (int i = from; i < span.Length; i++)
            if (!InBand(span[i])) return i;
        return -1;
    }

    private static Vector<ushort> BandMask(Vector<ushort> v) =>
        RangeMask(v, 0x20, 0xD7FF) | RangeMask(v, 0xE000, 0xFFFD) |
        (Vector.Equals(v, B(9)) | Vector.Equals(v, B(10)) | Vector.Equals(v, B(13)));

    private static Vector<ushort> RangeMask(Vector<ushort> v, ushort lo, ushort hi) =>
        Vector.GreaterThanOrEqual<ushort>(v, B(lo)) & Vector.LessThanOrEqual<ushort>(v, B(hi));

    private static Vector<ushort> B(ushort value) => Vector<ushort>.One * value;

    private static bool InBand(char c) =>
        c is '\t' or '\n' or '\r' or (>= '\u0020' and <= '\uD7FF') or (>= '\uE000' and <= '\uFFFD');

    private static bool IsHigh(char c) => c >= '\uD800' && c <= '\uDBFF';
    private static bool IsLow(char c) => c >= '\uDC00' && c <= '\uDFFF';
}