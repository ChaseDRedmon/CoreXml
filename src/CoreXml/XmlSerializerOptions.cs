using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Text;

namespace CoreXml;

public enum XmlUnmappedMemberHandling { Skip, Disallow }

internal static class XmlFastPathOptionFlags
{
    internal const uint None = 0;
    internal const uint ConvertersSafeForFastPath = 1u << 0;
    internal const uint HasDataContractDateTimeOffset = 1u << 1;
    internal const uint HasDataContractEnumConverter = 1u << 2;
    internal const uint HasCustomConverters = 1u << 3;
    internal const uint HasAnyConverters = 1u << 4;
    internal const uint HasNamespacePrefixes = 1u << 5;
    internal const uint FastWriteDataContractEligible = 1u << 6;
    internal const uint FastWriteStrictEligible = 1u << 7;
    internal const uint SimpleFastWriteCacheEligible = 1u << 8;
    internal const uint FastReadEligible = 1u << 9;
    internal const uint SimpleFastReadCacheEligible = 1u << 10;
}

/// <summary>Configure before first use. Concurrent reads/serialization are supported after freezing.</summary>
public sealed class XmlSerializerOptions
{
    private readonly Lock _gate = new();
    private volatile bool _isReadOnly;
    private bool _ignoreReferenceCycles, _allowLatin1AndWindows1252, _allowAdditionalEncodings;
    private EncodingProvider? _encodingProvider;
    private IXmlExternalResourceResolver? _externalDtdResolver;
    private XmlExternalDtdLimits _externalDtdLimits = XmlExternalDtdLimits.Default;
    private string _baseUri = "";
    private XmlReferenceHandler? _referenceHandler;
    private Mtom.XmlXopResolver? _xopResolver;
    private int _mtomThresholdBytes = Mtom.XmlXopLimits.DefaultMtomThresholdBytes;
    private Xml10Edition _xmlEdition = Xml10Edition.Fifth;
    private XmlVersion _xmlVersion = XmlVersion.Xml10;
    private bool _writeIndented, _ignoreNullValues, _allowDtd, _propertyNameCaseInsensitive, _respectRequiredConstructorParameters, _respectNullableAnnotations;
    private bool _useCollectionPropertyNameAsItemName, _useXsiTypeDiscriminator, _inferClosedTypePolymorphism, _preserveInitOnlyPropertyDefaults, _applyDefaultValuesOnRead;
    private bool? _omitXmlDeclaration;
    private bool _rejectProcessingInstructions;
    private DiscriminatorName? _typeDiscriminator;
    internal const int DefaultMaxAttributes = 256;
    internal const int DefaultMaxNameLength = 4096;
    internal const int DefaultMaxNamespaceDeclarations = Internal.Reader.ReaderNamespaceContext.DefaultMaxActiveBindings;
    private int _maxDepth = 64;
    private int _maxAttributes = DefaultMaxAttributes;
    private int _maxNameLength = DefaultMaxNameLength;
    private int _maxNamespaceDeclarations = DefaultMaxNamespaceDeclarations;
    private int _defaultBufferSize = 16 * 1024;
    private char _indentCharacter = ' ';
    private int _indentSize = 2;
    private string _newLine = Environment.NewLine;
    private long _maxCharactersInDocument = 16 * 1024 * 1024, _maxCharactersFromEntities = 1024 * 1024;
    private XmlUnmappedMemberHandling _unmapped;
    private XmlIgnoreCondition _defaultIgnoreCondition;
    private IXmlTypeInfoResolver? _resolver;
    private XmlNamingPolicy? _dictionaryKeyPolicy;
    private XmlNamingPolicy? _propertyNamingPolicy;
    private XmlSerializerNamespaces? _namespaces;
    private volatile XmlSerializerNamespaces? _frozenNamespaces;
    private ConcurrentDictionary<Type, Lazy<(XmlTypeInfo? Info, NotSupportedException? Missing)>>? _contracts;
    private volatile ConcurrentDictionary<Type, XmlTypeInfo>? _typedContracts;
    private ConcurrentDictionary<Type, CollectionShape>? _collections;
    private readonly ConverterCollection _converters;
    private readonly UnionClassifierCollection _unionClassifiers;
    private volatile XmlConverter[]? _frozenConverters;
    private volatile XmlUnionTypeClassifierFactory[]? _frozenUnionClassifiers;
    private uint _fastPathFlags;
    private volatile ConcurrentDictionary<Type, XmlConverter?>? _resolvedConverters;
    private volatile ConcurrentDictionary<Type, XmlConverter?>? _resolvedTypeAttributeConverters;
    private volatile ConcurrentDictionary<Type, object>? _streamingReadPlans;
    private volatile ConcurrentDictionary<Type, bool>? _graphContainsUnionCache;

    internal ConcurrentDictionary<Type, object> StreamingReadPlans =>
        _streamingReadPlans ?? Interlocked.CompareExchange(ref _streamingReadPlans, new ConcurrentDictionary<Type, object>(), null) ?? _streamingReadPlans;

    internal ConcurrentDictionary<Type, bool> GraphContainsUnionCache =>
        _graphContainsUnionCache ?? Interlocked.CompareExchange(ref _graphContainsUnionCache, new ConcurrentDictionary<Type, bool>(), null) ?? _graphContainsUnionCache;
    [ThreadStatic]
    private static HashSet<(XmlSerializerOptions Options, Type Type)>? s_resolvingConverters;

    [System.Diagnostics.CodeAnalysis.FeatureSwitchDefinition("CoreXml.Serialization.EnableReflectionContractDiscovery")]
    internal static bool IsReflectionContractDiscoveryEnabled => ReflectionDiscoveryPolicy.Enabled;

    private static class ReflectionDiscoveryPolicy
    {
        internal static readonly bool Enabled =
            !AppContext.TryGetSwitch("CoreXml.Serialization.EnableReflectionContractDiscovery", out bool enabled) || enabled;
    }

    internal static void VerifyReflectionContractDiscoveryEnabled()
    {
        if (!IsReflectionContractDiscoveryEnabled)
            throw new InvalidOperationException("Reflection-based XML contract discovery is disabled by the CoreXml.Serialization.EnableReflectionContractDiscovery switch.");
    }

    public XmlSerializerOptions()
    {
        _converters = new(this);
        _unionClassifiers = new(this);
    }

