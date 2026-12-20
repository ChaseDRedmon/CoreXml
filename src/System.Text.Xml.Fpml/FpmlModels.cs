namespace System.Text.Xml.Fpml;

/// <summary>Represents an FpML message header (<c>header</c>).</summary>
public sealed record FpmlHeader(
    string? MessageId,
    string? MessageIdScheme,
    string? SentBy,
    string? SendTo,
    string? CreationTimestamp,
    string? CorrelationId = null,
    string? ConversationId = null);

/// <summary>Represents an FpML party element.</summary>
public sealed record FpmlParty(
    string Id,
    string? PartyId,
    string? PartyIdScheme,
    string? PartyName);

/// <summary>Represents an exact monetary notional preserving raw lexical text and <see cref="decimal"/> value (zero binary float/double rounding).</summary>
public sealed record FpmlNotional(
    string? Currency,
    string RawAmount,
    decimal? Amount);

/// <summary>Represents a party trade identifier inside <c>tradeHeader</c>.</summary>
public sealed record FpmlPartyTradeIdentifier(
    string? PartyReferenceHref,
    string? TradeId,
    string? TradeIdScheme);

/// <summary>Represents an interest-rate swap stream (<c>swapStream</c>).</summary>
public sealed record FpmlSwapLeg(
    string? Id,
    string? PayerPartyHref,
    string? ReceiverPartyHref,
    FpmlNotional? Notional,
    string? RawFixedRate,
    decimal? FixedRate,
    string? FloatingRateIndex,
    string? EffectiveDate,
    string? TerminationDate);

/// <summary>Represents a single FpML trade.</summary>
public sealed record FpmlTrade(
    string? Id,
    string? TradeDate,
    IReadOnlyList<FpmlPartyTradeIdentifier> PartyTradeIdentifiers,
    string? ProductType,
    FpmlNotional? Notional,
    string? EffectiveDate,
    string? TerminationDate,
    IReadOnlyList<FpmlSwapLeg> SwapStreams);

/// <summary>Represents a parsed FpML 5.13/5.14 message envelope.</summary>
public sealed class FpmlMessage
{
    /// <summary>Gets the root message local name (for example, <c>dataDocument</c> or <c>requestConfirmation</c>).</summary>
    public string MessageType { get; }

    /// <summary>Gets the FpML namespace URI of the message root.</summary>
    public string NamespaceUri { get; }

    /// <summary>Gets the parsed FpML specification version.</summary>
    public FpmlVersion Version { get; }

    /// <summary>Gets the raw <c>fpmlVersion</c> attribute value.</summary>
    public string? RawVersion { get; }

    /// <summary>Gets the parsed message header, if present.</summary>
    public FpmlHeader? Header { get; }

    /// <summary>Gets the declared parties in document order.</summary>
    public IReadOnlyList<FpmlParty> Parties { get; }

    /// <summary>Gets the declared trades in document order.</summary>
    public IReadOnlyList<FpmlTrade> Trades { get; }

    /// <summary>Initializes a new <see cref="FpmlMessage"/>.</summary>
    public FpmlMessage(
        string messageType,
        string namespaceUri,
        FpmlVersion version,
        string? rawVersion,
        FpmlHeader? header,
        IReadOnlyList<FpmlParty> parties,
        IReadOnlyList<FpmlTrade> trades)
    {
        MessageType = messageType ?? throw new ArgumentNullException(nameof(messageType));
        NamespaceUri = namespaceUri ?? throw new ArgumentNullException(nameof(namespaceUri));
        Version = version;
        RawVersion = rawVersion;
        Header = header;
        Parties = parties ?? throw new ArgumentNullException(nameof(parties));
        Trades = trades ?? throw new ArgumentNullException(nameof(trades));
    }
}
