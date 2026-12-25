using System.Collections.Frozen;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Svg.Sanitizer;

internal static class SvgUriAndCssSanitizer
{
    public static bool TrySanitizeUri(
        ReadOnlySpan<char> rawValue,
        ReadOnlySpan<byte> elementLocalUtf8,
        bool allowDataImageRasterUris,
        bool allowExternalLinks,
        bool needFragmentId,
        out bool unchanged,
        out string? sanitizedValue,
        out string? fragmentId,
        out string rejectReason)
    {
        unchanged = false;
        sanitizedValue = null;
        fragmentId = null;

        if (rawValue.IsEmpty)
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

        ReadOnlySpan<char> trimmed = rawValue[start..end];
        bool wasTrimmed = start != 0 || end != rawValue.Length;

        // Reject backslashes anywhere (defeats \\host, /\host, http\://, etc.).
        if (trimmed.Contains('\\'))
        {
            rejectReason = "URI contains forbidden backslash characters.";
            return false;
        }

        // Fast path: local fragment reference (#id).
        if (trimmed[0] == '#')
        {
            ReadOnlySpan<char> idPart = trimmed[1..];
            if (IsSafeFragmentId(idPart))
            {
                if (!wasTrimmed)
                {
                    unchanged = true;
                    if (needFragmentId)
                        fragmentId = idPart.ToString();
                }
                else
                {
                    string value = trimmed.ToString();
                    sanitizedValue = value;
                    if (needFragmentId)
                        fragmentId = value[1..];
                }
                rejectReason = string.Empty;
                return true;
            }

            rejectReason = "Invalid or unsafe fragment URI reference.";
            return false;
        }

        // Inspect scheme prefix with ALL ASCII whitespace and control characters removed
        // so obfuscations like "java\nscript:", "j\tava\rscript:", or "\x01data:" are caught.
        StackBuffer32<char> schemeBufStorage = default;
        Span<char> schemeBuf = schemeBufStorage.AsSpan();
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
                schemeBuf[schemeLen++] = ToAsciiLower(ch);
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
                (!elementLocalUtf8.SequenceEqual("image"u8) &&
                 !elementLocalUtf8.SequenceEqual("feImage"u8)))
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
                if (!wasTrimmed)
                    unchanged = true;
                else
                    sanitizedValue = trimmed.ToString();
                rejectReason = string.Empty;
                return true;
            }

            rejectReason = "Only safe base64 raster data:image/* URIs are allowed.";
            return false;
        }

        if (scheme is "http" or "https")
        {
            if (!allowExternalLinks || !elementLocalUtf8.SequenceEqual("a"u8))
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
            if ((StartsWithAsciiIgnoreCase(trimmed, "http://") ||
                 StartsWithAsciiIgnoreCase(trimmed, "https://")) &&
                Uri.TryCreate(candidate, UriKind.Absolute, out Uri? parsed) &&
                (Ascii.EqualsIgnoreCase(parsed.Scheme, Uri.UriSchemeHttp) ||
                 Ascii.EqualsIgnoreCase(parsed.Scheme, Uri.UriSchemeHttps)) &&
                !string.IsNullOrEmpty(parsed.Host))
            {
                if (!wasTrimmed)
                    unchanged = true;
                else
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
        if (!StartsWithAsciiIgnoreCase(uri, "data:"))
            return false;

        ReadOnlySpan<char> rest = uri[5..];
        int commaIdx = rest.IndexOf(',');
        if (commaIdx <= 0)
            return false;

        ReadOnlySpan<char> header = rest[..commaIdx];
        ReadOnlySpan<char> payload = rest[(commaIdx + 1)..];

        if (!EndsWithAsciiIgnoreCase(header, ";base64"))
            return false;

        ReadOnlySpan<char> mime = header[..^7];
        if (!Ascii.IsValid(mime) || mime.Contains(';'))
            return false;

        if (!SvgDefaultAllowlists.SafeRasterDataMimeTypesLookup.Contains(mime))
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

    public static bool IsObviouslySafeUrlBearingAttributeUtf8(ReadOnlySpan<byte> value)
    {
        if (value.IsEmpty)
            return true;

        byte first = value[0];
        if (first == (byte)'#' && value.Length >= 2)
        {
            for (int i = 1; i < value.Length; i++)
            {
                byte b = value[i];
                if (!((b >= (byte)'0' && b <= (byte)'9') ||
                      (b >= (byte)'a' && b <= (byte)'f') ||
                      (b >= (byte)'A' && b <= (byte)'F')))
                {
                    return false;
                }
            }
            return true;
        }

        return value.SequenceEqual("none"u8) ||
               value.SequenceEqual("currentColor"u8) ||
               value.SequenceEqual("transparent"u8);
    }

    public static bool TryValidateUrlBearingAttributeValue(ReadOnlySpan<char> value, out string rejectReason)
    {
        if (value.Contains('\\'))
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

    public static void SanitizeCssDeclarations(
        ReadOnlySpan<char> css,
        FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> allowedProperties,
        ref SvgFindingRecorder findings,
        ref int strippedCssCount,
        out bool unchanged,
        out string? rewritten)
    {
        unchanged = false;
        rewritten = null;

        if (css.IsEmpty)
            return;

        ReadOnlySpan<char> stripped = StripCssComments(css, out bool hadUnclosedComment, out bool hadComments);
        if (hadUnclosedComment)
        {
            strippedCssCount++;
            findings.Record(SvgSanitizationFindingKind.CssRuleStripped, "style", "Unclosed CSS comment.");
            return;
        }

        if (stripped.Contains('<') || stripped.Contains('>') || HasForbiddenControlChar(stripped))
        {
            strippedCssCount++;
            findings.Record(SvgSanitizationFindingKind.CssPropertyStripped, "style", "CSS contains forbidden markup or control characters.");
            return;
        }

        StringBuilder? output = null;
        bool isCanonical = !hadComments;
        int emittedCount = 0;
        int lastCleanEnd = 0;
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
                findings.Record(SvgSanitizationFindingKind.CssRuleStripped, "style", "Unclosed string quote in CSS declaration.");
                if (isCanonical && emittedCount > 0)
                {
                    rewritten = stripped[..lastCleanEnd].ToString();
                    return;
                }
                isCanonical = false;
                break;
            }

            bool hasTrailingSemi = declEnd == len - 1;
            if (declEnd < 0)
                declEnd = len;

            ReadOnlySpan<char> rawDecl = stripped[declStart..declEnd];
            ReadOnlySpan<char> decl = TrimAsciiWhitespace(rawDecl);
            pos = declEnd + 1;

            if (decl.IsEmpty)
            {
                MaterializeOutputIfNeeded(stripped, lastCleanEnd, emittedCount, ref output, ref isCanonical);
                continue;
            }

            if (decl.Contains('\\'))
            {
                MaterializeOutputIfNeeded(stripped, lastCleanEnd, emittedCount, ref output, ref isCanonical);
                strippedCssCount++;
                findings.Record(SvgSanitizationFindingKind.CssPropertyStripped, "style", "CSS backslash escapes are forbidden.");
                continue;
            }

            int colonIdx = decl.IndexOf(':');
            if (colonIdx <= 0)
            {
                MaterializeOutputIfNeeded(stripped, lastCleanEnd, emittedCount, ref output, ref isCanonical);
                strippedCssCount++;
                findings.Record(SvgSanitizationFindingKind.CssPropertyStripped, decl.ToString(), "Malformed CSS declaration.");
                continue;
            }

            ReadOnlySpan<char> rawProp = decl[..colonIdx];
            ReadOnlySpan<char> rawVal = decl[(colonIdx + 1)..];
            ReadOnlySpan<char> propSpan = TrimAsciiWhitespace(rawProp);
            ReadOnlySpan<char> valSpan = TrimAsciiWhitespace(rawVal);

            if (!IsValidCssPropertyName(propSpan))
            {
                MaterializeOutputIfNeeded(stripped, lastCleanEnd, emittedCount, ref output, ref isCanonical);
                strippedCssCount++;
                findings.Record(SvgSanitizationFindingKind.CssPropertyStripped, propSpan.ToString(), "Invalid CSS property name.");
                continue;
            }

            if (!allowedProperties.Contains(propSpan))
            {
                MaterializeOutputIfNeeded(stripped, lastCleanEnd, emittedCount, ref output, ref isCanonical);
                strippedCssCount++;
                findings.Record(SvgSanitizationFindingKind.CssPropertyStripped, propSpan.ToString(), "CSS property is not in the allowlist.");
                continue;
            }

            if (valSpan.IsEmpty)
            {
                MaterializeOutputIfNeeded(stripped, lastCleanEnd, emittedCount, ref output, ref isCanonical);
                strippedCssCount++;
                findings.Record(SvgSanitizationFindingKind.CssPropertyStripped, propSpan.ToString(), "Empty CSS property value.");
                continue;
            }

            if (!TryValidateCssValue(valSpan, out string reason))
            {
                MaterializeOutputIfNeeded(stripped, lastCleanEnd, emittedCount, ref output, ref isCanonical);
                strippedCssCount++;
                findings.Record(SvgSanitizationFindingKind.CssPropertyStripped, propSpan.ToString(), reason);
                continue;
            }

            bool declCanonical = !hasTrailingSemi &&
                                 decl.Length == rawDecl.Length &&
                                 propSpan.Length == rawProp.Length &&
                                 valSpan.Length == rawVal.Length;

            if (isCanonical && declCanonical)
            {
                emittedCount++;
                lastCleanEnd = declEnd;
                continue;
            }

            if (isCanonical)
            {
                // This declaration is valid but not canonical (e.g., extra whitespace or trailing ';').
                MaterializeOutputIfNeeded(stripped, lastCleanEnd, emittedCount, ref output, ref isCanonical);
            }

            output ??= new StringBuilder(stripped.Length);
            if (output.Length > 0)
                output.Append(';');
            output.Append(propSpan);
            output.Append(':');
            output.Append(valSpan);
            emittedCount++;
        }

        if (emittedCount == 0)
            return;

        if (isCanonical)
        {
            unchanged = true;
            return;
        }

        rewritten = output is not null ? output.ToString() : stripped[..lastCleanEnd].ToString();
    }

    private static void MaterializeOutputIfNeeded(
        ReadOnlySpan<char> stripped,
        int lastCleanEnd,
        int emittedCount,
        ref StringBuilder? output,
        ref bool isCanonical)
    {
        if (!isCanonical)
            return;
        isCanonical = false;
        if (emittedCount > 0)
        {
            output = new StringBuilder(stripped.Length);
            output.Append(stripped[..lastCleanEnd]);
        }
    }

    private static int AppendSanitizedCssDeclarations(
        ReadOnlySpan<char> body,
        FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> allowedProperties,
        ref SvgFindingRecorder findings,
        ref int strippedCssCount,
        StringBuilder output)
    {
        int emittedCount = 0;
        int pos = 0;
        int len = body.Length;

        while (pos < len)
        {
            int declStart = pos;
            int declEnd = FindCharOutsideQuotes(body, pos, len, ';', out bool unclosedQuote);
            if (unclosedQuote)
            {
                strippedCssCount++;
                findings.Record(SvgSanitizationFindingKind.CssRuleStripped, "style", "Unclosed string quote in CSS declaration.");
                break;
            }

            if (declEnd < 0)
                declEnd = len;

            ReadOnlySpan<char> decl = TrimAsciiWhitespace(body[declStart..declEnd]);
            pos = declEnd + 1;

            if (decl.IsEmpty)
                continue;

            if (decl.Contains('\\'))
            {
                strippedCssCount++;
                findings.Record(SvgSanitizationFindingKind.CssPropertyStripped, "style", "CSS backslash escapes are forbidden.");
                continue;
            }

            int colonIdx = decl.IndexOf(':');
            if (colonIdx <= 0)
            {
                strippedCssCount++;
                findings.Record(SvgSanitizationFindingKind.CssPropertyStripped, decl.ToString(), "Malformed CSS declaration.");
                continue;
            }

            ReadOnlySpan<char> propSpan = TrimAsciiWhitespace(decl[..colonIdx]);
            ReadOnlySpan<char> valSpan = TrimAsciiWhitespace(decl[(colonIdx + 1)..]);

            if (!IsValidCssPropertyName(propSpan))
            {
                strippedCssCount++;
                findings.Record(SvgSanitizationFindingKind.CssPropertyStripped, propSpan.ToString(), "Invalid CSS property name.");
                continue;
            }

            if (!allowedProperties.Contains(propSpan))
            {
                strippedCssCount++;
                findings.Record(SvgSanitizationFindingKind.CssPropertyStripped, propSpan.ToString(), "CSS property is not in the allowlist.");
                continue;
            }

            if (valSpan.IsEmpty)
            {
                strippedCssCount++;
                findings.Record(SvgSanitizationFindingKind.CssPropertyStripped, propSpan.ToString(), "Empty CSS property value.");
                continue;
            }

            if (!TryValidateCssValue(valSpan, out string reason))
            {
                strippedCssCount++;
                findings.Record(SvgSanitizationFindingKind.CssPropertyStripped, propSpan.ToString(), reason);
                continue;
            }

            if (emittedCount > 0)
                output.Append(';');
            output.Append(propSpan);
            output.Append(':');
            output.Append(valSpan);
            emittedCount++;
        }

        return emittedCount;
    }

    public static string SanitizeCssStylesheet(
        ReadOnlySpan<char> css,
        FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> allowedProperties,
        ref SvgFindingRecorder findings,
        ref int strippedCssCount)
    {
        if (css.IsEmpty)
            return string.Empty;

        ReadOnlySpan<char> stripped = StripCssComments(css, out bool hadUnclosedComment, out _);
        if (hadUnclosedComment)
        {
            strippedCssCount++;
            findings.Record(SvgSanitizationFindingKind.CssRuleStripped, "style", "Unclosed CSS comment.");
            return string.Empty;
        }

        if (stripped.Contains('<') || stripped.Contains('>') || HasForbiddenControlChar(stripped))
        {
            strippedCssCount++;
            findings.Record(SvgSanitizationFindingKind.CssRuleStripped, "style", "CSS stylesheet contains forbidden markup or control characters.");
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
                    findings.Record(SvgSanitizationFindingKind.CssRuleStripped, "@rule", "Unclosed quote in CSS at-rule.");
                    break;
                }

                if (brace >= 0 && (semi < 0 || brace < semi))
                {
                    int closeBrace = FindMatchingCloseBrace(stripped, brace, len);
                    string atName = ReadAtRuleName(stripped[ruleStart..brace]);
                    strippedCssCount++;
                    findings.Record(SvgSanitizationFindingKind.CssRuleStripped, atName, "CSS at-rules are blocked.");
                    if (closeBrace < 0)
                        break;
                    pos = closeBrace + 1;
                }
                else if (semi >= 0)
                {
                    string atName = ReadAtRuleName(stripped[ruleStart..semi]);
                    strippedCssCount++;
                    findings.Record(SvgSanitizationFindingKind.CssRuleStripped, atName, "CSS at-rules are blocked.");
                    pos = semi + 1;
                }
                else
                {
                    strippedCssCount++;
                    findings.Record(SvgSanitizationFindingKind.CssRuleStripped, "@rule", "Unterminated CSS at-rule.");
                    break;
                }
                continue;
            }

            // Normal selector { declarations } rule.
            int openBrace = FindCharOutsideQuotes(stripped, pos, len, '{', out bool unclosedSelQuote);
            if (unclosedSelQuote || openBrace < 0)
            {
                strippedCssCount++;
                findings.Record(SvgSanitizationFindingKind.CssRuleStripped, "style", "Malformed or unterminated CSS rule.");
                break;
            }

            ReadOnlySpan<char> selector = TrimAsciiWhitespace(stripped[pos..openBrace]);
            int close = FindMatchingCloseBrace(stripped, openBrace, len);
            if (close < 0)
            {
                strippedCssCount++;
                findings.Record(SvgSanitizationFindingKind.CssRuleStripped, "style", "Unbalanced CSS rule braces.");
                break;
            }

            ReadOnlySpan<char> body = stripped.Slice(openBrace + 1, close - openBrace - 1);
            pos = close + 1;

            if (selector.IsEmpty || !IsSafeCssSelector(selector))
            {
                strippedCssCount++;
                findings.Record(SvgSanitizationFindingKind.CssRuleStripped, selector.IsEmpty ? "<empty>" : selector.ToString(), "Unsafe CSS selector.");
                continue;
            }

            if (selector.Contains('\\') || body.Contains('\\'))
            {
                strippedCssCount++;
                findings.Record(SvgSanitizationFindingKind.CssRuleStripped, selector.ToString(), "CSS backslash escapes are forbidden.");
                continue;
            }

            // Reject nested blocks inside normal rules.
            if (body.Contains('{'))
            {
                strippedCssCount++;
                findings.Record(SvgSanitizationFindingKind.CssRuleStripped, selector.ToString(), "Nested CSS rule blocks are not allowed.");
                continue;
            }

            if (body.IsEmpty)
                continue;

            output ??= new StringBuilder(stripped.Length);
            int ruleStartLen = output.Length;
            output.Append(selector);
            output.Append('{');
            int emitted = AppendSanitizedCssDeclarations(body, allowedProperties, ref findings, ref strippedCssCount, output);
            if (emitted == 0)
                output.Length = ruleStartLen;
            else
                output.Append('}');
        }

        return output is null || output.Length == 0 ? string.Empty : output.ToString();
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
                    if (Ascii.EqualsIgnoreCase(ident, "url"))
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

                    if (!SvgDefaultAllowlists.AllowedCssFunctionsLookup.Contains(ident))
                    {
                        rejectReason = $"CSS function '{ident.ToString()}()' is not allowed.";
                        return false;
                    }

                    continue;
                }

                if (next < len && value[next] == ':')
                {
                    if (Ascii.EqualsIgnoreCase(ident, "javascript") ||
                        Ascii.EqualsIgnoreCase(ident, "vbscript") ||
                        Ascii.EqualsIgnoreCase(ident, "data") ||
                        Ascii.EqualsIgnoreCase(ident, "file") ||
                        Ascii.EqualsIgnoreCase(ident, "http") ||
                        Ascii.EqualsIgnoreCase(ident, "https") ||
                        Ascii.EqualsIgnoreCase(ident, "behavior") ||
                        Ascii.EqualsIgnoreCase(ident, "-moz-binding"))
                    {
                        rejectReason = $"Forbidden CSS token '{ident.ToString()}:'.";
                        return false;
                    }
                }

                if (Ascii.EqualsIgnoreCase(ident, "-moz-binding") ||
                    Ascii.EqualsIgnoreCase(ident, "behavior"))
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

    private static ReadOnlySpan<char> StripCssComments(ReadOnlySpan<char> css, out bool hadUnclosedComment, out bool hadComments)
    {
        hadUnclosedComment = false;
        hadComments = false;
        if (!css.Contains("/*".AsSpan(), StringComparison.Ordinal))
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
                int relEnd = css[(i + 2)..].IndexOf("*/".AsSpan(), StringComparison.Ordinal);
                if (relEnd < 0)
                {
                    hadUnclosedComment = true;
                    return default;
                }
                hadComments = true;
                // Replace stripped comments with a single space so adjacent tokens never splice
                // (e.g. "u/*x*/rl(#ok)" stays "u rl(#ok)", not "url(#ok)").
                sb.Append(' ');
                i = i + 2 + relEnd + 2;
                continue;
            }

            sb.Append(ch);
            i++;
        }

        return sb.ToString().AsSpan();
    }

    private static int FindCharOutsideQuotes(ReadOnlySpan<char> text, int start, int end, char target, out bool unclosedQuote)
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

    private static int FindMatchingCloseBrace(ReadOnlySpan<char> text, int openBraceIndex, int end)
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

    private static char ToAsciiLower(char ch) =>
        (uint)(ch - 'A') <= ('Z' - 'A') ? (char)(ch | 0x20) : ch;

    private static bool StartsWithAsciiIgnoreCase(ReadOnlySpan<char> value, ReadOnlySpan<char> prefix) =>
        value.Length >= prefix.Length && Ascii.EqualsIgnoreCase(value[..prefix.Length], prefix);

    private static bool EndsWithAsciiIgnoreCase(ReadOnlySpan<char> value, ReadOnlySpan<char> suffix) =>
        value.Length >= suffix.Length && Ascii.EqualsIgnoreCase(value[^suffix.Length..], suffix);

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
