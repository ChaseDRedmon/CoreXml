using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Unicode;

namespace CoreXml.Media.Broadcast;

/// <summary>Zero-reflection streaming UTF-8 codec for SMPTE ST 2021-4 BXF (<c>BxfMessage</c>).</summary>
public static class BxfCodec
{
    /// <summary>Reads a BXF message from UTF-8 XML bytes.</summary>
    public static BxfMessage Read(ReadOnlySpan<byte> utf8Xml, BroadcastOptions? options = null)
    {
        BroadcastOptions opts = options ?? BroadcastOptions.Default;
        var reader = BroadcastXmlHelper.CreateReader(utf8Xml, opts);
        using var ns = new Utf8XmlNamespaceResolver();

        try
        {
            if (!BroadcastXmlHelper.MoveToRoot(ref reader, "BxfMessage"u8))
                throw new BroadcastException("BXF_INVALID_ROOT", "Expected root <BxfMessage> element.");

            ReadOnlySpan<byte> rootPrefix = reader.PrefixSpan;
            ns.PushScope();
            var attrs = new List<(string Local, string Value)>(8);
            bool hasCurrent = BroadcastXmlHelper.ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);

            var msg = new BxfMessage
            {
                NamespaceUri = BroadcastXmlHelper.LookupNs(ns, rootPrefix, BxfMessage.DefaultNamespace),
                Id = BroadcastXmlHelper.FindAttr(attrs, "id"),
                MessageType = BroadcastXmlHelper.FindAttr(attrs, "messageType") ?? "Information",
                DateTime = BroadcastXmlHelper.ParseOptionalDateTimeOffset(BroadcastXmlHelper.FindAttr(attrs, "dateTime")),
                Origin = BroadcastXmlHelper.FindAttr(attrs, "origin"),
                Destination = BroadcastXmlHelper.FindAttr(attrs, "destination"),
                UserName = BroadcastXmlHelper.FindAttr(attrs, "userName"),
            };

            while (hasCurrent)
            {
                if (reader.TokenType == XmlTokenType.EndElement) break;
                if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }

                ReadOnlySpan<byte> local = reader.LocalNameSpan;
                ns.PushScope();
                hasCurrent = BroadcastXmlHelper.ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);

