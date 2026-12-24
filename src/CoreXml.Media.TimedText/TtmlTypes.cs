namespace CoreXml.Media.TimedText;

/// <summary>SMPTE drop-frame counting mode for TTML clock-time expressions.</summary>
public enum TtmlDropMode
{
    /// <summary>No frames are dropped.</summary>
    NonDrop = 0,

    /// <summary>NTSC drop-frame counting (drops 2 frames at 30fps or 4 frames at 60fps on every minute except multiples of 10).</summary>
    DropNtsc = 1,

    /// <summary>W3C TTML PAL drop-frame counting (drops frames 00 through 03 at second 00 of even minutes except 00, 20, and 40).</summary>
    DropPal = 2,
}

/// <summary>TTML document time base (<c>ttp:timeBase</c>).</summary>
public enum TtmlTimebase
{
    /// <summary>Media timeline starting at zero (<c>media</c>).</summary>
    Media = 0,

    /// <summary>SMPTE timecode timeline (<c>smpte</c>).</summary>
    Smpte = 1,

    /// <summary>External wall-clock timeline (<c>clock</c>).</summary>
    Clock = 2,
}

/// <summary>Target IMSC profile for validation.</summary>
public enum ImscProfile
{
    /// <summary>IMSC 1.1 Text Profile.</summary>
    Imsc11Text = 0,

    /// <summary>IMSC 1.1 Image Profile.</summary>
    Imsc11Image = 1,

    /// <summary>IMSC 1.2 Text Profile.</summary>
    Imsc12Text = 2,

    /// <summary>IMSC 1.2 Image Profile.</summary>
    Imsc12Image = 3,
}

/// <summary>Severity of a TTML profile validation issue.</summary>
public enum TtmlValidationSeverity
{
    /// <summary>Informational warning that does not fail strict profile validity.</summary>
    Warning = 0,

    /// <summary>Profile conformance error.</summary>
    Error = 1,
}

/// <summary>Exact rational timing context derived from TTML <c>ttp:*</c> parameters.</summary>
public sealed record TtmlTimecodeContext
{
    /// <summary>Default 30 fps non-drop media context.</summary>
    public static TtmlTimecodeContext Default { get; } = new();

    /// <summary>23.976 fps (24 * 1000 / 1001) non-drop context.</summary>
    public static TtmlTimecodeContext Ntsc23976 { get; } = new()
    {
        FrameRate = 24,
        FrameRateMultiplierNumerator = 1000,
        FrameRateMultiplierDenominator = 1001,
        DropMode = TtmlDropMode.NonDrop,
        Timebase = TtmlTimebase.Smpte,
    };

    /// <summary>29.97 fps (30 * 1000 / 1001) non-drop context.</summary>
    public static TtmlTimecodeContext Ntsc2997NonDrop { get; } = new()
    {
        FrameRate = 30,
        FrameRateMultiplierNumerator = 1000,
        FrameRateMultiplierDenominator = 1001,
        DropMode = TtmlDropMode.NonDrop,
        Timebase = TtmlTimebase.Smpte,
    };

    /// <summary>29.97 fps (30 * 1000 / 1001) NTSC drop-frame context.</summary>
    public static TtmlTimecodeContext Ntsc2997Drop { get; } = new()
    {
        FrameRate = 30,
        FrameRateMultiplierNumerator = 1000,
        FrameRateMultiplierDenominator = 1001,
        DropMode = TtmlDropMode.DropNtsc,
        Timebase = TtmlTimebase.Smpte,
    };

    /// <summary>59.94 fps (60 * 1000 / 1001) non-drop context.</summary>
    public static TtmlTimecodeContext Ntsc5994NonDrop { get; } = new()
    {
        FrameRate = 60,
        FrameRateMultiplierNumerator = 1000,
        FrameRateMultiplierDenominator = 1001,
        DropMode = TtmlDropMode.NonDrop,
        Timebase = TtmlTimebase.Smpte,
    };

    /// <summary>59.94 fps (60 * 1000 / 1001) NTSC drop-frame context.</summary>
    public static TtmlTimecodeContext Ntsc5994Drop { get; } = new()
    {
        FrameRate = 60,
        FrameRateMultiplierNumerator = 1000,
        FrameRateMultiplierDenominator = 1001,
        DropMode = TtmlDropMode.DropNtsc,
        Timebase = TtmlTimebase.Smpte,
    };

    /// <summary>25 fps PAL non-drop context.</summary>
    public static TtmlTimecodeContext Pal25 { get; } = new()
    {
        FrameRate = 25,
        DropMode = TtmlDropMode.NonDrop,
        Timebase = TtmlTimebase.Smpte,
    };

    /// <summary>25 fps PAL drop-frame context (<c>dropPAL</c>).</summary>
    public static TtmlTimecodeContext Pal25Drop { get; } = new()
    {
        FrameRate = 25,
        DropMode = TtmlDropMode.DropPal,
        Timebase = TtmlTimebase.Smpte,
    };

