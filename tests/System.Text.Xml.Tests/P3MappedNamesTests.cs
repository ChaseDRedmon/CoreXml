using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class P3MappedNamesTests
{
    [Fact]
    public void Explicit_reflection_and_generated_names_preserve_literal_wire_and_typed_values()
    {
        var bmp = new XmlTypeInfo<P3BmpMappedName>("\u037F", () => new(), [
            new XmlPropertyInfo("\u037F", typeof(int), o => ((P3BmpMappedName)o).Id, (o, v) => ((P3BmpMappedName)o).Id = (int)v!, XmlMemberKind.Attribute),
            new XmlPropertyInfo("\u037F", typeof(int), o => ((P3BmpMappedName)o).Value, (o, v) => ((P3BmpMappedName)o).Value = (int)v!)]);
        var supplementary = new XmlTypeInfo<P3SupplementaryMappedName>("\U00010000", () => new(), [
            new XmlPropertyInfo("\U00010000", typeof(int), o => ((P3SupplementaryMappedName)o).Id, (o, v) => ((P3SupplementaryMappedName)o).Id = (int)v!, XmlMemberKind.Attribute),
            new XmlPropertyInfo("\U00010000", typeof(int), o => ((P3SupplementaryMappedName)o).Value, (o, v) => ((P3SupplementaryMappedName)o).Value = (int)v!)]);
        Check(new P3BmpMappedName { Id = 4, Value = 7 }, "\u037F", bmp, P3NamesDefault.Default.P3BmpMappedName, P3NamesDefault.Default,
            value => { Assert.Equal(7, value.Value); Assert.Equal(4, value.Id); });
        Check(new P3BmpMappedName { Id = 4, Value = 7 }, "\u037F", bmp, P3NamesMetadata.Default.P3BmpMappedName, P3NamesMetadata.Default,
            value => { Assert.Equal(7, value.Value); Assert.Equal(4, value.Id); });
        Check(new P3SupplementaryMappedName { Id = 4, Value = 7 }, "\U00010000", supplementary, P3NamesDefault.Default.P3SupplementaryMappedName, P3NamesDefault.Default,
            value => { Assert.Equal(7, value.Value); Assert.Equal(4, value.Id); });
        Check(new P3SupplementaryMappedName { Id = 4, Value = 7 }, "\U00010000", supplementary, P3NamesMetadata.Default.P3SupplementaryMappedName, P3NamesMetadata.Default,
            value => { Assert.Equal(7, value.Value); Assert.Equal(4, value.Id); });
    }

    [Fact]
    public void Default_handler_and_Metadata_fallback_emit_the_same_ordinary_mapped_wire()
    {
        var value = new P3HandlerMappedName { Value = 7 };
        var direct = P3NamesDefault.Default.P3HandlerMappedName;
        var metadata = P3NamesMetadata.Default.P3HandlerMappedName;
        Assert.NotNull(direct.SerializeHandler);
        Assert.Null(metadata.SerializeHandler);
        const string literal = "<\u037F><\U00010000>7</\U00010000></\u037F>";
        foreach (var context in new XmlSerializerContext[] { P3NamesDefault.Default, P3NamesMetadata.Default })
        {
            Assert.Equal(Encoding.UTF8.GetBytes(literal), S.SerializeToUtf8Bytes(value, context));
            Assert.Equal(literal, S.Serialize(value, context));
            using var sink = new MemoryStream();
            S.Serialize(sink, value, context);
            Assert.Equal(Encoding.UTF8.GetBytes(literal), sink.ToArray());
            Assert.True(sink.CanWrite);
            Assert.Equal(7, S.Deserialize<P3HandlerMappedName>(literal, context)!.Value);
            Assert.Equal(7, S.Deserialize<P3HandlerMappedName>(Encoding.UTF8.GetBytes(literal), context)!.Value);
            Assert.Equal(7, S.Deserialize<P3HandlerMappedName>(literal.ToCharArray().AsSpan(), context)!.Value);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(literal), writable: false);
            Assert.Equal(7, S.Deserialize<P3HandlerMappedName>(input, context)!.Value);
            Assert.True(input.CanRead);
            Assert.Equal(Xml10Edition.Fifth, context.Options.XmlEdition);
        }
    }

    private static void Check<T>(T value, string name, XmlTypeInfo<T> explicitInfo, XmlTypeInfo<T> generated, XmlSerializerContext context, Action<T> assertValue)
    {
        string literal = $"<{name} {name}=\"4\"><{name}>7</{name}></{name}>";
        var reflected = new XmlSerializerOptions().GetTypeInfo(typeof(T));
        foreach (var info in new XmlTypeInfo[] { explicitInfo, reflected, generated })
        {
            Assert.Equal(name, info.RootName.Name);
            Assert.All(info.Properties, p => Assert.Equal(name, p.Name));
            var options = new XmlSerializerOptions();
            Assert.Equal(literal, S.Serialize(value, options, info));
            Assert.Equal(Encoding.UTF8.GetBytes(literal), S.SerializeToUtf8Bytes(value, options, info));
            using var sink = new MemoryStream();
            S.Serialize(sink, value, options, info);
            Assert.Equal(Encoding.UTF8.GetBytes(literal), sink.ToArray());
            Assert.True(sink.CanWrite);
            assertValue((T)S.Deserialize(literal, options, info)!);
            // Inputs come from the independent literal, never from the candidate's output.
            assertValue((T)S.Deserialize(Encoding.UTF8.GetBytes(literal), options, info)!);
            assertValue((T)S.Deserialize(literal.ToCharArray().AsSpan(), options, info)!);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(literal), writable: false);
            assertValue((T)S.Deserialize(input, options, info)!);
            Assert.True(input.CanRead);
            Assert.Equal(Xml10Edition.Fifth, options.XmlEdition);
            // Registration now uses owned Fifth output; independent native controls remain below.
            var registered = P3PublicWriterProfileTests.NativeOptions();
            Assert.Equal(literal, S.Serialize(value, registered, info));
            Assert.Equal(Encoding.UTF8.GetBytes(literal), S.SerializeToUtf8Bytes(value, registered, info));
            using var registeredSink = new MemoryStream();
            S.Serialize(registeredSink, value, registered, info);
            Assert.Equal(Encoding.UTF8.GetBytes(literal), registeredSink.ToArray());
            Assert.True(registeredSink.CanWrite);
            Assert.True(registered.IsReadOnly);
            Assert.Equal(Xml10Edition.Fifth, registered.XmlEdition);
        }
        Assert.Equal(literal, S.Serialize(value, context));
        Assert.Equal(Encoding.UTF8.GetBytes(literal), S.SerializeToUtf8Bytes(value, context));
        assertValue(S.Deserialize<T>(literal, context)!);
        assertValue(S.Deserialize<T>(Encoding.UTF8.GetBytes(literal), context)!);
        assertValue(S.Deserialize<T>(literal.ToCharArray().AsSpan(), context)!);
        using var contextInput = new MemoryStream(Encoding.UTF8.GetBytes(literal), writable: false);
        assertValue(S.Deserialize<T>(contextInput, context)!);
        Assert.True(contextInput.CanRead);
        Assert.Equal(Xml10Edition.Fifth, context.Options.XmlEdition);
        Assert.Throws<XmlException>(() => XmlConvert.VerifyNCName(name));
        using (var native = XmlWriter.Create(new StringBuilder(), new XmlWriterSettings { OmitXmlDeclaration = true }))
            Assert.ThrowsAny<ArgumentException>(() => native.WriteStartElement(name));
        using (var native = XmlWriter.Create(new StringBuilder(), new XmlWriterSettings { OmitXmlDeclaration = true }))
        {
            native.WriteStartElement("root");
            Assert.ThrowsAny<ArgumentException>(() => native.WriteStartAttribute(name));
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
