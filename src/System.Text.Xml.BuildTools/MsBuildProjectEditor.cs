using System.Buffers;
using System.Text.Xml.Trivia;

namespace System.Text.Xml.BuildTools;

/// <summary>Represents an MSBuild property entry extracted in document evaluation order.</summary>
public sealed record MsBuildPropertyEntry(
    string Name,
    string Value,
    string? Condition,
    string? ParentCondition,
    XmlTriviaElement Element,
    int Order);

/// <summary>Represents an MSBuild item entry extracted in document evaluation order.</summary>
public sealed record MsBuildItemEntry(
    string ItemType,
    string? Include,
    string? Update,
    string? Remove,
    string? Version,
    string? Condition,
    string? ParentCondition,
    XmlTriviaElement Element,
    int Order);

/// <summary>Represents an MSBuild <c>&lt;Import&gt;</c> element extracted in document evaluation order.</summary>
public sealed record MsBuildImportEntry(
    string Project,
    string? Sdk,
    string? Condition,
    string? ParentCondition,
    XmlTriviaElement Element,
    int Order);

/// <summary>
/// Minimal-diff, fail-closed static editor for MSBuild <c>.csproj</c>, <c>.props</c>, <c>.targets</c>,
/// and <c>Directory.Packages.props</c> files. Preserves <c>Condition</c>, unevaluated <c>$(Property)</c>
/// expressions, evaluation/import order, comments, quoting, and untouched source bytes.
/// MSBuild tasks and targets are never executed, and DTD/XXE payloads are unconditionally rejected.
/// </summary>
public sealed class MsBuildProjectEditor
{
    private const string ThisFileDirectoryToken = "$(MSBuildThisFileDirectory)";
    private readonly XmlSpanPatcher _patcher;
    private readonly string _newline;

    private MsBuildProjectEditor(XmlTriviaDocument document)
    {
        if (!string.Equals(document.Root.LocalName, "Project", StringComparison.Ordinal))
        {
            throw new FormatException($"Expected MSBuild root element <Project>, found <{document.Root.Name}>.");
        }

        Document = document;
        _patcher = new XmlSpanPatcher(document);
        _newline = BuildToolsXmlHelper.DetectNewline(document);
    }

    /// <summary>Gets the underlying immutable <see cref="XmlTriviaDocument"/>.</summary>
    public XmlTriviaDocument Document { get; }

    /// <summary>Gets the number of queued minimal-diff edits.</summary>
    public int EditCount => _patcher.EditCount;

    /// <summary>Gets a value indicating whether the document defines MSBuild Central Package Management <c>&lt;PackageVersion&gt;</c> items.</summary>
    public bool IsDirectoryPackagesProps => GetPackageVersions().Count > 0;

    /// <summary>Parses a UTF-8 MSBuild XML buffer.</summary>
    public static MsBuildProjectEditor Parse(ReadOnlySpan<byte> utf8Xml, XmlTriviaOptions options = default) =>
        new(XmlTriviaDocument.Parse(utf8Xml, options));

    /// <summary>Parses an MSBuild XML string.</summary>
    public static MsBuildProjectEditor Parse(string xml, XmlTriviaOptions options = default) =>
        new(XmlTriviaDocument.Parse(xml, options));

    /// <summary>Reads and parses an MSBuild file from disk, optionally enforcing <paramref name="containment"/>.</summary>
    public static MsBuildProjectEditor ParseFile(string path, BuildPathContainmentPolicy? containment = null, XmlTriviaOptions options = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        byte[] bytes = BuildToolsXmlHelper.ReadContainedFileBytes(path, containment, options);
        return Parse(bytes, options);
    }

    /// <summary>Returns all direct property entries inside top-level <c>&lt;PropertyGroup&gt;</c> elements in document order.</summary>
    public IReadOnlyList<MsBuildPropertyEntry> GetProperties()
    {
        var results = new List<MsBuildPropertyEntry>();
        int order = 0;
        foreach (XmlTriviaElement child in Document.Root.Elements())
        {
            if (!string.Equals(child.LocalName, "PropertyGroup", StringComparison.Ordinal))
            {
                continue;
            }

            string? parentCond = BuildToolsXmlHelper.GetElementAttributeValue(child, "Condition");
            foreach (XmlTriviaElement prop in child.Elements())
            {
                string? cond = BuildToolsXmlHelper.GetElementAttributeValue(prop, "Condition");
                results.Add(new MsBuildPropertyEntry(prop.LocalName, prop.GetInnerText(), cond, parentCond, prop, order++));
            }
        }

        return results;
    }

