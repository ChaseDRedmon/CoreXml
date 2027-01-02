namespace CoreXml.Mtom;

/// <summary>
/// MIME <c>Content-Transfer-Encoding</c> modes supported by <see cref="XmlMultipartWriter"/>.
/// </summary>
public enum XmlMultipartTransferEncoding
{
    /// <summary>Raw binary transfer encoding (<c>binary</c>).</summary>
    Binary = 0,

    /// <summary>8-bit octet transfer encoding (<c>8bit</c>).</summary>
    EightBit = 1,

    /// <summary>7-bit US-ASCII transfer encoding (<c>7bit</c>).</summary>
    SevenBit = 2,

    /// <summary>Base64 transfer encoding (<c>base64</c>).</summary>
    Base64 = 3,
}