                if (local.SequenceEqual("BxfData"u8))
                {
                    ReadBxfData(ref reader, ref hasCurrent, ns, attrs, msg, opts);
                }
                else if (local.SequenceEqual("Schedule"u8))
                {
                    msg.Schedule = ReadSchedule(ref reader, ref hasCurrent, ns, attrs, opts);
                }
                else if (local.SequenceEqual("AsRunEvent"u8))
                {
                    EnsureItemLimit(msg.AsRunEvents.Count, opts);
                    msg.AsRunEvents.Add(ReadAsRunEvent(ref reader, ref hasCurrent, ns, attrs, opts));
                }
                else
                {
                    BroadcastXmlHelper.SkipBodyAfterAttrs(ref reader, ref hasCurrent);
                }
                ns.PopScope();
            }
            ns.PopScope();
            return msg;
        }
        catch (BroadcastException)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException)
        {
            throw new BroadcastException("BXF_MALFORMED_XML", "Malformed BXF XML document.");
        }
    }

    /// <summary>Reads a BXF message from a .NET string.</summary>
    public static BxfMessage Read(string xml, BroadcastOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        BroadcastOptions opts = options ?? BroadcastOptions.Default;
        if (xml.Length > opts.MaxDocumentBytes)
            throw new BroadcastException("BCAST_DOC_TOO_LARGE", string.Create(CultureInfo.InvariantCulture, $"BXF document exceeds MaxDocumentBytes ({opts.MaxDocumentBytes})."));
        int exactBytes = Encoding.UTF8.GetByteCount(xml);
        if (exactBytes > opts.MaxDocumentBytes)
            throw new BroadcastException("BCAST_DOC_TOO_LARGE", string.Create(CultureInfo.InvariantCulture, $"BXF document exceeds MaxDocumentBytes ({opts.MaxDocumentBytes})."));
        byte[] rented = ArrayPool<byte>.Shared.Rent(Math.Max(1, exactBytes));
        try
        {
            if (Utf8.FromUtf16(xml.AsSpan(), rented, out _, out int len, replaceInvalidSequences: false) != OperationStatus.Done)
                throw new BroadcastException("BXF_MALFORMED_XML", "Malformed BXF XML: Invalid UTF-16 surrogate in XML input.");
            return Read(rented.AsSpan(0, len), opts);
        }
        finally
        {
            CoreXml.Internal.ZeroingArrayPool.Return(rented);
        }
    }

    /// <summary>Writes a BXF message as UTF-8 XML.</summary>
    public static void Write(BxfMessage message, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(destination);
        using Utf8XmlWriter writer = BroadcastXmlHelper.CreateWriter(destination);

        writer.XmlDeclaration(includeEncoding: true, standalone: null);
        writer.StartElement("BxfMessage");
        writer.Attribute("xmlns", message.NamespaceUri);
        if (message.Id is not null) writer.Attribute("id", message.Id);
        writer.Attribute("messageType", message.MessageType);
        if (message.DateTime is { } dt) writer.Attribute("dateTime", BroadcastXmlHelper.FormatTimestamp(dt));
        if (message.Origin is not null) writer.Attribute("origin", message.Origin);
        if (message.Destination is not null) writer.Attribute("destination", message.Destination);
        if (message.UserName is not null) writer.Attribute("userName", message.UserName);

        writer.StartElement("BxfData");
        if (message.Schedule is { } sched)
        {
            writer.StartElement("Schedule");
            if (sched.ScheduleId is not null) writer.Attribute("scheduleId", sched.ScheduleId);
            if (sched.ChannelName is not null) writer.Attribute("channelName", sched.ChannelName);
            if (sched.StartDate is not null) writer.Attribute("startDate", sched.StartDate);
            if (sched.EndDate is not null) writer.Attribute("endDate", sched.EndDate);
            for (int i = 0; i < sched.Events.Count; i++)
            {
                BxfScheduledEvent ev = sched.Events[i];
                writer.StartElement("ScheduledEvent");
                writer.Attribute("eventId", ev.EventId);
                writer.Attribute("eventType", ev.EventType);
                writer.StartElement("Title"); writer.Text(ev.Title); writer.EndElement();
                if (ev.HouseNumber is not null) { writer.StartElement("HouseNumber"); writer.Text(ev.HouseNumber); writer.EndElement(); }
                if (ev.StartMode is not null) { writer.StartElement("StartMode"); writer.Text(ev.StartMode); writer.EndElement(); }
                if (ev.StartTime is not null) { writer.StartElement("StartTime"); writer.Text(ev.StartTime); writer.EndElement(); }
                if (ev.Duration is not null) { writer.StartElement("Duration"); writer.Text(ev.Duration); writer.EndElement(); }
                writer.EndElement();
            }
            writer.EndElement();
        }
        for (int i = 0; i < message.AsRunEvents.Count; i++)
        {
            BxfAsRunEvent ar = message.AsRunEvents[i];
            writer.StartElement("AsRunEvent");
            writer.Attribute("eventId", ar.EventId);
            writer.Attribute("status", ar.Status);
            writer.StartElement("Title"); writer.Text(ar.Title); writer.EndElement();
            if (ar.HouseNumber is not null) { writer.StartElement("HouseNumber"); writer.Text(ar.HouseNumber); writer.EndElement(); }
            if (ar.ActualStartTime is not null) { writer.StartElement("ActualStartTime"); writer.Text(ar.ActualStartTime); writer.EndElement(); }
            if (ar.ActualDuration is not null) { writer.StartElement("ActualDuration"); writer.Text(ar.ActualDuration); writer.EndElement(); }
            if (ar.ChannelName is not null) { writer.StartElement("ChannelName"); writer.Text(ar.ChannelName); writer.EndElement(); }
            writer.EndElement();
        }
        writer.EndElement();
        writer.EndElement();
        writer.Complete();
    }

    /// <summary>Serializes a BXF message to UTF-8 bytes.</summary>
    public static byte[] WriteToUtf8Bytes(BxfMessage message)
    {
        using var buf = new XmlPooledBufferWriter(1024, zeroBuffersOnDispose: true);
        Write(message, buf);
        return buf.ToArray();
    }

    /// <summary>Serializes a BXF message to a .NET string.</summary>
    public static string WriteToString(BxfMessage message)
    {
        using var buf = new XmlPooledBufferWriter(1024, zeroBuffersOnDispose: true);
        Write(message, buf);
        return Encoding.UTF8.GetString(buf.WrittenSpan);
    }

    private static void ReadBxfData(
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        List<(string Local, string Value)> attrs,
        BxfMessage msg,
        BroadcastOptions opts)
    {
        while (hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); return; }
            if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }
            ReadOnlySpan<byte> local = reader.LocalNameSpan;
            ns.PushScope();
            hasCurrent = BroadcastXmlHelper.ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);
            if (local.SequenceEqual("Schedule"u8))
                msg.Schedule = ReadSchedule(ref reader, ref hasCurrent, ns, attrs, opts);
            else if (local.SequenceEqual("AsRunEvent"u8))
            {
                EnsureItemLimit(msg.AsRunEvents.Count, opts);
                msg.AsRunEvents.Add(ReadAsRunEvent(ref reader, ref hasCurrent, ns, attrs, opts));
            }
            else
                BroadcastXmlHelper.SkipBodyAfterAttrs(ref reader, ref hasCurrent);
            ns.PopScope();
        }
    }

    private static BxfSchedule ReadSchedule(
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        List<(string Local, string Value)> attrs,
        BroadcastOptions opts)
    {
        var sched = new BxfSchedule
        {
            ScheduleId = BroadcastXmlHelper.FindAttr(attrs, "scheduleId"),
            ChannelName = BroadcastXmlHelper.FindAttr(attrs, "channelName"),
            StartDate = BroadcastXmlHelper.FindAttr(attrs, "startDate"),
            EndDate = BroadcastXmlHelper.FindAttr(attrs, "endDate"),
        };

        while (hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
            if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }
            ReadOnlySpan<byte> local = reader.LocalNameSpan;
            ns.PushScope();
            hasCurrent = BroadcastXmlHelper.ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);
            if (local.SequenceEqual("ScheduledEvent"u8))
            {
                EnsureItemLimit(sched.Events.Count, opts);
                sched.Events.Add(ReadScheduledEvent(ref reader, ref hasCurrent, ns, attrs, opts));
            }
            else
                BroadcastXmlHelper.SkipBodyAfterAttrs(ref reader, ref hasCurrent);
            ns.PopScope();
        }
        return sched;
    }

    private static BxfScheduledEvent ReadScheduledEvent(
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        List<(string Local, string Value)> attrs,
        BroadcastOptions opts)
    {
        string id = BroadcastXmlHelper.FindAttr(attrs, "eventId") ?? string.Empty;
        string type = BroadcastXmlHelper.FindAttr(attrs, "eventType") ?? "Primary";
        string title = string.Empty;
        string? house = null, startMode = null, startTime = null, dur = null;

        while (hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
            if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }
            ReadOnlySpan<byte> local = reader.LocalNameSpan;
            ns.PushScope();
            hasCurrent = BroadcastXmlHelper.ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);
            if (local.SequenceEqual("Title"u8)) title = BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent);
            else if (local.SequenceEqual("HouseNumber"u8)) house = BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent);
            else if (local.SequenceEqual("StartMode"u8)) startMode = BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent);
            else if (local.SequenceEqual("StartTime"u8)) startTime = BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent);
            else if (local.SequenceEqual("Duration"u8)) dur = BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent);
            else BroadcastXmlHelper.SkipBodyAfterAttrs(ref reader, ref hasCurrent);
            ns.PopScope();
        }
        return new BxfScheduledEvent(id, type, title, house, startMode, startTime, dur);
    }

    private static BxfAsRunEvent ReadAsRunEvent(
        ref Utf8XmlReader reader,
        ref bool hasCurrent,
        Utf8XmlNamespaceResolver ns,
        List<(string Local, string Value)> attrs,
        BroadcastOptions opts)
    {
        string id = BroadcastXmlHelper.FindAttr(attrs, "eventId") ?? string.Empty;
        string status = BroadcastXmlHelper.FindAttr(attrs, "status") ?? "Aired";
        string title = string.Empty;
        string? house = null, actualStart = null, actualDur = null, channel = null;

        while (hasCurrent)
        {
            if (reader.TokenType == XmlTokenType.EndElement) { hasCurrent = reader.Read(); break; }
            if (reader.TokenType != XmlTokenType.StartElement) { hasCurrent = reader.Read(); continue; }
            ReadOnlySpan<byte> local = reader.LocalNameSpan;
            ns.PushScope();
            hasCurrent = BroadcastXmlHelper.ReadAttrs(ref reader, ns, attrs, opts.MaxAttributesPerElement);
            if (local.SequenceEqual("Title"u8)) title = BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent);
            else if (local.SequenceEqual("HouseNumber"u8)) house = BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent);
            else if (local.SequenceEqual("ActualStartTime"u8)) actualStart = BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent);
            else if (local.SequenceEqual("ActualDuration"u8)) actualDur = BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent);
            else if (local.SequenceEqual("ChannelName"u8)) channel = BroadcastXmlHelper.ReadElementTextAfterAttrs(ref reader, ref hasCurrent);
            else BroadcastXmlHelper.SkipBodyAfterAttrs(ref reader, ref hasCurrent);
            ns.PopScope();
        }
        return new BxfAsRunEvent(id, title, status, house, actualStart, actualDur, channel);
    }

    private static void EnsureItemLimit(int current, BroadcastOptions opts)
    {
        if (current >= opts.MaxItems)
            throw new BroadcastException("BXF_LIMIT_ITEMS", string.Create(CultureInfo.InvariantCulture, $"BXF item count exceeds MaxItems ({opts.MaxItems})."));
    }
}
