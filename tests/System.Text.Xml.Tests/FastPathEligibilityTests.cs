using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;

namespace SystemTextXml.Tests;

public class PrivateSetterModel
{
    [XmlElement("Value")] public string Value { get; private set; } = string.Empty;
}

[XmlSerializable(typeof(PrivateSetterModel))]
public partial class PrivateSetterContext : XmlSerializerContext;

public class ByteArrayModel
{
    [XmlElement("Data")] public byte[] Data { get; set; } = Array.Empty<byte>();
}

[XmlSerializable(typeof(ByteArrayModel))]
public partial class ByteArrayModelContext : XmlSerializerContext;

/// <summary>A property with a non-public setter cannot be assigned by generated code, so the model must be excluded
/// from the one-pass fast path and handled by reflection instead (rather than emitting non-compilable code).</summary>
public sealed class FastPathEligibilityTests
{
    private static readonly PrivateSetterContext Context = new();
    private static readonly ByteArrayModelContext ByteArrayContext = new();

    [Fact]
    public void PrivateSetterModel_FastPathRejectsOnRead()
    {
        var xml = Encoding.UTF8.GetBytes("<PrivateSetterModel><Value>x</Value></PrivateSetterModel>");
        Assert.False(Context.TryDeserialize(typeof(PrivateSetterModel), xml, out _),
            "a property with a private setter must not be handled by the one-pass fast path on read");
    }

    [Fact]
    public void ByteArrayModel_FastPathRejectsBecauseBase64Scalar()
    {
        var m = new ByteArrayModel { Data = new byte[] { 1, 2, 3 } };
        Assert.False(ByteArrayContext.TrySerialize(typeof(ByteArrayModel), m, out _),
            "byte[] is a base64 scalar in the reflection path, so the fast path must not handle it on write");
        var xml = Encoding.UTF8.GetBytes("<ByteArrayModel><Data>AQID</Data></ByteArrayModel>");
        Assert.False(ByteArrayContext.TryDeserialize(typeof(ByteArrayModel), xml, out _),
            "byte[] is a base64 scalar in the reflection path, so the fast path must not handle it on read");
    }
}
