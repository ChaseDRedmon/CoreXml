using System.Buffers;
using System.Text.Xml.Trivia;

namespace System.Text.Xml.BuildTools;

/// <summary>Represents a <c>&lt;file&gt;</c> packaging entry inside a NuSpec document.</summary>
public sealed record NuspecFileEntry(
    string Src,
    string? Target,
    string? Exclude,
    XmlTriviaElement Element);

/// <summary>
/// Minimal-diff, fail-closed editor for NuGet <c>.nuspec</c> manifests supporting both the
/// <c>http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd</c> namespace and unnamespaced documents.
/// </summary>
public sealed class NuspecDocument
{
    /// <summary>The NuSpec 2013/05 schema namespace URI.</summary>
    public const string Nuspec201305Namespace = "http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd";

    private readonly XmlSpanPatcher _patcher;
    private readonly string _newline;

    private NuspecDocument(XmlTriviaDocument document)
    {
        XmlTriviaElement root = document.Root;
        if (!string.Equals(root.LocalName, "package", StringComparison.Ordinal))
        {
            throw new FormatException($"Expected NuSpec root element <package>, found <{root.Name}>.");
        }

        string ns = ResolveDefaultNamespace(root);
        if (ns.Length > 0 && !string.Equals(ns, Nuspec201305Namespace, StringComparison.Ordinal))
        {
            throw new FormatException($"Unsupported NuSpec namespace '{ns}'. Expected '{Nuspec201305Namespace}' or unnamespaced.");
        }

        Document = document;
        NamespaceUri = ns;
        _patcher = new XmlSpanPatcher(document);
        _newline = BuildToolsXmlHelper.DetectNewline(document);
    }

    /// <summary>Gets the underlying immutable <see cref="XmlTriviaDocument"/>.</summary>
    public XmlTriviaDocument Document { get; }

    /// <summary>Gets the resolved default namespace URI (<see cref="Nuspec201305Namespace"/> or <see cref="string.Empty"/>).</summary>
    public string NamespaceUri { get; }

    /// <summary>Gets the number of queued minimal-diff edits.</summary>
    public int EditCount => _patcher.EditCount;

    /// <summary>Gets the package <c>&lt;id&gt;</c> metadata value, if present.</summary>
    public string? Id => GetMetadataValue("id");

    /// <summary>Gets the package <c>&lt;version&gt;</c> metadata value, if present.</summary>
    public string? Version => GetMetadataValue("version");

    /// <summary>Gets the package <c>&lt;authors&gt;</c> metadata value, if present.</summary>
    public string? Authors => GetMetadataValue("authors");

    /// <summary>Gets the package <c>&lt;description&gt;</c> metadata value, if present.</summary>
    public string? Description => GetMetadataValue("description");

    /// <summary>Gets all <c>&lt;file&gt;</c> entries inside <c>&lt;files&gt;</c> in document order.</summary>
    public IReadOnlyList<NuspecFileEntry> Files
    {
        get
        {
            var results = new List<NuspecFileEntry>();
            XmlTriviaElement? filesElement = FindChildByLocalName(Document.Root, "files");
            if (filesElement is null)
            {
                return results;
            }

            foreach (XmlTriviaElement child in filesElement.Elements())
            {
                if (!string.Equals(child.LocalName, "file", StringComparison.Ordinal))
                {
                    continue;
                }

                results.Add(new NuspecFileEntry(
                    BuildToolsXmlHelper.GetElementAttributeValue(child, "src") ?? string.Empty,
                    BuildToolsXmlHelper.GetElementAttributeValue(child, "target"),
                    BuildToolsXmlHelper.GetElementAttributeValue(child, "exclude"),
                    child));
            }

            return results;
        }
    }

    /// <summary>Parses a UTF-8 <c>.nuspec</c> XML buffer.</summary>
    public static NuspecDocument Parse(ReadOnlySpan<byte> utf8Xml, XmlTriviaOptions options = default) =>
        new(XmlTriviaDocument.Parse(utf8Xml, options));

    /// <summary>Parses a <c>.nuspec</c> XML string.</summary>
    public static NuspecDocument Parse(string xml, XmlTriviaOptions options = default) =>
        new(XmlTriviaDocument.Parse(xml, options));

    /// <summary>Validates every <c>&lt;file src="..."&gt;</c> entry against <paramref name="containment"/> (supporting wildcards safely).</summary>
    public IReadOnlyList<BuildPathValidationResult> ValidateFiles(BuildPathContainmentPolicy containment, string? nuspecRelativeDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(containment);
        IReadOnlyList<NuspecFileEntry> files = Files;
        var results = new List<BuildPathValidationResult>(files.Count);
        for (int i = 0; i < files.Count; i++)
        {
            results.Add(containment.EvaluateGlobPattern(files[i].Src, nuspecRelativeDirectory));
        }

        return results;
    }

    /// <summary>Updates the package <c>&lt;version&gt;</c> metadata value.</summary>
    public NuspecDocument SetVersion(string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        return SetMetadataValue("version", version);
    }

    /// <summary>Updates the package <c>&lt;description&gt;</c> metadata value.</summary>
    public NuspecDocument SetDescription(string description)
    {
        ArgumentNullException.ThrowIfNull(description);
        return SetMetadataValue("description", description);
    }

