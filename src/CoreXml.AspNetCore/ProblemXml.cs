using System.Globalization;
using System.Security.Cryptography;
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
    private const int MaxStagedProblemBytes = 16 * 1024 * 1024;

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
    private static readonly byte[] s_trueUtf8 = "true"u8.ToArray();
    private static readonly byte[] s_falseUtf8 = "false"u8.ToArray();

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
        int maxDocumentBytes = (int)Math.Min(
            options.MaxCharactersInDocument > 0 ? options.MaxCharactersInDocument : MaxStagedProblemBytes,
            MaxStagedProblemBytes);
        int maxBufferBytes = (int)Math.Min(maxDocumentBytes + 4096L, int.MaxValue);
        using var staged = new XmlPooledBufferWriter(
            initialCapacity: Math.Min(1024, maxBufferBytes),
            zeroBuffersOnDispose: true,
            maxBytes: maxBufferBytes);
        WriteToBuffer(staged, problem, options, maxDocumentBytes, token);
        await staged.WriteToAsync(output, token).ConfigureAwait(false);
    }

    private static void WriteToBuffer(
        XmlPooledBufferWriter staged,
        ProblemDetails problem,
        XmlSerializerOptions options,
        int maxDocumentBytes,
        CancellationToken token)
    {
        var settings = new XmlWriterOptions
        {
            NamespaceMode = true,
            // Bound recursive extension values even when the model permits deep documents.
            MaxDepth = Math.Min(options.MaxDepth, 64),
            MaxDocumentBytes = maxDocumentBytes,
            XmlEdition = options.XmlEdition
        };
        using var writer = new Utf8XmlWriter(staged, settings);
        CoreXml.Internal.StackBuffer64<byte> scratchStorage = default;
        Span<byte> scratch = scratchStorage.AsSpan(64);
        try
        {
            writer.StartElement(s_elemProblem);
            writer.Attribute(s_attrXmlns, s_nsValue);
            if (problem.Type is not null) WriteField(writer, s_elemType, problem.Type);
            if (problem.Title is not null) WriteField(writer, s_elemTitle, problem.Title);
            if (problem.Status is int status)
            {
                if (status is < 100 or > 599) throw new InvalidOperationException("Invalid HTTP problem status.");
                status.TryFormat(scratch, out int written, default, CultureInfo.InvariantCulture);
                writer.StartElement(s_elemStatus);
                writer.TextUtf8(scratch[..written]);
                writer.EndElement();
            }
            if (problem.Detail is not null) WriteField(writer, s_elemDetail, problem.Detail);
            if (problem.Instance is not null) WriteField(writer, s_elemInstance, problem.Instance);

            if (problem is HttpValidationProblemDetails validation)
            {
                writer.StartElement(s_elemErrors);
                foreach (var pair in validation.Errors)
                {
                    token.ThrowIfCancellationRequested();
                    if (pair.Value is null)
                        throw new InvalidOperationException("Validation problem error entries cannot be null.");
                    // ModelState keys often contain brackets or are empty. Keep
                    // the field as text, with one array entry per validation error.
                    foreach (string message in pair.Value)
                    {
                        if (message is null)
                            throw new InvalidOperationException("Validation problem error messages cannot be null.");
                        writer.StartElement(s_elemI);
                        WriteField(writer, s_elemField, pair.Key);
                        WriteField(writer, s_elemDetail, message);
                        writer.EndElement();
                    }
                }
                writer.EndElement();
            }
            foreach (var pair in problem.Extensions)
            {
                token.ThrowIfCancellationRequested();
                if (pair.Key is "type" or "title" or "status" or "detail" or "instance" ||
                    (problem is HttpValidationProblemDetails && string.Equals(pair.Key, "errors", StringComparison.Ordinal)))
                    throw new NotSupportedException("A problem extension cannot shadow a defined member.");
                WriteExtension(writer, pair.Key, pair.Value, scratch, token);
            }
            writer.EndElement();
            writer.Complete();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(scratch);
        }
    }

    private static void WriteField(Utf8XmlWriter writer, XmlEncodedText name, string value)
    {
        writer.StartElement(name);
        WriteText(writer, value);
        writer.EndElement();
    }

    private static void WriteText(Utf8XmlWriter writer, string value)
    {
        if (value.Length > 0)
            writer.Text(value);
    }

    private static void WriteFormattedUtf8<T>(Utf8XmlWriter writer, T value, ReadOnlySpan<char> format, Span<byte> scratch)
        where T : IUtf8SpanFormattable
    {
        if (value.TryFormat(scratch, out int written, format, CultureInfo.InvariantCulture))
            writer.TextUtf8(scratch[..written]);
        else
            WriteText(writer, ((IFormattable)value).ToString(format.IsEmpty ? null : format.ToString(), CultureInfo.InvariantCulture));
    }

    private static void WriteExtension(Utf8XmlWriter writer, string name, object? value, Span<byte> scratch, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!XmlName.IsValidNCName(name))
            throw new NotSupportedException("Problem extension keys must be XML local names.");
        writer.StartElement(name);
        switch (value)
        {
            case null:
                break;
            case string text:
                WriteText(writer, text);
                break;
            case bool flag:
                writer.TextUtf8(flag ? s_trueUtf8 : s_falseUtf8);
                break;
            case byte b:
                WriteFormattedUtf8(writer, b, default, scratch);
                break;
            case sbyte sb:
                WriteFormattedUtf8(writer, sb, default, scratch);
                break;
            case short s:
                WriteFormattedUtf8(writer, s, default, scratch);
                break;
            case ushort us:
                WriteFormattedUtf8(writer, us, default, scratch);
                break;
            case int i:
                WriteFormattedUtf8(writer, i, default, scratch);
                break;
            case uint ui:
                WriteFormattedUtf8(writer, ui, default, scratch);
                break;
            case long l:
                WriteFormattedUtf8(writer, l, default, scratch);
                break;
            case ulong ul:
                WriteFormattedUtf8(writer, ul, default, scratch);
                break;
            case decimal dec:
                WriteFormattedUtf8(writer, dec, default, scratch);
                break;
            case Guid g:
                WriteFormattedUtf8(writer, g, default, scratch);
                break;
            case float f when float.IsFinite(f):
                WriteFormattedUtf8(writer, f, "R", scratch);
                break;
            case double d when double.IsFinite(d):
                WriteFormattedUtf8(writer, d, "R", scratch);
                break;
            case JsonElement { ValueKind: JsonValueKind.Object } obj:
                foreach (var property in obj.EnumerateObject())
                    WriteExtension(writer, property.Name, property.Value, scratch, token);
                break;
            case JsonElement { ValueKind: JsonValueKind.Array } array:
                foreach (var item in array.EnumerateArray())
                    WriteExtension(writer, "i", item, scratch, token);
                break;
            case JsonElement { ValueKind: JsonValueKind.Null }:
                break;
            case JsonElement { ValueKind: JsonValueKind.True }:
                writer.TextUtf8(s_trueUtf8);
                break;
            case JsonElement { ValueKind: JsonValueKind.False }:
                writer.TextUtf8(s_falseUtf8);
                break;
            case JsonElement element when element.ValueKind != JsonValueKind.Undefined:
                WriteText(writer, element.ValueKind == JsonValueKind.String ? element.GetString()! : element.GetRawText());
                break;
            case IEnumerable<KeyValuePair<string, object?>> pairs:
                foreach (var pair in pairs)
                    WriteExtension(writer, pair.Key, pair.Value, scratch, token);
                break;
            case System.Collections.IList list:
                foreach (var item in list)
                    WriteExtension(writer, "i", item, scratch, token);
                break;
            default:
                throw new NotSupportedException("Unsupported XML problem extension type.");
        }
        writer.EndElement();
    }
}
