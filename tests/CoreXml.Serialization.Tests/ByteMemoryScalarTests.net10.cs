using System.Text;
using Bytes = System.Memory<byte>;
using ReadOnlyBytes = System.ReadOnlyMemory<byte>;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed partial class ByteMemoryScalarTests
{
    private static partial void AssertNonzeroBase64PadBitsProfile(string base64, string expected)
    {
        // .NET 10 Convert.FromBase64String accepts non-zero unused pad bits.
        byte[] bytes = Encoding.ASCII.GetBytes(expected);
        Serializer.Deserialize<byte[]>("<Array>" + base64 + "</Array>").ShouldBe(bytes);
        Serializer.Deserialize<Bytes>("<Memory>" + base64 + "</Memory>").ToArray().ShouldBe(bytes);
        Serializer.Deserialize<ReadOnlyBytes>("<ReadOnlyMemory>" + base64 + "</ReadOnlyMemory>").ToArray().ShouldBe(bytes);
    }
}
