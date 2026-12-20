using System.Runtime.InteropServices;

namespace System.Text.Xml.ReliableMessaging;

/// <summary>Selects the OASIS WS-ReliableMessaging specification version.</summary>
public enum WsRmVersion
{
    /// <summary>WS-ReliableMessaging 1.1.</summary>
    Version11 = 1,

    /// <summary>WS-ReliableMessaging 1.2.</summary>
    Version12 = 2,
}

/// <summary>Protocol namespace and action constants for WS-ReliableMessaging 1.1 and 1.2.</summary>
public static class WsRmProtocol
{
    /// <summary>The shared WS-RM 1.1/1.2 XML namespace URI.</summary>
    public const string Namespace = "http://docs.oasis-open.org/ws-rx/wsrm/200702";

    /// <summary>The WS-Addressing 1.0 XML namespace URI.</summary>
    public const string AddressingNamespace = "http://www.w3.org/2005/08/addressing";

    /// <summary>The SOAP 1.1 envelope XML namespace URI.</summary>
    public const string Soap11Namespace = "http://schemas.xmlsoap.org/soap/envelope/";

    /// <summary>The SOAP 1.2 envelope XML namespace URI.</summary>
    public const string Soap12Namespace = "http://www.w3.org/2003/05/soap-envelope";

    /// <summary>The CreateSequence WS-Addressing action URI.</summary>
    public const string CreateSequenceAction = "http://docs.oasis-open.org/ws-rx/wsrm/200702/CreateSequence";

    /// <summary>The CreateSequenceResponse WS-Addressing action URI.</summary>
    public const string CreateSequenceResponseAction = "http://docs.oasis-open.org/ws-rx/wsrm/200702/CreateSequenceResponse";

    /// <summary>The CloseSequence WS-Addressing action URI.</summary>
    public const string CloseSequenceAction = "http://docs.oasis-open.org/ws-rx/wsrm/200702/CloseSequence";

    /// <summary>The CloseSequenceResponse WS-Addressing action URI.</summary>
    public const string CloseSequenceResponseAction = "http://docs.oasis-open.org/ws-rx/wsrm/200702/CloseSequenceResponse";

    /// <summary>The TerminateSequence WS-Addressing action URI.</summary>
    public const string TerminateSequenceAction = "http://docs.oasis-open.org/ws-rx/wsrm/200702/TerminateSequence";

    /// <summary>The TerminateSequenceResponse WS-Addressing action URI.</summary>
    public const string TerminateSequenceResponseAction = "http://docs.oasis-open.org/ws-rx/wsrm/200702/TerminateSequenceResponse";

    /// <summary>The SequenceAcknowledgement WS-Addressing action URI.</summary>
    public const string SequenceAcknowledgementAction = "http://docs.oasis-open.org/ws-rx/wsrm/200702/SequenceAcknowledgement";

    /// <summary>The AckRequested WS-Addressing action URI.</summary>
    public const string AckRequestedAction = "http://docs.oasis-open.org/ws-rx/wsrm/200702/AckRequested";
}

/// <summary>Categorizes failures raised by WS-ReliableMessaging codec and state-machine operations.</summary>
public enum WsRmFailureKind
{
    /// <summary>No specific failure kind.</summary>
    None = 0,

    /// <summary>Malformed XML or invalid WS-RM message structure.</summary>
    InvalidMessage = 1,

    /// <summary>A DTD declaration or entity expansion attempt was rejected.</summary>
    DtdProhibited = 2,

    /// <summary>A configured byte, depth, sequence, range, Nack, or identifier cap was exceeded.</summary>
    LimitExceeded = 3,

    /// <summary>The referenced sequence identifier is unknown.</summary>
    SequenceNotFound = 4,

    /// <summary>The sequence is closed and cannot accept new messages.</summary>
    SequenceClosed = 5,

    /// <summary>The sequence has been terminated.</summary>
    SequenceTerminated = 6,

    /// <summary>A sequence with the same identifier already exists.</summary>
    DuplicateSequence = 7,

