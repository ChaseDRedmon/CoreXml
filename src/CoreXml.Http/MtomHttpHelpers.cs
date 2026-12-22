using System.Net.Http.Headers;
using System.Text;
using CoreXml;
using CoreXml.Mtom;

namespace CoreXml.Http;

internal static class MtomHttpHelpers
{
    private const int MaxMultipartBoundaryLength = 256;

    internal readonly record struct ValidatedMtomHeader(
        string Boundary,
        string StartContentId,
        string StartInfo,
        MediaTypeHeaderValue ContentType);

    internal static ValidatedMtomHeader CreateValidatedHeader(
        string? startInfo,
        string? boundary,
        string? startContentId,
        XmlXopLimits? limits)
    {
        using var probe = new XmlMtomPackageWriter(
            Stream.Null,
            startInfo: startInfo,
            boundary: boundary,
            startContentId: startContentId,
            limits: limits,
            leaveOpen: true);

        MediaTypeHeaderValue header = MediaTypeHeaderValue.Parse(probe.ContentTypeHeader);
        return new ValidatedMtomHeader(probe.Boundary, probe.StartContentId, probe.StartInfo, header);
    }

    internal static bool IsMtomContentType(MediaTypeHeaderValue? contentType)
    {
        if (contentType is null ||
            !string.Equals(contentType.MediaType, XmlXopConstants.MultipartRelatedMediaType, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string? typeValue = null;
        foreach (NameValueHeaderValue param in contentType.Parameters)
        {
            if (string.Equals(param.Name, "type", StringComparison.OrdinalIgnoreCase))
            {
                if (typeValue is not null)
                    return false;

                if (!TryUnquoteParameterValue(param.Value, out string unquoted))
                    return false;

                typeValue = unquoted;
            }
        }

        return typeValue is not null &&
            string.Equals(typeValue, XmlXopConstants.XopMediaType, StringComparison.OrdinalIgnoreCase);
    }

    internal static string ValidateMtomContentTypeHeader(MediaTypeHeaderValue? contentType)
    {
        if (contentType is null)
            throw new XmlProcessingException("MTOM HTTP Content-Type header cannot be missing.");

        if (!string.Equals(contentType.MediaType, XmlXopConstants.MultipartRelatedMediaType, StringComparison.OrdinalIgnoreCase))
            throw new XmlProcessingException($"Expected 'multipart/related' MTOM Content-Type; found '{contentType.MediaType}'.");

        string? boundary = null;
        string? typeParam = null;

        foreach (NameValueHeaderValue param in contentType.Parameters)
        {
            if (string.Equals(param.Name, "boundary", StringComparison.OrdinalIgnoreCase))
            {
                if (boundary is not null)
                    throw new XmlProcessingException("MTOM Content-Type header contains duplicate 'boundary' parameter.");

                if (!TryUnquoteParameterValue(param.Value, out string unquoted))
                    throw new XmlProcessingException("MTOM Content-Type header has an invalid 'boundary' parameter.");

                boundary = unquoted;
            }
            else if (string.Equals(param.Name, "type", StringComparison.OrdinalIgnoreCase))
            {
                if (typeParam is not null)
                    throw new XmlProcessingException("MTOM Content-Type header contains duplicate 'type' parameter.");

                if (!TryUnquoteParameterValue(param.Value, out string unquoted))
                    throw new XmlProcessingException("MTOM Content-Type header has an invalid 'type' parameter.");

                typeParam = unquoted;
            }
        }

        if (typeParam is not null &&
            !string.Equals(typeParam, XmlXopConstants.XopMediaType, StringComparison.OrdinalIgnoreCase))
        {
            throw new XmlProcessingException($"MTOM Content-Type 'type' parameter must be '{XmlXopConstants.XopMediaType}'; found '{typeParam}'.");
        }

        if (!IsValidBoundary(boundary))
            throw new XmlProcessingException("MTOM Content-Type header requires a valid 'boundary' parameter.");

        return contentType.ToString();
    }

    internal static string ExtractMultipartBoundary(MediaTypeHeaderValue? contentType)
    {
        if (contentType is null)
            throw new XmlProcessingException("Multipart HTTP Content-Type header cannot be missing.");

        string? mediaType = contentType.MediaType;
        if (mediaType is null ||
            !mediaType.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase) ||
            mediaType.Length <= "multipart/".Length)
        {
            throw new XmlProcessingException($"Expected a 'multipart/*' Content-Type; found '{mediaType}'.");
        }

        string? boundary = null;
        foreach (NameValueHeaderValue param in contentType.Parameters)
        {
            if (string.Equals(param.Name, "boundary", StringComparison.OrdinalIgnoreCase))
            {
                if (boundary is not null)
                    throw new XmlProcessingException("Multipart Content-Type header contains duplicate 'boundary' parameter.");

                if (!TryUnquoteParameterValue(param.Value, out string unquoted))
                    throw new XmlProcessingException("Multipart Content-Type header has an invalid 'boundary' parameter.");

                boundary = unquoted;
            }
        }

        if (!IsValidBoundary(boundary))
            throw new XmlProcessingException("Multipart Content-Type header requires a valid 'boundary' parameter.");

        return boundary!;
    }

    internal static bool TryUnquoteParameterValue(string? raw, out string value)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = string.Empty;
            return false;
        }

        ReadOnlySpan<char> span = raw.AsSpan().Trim();
        if (span[0] == '"')
        {
            if (span.Length < 2)
            {
                value = string.Empty;
                return false;
            }

            var sb = new StringBuilder(span.Length - 2);
            int pos = 1;
            bool closed = false;
            while (pos < span.Length)
            {
                char c = span[pos++];
                if (c == '\\')
                {
                    if (pos >= span.Length)
                    {
                        value = string.Empty;
                        return false;
                    }
                    sb.Append(span[pos++]);
                }
                else if (c == '"')
                {
                    closed = true;
                    break;
                }
                else
                {
                    sb.Append(c);
                }
            }

            if (!closed || pos != span.Length)
            {
                value = string.Empty;
                return false;
            }

            value = sb.ToString();
            return true;
        }

        value = span.ToString();
        return true;
    }

    private static bool IsValidBoundary(string? boundary) =>
        !string.IsNullOrEmpty(boundary) &&
        boundary.Length <= MaxMultipartBoundaryLength &&
        !boundary.AsSpan().ContainsAnyExceptInRange('\x20', '\x7E');
}
