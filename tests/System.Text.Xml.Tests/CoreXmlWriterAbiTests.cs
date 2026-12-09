using System.Globalization;
using System.Reflection;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Xml;
using Xunit;
using CoreWriter = System.Text.Xml.Internal.Writer.FifthEditionXmlWriter;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class CoreXmlWriterAbiTests
{
    [Fact]
    public void Writer_signatures_use_exact_owned_contract_identities()
    {
        Type writer = typeof(CoreXmlWriter);
        Assert.True(writer.IsPublic); Assert.True(writer.IsAbstract);
        Assert.Same(typeof(XmlSerializerOptions).Assembly, writer.Assembly);
        Assert.Equal(typeof(object), writer.BaseType);
        Assert.Contains(typeof(IDisposable), writer.GetInterfaces());
        Assert.False(typeof(XmlWriter).IsAssignableFrom(writer));
        foreach (var (property, owned, native) in new[]
        {
            ("Settings", typeof(CoreXmlWriterSettings), typeof(XmlWriterSettings)),
            ("WriteState", typeof(CoreXmlWriteState), typeof(WriteState)),
            ("XmlSpace", typeof(CoreXmlSpace), typeof(XmlSpace))
        })
        {
            var member = writer.GetProperty(property)!;
            Assert.Equal(owned, member.PropertyType);
            Assert.True(member.GetMethod!.IsPublic); Assert.Null(member.SetMethod);
            Assert.Same(writer.Assembly, owned.Assembly); Assert.NotEqual(native, owned);
        }
        Assert.Equal(typeof(string), writer.GetProperty(nameof(CoreXmlWriter.XmlLang))!.PropertyType);
        var write = typeof(XmlConverter<int>).GetMethod("Write", [writer, typeof(int), typeof(XmlSerializerOptions)]);
        Assert.NotNull(write); Assert.True(write.IsPublic); Assert.True(write.IsAbstract); Assert.False(write.IsStatic);
        Assert.Equal(typeof(void), write.ReturnType);
        Assert.Equal(new[] { writer, typeof(int), typeof(XmlSerializerOptions) }, write.GetParameters().Select(p => p.ParameterType).ToArray());
        foreach (Type input in new[] { typeof(Stream), typeof(TextWriter), typeof(System.Buffers.IBufferWriter<byte>) })
        {
            var factory = typeof(XmlSerializerOptions).GetMethod("CreateCandidateWriter",
                BindingFlags.Instance | BindingFlags.NonPublic, null, [input], null);
            Assert.NotNull(factory); Assert.True(factory.IsAssembly); Assert.False(factory.IsPublic); Assert.False(factory.IsStatic);
            Assert.Equal(writer, factory.ReturnType);
            Assert.Equal(new[] { input }, factory.GetParameters().Select(p => p.ParameterType).ToArray());
            Assert.Null(typeof(XmlSerializerOptions).GetMethod("CreateCandidateWriter", [input]));
        }
        foreach (string name in new[] { "WriteAttributes", "WriteNode" })
        {
            var method = writer.GetMethod(name, [typeof(CoreXmlReader), typeof(bool)]);
            Assert.NotNull(method); Assert.True(method.IsPublic); Assert.True(method.IsVirtual); Assert.False(method.IsStatic);
            Assert.Equal(writer, method.DeclaringType); Assert.Equal(typeof(void), method.ReturnType);
            Assert.Equal(new[] { typeof(CoreXmlReader), typeof(bool) }, method.GetParameters().Select(p => p.ParameterType).ToArray());
        }
        Type[] valueTypes = [typeof(object), typeof(string), typeof(bool), typeof(DateTime), typeof(DateTimeOffset),
            typeof(double), typeof(float), typeof(decimal), typeof(int), typeof(long)];
        var values = writer.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => string.Equals(m.Name, "WriteValue", StringComparison.Ordinal)).ToArray();
        Assert.Equal(10, values.Length);
        foreach (Type valueType in valueTypes)
        {
            var method = Assert.Single(values, m => m.GetParameters().Select(p => p.ParameterType).SequenceEqual(new[] { valueType }));
            Assert.True(method.IsVirtual); Assert.False(method.IsAbstract);
            Assert.Equal(typeof(void), method.ReturnType);
        }
        Assert.Equal(writer, typeof(CoreWriter).BaseType);
        Assert.Same(writer.Assembly, typeof(CoreWriter).Assembly);
        // The original direct-constructor profile now uses this same Core type.
        Assert.Null(writer.Assembly.GetType("System.Text.Xml.Experimental.Writer.FifthEditionXmlWriter"));
        Assert.DoesNotContain(typeof(CoreXmlWriterAbiTests).Assembly.GetReferencedAssemblies(),
            reference => string.Equals(reference.Name, "System.Text.Xml.Writer.Experimental", StringComparison.Ordinal));
        Assert.DoesNotContain(typeof(XmlConformance.DtdValidationOracle).Assembly.GetReferencedAssemblies(),
            reference => string.Equals(reference.Name, "System.Text.Xml.Writer.Experimental", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Converter_dispatch_distinguishes_direct_candidate_from_registered_native_adapter(bool registered)
    {
        var options = new XmlSerializerOptions { MaxDepth = 17 };
        Type expectedWriter = typeof(CoreWriter);
        var converter = new IntConverter(options, expectedWriter);
        options.Converters.Add(converter);
        string xml;
        if (registered)
        {
            // Historical method identity retained: registrations now select the actual owned writer.
            xml = Serializer.Serialize(42, options);
            Assert.Equal("<Int32>42</Int32>", xml);
        }
        else
        {
            using var text = new StringWriter(CultureInfo.InvariantCulture);
            using (var writer = options.CreateCandidateWriter(text))
            {
                Assert.IsType<CoreWriter>(writer);
                writer.WriteStartElement("r");
                converter.WriteCore(writer, 42, options);
                writer.WriteEndElement();
            }
            xml = text.ToString();
            Assert.Equal("<r>42</r>", xml);
        }
        Assert.Equal(1, converter.Calls); Assert.True(converter.Completed);
        Assert.Same(converter, Assert.Single(options.Converters));
        Assert.True(options.IsReadOnly);
        using var input = new StringReader(xml);
        using var control = XmlReader.Create(input);
        Assert.Equal(XmlNodeType.Element, control.MoveToContent());
        Assert.Equal(registered ? "Int32" : "r", control.LocalName);
        Assert.Equal(42, control.ReadElementContentAsInt());
        Assert.True(control.EOF);
    }

    [Theory]
    [InlineData(Xml10Edition.Fourth)]
    [InlineData(Xml10Edition.Fifth)]
    public void Converter_sibling_namespace_scopes_restore_without_retaining_bindings(Xml10Edition edition)
    {
        var options = new XmlSerializerOptions { XmlEdition = edition };
        var converter = new SiblingScopeConverter();
        options.Converters.Add(converter);
        const string expected = "<Int32><a xmlns=\"urn:a\"><p:nested xmlns:p=\"urn:p\" /></a><b xmlns=\"urn:b\"><q:nested xmlns:q=\"urn:q\" /><inherited /></b>" +
            "<wide xmlns:p0=\"urn:0\" xmlns:p1=\"urn:1\" xmlns:p2=\"urn:2\" xmlns:p3=\"urn:3\" xmlns:p4=\"urn:4\" xmlns:p5=\"urn:5\" xmlns:p6=\"urn:6\" xmlns:p7=\"urn:7\" xmlns:p8=\"urn:8\" /><plain /></Int32>";
        Assert.Equal(expected, Serializer.Serialize(42, options));
        Assert.Equal(1, converter.Calls);
        using var stream = new MemoryStream();
        Serializer.Serialize(stream, 42, options);
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(expected), stream.ToArray());
        Assert.True(stream.CanWrite);
        Assert.Equal(2, converter.Calls);
        byte[] owned = Serializer.SerializeToUtf8Bytes(42, options);
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(expected), owned);
        Assert.Equal(3, converter.Calls);
        owned[0] = 0;
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(expected), Serializer.SerializeToUtf8Bytes(42, options));
        Assert.Equal(4, converter.Calls);
    }

    private sealed class SiblingScopeConverter : XmlConverter<int>
    {
        internal int Calls;
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(CoreXmlWriter writer, int value, XmlSerializerOptions options)
        {
            Calls++;
            writer.WriteStartElement("", "a", "urn:a");
            Assert.Equal("", writer.LookupPrefix("urn:a"));
            writer.WriteStartElement("p", "nested", "urn:p");
            Assert.Equal("p", writer.LookupPrefix("urn:p"));
            writer.WriteEndElement();
            Assert.Null(writer.LookupPrefix("urn:p"));
            Assert.Equal("", writer.LookupPrefix("urn:a"));
            writer.WriteEndElement();
            Assert.Null(writer.LookupPrefix("urn:a"));
            writer.WriteStartElement("", "b", "urn:b");
            Assert.Equal("", writer.LookupPrefix("urn:b"));
            Assert.Null(writer.LookupPrefix("urn:a"));
            Assert.Null(writer.LookupPrefix("urn:p"));
            // Two previously retired scopes are now active concurrently, with different bindings.
            writer.WriteStartElement("q", "nested", "urn:q");
            Assert.Equal("q", writer.LookupPrefix("urn:q"));
            Assert.Equal("", writer.LookupPrefix("urn:b"));
            Assert.Null(writer.LookupPrefix("urn:a"));
            Assert.Null(writer.LookupPrefix("urn:p"));
            writer.WriteEndElement();
            Assert.Null(writer.LookupPrefix("urn:q"));
            Assert.Equal("", writer.LookupPrefix("urn:b"));
            // Resolve the default namespace from the remaining parent, not the retired child.
            writer.WriteStartElement("", "inherited", null);
            writer.WriteEndElement();
            writer.WriteFullEndElement();
            Assert.Null(writer.LookupPrefix("urn:b"));
            writer.WriteStartElement("", "wide", "");
            for (int i = 0; i < 9; i++) writer.WriteAttributeString("xmlns", "p" + i, null, "urn:" + i);
            Assert.Equal("p8", writer.LookupPrefix("urn:8"));
            writer.WriteEndElement();
            Assert.Null(writer.LookupPrefix("urn:8"));
            writer.Flush();
            writer.WriteStartElement("", "plain", "");
            Assert.Null(writer.LookupPrefix("urn:0"));
            writer.WriteEndElement();
        }
    }

    private sealed class IntConverter(XmlSerializerOptions expected, Type expectedWriter) : XmlConverter<int>
    {
        public int Calls { get; private set; }
        public bool Completed { get; private set; }

        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();

        public override void Write(CoreXmlWriter writer, int value, XmlSerializerOptions options)
        {
            Calls++;
            Assert.Same(expected, options); Assert.True(options.IsReadOnly);
            Assert.Equal(expectedWriter, writer.GetType());
            Assert.Same(typeof(CoreXmlWriter).Assembly, writer.GetType().Assembly);
            Assert.False((object)writer is XmlWriter);
            Assert.Equal(CoreXmlWriteState.Element, writer.WriteState);
            Assert.Equal(17, options.MaxDepth);
            Assert.Equal(42, value);
            writer.WriteValue(value);
            Completed = true;
        }
    }
}
