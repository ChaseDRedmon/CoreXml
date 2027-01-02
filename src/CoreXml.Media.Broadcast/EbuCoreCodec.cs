using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Unicode;

namespace CoreXml.Media.Broadcast;

/// <summary>Zero-reflection streaming UTF-8 codec for EBUCore v1.10 (<c>ebuCoreMain</c>).</summary>
public static class EbuCoreCodec
{
    /// <summary>Reads an EBUCore v1.10 document from UTF-8 XML bytes.</summary>
    public static EbuCoreDocument Read(ReadOnlySpan<byte> utf8Xml, BroadcastOptions? options = null)
    {
        BroadcastOptions opts = options ?? BroadcastOptions.Default;
        var reader = BroadcastXmlHelper.CreateReader(utf8Xml, opts);
        using var ns = new Utf8XmlNamespaceResolver();

        try
        {
            if (!BroadcastXmlHelper.MoveToRoot(ref reader, "ebuCoreMain"u8))
                throw new BroadcastException("EBUCORE_INVALID_ROOT", "Expected root <ebuCoreMain> element.");

            ReadOnlySpan<byte> rootPrefix = reader.PrefixSpan;
            ns.PushScope();
            var attrs = new List<(string Local, string Value)>(8);
            bool hasCurrent = BroadcastXmlHelper.ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);

            var doc = new EbuCoreDocument
            {
                NamespaceUri = BroadcastXmlHelper.LookupNs(ns, rootPrefix, EbuCoreDocument.DefaultNamespace),
                Version = BroadcastXmlHelper.FindAttr(attrs, "version"),
                Language = BroadcastXmlHelper.FindAttr(attrs, "xml:lang"),
            };

            while (hasCurrent)
            {
                if (reader.TokenType == XmlTokenType.EndElement) break;
                if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }

                ReadOnlySpan<byte> local = reader.LocalNameSpan;
                ns.PushScope();
                hasCurrent = BroadcastXmlHelper.ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);

                if (local.SequenceEqual("coreMetadata"u8))
                    ReadCoreMetadata(ref reader, ref hasCurrent, ns, attrs, doc.CoreMetadata, opts);
                else
                    BroadcastXmlHelper.SkipBodyAfterAttrs(ref reader, ref hasCurrent);

