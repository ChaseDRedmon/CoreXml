using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Unicode;
using CoreXml.Internal;

namespace CoreXml.ReliableMessaging;

/// <summary>
/// Streaming UTF-8 codec for OASIS WS-ReliableMessaging (WS-RM 1.1/1.2) SOAP headers built exclusively
/// on <see cref="Utf8XmlReader"/> and <see cref="Utf8XmlWriter"/>. Rejects DTD/XXE declarations and
/// enforces strict byte, depth, identifier, range, Nack, and message-number bounds.
/// </summary>
public static class WsRmHeaderCodec
{
    private static ReadOnlySpan<byte> WsRmNsUtf8 => "http://docs.oasis-open.org/ws-rx/wsrm/200702"u8;
    private static ReadOnlySpan<byte> WsaNsUtf8 => "http://www.w3.org/2005/08/addressing"u8;
    private static ReadOnlySpan<byte> Soap11NsUtf8 => "http://schemas.xmlsoap.org/soap/envelope/"u8;
    private static ReadOnlySpan<byte> Soap12NsUtf8 => "http://www.w3.org/2003/05/soap-envelope"u8;

    /// <summary>Serializes a <c>CreateSequence</c> body element to UTF-8 bytes.</summary>
    public static byte[] SerializeCreateSequence(WsRmCreateSequence value, WsRmLimits? limits = null)
        => SerializeWith(value, limits, static (w, v, l) => WriteCreateSequence(w, v, l));

    /// <summary>Serializes a <c>CreateSequence</c> body element as UTF-8 XML into <paramref name="destination"/>.</summary>
    public static void SerializeCreateSequence(IBufferWriter<byte> destination, WsRmCreateSequence value, WsRmLimits? limits = null)
        => SerializeWith(destination, value, limits, static (w, v, l) => WriteCreateSequence(w, v, l));

    /// <summary>Writes a <c>CreateSequence</c> element into <paramref name="writer"/>.</summary>
    public static void WriteCreateSequence(Utf8XmlWriter writer, WsRmCreateSequence value, WsRmLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        WsRmLimits effective = (limits ?? WsRmLimits.Default).ValidateAndClone();
        ValidateCreateSequence(value, effective, out string? formattedExpires);

        writer.StartElement("wsrm:CreateSequence");
        writer.Attribute("xmlns:wsrm", WsRmProtocol.Namespace);
        writer.Attribute("xmlns:wsa", WsRmProtocol.AddressingNamespace);
        writer.StartElement("wsrm:AcksTo");
        writer.StartElement("wsa:Address");
        writer.Text(value.AcksToAddress);
        writer.EndElement();
        writer.EndElement();

        if (!string.IsNullOrEmpty(value.OfferIdentifier))
        {
            writer.StartElement("wsrm:Offer");
            writer.StartElement("wsrm:Identifier");
            writer.Text(value.OfferIdentifier);
            writer.EndElement();
            writer.EndElement();
        }

        if (formattedExpires is not null)
        {
            writer.StartElement("wsrm:Expires");
            writer.Text(formattedExpires);
            writer.EndElement();
        }

        writer.EndElement();
    }

    /// <summary>Serializes a <c>CreateSequenceResponse</c> element to UTF-8 bytes.</summary>
    public static byte[] SerializeCreateSequenceResponse(WsRmCreateSequenceResponse value, WsRmLimits? limits = null)
        => SerializeWith(value, limits, static (w, v, l) => WriteCreateSequenceResponse(w, v, l));

    /// <summary>Serializes a <c>CreateSequenceResponse</c> element as UTF-8 XML into <paramref name="destination"/>.</summary>
    public static void SerializeCreateSequenceResponse(IBufferWriter<byte> destination, WsRmCreateSequenceResponse value, WsRmLimits? limits = null)
        => SerializeWith(destination, value, limits, static (w, v, l) => WriteCreateSequenceResponse(w, v, l));

    /// <summary>Writes a <c>CreateSequenceResponse</c> element into <paramref name="writer"/>.</summary>
    public static void WriteCreateSequenceResponse(Utf8XmlWriter writer, WsRmCreateSequenceResponse value, WsRmLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        WsRmLimits effective = (limits ?? WsRmLimits.Default).ValidateAndClone();
        ValidateCreateSequenceResponse(value, effective, out string? formattedExpires);

        writer.StartElement("wsrm:CreateSequenceResponse");
        writer.Attribute("xmlns:wsrm", WsRmProtocol.Namespace);
        writer.StartElement("wsrm:Identifier");
        writer.Text(value.Identifier);
        writer.EndElement();

        if (formattedExpires is not null)
        {
            writer.StartElement("wsrm:Expires");
            writer.Text(formattedExpires);
            writer.EndElement();
        }

        if (!string.IsNullOrEmpty(value.AcceptAcksToAddress))
        {
            writer.StartElement("wsrm:Accept");
            writer.Attribute("xmlns:wsa", WsRmProtocol.AddressingNamespace);
            writer.StartElement("wsrm:AcksTo");
            writer.StartElement("wsa:Address");
            writer.Text(value.AcceptAcksToAddress);
            writer.EndElement();
            writer.EndElement();
            writer.EndElement();
        }

        writer.EndElement();
    }

    /// <summary>Serializes a WS-RM <c>Sequence</c> header block to UTF-8 bytes.</summary>
    public static byte[] SerializeSequence(WsRmSequenceHeader value, WsRmLimits? limits = null)
        => SerializeWith(value, limits, static (w, v, l) => WriteSequence(w, v, l));

    /// <summary>Serializes a WS-RM <c>Sequence</c> header block as UTF-8 XML into <paramref name="destination"/>.</summary>
    public static void SerializeSequence(IBufferWriter<byte> destination, WsRmSequenceHeader value, WsRmLimits? limits = null)
        => SerializeWith(destination, value, limits, static (w, v, l) => WriteSequence(w, v, l));

    /// <summary>Writes a WS-RM <c>Sequence</c> header block into <paramref name="writer"/>.</summary>
    public static void WriteSequence(Utf8XmlWriter writer, WsRmSequenceHeader value, WsRmLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        WsRmLimits effective = (limits ?? WsRmLimits.Default).ValidateAndClone();
        ValidateText(value.Identifier, effective.MaxIdentifierLength, "Identifier");
        ValidateMessageNumber(value.MessageNumber, effective.MaxMessageNumber);

        writer.StartElement("wsrm:Sequence");
        writer.Attribute("xmlns:wsrm", WsRmProtocol.Namespace);
        if (value.MustUnderstand)
        {
            writer.Attribute("xmlns:s", WsRmProtocol.Soap12Namespace);
            writer.Attribute("s:mustUnderstand", "true");
        }

        writer.StartElement("wsrm:Identifier");
        writer.Text(value.Identifier);
        writer.EndElement();

        writer.StartElement("wsrm:MessageNumber");
        WriteUInt64Text(writer, value.MessageNumber);
        writer.EndElement();

        writer.EndElement();
    }

    /// <summary>Serializes a WS-RM <c>SequenceAcknowledgement</c> header block to UTF-8 bytes.</summary>
    public static byte[] SerializeSequenceAcknowledgement(WsRmSequenceAcknowledgement value, WsRmLimits? limits = null)
        => SerializeWith(value, limits, static (w, v, l) => WriteSequenceAcknowledgement(w, v, l));

    /// <summary>Serializes a WS-RM <c>SequenceAcknowledgement</c> header block as UTF-8 XML into <paramref name="destination"/>.</summary>
    public static void SerializeSequenceAcknowledgement(IBufferWriter<byte> destination, WsRmSequenceAcknowledgement value, WsRmLimits? limits = null)
        => SerializeWith(destination, value, limits, static (w, v, l) => WriteSequenceAcknowledgement(w, v, l));

