using System.Collections.Frozen;

namespace System.Text.Xml.Iso20022;

/// <summary>Supported ISO 20022 document message families.</summary>
public enum Iso20022MessageFamily
{
    /// <summary>Unknown or unsupported message family.</summary>
    Unknown = 0,

    /// <summary>Payment initiation messages (<c>pain.*</c>).</summary>
    Pain = 1,

    /// <summary>Payments clearing and settlement messages (<c>pacs.*</c>).</summary>
    Pacs = 2,

    /// <summary>Cash management messages (<c>camt.*</c>).</summary>
    Camt = 3,

    /// <summary>Securities settlement messages (<c>sese.*</c>).</summary>
    Sese = 4,

    /// <summary>Securities events messages (<c>seev.*</c>).</summary>
    Seev = 5,
}

/// <summary>Well-known ISO 20022 namespace URIs, element names, and security constants.</summary>
public static class Iso20022Constants
{
    /// <summary>ISO 20022 namespace URI prefix.</summary>
    public const string NamespacePrefix = "urn:iso:std:iso:20022:tech:xsd:";

    /// <summary>Business Application Header v02 (<c>head.001.001.02</c>) namespace URI.</summary>
    public const string Head001V02Namespace = "urn:iso:std:iso:20022:tech:xsd:head.001.001.02";

    /// <summary>Business Application Header v03 (<c>head.001.001.03</c>) namespace URI.</summary>
    public const string Head001V03Namespace = "urn:iso:std:iso:20022:tech:xsd:head.001.001.03";

    /// <summary>Business Application Header v04 (<c>head.001.001.04</c>) namespace URI.</summary>
    public const string Head001V04Namespace = "urn:iso:std:iso:20022:tech:xsd:head.001.001.04";

    /// <summary>Default local name for the ISO 20022 Business Message envelope root element.</summary>
    public const string DefaultEnvelopeRootName = "BusinessMessage";

    /// <summary>Local name of the Business Application Header element.</summary>
    public const string AppHdrElementName = "AppHdr";

    /// <summary>Local name of the ISO 20022 Document element.</summary>
    public const string DocumentElementName = "Document";

    /// <summary>XMLDSig namespace URI.</summary>
    public const string XmlDsigNamespace = "http://www.w3.org/2000/09/xmldsig#";

    /// <summary>Default critical element local names where comments and processing instructions are prohibited.</summary>
    public static FrozenSet<string> DefaultCriticalElements { get; } = new[]
    {
        "BizMsgIdr",
        "MsgDefIdr",
        "BizSvc",
        "CreDt",
        "BICFI",
        "BIC",
        "Ccy",
        "InstdAmt",
        "IntrBkSttlmAmt",
        "Amt",
        "EqvtAmt",
        "CtrlSum",
        "IBAN",
        "Id",
        "EndToEndId",
        "TxId",
        "UETR",
        "InstrId",
        "MsgId",
        "NbOfTxs",
        "SttlmDt",
        "CreDtTm",
        "ReqdExctnDt",
        "ChrgBr",
        "LEI",
        "MmbId",
        "Cd",
        "Prtry",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Determines whether <paramref name="namespaceUri"/> is a supported <c>head.001</c> BAH namespace.</summary>
    public static bool TryGetAppHdrVersion(string? namespaceUri, out string version)
    {
        switch (namespaceUri)
        {
            case Head001V02Namespace:
                version = "02";
                return true;
            case Head001V03Namespace:
                version = "03";
                return true;
            case Head001V04Namespace:
                version = "04";
                return true;
            default:
                version = string.Empty;
                return false;
        }
    }

    /// <summary>Parses a supported ISO 20022 <c>&lt;Document&gt;</c> namespace URI into its family and message definition identifier.</summary>
    public static bool TryParseDocumentNamespace(
        string? namespaceUri,
        out Iso20022MessageFamily family,
        out string messageDefinitionId)
    {
        family = Iso20022MessageFamily.Unknown;
        messageDefinitionId = string.Empty;
        if (string.IsNullOrEmpty(namespaceUri) ||
            !namespaceUri.StartsWith(NamespacePrefix, StringComparison.Ordinal))
        {
            return false;
        }

        ReadOnlySpan<char> msgDef = namespaceUri.AsSpan(NamespacePrefix.Length);
        if (msgDef.Length < 15)
            return false;

        Iso20022MessageFamily parsed;
        if (msgDef.StartsWith("pain.", StringComparison.Ordinal))
            parsed = Iso20022MessageFamily.Pain;
        else if (msgDef.StartsWith("pacs.", StringComparison.Ordinal))
            parsed = Iso20022MessageFamily.Pacs;
        else if (msgDef.StartsWith("camt.", StringComparison.Ordinal))
            parsed = Iso20022MessageFamily.Camt;
        else if (msgDef.StartsWith("sese.", StringComparison.Ordinal))
            parsed = Iso20022MessageFamily.Sese;
        else if (msgDef.StartsWith("seev.", StringComparison.Ordinal))
            parsed = Iso20022MessageFamily.Seev;
        else
            return false;

        // Validate structure: faml.NNN.NNN.NN (no whitespace, path chars, or trailing junk)
        int dotCount = 0;
        for (int i = 0; i < msgDef.Length; i++)
        {
            char c = msgDef[i];
            if (c == '.')
            {
                dotCount++;
            }
            else if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')))
            {
                return false;
            }
        }

        if (dotCount != 3 || msgDef[^1] == '.')
            return false;

        family = parsed;
        messageDefinitionId = msgDef.ToString();
        return true;
    }
}

/// <summary>Structured error codes for ISO 20022 validation and security failures.</summary>
public enum Iso20022ErrorCode
{
    /// <summary>No error.</summary>
    None = 0,

