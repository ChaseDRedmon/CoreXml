using System.Diagnostics.CodeAnalysis;
using System.Net;
using CoreXml;
using CoreXml.Mtom;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Serializer = CoreXml.XmlSerializer;

namespace CoreXml.Http;

/// <summary>
/// Provides streaming HTTP content formatted as MIME <c>multipart/related</c> (<c>application/xop+xml</c>)
/// MTOM/XOP serialized by <see cref="XmlSerializer"/> and <see cref="XmlMtomPackageWriter"/>.
/// </summary>
public sealed class MtomXmlContent : HttpContent
{
    private readonly XmlSerializerOptions? _options;
    private readonly XmlSerializerContext? _context;
    private readonly XmlXopLimits? _limits;

    /// <summary>Gets the object to serialize as an MTOM/XOP package.</summary>
    public object? Value { get; }

    /// <summary>Gets the declared serialization type of <see cref="Value"/>.</summary>
    public Type ObjectType { get; }

    /// <summary>Gets the optional serializer options used when no <see cref="Context"/> is provided.</summary>
    public XmlSerializerOptions? Options => _options;

    /// <summary>Gets the optional source-generated serializer context.</summary>
    public XmlSerializerContext? Context => _context;

    /// <summary>Gets a clone of the optional MTOM/XOP resource limits configured for this content.</summary>
    public XmlXopLimits? Limits => _limits?.Clone();

    /// <summary>Gets the MIME multipart boundary matching <see cref="System.Net.Http.Headers.HttpContentHeaders.ContentType"/>.</summary>
    public string Boundary { get; }

    /// <summary>Gets the normalized Content-ID of the root XOP XML Infoset part.</summary>
    public string StartContentId { get; }

    /// <summary>Gets the <c>start-info</c> media type emitted on the root XOP XML Infoset part.</summary>
    public string StartInfo { get; }

    private MtomXmlContent(
        object? inputValue,
        Type inputType,
        XmlSerializerOptions? options,
        XmlSerializerContext? context,
        XmlXopLimits? limits,
        string? startInfo,
        string? boundary,
        string? startContentId)
    {
        ArgumentNullException.ThrowIfNull(inputType);
        if (inputValue is not null && !inputType.IsAssignableFrom(inputValue.GetType()))
        {
            throw new ArgumentException(
                $"The value's runtime type '{inputValue.GetType()}' must be assignable to the specified type '{inputType}'.",
                nameof(inputType));
        }

        _limits = limits?.Clone();
        string effectiveStartInfo = string.IsNullOrEmpty(startInfo) ? "application/xml" : startInfo;
        MtomHttpHelpers.ValidatedMtomHeader header = MtomHttpHelpers.CreateValidatedHeader(
            effectiveStartInfo,
            boundary,
            startContentId,
            _limits);

        Value = inputValue;
        ObjectType = inputType;
        _options = options;
        _context = context;
        Boundary = header.Boundary;
        StartContentId = header.StartContentId;
        StartInfo = header.StartInfo;
        Headers.ContentType = header.ContentType;
    }

