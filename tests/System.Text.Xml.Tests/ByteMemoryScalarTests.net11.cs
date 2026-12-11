using Xunit;
using Bytes = System.Memory<byte>;
using ReadOnlyBytes = System.ReadOnlyMemory<byte>;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed partial class ByteMemoryScalarTests
{
    private static partial void AssertNonzeroBase64PadBitsProfile(string base64, string expected)
    {
        // .NET 11 Convert.FromBase64String delegates to Base64.DecodeFromChars, which strictly
        // rejects non-zero unused pad bits per RFC 4648 §3.5 / xs:base64Binary.
        _ = expected;
        Assert.Throws<FormatException>(() => Serializer.Deserialize<byte[]>("<Array>" + base64 + "</Array>"));
        Assert.Throws<FormatException>(() => Serializer.Deserialize<Bytes>("<Memory>" + base64 + "</Memory>"));
        Assert.Throws<FormatException>(() => Serializer.Deserialize<ReadOnlyBytes>("<ReadOnlyMemory>" + base64 + "</ReadOnlyMemory>"));
    }
}