    /// <summary>Returns all items matching <paramref name="itemType"/> inside top-level <c>&lt;ItemGroup&gt;</c> elements in document order.</summary>
    public IReadOnlyList<MsBuildItemEntry> GetItems(string itemType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemType);
        var results = new List<MsBuildItemEntry>();
        int order = 0;
        foreach (XmlTriviaElement child in Document.Root.Elements())
        {
            if (!string.Equals(child.LocalName, "ItemGroup", StringComparison.Ordinal))
            {
                continue;
            }

            string? parentCond = BuildToolsXmlHelper.GetElementAttributeValue(child, "Condition");
            foreach (XmlTriviaElement item in child.Elements())
            {
                if (!string.Equals(item.LocalName, itemType, StringComparison.Ordinal))
                {
                    continue;
                }

                string? version = item.GetAttribute("Version")?.DecodedValue
                    ?? item.Element("Version")?.GetInnerText();
                results.Add(new MsBuildItemEntry(
                    item.LocalName,
                    BuildToolsXmlHelper.GetElementAttributeValue(item, "Include"),
                    BuildToolsXmlHelper.GetElementAttributeValue(item, "Update"),
                    BuildToolsXmlHelper.GetElementAttributeValue(item, "Remove"),
                    version,
                    BuildToolsXmlHelper.GetElementAttributeValue(item, "Condition"),
                    parentCond,
                    item,
                    order++));
            }
        }

