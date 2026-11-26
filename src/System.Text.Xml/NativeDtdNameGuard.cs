namespace System.Text.Xml;

/// <summary>A finite check of an already native-parsed internal subset, never a DTD parser.</summary>
internal static class NativeDtdNameGuard
{
    internal static bool HasColonName(ReadOnlySpan<char> subset)
    {
        // ponytail: deliberately narrow grammar; extend only with separately reviewed forms.
        // Even opaque literals/comments/PI containing '%' decline the whole subset.
        if (subset.Length > 64 * 1024 || subset.Contains('%')) return false;
        bool colon = false;
        while (true)
        {
            Space(ref subset);
            if (subset.IsEmpty) return colon;
            if (Take(ref subset, "<!--"))
            {
                if (!Through(ref subset, "-->")) return false;
                continue;
            }
            if (Take(ref subset, "<?"))
            {
                if (!Through(ref subset, "?>")) return false;
                continue;
            }

            bool entity = Take(ref subset, "<!ENTITY");
            bool notation = !entity && Take(ref subset, "<!NOTATION");
            bool element = !entity && !notation && Take(ref subset, "<!ELEMENT");
            bool attlist = !entity && !notation && !element && Take(ref subset, "<!ATTLIST");
            if (!(entity || notation || element || attlist) || !Space(ref subset)) return false;

            // Native parsing established XML Name grammar. This only finds the complete
            // whitespace-delimited token, without imposing a second name admission rule.
            int end = 0;
            while (end < subset.Length && !IsSpace(subset[end]) && subset[end] != '>') end++;
            if (end == 0) return false;
            if (entity || notation) colon |= subset[..end].Contains(':');
            subset = subset[end..];
            bool separated = Space(ref subset);
            if (entity)
            {
                // Only internal general entities with one opaque quoted replacement.
                if (!separated || !Literal(ref subset)) return false;
            }
            else if (notation)
            {
                if (!separated) return false;
                if (Take(ref subset, "SYSTEM"))
                {
                    if (!Space(ref subset) || !Literal(ref subset)) return false;
                }
                else if (Take(ref subset, "PUBLIC"))
                {
                    if (!Space(ref subset) || !Literal(ref subset)) return false;
                    if (Space(ref subset) && !subset.IsEmpty && subset[0] is '\'' or '"')
                        if (!Literal(ref subset)) return false;
                }
                else return false;
            }
            else if (element)
            {
                if (!separated || !(Take(ref subset, "EMPTY") || Take(ref subset, "ANY"))) return false;
            }
            // Only empty ATTLIST declarations are admitted. Content models, attribute
            // definitions and external entity declarations deliberately stay native.
            Space(ref subset);
            if (!Take(ref subset, ">")) return false;
        }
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
