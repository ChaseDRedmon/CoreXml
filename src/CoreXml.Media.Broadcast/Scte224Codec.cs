using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Unicode;

namespace CoreXml.Media.Broadcast;

/// <summary>Zero-reflection streaming UTF-8 codec for SCTE 224 (ESNI) <c>Media</c> documents.</summary>
public static class Scte224Codec
{
    /// <summary>Reads a SCTE 224 <c>Media</c> document from UTF-8 XML bytes.</summary>
    public static Scte224Media Read(ReadOnlySpan<byte> utf8Xml, BroadcastOptions? options = null)
    {
        BroadcastOptions opts = options ?? BroadcastOptions.Default;
        var reader = BroadcastXmlHelper.CreateReader(utf8Xml, opts);
        using var ns = new Utf8XmlNamespaceResolver();

        try
        {
            if (!BroadcastXmlHelper.MoveToRoot(ref reader, "Media"u8))
                throw new BroadcastException("SCTE224_INVALID_ROOT", "Expected root <Media> element.");

            ReadOnlySpan<byte> rootPrefix = reader.PrefixSpan;
            ns.PushScope();
            var attrs = new List<(string Local, string Value)>(8);
            bool hasCurrent = BroadcastXmlHelper.ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);

            var media = new Scte224Media
            {
                NamespaceUri = BroadcastXmlHelper.LookupNs(ns, rootPrefix, Scte224Media.DefaultNamespace),
                Id = BroadcastXmlHelper.FindAttr(attrs, "id") ?? string.Empty,
                Description = BroadcastXmlHelper.FindAttr(attrs, "description"),
                LastUpdated = BroadcastXmlHelper.ParseOptionalDateTimeOffset(BroadcastXmlHelper.FindAttr(attrs, "lastUpdated")),
            };

            while (hasCurrent)
            {
                if (reader.TokenType == XmlTokenType.EndElement) break;
                if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }

                ReadOnlySpan<byte> local = reader.LocalNameSpan;
                ns.PushScope();
                hasCurrent = BroadcastXmlHelper.ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);

