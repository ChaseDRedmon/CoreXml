using System.Buffers;
using System.Text;

namespace CoreXml.Packaging.Zip;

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

    private static ReadOnlySpan<byte> ContentTypesNamespaceUtf8 =>
        "http://schemas.openxmlformats.org/package/2006/content-types"u8;

    private enum ContentTypesElement : byte
    {
        None = 0,
        Default = 1,
        Override = 2,
    }

    /// <summary>Parses a <c>[Content_Types].xml</c> payload natively using <see cref="Utf8XmlReader"/> (DTD prohibited).</summary>
    public static OpcContentTypes Parse(ReadOnlySpan<byte> utf8Xml, Utf8XmlReaderOptions options = default)
    {
        var result = new OpcContentTypes();
        var resolver = new Utf8XmlNamespaceResolver(int.MaxValue, options.Version);
        try
        {
            var reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, new Utf8XmlReaderState(options));
            int depth = 0;
            bool sawRoot = false;
            bool pendingStartTag = false;
            int pendingPrefixStart = 0;
            int pendingPrefixLength = 0;
            ContentTypesElement currentElement = ContentTypesElement.None;
            string? attrExt = null;
            string? attrPartName = null;
            string? attrContentType = null;

            while (reader.Read())
            {
                if (pendingStartTag && reader.TokenType != XmlTokenType.Attribute)
                {
                    ReadOnlySpan<byte> pendingElemPrefix = pendingPrefixLength == 0
                        ? default
                        : utf8Xml.Slice(pendingPrefixStart, pendingPrefixLength);
                    ReadOnlySpan<byte> elemNs = resolver.LookupNamespace(pendingElemPrefix, isAttribute: false);
                    if (!elemNs.SequenceEqual(ContentTypesNamespaceUtf8))
                    {
                        throw new XmlZipPackageException(
                            XmlZipPackageFailureKind.InvalidContentTypes,
                            $"Element in [Content_Types].xml must be in the '{NamespaceUri}' namespace.",
                            PartPath);
                    }
                    pendingStartTag = false;
                }

                switch (reader.TokenType)
                {
                    case XmlTokenType.StartElement:
                        depth++;
                        resolver.PushScope();
                        _ = reader.TryGetPrefixRange(out pendingPrefixStart, out pendingPrefixLength);
                        pendingStartTag = true;

                        if (depth == 1)
                        {
                            if (sawRoot || !reader.LocalNameEquals("Types"u8))
                            {
                                throw new XmlZipPackageException(
                                    XmlZipPackageFailureKind.InvalidContentTypes,
                                    "Root element of [Content_Types].xml must be 'Types'.",
                                    PartPath);
                            }
                            sawRoot = true;
                            currentElement = ContentTypesElement.None;
                        }
                        else if (depth == 2 && reader.LocalNameEquals("Default"u8))
                        {
                            currentElement = ContentTypesElement.Default;
                            attrExt = null;
                            attrContentType = null;
                        }
                        else if (depth == 2 && reader.LocalNameEquals("Override"u8))
                        {
                            currentElement = ContentTypesElement.Override;
                            attrPartName = null;
                            attrContentType = null;
                        }
                        else
                        {
                            throw new XmlZipPackageException(
                                XmlZipPackageFailureKind.InvalidContentTypes,
                                $"Unexpected element '{reader.GetName()}' in [Content_Types].xml.",
                                PartPath);
                        }
                        break;

                    case XmlTokenType.Attribute:
                        if (Utf8XmlNamespaceResolver.IsNamespaceDeclaration(reader.PrefixSpan, reader.LocalNameSpan, out ReadOnlySpan<byte> declaredPrefix))
                        {
                            _ = resolver.DeclareAttributeValue(declaredPrefix, ref reader);
                            break;
                        }

                        if (depth == 2 && currentElement == ContentTypesElement.Default)
                        {
                            if (reader.PrefixByteLength != 0)
                            {
                                throw new XmlZipPackageException(
                                    XmlZipPackageFailureKind.InvalidContentTypes,
                                    $"Prefixed attribute '{reader.GetName()}' is not permitted on Default in [Content_Types].xml.",
                                    PartPath);
                            }

                            if (reader.LocalNameEquals("Extension"u8)) attrExt = reader.GetString();
                            else if (reader.LocalNameEquals("ContentType"u8)) attrContentType = reader.GetString();
                            else
                            {
                                throw new XmlZipPackageException(
                                    XmlZipPackageFailureKind.InvalidContentTypes,
                                    $"Unexpected attribute '{reader.GetName()}' on Default in [Content_Types].xml.",
                                    PartPath);
                            }
                        }
                        else if (depth == 2 && currentElement == ContentTypesElement.Override)
                        {
                            if (reader.PrefixByteLength != 0)
                            {
                                throw new XmlZipPackageException(
                                    XmlZipPackageFailureKind.InvalidContentTypes,
                                    $"Prefixed attribute '{reader.GetName()}' is not permitted on Override in [Content_Types].xml.",
                                    PartPath);
                            }

                            if (reader.LocalNameEquals("PartName"u8)) attrPartName = reader.GetString();
                            else if (reader.LocalNameEquals("ContentType"u8)) attrContentType = reader.GetString();
                            else
                            {
                                throw new XmlZipPackageException(
                                    XmlZipPackageFailureKind.InvalidContentTypes,
                                    $"Unexpected attribute '{reader.GetName()}' on Override in [Content_Types].xml.",
                                    PartPath);
                            }
                        }
                        else
                        {
                            throw new XmlZipPackageException(
                                XmlZipPackageFailureKind.InvalidContentTypes,
                                $"Unexpected attribute '{reader.GetName()}' on Types in [Content_Types].xml.",
                                PartPath);
                        }
                        break;

                    case XmlTokenType.CData:
                        throw new XmlZipPackageException(
                            XmlZipPackageFailureKind.InvalidContentTypes,
                            "CDATA sections are not permitted in [Content_Types].xml.",
                            PartPath);

                    case XmlTokenType.Text:
                        if (!IsAllXmlWhitespace(in reader))
                        {
                            throw new XmlZipPackageException(
                                XmlZipPackageFailureKind.InvalidContentTypes,
                                "Unexpected character data in [Content_Types].xml.",
                                PartPath);
                        }
                        break;

                    case XmlTokenType.EndElement:
                        if (depth == 2)
                        {
                            if (currentElement == ContentTypesElement.Default)
                            {
                                if (string.IsNullOrEmpty(attrExt) || string.IsNullOrEmpty(attrContentType))
                                    throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidContentTypes, "Default element in [Content_Types].xml requires Extension and ContentType attributes.", PartPath);
                                result._defaults[attrExt] = attrContentType;
                                currentElement = ContentTypesElement.None;
                            }
                            else if (currentElement == ContentTypesElement.Override)
                            {
                                if (string.IsNullOrEmpty(attrPartName) || string.IsNullOrEmpty(attrContentType))
                                    throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidContentTypes, "Override element in [Content_Types].xml requires PartName and ContentType attributes.", PartPath);
                                string key = attrPartName[0] == '/' ? attrPartName : "/" + attrPartName;
                                result._overrides[key] = attrContentType;
                                currentElement = ContentTypesElement.None;
                            }
                        }

                        resolver.PopScope();
                        depth--;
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
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or NotSupportedException)
        {
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidXml, ex.Message, PartPath, ex);
        }
        finally
        {
            resolver.Dispose();
        }

        return result;
    }

    private static bool IsAllXmlWhitespace(ref readonly Utf8XmlReader reader) =>
        XmlWhitespace.IsAllXmlWhitespace(reader.ValueSpan) ||
        (reader.ValueIsEscaped && XmlWhitespace.IsAllXmlWhitespace(reader.GetString().AsSpan()));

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
