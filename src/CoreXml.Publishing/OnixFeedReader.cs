using System.Buffers;
using System.Collections.Frozen;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Publishing;

/// <summary>Options controlling <see cref="OnixFeedReader"/> streaming and quota limits.</summary>
public sealed class OnixFeedReaderOptions
{
    /// <summary>Gets the default conservative ONIX streaming reader options.</summary>
    public static OnixFeedReaderOptions Default { get; } = new();

    /// <summary>Gets or sets the sliding buffer initial size in bytes. Defaults to 64 KiB.</summary>
    public int BufferSize { get; set; } = 65536;

    /// <summary>Gets or sets the maximum single-token buffered size in bytes. Defaults to 4 MiB.</summary>
    public int MaxBufferedTokenBytes { get; set; } = 4 * 1024 * 1024;

    /// <summary>Gets or sets the maximum element nesting depth permitted. Defaults to <c>64</c>.</summary>
    public int MaxDepth { get; set; } = 64;

    /// <summary>Gets or sets the maximum number of <c>Product</c> records permitted (0 = unlimited). Defaults to <c>0</c>.</summary>
    public long MaxProducts { get; set; }

    /// <summary>Gets or sets the maximum number of characters retained per text field inside a record. Defaults to <c>4096</c>.</summary>
    public int MaxFieldLength { get; set; } = 4096;

    /// <summary>Gets or sets the maximum number of identifiers/features retained per single <c>Product</c>. Defaults to <c>128</c>.</summary>
    public int MaxItemsPerProduct { get; set; } = 128;

    /// <summary>Gets or sets whether Codelist 196 EAA baseline accessibility checks are evaluated for each product. Defaults to <see langword="true"/>.</summary>
    public bool ValidateAccessibilityList196 { get; set; } = true;

    /// <summary>Gets or sets whether exceptions suppress untrusted wire values and raw inner exceptions. Defaults to <see langword="true"/>.</summary>
    public bool PrivacySafeDiagnostics { get; set; } = true;

    internal OnixFeedReaderOptions CloneValidated()
    {
        if (BufferSize < 4096)
            throw new InvalidOperationException("BufferSize must be at least 4096 bytes.");
        if (MaxBufferedTokenBytes < BufferSize)
            throw new InvalidOperationException("MaxBufferedTokenBytes must be >= BufferSize.");
        if (MaxDepth <= 0)
            throw new InvalidOperationException("MaxDepth must be positive.");
        if (MaxProducts < 0)
            throw new InvalidOperationException("MaxProducts cannot be negative.");
        if (MaxFieldLength <= 0)
            throw new InvalidOperationException("MaxFieldLength must be positive.");
        if (MaxItemsPerProduct <= 0)
            throw new InvalidOperationException("MaxItemsPerProduct must be positive.");

        return new OnixFeedReaderOptions
        {
            BufferSize = BufferSize,
            MaxBufferedTokenBytes = MaxBufferedTokenBytes,
            MaxDepth = MaxDepth,
            MaxProducts = MaxProducts,
            MaxFieldLength = MaxFieldLength,
            MaxItemsPerProduct = MaxItemsPerProduct,
            ValidateAccessibilityList196 = ValidateAccessibilityList196,
            PrivacySafeDiagnostics = PrivacySafeDiagnostics,
        };
    }
}

/// <summary>Parsed ONIX 3.0/3.1 <c>Header</c> metadata.</summary>
public sealed record OnixHeader(
    string? SenderName,
    string? ContactName,
    string? EmailAddress,
    string? SentDateTime,
    string? DefaultLanguageOfText,
    string? DefaultCurrencyCode);

/// <summary>Represents a single ONIX <c>ProductIdentifier</c> (e.g., ISBN-13 type <c>15</c>).</summary>
public readonly record struct OnixProductIdentifier(string IdType, string IdValue);

/// <summary>Represents a single ONIX <c>ProductFormFeature</c> entry (e.g., List 196 accessibility type <c>09</c>).</summary>
public readonly record struct OnixProductFormFeature(string FeatureType, string? FeatureValue, string? FeatureDescription);

/// <summary>Evaluated EDItEUR ONIX Codelist 196 (EAA / Accessibility) summary for a single <c>Product</c>.</summary>
public sealed record OnixAccessibilitySummary(
    bool HasList196Features,
    IReadOnlyList<string> List196Codes,
    bool HasAccessibilitySummary,
    bool IsMarkedInaccessible,
    bool HasConformanceClaim,
    bool HasCertificationOrTesting,
    bool MeetsEaaBaseline,
    IReadOnlyList<string> Issues);