                if (local.SequenceEqual("MediaPoint"u8))
                {
                    EnsureItemLimit(media.MediaPoints.Count, opts);
                    media.MediaPoints.Add(ReadMediaPoint(ref reader, ref hasCurrent, ns, attrs, opts));
                }
                else if (local.SequenceEqual("Audience"u8))
                {
                    EnsureItemLimit(media.Audiences.Count, opts);
                    media.Audiences.Add(ReadAudience(ref reader, ref hasCurrent, ns, attrs, opts));
                }
                else if (local.SequenceEqual("Policy"u8))
                {
                    EnsureItemLimit(media.Policies.Count, opts);
                    media.Policies.Add(ReadPolicy(ref reader, ref hasCurrent, ns, attrs, opts));
                }
                else
                {
                    BroadcastXmlHelper.SkipBodyAfterAttrs(ref reader, ref hasCurrent);
                }
                ns.PopScope();
            }

            ns.PopScope();
            return media;
        }
        catch (BroadcastException)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException)
        {
            throw new BroadcastException("SCTE224_MALFORMED_XML", "Malformed SCTE 224 XML document.");
        }
    }

    /// <summary>Reads a SCTE 224 <c>Media</c> document from a .NET string.</summary>
    public static Scte224Media Read(string xml, BroadcastOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        BroadcastOptions opts = options ?? BroadcastOptions.Default;
        if (xml.Length > opts.MaxDocumentBytes)
            throw new BroadcastException("BCAST_DOC_TOO_LARGE", string.Create(CultureInfo.InvariantCulture, $"SCTE 224 document exceeds MaxDocumentBytes ({opts.MaxDocumentBytes})."));
        int exactBytes = Encoding.UTF8.GetByteCount(xml);
        if (exactBytes > opts.MaxDocumentBytes)
            throw new BroadcastException("BCAST_DOC_TOO_LARGE", string.Create(CultureInfo.InvariantCulture, $"SCTE 224 document exceeds MaxDocumentBytes ({opts.MaxDocumentBytes})."));
        byte[] rented = ArrayPool<byte>.Shared.Rent(Math.Max(1, exactBytes));
        try
        {
            if (Utf8.FromUtf16(xml.AsSpan(), rented, out _, out int len, replaceInvalidSequences: false) != OperationStatus.Done)
                throw new BroadcastException("SCTE224_MALFORMED_XML", "Malformed SCTE 224 XML: Invalid UTF-16 surrogate in XML input.");
            return Read(rented.AsSpan(0, len), opts);
        }
        finally
        {
            CoreXml.Internal.ZeroingArrayPool.Return(rented);
        }
    }

    /// <summary>Writes a SCTE 224 <c>Media</c> document as UTF-8 XML.</summary>
    public static void Write(Scte224Media media, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(destination);
        using Utf8XmlWriter writer = BroadcastXmlHelper.CreateWriter(destination);

        writer.XmlDeclaration(includeEncoding: true, standalone: null);
        writer.StartElement("Media");
        writer.Attribute("xmlns", media.NamespaceUri);
        writer.Attribute("xmlns:xlink", "http://www.w3.org/1999/xlink");
        writer.Attribute("id", media.Id);
        if (media.Description is not null) writer.Attribute("description", media.Description);
        if (media.LastUpdated is { } lu) writer.Attribute("lastUpdated", BroadcastXmlHelper.FormatTimestamp(lu));

        for (int i = 0; i < media.MediaPoints.Count; i++)
        {
            Scte224MediaPoint mp = media.MediaPoints[i];
            writer.StartElement("MediaPoint");
            writer.Attribute("id", mp.Id);
            if (mp.Description is not null) writer.Attribute("description", mp.Description);
            if (mp.Effective is { } eff) writer.Attribute("effective", BroadcastXmlHelper.FormatTimestamp(eff));
            if (mp.Expires is { } exp) writer.Attribute("expires", BroadcastXmlHelper.FormatTimestamp(exp));
            if (mp.MatchTime is { } mt) writer.Attribute("matchTime", BroadcastXmlHelper.FormatTimestamp(mt));
            if (mp.Source is not null) writer.Attribute("source", mp.Source);
            if (mp.Order is { } ord) writer.Attribute("order", ord.ToString(CultureInfo.InvariantCulture));
            for (int a = 0; a < mp.AltIds.Count; a++)
            {
                writer.StartElement("AltId");
                writer.Text(mp.AltIds[a]);
                writer.EndElement();
            }
            if (mp.MatchSignal is { } ms)
            {
                writer.StartElement("MatchSignal");
                writer.Attribute("match", ms.Match);
                if (ms.Schema is not null) writer.Attribute("schema", ms.Schema);
                for (int k = 0; k < ms.Assertions.Count; k++)
                {
                    writer.StartElement("Assert");
                    writer.Text(ms.Assertions[k]);
                    writer.EndElement();
                }
                writer.EndElement();
            }
            for (int p = 0; p < mp.ApplyPolicies.Count; p++)
            {
                writer.StartElement("Apply");
                writer.StartElement("Policy");
                writer.Attribute("xlink:href", mp.ApplyPolicies[p]);
                writer.EndElement();
                writer.EndElement();
            }
            writer.EndElement();
        }

        for (int i = 0; i < media.Audiences.Count; i++)
        {
            Scte224Audience aud = media.Audiences[i];
            writer.StartElement("Audience");
            writer.Attribute("id", aud.Id);
            if (aud.Description is not null) writer.Attribute("description", aud.Description);
            for (int e = 0; e < aud.Entries.Count; e++)
            {
                Scte224AudienceEntry entry = aud.Entries[e];
                writer.StartElement(entry.Type);
                writer.Text(entry.Value);
                writer.EndElement();
            }
            writer.EndElement();
        }

        for (int i = 0; i < media.Policies.Count; i++)
        {
            Scte224Policy pol = media.Policies[i];
            writer.StartElement("Policy");
            writer.Attribute("id", pol.Id);
            if (pol.Description is not null) writer.Attribute("description", pol.Description);
            for (int v = 0; v < pol.ViewingPolicies.Count; v++)
            {
                Scte224ViewingPolicy vp = pol.ViewingPolicies[v];
                writer.StartElement("ViewingPolicy");
                writer.StartElement("Audience");
                writer.Attribute("xlink:href", vp.AudienceRef);
                writer.EndElement();
                writer.StartElement("Action");
                writer.Text(vp.Action);
                writer.EndElement();
                if (vp.Content is not null)
                {
                    writer.StartElement("Content");
                    writer.Text(vp.Content);
                    writer.EndElement();
                }
                writer.EndElement();
            }
            writer.EndElement();
        }

        writer.EndElement();
        writer.Complete();
    }

    /// <summary>Serializes a SCTE 224 <c>Media</c> document to UTF-8 bytes.</summary>
    public static byte[] WriteToUtf8Bytes(Scte224Media media)
    {
        using var buf = new XmlPooledBufferWriter(1024, zeroBuffersOnDispose: true);
        Write(media, buf);
        return buf.ToArray();
    }

    /// <summary>Serializes a SCTE 224 <c>Media</c> document to a .NET string.</summary>
    public static string WriteToString(Scte224Media media)
    {
        using var buf = new XmlPooledBufferWriter(1024, zeroBuffersOnDispose: true);
        Write(media, buf);
        return Encoding.UTF8.GetString(buf.WrittenSpan);
    }

    private static Scte224MediaPoint ReadMediaPoint(
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        List<(string Local, string Value)> attrs,
        BroadcastOptions opts)
    {
        var mp = new Scte224MediaPoint
        {
            Id = BroadcastXmlHelper.FindAttr(attrs, "id") ?? string.Empty,
            Description = BroadcastXmlHelper.FindAttr(attrs, "description"),
            Effective = BroadcastXmlHelper.ParseOptionalDateTimeOffset(BroadcastXmlHelper.FindAttr(attrs, "effective")),
            Expires = BroadcastXmlHelper.ParseOptionalDateTimeOffset(BroadcastXmlHelper.FindAttr(attrs, "expires")),
            MatchTime = BroadcastXmlHelper.ParseOptionalDateTimeOffset(BroadcastXmlHelper.FindAttr(attrs, "matchTime")),
            Source = BroadcastXmlHelper.FindAttr(attrs, "source"),
            Order = BroadcastXmlHelper.ParseOptionalInt(BroadcastXmlHelper.FindAttr(attrs, "order")),
        };

        while (hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
            if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }
            ReadOnlySpan<byte> local = reader.LocalNameSpan;
            ns.PushScope();
            hasCurrent = BroadcastXmlHelper.ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);

            if (local.SequenceEqual("AltId"u8))
            {
                EnsureItemLimit(mp.AltIds.Count, opts);
                mp.AltIds.Add(BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent));
            }
            else if (local.SequenceEqual("MatchSignal"u8))
            {
                string match = BroadcastXmlHelper.FindAttr(attrs, "match") ?? "ALL";
                string? schema = BroadcastXmlHelper.FindAttr(attrs, "schema");
                var assertions = new List<string>();
                while (hasCurrent)
                {
                    if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
                    if (reader.TokenType == XmlTokenType.StartElement)
                    {
                        ReadOnlySpan<byte> ml = reader.LocalNameSpan;
                        ns.PushScope();
                        hasCurrent = BroadcastXmlHelper.ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);
                        if (ml.SequenceEqual("Assert"u8))
                        {
                            EnsureItemLimit(assertions.Count, opts);
                            assertions.Add(BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent));
                        }
                        else
                        {
                            BroadcastXmlHelper.SkipBodyAfterAttrs(ref reader, ref hasCurrent);
                        }
                        ns.PopScope();
                        continue;
                    }
                    hasCurrent = reader.Read();
                }
                mp.MatchSignal = new Scte224MatchSignal(match, assertions, schema);
            }
            else if (local.SequenceEqual("Apply"u8))
            {
                while (hasCurrent)
                {
                    if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
                    if (reader.TokenType == XmlTokenType.StartElement)
                    {
                        ReadOnlySpan<byte> al = reader.LocalNameSpan;
                        ns.PushScope();
                        hasCurrent = BroadcastXmlHelper.ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);
                        if (al.SequenceEqual("Policy"u8))
                        {
                            string? href = BroadcastXmlHelper.FindAttr(attrs, "xlink:href") ?? BroadcastXmlHelper.FindAttr(attrs, "href");
                            if (!string.IsNullOrEmpty(href))
                            {
                                EnsureItemLimit(mp.ApplyPolicies.Count, opts);
                                mp.ApplyPolicies.Add(href);
                            }
                        }
                        BroadcastXmlHelper.SkipBodyAfterAttrs(ref reader, ref hasCurrent);
                        ns.PopScope();
                        continue;
                    }
                    hasCurrent = reader.Read();
                }
            }
            else
            {
                BroadcastXmlHelper.SkipBodyAfterAttrs(ref reader, ref hasCurrent);
            }
            ns.PopScope();
        }
        return mp;
    }

    private static Scte224Audience ReadAudience(
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        List<(string Local, string Value)> attrs,
        BroadcastOptions opts)
    {
        var aud = new Scte224Audience
        {
            Id = BroadcastXmlHelper.FindAttr(attrs, "id") ?? string.Empty,
            Description = BroadcastXmlHelper.FindAttr(attrs, "description"),
        };

        while (hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
            if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }
            string type = Encoding.UTF8.GetString(reader.LocalNameSpan);
            ns.PushScope();
            hasCurrent = BroadcastXmlHelper.ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);
            string val = BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent);
            EnsureItemLimit(aud.Entries.Count, opts);
            aud.Entries.Add(new Scte224AudienceEntry(type, val));
            ns.PopScope();
        }
        return aud;
    }

    private static Scte224Policy ReadPolicy(
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        List<(string Local, string Value)> attrs,
        BroadcastOptions opts)
    {
        var pol = new Scte224Policy
        {
            Id = BroadcastXmlHelper.FindAttr(attrs, "id") ?? string.Empty,
            Description = BroadcastXmlHelper.FindAttr(attrs, "description"),
        };

        while (hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
            if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }
            ReadOnlySpan<byte> local = reader.LocalNameSpan;
            ns.PushScope();
            hasCurrent = BroadcastXmlHelper.ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);
            if (local.SequenceEqual("ViewingPolicy"u8))
            {
                string audRef = string.Empty, action = string.Empty;
                string? content = null;
                while (hasCurrent)
                {
                    if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
                    if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }
                    ReadOnlySpan<byte> vl = reader.LocalNameSpan;
                    ns.PushScope();
                    hasCurrent = BroadcastXmlHelper.ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);
                    if (vl.SequenceEqual("Audience"u8))
                    {
                        audRef = BroadcastXmlHelper.FindAttr(attrs, "xlink:href") ?? BroadcastXmlHelper.FindAttr(attrs, "href") ?? string.Empty;
                        BroadcastXmlHelper.SkipBodyAfterAttrs(ref reader, ref hasCurrent);
                    }
                    else if (vl.SequenceEqual("Action"u8))
                        action = BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent);
                    else if (vl.SequenceEqual("Content"u8))
                        content = BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent);
                    else
                        BroadcastXmlHelper.SkipBodyAfterAttrs(ref reader, ref hasCurrent);
                    ns.PopScope();
                }
                EnsureItemLimit(pol.ViewingPolicies.Count, opts);
                pol.ViewingPolicies.Add(new Scte224ViewingPolicy(audRef, action, content));
            }
            else
            {
                BroadcastXmlHelper.SkipBodyAfterAttrs(ref reader, ref hasCurrent);
            }
            ns.PopScope();
        }
        return pol;
    }

    private static void EnsureItemLimit(int current, BroadcastOptions opts)
    {
        if (current >= opts.MaxItems)
            throw new BroadcastException("SCTE224_LIMIT_ITEMS", string.Create(CultureInfo.InvariantCulture, $"SCTE 224 item count exceeds MaxItems ({opts.MaxItems})."));
    }
}
