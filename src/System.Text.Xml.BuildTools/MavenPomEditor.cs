using System.Buffers;
using System.Text.Xml.Trivia;

namespace System.Text.Xml.BuildTools;

/// <summary>Represents the <c>&lt;parent&gt;</c> declaration in a Maven POM.</summary>
public sealed record MavenParentReference(
    string? GroupId,
    string? ArtifactId,
    string? Version,
    string? RelativePath,
    XmlTriviaElement Element);

/// <summary>Represents a <c>&lt;dependency&gt;</c> declaration in a Maven POM.</summary>
public sealed record MavenDependency(
    string? GroupId,
    string? ArtifactId,
    string? Version,
    string? Scope,
    XmlTriviaElement Element);

/// <summary>
/// Minimal-diff, fail-closed static editor for Maven <c>4.0.0</c> consumer POM and <c>4.1.0</c> build POM documents.
/// Never executes Maven plugins, and unconditionally rejects DTD/XXE payloads.
/// </summary>
public sealed class MavenPomEditor
{
    /// <summary>Maven POM 4.0.0 namespace URI.</summary>
    public const string Pom400Namespace = "http://maven.apache.org/POM/4.0.0";

    /// <summary>Maven POM 4.1.0 namespace URI.</summary>
    public const string Pom410Namespace = "http://maven.apache.org/POM/4.1.0";

    private readonly XmlSpanPatcher _patcher;
    private readonly string _newline;

    private MavenPomEditor(XmlTriviaDocument document)
    {
        XmlTriviaElement root = document.Root;
        if (!string.Equals(root.LocalName, "project", StringComparison.Ordinal))
        {
            throw new FormatException($"Expected Maven POM root element <project>, found <{root.Name}>.");
        }

        string ns = ResolveNamespace(root);
        if (ns.Length > 0
            && !string.Equals(ns, Pom400Namespace, StringComparison.Ordinal)
            && !string.Equals(ns, Pom410Namespace, StringComparison.Ordinal))
        {
            throw new FormatException($"Unsupported Maven POM namespace '{ns}'. Expected '{Pom400Namespace}', '{Pom410Namespace}', or unnamespaced.");
        }

        string? modelVersion = FindChild(root, "modelVersion")?.GetInnerText().Trim();
        if (modelVersion is not null
            && !string.Equals(modelVersion, "4.0.0", StringComparison.Ordinal)
            && !string.Equals(modelVersion, "4.1.0", StringComparison.Ordinal))
        {
            throw new FormatException($"Unsupported Maven modelVersion '{modelVersion}'. Expected '4.0.0' or '4.1.0'.");
        }

        Document = document;
        NamespaceUri = ns;
        ModelVersion = modelVersion ?? (string.Equals(ns, Pom410Namespace, StringComparison.Ordinal) ? "4.1.0" : "4.0.0");
        _patcher = new XmlSpanPatcher(document);
        _newline = BuildToolsXmlHelper.DetectNewline(document);
    }

    /// <summary>Gets the underlying immutable <see cref="XmlTriviaDocument"/>.</summary>
    public XmlTriviaDocument Document { get; }

    /// <summary>Gets the resolved POM namespace URI.</summary>
    public string NamespaceUri { get; }

    /// <summary>Gets the Maven POM model version (<c>4.0.0</c> or <c>4.1.0</c>).</summary>
    public string ModelVersion { get; }

    /// <summary>Gets the number of queued minimal-diff edits.</summary>
    public int EditCount => _patcher.EditCount;

    /// <summary>Gets the <c>&lt;groupId&gt;</c> value, if present directly on <c>&lt;project&gt;</c>.</summary>
    public string? GroupId => FindChild(Document.Root, "groupId")?.GetInnerText();

    /// <summary>Gets the <c>&lt;artifactId&gt;</c> value, if present directly on <c>&lt;project&gt;</c>.</summary>
    public string? ArtifactId => FindChild(Document.Root, "artifactId")?.GetInnerText();

    /// <summary>Gets the <c>&lt;version&gt;</c> value, if present directly on <c>&lt;project&gt;</c>.</summary>
    public string? Version => FindChild(Document.Root, "version")?.GetInnerText();

