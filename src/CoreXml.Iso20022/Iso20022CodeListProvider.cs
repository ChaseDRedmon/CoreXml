using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Iso20022;

/// <summary>Immutable ISO 4217 currency entry describing the active minor-unit decimal scale.</summary>
public readonly record struct Iso20022CurrencyInfo(string Code, int MinorUnitDigits);

/// <summary>
/// Offline-only, immutable snapshot provider for ISO 4217 currency codes (with minor-unit scales)
/// and ISO 20022 external code lists. Decouples rolling code-list updates from compiled XSD versions
/// and performs zero network I/O.
/// </summary>
public sealed class Iso20022CodeListProvider
{
    /// <summary>External purpose code list name (<c>ExternalPurpose1Code</c>).</summary>
    public const string ExternalPurpose1Code = "ExternalPurpose1Code";

    /// <summary>External category purpose code list name (<c>ExternalCategoryPurpose1Code</c>).</summary>
    public const string ExternalCategoryPurpose1Code = "ExternalCategoryPurpose1Code";

    /// <summary>External charge type code list name (<c>ExternalChargeType1Code</c>).</summary>
    public const string ExternalChargeType1Code = "ExternalChargeType1Code";

    /// <summary>External return reason code list name (<c>ExternalReturnReason1Code</c>).</summary>
    public const string ExternalReturnReason1Code = "ExternalReturnReason1Code";

    /// <summary>External clearing system identification code list name (<c>ExternalClearingSystemIdentification1Code</c>).</summary>
    public const string ExternalClearingSystemIdentification1Code = "ExternalClearingSystemIdentification1Code";

    private readonly FrozenDictionary<string, Iso20022CurrencyInfo> _currencies;
    private readonly FrozenDictionary<string, FrozenSet<string>> _externalLists;

    /// <summary>Gets the version or publication cut identifier for this immutable snapshot.</summary>
    public string Version { get; }

    /// <summary>Gets the effective date for this immutable snapshot.</summary>
    public DateOnly EffectiveDate { get; }

    /// <summary>Gets the built-in offline default snapshot containing representative ISO 4217 currencies and ISO 20022 external code lists.</summary>
    public static Iso20022CodeListProvider Default { get; } = CreateDefault();

    internal Iso20022CodeListProvider(
        string version,
        DateOnly effectiveDate,
        FrozenDictionary<string, Iso20022CurrencyInfo> currencies,
        FrozenDictionary<string, FrozenSet<string>> externalLists)
    {
        Version = version;
        EffectiveDate = effectiveDate;
        _currencies = currencies;
        _externalLists = externalLists;
    }

    /// <summary>Attempts to retrieve ISO 4217 currency metadata for a three-letter uppercase currency code.</summary>
    public bool TryGetCurrency(ReadOnlySpan<char> code, out Iso20022CurrencyInfo info)
    {
        if (code.Length != 3)
        {
            info = default;
            return false;
        }
        return _currencies.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(code, out info);
    }

    /// <summary>Attempts to retrieve ISO 4217 currency metadata from UTF-8 bytes.</summary>
    public bool TryGetCurrency(ReadOnlySpan<byte> utf8Code, out Iso20022CurrencyInfo info)
    {
        if (utf8Code.Length != 3)
        {
            info = default;
            return false;
        }
        StackBuffer4<char> charsStorage = default;
        Span<char> chars = charsStorage.AsSpan(3);
        for (int i = 0; i < 3; i++)
        {
            byte b = utf8Code[i];
            if (b < 'A' || b > 'Z')
            {
                info = default;
                return false;
            }
            chars[i] = (char)b;
        }
        return _currencies.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(chars, out info);
    }

    /// <summary>Attempts to retrieve the minor-unit fraction scale for <paramref name="code"/>.</summary>
    public bool TryGetCurrencyMinorUnitDigits(ReadOnlySpan<char> code, out int minorUnitDigits)
    {
        if (TryGetCurrency(code, out Iso20022CurrencyInfo info))
        {
            minorUnitDigits = info.MinorUnitDigits;
            return true;
        }
        minorUnitDigits = 0;
        return false;
    }

    /// <summary>Returns <see langword="true"/> when <paramref name="code"/> exists in the named external code list snapshot.</summary>
    public bool IsValidExternalCode(string listName, ReadOnlySpan<char> code)
    {
        ArgumentException.ThrowIfNullOrEmpty(listName);
        if (code.IsEmpty || !_externalLists.TryGetValue(listName, out FrozenSet<string>? set))
            return false;

        return set.GetAlternateLookup<ReadOnlySpan<char>>().Contains(code);
    }

