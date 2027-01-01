using System.Diagnostics.CodeAnalysis;
using CoreXml.Serialization;

namespace CoreXml.Mtom;

/// <summary>Result returned by <see cref="XmlMtomSerializer"/> deserialization methods, keeping spilled attachment streams alive until disposed.</summary>
public sealed class XmlMtomDeserializationResult<T> : IDisposable, IAsyncDisposable
{
    private readonly XmlMtomPackageReader _packageReader;

    internal XmlMtomDeserializationResult(T? value, XmlMtomPackageReader packageReader)
    {
        Value = value;
        _packageReader = packageReader;
    }

    /// <summary>Gets the deserialized value.</summary>
    public T? Value { get; }

    /// <summary>Gets the underlying MTOM package reader (including attachment Content-IDs and start-info).</summary>
    public XmlMtomPackageReader Package => _packageReader;

    /// <inheritdoc />
    public void Dispose() => _packageReader.Dispose();

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _packageReader.DisposeAsync();
}

/// <summary>
/// High-level streaming MTOM/XOP package serializer and deserializer built on <see cref="XmlSerializer"/>,
/// <see cref="XmlMtomPackageWriter"/>, and <see cref="XmlMtomPackageReader"/>.
/// </summary>
public static class XmlMtomSerializer
{
    /// <summary>
    /// Serializes <paramref name="value"/> into a MIME <c>multipart/related</c> (<c>application/xop+xml</c>) stream
    /// and returns the formatted <c>Content-Type</c> header value.
    /// </summary>
    [RequiresUnreferencedCode("Reflection-based XML serialization may reference members removed by trimming.")]
    [RequiresDynamicCode("Reflection-based XML serialization may require runtime code generation.")]
    public static string Serialize<T>(
        Stream destination,
        T value,
        XmlSerializerOptions? options = null,
        XmlXopLimits? limits = null,
        string? startInfo = "application/xml")
    {
        ArgumentNullException.ThrowIfNull(destination);
        using var package = new XmlMtomPackageWriter(destination, startInfo: startInfo, limits: limits, leaveOpen: true);
        XmlSerializerOptions effective = CreateWriteOptions(options, package);
        using (Stream rootStream = package.OpenRootXmlStream())
        {
            XmlSerializer.Serialize(rootStream, value, effective);
        }
        package.Complete();
        return package.ContentTypeHeader;
    }

