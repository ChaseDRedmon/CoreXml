using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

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

    [Fact]
    public void IgnoreNullValues_SkipsNullElements()
    {
        var m = new OptionsModel { Name = null, Count = 5, Active = true, Price = 1.5 };
        Assert.Equal(Reflection<OptionsModel>(m, new XmlSerializerOptions { IgnoreNullValues = true }),
            Fast<OptionsModel>(m, new XmlSerializerOptions { IgnoreNullValues = true }));
    }

    [Fact]
    public void IgnoreNullValues_DefaultOptions_WritesNil()
    {
        var m = new OptionsModel { Name = null, Count = 5, Active = true, Price = 1.5 };
        Assert.Equal(Reflection<OptionsModel>(m, new XmlSerializerOptions()),
            Fast<OptionsModel>(m, new XmlSerializerOptions()));
    }

    [Fact]
    public void WhenWritingNull_SkipsNullElements()
    {
        var m = new OptionsNullModel { Name = null, Count = 7 };
        Assert.Equal(Reflection<OptionsNullModel>(m, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull }),
            Fast<OptionsNullModel>(m, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull }));
    }

    [Fact]
    public void WhenWritingDefault_SkipsDefaultValue()
    {
        var m = new OptionsModel { Name = "x", Count = 0, Active = false, Price = 0.0 };
        Assert.Equal(Reflection<OptionsModel>(m, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault }),
            Fast<OptionsModel>(m, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault }));
    }

    [Fact]
    public void WhenWritingDefault_WritesNonDefault()
    {
        var m = new OptionsModel { Name = "x", Count = 3, Active = true, Price = 2.5 };
        Assert.Equal(Reflection<OptionsModel>(m, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault }),
            Fast<OptionsModel>(m, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault }));
    }

    [Fact]
    public void WhenWritingNull_WritesNonNull()
    {
        var m = new OptionsNullModel { Name = "x", Count = 7 };
        Assert.Equal(Reflection<OptionsNullModel>(m, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull }),
            Fast<OptionsNullModel>(m, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull }));
    }

    [Fact]
    public void DefaultOptions_unchanged()
    {
        var m = new OptionsModel { Name = "x", Count = 3, Active = true, Price = 2.5 };
        Assert.Equal(Reflection<OptionsModel>(m, new XmlSerializerOptions()),
            Fast<OptionsModel>(m, new XmlSerializerOptions()));
    }
}
