using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Xml.Serialization.Metadata;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Formatters;

namespace System.Text.Xml.AspNetCore;

/// <summary>
/// Writes a model to an XML response body using the library's asynchronous serializer.
/// <remarks>
/// The asynchronous write path supports flat object contracts whose members are limited to
/// <c>string</c>, <c>int</c>, <c>bool</c>, and nullable <c>int</c>/<c>bool</c> without custom converters (see
/// <see cref="XmlSerializer.SerializeAsync{T}(Stream, T, XmlSerializerOptions?, CancellationToken)"/>).
/// Unsupported types are declined during content negotiation via <see cref="CanWriteType"/>.
/// </remarks>
/// </summary>
public sealed class SystemTextXmlOutputFormatter : TextOutputFormatter
{
    private delegate Task WriteObjectDelegate(
        Stream stream,
        object value,
        XmlSerializerOptions options,
        XmlTypeInfo? typeInfo,
        CancellationToken cancellationToken);

    private static MethodInfo? s_serializeObjectMethod;

    private static readonly ConcurrentDictionary<Type, WriteObjectDelegate> s_writeDelegates = new();

    private readonly XmlSerializerOptions _options;

    /// <summary>
    /// Creates a formatter. When no options are supplied, fresh library defaults are used.
    /// </summary>
    [RequiresUnreferencedCode("Asynchronous XML serialization may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML serialization may require runtime code generation.")]
    public SystemTextXmlOutputFormatter(SystemTextXmlOptions? options = null)
    {
        _options = (options ?? new SystemTextXmlOptions()).SerializerOptions;
        SupportedEncodings.Add(Encoding.UTF8);
        SupportedEncodings.Add(Encoding.Unicode);
        SupportedMediaTypes.Add("application/xml");
        SupportedMediaTypes.Add("text/xml");
        SupportedMediaTypes.Add("application/*+xml");
    }

    /// <inheritdoc />
    public override bool CanWriteResult(OutputFormatterCanWriteContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Object is not null && context.ObjectType is not null && context.Object.GetType() != context.ObjectType)
        {
            return false;
        }

        return base.CanWriteResult(context);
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
        if (!type.IsClass
            || type == typeof(object)
            || SystemTextXmlValidation.IsSupportedScalar(type)
            || typeof(IEnumerable).IsAssignableFrom(type)
            || SystemTextXmlValidation.HasConverter(_options, type))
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

        if (info.Type != type || info.PolymorphicBase is not null)
        {
            return false;
        }

        if (info.RootName.Name.Length > SystemTextXmlValidation.AsyncMaxNameLength
            || info.RootName.Namespace.Length > SystemTextXmlValidation.AsyncPendingTagBudget)
        {
            return false;
        }

        if (_options.XmlEdition == Xml10Edition.Fourth
            && !SystemTextXmlValidation.IsFourthEditionNCName(info.RootName.Name))
        {
            return false;
        }

        foreach (var property in info.Properties)
        {
            if (property.Kind != XmlMemberKind.Text)
            {
                if (property.Name.Length > SystemTextXmlValidation.AsyncMaxNameLength
                    || property.NamespaceUri.Length > SystemTextXmlValidation.AsyncPendingTagBudget)
                {
                    return false;
                }

                if (_options.XmlEdition == Xml10Edition.Fourth
                    && !SystemTextXmlValidation.IsFourthEditionNCName(property.Name))
                {
                    return false;
                }
            }

            var memberType = property.PropertyType;
            var scalar = Nullable.GetUnderlyingType(memberType) ?? memberType;
            if ((scalar != typeof(string) && scalar != typeof(int) && scalar != typeof(bool))
                || SystemTextXmlValidation.HasConverter(_options, memberType))
            {
                return false;
            }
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

        XmlTypeInfo? typeInfo = TryGetTypeInfoUnconditional(objectType);
        WriteObjectDelegate writeDelegate = GetOrCreateWriteDelegateUnconditional(objectType);

        if (selectedEncoding.CodePage == Encoding.UTF8.CodePage)
        {
            await writeDelegate(httpContext.Response.Body, context.Object, _options, typeInfo, httpContext.RequestAborted).ConfigureAwait(false);
            return;
        }

        // The library writes UTF-8; transcode asynchronously to the selected encoding.
        Stream transcodingStream = Encoding.CreateTranscodingStream(httpContext.Response.Body, selectedEncoding, Encoding.UTF8, leaveOpen: true);
        ExceptionDispatchInfo? exceptionDispatchInfo = null;
        try
        {
            await writeDelegate(transcodingStream, context.Object, _options, typeInfo, httpContext.RequestAborted).ConfigureAwait(false);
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
    private XmlTypeInfo? TryGetTypeInfoUnconditional(Type objectType)
    {
        _options.TryGetTypeInfo(objectType, out XmlTypeInfo? typeInfo);
        return typeInfo;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The formatter constructor is annotated with RequiresUnreferencedCode.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "The formatter constructor is annotated with RequiresDynamicCode.")]
    private static WriteObjectDelegate GetOrCreateWriteDelegateUnconditional(Type objectType) =>
        GetOrCreateWriteDelegate(objectType);

    [RequiresUnreferencedCode("Asynchronous XML serialization may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML serialization may require runtime code generation.")]
    private static MethodInfo GetSerializeObjectMethod() =>
        s_serializeObjectMethod ??= typeof(SystemTextXmlOutputFormatter)
            .GetMethod(nameof(SerializeObjectAsync), BindingFlags.NonPublic | BindingFlags.Static,
                [typeof(Stream), typeof(object), typeof(XmlSerializerOptions), typeof(XmlTypeInfo), typeof(CancellationToken)])!;

    [RequiresUnreferencedCode("Asynchronous XML serialization may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML serialization may require runtime code generation.")]
    private static WriteObjectDelegate GetOrCreateWriteDelegate(Type objectType) =>
        s_writeDelegates.GetOrAdd(objectType, static type =>
            GetSerializeObjectMethod().MakeGenericMethod(type).CreateDelegate<WriteObjectDelegate>());

    [RequiresUnreferencedCode("Asynchronous XML serialization may require types that cannot be statically analyzed.")]
    [RequiresDynamicCode("Asynchronous XML serialization may require runtime code generation.")]
    private static Task SerializeObjectAsync<T>(
        Stream stream,
        object value,
        XmlSerializerOptions options,
        XmlTypeInfo? typeInfo,
        CancellationToken cancellationToken)
    {
        if (typeInfo is XmlTypeInfo<T> typedInfo)
        {
            return XmlSerializer.SerializeAsync(stream, (T)value, options, typedInfo, cancellationToken);
        }

        return XmlSerializer.SerializeAsync(stream, (T)value, options, cancellationToken);
    }
}