    /// <summary>Writes a WS-RM <c>SequenceAcknowledgement</c> header block into <paramref name="writer"/>.</summary>
    public static void WriteSequenceAcknowledgement(Utf8XmlWriter writer, WsRmSequenceAcknowledgement value, WsRmLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        WsRmLimits effective = (limits ?? WsRmLimits.Default).ValidateAndClone();
        ValidateSequenceAcknowledgement(value, effective);

        writer.StartElement("wsrm:SequenceAcknowledgement");
        writer.Attribute("xmlns:wsrm", WsRmProtocol.Namespace);

        writer.StartElement("wsrm:Identifier");
        writer.Text(value.Identifier);
        writer.EndElement();

        if (value.None)
        {
            writer.StartElement("wsrm:None");
            writer.EndElement();
        }
        else
        {
            for (int i = 0; i < value.AcknowledgementRanges.Count; i++)
            {
                WsRmMessageRange range = value.AcknowledgementRanges[i];
                writer.StartElement("wsrm:AcknowledgementRange");
                writer.Attribute("Lower", FormatUInt64(range.Lower));
                writer.Attribute("Upper", FormatUInt64(range.Upper));
                writer.EndElement();
            }

            for (int i = 0; i < value.Nacks.Count; i++)
            {
                writer.StartElement("wsrm:Nack");
                WriteUInt64Text(writer, value.Nacks[i]);
                writer.EndElement();
            }
        }

        if (value.Final)
        {
            writer.StartElement("wsrm:Final");
            writer.EndElement();
        }

        writer.EndElement();
    }

    /// <summary>Serializes a WS-RM <c>AckRequested</c> header block to UTF-8 bytes.</summary>
    public static byte[] SerializeAckRequested(WsRmAckRequested value, WsRmLimits? limits = null)
        => SerializeWith(value, limits, static (w, v, l) => WriteAckRequested(w, v, l));

    /// <summary>Serializes a WS-RM <c>AckRequested</c> header block as UTF-8 XML into <paramref name="destination"/>.</summary>
    public static void SerializeAckRequested(IBufferWriter<byte> destination, WsRmAckRequested value, WsRmLimits? limits = null)
        => SerializeWith(destination, value, limits, static (w, v, l) => WriteAckRequested(w, v, l));

    /// <summary>Writes a WS-RM <c>AckRequested</c> header block into <paramref name="writer"/>.</summary>
    public static void WriteAckRequested(Utf8XmlWriter writer, WsRmAckRequested value, WsRmLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        WsRmLimits effective = (limits ?? WsRmLimits.Default).ValidateAndClone();
        ValidateText(value.Identifier, effective.MaxIdentifierLength, "Identifier");

        writer.StartElement("wsrm:AckRequested");
        writer.Attribute("xmlns:wsrm", WsRmProtocol.Namespace);
        if (value.MustUnderstand)
        {
            writer.Attribute("xmlns:s", WsRmProtocol.Soap12Namespace);
            writer.Attribute("s:mustUnderstand", "true");
        }

        writer.StartElement("wsrm:Identifier");
        writer.Text(value.Identifier);
        writer.EndElement();
        writer.EndElement();
    }

    /// <summary>Serializes a WS-RM <c>CloseSequence</c> element to UTF-8 bytes.</summary>
    public static byte[] SerializeCloseSequence(WsRmCloseSequence value, WsRmLimits? limits = null)
        => SerializeWith(value, limits, static (w, v, l) => WriteCloseSequence(w, v, l));

    /// <summary>Serializes a WS-RM <c>CloseSequence</c> element as UTF-8 XML into <paramref name="destination"/>.</summary>
    public static void SerializeCloseSequence(IBufferWriter<byte> destination, WsRmCloseSequence value, WsRmLimits? limits = null)
        => SerializeWith(destination, value, limits, static (w, v, l) => WriteCloseSequence(w, v, l));

    /// <summary>Writes a WS-RM <c>CloseSequence</c> element into <paramref name="writer"/>.</summary>
    public static void WriteCloseSequence(Utf8XmlWriter writer, WsRmCloseSequence value, WsRmLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        WsRmLimits effective = (limits ?? WsRmLimits.Default).ValidateAndClone();
        ValidateCloseSequence(value, effective);

        writer.StartElement("wsrm:CloseSequence");
        writer.Attribute("xmlns:wsrm", WsRmProtocol.Namespace);
        writer.StartElement("wsrm:Identifier");
        writer.Text(value.Identifier);
        writer.EndElement();
        if (value.LastMessageNumber is { } last)
        {
            writer.StartElement("wsrm:LastMsgNumber");
            WriteUInt64Text(writer, last);
            writer.EndElement();
        }
        writer.EndElement();
    }

    /// <summary>Serializes a WS-RM <c>TerminateSequence</c> element to UTF-8 bytes.</summary>
    public static byte[] SerializeTerminateSequence(WsRmTerminateSequence value, WsRmLimits? limits = null)
        => SerializeWith(value, limits, static (w, v, l) => WriteTerminateSequence(w, v, l));

    /// <summary>Serializes a WS-RM <c>TerminateSequence</c> element as UTF-8 XML into <paramref name="destination"/>.</summary>
    public static void SerializeTerminateSequence(IBufferWriter<byte> destination, WsRmTerminateSequence value, WsRmLimits? limits = null)
        => SerializeWith(destination, value, limits, static (w, v, l) => WriteTerminateSequence(w, v, l));

    /// <summary>Writes a WS-RM <c>TerminateSequence</c> element into <paramref name="writer"/>.</summary>
    public static void WriteTerminateSequence(Utf8XmlWriter writer, WsRmTerminateSequence value, WsRmLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        WsRmLimits effective = (limits ?? WsRmLimits.Default).ValidateAndClone();
        ValidateTerminateSequence(value, effective);

        writer.StartElement("wsrm:TerminateSequence");
        writer.Attribute("xmlns:wsrm", WsRmProtocol.Namespace);
        writer.StartElement("wsrm:Identifier");
        writer.Text(value.Identifier);
        writer.EndElement();
        if (value.LastMessageNumber is { } last)
        {
            writer.StartElement("wsrm:LastMsgNumber");
            WriteUInt64Text(writer, last);
            writer.EndElement();
        }
        writer.EndElement();
    }