    /// <summary>50 fps PAL non-drop context.</summary>
    public static TtmlTimecodeContext Pal50 { get; } = new()
    {
        FrameRate = 50,
        DropMode = TtmlDropMode.NonDrop,
        Timebase = TtmlTimebase.Smpte,
    };

    /// <summary>24 fps film non-drop context.</summary>
    public static TtmlTimecodeContext Film24 { get; } = new()
    {
        FrameRate = 24,
        DropMode = TtmlDropMode.NonDrop,
        Timebase = TtmlTimebase.Smpte,
    };

    /// <summary>Nominal integer frame rate (<c>ttp:frameRate</c>). Defaults to 30.</summary>
    public int FrameRate { get; init; } = 30;

    /// <summary>Numerator of <c>ttp:frameRateMultiplier</c>. Defaults to 1.</summary>
    public int FrameRateMultiplierNumerator { get; init; } = 1;

    /// <summary>Denominator of <c>ttp:frameRateMultiplier</c>. Defaults to 1.</summary>
    public int FrameRateMultiplierDenominator { get; init; } = 1;

    /// <summary>Sub-frame rate per frame (<c>ttp:subFrameRate</c>). Defaults to 1.</summary>
    public int SubFrameRate { get; init; } = 1;

    /// <summary>Tick rate per second (<c>ttp:tickRate</c>). Defaults to 1.</summary>
    public long TickRate { get; init; } = 1;

    /// <summary>SMPTE drop mode (<c>ttp:dropMode</c>). Defaults to <see cref="TtmlDropMode.NonDrop"/>.</summary>
    public TtmlDropMode DropMode { get; init; } = TtmlDropMode.NonDrop;

    /// <summary>Document time base (<c>ttp:timeBase</c>). Defaults to <see cref="TtmlTimebase.Media"/>.</summary>
    public TtmlTimebase Timebase { get; init; } = TtmlTimebase.Media;

    /// <summary>Gets the exact rational numerator of the effective frame rate.</summary>
    public Int128 EffectiveFrameRateNumerator
    {
        get
        {
            Validate();
            Int128 num = (Int128)FrameRate * FrameRateMultiplierNumerator;
            Int128 den = FrameRateMultiplierDenominator;
            Int128 g = TtmlTimecode.Gcd(num, den);
            return num / g;
        }
    }

    /// <summary>Gets the exact rational denominator of the effective frame rate.</summary>
    public Int128 EffectiveFrameRateDenominator
    {
        get
        {
            Validate();
            Int128 num = (Int128)FrameRate * FrameRateMultiplierNumerator;
            Int128 den = FrameRateMultiplierDenominator;
            Int128 g = TtmlTimecode.Gcd(num, den);
            return den / g;
        }
    }

    /// <summary>Validates all timing parameters and throws <see cref="TtmlFormatException"/> when invalid.</summary>
    public void Validate()
    {
        if (FrameRate <= 0)
            throw new TtmlFormatException("TTML_INVALID_FRAME_RATE", "FrameRate must be positive.");
        if (FrameRateMultiplierNumerator <= 0 || FrameRateMultiplierDenominator <= 0)
            throw new TtmlFormatException("TTML_INVALID_MULTIPLIER", "FrameRateMultiplier numerator and denominator must be positive.");
        if (SubFrameRate <= 0)
            throw new TtmlFormatException("TTML_INVALID_SUBFRAME_RATE", "SubFrameRate must be positive.");
        if (TickRate <= 0)
            throw new TtmlFormatException("TTML_INVALID_TICK_RATE", "TickRate must be positive.");
        if (DropMode == TtmlDropMode.DropNtsc && FrameRate is not (30 or 60))
            throw new TtmlFormatException("TTML_INVALID_DROP_MODE", "dropNTSC is only defined for nominal frameRate 30 or 60.");
        if (DropMode == TtmlDropMode.DropPal && FrameRate != 25)
            throw new TtmlFormatException("TTML_INVALID_DROP_MODE", "dropPAL is only defined for nominal frameRate 25.");
    }
}

/// <summary>Resource limits for TTML and SMPTE-TT parsing.</summary>
public sealed record TtmlOptions
{
    private readonly int _maxDepth = 64;
    private readonly int _maxStyleChainDepth = 32;

    /// <summary>Shared default parsing options.</summary>
    public static TtmlOptions Default { get; } = new();

    /// <summary>Maximum UTF-8 XML input size in bytes. Defaults to 32 MiB.</summary>
    public int MaxDocumentBytes { get; init; } = 32 * 1024 * 1024;