    /// <summary>A byte-order mark (UTF-8, UTF-16, or UTF-32) was detected and rejected.</summary>
    BomNotAllowed = 1,

    /// <summary>A non-UTF-8 encoding declaration was detected and rejected.</summary>
    InvalidEncoding = 2,

    /// <summary>Invalid UTF-8 byte sequence detected.</summary>
    InvalidUtf8 = 3,

    /// <summary>XML syntax or envelope structure violation.</summary>
    MalformedEnvelope = 4,

    /// <summary>Unsupported or missing <c>head.001</c> BAH namespace.</summary>
    UnsupportedAppHdrNamespace = 5,

    /// <summary>Unsupported or missing ISO 20022 document namespace.</summary>
    UnsupportedDocumentNamespace = 6,

    /// <summary>Required <c>&lt;AppHdr&gt;</c> element is missing.</summary>
    MissingAppHdr = 7,

    /// <summary>Required <c>&lt;Document&gt;</c> element is missing.</summary>
    MissingDocument = 8,

    /// <summary>Duplicate <c>&lt;AppHdr&gt;</c>, <c>&lt;Document&gt;</c>, or <c>&lt;ds:Signature&gt;</c> section detected.</summary>
    DuplicateEnvelopeSection = 9,

    /// <summary>Unexpected sibling element inside the envelope root.</summary>
    UnexpectedEnvelopeElement = 10,

    /// <summary>Comment or processing instruction detected inside a critical element.</summary>
    ForbiddenNodeInCriticalElement = 11,

    /// <summary>Text violated the configured ISO 20022 character set.</summary>
    CharacterSetViolation = 12,

    /// <summary>Decimal value violated lexical <c>xs:decimal</c> rules.</summary>
    DecimalFormatViolation = 13,

    /// <summary>Decimal value exceeded maximum permitted total digits or fraction digits.</summary>
    DecimalPrecisionExceeded = 14,

    /// <summary>Amount fraction digits exceeded the currency minor-unit scale.</summary>
    CurrencyScaleMismatch = 15,

    /// <summary>Amount sign violated positive/non-negative policy.</summary>
    AmountSignViolation = 16,

    /// <summary>Timestamp violated ISO 20022 <c>xs:dateTime</c> syntax or calendar bounds.</summary>
    DateTimeFormatViolation = 17,

    /// <summary>Timestamp lacked an explicit timezone designator (<c>Z</c> or <c>+/-HH:MM</c>).</summary>
    TimezoneRequired = 18,

