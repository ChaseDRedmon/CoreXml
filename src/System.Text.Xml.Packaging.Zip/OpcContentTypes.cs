using System.Buffers;
using System.Text;

namespace System.Text.Xml.Packaging.Zip;

/// <summary>
/// Represents the contents of an ECMA-376 OPC <c>[Content_Types].xml</c> part,
/// parsed and serialized natively with <see cref="Utf8XmlReader"/> and <see cref="Utf8XmlWriter"/>.
/// </summary>
public sealed class OpcContentTypes
{
    /// <summary>The canonical OPC part name for content types.</summary>
    public const string PartPath = "[Content_Types].xml";

    /// <summary>The ECMA-376 content-types XML namespace URI.</summary>
    public const string NamespaceUri = "http://schemas.openxmlformats.org/package/2006/content-types";

    private readonly Dictionary<string, string> _defaults = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _overrides = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets the default extension-to-media-type mappings.</summary>
    public IReadOnlyDictionary<string, string> Defaults => _defaults;

    /// <summary>Gets the override part-path-to-media-type mappings.</summary>
    public IReadOnlyDictionary<string, string> Overrides => _overrides;

    /// <summary>Adds or updates a <c>Default</c> mapping for a file extension (without leading dot).</summary>
    public void AddDefault(string extension, string contentType)
    {
        ArgumentException.ThrowIfNullOrEmpty(extension);
        ArgumentException.ThrowIfNullOrEmpty(contentType);
        string ext = extension[0] == '.' ? extension[1..] : extension;
        _defaults[ext] = contentType;
    }

    /// <summary>Adds or updates an <c>Override</c> mapping for a specific part path.</summary>
    public void AddOverride(string partName, string contentType)
    {
        ArgumentException.ThrowIfNullOrEmpty(partName);
        ArgumentException.ThrowIfNullOrEmpty(contentType);
        string normalized = partName[0] == '/' ? partName : "/" + partName;
        _overrides[normalized] = contentType;
    }

    /// <summary>Resolves the effective content type for <paramref name="partPath"/>, checking overrides before extension defaults.</summary>
    public string? GetContentType(string partPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(partPath);
        string overrideKey = partPath[0] == '/' ? partPath : "/" + partPath;
        if (_overrides.TryGetValue(overrideKey, out string? overrideType))
            return overrideType;

        int dot = partPath.AsSpan().LastIndexOf('.');
        int slash = partPath.AsSpan().LastIndexOf('/');
        if (dot > slash && dot + 1 < partPath.Length)
        {
            string ext = partPath[(dot + 1)..];
            if (_defaults.TryGetValue(ext, out string? defaultType))
                return defaultType;
        }

        return null;
    }

    /// <summary>Parses a <c>[Content_Types].xml</c> payload natively using <see cref="Utf8XmlReader"/> (DTD prohibited).</summary>
    public static OpcContentTypes Parse(ReadOnlySpan<byte> utf8Xml, Utf8XmlReaderOptions options = default)
    {
        var result = new OpcContentTypes();
        try
        {
            var reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, new Utf8XmlReaderState(options));
            bool sawRoot = false;
            string? currentElement = null;
            string? attrExt = null;
            string? attrPartName = null;
            string? attrContentType = null;

            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case XmlTokenType.StartElement:
                        if (!sawRoot)
                        {
                            if (!reader.LocalNameEquals("Types"u8))
                                throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidContentTypes, "Root element of [Content_Types].xml must be 'Types'.", PartPath);
                            sawRoot = true;
                            currentElement = "Types";
                        }
                        else if (reader.LocalNameEquals("Default"u8))
                        {
                            currentElement = "Default";
                            attrExt = null;
                            attrContentType = null;
                        }
                        else if (reader.LocalNameEquals("Override"u8))
                        {
                            currentElement = "Override";
                            attrPartName = null;
                            attrContentType = null;
                        }
                        else
                        {
                            currentElement = null;
                        }
                        break;

                    case XmlTokenType.Attribute:
                        if (string.Equals(currentElement, "Default", StringComparison.Ordinal))
                        {
                            if (reader.LocalNameEquals("Extension"u8)) attrExt = reader.GetString();
                            else if (reader.LocalNameEquals("ContentType"u8)) attrContentType = reader.GetString();
                        }
                        else if (string.Equals(currentElement, "Override", StringComparison.Ordinal))
                        {
                            if (reader.LocalNameEquals("PartName"u8)) attrPartName = reader.GetString();
                            else if (reader.LocalNameEquals("ContentType"u8)) attrContentType = reader.GetString();
                        }
                        break;

                    case XmlTokenType.EndElement:
                        if (string.Equals(currentElement, "Default", StringComparison.Ordinal))
                        {
                            if (string.IsNullOrEmpty(attrExt) || string.IsNullOrEmpty(attrContentType))
                                throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidContentTypes, "Default element in [Content_Types].xml requires Extension and ContentType attributes.", PartPath);
                            result._defaults[attrExt] = attrContentType;
                            currentElement = null;
                        }
                        else if (string.Equals(currentElement, "Override", StringComparison.Ordinal))
                        {
                            if (string.IsNullOrEmpty(attrPartName) || string.IsNullOrEmpty(attrContentType))
                                throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidContentTypes, "Override element in [Content_Types].xml requires PartName and ContentType attributes.", PartPath);
                            string key = attrPartName[0] == '/' ? attrPartName : "/" + attrPartName;
                            result._overrides[key] = attrContentType;
                            currentElement = null;
                        }
                        break;
                }
            }

            if (!sawRoot)
                throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidContentTypes, "[Content_Types].xml is empty or missing root element.", PartPath);
        }
        catch (XmlZipPackageException)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException)
        {
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidXml, ex.Message, PartPath, ex);
        }

        return result;
    }

    /// <summary>Serializes this instance as UTF-8 <c>[Content_Types].xml</c> using <see cref="Utf8XmlWriter"/>.</summary>
    public byte[] ToUtf8Bytes(XmlWriterOptions options = default)
    {
        if (options.MaxDocumentBytes == 0)
            options.MaxDocumentBytes = 16L * 1024 * 1024;
        options.LexicalMode = true;
        options.NamespaceMode = true;

        var buffer = new ArrayBufferWriter<byte>(512);
        using var writer = new Utf8XmlWriter(buffer, options);
        writer.XmlDeclaration(includeEncoding: true, standalone: true);
        writer.StartElement("Types");
        writer.Attribute("xmlns", NamespaceUri);

        foreach (KeyValuePair<string, string> pair in _defaults)
        {
            writer.StartElement("Default");
            writer.Attribute("Extension", pair.Key);
            writer.Attribute("ContentType", pair.Value);
            writer.EndElement();
        }

        foreach (KeyValuePair<string, string> pair in _overrides)
        {
            writer.StartElement("Override");
            writer.Attribute("PartName", pair.Key);
            writer.Attribute("ContentType", pair.Value);
            writer.EndElement();
        }

        writer.EndElement();
        writer.Complete();
        return buffer.WrittenSpan.ToArray();
    }
}
