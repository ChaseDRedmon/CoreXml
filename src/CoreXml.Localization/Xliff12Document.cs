using System.Buffers;
using System.Collections.Frozen;
using CoreXml.Trivia;

namespace CoreXml.Localization;

/// <summary>Represents an inline markup code extracted from an XLIFF 1.2 or 2.x segment.</summary>
public sealed record XliffInlineCode(
    string Name,
    string? Id,
    string? CodeType,
    string RawXml,
    int Depth);

/// <summary>Represents a <c>&lt;source&gt;</c> or <c>&lt;target&gt;</c> segment inside an XLIFF document.</summary>
public sealed record XliffSegmentContent(
    string PlainText,
    string RawInnerXml,
    bool PreserveWhitespace,
    IReadOnlyList<XliffInlineCode> InlineCodes,
    XmlTriviaElement Element);

/// <summary>Represents an OASIS XLIFF 1.2 <c>&lt;trans-unit&gt;</c>.</summary>
public sealed record Xliff12TransUnit(
    string Id,
    string? ResName,
    bool Translate,
    bool Approved,
    XliffSegmentContent Source,
    XliffSegmentContent? Target,
    XmlTriviaElement Element);

/// <summary>Represents an OASIS XLIFF 1.2 <c>&lt;file&gt;</c>.</summary>
public sealed record Xliff12File(
    string Original,
    string SourceLanguage,
    string? TargetLanguage,
    string? DataType,
    IReadOnlyList<Xliff12TransUnit> Units,
    XmlTriviaElement Element);

/// <summary>
/// Minimal-diff, trivia-preserving editor for OASIS XLIFF 1.2 documents. Supports inline codes
/// (<c>&lt;ph&gt;</c>, <c>&lt;g&gt;</c>, <c>&lt;x&gt;</c>, <c>&lt;bpt&gt;</c>, <c>&lt;ept&gt;</c>, <c>&lt;it&gt;</c>,
/// <c>&lt;bx&gt;</c>, <c>&lt;ex&gt;</c>, <c>&lt;mrk&gt;</c>), <c>xml:space="preserve"</c>, and BCP-47 language validation.
/// </summary>
public sealed class Xliff12Document
{
    /// <summary>OASIS XLIFF 1.2 namespace URI.</summary>
    public const string Xliff12Namespace = "urn:oasis:names:tc:xliff:document:1.2";

    private static readonly FrozenSet<string> s_inlineElementNames = FrozenSet.ToFrozenSet(
        ["ph", "g", "x", "bpt", "ept", "it", "bx", "ex", "mrk"],
        StringComparer.Ordinal);

    private readonly XmlSpanPatcher _patcher;
    private readonly string _newline;

    private Xliff12Document(XmlTriviaDocument document)
    {
        XmlTriviaElement root = document.Root;
        if (!string.Equals(root.LocalName, "xliff", StringComparison.Ordinal))
        {
            throw new FormatException($"Expected XLIFF 1.2 root element <xliff>, found <{root.Name}>.");
        }

        string ns = root.NamespaceUri;
        if (ns.Length > 0 && !string.Equals(ns, Xliff12Namespace, StringComparison.Ordinal))
        {
            throw new FormatException($"Unsupported XLIFF 1.2 namespace '{ns}'.");
        }

        string? version = root.GetAttribute("version")?.DecodedValue;
        if (version is not null && !string.Equals(version, "1.2", StringComparison.Ordinal))
        {
            throw new FormatException($"Expected XLIFF version '1.2', found '{version}'.");
        }

        Document = document;
        NamespaceUri = ns;
        _patcher = new XmlSpanPatcher(document);
        _newline = document.DetectNewline();
        Files = ParseFiles(root);
    }

    /// <summary>Gets the underlying immutable <see cref="XmlTriviaDocument"/>.</summary>
    public XmlTriviaDocument Document { get; }

    /// <summary>Gets the resolved namespace URI (<see cref="Xliff12Namespace"/> or <see cref="string.Empty"/>).</summary>
    public string NamespaceUri { get; }

    /// <summary>Gets all <c>&lt;file&gt;</c> entries in document order.</summary>
    public IReadOnlyList<Xliff12File> Files { get; }

    /// <summary>Gets the number of queued minimal-diff edits.</summary>
    public int EditCount => _patcher.EditCount;

    /// <summary>Parses a UTF-8 XLIFF 1.2 buffer.</summary>
    public static Xliff12Document Parse(ReadOnlySpan<byte> utf8Xml, XmlTriviaOptions options = default) =>
        new(XmlTriviaDocument.Parse(utf8Xml, options));

    /// <summary>Parses an XLIFF 1.2 string.</summary>
    public static Xliff12Document Parse(string xml, XmlTriviaOptions options = default) =>
        new(XmlTriviaDocument.Parse(xml, options));

