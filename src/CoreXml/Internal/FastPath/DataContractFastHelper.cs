using System.ComponentModel;
using System.Globalization;

namespace CoreXml.Internal;

/// <summary>
/// Shared zero-reflection fast-path helpers for WCF DataContract composite wire formats
/// (such as <see cref="DateTimeOffset"/> serialized as <c>&lt;DateTime&gt;</c> + <c>&lt;OffsetMinutes&gt;</c>
/// in <c>http://schemas.datacontract.org/2004/07/System</c>), used by both source-generated contexts
/// and reflection fast paths.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class DataContractFastHelper
{
    internal const string SystemDataContractNamespace = "http://schemas.datacontract.org/2004/07/System";

    /// <summary>
    /// Writes the inner <c>&lt;DateTime&gt;</c> (UTC ISO-8601 <c>Z</c>) and <c>&lt;OffsetMinutes&gt;</c>
    /// child elements of a DataContract <see cref="DateTimeOffset"/> value directly to <paramref name="sb"/>,
    /// matching <see cref="Serialization.DataContractDateTimeOffsetConverter"/> byte-for-byte.
    /// </summary>
    public static void WriteDataContractDateTimeOffset(
        ref FastUtf8Buffer sb,
        DateTimeOffset value,
        string parentNs,
        bool indented,
        XmlSerializerOptions? options,
        int depth)
    {
        ArgumentNullException.ThrowIfNull(parentNs);
        _ = indented;
        if (options is not null && (depth < 0 || depth >= options.MaxDepth - 1))
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));
        bool omitNs = string.Equals(parentNs, SystemDataContractNamespace, StringComparison.Ordinal);

        sb.Write(omitNs
            ? "<DateTime>"u8
            : "<DateTime xmlns=\"http://schemas.datacontract.org/2004/07/System\">"u8);
        sb.WriteFormat(value.UtcDateTime);
        sb.Write("</DateTime>"u8);

        sb.Write(omitNs
            ? "<OffsetMinutes>"u8
            : "<OffsetMinutes xmlns=\"http://schemas.datacontract.org/2004/07/System\">"u8);
        sb.WriteFormat((int)value.Offset.TotalMinutes);
        sb.Write("</OffsetMinutes>"u8);
    }

    /// <summary>
    /// Reads the inner <c>&lt;DateTime&gt;</c> and <c>&lt;OffsetMinutes&gt;</c> child elements of a
    /// DataContract <see cref="DateTimeOffset"/> element (cursor positioned immediately after the outer
    /// opening tag) and consumes the outer closing tag. Returns <see langword="false"/> to decline to
    /// the general reader on malformed, duplicate, missing, out-of-range, or non-fast inputs.
    /// </summary>
    public static bool TryReadDataContractDateTimeOffset(ref FastXmlReader r, out DateTimeOffset value)
    {
        if (r.IsSelfClosing || r.HasAttributes || r.StructuralError)
        {
            value = default;
            return false;
        }

        bool hasDateTime = false;
        bool hasOffset = false;
        DateTime utcDateTime = default;
        int offsetMinutes = 0;

        while (true)
        {
            if (!r.NextTag(out ReadOnlySpan<byte> tag))
            {
                if (tag.Length == 0 || r.StructuralError)
                {
                    value = default;
                    return false;
                }
                break;
            }

            if (!r.TryResolveElementTag(tag, out ReadOnlySpan<byte> localName, out string? elemNs))
            {
                value = default;
                return false;
            }

            if (string.Equals(elemNs, SystemDataContractNamespace, StringComparison.Ordinal))
            {
                if (localName.SequenceEqual("DateTime"u8))
                {
                    if (hasDateTime || r.IsSelfClosing || r.HasAttributes || r.StructuralError)
                    {
                        value = default;
                        return false;
                    }
                    if (!r.TryReadDateTime(out DateTime parsed))
                    {
                        value = default;
                        return false;
                    }
                    // Numeric offsets (+HH:MM/-HH:MM) on <DateTime> return Local kind from TryReadDateTime
                    // with clamping semantics that differ from ParseDataContractUtcDateTime; decline cleanly.
                    if (parsed.Kind == DateTimeKind.Local)
                    {
                        value = default;
                        return false;
                    }
                    utcDateTime = DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
                    hasDateTime = true;
                    continue;
                }

                if (localName.SequenceEqual("OffsetMinutes"u8))
                {
                    if (hasOffset || r.IsSelfClosing || r.HasAttributes || r.StructuralError)
                    {
                        value = default;
                        return false;
                    }
                    if (!r.TryReadInt32(out offsetMinutes) || offsetMinutes is < -840 or > 840)
                    {
                        value = default;
                        return false;
                    }
                    hasOffset = true;
                    continue;
                }
            }

            if (!r.TrySkipElement(tag))
            {
                value = default;
                return false;
            }
        }

        if (!hasDateTime || !hasOffset || r.StructuralError)
        {
            value = default;
            return false;
        }

        TimeSpan offset = TimeSpan.FromMinutes(offsetMinutes);
        long localTicks = utcDateTime.Ticks + offset.Ticks;
        if (localTicks < DateTime.MinValue.Ticks || localTicks > DateTime.MaxValue.Ticks)
        {
            value = default;
            return false;
        }

        value = new DateTimeOffset(localTicks, offset);
        return true;
    }
}
