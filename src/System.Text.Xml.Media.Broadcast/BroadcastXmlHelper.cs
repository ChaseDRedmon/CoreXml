using System.Globalization;
using System.Text;

namespace System.Text.Xml.Media.Broadcast;

internal static class BroadcastXmlHelper
{
    public static Utf8XmlReader CreateReader(ReadOnlySpan<byte> utf8Xml, BroadcastOptions opts)
    {
        if (utf8Xml.Length > opts.MaxDocumentBytes)
            throw new BroadcastException("BCAST_DOC_TOO_LARGE", string.Create(CultureInfo.InvariantCulture, $"Document length {utf8Xml.Length} exceeds MaxDocumentBytes ({opts.MaxDocumentBytes})."));

        return new Utf8XmlReader(utf8Xml, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            SkipComments = true,
            SkipProcessingInstructions = true,
            SkipWhitespace = true,
            MaxDepth = Math.Max(1, opts.MaxDepth),
            MaxAttributes = Math.Max(1, opts.MaxAttributesPerElement),
        }));
    }

    public static Utf8XmlWriter CreateWriter(System.Buffers.IBufferWriter<byte> destination) =>
        new(destination, maxDepth: 64, maxNameLength: 256, maxAttributes: 128, maxDocumentBytes: 64 * 1024 * 1024, namespaceMode: true, lexicalMode: true);

    public static bool MoveToRoot(ref Utf8XmlReader reader, ReadOnlySpan<byte> expectedLocal)
    {
        while (reader.Read() && reader.TokenType != XmlTokenType.StartElement) { }
        return reader.TokenType == XmlTokenType.StartElement && reader.LocalNameSpan.SequenceEqual(expectedLocal);
    }

    public static bool ReadAttrs(ref Utf8XmlReader reader, Utf8XmlNamespaceResolver ns, List<(string Local, string Value)> attrs, int maxAttrs)
    {
        attrs.Clear();
        int count = 0;
        bool hasCurrent = reader.Read();
        while (hasCurrent && reader.TokenType == XmlTokenType.Attribute)
        {
            count++;
            if (count > maxAttrs)
                throw new BroadcastException("BCAST_LIMIT_ATTRIBUTES", string.Create(CultureInfo.InvariantCulture, $"Element attribute count exceeds limit ({maxAttrs})."));

            ReadOnlySpan<byte> prefix = reader.PrefixSpan;
            ReadOnlySpan<byte> local = reader.LocalNameSpan;
            if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(prefix, local, out ReadOnlySpan<byte> dp))
            {
                _ = ns.DeclareAttributeValue(dp, ref reader);
            }
            else
            {
                string key = prefix.IsEmpty ? Encoding.UTF8.GetString(local) : $"{Encoding.UTF8.GetString(prefix)}:{Encoding.UTF8.GetString(local)}";
                attrs.Add((key, reader.GetString()));
            }
            hasCurrent = reader.Read();
        }
        return hasCurrent;
    }

    public static string ReadElementTextAfterAttrs(ref Utf8XmlReader reader, ref bool hasCurrent)
    {
        var sb = new StringBuilder();
        int depth = 1;
        while (depth > 0 && hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.StartElement) depth++;
            else if (reader.TokenType == XmlTokenType.EndElement) depth--;
            else if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
                sb.Append(reader.GetString());
            hasCurrent = reader.Read();
        }
        return sb.ToString();
    }

    public static void SkipBodyAfterAttrs(ref Utf8XmlReader reader, ref bool hasCurrent)
    {
        int depth = 1;
        while (depth > 0 && hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.StartElement) depth++;
            else if (reader.TokenType == XmlTokenType.EndElement) depth--;
            hasCurrent = reader.Read();
        }
    }

    public static string? FindAttr(List<(string Local, string Value)> attrs, string name)
    {
        for (int i = 0; i < attrs.Count; i++)
        {
            if (string.Equals(attrs[i].Local, name, StringComparison.Ordinal))
                return attrs[i].Value;
        }
        return null;
    }

    public static string LookupNs(Utf8XmlNamespaceResolver ns, ReadOnlySpan<byte> prefix, string fallback) =>
        ns.TryLookupNamespace(prefix, isAttribute: false, out ReadOnlySpan<byte> uri) && !uri.IsEmpty
            ? Encoding.UTF8.GetString(uri)
            : fallback;

    public static DateTimeOffset? ParseOptionalDateTimeOffset(string? v)
    {
        if (string.IsNullOrEmpty(v))
            return null;

        ReadOnlySpan<char> trimmed = v.AsSpan().Trim(" \t\r\n");
        if (!XmlScalar.TryParseDateTimeOffset(trimmed, out DateTimeOffset dto))
            return null;

        // Preserve AssumeUniversal | AdjustToUniversal semantics across host timezones.
        bool hasZone = trimmed[^1] is 'Z' or 'z' ||
            (trimmed.Length >= 6 && trimmed[^6] is '+' or '-' && trimmed[^3] == ':');
        return hasZone
            ? dto.ToUniversalTime()
            : new DateTimeOffset(DateTime.SpecifyKind(dto.DateTime, DateTimeKind.Utc));
    }

    public static string FormatTimestamp(DateTimeOffset dto) =>
        dto.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);

    public static int? ParseOptionalInt(string? v) =>
        !string.IsNullOrWhiteSpace(v) && int.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int r)
            ? r
            : null;
}
