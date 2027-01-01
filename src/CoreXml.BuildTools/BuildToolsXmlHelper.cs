using System.Globalization;
using CoreXml.Trivia;
using System.Text;

namespace CoreXml.BuildTools;

internal static class BuildToolsXmlHelper
{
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

        using var fs = new FileStream(targetPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var pooled = new XmlPooledBufferWriter(
            initialCapacity: Math.Min(4096, Math.Max(1, options.MaxInputBytes)),
            zeroBuffersOnDispose: true,
            maxBytes: options.MaxInputBytes);
        if (!pooled.TryReadFrom(fs))
        {
            throw new XmlProcessingException(
                string.Create(CultureInfo.InvariantCulture, $"Input file exceeds MaxInputBytes limit of {options.MaxInputBytes}."),
                XmlProcessingFailureKind.MaxSizeExceeded);
        }

        return pooled.WrittenSpan.ToArray();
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
        string groupIndent = newline + container.DetectLeadingIndent("  ", requireLineBreak: true);
        string lineIndent = groupIndent.Length > newline.Length ? groupIndent[newline.Length..] : string.Empty;
        string childIndent = newline + lineIndent + "  ";
        patcher.ReplaceElement(container, writer =>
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
    }

    internal static string PrefixOf(XmlTriviaElement element) =>
        element.Prefix.Length > 0 ? element.Prefix + ":" : string.Empty;
}
