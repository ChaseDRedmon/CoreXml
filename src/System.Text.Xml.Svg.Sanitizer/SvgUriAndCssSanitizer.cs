using System.Collections.Frozen;

namespace System.Text.Xml.Svg.Sanitizer;

internal static class SvgUriAndCssSanitizer
{
    public static bool TrySanitizeUri(
        string rawValue,
        string elementLocalName,
        bool allowDataImageRasterUris,
        bool allowExternalLinks,
        out string sanitizedValue,
        out string? fragmentId,
        out string rejectReason)
    {
        sanitizedValue = string.Empty;
        fragmentId = null;

        if (rawValue.Length == 0)
        {
            rejectReason = "Empty URI is not allowed.";
            return false;
        }

        // Trim leading and trailing ASCII whitespace and control characters.
        int start = 0;
        int end = rawValue.Length;
        while (start < end && IsAsciiWhitespaceOrControl(rawValue[start]))
            start++;
        while (end > start && IsAsciiWhitespaceOrControl(rawValue[end - 1]))
            end--;

        if (start >= end)
        {
            rejectReason = "Blank URI is not allowed.";
            return false;
        }

        ReadOnlySpan<char> trimmed = rawValue.AsSpan(start, end - start);

        // Reject backslashes anywhere (defeats \\host, /\host, http\://, etc.).
        if (trimmed.Contains('\\'))
        {
            rejectReason = "URI contains forbidden backslash characters.";
            return false;
        }

        // Fast path: local fragment reference (#id).
        if (trimmed[0] == '#')
        {
            if (IsSafeFragmentId(trimmed[1..]))
            {
                string value = trimmed.ToString();
                sanitizedValue = value;
                fragmentId = value[1..];
                rejectReason = string.Empty;
                return true;
            }

            rejectReason = "Invalid or unsafe fragment URI reference.";
            return false;
        }

        // Inspect scheme prefix with ALL ASCII whitespace and control characters removed
        // so obfuscations like "java\nscript:", "j\tava\rscript:", or "\x01data:" are caught.
        Span<char> schemeBuf = stackalloc char[32];
        int schemeLen = 0;
        bool foundColon = false;
        bool foundProtocolRelative = false;

        for (int i = 0; i < trimmed.Length; i++)
        {
            char ch = trimmed[i];
            if (IsAsciiWhitespaceOrControl(ch))
                continue;

            if (ch == ':')
            {
                foundColon = true;
                break;
            }

            if (ch == '/')
            {
                if (schemeLen == 0)
                {
                    // Check for protocol-relative "//".
                    int j = i + 1;
                    while (j < trimmed.Length && IsAsciiWhitespaceOrControl(trimmed[j]))
                        j++;
                    if (j < trimmed.Length && trimmed[j] == '/')
                        foundProtocolRelative = true;
                }
                break;
            }

            if (ch is '?' or '#')
                break;

            if (schemeLen < schemeBuf.Length)
                schemeBuf[schemeLen++] = char.ToLowerInvariant(ch);
            else
                break;
        }

        if (foundProtocolRelative)
        {
            rejectReason = "Protocol-relative URIs are blocked.";
            return false;
        }

        if (!foundColon)
        {
            rejectReason = "Relative non-fragment URIs are blocked.";
            return false;
        }

        ReadOnlySpan<char> scheme = schemeBuf[..schemeLen];

        if (scheme is "data")
        {
            if (!allowDataImageRasterUris ||
                (!string.Equals(elementLocalName, "image", StringComparison.Ordinal) &&
                 !string.Equals(elementLocalName, "feImage", StringComparison.Ordinal)))
            {
                rejectReason = "data: URIs are blocked.";
                return false;
            }

            if (HasAnyAsciiControl(trimmed))
            {
                rejectReason = "data: URI contains control characters.";
                return false;
            }

            if (IsSafeRasterDataUri(trimmed))
            {
                sanitizedValue = trimmed.ToString();
                rejectReason = string.Empty;
                return true;
            }

            rejectReason = "Only safe base64 raster data:image/* URIs are allowed.";
            return false;
        }

        if (scheme is "http" or "https")
        {
            if (!allowExternalLinks || !string.Equals(elementLocalName, "a", StringComparison.Ordinal))
            {
                rejectReason = "External http/https URIs are blocked.";
                return false;
            }

            if (HasAnyAsciiControl(trimmed) || ContainsAsciiWhitespace(trimmed))
            {
                rejectReason = "External URI contains whitespace or control characters.";
                return false;
            }

            string candidate = trimmed.ToString();
            if ((candidate.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                 candidate.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) &&
                Uri.TryCreate(candidate, UriKind.Absolute, out Uri? parsed) &&
                (string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) &&
                !string.IsNullOrEmpty(parsed.Host))
            {
                sanitizedValue = candidate;
                rejectReason = string.Empty;
                return true;
            }

            rejectReason = "External URI is malformed.";
            return false;
        }

        rejectReason = $"URI scheme '{scheme.ToString()}:' is blocked.";
        return false;
    }

