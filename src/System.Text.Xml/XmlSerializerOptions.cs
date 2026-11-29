using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml;

public enum XmlUnmappedMemberHandling { Skip, Disallow }

/// <summary>Configure before first use. Concurrent reads/serialization are supported after freezing.</summary>
public sealed class XmlSerializerOptions
{
    private readonly object _gate = new();
    private volatile bool _isReadOnly;
    private bool _ignoreReferenceCycles;
    private bool _useNativeReader;
    private Xml10Edition _xmlEdition = Xml10Edition.Fifth;
    private bool _writeIndented, _ignoreNullValues, _allowDtd, _propertyNameCaseInsensitive, _respectRequiredConstructorParameters, _respectNullableAnnotations;
    private int _maxDepth = 64;
    private char _indentCharacter = ' ';
    private int _indentSize = 2;
    private string _newLine = Environment.NewLine;
    private long _maxCharactersInDocument = 16 * 1024 * 1024, _maxCharactersFromEntities = 1024 * 1024;
    private XmlUnmappedMemberHandling _unmapped;
    private XmlIgnoreCondition _defaultIgnoreCondition;
    private IXmlTypeInfoResolver? _resolver;
    private XmlNamingPolicy? _dictionaryKeyPolicy;
    private readonly ConcurrentDictionary<Type, Lazy<(XmlTypeInfo? Info, NotSupportedException? Missing)>> _contracts = new();
    private readonly ConcurrentDictionary<Type, CollectionShape> _collections = new();
    private readonly ConverterCollection _converters;
    private Dictionary<Type, XmlConverter?>? _resolvedConverters;
    [ThreadStatic]
    private static HashSet<(XmlSerializerOptions Options, Type Type)>? s_resolvingConverters;

    [System.Diagnostics.CodeAnalysis.FeatureSwitchDefinition("System.Text.Xml.Serialization.EnableReflectionContractDiscovery")]
    internal static bool IsReflectionContractDiscoveryEnabled => ReflectionDiscoveryPolicy.Enabled;

    private static class ReflectionDiscoveryPolicy
    {
        internal static readonly bool Enabled;

        // An explicit initializer prevents policy reads before the first actual policy use.
        static ReflectionDiscoveryPolicy() => Enabled =
            !AppContext.TryGetSwitch("System.Text.Xml.Serialization.EnableReflectionContractDiscovery", out bool enabled) || enabled;
    }

    internal static void VerifyReflectionContractDiscoveryEnabled()
    {
        if (!IsReflectionContractDiscoveryEnabled)
            throw new InvalidOperationException("Reflection-based XML contract discovery is disabled by the System.Text.Xml.Serialization.EnableReflectionContractDiscovery switch.");
    }

    public XmlSerializerOptions() => _converters = new(this);

    /// <summary>Copies configuration and registrations into fresh, mutable options with empty caches.</summary>
    /// <remarks>Resolver, converter and naming-policy instances are shared, not cloned or synchronized. A context resolver
    /// still belongs to its original context; copying does not rebind that context's Options.
    /// Concurrent mutation of the source while copying is unsupported.</remarks>
    public XmlSerializerOptions(XmlSerializerOptions options) : this()
    {
        ArgumentNullException.ThrowIfNull(options);
        _writeIndented = options._writeIndented;
        _indentCharacter = options._indentCharacter;
        _indentSize = options._indentSize;
        _newLine = options._newLine;
        _ignoreNullValues = options._ignoreNullValues;
        _ignoreReferenceCycles = options._ignoreReferenceCycles;
        _defaultIgnoreCondition = options._defaultIgnoreCondition;
        _allowDtd = options._allowDtd;
        _useNativeReader = options._useNativeReader;
        _xmlEdition = options._xmlEdition;
        _propertyNameCaseInsensitive = options._propertyNameCaseInsensitive;
        _respectRequiredConstructorParameters = options._respectRequiredConstructorParameters;
        _respectNullableAnnotations = options._respectNullableAnnotations;
        _maxDepth = options._maxDepth;
        _maxCharactersInDocument = options._maxCharactersInDocument;
        _maxCharactersFromEntities = options._maxCharactersFromEntities;
        _unmapped = options._unmapped;
        _resolver = options._resolver;
        _dictionaryKeyPolicy = options._dictionaryKeyPolicy;
        foreach (var converter in options._converters) _converters.Add(converter);
    }

