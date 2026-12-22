using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CoreXml.Schema;

/// <summary>
/// Translates and compiles W3C XML Schema 1.0 regular expressions (<c>xs:pattern</c>) into linear-time .NET
/// <see cref="RegexOptions.NonBacktracking"/> expressions that are NativeAOT-compatible and immune to catastrophic backtracking.
/// </summary>
public static class XmlSchemaRegex
{
    // XML 1.0 NameStartChar (\i) and NameChar (\c) approximations in .NET regex character classes.
    private const string InitialNameCharClass = @":A-Z_a-z\u00C0-\u00D6\u00D8-\u00F6\u00F8-\u02FF\u0370-\u037D\u037F-\u1FFF\u200C-\u200D\u2070-\u218F\u2C00-\u2FEF\u3001-\uD7FF\uF900-\uFDCF\uFDF0-\uFFFD";
    private const string NameCharClass = InitialNameCharClass + @"\-\.0-9\u00B7\u0300-\u036F\u203F-\u2040";
    private const string XmlSpaceClass = @"\x20\x09\x0A\x0D";

    private const int MaxQuantifierBound = 10_000;
    private static readonly TimeSpan DefaultMatchTimeout = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Compiles a W3C XML Schema 1.0 <c>xs:pattern</c> regular expression into a linear-time
    /// <see cref="RegexOptions.NonBacktracking"/> <see cref="Regex"/> instance.
    /// </summary>
    /// <param name="xsdPattern">The XSD 1.0 regular expression pattern to compile.</param>
    /// <param name="maxPatternLength">The maximum permitted length of <paramref name="xsdPattern"/>. Must be greater than zero.</param>
    /// <param name="matchTimeout">
    /// The match timeout to apply to the compiled <see cref="Regex"/>, or <see langword="null"/> to use the 250 ms default.
    /// Must be positive or equal to <see cref="Regex.InfiniteMatchTimeout"/>.
    /// </param>
    /// <returns>A compiled, culture-invariant, non-backtracking <see cref="Regex"/> anchored to the full input string.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="xsdPattern"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="maxPatternLength"/> is less than or equal to zero, or <paramref name="matchTimeout"/> is non-positive
    /// and not equal to <see cref="Regex.InfiniteMatchTimeout"/>.
    /// </exception>
    /// <exception cref="XmlSchemaException">
    /// <paramref name="xsdPattern"/> exceeds <paramref name="maxPatternLength"/> (<see cref="XmlSchemaErrorCode.LimitExceeded"/>),
    /// contains an unterminated Unicode property escape, or is invalid or unsupported by
    /// <see cref="RegexOptions.NonBacktracking"/> (<see cref="XmlSchemaErrorCode.SchemaCompileError"/>).
    /// </exception>
    public static Regex Compile(string xsdPattern, int maxPatternLength = 4096, TimeSpan? matchTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(xsdPattern);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPatternLength);
        if (matchTimeout is { } t && t <= TimeSpan.Zero && t != Regex.InfiniteMatchTimeout)
        {
            throw new ArgumentOutOfRangeException(
                nameof(matchTimeout),
                matchTimeout,
                "Match timeout must be positive or Regex.InfiniteMatchTimeout.");
        }

        if (xsdPattern.Length > maxPatternLength)
        {
            throw new XmlSchemaException(
                string.Create(CultureInfo.InvariantCulture, $"XSD xs:pattern length ({xsdPattern.Length}) exceeds MaxPatternLength ({maxPatternLength})."),
                XmlSchemaErrorCode.LimitExceeded);
        }

