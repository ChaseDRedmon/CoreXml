using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using CoreXml.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Formatters;
using System.Text;

namespace CoreXml.AspNetCore;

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
public sealed class CoreXmlInputFormatter : TextInputFormatter
{
    private readonly XmlSerializerOptions _options;
    private readonly XmlSerializerContext? _context;
    private readonly bool _includeDetailedErrorMessages;

    /// <summary>
    /// Creates a formatter. When no options are supplied, fresh library defaults are used,
    /// which already satisfy the async API's requirements (DTDs disabled, finite character
    /// quotas, finite depth).
    /// </summary>
    [RequiresUnreferencedCode("Asynchronous XML serialization may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML serialization may require runtime code generation.")]
    public CoreXmlInputFormatter(CoreXmlOptions? options = null)
    {
        CoreXmlOptions resolved = options ?? new CoreXmlOptions();
        _options = resolved.SerializerOptions;
        _context = CoreXmlValidation.ResolveContext(options, _options);
        _includeDetailedErrorMessages = resolved.IncludeDetailedErrorMessages;
        ConfigureDefaults();
    }

    /// <summary>
    /// Creates a trim- and AOT-compatible formatter bound to a source-generated <see cref="XmlSerializerContext"/>.
    /// </summary>
    public CoreXmlInputFormatter(XmlSerializerContext context)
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
        SupportedEncodings.Add(XmlFormatterEncoding.Big);
        if (_options.AllowLatin1AndWindows1252)
        {
            SupportedEncodings.Add(Encoding.Latin1);
            SupportedEncodings.Add(XmlEncoding.Windows1252);
        }
        SupportedMediaTypes.Add("application/xml");
        SupportedMediaTypes.Add("text/xml");
        SupportedMediaTypes.Add("application/*+xml");
        SupportedMediaTypes.Add("text/*+xml");
    }

    /// <inheritdoc />
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The formatter constructor is annotated with RequiresUnreferencedCode.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "The formatter constructor is annotated with RequiresDynamicCode.")]
    protected override bool CanReadType(Type type) => CanReadTypeCore(type);

    [RequiresUnreferencedCode("Asynchronous XML contract discovery may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML contract discovery may require runtime code generation.")]
    private bool CanReadTypeCore(Type type) =>
        _context is not null
            ? XmlSerializer.CanDeserializeAsync(type, _context)
            : XmlSerializer.CanDeserializeAsync(type, _options);

    /// <inheritdoc />
    public override Task<InputFormatterResult> ReadRequestBodyAsync(InputFormatterContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        // MVC canonicalizes aliases via Encoding.GetEncoding. Keep explicit
        // endianness and support Windows-1252 without a global code-page provider.
        string? mediaType = context.HttpContext.Request.ContentType;
        if (XmlFormatterEncoding.TryGetCharset(mediaType, out ReadOnlySpan<char> charset)
            && !charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase)
            && !charset.Equals("utf8", StringComparison.OrdinalIgnoreCase))
        {
            string? canonical = charset.Equals("utf-16le", StringComparison.OrdinalIgnoreCase) ? "utf-16le"
                : charset.Equals("utf-16be", StringComparison.OrdinalIgnoreCase) ? "utf-16be"
                : charset.Equals("windows-1252", StringComparison.OrdinalIgnoreCase) ? "windows-1252"
                : charset.Equals("cp1252", StringComparison.OrdinalIgnoreCase) ? "cp1252"
                : null;
            if (canonical is not null
                && XmlEncoding.TryResolveTransportCharset(canonical, out Encoding? resolved, out XmlTransportCharsetKind kind))
            {
                int codePage = kind switch
                {
                    XmlTransportCharsetKind.Utf16LittleEndian => 1200,
                    XmlTransportCharsetKind.Utf16BigEndian => 1201,
                    _ when _options.AllowLatin1AndWindows1252 && resolved?.CodePage == 1252 => 1252,
                    _ => 0,
                };
                if (codePage != 0)
                {
                    foreach (var supported in SupportedEncodings)
                        if (supported.CodePage == codePage) return ReadRequestBodyAsync(context, supported);
                }
            }
        }
        return base.ReadRequestBodyAsync(context);
    }

    /// <inheritdoc />
    public override async Task<InputFormatterResult> ReadRequestBodyAsync(InputFormatterContext context, Encoding encoding)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(encoding);

        HttpContext httpContext = context.HttpContext;
        using Activity? activity = CoreXmlAspNetCoreTelemetry.StartRead();
        long startTimestamp = CoreXmlAspNetCoreTelemetry.GetStartTimestamp(activity);
        Stream? inputStream = null;
        try
        {
            if (!CoreXmlValidation.IsValidRootType(context.ModelType))
            {
                throw new NotSupportedException($"'{context.ModelType}' cannot be used as an XML metadata root.");
            }

            object? model;
            string? contentType = httpContext.Request.ContentType;
            if (encoding.CodePage == Encoding.UTF8.CodePage)
            {
                bool labelled = XmlFormatterEncoding.TryGetCharset(contentType, out _);
                model = await DeserializeFromPipeUnconditionalAsync(
                    httpContext.Request.BodyReader, context.ModelType, labelled, httpContext.RequestAborted).ConfigureAwait(false);
            }
            else
            {
                if (encoding.CodePage is 1252 or 28591 && !_options.AllowLatin1AndWindows1252)
                    throw new NotSupportedException("Legacy XML request encodings require explicit opt-in.");
                inputStream = XmlEncoding.CreateTranscodingReadStream(httpContext.Request.Body, encoding, isTransportEncoding: true,
                        explicitEndian: XmlFormatterEncoding.IsExplicit(contentType));
                model = await DeserializeFromStreamUnconditionalAsync(
                    inputStream, context.ModelType, httpContext.RequestAborted).ConfigureAwait(false);
            }

            CoreXmlAspNetCoreTelemetry.Record(activity, startTimestamp, "read", "success");
            return InputFormatterResult.Success(model);
        }
        catch (OperationCanceledException) when (httpContext.RequestAborted.IsCancellationRequested)
        {
            CoreXmlAspNetCoreTelemetry.Record(activity, startTimestamp, "read", "canceled");
            throw;
        }
        catch (Exception ex) when (ex is XmlProcessingException
            or FormatException
            or OverflowException
            or ArgumentException
            or InvalidOperationException
            or NotSupportedException
            or InvalidDataException)
        {
            CoreXmlAspNetCoreTelemetry.Record(
                activity,
                startTimestamp,
                "read",
                "failure",
                CoreXmlAspNetCoreTelemetry.FailureKindTag(ex));
            if (_includeDetailedErrorMessages)
                context.ModelState.TryAddModelError(string.Empty, ex, context.Metadata);
            else
                context.ModelState.TryAddModelError(string.Empty, "The XML request body could not be parsed or deserialized.");
            return InputFormatterResult.Failure();
        }
        catch (Exception ex)
        {
            CoreXmlAspNetCoreTelemetry.Record(
                activity,
                startTimestamp,
                "read",
                "failure",
                CoreXmlAspNetCoreTelemetry.FailureKindTag(ex));
            throw;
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
        bool labelled,
        CancellationToken cancellationToken)
    {
        if (labelled)
        {
            return _context is not null
                ? XmlSerializer.DeserializeUtf8TransportAsync(bodyReader, modelType, _context, cancellationToken)
                : XmlSerializer.DeserializeUtf8TransportAsync(bodyReader, modelType, _options, cancellationToken);
        }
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