    /// <summary>Serializes a <see cref="WsRmHeaderSet"/> optionally wrapped in a SOAP 1.2 <c>s:Header</c> element.</summary>
    public static byte[] SerializeHeaderSet(WsRmHeaderSet headerSet, bool wrapInSoap12Header = false, WsRmLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(headerSet);
        WsRmLimits effective = (limits ?? WsRmLimits.Default).ValidateAndClone();
        using var buffer = new XmlPooledBufferWriter(512, zeroBuffersOnDispose: true, maxBytes: effective.MaxHeaderBytes);
        SerializeHeaderSet(buffer, headerSet, wrapInSoap12Header, effective);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Serializes a <see cref="WsRmHeaderSet"/> optionally wrapped in a SOAP 1.2 <c>s:Header</c> element into <paramref name="destination"/>.</summary>
    public static void SerializeHeaderSet(IBufferWriter<byte> destination, WsRmHeaderSet headerSet, bool wrapInSoap12Header = false, WsRmLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(headerSet);
        WsRmLimits effective = (limits ?? WsRmLimits.Default).ValidateAndClone();
        ValidateHeaderSet(headerSet, effective);
        var options = new XmlWriterOptions
        {
            NamespaceMode = true,
            MaxDepth = effective.MaxXmlDepth,
            MaxAttributes = effective.MaxXmlAttributes,
            MaxNameLength = 256,
            MaxDocumentBytes = effective.MaxHeaderBytes,
        };
        try
        {
            using var writer = new Utf8XmlWriter(destination, options);
            if (wrapInSoap12Header)
            {
                writer.StartElement("s:Header");
                writer.Attribute("xmlns:s", WsRmProtocol.Soap12Namespace);
            }

            WriteHeaderSetContents(writer, headerSet, effective);

            if (wrapInSoap12Header)
                writer.EndElement();

            writer.Complete();
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
        {
            throw new WsRmException("Serialized WS-RM header set exceeds MaxHeaderBytes.", WsRmFailureKind.LimitExceeded, ex);
        }
        catch (XmlProcessingException ex)
        {
            throw new WsRmException("Failed to serialize WS-RM header set.", WsRmFailureKind.InvalidMessage, ex);
        }
    }

    /// <summary>Writes all populated WS-RM blocks in <paramref name="headerSet"/> into <paramref name="writer"/>.</summary>
    public static void WriteHeaderSet(Utf8XmlWriter writer, WsRmHeaderSet headerSet, WsRmLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(headerSet);
        WsRmLimits effective = (limits ?? WsRmLimits.Default).ValidateAndClone();
        ValidateHeaderSet(headerSet, effective);
        WriteHeaderSetContents(writer, headerSet, effective);
    }

    /// <summary>Parses a standalone WS-RM element or SOAP 1.1/1.2 <c>Header</c> / <c>Envelope</c> UTF-8 payload.</summary>
    public static WsRmHeaderSet Parse(ReadOnlySpan<byte> utf8Xml, WsRmLimits? limits = null)
    {
        WsRmLimits effective = (limits ?? WsRmLimits.Default).ValidateAndClone();
        if (utf8Xml.IsEmpty)
            throw new WsRmException("WS-RM payload is empty.", WsRmFailureKind.InvalidMessage);
        if (utf8Xml.Length > effective.MaxHeaderBytes)
            throw new WsRmException("WS-RM payload exceeds MaxHeaderBytes.", WsRmFailureKind.LimitExceeded);

        var readerOptions = new Utf8XmlReaderOptions
        {
            MaxDepth = effective.MaxXmlDepth,
            MaxAttributes = effective.MaxXmlAttributes,
            SkipComments = false,
            SkipProcessingInstructions = true,
            SkipWhitespace = true,
        };

        using var ns = new Utf8XmlNamespaceResolver();
        using var startTag = new Utf8XmlStartTag(maxBytes: effective.MaxHeaderBytes);
        try
        {
            var parser = new Parser(utf8Xml, readerOptions, effective, ns, startTag);
            return parser.Parse();
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
        {
            throw new WsRmException("DTD declarations are prohibited in WS-RM headers.", WsRmFailureKind.DtdProhibited, ex);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind is XmlProcessingFailureKind.MaxDepthExceeded or XmlProcessingFailureKind.MaxSizeExceeded or XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded)
        {
            throw new WsRmException("WS-RM header exceeded configured XML limits.", WsRmFailureKind.LimitExceeded, ex);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException)
        {
            throw new WsRmException("Malformed WS-RM XML header.", WsRmFailureKind.InvalidMessage, ex);
        }
    }

    /// <summary>Parses a standalone WS-RM element or SOAP header XML string.</summary>
    public static WsRmHeaderSet Parse(string xml, WsRmLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        WsRmLimits effective = (limits ?? WsRmLimits.Default).ValidateAndClone();
        if (xml.Length > effective.MaxHeaderBytes)
            throw new WsRmException("WS-RM payload exceeds MaxHeaderBytes.", WsRmFailureKind.LimitExceeded);

        byte[] rented = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetMaxByteCount(xml.Length));
        try
        {
            if (Utf8.FromUtf16(xml.AsSpan(), rented, out _, out int written, replaceInvalidSequences: false) != OperationStatus.Done)
                throw new WsRmException("Malformed WS-RM XML header: Invalid UTF-16 surrogate in XML input.", WsRmFailureKind.InvalidMessage);
            return Parse(rented.AsSpan(0, written), effective);
        }
        finally
        {
            ZeroingArrayPool.Return(rented);
        }
    }

    /// <summary>Fast-path parser that extracts a single WS-RM <c>Sequence</c> header block without allocating header lists.</summary>
    public static bool TryParseSequenceHeader(ReadOnlySpan<byte> utf8Xml, out WsRmSequenceHeader? header, WsRmLimits? limits = null)
    {
        WsRmHeaderSet parsed = Parse(utf8Xml, limits);
        header = parsed.Sequence;
        return header is not null;
    }

    private static byte[] SerializeWith<T>(T value, WsRmLimits? limits, Action<Utf8XmlWriter, T, WsRmLimits> writeAction)
    {
        ArgumentNullException.ThrowIfNull(value);
        WsRmLimits effective = (limits ?? WsRmLimits.Default).ValidateAndClone();
        using var buffer = new XmlPooledBufferWriter(256, zeroBuffersOnDispose: true, maxBytes: effective.MaxHeaderBytes);
        SerializeWith(buffer, value, effective, writeAction);
        return buffer.WrittenSpan.ToArray();
    }

    private static void SerializeWith<T>(IBufferWriter<byte> destination, T value, WsRmLimits? limits, Action<Utf8XmlWriter, T, WsRmLimits> writeAction)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(value);
        WsRmLimits effective = (limits ?? WsRmLimits.Default).ValidateAndClone();
        var options = new XmlWriterOptions
        {
            NamespaceMode = true,
            MaxDepth = effective.MaxXmlDepth,
            MaxAttributes = effective.MaxXmlAttributes,
            MaxNameLength = 256,
            MaxDocumentBytes = effective.MaxHeaderBytes,
        };
        try
        {
            using var writer = new Utf8XmlWriter(destination, options);
            writeAction(writer, value, effective);
            writer.Complete();
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
        {
            throw new WsRmException("Serialized WS-RM header exceeds MaxHeaderBytes.", WsRmFailureKind.LimitExceeded, ex);
        }
        catch (XmlProcessingException ex)
        {
            throw new WsRmException("Failed to serialize WS-RM header.", WsRmFailureKind.InvalidMessage, ex);
        }
    }

    private static void ValidateCreateSequence(WsRmCreateSequence value, WsRmLimits effective, out string? formattedExpires)
    {
        ValidateText(value.AcksToAddress, effective.MaxIdentifierLength, "AcksTo.Address");
        if (!string.IsNullOrEmpty(value.OfferIdentifier))
            ValidateText(value.OfferIdentifier, effective.MaxIdentifierLength, "Offer.Identifier");
        formattedExpires = value.Expires is { } expires ? FormatIsoDuration(expires) : null;
    }

    private static void ValidateCreateSequenceResponse(WsRmCreateSequenceResponse value, WsRmLimits effective, out string? formattedExpires)
    {
        ValidateText(value.Identifier, effective.MaxIdentifierLength, "Identifier");
        formattedExpires = value.Expires is { } expires ? FormatIsoDuration(expires) : null;
        if (!string.IsNullOrEmpty(value.AcceptAcksToAddress))
            ValidateText(value.AcceptAcksToAddress, effective.MaxIdentifierLength, "Accept.AcksTo.Address");
    }

    private static void ValidateSequenceAcknowledgement(WsRmSequenceAcknowledgement value, WsRmLimits effective)
    {
        ValidateText(value.Identifier, effective.MaxIdentifierLength, "Identifier");
        WsRmSequenceManager.ValidateRanges(value.AcknowledgementRanges, effective);
        if (value.Nacks.Count > effective.MaxNacks)
            throw new WsRmException(string.Create(CultureInfo.InvariantCulture, $"Nack count exceeds MaxNacks ({effective.MaxNacks})."), WsRmFailureKind.LimitExceeded);
        if (value.None && (value.AcknowledgementRanges.Count > 0 || value.Nacks.Count > 0))
            throw new WsRmException("SequenceAcknowledgement cannot combine <None/> with AcknowledgementRange or Nack elements.", WsRmFailureKind.InvalidMessage);
        if (!value.None)
        {
            for (int i = 0; i < value.Nacks.Count; i++)
                ValidateMessageNumber(value.Nacks[i], effective.MaxMessageNumber);
        }
    }

    private static void ValidateCloseSequence(WsRmCloseSequence value, WsRmLimits effective)
    {
        ValidateText(value.Identifier, effective.MaxIdentifierLength, "Identifier");
        if (value.LastMessageNumber is { } last)
            ValidateMessageNumber(last, effective.MaxMessageNumber);
    }

    private static void ValidateTerminateSequence(WsRmTerminateSequence value, WsRmLimits effective)
    {
        ValidateText(value.Identifier, effective.MaxIdentifierLength, "Identifier");
        if (value.LastMessageNumber is { } last)
            ValidateMessageNumber(last, effective.MaxMessageNumber);
    }

    private static void ValidateHeaderSet(WsRmHeaderSet set, WsRmLimits effective)
    {
        if (set.CreateSequence is not null)
            ValidateCreateSequence(set.CreateSequence, effective, out _);
        if (set.CreateSequenceResponse is not null)
            ValidateCreateSequenceResponse(set.CreateSequenceResponse, effective, out _);
        if (set.Sequence is not null)
        {
            ValidateText(set.Sequence.Identifier, effective.MaxIdentifierLength, "Identifier");
            ValidateMessageNumber(set.Sequence.MessageNumber, effective.MaxMessageNumber);
        }
        if (set.SequenceAcknowledgements is not null)
        {
            for (int i = 0; i < set.SequenceAcknowledgements.Count; i++)
            {
                WsRmSequenceAcknowledgement ack = set.SequenceAcknowledgements[i]
                    ?? throw new ArgumentNullException(nameof(set), "SequenceAcknowledgements contains a null element.");
                ValidateSequenceAcknowledgement(ack, effective);
            }
        }
        if (set.AckRequested is not null)
            ValidateText(set.AckRequested.Identifier, effective.MaxIdentifierLength, "Identifier");
        if (set.CloseSequence is not null)
            ValidateCloseSequence(set.CloseSequence, effective);
        if (set.TerminateSequence is not null)
            ValidateTerminateSequence(set.TerminateSequence, effective);
    }

    private static void WriteHeaderSetContents(Utf8XmlWriter writer, WsRmHeaderSet set, WsRmLimits effective)
    {
        if (set.CreateSequence is not null)
            WriteCreateSequence(writer, set.CreateSequence, effective);
        if (set.CreateSequenceResponse is not null)
            WriteCreateSequenceResponse(writer, set.CreateSequenceResponse, effective);
        if (set.Sequence is not null)
            WriteSequence(writer, set.Sequence, effective);
        if (set.SequenceAcknowledgements is not null)
        {
            for (int i = 0; i < set.SequenceAcknowledgements.Count; i++)
                WriteSequenceAcknowledgement(writer, set.SequenceAcknowledgements[i], effective);
        }
        if (set.AckRequested is not null)
            WriteAckRequested(writer, set.AckRequested, effective);
        if (set.CloseSequence is not null)
            WriteCloseSequence(writer, set.CloseSequence, effective);
        if (set.TerminateSequence is not null)
            WriteTerminateSequence(writer, set.TerminateSequence, effective);
    }

    private static void WriteUInt64Text(Utf8XmlWriter writer, ulong value)
    {
        StackBuffer32<byte> scratchStorage = default;
        Span<byte> scratch = scratchStorage.AsSpan(20);
        if (!Utf8Formatter.TryFormat(value, scratch, out int written))
            throw new WsRmException("Failed to format WS-RM integer.", WsRmFailureKind.InvalidMessage);
        writer.TextUtf8(scratch[..written]);
    }

    private static string FormatUInt64(ulong value) => value.ToString(CultureInfo.InvariantCulture);

    private static void ValidateText(string value, int maxLength, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new WsRmException($"WS-RM field '{fieldName}' must not be empty.", WsRmFailureKind.InvalidMessage);
        if (value.Length > maxLength)
            throw new WsRmException(string.Create(CultureInfo.InvariantCulture, $"WS-RM field '{fieldName}' exceeds MaxIdentifierLength ({maxLength})."), WsRmFailureKind.LimitExceeded);
    }

    private static void ValidateMessageNumber(ulong messageNumber, ulong maxMessageNumber)
    {
        if (messageNumber == 0 || messageNumber > maxMessageNumber || messageNumber == ulong.MaxValue)
        {
            throw new WsRmException(
                $"MessageNumber {messageNumber} is outside [1, {maxMessageNumber}].",
                WsRmFailureKind.MessageNumberOverflow);
        }
    }

    internal static string FormatIsoDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(duration), "WS-RM Expires duration must be non-negative.");

        var sb = new StringBuilder(24);
        sb.Append('P');
        if (duration.Days > 0)
            sb.Append(duration.Days.ToString(CultureInfo.InvariantCulture)).Append('D');

        long fracTicks = duration.Ticks % TimeSpan.TicksPerSecond;
        bool hasTime = duration.Hours > 0 || duration.Minutes > 0 || duration.Seconds > 0 || fracTicks > 0 || duration.Days == 0;
        if (hasTime)
        {
            sb.Append('T');
            if (duration.Hours > 0)
                sb.Append(duration.Hours.ToString(CultureInfo.InvariantCulture)).Append('H');
            if (duration.Minutes > 0)
                sb.Append(duration.Minutes.ToString(CultureInfo.InvariantCulture)).Append('M');
            if (fracTicks > 0)
            {
                sb.Append(duration.Seconds.ToString(CultureInfo.InvariantCulture))
                  .Append('.')
                  .Append(fracTicks.ToString("D7", CultureInfo.InvariantCulture).TrimEnd('0'))
                  .Append('S');
            }
            else if (duration.Seconds > 0 || (duration.Hours == 0 && duration.Minutes == 0 && duration.Days == 0))
            {
                sb.Append(duration.Seconds.ToString(CultureInfo.InvariantCulture)).Append('S');
            }
        }

        return sb.ToString();
    }

