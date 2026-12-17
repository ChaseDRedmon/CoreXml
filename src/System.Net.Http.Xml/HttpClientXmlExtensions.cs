using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text.Xml;
using System.Text.Xml.Serialization;

namespace System.Net.Http.Xml;

/// <summary>
/// Extension methods for <see cref="HttpClient"/> to send and receive XML payloads using <see cref="XmlSerializer"/>.
/// </summary>
public static class HttpClientXmlExtensions
{
    // --- GET ---

    /// <summary>Sends a GET request to the specified URI and deserializes the XML response body into <typeparamref name="TValue"/>.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<TValue?> GetFromXmlAsync<TValue>(
        this HttpClient client,
        string? requestUri,
        XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        return GetFromXmlCoreAsync<TValue>(client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken), options, context: null, cancellationToken);
    }

    /// <summary>Sends a GET request to the specified URI and deserializes the XML response body into <typeparamref name="TValue"/>.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<TValue?> GetFromXmlAsync<TValue>(
        this HttpClient client,
        Uri? requestUri,
        XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        return GetFromXmlCoreAsync<TValue>(client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken), options, context: null, cancellationToken);
    }

    /// <summary>Sends a GET request to the specified URI and deserializes the XML response body into <paramref name="type"/>.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<object?> GetFromXmlAsync(
        this HttpClient client,
        string? requestUri,
        Type type,
        XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(type);
        return GetFromXmlCoreAsync(client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken), type, options, context: null, cancellationToken);
    }

    /// <summary>Sends a GET request to the specified URI and deserializes the XML response body into <paramref name="type"/>.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<object?> GetFromXmlAsync(
        this HttpClient client,
        Uri? requestUri,
        Type type,
        XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(type);
        return GetFromXmlCoreAsync(client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken), type, options, context: null, cancellationToken);
    }

    /// <summary>Sends a GET request to the specified URI and deserializes the XML response body into <typeparamref name="TValue"/> using a source-generated context.</summary>
    public static Task<TValue?> GetFromXmlAsync<TValue>(
        this HttpClient client,
        string? requestUri,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(context);
        return GetFromXmlContextCoreAsync<TValue>(client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken), context, cancellationToken);
    }

    /// <summary>Sends a GET request to the specified URI and deserializes the XML response body into <typeparamref name="TValue"/> using a source-generated context.</summary>
    public static Task<TValue?> GetFromXmlAsync<TValue>(
        this HttpClient client,
        Uri? requestUri,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(context);
        return GetFromXmlContextCoreAsync<TValue>(client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken), context, cancellationToken);
    }

    /// <summary>Sends a GET request to the specified URI and deserializes the XML response body into <paramref name="type"/> using a source-generated context.</summary>
    public static Task<object?> GetFromXmlAsync(
        this HttpClient client,
        string? requestUri,
        Type type,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(context);
        return GetFromXmlContextCoreAsync(client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken), type, context, cancellationToken);
    }

    /// <summary>Sends a GET request to the specified URI and deserializes the XML response body into <paramref name="type"/> using a source-generated context.</summary>
    public static Task<object?> GetFromXmlAsync(
        this HttpClient client,
        Uri? requestUri,
        Type type,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(context);
        return GetFromXmlContextCoreAsync(client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken), type, context, cancellationToken);
    }

    /// <summary>Sends a GET request to the specified URI and streams scalar XML items from the response body as an <see cref="IAsyncEnumerable{T}"/>.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static IAsyncEnumerable<TValue?> GetFromXmlAsAsyncEnumerable<TValue>(
        this HttpClient client,
        string? requestUri,
        XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        return GetFromXmlAsAsyncEnumerableCore<TValue>(client, requestUri, requestUriObj: null, useUriObject: false, options, cancellationToken);
    }

    /// <summary>Sends a GET request to the specified URI and streams scalar XML items from the response body as an <see cref="IAsyncEnumerable{T}"/>.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static IAsyncEnumerable<TValue?> GetFromXmlAsAsyncEnumerable<TValue>(
        this HttpClient client,
        Uri? requestUri,
        XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        return GetFromXmlAsAsyncEnumerableCore<TValue>(client, requestUri: null, requestUri, useUriObject: true, options, cancellationToken);
    }

    /// <summary>Sends a GET request to the specified URI and streams XML items from the response body as an <see cref="IAsyncEnumerable{T}"/> using a source-generated <see cref="XmlSerializerContext"/>.</summary>
    public static IAsyncEnumerable<TValue?> GetFromXmlAsAsyncEnumerable<TValue>(
        this HttpClient client,
        string? requestUri,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(context);
        return GetFromXmlAsAsyncEnumerableContextCore<TValue>(client, requestUri, requestUriObj: null, useUriObject: false, context, cancellationToken);
    }

    /// <summary>Sends a GET request to the specified URI and streams XML items from the response body as an <see cref="IAsyncEnumerable{T}"/> using a source-generated <see cref="XmlSerializerContext"/>.</summary>
    public static IAsyncEnumerable<TValue?> GetFromXmlAsAsyncEnumerable<TValue>(
        this HttpClient client,
        Uri? requestUri,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(context);
        return GetFromXmlAsAsyncEnumerableContextCore<TValue>(client, requestUri: null, requestUri, useUriObject: true, context, cancellationToken);
    }

    // --- POST ---

    /// <summary>Sends a POST request to the specified URI containing <paramref name="value"/> serialized as XML.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<HttpResponseMessage> PostAsXmlAsync<TValue>(
        this HttpClient client,
        string? requestUri,
        TValue value,
        XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        XmlContent content = XmlContent.Create(value, mediaType: null, options);
        return client.PostAsync(requestUri, content, cancellationToken);
    }

    /// <summary>Sends a POST request to the specified URI containing <paramref name="value"/> serialized as XML.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<HttpResponseMessage> PostAsXmlAsync<TValue>(
        this HttpClient client,
        Uri? requestUri,
        TValue value,
        XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        XmlContent content = XmlContent.Create(value, mediaType: null, options);
        return client.PostAsync(requestUri, content, cancellationToken);
    }

    /// <summary>Sends a POST request to the specified URI containing <paramref name="value"/> serialized as XML using a source-generated context.</summary>
    public static Task<HttpResponseMessage> PostAsXmlAsync<TValue>(
        this HttpClient client,
        string? requestUri,
        TValue value,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(context);
        XmlContent content = XmlContent.Create(value, context);
        return client.PostAsync(requestUri, content, cancellationToken);
    }

    /// <summary>Sends a POST request to the specified URI containing <paramref name="value"/> serialized as XML using a source-generated context.</summary>
    public static Task<HttpResponseMessage> PostAsXmlAsync<TValue>(
        this HttpClient client,
        Uri? requestUri,
        TValue value,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(context);
        XmlContent content = XmlContent.Create(value, context);
        return client.PostAsync(requestUri, content, cancellationToken);
    }

    // --- PUT ---

    /// <summary>Sends a PUT request to the specified URI containing <paramref name="value"/> serialized as XML.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<HttpResponseMessage> PutAsXmlAsync<TValue>(
        this HttpClient client,
        string? requestUri,
        TValue value,
        XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        XmlContent content = XmlContent.Create(value, mediaType: null, options);
        return client.PutAsync(requestUri, content, cancellationToken);
    }

    /// <summary>Sends a PUT request to the specified URI containing <paramref name="value"/> serialized as XML.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<HttpResponseMessage> PutAsXmlAsync<TValue>(
        this HttpClient client,
        Uri? requestUri,
        TValue value,
        XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        XmlContent content = XmlContent.Create(value, mediaType: null, options);
        return client.PutAsync(requestUri, content, cancellationToken);
    }

    /// <summary>Sends a PUT request to the specified URI containing <paramref name="value"/> serialized as XML using a source-generated context.</summary>
    public static Task<HttpResponseMessage> PutAsXmlAsync<TValue>(
        this HttpClient client,
        string? requestUri,
        TValue value,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(context);
        XmlContent content = XmlContent.Create(value, context);
        return client.PutAsync(requestUri, content, cancellationToken);
    }

    /// <summary>Sends a PUT request to the specified URI containing <paramref name="value"/> serialized as XML using a source-generated context.</summary>
    public static Task<HttpResponseMessage> PutAsXmlAsync<TValue>(
        this HttpClient client,
        Uri? requestUri,
        TValue value,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(context);
        XmlContent content = XmlContent.Create(value, context);
        return client.PutAsync(requestUri, content, cancellationToken);
    }

    // --- PATCH ---

    /// <summary>Sends a PATCH request to the specified URI containing <paramref name="value"/> serialized as XML.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<HttpResponseMessage> PatchAsXmlAsync<TValue>(
        this HttpClient client,
        string? requestUri,
        TValue value,
        XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        XmlContent content = XmlContent.Create(value, mediaType: null, options);
        return client.PatchAsync(requestUri, content, cancellationToken);
    }

    /// <summary>Sends a PATCH request to the specified URI containing <paramref name="value"/> serialized as XML.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<HttpResponseMessage> PatchAsXmlAsync<TValue>(
        this HttpClient client,
        Uri? requestUri,
        TValue value,
        XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        XmlContent content = XmlContent.Create(value, mediaType: null, options);
        return client.PatchAsync(requestUri, content, cancellationToken);
    }

    /// <summary>Sends a PATCH request to the specified URI containing <paramref name="value"/> serialized as XML using a source-generated context.</summary>
    public static Task<HttpResponseMessage> PatchAsXmlAsync<TValue>(
        this HttpClient client,
        string? requestUri,
        TValue value,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(context);
        XmlContent content = XmlContent.Create(value, context);
        return client.PatchAsync(requestUri, content, cancellationToken);
    }

    /// <summary>Sends a PATCH request to the specified URI containing <paramref name="value"/> serialized as XML using a source-generated context.</summary>
    public static Task<HttpResponseMessage> PatchAsXmlAsync<TValue>(
        this HttpClient client,
        Uri? requestUri,
        TValue value,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(context);
        XmlContent content = XmlContent.Create(value, context);
        return client.PatchAsync(requestUri, content, cancellationToken);
    }

    // --- DELETE ---

    /// <summary>Sends a DELETE request to the specified URI and deserializes the XML response body into <typeparamref name="TValue"/>.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<TValue?> DeleteFromXmlAsync<TValue>(
        this HttpClient client,
        string? requestUri,
        XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        return GetFromXmlCoreAsync<TValue>(SendDeleteAsync(client, requestUri, cancellationToken), options, context: null, cancellationToken);
    }

    /// <summary>Sends a DELETE request to the specified URI and deserializes the XML response body into <typeparamref name="TValue"/>.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<TValue?> DeleteFromXmlAsync<TValue>(
        this HttpClient client,
        Uri? requestUri,
        XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        return GetFromXmlCoreAsync<TValue>(SendDeleteAsync(client, requestUri, cancellationToken), options, context: null, cancellationToken);
    }

    /// <summary>Sends a DELETE request to the specified URI and deserializes the XML response body into <paramref name="type"/>.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<object?> DeleteFromXmlAsync(
        this HttpClient client,
        string? requestUri,
        Type type,
        XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(type);
        return GetFromXmlCoreAsync(SendDeleteAsync(client, requestUri, cancellationToken), type, options, context: null, cancellationToken);
    }

    /// <summary>Sends a DELETE request to the specified URI and deserializes the XML response body into <paramref name="type"/>.</summary>
    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<object?> DeleteFromXmlAsync(
        this HttpClient client,
        Uri? requestUri,
        Type type,
        XmlSerializerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(type);
        return GetFromXmlCoreAsync(SendDeleteAsync(client, requestUri, cancellationToken), type, options, context: null, cancellationToken);
    }

    /// <summary>Sends a DELETE request to the specified URI and deserializes the XML response body into <typeparamref name="TValue"/> using a source-generated context.</summary>
    public static Task<TValue?> DeleteFromXmlAsync<TValue>(
        this HttpClient client,
        string? requestUri,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(context);
        return GetFromXmlContextCoreAsync<TValue>(SendDeleteAsync(client, requestUri, cancellationToken), context, cancellationToken);
    }

    /// <summary>Sends a DELETE request to the specified URI and deserializes the XML response body into <typeparamref name="TValue"/> using a source-generated context.</summary>
    public static Task<TValue?> DeleteFromXmlAsync<TValue>(
        this HttpClient client,
        Uri? requestUri,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(context);
        return GetFromXmlContextCoreAsync<TValue>(SendDeleteAsync(client, requestUri, cancellationToken), context, cancellationToken);
    }

    /// <summary>Sends a DELETE request to the specified URI and deserializes the XML response body into <paramref name="type"/> using a source-generated context.</summary>
    public static Task<object?> DeleteFromXmlAsync(
        this HttpClient client,
        string? requestUri,
        Type type,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(context);
        return GetFromXmlContextCoreAsync(SendDeleteAsync(client, requestUri, cancellationToken), type, context, cancellationToken);
    }

    /// <summary>Sends a DELETE request to the specified URI and deserializes the XML response body into <paramref name="type"/> using a source-generated context.</summary>
    public static Task<object?> DeleteFromXmlAsync(
        this HttpClient client,
        Uri? requestUri,
        Type type,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(context);
        return GetFromXmlContextCoreAsync(SendDeleteAsync(client, requestUri, cancellationToken), type, context, cancellationToken);
    }

    private static async Task<HttpResponseMessage> SendDeleteAsync(
        HttpClient client, string? requestUri, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, requestUri);
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
    }

    private static async Task<HttpResponseMessage> SendDeleteAsync(
        HttpClient client, Uri? requestUri, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, requestUri);
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
    }

    private static async Task<TValue?> GetFromXmlContextCoreAsync<TValue>(
        Task<HttpResponseMessage> taskResponse,
        XmlSerializerContext context,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await taskResponse.ConfigureAwait(ConfigureAwaitOptions.None);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromXmlAsync<TValue>(context, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
    }

    private static async Task<object?> GetFromXmlContextCoreAsync(
        Task<HttpResponseMessage> taskResponse,
        Type type,
        XmlSerializerContext context,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await taskResponse.ConfigureAwait(ConfigureAwaitOptions.None);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromXmlAsync(type, context, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
    }

    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    private static async Task<TValue?> GetFromXmlCoreAsync<TValue>(
        Task<HttpResponseMessage> taskResponse,
        XmlSerializerOptions? options,
        XmlSerializerContext? context,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await taskResponse.ConfigureAwait(ConfigureAwaitOptions.None);
        response.EnsureSuccessStatusCode();
        return context is not null
            ? await response.Content.ReadFromXmlAsync<TValue>(context, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None)
            : await response.Content.ReadFromXmlAsync<TValue>(options, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
    }

    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    private static async Task<object?> GetFromXmlCoreAsync(
        Task<HttpResponseMessage> taskResponse,
        Type type,
        XmlSerializerOptions? options,
        XmlSerializerContext? context,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await taskResponse.ConfigureAwait(ConfigureAwaitOptions.None);
        response.EnsureSuccessStatusCode();
        return context is not null
            ? await response.Content.ReadFromXmlAsync(type, context, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None)
            : await response.Content.ReadFromXmlAsync(type, options, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.None);
    }

    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    private static async IAsyncEnumerable<TValue?> GetFromXmlAsAsyncEnumerableCore<TValue>(
        HttpClient client,
        string? requestUri,
        Uri? requestUriObj,
        bool useUriObject,
        XmlSerializerOptions? options,
        CancellationToken methodCancellationToken,
        [EnumeratorCancellation] CancellationToken enumeratorCancellationToken = default)
    {
        using CancellationTokenSource? linkedCts =
            methodCancellationToken.CanBeCanceled && enumeratorCancellationToken.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(methodCancellationToken, enumeratorCancellationToken)
                : null;
        CancellationToken effectiveToken = linkedCts?.Token
            ?? (enumeratorCancellationToken.CanBeCanceled ? enumeratorCancellationToken : methodCancellationToken);

        using HttpResponseMessage response = useUriObject
            ? await client.GetAsync(requestUriObj, HttpCompletionOption.ResponseHeadersRead, effectiveToken).ConfigureAwait(ConfigureAwaitOptions.None)
            : await client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, effectiveToken).ConfigureAwait(ConfigureAwaitOptions.None);
        response.EnsureSuccessStatusCode();

        await foreach (TValue? item in response.Content.ReadFromXmlAsAsyncEnumerable<TValue>(options, effectiveToken).ConfigureAwait(false))
        {
            yield return item;
        }
    }

    private static async IAsyncEnumerable<TValue?> GetFromXmlAsAsyncEnumerableContextCore<TValue>(
        HttpClient client,
        string? requestUri,
        Uri? requestUriObj,
        bool useUriObject,
        XmlSerializerContext context,
        CancellationToken methodCancellationToken,
        [EnumeratorCancellation] CancellationToken enumeratorCancellationToken = default)
    {
        using CancellationTokenSource? linkedCts =
            methodCancellationToken.CanBeCanceled && enumeratorCancellationToken.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(methodCancellationToken, enumeratorCancellationToken)
                : null;
        CancellationToken effectiveToken = linkedCts?.Token
            ?? (enumeratorCancellationToken.CanBeCanceled ? enumeratorCancellationToken : methodCancellationToken);

        using HttpResponseMessage response = useUriObject
            ? await client.GetAsync(requestUriObj, HttpCompletionOption.ResponseHeadersRead, effectiveToken).ConfigureAwait(ConfigureAwaitOptions.None)
            : await client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, effectiveToken).ConfigureAwait(ConfigureAwaitOptions.None);
        response.EnsureSuccessStatusCode();

        await foreach (TValue? item in response.Content.ReadFromXmlAsAsyncEnumerable<TValue>(context, effectiveToken).ConfigureAwait(false))
        {
            yield return item;
        }
    }
}
