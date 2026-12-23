using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Epub;

/// <summary>
/// Strictly <b>non-cryptographic</b> opt-in font de-obfuscation helpers implementing the EPUB 3.3 OCF
/// font mangling algorithms (IDPF SHA-1 first-1040-byte XOR and Adobe 16-byte first-1024-byte XOR).
/// </summary>
/// <remarks>
/// <para><b>Security warning:</b> Neither algorithm provides cryptographic confidentiality, integrity,
/// authentication, or DRM protection. They are reversible obfuscation masks specified exclusively for
/// embedded font licensing compliance in EPUB 3.3 OCF §7.4 and must <b>never</b> be described or used
/// as encryption.</para>
/// <para>This helper is intentionally isolated inside <c>CoreXml.Epub</c> and never touches or
/// weakens <c>CoreXml.Cryptography</c>.</para>
/// </remarks>
public static class EpubFontDeobfuscator
{
    /// <summary>EPUB 3.3 OCF IDPF non-cryptographic font obfuscation algorithm URI.</summary>
    public const string IdpfAlgorithmUri = "http://www.idpf.org/2008/embedding";

    /// <summary>Adobe non-cryptographic font obfuscation algorithm URI.</summary>
    public const string AdobeAlgorithmUri = "http://ns.adobe.com/pdf/enc#RC";

    /// <summary>Number of leading bytes XOR-masked by the IDPF font obfuscation scheme.</summary>
    public const int IdpfPrefixLength = 1040;

    /// <summary>Number of leading bytes XOR-masked by the Adobe font obfuscation scheme.</summary>
    public const int AdobePrefixLength = 1024;

    /// <summary>
    /// Derives the 20-byte IDPF non-cryptographic obfuscation mask key by stripping ASCII whitespace
    /// (U+0020, U+0009, U+000A, U+000D) from <paramref name="uniqueIdentifier"/> and computing SHA-1
    /// over its UTF-8 bytes per EPUB 3.3 OCF §7.4.1.
    /// </summary>
    public static byte[] DeriveIdpfMaskKey(string uniqueIdentifier)
    {
        if (string.IsNullOrEmpty(uniqueIdentifier))
            throw new EpubException(EpubFailureKind.InvalidFontDeobfuscationInput, "Unique identifier is required for IDPF font de-obfuscation.");

        var normalized = new StringBuilder(uniqueIdentifier.Length);
        for (int i = 0; i < uniqueIdentifier.Length; i++)
        {
            char c = uniqueIdentifier[i];
            if (c is not (' ' or '\t' or '\n' or '\r'))
                normalized.Append(c);
        }

        if (normalized.Length == 0)
            throw new EpubException(EpubFailureKind.InvalidFontDeobfuscationInput, "Unique identifier contains only whitespace.");

        byte[] utf8 = Encoding.UTF8.GetBytes(normalized.ToString());
#pragma warning disable CA5350 // Do Not Use Weak Cryptographic Algorithms: SHA-1 is strictly mandated by EPUB 3.3 OCF §7.4.1 non-cryptographic font de-obfuscation (not security/encryption).
        return SHA1.HashData(utf8);
#pragma warning restore CA5350
    }

