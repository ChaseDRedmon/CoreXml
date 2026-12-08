using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;

namespace SystemTextXml.Tests;

public class OptionsFallbackModel
{
    [XmlElement("Name")] public string? Name { get; set; }
    [XmlElement("Count")] public int Count { get; set; }
}

[XmlSerializable(typeof(OptionsFallbackModel))]
public partial class OptionsFallbackContext : XmlSerializerContext;

/// <summary>The one-pass fast path must fall back to reflection when it encounters options it does not honor,
/// so it never diverges from the reflection path.</summary>
public sealed class FastPathOptionsFallbackTests
{
    private static readonly byte[] Xml =
        Encoding.UTF8.GetBytes("<OptionsFallbackModel><Name>x</Name><Count>3</Count></OptionsFallbackModel>");

    [Fact]
    public void DefaultOptions_FastPathHandlesRead()
    {
        var ctx = new OptionsFallbackContext(new XmlSerializerOptions());
        Assert.True(ctx.TryDeserialize(typeof(OptionsFallbackModel), Xml, out var v));
        var m = (OptionsFallbackModel)v!;
        Assert.Equal("x", m.Name);
        Assert.Equal(3, m.Count);
    }

    [Fact]
    public void PropertyNameCaseInsensitive_ReadFallsBack()
    {
        var ctx = new OptionsFallbackContext(new XmlSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.False(ctx.TryDeserialize(typeof(OptionsFallbackModel), Xml, out _));
    }

    [Fact]
    public void RespectRequiredConstructorParameters_ReadFallsBack()
    {
        var ctx = new OptionsFallbackContext(new XmlSerializerOptions { RespectRequiredConstructorParameters = true });
        Assert.False(ctx.TryDeserialize(typeof(OptionsFallbackModel), Xml, out _));
    }

    [Fact]
    public void RespectNullableAnnotations_ReadFallsBack()
    {
        var ctx = new OptionsFallbackContext(new XmlSerializerOptions { RespectNullableAnnotations = true });
        Assert.False(ctx.TryDeserialize(typeof(OptionsFallbackModel), Xml, out _));
    }

    [Fact]
    public void DictionaryKeyPolicy_WriteFallsBack()
    {
        var ctx = new OptionsFallbackContext(new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase });
        var m = new OptionsFallbackModel { Name = "x", Count = 3 };
        Assert.False(ctx.TrySerialize(typeof(OptionsFallbackModel), m, out _));
    }

    [Fact]
    public void DefaultOptions_FastPathHandlesWrite()
    {
        var ctx = new OptionsFallbackContext(new XmlSerializerOptions());
        var m = new OptionsFallbackModel { Name = "x", Count = 3 };
        Assert.True(ctx.TrySerialize(typeof(OptionsFallbackModel), m, out byte[]? bytes));
        Assert.NotNull(bytes);
    }
}
