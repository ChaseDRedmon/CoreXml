using System.Diagnostics.CodeAnalysis;
using System.Text.Xml.Internal.Writer;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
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
            && !CanWriteRuntimeTypeMismatch(context.ObjectType, context.Object.GetType()))
        {
            return false;
        }

        return base.CanWriteResult(context);
    }

    [RequiresUnreferencedCode("Asynchronous XML contract discovery may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML contract discovery may require runtime code generation.")]
    private bool CanWriteRuntimeTypeMismatch(Type declaredType, Type runtimeType)
    {
        if (!SystemTextXmlValidation.IsValidRootType(declaredType))
        {
            return false;
        }

        if (Nullable.GetUnderlyingType(declaredType) == runtimeType)
        {
            return true;
        }

        _options.MakeReadOnly();
        if (SystemTextXmlValidation.HasConverter(_options, declaredType))
        {
            return true;
        }

        if (SystemTextXmlValidation.InspectCollection(declaredType, out _) == CollectionStatus.Supported)
        {
            return !SystemTextXmlValidation.IsConcurrentQueueOrStack(declaredType);
        }

        try
        {
            if (_options.TryGetTypeInfo(declaredType, out XmlTypeInfo? info) && info?.DerivedTypes is { Count: > 0 } derived)
            {
                foreach (KeyValuePair<string, XmlTypeInfo> entry in derived)
                {
                    if (entry.Value.Type == runtimeType)
                    {
                        return true;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or XmlProcessingException)
        {
            return false;
        }

        return false;
    }

    /// <inheritdoc />
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The formatter constructor is annotated with RequiresUnreferencedCode.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "The formatter constructor is annotated with RequiresDynamicCode.")]
    protected override bool CanWriteType(Type? type) => CanWriteTypeCore(type);

    [RequiresUnreferencedCode("Asynchronous XML contract discovery may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML contract discovery may require runtime code generation.")]
    private bool CanWriteTypeCore(Type? type)
    {
        if (type is null || !SystemTextXmlValidation.IsValidRootType(type))
        {
            return false;
        }

        _options.MakeReadOnly();
        if (SystemTextXmlValidation.HasConverter(_options, type))
        {
            return SystemTextXmlValidation.IsDefaultRootNameValidForEdition(type, _options);
        }

        if (SystemTextXmlValidation.IsSupportedScalar(type))
        {
            return SystemTextXmlValidation.IsDefaultRootNameValidForEdition(type, _options);
        }

        CollectionStatus collection = SystemTextXmlValidation.InspectCollection(type, out Type? itemType);
        if (collection == CollectionStatus.Supported)
        {
            if (itemType == typeof(object) && !SystemTextXmlValidation.HasConverter(_options, typeof(object)))
            {
                return false;
            }

            return SystemTextXmlValidation.IsDefaultRootNameValidForEdition(type, _options);
        }
        if (collection == CollectionStatus.Unsupported)
        {
            return false;
        }

        XmlTypeInfo? info;
        try
        {
            if (!_options.TryGetTypeInfo(type, out info) || info is null)
            {
                return false;
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or XmlProcessingException)
        {
            return false;
        }

        if (!SystemTextXmlValidation.IsEditionValidTypeInfo(info, _options))
        {
            return false;
        }

        if (SystemTextXmlValidation.HasUnconvertibleObjectMember(info, _options))
        {
            return false;
        }

        return true;
    }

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
        using var output = new XmlTranscodingWriteStream(httpContext.Response.Body, target, utf16 && !explicitEndian,
            synchronous: false, token);
        if (problem)
            await ProblemXml.WriteAsync(output, context.Object, _options, token).ConfigureAwait(ConfigureAwaitOptions.None);
        else
            await SerializeToStreamUnconditionalAsync(output, context.Object, objectType, token).ConfigureAwait(ConfigureAwaitOptions.None);
        await output.FinishAsync().ConfigureAwait(false);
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