    internal static TimeSpan ParseIsoDuration(string text)
    {
        if (text is null)
            throw new WsRmException("Invalid ISO 8601 WS-RM Expires duration.", WsRmFailureKind.InvalidMessage);

        ReadOnlySpan<char> span = XmlWhitespace.Trim(text.AsSpan());
        if (span.Length < 2 || span[0] != 'P')
            throw new WsRmException("Invalid ISO 8601 WS-RM Expires duration.", WsRmFailureKind.InvalidMessage);

        span = span[1..];
        bool inTime = false;
        bool anyComponent = false;
        bool sawComponentAfterT = false;
        int seenDateUnits = 0; // bit0=Y, bit1=M, bit2=D
        int seenTimeUnits = 0; // bit0=H, bit1=M, bit2=S
        int lastDateRank = -1;
        int lastTimeRank = -1;
        long totalTicks = 0;
        int i = 0;

        try
        {
            checked
            {
                while (i < span.Length)
                {
                    if (span[i] == 'T')
                    {
                        if (inTime)
                            throw new WsRmException("Invalid ISO 8601 duration: duplicate 'T'.", WsRmFailureKind.InvalidMessage);
                        inTime = true;
                        i++;
                        continue;
                    }

                    int start = i;
                    while (i < span.Length && (char.IsAsciiDigit(span[i]) || span[i] == '.'))
                        i++;

                    if (i == start || i >= span.Length)
                        throw new WsRmException("Invalid ISO 8601 WS-RM Expires duration.", WsRmFailureKind.InvalidMessage);

                    ReadOnlySpan<char> numSpan = span[start..i];
                    char unit = span[i++];
                    anyComponent = true;

                    if (!inTime)
                    {
                        int rank = unit switch { 'Y' => 0, 'M' => 1, 'D' => 2, _ => -1 };
                        if (rank < 0 || rank <= lastDateRank || (seenDateUnits & (1 << rank)) != 0)
                            throw new WsRmException("Invalid or out-of-order date unit in WS-RM Expires duration.", WsRmFailureKind.InvalidMessage);
                        if (!TryParseAsciiNonNegativeInt64Checked(numSpan, out long number))
                            throw new WsRmException("Invalid numeric component in ISO 8601 WS-RM Expires duration.", WsRmFailureKind.InvalidMessage);
                        lastDateRank = rank;
                        seenDateUnits |= 1 << rank;
                        long unitDays = unit switch
                        {
                            'D' => number,
                            'Y' => number * 365L,
                            'M' => number * 30L,
                            _ => throw new WsRmException("Unsupported date unit in WS-RM Expires duration.", WsRmFailureKind.InvalidMessage),
                        };
                        totalTicks += unitDays * TimeSpan.TicksPerDay;
                    }
                    else
                    {
                        sawComponentAfterT = true;
                        int rank = unit switch { 'H' => 0, 'M' => 1, 'S' => 2, _ => -1 };
                        if (rank < 0 || rank <= lastTimeRank || (seenTimeUnits & (1 << rank)) != 0)
                            throw new WsRmException("Invalid or out-of-order time unit in WS-RM Expires duration.", WsRmFailureKind.InvalidMessage);
                        lastTimeRank = rank;
                        seenTimeUnits |= 1 << rank;

                        switch (unit)
                        {
                            case 'H':
                                if (!TryParseAsciiNonNegativeInt64Checked(numSpan, out long h))
                                    throw new WsRmException("Invalid numeric component in ISO 8601 WS-RM Expires duration.", WsRmFailureKind.InvalidMessage);
                                totalTicks += h * TimeSpan.TicksPerHour;
                                break;
                            case 'M':
                                if (!TryParseAsciiNonNegativeInt64Checked(numSpan, out long m))
                                    throw new WsRmException("Invalid numeric component in ISO 8601 WS-RM Expires duration.", WsRmFailureKind.InvalidMessage);
                                totalTicks += m * TimeSpan.TicksPerMinute;
                                break;
                            case 'S':
                                if (!TryParseFractionalSecondsTicksChecked(numSpan, out long secTicks))
                                    throw new WsRmException("Invalid numeric component in ISO 8601 WS-RM Expires duration.", WsRmFailureKind.InvalidMessage);
                                totalTicks += secTicks;
                                break;
                        }
                    }
                }
            }
        }
        catch (OverflowException ex)
        {
            throw new WsRmException("WS-RM Expires duration overflows TimeSpan.", WsRmFailureKind.LimitExceeded, ex);
        }

        if (!anyComponent || (inTime && !sawComponentAfterT) || totalTicks < 0)
            throw new WsRmException("Invalid ISO 8601 WS-RM Expires duration.", WsRmFailureKind.InvalidMessage);

        return new TimeSpan(totalTicks);
    }

