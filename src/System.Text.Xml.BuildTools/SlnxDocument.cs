using System.Buffers;
using System.Text.Xml.Trivia;

namespace System.Text.Xml.BuildTools;

/// <summary>Represents a <c>&lt;Project&gt;</c> entry inside a <c>.slnx</c> solution file.</summary>
public sealed record SlnxProjectEntry(
    string Path,
    string? FolderName,
    string? TypeId,
    XmlTriviaElement Element);

/// <summary>Represents a <c>&lt;Folder&gt;</c> entry inside a <c>.slnx</c> solution file.</summary>
public sealed record SlnxFolderEntry(
    string Name,
    IReadOnlyList<SlnxProjectEntry> Projects,
    IReadOnlyList<string> Files,
    XmlTriviaElement Element);

/// <summary>
/// Minimal-diff, fail-closed editor for modern <c>.slnx</c> XML solution files built on <see cref="XmlTriviaDocument"/>
/// and <see cref="XmlSpanPatcher"/>.
/// </summary>
public sealed class SlnxDocument
{
    private readonly XmlSpanPatcher _patcher;
    private readonly string _newline;

    private SlnxDocument(XmlTriviaDocument document)
    {
        if (!string.Equals(document.Root.LocalName, "Solution", StringComparison.Ordinal))
        {
            throw new FormatException($"Expected .slnx root element <Solution>, found <{document.Root.Name}>.");
        }

        Document = document;
        _patcher = new XmlSpanPatcher(document);
        _newline = BuildToolsXmlHelper.DetectNewline(document);
    }

    /// <summary>Gets the underlying immutable <see cref="XmlTriviaDocument"/>.</summary>
    public XmlTriviaDocument Document { get; }

    /// <summary>Gets the number of queued minimal-diff edits.</summary>
    public int EditCount => _patcher.EditCount;

    /// <summary>Gets all <c>&lt;Project&gt;</c> entries in document order (both root-level and inside folders).</summary>
    public IReadOnlyList<SlnxProjectEntry> Projects
    {
        get
        {
            var projects = new List<SlnxProjectEntry>();
            CollectProjects(Document.Root, folderName: null, projects);
            return projects;
        }
    }

    /// <summary>Gets all <c>&lt;Folder&gt;</c> entries in document order.</summary>
    public IReadOnlyList<SlnxFolderEntry> Folders
    {
        get
        {
            var folders = new List<SlnxFolderEntry>();
            foreach (XmlTriviaElement child in Document.Root.Elements())
            {
                if (!string.Equals(child.LocalName, "Folder", StringComparison.Ordinal))
                {
                    continue;
                }

                string folderName = BuildToolsXmlHelper.GetElementAttributeValue(child, "Name") ?? string.Empty;
                var folderProjects = new List<SlnxProjectEntry>();
                var files = new List<string>();
                foreach (XmlTriviaElement nested in child.Elements())
                {
                    if (string.Equals(nested.LocalName, "Project", StringComparison.Ordinal))
                    {
                        folderProjects.Add(new SlnxProjectEntry(
                            BuildToolsXmlHelper.GetElementAttributeValue(nested, "Path") ?? string.Empty,
                            folderName,
                            BuildToolsXmlHelper.GetElementAttributeValue(nested, "Type"),
                            nested));
                    }
                    else if (string.Equals(nested.LocalName, "File", StringComparison.Ordinal))
                    {
                        string? filePath = BuildToolsXmlHelper.GetElementAttributeValue(nested, "Path");
                        if (filePath is not null)
                        {
                            files.Add(filePath);
                        }
                    }
                }

                folders.Add(new SlnxFolderEntry(folderName, folderProjects, files, child));
            }

            return folders;
        }
    }

    /// <summary>Parses a UTF-8 <c>.slnx</c> XML buffer.</summary>
    public static SlnxDocument Parse(ReadOnlySpan<byte> utf8Xml, XmlTriviaOptions options = default) =>
        new(XmlTriviaDocument.Parse(utf8Xml, options));

