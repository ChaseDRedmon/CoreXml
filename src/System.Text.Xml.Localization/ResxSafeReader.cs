using System.Collections.Frozen;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Xml.Trivia;

namespace System.Text.Xml.Localization;

/// <summary>Safe entry kinds permitted by <see cref="ResxSafeReader"/> and <see cref="ResxSafeWriter"/>.</summary>
public enum ResxEntryKind
{
    /// <summary>A plain text entry.</summary>
    Text = 0,

    /// <summary>A repository-contained <c>System.Resources.ResXFileRef</c> entry.</summary>
    FileRef = 1,

    /// <summary>An allowlisted primitive value entry (no <c>TypeConverter</c> or binary/SOAP deserialization).</summary>
    Primitive = 2,
}

/// <summary>Parsed components of a <c>System.Resources.ResXFileRef</c> value (<c>path;type;encoding</c>).</summary>
public sealed record ResxFileRef(
    string RelativePath,
    string? TargetType,
    string? EncodingName);

/// <summary>Represents a validated safe <c>.resx</c> <c>&lt;data&gt;</c> entry.</summary>
public sealed record ResxEntry(
    string Name,
    ResxEntryKind Kind,
    string Value,
    string? Comment = null,
    string? TypeName = null,
    ResxFileRef? FileRef = null,
    bool PreserveWhitespace = true);

/// <summary>Options controlling safe <c>.resx</c> parsing. Unsafe mimetypes and arbitrary types are permanently rejected.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly record struct ResxReaderOptions
{
    /// <summary>Initializes default safe <c>.resx</c> reader options.</summary>
    public ResxReaderOptions()
    {
        AllowFileRefs = true;
        AllowPrimitives = true;
        CheckFilesystemSymlinks = true;
    }

    /// <summary>Gets or sets the optional repository root that <c>ResXFileRef</c> paths must remain within.</summary>
    public string? RepositoryRoot { get; init; }

    /// <summary>Gets or sets a value indicating whether filesystem symlinks and reparse points are rejected for <c>ResXFileRef</c> paths.</summary>
    public bool CheckFilesystemSymlinks { get; init; }

    /// <summary>Gets or sets a value indicating whether contained <c>ResXFileRef</c> entries are accepted.</summary>
    public bool AllowFileRefs { get; init; }

    /// <summary>Gets or sets a value indicating whether allowlisted primitive entries are accepted.</summary>
    public bool AllowPrimitives { get; init; }

    /// <summary>Gets or sets underlying <see cref="XmlTriviaOptions"/> (DTDs are always disabled).</summary>
    public XmlTriviaOptions XmlOptions { get; init; }
}

/// <summary>
/// Fail-closed, zero-reflection <c>.resx</c> reader that allows only strings, explicitly allowlisted primitives,
/// and repository-contained <c>ResXFileRef</c> entries. Permanently rejects
/// <c>application/x-microsoft.net.object.binary.base64</c>, <c>soap.base64</c>, <c>bytearray.base64</c>,
/// unknown mimetypes, and arbitrary <c>TypeConverter</c> deserialization.
/// </summary>
public static class ResxSafeReader
{
    private const string ResxMimeType = "text/microsoft-resx";
    private const string BinaryMimeType = "application/x-microsoft.net.object.binary.base64";
    private const string SoapMimeType = "application/x-microsoft.net.object.soap.base64";
    private const string ByteArrayMimeType = "application/x-microsoft.net.object.bytearray.base64";
    private const string FileRefTypeName = "System.Resources.ResXFileRef";

    private static readonly FrozenSet<string> s_allowedPrimitiveTypes = FrozenSet.ToFrozenSet(
    [
        "System.String",
        "System.Boolean",
        "System.Byte",
        "System.SByte",
        "System.Int16",
        "System.UInt16",
        "System.Int32",
        "System.UInt32",
        "System.Int64",
        "System.UInt64",
        "System.Single",
        "System.Double",
        "System.Decimal",
        "System.Char",
        "System.Guid",
        "System.TimeSpan",
        "System.DateTime",
        "System.DateTimeOffset",
    ],
    StringComparer.Ordinal);

