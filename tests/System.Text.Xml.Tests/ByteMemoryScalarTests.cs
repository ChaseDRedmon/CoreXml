using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;
using Bytes = System.Memory<byte>;
using ReadOnlyBytes = System.ReadOnlyMemory<byte>;

namespace SystemTextXml.Tests;

public sealed class ByteMemoryScalarTests
{
    [Theory]
    [InlineData("", "")] [InlineData("f", "Zg==")] [InlineData("fo", "Zm8=")]
    [InlineData("foo", "Zm9v")] [InlineData("foob", "Zm9vYg==")]
    [InlineData("fooba", "Zm9vYmE=")] [InlineData("foobar", "Zm9vYmFy")]
    public void RFC_Base64_vectors_and_slices_use_scalar_text_not_byte_items(string text, string base64)
    {
        byte[] backing = Encoding.ASCII.GetBytes("!" + text + "?");
        Bytes mutable = backing.AsMemory(1, text.Length);
        ReadOnlyBytes readOnly = mutable;
        var left = XElement.Parse(Serializer.Serialize(mutable));
        var right = XElement.Parse(Serializer.Serialize(readOnly));
        Assert.Equal("Memory", left.Name.LocalName);
        Assert.Equal("ReadOnlyMemory", right.Name.LocalName);
        Assert.Equal(base64, left.Value);
        Assert.Equal(base64, right.Value);
        Assert.Empty(left.Elements());
        Assert.Equal(Encoding.ASCII.GetBytes(text), Serializer.Deserialize<Bytes>("<Memory>" + base64 + "</Memory>").ToArray());
        Assert.Equal(Encoding.ASCII.GetBytes(text), Serializer.Deserialize<ReadOnlyBytes>("<ReadOnlyMemory>" + base64 + "</ReadOnlyMemory>").ToArray());
        Assert.Equal(backing, Encoding.ASCII.GetBytes("!" + text + "?"));
    }