                ns.PopScope();
            }
            ns.PopScope();
            return doc;
        }
        catch (BroadcastException)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException)
        {
            throw new BroadcastException("EBUCORE_MALFORMED_XML", "Malformed EBUCore XML document.");
        }
    }

    /// <summary>Reads an EBUCore v1.10 document from a .NET string.</summary>
    public static EbuCoreDocument Read(string xml, BroadcastOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        BroadcastOptions opts = options ?? BroadcastOptions.Default;
        if (xml.Length > opts.MaxDocumentBytes)
            throw new BroadcastException("BCAST_DOC_TOO_LARGE", string.Create(CultureInfo.InvariantCulture, $"EBUCore document exceeds MaxDocumentBytes ({opts.MaxDocumentBytes})."));
        int exactBytes = Encoding.UTF8.GetByteCount(xml);
        if (exactBytes > opts.MaxDocumentBytes)
            throw new BroadcastException("BCAST_DOC_TOO_LARGE", string.Create(CultureInfo.InvariantCulture, $"EBUCore document exceeds MaxDocumentBytes ({opts.MaxDocumentBytes})."));
        byte[] rented = ArrayPool<byte>.Shared.Rent(Math.Max(1, exactBytes));
        try
        {
            if (Utf8.FromUtf16(xml.AsSpan(), rented, out _, out int len, replaceInvalidSequences: false) != OperationStatus.Done)
                throw new BroadcastException("EBUCORE_MALFORMED_XML", "Malformed EBUCore XML: Invalid UTF-16 surrogate in XML input.");
            return Read(rented.AsSpan(0, len), opts);
        }
        finally
        {
            CoreXml.Internal.ZeroingArrayPool.Return(rented);
        }
    }

    /// <summary>Writes an EBUCore v1.10 document as UTF-8 XML.</summary>
    public static void Write(EbuCoreDocument document, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(destination);
        using Utf8XmlWriter writer = BroadcastXmlHelper.CreateWriter(destination);

        writer.XmlDeclaration(includeEncoding: true, standalone: null);
        writer.StartElement("ebuCoreMain");
        writer.Attribute("xmlns", document.NamespaceUri);
        writer.Attribute("xmlns:dc", "http://purl.org/dc/elements/1.1/");
        if (document.Version is not null) writer.Attribute("version", document.Version);
        if (document.Language is not null) writer.Attribute("xml:lang", document.Language);

        EbuCoreMetadata m = document.CoreMetadata;
        writer.StartElement("coreMetadata");
        for (int i = 0; i < m.Titles.Count; i++)
        {
            EbuCoreText t = m.Titles[i];
            writer.StartElement("title");
            if (t.TypeLabel is not null) writer.Attribute("typeLabel", t.TypeLabel);
            writer.StartElement("dc:title");
            if (t.Language is not null) writer.Attribute("xml:lang", t.Language);
            writer.Text(t.Value);
            writer.EndElement();
            writer.EndElement();
        }
        for (int i = 0; i < m.Descriptions.Count; i++)
        {
            EbuCoreText d = m.Descriptions[i];
            writer.StartElement("description");
            if (d.TypeLabel is not null) writer.Attribute("typeLabel", d.TypeLabel);
            writer.StartElement("dc:description");
            if (d.Language is not null) writer.Attribute("xml:lang", d.Language);
            writer.Text(d.Value);
            writer.EndElement();
            writer.EndElement();
        }
        for (int i = 0; i < m.Identifiers.Count; i++)
        {
            EbuCoreIdentifier id = m.Identifiers[i];
            writer.StartElement("identifier");
            if (id.TypeLabel is not null) writer.Attribute("typeLabel", id.TypeLabel);
            if (id.FormatLabel is not null) writer.Attribute("formatLabel", id.FormatLabel);
            writer.StartElement("dc:identifier");
            writer.Text(id.Value);
            writer.EndElement();
            writer.EndElement();
        }
        for (int i = 0; i < m.Creators.Count; i++)
        {
            EbuCoreEntity c = m.Creators[i];
            writer.StartElement("creator");
            writer.StartElement("name");
            writer.Text(c.Name);
            writer.EndElement();
            if (c.Role is not null) { writer.StartElement("role"); writer.Text(c.Role); writer.EndElement(); }
            if (c.Organisation is not null) { writer.StartElement("organisation"); writer.Text(c.Organisation); writer.EndElement(); }
            writer.EndElement();
        }
        for (int i = 0; i < m.Languages.Count; i++)
        {
            writer.StartElement("language");
            writer.StartElement("dc:language");
            writer.Text(m.Languages[i]);
            writer.EndElement();
            writer.EndElement();
        }
        if (m.DateCreated is not null)
        {
            writer.StartElement("date");
            writer.StartElement("created");
            writer.Attribute("startDate", m.DateCreated);
            writer.EndElement();
            writer.EndElement();
        }
        for (int i = 0; i < m.Formats.Count; i++)
        {
            EbuCoreFormat f = m.Formats[i];
            writer.StartElement("format");
            if (f.FormatId is not null) writer.Attribute("formatId", f.FormatId);
            if (f.Duration is not null)
            {
                writer.StartElement("duration");
                writer.StartElement("normalPlayTime");
                writer.Text(f.Duration);
                writer.EndElement();
                writer.EndElement();
            }
            if (f.VideoWidth is not null || f.VideoHeight is not null || f.VideoCodec is not null || f.VideoFrameRate is not null)
            {
                writer.StartElement("videoFormat");
                if (f.VideoWidth is { } vw) { writer.StartElement("width"); writer.Text(vw.ToString(CultureInfo.InvariantCulture)); writer.EndElement(); }
                if (f.VideoHeight is { } vh) { writer.StartElement("height"); writer.Text(vh.ToString(CultureInfo.InvariantCulture)); writer.EndElement(); }
                if (f.VideoFrameRate is not null) { writer.StartElement("frameRate"); writer.Text(f.VideoFrameRate); writer.EndElement(); }
                if (f.VideoCodec is not null) { writer.StartElement("encoding"); writer.Attribute("typeLabel", f.VideoCodec); writer.EndElement(); }
                writer.EndElement();
            }
            if (f.AudioChannels is not null || f.AudioSampleRate is not null || f.AudioCodec is not null)
            {
                writer.StartElement("audioFormat");
                if (f.AudioChannels is { } ac) { writer.StartElement("channels"); writer.Text(ac.ToString(CultureInfo.InvariantCulture)); writer.EndElement(); }
                if (f.AudioSampleRate is { } sr) { writer.StartElement("sampleRate"); writer.Text(sr.ToString(CultureInfo.InvariantCulture)); writer.EndElement(); }
                if (f.AudioCodec is not null) { writer.StartElement("encoding"); writer.Attribute("typeLabel", f.AudioCodec); writer.EndElement(); }
                writer.EndElement();
            }
            if (f.MimeType is not null)
            {
                writer.StartElement("mimeType");
                writer.Attribute("typeLabel", f.MimeType);
                writer.EndElement();
            }
            writer.EndElement();
        }
        for (int i = 0; i < m.Rights.Count; i++)
        {
            writer.StartElement("rights");
            writer.StartElement("dc:rights");
            writer.Text(m.Rights[i]);
            writer.EndElement();
            writer.EndElement();
        }
        writer.EndElement();
        writer.EndElement();
        writer.Complete();
    }

    /// <summary>Serializes an EBUCore v1.10 document to UTF-8 bytes.</summary>
    public static byte[] WriteToUtf8Bytes(EbuCoreDocument document)
    {
        using var buf = new XmlPooledBufferWriter(1024, zeroBuffersOnDispose: true);
        Write(document, buf);
        return buf.ToArray();
    }

    /// <summary>Serializes an EBUCore v1.10 document to a .NET string.</summary>
    public static string WriteToString(EbuCoreDocument document)
    {
        using var buf = new XmlPooledBufferWriter(1024, zeroBuffersOnDispose: true);
        Write(document, buf);
        return Encoding.UTF8.GetString(buf.WrittenSpan);
    }

    private static void ReadCoreMetadata(
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        List<(string Local, string Value)> attrs,
        EbuCoreMetadata meta,
        BroadcastOptions opts)
    {
        while (hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); return; }
            if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }

            ReadOnlySpan<byte> local = reader.LocalNameSpan;
            ns.PushScope();
            hasCurrent = BroadcastXmlHelper.ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);

            if (local.SequenceEqual("title"u8))
            {
                EnsureItemLimit(meta.Titles.Count, opts);
                string? typeLabel = BroadcastXmlHelper.FindAttr(attrs, "typeLabel");
                meta.Titles.Add(ReadNestedLocalizedText(ref reader, ref hasCurrent, ns, attrs, "title"u8, typeLabel, opts));
            }
            else if (local.SequenceEqual("description"u8))
            {
                EnsureItemLimit(meta.Descriptions.Count, opts);
                string? typeLabel = BroadcastXmlHelper.FindAttr(attrs, "typeLabel");
                meta.Descriptions.Add(ReadNestedLocalizedText(ref reader, ref hasCurrent, ns, attrs, "description"u8, typeLabel, opts));
            }
            else if (local.SequenceEqual("identifier"u8))
            {
                EnsureItemLimit(meta.Identifiers.Count, opts);
                string? typeLabel = BroadcastXmlHelper.FindAttr(attrs, "typeLabel");
                string? formatLabel = BroadcastXmlHelper.FindAttr(attrs, "formatLabel");
                string val = ReadFirstChildText(ref reader, ref hasCurrent, ns, attrs, opts);
                meta.Identifiers.Add(new EbuCoreIdentifier(val, typeLabel, formatLabel));
            }
            else if (local.SequenceEqual("creator"u8))
            {
                EnsureItemLimit(meta.Creators.Count, opts);
                meta.Creators.Add(ReadCreator(ref reader, ref hasCurrent, ns, attrs, opts));
            }
            else if (local.SequenceEqual("language"u8))
            {
                EnsureItemLimit(meta.Languages.Count, opts);
                meta.Languages.Add(ReadFirstChildText(ref reader, ref hasCurrent, ns, attrs, opts));
            }
            else if (local.SequenceEqual("rights"u8))
            {
                EnsureItemLimit(meta.Rights.Count, opts);
                meta.Rights.Add(ReadFirstChildText(ref reader, ref hasCurrent, ns, attrs, opts));
            }
            else if (local.SequenceEqual("date"u8))
            {
                while (hasCurrent)
                {
                    if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
                    if (reader.TokenType == XmlTokenType.StartElement)
                    {
                        ns.PushScope();
                        ReadOnlySpan<byte> dl = reader.LocalNameSpan;
                        hasCurrent = BroadcastXmlHelper.ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);
                        if (dl.SequenceEqual("created"u8))
                            meta.DateCreated = BroadcastXmlHelper.FindAttr(attrs, "startDate");
                        BroadcastXmlHelper.SkipBodyAfterAttrs(ref reader, ref hasCurrent);
                        ns.PopScope();
                        continue;
                    }
                    hasCurrent = reader.Read();
                }
            }
            else if (local.SequenceEqual("format"u8))
            {
                EnsureItemLimit(meta.Formats.Count, opts);
                meta.Formats.Add(ReadFormat(ref reader, ref hasCurrent, ns, attrs, BroadcastXmlHelper.FindAttr(attrs, "formatId"), opts));
            }
            else
            {
                BroadcastXmlHelper.SkipBodyAfterAttrs(ref reader, ref hasCurrent);
            }

            ns.PopScope();
        }
    }

    private static EbuCoreText ReadNestedLocalizedText(
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        List<(string Local, string Value)> attrs,
        ReadOnlySpan<byte> childLocal,
        string? typeLabel,
        BroadcastOptions opts)
    {
        string value = string.Empty;
        string? lang = BroadcastXmlHelper.FindAttr(attrs, "xml:lang");
        while (hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                ReadOnlySpan<byte> cl = reader.LocalNameSpan;
                ns.PushScope();
                hasCurrent = BroadcastXmlHelper.ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);
                if (cl.SequenceEqual(childLocal))
                {
                    lang ??= BroadcastXmlHelper.FindAttr(attrs, "xml:lang");
                    value = BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent);
                }
                else
                {
                    BroadcastXmlHelper.SkipBodyAfterAttrs(ref reader, ref hasCurrent);
                }
                ns.PopScope();
                continue;
            }
            if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData)
                value += reader.GetString();
            hasCurrent = reader.Read();
        }
        return new EbuCoreText(value, lang, typeLabel);
    }

    private static string ReadFirstChildText(
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        List<(string Local, string Value)> attrs,
        BroadcastOptions opts)
    {
        string value = string.Empty;
        while (hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                ns.PushScope();
                hasCurrent = BroadcastXmlHelper.ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);
                value = BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent);
                ns.PopScope();
                continue;
            }
            if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData)
                value += reader.GetString();
            hasCurrent = reader.Read();
        }
        return value;
    }

    private static EbuCoreEntity ReadCreator(
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        List<(string Local, string Value)> attrs,
        BroadcastOptions opts)
    {
        string name = string.Empty;
        string? role = null, org = null;
        while (hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
            if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }
            ReadOnlySpan<byte> local = reader.LocalNameSpan;
            ns.PushScope();
            hasCurrent = BroadcastXmlHelper.ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);
            if (local.SequenceEqual("name"u8)) name = BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent);
            else if (local.SequenceEqual("role"u8)) role = BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent);
            else if (local.SequenceEqual("organisation"u8)) org = BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent);
            else BroadcastXmlHelper.SkipBodyAfterAttrs(ref reader, ref hasCurrent);
            ns.PopScope();
        }
        return new EbuCoreEntity(name, role, org);
    }

    private static EbuCoreFormat ReadFormat(
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        List<(string Local, string Value)> attrs,
        string? formatId,
        BroadcastOptions opts)
    {
        string? duration = null, mime = null, vfr = null, vcodec = null, acodec = null;
        int? vw = null, vh = null, ach = null, asr = null;

        while (hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
            if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }
            ReadOnlySpan<byte> local = reader.LocalNameSpan;
            ns.PushScope();
            hasCurrent = BroadcastXmlHelper.ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);

            if (local.SequenceEqual("duration"u8))
            {
                duration = ReadFirstChildText(ref reader, ref hasCurrent, ns, attrs, opts);
            }
            else if (local.SequenceEqual("mimeType"u8))
            {
                mime = BroadcastXmlHelper.FindAttr(attrs, "typeLabel");
                BroadcastXmlHelper.SkipBodyAfterAttrs(ref reader, ref hasCurrent);
            }
            else if (local.SequenceEqual("videoFormat"u8))
            {
                while (hasCurrent)
                {
                    if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
                    if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }
                    ReadOnlySpan<byte> vl = reader.LocalNameSpan;
                    ns.PushScope();
                    hasCurrent = BroadcastXmlHelper.ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);
                    if (vl.SequenceEqual("width"u8)) vw = BroadcastXmlHelper.ParseOptionalInt(BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent));
                    else if (vl.SequenceEqual("height"u8)) vh = BroadcastXmlHelper.ParseOptionalInt(BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent));
                    else if (vl.SequenceEqual("frameRate"u8)) vfr = BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent);
                    else if (vl.SequenceEqual("encoding"u8)) { vcodec = BroadcastXmlHelper.FindAttr(attrs, "typeLabel"); BroadcastXmlHelper.SkipBodyAfterAttrs(ref reader, ref hasCurrent); }
                    else BroadcastXmlHelper.SkipBodyAfterAttrs(ref reader, ref hasCurrent);
                    ns.PopScope();
                }
            }
            else if (local.SequenceEqual("audioFormat"u8))
            {
                while (hasCurrent)
                {
                    if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
                    if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }
                    ReadOnlySpan<byte> al = reader.LocalNameSpan;
                    ns.PushScope();
                    hasCurrent = BroadcastXmlHelper.ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);
                    if (al.SequenceEqual("channels"u8)) ach = BroadcastXmlHelper.ParseOptionalInt(BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent));
                    else if (al.SequenceEqual("sampleRate"u8)) asr = BroadcastXmlHelper.ParseOptionalInt(BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent));
                    else if (al.SequenceEqual("encoding"u8)) { acodec = BroadcastXmlHelper.FindAttr(attrs, "typeLabel"); BroadcastXmlHelper.SkipBodyAfterAttrs(ref reader, ref hasCurrent); }
                    else BroadcastXmlHelper.SkipBodyAfterAttrs(ref reader, ref hasCurrent);
                    ns.PopScope();
                }
            }
            else
            {
                BroadcastXmlHelper.SkipBodyAfterAttrs(ref reader, ref hasCurrent);
            }
            ns.PopScope();
        }
        return new EbuCoreFormat(formatId, duration, mime, vw, vh, vfr, vcodec, ach, asr, acodec);
    }

    private static void EnsureItemLimit(int current, BroadcastOptions opts)
    {
        if (current >= opts.MaxItems)
            throw new BroadcastException("EBUCORE_LIMIT_ITEMS", string.Create(CultureInfo.InvariantCulture, $"EBUCore item count exceeds MaxItems ({opts.MaxItems})."));
    }
}
