using System.Text;
using System.Text.Xml.Schema.Model;

namespace System.Text.Xml.Schema;

/// <summary>
/// Mutable builder for collecting one or more W3C XSD 1.0 schema documents and compiling them
/// into an immutable, thread-safe <see cref="XmlCompiledSchema"/>.
/// </summary>
public sealed class XmlSchemaSet
{
    private readonly List<(string? TargetNamespace, ReadOnlyMemory<byte> Utf8Schema, string? Location)> _schemas = [];

    /// <summary>Gets the number of schema documents currently added to this set.</summary>
    public int Count => _schemas.Count;

    /// <summary>Adds an XSD 1.0 schema document from UTF-8 bytes.</summary>
    public XmlSchemaSet Add(string? targetNamespace, ReadOnlySpan<byte> utf8Schema, string? schemaLocation = null)
    {
        _schemas.Add((targetNamespace, utf8Schema.ToArray(), schemaLocation));
        return this;
    }

    /// <summary>Adds an XSD 1.0 schema document from UTF-8 memory without copying.</summary>
    public XmlSchemaSet Add(string? targetNamespace, ReadOnlyMemory<byte> utf8Schema, string? schemaLocation = null)
    {
        _schemas.Add((targetNamespace, utf8Schema, schemaLocation));
        return this;
    }

    /// <summary>Adds an XSD 1.0 schema document from an XML string.</summary>
    public XmlSchemaSet Add(string? targetNamespace, string xsdXml, string? schemaLocation = null)
    {
        ArgumentNullException.ThrowIfNull(xsdXml);
        _schemas.Add((targetNamespace, Encoding.UTF8.GetBytes(xsdXml), schemaLocation));
        return this;
    }

    /// <summary>Adds an XSD 1.0 schema document from a UTF-8 stream (the caller retains ownership of <paramref name="utf8Schema"/>).</summary>
    public XmlSchemaSet Add(string? targetNamespace, Stream utf8Schema, string? schemaLocation = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Schema);
        using var ms = new MemoryStream();
        utf8Schema.CopyTo(ms);
        _schemas.Add((targetNamespace, ms.ToArray(), schemaLocation));
        return this;
    }

    /// <summary>
    /// Compiles all added schema documents (and any <c>xs:import</c>/<c>xs:include</c> resolved via
    /// <see cref="XmlSchemaCompilationOptions.Resolver"/>) into an immutable, thread-safe <see cref="XmlCompiledSchema"/>.
    /// </summary>
    public XmlCompiledSchema Compile(XmlSchemaCompilationOptions? options = null)
    {
        if (_schemas.Count == 0)
            throw new XmlSchemaException("At least one XSD 1.0 schema document must be added before compiling.");

        XmlSchemaCompilationOptions validated = options is null ? new XmlSchemaCompilationOptions() : options.ValidateAndClone();
        CompiledSchemaIndex index = XsdSchemaCompiler.Compile(_schemas, validated);
        return new XmlCompiledSchema(index);
    }
}
