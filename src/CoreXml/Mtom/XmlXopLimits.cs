namespace CoreXml.Mtom;

/// <summary>Resource and security limits enforced when reading or writing MTOM/XOP MIME packages.</summary>
public sealed class XmlXopLimits
{
    /// <summary>Default minimum binary payload size in bytes before externalizing to an <c>&lt;xop:Include&gt;</c> MIME part (768 bytes).</summary>
    public const int DefaultMtomThresholdBytes = 768;

    private int _maxParts = 256;
    private int _maxHeaderBytes = 16 * 1024;
    private long _maxPartBytes = 256L * 1024 * 1024;
    private long _maxTotalAttachmentBytes = 512L * 1024 * 1024;
    private long? _maxTotalResolvedBytes;
    private int _maxInMemoryPartBytes = 1024 * 1024;
    private int _maxRootXmlBytes = 16 * 1024 * 1024;
    private string? _stagingDirectory;

    /// <summary>Gets or sets the maximum number of MIME parts (including the root XOP XML part). Defaults to 256.</summary>
    public int MaxParts
    {
        get => _maxParts;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxParts = value;
        }
    }

    /// <summary>Gets or sets the maximum size in bytes of any single MIME part header block. Defaults to 16 KiB.</summary>
    public int MaxHeaderBytes
    {
        get => _maxHeaderBytes;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxHeaderBytes = value;
        }
    }

    /// <summary>Gets or sets the maximum size in bytes of any single attachment MIME part body. Defaults to 256 MiB.</summary>
    public long MaxPartBytes
    {
        get => _maxPartBytes;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxPartBytes = value;
        }
    }

    /// <summary>Gets or sets the maximum aggregate size in bytes across all attachment MIME parts. Defaults to 512 MiB.</summary>
    public long MaxTotalAttachmentBytes
    {
        get => _maxTotalAttachmentBytes;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxTotalAttachmentBytes = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum cumulative size in bytes resolved across all <c>&lt;xop:Include&gt;</c>
    /// attachment references. When unset, defaults to <see cref="MaxTotalAttachmentBytes"/> (512 MiB by default).
    /// </summary>
    public long MaxTotalResolvedBytes
    {
        get => _maxTotalResolvedBytes ?? _maxTotalAttachmentBytes;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxTotalResolvedBytes = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum size in bytes of an attachment part kept in managed memory before
    /// spilling to an ephemeral AES-256-GCM encrypted temporary file. Defaults to 1 MiB.
    /// </summary>
    public int MaxInMemoryPartBytes
    {
        get => _maxInMemoryPartBytes;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _maxInMemoryPartBytes = value;
        }
    }

    /// <summary>Gets or sets the maximum size in bytes of the root XOP XML Infoset MIME part. Defaults to 16 MiB.</summary>
    public int MaxRootXmlBytes
    {
        get => _maxRootXmlBytes;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxRootXmlBytes = value;
        }
    }

    /// <summary>
    /// Gets or sets an optional private directory for encrypted temporary attachment spill files.
    /// Defaults to <see cref="Path.GetTempPath"/> when <see langword="null"/> or whitespace.
    /// </summary>
    /// <remarks>
    /// On Windows Services or IIS, set an explicit ACL-restricted directory because <see cref="Path.GetTempPath"/>
    /// may resolve to a shared temporary directory.
    /// </remarks>
    public string? StagingDirectory
    {
        get => _stagingDirectory;
        set => _stagingDirectory = value;
    }

    /// <summary>Creates a shallow copy of these limits.</summary>
    public XmlXopLimits Clone() => new()
    {
        MaxParts = _maxParts,
        MaxHeaderBytes = _maxHeaderBytes,
        MaxPartBytes = _maxPartBytes,
        MaxTotalAttachmentBytes = _maxTotalAttachmentBytes,
        _maxTotalResolvedBytes = _maxTotalResolvedBytes,
        MaxInMemoryPartBytes = _maxInMemoryPartBytes,
        MaxRootXmlBytes = _maxRootXmlBytes,
        StagingDirectory = _stagingDirectory
    };
}
