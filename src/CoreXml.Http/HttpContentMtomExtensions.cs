using System.Diagnostics.CodeAnalysis;
using CoreXml.Mtom;
using CoreXml.Serialization;

namespace CoreXml.Http;

/// <summary>
/// Extension methods to inspect and stream MTOM/XOP and MIME multipart payloads from <see cref="HttpContent"/>.
/// </summary>
public static class HttpContentMtomExtensions
{
    /// <summary>
    /// Determines whether <paramref name="content"/> declares an MTOM/XOP
    /// <c>multipart/related; type="application/xop+xml"</c> content type.
    /// </summary>
    public static bool IsMtomContent(this HttpContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return MtomHttpHelpers.IsMtomContentType(content.Headers.ContentType);
    }

    /// <summary>
    /// Reads and deserializes an MTOM/XOP <c>multipart/related</c> HTTP payload into <typeparamref name="T"/>.
    /// Dispose the returned <see cref="XmlMtomDeserializationResult{T}"/> after consuming any <see cref="Stream"/> members.
    /// </summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<XmlMtomDeserializationResult<T>> ReadFromMtomXmlAsync<T>(
        this HttpContent content,
        XmlSerializerOptions? options = null,
        XmlXopLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        return ReadFromMtomXmlCoreAsync<T>(content, options, limits, cancellationToken);
    }

    /// <summary>
    /// Reads and deserializes an MTOM/XOP <c>multipart/related</c> HTTP payload into <typeparamref name="T"/>
    /// using a source-generated <see cref="XmlSerializerContext"/>.
    /// Dispose the returned <see cref="XmlMtomDeserializationResult{T}"/> after consuming any <see cref="Stream"/> members.
    /// </summary>
    public static Task<XmlMtomDeserializationResult<T>> ReadFromMtomXmlAsync<T>(
        this HttpContent content,
        XmlSerializerContext context,
        XmlXopLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(context);
        return ReadFromMtomXmlContextCoreAsync<T>(content, context, limits, cancellationToken);
    }

    /// <summary>
    /// Reads an MTOM/XOP <c>multipart/related</c> HTTP payload into an <see cref="XmlMtomPackageReader"/>,
    /// spilling large attachments to temporary <see cref="FileOptions.DeleteOnClose"/> files per <paramref name="limits"/>.
    /// Dispose the returned reader after consuming attachment streams.
    /// </summary>
    public static Task<XmlMtomPackageReader> ReadMtomPackageAsync(
        this HttpContent content,
        XmlXopLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        return ReadMtomPackageCoreAsync(content, limits, cancellationToken);
    }

    /// <summary>
    /// Opens a zero-spill streaming <see cref="XmlMultipartReader"/> over a MIME <c>multipart/*</c> HTTP response
    /// (such as IHE ITI-39 MTOM or DICOMweb WADO-RS <c>multipart/related; type="application/dicom"</c>).
    /// </summary>
    /// <remarks>
    /// The returned <see cref="XmlMultipartReader"/> owns the underlying HTTP content stream (<c>leaveOpen: false</c>)
    /// and must be disposed by the caller. Keep the owning <see cref="HttpResponseMessage"/> alive until multipart
    /// iteration completes and the reader is disposed.
    /// </remarks>
    public static Task<XmlMultipartReader> ReadAsMultipartReaderAsync(
        this HttpContent content,
        XmlMultipartReaderOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        return ReadAsMultipartReaderCoreAsync(content, options, cancellationToken);
    }

    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    private static async Task<XmlMtomDeserializationResult<T>> ReadFromMtomXmlCoreAsync<T>(
        HttpContent content,
        XmlSerializerOptions? options,
        XmlXopLimits? limits,
        CancellationToken cancellationToken)
    {
        string contentTypeHeader = MtomHttpHelpers.ValidateMtomContentTypeHeader(content.Headers.ContentType);
        cancellationToken.ThrowIfCancellationRequested();

        Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
        await using (stream.ConfigureAwait(false))
        {
            return await XmlMtomSerializer.DeserializeAsync<T>(stream, contentTypeHeader, options, limits, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static async Task<XmlMtomDeserializationResult<T>> ReadFromMtomXmlContextCoreAsync<T>(
        HttpContent content,
        XmlSerializerContext context,
        XmlXopLimits? limits,
        CancellationToken cancellationToken)
    {
        string contentTypeHeader = MtomHttpHelpers.ValidateMtomContentTypeHeader(content.Headers.ContentType);
        cancellationToken.ThrowIfCancellationRequested();

        Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
        await using (stream.ConfigureAwait(false))
        {
            return await XmlMtomSerializer.DeserializeAsync<T>(stream, contentTypeHeader, context, limits, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static async Task<XmlMtomPackageReader> ReadMtomPackageCoreAsync(
        HttpContent content,
        XmlXopLimits? limits,
        CancellationToken cancellationToken)
    {
        string contentTypeHeader = MtomHttpHelpers.ValidateMtomContentTypeHeader(content.Headers.ContentType);
        cancellationToken.ThrowIfCancellationRequested();

        Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
        await using (stream.ConfigureAwait(false))
        {
            return await XmlMtomPackageReader.ReadAsync(stream, contentTypeHeader, limits, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static async Task<XmlMultipartReader> ReadAsMultipartReaderCoreAsync(
        HttpContent content,
        XmlMultipartReaderOptions? options,
        CancellationToken cancellationToken)
    {
        string boundary = MtomHttpHelpers.ExtractMultipartBoundary(content.Headers.ContentType);
        cancellationToken.ThrowIfCancellationRequested();

        Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
        try
        {
            return new XmlMultipartReader(stream, boundary, options, leaveOpen: false);
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
