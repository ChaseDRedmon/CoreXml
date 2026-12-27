using Bytes = System.Memory<byte>;
using ReadOnlyBytes = System.ReadOnlyMemory<byte>;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed partial class ByteMemoryScalarTests
{
    private static partial void AssertNonzeroBase64PadBitsProfile(string base64, string expected)
    {
        // .NET 11 Convert.FromBase64String delegates to Base64.DecodeFromChars, which strictly
        // rejects non-zero unused pad bits per RFC 4648 §3.5 / xs:base64Binary.
        _ = expected;
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<byte[]>("<Array>" + base64 + "</Array>"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<Bytes>("<Memory>" + base64 + "</Memory>"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<ReadOnlyBytes>("<ReadOnlyMemory>" + base64 + "</ReadOnlyMemory>"));
    }
}
