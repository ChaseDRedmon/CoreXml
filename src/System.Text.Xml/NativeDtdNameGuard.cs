namespace System.Text.Xml;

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
        while (true)
        {
            Space(ref subset);
            if (subset.IsEmpty)
            {
                if (colon) return "DTD entity and notation declaration names must not contain a colon.";
                if (referenceColon) return "DTD unparsed entity notation references must not contain a colon.";
                return attributeNotationColon ? "DTD NOTATION attribute type names must not contain a colon." : null;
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
            if (!Name(ref subset, out bool nameColon)) return null;
            if (entity || notation) colon |= nameColon;
            bool separated = Space(ref subset);
            if (entity)
            {
                if (!separated) return null;
                if (!subset.IsEmpty && subset[0] is '\'' or '"')
                {
                    if (!Literal(ref subset)) return null;
                }
                else
                {
                    // ExternalID [75]; unlike NOTATION, PUBLIC requires a system literal.
                    if (!ExternalId(ref subset, systemRequired: true)) return null;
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
                if (!separated || !(Take(ref subset, "EMPTY") || Take(ref subset, "ANY"))) return null;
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
                        if (!Literal(ref subset)) return null;
                    }
                    separated = Space(ref subset);
                }
            }
            Space(ref subset);
            if (!Take(ref subset, ">")) return null;
        }
    }

    private static bool Alternatives(ref ReadOnlySpan<char> text, out bool colon)
    {
        colon = false;
        if (!Take(ref text, "(")) return false;
        while (true)
        {
            Space(ref text);
            int end = 0;
            // Native parsing owns the full Unicode Name/Nmtoken grammar. Only scan token
            // characters here; never cross quotes, markup or list delimiters on malformed input.
            while (end < text.Length && (text[end] >= '\u0080' ||
                char.IsAsciiLetterOrDigit(text[end]) || text[end] is '_' or ':' or '-' or '.')) end++;
            if (end == 0) return false;
            colon |= text[..end].Contains(':');
            text = text[end..];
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

    private static bool Literal(ref ReadOnlySpan<char> text)
    {
        if (text.IsEmpty || text[0] is not ('\'' or '"')) return false;
        char quote = text[0];
        text = text[1..];
        int end = text.IndexOf(quote);
        if (end < 0) return false;
        text = text[(end + 1)..];
        return true;
    }
}
