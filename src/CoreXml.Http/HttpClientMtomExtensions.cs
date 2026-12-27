using System.Diagnostics.CodeAnalysis;
using CoreXml.Mtom;
using CoreXml.Serialization;

namespace CoreXml.Http;

/// <summary>
/// Extension methods for <see cref="HttpClient"/> to send and receive streaming MTOM/XOP packages.
/// </summary>
/// <remarks>
/// For zero-spill sequential multipart iteration (for example large IHE ITI-39 or DICOMweb WADO-RS responses),
/// call <see cref="HttpClient.GetAsync(string?, HttpCompletionOption, CancellationToken)"/> with
/// <see cref="HttpCompletionOption.ResponseHeadersRead"/>, keep the <see cref="HttpResponseMessage"/> in a
/// <see langword="using"/> block, and pass <see cref="HttpResponseMessage.Content"/> to
/// <see cref="HttpContentMtomExtensions.ReadAsMultipartReaderAsync"/>.
/// </remarks>
public static class HttpClientMtomExtensions
{
    // --- GET ---

    /// <summary>Sends a GET request and deserializes the MTOM/XOP response body into <typeparamref name="TValue"/>.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<XmlMtomDeserializationResult<TValue>> GetFromMtomXmlAsync<TValue>(
        this HttpClient client,
        string? requestUri,
        XmlSerializerOptions? options = null,
        XmlXopLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        return GetFromMtomXmlCoreAsync<TValue>(
            client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken),
            options,
            limits,
            cancellationToken);
    }

    /// <summary>Sends a GET request and deserializes the MTOM/XOP response body into <typeparamref name="TValue"/>.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<XmlMtomDeserializationResult<TValue>> GetFromMtomXmlAsync<TValue>(
        this HttpClient client,
        Uri? requestUri,
        XmlSerializerOptions? options = null,
        XmlXopLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        return GetFromMtomXmlCoreAsync<TValue>(
            client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken),
            options,
            limits,
            cancellationToken);
    }

    /// <summary>Sends a GET request and deserializes the MTOM/XOP response body into <typeparamref name="TValue"/> using a source-generated context.</summary>
    public static Task<XmlMtomDeserializationResult<TValue>> GetFromMtomXmlAsync<TValue>(
        this HttpClient client,
        string? requestUri,
        XmlSerializerContext context,
        XmlXopLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(context);
        return GetFromMtomXmlContextCoreAsync<TValue>(
            client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken),
            context,
            limits,
            cancellationToken);
    }

    /// <summary>Sends a GET request and deserializes the MTOM/XOP response body into <typeparamref name="TValue"/> using a source-generated context.</summary>
    public static Task<XmlMtomDeserializationResult<TValue>> GetFromMtomXmlAsync<TValue>(
        this HttpClient client,
        Uri? requestUri,
        XmlSerializerContext context,
        XmlXopLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(context);
        return GetFromMtomXmlContextCoreAsync<TValue>(
            client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken),
            context,
            limits,
            cancellationToken);
    }

    /// <summary>Sends a GET request and reads the MTOM/XOP response body into an <see cref="XmlMtomPackageReader"/>.</summary>
    public static Task<XmlMtomPackageReader> GetMtomPackageAsync(
        this HttpClient client,
        string? requestUri,
        XmlXopLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        return GetMtomPackageCoreAsync(
            client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken),
            limits,
            cancellationToken);
    }

    /// <summary>Sends a GET request and reads the MTOM/XOP response body into an <see cref="XmlMtomPackageReader"/>.</summary>
    public static Task<XmlMtomPackageReader> GetMtomPackageAsync(
        this HttpClient client,
        Uri? requestUri,
        XmlXopLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        return GetMtomPackageCoreAsync(
            client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken),
            limits,
            cancellationToken);
    }

    // --- POST ---

    /// <summary>
    /// Sends a streaming POST request containing <paramref name="value"/> serialized as MTOM/XOP,
    /// returning once response headers arrive (<see cref="HttpCompletionOption.ResponseHeadersRead"/>).
    /// </summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<HttpResponseMessage> PostAsMtomXmlAsync<TValue>(
        this HttpClient client,
        string? requestUri,
        TValue value,
        XmlSerializerOptions? options = null,
        XmlXopLimits? limits = null,
        string? startInfo = "application/xml",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        MtomXmlContent content = MtomXmlContent.Create(value, options, limits, startInfo);
        return SendMtomAsync(client, HttpMethod.Post, requestUri, content, cancellationToken);
    }

    /// <summary>
    /// Sends a streaming POST request containing <paramref name="value"/> serialized as MTOM/XOP,
    /// returning once response headers arrive (<see cref="HttpCompletionOption.ResponseHeadersRead"/>).
    /// </summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<HttpResponseMessage> PostAsMtomXmlAsync<TValue>(
        this HttpClient client,
        Uri? requestUri,
        TValue value,
        XmlSerializerOptions? options = null,
        XmlXopLimits? limits = null,
        string? startInfo = "application/xml",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        MtomXmlContent content = MtomXmlContent.Create(value, options, limits, startInfo);
        return SendMtomAsync(client, HttpMethod.Post, requestUri, content, cancellationToken);
    }

    /// <summary>
    /// Sends a streaming AOT-safe POST request containing <paramref name="value"/> serialized as MTOM/XOP
    /// using a source-generated context, returning once response headers arrive (<see cref="HttpCompletionOption.ResponseHeadersRead"/>).
    /// </summary>
    public static Task<HttpResponseMessage> PostAsMtomXmlAsync<TValue>(
        this HttpClient client,
        string? requestUri,
        TValue value,
        XmlSerializerContext context,
        XmlXopLimits? limits = null,
        string? startInfo = "application/xml",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(context);
        MtomXmlContent content = MtomXmlContent.Create(value, context, limits, startInfo);
        return SendMtomAsync(client, HttpMethod.Post, requestUri, content, cancellationToken);
    }

    /// <summary>
    /// Sends a streaming AOT-safe POST request containing <paramref name="value"/> serialized as MTOM/XOP
    /// using a source-generated context, returning once response headers arrive (<see cref="HttpCompletionOption.ResponseHeadersRead"/>).
    /// </summary>
    public static Task<HttpResponseMessage> PostAsMtomXmlAsync<TValue>(
        this HttpClient client,
        Uri? requestUri,
        TValue value,
        XmlSerializerContext context,
        XmlXopLimits? limits = null,
        string? startInfo = "application/xml",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(context);
        MtomXmlContent content = MtomXmlContent.Create(value, context, limits, startInfo);
        return SendMtomAsync(client, HttpMethod.Post, requestUri, content, cancellationToken);
    }

    // --- PUT ---

    /// <summary>
    /// Sends a streaming PUT request containing <paramref name="value"/> serialized as MTOM/XOP,
    /// returning once response headers arrive (<see cref="HttpCompletionOption.ResponseHeadersRead"/>).
    /// </summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<HttpResponseMessage> PutAsMtomXmlAsync<TValue>(
        this HttpClient client,
        string? requestUri,
        TValue value,
        XmlSerializerOptions? options = null,
        XmlXopLimits? limits = null,
        string? startInfo = "application/xml",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        MtomXmlContent content = MtomXmlContent.Create(value, options, limits, startInfo);
        return SendMtomAsync(client, HttpMethod.Put, requestUri, content, cancellationToken);
    }

    /// <summary>
    /// Sends a streaming PUT request containing <paramref name="value"/> serialized as MTOM/XOP,
    /// returning once response headers arrive (<see cref="HttpCompletionOption.ResponseHeadersRead"/>).
    /// </summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<HttpResponseMessage> PutAsMtomXmlAsync<TValue>(
        this HttpClient client,
        Uri? requestUri,
        TValue value,
        XmlSerializerOptions? options = null,
        XmlXopLimits? limits = null,
        string? startInfo = "application/xml",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        MtomXmlContent content = MtomXmlContent.Create(value, options, limits, startInfo);
        return SendMtomAsync(client, HttpMethod.Put, requestUri, content, cancellationToken);
    }

    /// <summary>
    /// Sends a streaming AOT-safe PUT request containing <paramref name="value"/> serialized as MTOM/XOP
    /// using a source-generated context, returning once response headers arrive (<see cref="HttpCompletionOption.ResponseHeadersRead"/>).
    /// </summary>
    public static Task<HttpResponseMessage> PutAsMtomXmlAsync<TValue>(
        this HttpClient client,
        string? requestUri,
        TValue value,
        XmlSerializerContext context,
        XmlXopLimits? limits = null,
        string? startInfo = "application/xml",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(context);
        MtomXmlContent content = MtomXmlContent.Create(value, context, limits, startInfo);
        return SendMtomAsync(client, HttpMethod.Put, requestUri, content, cancellationToken);
    }

    /// <summary>
    /// Sends a streaming AOT-safe PUT request containing <paramref name="value"/> serialized as MTOM/XOP
    /// using a source-generated context, returning once response headers arrive (<see cref="HttpCompletionOption.ResponseHeadersRead"/>).
    /// </summary>
    public static Task<HttpResponseMessage> PutAsMtomXmlAsync<TValue>(
        this HttpClient client,
        Uri? requestUri,
        TValue value,
        XmlSerializerContext context,
        XmlXopLimits? limits = null,
        string? startInfo = "application/xml",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(context);
        MtomXmlContent content = MtomXmlContent.Create(value, context, limits, startInfo);
        return SendMtomAsync(client, HttpMethod.Put, requestUri, content, cancellationToken);
    }

    private static async Task<HttpResponseMessage> SendMtomAsync(
        HttpClient client,
        HttpMethod method,
        string? requestUri,
        MtomXmlContent content,
        CancellationToken cancellationToken)
    {
        using MtomXmlContent ownedContent = content;
        using var request = new HttpRequestMessage(method, requestUri) { Content = ownedContent };
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(ConfigureAwaitOptions.None);
    }

    private static async Task<HttpResponseMessage> SendMtomAsync(
        HttpClient client,
        HttpMethod method,
        Uri? requestUri,
        MtomXmlContent content,
        CancellationToken cancellationToken)
    {
        using MtomXmlContent ownedContent = content;
        using var request = new HttpRequestMessage(method, requestUri) { Content = ownedContent };
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(ConfigureAwaitOptions.None);
    }

    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    private static async Task<XmlMtomDeserializationResult<TValue>> GetFromMtomXmlCoreAsync<TValue>(
        Task<HttpResponseMessage> taskResponse,
        XmlSerializerOptions? options,
        XmlXopLimits? limits,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await taskResponse.ConfigureAwait(ConfigureAwaitOptions.None);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromMtomXmlAsync<TValue>(options, limits, cancellationToken)
            .ConfigureAwait(ConfigureAwaitOptions.None);
    }

    private static async Task<XmlMtomDeserializationResult<TValue>> GetFromMtomXmlContextCoreAsync<TValue>(
        Task<HttpResponseMessage> taskResponse,
        XmlSerializerContext context,
        XmlXopLimits? limits,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await taskResponse.ConfigureAwait(ConfigureAwaitOptions.None);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromMtomXmlAsync<TValue>(context, limits, cancellationToken)
            .ConfigureAwait(ConfigureAwaitOptions.None);
    }

    private static async Task<XmlMtomPackageReader> GetMtomPackageCoreAsync(
        Task<HttpResponseMessage> taskResponse,
        XmlXopLimits? limits,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await taskResponse.ConfigureAwait(ConfigureAwaitOptions.None);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadMtomPackageAsync(limits, cancellationToken)
            .ConfigureAwait(ConfigureAwaitOptions.None);
    }
}