    /// <summary>Updates or inserts plain escaped <c>&lt;target&gt;</c> text for the specified <c>&lt;trans-unit&gt;</c>.</summary>
    public Xliff12Document SetTargetText(string unitId, string targetText, bool preserveWhitespace = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(unitId);
        ArgumentNullException.ThrowIfNull(targetText);

        Xliff12TransUnit unit = FindUnit(unitId);
        LocalizationXmlHelper.ValidateXmlChars(targetText, Document.Options.XmlVersion);
        if (unit.Target is not null)
        {
            if (preserveWhitespace)
            {
                LocalizationXmlHelper.ValidateAttributeAdditionCapacity(unit.Target.Element, "xml:space");
            }

            _patcher.ReplaceElementText(unit.Target.Element, targetText);
            if (preserveWhitespace)
            {
                _patcher.SetAttribute(unit.Target.Element, "xml:space", "preserve");
            }

            return this;
        }

        string prefix = unit.Source.Element.Prefix.Length > 0 ? unit.Source.Element.Prefix + ":" : string.Empty;
        string targetName = prefix.Length > 0 ? prefix + "target" : "target";
        string indent = _newline + unit.Source.Element.DetectLeadingIndent("        ", requireLineBreak: true);
        _patcher.InsertElementAfter(unit.Source.Element, writer =>
        {
            LocalizationXmlHelper.WriteWhitespace(writer, indent, topLevel: true);
            writer.StartElement(targetName);
            if (preserveWhitespace)
            {
                writer.Attribute("xml:space", "preserve");
            }

            writer.Text(targetText);
            writer.FullEndElement();
        });
        return this;
    }

    /// <summary>
    /// Updates or inserts a <c>&lt;target&gt;</c> containing validated inline markup (such as <c>&lt;ph&gt;</c>,
    /// <c>&lt;g&gt;</c>, or <c>&lt;x&gt;</c>). The fragment is strictly validated with <c>Utf8XmlReader</c>
    /// (<c>FragmentMode = true</c>, DTD disabled).
    /// </summary>
    public Xliff12Document SetTargetRawXml(string unitId, string targetInnerXml, bool preserveWhitespace = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(unitId);
        ArgumentNullException.ThrowIfNull(targetInnerXml);

        Xliff12TransUnit unit = FindUnit(unitId);
        byte[] innerUtf8 = LocalizationXmlHelper.EncodeStrictUtf8(targetInnerXml);

        if (unit.Target is not null)
        {
            XmlTriviaElement existingTarget = unit.Target.Element;
            _patcher.ReplaceElement(existingTarget, writer =>
            {
                writer.StartElement(existingTarget.Name);
                LocalizationXmlHelper.WritePreservedAttributes(writer, existingTarget, preserveWhitespace);
                writer.WriteRawUtf8(innerUtf8);
                writer.FullEndElement();
            });
            return this;
        }

        string prefix = unit.Source.Element.Prefix.Length > 0 ? unit.Source.Element.Prefix + ":" : string.Empty;
        string targetName = prefix.Length > 0 ? prefix + "target" : "target";
        string indent = _newline + unit.Source.Element.DetectLeadingIndent("        ", requireLineBreak: true);
        _patcher.InsertElementAfter(unit.Source.Element, writer =>
        {
            LocalizationXmlHelper.WriteWhitespace(writer, indent, topLevel: true);
            writer.StartElement(targetName);
            if (preserveWhitespace)
            {
                writer.Attribute("xml:space", "preserve");
            }

            writer.WriteRawUtf8(innerUtf8);
            writer.FullEndElement();
        });
        return this;
    }

    /// <summary>Writes the patched UTF-8 XLIFF 1.2 XML to <paramref name="destination"/>.</summary>
    public void Save(IBufferWriter<byte> destination) => _patcher.SaveMinimalDiff(destination);

    /// <summary>Returns the patched document as a UTF-8 byte array.</summary>
    public byte[] ToUtf8Bytes() => _patcher.ToUtf8Bytes();

    /// <summary>Returns the patched document as a UTF-16 string.</summary>
    public string ToXmlString() => _patcher.ToXmlString();

    private Xliff12TransUnit FindUnit(string unitId)
    {
        for (int f = 0; f < Files.Count; f++)
        {
            IReadOnlyList<Xliff12TransUnit> units = Files[f].Units;
            for (int u = 0; u < units.Count; u++)
            {
                if (string.Equals(units[u].Id, unitId, StringComparison.Ordinal))
                {
                    return units[u];
                }
            }
        }

        throw new KeyNotFoundException($"XLIFF 1.2 trans-unit '{unitId}' was not found.");
    }