/// <summary>Single streamed ONIX 3.0/3.1 <c>Product</c> record with bounded per-record memory.</summary>
public sealed record OnixProductRecord(
    string RecordReference,
    string? NotificationType,
    string? ProductComposition,
    string? ProductForm,
    string? Title,
    string? PublishingStatus,
    IReadOnlyList<OnixProductIdentifier> Identifiers,
    IReadOnlyList<OnixProductFormFeature> FormFeatures,
    OnixAccessibilitySummary? Accessibility);

/// <summary>
/// Zero-accumulation, bounded <c>O(1)</c>-heap streaming reader for ONIX 3.0 and 3.1 XML feeds
/// backed by chunked <see cref="Utf8XmlReader"/>. Refuses DTDs/XXE and duplicate <c>Header</c> elements,
/// skips unknown extension elements cleanly, and evaluates EDItEUR Codelist 196 (EAA) metadata per product.
/// </summary>
public sealed class OnixFeedReader : IDisposable
{
    private static readonly ReadOnlyCollection<string> s_emptyStrings = new([]);
    private static readonly ReadOnlyCollection<OnixProductIdentifier> s_emptyIds = new([]);
    private static readonly ReadOnlyCollection<OnixProductFormFeature> s_emptyFeatures = new([]);

    private static readonly FrozenSet<string> s_knownList196Codes = new[]
    {
        "00", "01", "02", "03", "04", "05", "06", "07", "08", "09",
        "10", "11", "12", "13", "14", "15", "16", "17", "18", "19",
        "20", "21", "22", "24", "25", "26", "29", "30", "31", "32",
        "34", "36", "37", "38", "39", "40", "51", "52", "75", "76",
        "77", "80", "81", "82", "84", "85", "86", "90", "91", "92",
        "93", "94", "95", "96", "97", "98", "99",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> s_conformanceList196Codes = new[]
    {
        "01", "02", "03", "04", "05", "06", "07", "08", "75", "76", "77", "80", "81", "82",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> s_certifierList196Codes = new[]
    {
        "93", "94", "95", "96", "97", "98", "99",
    }.ToFrozenSet(StringComparer.Ordinal);

    private readonly Utf8XmlStreamBuffer _streamBuffer;
    private readonly OnixFeedReaderOptions _options;
    private readonly Utf8XmlReaderOptions _xmlOptions;
    private bool _disposed;
    private bool _rootEntered;
    private bool _rootClosed;
    private bool _sawHeader;
    private bool _hasLookahead;
    private bool _faulted;
    private long _productCount;
    private Utf8XmlReaderState _state;

    // Reusable per-product scratch buffers so steady-state streaming keeps GC pressure minimal.
    private readonly StringBuilder _textBuilder = new(256);
    private XmlTokenType _tokenType;
    private int _localStart;
    private int _localLen;
    private int _valueStart;
    private int _valueLen;
    private bool _valueIsEscaped;
    private int _currentDepth;

    private OnixFeedReader(Stream stream, OnixFeedReaderOptions options, bool leaveOpen)
    {
        _options = options;
        _xmlOptions = new Utf8XmlReaderOptions
        {
            MaxDepth = options.MaxDepth,
        };
        _streamBuffer = new Utf8XmlStreamBuffer(stream, options.BufferSize, options.MaxBufferedTokenBytes, leaveOpen);
        _state = new Utf8XmlReaderState(_xmlOptions);
    }

    /// <summary>Gets the ONIX <c>release</c> attribute value (e.g., <c>"3.0"</c> or <c>"3.1"</c>) once the root tag has been read.</summary>
    public string? Release { get; private set; }

    /// <summary>Gets the parsed <c>Header</c> once encountered.</summary>
    public OnixHeader? Header { get; private set; }

    /// <summary>Gets the total number of <c>Product</c> records yielded so far.</summary>
    public long ProductCount => _productCount;

    /// <summary>Gets the total number of raw bytes read from the underlying stream.</summary>
    public long BytesRead => _streamBuffer.BytesRead;

    /// <summary>Opens a streaming <see cref="OnixFeedReader"/> over <paramref name="stream"/> with DTD/XXE prohibited.</summary>
    public static OnixFeedReader Open(Stream stream, OnixFeedReaderOptions? options = null, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead)
            throw new ArgumentException("Stream must be readable.", nameof(stream));

        OnixFeedReaderOptions effective = options is null ? OnixFeedReaderOptions.Default.CloneValidated() : options.CloneValidated();
        return new OnixFeedReader(stream, effective, leaveOpen);
    }

    /// <summary>
    /// Reads the next <c>Product</c> record in constant <c>O(1)</c> heap memory.
    /// Returns <see langword="false"/> at the end of the ONIX feed.
    /// </summary>
    public bool TryReadNextProduct(out OnixProductRecord? product)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        product = null;

        if (_faulted)
            throw new PublishingException(PublishingFailureKind.InvalidXml, "ONIX reader is in a faulted state after a previous error.");

        if (_rootClosed)
            return false;

        try
        {
            if (!_rootEntered)
            {
                EnterRootElement();
                if (_rootClosed)
                    return false;
            }

            while (NextToken())
            {
                if (_tokenType == XmlTokenType.EndElement && _currentDepth == 0)
                {
                    _rootClosed = true;
                    return false;
                }

                if (_tokenType != XmlTokenType.StartElement)
                    continue;

                if (LocalNameEquals("Header"u8) || LocalNameEquals("header"u8))
                {
                    if (_sawHeader)
                        throw new PublishingException(PublishingFailureKind.DuplicateDefinition, "Duplicate ONIX <Header> element is prohibited.");

                    _sawHeader = true;
                    Header = ReadHeaderElement(_currentDepth);
                    continue;
                }

                if (LocalNameEquals("Product"u8) || LocalNameEquals("product"u8))
                {
                    if (_options.MaxProducts > 0 && _productCount >= _options.MaxProducts)
                    {
                        throw new PublishingException(
                            PublishingFailureKind.LimitExceeded,
                            string.Create(CultureInfo.InvariantCulture, $"ONIX feed exceeded MaxProducts ({_options.MaxProducts})."));
                    }

                    product = ReadProductElement(_currentDepth);
                    _productCount++;
                    return true;
                }

                // Always skip unknown extension elements cleanly so siblings are never truncated.
                SkipElementBody(_currentDepth);
            }

            return false;
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    /// <summary>Lazily enumerates all <c>Product</c> records in streaming <c>O(1)</c> heap order.</summary>
    public IEnumerable<OnixProductRecord> ReadProducts()
    {
        while (TryReadNextProduct(out OnixProductRecord? record))
            yield return record!;
    }

    /// <summary>Reads and checks whether the specified ONIX Codelist 196 code is a recognized EAA/accessibility value.</summary>
    public static bool IsKnownList196Code(string? code) =>
        code is not null && s_knownList196Codes.Contains(code);

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _streamBuffer.Dispose();
    }

    private void EnterRootElement()
    {
        while (NextToken())
        {
            if (_tokenType == XmlTokenType.StartElement)
            {
                if (!LocalNameEquals("ONIXMessage"u8) && !LocalNameEquals("ONIXmessage"u8))
                {
                    throw new PublishingException(
                        PublishingFailureKind.InvalidXml,
                        _options.PrivacySafeDiagnostics ? "Expected ONIXMessage root element." : $"Expected ONIXMessage root element, found '{GetLocalName()}'.");
                }

                int rootDepth = _currentDepth;
                string? release = null;
                while (NextToken())
                {
                    if (_tokenType == XmlTokenType.Attribute)
                    {
                        if (LocalNameEquals("release"u8))
                            release = GetTruncatedString();
                        continue;
                    }

                    // First non-attribute token belongs to root's body or synthetic/closing EndElement.
                    if (_tokenType == XmlTokenType.EndElement && _currentDepth < rootDepth)
                    {
                        _rootClosed = true;
                    }
                    else
                    {
                        _hasLookahead = true;
                    }
                    break;
                }

                if (release is not null &&
                    !string.Equals(release, "3.0", StringComparison.Ordinal) &&
                    !string.Equals(release, "3.1", StringComparison.Ordinal))
                {
                    throw new PublishingException(
                        PublishingFailureKind.InvalidProfile,
                        _options.PrivacySafeDiagnostics
                            ? "Unsupported ONIX release. Expected '3.0' or '3.1'."
                            : $"Unsupported ONIX release '{release}'. Expected '3.0' or '3.1'.");
                }

                Release = release ?? "3.0";
                _rootEntered = true;
                return;
            }
        }

        throw new PublishingException(PublishingFailureKind.InvalidXml, "ONIX feed is empty.");
    }

    private OnixHeader ReadHeaderElement(int headerDepth)
    {
        string? senderName = null;
        string? contactName = null;
        string? email = null;
        string? sentDateTime = null;
        string? defaultLang = null;
        string? defaultCcy = null;
        bool seenSender = false;
        bool seenSenderName = false;
        bool seenContactName = false;
        bool seenEmail = false;
        bool seenSentDateTime = false;
        bool seenDefaultLang = false;
        bool seenDefaultCcy = false;

        while (NextToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth < headerDepth)
                break;

            if (_tokenType != XmlTokenType.StartElement)
                continue;

            int childDepth = _currentDepth;
            if (LocalNameEquals("Sender"u8) || LocalNameEquals("sender"u8))
            {
                ThrowIfDuplicate(ref seenSender, "Sender");
                while (NextToken())
                {
                    if (_tokenType == XmlTokenType.EndElement && _currentDepth < childDepth)
                        break;
                    if (_tokenType != XmlTokenType.StartElement)
                        continue;
                    if (LocalNameEquals("SenderName"u8) || LocalNameEquals("x298"u8))
                    {
                        ThrowIfDuplicate(ref seenSenderName, "SenderName");
                        senderName = ReadSimpleText(_currentDepth);
                    }
                    else if (LocalNameEquals("ContactName"u8) || LocalNameEquals("x299"u8))
                    {
                        ThrowIfDuplicate(ref seenContactName, "ContactName");
                        contactName = ReadSimpleText(_currentDepth);
                    }
                    else if (LocalNameEquals("EmailAddress"u8) || LocalNameEquals("j272"u8))
                    {
                        ThrowIfDuplicate(ref seenEmail, "EmailAddress");
                        email = ReadSimpleText(_currentDepth);
                    }
                    else
                        SkipElementBody(_currentDepth);
                }
            }
            else if (LocalNameEquals("SentDateTime"u8) || LocalNameEquals("x307"u8))
            {
                ThrowIfDuplicate(ref seenSentDateTime, "SentDateTime");
                sentDateTime = ReadSimpleText(_currentDepth);
                if (!IsValidOnixDateOrDateTime(sentDateTime.AsSpan()))
                    throw new PublishingException(
                        PublishingFailureKind.InvalidProfile,
                        _options.PrivacySafeDiagnostics
                            ? "Invalid ONIX SentDateTime value."
                            : $"Invalid ONIX SentDateTime value '{sentDateTime}'.",
                        "Header/SentDateTime");
            }
            else if (LocalNameEquals("DefaultLanguageOfText"u8) || LocalNameEquals("m184"u8))
            {
                ThrowIfDuplicate(ref seenDefaultLang, "DefaultLanguageOfText");
                defaultLang = ReadSimpleText(_currentDepth);
            }
            else if (LocalNameEquals("DefaultCurrencyCode"u8) || LocalNameEquals("m186"u8))
            {
                ThrowIfDuplicate(ref seenDefaultCcy, "DefaultCurrencyCode");
                defaultCcy = ReadSimpleText(_currentDepth);
            }
            else
                SkipElementBody(_currentDepth);
        }

        return new OnixHeader(senderName, contactName, email, sentDateTime, defaultLang, defaultCcy);
    }

