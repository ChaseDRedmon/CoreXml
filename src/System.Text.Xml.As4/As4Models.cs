namespace System.Text.Xml.As4;

/// <summary>Represents an ebMS 3.0 <c>eb:PartyId</c> element.</summary>
/// <param name="Value">Party identifier text value.</param>
/// <param name="Type">Optional <c>type</c> attribute URI.</param>
public sealed record EbMs3PartyId(string Value, string? Type = null);

/// <summary>Represents an ebMS 3.0 <c>eb:From</c> or <c>eb:To</c> party element.</summary>
/// <param name="PartyIds">One or more party identifiers.</param>
/// <param name="Role">Party role URI.</param>
public sealed record EbMs3Party(IReadOnlyList<EbMs3PartyId> PartyIds, string Role);

/// <summary>Represents an ebMS 3.0 <c>eb:PartyInfo</c> element.</summary>
/// <param name="From">Sending party.</param>
/// <param name="To">Receiving party.</param>
public sealed record EbMs3PartyInfo(EbMs3Party From, EbMs3Party To);

/// <summary>Represents an ebMS 3.0 <c>eb:AgreementRef</c> element.</summary>
/// <param name="Value">Agreement identifier text value.</param>
/// <param name="Type">Optional <c>type</c> attribute.</param>
/// <param name="PMode">Optional <c>pmode</c> attribute.</param>
public sealed record EbMs3AgreementRef(string Value, string? Type = null, string? PMode = null);

/// <summary>Represents an ebMS 3.0 <c>eb:Service</c> element.</summary>
/// <param name="Value">Service name/URI text value.</param>
/// <param name="Type">Optional <c>type</c> attribute.</param>
public sealed record EbMs3Service(string Value, string? Type = null);

/// <summary>Represents an ebMS 3.0 <c>eb:CollaborationInfo</c> element.</summary>
/// <param name="Service">Target business service.</param>
/// <param name="Action">Target business action.</param>
/// <param name="ConversationId">Conversation identifier.</param>
/// <param name="AgreementRef">Optional agreement reference.</param>
public sealed record EbMs3CollaborationInfo(
    EbMs3Service Service,
    string Action,
    string ConversationId,
    EbMs3AgreementRef? AgreementRef = null);

/// <summary>Represents an ebMS 3.0 <c>eb:Property</c> element inside <c>MessageProperties</c> or <c>PartProperties</c>.</summary>
/// <param name="Name">Required <c>name</c> attribute.</param>
/// <param name="Value">Property text value.</param>
/// <param name="Type">Optional <c>type</c> attribute.</param>
public sealed record EbMs3Property(string Name, string Value, string? Type = null);

/// <summary>Represents an ebMS 3.0 <c>eb:PartInfo</c> element inside <c>eb:PayloadInfo</c>.</summary>
/// <param name="Href">Optional <c>href</c> URI (typically <c>cid:...</c>; omitted when referencing the SOAP body).</param>
/// <param name="PartProperties">Optional part properties (such as <c>MimeType</c> and <c>CompressionType</c>).</param>
public sealed record EbMs3PartInfo(string? Href, IReadOnlyList<EbMs3Property>? PartProperties = null);

/// <summary>Represents an ebMS 3.0 <c>eb:MessageInfo</c> element.</summary>
/// <param name="Timestamp">Message creation UTC timestamp.</param>
/// <param name="MessageId">Globally unique message identifier.</param>
/// <param name="RefToMessageId">Optional identifier of the correlated message.</param>
public sealed record EbMs3MessageInfo(DateTimeOffset Timestamp, string MessageId, string? RefToMessageId = null);

/// <summary>Represents an ebMS 3.0 <c>eb:UserMessage</c> header unit.</summary>
/// <param name="MessageInfo">Message identity and timestamp metadata.</param>
/// <param name="PartyInfo">From/To party metadata.</param>
/// <param name="CollaborationInfo">Service/Action/Conversation/Agreement metadata.</param>
/// <param name="MessageProperties">Optional message-level properties.</param>
/// <param name="PayloadInfo">Optional payload part descriptors.</param>
/// <param name="Mpc">Optional Message Partition Channel URI attribute.</param>
public sealed record EbMs3UserMessage(
    EbMs3MessageInfo MessageInfo,
    EbMs3PartyInfo PartyInfo,
    EbMs3CollaborationInfo CollaborationInfo,
    IReadOnlyList<EbMs3Property>? MessageProperties = null,
    IReadOnlyList<EbMs3PartInfo>? PayloadInfo = null,
    string? Mpc = null);

