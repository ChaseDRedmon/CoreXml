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

    internal static void WriteWhitespace(Utf8XmlWriter writer, string whitespace, bool topLevel)
    {
        if (whitespace.Length == 0)
        {
            return;
        }

        if (topLevel)
        {
            writer.DocumentWhitespace(whitespace);
        }
        else if (!whitespace.Contains('\r', StringComparison.Ordinal))
        {
            writer.Text(whitespace);
        }
        else
        {
            writer.WriteRawUtf8(Encoding.UTF8.GetBytes(whitespace));
        }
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

    internal static void ReplaceEmptyContainer(
        XmlSpanPatcher patcher,
        XmlTriviaElement container,
        Action<Utf8XmlWriter> writeEntry,
        string newline)
    {
        string groupIndent = DetectLeadingLineBreakAndIndent(container, newline, "  ");
        string lineIndent = groupIndent.Length > newline.Length ? groupIndent[newline.Length..] : string.Empty;
        string childIndent = newline + lineIndent + "  ";
        patcher.InsertElementAfter(container, writer =>
        {
            writer.StartElement(container.Name);
            IReadOnlyList<XmlTriviaAttribute> attrs = container.Attributes;
            for (int i = 0; i < attrs.Count; i++)
            {
                XmlTriviaAttribute attr = attrs[i];
                writer.Attribute(attr.Name, attr.DecodedValue);
            }

            if (!container.IsSelfClosing && !container.ContentSpan.IsEmpty)
            {
                writer.WriteRawUtf8(container.ContentSpan.Slice(container.OwnerDocument.SourceUtf8.Span));
            }

            WriteWhitespace(writer, childIndent, topLevel: false);
            writeEntry(writer);
            WriteWhitespace(writer, newline + lineIndent, topLevel: false);
            writer.EndElement();
        });
        patcher.RemoveElement(container);
    }

    internal static string PrefixOf(XmlTriviaElement element) =>
        element.Prefix.Length > 0 ? element.Prefix + ":" : string.Empty;
}