    /// <summary>Gets the <c>&lt;parent&gt;</c> reference, if declared.</summary>
    public MavenParentReference? Parent
    {
        get
        {
            XmlTriviaElement? parent = FindChild(Document.Root, "parent");
            if (parent is null)
            {
                return null;
            }

            return new MavenParentReference(
                FindChild(parent, "groupId")?.GetInnerText(),
                FindChild(parent, "artifactId")?.GetInnerText(),
                FindChild(parent, "version")?.GetInnerText(),
                FindChild(parent, "relativePath")?.GetInnerText(),
                parent);
        }
    }

    /// <summary>Gets all declared <c>&lt;module&gt;</c> entries in document order.</summary>
    public IReadOnlyList<string> Modules
    {
        get
        {
            var results = new List<string>();
            XmlTriviaElement? modules = FindChild(Document.Root, "modules");
            if (modules is null)
            {
                return results;
            }

            foreach (XmlTriviaElement child in modules.Elements())
            {
                if (string.Equals(child.LocalName, "module", StringComparison.Ordinal))
                {
                    results.Add(child.GetInnerText());
                }
            }

            return results;
        }
    }

    /// <summary>Gets all declared <c>&lt;properties&gt;</c> entries in document order.</summary>
    public IReadOnlyDictionary<string, string> Properties
    {
        get
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            XmlTriviaElement? props = FindChild(Document.Root, "properties");
            if (props is null)
            {
                return map;
            }

            foreach (XmlTriviaElement child in props.Elements())
            {
                map[child.LocalName] = child.GetInnerText();
            }

            return map;
        }
    }

    /// <summary>Gets all declared <c>&lt;dependency&gt;</c> entries under <c>&lt;dependencies&gt;</c> and <c>&lt;dependencyManagement&gt;</c>.</summary>
    public IReadOnlyList<MavenDependency> Dependencies
    {
        get
        {
            var list = new List<MavenDependency>();
            CollectDependencies(FindChild(Document.Root, "dependencies"), list);
            XmlTriviaElement? dm = FindChild(Document.Root, "dependencyManagement");
            if (dm is not null)
            {
                CollectDependencies(FindChild(dm, "dependencies"), list);
            }

            return list;
        }
    }

    /// <summary>Parses a UTF-8 Maven POM buffer.</summary>
    public static MavenPomEditor Parse(ReadOnlySpan<byte> utf8Xml, XmlTriviaOptions options = default) =>
        new(XmlTriviaDocument.Parse(utf8Xml, options));

    /// <summary>Parses a Maven POM string.</summary>
    public static MavenPomEditor Parse(string xml, XmlTriviaOptions options = default) =>
        new(XmlTriviaDocument.Parse(xml, options));

    /// <summary>Validates <c>&lt;parent&gt;&lt;relativePath&gt;</c> (when non-empty) and all <c>&lt;module&gt;</c> paths against <paramref name="containment"/>.</summary>
    public IReadOnlyList<BuildPathValidationResult> ValidatePaths(BuildPathContainmentPolicy containment, string? pomRelativeDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(containment);
        var results = new List<BuildPathValidationResult>();
        MavenParentReference? parent = Parent;
        if (parent is not null && !string.IsNullOrWhiteSpace(parent.RelativePath))
        {
            results.Add(containment.Evaluate(parent.RelativePath, pomRelativeDirectory));
        }

        IReadOnlyList<string> modules = Modules;
        for (int i = 0; i < modules.Count; i++)
        {
            results.Add(containment.Evaluate(modules[i], pomRelativeDirectory));
        }

        return results;
    }

    /// <summary>Updates the direct <c>&lt;version&gt;</c> element on <c>&lt;project&gt;</c>.</summary>
    public MavenPomEditor SetVersion(string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        XmlTriviaElement verElem = FindChild(Document.Root, "version")
            ?? throw new KeyNotFoundException("POM does not contain a direct <version> element.");
        _patcher.ReplaceElementText(verElem, version);
        return this;
    }

    /// <summary>Updates or inserts a property entry under <c>&lt;properties&gt;</c>.</summary>
    public MavenPomEditor SetProperty(string propertyName, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        ArgumentNullException.ThrowIfNull(value);

        XmlTriviaElement? props = FindChild(Document.Root, "properties");
        string prefix = props is not null
            ? BuildToolsXmlHelper.PrefixOf(props)
            : BuildToolsXmlHelper.PrefixOf(Document.Root);
        string entryName = prefix.Length > 0 ? prefix + propertyName : propertyName;
        if (props is not null)
        {
            XmlTriviaElement? existing = FindChild(props, propertyName);
            if (existing is not null)
            {
                _patcher.ReplaceElementText(existing, value);
                return this;
            }

            XmlTriviaElement? anchor = BuildToolsXmlHelper.FindLastChildElement(props);
            if (anchor is not null)
            {
                string indent = BuildToolsXmlHelper.DetectLeadingLineBreakAndIndent(anchor, _newline, "    ");
                _patcher.InsertElementAfter(anchor, writer =>
                {
                    BuildToolsXmlHelper.WriteWhitespace(writer, indent, topLevel: true);
                    writer.StartElement(entryName);
                    writer.Text(value);
                    writer.FullEndElement();
                });
                return this;
            }

            BuildToolsXmlHelper.ReplaceEmptyContainer(_patcher, props, writer =>
            {
                writer.StartElement(entryName);
                writer.Text(value);
                writer.FullEndElement();
            }, _newline);
            return this;
        }

        XmlTriviaElement? rootAnchor = BuildToolsXmlHelper.FindLastChildElement(Document.Root);
        if (rootAnchor is null)
        {
            throw new InvalidOperationException("Cannot insert <properties> into an empty <project> element.");
        }

        string groupIndent = BuildToolsXmlHelper.DetectLeadingLineBreakAndIndent(rootAnchor, _newline, "  ");
        string childIndent = groupIndent + "  ";
        string propsName = prefix.Length > 0 ? prefix + "properties" : "properties";
        _patcher.InsertElementAfter(rootAnchor, writer =>
        {
            BuildToolsXmlHelper.WriteWhitespace(writer, groupIndent, topLevel: true);
            writer.StartElement(propsName);
            BuildToolsXmlHelper.WriteWhitespace(writer, childIndent, topLevel: false);
            writer.StartElement(entryName);
            writer.Text(value);
            writer.FullEndElement();
            BuildToolsXmlHelper.WriteWhitespace(writer, groupIndent, topLevel: false);
            writer.EndElement();
        });
        return this;
    }

    /// <summary>Updates the <c>&lt;version&gt;</c> element of the first dependency matching <paramref name="groupId"/> and <paramref name="artifactId"/>.</summary>
    public MavenPomEditor SetDependencyVersion(string groupId, string artifactId, string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(groupId);
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactId);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);

        IReadOnlyList<MavenDependency> deps = Dependencies;
        for (int i = 0; i < deps.Count; i++)
        {
            MavenDependency dep = deps[i];
            if (string.Equals(dep.GroupId, groupId, StringComparison.Ordinal)
                && string.Equals(dep.ArtifactId, artifactId, StringComparison.Ordinal))
            {
                XmlTriviaElement? verElem = FindChild(dep.Element, "version");
                if (verElem is not null)
                {
                    _patcher.ReplaceElementText(verElem, version);
                    return this;
                }

                XmlTriviaElement? last = BuildToolsXmlHelper.FindLastChildElement(dep.Element);
                if (last is null)
                {
                    throw new InvalidOperationException("Cannot insert <version> into an empty <dependency> element.");
                }

                string depPrefix = BuildToolsXmlHelper.PrefixOf(dep.Element);
                string versionElemName = depPrefix.Length > 0 ? depPrefix + "version" : "version";
                string indent = BuildToolsXmlHelper.DetectLeadingLineBreakAndIndent(last, _newline, "      ");
                _patcher.InsertElementAfter(last, writer =>
                {
                    BuildToolsXmlHelper.WriteWhitespace(writer, indent, topLevel: true);
                    writer.StartElement(versionElemName);
                    writer.Text(version);
                    writer.FullEndElement();
                });
                return this;
            }
        }

        throw new KeyNotFoundException($"Maven dependency '{groupId}:{artifactId}' was not found.");
    }

    /// <summary>Adds a <c>&lt;module&gt;</c> entry, optionally enforcing repository path containment.</summary>
    public MavenPomEditor AddModule(string modulePath, BuildPathContainmentPolicy? containment = null, string? pomRelativeDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modulePath);
        if (containment is not null)
        {
            containment.ResolveAndEnsureContained(modulePath, pomRelativeDirectory);
        }

        XmlTriviaElement? modules = FindChild(Document.Root, "modules");
        string prefix = modules is not null
            ? BuildToolsXmlHelper.PrefixOf(modules)
            : BuildToolsXmlHelper.PrefixOf(Document.Root);
        string moduleName = prefix.Length > 0 ? prefix + "module" : "module";
        if (modules is not null)
        {
            XmlTriviaElement? anchor = BuildToolsXmlHelper.FindLastChildElement(modules);
            if (anchor is not null)
            {
                string indent = BuildToolsXmlHelper.DetectLeadingLineBreakAndIndent(anchor, _newline, "    ");
                _patcher.InsertElementAfter(anchor, writer =>
                {
                    BuildToolsXmlHelper.WriteWhitespace(writer, indent, topLevel: true);
                    writer.StartElement(moduleName);
                    writer.Text(modulePath);
                    writer.FullEndElement();
                });
                return this;
            }

            BuildToolsXmlHelper.ReplaceEmptyContainer(_patcher, modules, writer =>
            {
                writer.StartElement(moduleName);
                writer.Text(modulePath);
                writer.FullEndElement();
            }, _newline);
            return this;
        }

        XmlTriviaElement? rootAnchor = BuildToolsXmlHelper.FindLastChildElement(Document.Root);
        if (rootAnchor is null)
        {
            throw new InvalidOperationException("Cannot insert <modules> into an empty <project> element.");
        }

        string groupIndent = BuildToolsXmlHelper.DetectLeadingLineBreakAndIndent(rootAnchor, _newline, "  ");
        string childIndent = groupIndent + "  ";
        string modulesName = prefix.Length > 0 ? prefix + "modules" : "modules";
        _patcher.InsertElementAfter(rootAnchor, writer =>
        {
            BuildToolsXmlHelper.WriteWhitespace(writer, groupIndent, topLevel: true);
            writer.StartElement(modulesName);
            BuildToolsXmlHelper.WriteWhitespace(writer, childIndent, topLevel: false);
            writer.StartElement(moduleName);
            writer.Text(modulePath);
            writer.FullEndElement();
            BuildToolsXmlHelper.WriteWhitespace(writer, groupIndent, topLevel: false);
            writer.EndElement();
        });
        return this;
    }

    /// <summary>Removes the first <c>&lt;module&gt;</c> matching <paramref name="modulePath"/>.</summary>
    public MavenPomEditor RemoveModule(string modulePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modulePath);
        XmlTriviaElement? modules = FindChild(Document.Root, "modules");
        if (modules is not null)
        {
            foreach (XmlTriviaElement child in modules.Elements())
            {
                if (string.Equals(child.LocalName, "module", StringComparison.Ordinal)
                    && string.Equals(child.GetInnerText(), modulePath, StringComparison.Ordinal))
                {
                    _patcher.RemoveElement(child);
                    return this;
                }
            }
        }

        throw new KeyNotFoundException($"Maven module '{modulePath}' was not found.");
    }

    /// <summary>Writes the patched UTF-8 POM XML to <paramref name="destination"/>.</summary>
    public void Save(IBufferWriter<byte> destination) => _patcher.SaveMinimalDiff(destination);

    /// <summary>Returns the patched document as a UTF-8 byte array.</summary>
    public byte[] ToUtf8Bytes() => _patcher.ToUtf8Bytes();

    /// <summary>Returns the patched document as a UTF-16 string.</summary>
    public string ToXmlString() => _patcher.ToXmlString();

    private static void CollectDependencies(XmlTriviaElement? depsElement, List<MavenDependency> list)
    {
        if (depsElement is null)
        {
            return;
        }

        foreach (XmlTriviaElement child in depsElement.Elements())
        {
            if (!string.Equals(child.LocalName, "dependency", StringComparison.Ordinal))
            {
                continue;
            }

            list.Add(new MavenDependency(
                FindChild(child, "groupId")?.GetInnerText(),
                FindChild(child, "artifactId")?.GetInnerText(),
                FindChild(child, "version")?.GetInnerText(),
                FindChild(child, "scope")?.GetInnerText(),
                child));
        }
    }

    private static XmlTriviaElement? FindChild(XmlTriviaElement parent, string localName)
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

    private static string ResolveNamespace(XmlTriviaElement root)
    {
        if (root.Prefix.Length > 0)
        {
            return root.GetAttribute("xmlns:" + root.Prefix)?.DecodedValue ?? string.Empty;
        }

        return root.GetAttribute("xmlns")?.DecodedValue ?? string.Empty;
    }
}