    /// <summary>
    /// AOT-safe overload that serializes <paramref name="value"/> into a MIME <c>multipart/related</c>
    /// (<c>application/xop+xml</c>) stream using a source-generated <see cref="XmlSerializerContext"/>.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static string Serialize<T>(
        Stream destination,
        T value,
        XmlSerializerContext context,
        XmlXopLimits? limits = null,
        string? startInfo = "application/xml")
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(context);
        using var package = new XmlMtomPackageWriter(destination, startInfo: startInfo, limits: limits, leaveOpen: true);
        XmlSerializerOptions effective = CreateContextWriteOptions(context, package);
        var typeInfo = context.GetTypeInfo(typeof(T)) as Serialization.Metadata.XmlTypeInfo<T>
            ?? throw new InvalidOperationException($"Type '{typeof(T)}' is not registered in '{context.GetType()}'.");
        using (Stream rootStream = package.OpenRootXmlStream())
        {
            XmlSerializer.Serialize(rootStream, value, effective, typeInfo);
        }
        package.Complete();
        return package.ContentTypeHeader;
    }

    /// <summary>
    /// Asynchronously serializes <paramref name="value"/> into a MIME <c>multipart/related</c> (<c>application/xop+xml</c>) stream
    /// and returns the formatted <c>Content-Type</c> header value.
    /// </summary>
    [RequiresUnreferencedCode("Reflection-based XML serialization may reference members removed by trimming.")]
    [RequiresDynamicCode("Reflection-based XML serialization may require runtime code generation.")]
    public static async ValueTask<string> SerializeAsync<T>(
        Stream destination,
        T value,
        XmlSerializerOptions? options = null,
        XmlXopLimits? limits = null,
        string? startInfo = "application/xml",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        var package = new XmlMtomPackageWriter(destination, startInfo: startInfo, limits: limits, leaveOpen: true);
        await using (package.ConfigureAwait(false))
        {
            XmlSerializerOptions effective = CreateWriteOptions(options, package);
            Stream rootStream = await package.OpenRootXmlStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (rootStream.ConfigureAwait(false))
            {
                await XmlSerializer.SerializeAsync(rootStream, value, effective, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
            }
            await package.CompleteAsync(cancellationToken).ConfigureAwait(false);
            return package.ContentTypeHeader;
        }
    }

    /// <summary>
    /// AOT-safe asynchronous overload that serializes <paramref name="value"/> into a MIME <c>multipart/related</c>
    /// (<c>application/xop+xml</c>) stream using a source-generated <see cref="XmlSerializerContext"/>.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static async ValueTask<string> SerializeAsync<T>(
        Stream destination,
        T value,
        XmlSerializerContext context,
        XmlXopLimits? limits = null,
        string? startInfo = "application/xml",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(context);
        var package = new XmlMtomPackageWriter(destination, startInfo: startInfo, limits: limits, leaveOpen: true);
        await using (package.ConfigureAwait(false))
        {
            XmlSerializerOptions effective = CreateContextWriteOptions(context, package);
            var typeInfo = context.GetTypeInfo(typeof(T)) as Serialization.Metadata.XmlTypeInfo<T>
                ?? throw new InvalidOperationException($"Type '{typeof(T)}' is not registered in '{context.GetType()}'.");
            Stream rootStream = await package.OpenRootXmlStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (rootStream.ConfigureAwait(false))
            {
                await XmlSerializer.SerializeAsync(rootStream, value, effective, typeInfo, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
            }
            await package.CompleteAsync(cancellationToken).ConfigureAwait(false);
            return package.ContentTypeHeader;
        }
    }

    /// <summary>
    /// Deserializes a MIME <c>multipart/related</c> (<c>application/xop+xml</c>) stream synchronously.
    /// Dispose the returned <see cref="XmlMtomDeserializationResult{T}"/> after consuming any <see cref="Stream"/> members.
    /// </summary>
    [RequiresUnreferencedCode("Reflection-based XML deserialization may reference members removed by trimming.")]
    [RequiresDynamicCode("Reflection-based XML deserialization may require runtime code generation.")]
    public static XmlMtomDeserializationResult<T> Deserialize<T>(
        Stream source,
        string contentTypeHeader,
        XmlSerializerOptions? options = null,
        XmlXopLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        EnsureDtdProhibited(options);
        XmlMtomPackageReader package = XmlMtomPackageReader.Read(source, contentTypeHeader, limits);
        package.BeginDeserializationStreamTracking();
        try
        {
            XmlSerializerOptions effective = CreateReadOptions(options, package.Resolver);
            using Stream rootStream = package.CreateRootXmlStream();
            T? value = XmlSerializer.Deserialize<T>(rootStream, effective);
            package.CommitDeserializationStreamTracking();
            return new XmlMtomDeserializationResult<T>(value, package);
        }
        catch
        {
            package.AbortDeserializationStreamTracking();
            package.Dispose();
            throw;
        }
    }

    /// <summary>
    /// AOT-safe synchronous overload that deserializes a MIME <c>multipart/related</c> (<c>application/xop+xml</c>)
    /// stream using a source-generated <see cref="XmlSerializerContext"/>.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static XmlMtomDeserializationResult<T> Deserialize<T>(
        Stream source,
        string contentTypeHeader,
        XmlSerializerContext context,
        XmlXopLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(context);
        EnsureDtdProhibited(context.Options);
        var typeInfo = context.GetTypeInfo(typeof(T)) as Serialization.Metadata.XmlTypeInfo<T>
            ?? throw new InvalidOperationException($"Type '{typeof(T)}' is not registered in '{context.GetType()}'.");
        XmlMtomPackageReader package = XmlMtomPackageReader.Read(source, contentTypeHeader, limits);
        package.BeginDeserializationStreamTracking();
        try
        {
            XmlSerializerOptions effective = CreateContextReadOptions(context, package.Resolver);
            using Stream rootStream = package.CreateRootXmlStream();
            T? value = XmlSerializer.Deserialize(rootStream, effective, typeInfo);
            package.CommitDeserializationStreamTracking();
            return new XmlMtomDeserializationResult<T>(value, package);
        }
        catch
        {
            package.AbortDeserializationStreamTracking();
            package.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Asynchronously deserializes a MIME <c>multipart/related</c> (<c>application/xop+xml</c>) stream.
    /// Dispose the returned <see cref="XmlMtomDeserializationResult{T}"/> after consuming any <see cref="Stream"/> members.
    /// </summary>
    [RequiresUnreferencedCode("Reflection-based XML deserialization may reference members removed by trimming.")]
    [RequiresDynamicCode("Reflection-based XML deserialization may require runtime code generation.")]
    public static async ValueTask<XmlMtomDeserializationResult<T>> DeserializeAsync<T>(
        Stream source,
        string contentTypeHeader,
        XmlSerializerOptions? options = null,
        XmlXopLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        EnsureDtdProhibited(options);
        XmlMtomPackageReader package = await XmlMtomPackageReader.ReadAsync(source, contentTypeHeader, limits, cancellationToken).ConfigureAwait(false);
        package.BeginDeserializationStreamTracking();
        try
        {
            XmlSerializerOptions effective = CreateReadOptions(options, package.Resolver);
            Stream rootStream = package.CreateRootXmlStream();
            await using (rootStream.ConfigureAwait(false))
            {
                T? value = await XmlSerializer.DeserializeAsync<T>(rootStream, effective, cancellationToken).ConfigureAwait(false);
                package.CommitDeserializationStreamTracking();
                return new XmlMtomDeserializationResult<T>(value, package);
            }
        }
        catch
        {
            package.AbortDeserializationStreamTracking();
            await package.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// AOT-safe asynchronous overload that deserializes a MIME <c>multipart/related</c> (<c>application/xop+xml</c>)
    /// stream using a source-generated <see cref="XmlSerializerContext"/>.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "XmlSerializerContext binds a non-null TypeInfoResolver whose source-generated contracts and collection/enum roots are statically preserved.")]
    public static async ValueTask<XmlMtomDeserializationResult<T>> DeserializeAsync<T>(
        Stream source,
        string contentTypeHeader,
        XmlSerializerContext context,
        XmlXopLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(context);
        EnsureDtdProhibited(context.Options);
        var typeInfo = context.GetTypeInfo(typeof(T)) as Serialization.Metadata.XmlTypeInfo<T>
            ?? throw new InvalidOperationException($"Type '{typeof(T)}' is not registered in '{context.GetType()}'.");
        XmlMtomPackageReader package = await XmlMtomPackageReader.ReadAsync(source, contentTypeHeader, limits, cancellationToken).ConfigureAwait(false);
        package.BeginDeserializationStreamTracking();
        try
        {
            XmlSerializerOptions effective = CreateContextReadOptions(context, package.Resolver);
            Stream rootStream = package.CreateRootXmlStream();
            await using (rootStream.ConfigureAwait(false))
            {
                T? value = await XmlSerializer.DeserializeAsync(rootStream, effective, typeInfo, cancellationToken).ConfigureAwait(false);
                package.CommitDeserializationStreamTracking();
                return new XmlMtomDeserializationResult<T>(value, package);
            }
        }
        catch
        {
            package.AbortDeserializationStreamTracking();
            await package.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static void EnsureDtdProhibited(XmlSerializerOptions? options)
    {
        if (options is not null && (options.AllowDtd || options.ExternalDtdResolver is not null))
            ThrowHelper.ThrowNotSupportedException("DTD processing and external DTD resolvers are not supported for MTOM/XOP deserialization.");
    }

    private static XmlSerializerOptions CreateWriteOptions(XmlSerializerOptions? source, XmlXopResolver resolver)
    {
        var copy = source is null ? new XmlSerializerOptions() : new XmlSerializerOptions(source);
        copy.XopResolver = resolver;
        return copy;
    }

    private static XmlSerializerOptions CreateReadOptions(XmlSerializerOptions? source, XmlXopResolver resolver)
    {
        EnsureDtdProhibited(source);
        var copy = source is null ? new XmlSerializerOptions() : new XmlSerializerOptions(source);
        copy.XopResolver = resolver;
        return copy;
    }

    private static XmlSerializerOptions CreateContextWriteOptions(XmlSerializerContext context, XmlXopResolver resolver)
    {
        var copy = new XmlSerializerOptions(context.Options)
        {
            TypeInfoResolver = context,
            XopResolver = resolver
        };
        return copy;
    }

    private static XmlSerializerOptions CreateContextReadOptions(XmlSerializerContext context, XmlXopResolver resolver)
    {
        EnsureDtdProhibited(context.Options);
        var copy = new XmlSerializerOptions(context.Options)
        {
            TypeInfoResolver = context,
            XopResolver = resolver
        };
        return copy;
    }
}
