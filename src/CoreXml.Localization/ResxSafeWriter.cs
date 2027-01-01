using System.Buffers;
using CoreXml.Trivia;

namespace CoreXml.Localization;

/// <summary>
/// Fail-closed, NativeAOT-compatible <c>.resx</c> writer over <see cref="Utf8XmlWriter"/> and minimal-diff
/// <see cref="XmlSpanPatcher"/>. Refuses unsafe types, non-empty mimetypes, and repository-escaping
/// <c>ResXFileRef</c> paths.
/// </summary>
public static class ResxSafeWriter
{
    private const string FileRefQualifiedType = "System.Resources.ResXFileRef, System.Windows.Forms";

    /// <summary>Writes safe <c>.resx</c> entries as UTF-8 XML to <paramref name="destination"/>.</summary>
    public static void Write(
        IBufferWriter<byte> destination,
        IEnumerable<ResxEntry> entries,
        string? repositoryRoot = null,
        bool checkFilesystemSymlinks = true)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(entries);

        using var staged = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true);
        using (var writer = new Utf8XmlWriter(staged, new XmlWriterOptions { LexicalMode = true, NamespaceMode = true }))
        {
            writer.XmlDeclaration(includeEncoding: true, standalone: null);
            writer.StartElement("root");

            WriteHeader(writer, "resmimetype", "text/microsoft-resx");
            WriteHeader(writer, "version", "2.0");
            WriteHeader(writer, "reader", "System.Resources.ResXResourceReader, System.Windows.Forms");
            WriteHeader(writer, "writer", "System.Resources.ResXResourceWriter, System.Windows.Forms");

            var readerOptions = new ResxReaderOptions
            {
                RepositoryRoot = repositoryRoot,
                CheckFilesystemSymlinks = checkFilesystemSymlinks,
                AllowFileRefs = true,
                AllowPrimitives = true,
            };

            foreach (ResxEntry entry in entries)
            {
                if (entry is null)
                {
                    throw new ArgumentException("Resx entries collection cannot contain null elements.", nameof(entries));
                }
                if (string.IsNullOrEmpty(entry.Name))
                {
                    throw new ResxSecurityException(
                        ResxSecurityFailureKind.MalformedEntry,
                        entry.Name,
                        null,
                        "Resx entry name cannot be null or empty.");
                }

                string? typeToWrite = ValidateEntryForWrite(entry, readerOptions, out string valueToWrite);

                writer.StartElement("data");
                writer.Attribute("name", entry.Name);
                if (typeToWrite is not null)
                {
                    writer.Attribute("type", typeToWrite);
                }

                if (entry.PreserveWhitespace)
                {
                    writer.Attribute("xml:space", "preserve");
                }

                writer.StartElement("value");
                writer.Text(valueToWrite);
                writer.EndElement();

                if (entry.Comment is not null)
                {
                    writer.StartElement("comment");
                    writer.Text(entry.Comment);
                    writer.EndElement();
                }

                writer.EndElement();
            }

            writer.EndElement();
            writer.Complete();
        }

        destination.Write(staged.WrittenSpan);
    }

    /// <summary>Serializes safe <c>.resx</c> entries to a UTF-8 byte array.</summary>
    public static byte[] WriteToUtf8Bytes(
        IEnumerable<ResxEntry> entries,
        string? repositoryRoot = null,
        bool checkFilesystemSymlinks = true)
    {
        using var buffer = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true);
        Write(buffer, entries, repositoryRoot, checkFilesystemSymlinks);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>
    /// Updates or appends a plain string <c>&lt;data&gt;</c> entry in an existing <c>.resx</c> document with minimal diff,
    /// preserving comments, headers, quoting, and untouched bytes.
    /// </summary>
    public static byte[] UpdateEntryMinimalDiff(
        ReadOnlySpan<byte> existingUtf8Resx,
        string name,
        string value,
        string? comment = null,
        ResxReaderOptions options = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(value);

        XmlTriviaDocument doc;
        try
        {
            doc = XmlTriviaDocument.Parse(existingUtf8Resx, options.XmlOptions);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
        {
            throw new ResxSecurityException(ResxSecurityFailureKind.DtdProhibited, null, null, "DTD declarations are prohibited in .resx files.");
        }

        // Validate the existing document fails closed on unsafe mimetypes/types/metadata/filerefs first.
        _ = ResxSafeReader.ReadDocument(doc, options);

        var patcher = new XmlSpanPatcher(doc);
        foreach (XmlTriviaElement child in doc.Root.Elements())
        {
            if (!string.Equals(child.LocalName, "data", StringComparison.Ordinal))
            {
                continue;
            }

            if (!string.Equals(child.GetAttribute("name")?.DecodedValue, name, StringComparison.Ordinal))
            {
                continue;
            }

            string? existingType = child.GetAttribute("type")?.DecodedValue;
            if (ResxSafeReader.ValidateTypeAttribute(name, existingType, options) == ResxEntryKind.FileRef)
            {
                _ = ResxSafeReader.ParseAndValidateFileRef(name, value, options.RepositoryRoot, options.CheckFilesystemSymlinks);
            }

            XmlTriviaElement valueElem = child.ElementByLocalName("value")
                ?? throw new ResxSecurityException(ResxSecurityFailureKind.MalformedEntry, name, null, $"Entry '{name}' is missing a <value> element.");
            patcher.ReplaceElementText(valueElem, value);

            if (comment is not null)
            {
                XmlTriviaElement? existingComment = child.ElementByLocalName("comment");
                if (existingComment is not null)
                {
                    patcher.ReplaceElementText(existingComment, comment);
                }
                else
                {
                    string newline = doc.DetectNewline();
                    string indent = newline + valueElem.DetectLeadingIndent("    ", requireLineBreak: true);
                    patcher.InsertElementAfter(valueElem, writer =>
                    {
                        LocalizationXmlHelper.WriteWhitespace(writer, indent, topLevel: true);
                        writer.StartElement("comment");
                        writer.Text(comment);
                        writer.FullEndElement();
                    });
                }
            }

            return patcher.ToUtf8Bytes();
        }

        XmlTriviaElement? anchor = LocalizationXmlHelper.FindLastChildElement(doc.Root) ?? throw new ResxSecurityException(ResxSecurityFailureKind.MalformedEntry, name, null, "Cannot append an entry to an empty <root> element.");
        string nl = doc.DetectNewline();
        string entryIndent = nl + anchor.DetectLeadingIndent("  ", requireLineBreak: true);
        string childIndent = entryIndent + "  ";
        patcher.InsertElementAfter(anchor, writer =>
        {
            LocalizationXmlHelper.WriteWhitespace(writer, entryIndent, topLevel: true);
            writer.StartElement("data");
            writer.Attribute("name", name);
            writer.Attribute("xml:space", "preserve");
            LocalizationXmlHelper.WriteWhitespace(writer, childIndent, topLevel: false);
            writer.StartElement("value");
            writer.Text(value);
            writer.FullEndElement();
            if (comment is not null)
            {
                LocalizationXmlHelper.WriteWhitespace(writer, childIndent, topLevel: false);
                writer.StartElement("comment");
                writer.Text(comment);
                writer.FullEndElement();
            }

            LocalizationXmlHelper.WriteWhitespace(writer, entryIndent, topLevel: false);
            writer.EndElement();
        });
        return patcher.ToUtf8Bytes();
    }

    private static string? ValidateEntryForWrite(ResxEntry entry, ResxReaderOptions options, out string valueToWrite)
    {
        if (entry.Kind == ResxEntryKind.FileRef)
        {
            string raw = entry.FileRef is not null
                ? FormatFileRef(entry.Name, entry.FileRef)
                : entry.Value;
            _ = ResxSafeReader.ParseAndValidateFileRef(entry.Name, raw, options.RepositoryRoot, options.CheckFilesystemSymlinks);
            valueToWrite = raw;
            return FileRefQualifiedType;
        }

        ResxEntryKind validatedKind = ResxSafeReader.ValidateTypeAttribute(entry.Name, entry.TypeName, options);
        if (entry.Kind != validatedKind)
        {
            throw new ResxSecurityException(
                ResxSecurityFailureKind.UnsafeType,
                entry.Name,
                entry.TypeName,
                entry.Kind == ResxEntryKind.Primitive
                    ? $"Primitive entry '{entry.Name}' must specify an allowlisted primitive TypeName."
                    : $"Entry '{entry.Name}' has TypeName kind '{validatedKind}' which does not match declared kind '{entry.Kind}'.");
        }

        valueToWrite = entry.Value;
        return entry.TypeName;
    }

    private static string FormatFileRef(string entryName, ResxFileRef fileRef)
    {
        if (string.IsNullOrEmpty(fileRef.RelativePath) || fileRef.RelativePath.Contains(';', StringComparison.Ordinal))
        {
            throw new ResxSecurityException(
                ResxSecurityFailureKind.UnsafeFileRefPath,
                entryName,
                fileRef.RelativePath,
                $"ResXFileRef RelativePath on entry '{entryName}' cannot be empty or contain ';'.");
        }

        if (fileRef.TargetType is null)
        {
            return fileRef.RelativePath;
        }

        if (fileRef.TargetType.Contains(';', StringComparison.Ordinal))
        {
            throw new ResxSecurityException(
                ResxSecurityFailureKind.MalformedEntry,
                entryName,
                fileRef.TargetType,
                $"ResXFileRef TargetType on entry '{entryName}' cannot contain ';'.");
        }

        if (fileRef.EncodingName is null)
        {
            return $"{fileRef.RelativePath};{fileRef.TargetType}";
        }

        if (fileRef.EncodingName.Contains(';', StringComparison.Ordinal))
        {
            throw new ResxSecurityException(
                ResxSecurityFailureKind.MalformedEntry,
                entryName,
                fileRef.EncodingName,
                $"ResXFileRef EncodingName on entry '{entryName}' cannot contain ';'.");
        }

        return $"{fileRef.RelativePath};{fileRef.TargetType};{fileRef.EncodingName}";
    }

    private static void WriteHeader(Utf8XmlWriter writer, string name, string value)
    {
        writer.StartElement("resheader");
        writer.Attribute("name", name);
        writer.StartElement("value");
        writer.Text(value);
        writer.EndElement();
        writer.EndElement();
    }
}