    /// <summary>Gets the shared frozen options used when serializer options are omitted or null.</summary>
    /// <remarks>Uses the existing reflection-capable defaults and their caches; not context-owned options.</remarks>
    public static XmlSerializerOptions Default
    {
        [System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode("Default XML serialization may reflect over members removed by trimming.")]
        [System.Diagnostics.CodeAnalysis.RequiresDynamicCode("Default XML serialization may require runtime code generation.")]
        get => XmlSerializer.DefaultOptions;
    }

    public bool IsReadOnly => _isReadOnly;
    public bool WriteIndented { get => _writeIndented; set { VerifyMutable(); _writeIndented = value; } }
    public char IndentCharacter
    {
        get => _indentCharacter;
        set { VerifyMutable(); if (value is not (' ' or '\t')) throw new ArgumentOutOfRangeException(nameof(value)); _indentCharacter = value; }
    }
    public int IndentSize
    {
        get => _indentSize;
        set { VerifyMutable(); if (value is < 0 or > 127) throw new ArgumentOutOfRangeException(nameof(value)); _indentSize = value; }
    }
    public string NewLine
    {
        get => _newLine;
        set
        {
            VerifyMutable();
            ArgumentNullException.ThrowIfNull(value);
            if (value is not ("\n" or "\r\n")) throw new ArgumentOutOfRangeException(nameof(value));
            _newLine = value;
        }
    }
    public bool IgnoreNullValues
    {
        get => _ignoreNullValues;
        set { VerifyMutable(); if (value && _defaultIgnoreCondition != XmlIgnoreCondition.Never) throw new InvalidOperationException("IgnoreNullValues and DefaultIgnoreCondition cannot both be enabled."); _ignoreNullValues = value; }
    }
    /// <summary>Omits optional ordinary element/attribute members on write; Never by default. Required members and Text are unaffected.</summary>
    /// <remarks>Default comparison supports existing scalar value types and enums only; other nonnullable structs throw.
    /// Does not change reads, root values or collection items. Cannot be combined with IgnoreNullValues=true.</remarks>
    public XmlIgnoreCondition DefaultIgnoreCondition
    {
        get => _defaultIgnoreCondition;
        set
        {
            VerifyMutable();
            if (value is not (XmlIgnoreCondition.Never or XmlIgnoreCondition.WhenWritingDefault or XmlIgnoreCondition.WhenWritingNull))
                throw new ArgumentOutOfRangeException(nameof(value));
            if (value != XmlIgnoreCondition.Never && _ignoreNullValues)
                throw new InvalidOperationException("IgnoreNullValues and DefaultIgnoreCondition cannot both be enabled.");
            _defaultIgnoreCondition = value;
        }
    }
    /// <summary>Writes admitted active reference cycles as xsi:nil on write; defaults to false (throw).</summary>
    /// <remarks>Runtime-only option, including supplied options for generated contexts; no generated-default attribute.
    /// Copied by the options copy constructor and immutable after freezing. Does not preserve identity or change reads.
    /// A nonnull cycle remains present under null omission and is validated as nonnull on write;
    /// reading its nil may fail a nonnullable input contract. Converters remain opaque and take precedence.</remarks>
    public bool IgnoreReferenceCycles { get => _ignoreReferenceCycles; set { VerifyMutable(); _ignoreReferenceCycles = value; } }
    public bool AllowDtd { get => _allowDtd; set { VerifyMutable(); _allowDtd = value; } }
    /// <summary>Selects the XML 1.0 recommendation edition for owned processing; Fifth by default.</summary>
    /// <remarks>Namespaces 1.0 Third Edition uses the selected XML name repertoire. This is not a declaration-version or native backend switch.</remarks>
    public Xml10Edition XmlEdition
    {
        get => _xmlEdition;
        set
        {
            VerifyMutable();
            if (value is not (Xml10Edition.Fourth or Xml10Edition.Fifth)) throw new ArgumentOutOfRangeException(nameof(value));
            _xmlEdition = value;
        }
    }
    internal bool FourthEdition => _xmlEdition == Xml10Edition.Fourth;
    /// <summary>Selects the whole native XML parser for byte and decoded-text input before any input is read; defaults to false.</summary>
    /// <remarks>Compatibility option, not a decoder-only switch or a retry on candidate failure.
    /// The default byte reader accepts strict UTF-8 and UTF-16 only. AllowDtd enables the selected parser's
    /// internal-DTD profile, not native DTD parity; external resources remain prohibited on both routes.
    /// Asynchronous scalar/list reads use this selection but do not support DTDs.
    /// Copied with options and immutable after freezing; supplied context options retain this setting.</remarks>
    public bool UseNativeReader { get => _useNativeReader; set { VerifyMutable(); _useNativeReader = value; } }
    /// <summary>Matches ordinary-object member local names ordinally ignoring case on read; namespaces and XML syntax remain case-sensitive.</summary>
    public bool PropertyNameCaseInsensitive { get => _propertyNameCaseInsensitive; set { VerifyMutable(); _propertyNameCaseInsensitive = value; } }
    /// <summary>Requires the selected metadata's declared constructor-argument subset on read; defaults to false.</summary>
    /// <remarks>Input presence only, not nullable validation or a write requirement. Legacy explicit metadata declares no subset.</remarks>
    public bool RespectRequiredConstructorParameters { get => _respectRequiredConstructorParameters; set { VerifyMutable(); _respectRequiredConstructorParameters = value; } }
    /// <summary>Checks present member inputs and non-omitted getter results against immutable nullable metadata; defaults to false.</summary>
    /// <remarks>Does not require missing members or validate defaults, root null or collection elements. Existing omission and XML representation rules remain.</remarks>
    public bool RespectNullableAnnotations { get => _respectNullableAnnotations; set { VerifyMutable(); _respectNullableAnnotations = value; } }
    public int MaxDepth
    {
        get => _maxDepth;
        set { VerifyMutable(); if (value <= 0 || value > 1024) throw new ArgumentOutOfRangeException(nameof(value)); _maxDepth = value; }
    }
    public long MaxCharactersInDocument
    {
        get => _maxCharactersInDocument;
        set { VerifyMutable(); if (value <= 0) throw new ArgumentOutOfRangeException(nameof(value)); _maxCharactersInDocument = value; }
    }
    public long MaxCharactersFromEntities
    {
        get => _maxCharactersFromEntities;
        set { VerifyMutable(); if (value <= 0) throw new ArgumentOutOfRangeException(nameof(value)); _maxCharactersFromEntities = value; }
    }
    public XmlUnmappedMemberHandling UnmappedMemberHandling
    {
        get => _unmapped;
        set { VerifyMutable(); if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value)); _unmapped = value; }
    }
    /// <summary>Transforms string dictionary key values on write only; null preserves keys.</summary>
    /// <remarks>Reads retain literal wire keys, with no inverse transform. Duplicate transformed keys are rejected ordinally.
    /// Policies are caller-owned collaborators; freezing options does not freeze or synchronize them.</remarks>
    public XmlNamingPolicy? DictionaryKeyPolicy { get => _dictionaryKeyPolicy; set { VerifyMutable(); _dictionaryKeyPolicy = value; } }
    public IXmlTypeInfoResolver? TypeInfoResolver { get => _resolver; set { VerifyMutable(); _resolver = value; } }
    public IList<XmlConverter> Converters => _converters;

    public void MakeReadOnly()
    {
        if (_isReadOnly) return;
        lock (_gate)
        {
            if (_isReadOnly) return;
            InitializeConverterCache();
            _isReadOnly = true;
        }
    }

    /// <summary>Freezes these options, optionally making the existing reflection fallback explicit.</summary>
    /// <remarks>Populating a missing resolver requires mutable options. Existing resolvers are never replaced
    /// or invoked. A frozen instance with no resolver rejects true; false preserves parameterless behavior.</remarks>
    [System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode("Populating an unconfigured XML type-info resolver may reflect over members removed by trimming.")]
    [System.Diagnostics.CodeAnalysis.RequiresDynamicCode("Populating an unconfigured XML type-info resolver may require runtime code generation.")]
    public void MakeReadOnly(bool populateMissingResolver)
    {
        if (!populateMissingResolver) { MakeReadOnly(); return; }
        lock (_gate)
        {
            if (_resolver is null)
            {
                VerifyMutable();
                VerifyReflectionContractDiscoveryEnabled();
                _resolver = ReflectionXmlTypeInfoResolver.Instance;
            }
            if (!_isReadOnly) InitializeConverterCache();
            _isReadOnly = true;
        }
    }

    private void InitializeConverterCache()
    {
        foreach (var converter in _converters)
            if (converter is XmlConverterFactory)
            {
                _resolvedConverters = new();
                break;
            }
    }

    internal void VerifyMutable()
    {
        if (_isReadOnly) throw new InvalidOperationException("Options are read-only after their first use.");
    }

    /// <summary>Gets the selected immutable definition, freezing these options and caching success or failure.</summary>
    /// <remarks>This is definition lookup, not converter/binding approval. Resolver and discovery code may run;
    /// no model-operation delegates are dispatched by the lookup engine. Definitions do not acquire an options owner.</remarks>
    [System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [System.Diagnostics.CodeAnalysis.RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public XmlTypeInfo GetTypeInfo(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        _ = XmlSerializer.ValidateRootType(type);
        return GetTypeInfoCore(type);
    }

    /// <summary>Tries to get the selected immutable definition, freezing these options and caching the result.</summary>
    /// <remarks>Only a resolver's normal null result returns false. Invalid types, resolver/discovery failures
    /// and wrong-type definitions still throw. Lookup is not converter/binding approval and does not bind an owner.</remarks>
    [System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [System.Diagnostics.CodeAnalysis.RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public bool TryGetTypeInfo(Type type, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out XmlTypeInfo? typeInfo)
    {
        ArgumentNullException.ThrowIfNull(type);
        _ = XmlSerializer.ValidateRootType(type);
        typeInfo = GetContract(type).Info;
        return typeInfo is not null;
    }

    internal XmlTypeInfo GetTypeInfoCore(Type type)
    {
        var result = GetContract(type);
        return result.Info ?? throw result.Missing!;
    }

    private (XmlTypeInfo? Info, NotSupportedException? Missing) GetContract(Type type)
    {
        MakeReadOnly();
        return _contracts.GetOrAdd(type, static (t, self) => new Lazy<(XmlTypeInfo? Info, NotSupportedException? Missing)>(() =>
        {
            if (self._resolver is null) VerifyReflectionContractDiscoveryEnabled();
            var info = self._resolver is null ? ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(t) : self._resolver.GetTypeInfo(t);
            if (info is null) return (null, new NotSupportedException($"No XML contract was supplied for '{t}'."));
            if (info.Type != t) throw new InvalidOperationException("Resolver returned metadata for a different type.");
            return (info, null);
        }, LazyThreadSafetyMode.ExecutionAndPublication), this).Value;
    }

    internal CollectionShape GetCollection(Type type) => _collections.GetOrAdd(type, CollectionShape.Inspect);

    internal XmlConverter? FindConverter(Type type)
    {
        if (_resolvedConverters is not null) return ResolveConverter(type);
        foreach (var converter in _converters)
            if (converter.Type == type) return converter;
        return null;
    }

    private XmlConverter? ResolveConverter(Type type)
    {
        var cache = _resolvedConverters!;
        lock (_gate)
            if (cache.TryGetValue(type, out var cached)) return cached;

        var active = s_resolvingConverters ??= new();
        var key = (this, type);
        if (!active.Add(key)) throw new InvalidOperationException($"Recursive XML converter resolution for '{type}'.");
        XmlConverter? result = null;
        try
        {
            // User callbacks, including ordinary converter Type getters, run outside the gate.
            foreach (var converter in _converters)
            {
                if (converter is XmlConverterFactory factory)
                {
                    if (!factory.CanConvert(type)) continue;
                    result = factory.CreateConverter(type, this);
                    if (result is null || result is XmlConverterFactory || result.Type != type)
                        throw new InvalidOperationException($"Converter factory returned an invalid converter for '{type}'.");
                    break;
                }
                if (converter.Type == type) { result = converter; break; }
            }
        }
        finally
        {
            active.Remove(key);
        }

        // Publish only completed resolutions, including misses; all successful racers use the winner.
        lock (_gate)
        {
            if (cache.TryGetValue(type, out var winner)) return winner;
            cache.Add(type, result);
            return result;
        }
    }

    /// <summary>Creates a bounded document reader implementing <see cref="ICoreXmlNamespaceResolver"/>. Leaves input open; freezes these options.</summary>
    /// <remarks>Defaults to strict UTF-8/UTF-16 and a bounded initial physical fill. DTDs are prohibited unless
    /// AllowDtd enables the bounded internal-DTD candidate. UseNativeReader selects the whole native reader
    /// before input; no retry or replay. Neither route permits external resources.</remarks>
    public CoreXmlReader CreateReader(Stream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        MakeReadOnly();
        if (UseNativeReader) return CreateNativeReader(input);
        var reader = CreatePublicByteReader(input);
        reader.PrimeDecodedInput();
        return reader;
    }

    /// <summary>Creates a bounded, nonvalidating candidate event reader. Leaves input open; freezes these options.</summary>
    /// <remarks>Strict UTF-8/UTF-16 with bounded initial fill. AllowDtd enables only the existing internal-DTD
    /// profile; external resources remain prohibited. Unresolved references are observations, not replacement
    /// text. Incomplete attribute Value/GetAttribute and composite content, fragment and subtree helpers are
    /// unsupported; use Read and ReadAttributeValue. UseNativeReader is rejected before reading input.
    /// This is not a validating reader or a complete-value serializer entry point.</remarks>
    public CoreXmlReader CreateEventReader(Stream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        MakeReadOnly();
        if (UseNativeReader) throw new NotSupportedException("Event observation requires the candidate reader.");
        var reader = CreatePublicByteReader(input, eventObservation: true);
        reader.PrimeDecodedInput();
        return reader;
    }

    /// <summary>Creates a bounded, nonvalidating decoded-text candidate event reader. Leaves input open; freezes these options.</summary>
    /// <remarks>Has the same event-only restrictions as CreateEventReader(Stream). Encoding declarations do
    /// not change TextReader decoding. Performs bounded initial fill; rejects UseNativeReader before input.
    /// AllowDtd does not permit external resources or establish normative internal-DTD validation.</remarks>
    public CoreXmlReader CreateEventReader(TextReader input)
    {
        ArgumentNullException.ThrowIfNull(input);
        MakeReadOnly();
        if (UseNativeReader) throw new NotSupportedException("Event observation requires the candidate reader.");
        var reader = new DepthLimitedXmlReader(CreateDecodedCandidate(input, eventObservation: true), this, normalizeParserFailures: true);
        reader.PrimeDecodedInput();
        return reader;
    }

    /// <summary>Consumes a whole document and reports supported internal-DTD validity. Leaves input open; freezes these options.</summary>
    /// <remarks>Requires AllowDtd=true and UseNativeReader=false before input is read. Uses the strict
    /// UTF-8/UTF-16 candidate event facade, with the same bounded initial fill, namespaces and quotas.
    /// No DTD or unavailable evidence yields Incomplete unless a definite violation is observed.
    /// Parsing, syntax, policy, resource and I/O failures throw; there is no retry or fallback.</remarks>
    public XmlDtdValidationResult ValidateInternalDtd(Stream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        AdmitInternalDtdValidation();
        using var reader = CreatePublicByteReader(input, eventObservation: true);
        return reader.ValidateInternalDtd();
    }

    /// <summary>Consumes a whole decoded document and reports supported internal-DTD validity. Leaves input open; freezes these options.</summary>
    /// <remarks>Has the same validation and failure contract as ValidateInternalDtd(Stream).
    /// Encoding declarations cannot change the TextReader's decoding.</remarks>
    public XmlDtdValidationResult ValidateInternalDtd(TextReader input)
    {
        ArgumentNullException.ThrowIfNull(input);
        AdmitInternalDtdValidation();
        using var reader = new DepthLimitedXmlReader(CreateDecodedCandidate(input, eventObservation: true), this, normalizeParserFailures: true);
        return reader.ValidateInternalDtd();
    }

    private void AdmitInternalDtdValidation()
    {
        MakeReadOnly();
        if (!AllowDtd || UseNativeReader)
            throw new NotSupportedException("Internal-DTD validation requires AllowDtd=true and UseNativeReader=false.");
    }

    // Callers select from these actual frozen options, never from decoder/input failure.
    // No initial fill here: awaited serializer construction must never perform synchronous I/O.
    internal DepthLimitedXmlReader CreatePublicByteReader(Stream input, bool eventObservation = false)
    {
        ArgumentNullException.ThrowIfNull(input);
        MakeReadOnly();
        var candidate = new Internal.Reader.CandidateXmlReader(input, allowDtd: AllowDtd,
            documentLimit: MaxCharactersInDocument, entityLimit: MaxCharactersFromEntities,
            elementDepthLimit: MaxDepth, entityDepthLimit: CandidateEntityDepthLimit,
            contentModelDepthLimit: CandidateContentModelDepthLimit, strictUtf8Utf16: true,
            eventObservation: eventObservation, fourthEdition: FourthEdition);
        return new DepthLimitedXmlReader(candidate, this, normalizeParserFailures: true);
    }

    internal void VerifyNativeReaderEdition()
    {
        if (FourthEdition)
            throw new NotSupportedException("The native XML reader does not support explicit XML 1.0 Fourth Edition selection.");
    }

    private CoreXmlReader CreateNativeReader(Stream input)
    {
        VerifyNativeReaderEdition();
        var transport = new BomObservingStream(input);
        return new FrameworkNativeReaderAdapter(new FrameworkNativeReaderGuard(XmlReader.Create(transport, ReaderSettings()), MaxDepth, transport, trustedDtdSubset: AllowDtd, factoryNativeReader: true));
    }

    private CoreXmlReader CreateNativeReader(TextReader input)
    {
        VerifyNativeReaderEdition();
        return new FrameworkNativeReaderAdapter(new FrameworkNativeReaderGuard(XmlReader.Create(input, ReaderSettings()), MaxDepth, trustedDtdSubset: AllowDtd, factoryNativeReader: true));
    }

    /// <summary>Creates a bounded decoded-text reader implementing <see cref="ICoreXmlNamespaceResolver"/>; encoding declarations cannot change the TextReader's decoding. The default candidate performs an initial bounded physical read without parsing. Leaves input open; freezes these options.</summary>
    /// <remarks>AllowDtd enables the selected parser's internal-DTD profile. UseNativeReader selects the whole
    /// native parser before input; no retry or replay. Neither route permits external resources.</remarks>
    public CoreXmlReader CreateReader(TextReader input)
    {
        ArgumentNullException.ThrowIfNull(input);
        MakeReadOnly();
        if (UseNativeReader) return CreateNativeReader(input);
        var reader = new DepthLimitedXmlReader(CreateDecodedCandidate(input), this, normalizeParserFailures: true);
        reader.PrimeDecodedInput();
        return reader;
    }

    // Private qualification retains raw parser failures, independently of public selection.
    // These independent parser ceilings are not native-reader parity or element depth.
    private const int CandidateEntityDepthLimit = 64;
    private const int CandidateContentModelDepthLimit = 64;

    internal CoreXmlReader CreateCandidateReader(Stream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        MakeReadOnly();
        var candidate = new Internal.Reader.CandidateXmlReader(input, allowDtd: AllowDtd,
            documentLimit: MaxCharactersInDocument, entityLimit: MaxCharactersFromEntities,
            elementDepthLimit: MaxDepth, entityDepthLimit: CandidateEntityDepthLimit,
            contentModelDepthLimit: CandidateContentModelDepthLimit, fourthEdition: FourthEdition);
        return new DepthLimitedXmlReader(candidate, this);
    }

    internal CoreXmlReader CreateCandidateReader(TextReader input)
    {
        ArgumentNullException.ThrowIfNull(input);
        MakeReadOnly();
        return new DepthLimitedXmlReader(CreateDecodedCandidate(input), this);
    }

    private Internal.Reader.CandidateXmlReader CreateDecodedCandidate(TextReader input, bool eventObservation = false) =>
        new(input, allowDtd: AllowDtd,
            documentLimit: MaxCharactersInDocument, entityLimit: MaxCharactersFromEntities,
            elementDepthLimit: MaxDepth, entityDepthLimit: CandidateEntityDepthLimit,
            contentModelDepthLimit: CandidateContentModelDepthLimit,
            eventObservation: eventObservation, fourthEdition: FourthEdition);

    internal XmlReaderSettings ReaderSettings() => new()
    {
        DtdProcessing = AllowDtd ? DtdProcessing.Parse : DtdProcessing.Prohibit,
        XmlResolver = AllowDtd ? RejectingXmlResolver.Instance : null,
        MaxCharactersInDocument = MaxCharactersInDocument,
        MaxCharactersFromEntities = MaxCharactersFromEntities,
        ConformanceLevel = ConformanceLevel.Document,
        CheckCharacters = true,
        CloseInput = false,
        IgnoreComments = false,
        IgnoreProcessingInstructions = false
    };

    // Finite synchronous candidate transport; owned-output selection lives in XmlSerializer.
    internal CoreXmlWriter CreateCandidateWriter(Stream output)
    {
        ArgumentNullException.ThrowIfNull(output);
        MakeReadOnly();
        return Internal.Writer.FifthEditionXmlWriter.Create(output, this);
    }

    internal CoreXmlWriter CreateCandidateWriter(TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(output);
        MakeReadOnly();
        return Internal.Writer.FifthEditionXmlWriter.Create(output, this);
    }

    internal XmlWriterSettings WriterSettings() => new()
    {
        Encoding = new UTF8Encoding(false, true),
        OmitXmlDeclaration = true,
        Indent = false, // The serializer owns layout only within known element-only content.
        CheckCharacters = true,
        CloseOutput = false,
        NewLineHandling = NewLineHandling.Entitize,
        ConformanceLevel = ConformanceLevel.Document
    };

    private sealed class ConverterCollection(XmlSerializerOptions owner) : Collection<XmlConverter>
    {
        protected override void InsertItem(int index, XmlConverter item) { owner.VerifyMutable(); ArgumentNullException.ThrowIfNull(item); base.InsertItem(index, item); }
        protected override void SetItem(int index, XmlConverter item) { owner.VerifyMutable(); ArgumentNullException.ThrowIfNull(item); base.SetItem(index, item); }
        protected override void RemoveItem(int index) { owner.VerifyMutable(); base.RemoveItem(index); }
        protected override void ClearItems() { owner.VerifyMutable(); base.ClearItems(); }
    }
}