    private static bool TryParseAsciiNonNegativeInt64Checked(ReadOnlySpan<char> digits, out long value)
    {
        value = 0;
        if (digits.IsEmpty)
            return false;
        for (int i = 0; i < digits.Length; i++)
        {
            char c = digits[i];
            if (!char.IsAsciiDigit(c))
                return false;
            value = checked(value * 10 + (c - '0'));
        }
        return true;
    }

    private static bool TryParseFractionalSecondsTicksChecked(ReadOnlySpan<char> num, out long ticks)
    {
        ticks = 0;
        int dotIdx = num.IndexOf('.');
        if (dotIdx < 0)
        {
            if (!TryParseAsciiNonNegativeInt64Checked(num, out long wholeSecs))
                return false;
            ticks = checked(wholeSecs * TimeSpan.TicksPerSecond);
            return true;
        }

        if (dotIdx == 0 || dotIdx == num.Length - 1)
            return false;

        if (!TryParseAsciiNonNegativeInt64Checked(num[..dotIdx], out long secs))
            return false;

        ReadOnlySpan<char> fracPart = num[(dotIdx + 1)..];
        long fracTicks = 0;
        long scale = TimeSpan.TicksPerSecond / 10;
        for (int j = 0; j < fracPart.Length; j++)
        {
            char c = fracPart[j];
            if (!char.IsAsciiDigit(c))
                return false;
            if (scale > 0)
            {
                fracTicks += (c - '0') * scale;
                scale /= 10;
            }
        }

        ticks = checked(checked(secs * TimeSpan.TicksPerSecond) + fracTicks);
        return true;
    }

    private ref struct Parser
    {
        private Utf8XmlReader _reader;
        private bool _hasCurrent;
        private readonly WsRmLimits _limits;
        private readonly Utf8XmlNamespaceResolver _ns;
        private readonly Utf8XmlStartTag _startTag;

        private WsRmCreateSequence? _createSequence;
        private WsRmCreateSequenceResponse? _createSequenceResponse;
        private WsRmSequenceHeader? _sequence;
        private List<WsRmSequenceAcknowledgement>? _acks;
        private WsRmAckRequested? _ackRequested;
        private WsRmCloseSequence? _closeSequence;
        private WsRmTerminateSequence? _terminateSequence;
        private bool _seenSoapHeader;
        private bool _seenSoapBody;

        internal Parser(ReadOnlySpan<byte> utf8Xml, Utf8XmlReaderOptions readerOptions, WsRmLimits limits, Utf8XmlNamespaceResolver ns, Utf8XmlStartTag startTag)
        {
            _reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, new Utf8XmlReaderState(readerOptions));
            _hasCurrent = false;
            _limits = limits;
            _ns = ns;
            _startTag = startTag;
        }

        internal WsRmHeaderSet Parse()
        {
            while (MoveNext() && _reader.TokenType != XmlTokenType.StartElement)
            {
                if (_reader.TokenType == XmlTokenType.Comment)
                    continue;
            }

            if (!_hasCurrent || _reader.TokenType != XmlTokenType.StartElement)
                throw new WsRmException("WS-RM payload contains no root element.", WsRmFailureKind.InvalidMessage);

            ParseContainerElement(isRoot: true, section: SoapSection.Root);

            return new WsRmHeaderSet(
                _createSequence,
                _createSequenceResponse,
                _sequence,
                _acks?.ToArray(),
                _ackRequested,
                _closeSequence,
                _terminateSequence);
        }

        private enum SoapSection
        {
            Root = 0,
            Header = 1,
            Body = 2,
        }

