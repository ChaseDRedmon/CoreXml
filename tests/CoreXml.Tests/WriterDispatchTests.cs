using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Serialization.Metadata;
using System.Xml.Linq;
using static CoreXml.Tests.WcfBclInteropContractsTests;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class WriterDispatchTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    [Test]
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
        (root.Attribute(type)?.Value).ShouldBe("InterpCat");
        (root.Element("Lives")?.Value).ShouldBe("7");
        XElement envelope = await CheckAsync(zoo, options);
        (envelope.Element("Featured")?.Attribute(type)?.Value).ShouldBe("InterpCat");
        envelope.Element("Transport")!.Attribute(type).ShouldBeNull();
        XElement[] items = envelope.Element("Critters")!.Elements("Critter").ToArray();
        items.Length.ShouldBe(3);
        (items[0].Attribute(type)?.Value).ShouldBe("InterpDog");
        (items[1].Attribute(type)?.Value).ShouldBe("InterpCat");
        (items[2].Attribute(XName.Get("nil", Xsi))?.Value).ShouldBe("true");
        (envelope.Element("ArrayPets")!.Elements().ShouldHaveSingleItem().Attribute(type)?.Value).ShouldBe("InterpCat");

        static async Task<XElement> CheckAsync<T>(T item, XmlSerializerOptions options)
        {
            byte[] expected = XmlSerializer.SerializeToUtf8Bytes(item, options);
            using var buffer = new MemoryStream();
            await XmlSerializer.SerializeAsync(buffer, item, options);
            buffer.ToArray().ShouldBe(expected);
            using var target = new MemoryStream();
            var pipe = PipeWriter.Create(target, new StreamPipeWriterOptions(leaveOpen: true));
            await XmlSerializer.SerializeAsync(pipe, item, options);
            await pipe.CompleteAsync();
            target.ToArray().ShouldBe(expected);
            return XElement.Parse(Encoding.UTF8.GetString(expected));
        }
    }

    [Test]
    public async Task Rejects_unregistered_runtime_types_before_substituting_a_base_contract()
    {
        var options = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        InterpAnimal value = new UnregisteredBunny();
        var nested = new ZooContainer { Featured = value };
        var rootError = ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Serialize(value, options));
        var nestedError = ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Serialize(nested, options));
        rootError.Message.ShouldBe("Runtime root type is not explicitly registered.");
        nestedError.Message.ShouldBe("Runtime type is not explicitly registered.");
        using var stream = new MemoryStream();
        var asyncRoot = await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() => XmlSerializer.SerializeAsync(stream, value, options));
        asyncRoot.Message.ShouldBe(rootError.Message);
        stream.Length.ShouldBe(0);
        var asyncNested = await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() => XmlSerializer.SerializeAsync(stream, nested, options));
        asyncNested.Message.ShouldBe(nestedError.Message);
    }
    [TestCase("type",typeof(ArgumentException))]
    [TestCase("TYPE",typeof(InvalidOperationException))]
    public void Discriminator_attribute_conflict_preserves_exact_match_precedence(string name, Type expected)
    {
        var baseInfo = new XmlTypeInfo<InterpVehicle>("vehicle", static () => new InterpVehicle(), []);
        var car = new XmlTypeInfo<InterpCar>("car", static () => new InterpCar(),
            [new XmlPropertyInfo(name, typeof(string), static _ => "collision", null, XmlMemberKind.Attribute, Xsi)]);
        var poly = baseInfo.WithDerivedTypes([new("car", car)]);
        var options = new XmlSerializerOptions { UseXsiTypeDiscriminator = true, PropertyNameCaseInsensitive = true };
        ShouldlyTestExtensions.ShouldThrowExact(expected,() => XmlSerializer.Serialize<InterpVehicle>(new InterpCar(), options, poly));
    }
}
