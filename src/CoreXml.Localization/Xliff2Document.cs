using System.Buffers;
using System.Collections.Frozen;
using CoreXml.Trivia;

namespace CoreXml.Localization;

/// <summary>Represents an OASIS XLIFF 2.x <c>&lt;segment&gt;</c>.</summary>
public sealed record Xliff2Segment(
    string? Id,
    string? State,
    XliffSegmentContent Source,
    XliffSegmentContent? Target,
    XmlTriviaElement Element);

/// <summary>Represents an OASIS XLIFF 2.x <c>&lt;unit&gt;</c>.</summary>
public sealed record Xliff2Unit(
    string Id,
    string? Name,
    IReadOnlyList<Xliff2Segment> Segments,
    XmlTriviaElement Element);

/// <summary>Represents an OASIS XLIFF 2.x <c>&lt;file&gt;</c>.</summary>
public sealed record Xliff2File(
    string Id,
    string? Original,
    IReadOnlyList<Xliff2Unit> Units,
    XmlTriviaElement Element);

/// <summary>
/// Minimal-diff, trivia-preserving editor for OASIS XLIFF 2.0, 2.1, and 2.2 documents. Supports inline codes
/// (<c>&lt;ph&gt;</c>, <c>&lt;pc&gt;</c>, <c>&lt;sc&gt;</c>, <c>&lt;ec&gt;</c>, <c>&lt;mrk&gt;</c>, <c>&lt;sm&gt;</c>,
/// <c>&lt;em&gt;</c>), <c>xml:space="preserve"</c>, and BCP-47 language tag validation.
/// </summary>
public sealed class Xliff2Document
{
    /// <summary>OASIS XLIFF 2.x namespace URI (shared by 2.0, 2.1, and 2.2).</summary>
    public const string Xliff20Namespace = "urn:oasis:names:tc:xliff:document:2.0";

    private static readonly FrozenSet<string> s_supportedVersions = FrozenSet.ToFrozenSet(
        ["2.0", "2.1", "2.2"],
        StringComparer.Ordinal);

    private static readonly FrozenSet<string> s_inlineElementNames = FrozenSet.ToFrozenSet(
        ["ph", "pc", "sc", "ec", "mrk", "sm", "em"],
        StringComparer.Ordinal);

    private readonly XmlSpanPatcher _patcher;
    private readonly string _newline;
    private HashSet<XmlTriviaElement>? _stateEditedSegments;

    private Xliff2Document(XmlTriviaDocument document)
    {
        XmlTriviaElement root = document.Root;
        if (!string.Equals(root.LocalName, "xliff", StringComparison.Ordinal))
        {
            throw new FormatException($"Expected XLIFF 2.x root element <xliff>, found <{root.Name}>.");
        }

        string ns = root.NamespaceUri;
        if (ns.Length > 0 && !string.Equals(ns, Xliff20Namespace, StringComparison.Ordinal))
        {
            throw new FormatException($"Unsupported XLIFF 2.x namespace '{ns}'.");
        }

        string version = root.GetAttribute("version")?.DecodedValue
            ?? throw new FormatException("XLIFF 2.x root element is missing the required 'version' attribute.");
        if (!s_supportedVersions.Contains(version))
        {
            throw new FormatException($"Unsupported XLIFF 2.x version '{version}'. Expected '2.0', '2.1', or '2.2'.");
        }

        string srcLang = root.GetAttribute("srcLang")?.DecodedValue
            ?? throw new FormatException("XLIFF 2.x root element is missing the required 'srcLang' attribute.");
        if (!LocalizationXmlHelper.IsValidBcp47Tag(srcLang))
        {
            throw new FormatException($"Invalid BCP-47 srcLang tag '{srcLang}' in XLIFF 2.x document.");
        }

        string? trgLang = root.GetAttribute("trgLang")?.DecodedValue;
        if (trgLang is not null && !LocalizationXmlHelper.IsValidBcp47Tag(trgLang))
        {
            throw new FormatException($"Invalid BCP-47 trgLang tag '{trgLang}' in XLIFF 2.x document.");
        }

        Document = document;
        NamespaceUri = ns;
        Version = version;
        SourceLanguage = srcLang;
        TargetLanguage = trgLang;
        _patcher = new XmlSpanPatcher(document);
        _newline = document.DetectNewline();
        Files = ParseFiles(root);
    }

    /// <summary>Gets the underlying immutable <see cref="XmlTriviaDocument"/>.</summary>
    public XmlTriviaDocument Document { get; }

    /// <summary>Gets the resolved namespace URI (<see cref="Xliff20Namespace"/> or <see cref="string.Empty"/>).</summary>
    public string NamespaceUri { get; }

