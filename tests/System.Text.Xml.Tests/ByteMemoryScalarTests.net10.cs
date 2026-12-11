using System.Text;
using Xunit;
using Bytes = System.Memory<byte>;
using ReadOnlyBytes = System.ReadOnlyMemory<byte>;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed partial class ByteMemoryScalarTests
{
    private static partial void AssertNonzeroBase64PadBitsProfile(string base64, string expected)
    {
        // .NET 10 Convert.FromBase64String accepts non-zero unused pad bits.
        byte[] bytes = Encoding.ASCII.GetBytes(expected);
        Assert.Equal(bytes, Serializer.Deserialize<byte[]>("<Array>" + base64 + "</Array>"));
        Assert.Equal(bytes, Serializer.Deserialize<Bytes>("<Memory>" + base64 + "</Memory>").ToArray());
        Assert.Equal(bytes, Serializer.Deserialize<ReadOnlyBytes>("<ReadOnlyMemory>" + base64 + "</ReadOnlyMemory>").ToArray());
    }
}