    private static bool IsValidOnixDateOrDateTime(ReadOnlySpan<char> value)
    {
        // EDItEUR ONIX 3.0/3.1 dt.DateOrDateTime:
        // Compact: YYYYMMDD | YYYYMMDDThhmm[Z|+-hhmm] | YYYYMMDDThhmmss[Z|+-hhmm]
        // Extended: YYYY-MM-DD | YYYY-MM-DDThh:mm[Z|+-hh:mm] | YYYY-MM-DDThh:mm:ss[Z|+-hh:mm]
        if (value.Length < 8)
            return false;

        if (value.Length >= 10 && value[4] == '-' && value[7] == '-')
        {
            if (!TryParseDigits(value, 0, 4, out int year) || year < 1 ||
                !TryParseDigits(value, 5, 2, out int month) || month is < 1 or > 12 ||
                !TryParseDigits(value, 8, 2, out int day) || day < 1 || day > DateTime.DaysInMonth(year, month))
            {
                return false;
            }

            if (value.Length == 10)
                return true;

            if (value.Length < 16 || value[10] != 'T' || value[13] != ':' ||
                !TryParseDigits(value, 11, 2, out int hour) || hour > 23 ||
                !TryParseDigits(value, 14, 2, out int minute) || minute > 59)
            {
                return false;
            }

            int pos = 16;
            if (pos < value.Length && value[pos] == ':')
            {
                if (pos + 3 > value.Length || !TryParseDigits(value, pos + 1, 2, out int second) || second > 59)
                    return false;
                pos += 3;
            }

            if (pos == value.Length)
                return true;

            if (value[pos] == 'Z')
                return pos + 1 == value.Length;

            if (value[pos] is '+' or '-' && pos + 6 == value.Length && value[pos + 3] == ':' &&
                TryParseDigits(value, pos + 1, 2, out int offHour) &&
                TryParseDigits(value, pos + 4, 2, out int offMin))
            {
                return offHour <= 14 && offMin <= 59 && (offHour < 14 || offMin == 0);
            }

            return false;
        }

        // Compact form
        if (!TryParseDigits(value, 0, 4, out int cYear) || cYear < 1 ||
            !TryParseDigits(value, 4, 2, out int cMonth) || cMonth is < 1 or > 12 ||
            !TryParseDigits(value, 6, 2, out int cDay) || cDay < 1 || cDay > DateTime.DaysInMonth(cYear, cMonth))
        {
            return false;
        }

        if (value.Length == 8)
            return true;

        if (value.Length < 13 || value[8] != 'T' ||
            !TryParseDigits(value, 9, 2, out int cHour) || cHour > 23 ||
            !TryParseDigits(value, 11, 2, out int cMinute) || cMinute > 59)
        {
            return false;
        }

        int cPos = 13;
        if (cPos + 2 <= value.Length && char.IsAsciiDigit(value[cPos]))
        {
            if (!TryParseDigits(value, cPos, 2, out int cSecond) || cSecond > 59)
                return false;
            cPos += 2;
        }

        if (cPos == value.Length)
            return true;

        if (value[cPos] == 'Z')
            return cPos + 1 == value.Length;

        if (value[cPos] is '+' or '-' && cPos + 5 == value.Length &&
            TryParseDigits(value, cPos + 1, 2, out int cOffHour) &&
            TryParseDigits(value, cPos + 3, 2, out int cOffMin))
        {
            return cOffHour <= 14 && cOffMin <= 59 && (cOffHour < 14 || cOffMin == 0);
        }

        return false;
    }

