using System.Text;
using CoreXml;
using CoreXml.Serialization;
using System.Xml;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CoreXmlReaderAbiTests
{
    [Test]
    public void Public_reader_signatures_use_exact_owned_contract_identities()
    {
        Type reader = typeof(CoreXmlReader);
        reader.Assembly.ShouldBeSameAs(typeof(XmlSerializerOptions).Assembly);
        reader.BaseType.ShouldBe(typeof(object));
        typeof(XmlReader).IsAssignableFrom(reader).ShouldBeFalse();
        reader.GetInterfaces().ShouldContain(typeof(ICoreXmlNamespaceResolver));
        foreach (string factory in new[] { "CreateReader", "CreateEventReader" })
        foreach (Type input in new[] { typeof(Stream), typeof(TextReader) })
        {
            var method = typeof(XmlSerializerOptions).GetMethod(factory, [input]);
            method.ShouldNotBeNull(); method.IsPublic.ShouldBeTrue(); method.IsStatic.ShouldBeFalse();
            method.ReturnType.ShouldBe(reader);
            method.GetParameters().Select(p => p.ParameterType).ToArray().ShouldBe(new[] { input });
        }
        var read = typeof(XmlConverter<int>).GetMethod("Read", [reader, typeof(XmlSerializerOptions)]);
        read.ShouldNotBeNull(); read.IsPublic.ShouldBeTrue(); read.IsAbstract.ShouldBeTrue();
        read.ReturnType.ShouldBe(typeof(int));
        read.GetParameters().Select(p => p.ParameterType).ToArray().ShouldBe(new[] { reader, typeof(XmlSerializerOptions) });
        reader.GetMethod(nameof(CoreXmlReader.ReadSubtree), Type.EmptyTypes)!.ReturnType.ShouldBe(reader);
        foreach (string name in new[] { "ReadContentAs", "ReadElementContentAs" })
        {
            var method = reader.GetMethod(name, [typeof(Type), typeof(ICoreXmlNamespaceResolver)]);
            method.ShouldNotBeNull(); method.ReturnType.ShouldBe(typeof(object));
            method.GetParameters()[1].ParameterType.ShouldBe(typeof(ICoreXmlNamespaceResolver));
        }
        foreach (string name in new[] { "ReadContentAsAsync", "ReadElementContentAsAsync" })
        {
            var method = reader.GetMethod(name, [typeof(Type), typeof(ICoreXmlNamespaceResolver)]);
            method.ShouldNotBeNull(); method.ReturnType.ShouldBe(typeof(Task<object>));
            method.GetParameters()[1].ParameterType.ShouldBe(typeof(ICoreXmlNamespaceResolver));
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
            reader.GetProperty(property)!.PropertyType.ShouldBe(owned);
            owned.Assembly.ShouldBeSameAs(reader.Assembly); owned.ShouldNotBe(native);
        }
        typeof(ICoreXmlNamespaceResolver).Assembly.ShouldBeSameAs(reader.Assembly);
        (typeof(ICoreXmlNamespaceResolver)).ShouldNotBe(typeof(IXmlNamespaceResolver));
        typeof(CoreXmlNamespaceScope).Assembly.ShouldBeSameAs(reader.Assembly);
        (typeof(CoreXmlNamespaceScope)).ShouldNotBe(typeof(XmlNamespaceScope));
        foreach (Type resolver in new[] { reader, typeof(ICoreXmlNamespaceResolver) })
        {
            var scope = resolver.GetMethod("GetNamespacesInScope")!;
            scope.GetParameters().ShouldHaveSingleItem().ParameterType.ShouldBe(typeof(CoreXmlNamespaceScope));
            scope.ReturnType.ShouldBe(typeof(IDictionary<string, string>));
            foreach (string name in new[] { "LookupNamespace", "LookupPrefix" })
            {
                var lookup = resolver.GetMethod(name, [typeof(string)])!;
                lookup.ReturnType.ShouldBe(typeof(string));
                lookup.GetParameters().ShouldHaveSingleItem().ParameterType.ShouldBe(typeof(string));
            }
        }
        typeof(CoreXmlReaderSettings).GetProperties().ShouldAllMatch(p => p.SetMethod.ShouldBeNull());
    }
    [TestCase(false,false)]
    [TestCase(false,true)]
    [TestCase(true,false)]
    [TestCase(true,true)]
    public void Four_default_factories_return_actual_owned_candidates(bool events, bool bytes)
    {
        using var text = new StringReader("<r/>");
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("<r/>"));
        var options = new XmlSerializerOptions();
        using var reader = events
            ? bytes ? options.CreateEventReader(stream) : options.CreateEventReader(text)
            : bytes ? options.CreateReader(stream) : options.CreateReader(text);
        reader.GetType().ShouldBe(typeof(CoreXmlReader).Assembly.GetType("CoreXml.DepthLimitedXmlReader", throwOnError: true));
        ((object)reader is XmlReader or IXmlNamespaceResolver or IXmlLineInfo).ShouldBeFalse();
        reader.ShouldBeAssignableTo<ICoreXmlNamespaceResolver>();
        options.IsReadOnly.ShouldBeTrue();
        reader.ReadState.ShouldBe(CoreXmlReadState.Initial);
        reader.NodeType.ShouldBe(CoreXmlNodeType.None);
        reader.Settings.ShouldNotBeNull(); reader.Settings.EventObservation.ShouldBe(events);
        reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("r");
        reader.HasLineInfo().ShouldBeTrue(); reader.LineNumber.ShouldBe(1); reader.LinePosition.ShouldBe(1);
        reader.Name.ShouldBeSameAs(reader.NameTable.Get("r"));
        reader.Read().ShouldBeFalse(); reader.EOF.ShouldBeTrue();
        reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
        reader.Close(); stream.CanRead.ShouldBeTrue();
    }

    [Test]
    public void Ordinary_converter_receives_actual_owned_subtree_and_same_frozen_operation_options()
    {
        var options = new XmlSerializerOptions { MaxDepth = 17 };
        var converter = new IntConverter(options);
        options.Converters.Add(converter);
        Serializer.Deserialize<int>("<Int32>42</Int32>", options).ShouldBe(42);
        converter.Calls.ShouldBe(1); converter.Completed.ShouldBeTrue();
        options.IsReadOnly.ShouldBeTrue();
    }

    private sealed class IntConverter(XmlSerializerOptions expected) : XmlConverter<int>
    {
        public int Calls { get; private set; }
        public bool Completed { get; private set; }

        public override int Read(CoreXmlReader reader, XmlSerializerOptions options)
        {
            Calls++;
            options.ShouldBeSameAs(expected); options.IsReadOnly.ShouldBeTrue();
            reader.GetType().ShouldBe(typeof(CoreXmlReader).Assembly.GetType("CoreXml.CoreXmlSubtreeReader", throwOnError: true));
            ((object)reader is XmlReader or IXmlNamespaceResolver or IXmlLineInfo).ShouldBeFalse();
            reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
            reader.Name.ShouldBe("Int32"); reader.Depth.ShouldBe(0);
            reader.Settings!.MaxDepth.ShouldBe(17);
            int value = reader.ReadElementContentAsInt();
            value.ShouldBe(42); reader.EOF.ShouldBeTrue();
            reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
            reader.NodeType.ShouldBe(CoreXmlNodeType.None);
            Completed = true;
            return value;
        }

        // Writer ABI and dispatch acceptance are covered separately in CoreXmlWriterAbiTests.
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
}
