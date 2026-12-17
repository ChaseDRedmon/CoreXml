using System.Net.Http.Headers;
using System.Text;
using System.Text.Xml;

namespace System.Net.Http.Xml;

internal static class XmlHttpHelpers
{
    internal const string DefaultMediaType = "application/xml";
    internal const string UnreferencedCodeMessage = "XML serialization and deserialization might require types that cannot be statically analyzed. Use the overload that takes an XmlSerializerContext, or make sure all of the required types are preserved.";
    internal const string DynamicCodeMessage = "XML serialization and deserialization might require runtime code generation. Use the overload that takes an XmlSerializerContext.";

    internal static MediaTypeHeaderValue GetDefaultMediaType() =>
        new(DefaultMediaType) { CharSet = "utf-8" };

    internal static (Encoding? Encoding, XmlTransportCharsetKind Kind) ResolveCharset(string? charset)
    {
        if (!XmlEncoding.TryResolveTransportCharset(charset, out Encoding? encoding, out XmlTransportCharsetKind kind))
        {
            throw new InvalidOperationException($"The character set '{charset}' provided in ContentType is invalid.");
        }

        return (encoding, kind);
    }
}