    private static bool TryParseDigits(ReadOnlySpan<char> span, int start, int length, out int value)
    {
        int result = 0;
        for (int i = 0; i < length; i++)
        {
            int d = span[start + i] - '0';
            if ((uint)d > 9)
            {
                value = 0;
                return false;
            }
            result = (result * 10) + d;
        }
        value = result;
        return true;
    }

    private OnixProductRecord ReadProductElement(int prodDepth)
    {
        string recordRef = string.Empty;
        string? notifType = null;
        string? composition = null;
        string? productForm = null;
        string? title = null;
        string? pubStatus = null;
        bool seenRecordRef = false;
        bool seenNotifType = false;
        bool seenDescriptiveDetail = false;
        bool seenPublishingDetail = false;
        List<OnixProductIdentifier>? ids = null;
        List<OnixProductFormFeature>? features = null;

        while (NextToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth < prodDepth)
                break;

            if (_tokenType != XmlTokenType.StartElement)
                continue;

            if (LocalNameEquals("RecordReference"u8) || LocalNameEquals("a001"u8))
            {
                ThrowIfDuplicate(ref seenRecordRef, "RecordReference");
                recordRef = ReadSimpleText(_currentDepth);
            }
            else if (LocalNameEquals("NotificationType"u8) || LocalNameEquals("a002"u8))
            {
                ThrowIfDuplicate(ref seenNotifType, "NotificationType");
                notifType = ReadSimpleText(_currentDepth);
            }
            else if (LocalNameEquals("ProductIdentifier"u8) || LocalNameEquals("productidentifier"u8))
            {
                ReadProductIdentifier(_currentDepth, ref ids);
            }
            else if (LocalNameEquals("DescriptiveDetail"u8) || LocalNameEquals("descriptivedetail"u8))
            {
                ThrowIfDuplicate(ref seenDescriptiveDetail, "DescriptiveDetail");
                ReadDescriptiveDetail(_currentDepth, ref composition, ref productForm, ref title, ref features);
            }
            else if (LocalNameEquals("PublishingDetail"u8) || LocalNameEquals("publishingdetail"u8))
            {
                ThrowIfDuplicate(ref seenPublishingDetail, "PublishingDetail");
                ReadPublishingDetail(_currentDepth, ref pubStatus);
            }
            else
            {
                SkipElementBody(_currentDepth);
            }
        }

