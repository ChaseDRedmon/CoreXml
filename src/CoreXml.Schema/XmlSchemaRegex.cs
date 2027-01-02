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
    internal static readonly TimeSpan MaxMatchTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Compiles a W3C XML Schema 1.0 <c>xs:pattern</c> regular expression into a linear-time
    /// <see cref="RegexOptions.NonBacktracking"/> <see cref="Regex"/> instance.
    /// </summary>
    /// <param name="xsdPattern">The XSD 1.0 regular expression pattern to compile.</param>
    /// <param name="maxPatternLength">The maximum permitted length of <paramref name="xsdPattern"/>. Must be greater than zero.</param>
    /// <param name="matchTimeout">
    /// The match timeout to apply to the compiled <see cref="Regex"/>, or <see langword="null"/> to use the 250 ms default.
    /// Must be within <c>(TimeSpan.Zero, TimeSpan.FromSeconds(10)]</c>.
    /// </param>
    /// <returns>A compiled, culture-invariant, non-backtracking <see cref="Regex"/> anchored to the full input string.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="xsdPattern"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="maxPatternLength"/> is less than or equal to zero, or <paramref name="matchTimeout"/> is not within
    /// <c>(TimeSpan.Zero, TimeSpan.FromSeconds(10)]</c> (including <see cref="Regex.InfiniteMatchTimeout"/>).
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
        if (matchTimeout is { } t && (t <= TimeSpan.Zero || t > MaxMatchTimeout))
        {
            throw new ArgumentOutOfRangeException(
                nameof(matchTimeout),
                matchTimeout,
                "Match timeout must be greater than TimeSpan.Zero and less than or equal to 10 seconds.");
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
                "Invalid XSD xs:pattern regular expression.",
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
        int charClassDepth = 0;
        bool hasElement = false;
        bool prevWasAtom = false;
        bool inRange = false;
        bool expectingClosingBracket = false;

        for (int i = 0; i < xsdPattern.Length; i++)
        {
            char c = xsdPattern[i];
            bool inCharClass = charClassDepth > 0;

            if (inCharClass && expectingClosingBracket)
            {
                if (c != ']')
                {
                    throw new XmlSchemaException(
                        $"Invalid character class subtraction in XSD xs:pattern '{xsdPattern}'.",
                        XmlSchemaErrorCode.SchemaCompileError);
                }

                charClassDepth--;
                if (charClassDepth == 0)
                    expectingClosingBracket = false;
                sb.Append(']');
                continue;
            }

            if (c == '\\')
            {
                if (i + 1 >= xsdPattern.Length)
                {
                    throw new XmlSchemaException(
                        $"Trailing escape in XSD xs:pattern '{xsdPattern}'.",
                        XmlSchemaErrorCode.SchemaCompileError);
                }

                char next = xsdPattern[++i];
                bool isMultiCharEscape = false;
                switch (next)
                {
                    case 'i':
                        AppendClass(sb, InitialNameCharClass, inCharClass, negate: false);
                        isMultiCharEscape = true;
                        break;
                    case 'I':
                        AppendClass(sb, InitialNameCharClass, inCharClass, negate: true);
                        isMultiCharEscape = true;
                        break;
                    case 'c':
                        AppendClass(sb, NameCharClass, inCharClass, negate: false);
                        isMultiCharEscape = true;
                        break;
                    case 'C':
                        AppendClass(sb, NameCharClass, inCharClass, negate: true);
                        isMultiCharEscape = true;
                        break;
                    case 's':
                        AppendClass(sb, XmlSpaceClass, inCharClass, negate: false);
                        isMultiCharEscape = true;
                        break;
                    case 'S':
                        AppendClass(sb, XmlSpaceClass, inCharClass, negate: true);
                        isMultiCharEscape = true;
                        break;
                    case 'd':
                        sb.Append(@"\p{Nd}");
                        isMultiCharEscape = true;
                        break;
                    case 'D':
                        sb.Append(@"\P{Nd}");
                        isMultiCharEscape = true;
                        break;
                    case 'w':
                        // XSD \w = [^\p{P}\p{Z}\p{C}]
                        sb.Append(inCharClass ? @"\u0000-\uFFFF-[\p{P}\p{Z}\p{C}]" : @"[^\p{P}\p{Z}\p{C}]");
                        isMultiCharEscape = true;
                        break;
                    case 'W':
                        sb.Append(inCharClass ? @"\p{P}\p{Z}\p{C}" : @"[\p{P}\p{Z}\p{C}]");
                        isMultiCharEscape = true;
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
                        isMultiCharEscape = true;
                        break;
                    default:
                        sb.Append('\\').Append(next);
                        break;
                }

                if (inCharClass)
                {
                    hasElement = true;
                    if (inRange)
                    {
                        inRange = false;
                        prevWasAtom = false;
                    }
                    else
                    {
                        prevWasAtom = !isMultiCharEscape;
                    }
                }
                continue;
            }

            if (inCharClass)
            {
                if (c == '[')
                {
                    throw new XmlSchemaException(
                        $"Unescaped '[' inside character class in XSD xs:pattern '{xsdPattern}'.",
                        XmlSchemaErrorCode.SchemaCompileError);
                }

                if (c == ']')
                {
                    if (!hasElement || inRange)
                    {
                        throw new XmlSchemaException(
                            $"Invalid empty or incomplete character class in XSD xs:pattern '{xsdPattern}'.",
                            XmlSchemaErrorCode.SchemaCompileError);
                    }

                    charClassDepth--;
                    if (charClassDepth > 0)
                    {
                        expectingClosingBracket = true;
                    }
                    else
                    {
                        hasElement = false;
                        prevWasAtom = false;
                        inRange = false;
                    }
                    sb.Append(']');
                    continue;
                }

                if (c == '-' && !inRange)
                {
                    if (hasElement && i + 1 < xsdPattern.Length && xsdPattern[i + 1] == '[')
                    {
                        charClassDepth++;
                        hasElement = false;
                        prevWasAtom = false;
                        inRange = false;
                        sb.Append("-[");
                        i++;
                        if (i + 1 < xsdPattern.Length && xsdPattern[i + 1] == '^')
                        {
                            sb.Append('^');
                            i++;
                        }
                        continue;
                    }

                    if (prevWasAtom && i + 1 < xsdPattern.Length && xsdPattern[i + 1] != ']')
                    {
                        inRange = true;
                        prevWasAtom = false;
                        sb.Append('-');
                        continue;
                    }

                    hasElement = true;
                    prevWasAtom = true;
                    sb.Append('-');
                    continue;
                }

                hasElement = true;
                if (inRange)
                {
                    inRange = false;
                    prevWasAtom = false;
                }
                else
                {
                    prevWasAtom = true;
                }
                sb.Append(c);
                continue;
            }

            if (c == '[')
            {
                charClassDepth = 1;
                hasElement = false;
                prevWasAtom = false;
                inRange = false;
                expectingClosingBracket = false;
                sb.Append('[');
                if (i + 1 < xsdPattern.Length && xsdPattern[i + 1] == '^')
                {
                    sb.Append('^');
                    i++;
                }
                continue;
            }

            if (c == '(' && i + 1 < xsdPattern.Length && xsdPattern[i + 1] == '?')
            {
                throw new XmlSchemaException(
                    $"Unsupported '(?' group construct in XSD xs:pattern '{xsdPattern}'.",
                    XmlSchemaErrorCode.SchemaCompileError);
            }

            if (c == '.')
            {
                // XSD '.' matches any char except \r and \n.
                sb.Append(@"[^\r\n]");
                continue;
            }

            if (c is '^' or '$')
            {
                // In XSD 1.0 regex, ^ and $ outside [...] are literal characters (anchoring is always implicit).
                sb.Append('\\').Append(c);
                continue;
            }

            sb.Append(c);
        }

        if (charClassDepth != 0)
        {
            throw new XmlSchemaException(
                $"Unterminated character class in XSD xs:pattern '{xsdPattern}'.",
                XmlSchemaErrorCode.SchemaCompileError);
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

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private struct RegexGroupFrame
    {
        public long CompletedBranchesSum;
        public long BranchSum;
        public long LastAtom;
    }

    private static void ValidateUnsupportedConstructsAndQuantifiers(string xsdPattern)
    {
        int charClassDepth = 0;
        bool hasElement = false;
        bool prevWasAtom = false;
        bool inRange = false;
        bool expectingClosingBracket = false;
        var groupStack = new List<RegexGroupFrame>(4) { default };

        for (int i = 0; i < xsdPattern.Length; i++)
        {
            char c = xsdPattern[i];
            bool inCharClass = charClassDepth > 0;

            if (inCharClass && expectingClosingBracket)
            {
                if (c != ']')
                {
                    throw new XmlSchemaException(
                        $"Invalid character class subtraction in XSD xs:pattern '{xsdPattern}'.",
                        XmlSchemaErrorCode.SchemaCompileError);
                }

                charClassDepth--;
                if (charClassDepth == 0)
                {
                    expectingClosingBracket = false;
                    RecordSchemaRegexAtom(groupStack, 1L, xsdPattern);
                }
                continue;
            }

            if (c == '\\')
            {
                if (i + 1 >= xsdPattern.Length)
                {
                    throw new XmlSchemaException(
                        $"Trailing escape in XSD xs:pattern '{xsdPattern}'.",
                        XmlSchemaErrorCode.SchemaCompileError);
                }

                char next = xsdPattern[++i];
                if (!inCharClass && next is >= '1' and <= '9')
                {
                    throw new XmlSchemaException(
                        $"Backreferences are not supported in XSD xs:pattern '{xsdPattern}'.",
                        XmlSchemaErrorCode.SchemaCompileError);
                }

                bool isMultiCharEscape = next is 'i' or 'I' or 'c' or 'C' or 's' or 'S' or 'd' or 'D' or 'w' or 'W' or 'p' or 'P';
                if (next is 'p' or 'P' && i + 1 < xsdPattern.Length && xsdPattern[i + 1] == '{')
                {
                    int close = xsdPattern.AsSpan(i + 1).IndexOf('}');
                    if (close < 0)
                    {
                        throw new XmlSchemaException(
                            $"Unterminated Unicode property escape in xs:pattern '{xsdPattern}'.",
                            XmlSchemaErrorCode.SchemaCompileError);
                    }
                    i += close + 1;
                }

                if (inCharClass)
                {
                    hasElement = true;
                    if (inRange)
                    {
                        inRange = false;
                        prevWasAtom = false;
                    }
                    else
                    {
                        prevWasAtom = !isMultiCharEscape;
                    }
                }
                else
                {
                    RecordSchemaRegexAtom(groupStack, 1L, xsdPattern);
                }
                continue;
            }

            if (inCharClass)
            {
                if (c == '[')
                {
                    throw new XmlSchemaException(
                        $"Unescaped '[' inside character class in XSD xs:pattern '{xsdPattern}'.",
                        XmlSchemaErrorCode.SchemaCompileError);
                }

                if (c == ']')
                {
                    if (!hasElement || inRange)
                    {
                        throw new XmlSchemaException(
                            $"Invalid empty or incomplete character class in XSD xs:pattern '{xsdPattern}'.",
                            XmlSchemaErrorCode.SchemaCompileError);
                    }

                    charClassDepth--;
                    if (charClassDepth > 0)
                    {
                        expectingClosingBracket = true;
                    }
                    else
                    {
                        hasElement = false;
                        prevWasAtom = false;
                        inRange = false;
                        RecordSchemaRegexAtom(groupStack, 1L, xsdPattern);
                    }
                    continue;
                }

                if (c == '-' && !inRange)
                {
                    if (hasElement && i + 1 < xsdPattern.Length && xsdPattern[i + 1] == '[')
                    {
                        charClassDepth++;
                        hasElement = false;
                        prevWasAtom = false;
                        inRange = false;
                        i++;
                        if (i + 1 < xsdPattern.Length && xsdPattern[i + 1] == '^')
                            i++;
                        continue;
                    }

                    if (prevWasAtom && i + 1 < xsdPattern.Length && xsdPattern[i + 1] != ']')
                    {
                        inRange = true;
                        prevWasAtom = false;
                        continue;
                    }

                    hasElement = true;
                    prevWasAtom = true;
                    continue;
                }

                hasElement = true;
                if (inRange)
                {
                    inRange = false;
                    prevWasAtom = false;
                }
                else
                {
                    prevWasAtom = true;
                }
                continue;
            }

            if (c == '[')
            {
                charClassDepth = 1;
                hasElement = false;
                prevWasAtom = false;
                inRange = false;
                expectingClosingBracket = false;
                if (i + 1 < xsdPattern.Length && xsdPattern[i + 1] == '^')
                    i++;
                continue;
            }

            if (c == '(')
            {
                if (i + 1 < xsdPattern.Length && xsdPattern[i + 1] == '?')
                {
                    throw new XmlSchemaException(
                        $"Unsupported '(?' group construct in XSD xs:pattern '{xsdPattern}'.",
                        XmlSchemaErrorCode.SchemaCompileError);
                }

                groupStack.Add(default);
                continue;
            }

            if (c == ')')
            {
                if (groupStack.Count <= 1)
                {
                    throw new XmlSchemaException(
                        $"Unbalanced ')' in XSD xs:pattern '{xsdPattern}'.",
                        XmlSchemaErrorCode.SchemaCompileError);
                }

                RegexGroupFrame closed = groupStack[^1];
                groupStack.RemoveAt(groupStack.Count - 1);
                long groupCost = Math.Max(1L, SaturatingAdd(closed.CompletedBranchesSum, closed.BranchSum));
                RecordSchemaRegexAtom(groupStack, groupCost, xsdPattern);
                continue;
            }

            if (c == '|')
            {
                RegexGroupFrame current = groupStack[^1];
                current.CompletedBranchesSum = SaturatingAdd(current.CompletedBranchesSum, current.BranchSum);
                current.BranchSum = 0;
                current.LastAtom = 0;
                groupStack[^1] = current;
                continue;
            }

            if (c is '?' or '*' or '+')
                continue;

            if (c == '{')
            {
                int pos = i + 1;
                if (TryParseQuantifierBound(xsdPattern, ref pos, out long minBound))
                {
                    bool exceeded = minBound > MaxQuantifierBound;
                    long effectiveBound = minBound;
                    if (pos < xsdPattern.Length && xsdPattern[pos] == ',')
                    {
                        pos++;
                        if (pos < xsdPattern.Length && xsdPattern[pos] != '}')
                        {
                            if (!TryParseQuantifierBound(xsdPattern, ref pos, out long maxBound))
                            {
                                RecordSchemaRegexAtom(groupStack, 1L, xsdPattern);
                                continue;
                            }
                            if (maxBound > MaxQuantifierBound)
                                exceeded = true;
                            if (maxBound > effectiveBound)
                                effectiveBound = maxBound;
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

                        ApplySchemaRegexQuantifier(groupStack, Math.Max(1L, effectiveBound), xsdPattern);
                        i = pos;
                        continue;
                    }
                }
            }

            RecordSchemaRegexAtom(groupStack, 1L, xsdPattern);
        }

        if (charClassDepth != 0 || groupStack.Count != 1)
        {
            throw new XmlSchemaException(
                $"Unterminated character class or group in XSD xs:pattern '{xsdPattern}'.",
                XmlSchemaErrorCode.SchemaCompileError);
        }
    }

    private static void RecordSchemaRegexAtom(List<RegexGroupFrame> groupStack, long atomCost, string xsdPattern)
    {
        RegexGroupFrame frame = groupStack[^1];
        frame.LastAtom = atomCost;
        frame.BranchSum = SaturatingAdd(frame.BranchSum, atomCost);
        if (SaturatingAdd(frame.CompletedBranchesSum, frame.BranchSum) > MaxQuantifierBound)
        {
            throw new XmlSchemaException(
                string.Create(CultureInfo.InvariantCulture, $"XSD xs:pattern effective repetition count exceeds maximum ({MaxQuantifierBound}) in '{xsdPattern}'."),
                XmlSchemaErrorCode.SchemaCompileError);
        }
        groupStack[^1] = frame;
    }

    private static void ApplySchemaRegexQuantifier(List<RegexGroupFrame> groupStack, long bound, string xsdPattern)
    {
        RegexGroupFrame frame = groupStack[^1];
        long prevAtom = frame.LastAtom > 0 ? frame.LastAtom : 1L;
        long multiplied = SaturatingMultiply(prevAtom, bound);
        long baseWithoutPrev = frame.LastAtom > 0 ? frame.BranchSum - frame.LastAtom : frame.BranchSum;
        long newBranchSum = SaturatingAdd(baseWithoutPrev, multiplied);
        if (multiplied > MaxQuantifierBound || SaturatingAdd(frame.CompletedBranchesSum, newBranchSum) > MaxQuantifierBound)
        {
            throw new XmlSchemaException(
                string.Create(CultureInfo.InvariantCulture, $"XSD xs:pattern nested quantifier repetition count exceeds maximum ({MaxQuantifierBound}) in '{xsdPattern}'."),
                XmlSchemaErrorCode.SchemaCompileError);
        }

        frame.LastAtom = multiplied;
        frame.BranchSum = newBranchSum;
        groupStack[^1] = frame;
    }

    private static long SaturatingAdd(long a, long b)
    {
        if (a > MaxQuantifierBound || b > MaxQuantifierBound)
            return MaxQuantifierBound + 1L;
        long sum = a + b;
        return sum > MaxQuantifierBound ? MaxQuantifierBound + 1L : sum;
    }

    private static long SaturatingMultiply(long a, long b)
    {
        if (a <= 0 || b <= 0)
            return 0;
        if (a > MaxQuantifierBound || b > MaxQuantifierBound || a > MaxQuantifierBound / b)
            return MaxQuantifierBound + 1L;
        return a * b;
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
