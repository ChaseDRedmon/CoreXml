using System.IO;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public class OptionsFallbackModel
{
    [XmlElement("Name")] public string? Name { get; set; }
    [XmlElement("Count")] public int Count { get; set; }
}

[XmlSerializable(typeof(OptionsFallbackModel))]
public partial class OptionsFallbackContext : XmlSerializerContext;

// Issue #354 also exercises models with attribute members: the root HasAttributes decline does not apply there,
// so an unmapped attribute would otherwise be silently ignored while UnmappedMemberHandling.Disallow demands a throw.
public class OptionsAttrModel
{
    [XmlElement("A")] public int A { get; set; }
    [XmlAttribute("X")] public string? X { get; set; }
}

[XmlSerializable(typeof(OptionsAttrModel))]
public partial class OptionsAttrContext : XmlSerializerContext;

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

    // Oracle rows R1/R2: reflection throws "XML document character limit exceeded." for the over-limit document.
    [Fact]
    public void MaxCharactersInDocument_OverLimitDocument_Declined()
    {
        var options = new XmlSerializerOptions { MaxCharactersInDocument = 10 };
        Assert.False(new OptionsFallbackContext(options).TryDeserialize(typeof(OptionsFallbackModel), Xml, out _));
        var ex = Assert.Throws<XmlProcessingException>(() => S.Deserialize<OptionsFallbackModel>(new MemoryStream(Xml), options));
        Assert.Contains("character limit exceeded", ex.Message);
    }

    // Oracle rows R5-R7: the default 16 MiB limit is enforced too; a larger document must not slip through.
    [Fact]
    public void DefaultLimit_LargeDocument_Declined()
    {
        string unit = "<OptionsFallbackModel><Name>x</Name><Count>3</Count></OptionsFallbackModel>";
        var big = Encoding.UTF8.GetBytes(unit + new string(' ', (int)(16L * 1024 * 1024) - unit.Length + 1));
        Assert.False(new OptionsFallbackContext(new XmlSerializerOptions()).TryDeserialize(typeof(OptionsFallbackModel), big, out _));
        var ex = Assert.Throws<XmlProcessingException>(() => S.Deserialize<OptionsFallbackModel>(new MemoryStream(big), new XmlSerializerOptions()));
        Assert.Contains("character limit exceeded", ex.Message);
    }

    // Oracle row R8: a custom limit above the document still engages the fast path (honored, not blanket-declined).
    [Fact]
    public void MaxCharactersInDocument_UnderLimitDocument_StillFastPath()
    {
        var options = new XmlSerializerOptions { MaxCharactersInDocument = 1000 };
        Assert.True(new OptionsFallbackContext(options).TryDeserialize(typeof(OptionsFallbackModel), Xml, out var v));
        var m = (OptionsFallbackModel)v!;
        Assert.Equal("x", m.Name);
        Assert.Equal(3, m.Count);
    }

    // Oracle rows R9/R10: reflection throws "Unmapped XML member '{}Y'."; the fast path must decline instead of ignoring it.
    [Fact]
    public void Disallow_UnmappedAttribute_Declined()
    {
        var options = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        var doc = Encoding.UTF8.GetBytes("<OptionsAttrModel Y=\"u\" X=\"v\"><A>3</A></OptionsAttrModel>");
        Assert.False(new OptionsAttrContext(options).TryDeserialize(typeof(OptionsAttrModel), doc, out _));
        var ex = Assert.Throws<XmlProcessingException>(() => S.Deserialize<OptionsAttrModel>(new MemoryStream(doc), options));
        Assert.Contains("Unmapped XML member", ex.Message);
    }

    // Oracle rows R11/R12: under Disallow the context declines wholesale; the reflection fallback still returns the correct value.
    [Fact]
    public void Disallow_MappedOnly_StillReadsCorrectly()
    {
        var options = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        var doc = Encoding.UTF8.GetBytes("<OptionsAttrModel X=\"v\"><A>3</A></OptionsAttrModel>");
        Assert.False(new OptionsAttrContext(options).TryDeserialize(typeof(OptionsAttrModel), doc, out _));
        var m = S.Deserialize<OptionsAttrModel>(new MemoryStream(doc), options)!;
        Assert.Equal(3, m.A);
        Assert.Equal("v", m.X);
    }
}