    /// <summary>Maximum XML element nesting depth (1..1024). Defaults to 64.</summary>
    public int MaxDepth
    {
        get => _maxDepth;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 1024);
            _maxDepth = value;
        }
    }

    /// <summary>Maximum attributes per element. Defaults to 128.</summary>
    public int MaxAttributesPerElement { get; init; } = 128;

    /// <summary>Maximum number of cues (<c>&lt;p&gt;</c> elements). Defaults to 200,000.</summary>
    public int MaxCues { get; init; } = 200_000;

    /// <summary>Maximum number of <c>&lt;style&gt;</c> definitions. Defaults to 4,096.</summary>
    public int MaxStyles { get; init; } = 4_096;

    /// <summary>Maximum number of <c>&lt;region&gt;</c> definitions. Defaults to 1,024.</summary>
    public int MaxRegions { get; init; } = 1_024;

    /// <summary>Maximum style inheritance chain depth (1..1024). Defaults to 32.</summary>
    public int MaxStyleChainDepth
    {
        get => _maxStyleChainDepth;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 1024);
            _maxStyleChainDepth = value;
        }
    }

    /// <summary>Maximum decoded bytes per <c>&lt;smpte:image&gt;</c> and in aggregate. Defaults to 2 MiB.</summary>
    public int MaxBase64Bytes { get; init; } = 2 * 1024 * 1024;
}

/// <summary>Exception thrown when a TTML, IMSC, EBU-TT-D, or SMPTE-TT document is invalid or exceeds a configured limit.</summary>
public sealed class TtmlFormatException : FormatException
{
    /// <summary>Gets the stable machine-readable diagnostic code.</summary>
    public string ErrorCode { get; }

    /// <summary>Initializes a new <see cref="TtmlFormatException"/>.</summary>
    public TtmlFormatException(string errorCode, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        ErrorCode = errorCode;
    }
}

/// <summary>Single TTML profile validation finding.</summary>
public sealed record TtmlValidationIssue(
    string Code,
    TtmlValidationSeverity Severity,
    string Message,
    string? Location = null);

/// <summary>Result of validating a TTML document against an IMSC or EBU-TT-D profile.</summary>
public sealed class TtmlValidationResult
{
    /// <summary>Gets the validated profile identifier.</summary>
    public string Profile { get; }

    /// <summary>Gets all validation issues ordered as discovered.</summary>
    public IReadOnlyList<TtmlValidationIssue> Issues { get; }

    /// <summary>Gets whether zero <see cref="TtmlValidationSeverity.Error"/> issues were reported.</summary>
    public bool IsValid { get; }

    /// <summary>Initializes a new validation result.</summary>
    public TtmlValidationResult(string profile, IReadOnlyList<TtmlValidationIssue> issues)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        ArgumentNullException.ThrowIfNull(issues);
        Profile = profile;
        Issues = issues;
        bool valid = true;
        for (int i = 0; i < issues.Count; i++)
        {
            if (issues[i].Severity == TtmlValidationSeverity.Error)
            {
                valid = false;
                break;
            }
        }
        IsValid = valid;
    }
}

/// <summary>TTML <c>&lt;style&gt;</c> definition.</summary>
public sealed record TtmlStyle(
    string Id,
    IReadOnlyList<string> ReferencedStyleIds,
    IReadOnlyDictionary<string, string> Properties);

/// <summary>TTML <c>&lt;region&gt;</c> definition.</summary>
public sealed record TtmlRegion(
    string Id,
    IReadOnlyList<string> ReferencedStyleIds,
    IReadOnlyDictionary<string, string> Properties);

/// <summary>Inline <c>&lt;span&gt;</c> or text segment inside a <see cref="TtmlCue"/>.</summary>
public sealed record TtmlSpan(
    string Text,
    bool PreserveSpace,
    IReadOnlyDictionary<string, string> ComputedStyles);

/// <summary>Timed text cue representing a TTML <c>&lt;p&gt;</c> element with cascaded styles and whitespace mode.</summary>
public sealed record TtmlCue(
    string? Id,
    string? RegionId,
    string? StyleId,
    TtmlTimecode Begin,
    TtmlTimecode End,
    string Text,
    bool PreserveSpace,
    IReadOnlyDictionary<string, string> ComputedStyles,
    IReadOnlyList<TtmlSpan> Spans);

/// <summary>Decoded <c>&lt;smpte:image&gt;</c> element from a SMPTE-TT document.</summary>
public sealed record SmpteImage(
    string Id,
    string ImageType,
    string Encoding,
    ReadOnlyMemory<byte> DecodedBytes);

/// <summary>Parsed SMPTE-TT document pairing TTML cues with bounded decoded images.</summary>
public sealed class SmpteTtDocument
{
    /// <summary>Gets the underlying parsed TTML document.</summary>
    public TtmlDocument Ttml { get; }

    /// <summary>Gets the decoded <c>&lt;smpte:image&gt;</c> entries.</summary>
    public IReadOnlyList<SmpteImage> Images { get; }

    /// <summary>Gets the total decoded byte count across all images.</summary>
    public int TotalDecodedImageBytes { get; }

    /// <summary>Initializes a new <see cref="SmpteTtDocument"/>.</summary>
    public SmpteTtDocument(TtmlDocument ttml, IReadOnlyList<SmpteImage> images, int totalDecodedImageBytes)
    {
        ArgumentNullException.ThrowIfNull(ttml);
        ArgumentNullException.ThrowIfNull(images);
        Ttml = ttml;
        Images = images;
        TotalDecodedImageBytes = totalDecodedImageBytes;
    }
}