        private void ParseContainerElement(bool isRoot, SoapSection section)
        {
            ReadStartTag();
            try
            {
                bool mustUnderstand =
                    (_startTag.TryGetAttributeValue(Soap12NsUtf8, "mustUnderstand"u8, out ReadOnlySpan<byte> mu12) &&
                     (mu12.SequenceEqual("true"u8) || mu12.SequenceEqual("1"u8))) ||
                    (_startTag.TryGetAttributeValue(Soap11NsUtf8, "mustUnderstand"u8, out ReadOnlySpan<byte> mu11) &&
                     (mu11.SequenceEqual("true"u8) || mu11.SequenceEqual("1"u8)));

                ReadOnlySpan<byte> local = _startTag.ElementLocalNameUtf8;

                if (IsSoapElement() && local.SequenceEqual("Envelope"u8) && isRoot)
                {
                    while (_hasCurrent)
                    {
                        if (_reader.TokenType == XmlTokenType.EndElement)
                        {
                            MoveNext();
                            break;
                        }

                        if (_reader.TokenType == XmlTokenType.StartElement)
                            ParseContainerElement(isRoot: false, section: SoapSection.Root);
                        else
                            MoveNext();
                    }
                }
                else if (IsSoapElement() && local.SequenceEqual("Header"u8) && section == SoapSection.Root)
                {
                    if (_seenSoapHeader)
                        throw new WsRmException("Duplicate SOAP Header element in WS-RM envelope.", WsRmFailureKind.InvalidMessage);

                    _seenSoapHeader = true;
                    while (_hasCurrent)
                    {
                        if (_reader.TokenType == XmlTokenType.EndElement)
                        {
                            MoveNext();
                            break;
                        }

                        if (_reader.TokenType == XmlTokenType.StartElement)
                            ParseContainerElement(isRoot: false, section: SoapSection.Header);
                        else
                            MoveNext();
                    }
                }
                else if (IsSoapElement() && local.SequenceEqual("Body"u8) && section == SoapSection.Root)
                {
                    if (_seenSoapBody)
                        throw new WsRmException("Duplicate SOAP Body element in WS-RM envelope.", WsRmFailureKind.InvalidMessage);

                    _seenSoapBody = true;
                    while (_hasCurrent)
                    {
                        if (_reader.TokenType == XmlTokenType.EndElement)
                        {
                            MoveNext();
                            break;
                        }

                        if (_reader.TokenType == XmlTokenType.StartElement)
                            ParseContainerElement(isRoot: false, section: SoapSection.Body);
                        else
                            MoveNext();
                    }
                }
                else if (IsWsRmElement())
                {
                    bool allowHeaderBlock = isRoot || section == SoapSection.Header;
                    bool allowBodyBlock = isRoot || section == SoapSection.Body;

                    if (local.SequenceEqual("CreateSequence"u8))
                    {
                        if (!allowBodyBlock)
                            throw new WsRmException("wsrm:CreateSequence is not allowed inside SOAP Header.", WsRmFailureKind.InvalidMessage);
                        if (_createSequence is not null)
                            throw new WsRmException("Duplicate wsrm:CreateSequence block.", WsRmFailureKind.InvalidMessage);
                        _createSequence = ParseCreateSequenceBody();
                    }
                    else if (local.SequenceEqual("CreateSequenceResponse"u8))
                    {
                        if (!allowBodyBlock)
                            throw new WsRmException("wsrm:CreateSequenceResponse is not allowed inside SOAP Header.", WsRmFailureKind.InvalidMessage);
                        if (_createSequenceResponse is not null)
                            throw new WsRmException("Duplicate wsrm:CreateSequenceResponse block.", WsRmFailureKind.InvalidMessage);
                        _createSequenceResponse = ParseCreateSequenceResponseBody();
                    }
                    else if (local.SequenceEqual("Sequence"u8))
                    {
                        if (!allowHeaderBlock)
                            throw new WsRmException("wsrm:Sequence is not allowed inside SOAP Body.", WsRmFailureKind.InvalidMessage);
                        if (_sequence is not null)
                            throw new WsRmException("Duplicate wsrm:Sequence header block.", WsRmFailureKind.InvalidMessage);
                        _sequence = ParseSequenceBody(mustUnderstand);
                    }
                    else if (local.SequenceEqual("SequenceAcknowledgement"u8))
                    {
                        if (!allowHeaderBlock)
                            throw new WsRmException("wsrm:SequenceAcknowledgement is not allowed inside SOAP Body.", WsRmFailureKind.InvalidMessage);
                        _acks ??= [];
                        _acks.Add(ParseAcknowledgementBody());
                    }
                    else if (local.SequenceEqual("AckRequested"u8))
                    {
                        if (!allowHeaderBlock)
                            throw new WsRmException("wsrm:AckRequested is not allowed inside SOAP Body.", WsRmFailureKind.InvalidMessage);
                        if (_ackRequested is not null)
                            throw new WsRmException("Duplicate wsrm:AckRequested header block.", WsRmFailureKind.InvalidMessage);
                        _ackRequested = ParseAckRequestedBody(mustUnderstand);
                    }
                    else if (local.SequenceEqual("CloseSequence"u8))
                    {
                        if (!allowBodyBlock)
                            throw new WsRmException("wsrm:CloseSequence is not allowed inside SOAP Header.", WsRmFailureKind.InvalidMessage);
                        if (_closeSequence is not null)
                            throw new WsRmException("Duplicate wsrm:CloseSequence block.", WsRmFailureKind.InvalidMessage);
                        _closeSequence = ParseCloseBody();
                    }
                    else if (local.SequenceEqual("TerminateSequence"u8))
                    {
                        if (!allowBodyBlock)
                            throw new WsRmException("wsrm:TerminateSequence is not allowed inside SOAP Header.", WsRmFailureKind.InvalidMessage);
                        if (_terminateSequence is not null)
                            throw new WsRmException("Duplicate wsrm:TerminateSequence block.", WsRmFailureKind.InvalidMessage);
                        _terminateSequence = ParseTerminateBody();
                    }
                    else
                    {
                        SkipBody();
                    }
                }
                else if (isRoot)
                {
                    throw new WsRmException("Root element is not a WS-RM or SOAP Envelope/Header element.", WsRmFailureKind.InvalidMessage);
                }
                else
                {
                    SkipBody();
                }
            }
            finally
            {
                _ns.PopScope();
            }
        }

        private WsRmCreateSequence ParseCreateSequenceBody()
        {
            string? acksTo = null;
            string? offerId = null;
            TimeSpan? expires = null;
            bool seenAcksTo = false;
            bool seenOffer = false;

            while (_hasCurrent)
            {
                if (_reader.TokenType == XmlTokenType.EndElement)
                {
                    MoveNext();
                    break;
                }

                if (_reader.TokenType != XmlTokenType.StartElement)
                {
                    MoveNext();
                    continue;
                }

                ReadStartTag();
                try
                {
                    if (IsWsRmElement())
                    {
                        ReadOnlySpan<byte> local = _startTag.ElementLocalNameUtf8;
                        if (local.SequenceEqual("AcksTo"u8))
                        {
                            if (seenAcksTo)
                                throw new WsRmException("Duplicate wsrm:AcksTo in CreateSequence.", WsRmFailureKind.InvalidMessage);
                            seenAcksTo = true;
                            acksTo = ParseEndpointAddress();
                        }
                        else if (local.SequenceEqual("Offer"u8))
                        {
                            if (seenOffer)
                                throw new WsRmException("Duplicate wsrm:Offer in CreateSequence.", WsRmFailureKind.InvalidMessage);
                            seenOffer = true;
                            offerId = ParseOfferIdentifier();
                        }
                        else if (local.SequenceEqual("Expires"u8))
                        {
                            if (expires is not null)
                                throw new WsRmException("Duplicate wsrm:Expires in CreateSequence.", WsRmFailureKind.InvalidMessage);
                            expires = ParseIsoDuration(ReadStrictText("Expires"));
                        }
                        else
                        {
                            SkipBody();
                        }
                    }
                    else
                    {
                        SkipBody();
                    }
                }
                finally
                {
                    _ns.PopScope();
                }
            }

            ValidateText(acksTo ?? string.Empty, _limits.MaxIdentifierLength, "AcksTo.Address");
            return new WsRmCreateSequence(acksTo!, offerId, expires);
        }

        private WsRmCreateSequenceResponse ParseCreateSequenceResponseBody()
        {
            string? id = null;
            TimeSpan? expires = null;
            string? acceptAcksTo = null;
            bool seenAccept = false;

            while (_hasCurrent)
            {
                if (_reader.TokenType == XmlTokenType.EndElement)
                {
                    MoveNext();
                    break;
                }

                if (_reader.TokenType != XmlTokenType.StartElement)
                {
                    MoveNext();
                    continue;
                }

                ReadStartTag();
                try
                {
                    if (IsWsRmElement())
                    {
                        ReadOnlySpan<byte> local = _startTag.ElementLocalNameUtf8;
                        if (local.SequenceEqual("Identifier"u8))
                        {
                            if (id is not null)
                                throw new WsRmException("Duplicate wsrm:Identifier in CreateSequenceResponse.", WsRmFailureKind.InvalidMessage);
                            id = ReadStrictText("Identifier");
                        }
                        else if (local.SequenceEqual("Expires"u8))
                        {
                            if (expires is not null)
                                throw new WsRmException("Duplicate wsrm:Expires in CreateSequenceResponse.", WsRmFailureKind.InvalidMessage);
                            expires = ParseIsoDuration(ReadStrictText("Expires"));
                        }
                        else if (local.SequenceEqual("Accept"u8))
                        {
                            if (seenAccept)
                                throw new WsRmException("Duplicate wsrm:Accept in CreateSequenceResponse.", WsRmFailureKind.InvalidMessage);
                            seenAccept = true;
                            acceptAcksTo = ParseAcceptAcksTo();
                        }
                        else
                        {
                            SkipBody();
                        }
                    }
                    else
                    {
                        SkipBody();
                    }
                }
                finally
                {
                    _ns.PopScope();
                }
            }

            ValidateText(id ?? string.Empty, _limits.MaxIdentifierLength, "Identifier");
            return new WsRmCreateSequenceResponse(id!, expires, acceptAcksTo);
        }

