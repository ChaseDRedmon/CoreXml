using System.Text.Json;

namespace System.Text.Xml.Json;

/// <summary>Defines the wire names and resource limits for one reusable XML and JSON mapping.</summary>
public sealed class XmlJsonTranscodeOptions
{
    /// <summary>Prefix for attribute keys. The default is <c>@</c>.</summary>
    public string AttributePrefix { get; init; } = "@";

    /// <summary>Key for text and ordered mixed content. Defaults to <c>#text</c>.</summary>
    public string TextKey { get; init; } = "#text";

    /// <summary>Optional JSON name policy applied once to metadata names, including the root.</summary>
    public JsonNamingPolicy? PropertyNamingPolicy { get; init; }

    /// <summary>Maximum number of nested XML elements. Defaults to 64.</summary>
    public int MaxDepth { get; init; } = 64;

    /// <summary>Maximum attributes per tag, including namespace declarations. Defaults to 256.</summary>
    public int MaxAttributes { get; init; } = 256;

    /// <summary>Maximum UTF-8 bytes in an input token or an accumulated simple value. Defaults to 1 MiB.</summary>
    public int MaxTokenBytes { get; init; } = 1024 * 1024;

    /// <summary>Maximum bytes of attribute values or of one pending convention child per level. Defaults to 1 MiB.</summary>
    public int MaxBufferedBytes { get; init; } = 1024 * 1024;

    /// <summary>Independent upper bound for input and output lengths in bytes. Defaults to 64 MiB.</summary>
    public long MaxDocumentBytes { get; init; } = 64L * 1024 * 1024;

    internal int JsonDepth => (int)Math.Clamp((long)MaxDepth * 4L + 4L, 1L, int.MaxValue);

    internal static XmlJsonTranscodeOptions Check(XmlJsonTranscodeOptions? options)
    {
        options ??= new();
        ArgumentException.ThrowIfNullOrEmpty(options.AttributePrefix, nameof(options));
        ArgumentException.ThrowIfNullOrEmpty(options.TextKey, nameof(options));
        if (IsNameStart(options.AttributePrefix[0]) || IsNameStart(options.TextKey[0]) ||
            options.TextKey.StartsWith(options.AttributePrefix, StringComparison.Ordinal))
            throw new ArgumentException("Reserve distinct non-name markers for attributes and text.", nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxDepth, nameof(options));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.MaxDepth, 4096, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxAttributes, nameof(options));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.MaxAttributes, 65535, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxTokenBytes, nameof(options));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.MaxTokenBytes, 128 * 1024 * 1024, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxBufferedBytes, nameof(options));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.MaxBufferedBytes, 128 * 1024 * 1024, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxDocumentBytes, nameof(options));
        return options;

        static bool IsNameStart(char c) => c >= 128 || char.IsAsciiLetter(c) || c is '_' or ':';
    }
}