    /// <summary>Currency code is unknown in the configured offline code list snapshot.</summary>
    UnknownCurrencyCode = 19,

    /// <summary>External code list value is unknown in the configured offline code list snapshot.</summary>
    UnknownExternalCode = 20,

    /// <summary>Offline XSD 1.0 schema validation failed.</summary>
    SchemaValidationFailed = 21,

    /// <summary>HMAC Local Authentication (LAU) verification failed.</summary>
    LauVerificationFailed = 22,

    /// <summary>A prohibited weak or legacy cryptographic algorithm was requested or encountered.</summary>
    WeakAlgorithmRejected = 23,

    /// <summary>Dual-reference XMLDSig signature verification failed.</summary>
    SignatureVerificationFailed = 24,

    /// <summary>BAH-Document swap or reference slot mismatch detected.</summary>
    EnvelopeSwapDetected = 25,

    /// <summary>Unsigned or extra <c>&lt;Document&gt;</c> injection detected.</summary>
    UnsignedDocumentInjection = 26,

    /// <summary>A configured resource bound was exceeded.</summary>
    LimitExceeded = 27,

    /// <summary>A DTD (<c>&lt;!DOCTYPE&gt;</c>) declaration was detected and rejected.</summary>
    DtdProhibited = 28,
}

/// <summary>Non-sensitive diagnostic describing a single ISO 20022 validation failure.</summary>
public sealed class Iso20022ValidationDiagnostic
{
    /// <summary>Gets the structured error code.</summary>
    public Iso20022ErrorCode ErrorCode { get; }

    /// <summary>Gets the non-sensitive diagnostic message.</summary>
    public string Message { get; }

    /// <summary>Gets the element path where the violation occurred, if available.</summary>
    public string ElementPath { get; }

    /// <summary>Gets the zero-based character or code-point position of the violation, or <c>-1</c> if not applicable.</summary>
    public int Position { get; }

    /// <summary>Gets the offending Unicode scalar value, or <c>-1</c> if not applicable.</summary>
    public int OffendingCodePoint { get; }

    /// <summary>Initializes a new validation diagnostic.</summary>
    public Iso20022ValidationDiagnostic(
        Iso20022ErrorCode errorCode,
        string message,
        string elementPath = "",
        int position = -1,
        int offendingCodePoint = -1)
    {
        ArgumentNullException.ThrowIfNull(message);
        ErrorCode = errorCode;
        Message = message;
        ElementPath = elementPath ?? string.Empty;
        Position = position;
        OffendingCodePoint = offendingCodePoint;
    }

    /// <inheritdoc/>
    public override string ToString() =>
        string.IsNullOrEmpty(ElementPath)
            ? $"[{ErrorCode}] {Message}"
            : $"[{ErrorCode}] {ElementPath}: {Message}";
}

/// <summary>Exception thrown when an ISO 20022 validation or security rule fails closed.</summary>
public sealed class Iso20022ValidationException : Exception
{
    /// <summary>Gets the structured error code.</summary>
    public Iso20022ErrorCode ErrorCode { get; }

    /// <summary>Gets the element path where the failure occurred, if available.</summary>
    public string ElementPath { get; }

    /// <summary>Gets the zero-based character or code-point position, or <c>-1</c> if not applicable.</summary>
    public int Position { get; }

    /// <summary>Gets the offending Unicode scalar value, or <c>-1</c> if not applicable.</summary>
    public int OffendingCodePoint { get; }

    /// <summary>Initializes a new <see cref="Iso20022ValidationException"/>.</summary>
    public Iso20022ValidationException(
        Iso20022ErrorCode errorCode,
        string message,
        string elementPath = "",
        int position = -1,
        int offendingCodePoint = -1,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
        ElementPath = elementPath ?? string.Empty;
        Position = position;
        OffendingCodePoint = offendingCodePoint;
    }

    internal static Iso20022ValidationException FromDiagnostic(Iso20022ValidationDiagnostic diagnostic) =>
        new(diagnostic.ErrorCode, diagnostic.Message, diagnostic.ElementPath, diagnostic.Position, diagnostic.OffendingCodePoint);
}