        private WsRmSequenceHeader ParseSequenceBody(bool mustUnderstand)
        {
            string? id = null;
            ulong msgNo = 0;
            bool seenMsgNo = false;

            while (_hasCurrent)
            {
                if (_reader.TokenType == XmlTokenType.EndElement)
                {
                    MoveNext();
                    break;
                }

                if (_reader.TokenType != XmlTokenType.StartElement)
                {
                    MoveNext();
                    continue;
                }

                ReadStartTag();
                try
                {
                    if (IsWsRmElement())
                    {
                        ReadOnlySpan<byte> local = _startTag.ElementLocalNameUtf8;
                        if (local.SequenceEqual("Identifier"u8))
                        {
                            if (id is not null)
                                throw new WsRmException("Duplicate wsrm:Identifier in Sequence header.", WsRmFailureKind.InvalidMessage);
                            id = ReadStrictText("Identifier");
                        }
                        else if (local.SequenceEqual("MessageNumber"u8))
                        {
                            if (seenMsgNo)
                                throw new WsRmException("Duplicate wsrm:MessageNumber in Sequence header.", WsRmFailureKind.InvalidMessage);
                            seenMsgNo = true;
                            msgNo = ParseUInt64Strict(ReadStrictText("MessageNumber"));
                            ValidateMessageNumber(msgNo, _limits.MaxMessageNumber);
                        }
                        else
                        {
                            SkipBody();
                        }
                    }
                    else
                    {
                        SkipBody();
                    }
                }
                finally
                {
                    _ns.PopScope();
                }
            }

            ValidateText(id ?? string.Empty, _limits.MaxIdentifierLength, "Identifier");
            ValidateMessageNumber(msgNo, _limits.MaxMessageNumber);
            return new WsRmSequenceHeader(id!, msgNo, mustUnderstand);
        }

        private WsRmSequenceAcknowledgement ParseAcknowledgementBody()
        {
            string? id = null;
            List<WsRmMessageRange>? ranges = null;
            List<ulong>? nacks = null;
            bool final = false;
            bool none = false;

            while (_hasCurrent)
            {
                if (_reader.TokenType == XmlTokenType.EndElement)
                {
                    MoveNext();
                    break;
                }

                if (_reader.TokenType != XmlTokenType.StartElement)
                {
                    MoveNext();
                    continue;
                }

                ReadStartTag();
                try
                {
                    if (IsWsRmElement())
                    {
                        ReadOnlySpan<byte> local = _startTag.ElementLocalNameUtf8;
                        if (local.SequenceEqual("AcknowledgementRange"u8))
                        {
                            ulong lower = _startTag.TryGetAttributeString(default, "Lower"u8, out string? lowerStr)
                                ? ParseUInt64Strict(lowerStr)
                                : 0;
                            ulong upper = _startTag.TryGetAttributeString(default, "Upper"u8, out string? upperStr)
                                ? ParseUInt64Strict(upperStr)
                                : 0;

                            SkipBody();
                            ranges ??= [];
                            if (ranges.Count >= _limits.MaxAcknowledgementRanges)
                                throw new WsRmException(string.Create(CultureInfo.InvariantCulture, $"AcknowledgementRange count exceeds MaxAcknowledgementRanges ({_limits.MaxAcknowledgementRanges})."), WsRmFailureKind.LimitExceeded);
                            ranges.Add(new WsRmMessageRange(lower, upper));
                        }
                        else if (local.SequenceEqual("Identifier"u8))
                        {
                            if (id is not null)
                                throw new WsRmException("Duplicate wsrm:Identifier in SequenceAcknowledgement.", WsRmFailureKind.InvalidMessage);
                            id = ReadStrictText("Identifier");
                        }
                        else if (local.SequenceEqual("Nack"u8))
                        {
                            nacks ??= [];
                            if (nacks.Count >= _limits.MaxNacks)
                                throw new WsRmException(string.Create(CultureInfo.InvariantCulture, $"Nack count exceeds MaxNacks ({_limits.MaxNacks})."), WsRmFailureKind.LimitExceeded);
                            ulong nackNo = ParseUInt64Strict(ReadStrictText("Nack"));
                            ValidateMessageNumber(nackNo, _limits.MaxMessageNumber);
                            nacks.Add(nackNo);
                        }
                        else if (local.SequenceEqual("Final"u8))
                        {
                            if (final)
                                throw new WsRmException("Duplicate wsrm:Final in SequenceAcknowledgement.", WsRmFailureKind.InvalidMessage);
                            final = true;
                            SkipBody();
                        }
                        else if (local.SequenceEqual("None"u8))
                        {
                            if (none)
                                throw new WsRmException("Duplicate wsrm:None in SequenceAcknowledgement.", WsRmFailureKind.InvalidMessage);
                            none = true;
                            SkipBody();
                        }
                        else
                        {
                            SkipBody();
                        }
                    }
                    else
                    {
                        SkipBody();
                    }
                }
                finally
                {
                    _ns.PopScope();
                }
            }

            ValidateText(id ?? string.Empty, _limits.MaxIdentifierLength, "Identifier");
            if (none && (ranges is { Count: > 0 } || nacks is { Count: > 0 }))
                throw new WsRmException("SequenceAcknowledgement cannot combine <None/> with AcknowledgementRange or Nack elements.", WsRmFailureKind.InvalidMessage);
            IReadOnlyList<WsRmMessageRange> rangeArr = ranges is null ? [] : ranges.ToArray();
            WsRmSequenceManager.ValidateRanges(rangeArr, _limits);
            return new WsRmSequenceAcknowledgement(id!, rangeArr, nacks is null ? [] : nacks.ToArray(), final, none);
        }

        private WsRmAckRequested ParseAckRequestedBody(bool mustUnderstand)
        {
            string? id = null;
            while (_hasCurrent)
            {
                if (_reader.TokenType == XmlTokenType.EndElement)
                {
                    MoveNext();
                    break;
                }

                if (_reader.TokenType != XmlTokenType.StartElement)
                {
                    MoveNext();
                    continue;
                }

                ReadStartTag();
                try
                {
                    if (IsWsRmElement() && _startTag.ElementLocalNameUtf8.SequenceEqual("Identifier"u8))
                    {
                        if (id is not null)
                            throw new WsRmException("Duplicate wsrm:Identifier in AckRequested.", WsRmFailureKind.InvalidMessage);
                        id = ReadStrictText("Identifier");
                    }
                    else
                    {
                        SkipBody();
                    }
                }
                finally
                {
                    _ns.PopScope();
                }
            }

            ValidateText(id ?? string.Empty, _limits.MaxIdentifierLength, "Identifier");
            return new WsRmAckRequested(id!, mustUnderstand);
        }

        private WsRmCloseSequence ParseCloseBody()
        {
            (string id, ulong? last) = ParseIdAndOptionalLast();
            return new WsRmCloseSequence(id, last);
        }

        private WsRmTerminateSequence ParseTerminateBody()
        {
            (string id, ulong? last) = ParseIdAndOptionalLast();
            return new WsRmTerminateSequence(id, last);
        }

        private (string Id, ulong? LastMsgNumber) ParseIdAndOptionalLast()
        {
            string? id = null;
            ulong? last = null;
            while (_hasCurrent)
            {
                if (_reader.TokenType == XmlTokenType.EndElement)
                {
                    MoveNext();
                    break;
                }

                if (_reader.TokenType != XmlTokenType.StartElement)
                {
                    MoveNext();
                    continue;
                }

                ReadStartTag();
                try
                {
                    if (IsWsRmElement())
                    {
                        ReadOnlySpan<byte> local = _startTag.ElementLocalNameUtf8;
                        if (local.SequenceEqual("Identifier"u8))
                        {
                            if (id is not null)
                                throw new WsRmException("Duplicate wsrm:Identifier in WS-RM sequence lifecycle message.", WsRmFailureKind.InvalidMessage);
                            id = ReadStrictText("Identifier");
                        }
                        else if (local.SequenceEqual("LastMsgNumber"u8))
                        {
                            if (last is not null)
                                throw new WsRmException("Duplicate wsrm:LastMsgNumber in WS-RM sequence lifecycle message.", WsRmFailureKind.InvalidMessage);
                            ulong num = ParseUInt64Strict(ReadStrictText("LastMsgNumber"));
                            ValidateMessageNumber(num, _limits.MaxMessageNumber);
                            last = num;
                        }
                        else
                        {
                            SkipBody();
                        }
                    }
                    else
                    {
                        SkipBody();
                    }
                }
                finally
                {
                    _ns.PopScope();
                }
            }

            ValidateText(id ?? string.Empty, _limits.MaxIdentifierLength, "Identifier");
            return (id!, last);
        }