    /// <summary>Copies configuration and registrations into fresh, mutable options with empty caches.</summary>
    /// <remarks>Resolver, converter and naming-policy instances are shared, not cloned or synchronized. A context resolver
    /// still belongs to its original context; copying does not rebind that context's Options.
    /// Concurrent mutation of the source while copying is unsupported.</remarks>
    public XmlSerializerOptions(XmlSerializerOptions options) : this()
    {
        ArgumentNullException.ThrowIfNull(options);
        // Keep distinct, empty caches on copied settings, even before first use.
        _contracts = new();
        _collections = new();
        _writeIndented = options._writeIndented;
        _indentCharacter = options._indentCharacter;
        _indentSize = options._indentSize;
        _newLine = options._newLine;
        _ignoreNullValues = options._ignoreNullValues;
        _ignoreReferenceCycles = options._ignoreReferenceCycles;
        _referenceHandler = options._referenceHandler;
        _xopResolver = options._xopResolver;
        _mtomThresholdBytes = options._mtomThresholdBytes;
        _defaultIgnoreCondition = options._defaultIgnoreCondition;
        _allowDtd = options._allowDtd;
        _externalDtdResolver = options._externalDtdResolver;
        _externalDtdLimits = options._externalDtdLimits;
        _baseUri = options._baseUri;
        _allowLatin1AndWindows1252 = options._allowLatin1AndWindows1252;
        _allowAdditionalEncodings = options._allowAdditionalEncodings;
        _encodingProvider = options._encodingProvider;
        _xmlEdition = options._xmlEdition;
        _xmlVersion = options._xmlVersion;
        _propertyNameCaseInsensitive = options._propertyNameCaseInsensitive;
        _respectRequiredConstructorParameters = options._respectRequiredConstructorParameters;
        _respectNullableAnnotations = options._respectNullableAnnotations;
        _useCollectionPropertyNameAsItemName = options._useCollectionPropertyNameAsItemName;
        _useXsiTypeDiscriminator = options._useXsiTypeDiscriminator;
        _typeDiscriminator = options._typeDiscriminator;
        _inferClosedTypePolymorphism = options._inferClosedTypePolymorphism;
        _preserveInitOnlyPropertyDefaults = options._preserveInitOnlyPropertyDefaults;
        _applyDefaultValuesOnRead = options._applyDefaultValuesOnRead;
        _omitXmlDeclaration = options._omitXmlDeclaration;
        _rejectProcessingInstructions = options._rejectProcessingInstructions;
        _maxDepth = options._maxDepth;
        _maxAttributes = options._maxAttributes;
        _maxNameLength = options._maxNameLength;
        _maxNamespaceDeclarations = options._maxNamespaceDeclarations;
        _defaultBufferSize = options._defaultBufferSize;
        _maxCharactersInDocument = options._maxCharactersInDocument;
        _maxCharactersFromEntities = options._maxCharactersFromEntities;
        _unmapped = options._unmapped;
        _resolver = options._resolver;
        _dictionaryKeyPolicy = options._dictionaryKeyPolicy;
        _propertyNamingPolicy = options._propertyNamingPolicy;
        if (options._namespaces is { } namespaces) _namespaces = namespaces.Clone();
        foreach (var converter in options._converters) _converters.Add(converter);
        foreach (var classifier in options._unionClassifiers) _unionClassifiers.Add(classifier);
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
    public bool IgnoreReferenceCycles
    {
        get => _ignoreReferenceCycles;
        set
        {
            VerifyMutable();
            if (value && _referenceHandler is not null)
                throw new InvalidOperationException("IgnoreReferenceCycles cannot be combined with ReferenceHandler.");
            _ignoreReferenceCycles = value;
        }
    }

    /// <summary>Configures object identity preservation (<see cref="XmlReferenceHandler.Preserve"/>) or cycle handling (<see cref="XmlReferenceHandler.IgnoreCycles"/>).</summary>
    public XmlReferenceHandler? ReferenceHandler
    {
        get => _referenceHandler;
        set
        {
            VerifyMutable();
            if (value is not null && _ignoreReferenceCycles)
                throw new InvalidOperationException("ReferenceHandler cannot be combined with IgnoreReferenceCycles.");
            _referenceHandler = value;
        }
    }

    internal bool PreservesReferences => _referenceHandler?.HandlingMode == XmlReferenceHandlingMode.Preserve;
    internal bool EffectiveIgnoreReferenceCycles => _ignoreReferenceCycles || _referenceHandler?.HandlingMode == XmlReferenceHandlingMode.IgnoreCycles;

    /// <summary>
    /// Gets or sets an optional <see cref="Mtom.XmlXopResolver"/> enabling W3C XOP/MTOM
    /// <c>&lt;xop:Include href="cid:..."/&gt;</c> optimization for binary and <see cref="Stream"/> payloads.
    /// Defaults to <see langword="null"/> (inline Base64).
    /// </summary>
    public Mtom.XmlXopResolver? XopResolver
    {
        get => _xopResolver;
        set { VerifyMutable(); _xopResolver = value; }
    }

    /// <summary>
    /// Gets or sets the minimum binary payload size in bytes before emitting <c>&lt;xop:Include&gt;</c>
    /// when <see cref="XopResolver"/> is configured. Defaults to 768 bytes.
    /// </summary>
    public int MtomThresholdBytes
    {
        get => _mtomThresholdBytes;
        set
        {
            VerifyMutable();
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _mtomThresholdBytes = value;
        }
    }
    public bool AllowDtd { get => _allowDtd; set { VerifyMutable(); _allowDtd = value; } }

    /// <summary>
    /// Opt-in application resolver for external DTD subsets, external parameter entities, and external parsed general entities.
    /// Defaults to <see langword="null"/> (all external DTD and entity resources remain prohibited).
    /// Requires <see cref="AllowDtd"/> to also be <see langword="true"/>; setting a resolver alone does not enable DTD processing.
    /// </summary>
    public IXmlExternalResourceResolver? ExternalDtdResolver
    {
        get => _externalDtdResolver;
        set { VerifyMutable(); _externalDtdResolver = value; }
    }

    /// <summary>
    /// Safety and resource ceilings enforced when <see cref="AllowDtd"/> is <see langword="true"/> and <see cref="ExternalDtdResolver"/> is configured.
    /// Defaults to <see cref="XmlExternalDtdLimits.Default"/>.
    /// </summary>
    public XmlExternalDtdLimits ExternalDtdLimits
    {
        get => _externalDtdLimits;
        set { VerifyMutable(); ArgumentNullException.ThrowIfNull(value); _externalDtdLimits = value; }
    }

    /// <summary>
    /// Optional document base URI supplied to <see cref="ExternalDtdResolver"/> and reported by reader locations (defaults to <c>""</c>).
    /// </summary>
    public string BaseUri
    {
        get => _baseUri;
        set { VerifyMutable(); ArgumentNullException.ThrowIfNull(value); _baseUri = value; }
    }
    /// <summary>Allows ISO-8859-1 (latin1) and Windows-1252 (cp1252) declarations in owned document-byte readers; false by default.</summary>
    /// <remarks>Runtime-only setting, copied and frozen with the other options. Names are case-insensitive.
    /// Does not change decoded-text readers, UTF-8 token readers, writing, DTD admission or resource limits.</remarks>
    public bool AllowLatin1AndWindows1252 { get => _allowLatin1AndWindows1252; set { VerifyMutable(); _allowLatin1AndWindows1252 = value; } }

    /// <summary>
    /// Opts into additional XML character encodings beyond UTF-8/UTF-16 (including UTF-32, US-ASCII, ISO-8859-1, Windows-1252,
    /// and regional or custom encodings resolved through <see cref="EncodingProvider"/> or globally registered .NET providers).
    /// Defaults to <see langword="false"/>.
    /// </summary>
    public bool AllowAdditionalEncodings { get => _allowAdditionalEncodings; set { VerifyMutable(); _allowAdditionalEncodings = value; } }

    /// <summary>
    /// Optional per-options <see cref="System.Text.EncodingProvider"/> queried before globally registered .NET providers when
    /// decoding non-UTF-8/UTF-16 XML declarations (such as Shift_JIS, EUC-JP, ISO-2022-JP, ISO-8859-2, or custom codecs).
    /// Setting a non-null provider opts into additional encoding resolution without requiring global registration.
    /// </summary>
    public EncodingProvider? EncodingProvider { get => _encodingProvider; set { VerifyMutable(); _encodingProvider = value; } }

    internal bool EffectiveAllowAdditionalEncodings => _allowAdditionalEncodings || _encodingProvider is not null;
    /// <summary>Selects the XML 1.0 recommendation edition for owned processing; Fifth by default.</summary>
    /// <remarks>Namespaces 1.0 Third Edition uses the selected XML name repertoire. This is not a declaration-version or native backend switch.</remarks>
    public Xml10Edition XmlEdition
    {
        get => _xmlEdition;
        set
        {
            VerifyMutable();
            if (value is not (Xml10Edition.Fourth or Xml10Edition.Fifth)) throw new ArgumentOutOfRangeException(nameof(value));
            if (value == Xml10Edition.Fourth && _xmlVersion == XmlVersion.Xml11)
                throw new InvalidOperationException("XML 1.1 cannot be combined with XML 1.0 Fourth Edition.");
            _xmlEdition = value;
        }
    }
    internal bool FourthEdition => _xmlEdition == Xml10Edition.Fourth;

    /// <summary>
    /// Selects the XML recommendation version (XML 1.0 or opt-in XML 1.1 / Namespaces 1.1 Second Edition).
    /// Defaults to <see cref="XmlVersion.Xml10"/>. Cannot be combined with <see cref="Xml10Edition.Fourth"/>.
    /// </summary>
    public XmlVersion XmlVersion
    {
        get => _xmlVersion;
        set
        {
            VerifyMutable();
            if (value is not (XmlVersion.Xml10 or XmlVersion.Xml11)) throw new ArgumentOutOfRangeException(nameof(value));
            if (value == XmlVersion.Xml11 && _xmlEdition == Xml10Edition.Fourth)
                throw new InvalidOperationException("XML 1.1 cannot be combined with XML 1.0 Fourth Edition.");
            _xmlVersion = value;
        }
    }
    internal bool IsXml11 => _xmlVersion == XmlVersion.Xml11;
    /// <summary>Matches ordinary-object member local names ordinally ignoring case on read; namespaces and XML syntax remain case-sensitive.</summary>
    public bool PropertyNameCaseInsensitive { get => _propertyNameCaseInsensitive; set { VerifyMutable(); _propertyNameCaseInsensitive = value; } }
    /// <summary>Requires the selected metadata's declared constructor-argument subset on read; defaults to false.</summary>
    /// <remarks>Input presence only, not nullable validation or a write requirement. Legacy explicit metadata declares no subset.</remarks>
    public bool RespectRequiredConstructorParameters { get => _respectRequiredConstructorParameters; set { VerifyMutable(); _respectRequiredConstructorParameters = value; } }
    /// <summary>Checks present member inputs and non-omitted getter results against immutable nullable metadata; defaults to false.</summary>
    /// <remarks>Does not require missing members or validate defaults, root null or collection elements. Existing omission and XML representation rules remain.</remarks>
    public bool RespectNullableAnnotations { get => _respectNullableAnnotations; set { VerifyMutable(); _respectNullableAnnotations = value; } }
    /// <summary>Uses the collection member's element name and namespace as item element names for non-dictionary collections; defaults to false (&lt;Item&gt;).</summary>
    public bool UseCollectionPropertyNameAsItemName { get => _useCollectionPropertyNameAsItemName; set { VerifyMutable(); _useCollectionPropertyNameAsItemName = value; } }
    /// <summary>Uses standard XML Schema instance xsi:type discriminators for root, member and collection-item polymorphism; defaults to false.</summary>
    public bool UseXsiTypeDiscriminator
    {
        get => _useXsiTypeDiscriminator;
        set
        {
            VerifyMutable();
            if (value && _typeDiscriminator is not null)
                throw new InvalidOperationException("UseXsiTypeDiscriminator and TypeDiscriminatorAttribute cannot both be enabled.");
            _useXsiTypeDiscriminator = value;
        }
    }
    /// <summary>Uses a custom attribute for allowlisted polymorphic roots, members, collection items and dictionary values.</summary>
    /// <remarks>Null retains the default root-only discriminator unless UseXsiTypeDiscriminator is enabled.
    /// The local name and tokens are Fourth Edition NCNames. The optional namespace must use visible ASCII
    /// and cannot be the XML, xmlns or XML Schema instance namespace. This setting does not configure unions.</remarks>
    public XmlExpandedName? TypeDiscriminatorAttribute
    {
        get => _typeDiscriminator?.Name;
        set
        {
            VerifyMutable();
            if (value is null) { _typeDiscriminator = null; return; }
            if (_useXsiTypeDiscriminator)
                throw new InvalidOperationException("UseXsiTypeDiscriminator and TypeDiscriminatorAttribute cannot both be enabled.");
            Internal.XmlNameValidation.VerifyFourthEditionNCName(value.Name);
            if (value.Name is "xmlns" || value.Namespace is Utf8XmlNamespaceScope.XmlnsNamespace or
                "http://www.w3.org/XML/1998/namespace" or "http://www.w3.org/2001/XMLSchema-instance")
                throw new ArgumentException("The discriminator cannot use a reserved XML attribute or namespace.", nameof(value));
            if (value.Namespace.AsSpan().IndexOfAnyExceptInRange('!', '~') >= 0)
                throw new ArgumentException("The discriminator namespace must contain only visible ASCII characters.", nameof(value));
            _typeDiscriminator = new DiscriminatorName(value);
        }
    }

    // The immutable configuration is shared by copies. No per-operation transcoding is needed.
    private sealed class DiscriminatorName(XmlExpandedName name)
    {
        internal XmlExpandedName Name { get; } = name;
        internal byte[] LocalUtf8 { get; } = Encoding.UTF8.GetBytes(name.Name);
        internal byte[] NamespaceUtf8 { get; } = Encoding.UTF8.GetBytes(name.Namespace);
    }

    internal bool UsesNestedDiscriminator => _useXsiTypeDiscriminator || _typeDiscriminator is not null;
    internal byte[]? DiscriminatorLocalUtf8 => _typeDiscriminator?.LocalUtf8;
    internal byte[]? DiscriminatorNamespaceUtf8 => _typeDiscriminator?.NamespaceUtf8;

    /// <summary>Enables opt-in discovery of polymorphic derived types from C# 15 <c>closed</c> type hierarchies; defaults to false.</summary>
    public bool InferClosedTypePolymorphism { get => _inferClosedTypePolymorphism; set { VerifyMutable(); _inferClosedTypePolymorphism = value; } }
    /// <summary>Preserves constructor and property-initializer defaults for omitted <see langword="init"/>-only properties by invoking their setters only when present in XML; defaults to false to preserve existing XML wire behavior.</summary>
    public bool PreserveInitOnlyPropertyDefaults { get => _preserveInitOnlyPropertyDefaults; set { VerifyMutable(); _preserveInitOnlyPropertyDefaults = value; } }
    /// <summary>Applies declared <see cref="System.ComponentModel.DefaultValueAttribute"/> values to omitted members during deserialization; defaults to false.</summary>
    public bool ApplyDefaultValuesOnRead { get => _applyDefaultValuesOnRead; set { VerifyMutable(); _applyDefaultValuesOnRead = value; } }
    /// <summary>Gets or sets whether to omit the XML declaration (<c>&lt;?xml ...?&gt;</c>) when serializing. Defaults to <see langword="true"/> for XML 1.0 and <see langword="false"/> for XML 1.1.</summary>
    public bool OmitXmlDeclaration
    {
        get => _omitXmlDeclaration ?? !IsXml11;
        set { VerifyMutable(); _omitXmlDeclaration = value; }
    }

    /// <summary>Gets or sets whether processing instructions (<c>&lt;?target ...?&gt;</c>) are rejected with <see cref="XmlProcessingException"/> anywhere in a document. Leading XML declarations (<c>&lt;?xml ...?&gt;</c>) remain allowed. Defaults to <see langword="false"/>.</summary>
    public bool RejectProcessingInstructions
    {
        get => _rejectProcessingInstructions;
        set { VerifyMutable(); _rejectProcessingInstructions = value; }
    }

    /// <summary>Gets or sets the maximum number of ordinary (non-namespace) attributes permitted on a single start tag (default 256). Must be greater than zero.</summary>
    public int MaxAttributes
    {
        get => _maxAttributes;
        set { VerifyMutable(); ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value); _maxAttributes = value; }
    }

