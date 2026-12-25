using System.Buffers;
using System.Globalization;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Catalogs;

internal static class XmlCatalogIdentifier
{
    private const string UrnPublicIdPrefix = "urn:publicid:";

    internal static bool IsPublicIdWhitespace(char c) =>
        c is ' ' or '\t' or '\r' or '\n';

    internal static bool NeedsPublicIdNormalization(ReadOnlySpan<char> value)
    {
        if (value.IsEmpty)
            return false;

        if (IsPublicIdWhitespace(value[0]) || IsPublicIdWhitespace(value[^1]))
            return true;

        bool prevSpace = false;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c is '\t' or '\r' or '\n')
                return true;

            if (c == ' ')
            {
                if (prevSpace)
                    return true;
                prevSpace = true;
            }
            else
            {
                prevSpace = false;
            }
        }

        return false;
    }

    internal static bool TryNormalizePublicId(ReadOnlySpan<char> value, Span<char> destination, out int written)
    {
        int start = 0;
        while (start < value.Length && IsPublicIdWhitespace(value[start]))
            start++;

        int end = value.Length;
        while (end > start && IsPublicIdWhitespace(value[end - 1]))
            end--;

        int pos = 0;
        bool inSpace = false;
        for (int i = start; i < end; i++)
        {
            char c = value[i];
            if (IsPublicIdWhitespace(c))
            {
                if (!inSpace)
                {
                    if (pos >= destination.Length)
                    {
                        written = 0;
                        return false;
                    }

                    destination[pos++] = ' ';
                    inSpace = true;
                }
            }
            else
            {
                if (pos >= destination.Length)
                {
                    written = 0;
                    return false;
                }

                destination[pos++] = c;
                inSpace = false;
            }
        }

        written = pos;
        return true;
    }

    internal static string NormalizePublicId(string value)
    {
        ReadOnlySpan<char> span = value.AsSpan();
        if (!NeedsPublicIdNormalization(span))
            return value;

        if (span.Length <= 256)
        {
            StackBuffer256<char> bufStorage = default;
            Span<char> buf = bufStorage.AsSpan();
            if (TryNormalizePublicId(span, buf, out int written))
                return new string(buf[..written]);
        }

        char[] rented = ArrayPool<char>.Shared.Rent(span.Length);
        try
        {
            _ = TryNormalizePublicId(span, rented, out int len);
            return new string(rented, 0, len);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(rented, clearArray: true);
        }
    }

    internal static bool IsUrnPublicId(ReadOnlySpan<char> value) =>
        value.StartsWith(UrnPublicIdPrefix.AsSpan(), StringComparison.OrdinalIgnoreCase);

    internal static bool TryUnwrapUrnPublicId(ReadOnlySpan<char> urn, Span<char> destination, out int written)
    {
        written = 0;
        if (!IsUrnPublicId(urn))
            return false;

        ReadOnlySpan<char> body = urn[UrnPublicIdPrefix.Length..];
        int maxRaw = Math.Max(body.Length * 2, 16);
        char[]? rented = null;
        StackBuffer256<char> rawStorage = default;
        Span<char> raw = maxRaw <= 256 ? rawStorage.AsSpan() : (rented = ArrayPool<char>.Shared.Rent(maxRaw));
        try
        {
            int rawLen = 0;
            StackBuffer16<byte> utf8Storage = default;
            Span<byte> utf8 = utf8Storage.AsSpan();
            for (int i = 0; i < body.Length; i++)
            {
                char c = body[i];
                if (c == '+')
                {
                    raw[rawLen++] = ' ';
                }
                else if (c == ':')
                {
                    raw[rawLen++] = '/';
                    raw[rawLen++] = '/';
                }
                else if (c == ';')
                {
                    raw[rawLen++] = ':';
                    raw[rawLen++] = ':';
                }
                else if (c == '%' && i + 2 < body.Length &&
                         TryParseHexByte(body[i + 1], body[i + 2], out byte firstByte))
                {
                    i += 2;
                    if (firstByte < 0x80)
                    {
                        raw[rawLen++] = (char)firstByte;
                    }
                    else
                    {
                        // Collect consecutive percent-encoded UTF-8 bytes and decode cleanly.
                        int utf8Len = 0;
                        utf8[utf8Len++] = firstByte;
                        while (utf8Len < utf8.Length && i + 3 < body.Length && body[i + 1] == '%' &&
                               TryParseHexByte(body[i + 2], body[i + 3], out byte nextByte) && nextByte >= 0x80)
                        {
                            utf8[utf8Len++] = nextByte;
                            i += 3;
                        }

                        int chars = Encoding.UTF8.GetChars(utf8[..utf8Len], raw[rawLen..]);
                        rawLen += chars;
                    }
                }
                else
                {
                    raw[rawLen++] = c;
                }
            }

            return TryNormalizePublicId(raw[..rawLen], destination, out written);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<char>.Shared.Return(rented, clearArray: true);
        }
    }

    internal static string UnwrapUrnPublicId(string urn)
    {
        if (!IsUrnPublicId(urn.AsSpan()))
            return urn;

        int cap = Math.Max(urn.Length * 2, 16);
        if (cap <= 256)
        {
            StackBuffer256<char> stackBufStorage = default;
            Span<char> stackBuf = stackBufStorage.AsSpan();
            if (TryUnwrapUrnPublicId(urn.AsSpan(), stackBuf, out int written))
                return new string(stackBuf[..written]);
        }

        char[] buf = ArrayPool<char>.Shared.Rent(cap);
        try
        {
            _ = TryUnwrapUrnPublicId(urn.AsSpan(), buf, out int len);
            return new string(buf, 0, len);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buf, clearArray: true);
        }
    }

    internal static bool TryParseHexByte(char hi, char lo, out byte value)
    {
        int h = FromHexDigit(hi);
        int l = FromHexDigit(lo);
        if ((h | l) < 0)
        {
            value = 0;
            return false;
        }

        value = (byte)((h << 4) | l);
        return true;
    }

    private static int FromHexDigit(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'A' and <= 'F' => c - 'A' + 10,
        >= 'a' and <= 'f' => c - 'a' + 10,
        _ => -1,
    };

    internal static bool TryGetUriScheme(ReadOnlySpan<char> value, out ReadOnlySpan<char> scheme)
    {
        scheme = default;
        if (value.Length < 2 || !IsAsciiLetter(value[0]))
            return false;

        int i = 1;
        while (i < value.Length)
        {
            char c = value[i];
            if (c == ':')
            {
                // Single-letter Windows drive prefix (e.g. C:\ or C:/) is not a URI scheme.
                if (i == 1 && i + 1 < value.Length && value[i + 1] is '\\' or '/')
                    return false;

                scheme = value[..i];
                return true;
            }

            if (!(IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.'))
                return false;

            i++;
        }

        return false;
    }

    private static bool IsAsciiLetter(char c) =>
        (uint)((c | 0x20) - 'a') <= ('z' - 'a');

    private static bool IsAsciiLetterOrDigit(char c) =>
        IsAsciiLetter(c) || (uint)(c - '0') <= 9;

    internal static string ResolveBaseUri(string? baseUri, string reference)
    {
        if (string.IsNullOrEmpty(reference))
            return baseUri ?? string.Empty;

        if (string.IsNullOrEmpty(baseUri))
            return reference;

        ReadOnlySpan<char> refSpan = reference.AsSpan();

        // Explicit URI scheme, UNC path, or rooted path stands alone.
        if (TryGetUriScheme(refSpan, out _) ||
            refSpan.StartsWith("\\\\".AsSpan(), StringComparison.Ordinal) ||
            refSpan.StartsWith("//".AsSpan(), StringComparison.Ordinal) ||
            refSpan[0] is '/' or '\\' ||
            (refSpan.Length >= 3 && IsAsciiLetter(refSpan[0]) && refSpan[1] == ':' && refSpan[2] is '\\' or '/'))
        {
            return reference;
        }

        // Handle file:// or scheme://authority/... base URIs with RFC 3986 path merging.
        int schemeEnd = baseUri.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd > 0)
        {
            int pathStart = baseUri.AsSpan(schemeEnd + 3).IndexOf('/');
            pathStart = pathStart >= 0 ? schemeEnd + 3 + pathStart : -1;
            string authorityPrefix = pathStart >= 0 ? baseUri[..pathStart] : baseUri;
            string basePath = pathStart >= 0 ? baseUri[pathStart..] : "/";
            int lastSlash = basePath.AsSpan().LastIndexOf('/');
            string dir = lastSlash >= 0 ? basePath[..(lastSlash + 1)] : "/";
            string merged = RemoveDotSegmentsCombined(dir.AsSpan(), refSpan, normalizeBackslashes: false);
            if (merged.Length == 0 || merged[0] != '/')
                merged = string.Concat("/", merged);
            return string.Concat(authorityPrefix, merged);
        }

        // Plain relative or directory-like base path.
        int lastSep = baseUri.AsSpan().LastIndexOfAny('/', '\\');
        ReadOnlySpan<char> baseDir = lastSep >= 0 ? baseUri.AsSpan(0, lastSep + 1) : [];
        return RemoveDotSegmentsCombined(baseDir, refSpan, normalizeBackslashes: true);
    }

    internal static string GetDirectoryBaseUri(string uri)
    {
        if (string.IsNullOrEmpty(uri))
            return string.Empty;

        ReadOnlySpan<char> span = uri.AsSpan();
        int lastSlash = span.LastIndexOfAny('/', '\\');
        if (lastSlash < 0)
            return string.Empty;

        ReadOnlySpan<char> dir = span[..(lastSlash + 1)];
        if (!dir.Contains('\\'))
            return uri[..(lastSlash + 1)];

        char[]? rented = null;
        StackBuffer256<char> bufStorage = default;
        Span<char> buf = dir.Length <= 256 ? bufStorage.AsSpan() : (rented = ArrayPool<char>.Shared.Rent(dir.Length));
        try
        {
            for (int i = 0; i < dir.Length; i++)
                buf[i] = dir[i] == '\\' ? '/' : dir[i];
            return new string(buf[..dir.Length]);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<char>.Shared.Return(rented, clearArray: true);
        }
    }

    internal static string RemoveDotSegments(string path) =>
        RemoveDotSegmentsSpan(path.AsSpan());

    private static string RemoveDotSegmentsCombined(ReadOnlySpan<char> first, ReadOnlySpan<char> second, bool normalizeBackslashes)
    {
        int totalLen = first.Length + second.Length;
        char[]? rented = null;
        StackBuffer256<char> combinedStorage = default;
        Span<char> combined = totalLen <= 256 ? combinedStorage.AsSpan() : (rented = ArrayPool<char>.Shared.Rent(totalLen));
        try
        {
            first.CopyTo(combined);
            second.CopyTo(combined[first.Length..]);
            if (normalizeBackslashes)
            {
                for (int i = 0; i < totalLen; i++)
                {
                    if (combined[i] == '\\')
                        combined[i] = '/';
                }
            }

            return RemoveDotSegmentsSpan(combined[..totalLen]);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<char>.Shared.Return(rented, clearArray: true);
        }
    }

    private static string RemoveDotSegmentsSpan(ReadOnlySpan<char> path)
    {
        bool rooted = path.Length > 0 && path[0] == '/';
        bool trailingSlash = path.Length > 1 && path[^1] == '/';

        const int StackCap = 64;
        StackBuffer64<int> stackStartsStorage = default;
        StackBuffer64<int> stackLengthsStorage = default;
        Span<int> stackStarts = stackStartsStorage.AsSpan(StackCap);
        Span<int> stackLengths = stackLengthsStorage.AsSpan(StackCap);
        int[]? rentedStarts = null;
        int[]? rentedLengths = null;
        Span<int> starts = stackStarts;
        Span<int> lengths = stackLengths;
        int count = 0;
        int totalChars = 0;

        try
        {
            int pos = 0;
            while (pos < path.Length)
            {
                int sepOffset = path[pos..].IndexOf('/');
                ReadOnlySpan<char> part;
                int segStart = pos;
                if (sepOffset < 0)
                {
                    part = path[pos..];
                    pos = path.Length;
                }
                else
                {
                    part = path.Slice(pos, sepOffset);
                    pos += sepOffset + 1;
                }

                if (part.IsEmpty || (part.Length == 1 && part[0] == '.'))
                    continue;

                if (part.Length == 2 && part[0] == '.' && part[1] == '.')
                {
                    if (count > 0 && !path.Slice(starts[count - 1], lengths[count - 1]).SequenceEqual("..".AsSpan()))
                    {
                        count--;
                        totalChars -= lengths[count];
                    }
                    else if (!rooted)
                    {
                        if (count == starts.Length)
                            GrowSegments(ref starts, ref lengths, ref rentedStarts, ref rentedLengths, count);

                        starts[count] = segStart;
                        lengths[count] = 2;
                        count++;
                        totalChars += 2;
                    }
                }
                else
                {
                    if (count == starts.Length)
                        GrowSegments(ref starts, ref lengths, ref rentedStarts, ref rentedLengths, count);

                    starts[count] = segStart;
                    lengths[count] = part.Length;
                    count++;
                    totalChars += part.Length;
                }
            }

            if (count == 0)
                return rooted ? "/" : string.Empty;

            int resultLen = totalChars + (count - 1) + (rooted ? 1 : 0) + (trailingSlash ? 1 : 0);
            char[]? rentedChars = null;
            StackBuffer256<char> dstStorage = default;
            Span<char> dst = resultLen <= 256 ? dstStorage.AsSpan() : (rentedChars = ArrayPool<char>.Shared.Rent(resultLen));
            try
            {
                int dstPos = 0;
                if (rooted)
                    dst[dstPos++] = '/';
                for (int i = 0; i < count; i++)
                {
                    if (i > 0)
                        dst[dstPos++] = '/';
                    int segLen = lengths[i];
                    path.Slice(starts[i], segLen).CopyTo(dst.Slice(dstPos, segLen));
                    dstPos += segLen;
                }

                if (trailingSlash)
                    dst[dstPos++] = '/';

                return new string(dst[..dstPos]);
            }
            finally
            {
                if (rentedChars is not null)
                    ArrayPool<char>.Shared.Return(rentedChars, clearArray: true);
            }
        }
        finally
        {
            if (rentedStarts is not null)
                ArrayPool<int>.Shared.Return(rentedStarts, clearArray: true);
            if (rentedLengths is not null)
                ArrayPool<int>.Shared.Return(rentedLengths, clearArray: true);
        }
    }

    private static void GrowSegments(
        ref Span<int> starts,
        ref Span<int> lengths,
        ref int[]? rentedStarts,
        ref int[]? rentedLengths,
        int count)
    {
        int newCap = checked(starts.Length * 2);
        int[] newStarts = ArrayPool<int>.Shared.Rent(newCap);
        int[]? newLengths = null;
        bool committed = false;
        try
        {
            newLengths = ArrayPool<int>.Shared.Rent(newCap);
            starts[..count].CopyTo(newStarts);
            lengths[..count].CopyTo(newLengths);

            int[]? oldStarts = rentedStarts;
            int[]? oldLengths = rentedLengths;
            rentedStarts = newStarts;
            rentedLengths = newLengths;
            starts = newStarts;
            lengths = newLengths;
            committed = true;

            if (oldStarts is not null)
                ArrayPool<int>.Shared.Return(oldStarts, clearArray: true);
            if (oldLengths is not null)
                ArrayPool<int>.Shared.Return(oldLengths, clearArray: true);
        }
        finally
        {
            if (!committed)
            {
                ArrayPool<int>.Shared.Return(newStarts, clearArray: true);
                if (newLengths is not null)
                    ArrayPool<int>.Shared.Return(newLengths, clearArray: true);
            }
        }
    }

    internal static string FormatInt(int value) => value.ToString(CultureInfo.InvariantCulture);

    internal static string FormatLong(long value) => value.ToString(CultureInfo.InvariantCulture);
}
