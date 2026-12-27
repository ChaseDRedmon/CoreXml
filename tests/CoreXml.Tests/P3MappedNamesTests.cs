using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class P3MappedNamesTests
{
    [Test]
    public void Explicit_reflection_and_generated_names_preserve_literal_wire_and_typed_values()
    {
        var bmp = new XmlTypeInfo<P3BmpMappedName>("\u037F", () => new(), [
            new XmlPropertyInfo("\u037F", typeof(int), o => ((P3BmpMappedName)o).Id, (o, v) => ((P3BmpMappedName)o).Id = (int)v!, XmlMemberKind.Attribute),
            new XmlPropertyInfo("\u037F", typeof(int), o => ((P3BmpMappedName)o).Value, (o, v) => ((P3BmpMappedName)o).Value = (int)v!)]);
        var supplementary = new XmlTypeInfo<P3SupplementaryMappedName>("\U00010000", () => new(), [
            new XmlPropertyInfo("\U00010000", typeof(int), o => ((P3SupplementaryMappedName)o).Id, (o, v) => ((P3SupplementaryMappedName)o).Id = (int)v!, XmlMemberKind.Attribute),
            new XmlPropertyInfo("\U00010000", typeof(int), o => ((P3SupplementaryMappedName)o).Value, (o, v) => ((P3SupplementaryMappedName)o).Value = (int)v!)]);
        Check(new P3BmpMappedName { Id = 4, Value = 7 }, "\u037F", bmp, P3NamesDefault.Default.P3BmpMappedName, P3NamesDefault.Default,
            value => { value.Value.ShouldBe(7); value.Id.ShouldBe(4); });
        Check(new P3BmpMappedName { Id = 4, Value = 7 }, "\u037F", bmp, P3NamesMetadata.Default.P3BmpMappedName, P3NamesMetadata.Default,
            value => { value.Value.ShouldBe(7); value.Id.ShouldBe(4); });
        Check(new P3SupplementaryMappedName { Id = 4, Value = 7 }, "\U00010000", supplementary, P3NamesDefault.Default.P3SupplementaryMappedName, P3NamesDefault.Default,
            value => { value.Value.ShouldBe(7); value.Id.ShouldBe(4); });
        Check(new P3SupplementaryMappedName { Id = 4, Value = 7 }, "\U00010000", supplementary, P3NamesMetadata.Default.P3SupplementaryMappedName, P3NamesMetadata.Default,
            value => { value.Value.ShouldBe(7); value.Id.ShouldBe(4); });
    }

    [Test]
    public void Default_handler_and_Metadata_fallback_emit_the_same_ordinary_mapped_wire()
    {
        var value = new P3HandlerMappedName { Value = 7 };
        var direct = P3NamesDefault.Default.P3HandlerMappedName;
        var metadata = P3NamesMetadata.Default.P3HandlerMappedName;
        direct.SerializeHandler.ShouldNotBeNull();
        metadata.SerializeHandler.ShouldBeNull();
        const string literal = "<\u037F><\U00010000>7</\U00010000></\u037F>";
        foreach (var context in new XmlSerializerContext[] { P3NamesDefault.Default, P3NamesMetadata.Default })
        {
            S.SerializeToUtf8Bytes(value, context).ShouldBe(Encoding.UTF8.GetBytes(literal));
            S.Serialize(value, context).ShouldBe(literal);
            using var sink = new MemoryStream();
            S.Serialize(sink, value, context);
            sink.ToArray().ShouldBe(Encoding.UTF8.GetBytes(literal));
            sink.CanWrite.ShouldBeTrue();
            S.Deserialize<P3HandlerMappedName>(literal, context)!.Value.ShouldBe(7);
            S.Deserialize<P3HandlerMappedName>(Encoding.UTF8.GetBytes(literal), context)!.Value.ShouldBe(7);
            S.Deserialize<P3HandlerMappedName>(literal.ToCharArray().AsSpan(), context)!.Value.ShouldBe(7);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(literal), writable: false);
            S.Deserialize<P3HandlerMappedName>(input, context)!.Value.ShouldBe(7);
            input.CanRead.ShouldBeTrue();
            context.Options.XmlEdition.ShouldBe(Xml10Edition.Fifth);
        }
    }

    private static void Check<T>(T value, string name, XmlTypeInfo<T> explicitInfo, XmlTypeInfo<T> generated, XmlSerializerContext context, Action<T> assertValue)
    {
        string literal = $"<{name} {name}=\"4\"><{name}>7</{name}></{name}>";
        var reflected = new XmlSerializerOptions().GetTypeInfo(typeof(T));
        foreach (var info in new XmlTypeInfo[] { explicitInfo, reflected, generated })
        {
            info.RootName.Name.ShouldBe(name);
            info.Properties.ShouldAllMatch(p => p.Name.ShouldBe(name));
            var options = new XmlSerializerOptions();
            S.Serialize(value, options, info).ShouldBe(literal);
            S.SerializeToUtf8Bytes(value, options, info).ShouldBe(Encoding.UTF8.GetBytes(literal));
            using var sink = new MemoryStream();
            S.Serialize(sink, value, options, info);
            sink.ToArray().ShouldBe(Encoding.UTF8.GetBytes(literal));
            sink.CanWrite.ShouldBeTrue();
            assertValue((T)S.Deserialize(literal, options, info)!);
            // Inputs come from the independent literal, never from the candidate's output.
            assertValue((T)S.Deserialize(Encoding.UTF8.GetBytes(literal), options, info)!);
            assertValue((T)S.Deserialize(literal.ToCharArray().AsSpan(), options, info)!);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(literal), writable: false);
            assertValue((T)S.Deserialize(input, options, info)!);
            input.CanRead.ShouldBeTrue();
            options.XmlEdition.ShouldBe(Xml10Edition.Fifth);
            // Registration now uses owned Fifth output; independent native controls remain below.
            var registered = P3PublicWriterProfileTests.NativeOptions();
            S.Serialize(value, registered, info).ShouldBe(literal);
            S.SerializeToUtf8Bytes(value, registered, info).ShouldBe(Encoding.UTF8.GetBytes(literal));
            using var registeredSink = new MemoryStream();
            S.Serialize(registeredSink, value, registered, info);
            registeredSink.ToArray().ShouldBe(Encoding.UTF8.GetBytes(literal));
            registeredSink.CanWrite.ShouldBeTrue();
            registered.IsReadOnly.ShouldBeTrue();
            registered.XmlEdition.ShouldBe(Xml10Edition.Fifth);
        }
        S.Serialize(value, context).ShouldBe(literal);
        S.SerializeToUtf8Bytes(value, context).ShouldBe(Encoding.UTF8.GetBytes(literal));
        assertValue(S.Deserialize<T>(literal, context)!);
        assertValue(S.Deserialize<T>(Encoding.UTF8.GetBytes(literal), context)!);
        assertValue(S.Deserialize<T>(literal.ToCharArray().AsSpan(), context)!);
        using var contextInput = new MemoryStream(Encoding.UTF8.GetBytes(literal), writable: false);
        assertValue(S.Deserialize<T>(contextInput, context)!);
        contextInput.CanRead.ShouldBeTrue();
        context.Options.XmlEdition.ShouldBe(Xml10Edition.Fifth);
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => XmlConvert.VerifyNCName(name));
        using (var native = XmlWriter.Create(new StringBuilder(), new XmlWriterSettings { OmitXmlDeclaration = true }))
            Should.Throw<ArgumentException>(() => native.WriteStartElement(name));
        using (var native = XmlWriter.Create(new StringBuilder(), new XmlWriterSettings { OmitXmlDeclaration = true }))
        {
            native.WriteStartElement("root");
            Should.Throw<ArgumentException>(() => native.WriteStartAttribute(name));
        }
    }
}

[XmlRoot("\u037F")]
public sealed class P3BmpMappedName
{
    [XmlAttribute("\u037F")] public int Id { get; set; }
    [XmlElement("\u037F")] public int Value { get; set; }
}

[XmlRoot("\U00010000")]
public sealed class P3SupplementaryMappedName
{
    [XmlAttribute("\U00010000")] public int Id { get; set; }
    [XmlElement("\U00010000")] public int Value { get; set; }
}

[XmlRoot("\u037F")]
public sealed class P3HandlerMappedName
{
    [XmlElement("\U00010000")] public int Value { get; set; }
}

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Default)]
[XmlSerializable(typeof(P3HandlerMappedName))]
[XmlSerializable(typeof(P3BmpMappedName))]
[XmlSerializable(typeof(P3SupplementaryMappedName))]
public partial class P3NamesDefault : XmlSerializerContext;

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(P3HandlerMappedName))]
[XmlSerializable(typeof(P3BmpMappedName))]
[XmlSerializable(typeof(P3SupplementaryMappedName))]
public partial class P3NamesMetadata : XmlSerializerContext;
