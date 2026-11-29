namespace XmlTools.Shared.HistoricalNativeReader;

/// <summary>A finite check of an already native-parsed internal subset, never a DTD parser.</summary>
internal static class NativeDtdNameGuard
{
    internal static string? GetNameError(ReadOnlySpan<char> subset)
    {
        // ponytail: deliberately narrow grammar; extend only with separately reviewed forms.
        // Even opaque literals/comments/PI containing '%' decline the whole subset.
        if (subset.Length > 64 * 1024 || subset.Contains('%')) return null;
        bool colon = false;
        bool referenceColon = false;
        bool attributeNotationColon = false;
        bool externalPredefined = false;
        bool invalidPredefinedReplacement = false;
        bool entityReferenceColon = false;
        while (true)
        {
            Space(ref subset);
            if (subset.IsEmpty)
            {
                if (colon) return "DTD entity and notation declaration names must not contain a colon.";
                if (referenceColon) return "DTD unparsed entity notation references must not contain a colon.";
                if (attributeNotationColon) return "DTD NOTATION attribute type names must not contain a colon.";
                if (externalPredefined) return "Predefined general entities must be internal.";
                if (invalidPredefinedReplacement) return "Invalid literal replacement for a predefined general entity.";
                return entityReferenceColon ? "DTD entity reference names must not contain a colon." : null;
            }
            if (Take(ref subset, "<!--"))
            {
                if (!Through(ref subset, "-->")) return null;
                continue;
            }
            if (Take(ref subset, "<?"))
            {
                if (!Through(ref subset, "?>")) return null;
                continue;
            }

            bool entity = Take(ref subset, "<!ENTITY");
            bool notation = !entity && Take(ref subset, "<!NOTATION");
            bool element = !entity && !notation && Take(ref subset, "<!ELEMENT");
            bool attlist = !entity && !notation && !element && Take(ref subset, "<!ATTLIST");
            if (!(entity || notation || element || attlist) || !Space(ref subset)) return null;

            // Native parsing established XML Name grammar. This only finds the complete
            // whitespace-delimited token, without imposing a second name admission rule.
            var beforeName = subset;
            if (!Name(ref subset, out bool nameColon)) return null;
            var name = beforeName[..(beforeName.Length - subset.Length)];
            if (entity || notation) colon |= nameColon;
            bool separated = Space(ref subset);
            if (entity)
            {
                if (!separated) return null;
                if (!subset.IsEmpty && subset[0] is '\'' or '"')
                {
                    if (!Literal(ref subset, out var value) ||
                        !EntityReferences(value, ref entityReferenceColon)) return null;
                    char expected = name switch
                    {
                        "lt" => '<',
                        "amp" => '&',
                        "gt" => '>',
                        "apos" => '\'',
                        "quot" => '"',
                        _ => '\0'
                    };
                    if (expected != '\0' && !invalidPredefinedReplacement)
                        invalidPredefinedReplacement = !PredefinedReplacement(value, expected);
                }
                else
                {
                    // ExternalID [75]; unlike NOTATION, PUBLIC requires a system literal.
                    if (!ExternalId(ref subset, systemRequired: true)) return null;
                    // XML §4.6 applies to the declaration, not only the winning binding.
                    externalPredefined |= name is "lt" or "gt" or "amp" or "apos" or "quot";
                    if (Space(ref subset) && Take(ref subset, "NDATA"))
                    {
                        if (!Space(ref subset) || !Name(ref subset, out bool notationColon)) return null;
                        referenceColon |= notationColon;
                    }
                }
            }
            else if (notation)
            {
                if (!separated || !ExternalId(ref subset, systemRequired: false)) return null;
            }
            else if (element)
            {
                if (!separated || !ContentModel(ref subset)) return null;
            }
            else if (attlist)
            {
                // Native parsing owns Name syntax, default-value constraints and validity.
                // Only NOTATION alternatives are Names; enumeration Nmtokens may contain colons.
                while (!subset.IsEmpty && subset[0] != '>')
                {
                    if (!separated || !Name(ref subset, out _) || !Space(ref subset)) return null;
                    if (Take(ref subset, "NOTATION"))
                    {
                        if (!Space(ref subset) || !Alternatives(ref subset, out bool alternativeColon)) return null;
                        attributeNotationColon |= alternativeColon;
                    }
                    else if (subset.StartsWith("(", StringComparison.Ordinal))
                    {
                        if (!Alternatives(ref subset, out _)) return null;
                    }
                    else
                    {
                        int end = 0;
                        while (end < subset.Length && !IsSpace(subset[end]) && subset[end] != '>') end++;
                        ReadOnlySpan<char> type = subset[..end];
                        if (!(type.SequenceEqual("CDATA") || type.SequenceEqual("ID") ||
                            type.SequenceEqual("IDREF") || type.SequenceEqual("IDREFS") ||
                            type.SequenceEqual("ENTITY") || type.SequenceEqual("ENTITIES") ||
                            type.SequenceEqual("NMTOKEN") || type.SequenceEqual("NMTOKENS"))) return null;
                        subset = subset[end..];
                    }
                    if (!Space(ref subset)) return null;
                    if (!(Take(ref subset, "#IMPLIED") || Take(ref subset, "#REQUIRED")))
                    {
                        if (Take(ref subset, "#FIXED") && !Space(ref subset)) return null;
                        if (!Literal(ref subset, out var value) ||
                            !EntityReferences(value, ref entityReferenceColon)) return null;
                    }
                    separated = Space(ref subset);
                }
            }
            Space(ref subset);
            if (!Take(ref subset, ">")) return null;
        }
    }

