namespace CoreXml.Svg.Sanitizer;

/// <summary>
/// Configures quotas, policy flags, and element/attribute/CSS allowlists for <see cref="SvgSanitizer"/>.
/// </summary>
/// <remarks>
/// Options are snapshotted when constructing an <see cref="SvgSanitizer"/> instance, making the sanitizer immutable and thread-safe.
/// </remarks>
public sealed class SvgSanitizerOptions
{
    private int _maxInputBytes = 16 * 1024 * 1024;
    private int _maxDepth = 64;
    private int _maxAttributes = 256;
    private int _maxUseDepth = 8;
    private int _maxExpandedUseInstances = 1024;
    private int _maxFindings = 1024;

    /// <summary>
    /// Gets or sets the maximum accepted input size in UTF-8 bytes. Defaults to 16 MiB (16,777,216 bytes).
    /// </summary>
    public int MaxInputBytes
    {
        get => _maxInputBytes;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxInputBytes = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum XML element nesting depth (1..1024). Defaults to 64.
    /// </summary>
    public int MaxDepth
    {
        get => _maxDepth;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 1024);
            _maxDepth = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum number of attributes permitted on a single element. Defaults to 256.
    /// </summary>
    public int MaxAttributes
    {
        get => _maxAttributes;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _maxAttributes = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum nesting depth of <c>&lt;use&gt;</c> element references (0..128). Defaults to 8.
    /// </summary>
    public int MaxUseDepth
    {
        get => _maxUseDepth;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 128);
            _maxUseDepth = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum expanded <c>&lt;use&gt;</c> instance count permitted for a document or referenced subtree. Defaults to 1024.
    /// </summary>
    public int MaxExpandedUseInstances
    {
        get => _maxExpandedUseInstances;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _maxExpandedUseInstances = value;
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether XML comments are stripped. Defaults to <see langword="true"/>.
    /// </summary>
    public bool StripComments { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether XML processing instructions are stripped. Defaults to <see langword="true"/>.
    /// Note that <c>&lt;?xml-stylesheet?&gt;</c> is always stripped regardless of this setting.
    /// </summary>
    public bool StripProcessingInstructions { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether safe raster <c>data:image/*;base64,...</c> URIs
    /// (PNG, JPEG, GIF, WebP, BMP) are allowed on <c>&lt;image&gt;</c> and <c>&lt;feImage&gt;</c>. Defaults to <see langword="false"/>.
    /// </summary>
    public bool AllowDataImageRasterUris { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether external <c>http://</c> and <c>https://</c> hyperlinks are allowed
    /// on <c>&lt;a&gt;</c> elements. Defaults to <see langword="false"/>.
    /// </summary>
    public bool AllowExternalLinks { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether <c>&lt;style&gt;</c> elements are preserved after strict CSS sanitization.
    /// Defaults to <see langword="true"/>.
    /// </summary>
    public bool AllowStyleElement { get; set; } = true;

    /// <summary>
    /// Gets or sets the maximum number of <see cref="SvgSanitizationFinding"/> entries recorded in a report.
    /// Counts remain exact even after this cap is reached. Defaults to 1024.
    /// </summary>
    public int MaxFindings
    {
        get => _maxFindings;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _maxFindings = value;
        }
    }

    /// <summary>
    /// Gets or sets an optional custom element local-name allowlist (case-sensitive ordinal comparison).
    /// When <see langword="null"/>, the strict built-in SVG 1.1 (2e) and SVG 2 default allowlist is used.
    /// </summary>
    public ISet<string>? AllowedElements { get; set; }

    /// <summary>
    /// Gets or sets an optional custom attribute local-name allowlist for unprefixed SVG attributes
    /// (case-sensitive ordinal comparison). Event-handler (<c>on*</c>) attributes are always forbidden.
    /// When <see langword="null"/>, the strict built-in default allowlist is used.
    /// </summary>
    public ISet<string>? AllowedAttributes { get; set; }

    /// <summary>
    /// Gets or sets an optional custom CSS property-name allowlist (ASCII case-insensitive comparison).
    /// When <see langword="null"/>, the strict built-in default allowlist is used.
    /// </summary>
    public ISet<string>? AllowedCssProperties { get; set; }

    /// <summary>
    /// Creates a mutable copy of the default allowed SVG element local names.
    /// </summary>
    public static ISet<string> CreateDefaultAllowedElements() =>
        new HashSet<string>(SvgDefaultAllowlists.Elements, StringComparer.Ordinal);

    /// <summary>
    /// Creates a mutable copy of the default allowed unprefixed SVG attribute names.
    /// </summary>
    public static ISet<string> CreateDefaultAllowedAttributes() =>
        new HashSet<string>(SvgDefaultAllowlists.Attributes, StringComparer.Ordinal);

    /// <summary>
    /// Creates a mutable copy of the default allowed CSS property names.
    /// </summary>
    public static ISet<string> CreateDefaultAllowedCssProperties() =>
        new HashSet<string>(SvgDefaultAllowlists.CssProperties, StringComparer.OrdinalIgnoreCase);
}
