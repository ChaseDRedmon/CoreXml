using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Formatters;

namespace CoreXml.AspNetCore;

// RFC 9457 Appendix B. This explicit wire contract avoids runtime discovery
// of the arbitrary object values in ProblemDetails.Extensions.
internal static class ProblemXml
{
    private const string Media = "application/problem+xml";
    private const string Namespace = "urn:ietf:rfc:7807";

    private static readonly XmlEncodedText s_elemProblem = XmlEncodedText.EncodeName("problem");
    private static readonly XmlEncodedText s_attrXmlns = XmlEncodedText.EncodeName("xmlns");
    private static readonly XmlEncodedText s_nsValue = XmlEncodedText.EncodeAttributeValue(Namespace);
    private static readonly XmlEncodedText s_elemType = XmlEncodedText.EncodeName("type");
    private static readonly XmlEncodedText s_elemTitle = XmlEncodedText.EncodeName("title");
    private static readonly XmlEncodedText s_elemStatus = XmlEncodedText.EncodeName("status");
    private static readonly XmlEncodedText s_elemDetail = XmlEncodedText.EncodeName("detail");
    private static readonly XmlEncodedText s_elemInstance = XmlEncodedText.EncodeName("instance");
    private static readonly XmlEncodedText s_elemErrors = XmlEncodedText.EncodeName("errors");
    private static readonly XmlEncodedText s_elemI = XmlEncodedText.EncodeName("i");
    private static readonly XmlEncodedText s_elemField = XmlEncodedText.EncodeName("field");
    private static readonly ReadOnlyMemory<byte> s_trueUtf8 = "true"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> s_falseUtf8 = "false"u8.ToArray();

    internal static bool CanWrite(OutputFormatterCanWriteContext context)
    {
        Type? type = context.Object?.GetType() ?? context.ObjectType;
        if (type != typeof(ProblemDetails) && type != typeof(ValidationProblemDetails) &&
            type != typeof(HttpValidationProblemDetails))
            return false;
        if (context.ObjectType is { } declared && !declared.IsAssignableFrom(type)) return false;
        if (!context.ContentType.HasValue) context.ContentType = Media;
        string? contentType = context.ContentType.Value;
        if (contentType is null) return false;
        int end = contentType.IndexOf(';', StringComparison.Ordinal);
        return contentType.AsSpan(0, end < 0 ? contentType.Length : end).Trim().Equals(Media, StringComparison.OrdinalIgnoreCase);
    }

    internal static async Task WriteAsync(Stream output, object value, XmlSerializerOptions options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var problem = (ProblemDetails)value;
        var settings = new XmlWriterOptions
        {
            NamespaceMode = true,
            // Bound recursive extension values even when the model permits deep documents.
            MaxDepth = Math.Min(options.MaxDepth, 64),
            XmlEdition = options.XmlEdition
        };
        using var writer = new Utf8XmlStreamWriter(output, settings);
        byte[]? scratch = null;
        try
        {
            await writer.StartElementAsync(s_elemProblem, token).ConfigureAwait(false);
            await writer.AttributeAsync(s_attrXmlns, s_nsValue, token).ConfigureAwait(false);
            if (problem.Type is not null) await FieldAsync(writer, s_elemType, problem.Type, token).ConfigureAwait(false);
            if (problem.Title is not null) await FieldAsync(writer, s_elemTitle, problem.Title, token).ConfigureAwait(false);
            if (problem.Status is int status)
            {
                if (status is < 100 or > 599) throw new InvalidOperationException("Invalid HTTP problem status.");
                scratch ??= ArrayPool<byte>.Shared.Rent(64);
                status.TryFormat(scratch, out int written, default, CultureInfo.InvariantCulture);
                await writer.StartElementAsync(s_elemStatus, token).ConfigureAwait(false);
                await writer.TextUtf8Async(scratch.AsMemory(0, written), token).ConfigureAwait(false);
                await writer.EndElementAsync(token).ConfigureAwait(false);
            }
            if (problem.Detail is not null) await FieldAsync(writer, s_elemDetail, problem.Detail, token).ConfigureAwait(false);
            if (problem.Instance is not null) await FieldAsync(writer, s_elemInstance, problem.Instance, token).ConfigureAwait(false);

            if (problem is HttpValidationProblemDetails validation)
            {
                await writer.StartElementAsync(s_elemErrors, token).ConfigureAwait(false);
                foreach (var pair in validation.Errors)
                {
                    // ModelState keys often contain brackets or are empty. Keep
                    // the field as text, with one array entry per validation error.
                    foreach (string message in pair.Value)
                    {
                        await writer.StartElementAsync(s_elemI, token).ConfigureAwait(false);
                        await FieldAsync(writer, s_elemField, pair.Key, token).ConfigureAwait(false);
                        await FieldAsync(writer, s_elemDetail, message, token).ConfigureAwait(false);
                        await writer.EndElementAsync(token).ConfigureAwait(false);
                    }
                }
                await writer.EndElementAsync(token).ConfigureAwait(false);
            }
            foreach (var pair in problem.Extensions)
            {
                if (pair.Key is "type" or "title" or "status" or "detail" or "instance" ||
                    (problem is HttpValidationProblemDetails && string.Equals(pair.Key, "errors", StringComparison.Ordinal)))
                    throw new NotSupportedException("A problem extension cannot shadow a defined member.");
                scratch ??= ArrayPool<byte>.Shared.Rent(64);
                await ExtensionAsync(writer, pair.Key, pair.Value, scratch, token).ConfigureAwait(false);
            }
            await writer.EndElementAsync(token).ConfigureAwait(false);
            await writer.CompleteAsync(token).ConfigureAwait(false);
        }
        finally
        {
            if (scratch is not null) ArrayPool<byte>.Shared.Return(scratch, clearArray: true);
        }
    }