    public static bool IsSafeFragmentReference(ReadOnlySpan<char> value)
    {
        value = TrimAsciiWhitespace(value);
        return value.Length > 1 && value[0] == '#' && IsSafeFragmentId(value[1..]);
    }

    public static bool IsSafeFragmentId(ReadOnlySpan<char> id)
    {
        if (id.IsEmpty)
            return false;

        for (int i = 0; i < id.Length; i++)
        {
            char ch = id[i];
            if (ch <= 0x20 || ch == 0x7F)
                return false;
            if (ch is '\\' or ':' or '/' or '?' or '#' or '"' or '\'' or '<' or '>' or '(' or ')' or ';' or '{' or '}')
                return false;
        }

        return true;
    }

    public static bool IsSafeRasterDataUri(ReadOnlySpan<char> uri)
    {
        // Strictly require "data:<safe-raster-mime>;base64,<base64-payload>".
        if (!uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return false;

        ReadOnlySpan<char> rest = uri[5..];
        int commaIdx = rest.IndexOf(',');
        if (commaIdx <= 0)
            return false;

        ReadOnlySpan<char> header = rest[..commaIdx];
        ReadOnlySpan<char> payload = rest[(commaIdx + 1)..];

        if (!header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
            return false;

        ReadOnlySpan<char> mime = header[..^7];
        if (mime.Contains(';'))
            return false;

        if (!SvgDefaultAllowlists.SafeRasterDataMimeTypes.Contains(mime.ToString()))
            return false;

        if (payload.IsEmpty)
            return false;

        int nonWsChars = 0;
        for (int i = 0; i < payload.Length; i++)
        {
            char ch = payload[i];
            if (ch is ' ' or '\t' or '\r' or '\n')
                continue;
            if ((ch >= 'A' && ch <= 'Z') ||
                (ch >= 'a' && ch <= 'z') ||
                (ch >= '0' && ch <= '9') ||
                ch is '+' or '/' or '=')
            {
                nonWsChars++;
                continue;
            }
            return false;
        }

        return nonWsChars > 0;
    }

    public static bool TryValidateUrlBearingAttributeValue(string value, out string rejectReason)
    {
        if (value.Contains('\\', StringComparison.Ordinal))
        {
            rejectReason = "Attribute value contains forbidden backslash escape.";
            return false;
        }

        if (HasForbiddenControlChar(value))
        {
            rejectReason = "Attribute value contains forbidden control characters.";
            return false;
        }

        return TryValidateCssValue(value, out rejectReason);
    }

    public static string SanitizeCssDeclarations(
        string css,
        FrozenSet<string> allowedProperties,
        Action<SvgSanitizationFindingKind, string, string> recordFinding,
        ref int strippedCssCount)
    {
        if (string.IsNullOrEmpty(css))
            return string.Empty;

        string stripped = StripCssComments(css, out bool hadUnclosedComment);
        if (hadUnclosedComment)
        {
            strippedCssCount++;
            recordFinding(SvgSanitizationFindingKind.CssRuleStripped, "style", "Unclosed CSS comment.");
            return string.Empty;
        }

        if (stripped.Contains('<', StringComparison.Ordinal) || stripped.Contains('>', StringComparison.Ordinal) || HasForbiddenControlChar(stripped))
        {
            strippedCssCount++;
            recordFinding(SvgSanitizationFindingKind.CssPropertyStripped, "style", "CSS contains forbidden markup or control characters.");
            return string.Empty;
        }

        StringBuilder? output = null;
        int pos = 0;
        int len = stripped.Length;

        while (pos < len)
        {
            // Find next ';' outside quotes.
            int declStart = pos;
            int declEnd = FindCharOutsideQuotes(stripped, pos, len, ';', out bool unclosedQuote);
            if (unclosedQuote)
            {
                strippedCssCount++;
                recordFinding(SvgSanitizationFindingKind.CssRuleStripped, "style", "Unclosed string quote in CSS declaration.");
                break;
            }

            if (declEnd < 0)
                declEnd = len;

            ReadOnlySpan<char> decl = TrimAsciiWhitespace(stripped.AsSpan(declStart, declEnd - declStart));
            pos = declEnd + 1;

            if (decl.IsEmpty)
                continue;

            if (decl.Contains('\\'))
            {
                strippedCssCount++;
                recordFinding(SvgSanitizationFindingKind.CssPropertyStripped, "style", "CSS backslash escapes are forbidden.");
                continue;
            }

            int colonIdx = decl.IndexOf(':');
            if (colonIdx <= 0)
            {
                strippedCssCount++;
                recordFinding(SvgSanitizationFindingKind.CssPropertyStripped, decl.ToString(), "Malformed CSS declaration.");
                continue;
            }

            ReadOnlySpan<char> propSpan = TrimAsciiWhitespace(decl[..colonIdx]);
            ReadOnlySpan<char> valSpan = TrimAsciiWhitespace(decl[(colonIdx + 1)..]);

            if (!IsValidCssPropertyName(propSpan))
            {
                strippedCssCount++;
                recordFinding(SvgSanitizationFindingKind.CssPropertyStripped, propSpan.ToString(), "Invalid CSS property name.");
                continue;
            }

            string propName = propSpan.ToString();
            if (!allowedProperties.Contains(propName))
            {
                strippedCssCount++;
                recordFinding(SvgSanitizationFindingKind.CssPropertyStripped, propName, "CSS property is not in the allowlist.");
                continue;
            }

            if (valSpan.IsEmpty)
            {
                strippedCssCount++;
                recordFinding(SvgSanitizationFindingKind.CssPropertyStripped, propName, "Empty CSS property value.");
                continue;
            }

            if (!TryValidateCssValue(valSpan, out string reason))
            {
                strippedCssCount++;
                recordFinding(SvgSanitizationFindingKind.CssPropertyStripped, propName, reason);
                continue;
            }

            output ??= new StringBuilder(stripped.Length);
            if (output.Length > 0)
                output.Append(';');
            output.Append(propSpan);
            output.Append(':');
            output.Append(valSpan);
        }

        return output is null ? string.Empty : output.ToString();
    }

    public static string SanitizeCssStylesheet(
        string css,
        FrozenSet<string> allowedProperties,
        Action<SvgSanitizationFindingKind, string, string> recordFinding,
        ref int strippedCssCount)
    {
        if (string.IsNullOrEmpty(css))
            return string.Empty;

        string stripped = StripCssComments(css, out bool hadUnclosedComment);
        if (hadUnclosedComment)
        {
            strippedCssCount++;
            recordFinding(SvgSanitizationFindingKind.CssRuleStripped, "style", "Unclosed CSS comment.");
            return string.Empty;
        }

        if (stripped.Contains('<', StringComparison.Ordinal) || stripped.Contains('>', StringComparison.Ordinal) || HasForbiddenControlChar(stripped))
        {
            strippedCssCount++;
            recordFinding(SvgSanitizationFindingKind.CssRuleStripped, "style", "CSS stylesheet contains forbidden markup or control characters.");
            return string.Empty;
        }

        StringBuilder? output = null;
        int pos = 0;
        int len = stripped.Length;

        while (pos < len)
        {
            while (pos < len && IsAsciiWhitespace(stripped[pos]))
                pos++;
            if (pos >= len)
                break;

            // At-rules (@import, @charset, @namespace, @font-face, @keyframes, @media, etc.) are stripped.
            if (stripped[pos] == '@')
            {
                int ruleStart = pos;
                int semi = FindCharOutsideQuotes(stripped, pos, len, ';', out bool unclosedAtQuote);
                int brace = FindCharOutsideQuotes(stripped, pos, len, '{', out _);
                if (unclosedAtQuote)
                {
                    strippedCssCount++;
                    recordFinding(SvgSanitizationFindingKind.CssRuleStripped, "@rule", "Unclosed quote in CSS at-rule.");
                    break;
                }

                if (brace >= 0 && (semi < 0 || brace < semi))
                {
                    int closeBrace = FindMatchingCloseBrace(stripped, brace, len);
                    string atName = ReadAtRuleName(stripped.AsSpan(ruleStart, brace - ruleStart));
                    strippedCssCount++;
                    recordFinding(SvgSanitizationFindingKind.CssRuleStripped, atName, "CSS at-rules are blocked.");
                    if (closeBrace < 0)
                        break;
                    pos = closeBrace + 1;
                }
                else if (semi >= 0)
                {
                    string atName = ReadAtRuleName(stripped.AsSpan(ruleStart, semi - ruleStart));
                    strippedCssCount++;
                    recordFinding(SvgSanitizationFindingKind.CssRuleStripped, atName, "CSS at-rules are blocked.");
                    pos = semi + 1;
                }
                else
                {
                    strippedCssCount++;
                    recordFinding(SvgSanitizationFindingKind.CssRuleStripped, "@rule", "Unterminated CSS at-rule.");
                    break;
                }
                continue;
            }

            // Normal selector { declarations } rule.
            int openBrace = FindCharOutsideQuotes(stripped, pos, len, '{', out bool unclosedSelQuote);
            if (unclosedSelQuote || openBrace < 0)
            {
                strippedCssCount++;
                recordFinding(SvgSanitizationFindingKind.CssRuleStripped, "style", "Malformed or unterminated CSS rule.");
                break;
            }

            ReadOnlySpan<char> selector = TrimAsciiWhitespace(stripped.AsSpan(pos, openBrace - pos));
            int close = FindMatchingCloseBrace(stripped, openBrace, len);
            if (close < 0)
            {
                strippedCssCount++;
                recordFinding(SvgSanitizationFindingKind.CssRuleStripped, "style", "Unbalanced CSS rule braces.");
                break;
            }

            ReadOnlySpan<char> body = stripped.AsSpan(openBrace + 1, close - openBrace - 1);
            pos = close + 1;

            if (selector.IsEmpty || !IsSafeCssSelector(selector))
            {
                strippedCssCount++;
                recordFinding(SvgSanitizationFindingKind.CssRuleStripped, selector.IsEmpty ? "<empty>" : selector.ToString(), "Unsafe CSS selector.");
                continue;
            }

            if (selector.Contains('\\') || body.Contains('\\'))
            {
                strippedCssCount++;
                recordFinding(SvgSanitizationFindingKind.CssRuleStripped, selector.ToString(), "CSS backslash escapes are forbidden.");
                continue;
            }

            // Reject nested blocks inside normal rules.
            if (body.Contains('{'))
            {
                strippedCssCount++;
                recordFinding(SvgSanitizationFindingKind.CssRuleStripped, selector.ToString(), "Nested CSS rule blocks are not allowed.");
                continue;
            }

            string sanitizedBody = SanitizeCssDeclarations(body.ToString(), allowedProperties, recordFinding, ref strippedCssCount);
            if (sanitizedBody.Length == 0)
                continue;

            output ??= new StringBuilder(stripped.Length);
            output.Append(selector);
            output.Append('{');
            output.Append(sanitizedBody);
            output.Append('}');
        }

        return output is null ? string.Empty : output.ToString();
    }

    private static bool TryValidateCssValue(ReadOnlySpan<char> value, out string rejectReason)
    {
        if (value.Contains('@'))
        {
            rejectReason = "CSS '@' tokens are not allowed inside property values.";
            return false;
        }

        int i = 0;
        int len = value.Length;
        while (i < len)
        {
            char ch = value[i];

            // Skip quoted strings while ensuring they close cleanly.
            if (ch is '"' or '\'')
            {
                int close = value[(i + 1)..].IndexOf(ch);
                if (close < 0)
                {
                    rejectReason = "Unclosed string quote in CSS value.";
                    return false;
                }
                i += close + 2;
                continue;
            }

            if (IsCssIdentStart(ch))
            {
                int identStart = i;
                i++;
                while (i < len && IsCssIdentChar(value[i]))
                    i++;
                ReadOnlySpan<char> ident = value[identStart..i];

                // Skip whitespace to inspect whether this identifier is a function call or scheme.
                int next = i;
                while (next < len && IsAsciiWhitespace(value[next]))
                    next++;

                if (next < len && value[next] == '(')
                {
                    if (ident.Equals("url", StringComparison.OrdinalIgnoreCase))
                    {
                        int closeParen = FindClosingParen(value, next + 1);
                        if (closeParen < 0)
                        {
                            rejectReason = "Unclosed url() function in CSS value.";
                            return false;
                        }

                        ReadOnlySpan<char> arg = TrimAsciiWhitespace(value[(next + 1)..closeParen]);
                        if (arg.Length >= 2 &&
                            ((arg[0] == '"' && arg[^1] == '"') || (arg[0] == '\'' && arg[^1] == '\'')))
                        {
                            arg = arg[1..^1];
                        }

                        if (!IsSafeFragmentReference(arg))
                        {
                            rejectReason = "Only fragment-only url(#id) references are allowed in CSS.";
                            return false;
                        }

                        i = closeParen + 1;
                        continue;
                    }

                    if (!SvgDefaultAllowlists.AllowedCssFunctions.Contains(ident.ToString()))
                    {
                        rejectReason = $"CSS function '{ident.ToString()}()' is not allowed.";
                        return false;
                    }

                    continue;
                }

                if (next < len && value[next] == ':')
                {
                    if (ident.Equals("javascript", StringComparison.OrdinalIgnoreCase) ||
                        ident.Equals("vbscript", StringComparison.OrdinalIgnoreCase) ||
                        ident.Equals("data", StringComparison.OrdinalIgnoreCase) ||
                        ident.Equals("file", StringComparison.OrdinalIgnoreCase) ||
                        ident.Equals("http", StringComparison.OrdinalIgnoreCase) ||
                        ident.Equals("https", StringComparison.OrdinalIgnoreCase) ||
                        ident.Equals("behavior", StringComparison.OrdinalIgnoreCase) ||
                        ident.Equals("-moz-binding", StringComparison.OrdinalIgnoreCase))
                    {
                        rejectReason = $"Forbidden CSS token '{ident.ToString()}:'.";
                        return false;
                    }
                }

                if (ident.Equals("-moz-binding", StringComparison.OrdinalIgnoreCase) ||
                    ident.Equals("behavior", StringComparison.OrdinalIgnoreCase))
                {
                    rejectReason = $"Forbidden CSS token '{ident.ToString()}'.";
                    return false;
                }

                continue;
            }

            if (ch == ';')
            {
                rejectReason = "Unexpected semicolon in CSS value.";
                return false;
            }

            i++;
        }

        rejectReason = string.Empty;
        return true;
    }

    private static bool IsSafeCssSelector(ReadOnlySpan<char> selector)
    {
        if (selector.Contains('@') || selector.Contains(';') || selector.Contains('}'))
            return false;

        if (selector.Contains("url(", StringComparison.OrdinalIgnoreCase) ||
            selector.Contains("expression(", StringComparison.OrdinalIgnoreCase) ||
            selector.Contains("javascript:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    private static string StripCssComments(string css, out bool hadUnclosedComment)
    {
        hadUnclosedComment = false;
        if (!css.Contains("/*", StringComparison.Ordinal))
            return css;

        var sb = new StringBuilder(css.Length);
        int i = 0;
        int len = css.Length;
        char inQuote = '\0';

        while (i < len)
        {
            char ch = css[i];
            if (inQuote != '\0')
            {
                sb.Append(ch);
                if (ch == inQuote)
                    inQuote = '\0';
                i++;
                continue;
            }

            if (ch is '"' or '\'')
            {
                inQuote = ch;
                sb.Append(ch);
                i++;
                continue;
            }

            if (ch == '/' && i + 1 < len && css[i + 1] == '*')
            {
                int end = css.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0)
                {
                    hadUnclosedComment = true;
                    return string.Empty;
                }
                // Replace stripped comments with a single space so adjacent tokens never splice
                // (e.g. "u/*x*/rl(#ok)" stays "u rl(#ok)", not "url(#ok)").
                sb.Append(' ');
                i = end + 2;
                continue;
            }

            sb.Append(ch);
            i++;
        }

        return sb.ToString();
    }

    private static int FindCharOutsideQuotes(string text, int start, int end, char target, out bool unclosedQuote)
    {
        unclosedQuote = false;
        char inQuote = '\0';

        for (int i = start; i < end; i++)
        {
            char ch = text[i];
            if (inQuote != '\0')
            {
                if (ch == inQuote)
                    inQuote = '\0';
                continue;
            }

            if (ch is '"' or '\'')
            {
                inQuote = ch;
                continue;
            }

            if (ch == target)
                return i;
        }

        if (inQuote != '\0')
            unclosedQuote = true;
        return -1;
    }

    private static int FindMatchingCloseBrace(string text, int openBraceIndex, int end)
    {
        int depth = 0;
        char inQuote = '\0';

        for (int i = openBraceIndex; i < end; i++)
        {
            char ch = text[i];
            if (inQuote != '\0')
            {
                if (ch == inQuote)
                    inQuote = '\0';
                continue;
            }

            if (ch is '"' or '\'')
            {
                inQuote = ch;
                continue;
            }

            if (ch == '{')
                depth++;
            else if (ch == '}')
            {
                depth--;
                if (depth == 0)
                    return i;
            }
        }

        return -1;
    }

    private static int FindClosingParen(ReadOnlySpan<char> text, int startAfterOpen)
    {
        char inQuote = '\0';
        for (int i = startAfterOpen; i < text.Length; i++)
        {
            char ch = text[i];
            if (inQuote != '\0')
            {
                if (ch == inQuote)
                    inQuote = '\0';
                continue;
            }

            if (ch is '"' or '\'')
            {
                inQuote = ch;
                continue;
            }

            if (ch == '(')
                return -1; // Reject nested parentheses inside url(...)

            if (ch == ')')
                return i;
        }

        return -1;
    }

    private static string ReadAtRuleName(ReadOnlySpan<char> rulePrefix)
    {
        int end = 1;
        while (end < rulePrefix.Length && IsCssIdentChar(rulePrefix[end]))
            end++;
        return end > 1 ? rulePrefix[..end].ToString() : "@rule";
    }

    private static bool IsValidCssPropertyName(ReadOnlySpan<char> name)
    {
        if (name.IsEmpty || !IsCssIdentStart(name[0]))
            return false;
        for (int i = 1; i < name.Length; i++)
        {
            if (!IsCssIdentChar(name[i]))
                return false;
        }
        return true;
    }

    private static bool IsCssIdentStart(char ch) =>
        (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || ch is '_' or '-';

    private static bool IsCssIdentChar(char ch) =>
        IsCssIdentStart(ch) || (ch >= '0' && ch <= '9');

    private static bool IsAsciiWhitespace(char ch) =>
        ch is ' ' or '\t' or '\n' or '\r' or '\f';

    private static bool IsAsciiWhitespaceOrControl(char ch) =>
        ch <= 0x20 || ch == 0x7F;

    private static bool HasAnyAsciiControl(ReadOnlySpan<char> text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] < 0x20 || text[i] == 0x7F)
                return true;
        }
        return false;
    }

    private static bool ContainsAsciiWhitespace(ReadOnlySpan<char> text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (IsAsciiWhitespace(text[i]))
                return true;
        }
        return false;
    }

    private static bool HasForbiddenControlChar(ReadOnlySpan<char> text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if ((ch < 0x20 && ch is not ('\t' or '\n' or '\r')) || ch == 0x7F)
                return true;
        }
        return false;
    }

    private static ReadOnlySpan<char> TrimAsciiWhitespace(ReadOnlySpan<char> text)
    {
        int start = 0;
        int end = text.Length;
        while (start < end && IsAsciiWhitespace(text[start]))
            start++;
        while (end > start && IsAsciiWhitespace(text[end - 1]))
            end--;
        return text[start..end];
    }
}
