using System.IO.Pipelines;
using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Schema;
using CoreXml.Serialization.Metadata;
using CoreXml.Tests.P7FModels;
using System.Xml.Linq;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class ExtensionDataBoundaryTests
{
    [Test]
    public async Task Dictionary_extra_survives_every_write_route()
    {
        const string xml = "<ReadOnlyDictExtensionModel><Id>9</Id><Extra>kept</Extra></ReadOnlyDictExtensionModel>";
        var model = XmlSerializer.Deserialize<ReadOnlyDictExtensionModel>(xml)!;
        model.Extra!["Extra"].ShouldBe("kept");
        var root = await AssertWriteRoutes(model);
        root.Element("Id")!.Value.ShouldBe("9");
        root.Elements("Extra").ShouldHaveSingleItem().Value.ShouldBe("kept");
    }

    [Test]
    public async Task Dom_extra_retains_attributes_and_repeated_elements()
    {
        const string xml = """
            <XElementDomExtensionModel id="9" custom="yes"><Name>Alice</Name><Other>1</Other><Other>2</Other></XElementDomExtensionModel>
            """;
        var root = await AssertWriteRoutes(XmlSerializer.Deserialize<XElementDomExtensionModel>(xml)!);
        root.Attribute("id")!.Value.ShouldBe("9");
        root.Element("Name")!.Value.ShouldBe("Alice");
        root.Attribute("custom")!.Value.ShouldBe("yes");
        root.Elements("Other").Select(e => e.Value).ToArray().ShouldBe(["1", "2"]);
    }
    [TestCase(typeof(ReadOnlyDictExtensionModel))]
    [TestCase(typeof(XElementDomExtensionModel))]
    [TestCase(typeof(XElementListExtensionModel))]
    [TestCase(typeof(XNameDictExtensionModel))]
    public void Finite_projection_declines_open_contracts_even_with_only_scalar_declared_properties(Type type)
    {
        var reflected = XmlSerializerOptions.Default.GetTypeInfo(type);
        var generated = P7FContractsContext.Default.GetTypeInfo(type)!;
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSchemaProjection.Export(reflected, new()));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSchemaProjection.Export(generated, new()));
    }

    [Test]
    public async Task Only_open_contracts_leave_the_flat_route()
    {
        var prepare = typeof(XmlSerializer).GetMethod("PrepareAsyncWrite", BindingFlags.NonPublic | BindingFlags.Static)!;
        object? Plan(Type type) => prepare.Invoke(null, [type, XmlSerializerOptions.Default, null]);
        Plan(typeof(ReadOnlyDictExtensionModel)).ShouldBeNull();
        Plan(typeof(XElementDomExtensionModel)).ShouldBeNull();
        var info = Plan(typeof(Plain)).ShouldBeAssignableTo<XmlTypeInfo>()!;
        XmlSchemaProjection.Export(info, new()).ShouldContain("name=\"Id\"",Shouldly.Case.Sensitive);
        using var stream = new MemoryStream();
        await XmlSerializer.SerializeAsync(stream, new Plain { Id = 9 });
        Encoding.UTF8.GetString(stream.ToArray()).ShouldBe("<Plain><Id>9</Id></Plain>");
    }

    private static async Task<XElement> AssertWriteRoutes<T>(T model) where T : class
    {
        var options = new XmlSerializerOptions();
        var context = new P7FContractsContext(new XmlSerializerOptions());
        var info = context.GetTypeInfo(typeof(T)).ShouldBeOfType<XmlTypeInfo<T>>();
        var expected = XmlSerializer.SerializeToUtf8Bytes(model, options);
        XmlSerializer.SerializeToUtf8Bytes(model, context).ShouldBe(expected);

        using var stream = new MemoryStream();
        await XmlSerializer.SerializeAsync(stream, model, options);
        stream.ToArray().ShouldBe(expected);
        using var supplied = new MemoryStream();
        await XmlSerializer.SerializeAsync(supplied, model, context.Options, info);
        supplied.ToArray().ShouldBe(expected);
        using var generated = new MemoryStream();
        await XmlSerializer.SerializeAsync(generated, model, context);
        generated.ToArray().ShouldBe(expected);

        foreach (bool useContext in new[] { false, true })
        {
            using var buffer = new MemoryStream();
            var writer = PipeWriter.Create(buffer, new StreamPipeWriterOptions(leaveOpen: true));
            try
            {
                if (useContext) await XmlSerializer.SerializeAsync(writer, model, context);
                else await XmlSerializer.SerializeAsync(writer, model, options);
            }
            finally { await writer.CompleteAsync(); }
            buffer.ToArray().ShouldBe(expected);
        }
        return XElement.Parse(Encoding.UTF8.GetString(expected));
    }

    public sealed class Plain
    {
        public int Id { get; set; }
    }
}