    private static async ValueTask FieldAsync(Utf8XmlStreamWriter writer, XmlEncodedText name, string value, CancellationToken token)
    {
        await writer.StartElementAsync(name, token).ConfigureAwait(false);
        await TextAsync(writer, value, token).ConfigureAwait(false);
        await writer.EndElementAsync(token).ConfigureAwait(false);
    }

    private static async ValueTask TextAsync(Utf8XmlStreamWriter writer, string value, CancellationToken token)
    {
        // A single message can exceed the per-operation staging budget.
        int start = 0;
        while (start < value.Length)
        {
            int count = Math.Min(8192, value.Length - start);
            if (start + count < value.Length && char.IsHighSurrogate(value[start + count - 1])) count--;
            await writer.TextAsync(value, start, count, token).ConfigureAwait(false);
            start += count;
        }
    }

    private static ValueTask FormatUtf8Async<T>(Utf8XmlStreamWriter writer, T value, ReadOnlySpan<char> format, byte[] scratch, CancellationToken token)
        where T : IUtf8SpanFormattable
    {
        if (value.TryFormat(scratch, out int written, format, CultureInfo.InvariantCulture))
            return writer.TextUtf8Async(scratch.AsMemory(0, written), token);
        return TextAsync(writer, ((IFormattable)value).ToString(format.IsEmpty ? null : format.ToString(), CultureInfo.InvariantCulture), token);
    }

    private static async ValueTask ExtensionAsync(Utf8XmlStreamWriter writer, string name, object? value, byte[] scratch, CancellationToken token)
    {
        if (!XmlName.IsValidNCName(name))
            throw new NotSupportedException("Problem extension keys must be XML local names.");
        await writer.StartElementAsync(name, token).ConfigureAwait(false);
        switch (value)
        {
            case null:
                break;
            case string text:
                await TextAsync(writer, text, token).ConfigureAwait(false);
                break;
            case bool flag:
                await writer.TextUtf8Async(flag ? s_trueUtf8 : s_falseUtf8, token).ConfigureAwait(false);
                break;
            case byte b:
                await FormatUtf8Async(writer, b, default, scratch, token).ConfigureAwait(false);
                break;
            case sbyte sb:
                await FormatUtf8Async(writer, sb, default, scratch, token).ConfigureAwait(false);
                break;
            case short s:
                await FormatUtf8Async(writer, s, default, scratch, token).ConfigureAwait(false);
                break;
            case ushort us:
                await FormatUtf8Async(writer, us, default, scratch, token).ConfigureAwait(false);
                break;
            case int i:
                await FormatUtf8Async(writer, i, default, scratch, token).ConfigureAwait(false);
                break;
            case uint ui:
                await FormatUtf8Async(writer, ui, default, scratch, token).ConfigureAwait(false);
                break;
            case long l:
                await FormatUtf8Async(writer, l, default, scratch, token).ConfigureAwait(false);
                break;
            case ulong ul:
                await FormatUtf8Async(writer, ul, default, scratch, token).ConfigureAwait(false);
                break;
            case decimal dec:
                await FormatUtf8Async(writer, dec, default, scratch, token).ConfigureAwait(false);
                break;
            case Guid g:
                await FormatUtf8Async(writer, g, default, scratch, token).ConfigureAwait(false);
                break;
            case float f when float.IsFinite(f):
                await FormatUtf8Async(writer, f, "R", scratch, token).ConfigureAwait(false);
                break;
            case double d when double.IsFinite(d):
                await FormatUtf8Async(writer, d, "R", scratch, token).ConfigureAwait(false);
                break;
            case JsonElement { ValueKind: JsonValueKind.Object } obj:
                foreach (var property in obj.EnumerateObject())
                    await ExtensionAsync(writer, property.Name, property.Value, scratch, token).ConfigureAwait(false);
                break;
            case JsonElement { ValueKind: JsonValueKind.Array } array:
                foreach (var item in array.EnumerateArray())
                    await ExtensionAsync(writer, "i", item, scratch, token).ConfigureAwait(false);
                break;
            case JsonElement { ValueKind: JsonValueKind.Null }:
                break;
            case JsonElement { ValueKind: JsonValueKind.True }:
                await writer.TextUtf8Async(s_trueUtf8, token).ConfigureAwait(false);
                break;
            case JsonElement { ValueKind: JsonValueKind.False }:
                await writer.TextUtf8Async(s_falseUtf8, token).ConfigureAwait(false);
                break;
            case JsonElement element when element.ValueKind != JsonValueKind.Undefined:
                await TextAsync(writer, element.ValueKind == JsonValueKind.String ? element.GetString()! : element.GetRawText(), token).ConfigureAwait(false);
                break;
            case IEnumerable<KeyValuePair<string, object?>> pairs:
                foreach (var pair in pairs)
                    await ExtensionAsync(writer, pair.Key, pair.Value, scratch, token).ConfigureAwait(false);
                break;
            case System.Collections.IList list:
                foreach (var item in list)
                    await ExtensionAsync(writer, "i", item, scratch, token).ConfigureAwait(false);
                break;
            default:
                throw new NotSupportedException("Unsupported XML problem extension type.");
        }
        await writer.EndElementAsync(token).ConfigureAwait(false);
    }
}