        return results;
    }

    /// <summary>Returns all <c>&lt;PackageReference&gt;</c> items in document order.</summary>
    public IReadOnlyList<MsBuildItemEntry> GetPackageReferences() => GetItems("PackageReference");

    /// <summary>Returns all <c>&lt;PackageVersion&gt;</c> items in document order.</summary>
    public IReadOnlyList<MsBuildItemEntry> GetPackageVersions() => GetItems("PackageVersion");

    /// <summary>Returns all <c>&lt;ProjectReference&gt;</c> items in document order.</summary>
    public IReadOnlyList<MsBuildItemEntry> GetProjectReferences() => GetItems("ProjectReference");

    /// <summary>Returns all top-level <c>&lt;Import&gt;</c> elements in document order.</summary>
    public IReadOnlyList<MsBuildImportEntry> GetImports()
    {
        var results = new List<MsBuildImportEntry>();
        int order = 0;
        foreach (XmlTriviaElement child in Document.Root.Elements())
        {
            if (string.Equals(child.LocalName, "Import", StringComparison.Ordinal))
            {
                string project = BuildToolsXmlHelper.GetElementAttributeValue(child, "Project") ?? string.Empty;
                results.Add(new MsBuildImportEntry(
                    project,
                    BuildToolsXmlHelper.GetElementAttributeValue(child, "Sdk"),
                    BuildToolsXmlHelper.GetElementAttributeValue(child, "Condition"),
                    null,
                    child,
                    order++));
            }
            else if (string.Equals(child.LocalName, "ImportGroup", StringComparison.Ordinal))
            {
                string? parentCond = BuildToolsXmlHelper.GetElementAttributeValue(child, "Condition");
                foreach (XmlTriviaElement imp in child.Elements())
                {
                    if (!string.Equals(imp.LocalName, "Import", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    string project = BuildToolsXmlHelper.GetElementAttributeValue(imp, "Project") ?? string.Empty;
                    results.Add(new MsBuildImportEntry(
                        project,
                        BuildToolsXmlHelper.GetElementAttributeValue(imp, "Sdk"),
                        BuildToolsXmlHelper.GetElementAttributeValue(imp, "Condition"),
                        parentCond,
                        imp,
                        order++));
                }
            }
        }

        return results;
    }

    /// <summary>Validates all <c>&lt;Import&gt;</c> paths against <paramref name="containment"/>.</summary>
    public IReadOnlyList<BuildPathValidationResult> ValidateImports(BuildPathContainmentPolicy containment, string? projectRelativeDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(containment);
        IReadOnlyList<MsBuildImportEntry> imports = GetImports();
        var results = new List<BuildPathValidationResult>(imports.Count);
        for (int i = 0; i < imports.Count; i++)
        {
            string project = imports[i].Project;
            if (!string.IsNullOrEmpty(projectRelativeDirectory)
                && project.StartsWith(ThisFileDirectoryToken, StringComparison.Ordinal))
            {
                string suffix = project[ThisFileDirectoryToken.Length..].TrimStart('/', '\\');
                results.Add(containment.Evaluate(suffix, projectRelativeDirectory));
            }
            else
            {
                results.Add(containment.Evaluate(project, projectRelativeDirectory));
            }
        }

        return results;
    }

    /// <summary>Validates all <c>&lt;ProjectReference Include="..."&gt;</c> paths against <paramref name="containment"/>.</summary>
    public IReadOnlyList<BuildPathValidationResult> ValidateProjectReferences(BuildPathContainmentPolicy containment, string? projectRelativeDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(containment);
        IReadOnlyList<MsBuildItemEntry> refs = GetProjectReferences();
        var results = new List<BuildPathValidationResult>(refs.Count);
        for (int i = 0; i < refs.Count; i++)
        {
            string? path = refs[i].Include ?? refs[i].Update;
            results.Add(containment.Evaluate(path, projectRelativeDirectory));
        }

        return results;
    }

    /// <summary>
    /// Updates an existing MSBuild property value (preserving <c>Condition</c>, comments, and untouched bytes),
    /// or inserts a new property element into a matching <c>&lt;PropertyGroup&gt;</c> if not found.
    /// </summary>
    public MsBuildProjectEditor SetProperty(string name, string value, string? condition = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);

        IReadOnlyList<MsBuildPropertyEntry> props = GetProperties();
        for (int i = 0; i < props.Count; i++)
        {
            MsBuildPropertyEntry entry = props[i];
            if (!string.Equals(entry.Name, name, StringComparison.Ordinal))
            {
                continue;
            }

            if (condition is not null && !string.Equals(entry.Condition ?? entry.ParentCondition, condition, StringComparison.Ordinal))
            {
                continue;
            }

            _patcher.ReplaceElementText(entry.Element, value);
            return this;
        }

        XmlTriviaElement? targetGroup = FindGroup("PropertyGroup", condition);
        if (targetGroup is not null)
        {
            XmlTriviaElement? anchor = BuildToolsXmlHelper.FindLastChildElement(targetGroup);
            if (anchor is not null)
            {
                string indent = BuildToolsXmlHelper.DetectLeadingLineBreakAndIndent(anchor, _newline, "    ");
                _patcher.InsertElementAfter(anchor, writer =>
                {
                    BuildToolsXmlHelper.WriteWhitespace(writer, indent, topLevel: true);
                    writer.StartElement(name);
                    writer.Text(value);
                    writer.FullEndElement();
                });
                return this;
            }

            bool includePropCondition = condition is not null
                && !string.Equals(BuildToolsXmlHelper.GetElementAttributeValue(targetGroup, "Condition"), condition, StringComparison.Ordinal);
            BuildToolsXmlHelper.ReplaceEmptyContainer(_patcher, targetGroup, writer =>
            {
                writer.StartElement(name);
                if (includePropCondition)
                {
                    writer.Attribute("Condition", condition!);
                }

                writer.Text(value);
                writer.FullEndElement();
            }, _newline);
            return this;
        }

        XmlTriviaElement? rootAnchor = BuildToolsXmlHelper.FindLastChildElement(Document.Root);
        if (rootAnchor is null)
        {
            throw new InvalidOperationException("Cannot insert a property into an empty <Project> element.");
        }

        string groupIndent = BuildToolsXmlHelper.DetectLeadingLineBreakAndIndent(rootAnchor, _newline, "  ");
        string childIndent = groupIndent + "  ";
        _patcher.InsertElementAfter(rootAnchor, writer =>
        {
            BuildToolsXmlHelper.WriteWhitespace(writer, groupIndent, topLevel: true);
            writer.StartElement("PropertyGroup");
            if (condition is not null)
            {
                writer.Attribute("Condition", condition);
            }

            BuildToolsXmlHelper.WriteWhitespace(writer, childIndent, topLevel: false);
            writer.StartElement(name);
            writer.Text(value);
            writer.FullEndElement();
            BuildToolsXmlHelper.WriteWhitespace(writer, groupIndent, topLevel: false);
            writer.EndElement();
        });
        return this;
    }

    /// <summary>
    /// Updates or inserts a Central Package Management <c>&lt;PackageVersion Include="..." Version="..." /&gt;</c> item.
    /// </summary>
    public MsBuildProjectEditor SetPackageVersion(string packageId, string version, string? condition = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        return SetPackageItemVersionCore("PackageVersion", packageId, version, condition, insertIfMissing: true);
    }

    /// <summary>
    /// Updates a <c>&lt;PackageReference Include="..." Version="..." /&gt;</c> item's version (attribute or child element),
    /// preserving original quote delimiter, <c>Condition</c>, comments, and untouched bytes.
    /// </summary>
    public MsBuildProjectEditor SetPackageReferenceVersion(string packageId, string version, string? condition = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        return SetPackageItemVersionCore("PackageReference", packageId, version, condition, insertIfMissing: false);
    }

    /// <summary>Adds a <c>&lt;PackageReference&gt;</c> item using minimal-diff insertion.</summary>
    public MsBuildProjectEditor AddPackageReference(string packageId, string? version = null, string? condition = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        return InsertItem("PackageReference", packageId, version, condition);
    }

    /// <summary>Removes a matching <c>&lt;PackageReference&gt;</c> item.</summary>
    public MsBuildProjectEditor RemovePackageReference(string packageId, string? condition = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        IReadOnlyList<MsBuildItemEntry> refs = GetPackageReferences();
        for (int i = 0; i < refs.Count; i++)
        {
            MsBuildItemEntry entry = refs[i];
            if (!string.Equals(entry.Include, packageId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (condition is not null && !string.Equals(entry.Condition ?? entry.ParentCondition, condition, StringComparison.Ordinal))
            {
                continue;
            }

            _patcher.RemoveElement(entry.Element);
            return this;
        }

        throw new KeyNotFoundException($"PackageReference '{packageId}' was not found.");
    }

    /// <summary>Updates the <c>Project</c> attribute of an existing <c>&lt;Import&gt;</c> element, optionally verifying containment.</summary>
    public MsBuildProjectEditor SetImportProject(
        string existingProject,
        string newProject,
        BuildPathContainmentPolicy? containment = null,
        string? projectRelativeDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(existingProject);
        ArgumentException.ThrowIfNullOrWhiteSpace(newProject);
        if (containment is not null)
        {
            containment.ResolveAndEnsureContained(newProject, projectRelativeDirectory);
        }

        IReadOnlyList<MsBuildImportEntry> imports = GetImports();
        for (int i = 0; i < imports.Count; i++)
        {
            if (string.Equals(imports[i].Project, existingProject, StringComparison.Ordinal))
            {
                XmlTriviaAttribute? attr = imports[i].Element.GetAttribute("Project");
                if (attr is not null)
                {
                    _patcher.ReplaceAttributeValue(attr, newProject);
                    return this;
                }
            }
        }

        throw new KeyNotFoundException($"Import '{existingProject}' was not found.");
    }

    /// <summary>Writes the patched UTF-8 MSBuild XML to <paramref name="destination"/>.</summary>
    public void Save(IBufferWriter<byte> destination) => _patcher.SaveMinimalDiff(destination);

    /// <summary>Returns the patched document as a UTF-8 byte array.</summary>
    public byte[] ToUtf8Bytes() => _patcher.ToUtf8Bytes();

    /// <summary>Returns the patched document as a UTF-16 string.</summary>
    public string ToXmlString() => _patcher.ToXmlString();

    private MsBuildProjectEditor SetPackageItemVersionCore(
        string itemType,
        string packageId,
        string version,
        string? condition,
        bool insertIfMissing)
    {
        IReadOnlyList<MsBuildItemEntry> items = GetItems(itemType);
        for (int i = 0; i < items.Count; i++)
        {
            MsBuildItemEntry entry = items[i];
            if (!string.Equals(entry.Include, packageId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (condition is not null && !string.Equals(entry.Condition ?? entry.ParentCondition, condition, StringComparison.Ordinal))
            {
                continue;
            }

            XmlTriviaAttribute? attr = entry.Element.GetAttribute("Version");
            if (attr is not null)
            {
                _patcher.ReplaceAttributeValue(attr, version);
                return this;
            }

            XmlTriviaElement? childVer = entry.Element.Element("Version");
            if (childVer is not null)
            {
                _patcher.ReplaceElementText(childVer, version);
                return this;
            }

            _patcher.SetAttribute(entry.Element, "Version", version);
            return this;
        }

        if (!insertIfMissing)
        {
            throw new KeyNotFoundException($"{itemType} '{packageId}' was not found.");
        }

        return InsertItem(itemType, packageId, version, condition);
    }

    private MsBuildProjectEditor InsertItem(string itemType, string include, string? version, string? condition)
    {
        void WriteItem(Utf8XmlWriter writer)
        {
            writer.StartElement(itemType);
            writer.Attribute("Include", include);
            if (version is not null)
            {
                writer.Attribute("Version", version);
            }

            if (condition is not null)
            {
                writer.Attribute("Condition", condition);
            }

            writer.EndElement();
        }

        IReadOnlyList<MsBuildItemEntry> existing = GetItems(itemType);
        for (int i = existing.Count - 1; i >= 0; i--)
        {
            if (string.Equals(existing[i].ParentCondition, condition, StringComparison.Ordinal))
            {
                XmlTriviaElement anchor = existing[i].Element;
                string indent = BuildToolsXmlHelper.DetectLeadingLineBreakAndIndent(anchor, _newline, "    ");
                _patcher.InsertElementAfter(anchor, writer =>
                {
                    BuildToolsXmlHelper.WriteWhitespace(writer, indent, topLevel: true);
                    WriteItem(writer);
                });
                return this;
            }
        }

        XmlTriviaElement? targetGroup = FindGroup("ItemGroup", condition);
        if (targetGroup is not null)
        {
            XmlTriviaElement? anchor = BuildToolsXmlHelper.FindLastChildElement(targetGroup);
            if (anchor is not null)
            {
                string indent = BuildToolsXmlHelper.DetectLeadingLineBreakAndIndent(anchor, _newline, "    ");
                _patcher.InsertElementAfter(anchor, writer =>
                {
                    BuildToolsXmlHelper.WriteWhitespace(writer, indent, topLevel: true);
                    WriteItem(writer);
                });
                return this;
            }

            BuildToolsXmlHelper.ReplaceEmptyContainer(_patcher, targetGroup, WriteItem, _newline);
            return this;
        }

        XmlTriviaElement? rootAnchor = BuildToolsXmlHelper.FindLastChildElement(Document.Root);
        if (rootAnchor is null)
        {
            throw new InvalidOperationException("Cannot insert an item into an empty <Project> element.");
        }

        string groupIndent = BuildToolsXmlHelper.DetectLeadingLineBreakAndIndent(rootAnchor, _newline, "  ");
        string childIndent = groupIndent + "  ";
        _patcher.InsertElementAfter(rootAnchor, writer =>
        {
            BuildToolsXmlHelper.WriteWhitespace(writer, groupIndent, topLevel: true);
            writer.StartElement("ItemGroup");
            if (condition is not null)
            {
                writer.Attribute("Condition", condition);
            }

            BuildToolsXmlHelper.WriteWhitespace(writer, childIndent, topLevel: false);
            WriteItem(writer);
            BuildToolsXmlHelper.WriteWhitespace(writer, groupIndent, topLevel: false);
            writer.EndElement();
        });
        return this;
    }

    private XmlTriviaElement? FindGroup(string groupName, string? condition)
    {
        foreach (XmlTriviaElement child in Document.Root.Elements())
        {
            if (!string.Equals(child.LocalName, groupName, StringComparison.Ordinal))
            {
                continue;
            }

            string? groupCond = BuildToolsXmlHelper.GetElementAttributeValue(child, "Condition");
            if (string.Equals(groupCond, condition, StringComparison.Ordinal))
            {
                return child;
            }
        }

        return null;
    }
}
