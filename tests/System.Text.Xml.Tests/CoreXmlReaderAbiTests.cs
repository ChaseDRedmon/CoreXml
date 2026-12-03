using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Xml;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class CoreXmlReaderAbiTests
{
    [Fact]
    public void Public_reader_signatures_use_exact_owned_contract_identities()
    {
        Type reader = typeof(CoreXmlReader);
        Assert.Same(typeof(XmlSerializerOptions).Assembly, reader.Assembly);
        Assert.Equal(typeof(object), reader.BaseType);
        Assert.False(typeof(XmlReader).IsAssignableFrom(reader));
        Assert.Contains(typeof(ICoreXmlNamespaceResolver), reader.GetInterfaces());
        foreach (string factory in new[] { "CreateReader", "CreateEventReader" })
        foreach (Type input in new[] { typeof(Stream), typeof(TextReader) })
        {
            var method = typeof(XmlSerializerOptions).GetMethod(factory, [input]);
            Assert.NotNull(method); Assert.True(method.IsPublic); Assert.False(method.IsStatic);
            Assert.Equal(reader, method.ReturnType);
            Assert.Equal(new[] { input }, method.GetParameters().Select(p => p.ParameterType).ToArray());
        }
        var read = typeof(XmlConverter<int>).GetMethod("Read", [reader, typeof(XmlSerializerOptions)]);
        Assert.NotNull(read); Assert.True(read.IsPublic); Assert.True(read.IsAbstract);
        Assert.Equal(typeof(int), read.ReturnType);
        Assert.Equal(new[] { reader, typeof(XmlSerializerOptions) }, read.GetParameters().Select(p => p.ParameterType).ToArray());
        Assert.Equal(reader, reader.GetMethod(nameof(CoreXmlReader.ReadSubtree), Type.EmptyTypes)!.ReturnType);
        foreach (string name in new[] { "ReadContentAs", "ReadElementContentAs" })
        {
            var method = reader.GetMethod(name, [typeof(Type), typeof(ICoreXmlNamespaceResolver)]);
            Assert.NotNull(method); Assert.Equal(typeof(object), method.ReturnType);
            Assert.Equal(typeof(ICoreXmlNamespaceResolver), method.GetParameters()[1].ParameterType);
        }
        foreach (string name in new[] { "ReadContentAsAsync", "ReadElementContentAsAsync" })
        {
            var method = reader.GetMethod(name, [typeof(Type), typeof(ICoreXmlNamespaceResolver)]);
            Assert.NotNull(method); Assert.Equal(typeof(Task<object>), method.ReturnType);
            Assert.Equal(typeof(ICoreXmlNamespaceResolver), method.GetParameters()[1].ParameterType);
        }
        foreach (var (property, owned, native) in new[]
        {
            ("NodeType", typeof(CoreXmlNodeType), typeof(XmlNodeType)),
            ("ReadState", typeof(CoreXmlReadState), typeof(ReadState)),
            ("XmlSpace", typeof(CoreXmlSpace), typeof(XmlSpace)),
            ("NameTable", typeof(CoreXmlNameTable), typeof(XmlNameTable)),
            ("Settings", typeof(CoreXmlReaderSettings), typeof(XmlReaderSettings))
        })
        {
            Assert.Equal(owned, reader.GetProperty(property)!.PropertyType);
            Assert.Same(reader.Assembly, owned.Assembly); Assert.NotEqual(native, owned);
        }
        Assert.Same(reader.Assembly, typeof(ICoreXmlNamespaceResolver).Assembly);
        Assert.NotEqual(typeof(IXmlNamespaceResolver), typeof(ICoreXmlNamespaceResolver));
        Assert.Same(reader.Assembly, typeof(CoreXmlNamespaceScope).Assembly);
        Assert.NotEqual(typeof(XmlNamespaceScope), typeof(CoreXmlNamespaceScope));
        foreach (Type resolver in new[] { reader, typeof(ICoreXmlNamespaceResolver) })
        {
            var scope = resolver.GetMethod("GetNamespacesInScope")!;
            Assert.Equal(typeof(CoreXmlNamespaceScope), Assert.Single(scope.GetParameters()).ParameterType);
            Assert.Equal(typeof(IDictionary<string, string>), scope.ReturnType);
            foreach (string name in new[] { "LookupNamespace", "LookupPrefix" })
            {
                var lookup = resolver.GetMethod(name, [typeof(string)])!;
                Assert.Equal(typeof(string), lookup.ReturnType);
                Assert.Equal(typeof(string), Assert.Single(lookup.GetParameters()).ParameterType);
            }
        }
        Assert.All(typeof(CoreXmlReaderSettings).GetProperties(), p => Assert.Null(p.SetMethod));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Four_default_factories_return_actual_owned_candidates(bool events, bool bytes)
    {
        using var text = new StringReader("<r/>");
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("<r/>"));
        var options = new XmlSerializerOptions();
        using var reader = events
            ? bytes ? options.CreateEventReader(stream) : options.CreateEventReader(text)
            : bytes ? options.CreateReader(stream) : options.CreateReader(text);
        Assert.Equal(typeof(CoreXmlReader).Assembly.GetType("System.Text.Xml.DepthLimitedXmlReader", throwOnError: true), reader.GetType());
        Assert.False((object)reader is XmlReader or IXmlNamespaceResolver or IXmlLineInfo);
        Assert.IsAssignableFrom<ICoreXmlNamespaceResolver>(reader);
        Assert.True(options.IsReadOnly);
        Assert.Equal(CoreXmlReadState.Initial, reader.ReadState);
        Assert.Equal(CoreXmlNodeType.None, reader.NodeType);
        Assert.NotNull(reader.Settings); Assert.Equal(events, reader.Settings.EventObservation);
        Assert.True(reader.Read()); Assert.Equal("r", reader.Name);
        Assert.True(reader.HasLineInfo()); Assert.Equal(1, reader.LineNumber); Assert.Equal(1, reader.LinePosition);
        Assert.Same(reader.NameTable.Get("r"), reader.Name);
        Assert.False(reader.Read()); Assert.True(reader.EOF);
        Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
        reader.Close(); Assert.True(stream.CanRead);
    }

    [Fact]
    public void Ordinary_converter_receives_actual_owned_subtree_and_same_frozen_operation_options()
    {
        var options = new XmlSerializerOptions { MaxDepth = 17 };
        var converter = new IntConverter(options);
        options.Converters.Add(converter);
        Assert.Equal(42, Serializer.Deserialize<int>("<Int32>42</Int32>", options));
        Assert.Equal(1, converter.Calls); Assert.True(converter.Completed);
        Assert.True(options.IsReadOnly);
    }

    private sealed class IntConverter(XmlSerializerOptions expected) : XmlConverter<int>
    {
        public int Calls { get; private set; }
        public bool Completed { get; private set; }

        public override int Read(CoreXmlReader reader, XmlSerializerOptions options)
        {
            Calls++;
            Assert.Same(expected, options); Assert.True(options.IsReadOnly);
            Assert.Equal(typeof(CoreXmlReader).Assembly.GetType("System.Text.Xml.CoreXmlSubtreeReader", throwOnError: true), reader.GetType());
            Assert.False((object)reader is XmlReader or IXmlNamespaceResolver or IXmlLineInfo);
            Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
            Assert.Equal("Int32", reader.Name); Assert.Equal(0, reader.Depth);
            Assert.Equal(17, reader.Settings!.MaxDepth);
            int value = reader.ReadElementContentAsInt();
            Assert.Equal(42, value); Assert.True(reader.EOF);
            Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
            Assert.Equal(CoreXmlNodeType.None, reader.NodeType);
            Completed = true;
            return value;
        }

        // Writer ABI and dispatch acceptance are covered separately in CoreXmlWriterAbiTests.
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
}