    /// <summary>Returns <see langword="true"/> when UTF-8 <paramref name="utf8Code"/> exists in the named external code list snapshot.</summary>
    public bool IsValidExternalCode(string listName, ReadOnlySpan<byte> utf8Code)
    {
        ArgumentException.ThrowIfNullOrEmpty(listName);
        if (utf8Code.IsEmpty || utf8Code.Length > 32 || !_externalLists.TryGetValue(listName, out FrozenSet<string>? set))
            return false;

        StackBuffer32<char> charsStorage = default;
        Span<char> chars = charsStorage.AsSpan(utf8Code.Length);
        for (int i = 0; i < utf8Code.Length; i++)
        {
            byte b = utf8Code[i];
            if (b >= 0x80)
                return false;
            chars[i] = (char)b;
        }
        return set.GetAlternateLookup<ReadOnlySpan<char>>().Contains(chars);
    }

    /// <summary>Gets the names of all external code lists in this snapshot.</summary>
    public IReadOnlyCollection<string> GetExternalCodeListNames() => _externalLists.Keys;

    /// <summary>Gets the immutable set of codes for <paramref name="listName"/>, or an empty set if unknown.</summary>
    public IReadOnlySet<string> GetExternalCodes(string listName)
    {
        ArgumentException.ThrowIfNullOrEmpty(listName);
        return _externalLists.TryGetValue(listName, out FrozenSet<string>? set)
            ? set
            : FrozenSet<string>.Empty;
    }

    /// <summary>Gets all currencies in this immutable snapshot.</summary>
    public IReadOnlyCollection<Iso20022CurrencyInfo> GetCurrencies() => _currencies.Values;

    /// <summary>Creates a mutable <see cref="Iso20022CodeListBuilder"/> initialized with a copy of this snapshot.</summary>
    public Iso20022CodeListBuilder ToBuilder()
    {
        var builder = new Iso20022CodeListBuilder(Version, EffectiveDate);
        foreach (Iso20022CurrencyInfo currency in _currencies.Values)
            builder.SetCurrency(currency.Code, currency.MinorUnitDigits);
        foreach (KeyValuePair<string, FrozenSet<string>> kvp in _externalLists)
            builder.SetExternalCodeList(kvp.Key, kvp.Value);
        return builder;
    }

    private static Iso20022CodeListProvider CreateDefault()
    {
        var builder = new Iso20022CodeListBuilder("2025-Q1-synthetic", new DateOnly(2025, 1, 1));

        // 2 minor-unit currencies
        ReadOnlySpan<string> twoDecimals =
        [
            "USD", "EUR", "GBP", "CHF", "CAD", "AUD", "NZD", "SEK", "NOK", "DKK",
            "PLN", "CZK", "HUF", "RON", "BGN", "TRY", "ZAR", "BRL", "MXN", "ARS",
            "COP", "PEN", "CNY", "HKD", "SGD", "TWD", "INR", "IDR", "MYR", "PHP",
            "THB", "AED", "SAR", "QAR", "ILS", "EGP", "NGN", "KES", "MAD", "UAH",
        ];
        foreach (string c in twoDecimals) builder.SetCurrency(c, 2);

        // 0 minor-unit currencies
        ReadOnlySpan<string> zeroDecimals =
        [
            "JPY", "KRW", "CLP", "ISK", "VND", "XAF", "XOF", "XPF", "PYG", "UGX",
            "RWF", "GNF", "BIF", "DJF", "KMF", "VUV",
        ];
        foreach (string c in zeroDecimals) builder.SetCurrency(c, 0);

        // 3 minor-unit currencies
        ReadOnlySpan<string> threeDecimals = ["KWD", "BHD", "OMR", "TND", "JOD", "IQD", "LYD"];
        foreach (string c in threeDecimals) builder.SetCurrency(c, 3);

        // 4 minor-unit currencies
        builder.SetCurrency("CLF", 4);
        builder.SetCurrency("UYW", 4);

        builder.SetExternalCodeList(ExternalPurpose1Code,
        [
            "BKDF", "BONU", "CASH", "CBFF", "CBTV", "COLL", "COMM", "CORT", "DIVD", "FCPM",
            "GDDS", "GOVT", "INTC", "LOAN", "MTUP", "OTHR", "PENS", "RENT", "SALA", "SECU",
            "SERV", "SUPP", "TAXS", "TRAD", "TREA", "UTIL",
        ]);

        builder.SetExternalCodeList(ExternalCategoryPurpose1Code,
        [
            "CASH", "CORT", "DIVI", "GOVT", "HEDG", "INTC", "INTE", "LOAN", "OTHR", "PENS",
            "SALA", "SECU", "SSBE", "SUPP", "TAXS", "TRAD", "TREA", "VATX", "WHLD",
        ]);

        builder.SetExternalCodeList(ExternalChargeType1Code,
        [
            "BRKF", "COMM", "SUMO", "TELE",
        ]);

        builder.SetExternalCodeList(ExternalReturnReason1Code,
        [
            "AC01", "AC04", "AC06", "AC13", "AG01", "AG02", "AM04", "AM05", "BE01", "BE04",
            "BE05", "CNOR", "CUST", "DNOR", "DUPL", "FF01", "FOCR", "MD01", "MD02", "MD06",
            "MD07", "MS02", "MS03", "RC01", "RR01", "RR02", "RR03", "RR04", "SL01", "TECH",
            "TM01",
        ]);

        builder.SetExternalCodeList(ExternalClearingSystemIdentification1Code,
        [
            "ATBLZ", "AUADB", "AUBSB", "CACPA", "CHBCC", "CHSIC", "CNAPS", "DEBLZ", "ESNCC",
            "GBDSC", "GBDSD", "GRBIC", "HKHIC", "IFSC", "ITNCC", "JPZGN", "KRKFC", "NZNCC",
            "PLKNR", "PTNCC", "RUCMG", "SGIBG", "TGT", "USABA", "USPID", "ZANCC",
        ]);

        return builder.Build();
    }
}