    /// <summary>
    /// Derives the 16-byte Adobe non-cryptographic obfuscation mask key from a UUID/identifier string
    /// per the Adobe font obfuscation specification (strips <c>urn:uuid:</c>, hyphens, and ASCII whitespace).
    /// </summary>
    public static byte[] DeriveAdobeMaskKey(string uniqueIdentifier)
    {
        if (string.IsNullOrEmpty(uniqueIdentifier))
            throw new EpubException(EpubFailureKind.InvalidFontDeobfuscationInput, "Unique identifier is required for Adobe font de-obfuscation.");

        string trimmed = uniqueIdentifier.Trim();
        if (trimmed.StartsWith("urn:uuid:", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed["urn:uuid:".Length..];

        StackBuffer32<char> hexStorage = default;
        Span<char> hex = hexStorage.AsSpan();
        int count = 0;
        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (c is '-' or ' ' or '\t' or '\n' or '\r')
                continue;

            if (!IsHexChar(c))
            {
                throw new EpubException(
                    EpubFailureKind.InvalidFontDeobfuscationInput,
                    "Adobe font de-obfuscation identifier must contain 32 hexadecimal digits after removing 'urn:uuid:', hyphens, and whitespace.");
            }

            if (count >= 32)
            {
                throw new EpubException(
                    EpubFailureKind.InvalidFontDeobfuscationInput,
                    "Adobe font de-obfuscation identifier exceeds 32 hexadecimal digits.");
            }

            hex[count++] = c;
        }

        if (count != 32)
        {
            throw new EpubException(
                EpubFailureKind.InvalidFontDeobfuscationInput,
                "Adobe font de-obfuscation identifier must contain exactly 32 hexadecimal digits.");
        }

        var key = new byte[16];
        for (int i = 0; i < 16; i++)
            key[i] = (byte)((HexValue(hex[i * 2]) << 4) | HexValue(hex[(i * 2) + 1]));

        return key;
    }

    /// <summary>Applies the reversible IDPF 20-byte XOR mask in place over the first 1,040 bytes of <paramref name="fontBytes"/>.</summary>
    public static void ApplyIdpfMask(Span<byte> fontBytes, string uniqueIdentifier)
    {
        byte[] key = DeriveIdpfMaskKey(uniqueIdentifier);
        ApplyRepeatingXorPrefix(fontBytes, key, IdpfPrefixLength);
    }

    /// <summary>Applies the reversible Adobe 16-byte XOR mask in place over the first 1,024 bytes of <paramref name="fontBytes"/>.</summary>
    public static void ApplyAdobeMask(Span<byte> fontBytes, string uniqueIdentifier)
    {
        byte[] key = DeriveAdobeMaskKey(uniqueIdentifier);
        ApplyRepeatingXorPrefix(fontBytes, key, AdobePrefixLength);
    }

    /// <summary>Returns a de-obfuscated copy of an IDPF-obfuscated font resource (non-cryptographic XOR mask removal).</summary>
    public static byte[] DeobfuscateIdpf(ReadOnlySpan<byte> obfuscatedFont, string uniqueIdentifier)
    {
        byte[] output = obfuscatedFont.ToArray();
        ApplyIdpfMask(output, uniqueIdentifier);
        return output;
    }

    /// <summary>Returns a de-obfuscated copy of an Adobe-obfuscated font resource (non-cryptographic XOR mask removal).</summary>
    public static byte[] DeobfuscateAdobe(ReadOnlySpan<byte> obfuscatedFont, string uniqueIdentifier)
    {
        byte[] output = obfuscatedFont.ToArray();
        ApplyAdobeMask(output, uniqueIdentifier);
        return output;
    }

    /// <summary>
    /// Dispatches strictly to the two EPUB non-cryptographic font de-obfuscation schemes.
    /// Any other URI (including encryption or legacy DRM URIs) is rejected fail-closed.
    /// </summary>
    public static byte[] Deobfuscate(ReadOnlySpan<byte> obfuscatedFont, string algorithmUri, string uniqueIdentifier)
    {
        ArgumentException.ThrowIfNullOrEmpty(algorithmUri);

        if (string.Equals(algorithmUri, IdpfAlgorithmUri, StringComparison.Ordinal))
            return DeobfuscateIdpf(obfuscatedFont, uniqueIdentifier);

        if (string.Equals(algorithmUri, AdobeAlgorithmUri, StringComparison.Ordinal))
            return DeobfuscateAdobe(obfuscatedFont, uniqueIdentifier);

        throw new EpubException(
            EpubFailureKind.UnsupportedLegacyDrm,
            $"Algorithm '{algorithmUri}' is not a supported non-cryptographic font de-obfuscation scheme. Encryption and legacy DRM algorithms are rejected fail-closed.");
    }

    private static void ApplyRepeatingXorPrefix(Span<byte> data, ReadOnlySpan<byte> key, int maxPrefixBytes)
    {
        int limit = Math.Min(data.Length, maxPrefixBytes);
        int keyLen = key.Length;
        for (int i = 0; i < limit; i++)
            data[i] ^= key[i % keyLen];
    }

    private static bool IsHexChar(char c) =>
        c is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F');

    private static int HexValue(char c)
    {
        if (c is >= '0' and <= '9') return c - '0';
        if (c is >= 'a' and <= 'f') return c - 'a' + 10;
        return c - 'A' + 10;
    }
}
