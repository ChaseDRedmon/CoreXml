using CoreXml.Trivia;
using System.Text;

namespace CoreXml.Localization;

internal static class LocalizationXmlHelper
{
    internal static string GetRawInnerXml(XmlTriviaElement element)
    {
        XmlTriviaSpan contentSpan = element.ContentSpan;
        return contentSpan.IsEmpty ? string.Empty : contentSpan.DecodeUtf8(element.OwnerDocument.SourceUtf8.Span);
    }

    internal static bool IsXmlSpacePreserve(XmlTriviaElement element) =>
        string.Equals(element.GetAttribute("xml:space")?.DecodedValue, "preserve", StringComparison.Ordinal);

    internal static byte[] EncodeStrictUtf8(string text)
    {
        try
        {
            return XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(text);
        }
        catch (EncoderFallbackException ex)
        {
            throw new XmlProcessingException("Invalid UTF-16 surrogate in XML fragment.", ex);
        }
    }

    internal static void ValidateXmlChars(string value, XmlVersion xmlVersion)
    {
        if (!XmlName.IsValidXmlChars(value.AsSpan(), xmlVersion))
        {
            throw new FormatException("Value contains an invalid XML character or unpaired UTF-16 surrogate.");
        }
    }

    internal static void ValidateAttributeAdditionCapacity(XmlTriviaElement element, string attributeName)
    {
        if (element.GetAttribute(attributeName) is not null)
        {
            return;
        }

        if (Encoding.UTF8.GetByteCount(attributeName) > element.OwnerDocument.Options.MaxNameLength)
        {
            throw new XmlProcessingException(
                $"Attribute name '{attributeName}' exceeds MaxNameLength limit.",
                XmlProcessingFailureKind.MaxNameLengthExceeded);
        }

        if (element.Attributes.Count >= element.OwnerDocument.Options.MaxAttributes)
        {
            throw new XmlProcessingException(
                $"Adding attribute '{attributeName}' exceeds MaxAttributes limit.",
                XmlProcessingFailureKind.MaxAttributesExceeded);
        }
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
            writer.WriteRawUtf8(EncodeStrictUtf8(whitespace));
        }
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

    internal static void WritePreservedAttributes(Utf8XmlWriter writer, XmlTriviaElement existingElement, bool preserveWhitespace)
    {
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
                    writer.Attribute("xml:space", "preserve");
                    continue;
                }
            }

            writer.Attribute(attr.Name, attr.DecodedValue);
        }

        if (preserveWhitespace && !sawXmlSpace)
        {
            writer.Attribute("xml:space", "preserve");
        }
    }
}