/// <summary>Builder for constructing custom immutable <see cref="Iso20022CodeListProvider"/> snapshots offline.</summary>
public sealed class Iso20022CodeListBuilder
{
    private readonly Dictionary<string, Iso20022CurrencyInfo> _currencies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _externalLists = new(StringComparer.Ordinal);

    /// <summary>Gets or sets the snapshot version identifier.</summary>
    public string Version { get; set; }

    /// <summary>Gets or sets the snapshot effective date.</summary>
    public DateOnly EffectiveDate { get; set; }

    /// <summary>Initializes a new empty code list builder.</summary>
    public Iso20022CodeListBuilder(string version = "custom", DateOnly effectiveDate = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        Version = version;
        EffectiveDate = effectiveDate == default ? new DateOnly(2025, 1, 1) : effectiveDate;
    }

    /// <summary>Adds or overrides an ISO 4217 currency entry and its minor-unit decimal scale.</summary>
    public Iso20022CodeListBuilder SetCurrency(string code, int minorUnitDigits)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        if (code.Length != 3 || !IsUpperAscii(code))
            throw new ArgumentException("Currency code must be exactly 3 uppercase ASCII letters.", nameof(code));
        if (minorUnitDigits < 0 || minorUnitDigits > 6)
            throw new ArgumentOutOfRangeException(nameof(minorUnitDigits), "Minor unit digits must be between 0 and 6.");
        _currencies[code] = new Iso20022CurrencyInfo(code, minorUnitDigits);
        return this;
    }

    /// <summary>Removes a currency code from the builder.</summary>
    public Iso20022CodeListBuilder RemoveCurrency(string code)
    {
        ArgumentException.ThrowIfNullOrEmpty(code);
        _currencies.Remove(code);
        return this;
    }

    /// <summary>Adds a single code to an external code list.</summary>
    public Iso20022CodeListBuilder AddExternalCode(string listName, string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(listName);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        if (!_externalLists.TryGetValue(listName, out HashSet<string>? set))
        {
            set = new HashSet<string>(StringComparer.Ordinal);
            _externalLists[listName] = set;
        }
        set.Add(code);
        return this;
    }

    /// <summary>Replaces the entire contents of an external code list.</summary>
    public Iso20022CodeListBuilder SetExternalCodeList(string listName, IEnumerable<string> codes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(listName);
        ArgumentNullException.ThrowIfNull(codes);
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (string code in codes)
        {
            if (string.IsNullOrWhiteSpace(code))
                throw new ArgumentException("External code entries cannot be null or whitespace.", nameof(codes));
            set.Add(code);
        }
        _externalLists[listName] = set;
        return this;
    }

    /// <summary>Builds an immutable, thread-safe <see cref="Iso20022CodeListProvider"/> snapshot.</summary>
    public Iso20022CodeListProvider Build()
    {
        FrozenDictionary<string, Iso20022CurrencyInfo> currencies = _currencies.ToFrozenDictionary(StringComparer.Ordinal);
        var lists = new Dictionary<string, FrozenSet<string>>(_externalLists.Count, StringComparer.Ordinal);
        foreach (KeyValuePair<string, HashSet<string>> kvp in _externalLists)
            lists[kvp.Key] = kvp.Value.ToFrozenSet(StringComparer.Ordinal);
        return new Iso20022CodeListProvider(Version, EffectiveDate, currencies, lists.ToFrozenDictionary(StringComparer.Ordinal));
    }

    private static bool IsUpperAscii(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c < 'A' || c > 'Z')
                return false;
        }
        return true;
    }
}