    private static bool PredefinedReplacement(ReadOnlySpan<char> value, char expected)
    {
        // EntityValue decodes raw CharRefs once. General references bypass that
        // processing and cannot match either allowed form; never look them up.
        if (!ReplacementUnit(ref value, out char unit)) return false;
        if (unit == expected && expected is not ('<' or '&')) return value.IsEmpty;
        if (unit != '&' || !ReplacementUnit(ref value, out unit) || unit != '#' ||
            !ReplacementUnit(ref value, out unit)) return false;
        int radix = 10;
        if (unit == 'x')
        {
            radix = 16;
            if (!ReplacementUnit(ref value, out unit)) return false;
        }
        int number = 0;
        bool digits = false;
        while (true)
        {
            if (unit == ';') return digits && number == expected && value.IsEmpty;
            int digit = ReferenceDigit(unit, radix);
            if (digit < 0 || number > (expected - digit) / radix) return false;
            number = number * radix + digit;
            digits = true;
            if (!ReplacementUnit(ref value, out unit)) return false;
        }
    }

    private static bool ReplacementUnit(ref ReadOnlySpan<char> value, out char unit)
    {
        unit = '\0';
        if (value.IsEmpty) return false;
        unit = value[0];
        value = value[1..];
        if (unit != '&') return unit <= 127;
        if (!Take(ref value, "#")) return false;
        int radix = Take(ref value, "x") ? 16 : 10;
        int number = 0;
        bool digits = false;
        while (!value.IsEmpty)
        {
            char c = value[0];
            value = value[1..];
            if (c == ';')
            {
                unit = (char)number;
                return digits;
            }
            int digit = ReferenceDigit(c, radix);
            if (digit < 0 || number > (127 - digit) / radix) return false;
            number = number * radix + digit;
            digits = true;
        }
        return false;
    }

    private static int ReferenceDigit(char c, int radix)
    {
        if (c is >= '0' and <= '9') return c - '0';
        if (radix == 16)
        {
            if (c is >= 'A' and <= 'F') return c - 'A' + 10;
            if (c is >= 'a' and <= 'f') return c - 'a' + 10;
        }
        return -1;
    }

    private static bool ContentModel(ref ReadOnlySpan<char> text)
    {
        if (Take(ref text, "EMPTY") || Take(ref text, "ANY")) return true;
        if (!Take(ref text, "(")) return false;
        Space(ref text);
        if (Take(ref text, "#PCDATA"))
        {
            bool names = false;
            Space(ref text);
            while (Take(ref text, "|"))
            {
                names = true;
                Space(ref text);
                if (!AlternativeToken(ref text, out _)) return false;
                Space(ref text);
            }
            if (!Take(ref text, ")")) return false;
            bool star = Take(ref text, "*");
            return !names || star;
        }

        // XML 1.0 [47]–[50]: fixed storage includes the already consumed outer group.
        // Native parsing owns Name syntax and validity, including particle QNames.
        Span<char> separators = stackalloc char[64];
        int depth = 1;
        separators[0] = '\0';
        bool particle = true;
        while (true)
        {
            if (particle)
            {
                Space(ref text);
                if (Take(ref text, "("))
                {
                    if (depth == separators.Length) return false;
                    separators[depth++] = '\0';
                    continue;
                }
                if (!AlternativeToken(ref text, out _)) return false;
                Occurrence(ref text);
                particle = false;
            }
            Space(ref text);
            if (Take(ref text, ")"))
            {
                Occurrence(ref text);
                if (--depth == 0) return true;
                continue;
            }
            if (text.IsEmpty || text[0] is not (',' or '|')) return false;
            char separator = text[0];
            if (separators[depth - 1] != '\0' && separators[depth - 1] != separator) return false;
            separators[depth - 1] = separator;
            text = text[1..];
            particle = true;
        }
    }

