using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using CoreXml.Trivia;
using System.Text;

namespace CoreXml.Localization;

/// <summary>
/// Exception thrown when compiled binary Android AXML (magic header <c>0x00080003</c>, bytes <c>03 00 08 00</c>)
/// is supplied where text Android XML is expected.
/// </summary>
public sealed class AndroidBinaryXmlException : FormatException
{
    /// <summary>Expected little-endian magic header word for compiled Android binary XML (<c>0x00080003</c>).</summary>
    public const uint AxmlMagicHeader = 0x00080003u;

    /// <summary>Initializes a new instance of <see cref="AndroidBinaryXmlException"/>.</summary>
    public AndroidBinaryXmlException(uint magicHeader)
        : base($"Input is compiled binary Android AXML (magic header 0x{magicHeader:X8}, bytes 03 00 08 00), not text XML.")
    {
        MagicHeader = magicHeader;
    }

    /// <summary>Gets the detected binary header word.</summary>
    public uint MagicHeader { get; }
}

/// <summary>Represents an <c>&lt;xliff:g&gt;</c> placeholder inside an Android <c>&lt;string&gt;</c> resource.</summary>
public sealed record AndroidXliffPlaceholder(
    string? Id,
    string? Example,
    string Content,
    string RawXml);

/// <summary>Represents an Android <c>&lt;string&gt;</c> resource entry.</summary>
public sealed record AndroidStringEntry(
    string Name,
    string RawInnerXml,
    string UnescapedText,
    bool Translatable,
    IReadOnlyList<AndroidXliffPlaceholder> Placeholders,
    XmlTriviaElement Element);

/// <summary>
/// Minimal-diff, fail-closed editor for Android resource XML (<c>strings.xml</c> and resource documents using
/// <c>android:</c>, <c>app:</c>, <c>tools:</c>, and <c>xliff:g</c>). Rejects compiled binary Android AXML
/// (<c>0x00080003</c>) with <see cref="AndroidBinaryXmlException"/> and DTD/XXE payloads unconditionally.
/// </summary>
public sealed class AndroidResourceXmlEditor
{
    /// <summary>Standard Android namespace URI (<c>android:</c>).</summary>
    public const string AndroidNamespace = "http://schemas.android.com/apk/res/android";

    /// <summary>Standard Android <c>tools:</c> namespace URI.</summary>
    public const string ToolsNamespace = "http://schemas.android.com/tools";

    /// <summary>Standard Android auto-resource (<c>app:</c>) namespace URI.</summary>
    public const string ResAutoNamespace = "http://schemas.android.com/apk/res-auto";

    /// <summary>Standard XLIFF 1.2 namespace URI used by <c>&lt;xliff:g&gt;</c>.</summary>
    public const string XliffNamespace = "urn:oasis:names:tc:xliff:document:1.2";

    private readonly XmlSpanPatcher _patcher;
    private readonly string _newline;

    private AndroidResourceXmlEditor(XmlTriviaDocument document)
    {
        Document = document;
        _patcher = new XmlSpanPatcher(document);
        _newline = document.DetectNewline();
    }

    /// <summary>Gets the underlying immutable <see cref="XmlTriviaDocument"/>.</summary>
    public XmlTriviaDocument Document { get; }

    /// <summary>Gets the number of queued minimal-diff edits.</summary>
    public int EditCount => _patcher.EditCount;

    /// <summary>Gets all <c>&lt;string&gt;</c> entries under a <c>&lt;resources&gt;</c> root element in document order.</summary>
    public IReadOnlyList<AndroidStringEntry> Strings
    {
        get
        {
            var results = new List<AndroidStringEntry>();
            if (!string.Equals(Document.Root.LocalName, "resources", StringComparison.Ordinal))
            {
                return results;
            }

            foreach (XmlTriviaElement child in Document.Root.Elements())
            {
                if (!string.Equals(child.LocalName, "string", StringComparison.Ordinal))
                {
                    continue;
                }

                string name = child.GetAttribute("name")?.DecodedValue ?? string.Empty;
                bool translatable = !string.Equals(child.GetAttribute("translatable")?.DecodedValue, "false", StringComparison.OrdinalIgnoreCase);
                string rawInner = LocalizationXmlHelper.GetRawInnerXml(child);
                var placeholders = new List<AndroidXliffPlaceholder>();
                CollectXliffPlaceholders(child, placeholders);

                results.Add(new AndroidStringEntry(
                    name,
                    rawInner,
                    UnescapeAndroidString(child.GetInnerText()),
                    translatable,
                    placeholders,
                    child));
            }

            return results;
        }
    }

