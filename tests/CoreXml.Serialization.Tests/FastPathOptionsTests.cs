using CoreXml;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public class OptionsModel
{
    [XmlElement("Name")] public string? Name { get; set; }
    [XmlElement("Count")] public int Count { get; set; }
    [XmlElement("Active")] public bool Active { get; set; }
    [XmlElement("Price")] public double Price { get; set; }
}

public class OptionsNullModel
{
    [XmlElement("Name")] public string? Name { get; set; }
    [XmlElement("Count")] public int? Count { get; set; }
}

[XmlSerializable(typeof(OptionsModel))]
[XmlSerializable(typeof(OptionsNullModel))]
public partial class OptionsContext : XmlSerializerContext;

public sealed class FastPathOptionsTests
{
    // Each call gets a fresh options instance because the serializer mutates/binds it.
    private static byte[] Reflection<T>(T value, XmlSerializerOptions options) => S.SerializeToUtf8Bytes(value, options);
    private static byte[] Fast<T>(T value, XmlSerializerOptions options) => S.SerializeToUtf8Bytes(value, new OptionsContext(options));

    [Test]
    public void IgnoreNullValues_SkipsNullElements()
    {
        var m = new OptionsModel { Name = null, Count = 5, Active = true, Price = 1.5 };
        Fast<OptionsModel>(m, new XmlSerializerOptions { IgnoreNullValues = true }).ShouldBe(Reflection<OptionsModel>(m, new XmlSerializerOptions { IgnoreNullValues = true }));
    }

    [Test]
    public void IgnoreNullValues_DefaultOptions_WritesNil()
    {
        var m = new OptionsModel { Name = null, Count = 5, Active = true, Price = 1.5 };
        Fast<OptionsModel>(m, new XmlSerializerOptions()).ShouldBe(Reflection<OptionsModel>(m, new XmlSerializerOptions()));
    }

    [Test]
    public void WhenWritingNull_SkipsNullElements()
    {
        var m = new OptionsNullModel { Name = null, Count = 7 };
        Fast<OptionsNullModel>(m, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull }).ShouldBe(Reflection<OptionsNullModel>(m, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull }));
    }

    [Test]
    public void WhenWritingDefault_SkipsDefaultValue()
    {
        var m = new OptionsModel { Name = "x", Count = 0, Active = false, Price = 0.0 };
        Fast<OptionsModel>(m, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault }).ShouldBe(Reflection<OptionsModel>(m, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault }));
    }

    [Test]
    public void WhenWritingDefault_WritesNonDefault()
    {
        var m = new OptionsModel { Name = "x", Count = 3, Active = true, Price = 2.5 };
        Fast<OptionsModel>(m, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault }).ShouldBe(Reflection<OptionsModel>(m, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault }));
    }

    [Test]
    public void WhenWritingNull_WritesNonNull()
    {
        var m = new OptionsNullModel { Name = "x", Count = 7 };
        Fast<OptionsNullModel>(m, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull }).ShouldBe(Reflection<OptionsNullModel>(m, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull }));
    }

    [Test]
    public void DefaultOptions_unchanged()
    {
        var m = new OptionsModel { Name = "x", Count = 3, Active = true, Price = 2.5 };
        Fast<OptionsModel>(m, new XmlSerializerOptions()).ShouldBe(Reflection<OptionsModel>(m, new XmlSerializerOptions()));
    }
}