    private static readonly FrozenSet<string> s_allowedPrimitiveAssemblies = FrozenSet.ToFrozenSet(
    [
        "mscorlib",
        "System.Private.CoreLib",
        "System.Runtime",
    ],
    StringComparer.OrdinalIgnoreCase);

    /// <summary>Parses a UTF-8 <c>.resx</c> buffer into validated safe entries.</summary>
    public static IReadOnlyList<ResxEntry> Read(ReadOnlySpan<byte> utf8Xml, ResxReaderOptions options = default)
    {
        XmlTriviaDocument doc = ParseStrictDocument(utf8Xml, options.XmlOptions);
        return ReadDocument(doc, options);
    }

    /// <summary>Parses a <c>.resx</c> XML string into validated safe entries.</summary>
    public static IReadOnlyList<ResxEntry> Read(string xml, ResxReaderOptions options = default)
    {
        ArgumentNullException.ThrowIfNull(xml);
        XmlTriviaDocument doc;
        try
        {
            doc = XmlTriviaDocument.Parse(xml, options.XmlOptions);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
        {
            throw new ResxSecurityException(ResxSecurityFailureKind.DtdProhibited, null, null, "DTD declarations are prohibited in .resx files.");
        }

        return ReadDocument(doc, options);
    }

    /// <summary>Validates and extracts safe entries from an already-parsed <see cref="XmlTriviaDocument"/>.</summary>
    public static IReadOnlyList<ResxEntry> ReadDocument(XmlTriviaDocument document, ResxReaderOptions options = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!string.Equals(document.Root.LocalName, "root", StringComparison.Ordinal))
        {
            throw new ResxSecurityException(
                ResxSecurityFailureKind.MalformedEntry,
                null,
                document.Root.Name,
                $"Expected .resx root element <root>, found <{document.Root.Name}>.");
        }

        var entries = new List<ResxEntry>();
        foreach (XmlTriviaElement child in document.Root.Elements())
        {
            if (string.Equals(child.LocalName, "resheader", StringComparison.Ordinal))
            {
                ValidateHeader(child);
                continue;
            }

            if (string.Equals(child.LocalName, "metadata", StringComparison.Ordinal))
            {
                ValidateMetadataElement(child, options);
                continue;
            }

            if (!string.Equals(child.LocalName, "data", StringComparison.Ordinal))
            {
                continue;
            }

            entries.Add(ParseAndValidateEntry(child, options));
        }

        return entries;
    }

    private static void ValidateMetadataElement(XmlTriviaElement metadata, ResxReaderOptions options)
    {
        string? name = metadata.GetAttribute("name")?.DecodedValue;
        EnsureSafeMimeType(name, metadata.GetAttribute("mimetype")?.DecodedValue);
        ResxEntryKind kind = ValidateTypeAttribute(name, metadata.GetAttribute("type")?.DecodedValue, options);
        if (kind == ResxEntryKind.FileRef)
        {
            string value = LocalizationXmlHelper.FindChildByLocalName(metadata, "value")?.GetInnerText() ?? string.Empty;
            _ = ParseAndValidateFileRef(name, value, options.RepositoryRoot, options.CheckFilesystemSymlinks);
        }
    }

