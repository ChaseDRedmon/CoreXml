using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace System.Text.Xml.Schema.Datatypes;

/// <summary>
/// Translates W3C XML Schema 1.0 regular expressions into linear-time .NET
/// <see cref="RegexOptions.NonBacktracking"/> expressions (immune to catastrophic ReDoS and 100% NativeAOT-safe).
/// </summary>
internal static class XsdRegexTranslator
{
    // XML 1.0 NameStartChar (\i) and NameChar (\c) approximations in .NET regex character classes
    private const string InitialNameCharClass = @":A-Z_a-z\u00C0-\u00D6\u00D8-\u00F6\u00F8-\u02FF\u0370-\u037D\u037F-\u1FFF\u200C-\u200D\u2070-\u218F\u2C00-\u2FEF\u3001-\uD7FF\uF900-\uFDCF\uFDF0-\uFFFD";
    private const string NameCharClass = InitialNameCharClass + @"\-\.0-9\u00B7\u0300-\u036F\u203F-\u2040";
    private const string XmlSpaceClass = @"\x20\x09\x0A\x0D";

    internal static Regex Compile(string xsdPattern, int maxPatternLength, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(xsdPattern);
        if (xsdPattern.Length > maxPatternLength)
        {
            throw new XmlSchemaException(
                string.Create(CultureInfo.InvariantCulture, $"XSD xs:pattern length ({xsdPattern.Length}) exceeds MaxPatternLength ({maxPatternLength})."),
                XmlSchemaErrorCode.LimitExceeded);
        }

        string translated = Translate(xsdPattern);
        try
        {
            return new Regex(translated, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, timeout);
        }
        catch (ArgumentException ex)
        {
            throw new XmlSchemaException(
                $"Invalid XSD xs:pattern '{xsdPattern}': {ex.Message}",
                XmlSchemaErrorCode.SchemaCompileError,
                innerException: ex);
        }
    }

    internal static string Translate(string pattern)
    {
        var sb = new StringBuilder(pattern.Length + 16);
        sb.Append(@"\A(?:");
        bool inCharClass = false;
        int charClassDepth = 0;

        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            if (c == '\\' && i + 1 < pattern.Length)
            {
                char next = pattern[++i];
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
                        if (i + 1 < pattern.Length && pattern[i + 1] == '{')
                        {
                            int close = pattern.AsSpan(i + 1).IndexOf('}');
                            if (close < 0)
                                throw new XmlSchemaException($"Unterminated Unicode property escape in xs:pattern '{pattern}'.");
                            string prop = pattern.Substring(i + 2, close - 1);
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
                // XSD '.' matches any char except \r and \n
                sb.Append(@"[^\r\n]");
                continue;
            }

            if (!inCharClass && c is '^' or '$')
            {
                // In XSD 1.0 regex, ^ and $ outside [...] are literal characters (anchoring is always implicit)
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

    private static string MapUnicodeProperty(string prop) => prop switch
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