    private static void Occurrence(ref ReadOnlySpan<char> text)
    {
        // No intervening S and at most one indicator; callers reject any remainder.
        if (!text.IsEmpty && text[0] is '?' or '*' or '+') text = text[1..];
    }

    private static bool AlternativeToken(ref ReadOnlySpan<char> text, out bool colon)
    {
        int end = 0;
        // Native parsing owns the full Unicode Name/Nmtoken grammar. Only scan token
        // characters here; never cross quotes, markup or list delimiters on malformed input.
        while (end < text.Length && (text[end] >= '\u0080' ||
            char.IsAsciiLetterOrDigit(text[end]) || text[end] is '_' or ':' or '-' or '.')) end++;
        colon = text[..end].Contains(':');
        text = text[end..];
        return end != 0;
    }

    private static bool Alternatives(ref ReadOnlySpan<char> text, out bool colon)
    {
        colon = false;
        if (!Take(ref text, "(")) return false;
        while (true)
        {
            Space(ref text);
            if (!AlternativeToken(ref text, out bool tokenColon)) return false;
            colon |= tokenColon;
            Space(ref text);
            if (Take(ref text, ")")) return true;
            if (!Take(ref text, "|")) return false;
        }
    }

    private static bool Name(ref ReadOnlySpan<char> text, out bool colon)
    {
        int end = 0;
        while (end < text.Length && !IsSpace(text[end]) && text[end] != '>') end++;
        colon = text[..end].Contains(':');
        text = text[end..];
        return end != 0;
    }

    private static bool ExternalId(ref ReadOnlySpan<char> text, bool systemRequired)
    {
        if (Take(ref text, "SYSTEM")) return Space(ref text) && Literal(ref text);
        if (!Take(ref text, "PUBLIC") || !Space(ref text) || !Literal(ref text)) return false;
        // Do not consume trailing S here: external entities may have S NDATA.
        ReadOnlySpan<char> rest = text;
        bool separated = Space(ref rest);
        if (separated && !rest.IsEmpty && rest[0] is '\'' or '"')
        {
            if (!Literal(ref rest)) return false;
            text = rest;
            return true;
        }
        return !systemRequired;
    }

    private static bool IsSpace(char c) => c is ' ' or '\t' or '\r' or '\n';

    private static bool Space(ref ReadOnlySpan<char> text)
    {
        int count = 0;
        while (count < text.Length && IsSpace(text[count])) count++;
        text = text[count..];
        return count != 0;
    }

    private static bool Take(ref ReadOnlySpan<char> text, ReadOnlySpan<char> token)
    {
        if (!text.StartsWith(token, StringComparison.Ordinal)) return false;
        text = text[token.Length..];
        return true;
    }

    private static bool Through(ref ReadOnlySpan<char> text, ReadOnlySpan<char> terminator)
    {
        int end = text.IndexOf(terminator, StringComparison.Ordinal);
        if (end < 0) return false;
        text = text[(end + terminator.Length)..];
        return true;
    }

    private static bool EntityReferences(ReadOnlySpan<char> value, ref bool colon)
    {
        // XML [9]/[10] contain [67] Reference: [68] EntityRef or [66] CharRef.
        // Native parsing owns syntax. Traverse raw source units only, never decoded text.
        while (true)
        {
            int amp = value.IndexOf('&');
            if (amp < 0) return true;
            value = value[(amp + 1)..];
            int end = value.IndexOfAny('&', ';');
            if (end <= 0 || value[end] != ';') return false;
            if (value[0] != '#') colon |= value[..end].Contains(':');
            value = value[(end + 1)..];
        }
    }

    private static bool Literal(ref ReadOnlySpan<char> text) => Literal(ref text, out _);

    private static bool Literal(ref ReadOnlySpan<char> text, out ReadOnlySpan<char> value)
    {
        value = default;
        if (text.IsEmpty || text[0] is not ('\'' or '"')) return false;
        char quote = text[0];
        text = text[1..];
        int end = text.IndexOf(quote);
        if (end < 0) return false;
        value = text[..end];
        text = text[(end + 1)..];
        return true;
    }
}