    /// <summary>Parses a <c>.slnx</c> XML string.</summary>
    public static SlnxDocument Parse(string xml, XmlTriviaOptions options = default) =>
        new(XmlTriviaDocument.Parse(xml, options));

    /// <summary>Validates all <c>&lt;Project Path="..."&gt;</c> paths against <paramref name="containment"/>.</summary>
    public IReadOnlyList<BuildPathValidationResult> ValidateProjectPaths(BuildPathContainmentPolicy containment)
    {
        ArgumentNullException.ThrowIfNull(containment);
        IReadOnlyList<SlnxProjectEntry> projects = Projects;
        var results = new List<BuildPathValidationResult>(projects.Count);
        for (int i = 0; i < projects.Count; i++)
        {
            results.Add(containment.Evaluate(projects[i].Path));
        }

        return results;
    }

    /// <summary>Validates all <c>&lt;File Path="..."&gt;</c> paths against <paramref name="containment"/>.</summary>
    public IReadOnlyList<BuildPathValidationResult> ValidateFilePaths(BuildPathContainmentPolicy containment)
    {
        ArgumentNullException.ThrowIfNull(containment);
        IReadOnlyList<SlnxFolderEntry> folders = Folders;
        var results = new List<BuildPathValidationResult>();
        for (int i = 0; i < folders.Count; i++)
        {
            IReadOnlyList<string> files = folders[i].Files;
            for (int j = 0; j < files.Count; j++)
            {
                results.Add(containment.Evaluate(files[j]));
            }
        }

        return results;
    }

    /// <summary>Adds a <c>&lt;Project Path="..." /&gt;</c> entry using minimal-diff insertion.</summary>
    public SlnxDocument AddProject(
        string projectPath,
        string? folderName = null,
        string? typeId = null,
        BuildPathContainmentPolicy? containment = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        if (containment is not null)
        {
            containment.ResolveAndEnsureContained(projectPath);
        }

        void WriteProjectElement(Utf8XmlWriter writer)
        {
            writer.StartElement("Project");
            writer.Attribute("Path", projectPath);
            if (typeId is not null)
            {
                writer.Attribute("Type", typeId);
            }

            writer.EndElement();
        }

        if (folderName is not null)
        {
            XmlTriviaElement? existingFolder = FindFolderElement(folderName);
            if (existingFolder is not null)
            {
                XmlTriviaElement? lastInFolder = BuildToolsXmlHelper.FindLastChildElement(existingFolder);
                if (lastInFolder is not null)
                {
                    string indent = BuildToolsXmlHelper.DetectLeadingLineBreakAndIndent(lastInFolder, _newline, "    ");
                    _patcher.InsertElementAfter(lastInFolder, writer =>
                    {
                        BuildToolsXmlHelper.WriteWhitespace(writer, indent, topLevel: true);
                        WriteProjectElement(writer);
                    });
                    return this;
                }

                BuildToolsXmlHelper.ReplaceEmptyContainer(_patcher, existingFolder, WriteProjectElement, _newline);
                return this;
            }

            XmlTriviaElement? rootAnchor = BuildToolsXmlHelper.FindLastChildElement(Document.Root);
            if (rootAnchor is null)
            {
                throw new InvalidOperationException("Cannot insert a folder into an empty <Solution> element.");
            }

            string folderIndent = BuildToolsXmlHelper.DetectLeadingLineBreakAndIndent(rootAnchor, _newline, "  ");
            string childIndent = folderIndent + "  ";
            _patcher.InsertElementAfter(rootAnchor, writer =>
            {
                BuildToolsXmlHelper.WriteWhitespace(writer, folderIndent, topLevel: true);
                writer.StartElement("Folder");
                writer.Attribute("Name", folderName);
                BuildToolsXmlHelper.WriteWhitespace(writer, childIndent, topLevel: false);
                WriteProjectElement(writer);
                BuildToolsXmlHelper.WriteWhitespace(writer, folderIndent, topLevel: false);
                writer.EndElement();
            });
            return this;
        }

        XmlTriviaElement? anchor = BuildToolsXmlHelper.FindLastChildElement(Document.Root);
        if (anchor is null)
        {
            throw new InvalidOperationException("Cannot insert a project into an empty <Solution> element.");
        }

        string rootIndent = BuildToolsXmlHelper.DetectLeadingLineBreakAndIndent(anchor, _newline, "  ");
        _patcher.InsertElementAfter(anchor, writer =>
        {
            BuildToolsXmlHelper.WriteWhitespace(writer, rootIndent, topLevel: true);
            WriteProjectElement(writer);
        });
        return this;
    }