        if (!seenRecordRef || string.IsNullOrWhiteSpace(recordRef))
        {
            throw new PublishingException(
                PublishingFailureKind.InvalidProfile,
                "ONIX <Product> is missing a non-empty <RecordReference> element.");
        }

        return CreateProduct(
            recordRef,
            notifType,
            composition,
            productForm,
            title,
            pubStatus,
            ids is null ? s_emptyIds : ids,
            features is null ? s_emptyFeatures : features);
    }

    private void ReadProductIdentifier(int d, ref List<OnixProductIdentifier>? ids)
    {
        string? idType = null;
        string? idValue = null;
        bool seenIdType = false;
        bool seenIdValue = false;

        while (NextToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth < d)
                break;
            if (_tokenType != XmlTokenType.StartElement)
                continue;

            if (LocalNameEquals("ProductIDType"u8) || LocalNameEquals("b221"u8))
            {
                ThrowIfDuplicate(ref seenIdType, "ProductIDType");
                idType = ReadSimpleText(_currentDepth);
            }
            else if (LocalNameEquals("IDValue"u8) || LocalNameEquals("b244"u8))
            {
                ThrowIfDuplicate(ref seenIdValue, "IDValue");
                idValue = ReadSimpleText(_currentDepth);
            }
            else
                SkipElementBody(_currentDepth);
        }

        if (!seenIdType || string.IsNullOrWhiteSpace(idType))
        {
            throw new PublishingException(
                PublishingFailureKind.InvalidProfile,
                "ONIX <ProductIdentifier> is missing a non-empty <ProductIDType> element.");
        }

        if (!seenIdValue || string.IsNullOrWhiteSpace(idValue))
        {
            throw new PublishingException(
                PublishingFailureKind.InvalidProfile,
                "ONIX <ProductIdentifier> is missing a non-empty <IDValue> element.");
        }

        ids ??= [with(2)];
        if (ids.Count < _options.MaxItemsPerProduct)
            ids.Add(new OnixProductIdentifier(idType, idValue));
    }

    private void ReadDescriptiveDetail(
        int d,
        ref string? composition,
        ref string? productForm,
        ref string? title,
        ref List<OnixProductFormFeature>? features)
    {
        bool seenComposition = false;
        bool seenProductForm = false;

        while (NextToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth < d)
                break;
            if (_tokenType != XmlTokenType.StartElement)
                continue;

            if (LocalNameEquals("ProductComposition"u8) || LocalNameEquals("b333"u8))
            {
                ThrowIfDuplicate(ref seenComposition, "ProductComposition");
                composition = ReadSimpleText(_currentDepth);
            }
            else if (LocalNameEquals("ProductForm"u8) || LocalNameEquals("b012"u8))
            {
                ThrowIfDuplicate(ref seenProductForm, "ProductForm");
                productForm = ReadSimpleText(_currentDepth);
            }
            else if (LocalNameEquals("TitleDetail"u8) || LocalNameEquals("titledetail"u8))
            {
                ReadTitleDetail(_currentDepth, ref title);
            }
            else if (LocalNameEquals("ProductFormFeature"u8) || LocalNameEquals("productformfeature"u8))
            {
                ReadProductFormFeature(_currentDepth, ref features);
            }
            else
            {
                SkipElementBody(_currentDepth);
            }
        }
    }

    private void ReadTitleDetail(int d, ref string? title)
    {
        while (NextToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth < d)
                break;
            if (_tokenType != XmlTokenType.StartElement)
                continue;

            if (LocalNameEquals("TitleElement"u8) || LocalNameEquals("titleelement"u8))
            {
                int ed = _currentDepth;
                while (NextToken())
                {
                    if (_tokenType == XmlTokenType.EndElement && _currentDepth < ed)
                        break;
                    if (_tokenType != XmlTokenType.StartElement)
                        continue;
                    if ((LocalNameEquals("TitleText"u8) || LocalNameEquals("b203"u8)) && title is null)
                        title = ReadSimpleText(_currentDepth);
                    else
                        SkipElementBody(_currentDepth);
                }
            }
            else
            {
                SkipElementBody(_currentDepth);
            }
        }
    }

    private void ReadProductFormFeature(int d, ref List<OnixProductFormFeature>? features)
    {
        string? fType = null;
        string? fVal = null;
        string? fDesc = null;
        bool seenType = false;
        bool seenVal = false;
        bool seenDesc = false;

        while (NextToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth < d)
                break;
            if (_tokenType != XmlTokenType.StartElement)
                continue;

            if (LocalNameEquals("ProductFormFeatureType"u8) || LocalNameEquals("b334"u8))
            {
                ThrowIfDuplicate(ref seenType, "ProductFormFeatureType");
                fType = ReadSimpleText(_currentDepth);
            }
            else if (LocalNameEquals("ProductFormFeatureValue"u8) || LocalNameEquals("b335"u8))
            {
                ThrowIfDuplicate(ref seenVal, "ProductFormFeatureValue");
                fVal = ReadSimpleText(_currentDepth);
            }
            else if (LocalNameEquals("ProductFormFeatureDescription"u8) || LocalNameEquals("b336"u8))
            {
                ThrowIfDuplicate(ref seenDesc, "ProductFormFeatureDescription");
                fDesc = ReadSimpleText(_currentDepth);
            }
            else
                SkipElementBody(_currentDepth);
        }

        if (!seenType || string.IsNullOrWhiteSpace(fType))
        {
            throw new PublishingException(
                PublishingFailureKind.InvalidProfile,
                "ONIX <ProductFormFeature> is missing a non-empty <ProductFormFeatureType> element.");
        }

        features ??= [with(4)];
        if (features.Count < _options.MaxItemsPerProduct)
            features.Add(new OnixProductFormFeature(fType, fVal, fDesc));
    }

    private void ReadPublishingDetail(int d, ref string? pubStatus)
    {
        bool seenPubStatus = false;

        while (NextToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth < d)
                break;
            if (_tokenType != XmlTokenType.StartElement)
                continue;

            if (LocalNameEquals("PublishingStatus"u8) || LocalNameEquals("b394"u8))
            {
                ThrowIfDuplicate(ref seenPubStatus, "PublishingStatus");
                pubStatus = ReadSimpleText(_currentDepth);
            }
            else
                SkipElementBody(_currentDepth);
        }
    }

    private static void ThrowIfDuplicate(ref bool seen, string elementName)
    {
        if (seen)
        {
            throw new PublishingException(
                PublishingFailureKind.DuplicateDefinition,
                $"Duplicate ONIX <{elementName}> element is prohibited.");
        }

        seen = true;
    }

    private string ReadSimpleText(int elemDepth)
    {
        _textBuilder.Clear();
        while (NextToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth < elemDepth)
                break;

            if (_tokenType is XmlTokenType.Text or XmlTokenType.CData && _textBuilder.Length < _options.MaxFieldLength)
            {
                string chunk = GetRawOrUnescapedString();
                int remaining = _options.MaxFieldLength - _textBuilder.Length;
                _textBuilder.Append(chunk.Length <= remaining ? chunk : chunk[..remaining]);
            }
            else if (_tokenType == XmlTokenType.StartElement)
            {
                SkipElementBody(_currentDepth);
            }
        }

        return _textBuilder.ToString().Trim();
    }

    private void SkipElementBody(int startedDepth)
    {
        while (NextToken())
        {
            if (_tokenType == XmlTokenType.EndElement && _currentDepth < startedDepth)
                return;
        }
    }

    private OnixProductRecord CreateProduct(
        string recordRef,
        string? notifType,
        string? composition,
        string? productForm,
        string? title,
        string? pubStatus,
        IReadOnlyList<OnixProductIdentifier> ids,
        IReadOnlyList<OnixProductFormFeature> features)
    {
        OnixAccessibilitySummary? a11y = _options.ValidateAccessibilityList196
            ? EvaluateList196(features)
            : null;

        return new OnixProductRecord(recordRef, notifType, composition, productForm, title, pubStatus, ids, features, a11y);
    }

    private static OnixAccessibilitySummary EvaluateList196(IReadOnlyList<OnixProductFormFeature> features)
    {
        List<string>? codes = null;
        List<string>? issues = null;
        bool hasSummary = false;
        bool inaccessible = false;
        bool hasConformance = false;
        bool hasCert = false;

        for (int i = 0; i < features.Count; i++)
        {
            OnixProductFormFeature f = features[i];
            if (!string.Equals(f.FeatureType, "09", StringComparison.Ordinal))
                continue;

            string code = f.FeatureValue ?? string.Empty;
            codes ??= [with(4)];
            codes.Add(code);

            if (!s_knownList196Codes.Contains(code))
            {
                issues ??= [with(2)];
                issues.Add($"Unknown ONIX Codelist 196 code '{code}'.");
            }

            if (string.Equals(code, "00", StringComparison.Ordinal))
                hasSummary = !string.IsNullOrWhiteSpace(f.FeatureDescription);
            else if (string.Equals(code, "09", StringComparison.Ordinal))
                inaccessible = true;
            else if (s_conformanceList196Codes.Contains(code))
                hasConformance = true;
            else if (s_certifierList196Codes.Contains(code))
                hasCert = true;
        }

        if (codes is null || codes.Count == 0)
        {
            return new OnixAccessibilitySummary(
                HasList196Features: false,
                s_emptyStrings,
                HasAccessibilitySummary: false,
                IsMarkedInaccessible: false,
                HasConformanceClaim: false,
                HasCertificationOrTesting: false,
                MeetsEaaBaseline: false,
                ["No ONIX ProductFormFeatureType '09' (Codelist 196 accessibility) metadata declared."]);
        }

        if (inaccessible)
        {
            issues ??= [with(2)];
            issues.Add("Product is marked inaccessible (Codelist 196 code '09').");
        }
        else if (!hasConformance)
        {
            issues ??= [with(2)];
            issues.Add("Missing Codelist 196 accessibility conformance code (e.g., '02', '03', '04', '75'-'77', '80'-'82').");
        }

        // Strictly require zero unknown codes when checking baseline cleanly.
        bool hasUnknown = false;
        if (issues is not null)
        {
            for (int i = 0; i < issues.Count; i++)
            {
                if (issues[i].StartsWith("Unknown ONIX Codelist 196", StringComparison.Ordinal))
                {
                    hasUnknown = true;
                    break;
                }
            }
        }

        return new OnixAccessibilitySummary(
            HasList196Features: true,
            codes,
            hasSummary,
            inaccessible,
            hasConformance,
            hasCert,
            MeetsEaaBaseline: !inaccessible && hasConformance && !hasUnknown,
            issues is null ? s_emptyStrings : issues);
    }

    private bool NextToken()
    {
        if (_hasLookahead)
        {
            _hasLookahead = false;
            return true;
        }

        while (true)
        {
            if (_streamBuffer.Buffer.IsEmpty && !_streamBuffer.IsEndOfStream)
                FillBuffer();

            if (_streamBuffer.Buffer.IsEmpty && _streamBuffer.IsEndOfStream)
            {
                _tokenType = XmlTokenType.None;
                return false;
            }

            var reader = new Utf8XmlReader(_streamBuffer.Buffer, _streamBuffer.IsEndOfStream, _state);
            try
            {
                if (reader.Read())
                {
                    int tokenBase = _streamBuffer.BufferOffset;
                    int consumed = (int)reader.BytesConsumed;
                    _state = reader.CurrentState;
                    _tokenType = reader.TokenType;
                    _currentDepth = reader.CurrentDepth;
                    _valueIsEscaped = reader.ValueIsEscaped;

                    _localStart = reader.TryGetLocalNameRange(out int localRel, out _localLen) && _localLen > 0 ? tokenBase + localRel : 0;
                    _valueStart = reader.TryGetValueRange(out int valueRel, out _valueLen) && _valueLen > 0 ? tokenBase + valueRel : 0;

                    _streamBuffer.Advance(consumed);
                    return true;
                }

                // Need more bytes to finish token spanning chunk boundary.
                int partialConsumed = (int)reader.BytesConsumed;
                if (partialConsumed > 0)
                {
                    _state = reader.CurrentState;
                    _streamBuffer.Advance(partialConsumed);
                }
            }
            catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.DtdProhibited)
            {
                throw CreateOnixException(PublishingFailureKind.DtdProhibited, "DTD declarations are prohibited in ONIX XML.", ex);
            }
            catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxDepthExceeded)
            {
                throw CreateOnixException(PublishingFailureKind.LimitExceeded, "ONIX XML exceeded MaxDepth.", ex);
            }
            catch (XmlProcessingException ex)
            {
                throw CreateOnixException(PublishingFailureKind.InvalidXml, "Invalid ONIX XML.", ex);
            }
            catch (FormatException ex)
            {
                throw CreateOnixException(PublishingFailureKind.InvalidXml, "Invalid ONIX XML.", ex);
            }
            catch (InvalidOperationException ex)
            {
                throw CreateOnixException(PublishingFailureKind.InvalidXml, "Rejected ONIX XML.", ex);
            }

            if (_streamBuffer.IsEndOfStream)
                throw new PublishingException(PublishingFailureKind.InvalidXml, "Unexpected end of ONIX XML stream.");

            FillBuffer();
        }
    }

    private PublishingException CreateOnixException(PublishingFailureKind kind, string safeMessage, Exception ex) =>
        new(kind, _options.PrivacySafeDiagnostics ? safeMessage : $"{safeMessage} {ex.Message}", innerException: _options.PrivacySafeDiagnostics ? null : ex);

    private void FillBuffer()
    {
        if (!_streamBuffer.TryFill() && _streamBuffer.IsBufferLimitReached)
        {
            throw new PublishingException(
                PublishingFailureKind.LimitExceeded,
                string.Create(CultureInfo.InvariantCulture, $"ONIX XML token exceeded MaxBufferedTokenBytes ({_options.MaxBufferedTokenBytes})."));
        }
    }

    private bool LocalNameEquals(ReadOnlySpan<byte> utf8) =>
        _streamBuffer.GetRetainedSlice(_localStart, _localLen).SequenceEqual(utf8);

    private string GetLocalName() =>
        _localLen == 0 ? string.Empty : Encoding.UTF8.GetString(_streamBuffer.GetRetainedSlice(_localStart, _localLen));

    private string GetTruncatedString()
    {
        string value = GetRawOrUnescapedString();
        return value.Length <= _options.MaxFieldLength ? value : value[.._options.MaxFieldLength];
    }

    private string GetRawOrUnescapedString()
    {
        if (_valueLen == 0)
            return string.Empty;

        ReadOnlySpan<byte> raw = _streamBuffer.GetRetainedSlice(_valueStart, _valueLen);
        if (!_valueIsEscaped)
            return Encoding.UTF8.GetString(raw);

        byte[]? rented = null;
        try
        {
            StackBuffer256<byte> destStorage = default;
            Span<byte> dest = raw.Length <= 256
                ? destStorage.AsSpan()
                : (rented = ArrayPool<byte>.Shared.Rent(raw.Length));

            while (true)
            {
                if (Utf8XmlReader.TryUnescapeUtf8(raw, _tokenType, _xmlOptions.Version, dest, out int written))
                    return Encoding.UTF8.GetString(dest[..written]);

                int nextSize = checked(dest.Length * 2);
                byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
                if (rented is not null)
                    ZeroingArrayPool.Return(rented);
                rented = grown;
                dest = grown;
            }
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
        }
    }
}
