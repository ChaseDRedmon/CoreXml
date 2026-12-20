using System.Runtime.CompilerServices;

namespace PubMedBench;

internal static class PrologSlicer
{
    /// <summary>
    /// Strict, fail-closed, zero-allocation prolog helper for external-only DOCTYPE documents
    /// (such as PubMed XML files starting with <c>&lt;!DOCTYPE PubmedArticleSet SYSTEM "..."&gt;</c>).
    /// If the prolog contains <c>&lt;!DOCTYPE</c>, verifies there is no internal subset (<c>[</c>)
    /// before the closing <c>&gt;</c> and returns a slice starting at the root element <c>&lt;</c>.
    /// If no <c>&lt;!DOCTYPE</c> is present, returns <paramref name="utf8"/> completely untouched.
    /// </summary>
    public static ReadOnlySpan<byte> SlicePastExternalDoctypeProlog(
        ReadOnlySpan<byte> utf8,
        out bool doctypePrologSkipped)
    {
        int pos = 0;

        // Skip optional UTF-8 BOM.
        if (utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF)
        {
            pos = 3;
        }

        // Skip optional XML declaration: <?xml ... ?>
        if (pos + 5 <= utf8.Length &&
            utf8[pos] == (byte)'<' &&
            utf8[pos + 1] == (byte)'?' &&
            utf8[pos + 2] == (byte)'x' &&
            utf8[pos + 3] == (byte)'m' &&
            utf8[pos + 4] == (byte)'l' &&
            (pos + 5 == utf8.Length || IsXmlSpace(utf8[pos + 5]) || utf8[pos + 5] == (byte)'?'))
        {
            int endDecl = utf8[(pos + 5)..].IndexOf("?>"u8);
            if (endDecl < 0)
            {
                doctypePrologSkipped = false;
                return utf8;
            }

            pos += 5 + endDecl + 2;
        }

        // Skip Misc* before DOCTYPE or root element.
        if (!TrySkipMisc(utf8, ref pos))
        {
            doctypePrologSkipped = false;
            return utf8;
        }

        // Check for <!DOCTYPE followed by XML whitespace.
        if (pos + 10 > utf8.Length ||
            !utf8[pos..].StartsWith("<!DOCTYPE"u8) ||
            !IsXmlSpace(utf8[pos + 9]))
        {
            doctypePrologSkipped = false;
            return utf8;
        }

        // Scan external-only DOCTYPE strictly; fail closed on any internal subset '[' or malformed syntax.
        pos += 10;
        bool closed = false;
        while (pos < utf8.Length)
        {
            byte b = utf8[pos++];
            if (b == (byte)'>')
            {
                closed = true;
                break;
            }

            if (b == (byte)'[')
            {
                throw new InvalidDataException("Internal DTD subset ('[') is prohibited in DOCTYPE prolog.");
            }

            if (b == (byte)'<')
            {
                throw new InvalidDataException("Unexpected '<' inside DOCTYPE declaration.");
            }

            if (b == (byte)'"' || b == (byte)'\'')
            {
                int closeQuote = utf8[pos..].IndexOf(b);
                if (closeQuote < 0)
                {
                    throw new InvalidDataException("Unterminated quoted literal inside DOCTYPE declaration.");
                }

                pos += closeQuote + 1;
            }
        }

        if (!closed)
        {
            throw new InvalidDataException("Unterminated DOCTYPE declaration in XML prolog.");
        }

        // Skip trailing Misc* (whitespace, comments, PIs) until the root element '<'.
        if (!TrySkipMisc(utf8, ref pos))
        {
            throw new InvalidDataException("Malformed XML prolog after DOCTYPE declaration.");
        }

        if (pos >= utf8.Length || utf8[pos] != (byte)'<')
        {
            throw new InvalidDataException("Expected root element start tag after DOCTYPE declaration.");
        }

        if (pos + 1 >= utf8.Length || utf8[pos + 1] == (byte)'!' || utf8[pos + 1] == (byte)'?')
        {
            throw new InvalidDataException("Unexpected markup after DOCTYPE declaration before root element.");
        }

        doctypePrologSkipped = true;
        return utf8[pos..];
    }

    private static bool TrySkipMisc(ReadOnlySpan<byte> utf8, ref int pos)
    {
        while (pos < utf8.Length)
        {
            while (pos < utf8.Length && IsXmlSpace(utf8[pos]))
            {
                pos++;
            }

            if (pos + 1 >= utf8.Length || utf8[pos] != (byte)'<')
            {
                return true;
            }

            byte next = utf8[pos + 1];
            if (next == (byte)'?')
            {
                int endPi = utf8[(pos + 2)..].IndexOf("?>"u8);
                if (endPi < 0)
                {
                    return false;
                }

                pos += 2 + endPi + 2;
                continue;
            }

            if (next == (byte)'!' &&
                pos + 3 < utf8.Length &&
                utf8[pos + 2] == (byte)'-' &&
                utf8[pos + 3] == (byte)'-')
            {
                int endComment = utf8[(pos + 4)..].IndexOf("-->"u8);
                if (endComment < 0)
                {
                    return false;
                }

                pos += 4 + endComment + 3;
                continue;
            }

            return true;
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsXmlSpace(byte b) =>
        b == (byte)' ' || b == (byte)'\n' || b == (byte)'\r' || b == (byte)'\t';
}