    /// <summary>Gets the XLIFF version (<c>2.0</c>, <c>2.1</c>, or <c>2.2</c>).</summary>
    public string Version { get; }

    /// <summary>Gets the validated BCP-47 source language tag (<c>srcLang</c>).</summary>
    public string SourceLanguage { get; }

    /// <summary>Gets the optional validated BCP-47 target language tag (<c>trgLang</c>).</summary>
    public string? TargetLanguage { get; }

    /// <summary>Gets all <c>&lt;file&gt;</c> entries in document order.</summary>
    public IReadOnlyList<Xliff2File> Files { get; }

    /// <summary>Gets the number of queued minimal-diff edits.</summary>
    public int EditCount => _patcher.EditCount;

    /// <summary>Parses a UTF-8 XLIFF 2.x buffer.</summary>
    public static Xliff2Document Parse(ReadOnlySpan<byte> utf8Xml, XmlTriviaOptions options = default) =>
        new(XmlTriviaDocument.Parse(utf8Xml, options));

    /// <summary>Parses an XLIFF 2.x string.</summary>
    public static Xliff2Document Parse(string xml, XmlTriviaOptions options = default) =>
        new(XmlTriviaDocument.Parse(xml, options));

    /// <summary>Updates or inserts plain escaped <c>&lt;target&gt;</c> text for the specified unit and optional segment ID.</summary>
    public Xliff2Document SetTargetText(
        string unitId,
        string? segmentId,
        string targetText,
        string? state = null,
        bool preserveWhitespace = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(unitId);
        ArgumentNullException.ThrowIfNull(targetText);

        Xliff2Segment segment = FindSegment(unitId, segmentId);
        XmlVersion xmlVersion = Document.Options.XmlVersion;
        if (state is not null)
        {
            LocalizationXmlHelper.ValidateXmlChars(state, xmlVersion);
            LocalizationXmlHelper.ValidateAttributeAdditionCapacity(segment.Element, "state");
            EnsureSegmentStateNotAlreadyEdited(segment.Element);
        }

        LocalizationXmlHelper.ValidateXmlChars(targetText, xmlVersion);

        if (segment.Target is not null)
        {
            if (preserveWhitespace)
            {
                LocalizationXmlHelper.ValidateAttributeAdditionCapacity(segment.Target.Element, "xml:space");
            }

            _patcher.ReplaceElementText(segment.Target.Element, targetText);
            if (preserveWhitespace)
            {
                _patcher.SetAttribute(segment.Target.Element, "xml:space", "preserve");
            }

            if (state is not null)
            {
                _patcher.SetAttribute(segment.Element, "state", state);
                (_stateEditedSegments ??= []).Add(segment.Element);
            }

            return this;
        }

        string prefix = segment.Source.Element.Prefix.Length > 0 ? segment.Source.Element.Prefix + ":" : string.Empty;
        string targetName = prefix.Length > 0 ? prefix + "target" : "target";
        string indent = _newline + segment.Source.Element.DetectLeadingIndent("        ", requireLineBreak: true);
        _patcher.InsertElementAfter(segment.Source.Element, writer =>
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
        if (state is not null)
        {
            _patcher.SetAttribute(segment.Element, "state", state);
            (_stateEditedSegments ??= []).Add(segment.Element);
        }

        return this;
    }

    /// <summary>
    /// Updates or inserts a <c>&lt;target&gt;</c> containing validated inline markup (<c>&lt;ph&gt;</c>, <c>&lt;pc&gt;</c>,
    /// <c>&lt;sc&gt;</c>, <c>&lt;ec&gt;</c>, etc.). Validated strictly with <c>Utf8XmlReader</c> (<c>FragmentMode = true</c>).
    /// </summary>
    public Xliff2Document SetTargetRawXml(
        string unitId,
        string? segmentId,
        string targetInnerXml,
        string? state = null,
        bool preserveWhitespace = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(unitId);
        ArgumentNullException.ThrowIfNull(targetInnerXml);

        Xliff2Segment segment = FindSegment(unitId, segmentId);
        if (state is not null)
        {
            LocalizationXmlHelper.ValidateXmlChars(state, Document.Options.XmlVersion);
            LocalizationXmlHelper.ValidateAttributeAdditionCapacity(segment.Element, "state");
            EnsureSegmentStateNotAlreadyEdited(segment.Element);
        }

        byte[] innerUtf8 = LocalizationXmlHelper.EncodeStrictUtf8(targetInnerXml);

        if (segment.Target is not null)
        {
            XmlTriviaElement existingTarget = segment.Target.Element;
            _patcher.ReplaceElement(existingTarget, writer =>
            {
                writer.StartElement(existingTarget.Name);
                LocalizationXmlHelper.WritePreservedAttributes(writer, existingTarget, preserveWhitespace);
                writer.WriteRawUtf8(innerUtf8);
                writer.FullEndElement();
            });
            if (state is not null)
            {
                _patcher.SetAttribute(segment.Element, "state", state);
                (_stateEditedSegments ??= []).Add(segment.Element);
            }

            return this;
        }

        string prefix = segment.Source.Element.Prefix.Length > 0 ? segment.Source.Element.Prefix + ":" : string.Empty;
        string targetName = prefix.Length > 0 ? prefix + "target" : "target";
        string indent = _newline + segment.Source.Element.DetectLeadingIndent("        ", requireLineBreak: true);
        _patcher.InsertElementAfter(segment.Source.Element, writer =>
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
        if (state is not null)
        {
            _patcher.SetAttribute(segment.Element, "state", state);
            (_stateEditedSegments ??= []).Add(segment.Element);
        }

        return this;
    }

    private void EnsureSegmentStateNotAlreadyEdited(XmlTriviaElement segmentElement)
    {
        if (_stateEditedSegments is not null && _stateEditedSegments.Contains(segmentElement))
        {
            throw new InvalidOperationException("The 'state' attribute on this <segment> has already been edited.");
        }
    }

    /// <summary>Writes the patched UTF-8 XLIFF 2.x XML to <paramref name="destination"/>.</summary>
    public void Save(IBufferWriter<byte> destination) => _patcher.SaveMinimalDiff(destination);

    /// <summary>Returns the patched document as a UTF-8 byte array.</summary>
    public byte[] ToUtf8Bytes() => _patcher.ToUtf8Bytes();

    /// <summary>Returns the patched document as a UTF-16 string.</summary>
    public string ToXmlString() => _patcher.ToXmlString();

    private Xliff2Segment FindSegment(string unitId, string? segmentId)
    {
        for (int f = 0; f < Files.Count; f++)
        {
            IReadOnlyList<Xliff2Unit> units = Files[f].Units;
            for (int u = 0; u < units.Count; u++)
            {
                if (!string.Equals(units[u].Id, unitId, StringComparison.Ordinal))
                {
                    continue;
                }

                IReadOnlyList<Xliff2Segment> segments = units[u].Segments;
                if (segmentId is null && segments.Count > 0)
                {
                    return segments[0];
                }

                for (int s = 0; s < segments.Count; s++)
                {
                    if (string.Equals(segments[s].Id, segmentId, StringComparison.Ordinal))
                    {
                        return segments[s];
                    }
                }
            }
        }

        throw new KeyNotFoundException($"XLIFF 2.x segment (unit='{unitId}', segment='{segmentId}') was not found.");
    }

    private static List<Xliff2File> ParseFiles(XmlTriviaElement root)
    {
        var files = new List<Xliff2File>();
        foreach (XmlTriviaElement child in root.Elements())
        {
            if (!string.Equals(child.LocalName, "file", StringComparison.Ordinal))
            {
                continue;
            }

            string id = child.GetAttribute("id")?.DecodedValue ?? string.Empty;
            var units = new List<Xliff2Unit>();
            CollectUnits(child, units);
            files.Add(new Xliff2File(id, child.GetAttribute("original")?.DecodedValue, units, child));
        }

        return files;
    }

    private static void CollectUnits(XmlTriviaElement container, List<Xliff2Unit> units)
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
            else if (string.Equals(current.LocalName, "unit", StringComparison.Ordinal))
            {
                string id = current.GetAttribute("id")?.DecodedValue ?? string.Empty;
                var segments = new List<Xliff2Segment>();
                foreach (XmlTriviaElement part in current.Elements())
                {
                    if (!string.Equals(part.LocalName, "segment", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    XmlTriviaElement sourceElem = part.ElementByLocalName("source")
                        ?? throw new FormatException($"XLIFF 2.x unit '{id}' segment is missing a <source> element.");
                    XmlTriviaElement? targetElem = part.ElementByLocalName("target");

                    segments.Add(new Xliff2Segment(
                        part.GetAttribute("id")?.DecodedValue,
                        part.GetAttribute("state")?.DecodedValue,
                        ParseSegmentContent(sourceElem),
                        targetElem is null ? null : ParseSegmentContent(targetElem),
                        part));
                }

                units.Add(new Xliff2Unit(id, current.GetAttribute("name")?.DecodedValue, segments, current));
            }
        }
    }

    private static XliffSegmentContent ParseSegmentContent(XmlTriviaElement element)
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
                    current.GetAttribute("type")?.DecodedValue,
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
