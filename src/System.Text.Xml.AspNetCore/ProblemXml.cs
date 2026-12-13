using System.Globalization;
using System.Text.Json;
using System.Text.Xml.Internal;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Formatters;

namespace System.Text.Xml.AspNetCore;

// RFC 9457 Appendix B. This explicit wire contract avoids runtime discovery
// of the arbitrary object values in ProblemDetails.Extensions.
internal static class ProblemXml
{
    private const string Media = "application/problem+xml";
    private const string Namespace = "urn:ietf:rfc:7807";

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
        await writer.StartElementAsync("problem", token).ConfigureAwait(false);
        await writer.AttributeAsync("xmlns", Namespace, token).ConfigureAwait(false);
        if (problem.Type is not null) await FieldAsync(writer, "type", problem.Type, token).ConfigureAwait(false);
        if (problem.Title is not null) await FieldAsync(writer, "title", problem.Title, token).ConfigureAwait(false);
        if (problem.Status is int status)
        {
            if (status is < 100 or > 599) throw new InvalidOperationException("Invalid HTTP problem status.");
            await FieldAsync(writer, "status", status.ToString(CultureInfo.InvariantCulture), token).ConfigureAwait(false);
        }
        if (problem.Detail is not null) await FieldAsync(writer, "detail", problem.Detail, token).ConfigureAwait(false);
        if (problem.Instance is not null) await FieldAsync(writer, "instance", problem.Instance, token).ConfigureAwait(false);

        if (problem is HttpValidationProblemDetails validation)
        {
            await writer.StartElementAsync("errors", token).ConfigureAwait(false);
            foreach (var pair in validation.Errors)
            {
                // ModelState keys often contain brackets or are empty. Keep
                // the field as text, with one array entry per validation error.
                foreach (string message in pair.Value)
                {
                    await writer.StartElementAsync("i", token).ConfigureAwait(false);
                    await FieldAsync(writer, "field", pair.Key, token).ConfigureAwait(false);
                    await FieldAsync(writer, "detail", message, token).ConfigureAwait(false);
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
            await ExtensionAsync(writer, pair.Key, pair.Value, token).ConfigureAwait(false);
        }
        await writer.EndElementAsync(token).ConfigureAwait(false);
        await writer.CompleteAsync(token).ConfigureAwait(false);
    }

    private static async ValueTask FieldAsync(Utf8XmlStreamWriter writer, string name, string value, CancellationToken token)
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

    private static async ValueTask ExtensionAsync(Utf8XmlStreamWriter writer, string name, object? value, CancellationToken token)
    {
        if (!XmlNameCharacters.IsNCName(name))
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
                await TextAsync(writer, flag ? "true" : "false", token).ConfigureAwait(false);
                break;
            case byte or sbyte or short or ushort or int or uint or long or ulong or decimal or Guid:
                await TextAsync(writer, ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture), token).ConfigureAwait(false);
                break;
            case float f when float.IsFinite(f):
                await TextAsync(writer, f.ToString("R", CultureInfo.InvariantCulture), token).ConfigureAwait(false);
                break;
            case double d when double.IsFinite(d):
                await TextAsync(writer, d.ToString("R", CultureInfo.InvariantCulture), token).ConfigureAwait(false);
                break;
            case JsonElement { ValueKind: JsonValueKind.Object } obj:
                foreach (var property in obj.EnumerateObject())
                    await ExtensionAsync(writer, property.Name, property.Value, token).ConfigureAwait(false);
                break;
            case JsonElement { ValueKind: JsonValueKind.Array } array:
                foreach (var item in array.EnumerateArray())
                    await ExtensionAsync(writer, "i", item, token).ConfigureAwait(false);
                break;
            case JsonElement { ValueKind: JsonValueKind.Null }:
                break;
            case JsonElement element when element.ValueKind != JsonValueKind.Undefined:
                await TextAsync(writer, element.ValueKind == JsonValueKind.String ? element.GetString()! : element.GetRawText(), token).ConfigureAwait(false);
                break;
            case IEnumerable<KeyValuePair<string, object?>> pairs:
                foreach (var pair in pairs)
                    await ExtensionAsync(writer, pair.Key, pair.Value, token).ConfigureAwait(false);
                break;
            case System.Collections.IList list:
                foreach (var item in list)
                    await ExtensionAsync(writer, "i", item, token).ConfigureAwait(false);
                break;
            default:
                throw new NotSupportedException("Unsupported XML problem extension type.");
        }
        await writer.EndElementAsync(token).ConfigureAwait(false);
    }
}
