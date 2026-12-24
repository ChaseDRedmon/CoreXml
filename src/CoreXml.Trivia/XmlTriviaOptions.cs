using System.Runtime.InteropServices;

namespace CoreXml.Trivia;

/// <summary>
/// Immutable parsing and security options for <see cref="XmlTriviaDocument"/> and <see cref="XmlSpanPatcher"/>.
/// DTD processing is unconditionally disabled (<see cref="AllowDtd"/> is always <see langword="false"/>).
/// </summary>
[StructLayout(LayoutKind.Auto)]
public readonly record struct XmlTriviaOptions
{
    /// <summary>Default maximum element nesting depth (64).</summary>
    public const int DefaultMaxDepth = 64;

    /// <summary>Default maximum number of attributes per element (256).</summary>
    public const int DefaultMaxAttributes = 256;

    /// <summary>Default maximum input document or fragment size in UTF-8 bytes (16 MiB).</summary>
    public const int DefaultMaxInputBytes = 16 * 1024 * 1024;

    /// <summary>Default maximum XML name length in UTF-8 bytes (4096).</summary>
    public const int DefaultMaxNameLength = 4096;

    private readonly int _maxDepth;
    private readonly uint _maxAttributesPlusOne;
    private readonly int _maxInputBytes;
    private readonly int _maxNameLength;
    private readonly byte _edition;
    private readonly byte _version;

    /// <summary>Initializes a new instance of <see cref="XmlTriviaOptions"/> with safe default limits.</summary>
    public XmlTriviaOptions()
    {
    }

    /// <summary>
    /// Gets or sets the maximum element nesting depth (default <see cref="DefaultMaxDepth"/>).
    /// </summary>
    public int MaxDepth
    {
        get => _maxDepth == 0 ? DefaultMaxDepth : _maxDepth;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 4096);
            _maxDepth = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum number of lexical attributes permitted on a single start tag
    /// (default <see cref="DefaultMaxAttributes"/>).
    /// </summary>
    public int MaxAttributes
    {
        get => _maxAttributesPlusOne == 0u ? DefaultMaxAttributes : (int)(_maxAttributesPlusOne - 1u);
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _maxAttributesPlusOne = (uint)value + 1u;
        }
    }

    /// <summary>
    /// Gets or sets the maximum input size in UTF-8 bytes (default <see cref="DefaultMaxInputBytes"/>).
    /// </summary>
    public int MaxInputBytes
    {
        get => _maxInputBytes == 0 ? DefaultMaxInputBytes : _maxInputBytes;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxInputBytes = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum XML name length in UTF-8 bytes (default <see cref="DefaultMaxNameLength"/>).
    /// </summary>
    public int MaxNameLength
    {
        get => _maxNameLength == 0 ? DefaultMaxNameLength : _maxNameLength;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxNameLength = value;
        }
    }

    /// <summary>
    /// Gets or sets the XML 1.0 edition used for validation (default <see cref="Xml10Edition.Fifth"/>).
    /// </summary>
    public Xml10Edition XmlEdition
    {
        get => _edition == (byte)Xml10Edition.Fourth ? Xml10Edition.Fourth : Xml10Edition.Fifth;
        init
        {
            if (value is not (Xml10Edition.Fourth or Xml10Edition.Fifth))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Unsupported XML 1.0 edition.");
            }

            _edition = (byte)value;
        }
    }

    /// <summary>
    /// Gets or sets the XML version used for validation (default <see cref="XmlVersion.Xml10"/>).
    /// </summary>
    public XmlVersion XmlVersion
    {
        get => _version == (byte)XmlVersion.Xml11 ? XmlVersion.Xml11 : XmlVersion.Xml10;
        init
        {
            if (value is not (XmlVersion.Xml10 or XmlVersion.Xml11))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Unsupported XML version.");
            }

            _version = (byte)value;
        }
    }

    /// <summary>
    /// Gets a value indicating whether Document Type Definitions (DTDs) are permitted.
    /// Always returns <see langword="false"/> to fail closed on untrusted input.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Exposed as an instance option property to match Utf8XmlReaderOptions and XmlSerializerOptions.")]
    public bool AllowDtd => false;

    internal Utf8XmlReaderOptions ToReaderOptions(bool fragmentMode) => new()
    {
        Edition = XmlEdition,
        Version = XmlVersion,
        MaxDepth = MaxDepth,
        MaxAttributes = MaxAttributes,
        MaxNameLength = MaxNameLength,
        FragmentMode = fragmentMode,
    };
}
