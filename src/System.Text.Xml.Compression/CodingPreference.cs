namespace System.Text.Xml.Compression;

// RFC 9110 sections 12.4.2 and 12.5.3. Compare one stored representation
// with identity. Other encodings belong to the host, not this snapshot.
internal static class CodingPreference
{
    internal static bool TrySelect(string? acceptEncoding, string? candidate, out string? coding)
    {
        coding = null;
        int wildcard = -1, identity = -1, stored = -1;
        ReadOnlySpan<char> header = acceptEncoding;
        foreach (Range range in header.Split(','))
        {
            ReadOnlySpan<char> token = header[range].Trim(" \t");
            if (token.IsEmpty) continue;
            int separator = token.IndexOf(';');
            int quality = 1000;
            if (separator >= 0)
            {
                ReadOnlySpan<char> weight = token[(separator + 1)..].Trim(" \t");
                if (!TryWeight(weight, out quality)) return false;
                token = token[..separator].TrimEnd(" \t");
            }

            if (token is "*") wildcard = Combine(wildcard, quality);
            else if (token.Equals("identity", StringComparison.OrdinalIgnoreCase)) identity = Combine(identity, quality);
            else if (candidate is not null && token.Equals(candidate, StringComparison.OrdinalIgnoreCase))
                stored = Combine(stored, quality);
        }

        // dcz requires explicit opt-in and the exact advertised dictionary.
        if (stored < 0 && string.Equals(candidate, "zstd", StringComparison.Ordinal)) stored = wildcard;
        if (stored > 0 && stored >= identity)
        {
            coding = candidate;
            return true;
        }
        return identity > 0 || (identity < 0 && wildcard != 0);
    }

    private static int Combine(int previous, int next) => previous < 0 ? next : Math.Min(previous, next);

    private static bool TryWeight(ReadOnlySpan<char> weight, out int value)
    {
        value = 0;
        if (weight.Length is < 3 or > 7 || !weight.StartsWith("q=", StringComparison.OrdinalIgnoreCase) ||
            weight[2] is not ('0' or '1')) return false;
        if (weight[2] == '1') value = 1000;
        if (weight.Length == 3) return true;
        if (weight[3] != '.') return false;
        int factor = 100;
        foreach (char digit in weight[4..])
        {
            if (!char.IsAsciiDigit(digit)) return false;
            value += (digit - '0') * factor;
            factor /= 10;
        }
        return value <= 1000;
    }
}
