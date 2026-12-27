using System.Globalization;
using System.Reflection;
using CoreXml;
using CoreXml.Serialization;
using System.Xml;
using CoreWriter = CoreXml.Internal.Writer.CoreUtf8XmlWriter;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class CoreXmlWriterAbiTests
{
    [Test]
    public void Writer_signatures_use_exact_owned_contract_identities()
    {
        Type writer = typeof(CoreXmlWriter);
        writer.IsPublic.ShouldBeTrue(); writer.IsAbstract.ShouldBeTrue();
        writer.Assembly.ShouldBeSameAs(typeof(XmlSerializerOptions).Assembly);
        writer.BaseType.ShouldBe(typeof(object));
        writer.GetInterfaces().ShouldContain(typeof(IDisposable));
        typeof(XmlWriter).IsAssignableFrom(writer).ShouldBeFalse();
        foreach (var (property, owned, native) in new[]
        {
            ("Settings", typeof(CoreXmlWriterSettings), typeof(XmlWriterSettings)),
            ("WriteState", typeof(CoreXmlWriteState), typeof(WriteState)),
            ("XmlSpace", typeof(CoreXmlSpace), typeof(XmlSpace))
        })
        {
            var member = writer.GetProperty(property)!;
            member.PropertyType.ShouldBe(owned);
            member.GetMethod!.IsPublic.ShouldBeTrue(); member.SetMethod.ShouldBeNull();
            owned.Assembly.ShouldBeSameAs(writer.Assembly); owned.ShouldNotBe(native);
        }
        writer.GetProperty(nameof(CoreXmlWriter.XmlLang))!.PropertyType.ShouldBe(typeof(string));
        var write = typeof(XmlConverter<int>).GetMethod("Write", [writer, typeof(int), typeof(XmlSerializerOptions)]);
        write.ShouldNotBeNull(); write.IsPublic.ShouldBeTrue(); write.IsAbstract.ShouldBeTrue(); write.IsStatic.ShouldBeFalse();
        write.ReturnType.ShouldBe(typeof(void));
        write.GetParameters().Select(p => p.ParameterType).ToArray().ShouldBe(new[] { writer, typeof(int), typeof(XmlSerializerOptions) });
        foreach (Type input in new[] { typeof(Stream), typeof(TextWriter), typeof(System.Buffers.IBufferWriter<byte>) })
        {
            var factory = typeof(XmlSerializerOptions).GetMethod("CreateCandidateWriter",
                BindingFlags.Instance | BindingFlags.NonPublic, null, [input], null);
            factory.ShouldNotBeNull(); factory.IsAssembly.ShouldBeTrue(); factory.IsPublic.ShouldBeFalse(); factory.IsStatic.ShouldBeFalse();
            factory.ReturnType.ShouldBe(writer);
            factory.GetParameters().Select(p => p.ParameterType).ToArray().ShouldBe(new[] { input });
            typeof(XmlSerializerOptions).GetMethod("CreateCandidateWriter", [input]).ShouldBeNull();
        }
        foreach (string name in new[] { "WriteAttributes", "WriteNode" })
        {
            var method = writer.GetMethod(name, [typeof(CoreXmlReader), typeof(bool)]);
            method.ShouldNotBeNull(); method.IsPublic.ShouldBeTrue(); method.IsVirtual.ShouldBeTrue(); method.IsStatic.ShouldBeFalse();
            method.DeclaringType.ShouldBe(writer); method.ReturnType.ShouldBe(typeof(void));
            method.GetParameters().Select(p => p.ParameterType).ToArray().ShouldBe(new[] { typeof(CoreXmlReader), typeof(bool) });
        }
        Type[] valueTypes = [typeof(object), typeof(string), typeof(bool), typeof(DateTime), typeof(DateTimeOffset),
            typeof(double), typeof(float), typeof(decimal), typeof(int), typeof(long)];
        var values = writer.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => string.Equals(m.Name, "WriteValue", StringComparison.Ordinal)).ToArray();
        values.Length.ShouldBe(10);
        foreach (Type valueType in valueTypes)
        {
            var method = values.Where(m => m.GetParameters().Select(p => p.ParameterType).SequenceEqual(new[] { valueType })).ShouldHaveSingleItem();
            method.IsVirtual.ShouldBeTrue(); method.IsAbstract.ShouldBeFalse();
            method.ReturnType.ShouldBe(typeof(void));
        }
        typeof(CoreWriter).BaseType.ShouldBe(writer);
        typeof(CoreWriter).Assembly.ShouldBeSameAs(writer.Assembly);
        // The original direct-constructor profile now uses this same Core type.
        writer.Assembly.GetType("CoreXml.Experimental.Writer.FifthEditionXmlWriter").ShouldBeNull();
        typeof(CoreXmlWriterAbiTests).Assembly.GetReferencedAssemblies().Any(reference => string.Equals(reference.Name, "CoreXml.Writer.Experimental", StringComparison.Ordinal)).ShouldBeFalse();
        typeof(XmlConformance.DtdValidationOracle).Assembly.GetReferencedAssemblies().Any(reference => string.Equals(reference.Name, "CoreXml.Writer.Experimental", StringComparison.Ordinal)).ShouldBeFalse();
    }
    [TestCase(false)]
    [TestCase(true)]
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
            xml.ShouldBe("<Int32>42</Int32>");
        }
        else
        {
            using var text = new StringWriter(CultureInfo.InvariantCulture);
            using (var writer = options.CreateCandidateWriter(text))
            {
                writer.ShouldBeOfType<CoreWriter>();
                writer.WriteStartElement("r");
                converter.WriteCore(writer, 42, options);
                writer.WriteEndElement();
            }
            xml = text.ToString();
            xml.ShouldBe("<r>42</r>");
        }
        converter.Calls.ShouldBe(1); converter.Completed.ShouldBeTrue();
        options.Converters.ShouldHaveSingleItem().ShouldBeSameAs(converter);
        options.IsReadOnly.ShouldBeTrue();
        using var input = new StringReader(xml);
        using var control = XmlReader.Create(input);
        control.MoveToContent().ShouldBe(XmlNodeType.Element);
        control.LocalName.ShouldBe(registered ? "Int32" : "r");
        control.ReadElementContentAsInt().ShouldBe(42);
        control.EOF.ShouldBeTrue();
    }
    [TestCase(Xml10Edition.Fourth)]
    [TestCase(Xml10Edition.Fifth)]
    public void Converter_sibling_namespace_scopes_restore_without_retaining_bindings(Xml10Edition edition)
    {
        var options = new XmlSerializerOptions { XmlEdition = edition };
        var converter = new SiblingScopeConverter();
        options.Converters.Add(converter);
        const string expected = "<Int32><a xmlns=\"urn:a\"><p:nested xmlns:p=\"urn:p\" /></a><b xmlns=\"urn:b\"><q:nested xmlns:q=\"urn:q\" /><inherited /></b>" +
            "<wide xmlns:p0=\"urn:0\" xmlns:p1=\"urn:1\" xmlns:p2=\"urn:2\" xmlns:p3=\"urn:3\" xmlns:p4=\"urn:4\" xmlns:p5=\"urn:5\" xmlns:p6=\"urn:6\" xmlns:p7=\"urn:7\" xmlns:p8=\"urn:8\" /><plain /></Int32>";
        Serializer.Serialize(42, options).ShouldBe(expected);
        converter.Calls.ShouldBe(1);
        using var stream = new MemoryStream();
        Serializer.Serialize(stream, 42, options);
        stream.ToArray().ShouldBe(System.Text.Encoding.UTF8.GetBytes(expected));
        stream.CanWrite.ShouldBeTrue();
        converter.Calls.ShouldBe(2);
        byte[] owned = Serializer.SerializeToUtf8Bytes(42, options);
        owned.ShouldBe(System.Text.Encoding.UTF8.GetBytes(expected));
        converter.Calls.ShouldBe(3);
        owned[0] = 0;
        Serializer.SerializeToUtf8Bytes(42, options).ShouldBe(System.Text.Encoding.UTF8.GetBytes(expected));
        converter.Calls.ShouldBe(4);
    }

    private sealed class SiblingScopeConverter : XmlConverter<int>
    {
        internal int Calls;
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(CoreXmlWriter writer, int value, XmlSerializerOptions options)
        {
            Calls++;
            writer.WriteStartElement("", "a", "urn:a");
            writer.LookupPrefix("urn:a").ShouldBe("");
            writer.WriteStartElement("p", "nested", "urn:p");
            writer.LookupPrefix("urn:p").ShouldBe("p");
            writer.WriteEndElement();
            writer.LookupPrefix("urn:p").ShouldBeNull();
            writer.LookupPrefix("urn:a").ShouldBe("");
            writer.WriteEndElement();
            writer.LookupPrefix("urn:a").ShouldBeNull();
            writer.WriteStartElement("", "b", "urn:b");
            writer.LookupPrefix("urn:b").ShouldBe("");
            writer.LookupPrefix("urn:a").ShouldBeNull();
            writer.LookupPrefix("urn:p").ShouldBeNull();
            // Two previously retired scopes are now active concurrently, with different bindings.
            writer.WriteStartElement("q", "nested", "urn:q");
            writer.LookupPrefix("urn:q").ShouldBe("q");
            writer.LookupPrefix("urn:b").ShouldBe("");
            writer.LookupPrefix("urn:a").ShouldBeNull();
            writer.LookupPrefix("urn:p").ShouldBeNull();
            writer.WriteEndElement();
            writer.LookupPrefix("urn:q").ShouldBeNull();
            writer.LookupPrefix("urn:b").ShouldBe("");
            // Resolve the default namespace from the remaining parent, not the retired child.
            writer.WriteStartElement("", "inherited", null);
            writer.WriteEndElement();
            writer.WriteFullEndElement();
            writer.LookupPrefix("urn:b").ShouldBeNull();
            writer.WriteStartElement("", "wide", "");
            for (int i = 0; i < 9; i++) writer.WriteAttributeString("xmlns", "p" + i, null, "urn:" + i);
            writer.LookupPrefix("urn:8").ShouldBe("p8");
            writer.WriteEndElement();
            writer.LookupPrefix("urn:8").ShouldBeNull();
            writer.Flush();
            writer.WriteStartElement("", "plain", "");
            writer.LookupPrefix("urn:0").ShouldBeNull();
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
            options.ShouldBeSameAs(expected); options.IsReadOnly.ShouldBeTrue();
            writer.GetType().ShouldBe(expectedWriter);
            writer.GetType().Assembly.ShouldBeSameAs(typeof(CoreXmlWriter).Assembly);
            ((object)writer is XmlWriter).ShouldBeFalse();
            writer.WriteState.ShouldBe(CoreXmlWriteState.Element);
            options.MaxDepth.ShouldBe(17);
            value.ShouldBe(42);
            writer.WriteValue(value);
            Completed = true;
        }
    }
}