    /// <summary>Gets or sets the maximum XML name length in UTF-8 bytes permitted for element names, attribute names, and processing-instruction targets (default 4096). Must be greater than zero.</summary>
    public int MaxNameLength
    {
        get => _maxNameLength;
        set { VerifyMutable(); ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value); _maxNameLength = value; }
    }

    /// <summary>Gets or sets the maximum number of active <c>xmlns</c> / <c>xmlns:*</c> namespace declarations permitted (default 65,536). Must be greater than zero.</summary>
    public int MaxNamespaceDeclarations
    {
        get => _maxNamespaceDeclarations;
        set { VerifyMutable(); ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value); _maxNamespaceDeclarations = value; }
    }

    internal bool HasDefaultReadSecurityOptions =>
        !_rejectProcessingInstructions &&
        _maxAttributes == DefaultMaxAttributes &&
        _maxNameLength == DefaultMaxNameLength &&
        _maxNamespaceDeclarations == DefaultMaxNamespaceDeclarations;

    public int MaxDepth
    {
        get => _maxDepth;
        set { VerifyMutable(); if (value <= 0 || value > 1024) throw new ArgumentOutOfRangeException(nameof(value)); _maxDepth = value; }
    }
    /// <summary>Gets or sets the default buffer size / flush threshold in bytes for streaming asynchronous operations (default 16,384).</summary>
    public int DefaultBufferSize
    {
        get => _defaultBufferSize;
        set { VerifyMutable(); ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value); _defaultBufferSize = value; }
    }
    public long MaxCharactersInDocument
    {
        get => _maxCharactersInDocument;
        set { VerifyMutable(); ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value); _maxCharactersInDocument = value; }
    }
    public long MaxCharactersFromEntities
    {
        get => _maxCharactersFromEntities;
        set { VerifyMutable(); ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value); _maxCharactersFromEntities = value; }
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
    /// <summary>Transforms implicit XML member local names on reflection contracts when not overridden by explicit XML mapping attributes or <see cref="XmlNamingPolicyAttribute"/>.</summary>
    /// <remarks>Explicit <see cref="XmlElementAttribute"/> and <see cref="XmlAttributeAttribute"/> names always take precedence.
    /// Policies are caller-owned collaborators; freezing options does not freeze or synchronize them.</remarks>
    public XmlNamingPolicy? PropertyNamingPolicy { get => _propertyNamingPolicy; set { VerifyMutable(); _propertyNamingPolicy = value; } }
    public IXmlTypeInfoResolver? TypeInfoResolver { get => _resolver; set { VerifyMutable(); _resolver = value; } }
    /// <summary>Gets or sets optional namespace prefix mappings hoisted onto the serialized root element.</summary>
    public XmlSerializerNamespaces? Namespaces { get => _namespaces; set { VerifyMutable(); _namespaces = value; } }
    internal XmlSerializerNamespaces? FrozenNamespaces => _frozenNamespaces;
    internal bool HasNamespacePrefixes => _frozenNamespaces is { Count: > 0 } || _namespaces is { Count: > 0 };
    internal uint FastPathFlags => _isReadOnly ? _fastPathFlags : ComputeFastPathFlags(_converters);
    internal System.Collections.Concurrent.ConcurrentDictionary<XmlTypeInfo, object>? PrefixedFastWritePlans;
    public IList<XmlConverter> Converters => _converters;
    public IList<XmlUnionTypeClassifierFactory> UnionClassifiers => _unionClassifiers;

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
        if (_namespaces is { } namespaces)
        {
            namespaces.ValidateForEdition(_xmlEdition);
            XmlSerializerNamespaces frozenNs = namespaces.FreezeClone();
            _namespaces = frozenNs;
            _frozenNamespaces = frozenNs.Count > 0 ? frozenNs : null;
        }
        var frozen = _converters.Count == 0 ? Array.Empty<XmlConverter>() : [.. _converters];
        _frozenConverters = frozen;
        _frozenUnionClassifiers = _unionClassifiers.Count == 0 ? [] : [.. _unionClassifiers];
        for (int i = 0; i < frozen.Length; i++)
        {
            if (frozen[i] is XmlConverterFactory)
            {
                _resolvedConverters = new ConcurrentDictionary<Type, XmlConverter?>();
                break;
            }
        }
        _fastPathFlags = ComputeFastPathFlags(frozen);
    }

    private uint ComputeFastPathFlags(IList<XmlConverter> converters)
    {
        uint flags = XmlFastPathOptionFlags.None;
        bool hasAnyConverters = converters.Count != 0;
        if (hasAnyConverters)
            flags |= XmlFastPathOptionFlags.HasAnyConverters;

        bool convertersSafe = Internal.ReflectionFastCommon.AnalyzeConvertersCore(
            converters,
            out bool hasDcDto,
            out bool hasDcEnum,
            out bool hasCustom);
        if (convertersSafe)
            flags |= XmlFastPathOptionFlags.ConvertersSafeForFastPath;
        if (hasDcDto)
            flags |= XmlFastPathOptionFlags.HasDataContractDateTimeOffset;
        if (hasDcEnum)
            flags |= XmlFastPathOptionFlags.HasDataContractEnumConverter;
        if (hasCustom)
            flags |= XmlFastPathOptionFlags.HasCustomConverters;

        bool hasNsPrefixes = _frozenNamespaces is { Count: > 0 } || _namespaces is { Count: > 0 };
        if (hasNsPrefixes)
            flags |= XmlFastPathOptionFlags.HasNamespacePrefixes;

        bool isXml11 = _xmlVersion == XmlVersion.Xml11;
        bool refNull = _referenceHandler is null;
        bool refDcOnly = refNull || ReferenceEquals(_referenceHandler, XmlReferenceHandler.PreserveDataContractIsReference);
        bool fastWriteBase = !isXml11 &&
            OmitXmlDeclaration &&
            !_ignoreReferenceCycles &&
            _xopResolver is null &&
            _defaultIgnoreCondition is (XmlIgnoreCondition.Never or XmlIgnoreCondition.WhenWritingNull or XmlIgnoreCondition.WhenWritingDefault);

        if (fastWriteBase && convertersSafe && refDcOnly)
        {
            flags |= XmlFastPathOptionFlags.FastWriteDataContractEligible;
            if (!hasAnyConverters && !hasNsPrefixes && !_useCollectionPropertyNameAsItemName &&
                !_inferClosedTypePolymorphism && !UsesNestedDiscriminator && _unionClassifiers.Count == 0)
            {
                flags |= XmlFastPathOptionFlags.SimpleFastWriteCacheEligible;
            }
        }
        if (fastWriteBase && !hasAnyConverters && refNull)
            flags |= XmlFastPathOptionFlags.FastWriteStrictEligible;

        bool fastReadEligible = !isXml11 &&
            HasDefaultReadSecurityOptions &&
            convertersSafe &&
            (!PreservesReferences || ReferenceEquals(_referenceHandler, XmlReferenceHandler.PreserveDataContractIsReference)) &&
            _xopResolver is null &&
            _unmapped is (XmlUnmappedMemberHandling.Skip or XmlUnmappedMemberHandling.Disallow) &&
            !_allowDtd;
        if (fastReadEligible)
        {
            flags |= XmlFastPathOptionFlags.FastReadEligible;
            if (!hasAnyConverters && !_useCollectionPropertyNameAsItemName && !_preserveInitOnlyPropertyDefaults &&
                !_inferClosedTypePolymorphism && !UsesNestedDiscriminator && !_propertyNameCaseInsensitive &&
                _unionClassifiers.Count == 0)
            {
                flags |= XmlFastPathOptionFlags.SimpleFastReadCacheEligible;
            }
        }

        return flags;
    }

    internal XmlUnionTypeClassifierFactory[] GetFrozenUnionClassifiers() =>
        _frozenUnionClassifiers ?? (_unionClassifiers.Count == 0 ? Array.Empty<XmlUnionTypeClassifierFactory>() : [.. _unionClassifiers]);

    internal void VerifyMutable()
    {
        if (_isReadOnly) throw new InvalidOperationException("Options are read-only after their first use.");
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="type"/> is non-null and can be used as an XML serialization root type
    /// (excluding <see cref="void"/>, by-ref, pointer, ref-struct/by-ref-like, function-pointer, and open generic types).
    /// </summary>
    public static bool IsValidRootType([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] Type? type) =>
        type is not null
        && type != typeof(void)
        && !type.IsByRef
        && !type.IsPointer
        && !type.IsByRefLike
        && !type.IsFunctionPointer
        && !type.ContainsGenericParameters;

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

    /// <summary>Gets the strongly typed immutable definition for <typeparamref name="T"/>, freezing these options and sharing the options cache.</summary>
    /// <remarks>Returns the exact <see cref="XmlTypeInfo{T}"/> instance when supplied by a generated context or typed resolver,
    /// or a cached strongly typed projection when supplied as an untyped <see cref="XmlTypeInfo"/>. Throws <see cref="NotSupportedException"/>
    /// when no resolver supplies metadata for <typeparamref name="T"/>.</remarks>
    [System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [System.Diagnostics.CodeAnalysis.RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public XmlTypeInfo<T> GetTypeInfo<T>()
    {
        _ = XmlSerializer.ValidateRootType(typeof(T));
        return AsTypedInfo<T>(GetTypeInfoCore(typeof(T)));
    }

    /// <summary>Tries to get the strongly typed immutable definition for <typeparamref name="T"/>, freezing these options and sharing the options cache.</summary>
    /// <remarks>Only a resolver's normal null result returns false. Resolver/discovery failures and wrong-type definitions still throw.</remarks>
    [System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [System.Diagnostics.CodeAnalysis.RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public bool TryGetTypeInfo<T>([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out XmlTypeInfo<T>? typeInfo)
    {
        _ = XmlSerializer.ValidateRootType(typeof(T));
        XmlTypeInfo? info = GetContract(typeof(T)).Info;
        if (info is null)
        {
            typeInfo = null;
            return false;
        }
        typeInfo = AsTypedInfo<T>(info);
        return true;
    }

    private XmlTypeInfo<T> AsTypedInfo<T>(XmlTypeInfo info)
    {
        if (info is XmlTypeInfo<T> typed)
            return typed;
        var cache = _typedContracts ?? Interlocked.CompareExchange(ref _typedContracts, new ConcurrentDictionary<Type, XmlTypeInfo>(), null) ?? _typedContracts;
        return (XmlTypeInfo<T>)cache.GetOrAdd(typeof(T), static (_, src) => new XmlTypeInfo<T>(src), info);
    }

    internal XmlTypeInfo GetTypeInfoCore(Type type)
    {
        var (Info, Missing) = GetContract(type);
        return Info ?? throw Missing!;
    }

    internal bool TryGetTypeInfoCore(Type type, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out XmlTypeInfo? typeInfo)
    {
        var (Info, _) = GetContract(type);
        typeInfo = Info;
        return typeInfo is not null;
    }

    internal bool TryGetCachedTypeInfo(Type type, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out XmlTypeInfo? typeInfo)
    {
        if (Volatile.Read(ref _contracts) is { } contracts && contracts.TryGetValue(type, out var lazy) && lazy.IsValueCreated && lazy.Value.Info is { } info)
        {
            typeInfo = info;
            return true;
        }
        typeInfo = null;
        return false;
    }

    private (XmlTypeInfo? Info, NotSupportedException? Missing) GetContract(Type type)
    {
        MakeReadOnly();
        return LazyInitializer.EnsureInitialized(ref _contracts, static () => new()).GetOrAdd(type, static (t, self) => new Lazy<(XmlTypeInfo? Info, NotSupportedException? Missing)>(() =>
        {
            XmlTypeInfo? info = self._resolver is null
                ? ResolveReflectionTypeInfo(t, self)
                : self._resolver is IOptionsAwareXmlTypeInfoResolver optionsAware
                    ? optionsAware.GetTypeInfo(t, self)
                    : self._resolver.GetTypeInfo(t);
            if (info is null) return (null, new NotSupportedException($"No XML contract was supplied for '{t}'."));
            if (info.Type != t) throw new InvalidOperationException("Resolver returned metadata for a different type.");
            return (info, null);
        }, LazyThreadSafetyMode.ExecutionAndPublication), this).Value;
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "Implicit reflection fallback is only reachable when TypeInfoResolver is null; all XmlSerializerOptions entrypoints and MakeReadOnly(true) carry RequiresUnreferencedCode. XmlSerializerContext always supplies a non-null resolver.")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AotAnalysis", "IL3050",
        Justification = "Implicit reflection fallback is only reachable when TypeInfoResolver is null; all XmlSerializerOptions entrypoints and MakeReadOnly(true) carry RequiresDynamicCode. XmlSerializerContext always supplies a non-null resolver.")]
    private static XmlTypeInfo? ResolveReflectionTypeInfo(Type type, XmlSerializerOptions options)
    {
        VerifyReflectionContractDiscoveryEnabled();
        return ReflectionXmlTypeInfoResolver.GetTypeInfoWithOptions(type, options);
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "Source-generated XmlSerializerContext roots all reachable closed collection constructors and methods via DynamicDependency; reflection entrypoints carry RequiresUnreferencedCode.")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AotAnalysis", "IL3050",
        Justification = "Source-generated XmlSerializerContext roots all reachable closed collection types and factory methods via __xmlInfo*Collections(); reflection entrypoints carry RequiresDynamicCode.")]
    internal CollectionShape GetCollection(Type type) => LazyInitializer.EnsureInitialized(ref _collections, static () => new()).GetOrAdd(type, CollectionShape.Inspect);

    // 1-arg overload used by root contract/name probes where an explicit operation-local rootInfo
    // may be active; never triggers custom IXmlTypeInfoResolver/XmlSerializerContext discovery.
    internal XmlConverter? FindConverter(Type type)
    {
        XmlConverter? optionsConverter = FindOptionsConverter(type);
        if (optionsConverter is not null)
            return optionsConverter;

        Type actualType = Nullable.GetUnderlyingType(type) ?? type;
        if (IsBuiltInFrameworkTypeWithoutTypeConverter(actualType))
            return null;

        if (!IsReflectionContractDiscoveryEnabled || (_resolver is not null and not ReflectionXmlTypeInfoResolver))
            return null;

        return ResolveTypeAttributeConverter(type);
    }

    internal XmlConverter? FindConverter(Type type, XmlTypeInfo? rootInfo)
    {
        XmlConverter? optionsConverter = FindOptionsConverter(type);
        if (optionsConverter is not null)
            return optionsConverter;

        Type actualType = Nullable.GetUnderlyingType(type) ?? type;
        if (rootInfo is not null && (rootInfo.Type == type || rootInfo.Type == actualType))
            return rootInfo.Converter;

        if (IsBuiltInFrameworkTypeWithoutTypeConverter(actualType))
            return null;

        if (TryGetCachedTypeInfo(type, out var cachedDirect))
            return cachedDirect.Converter;
        if (actualType != type && TryGetCachedTypeInfo(actualType, out var cachedActual))
            return cachedActual.Converter;

        if (_resolver is not null and not ReflectionXmlTypeInfoResolver)
        {
            if (actualType.IsEnum && !actualType.IsDefined(typeof(XmlConverterAttribute), inherit: false))
                return null;
            return GetContract(actualType).Info?.Converter;
        }

        if (!IsReflectionContractDiscoveryEnabled)
            return null;

        return ResolveTypeAttributeConverter(type);
    }

    private static bool IsBuiltInFrameworkTypeWithoutTypeConverter(Type actualType)
    {
        if (actualType.IsArray || actualType.IsPointer || actualType.IsByRef || actualType == typeof(object) || actualType == typeof(void))
            return true;
        if (Scalar.IsSupported(actualType) && !actualType.IsEnum)
            return true;
        if (actualType.IsGenericType)
        {
            string? ns = actualType.Namespace;
            if (string.Equals(ns, "System.Collections.Generic", StringComparison.Ordinal) ||
                string.Equals(ns, "System.Collections.Immutable", StringComparison.Ordinal) ||
                string.Equals(ns, "System.Collections.Concurrent", StringComparison.Ordinal) ||
                string.Equals(ns, "System.Collections.ObjectModel", StringComparison.Ordinal))
                return true;
        }
        if (typeof(System.Collections.IEnumerable).IsAssignableFrom(actualType) &&
            !actualType.IsDefined(typeof(XmlConverterAttribute), inherit: false))
            return true;
        return false;
    }

    private XmlConverter? FindOptionsConverter(Type type)
    {
        if (_resolvedConverters is not null) return ResolveConverter(type);
        if (_frozenConverters is { } snapshot)
        {
            if (snapshot.Length == 0) return null;
            for (int i = 0; i < snapshot.Length; i++)
                if (snapshot[i].Type == type) return snapshot[i];
            return null;
        }
        for (int i = 0; i < _converters.Count; i++)
            if (_converters[i].Type == type) return _converters[i];
        return null;
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "Type-level [XmlConverter] reflection fallback is only reachable when TypeInfoResolver is null or ReflectionXmlTypeInfoResolver; generated XmlSerializerContext paths supply XmlTypeInfo.Converter directly.")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AotAnalysis", "IL3050",
        Justification = "Type-level [XmlConverter] reflection fallback is only reachable when TypeInfoResolver is null or ReflectionXmlTypeInfoResolver; generated XmlSerializerContext paths supply XmlTypeInfo.Converter directly.")]
    private XmlConverter? ResolveTypeAttributeConverter(Type type)
    {
        var cache = _resolvedTypeAttributeConverters
            ?? Interlocked.CompareExchange(ref _resolvedTypeAttributeConverters, new ConcurrentDictionary<Type, XmlConverter?>(), null)
            ?? _resolvedTypeAttributeConverters;
        if (cache.TryGetValue(type, out XmlConverter? cached))
            return cached;

        var active = s_resolvingConverters ??= [];
        var key = (this, type);
        if (!active.Add(key))
            throw new InvalidOperationException($"Recursive XML converter resolution for '{type}'.");
        XmlConverter? resolved;
        try
        {
            resolved = XmlConverterResolver.ResolveForType(type, this);
        }
        finally
        {
            active.Remove(key);
        }
        return cache.GetOrAdd(type, resolved);
    }

    private XmlConverter? ResolveConverter(Type type)
    {
        var cache = _resolvedConverters!;
        if (cache.TryGetValue(type, out var cached)) return cached;

        var active = s_resolvingConverters ??= [];
        var key = (this, type);
        if (!active.Add(key)) throw new InvalidOperationException($"Recursive XML converter resolution for '{type}'.");
        XmlConverter? result = null;
        try
        {
            // User callbacks, including ordinary converter Type getters, run outside locks.
            var snapshot = _frozenConverters!;
            for (int i = 0; i < snapshot.Length; i++)
            {
                var converter = snapshot[i];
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
        return cache.GetOrAdd(type, result);
    }

    /// <summary>Creates a bounded document reader implementing <see cref="ICoreXmlNamespaceResolver"/>. Leaves input open; freezes these options.</summary>
    /// <remarks>Defaults to strict UTF-8/UTF-16 and a bounded initial physical fill. DTDs are prohibited unless
    /// AllowDtd enables the bounded internal-DTD candidate. External resources remain prohibited;
    /// there is no retry or replay through another parser.</remarks>
    public CoreXmlReader CreateReader(Stream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        MakeReadOnly();
        var reader = CreatePublicByteReaderCore(input, eventObservation: false, maxNameLength: MaxNameLength);
        reader.PrimeDecodedInput();
        return reader;
    }

    /// <summary>Creates a bounded document reader over an in-memory byte buffer implementing <see cref="ICoreXmlNamespaceResolver"/>; freezes these options.</summary>
    /// <remarks>Defaults to strict UTF-8/UTF-16 and a bounded initial physical fill without wrapping the buffer in a <see cref="MemoryStream"/>.
    /// The reader never mutates or zeroes <paramref name="input"/>. DTDs are prohibited unless AllowDtd enables the bounded internal-DTD candidate;
    /// external resources remain prohibited unless <see cref="ExternalDtdResolver"/> is configured.</remarks>
    public CoreXmlReader CreateReader(ReadOnlyMemory<byte> input)
    {
        MakeReadOnly();
        var reader = CreatePublicByteReaderCore(input, eventObservation: false, maxNameLength: MaxNameLength);
        reader.PrimeDecodedInput();
        return reader;
    }

    /// <summary>Creates a bounded, nonvalidating candidate event reader. Leaves input open; freezes these options.</summary>
    /// <remarks>Strict UTF-8/UTF-16 by default with bounded initial fill. AllowLatin1AndWindows1252 opts into two additional byte encodings. AllowDtd enables only the existing internal-DTD
    /// profile; external resources remain prohibited. Unresolved references are observations, not replacement
    /// text. Incomplete attribute Value/GetAttribute and composite content, fragment and subtree helpers are
    /// unsupported; use Read and ReadAttributeValue.
    /// This is not a validating reader or a complete-value serializer entry point.</remarks>
    public CoreXmlReader CreateEventReader(Stream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        MakeReadOnly();
        var reader = CreatePublicByteReaderCore(input, eventObservation: true, maxNameLength: MaxNameLength);
        reader.PrimeDecodedInput();
        return reader;
    }

    /// <summary>Creates a bounded, nonvalidating candidate event reader over an in-memory byte buffer; freezes these options.</summary>
    /// <remarks>Has the same encoding, quota, and event-only restrictions as <see cref="CreateEventReader(Stream)"/> without wrapping the buffer in a <see cref="MemoryStream"/>.</remarks>
    public CoreXmlReader CreateEventReader(ReadOnlyMemory<byte> input)
    {
        MakeReadOnly();
        var reader = CreatePublicByteReaderCore(input, eventObservation: true, maxNameLength: MaxNameLength);
        reader.PrimeDecodedInput();
        return reader;
    }

    /// <summary>Creates a bounded, nonvalidating decoded-text candidate event reader. Leaves input open; freezes these options.</summary>
    /// <remarks>Has the same event-only restrictions as CreateEventReader(Stream). Encoding declarations do
    /// not change TextReader decoding. Performs bounded initial fill.
    /// AllowDtd does not permit external resources or establish normative internal-DTD validation.</remarks>
    public CoreXmlReader CreateEventReader(TextReader input)
    {
        ArgumentNullException.ThrowIfNull(input);
        MakeReadOnly();
        var reader = new DepthLimitedXmlReader(CreateDecodedCandidate(input, eventObservation: true, maxNameLength: MaxNameLength), this, normalizeParserFailures: true);
        reader.PrimeDecodedInput();
        return reader;
    }

    /// <summary>Consumes a whole document and reports supported internal-DTD validity. Leaves input open; freezes these options.</summary>
    /// <remarks>Requires AllowDtd=true before input is read. Uses the selected document-byte encoding profile
    /// (strict UTF-8/UTF-16 by default), with the same bounded initial fill, namespaces and quotas.
    /// No DTD or unavailable evidence yields Incomplete unless a definite violation is observed.
    /// Parsing, syntax, policy, resource and I/O failures throw; there is no retry or fallback.</remarks>
    public XmlDtdValidationResult ValidateInternalDtd(Stream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        AdmitInternalDtdValidation();
        using var reader = CreatePublicByteReaderCore(input, eventObservation: true, maxNameLength: MaxNameLength);
        return reader.ValidateInternalDtd();
    }

    /// <summary>Consumes a whole in-memory document and reports supported internal-DTD validity; freezes these options.</summary>
    /// <remarks>Requires AllowDtd=true before input is read and has the same validation and failure contract as <see cref="ValidateInternalDtd(Stream)"/>.</remarks>
    public XmlDtdValidationResult ValidateInternalDtd(ReadOnlyMemory<byte> input)
    {
        AdmitInternalDtdValidation();
        using var reader = CreatePublicByteReaderCore(input, eventObservation: true, maxNameLength: MaxNameLength);
        return reader.ValidateInternalDtd();
    }

    /// <summary>Consumes a whole decoded document and reports supported internal-DTD validity. Leaves input open; freezes these options.</summary>
    /// <remarks>Has the same validation and failure contract as ValidateInternalDtd(Stream).
    /// Encoding declarations cannot change the TextReader's decoding.</remarks>
    public XmlDtdValidationResult ValidateInternalDtd(TextReader input)
    {
        ArgumentNullException.ThrowIfNull(input);
        AdmitInternalDtdValidation();
        using var reader = new DepthLimitedXmlReader(CreateDecodedCandidate(input, eventObservation: true, maxNameLength: MaxNameLength), this, normalizeParserFailures: true);
        return reader.ValidateInternalDtd();
    }

    private void AdmitInternalDtdValidation()
    {
        MakeReadOnly();
        if (!AllowDtd)
            throw new NotSupportedException("Internal-DTD validation requires AllowDtd=true.");
    }

    // Callers select from these actual frozen options, never from decoder/input failure.
    // No initial fill here: awaited serializer construction must never perform synchronous I/O.
    internal DepthLimitedXmlReader CreatePublicByteReader(Stream input, bool eventObservation = false) =>
        CreatePublicByteReaderCore(input, eventObservation, maxNameLength: MaxNameLength);

    private DepthLimitedXmlReader CreatePublicByteReaderCore(Stream input, bool eventObservation, int maxNameLength)
    {
        ArgumentNullException.ThrowIfNull(input);
        MakeReadOnly();
        int byteBufferSize = input is Internal.Reader.OwnedByteInput owned ? owned.BufferSize : 4096;
        var candidate = new Internal.Reader.Utf16ConformanceXmlReader(input, allowDtd: AllowDtd,
            documentLimit: MaxCharactersInDocument, entityLimit: MaxCharactersFromEntities,
            elementDepthLimit: MaxDepth, entityDepthLimit: CandidateEntityDepthLimit,
            baseUri: BaseUri,
            xml11: IsXml11,
            byteBufferSize: byteBufferSize,
            contentModelDepthLimit: CandidateContentModelDepthLimit, strictUtf8Utf16: true,
            eventObservation: eventObservation, fourthEdition: FourthEdition, allowLatin1AndWindows1252: AllowLatin1AndWindows1252,
            allowAdditionalEncodings: EffectiveAllowAdditionalEncodings, encodingProvider: EncodingProvider,
            externalDtdResolver: AllowDtd ? ExternalDtdResolver : null, externalDtdLimits: ExternalDtdLimits,
            maxAttributes: MaxAttributes, maxNameLength: maxNameLength,
            maxNamespaceDeclarations: MaxNamespaceDeclarations, rejectProcessingInstructions: RejectProcessingInstructions);
        return new DepthLimitedXmlReader(candidate, this, normalizeParserFailures: true);
    }

    private DepthLimitedXmlReader CreatePublicByteReaderCore(ReadOnlyMemory<byte> input, bool eventObservation, int maxNameLength)
    {
        MakeReadOnly();
        var candidate = new Internal.Reader.Utf16ConformanceXmlReader(input, allowDtd: AllowDtd,
            documentLimit: MaxCharactersInDocument, entityLimit: MaxCharactersFromEntities,
            elementDepthLimit: MaxDepth, entityDepthLimit: CandidateEntityDepthLimit,
            baseUri: BaseUri,
            xml11: IsXml11,
            contentModelDepthLimit: CandidateContentModelDepthLimit, strictUtf8Utf16: true,
            eventObservation: eventObservation, fourthEdition: FourthEdition, allowLatin1AndWindows1252: AllowLatin1AndWindows1252,
            allowAdditionalEncodings: EffectiveAllowAdditionalEncodings, encodingProvider: EncodingProvider,
            externalDtdResolver: AllowDtd ? ExternalDtdResolver : null, externalDtdLimits: ExternalDtdLimits,
            maxAttributes: MaxAttributes, maxNameLength: maxNameLength,
            maxNamespaceDeclarations: MaxNamespaceDeclarations, rejectProcessingInstructions: RejectProcessingInstructions);
        return new DepthLimitedXmlReader(candidate, this, normalizeParserFailures: true);
    }

    internal CoreXmlReader CreateSerializerReader(Stream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        MakeReadOnly();
        var reader = CreatePublicByteReaderCore(input, eventObservation: false, maxNameLength: MaxNameLength);
        reader.PrimeDecodedInput();
        return reader;
    }

    internal CoreXmlReader CreateSerializerReader(TextReader input)
    {
        ArgumentNullException.ThrowIfNull(input);
        MakeReadOnly();
        var reader = new DepthLimitedXmlReader(CreateDecodedCandidate(input, eventObservation: false, maxNameLength: MaxNameLength), this, normalizeParserFailures: true);
        reader.PrimeDecodedInput();
        return reader;
    }

    /// <summary>Creates a bounded decoded-text reader implementing <see cref="ICoreXmlNamespaceResolver"/>; encoding declarations cannot change the TextReader's decoding. The default candidate performs an initial bounded physical read without parsing. Leaves input open; freezes these options.</summary>
    /// <remarks>AllowDtd enables the bounded internal-DTD profile. External resources remain prohibited;
    /// there is no retry or replay through another parser.</remarks>
    public CoreXmlReader CreateReader(TextReader input)
    {
        ArgumentNullException.ThrowIfNull(input);
        MakeReadOnly();
        var reader = new DepthLimitedXmlReader(CreateDecodedCandidate(input, eventObservation: false, maxNameLength: MaxNameLength), this, normalizeParserFailures: true);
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
        var candidate = new Internal.Reader.Utf16ConformanceXmlReader(input, allowDtd: AllowDtd,
            documentLimit: MaxCharactersInDocument, entityLimit: MaxCharactersFromEntities,
            elementDepthLimit: MaxDepth, entityDepthLimit: CandidateEntityDepthLimit,
            xml11: IsXml11,
            contentModelDepthLimit: CandidateContentModelDepthLimit, fourthEdition: FourthEdition,
            maxAttributes: MaxAttributes, maxNameLength: MaxNameLength,
            maxNamespaceDeclarations: MaxNamespaceDeclarations, rejectProcessingInstructions: RejectProcessingInstructions);
        return new DepthLimitedXmlReader(candidate, this);
    }

    internal CoreXmlReader CreateCandidateReader(TextReader input)
    {
        ArgumentNullException.ThrowIfNull(input);
        MakeReadOnly();
        return new DepthLimitedXmlReader(CreateDecodedCandidate(input, eventObservation: false, maxNameLength: MaxNameLength), this);
    }

    private Internal.Reader.Utf16ConformanceXmlReader CreateDecodedCandidate(TextReader input, bool eventObservation = false, int maxNameLength = DefaultMaxNameLength) =>
        new(input, allowDtd: AllowDtd,
            documentLimit: MaxCharactersInDocument, entityLimit: MaxCharactersFromEntities,
            elementDepthLimit: MaxDepth, entityDepthLimit: CandidateEntityDepthLimit,
            baseUri: BaseUri,
            xml11: IsXml11,
            contentModelDepthLimit: CandidateContentModelDepthLimit,
            eventObservation: eventObservation, fourthEdition: FourthEdition,
            strictUtf8Utf16: true, allowLatin1AndWindows1252: AllowLatin1AndWindows1252,
            allowAdditionalEncodings: EffectiveAllowAdditionalEncodings, encodingProvider: EncodingProvider,
            externalDtdResolver: AllowDtd ? ExternalDtdResolver : null, externalDtdLimits: ExternalDtdLimits,
            maxAttributes: MaxAttributes, maxNameLength: maxNameLength,
            maxNamespaceDeclarations: MaxNamespaceDeclarations, rejectProcessingInstructions: RejectProcessingInstructions);

    // Finite synchronous candidate transport; owned-output selection lives in XmlSerializer.
    internal CoreXmlWriter CreateCandidateWriter(Stream output)
    {
        ArgumentNullException.ThrowIfNull(output);
        MakeReadOnly();
        return Internal.Writer.CoreUtf8XmlWriter.Create(output, this);
    }

    internal CoreXmlWriter CreateCandidateWriter(TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(output);
        MakeReadOnly();
        return Internal.Writer.CoreUtf8XmlWriter.Create(output, this);
    }

    internal CoreXmlWriter CreateCandidateWriter(IBufferWriter<byte> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        MakeReadOnly();
        return Internal.Writer.CoreUtf8XmlWriter.Create(output, this);
    }

    private sealed class ConverterCollection(XmlSerializerOptions owner) : Collection<XmlConverter>
    {
        protected override void InsertItem(int index, XmlConverter item) { owner.VerifyMutable(); ArgumentNullException.ThrowIfNull(item); base.InsertItem(index, item); }
        protected override void SetItem(int index, XmlConverter item) { owner.VerifyMutable(); ArgumentNullException.ThrowIfNull(item); base.SetItem(index, item); }
        protected override void RemoveItem(int index) { owner.VerifyMutable(); base.RemoveItem(index); }
        protected override void ClearItems() { owner.VerifyMutable(); base.ClearItems(); }
    }

    private sealed class UnionClassifierCollection(XmlSerializerOptions owner) : Collection<XmlUnionTypeClassifierFactory>
    {
        protected override void InsertItem(int index, XmlUnionTypeClassifierFactory item) { owner.VerifyMutable(); ArgumentNullException.ThrowIfNull(item); base.InsertItem(index, item); }
        protected override void SetItem(int index, XmlUnionTypeClassifierFactory item) { owner.VerifyMutable(); ArgumentNullException.ThrowIfNull(item); base.SetItem(index, item); }
        protected override void RemoveItem(int index) { owner.VerifyMutable(); base.RemoveItem(index); }
        protected override void ClearItems() { owner.VerifyMutable(); base.ClearItems(); }
    }
}