    /// <summary>Validates that a <c>mimetype</c> attribute value is absent or empty; permanently rejects all serialized-object mimetypes.</summary>
    public static void EnsureSafeMimeType(string? entryName, string? mimeType)
    {
        if (string.IsNullOrWhiteSpace(mimeType))
        {
            return;
        }

        string trimmed = mimeType.Trim();
        if (string.Equals(trimmed, BinaryMimeType, StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, SoapMimeType, StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, ByteArrayMimeType, StringComparison.OrdinalIgnoreCase))
        {
            throw new ResxSecurityException(
                ResxSecurityFailureKind.UnsafeMimeType,
                entryName,
                trimmed,
                $"Prohibited .resx mimetype '{trimmed}' on entry '{entryName}'. Binary, SOAP, and bytearray object deserialization are permanently disabled.");
        }

        throw new ResxSecurityException(
            ResxSecurityFailureKind.UnsafeMimeType,
            entryName,
            trimmed,
            $"Disallowed .resx mimetype '{trimmed}' on entry '{entryName}'. Only plain text, allowlisted primitives, and contained ResXFileRef entries are allowed.");
    }

    /// <summary>Parses a <c>ResXFileRef</c> value (<c>relativePath;targetType;encoding</c>) and enforces repository path containment.</summary>
    public static ResxFileRef ParseAndValidateFileRef(
        string? entryName,
        string rawValue,
        string? repositoryRoot = null,
        bool checkFilesystemSymlinks = true)
    {
        ArgumentNullException.ThrowIfNull(rawValue);
        string[] parts = rawValue.Split(';', 3);
        string rawPath = parts[0].Trim();
        if (!LocalizationPathContainment.TryValidate(rawPath, repositoryRoot, checkFilesystemSymlinks, out string? normalized, out string? diagnostic))
        {
            throw new ResxSecurityException(
                ResxSecurityFailureKind.UnsafeFileRefPath,
                entryName,
                rawPath,
                diagnostic ?? $"Unsafe ResXFileRef path '{rawPath}' on entry '{entryName}'.");
        }

        string? targetType = parts.Length >= 2 && !string.IsNullOrWhiteSpace(parts[1]) ? parts[1].Trim() : null;
        string? encoding = parts.Length >= 3 && !string.IsNullOrWhiteSpace(parts[2]) ? parts[2].Trim() : null;
        return new ResxFileRef(normalized!, targetType, encoding);
    }

    internal static ResxEntryKind ValidateTypeAttribute(string? entryName, string? typeAttr, ResxReaderOptions options)
    {
        if (string.IsNullOrWhiteSpace(typeAttr))
        {
            return ResxEntryKind.Text;
        }

        string trimmed = typeAttr.Trim();
        if (trimmed.Contains('[', StringComparison.Ordinal) || trimmed.Contains(']', StringComparison.Ordinal))
        {
            throw new ResxSecurityException(
                ResxSecurityFailureKind.UnsafeType,
                entryName,
                trimmed,
                $"Generic or array-qualified .resx type '{trimmed}' on entry '{entryName}' is not allowed.");
        }

        (string fullTypeName, string? assemblyName) = SplitAssemblyQualifiedName(trimmed);
        if (string.Equals(fullTypeName, FileRefTypeName, StringComparison.Ordinal))
        {
            if (!options.AllowFileRefs)
            {
                throw new ResxSecurityException(
                    ResxSecurityFailureKind.UnsafeType,
                    entryName,
                    trimmed,
                    $"ResXFileRef entry '{entryName}' is disabled by reader options.");
            }

            if (assemblyName is not null && !string.Equals(assemblyName, "System.Windows.Forms", StringComparison.OrdinalIgnoreCase))
            {
                throw new ResxSecurityException(
                    ResxSecurityFailureKind.UnsafeType,
                    entryName,
                    trimmed,
                    $"Unexpected assembly '{assemblyName}' for ResXFileRef on entry '{entryName}'.");
            }

            return ResxEntryKind.FileRef;
        }

        if (s_allowedPrimitiveTypes.Contains(fullTypeName))
        {
            if (!options.AllowPrimitives)
            {
                throw new ResxSecurityException(
                    ResxSecurityFailureKind.UnsafeType,
                    entryName,
                    trimmed,
                    $"Primitive entry '{entryName}' of type '{fullTypeName}' is disabled by reader options.");
            }

            if (assemblyName is not null && !s_allowedPrimitiveAssemblies.Contains(assemblyName))
            {
                throw new ResxSecurityException(
                    ResxSecurityFailureKind.UnsafeType,
                    entryName,
                    trimmed,
                    $"Unexpected assembly '{assemblyName}' for primitive type '{fullTypeName}' on entry '{entryName}'.");
            }

            return string.Equals(fullTypeName, "System.String", StringComparison.Ordinal)
                ? ResxEntryKind.Text
                : ResxEntryKind.Primitive;
        }

        throw new ResxSecurityException(
            ResxSecurityFailureKind.UnsafeType,
            entryName,
            trimmed,
            $"Disallowed .resx type '{trimmed}' on entry '{entryName}'. Arbitrary TypeConverter deserialization is permanently disabled.");
    }

