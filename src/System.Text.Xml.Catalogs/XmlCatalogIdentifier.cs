using System.Globalization;
using System.Text;

namespace System.Text.Xml.Catalogs;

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
            Span<char> buf = stackalloc char[256];
            if (TryNormalizePublicId(span, buf, out int written))
                return new string(buf[..written]);
        }

        char[] rented = new char[span.Length];
        _ = TryNormalizePublicId(span, rented, out int len);
        return new string(rented, 0, len);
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
        Span<char> raw = maxRaw <= 256 ? stackalloc char[256] : (rented = new char[maxRaw]);

        int rawLen = 0;
        Span<byte> utf8 = stackalloc byte[16];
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

    internal static string UnwrapUrnPublicId(string urn)
    {
        if (!IsUrnPublicId(urn.AsSpan()))
            return urn;

        int cap = Math.Max(urn.Length * 2, 16);
        if (cap <= 256)
        {
            Span<char> stackBuf = stackalloc char[256];
            if (TryUnwrapUrnPublicId(urn.AsSpan(), stackBuf, out int written))
                return new string(stackBuf[..written]);
        }

        char[] buf = new char[cap];
        _ = TryUnwrapUrnPublicId(urn.AsSpan(), buf, out int len);
        return new string(buf, 0, len);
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
            string merged = RemoveDotSegments(string.Concat(dir, reference));
            if (merged.Length == 0 || merged[0] != '/')
                merged = string.Concat("/", merged);
            return string.Concat(authorityPrefix, merged);
        }

        // Plain relative or directory-like base path.
        string normalizedBase = baseUri.Replace('\\', '/');
        string normalizedRef = reference.Replace('\\', '/');
        int lastSep = normalizedBase.AsSpan().LastIndexOf('/');
        string baseDir = lastSep >= 0 ? normalizedBase[..(lastSep + 1)] : string.Empty;
        return RemoveDotSegments(string.Concat(baseDir, normalizedRef));
    }

    internal static string GetDirectoryBaseUri(string uri)
    {
        if (string.IsNullOrEmpty(uri))
            return string.Empty;

        string normalized = uri.Replace('\\', '/');
        int lastSlash = normalized.AsSpan().LastIndexOf('/');
        return lastSlash >= 0 ? normalized[..(lastSlash + 1)] : string.Empty;
    }

    internal static string RemoveDotSegments(string path)
    {
        bool rooted = path.Length > 0 && path[0] == '/';
        bool trailingSlash = path.Length > 1 && path[^1] == '/';
        string[] rawParts = path.Split('/');
        List<string> stack = new(rawParts.Length);

        for (int i = 0; i < rawParts.Length; i++)
        {
            string part = rawParts[i];
            if (part.Length == 0 || string.Equals(part, ".", StringComparison.Ordinal))
                continue;

            if (string.Equals(part, "..", StringComparison.Ordinal))
            {
                if (stack.Count > 0 && !string.Equals(stack[^1], "..", StringComparison.Ordinal))
                {
                    stack.RemoveAt(stack.Count - 1);
                }
                else if (!rooted)
                {
                    stack.Add("..");
                }
            }
            else
            {
                stack.Add(part);
            }
        }

        if (stack.Count == 0)
            return rooted ? "/" : string.Empty;

        var sb = new StringBuilder(path.Length);
        if (rooted)
            sb.Append('/');
        for (int i = 0; i < stack.Count; i++)
        {
            if (i > 0)
                sb.Append('/');
            sb.Append(stack[i]);
        }

        if (trailingSlash)
            sb.Append('/');

        return sb.ToString();
    }

    internal static string FormatInt(int value) => value.ToString(CultureInfo.InvariantCulture);

    internal static string FormatLong(long value) => value.ToString(CultureInfo.InvariantCulture);
}
