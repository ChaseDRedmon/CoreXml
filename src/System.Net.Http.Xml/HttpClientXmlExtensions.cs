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

    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<TValue?> GetFromXmlAsync<TValue>(
        this HttpClient client,
        string? requestUri,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(context);
        return GetFromXmlCoreAsync<TValue>(client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken), options: null, context, cancellationToken);
    }

    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<TValue?> GetFromXmlAsync<TValue>(
        this HttpClient client,
        Uri? requestUri,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(context);
        return GetFromXmlCoreAsync<TValue>(client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken), options: null, context, cancellationToken);
    }

    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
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
        return GetFromXmlCoreAsync(client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken), type, options: null, context, cancellationToken);
    }

    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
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
        return GetFromXmlCoreAsync(client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken), type, options: null, context, cancellationToken);
    }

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

    // --- POST ---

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

    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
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

    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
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

    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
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

    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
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

    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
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

    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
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

    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<TValue?> DeleteFromXmlAsync<TValue>(
        this HttpClient client,
        string? requestUri,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(context);
        return GetFromXmlCoreAsync<TValue>(SendDeleteAsync(client, requestUri, cancellationToken), options: null, context, cancellationToken);
    }

    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    public static Task<TValue?> DeleteFromXmlAsync<TValue>(
        this HttpClient client,
        Uri? requestUri,
        XmlSerializerContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(context);
        return GetFromXmlCoreAsync<TValue>(SendDeleteAsync(client, requestUri, cancellationToken), options: null, context, cancellationToken);
    }

    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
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
        return GetFromXmlCoreAsync(SendDeleteAsync(client, requestUri, cancellationToken), type, options: null, context, cancellationToken);
    }

    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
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
        return GetFromXmlCoreAsync(SendDeleteAsync(client, requestUri, cancellationToken), type, options: null, context, cancellationToken);
    }

    private static async Task<HttpResponseMessage> SendDeleteAsync(
        HttpClient client, string? requestUri, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, requestUri);
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<HttpResponseMessage> SendDeleteAsync(
        HttpClient client, Uri? requestUri, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, requestUri);
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
    }

    [RequiresUnreferencedCode(XmlHttpHelpers.UnreferencedCodeMessage)]
    [RequiresDynamicCode(XmlHttpHelpers.DynamicCodeMessage)]
    private static async Task<TValue?> GetFromXmlCoreAsync<TValue>(
        Task<HttpResponseMessage> taskResponse,
        XmlSerializerOptions? options,
        XmlSerializerContext? context,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await taskResponse.ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return context is not null
            ? await response.Content.ReadFromXmlAsync<TValue>(context, cancellationToken).ConfigureAwait(false)
            : await response.Content.ReadFromXmlAsync<TValue>(options, cancellationToken).ConfigureAwait(false);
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
        using HttpResponseMessage response = await taskResponse.ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return context is not null
            ? await response.Content.ReadFromXmlAsync(type, context, cancellationToken).ConfigureAwait(false)
            : await response.Content.ReadFromXmlAsync(type, options, cancellationToken).ConfigureAwait(false);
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
            ? await client.GetAsync(requestUriObj, HttpCompletionOption.ResponseHeadersRead, effectiveToken).ConfigureAwait(false)
            : await client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, effectiveToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await foreach (TValue? item in response.Content.ReadFromXmlAsAsyncEnumerable<TValue>(options, effectiveToken).ConfigureAwait(false))
        {
            yield return item;
        }
    }
}