    /// <summary>Rejects compiled binary Android AXML magic header <c>0x00080003</c> (<c>03 00 08 00</c>).</summary>
    public static void RejectBinaryAxml(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 4)
        {
            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(data);
            if (magic == AndroidBinaryXmlException.AxmlMagicHeader)
            {
                throw new AndroidBinaryXmlException(magic);
            }
        }
    }

    /// <summary>Parses a UTF-8 Android resource XML buffer, rejecting binary AXML magic bytes before XML parsing.</summary>
    public static AndroidResourceXmlEditor Parse(ReadOnlySpan<byte> utf8Xml, XmlTriviaOptions options = default)
    {
        RejectBinaryAxml(utf8Xml);
        return new AndroidResourceXmlEditor(XmlTriviaDocument.Parse(utf8Xml, options));
    }

    /// <summary>Parses an Android resource XML string.</summary>
    public static AndroidResourceXmlEditor Parse(string xml, XmlTriviaOptions options = default)
    {
        ArgumentNullException.ThrowIfNull(xml);
        if ((xml.Length >= 2 && xml[0] == '\u0003' && xml[1] == '\u0008')
            || (xml.Length >= 4 && xml[0] == '\u0003' && xml[1] == '\u0000' && xml[2] == '\u0008' && xml[3] == '\u0000'))
        {
            throw new AndroidBinaryXmlException(AndroidBinaryXmlException.AxmlMagicHeader);
        }

        return new AndroidResourceXmlEditor(XmlTriviaDocument.Parse(xml, options));
    }

    /// <summary>
    /// Escapes a plain text string using Android <c>strings.xml</c> rules: escapes <c>\</c>, <c>'</c>, <c>"</c>,
    /// newlines, tabs, and leading <c>@</c> or <c>?</c>, while preserving format placeholders like <c>%1$s</c>.
    /// </summary>
    public static string EscapeAndroidString(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
        {
            return text;
        }

        var sb = new StringBuilder(text.Length + 8);
        if (text[0] is '@' or '?')
        {
            sb.Append('\\');
        }

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            switch (c)
            {
                case '\\': sb.Append(@"\\"); break;
                case '\'': sb.Append(@"\'"); break;
                case '"': sb.Append(@"\"""); break;
                case '\n': sb.Append(@"\n"); break;
                case '\r': sb.Append(@"\r"); break;
                case '\t': sb.Append(@"\t"); break;
                default: sb.Append(c); break;
            }
        }

        return sb.ToString();
    }

    /// <summary>Unescapes Android <c>strings.xml</c> backslash escape sequences.</summary>
    public static string UnescapeAndroidString(string raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        if (!raw.Contains('\\', StringComparison.Ordinal))
        {
            return raw;
        }

        var sb = new StringBuilder(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (c != '\\' || i + 1 >= raw.Length)
            {
                sb.Append(c);
                continue;
            }

            char next = raw[++i];
            switch (next)
            {
                case '\\': sb.Append('\\'); break;
                case '\'': sb.Append('\''); break;
                case '"': sb.Append('"'); break;
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case '@': sb.Append('@'); break;
                case '?': sb.Append('?'); break;
                case 'u' when i + 4 < raw.Length && ushort.TryParse(raw.AsSpan(i + 1, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ushort codeUnit):
                    sb.Append((char)codeUnit);
                    i += 4;
                    break;
                default:
                    sb.Append('\\');
                    sb.Append(next);
                    break;
            }
        }

        return sb.ToString();
    }

    /// <summary>Returns all attributes on <paramref name="element"/> matching the given namespace prefix (for example <c>"android"</c>, <c>"app"</c>, or <c>"tools"</c>).</summary>
    public static IReadOnlyList<XmlTriviaAttribute> GetAttributesByPrefix(XmlTriviaElement element, string prefix)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);

        var list = new List<XmlTriviaAttribute>();
        IReadOnlyList<XmlTriviaAttribute> attrs = element.Attributes;
        for (int i = 0; i < attrs.Count; i++)
        {
            if (string.Equals(attrs[i].Prefix, prefix, StringComparison.Ordinal))
            {
                list.Add(attrs[i]);
            }
        }

        return list;
    }

    /// <summary>Updates an existing <c>&lt;string name="..."&gt;</c> value, applying Android escaping by default.</summary>
    public AndroidResourceXmlEditor SetString(string name, string text, bool escape = true, bool? translatable = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(text);

        XmlTriviaElement elem = FindStringElement(name);
        string payload = escape ? EscapeAndroidString(text) : text;
        LocalizationXmlHelper.ValidateXmlChars(payload, Document.Options.XmlVersion);
        if (translatable.HasValue)
        {
            LocalizationXmlHelper.ValidateAttributeAdditionCapacity(elem, "translatable");
        }

        _patcher.ReplaceElementText(elem, payload);
        if (translatable.HasValue)
        {
            _patcher.SetAttribute(elem, "translatable", translatable.Value ? "true" : "false");
        }

        return this;
    }

    /// <summary>
    /// Updates an existing <c>&lt;string name="..."&gt;</c> with validated inner XML markup such as <c>&lt;xliff:g&gt;</c>.
    /// </summary>
    public AndroidResourceXmlEditor SetStringWithPlaceholders(string name, string rawInnerXml, bool? translatable = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(rawInnerXml);

        XmlTriviaElement elem = FindStringElement(name);
        byte[] rawInnerUtf8 = LocalizationXmlHelper.EncodeStrictUtf8(rawInnerXml);
        _patcher.ReplaceElement(elem, writer =>
        {
            writer.StartElement("string");
            IReadOnlyList<XmlTriviaAttribute> attrs = elem.Attributes;
            for (int i = 0; i < attrs.Count; i++)
            {
                XmlTriviaAttribute attr = attrs[i];
                if (translatable.HasValue && string.Equals(attr.Name, "translatable", StringComparison.Ordinal))
                {
                    continue;
                }

                writer.Attribute(attr.Name, attr.DecodedValue);
            }

            if (translatable.HasValue)
            {
                writer.Attribute("translatable", translatable.Value ? "true" : "false");
            }

            writer.WriteRawUtf8(rawInnerUtf8);
            writer.FullEndElement();
        });
        return this;
    }

    /// <summary>Appends a new <c>&lt;string&gt;</c> entry inside <c>&lt;resources&gt;</c>.</summary>
    public AndroidResourceXmlEditor AddString(string name, string text, bool translatable = true, bool escape = true)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(text);
        if (!string.Equals(Document.Root.LocalName, "resources", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("AddString requires a <resources> root element.");
        }

        XmlTriviaElement? anchor = LocalizationXmlHelper.FindLastChildElement(Document.Root)
            ?? throw new InvalidOperationException("Cannot insert into an empty <resources> element.");
        string indent = _newline + anchor.DetectLeadingIndent("    ", requireLineBreak: true);
        string payload = escape ? EscapeAndroidString(text) : text;
        _patcher.InsertElementAfter(anchor, writer =>
        {
            LocalizationXmlHelper.WriteWhitespace(writer, indent, topLevel: true);
            writer.StartElement("string");
            writer.Attribute("name", name);
            if (!translatable)
            {
                writer.Attribute("translatable", "false");
            }

            writer.Text(payload);
            writer.FullEndElement();
        });
        return this;
    }

    /// <summary>Removes an existing <c>&lt;string name="..."&gt;</c> entry.</summary>
    public AndroidResourceXmlEditor RemoveString(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        XmlTriviaElement elem = FindStringElement(name);
        _patcher.RemoveElement(elem);
        return this;
    }

    /// <summary>Writes the patched UTF-8 Android XML to <paramref name="destination"/>.</summary>
    public void Save(IBufferWriter<byte> destination) => _patcher.SaveMinimalDiff(destination);

    /// <summary>Returns the patched document as a UTF-8 byte array.</summary>
    public byte[] ToUtf8Bytes() => _patcher.ToUtf8Bytes();

    /// <summary>Returns the patched document as a UTF-16 string.</summary>
    public string ToXmlString() => _patcher.ToXmlString();

    private XmlTriviaElement FindStringElement(string name)
    {
        foreach (XmlTriviaElement child in Document.Root.Elements())
        {
            if (string.Equals(child.LocalName, "string", StringComparison.Ordinal)
                && string.Equals(child.GetAttribute("name")?.DecodedValue, name, StringComparison.Ordinal))
            {
                return child;
            }
        }

        throw new KeyNotFoundException($"Android string resource '{name}' was not found.");
    }

    private static void CollectXliffPlaceholders(XmlTriviaElement parent, List<AndroidXliffPlaceholder> output)
    {
        foreach (XmlTriviaElement child in parent.Elements())
        {
            if (string.Equals(child.Name, "xliff:g", StringComparison.Ordinal)
                || (string.Equals(child.LocalName, "g", StringComparison.Ordinal) && string.Equals(child.Prefix, "xliff", StringComparison.Ordinal)))
            {
                output.Add(new AndroidXliffPlaceholder(
                    child.GetAttribute("id")?.DecodedValue,
                    child.GetAttribute("example")?.DecodedValue,
                    child.GetInnerText(),
                    child.GetRawXml()));
            }
            else
            {
                CollectXliffPlaceholders(child, output);
            }
        }
    }
}
