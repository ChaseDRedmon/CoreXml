using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Serializer = CoreXml.XmlSerializer;
using Bytes = System.Memory<byte>;
using ReadOnlyBytes = System.ReadOnlyMemory<byte>;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed partial class ByteMemoryScalarTests
{
    [TestCase("","")] [TestCase("f","Zg==")] [TestCase("fo","Zm8=")]
    [TestCase("foo","Zm9v")] [TestCase("foob","Zm9vYg==")]
    [TestCase("fooba","Zm9vYmE=")] [TestCase("foobar","Zm9vYmFy")]
    public void RFC_Base64_vectors_and_slices_use_scalar_text_not_byte_items(string text, string base64)
    {
        byte[] backing = Encoding.ASCII.GetBytes("!" + text + "?");
        Bytes mutable = backing.AsMemory(1, text.Length);
        ReadOnlyBytes readOnly = mutable;
        var left = XElement.Parse(Serializer.Serialize(mutable));
        var right = XElement.Parse(Serializer.Serialize(readOnly));
        left.Name.LocalName.ShouldBe("Memory");
        right.Name.LocalName.ShouldBe("ReadOnlyMemory");
        left.Value.ShouldBe(base64);
        right.Value.ShouldBe(base64);
        left.Elements().ShouldBeEmpty();
        Serializer.Deserialize<Bytes>("<Memory>" + base64 + "</Memory>").ToArray().ShouldBe(Encoding.ASCII.GetBytes(text));
        Serializer.Deserialize<ReadOnlyBytes>("<ReadOnlyMemory>" + base64 + "</ReadOnlyMemory>").ToArray().ShouldBe(Encoding.ASCII.GetBytes(text));
        Encoding.ASCII.GetBytes("!" + text + "?").ShouldBe(backing);
    }
    [TestCase(" Z m\r\n9\tv ","foo")]
    [TestCase(" \t\r\n","")]
    public void Existing_byte_array_lexical_profile_is_preserved(string base64, string expected)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(expected);
        Serializer.Deserialize<byte[]>("<Array>" + base64 + "</Array>").ShouldBe(bytes);
        Serializer.Deserialize<Bytes>("<Memory>" + base64 + "</Memory>").ToArray().ShouldBe(bytes);
        Serializer.Deserialize<ReadOnlyBytes>("<ReadOnlyMemory>" + base64 + "</ReadOnlyMemory>").ToArray().ShouldBe(bytes);
    }
    [TestCase("Zh==","f")]
    [TestCase("Zm9=","fo")]
    public void Nonzero_base64_pad_bits_follow_runtime_Convert_profile(string base64, string expected)
    {
        AssertNonzeroBase64PadBitsProfile(base64, expected);
    }

    private static partial void AssertNonzeroBase64PadBitsProfile(string base64, string expected);

    [Test]
    public void Binary_bytes_runtime_and_manual_roots_need_no_object_resolver()
    {
        byte[] data = [0, 1, 2, 253, 254, 255];
        var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() };
        Serializer.Serialize(new Bytes(data), typeof(Bytes), options).ShouldBe("<Memory>AAEC/f7/</Memory>");
        Serializer.Deserialize("<ReadOnlyMemory>AAEC/f7/</ReadOnlyMemory>", typeof(ReadOnlyBytes), options).ShouldBeOfType<ReadOnlyBytes>().ToArray().ShouldBe(data);
        var root = new XmlTypeInfo<ReadOnlyBytes>("blob", null, [], "urn:bytes");
        Serializer.Serialize(new ReadOnlyBytes(data), options, root).ShouldBe("<blob xmlns=\"urn:bytes\">AAEC/f7/</blob>");
        Serializer.Deserialize("<blob xmlns='urn:bytes'>AAEC/f7/</blob>", options, (XmlTypeInfo)root).ShouldBeOfType<ReadOnlyBytes>().ToArray().ShouldBe(data);
    }
    [TestCase(false)] [TestCase(true)]
    public void Reflected_and_generated_inherited_members_preserve_empty_nil_and_missing(bool generated)
    {
        var options = generated ? new ByteMemoryContext().Options : new XmlSerializerOptions();
        const string wire = "<bytes a=\"Zm9v\"><e>AAEC/f7/</e></bytes>";
        var value = new ByteMemoryEnvelope { Attribute = Encoding.ASCII.GetBytes("foo"), Element = new byte[] { 0, 1, 2, 253, 254, 255 } };
        Serializer.Serialize(value, options).ShouldBe(wire);
        var read = Serializer.Deserialize<ByteMemoryEnvelope>(wire, options)!;
        read.Attribute!.Value.ToArray().ShouldBe(Encoding.ASCII.GetBytes("foo"));
        read.Element!.Value.ToArray().ShouldBe(new byte[] { 0, 1, 2, 253, 254, 255 });
        var empty = Serializer.Deserialize<ByteMemoryEnvelope>("<bytes a=''><e/></bytes>", options)!;
        (empty.Attribute.HasValue && empty.Attribute.Value.IsEmpty).ShouldBeTrue();
        (empty.Element.HasValue && empty.Element.Value.IsEmpty).ShouldBeTrue();
        var present = XElement.Parse(Serializer.Serialize(new ByteMemoryEnvelope { Attribute = default(Bytes), Element = default(ReadOnlyBytes) }, options));
        ((string?)present.Attribute("a")).ShouldBe("");
        present.Element("e")!.Attributes().ShouldBeEmpty();
        var missing = Serializer.Deserialize<ByteMemoryEnvelope>("<bytes/>", options)!;
        missing.Attribute.ShouldBeNull();
        missing.Element.ShouldBeNull();
        var nil = XElement.Parse(Serializer.Serialize(new ByteMemoryEnvelope(), options));
        nil.Attribute("a").ShouldBeNull();
        ((string?)nil.Element("e")!.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance"))).ShouldBe("true");
    }
    [TestCase(0)] [TestCase(1)] [TestCase(2)]
    public void Shared_text_writer_rejects_present_empty_nullable_payload_without_losing_null(int route)
    {
        var options = route == 1 ? new ByteMemoryContext().Options : new XmlSerializerOptions();
        var info = new XmlTypeInfo<NullableByteMemoryText>("maybe", () => new(), [
            new XmlPropertyInfo("Value", typeof(ReadOnlyBytes?), o => ((NullableByteMemoryText)o).Value,
                (o,v) => ((NullableByteMemoryText)o).Value = (ReadOnlyBytes?)v, XmlMemberKind.Text)
        ]);
        string Write(NullableByteMemoryText value) => route == 2 ? Serializer.Serialize(value, options, info) : Serializer.Serialize(value, options);
        NullableByteMemoryText Read(string xml) => (route == 2 ? Serializer.Deserialize<NullableByteMemoryText>(xml, options, info) : Serializer.Deserialize<NullableByteMemoryText>(xml, options))!;
        Read("<maybe/>").Value.ShouldBeNull();
        Read(Write(new NullableByteMemoryText())).Value.ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Write(new NullableByteMemoryText { Value = default(ReadOnlyBytes) }));
        Write(new NullableByteMemoryText { Value = Encoding.ASCII.GetBytes("foo") }).ShouldBe("<maybe>Zm9v</maybe>");
        Read("<maybe>Zm9v</maybe>").Value!.Value.ToArray().ShouldBe(Encoding.ASCII.GetBytes("foo"));
        // Whitespace-only Base64 may decode empty, but it must not silently write back as null.
        var whitespace = Read("<maybe> </maybe>");
        (whitespace.Value.HasValue && whitespace.Value.Value.IsEmpty).ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Write(whitespace));
    }
    [TestCase(false)] [TestCase(true)]
    public void Nonnullable_empty_text_and_existing_nullable_enum_text_remain_valid(bool generated)
    {
        var options = generated ? new ByteMemoryContext().Options : new XmlSerializerOptions();
        XElement.Parse(Serializer.Serialize(new ByteMemoryText(), options)).Value.ShouldBeEmpty();
        Serializer.Deserialize<ByteMemoryText>("<text/>", options)!.Value.IsEmpty.ShouldBeTrue();
        Serializer.Deserialize<ExistingEnumText>("<enum/>", options)!.Value.ShouldBeNull();
        Serializer.Serialize(new ExistingEnumText { Value = ByteMemoryState.Zero }, options).ShouldBe("<enum>Zero</enum>");
        Serializer.Deserialize<ExistingEnumText>(Serializer.Serialize(new ExistingEnumText(), options), options)!.Value.ShouldBeNull();
    }

    [Test]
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
        Serializer.Serialize(new ByteMemoryEnvelope { Attribute = Encoding.ASCII.GetBytes("foo"), Element = Encoding.ASCII.GetBytes("bar") }, options, info).ShouldBe(wire);
        Serializer.Deserialize<ByteMemoryEnvelope>(wire, options, info)!.Element!.Value.ToArray().ShouldBe(Encoding.ASCII.GetBytes("bar"));
        const string nil = " xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'";
        var array = Serializer.Deserialize<Bytes?[]>("<Array><Item>Zm9v</Item><Item" + nil + "/></Array>", options)!;
        array[0]!.Value.ToArray().ShouldBe(Encoding.ASCII.GetBytes("foo"));
        array[1].ShouldBeNull();
        var list = Serializer.Deserialize<List<ReadOnlyBytes>>("<List><Item>YmFy</Item></List>", options)!;
        list[0].ToArray().ShouldBe(Encoding.ASCII.GetBytes("bar"));
        const string dictionary = "<Dictionary><Entry key=\"k\"><Value>Zm9v</Value></Entry></Dictionary>";
        Serializer.Serialize(new Dictionary<string, ReadOnlyBytes>(StringComparer.Ordinal) { ["k"] = Encoding.ASCII.GetBytes("foo") }, options).ShouldBe(dictionary);
        Serializer.Deserialize<Dictionary<string, ReadOnlyBytes>>(dictionary, options)!["k"].ToArray().ShouldBe(Encoding.ASCII.GetBytes("foo"));
    }

    [Test]
    public void Decoded_memory_does_not_borrow_input_or_other_decode_results()
    {
        byte[] input = Encoding.UTF8.GetBytes("<Memory>Zm9v</Memory>");
        Bytes first = Serializer.Deserialize<Bytes>(input);
        Bytes second = Serializer.Deserialize<Bytes>(input);
        MemoryMarshal.TryGetArray((ReadOnlyBytes)first, out var firstArray).ShouldBeTrue();
        MemoryMarshal.TryGetArray((ReadOnlyBytes)second, out var secondArray).ShouldBeTrue();
        firstArray.Array.ShouldNotBeSameAs(input);
        secondArray.Array.ShouldNotBeSameAs(firstArray.Array);
        input.AsSpan().Clear();
        first.Span[0] = 0;
        second.ToArray().ShouldBe(Encoding.ASCII.GetBytes("foo"));
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("<ReadOnlyMemory>Zm9v</ReadOnlyMemory>"));
        var readOnly = Serializer.Deserialize<ReadOnlyBytes>(stream);
        stream.CanRead.ShouldBeTrue();
        readOnly.ToArray().ShouldBe(Encoding.ASCII.GetBytes("foo"));
    }
    [TestCase(false)] [TestCase(true)]
    public void Caller_manager_is_acquired_once_per_value_and_never_pinned_disposed_or_cleared(bool readOnly)
    {
        byte[] data = Encoding.ASCII.GetBytes("!foo?");
        var manager = new CountingManager(data);
        Bytes value = manager.Memory.Slice(1, 3);
        manager.SpanCalls = 0; // Creating Memory itself calls GetSpan; not a serializer effect.
        (readOnly ? Serializer.Serialize((ReadOnlyBytes)value) : Serializer.Serialize(value)).ShouldBe(readOnly ? "<ReadOnlyMemory>Zm9v</ReadOnlyMemory>" : "<Memory>Zm9v</Memory>");
        manager.SpanCalls.ShouldBe(1);
        (manager.PinCalls + manager.UnpinCalls + manager.DisposeCalls).ShouldBe(0);
        manager.SpanCalls = 0;
        var failure = new ApplicationException("GetSpan failed");
        manager.Failure = failure;
        TestRecord.Exception(() => { if (readOnly) Serializer.Serialize((ReadOnlyBytes)value); else Serializer.Serialize(value); }).ShouldBeSameAs(failure);
        manager.SpanCalls.ShouldBe(1);
        (manager.PinCalls + manager.UnpinCalls + manager.DisposeCalls).ShouldBe(0);
        data.ShouldBe(Encoding.ASCII.GetBytes("!foo?"));
    }
    [TestCase("A")] [TestCase("AA")] [TestCase("A===")] [TestCase("AAAA=")]
    [TestCase("Zg=Z")] [TestCase("Zg===")] [TestCase("====")] [TestCase("Zm9v!")]
    public void Malformed_Base64_is_rejected_for_both_memory_types(string text)
    {
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<Bytes>("<Memory>" + text + "</Memory>"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<ReadOnlyBytes>("<ReadOnlyMemory>" + text + "</ReadOnlyMemory>"));
    }

    [Test]
    public void Nil_and_reader_security_do_not_become_JSON_null_to_default_or_raw_XML()
    {
        const string nil = " xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Bytes>("<Memory" + nil + "/>"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<ReadOnlyBytes>("<ReadOnlyMemory" + nil + "/>"));
        Serializer.Deserialize<Bytes?>("<Memory" + nil + "/>").ShouldBeNull();
        Serializer.Deserialize<ReadOnlyBytes?>("<ReadOnlyMemory" + nil + "/>").ShouldBeNull();
        Serializer.Deserialize<Bytes>("<Memory/>").IsEmpty.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Bytes>("<Memory><Item>102</Item></Memory>"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Bytes>("<!DOCTYPE Memory [<!ENTITY b 'Zm9v'>]><Memory>&b;</Memory>"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Bytes>("<Memory>!!!!</Memory>", new XmlSerializerOptions { MaxCharactersInDocument = 8 }));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new Memory<int>(new[] { 1 })));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new ReadOnlyMemory<char>(new[] { 'x' })));
    }

    [Test]
    public void Exact_nullable_converters_win_only_on_element_paths_and_nil_bypasses_them()
    {
        var mutable = new NullableMemoryConverter<Bytes>(Encoding.ASCII.GetBytes("f"), "mut");
        var readOnly = new NullableMemoryConverter<ReadOnlyBytes>(Encoding.ASCII.GetBytes("o"), "ro");
        var options = new XmlSerializerOptions();
        options.Converters.Add(mutable);
        options.Converters.Add(readOnly);
        Serializer.Serialize<Bytes?>(Encoding.ASCII.GetBytes("foo"), options).ShouldBe("<Memory>mut</Memory>");
        Encoding.ASCII.GetString(Serializer.Deserialize<Bytes?>("<Memory>mut</Memory>", options)!.Value.Span).ShouldBe("f");
        Serializer.Serialize<ReadOnlyBytes?>(Encoding.ASCII.GetBytes("foo"), options).ShouldBe("<ReadOnlyMemory>ro</ReadOnlyMemory>");
        Encoding.ASCII.GetString(Serializer.Deserialize<ReadOnlyBytes?>("<ReadOnlyMemory>ro</ReadOnlyMemory>", options)!.Value.Span).ShouldBe("o");
        Serializer.Serialize(new Bytes(Encoding.ASCII.GetBytes("foo")), options).ShouldBe("<Memory>Zm9v</Memory>");
        Serializer.Serialize(new ByteMemoryEnvelope { Attribute = Encoding.ASCII.GetBytes("foo"), Element = Encoding.ASCII.GetBytes("foo") }, options).ShouldBe("<bytes a=\"Zm9v\"><e>ro</e></bytes>");
        var read = Serializer.Deserialize<ByteMemoryEnvelope>("<bytes a='Zm9v'><e>ro</e></bytes>", options)!;
        Encoding.ASCII.GetString(read.Attribute!.Value.Span).ShouldBe("foo");
        Encoding.ASCII.GetString(read.Element!.Value.Span).ShouldBe("o");
        Serializer.Serialize(new NullableByteMemoryText { Value = Encoding.ASCII.GetBytes("foo") }, options).ShouldBe("<maybe>Zm9v</maybe>");
        Encoding.ASCII.GetString(Serializer.Deserialize<NullableByteMemoryText>("<maybe>Zm9v</maybe>", options)!.Value!.Value.Span).ShouldBe("foo");
        Serializer.Serialize<Bytes?>(null, options).ShouldContain("nil=",Shouldly.Case.Sensitive);
        Serializer.Deserialize<ReadOnlyBytes?>("<ReadOnlyMemory xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>", options).ShouldBeNull();
        mutable.Reads.ShouldBe(1); mutable.Writes.ShouldBe(1);
        readOnly.Reads.ShouldBe(2); readOnly.Writes.ShouldBe(2);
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
        public override T? Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadElementContentAsString().ShouldBe(marker); return result; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, T? value, XmlSerializerOptions options) { Writes++; writer.WriteString(marker); }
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
