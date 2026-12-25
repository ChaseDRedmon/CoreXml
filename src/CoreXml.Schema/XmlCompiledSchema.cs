using System.IO.Pipelines;
using System.Text;
using CoreXml.Schema.Engine;
using CoreXml.Schema.Model;

namespace CoreXml.Schema;

/// <summary>
/// Immutable, thread-safe compiled W3C XSD 1.0 schema supporting streaming synchronous and asynchronous
/// validation directly over <see cref="Utf8XmlReader"/>, UTF-8 spans, <see cref="Stream"/>, and <see cref="PipeReader"/>.
/// </summary>
public sealed class XmlCompiledSchema
{
    private static readonly XmlSchemaValidationOptions DefaultValidationOptions = new();
    private readonly CompiledSchemaIndex _index;

    internal XmlCompiledSchema(CompiledSchemaIndex index) => _index = index;

    /// <summary>Gets the number of compiled global element declarations.</summary>
    public int GlobalElementCount => _index.GlobalElements.Count;

    /// <summary>Gets the number of compiled global type definitions (including built-in XSD types).</summary>
    public int GlobalTypeCount => _index.GlobalTypes.Count;

    /// <summary>Compiles a single XSD 1.0 schema string directly into an immutable <see cref="XmlCompiledSchema"/>.</summary>
    public static XmlCompiledSchema Compile(string xsdXml, XmlSchemaCompilationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xsdXml);
        return new XmlSchemaSet().Add(targetNamespace: null, xsdXml).Compile(options);
    }

    /// <summary>Compiles a single UTF-8 XSD 1.0 schema span directly into an immutable <see cref="XmlCompiledSchema"/>.</summary>
    public static XmlCompiledSchema Compile(ReadOnlySpan<byte> utf8Schema, XmlSchemaCompilationOptions? options = null) =>
        new XmlSchemaSet().Add(targetNamespace: null, utf8Schema).Compile(options);

    /// <summary>Validates a UTF-8 XML byte span against this compiled schema without copying.</summary>
    public XmlSchemaValidationResult Validate(ReadOnlySpan<byte> utf8Xml, XmlSchemaValidationOptions? options = null)
    {
        XmlSchemaValidationOptions opts = options is null ? DefaultValidationOptions : options.ValidateAndClone();
        return StreamingValidationRunner.ValidateSpan(_index, utf8Xml, opts);
    }

    /// <summary>Validates a UTF-8 XML memory buffer against this compiled schema without copying.</summary>
    public XmlSchemaValidationResult Validate(ReadOnlyMemory<byte> utf8Xml, XmlSchemaValidationOptions? options = null)
    {
        XmlSchemaValidationOptions opts = options is null ? DefaultValidationOptions : options.ValidateAndClone();
        return StreamingValidationRunner.ValidateSpan(_index, utf8Xml.Span, opts);
    }

    /// <summary>Validates an XML string against this compiled schema.</summary>
    public XmlSchemaValidationResult Validate(string xml, XmlSchemaValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        XmlSchemaValidationOptions opts = options is null ? DefaultValidationOptions : options.ValidateAndClone();
        if (xml.Length > opts.MaxDocumentBytes)
            return StreamingValidationRunner.CreateLimitExceededResult(opts.MaxDocumentBytes);
        if (xml.Length > 0 && xml[0] == '\uFEFF')
        {
            return new XmlSchemaValidationResult([
                new XmlSchemaValidationDiagnostic(
                    XmlSchemaSeverity.Error,
                    XmlSchemaErrorCode.XmlSyntaxError,
                    "Leading U+FEFF (BOM) is not permitted in a string XML input.",
                    line: 0,
                    column: 0,
                    byteOffset: 0,
                    path: "/",
                    schemaRule: "xml-well-formed"),
            ], truncated: true);
        }

        byte[] utf8;
        try
        {
            utf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(xml);
        }
        catch (EncoderFallbackException)
        {
            return new XmlSchemaValidationResult([
                new XmlSchemaValidationDiagnostic(
                    XmlSchemaSeverity.Error,
                    XmlSchemaErrorCode.XmlSyntaxError,
                    "Invalid UTF-16 surrogate in XML input.",
                    line: 0,
                    column: 0,
                    byteOffset: 0,
                    path: "/",
                    schemaRule: "xml-well-formed"),
            ], truncated: true);
        }

        return StreamingValidationRunner.ValidateSpan(_index, utf8, opts);
    }

    /// <summary>Streams and validates a UTF-8 XML <see cref="Stream"/> against this compiled schema without closing the stream.</summary>
    public XmlSchemaValidationResult Validate(Stream utf8Xml, XmlSchemaValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        XmlSchemaValidationOptions opts = options is null ? DefaultValidationOptions : options.ValidateAndClone();
        return StreamingValidationRunner.ValidateStream(_index, utf8Xml, opts);
    }

    /// <summary>Streams and validates XML tokens directly from a caller-owned <see cref="Utf8XmlReader"/>.</summary>
    public XmlSchemaValidationResult Validate(ref Utf8XmlReader reader, XmlSchemaValidationOptions? options = null)
    {
        XmlSchemaValidationOptions opts = options is null ? DefaultValidationOptions : options.ValidateAndClone();
        return StreamingValidationRunner.ValidateReader(_index, ref reader, opts);
    }

    /// <summary>Asynchronously streams and validates a UTF-8 XML <see cref="Stream"/> without closing it.</summary>
    public ValueTask<XmlSchemaValidationResult> ValidateAsync(
        Stream utf8Xml,
        XmlSchemaValidationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        XmlSchemaValidationOptions opts = options is null ? DefaultValidationOptions : options.ValidateAndClone();
        return StreamingValidationRunner.ValidateStreamAsync(_index, utf8Xml, opts, cancellationToken);
    }

    /// <summary>Asynchronously streams and validates a UTF-8 XML <see cref="PipeReader"/> without completing it.</summary>
    public ValueTask<XmlSchemaValidationResult> ValidateAsync(
        PipeReader utf8Xml,
        XmlSchemaValidationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Xml);
        XmlSchemaValidationOptions opts = options is null ? DefaultValidationOptions : options.ValidateAndClone();
        return StreamingValidationRunner.ValidatePipeReaderAsync(_index, utf8Xml, opts, cancellationToken);
    }
}