    /// <summary>Creates a new <see cref="MtomXmlContent"/> instance for <paramref name="inputValue"/>.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static MtomXmlContent Create<T>(
        T inputValue,
        XmlSerializerOptions? options = null,
        XmlXopLimits? limits = null,
        string? startInfo = "application/xml",
        string? boundary = null,
        string? startContentId = null) =>
        new(inputValue, typeof(T), options, context: null, limits, startInfo, boundary, startContentId);

    /// <summary>Creates a new <see cref="MtomXmlContent"/> instance for <paramref name="inputValue"/> and <paramref name="inputType"/>.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static MtomXmlContent Create(
        object? inputValue,
        Type inputType,
        XmlSerializerOptions? options = null,
        XmlXopLimits? limits = null,
        string? startInfo = "application/xml",
        string? boundary = null,
        string? startContentId = null) =>
        new(inputValue, inputType, options, context: null, limits, startInfo, boundary, startContentId);

    /// <summary>Creates a new AOT-safe <see cref="MtomXmlContent"/> instance using a source-generated <see cref="XmlSerializerContext"/>.</summary>
    public static MtomXmlContent Create<T>(
        T inputValue,
        XmlSerializerContext context,
        XmlXopLimits? limits = null,
        string? startInfo = "application/xml",
        string? boundary = null,
        string? startContentId = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new(inputValue, typeof(T), options: null, context, limits, startInfo, boundary, startContentId);
    }

    /// <summary>Creates a new AOT-safe <see cref="MtomXmlContent"/> instance using a source-generated <see cref="XmlSerializerContext"/>.</summary>
    public static MtomXmlContent Create(
        object? inputValue,
        Type inputType,
        XmlSerializerContext context,
        XmlXopLimits? limits = null,
        string? startInfo = "application/xml",
        string? boundary = null,
        string? startContentId = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new(inputValue, inputType, options: null, context, limits, startInfo, boundary, startContentId);
    }

    /// <inheritdoc />
    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }

    /// <inheritdoc />
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection factory methods on MtomXmlContent are annotated with RequiresUnreferencedCode; context overloads preserve contracts via XmlSerializerContext.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Reflection factory methods on MtomXmlContent are annotated with RequiresDynamicCode; context overloads preserve contracts via XmlSerializerContext.")]
    protected override void SerializeToStream(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        cancellationToken.ThrowIfCancellationRequested();

        XmlTypeInfo? typeInfo = ResolveContextTypeInfo();
        using var package = new XmlMtomPackageWriter(
            stream,
            startInfo: StartInfo,
            boundary: Boundary,
            startContentId: StartContentId,
            limits: _limits,
            leaveOpen: true);

        XmlSerializerOptions effective = CreateEffectiveOptions(package);
        using (Stream rootStream = package.OpenRootXmlStream())
        {
            if (typeInfo is not null)
            {
                Serializer.Serialize(rootStream, Value, effective, typeInfo);
            }
            else
            {
                Serializer.Serialize(rootStream, Value, ObjectType, effective);
            }
        }

        package.Complete();
    }

    /// <inheritdoc />
    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    /// <inheritdoc />
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Reflection factory methods on MtomXmlContent are annotated with RequiresUnreferencedCode; context overloads preserve contracts via XmlSerializerContext.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Reflection factory methods on MtomXmlContent are annotated with RequiresDynamicCode; context overloads preserve contracts via XmlSerializerContext.")]
    protected override async Task SerializeToStreamAsync(
        Stream stream,
        TransportContext? context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        cancellationToken.ThrowIfCancellationRequested();

        XmlTypeInfo? typeInfo = ResolveContextTypeInfo();
        var package = new XmlMtomPackageWriter(
            stream,
            startInfo: StartInfo,
            boundary: Boundary,
            startContentId: StartContentId,
            limits: _limits,
            leaveOpen: true);

        await using (package.ConfigureAwait(false))
        {
            XmlSerializerOptions effective = CreateEffectiveOptions(package);
            Stream rootStream = await package.OpenRootXmlStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (rootStream.ConfigureAwait(false))
            {
                if (typeInfo is not null)
                {
                    await Serializer.SerializeAsync(rootStream, Value, effective, typeInfo, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
                }
                else
                {
                    await Serializer.SerializeAsync(rootStream, Value, ObjectType, effective, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
                }
            }

            await package.CompleteAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private XmlTypeInfo? ResolveContextTypeInfo()
    {
        if (_context is null)
            return null;

        return _context.GetTypeInfo(ObjectType)
            ?? throw new InvalidOperationException($"Type '{ObjectType}' is not registered in '{_context.GetType()}'.");
    }

    private XmlSerializerOptions CreateEffectiveOptions(XmlXopResolver resolver)
    {
        if (_context is not null)
        {
            return new XmlSerializerOptions(_context.Options)
            {
                TypeInfoResolver = _context,
                XopResolver = resolver
            };
        }

        XmlSerializerOptions copy = _options is null ? new XmlSerializerOptions() : new XmlSerializerOptions(_options);
        copy.XopResolver = resolver;
        return copy;
    }
}
