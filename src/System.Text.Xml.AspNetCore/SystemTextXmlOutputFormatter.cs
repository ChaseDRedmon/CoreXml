using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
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
        SupportedEncodings.Add(Encoding.Unicode);
        SupportedMediaTypes.Add("application/xml");
        SupportedMediaTypes.Add("text/xml");
        SupportedMediaTypes.Add("application/*+xml");
    }

    /// <inheritdoc />
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The formatter constructor is annotated with RequiresUnreferencedCode.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "The formatter constructor is annotated with RequiresDynamicCode.")]
    public override bool CanWriteResult(OutputFormatterCanWriteContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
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

        if (selectedEncoding.CodePage == Encoding.UTF8.CodePage)
        {
            await SerializeToPipeUnconditionalAsync(
                httpContext.Response.BodyWriter, context.Object, objectType, httpContext.RequestAborted).ConfigureAwait(false);
            return;
        }

        // The library writes UTF-8; transcode asynchronously to the selected encoding.
        Stream transcodingStream = Encoding.CreateTranscodingStream(httpContext.Response.Body, selectedEncoding, Encoding.UTF8, leaveOpen: true);
        ExceptionDispatchInfo? exceptionDispatchInfo = null;
        try
        {
            await SerializeToStreamUnconditionalAsync(
                transcodingStream, context.Object, objectType, httpContext.RequestAborted).ConfigureAwait(false);
            await transcodingStream.FlushAsync(httpContext.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            exceptionDispatchInfo = ExceptionDispatchInfo.Capture(ex);
        }
        finally
        {
            try
            {
                await transcodingStream.DisposeAsync().ConfigureAwait(false);
            }
            catch when (exceptionDispatchInfo is not null)
            {
            }

            exceptionDispatchInfo?.Throw();
        }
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