    /// <summary>A message number was zero, exceeded <see cref="WsRmLimits.MaxMessageNumber"/>, or would overflow <see cref="ulong"/>.</summary>
    MessageNumberOverflow = 8,

    /// <summary>The message number fell outside the bounded out-of-order receive window.</summary>
    WindowExceeded = 9,

    /// <summary>An acknowledgement range was inverted, zero-based, overlapping, or unsorted.</summary>
    InvalidRange = 10,
}

/// <summary>Exception thrown when WS-ReliableMessaging header parsing, serialization, or sequence tracking fails.</summary>
public sealed class WsRmException : InvalidOperationException
{
    /// <summary>Initializes a new <see cref="WsRmException"/>.</summary>
    public WsRmException(
        string message,
        WsRmFailureKind failureKind = WsRmFailureKind.None,
        Exception? innerException = null)
        : base(message, innerException)
    {
        FailureKind = failureKind;
    }

    /// <summary>Gets the failure category.</summary>
    public WsRmFailureKind FailureKind { get; }
}

/// <summary>Security and DoS-prevention limits enforced by <see cref="WsRmHeaderCodec"/> and <see cref="WsRmSequenceManager"/>.</summary>
public sealed class WsRmLimits
{
    /// <summary>Gets the shared default limits instance.</summary>
    public static WsRmLimits Default { get; } = new();

    /// <summary>Gets or sets the maximum header payload size in UTF-8 bytes (default 256 KiB).</summary>
    public int MaxHeaderBytes { get; set; } = 256 * 1024;

    /// <summary>Gets or sets the maximum XML element nesting depth (default 32).</summary>
    public int MaxXmlDepth { get; set; } = 32;

    /// <summary>Gets or sets the maximum attributes permitted per start tag (default 32).</summary>
    public int MaxXmlAttributes { get; set; } = 32;

    /// <summary>Gets or sets the maximum sequence identifier or endpoint address length in characters (default 512).</summary>
    public int MaxIdentifierLength { get; set; } = 512;

    /// <summary>Gets or sets the maximum number of concurrently active sequences (default 1,024).</summary>
    public int MaxActiveSequences { get; set; } = 1_024;

    /// <summary>Gets or sets the maximum out-of-order gap window size per sequence (default 1,024).</summary>
    public int MaxWindowSize { get; set; } = 1_024;

    /// <summary>Gets or sets the maximum permitted message number before overflow refusal (default 1,000,000,000).</summary>
    public ulong MaxMessageNumber { get; set; } = 1_000_000_000UL;

    /// <summary>Gets or sets the maximum <c>AcknowledgementRange</c> elements per acknowledgement (default 256).</summary>
    public int MaxAcknowledgementRanges { get; set; } = 256;

    /// <summary>Gets or sets the maximum <c>Nack</c> elements per acknowledgement (default 256).</summary>
    public int MaxNacks { get; set; } = 256;

    internal WsRmLimits ValidateAndClone()
    {
        if (MaxHeaderBytes <= 0 || MaxXmlDepth <= 0 || MaxXmlAttributes <= 0 || MaxIdentifierLength <= 0 ||
            MaxActiveSequences <= 0 || MaxWindowSize <= 0 || MaxAcknowledgementRanges <= 0 || MaxNacks <= 0)
        {
            throw new WsRmException("WsRmLimits values must all be positive.", WsRmFailureKind.LimitExceeded);
        }

        if (MaxMessageNumber == 0 || MaxMessageNumber == ulong.MaxValue)
            throw new WsRmException("MaxMessageNumber must be between 1 and ulong.MaxValue - 1.", WsRmFailureKind.MessageNumberOverflow);

        return new WsRmLimits
        {
            MaxHeaderBytes = MaxHeaderBytes,
            MaxXmlDepth = MaxXmlDepth,
            MaxXmlAttributes = MaxXmlAttributes,
            MaxIdentifierLength = MaxIdentifierLength,
            MaxActiveSequences = MaxActiveSequences,
            MaxWindowSize = MaxWindowSize,
            MaxMessageNumber = MaxMessageNumber,
            MaxAcknowledgementRanges = MaxAcknowledgementRanges,
            MaxNacks = MaxNacks,
        };
    }
}