        ValidateUnsupportedConstructsAndQuantifiers(xsdPattern);
        TimeSpan effectiveTimeout = matchTimeout ?? DefaultMatchTimeout;
        string translated = TranslateToDotNetPattern(xsdPattern);
        try
        {
            return new Regex(translated, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, effectiveTimeout);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            throw new XmlSchemaException(
                $"Invalid XSD xs:pattern '{xsdPattern}': {ex.Message}",
                XmlSchemaErrorCode.SchemaCompileError,
                innerException: ex);
        }
    }

    /// <summary>
    /// Translates a W3C XML Schema 1.0 <c>xs:pattern</c> regular expression into an equivalent
    /// implicitly anchored (<c>\A(?:...)\z</c>) .NET regular expression string.
    /// </summary>
    /// <param name="xsdPattern">The XSD 1.0 regular expression pattern to translate.</param>
    /// <returns>The translated .NET regular expression pattern.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="xsdPattern"/> is <see langword="null"/>.</exception>
    /// <exception cref="XmlSchemaException">
    /// <paramref name="xsdPattern"/> contains an unterminated Unicode property escape (<c>\p{...</c> or <c>\P{...</c>).
    /// </exception>
    public static string TranslateToDotNetPattern(string xsdPattern)
    {
        ArgumentNullException.ThrowIfNull(xsdPattern);

        var sb = new StringBuilder(xsdPattern.Length + 16);
        sb.Append(@"\A(?:");
        bool inCharClass = false;
        int charClassDepth = 0;

        for (int i = 0; i < xsdPattern.Length; i++)
        {
            char c = xsdPattern[i];
            if (c == '\\' && i + 1 < xsdPattern.Length)
            {
                char next = xsdPattern[++i];
                switch (next)
                {
                    case 'i':
                        AppendClass(sb, InitialNameCharClass, inCharClass, negate: false);
                        break;
                    case 'I':
                        AppendClass(sb, InitialNameCharClass, inCharClass, negate: true);
                        break;
                    case 'c':
                        AppendClass(sb, NameCharClass, inCharClass, negate: false);
                        break;
                    case 'C':
                        AppendClass(sb, NameCharClass, inCharClass, negate: true);
                        break;
                    case 's':
                        AppendClass(sb, XmlSpaceClass, inCharClass, negate: false);
                        break;
                    case 'S':
                        AppendClass(sb, XmlSpaceClass, inCharClass, negate: true);
                        break;
                    case 'd':
                        sb.Append(@"\p{Nd}");
                        break;
                    case 'D':
                        sb.Append(@"\P{Nd}");
                        break;
                    case 'w':
                        // XSD \w = [^\p{P}\p{Z}\p{C}]
                        sb.Append(inCharClass ? @"\u0000-\uFFFF-[\p{P}\p{Z}\p{C}]" : @"[^\p{P}\p{Z}\p{C}]");
                        break;
                    case 'W':
                        sb.Append(inCharClass ? @"\p{P}\p{Z}\p{C}" : @"[\p{P}\p{Z}\p{C}]");
                        break;
                    case 'p' or 'P':
                        sb.Append('\\').Append(next);
                        if (i + 1 < xsdPattern.Length && xsdPattern[i + 1] == '{')
                        {
                            int close = xsdPattern.AsSpan(i + 1).IndexOf('}');
                            if (close < 0)
                            {
                                throw new XmlSchemaException(
                                    $"Unterminated Unicode property escape in xs:pattern '{xsdPattern}'.",
                                    XmlSchemaErrorCode.SchemaCompileError);
                            }

                            ReadOnlySpan<char> prop = xsdPattern.AsSpan(i + 2, close - 1);
                            sb.Append('{').Append(MapUnicodeProperty(prop)).Append('}');
                            i += close + 1;
                        }
                        break;
                    default:
                        sb.Append('\\').Append(next);
                        break;
                }
                continue;
            }

            if (c == '[')
            {
                inCharClass = true;
                charClassDepth++;
                sb.Append('[');
                continue;
            }

            if (c == ']' && inCharClass)
            {
                charClassDepth--;
                if (charClassDepth <= 0)
                {
                    charClassDepth = 0;
                    inCharClass = false;
                }
                sb.Append(']');
                continue;
            }

            if (!inCharClass && c == '.')
            {
                // XSD '.' matches any char except \r and \n.
                sb.Append(@"[^\r\n]");
                continue;
            }

            if (!inCharClass && c is '^' or '$')
            {
                // In XSD 1.0 regex, ^ and $ outside [...] are literal characters (anchoring is always implicit).
                sb.Append('\\').Append(c);
                continue;
            }

            sb.Append(c);
        }

        sb.Append(@")\z");
        return sb.ToString();
    }

    private static void AppendClass(StringBuilder sb, string chars, bool inCharClass, bool negate)
    {
        if (inCharClass)
        {
            if (negate)
                sb.Append(@"\u0000-\uFFFF-[").Append(chars).Append(']');
            else
                sb.Append(chars);
        }
        else
        {
            sb.Append(negate ? "[^" : "[").Append(chars).Append(']');
        }
    }

    private static void ValidateUnsupportedConstructsAndQuantifiers(string xsdPattern)
    {
        bool inCharClass = false;
        int charClassDepth = 0;

        for (int i = 0; i < xsdPattern.Length; i++)
        {
            char c = xsdPattern[i];
            if (c == '\\' && i + 1 < xsdPattern.Length)
            {
                char next = xsdPattern[++i];
                if (!inCharClass && next is >= '1' and <= '9')
                {
                    throw new XmlSchemaException(
                        $"Backreferences are not supported in XSD xs:pattern '{xsdPattern}'.",
                        XmlSchemaErrorCode.SchemaCompileError);
                }
                continue;
            }

            if (c == '[')
            {
                inCharClass = true;
                charClassDepth++;
                continue;
            }

            if (c == ']' && inCharClass)
            {
                charClassDepth--;
                if (charClassDepth <= 0)
                {
                    charClassDepth = 0;
                    inCharClass = false;
                }
                continue;
            }

            if (inCharClass)
                continue;

            if (c == '(' && i + 2 < xsdPattern.Length && xsdPattern[i + 1] == '?')
            {
                char q1 = xsdPattern[i + 2];
                if (q1 is '=' or '!' or '>')
                {
                    throw new XmlSchemaException(
                        $"Unsupported regex group construct in XSD xs:pattern '{xsdPattern}'.",
                        XmlSchemaErrorCode.SchemaCompileError);
                }
                if (q1 == '<' && i + 3 < xsdPattern.Length && xsdPattern[i + 3] is '=' or '!')
                {
                    throw new XmlSchemaException(
                        $"Unsupported regex lookbehind construct in XSD xs:pattern '{xsdPattern}'.",
                        XmlSchemaErrorCode.SchemaCompileError);
                }
            }
            else if (c == '{')
            {
                int pos = i + 1;
                if (TryParseQuantifierBound(xsdPattern, ref pos, out long minBound))
                {
                    bool exceeded = minBound > MaxQuantifierBound;
                    if (pos < xsdPattern.Length && xsdPattern[pos] == ',')
                    {
                        pos++;
                        if (pos < xsdPattern.Length && xsdPattern[pos] != '}')
                        {
                            if (!TryParseQuantifierBound(xsdPattern, ref pos, out long maxBound))
                                continue;
                            if (maxBound > MaxQuantifierBound)
                                exceeded = true;
                        }
                    }

                    if (pos < xsdPattern.Length && xsdPattern[pos] == '}')
                    {
                        if (exceeded)
                        {
                            throw new XmlSchemaException(
                                string.Create(CultureInfo.InvariantCulture, $"XSD xs:pattern quantifier bound exceeds maximum ({MaxQuantifierBound})."),
                                XmlSchemaErrorCode.LimitExceeded);
                        }
                        i = pos;
                    }
                }
            }
        }
    }

    private static bool TryParseQuantifierBound(string pattern, ref int pos, out long value)
    {
        value = 0;
        int start = pos;
        while (pos < pattern.Length && pattern[pos] is >= '0' and <= '9')
        {
            int digit = pattern[pos] - '0';
            if (value <= MaxQuantifierBound)
                value = (value * 10) + digit;
            pos++;
        }
        return pos > start;
    }

    private static ReadOnlySpan<char> MapUnicodeProperty(ReadOnlySpan<char> prop) => prop switch
    {
        "IsBasicLatin" => "IsBasicLatin",
        "IsLatin-1Supplement" => "IsLatin-1Supplement",
        "IsLatinExtended-A" => "IsLatinExtended-A",
        "IsLatinExtended-B" => "IsLatinExtended-B",
        "IsGreek" => "IsGreekandCoptic",
        "IsCombiningMarksforSymbols" => "IsCombiningDiacriticalMarksforSymbols",
        "IsPrivateUse" => "IsPrivateUseArea",
        _ => prop,
    };
}