/// <summary>Represents an ebMS 3.0 <c>eb:PullRequest</c> signal element.</summary>
/// <param name="Mpc">Optional Message Partition Channel URI attribute.</param>
public sealed record EbMs3PullRequest(string? Mpc = null);

/// <summary>Represents an ebMS 3.0 <c>eb:Error</c> signal element.</summary>
/// <param name="ErrorCode">Required <c>errorCode</c> attribute.</param>
/// <param name="Severity">Required <c>severity</c> attribute (e.g., <c>failure</c> or <c>warning</c>).</param>
/// <param name="ShortDescription">Optional <c>eb:ShortDescription</c> element.</param>
/// <param name="Description">Optional <c>eb:Description</c> element.</param>
/// <param name="RefToMessageInError">Optional <c>refToMessageInError</c> attribute.</param>
/// <param name="Category">Optional <c>category</c> attribute.</param>
/// <param name="Origin">Optional <c>origin</c> attribute.</param>
/// <param name="DescriptionLanguage">Optional <c>xml:lang</c> attribute on <c>eb:Description</c>.</param>
public sealed record EbMs3Error(
    string ErrorCode,
    string Severity,
    string? ShortDescription = null,
    string? Description = null,
    string? RefToMessageInError = null,
    string? Category = null,
    string? Origin = null,
    string? DescriptionLanguage = null);

/// <summary>Represents a single <c>ebbp:MessagePartNRInformation/ds:Reference</c> digest entry inside an AS4 NRR receipt.</summary>
/// <param name="Uri">Exact <c>ds:Reference/@URI</c> value.</param>
/// <param name="DigestMethodAlgorithm">Exact <c>ds:DigestMethod/@Algorithm</c> URI.</param>
/// <param name="DigestValueBase64">Base64-encoded <c>ds:DigestValue</c>.</param>
/// <param name="TransformAlgorithms">Optional ordered <c>ds:Transform/@Algorithm</c> URIs.</param>
/// <param name="InclusiveNamespacesPrefixList">Optional Exclusive C14N <c>InclusiveNamespaces/@PrefixList</c> token string.</param>
public sealed record EbMs3NonRepudiationReference(
    string Uri,
    string DigestMethodAlgorithm,
    string DigestValueBase64,
    IReadOnlyList<string>? TransformAlgorithms = null,
    string? InclusiveNamespacesPrefixList = null);

/// <summary>Represents an ebMS 3.0 <c>eb:Receipt</c> carrying <c>ebbp:NonRepudiationInformation</c>.</summary>
/// <param name="References">One or more verified <c>ds:Reference</c> entries.</param>
public sealed record EbMs3Receipt(IReadOnlyList<EbMs3NonRepudiationReference> References);

/// <summary>Represents an ebMS 3.0 <c>eb:SignalMessage</c> header unit.</summary>
/// <param name="MessageInfo">Signal message identity and timestamp metadata.</param>
/// <param name="Receipt">Optional NRR receipt payload.</param>
/// <param name="PullRequest">Optional pull request signal.</param>
/// <param name="Errors">Optional error signal entries.</param>
public sealed record EbMs3SignalMessage(
    EbMs3MessageInfo MessageInfo,
    EbMs3Receipt? Receipt = null,
    EbMs3PullRequest? PullRequest = null,
    IReadOnlyList<EbMs3Error>? Errors = null);

/// <summary>Represents an ebMS 3.0 <c>eb:Messaging</c> SOAP header block containing exactly one <c>UserMessage</c> or <c>SignalMessage</c>.</summary>
/// <param name="UserMessage">User message payload header, if present.</param>
/// <param name="SignalMessage">Signal message payload header, if present.</param>
/// <param name="WsuId">Optional <c>wsu:Id</c> identifier attribute emitted on <c>eb:Messaging</c>.</param>
public sealed record EbMs3Messaging(
    EbMs3UserMessage? UserMessage = null,
    EbMs3SignalMessage? SignalMessage = null,
    string? WsuId = null);
