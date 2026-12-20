using System.Text.Xml.Trivia;

namespace System.Text.Xml.Localization;

internal static class LocalizationXmlHelper
{
    internal static string DetectNewline(XmlTriviaDocument document)
    {
        ReadOnlySpan<byte> bytes = document.SourceUtf8.Span;
        int idx = bytes.IndexOf((byte)'\n');
        return idx > 0 && bytes[idx - 1] == (byte)'\r' ? "\r\n" : "\n";
    }

    internal static string DetectLeadingLineBreakAndIndent(XmlTriviaElement anchor, string newline, string defaultIndent = "  ")
    {
        XmlTriviaElement? parent = anchor.Parent;
        if (parent is not null)
        {
            ReadOnlySpan<byte> src = anchor.OwnerDocument.SourceUtf8.Span;
            IReadOnlyList<XmlTriviaNode> children = parent.Children;
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i].FullSpan.Start == anchor.FullSpan.Start)
                {
                    if (i > 0 && children[i - 1].Kind == XmlTriviaNodeKind.Whitespace)
                    {
                        string ws = children[i - 1].FullSpan.DecodeUtf8(src);
                        int lastNl = ws.AsSpan().LastIndexOf('\n');
                        if (lastNl >= 0)
                        {
                            return newline + ws[(lastNl + 1)..];
                        }
                    }

                    break;
                }
            }
        }

        return newline + defaultIndent;
    }

    internal static string GetRawInnerXml(XmlTriviaElement element)
    {
        XmlTriviaSpan contentSpan = element.ContentSpan;
        return contentSpan.IsEmpty ? string.Empty : contentSpan.DecodeUtf8(element.OwnerDocument.SourceUtf8.Span);
    }

    internal static bool IsXmlSpacePreserve(XmlTriviaElement element) =>
        string.Equals(element.GetAttribute("xml:space")?.DecodedValue, "preserve", StringComparison.Ordinal);

    internal static string EscapeXmlAttribute(string value)
    {
        var sb = new StringBuilder(value.Length + 8);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\r': sb.Append("&#xD;"); break;
                case '\n': sb.Append("&#xA;"); break;
                case '\t': sb.Append("&#x9;"); break;
                default: sb.Append(c); break;
            }
        }

        return sb.ToString();
    }

    internal static string EscapeXmlText(string value)
    {
        var sb = new StringBuilder(value.Length + 8);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '\r': sb.Append("&#xD;"); break;
                default: sb.Append(c); break;
            }
        }

        return sb.ToString();
    }

    internal static XmlTriviaElement? FindChildByLocalName(XmlTriviaElement parent, string localName)
    {
        foreach (XmlTriviaElement child in parent.Elements())
        {
            if (string.Equals(child.LocalName, localName, StringComparison.Ordinal))
            {
                return child;
            }
        }

        return null;
    }

    internal static XmlTriviaElement? FindLastChildElement(XmlTriviaElement parent)
    {
        XmlTriviaElement? last = null;
        foreach (XmlTriviaElement child in parent.Elements())
        {
            last = child;
        }

        return last;
    }

    internal static string ResolveNamespace(XmlTriviaElement root)
    {
        if (root.Prefix.Length > 0)
        {
            return root.GetAttribute("xmlns:" + root.Prefix)?.DecodedValue ?? string.Empty;
        }

        return root.GetAttribute("xmlns")?.DecodedValue ?? string.Empty;
    }

    internal static bool IsValidBcp47Tag(string? tag)
    {
        if (string.IsNullOrEmpty(tag))
        {
            return false;
        }

        ReadOnlySpan<char> span = tag.AsSpan();
        int start = 0;
        int subtagIndex = 0;
        while (start <= span.Length)
        {
            int dash = span[start..].IndexOf('-');
            ReadOnlySpan<char> part = dash < 0 ? span[start..] : span.Slice(start, dash);
            if (part.IsEmpty || part.Length > 8)
            {
                return false;
            }

            if (subtagIndex == 0)
            {
                bool isPrivateOrGrandfathered = part.Length == 1 && part[0] is 'x' or 'X' or 'i' or 'I';
                if (isPrivateOrGrandfathered)
                {
                    if (dash < 0)
                    {
                        return false;
                    }
                }
                else if (part.Length < 2 || part.Length > 8)
                {
                    return false;
                }

                for (int i = 0; i < part.Length; i++)
                {
                    if (!char.IsAsciiLetter(part[i]))
                    {
                        return false;
                    }
                }
            }
            else
            {
                for (int i = 0; i < part.Length; i++)
                {
                    if (!char.IsAsciiLetterOrDigit(part[i]))
                    {
                        return false;
                    }
                }
            }

            if (dash < 0)
            {
                return true;
            }

            start += dash + 1;
            subtagIndex++;
        }

        return false;
    }

    internal static string BuildReplacementOpenAttributes(XmlTriviaElement existingElement, bool preserveWhitespace)
    {
        var sb = new StringBuilder();
        bool sawXmlSpace = false;
        IReadOnlyList<XmlTriviaAttribute> attrs = existingElement.Attributes;
        for (int i = 0; i < attrs.Count; i++)
        {
            XmlTriviaAttribute attr = attrs[i];
            if (string.Equals(attr.Name, "xml:space", StringComparison.Ordinal))
            {
                sawXmlSpace = true;
                if (preserveWhitespace)
                {
                    sb.Append(" xml:space=\"preserve\"");
                    continue;
                }
            }

            sb.Append(' ');
            sb.Append(attr.Name);
            sb.Append('=');
            sb.Append(attr.QuoteChar);
            sb.Append(EscapeXmlAttributeForQuote(attr.DecodedValue, attr.QuoteChar));
            sb.Append(attr.QuoteChar);
        }

        if (preserveWhitespace && !sawXmlSpace)
        {
            sb.Append(" xml:space=\"preserve\"");
        }

        return sb.ToString();
    }

    private static string EscapeXmlAttributeForQuote(string value, char quoteChar)
    {
        var sb = new StringBuilder(value.Length + 8);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"' when quoteChar == '"': sb.Append("&quot;"); break;
                case '\'' when quoteChar == '\'': sb.Append("&apos;"); break;
                case '\r': sb.Append("&#xD;"); break;
                case '\n': sb.Append("&#xA;"); break;
                case '\t': sb.Append("&#x9;"); break;
                default: sb.Append(c); break;
            }
        }

        return sb.ToString();
    }
}
