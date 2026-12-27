using System.Text;
using CoreXml;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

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

/// <summary>A protected setter is invisible to the generated context type, so admitting this model would emit
/// non-compilable assignment code (CS0272); it must fall back to reflection like the private-setter case.</summary>
public class ProtectedSetterModel
{
    [XmlElement("Value")] public string Value { get; protected set; } = string.Empty;
}

[XmlSerializable(typeof(ProtectedSetterModel))]
public partial class ProtectedSetterContext : XmlSerializerContext;

/// <summary>A property with a non-public setter cannot be assigned by generated code, so the model must be excluded
/// from the one-pass fast path and handled by reflection instead (rather than emitting non-compilable code).</summary>
public sealed class FastPathEligibilityTests
{
    private static readonly PrivateSetterContext Context = new();
    private static readonly ByteArrayModelContext ByteArrayContext = new();

    [Test]
    public void PrivateSetterModel_FastPathRejectsOnRead()
    {
        var xml = Encoding.UTF8.GetBytes("<PrivateSetterModel><Value>x</Value></PrivateSetterModel>");
        Context.TryDeserialize(typeof(PrivateSetterModel), xml, out _).ShouldBeFalse(            "a property with a private setter must not be handled by the one-pass fast path on read");
    }

    [Test]
    public void ByteArrayModel_FastPathHandlesBase64Scalar()
    {
        var m = new ByteArrayModel { Data = new byte[] { 1, 2, 3 } };
        ByteArrayContext.TrySerialize(typeof(ByteArrayModel), m, out var serialized).ShouldBeTrue(            "byte[] is serialized as base64 on the one-pass fast path");
        var expected = Encoding.UTF8.GetBytes("<ByteArrayModel><Data>AQID</Data></ByteArrayModel>");
        serialized.ShouldBe(expected);
        ByteArrayContext.TryDeserialize(typeof(ByteArrayModel), expected, out var deserialized).ShouldBeTrue(            "byte[] is deserialized from base64 on the one-pass fast path");
        deserialized.ShouldBeOfType<ByteArrayModel>().Data.ShouldBe(m.Data);
    }

    [Test]
    public void ProtectedSetterModel_FastPathRejectsOnRead()
    {
        var xml = Encoding.UTF8.GetBytes("<ProtectedSetterModel><Value>x</Value></ProtectedSetterModel>");
        new ProtectedSetterContext().TryDeserialize(typeof(ProtectedSetterModel), xml, out _).ShouldBeFalse(            "a property with a protected setter must not be handled by the one-pass fast path on read");
    }
}
