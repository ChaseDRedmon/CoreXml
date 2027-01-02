using System.Globalization;
using System.Text;
using CoreXml.Schema.Model;

namespace CoreXml.Schema;

/// <summary>
/// Mutable builder for collecting one or more W3C XSD 1.0 schema documents and compiling them
/// into an immutable, thread-safe <see cref="XmlCompiledSchema"/>.
/// </summary>
public sealed class XmlSchemaSet
{
    private const long DefaultMaxSchemaBytes = 16L * 1024 * 1024;
    private readonly List<(string? TargetNamespace, ReadOnlyMemory<byte> Utf8Schema, string? Location)> _schemas = [];
    private long _maxSchemaBytes = DefaultMaxSchemaBytes;

    /// <summary>Gets the number of schema documents currently added to this set.</summary>
    public int Count => _schemas.Count;

    /// <summary>
    /// Gets or sets the default maximum UTF-8 byte count permitted when ingesting a schema from a <see cref="Stream"/>
    /// via <see cref="Add(string?, Stream, string?)"/>. Defaults to <c>16 MiB</c>.
    /// </summary>
    public long MaxSchemaBytes
    {
        get => _maxSchemaBytes;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxSchemaBytes = value;
        }
    }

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
        if (xsdXml.Length > 0 && xsdXml[0] == '\uFEFF')
        {
            throw new XmlSchemaException(
                "Malformed XSD schema XML: Leading U+FEFF (BOM) is not permitted in a string XML input.",
                XmlSchemaErrorCode.XmlSyntaxError,
                schemaLocation);
        }
        byte[] utf8;
        try
        {
            utf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(xsdXml);
        }
        catch (EncoderFallbackException ex)
        {
            throw new XmlSchemaException(
                "Malformed XSD schema XML: invalid UTF-16 characters.",
                XmlSchemaErrorCode.XmlSyntaxError,
                schemaLocation,
                innerException: ex);
        }

        _schemas.Add((targetNamespace, utf8, schemaLocation));
        return this;
    }

    /// <summary>
    /// Adds an XSD 1.0 schema document from a UTF-8 stream (the caller retains ownership of <paramref name="utf8Schema"/>),
    /// failing closed if the stream exceeds <see cref="MaxSchemaBytes"/> without buffering unbounded input.
    /// </summary>
    public XmlSchemaSet Add(string? targetNamespace, Stream utf8Schema, string? schemaLocation = null) =>
        Add(targetNamespace, utf8Schema, schemaLocation, _maxSchemaBytes);

    /// <summary>
    /// Adds an XSD 1.0 schema document from a UTF-8 stream (the caller retains ownership of <paramref name="utf8Schema"/>),
    /// failing closed with <see cref="XmlSchemaException"/> (<see cref="XmlSchemaErrorCode.LimitExceeded"/>) if the stream
    /// exceeds <paramref name="maxBytes"/> without buffering unbounded input.
    /// </summary>
    public XmlSchemaSet Add(string? targetNamespace, Stream utf8Schema, string? schemaLocation, long maxBytes)
    {
        ArgumentNullException.ThrowIfNull(utf8Schema);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        byte[] bytes = ReadBoundedStream(utf8Schema, maxBytes, schemaLocation);
        _schemas.Add((targetNamespace, bytes, schemaLocation));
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

    private static byte[] ReadBoundedStream(Stream utf8Schema, long maxBytes, string? schemaLocation)
    {
        int effectiveMax = (int)Math.Min(maxBytes, Array.MaxLength);
        int initialCap = Math.Min(4096, effectiveMax);

        if (utf8Schema.CanSeek)
        {
            long remaining = utf8Schema.Length - utf8Schema.Position;
            if (remaining > effectiveMax)
                throw CreateLimitException(maxBytes, schemaLocation);
            if (remaining > 0)
                initialCap = (int)remaining;
        }

        using var writer = new XmlPooledBufferWriter(initialCap, zeroBuffersOnDispose: true, maxBytes: effectiveMax);
        if (!writer.TryReadFrom(utf8Schema))
            throw CreateLimitException(maxBytes, schemaLocation);
        return writer.ToArray();
    }

    private static XmlSchemaException CreateLimitException(long maxBytes, string? schemaLocation) =>
        new(
            string.Create(CultureInfo.InvariantCulture, $"Schema stream size exceeded MaxSchemaBytes ({maxBytes})."),
            XmlSchemaErrorCode.LimitExceeded,
            schemaLocation);
}