    private static List<Xliff12File> ParseFiles(XmlTriviaElement root)
    {
        var files = new List<Xliff12File>();
        foreach (XmlTriviaElement child in root.Elements())
        {
            if (!string.Equals(child.LocalName, "file", StringComparison.Ordinal))
            {
                continue;
            }

            string original = child.GetAttribute("original")?.DecodedValue ?? string.Empty;
            string sourceLang = child.GetAttribute("source-language")?.DecodedValue ?? string.Empty;
            if (!LocalizationXmlHelper.IsValidBcp47Tag(sourceLang))
            {
                throw new FormatException($"Invalid BCP-47 source-language tag '{sourceLang}' in XLIFF 1.2 <file original=\"{original}\">.");
            }

            string? targetLang = child.GetAttribute("target-language")?.DecodedValue;
            if (targetLang is not null && !LocalizationXmlHelper.IsValidBcp47Tag(targetLang))
            {
                throw new FormatException($"Invalid BCP-47 target-language tag '{targetLang}' in XLIFF 1.2 <file original=\"{original}\">.");
            }

            var units = new List<Xliff12TransUnit>();
            XmlTriviaElement? body = child.ElementByLocalName("body");
            if (body is not null)
            {
                CollectUnits(body, units);
            }

            files.Add(new Xliff12File(
                original,
                sourceLang,
                targetLang,
                child.GetAttribute("datatype")?.DecodedValue,
                units,
                child));
        }

        return files;
    }

    private static void CollectUnits(XmlTriviaElement container, List<Xliff12TransUnit> units)
    {
        var stack = new Stack<XmlTriviaElement>();
        var children = new List<XmlTriviaElement>();

        foreach (XmlTriviaElement child in container.Elements())
        {
            children.Add(child);
        }

        for (int i = children.Count - 1; i >= 0; i--)
        {
            stack.Push(children[i]);
        }

        while (stack.Count > 0)
        {
            XmlTriviaElement current = stack.Pop();
            if (string.Equals(current.LocalName, "group", StringComparison.Ordinal))
            {
                children.Clear();
                foreach (XmlTriviaElement child in current.Elements())
                {
                    children.Add(child);
                }

                for (int i = children.Count - 1; i >= 0; i--)
                {
                    stack.Push(children[i]);
                }
            }
            else if (string.Equals(current.LocalName, "trans-unit", StringComparison.Ordinal))
            {
                string id = current.GetAttribute("id")?.DecodedValue ?? string.Empty;
                XmlTriviaElement sourceElem = current.ElementByLocalName("source")
                    ?? throw new FormatException($"XLIFF 1.2 trans-unit '{id}' is missing a <source> element.");
                XmlTriviaElement? targetElem = current.ElementByLocalName("target");

                bool translate = !string.Equals(current.GetAttribute("translate")?.DecodedValue, "no", StringComparison.OrdinalIgnoreCase);
                bool approved = string.Equals(current.GetAttribute("approved")?.DecodedValue, "yes", StringComparison.OrdinalIgnoreCase);

                units.Add(new Xliff12TransUnit(
                    id,
                    current.GetAttribute("resname")?.DecodedValue,
                    translate,
                    approved,
                    ParseSegment(sourceElem),
                    targetElem is null ? null : ParseSegment(targetElem),
                    current));
            }
        }
    }

    private static XliffSegmentContent ParseSegment(XmlTriviaElement element)
    {
        var codes = new List<XliffInlineCode>();
        CollectInlineCodes(element, codes);
        return new XliffSegmentContent(
            element.GetInnerText(),
            LocalizationXmlHelper.GetRawInnerXml(element),
            LocalizationXmlHelper.IsXmlSpacePreserve(element),
            codes,
            element);
    }

    private static void CollectInlineCodes(XmlTriviaElement root, List<XliffInlineCode> output)
    {
        var stack = new Stack<(XmlTriviaElement Element, int Depth)>();
        var children = new List<XmlTriviaElement>();

        foreach (XmlTriviaElement child in root.Elements())
        {
            children.Add(child);
        }

        for (int i = children.Count - 1; i >= 0; i--)
        {
            stack.Push((children[i], 0));
        }

        while (stack.Count > 0)
        {
            (XmlTriviaElement current, int depth) = stack.Pop();
            if (s_inlineElementNames.Contains(current.LocalName))
            {
                output.Add(new XliffInlineCode(
                    current.LocalName,
                    current.GetAttribute("id")?.DecodedValue,
                    current.GetAttribute("ctype")?.DecodedValue,
                    current.GetRawXml(),
                    depth));
            }

            children.Clear();
            foreach (XmlTriviaElement child in current.Elements())
            {
                children.Add(child);
            }

            for (int i = children.Count - 1; i >= 0; i--)
            {
                stack.Push((children[i], depth + 1));
            }
        }
    }
}
