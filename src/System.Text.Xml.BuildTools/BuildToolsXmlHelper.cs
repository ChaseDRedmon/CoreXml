using System.Globalization;
using System.Text.Xml.Trivia;

namespace System.Text.Xml.BuildTools;

internal static class BuildToolsXmlHelper
{
    internal static string DetectNewline(XmlTriviaDocument document)
    {
        ReadOnlySpan<byte> bytes = document.SourceUtf8.Span;
        int idx = bytes.IndexOf((byte)'\n');
        if (idx > 0 && bytes[idx - 1] == (byte)'\r')
        {
            return "\r\n";
        }

        return "\n";
    }

    internal static string DetectChildIndent(XmlTriviaElement anchor, string defaultIndent = "  ")
    {
        XmlTriviaElement? parent = anchor.Parent;
        if (parent is null)
        {
            return defaultIndent;
        }

        ReadOnlySpan<byte> src = anchor.OwnerDocument.SourceUtf8.Span;
        IReadOnlyList<XmlTriviaNode> children = parent.Children;
        for (int i = 0; i < children.Count; i++)
        {
            if (ReferenceEquals(children[i], anchor) || children[i].FullSpan.Start == anchor.FullSpan.Start)
            {
                if (i > 0 && children[i - 1].Kind == XmlTriviaNodeKind.Whitespace)
                {
                    return ExtractTrailingLineIndent(children[i - 1].FullSpan.Slice(src));
                }

                break;
            }
        }

        return defaultIndent;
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

    internal static string ExtractTrailingLineIndent(ReadOnlySpan<byte> ws)
    {
        int lastNl = ws.LastIndexOf((byte)'\n');
        ReadOnlySpan<byte> indent = lastNl >= 0 ? ws[(lastNl + 1)..] : ws;
        return indent.IsEmpty ? string.Empty : System.Text.Encoding.UTF8.GetString(indent);
    }

    internal static string EscapeXmlAttribute(string value, char quoteChar = '"')
    {
        var sb = new StringBuilder(value.Length + 8);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            switch (c)
            {
                case '&':
                    sb.Append("&amp;");
                    break;
                case '<':
                    sb.Append("&lt;");
                    break;
                case '>':
                    sb.Append("&gt;");
                    break;
                case '"' when quoteChar == '"':
                    sb.Append("&quot;");
                    break;
                case '\'' when quoteChar == '\'':
                    sb.Append("&apos;");
                    break;
                case '\r':
                    sb.Append("&#xD;");
                    break;
                case '\n':
                    sb.Append("&#xA;");
                    break;
                case '\t':
                    sb.Append("&#x9;");
                    break;
                default:
                    sb.Append(c);
                    break;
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
                case '&':
                    sb.Append("&amp;");
                    break;
                case '<':
                    sb.Append("&lt;");
                    break;
                case '>':
                    sb.Append("&gt;");
                    break;
                case '\r':
                    sb.Append("&#xD;");
                    break;
                default:
                    sb.Append(c);
                    break;
            }
        }

        return sb.ToString();
    }

    internal static byte[] ReadContainedFileBytes(string path, BuildPathContainmentPolicy? containment, XmlTriviaOptions options)
    {
        string targetPath = containment is not null
            ? containment.ResolveAndEnsureContained(path)
            : path;

        var info = new FileInfo(targetPath);
        if (info.Length > options.MaxInputBytes)
        {
            throw new XmlProcessingException(
                string.Create(CultureInfo.InvariantCulture, $"Input file '{path}' size ({info.Length} bytes) exceeds MaxInputBytes limit of {options.MaxInputBytes}."),
                XmlProcessingFailureKind.MaxSizeExceeded);
        }

        return File.ReadAllBytes(targetPath);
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

    internal static string? GetElementAttributeValue(XmlTriviaElement element, string name) =>
        element.GetAttribute(name)?.DecodedValue;

    internal static string FormatPreservedAttributes(XmlTriviaElement element)
    {
        IReadOnlyList<XmlTriviaAttribute> attrs = element.Attributes;
        if (attrs.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        for (int i = 0; i < attrs.Count; i++)
        {
            XmlTriviaAttribute attr = attrs[i];
            sb.Append(' ');
            sb.Append(attr.Name);
            sb.Append('=');
            sb.Append(attr.QuoteChar);
            sb.Append(EscapeXmlAttribute(attr.DecodedValue, attr.QuoteChar));
            sb.Append(attr.QuoteChar);
        }

        return sb.ToString();
    }

    internal static void ReplaceEmptyContainer(
        XmlSpanPatcher patcher,
        XmlTriviaElement container,
        string entryXml,
        string newline)
    {
        string groupIndent = DetectLeadingLineBreakAndIndent(container, newline, "  ");
        string lineIndent = groupIndent.Length > newline.Length ? groupIndent[newline.Length..] : string.Empty;
        string childIndent = newline + lineIndent + "  ";
        string existingInner = !container.IsSelfClosing && !container.ContentSpan.IsEmpty
            ? container.ContentSpan.DecodeUtf8(container.OwnerDocument.SourceUtf8.Span)
            : string.Empty;
        string attrs = FormatPreservedAttributes(container);
        string replacement = $"<{container.Name}{attrs}>{existingInner}{childIndent}{entryXml}{newline}{lineIndent}</{container.Name}>";
        patcher.InsertElementAfter(container, replacement);
        patcher.RemoveElement(container);
    }

    internal static string PrefixOf(XmlTriviaElement element) =>
        element.Prefix.Length > 0 ? element.Prefix + ":" : string.Empty;
}
