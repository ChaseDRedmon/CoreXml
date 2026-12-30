using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Json;

/// <summary>Transcodes one UTF-8 document at a time using token readers and writers.</summary>
/// <remarks>
/// Instances are reusable and safe for concurrent use. Each operation owns its parsing state.
/// Output can be partial on failure. Discard that output. Callers retain ownership of all transports.
/// </remarks>
public sealed class XmlJsonTranscoder
{
    private static readonly StreamPipeReaderOptions s_reader = new(pool: ZeroingMemoryPool.Instance, leaveOpen: true);
    private static readonly StreamPipeWriterOptions s_writer = new(pool: ZeroingMemoryPool.Instance, leaveOpen: true);
    // Replaying a FHIR entry window can append an entire Bundle before the
    // next flush. Coalesce small tags in 16 KiB segments on owned adapters.
    private static readonly StreamPipeWriterOptions s_bundleWriter = new(pool: ZeroingMemoryPool.Instance, minimumBufferSize: 16 * 1024, leaveOpen: true);

    private readonly XmlJsonTranscodeOptions _options;
    private readonly Field? _root;
    private readonly bool _fhir;

    /// <summary>Creates a convention mapping for documents without metadata.</summary>
    public XmlJsonTranscoder(XmlJsonTranscodeOptions? options = null)
    {
        _options = XmlJsonTranscodeOptions.Check(options);
        if (_options.PropertyNamingPolicy is not null)
            throw new ArgumentException("Reversible naming policies require metadata.", nameof(options));
    }

    private XmlJsonTranscoder(XmlJsonTranscodeOptions? options, bool fhir) : this(options)
    {
        if (!string.Equals(_options.AttributePrefix, "@", StringComparison.Ordinal) ||
            !string.Equals(_options.TextKey, "#text", StringComparison.Ordinal) || _options.MaxDepth > 128)
            throw new ArgumentException("FHIR uses fixed wire names and supports at most 128 XML levels.", nameof(options));
        _fhir = fhir;
    }

    /// <summary>Creates a mapping for the FHIR R4 directory subset of Bundle, Organization, Endpoint and Location.</summary>
    /// <remarks>Maps wire representations only. Does not validate clinical rules or arbitrary FHIR profiles.</remarks>
    public static XmlJsonTranscoder ForFhirR4Directory(XmlJsonTranscodeOptions? options = null) =>
        new(options, fhir: true);

    private XmlJsonTranscoder(XmlTypeInfo root, Func<Type, XmlTypeInfo?>? resolver, bool useMemberName,
        XmlJsonTranscodeOptions? options)
    {
        _options = XmlJsonTranscodeOptions.Check(options);
        _root = Schema.Compile(root, resolver, useMemberName, _options);
    }

    /// <summary>Compiles a mapping using a generated context for the root and nested types.</summary>
    public static XmlJsonTranscoder FromContext<T>(XmlSerializerContext context, XmlJsonTranscodeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        XmlTypeInfo root = context.GetTypeInfo(typeof(T)) ?? throw new NotSupportedException("Missing root metadata.");
        return new(root, context.GetTypeInfo, context.Options.UseCollectionPropertyNameAsItemName, options);
    }

    /// <summary>Compiles a mapping using explicit metadata. The resolver supplies nested contract definitions.</summary>
    public static XmlJsonTranscoder FromMetadata(XmlTypeInfo root, IXmlTypeInfoResolver? resolver = null,
        XmlJsonTranscodeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        return new(root, resolver is null ? null : resolver.GetTypeInfo, false, options);
    }

    /// <summary>Compiles a mapping using serializer options, including reflection-based definitions.</summary>
    [RequiresUnreferencedCode("Reflection metadata may depend on members removed by trimming.")]
    [RequiresDynamicCode("Reflection metadata may require runtime code generation.")]
    public static XmlJsonTranscoder FromOptions<T>(XmlSerializerOptions serializerOptions,
        XmlJsonTranscodeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(serializerOptions);
        return new(serializerOptions.GetTypeInfo<T>(), serializerOptions.GetTypeInfo,
            serializerOptions.UseCollectionPropertyNameAsItemName, options);
    }

    /// <summary>Reads one UTF-8 XML document and appends the corresponding JSON.</summary>
    public void XmlToJson(ReadOnlySpan<byte> xml, IBufferWriter<byte> json) => Convert(xml, json, fromXml: true);

    /// <summary>Reads one UTF-8 JSON object and appends the corresponding XML document.</summary>
    public void JsonToXml(ReadOnlySpan<byte> json, IBufferWriter<byte> xml) => Convert(json, xml, fromXml: false);

    /// <summary>Streams XML to JSON, awaiting pipe backpressure. Leaves both pipes open.</summary>
    public Task XmlToJsonAsync(PipeReader xml, PipeWriter json, CancellationToken cancellationToken = default) =>
        ConvertAsync(xml, json, fromXml: true, cancellationToken);

    /// <summary>Streams JSON to XML, awaiting pipe backpressure. Leaves both pipes open.</summary>
    public Task JsonToXmlAsync(PipeReader json, PipeWriter xml, CancellationToken cancellationToken = default) =>
        ConvertAsync(json, xml, fromXml: false, cancellationToken);

    /// <summary>Streams XML to JSON, leaving both streams open.</summary>
    public Task XmlToJsonAsync(Stream xml, Stream json, CancellationToken cancellationToken = default) =>
        ConvertAsync(xml, json, fromXml: true, cancellationToken);

    /// <summary>Streams JSON to XML, leaving both streams open.</summary>
    public Task JsonToXmlAsync(Stream json, Stream xml, CancellationToken cancellationToken = default) =>
        ConvertAsync(json, xml, fromXml: false, cancellationToken);

    private TranscodeSession Start(IBufferWriter<byte> output, bool fromXml)
    {
        ArgumentNullException.ThrowIfNull(output);
        var sink = new BoundedWriter(output, _options.MaxDocumentBytes);
        if (_fhir) return fromXml ? new FhirXmlInput(sink, _options) : new FhirJsonInput(sink, _options);
        if (!fromXml) return new JsonInput(sink, _options, _root);
        return _root is null ? new ConventionInput(sink, _options) : new SchemaInput(sink, _options, _root);
    }

    private void Convert(ReadOnlySpan<byte> input, IBufferWriter<byte> output, bool fromXml)
    {
        if (input.Length > _options.MaxDocumentBytes) throw new InvalidDataException("Document too large.");
        using TranscodeSession session = Start(output, fromXml);
        session.Finish(input);
    }

    private async Task ConvertAsync(PipeReader input, PipeWriter output, bool fromXml, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        using TranscodeSession session = Start(output, fromXml);
        await session.PumpAsync(input, output, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
    }

    private async Task ConvertAsync(Stream input, Stream output, bool fromXml, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        PipeReader reader = PipeReader.Create(input, s_reader);
        try
        {
            StreamPipeWriterOptions writerOptions = _fhir && !fromXml && _options.MaxBufferedBytes >= 16 * 1024
                ? s_bundleWriter : s_writer;
            PipeWriter writer = PipeWriter.Create(output, writerOptions);
            try
            {
                await ConvertAsync(reader, writer, fromXml, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
            }
            catch (Exception error)
            {
                await writer.CompleteAsync(error).ConfigureAwait(false);
                throw;
            }
            await writer.CompleteAsync().ConfigureAwait(false);
        }
        finally
        {
            await reader.CompleteAsync().ConfigureAwait(false);
        }
    }
}