    internal static (string TypeName, string? AssemblyName) SplitAssemblyQualifiedName(string typeAttr)
    {
        int comma = typeAttr.IndexOf(',', StringComparison.Ordinal);
        if (comma < 0)
        {
            return (typeAttr, null);
        }

        string typeName = typeAttr[..comma].Trim();
        string rest = typeAttr[(comma + 1)..].Trim();
        int nextComma = rest.IndexOf(',', StringComparison.Ordinal);
        string asmName = (nextComma < 0 ? rest : rest[..nextComma]).Trim();
        return (typeName, asmName.Length == 0 ? null : asmName);
    }

    private static XmlTriviaDocument ParseStrictDocument(ReadOnlySpan<byte> utf8Xml, XmlTriviaOptions options)
    {
        try
        {
            return XmlTriviaDocument.Parse(utf8Xml, options);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
        {
            throw new ResxSecurityException(ResxSecurityFailureKind.DtdProhibited, null, null, "DTD declarations are prohibited in .resx files.");
        }
    }

    private static void ValidateHeader(XmlTriviaElement header)
    {
        string? name = header.GetAttribute("name")?.DecodedValue;
        if (!string.Equals(name, "resmimetype", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string value = (LocalizationXmlHelper.FindChildByLocalName(header, "value")?.GetInnerText() ?? string.Empty).Trim();
        if (!string.Equals(value, ResxMimeType, StringComparison.OrdinalIgnoreCase))
        {
            throw new ResxSecurityException(
                ResxSecurityFailureKind.InvalidHeader,
                name,
                value,
                string.Create(CultureInfo.InvariantCulture, $"Unsupported .resx resmimetype '{value}'. Expected '{ResxMimeType}'."));
        }
    }

    private static ResxEntry ParseAndValidateEntry(XmlTriviaElement data, ResxReaderOptions options)
    {
        string? name = data.GetAttribute("name")?.DecodedValue;
        if (string.IsNullOrEmpty(name))
        {
            throw new ResxSecurityException(
                ResxSecurityFailureKind.MalformedEntry,
                null,
                null,
                "A .resx <data> element is missing a non-empty 'name' attribute.");
        }

        EnsureSafeMimeType(name, data.GetAttribute("mimetype")?.DecodedValue);
        string? typeAttr = data.GetAttribute("type")?.DecodedValue;
        ResxEntryKind kind = ValidateTypeAttribute(name, typeAttr, options);

        XmlTriviaElement? valueElem = LocalizationXmlHelper.FindChildByLocalName(data, "value");
        string value = valueElem?.GetInnerText() ?? string.Empty;
        string? comment = LocalizationXmlHelper.FindChildByLocalName(data, "comment")?.GetInnerText();
        bool preserveWs = LocalizationXmlHelper.IsXmlSpacePreserve(data);

        ResxFileRef? fileRef = null;
        if (kind == ResxEntryKind.FileRef)
        {
            fileRef = ParseAndValidateFileRef(name, value, options.RepositoryRoot, options.CheckFilesystemSymlinks);
        }

        return new ResxEntry(name, kind, value, comment, typeAttr, fileRef, preserveWs);
    }
}
