using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization.Metadata;
using System.Xml.Linq;
using Xunit;
using static SystemTextXml.Tests.WcfBclInteropContractsTests;

namespace SystemTextXml.Tests;

public sealed class WriterDispatchTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    [Fact]
    public async Task Selects_second_registration_at_root_and_nested_positions()
    {
        var options = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        InterpAnimal cat = new InterpCat { Name = "Lynx", Lives = 7 };
        var zoo = new ZooContainer
        {
            Featured = cat,
            Transport = new InterpVehicle { Wheels = 2 },
            Critters = [new InterpDog { Name = "Fern" }, cat, null],
            ArrayPets = [cat],
        };
        XName type = XName.Get("type", Xsi);
        XElement root = await CheckAsync(cat, options);
        Assert.Equal("InterpCat", root.Attribute(type)?.Value);
        Assert.Equal("7", root.Element("Lives")?.Value);
        XElement envelope = await CheckAsync(zoo, options);
        Assert.Equal("InterpCat", envelope.Element("Featured")?.Attribute(type)?.Value);
        Assert.Null(envelope.Element("Transport")!.Attribute(type));
        XElement[] items = envelope.Element("Critters")!.Elements("Critter").ToArray();
        Assert.Equal(3, items.Length);
        Assert.Equal("InterpDog", items[0].Attribute(type)?.Value);
        Assert.Equal("InterpCat", items[1].Attribute(type)?.Value);
        Assert.Equal("true", items[2].Attribute(XName.Get("nil", Xsi))?.Value);
        Assert.Equal("InterpCat", Assert.Single(envelope.Element("ArrayPets")!.Elements()).Attribute(type)?.Value);

        static async Task<XElement> CheckAsync<T>(T item, XmlSerializerOptions options)
        {
            byte[] expected = XmlSerializer.SerializeToUtf8Bytes(item, options);
            using var buffer = new MemoryStream();
            await XmlSerializer.SerializeAsync(buffer, item, options);
            Assert.Equal(expected, buffer.ToArray());
            using var target = new MemoryStream();
            var pipe = PipeWriter.Create(target, new StreamPipeWriterOptions(leaveOpen: true));
            await XmlSerializer.SerializeAsync(pipe, item, options);
            await pipe.CompleteAsync();
            Assert.Equal(expected, target.ToArray());
            return XElement.Parse(Encoding.UTF8.GetString(expected));
        }
    }

    [Fact]
    public async Task Rejects_unregistered_runtime_types_before_substituting_a_base_contract()
    {
        var options = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        InterpAnimal value = new UnregisteredBunny();
        var nested = new ZooContainer { Featured = value };
        var rootError = Assert.Throws<NotSupportedException>(() => XmlSerializer.Serialize(value, options));
        var nestedError = Assert.Throws<NotSupportedException>(() => XmlSerializer.Serialize(nested, options));
        Assert.Equal("Runtime root type is not explicitly registered.", rootError.Message);
        Assert.Equal("Runtime type is not explicitly registered.", nestedError.Message);
        using var stream = new MemoryStream();
        var asyncRoot = await Assert.ThrowsAsync<NotSupportedException>(() => XmlSerializer.SerializeAsync(stream, value, options));
        Assert.Equal(rootError.Message, asyncRoot.Message);
        Assert.Equal(0, stream.Length);
        var asyncNested = await Assert.ThrowsAsync<NotSupportedException>(() => XmlSerializer.SerializeAsync(stream, nested, options));
        Assert.Equal(nestedError.Message, asyncNested.Message);
    }

    [Theory]
    [InlineData("type", typeof(ArgumentException))]
    [InlineData("TYPE", typeof(InvalidOperationException))]
    public void Discriminator_attribute_conflict_preserves_exact_match_precedence(string name, Type expected)
    {
        var baseInfo = new XmlTypeInfo<InterpVehicle>("vehicle", static () => new InterpVehicle(), []);
        var car = new XmlTypeInfo<InterpCar>("car", static () => new InterpCar(),
            [new XmlPropertyInfo(name, typeof(string), static _ => "collision", null, XmlMemberKind.Attribute, Xsi)]);
        var poly = baseInfo.WithDerivedTypes([new("car", car)]);
        var options = new XmlSerializerOptions { UseXsiTypeDiscriminator = true, PropertyNameCaseInsensitive = true };
        Assert.Throws(expected, () => XmlSerializer.Serialize<InterpVehicle>(new InterpCar(), options, poly));
    }
}
