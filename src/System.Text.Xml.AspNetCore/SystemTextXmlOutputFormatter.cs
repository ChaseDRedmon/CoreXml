using System.Diagnostics.CodeAnalysis;
using System.Text.Xml.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Formatters;

namespace System.Text.Xml.AspNetCore;

/// <summary>
/// Writes a model to an XML response body using the library's asynchronous streaming serializer.
/// </summary>
/// <remarks>
/// UTF-8 responses write directly to <see cref="HttpResponse.BodyWriter"/> (<see cref="System.IO.Pipelines.PipeWriter"/>),
/// using zero-allocation bounded fast paths for small/medium payloads and incremental flush-threshold streaming
/// with async backpressure for large responses. Non-UTF-8 responses (such as UTF-16) transcode asynchronously
/// without synchronous I/O. Unsupported types are declined during content negotiation via <see cref="CanWriteType"/>.
/// </remarks>
public sealed class SystemTextXmlOutputFormatter : TextOutputFormatter
{
    private readonly XmlSerializerOptions _options;
    private readonly XmlSerializerContext? _context;

    /// <summary>
    /// Creates a formatter. When no options are supplied, fresh library defaults are used.
    /// </summary>
    [RequiresUnreferencedCode("Asynchronous XML serialization may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML serialization may require runtime code generation.")]
    public SystemTextXmlOutputFormatter(SystemTextXmlOptions? options = null)
    {
        SystemTextXmlOptions resolved = options ?? new SystemTextXmlOptions();
        _options = resolved.SerializerOptions;
        _context = SystemTextXmlValidation.ResolveContext(options, _options);
        ConfigureDefaults();
    }

    /// <summary>
    /// Creates a trim- and AOT-compatible formatter bound to a source-generated <see cref="XmlSerializerContext"/>.
    /// </summary>
    public SystemTextXmlOutputFormatter(XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _options = context.Options;
        _context = context;
        ConfigureDefaults();
    }

    private void ConfigureDefaults()
    {
        SupportedEncodings.Add(Encoding.UTF8);
        SupportedEncodings.Add(XmlFormatterEncoding.Generic);
        SupportedEncodings.Add(XmlFormatterEncoding.Little);
        SupportedEncodings.Add(XmlFormatterEncoding.Big);
        SupportedMediaTypes.Add("application/xml");
        SupportedMediaTypes.Add("text/xml");
        SupportedMediaTypes.Add("application/*+xml");
        SupportedMediaTypes.Add("text/*+xml");
    }

    /// <inheritdoc />
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The formatter constructor is annotated with RequiresUnreferencedCode.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "The formatter constructor is annotated with RequiresDynamicCode.")]
    public override bool CanWriteResult(OutputFormatterCanWriteContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (ProblemXml.CanWrite(context)) return true;
        if (context.Object is not null && context.ObjectType is not null && context.Object.GetType() != context.ObjectType
            && !(_context is not null
                ? XmlSerializer.CanSerialize(context.ObjectType, context.Object.GetType(), _context)
                : XmlSerializer.CanSerialize(context.ObjectType, context.Object.GetType(), _options)))
        {
            return false;
        }

        return base.CanWriteResult(context);
    }

    /// <inheritdoc />
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The formatter constructor is annotated with RequiresUnreferencedCode.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "The formatter constructor is annotated with RequiresDynamicCode.")]
    protected override bool CanWriteType(Type? type) =>
        _context is not null
            ? XmlSerializer.CanSerialize(type, _context)
            : XmlSerializer.CanSerialize(type, _options);

    /// <inheritdoc />
    public override async Task WriteResponseBodyAsync(OutputFormatterWriteContext context, Encoding selectedEncoding)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(selectedEncoding);

        if (context.Object is null)
        {
            return;
        }

        HttpContext httpContext = context.HttpContext;
        Type objectType = context.ObjectType ?? context.Object.GetType();
        if (!SystemTextXmlValidation.IsValidRootType(objectType))
        {
            throw new NotSupportedException($"'{objectType}' cannot be used as an XML metadata root.");
        }

        bool problem = ProblemXml.CanWrite(context);
        CancellationToken token = httpContext.RequestAborted;
        if (selectedEncoding.CodePage == Encoding.UTF8.CodePage)
        {
            if (problem)
                await ProblemXml.WriteAsync(httpContext.Response.Body, context.Object, _options, token).ConfigureAwait(ConfigureAwaitOptions.None);
            else
                await SerializeToPipeUnconditionalAsync(
                    httpContext.Response.BodyWriter, context.Object, objectType, token).ConfigureAwait(ConfigureAwaitOptions.None);
            return;
        }

        bool utf16 = selectedEncoding.CodePage is 1200 or 1201;
        bool explicitEndian = selectedEncoding is XmlFormatterEncoding ||
            XmlFormatterEncoding.IsExplicit(context.ContentType.Value ?? httpContext.Response.ContentType);
        Encoding target = selectedEncoding.CodePage switch
        {
            1200 => XmlFormatterEncoding.Generic,
            1201 => XmlFormatterEncoding.GenericBig,
            _ => selectedEncoding
        };
        using var output = XmlEncoding.CreateTranscodingWriteStream(httpContext.Response.Body, target, emitPreamble: utf16 && !explicitEndian,
            synchronous: false, token);
        if (problem)
            await ProblemXml.WriteAsync(output, context.Object, _options, token).ConfigureAwait(ConfigureAwaitOptions.None);
        else
            await SerializeToStreamUnconditionalAsync(output, context.Object, objectType, token).ConfigureAwait(ConfigureAwaitOptions.None);
        await output.FinishAsync(token).ConfigureAwait(false);
        await httpContext.Response.Body.FlushAsync(token).ConfigureAwait(ConfigureAwaitOptions.None);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The formatter constructor is annotated with RequiresUnreferencedCode.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "The formatter constructor is annotated with RequiresDynamicCode.")]
    private Task SerializeToPipeUnconditionalAsync(
        System.IO.Pipelines.PipeWriter bodyWriter,
        object value,
        Type objectType,
        CancellationToken cancellationToken)
    {
        if (_context is not null)
        {
            return XmlSerializer.SerializeAsync(bodyWriter, value, objectType, _context, cancellationToken);
        }

        return XmlSerializer.SerializeAsync(bodyWriter, value, objectType, _options, cancellationToken);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The formatter constructor is annotated with RequiresUnreferencedCode.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "The formatter constructor is annotated with RequiresDynamicCode.")]
    private Task SerializeToStreamUnconditionalAsync(
        Stream stream,
        object value,
        Type objectType,
        CancellationToken cancellationToken)
    {
        if (_context is not null)
        {
            return XmlSerializer.SerializeAsync(stream, value, objectType, _context, cancellationToken);
        }

        return XmlSerializer.SerializeAsync(stream, value, objectType, _options, cancellationToken);
    }
}
