using System.IO.Pipelines;
using System.Reflection;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Schema;
using System.Text.Xml.Serialization.Metadata;
using System.Text.Xml.Tests.P7FModels;
using System.Xml.Linq;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class ExtensionDataBoundaryTests
{
    [Fact]
    public async Task Dictionary_extra_survives_every_write_route()
    {
        const string xml = "<ReadOnlyDictExtensionModel><Id>9</Id><Extra>kept</Extra></ReadOnlyDictExtensionModel>";
        var model = XmlSerializer.Deserialize<ReadOnlyDictExtensionModel>(xml)!;
        Assert.Equal("kept", model.Extra!["Extra"]);
        var root = await AssertWriteRoutes(model);
        Assert.Equal("9", root.Element("Id")!.Value);
        Assert.Equal("kept", Assert.Single(root.Elements("Extra")).Value);
    }

    [Fact]
    public async Task Dom_extra_retains_attributes_and_repeated_elements()
    {
        const string xml = """
            <XElementDomExtensionModel id="9" custom="yes"><Name>Alice</Name><Other>1</Other><Other>2</Other></XElementDomExtensionModel>
            """;
        var root = await AssertWriteRoutes(XmlSerializer.Deserialize<XElementDomExtensionModel>(xml)!);
        Assert.Equal("9", root.Attribute("id")!.Value);
        Assert.Equal("Alice", root.Element("Name")!.Value);
        Assert.Equal("yes", root.Attribute("custom")!.Value);
        Assert.Equal(["1", "2"], root.Elements("Other").Select(e => e.Value).ToArray());
    }

    [Theory]
    [InlineData(typeof(ReadOnlyDictExtensionModel))]
    [InlineData(typeof(XElementDomExtensionModel))]
    [InlineData(typeof(XElementListExtensionModel))]
    [InlineData(typeof(XNameDictExtensionModel))]
    public void Finite_projection_declines_open_contracts_even_with_only_scalar_declared_properties(Type type)
    {
        var reflected = XmlSerializerOptions.Default.GetTypeInfo(type);
        var generated = P7FContractsContext.Default.GetTypeInfo(type)!;
        Assert.Throws<NotSupportedException>(() => XmlSchemaProjection.Export(reflected, new()));
        Assert.Throws<NotSupportedException>(() => XmlSchemaProjection.Export(generated, new()));
    }

    [Fact]
    public async Task Only_open_contracts_leave_the_flat_route()
    {
        var prepare = typeof(XmlSerializer).GetMethod("PrepareAsyncWrite", BindingFlags.NonPublic | BindingFlags.Static)!;
        object? Plan(Type type) => prepare.Invoke(null, [type, XmlSerializerOptions.Default, null]);
        Assert.Null(Plan(typeof(ReadOnlyDictExtensionModel)));
        Assert.Null(Plan(typeof(XElementDomExtensionModel)));
        var info = Assert.IsAssignableFrom<XmlTypeInfo>(Plan(typeof(Plain)));
        Assert.Contains("name=\"Id\"", XmlSchemaProjection.Export(info, new()), StringComparison.Ordinal);
        using var stream = new MemoryStream();
        await XmlSerializer.SerializeAsync(stream, new Plain { Id = 9 });
        Assert.Equal("<Plain><Id>9</Id></Plain>", Encoding.UTF8.GetString(stream.ToArray()));
    }

    private static async Task<XElement> AssertWriteRoutes<T>(T model) where T : class
    {
        var options = new XmlSerializerOptions();
        var context = new P7FContractsContext(new XmlSerializerOptions());
        var info = Assert.IsType<XmlTypeInfo<T>>(context.GetTypeInfo(typeof(T)));
        var expected = XmlSerializer.SerializeToUtf8Bytes(model, options);
        Assert.Equal(expected, XmlSerializer.SerializeToUtf8Bytes(model, context));

        using var stream = new MemoryStream();
        await XmlSerializer.SerializeAsync(stream, model, options);
        Assert.Equal(expected, stream.ToArray());
        using var supplied = new MemoryStream();
        await XmlSerializer.SerializeAsync(supplied, model, context.Options, info);
        Assert.Equal(expected, supplied.ToArray());
        using var generated = new MemoryStream();
        await XmlSerializer.SerializeAsync(generated, model, context);
        Assert.Equal(expected, generated.ToArray());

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
            Assert.Equal(expected, buffer.ToArray());
        }
        return XElement.Parse(Encoding.UTF8.GetString(expected));
    }

    public sealed class Plain
    {
        public int Id { get; set; }
    }
}
