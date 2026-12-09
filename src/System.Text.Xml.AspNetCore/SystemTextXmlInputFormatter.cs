using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Formatters;

namespace System.Text.Xml.AspNetCore;

/// <summary>
/// Binds an XML request body to a model type using the library's asynchronous serializer.
/// <remarks>
/// The asynchronous read path only supports built-in scalar contracts
/// (<see cref="XmlSerializer.DeserializeAsync{T}(Stream, XmlSerializerOptions?, CancellationToken)"/>),
/// so this formatter binds scalar model types (e.g. <c>string</c>, <c>int</c>, <c>bool</c>).
/// Unsupported model types are declined during content negotiation via <see cref="CanReadType"/>.
/// </remarks>
/// </summary>
public sealed class SystemTextXmlInputFormatter : TextInputFormatter
{
    private delegate Task<object?> ReadScalarDelegate(
        Stream stream,
        XmlSerializerOptions options,
        CancellationToken cancellationToken);

    private static MethodInfo? s_readScalarMethod;

    private static readonly ConcurrentDictionary<Type, ReadScalarDelegate> s_readDelegates = new();

    private readonly XmlSerializerOptions _options;

    /// <summary>
    /// Creates a formatter. When no options are supplied, fresh library defaults are used,
    /// which already satisfy the async API's requirements (DTDs disabled, finite character
    /// quotas, finite depth).
    /// </summary>
    [RequiresUnreferencedCode("Asynchronous XML serialization may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML serialization may require runtime code generation.")]
    public SystemTextXmlInputFormatter(SystemTextXmlOptions? options = null)
    {
        _options = (options ?? new SystemTextXmlOptions()).SerializerOptions;
        SupportedEncodings.Add(UTF8EncodingWithoutBOM);
        SupportedEncodings.Add(UTF16EncodingLittleEndian);
        SupportedMediaTypes.Add("application/xml");
        SupportedMediaTypes.Add("text/xml");
        SupportedMediaTypes.Add("application/*+xml");
    }

    /// <inheritdoc />
    protected override bool CanReadType(Type type)
    {
        if (type is null)
        {
            return false;
        }

        _options.MakeReadOnly();
        if (_options.AllowDtd || _options.MaxCharactersInDocument <= 0 || _options.MaxCharactersFromEntities <= 0)
        {
            return false;
        }

        return SystemTextXmlValidation.IsValidRootType(type)
            && SystemTextXmlValidation.IsSupportedScalar(type)
            && !SystemTextXmlValidation.HasConverter(_options, type);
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

            ReadScalarDelegate readDelegate = GetOrCreateReadDelegateUnconditional(context.ModelType);
            object? model;
            if (encoding.CodePage == Encoding.UTF8.CodePage)
            {
                model = await readDelegate(httpContext.Request.Body, _options, httpContext.RequestAborted).ConfigureAwait(false);
            }
            else
            {
                // Non-UTF-8: decode the request body to UTF-8 asynchronously before the UTF-8 async read.
                inputStream = Encoding.CreateTranscodingStream(httpContext.Request.Body, encoding, Encoding.UTF8, leaveOpen: true);
                model = await readDelegate(inputStream, _options, httpContext.RequestAborted).ConfigureAwait(false);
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
    private static ReadScalarDelegate GetOrCreateReadDelegateUnconditional(Type modelType) =>
        GetOrCreateReadDelegate(modelType);

    [RequiresUnreferencedCode("Asynchronous XML deserialization may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML deserialization may require runtime code generation.")]
    private static MethodInfo GetReadScalarMethod() =>
        s_readScalarMethod ??= typeof(SystemTextXmlInputFormatter)
            .GetMethod(nameof(ReadScalarAsync), BindingFlags.NonPublic | BindingFlags.Static,
                [typeof(Stream), typeof(XmlSerializerOptions), typeof(CancellationToken)])!;

    [RequiresUnreferencedCode("Asynchronous XML deserialization may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML deserialization may require runtime code generation.")]
    private static ReadScalarDelegate GetOrCreateReadDelegate(Type modelType) =>
        s_readDelegates.GetOrAdd(modelType, static type =>
            GetReadScalarMethod().MakeGenericMethod(type).CreateDelegate<ReadScalarDelegate>());

    [RequiresUnreferencedCode("Asynchronous XML deserialization may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML deserialization may require runtime code generation.")]
    private static async Task<object?> ReadScalarAsync<T>(Stream stream, XmlSerializerOptions options, CancellationToken cancellationToken) =>
        await XmlSerializer.DeserializeAsync<T>(stream, options, cancellationToken).ConfigureAwait(false);
}
