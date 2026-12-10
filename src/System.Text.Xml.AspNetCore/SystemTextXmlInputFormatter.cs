using System.Diagnostics.CodeAnalysis;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Formatters;

namespace System.Text.Xml.AspNetCore;

/// <summary>
/// Binds an XML request body to a model type using the library's asynchronous streaming serializer.
/// </summary>
/// <remarks>
/// UTF-8 requests read directly from <see cref="HttpRequest.BodyReader"/> (<see cref="System.IO.Pipelines.PipeReader"/>),
/// automatically taking the zero-copy single-segment fast path for small/contiguous requests and streaming
/// incrementally across chunk boundaries for multi-megabyte uploads. Non-UTF-8 requests (such as UTF-16)
/// transcode asynchronously to UTF-8 without synchronous I/O. Unsupported model types are declined during
/// content negotiation via <see cref="CanReadType"/>.
/// </remarks>
public sealed class SystemTextXmlInputFormatter : TextInputFormatter
{
    private readonly XmlSerializerOptions _options;
    private readonly XmlSerializerContext? _context;

    /// <summary>
    /// Creates a formatter. When no options are supplied, fresh library defaults are used,
    /// which already satisfy the async API's requirements (DTDs disabled, finite character
    /// quotas, finite depth).
    /// </summary>
    [RequiresUnreferencedCode("Asynchronous XML serialization may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML serialization may require runtime code generation.")]
    public SystemTextXmlInputFormatter(SystemTextXmlOptions? options = null)
    {
        SystemTextXmlOptions resolved = options ?? new SystemTextXmlOptions();
        _options = resolved.SerializerOptions;
        _context = SystemTextXmlValidation.ResolveContext(options, _options);
        ConfigureDefaults();
    }

    /// <summary>
    /// Creates a trim- and AOT-compatible formatter bound to a source-generated <see cref="XmlSerializerContext"/>.
    /// </summary>
    public SystemTextXmlInputFormatter(XmlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _options = context.Options;
        _context = context;
        ConfigureDefaults();
    }

    private void ConfigureDefaults()
    {
        SupportedEncodings.Add(UTF8EncodingWithoutBOM);
        SupportedEncodings.Add(UTF16EncodingLittleEndian);
        SupportedMediaTypes.Add("application/xml");
        SupportedMediaTypes.Add("text/xml");
        SupportedMediaTypes.Add("application/*+xml");
    }

    /// <inheritdoc />
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The formatter constructor is annotated with RequiresUnreferencedCode.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "The formatter constructor is annotated with RequiresDynamicCode.")]
    protected override bool CanReadType(Type type) => CanReadTypeCore(type);

    [RequiresUnreferencedCode("Asynchronous XML contract discovery may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML contract discovery may require runtime code generation.")]
    private bool CanReadTypeCore(Type type)
    {
        if (type is null || !SystemTextXmlValidation.IsValidRootType(type))
        {
            return false;
        }

        _options.MakeReadOnly();
        if (_options.AllowDtd || _options.MaxCharactersInDocument <= 0 || _options.MaxCharactersFromEntities <= 0)
        {
            return false;
        }

        if (SystemTextXmlValidation.HasConverter(_options, type))
        {
            return false;
        }

        if (SystemTextXmlValidation.IsSupportedScalar(type))
        {
            return SystemTextXmlValidation.IsDefaultRootNameValidForEdition(type, _options);
        }

        CollectionStatus collection = SystemTextXmlValidation.InspectCollection(type, out _);
        if (collection == CollectionStatus.Supported)
        {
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

        if (string.Equals(info.RootName.Namespace, SystemTextXmlValidation.XmlnsNamespace, StringComparison.Ordinal))
        {
            return false;
        }

        return SystemTextXmlValidation.IsEditionValidTypeInfo(info, _options);
    }

    /// <inheritdoc />
    public override async Task<InputFormatterResult> ReadRequestBodyAsync(InputFormatterContext context, Encoding encoding)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(encoding);

        HttpContext httpContext = context.HttpContext;
        Stream? inputStream = null;
        try
        {
            if (!SystemTextXmlValidation.IsValidRootType(context.ModelType))
            {
                throw new NotSupportedException($"'{context.ModelType}' cannot be used as an XML metadata root.");
            }

            object? model;
            if (encoding.CodePage == Encoding.UTF8.CodePage)
            {
                model = await DeserializeFromPipeUnconditionalAsync(
                    httpContext.Request.BodyReader, context.ModelType, httpContext.RequestAborted).ConfigureAwait(false);
            }
            else
            {
                // Non-UTF-8: decode the request body to UTF-8 asynchronously before the UTF-8 async read.
                inputStream = Encoding.CreateTranscodingStream(httpContext.Request.Body, encoding, Encoding.UTF8, leaveOpen: true);
                model = await DeserializeFromStreamUnconditionalAsync(
                    inputStream, context.ModelType, httpContext.RequestAborted).ConfigureAwait(false);
            }

            return InputFormatterResult.Success(model);
        }
        catch (OperationCanceledException) when (httpContext.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlProcessingException
            or FormatException
            or OverflowException
            or ArgumentException
            or InvalidOperationException
            or NotSupportedException)
        {
            context.ModelState.TryAddModelError(string.Empty, ex, context.Metadata);
            return InputFormatterResult.Failure();
        }
        finally
        {
            if (inputStream is not null)
            {
                await inputStream.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The formatter constructor is annotated with RequiresUnreferencedCode.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "The formatter constructor is annotated with RequiresDynamicCode.")]
    private ValueTask<object?> DeserializeFromPipeUnconditionalAsync(
        System.IO.Pipelines.PipeReader bodyReader,
        Type modelType,
        CancellationToken cancellationToken)
    {
        if (_context is not null)
        {
            return XmlSerializer.DeserializeAsync(bodyReader, modelType, _context, cancellationToken);
        }

        return XmlSerializer.DeserializeAsync(bodyReader, modelType, _options, cancellationToken);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The formatter constructor is annotated with RequiresUnreferencedCode.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "The formatter constructor is annotated with RequiresDynamicCode.")]
    private ValueTask<object?> DeserializeFromStreamUnconditionalAsync(
        Stream inputStream,
        Type modelType,
        CancellationToken cancellationToken)
    {
        if (_context is not null)
        {
            return XmlSerializer.DeserializeAsync(inputStream, modelType, _context, cancellationToken);
        }

        return XmlSerializer.DeserializeAsync(inputStream, modelType, _options, cancellationToken);
    }
}