    [Theory]
    [InlineData(" Z m\r\n9\tv ", "foo")]
    [InlineData(" \t\r\n", "")]
    public void Existing_byte_array_lexical_profile_is_preserved(string base64, string expected)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(expected);
        Assert.Equal(bytes, Serializer.Deserialize<byte[]>("<Array>" + base64 + "</Array>"));
        Assert.Equal(bytes, Serializer.Deserialize<Bytes>("<Memory>" + base64 + "</Memory>").ToArray());
        Assert.Equal(bytes, Serializer.Deserialize<ReadOnlyBytes>("<ReadOnlyMemory>" + base64 + "</ReadOnlyMemory>").ToArray());
    }

    [Theory]
    [InlineData("Zh==", "f")]
    [InlineData("Zm9=", "fo")]
    public void Nonzero_base64_pad_bits_follow_runtime_Convert_profile(string base64, string expected)
    {
#if NET11_0_OR_GREATER
        // .NET 11 Convert.FromBase64String delegates to Base64.DecodeFromChars, which strictly
        // rejects non-zero unused pad bits per RFC 4648 §3.5 / xs:base64Binary.
        _ = expected;
        Assert.Throws<FormatException>(() => Serializer.Deserialize<byte[]>("<Array>" + base64 + "</Array>"));
        Assert.Throws<FormatException>(() => Serializer.Deserialize<Bytes>("<Memory>" + base64 + "</Memory>"));
        Assert.Throws<FormatException>(() => Serializer.Deserialize<ReadOnlyBytes>("<ReadOnlyMemory>" + base64 + "</ReadOnlyMemory>"));
#else
        // .NET 10 Convert.FromBase64String accepts non-zero unused pad bits.
        byte[] bytes = Encoding.ASCII.GetBytes(expected);
        Assert.Equal(bytes, Serializer.Deserialize<byte[]>("<Array>" + base64 + "</Array>"));
        Assert.Equal(bytes, Serializer.Deserialize<Bytes>("<Memory>" + base64 + "</Memory>").ToArray());
        Assert.Equal(bytes, Serializer.Deserialize<ReadOnlyBytes>("<ReadOnlyMemory>" + base64 + "</ReadOnlyMemory>").ToArray());
#endif
    }

    [Fact]
    public void Binary_bytes_runtime_and_manual_roots_need_no_object_resolver()
    {
        byte[] data = [0, 1, 2, 253, 254, 255];
        var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() };
        Assert.Equal("<Memory>AAEC/f7/</Memory>", Serializer.Serialize(new Bytes(data), typeof(Bytes), options));
        Assert.Equal(data, Assert.IsType<ReadOnlyBytes>(Serializer.Deserialize("<ReadOnlyMemory>AAEC/f7/</ReadOnlyMemory>", typeof(ReadOnlyBytes), options)).ToArray());
        var root = new XmlTypeInfo<ReadOnlyBytes>("blob", null, [], "urn:bytes");
        Assert.Equal("<blob xmlns=\"urn:bytes\">AAEC/f7/</blob>", Serializer.Serialize(new ReadOnlyBytes(data), options, root));
        Assert.Equal(data, Assert.IsType<ReadOnlyBytes>(Serializer.Deserialize("<blob xmlns='urn:bytes'>AAEC/f7/</blob>", options, (XmlTypeInfo)root)).ToArray());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Reflected_and_generated_inherited_members_preserve_empty_nil_and_missing(bool generated)
    {
        var options = generated ? new ByteMemoryContext().Options : new XmlSerializerOptions();
        const string wire = "<bytes a=\"Zm9v\"><e>AAEC/f7/</e></bytes>";
        var value = new ByteMemoryEnvelope { Attribute = Encoding.ASCII.GetBytes("foo"), Element = new byte[] { 0, 1, 2, 253, 254, 255 } };
        Assert.Equal(wire, Serializer.Serialize(value, options));
        var read = Serializer.Deserialize<ByteMemoryEnvelope>(wire, options)!;
        Assert.Equal(Encoding.ASCII.GetBytes("foo"), read.Attribute!.Value.ToArray());
        Assert.Equal(new byte[] { 0, 1, 2, 253, 254, 255 }, read.Element!.Value.ToArray());
        var empty = Serializer.Deserialize<ByteMemoryEnvelope>("<bytes a=''><e/></bytes>", options)!;
        Assert.True(empty.Attribute.HasValue && empty.Attribute.Value.IsEmpty);
        Assert.True(empty.Element.HasValue && empty.Element.Value.IsEmpty);
        var present = XElement.Parse(Serializer.Serialize(new ByteMemoryEnvelope { Attribute = default(Bytes), Element = default(ReadOnlyBytes) }, options));
        Assert.Equal("", (string?)present.Attribute("a"));
        Assert.Empty(present.Element("e")!.Attributes());
        var missing = Serializer.Deserialize<ByteMemoryEnvelope>("<bytes/>", options)!;
        Assert.Null(missing.Attribute);
        Assert.Null(missing.Element);
        var nil = XElement.Parse(Serializer.Serialize(new ByteMemoryEnvelope(), options));
        Assert.Null(nil.Attribute("a"));
        Assert.Equal("true", (string?)nil.Element("e")!.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance")));
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public void Shared_text_writer_rejects_present_empty_nullable_payload_without_losing_null(int route)
    {
        var options = route == 1 ? new ByteMemoryContext().Options : new XmlSerializerOptions();
        var info = new XmlTypeInfo<NullableByteMemoryText>("maybe", () => new(), [
            new XmlPropertyInfo("Value", typeof(ReadOnlyBytes?), o => ((NullableByteMemoryText)o).Value,
                (o,v) => ((NullableByteMemoryText)o).Value = (ReadOnlyBytes?)v, XmlMemberKind.Text)
        ]);
        string Write(NullableByteMemoryText value) => route == 2 ? Serializer.Serialize(value, options, info) : Serializer.Serialize(value, options);
        NullableByteMemoryText Read(string xml) => (route == 2 ? Serializer.Deserialize<NullableByteMemoryText>(xml, options, info) : Serializer.Deserialize<NullableByteMemoryText>(xml, options))!;
        Assert.Null(Read("<maybe/>").Value);
        Assert.Null(Read(Write(new NullableByteMemoryText())).Value);
        Assert.Throws<XmlProcessingException>(() => Write(new NullableByteMemoryText { Value = default(ReadOnlyBytes) }));
        Assert.Equal("<maybe>Zm9v</maybe>", Write(new NullableByteMemoryText { Value = Encoding.ASCII.GetBytes("foo") }));
        Assert.Equal(Encoding.ASCII.GetBytes("foo"), Read("<maybe>Zm9v</maybe>").Value!.Value.ToArray());
        // Whitespace-only Base64 may decode empty, but it must not silently write back as null.
        var whitespace = Read("<maybe> </maybe>");
        Assert.True(whitespace.Value.HasValue && whitespace.Value.Value.IsEmpty);
        Assert.Throws<XmlProcessingException>(() => Write(whitespace));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Nonnullable_empty_text_and_existing_nullable_enum_text_remain_valid(bool generated)
    {
        var options = generated ? new ByteMemoryContext().Options : new XmlSerializerOptions();
        Assert.Empty(XElement.Parse(Serializer.Serialize(new ByteMemoryText(), options)).Value);
        Assert.True(Serializer.Deserialize<ByteMemoryText>("<text/>", options)!.Value.IsEmpty);
        Assert.Null(Serializer.Deserialize<ExistingEnumText>("<enum/>", options)!.Value);
        Assert.Equal("<enum>Zero</enum>", Serializer.Serialize(new ExistingEnumText { Value = ByteMemoryState.Zero }, options));
        Assert.Null(Serializer.Deserialize<ExistingEnumText>(Serializer.Serialize(new ExistingEnumText(), options), options)!.Value);
    }

    [Fact]
    public void Manual_members_and_collection_values_use_owned_scalar_results()
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() };
        var info = new XmlTypeInfo<ByteMemoryEnvelope>("bytes", () => new(), [
            new XmlPropertyInfo("a", typeof(Bytes?), o => ((ByteMemoryEnvelope)o).Attribute,
                (o,v) => ((ByteMemoryEnvelope)o).Attribute = (Bytes?)v, XmlMemberKind.Attribute),
            new XmlPropertyInfo("e", typeof(ReadOnlyBytes?), o => ((ByteMemoryEnvelope)o).Element,
                (o,v) => ((ByteMemoryEnvelope)o).Element = (ReadOnlyBytes?)v)
        ]);
        const string wire = "<bytes a=\"Zm9v\"><e>YmFy</e></bytes>";
        Assert.Equal(wire, Serializer.Serialize(new ByteMemoryEnvelope { Attribute = Encoding.ASCII.GetBytes("foo"), Element = Encoding.ASCII.GetBytes("bar") }, options, info));
        Assert.Equal(Encoding.ASCII.GetBytes("bar"), Serializer.Deserialize<ByteMemoryEnvelope>(wire, options, info)!.Element!.Value.ToArray());
        const string nil = " xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'";
        var array = Serializer.Deserialize<Bytes?[]>("<Array><Item>Zm9v</Item><Item" + nil + "/></Array>", options)!;
        Assert.Equal(Encoding.ASCII.GetBytes("foo"), array[0]!.Value.ToArray());
        Assert.Null(array[1]);
        var list = Serializer.Deserialize<List<ReadOnlyBytes>>("<List><Item>YmFy</Item></List>", options)!;
        Assert.Equal(Encoding.ASCII.GetBytes("bar"), list[0].ToArray());
        const string dictionary = "<Dictionary><Entry key=\"k\"><Value>Zm9v</Value></Entry></Dictionary>";
        Assert.Equal(dictionary, Serializer.Serialize(new Dictionary<string, ReadOnlyBytes>(StringComparer.Ordinal) { ["k"] = Encoding.ASCII.GetBytes("foo") }, options));
        Assert.Equal(Encoding.ASCII.GetBytes("foo"), Serializer.Deserialize<Dictionary<string, ReadOnlyBytes>>(dictionary, options)!["k"].ToArray());
    }

    [Fact]
    public void Decoded_memory_does_not_borrow_input_or_other_decode_results()
    {
        byte[] input = Encoding.UTF8.GetBytes("<Memory>Zm9v</Memory>");
        Bytes first = Serializer.Deserialize<Bytes>(input);
        Bytes second = Serializer.Deserialize<Bytes>(input);
        Assert.True(MemoryMarshal.TryGetArray((ReadOnlyBytes)first, out var firstArray));
        Assert.True(MemoryMarshal.TryGetArray((ReadOnlyBytes)second, out var secondArray));
        Assert.NotSame(input, firstArray.Array);
        Assert.NotSame(firstArray.Array, secondArray.Array);
        input.AsSpan().Clear();
        first.Span[0] = 0;
        Assert.Equal(Encoding.ASCII.GetBytes("foo"), second.ToArray());
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("<ReadOnlyMemory>Zm9v</ReadOnlyMemory>"));
        var readOnly = Serializer.Deserialize<ReadOnlyBytes>(stream);
        Assert.True(stream.CanRead);
        Assert.Equal(Encoding.ASCII.GetBytes("foo"), readOnly.ToArray());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Caller_manager_is_acquired_once_per_value_and_never_pinned_disposed_or_cleared(bool readOnly)
    {
        byte[] data = Encoding.ASCII.GetBytes("!foo?");
        var manager = new CountingManager(data);
        Bytes value = manager.Memory.Slice(1, 3);
        manager.SpanCalls = 0; // Creating Memory itself calls GetSpan; not a serializer effect.
        Assert.Equal(readOnly ? "<ReadOnlyMemory>Zm9v</ReadOnlyMemory>" : "<Memory>Zm9v</Memory>",
            readOnly ? Serializer.Serialize((ReadOnlyBytes)value) : Serializer.Serialize(value));
        Assert.Equal(1, manager.SpanCalls);
        Assert.Equal(0, manager.PinCalls + manager.UnpinCalls + manager.DisposeCalls);
        manager.SpanCalls = 0;
        var failure = new ApplicationException("GetSpan failed");
        manager.Failure = failure;
        Assert.Same(failure, Xunit.Record.Exception(() => { if (readOnly) Serializer.Serialize((ReadOnlyBytes)value); else Serializer.Serialize(value); }));
        Assert.Equal(1, manager.SpanCalls);
        Assert.Equal(0, manager.PinCalls + manager.UnpinCalls + manager.DisposeCalls);
        Assert.Equal(Encoding.ASCII.GetBytes("!foo?"), data);
    }

    [Theory]
    [InlineData("A")] [InlineData("AA")] [InlineData("A===")] [InlineData("AAAA=")]
    [InlineData("Zg=Z")] [InlineData("Zg===")] [InlineData("====")] [InlineData("Zm9v!")]
    public void Malformed_Base64_is_rejected_for_both_memory_types(string text)
    {
        Assert.Throws<FormatException>(() => Serializer.Deserialize<Bytes>("<Memory>" + text + "</Memory>"));
        Assert.Throws<FormatException>(() => Serializer.Deserialize<ReadOnlyBytes>("<ReadOnlyMemory>" + text + "</ReadOnlyMemory>"));
    }

    [Fact]
    public void Nil_and_reader_security_do_not_become_JSON_null_to_default_or_raw_XML()
    {
        const string nil = " xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'";
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Bytes>("<Memory" + nil + "/>"));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<ReadOnlyBytes>("<ReadOnlyMemory" + nil + "/>"));
        Assert.Null(Serializer.Deserialize<Bytes?>("<Memory" + nil + "/>"));
        Assert.Null(Serializer.Deserialize<ReadOnlyBytes?>("<ReadOnlyMemory" + nil + "/>"));
        Assert.True(Serializer.Deserialize<Bytes>("<Memory/>").IsEmpty);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Bytes>("<Memory><Item>102</Item></Memory>"));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Bytes>("<!DOCTYPE Memory [<!ENTITY b 'Zm9v'>]><Memory>&b;</Memory>"));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Bytes>("<Memory>!!!!</Memory>", new XmlSerializerOptions { MaxCharactersInDocument = 8 }));
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize(new Memory<int>(new[] { 1 })));
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize(new ReadOnlyMemory<char>(new[] { 'x' })));
    }

    [Fact]
    public void Exact_nullable_converters_win_only_on_element_paths_and_nil_bypasses_them()
    {
        var mutable = new NullableMemoryConverter<Bytes>(Encoding.ASCII.GetBytes("f"), "mut");
        var readOnly = new NullableMemoryConverter<ReadOnlyBytes>(Encoding.ASCII.GetBytes("o"), "ro");
        var options = new XmlSerializerOptions();
        options.Converters.Add(mutable);
        options.Converters.Add(readOnly);
        Assert.Equal("<Memory>mut</Memory>", Serializer.Serialize<Bytes?>(Encoding.ASCII.GetBytes("foo"), options));
        Assert.Equal("f", Encoding.ASCII.GetString(Serializer.Deserialize<Bytes?>("<Memory>mut</Memory>", options)!.Value.Span));
        Assert.Equal("<ReadOnlyMemory>ro</ReadOnlyMemory>", Serializer.Serialize<ReadOnlyBytes?>(Encoding.ASCII.GetBytes("foo"), options));
        Assert.Equal("o", Encoding.ASCII.GetString(Serializer.Deserialize<ReadOnlyBytes?>("<ReadOnlyMemory>ro</ReadOnlyMemory>", options)!.Value.Span));
        Assert.Equal("<Memory>Zm9v</Memory>", Serializer.Serialize(new Bytes(Encoding.ASCII.GetBytes("foo")), options));
        Assert.Equal("<bytes a=\"Zm9v\"><e>ro</e></bytes>", Serializer.Serialize(new ByteMemoryEnvelope { Attribute = Encoding.ASCII.GetBytes("foo"), Element = Encoding.ASCII.GetBytes("foo") }, options));
        var read = Serializer.Deserialize<ByteMemoryEnvelope>("<bytes a='Zm9v'><e>ro</e></bytes>", options)!;
        Assert.Equal("foo", Encoding.ASCII.GetString(read.Attribute!.Value.Span));
        Assert.Equal("o", Encoding.ASCII.GetString(read.Element!.Value.Span));
        Assert.Equal("<maybe>Zm9v</maybe>", Serializer.Serialize(new NullableByteMemoryText { Value = Encoding.ASCII.GetBytes("foo") }, options));
        Assert.Equal("foo", Encoding.ASCII.GetString(Serializer.Deserialize<NullableByteMemoryText>("<maybe>Zm9v</maybe>", options)!.Value!.Value.Span));
        Assert.Contains("nil=", Serializer.Serialize<Bytes?>(null, options));
        Assert.Null(Serializer.Deserialize<ReadOnlyBytes?>("<ReadOnlyMemory xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>", options));
        Assert.Equal(1, mutable.Reads); Assert.Equal(1, mutable.Writes);
        Assert.Equal(2, readOnly.Reads); Assert.Equal(2, readOnly.Writes);
    }

    private sealed class CountingManager(byte[] bytes) : MemoryManager<byte>
    {
        internal int SpanCalls, PinCalls, UnpinCalls, DisposeCalls;
        internal Exception? Failure;
        public override Span<byte> GetSpan() { SpanCalls++; if (Failure is not null) throw Failure; return bytes; }
        public override MemoryHandle Pin(int elementIndex = 0) { PinCalls++; throw new NotSupportedException(); }
        public override void Unpin() => UnpinCalls++;
        protected override void Dispose(bool disposing) => DisposeCalls++;
    }

    private sealed class NullableMemoryConverter<T>(T result, string marker) : XmlConverter<T?> where T : struct
    {
        internal int Reads, Writes;
        public override T? Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Assert.Equal(marker, reader.ReadElementContentAsString()); return result; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, T? value, XmlSerializerOptions options) { Writes++; writer.WriteString(marker); }
    }
}

public class ByteMemoryBase
{
    [XmlAttribute("a")] public Bytes? Attribute { get; set; }
}
[XmlRoot("bytes")]
public sealed class ByteMemoryEnvelope : ByteMemoryBase
{
    [XmlElement("e")] public ReadOnlyBytes? Element { get; set; }
}
[XmlRoot("text")]
public sealed class ByteMemoryText
{
    [XmlText] public Bytes Value { get; set; }
}
[XmlRoot("maybe")]
public sealed class NullableByteMemoryText
{
    [XmlText] public ReadOnlyBytes? Value { get; set; }
}
public enum ByteMemoryState { Zero }
[XmlRoot("enum")]
public sealed class ExistingEnumText
{
    [XmlText] public ByteMemoryState? Value { get; set; }
}
[XmlSerializable(typeof(ByteMemoryEnvelope))]
[XmlSerializable(typeof(ByteMemoryText))]
[XmlSerializable(typeof(NullableByteMemoryText))]
[XmlSerializable(typeof(ExistingEnumText))]
public partial class ByteMemoryContext : XmlSerializerContext;