    /// <summary>Updates or inserts a direct child element under <c>&lt;metadata&gt;</c>.</summary>
    public NuspecDocument SetMetadataValue(string elementName, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(elementName);
        ArgumentNullException.ThrowIfNull(value);

        XmlTriviaElement metadata = FindChildByLocalName(Document.Root, "metadata")
            ?? throw new FormatException("NuSpec document is missing a <metadata> element.");

        XmlTriviaElement? existing = FindChildByLocalName(metadata, elementName);
        if (existing is not null)
        {
            _patcher.ReplaceElementText(existing, value);
            return this;
        }

        XmlTriviaElement? anchor = BuildToolsXmlHelper.FindLastChildElement(metadata);
        if (anchor is null)
        {
            throw new InvalidOperationException("Cannot insert metadata into an empty <metadata> element.");
        }

        string indent = BuildToolsXmlHelper.DetectLeadingLineBreakAndIndent(anchor, _newline, "    ");
        string prefix = metadata.Prefix.Length > 0 ? metadata.Prefix + ":" : string.Empty;
        string qualifiedName = prefix.Length > 0 ? prefix + elementName : elementName;
        _patcher.InsertElementAfter(anchor, writer =>
        {
            BuildToolsXmlHelper.WriteWhitespace(writer, indent, topLevel: true);
            writer.StartElement(qualifiedName);
            writer.Text(value);
            writer.FullEndElement();
        });
        return this;
    }

    /// <summary>Adds a <c>&lt;file&gt;</c> entry, validating <paramref name="src"/> when <paramref name="containment"/> is provided.</summary>
    public NuspecDocument AddFile(
        string src,
        string target,
        string? exclude = null,
        BuildPathContainmentPolicy? containment = null,
        string? nuspecRelativeDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(src);
        ArgumentNullException.ThrowIfNull(target);
        if (containment is not null)
        {
            BuildPathValidationResult check = containment.EvaluateGlobPattern(src, nuspecRelativeDirectory);
            if (!check.IsAllowed)
            {
                throw new BuildPathContainmentException(check.ViolationKind, src, check.Diagnostic ?? "NuSpec file src violates containment policy.");
            }
        }

        XmlTriviaElement? filesElement = FindChildByLocalName(Document.Root, "files");
        string prefix = filesElement is not null
            ? BuildToolsXmlHelper.PrefixOf(filesElement)
            : BuildToolsXmlHelper.PrefixOf(Document.Root);
        string fileElemName = prefix.Length > 0 ? prefix + "file" : "file";

        void WriteFileElement(Utf8XmlWriter writer)
        {
            writer.StartElement(fileElemName);
            writer.Attribute("src", src);
            writer.Attribute("target", target);
            if (exclude is not null)
            {
                writer.Attribute("exclude", exclude);
            }

            writer.EndElement();
        }

        if (filesElement is not null)
        {
            XmlTriviaElement? anchor = BuildToolsXmlHelper.FindLastChildElement(filesElement);
            if (anchor is not null)
            {
                string indent = BuildToolsXmlHelper.DetectLeadingLineBreakAndIndent(anchor, _newline, "    ");
                _patcher.InsertElementAfter(anchor, writer =>
                {
                    BuildToolsXmlHelper.WriteWhitespace(writer, indent, topLevel: true);
                    WriteFileElement(writer);
                });
                return this;
            }

            BuildToolsXmlHelper.ReplaceEmptyContainer(_patcher, filesElement, WriteFileElement, _newline);
            return this;
        }

        XmlTriviaElement? rootAnchor = BuildToolsXmlHelper.FindLastChildElement(Document.Root);
        if (rootAnchor is null)
        {
            throw new InvalidOperationException("Cannot insert <files> into an empty <package> element.");
        }

        string groupIndent = BuildToolsXmlHelper.DetectLeadingLineBreakAndIndent(rootAnchor, _newline, "  ");
        string childIndent = groupIndent + "  ";
        string filesElemName = prefix.Length > 0 ? prefix + "files" : "files";
        _patcher.InsertElementAfter(rootAnchor, writer =>
        {
            BuildToolsXmlHelper.WriteWhitespace(writer, groupIndent, topLevel: true);
            writer.StartElement(filesElemName);
            BuildToolsXmlHelper.WriteWhitespace(writer, childIndent, topLevel: false);
            WriteFileElement(writer);
            BuildToolsXmlHelper.WriteWhitespace(writer, groupIndent, topLevel: false);
            writer.EndElement();
        });
        return this;
    }

    /// <summary>Removes the first <c>&lt;file&gt;</c> matching <paramref name="src"/>.</summary>
    public NuspecDocument RemoveFile(string src)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(src);
        IReadOnlyList<NuspecFileEntry> files = Files;
        for (int i = 0; i < files.Count; i++)
        {
            if (string.Equals(files[i].Src, src, StringComparison.Ordinal))
            {
                _patcher.RemoveElement(files[i].Element);
                return this;
            }
        }

        throw new KeyNotFoundException($"NuSpec file '{src}' was not found.");
    }

    /// <summary>Writes the patched UTF-8 <c>.nuspec</c> XML to <paramref name="destination"/>.</summary>
    public void Save(IBufferWriter<byte> destination) => _patcher.SaveMinimalDiff(destination);

    /// <summary>Returns the patched document as a UTF-8 byte array.</summary>
    public byte[] ToUtf8Bytes() => _patcher.ToUtf8Bytes();

    /// <summary>Returns the patched document as a UTF-16 string.</summary>
    public string ToXmlString() => _patcher.ToXmlString();

    private string? GetMetadataValue(string localName)
    {
        XmlTriviaElement? metadata = FindChildByLocalName(Document.Root, "metadata");
        return metadata is null ? null : FindChildByLocalName(metadata, localName)?.GetInnerText();
    }

    private static XmlTriviaElement? FindChildByLocalName(XmlTriviaElement parent, string localName)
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

    private static string ResolveDefaultNamespace(XmlTriviaElement root)
    {
        if (root.Prefix.Length > 0)
        {
            return root.GetAttribute("xmlns:" + root.Prefix)?.DecodedValue ?? string.Empty;
        }

        return root.GetAttribute("xmlns")?.DecodedValue ?? string.Empty;
    }
}