        private string? ParseEndpointAddress()
        {
            string? address = null;
            bool seenAddress = false;
            while (_hasCurrent)
            {
                if (_reader.TokenType == XmlTokenType.EndElement)
                {
                    MoveNext();
                    break;
                }

                if (_reader.TokenType != XmlTokenType.StartElement)
                {
                    MoveNext();
                    continue;
                }

                ReadStartTag();
                try
                {
                    if (IsWsaElement() && _startTag.ElementLocalNameUtf8.SequenceEqual("Address"u8))
                    {
                        if (seenAddress)
                            throw new WsRmException("Duplicate wsa:Address in endpoint reference.", WsRmFailureKind.InvalidMessage);
                        seenAddress = true;
                        address = ReadStrictText("Address");
                    }
                    else
                    {
                        SkipBody();
                    }
                }
                finally
                {
                    _ns.PopScope();
                }
            }

            return address;
        }

        private string? ParseOfferIdentifier()
        {
            string? id = null;
            bool seenId = false;
            while (_hasCurrent)
            {
                if (_reader.TokenType == XmlTokenType.EndElement)
                {
                    MoveNext();
                    break;
                }

                if (_reader.TokenType != XmlTokenType.StartElement)
                {
                    MoveNext();
                    continue;
                }

                ReadStartTag();
                try
                {
                    if (IsWsRmElement() && _startTag.ElementLocalNameUtf8.SequenceEqual("Identifier"u8))
                    {
                        if (seenId)
                            throw new WsRmException("Duplicate wsrm:Identifier in Offer.", WsRmFailureKind.InvalidMessage);
                        seenId = true;
                        id = ReadStrictText("Identifier");
                    }
                    else
                    {
                        SkipBody();
                    }
                }
                finally
                {
                    _ns.PopScope();
                }
            }

            return id;
        }

        private string? ParseAcceptAcksTo()
        {
            string? address = null;
            bool seenAcksTo = false;
            while (_hasCurrent)
            {
                if (_reader.TokenType == XmlTokenType.EndElement)
                {
                    MoveNext();
                    break;
                }

                if (_reader.TokenType != XmlTokenType.StartElement)
                {
                    MoveNext();
                    continue;
                }

                ReadStartTag();
                try
                {
                    if (IsWsRmElement() && _startTag.ElementLocalNameUtf8.SequenceEqual("AcksTo"u8))
                    {
                        if (seenAcksTo)
                            throw new WsRmException("Duplicate wsrm:AcksTo in Accept.", WsRmFailureKind.InvalidMessage);
                        seenAcksTo = true;
                        address = ParseEndpointAddress();
                    }
                    else
                    {
                        SkipBody();
                    }
                }
                finally
                {
                    _ns.PopScope();
                }
            }

            return address;
        }

        private string ReadStrictText(string fieldName)
        {
            StringBuilder? sb = null;
            string? single = null;
            int totalLength = 0;

            while (_hasCurrent)
            {
                XmlTokenType token = _reader.TokenType;
                if (token == XmlTokenType.EndElement)
                {
                    MoveNext();
                    break;
                }

                if (token == XmlTokenType.Comment)
                    throw new WsRmException($"Comments are not permitted inside WS-RM '{fieldName}'.", WsRmFailureKind.InvalidMessage);

                if (token is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
                {
                    string chunk = _reader.GetString();
                    totalLength += chunk.Length;
                    if (totalLength > _limits.MaxIdentifierLength)
                        throw new WsRmException($"WS-RM field '{fieldName}' exceeds MaxIdentifierLength.", WsRmFailureKind.LimitExceeded);

                    if (sb is not null)
                        sb.Append(chunk);
                    else if (single is null)
                        single = chunk;
                    else
                    {
                        sb = new StringBuilder(single.Length + chunk.Length);
                        sb.Append(single);
                        sb.Append(chunk);
                    }

                    MoveNext();
                }
                else if (token == XmlTokenType.StartElement)
                {
                    throw new WsRmException($"Unexpected child element inside WS-RM '{fieldName}'.", WsRmFailureKind.InvalidMessage);
                }
                else
                {
                    MoveNext();
                }
            }

            return (sb?.ToString() ?? single ?? string.Empty).Trim();
        }

        private static ulong ParseUInt64Strict(string text)
        {
            if (string.IsNullOrEmpty(text) || !ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong value))
                throw new WsRmException("Invalid WS-RM unsigned integer.", WsRmFailureKind.InvalidMessage);
            return value;
        }

        private void ReadStartTag(bool checkDuplicateExpandedAttributes = true)
        {
            try
            {
                bool ok = _startTag.TryReadStartTag(ref _reader, _ns, stageNamespaceDeclarations: false, checkDuplicateExpandedAttributes);
                _hasCurrent = ok;
                if (!ok)
                    throw new WsRmException("Unexpected end of WS-RM XML element.", WsRmFailureKind.InvalidMessage);
            }
            catch (WsRmException)
            {
                throw;
            }
            catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
            {
                throw new WsRmException("DTD declarations are prohibited in WS-RM headers.", WsRmFailureKind.DtdProhibited, ex);
            }
            catch (XmlProcessingException ex) when (ex.FailureKind is XmlProcessingFailureKind.MaxDepthExceeded or XmlProcessingFailureKind.MaxSizeExceeded or XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded)
            {
                throw new WsRmException("WS-RM header exceeded configured XML limits.", WsRmFailureKind.LimitExceeded, ex);
            }
            catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException)
            {
                throw new WsRmException("Malformed WS-RM XML header.", WsRmFailureKind.InvalidMessage, ex);
            }
        }

        private void SkipBody()
        {
            int depth = 1;
            while (depth > 0 && _hasCurrent)
            {
                if (_reader.TokenType == XmlTokenType.StartElement)
                    depth++;
                else if (_reader.TokenType == XmlTokenType.EndElement)
                    depth--;
                MoveNext();
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private readonly bool IsWsRmElement() =>
            _startTag.ElementNamespaceUriUtf8.SequenceEqual(WsRmNsUtf8);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private readonly bool IsWsaElement() =>
            _startTag.ElementNamespaceUriUtf8.SequenceEqual(WsaNsUtf8);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private readonly bool IsSoapElement()
        {
            ReadOnlySpan<byte> uri = _startTag.ElementNamespaceUriUtf8;
            return uri.SequenceEqual(Soap11NsUtf8) || uri.SequenceEqual(Soap12NsUtf8);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool MoveNext()
        {
            try
            {
                _hasCurrent = _reader.Read();
                return _hasCurrent;
            }
            catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
            {
                throw new WsRmException("DTD declarations are prohibited in WS-RM headers.", WsRmFailureKind.DtdProhibited, ex);
            }
            catch (XmlProcessingException ex) when (ex.FailureKind is XmlProcessingFailureKind.MaxDepthExceeded or XmlProcessingFailureKind.MaxSizeExceeded or XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded)
            {
                throw new WsRmException("WS-RM header exceeded configured XML limits.", WsRmFailureKind.LimitExceeded, ex);
            }
            catch (Exception ex) when (ex is XmlProcessingException or FormatException)
            {
                throw new WsRmException("Malformed WS-RM XML header.", WsRmFailureKind.InvalidMessage, ex);
            }
        }
    }
}