    /// <summary>Removes the first <c>&lt;Project&gt;</c> matching <paramref name="projectPath"/>.</summary>
    public SlnxDocument RemoveProject(string projectPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        IReadOnlyList<SlnxProjectEntry> projects = Projects;
        for (int i = 0; i < projects.Count; i++)
        {
            if (string.Equals(projects[i].Path, projectPath, StringComparison.Ordinal))
            {
                _patcher.RemoveElement(projects[i].Element);
                return this;
            }
        }

        throw new KeyNotFoundException($"Project '{projectPath}' was not found in the .slnx document.");
    }

    /// <summary>Replaces a <c>&lt;Project&gt;</c> entry's <c>Path</c> attribute while preserving quotes and untouched bytes.</summary>
    public SlnxDocument ReplaceProjectPath(string oldPath, string newPath, BuildPathContainmentPolicy? containment = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(oldPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(newPath);
        if (containment is not null)
        {
            containment.ResolveAndEnsureContained(newPath);
        }

        IReadOnlyList<SlnxProjectEntry> projects = Projects;
        for (int i = 0; i < projects.Count; i++)
        {
            if (string.Equals(projects[i].Path, oldPath, StringComparison.Ordinal))
            {
                XmlTriviaAttribute attr = projects[i].Element.GetAttribute("Path")
                    ?? throw new FormatException("Matched <Project> element is missing a Path attribute.");
                _patcher.ReplaceAttributeValue(attr, newPath);
                return this;
            }
        }

        throw new KeyNotFoundException($"Project '{oldPath}' was not found in the .slnx document.");
    }

    /// <summary>Writes the patched UTF-8 <c>.slnx</c> XML to <paramref name="destination"/>.</summary>
    public void Save(IBufferWriter<byte> destination) => _patcher.SaveMinimalDiff(destination);

    /// <summary>Returns the patched document as a UTF-8 byte array.</summary>
    public byte[] ToUtf8Bytes() => _patcher.ToUtf8Bytes();

    /// <summary>Returns the patched document as a UTF-16 string.</summary>
    public string ToXmlString() => _patcher.ToXmlString();

    private static void CollectProjects(XmlTriviaElement container, string? folderName, List<SlnxProjectEntry> output)
    {
        foreach (XmlTriviaElement child in container.Elements())
        {
            if (string.Equals(child.LocalName, "Project", StringComparison.Ordinal))
            {
                output.Add(new SlnxProjectEntry(
                    BuildToolsXmlHelper.GetElementAttributeValue(child, "Path") ?? string.Empty,
                    folderName,
                    BuildToolsXmlHelper.GetElementAttributeValue(child, "Type"),
                    child));
            }
            else if (string.Equals(child.LocalName, "Folder", StringComparison.Ordinal))
            {
                string nestedName = BuildToolsXmlHelper.GetElementAttributeValue(child, "Name") ?? string.Empty;
                CollectProjects(child, nestedName, output);
            }
        }
    }

    private XmlTriviaElement? FindFolderElement(string folderName)
    {
        foreach (XmlTriviaElement child in Document.Root.Elements())
        {
            if (string.Equals(child.LocalName, "Folder", StringComparison.Ordinal)
                && string.Equals(BuildToolsXmlHelper.GetElementAttributeValue(child, "Name"), folderName, StringComparison.Ordinal))
            {
                return child;
            }
        }

        return null;
    }
}