/// <summary>Inclusive WS-RM <c>AcknowledgementRange</c> interval (<c>Lower &gt;= 1</c>, <c>Upper &gt;= Lower</c>).</summary>
[StructLayout(LayoutKind.Auto)]
public readonly record struct WsRmMessageRange
{
    /// <summary>Initializes a new <see cref="WsRmMessageRange"/>.</summary>
    public WsRmMessageRange(ulong lower, ulong upper)
    {
        if (lower == 0 || upper < lower || upper == ulong.MaxValue)
            throw new WsRmException("AcknowledgementRange bounds must satisfy 1 <= Lower <= Upper < ulong.MaxValue.", WsRmFailureKind.InvalidRange);

        Lower = lower;
        Upper = upper;
    }

    /// <summary>Gets the inclusive lower bound message number.</summary>
    public ulong Lower { get; }

    /// <summary>Gets the inclusive upper bound message number.</summary>
    public ulong Upper { get; }
}

/// <summary>Represents a WS-RM <c>CreateSequence</c> request element.</summary>
public sealed record WsRmCreateSequence(string AcksToAddress, string? OfferIdentifier = null, TimeSpan? Expires = null);

/// <summary>Represents a WS-RM <c>CreateSequenceResponse</c> element.</summary>
public sealed record WsRmCreateSequenceResponse(string Identifier, TimeSpan? Expires = null, string? AcceptAcksToAddress = null);

/// <summary>Represents a WS-RM <c>Sequence</c> SOAP header block.</summary>
public sealed record WsRmSequenceHeader
{
    /// <summary>Initializes a new <see cref="WsRmSequenceHeader"/>.</summary>
    public WsRmSequenceHeader(string identifier, ulong messageNumber, bool mustUnderstand = true)
    {
        ArgumentException.ThrowIfNullOrEmpty(identifier);
        if (messageNumber == 0 || messageNumber == ulong.MaxValue)
            throw new WsRmException("MessageNumber must be between 1 and ulong.MaxValue - 1.", WsRmFailureKind.MessageNumberOverflow);

        Identifier = identifier;
        MessageNumber = messageNumber;
        MustUnderstand = mustUnderstand;
    }

    /// <summary>Gets the WS-RM sequence identifier URI.</summary>
    public string Identifier { get; }

    /// <summary>Gets the one-based sequence message number.</summary>
    public ulong MessageNumber { get; }

    /// <summary>Gets whether SOAP <c>mustUnderstand</c> should be emitted on the header.</summary>
    public bool MustUnderstand { get; }
}

/// <summary>Represents a WS-RM <c>SequenceAcknowledgement</c> header block.</summary>
public sealed record WsRmSequenceAcknowledgement(
    string Identifier,
    IReadOnlyList<WsRmMessageRange> AcknowledgementRanges,
    IReadOnlyList<ulong> Nacks,
    bool Final = false,
    bool None = false);

/// <summary>Represents a WS-RM <c>AckRequested</c> header block.</summary>
public sealed record WsRmAckRequested(string Identifier, bool MustUnderstand = true);

/// <summary>Represents a WS-RM <c>CloseSequence</c> request element.</summary>
public sealed record WsRmCloseSequence(string Identifier, ulong? LastMessageNumber = null);

/// <summary>Represents a WS-RM <c>TerminateSequence</c> request element.</summary>
public sealed record WsRmTerminateSequence(string Identifier, ulong? LastMessageNumber = null);

/// <summary>Aggregated bundle of WS-RM headers parsed from a standalone WS-RM fragment or SOAP header.</summary>
public sealed record WsRmHeaderSet(
    WsRmCreateSequence? CreateSequence = null,
    WsRmCreateSequenceResponse? CreateSequenceResponse = null,
    WsRmSequenceHeader? Sequence = null,
    IReadOnlyList<WsRmSequenceAcknowledgement>? SequenceAcknowledgements = null,
    WsRmAckRequested? AckRequested = null,
    WsRmCloseSequence? CloseSequence = null,
    WsRmTerminateSequence? TerminateSequence = null);
