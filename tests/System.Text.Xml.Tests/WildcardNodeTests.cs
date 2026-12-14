using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal;
using System.Text.Xml.Nodes;
using System.Text.Xml.Schema;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml.Linq;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class WildcardNodeTests
{
    private const string Input = """
        <r xmlns:v="urn:vendor" xmlns:q="urn:codes" id="42" v:id="x&amp;y" flag="q:Code"><v:note code="q:A">before<b>Ω</b> after</v:note><name>known</name><v:note xmlns:q="urn:local" code="q:B">two</v:note></r>
        """;
    private static readonly XNamespace Vendor = "urn:vendor";

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    public async Task Unknown_attributes_and_elements_survive_edits_and_replay(bool generated, int route)
    {
        var options = new XmlSerializerOptions { DefaultBufferSize = 256, WriteIndented = true };
        var context = generated ? new WildcardContext(options) : null;
        var model = await Read(Input, options, context, route);
        Assert.Equal(42, model.Id);
        Assert.Equal("known", model.Name);
        Assert.Equal(2, model.OtherAttributes!.Count);
        Assert.Equal("urn:vendor", model.OtherAttributes[0].NamespaceUri);
        Assert.Equal("x&y", model.OtherAttributes[0].Value);
        Assert.Equal("q:Code", model.OtherAttributes[1].Value);
        Assert.Equal(2, model.Others!.Count);
        Assert.Equal("note", model.Others[0].LocalName);
        Assert.Equal("v", model.Others[0].Prefix);
        Assert.Equal("urn:vendor", model.Others[0].NamespaceUri);
        if (route != 0)
            Assert.True(options.GraphContainsUnionCache.TryGetValue(typeof(WildcardBox), out bool buffered) && buffered);
        model.Name = "changed";
        model.Others[0].SetAttribute(new XmlAttributeNode("new", "a&b"));
        model.Others[1].AppendChild(new XmlTextNode(" <more>"));
        XElement root = XElement.Parse(await Write(model, options, context, route), LoadOptions.PreserveWhitespace);
        Assert.Equal("42", root.Attribute("id")!.Value);
        Assert.Equal("x&y", root.Attribute(Vendor + "id")!.Value);
        Assert.Equal("q:Code", root.Attribute("flag")!.Value);
        Assert.Equal("urn:codes", root.GetNamespaceOfPrefix("q")!.NamespaceName);
        Assert.Equal(new[] { XName.Get("name"), Vendor + "note", Vendor + "note" }, root.Elements().Select(e => e.Name));
        Assert.Equal("changed", root.Element("name")!.Value);
        XElement[] notes = root.Elements(Vendor + "note").ToArray();
        Assert.Equal("a&b", notes[0].Attribute("new")!.Value);
        Assert.Equal("q:A", notes[0].Attribute("code")!.Value);
        Assert.Equal("urn:codes", notes[0].GetNamespaceOfPrefix("q")!.NamespaceName);
        Assert.Equal("beforeΩ after", notes[0].Value);
        Assert.Equal("Ω", notes[0].Element("b")!.Value);
        Assert.Equal("two <more>", notes[1].Value);
        Assert.Equal("urn:local", notes[1].GetNamespaceOfPrefix("q")!.NamespaceName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Quotas_and_disallow_are_not_bypassed_by_wildcards(bool generated)
    {
        var xml = "<r xmlns:p=\"urn:" + new string('x', 90) + "\" extra=\"q\"><u/><u/><u/></r>";
        foreach (int route in new[] { 0, 1, 2 })
        {
            var quota = new XmlSerializerOptions { MaxCharactersInDocument = xml.Length };
            await Assert.ThrowsAsync<XmlProcessingException>(() =>
                Read(xml, quota, generated ? new WildcardContext(quota) : null, route));
            var depth = new XmlSerializerOptions { MaxDepth = 2 };
            var context = generated ? new WildcardContext(depth) : null;
            await Assert.ThrowsAsync<XmlProcessingException>(() => Read("<r><u><b/></u></r>", depth, context, route));
            var node = new XmlElementNode("u");
            node.AppendChild(new XmlElementNode("b"));
            await Assert.ThrowsAsync<XmlProcessingException>(() =>
                Write(new WildcardBox { Others = [node] }, depth, context, route));
            var strict = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
            var strictContext = generated ? new WildcardContext(strict) : null;
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Read("<r><unknown/></r>", strict, strictContext, route));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Write(new WildcardBox(), strict, strictContext, route));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Wildcards_cannot_shadow_contracts_repeat_attributes_or_rebind_prefixes(bool generated)
    {
        var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
        var context = generated ? new WildcardContext(options) : null;
        WildcardBox[] conflicts =
        [
            new() { Others = [new XmlElementNode("NAME")] },
            new() { OtherAttributes = [new XmlAttributeNode("Id", "other")] },
            new() { OtherAttributes = [new XmlAttributeNode("a", "1"), new XmlAttributeNode("a", "2")] },
            new() { OtherAttributes = [new XmlAttributeNode("a", "1", "urn:a", "v"), new XmlAttributeNode("b", "2", "urn:b", "v")] },
            new() { OtherAttributes = [new XmlAttributeNode("nil", "true", "http://www.w3.org/2001/XMLSchema-instance", "inst")] },
        ];
        foreach (int route in new[] { 0, 2 })
            foreach (WildcardBox model in conflicts)
                await Assert.ThrowsAsync<InvalidOperationException>(() => Write(model, options, context, route));
    }

    [Fact]
    public async Task Explicit_typed_metadata_does_not_take_the_flat_stream_writer()
    {
        var options = new XmlSerializerOptions();
        var context = new WildcardContext(options);
        var info = Assert.IsType<XmlTypeInfo<WildcardBox>>(context.GetTypeInfo(typeof(WildcardBox)));
        var model = XmlSerializer.Deserialize<WildcardBox>(Input, context)!;
        using var output = new MemoryStream();
        await XmlSerializer.SerializeAsync(output, model, options, info);
        XElement root = XElement.Parse(Encoding.UTF8.GetString(output.ToArray()));
        Assert.Equal("x&y", root.Attribute(Vendor + "id")?.Value);
        Assert.Equal(2, root.Elements(Vendor + "note").Count());
    }

    [Fact]
    public void Independent_slots_capture_only_their_own_kind_and_nested_handlers_decline()
    {
        var context = new WildcardContext(new XmlSerializerOptions());
        const string xml = """<wrapper><items a="ignored"><v/></items><attrs id="kept"><x/></attrs></wrapper>""";
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        Assert.False(context.TryDeserialize(typeof(WildcardWrapper), bytes, out _));
        foreach (var model in new[] { XmlSerializer.Deserialize<WildcardWrapper>(bytes)!,
                                     XmlSerializer.Deserialize<WildcardWrapper>(bytes, context)! })
        {
            Assert.Equal("v", Assert.Single(model.Items!.Unknown!).LocalName);
            Assert.Equal("kept", Assert.Single(model.Attributes!.Unknown!).Value);
            Assert.False(context.TrySerialize(typeof(WildcardWrapper), model, out _));
            XElement copy = XElement.Parse(XmlSerializer.Serialize(model, context));
            Assert.Null(copy.Element("items")!.Attribute("a"));
            Assert.NotNull(copy.Element("items")!.Element("v"));
            Assert.Equal("kept", copy.Element("attrs")!.Attribute("id")!.Value);
            Assert.Empty(copy.Element("attrs")!.Elements());
        }
    }

    [Fact]
    public void Direct_handlers_decline_but_ordinary_models_still_dispatch()
    {
        var context = new WildcardContext(new XmlSerializerOptions());
        var model = new WildcardBox { Name = "known", Others = [new XmlElementNode("x")] };
        byte[] wire = XmlSerializer.SerializeToUtf8Bytes(model, context);
        Assert.NotNull(context.GetTypeInfo(typeof(WildcardBox))!.Wildcards);
        Assert.False(context.TrySerialize(typeof(WildcardBox), model, out _));
        Assert.False(context.TryDeserialize(typeof(WildcardBox), wire, out _));
        Assert.False(ReflectionFastWrite.TrySerializeToBytes(model, typeof(WildcardBox), XmlSerializerOptions.Default, null, out _));
        Assert.False(ReflectionFastRead.TryDeserializeSpan(wire, typeof(WildcardBox), XmlSerializerOptions.Default, null, out _));
        var plain = new PlainWildcardControl { Value = 7 };
        Assert.True(context.TrySerialize(typeof(PlainWildcardControl), plain, out var bytes));
        Assert.True(context.TryDeserialize(typeof(PlainWildcardControl), bytes, out var result));
        Assert.Equal(7, Assert.IsType<PlainWildcardControl>(result).Value);
        Assert.True(ReflectionFastWrite.TrySerializeToBytes(plain, typeof(PlainWildcardControl), XmlSerializerOptions.Default, null, out var reflected));
        Assert.True(ReflectionFastRead.TryDeserializeSpan(reflected, typeof(PlainWildcardControl), XmlSerializerOptions.Default, null, out var parsed));
        Assert.Equal(7, Assert.IsType<PlainWildcardControl>(parsed).Value);
    }

    [Fact]
    public void A_closed_schema_cannot_silently_drop_open_content()
    {
        var context = new WildcardContext(new XmlSerializerOptions());
        foreach (var type in new[] { typeof(WildcardBox), typeof(WildcardItems), typeof(WildcardAttributes) })
        {
            var reflected = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)!;
            var generated = context.GetTypeInfo(type)!;
            Assert.Throws<NotSupportedException>(() => XmlSchemaProjection.Export(reflected, new()));
            Assert.Throws<NotSupportedException>(() => XmlSchemaProjection.Export(generated, new()));
        }
        var plain = context.GetTypeInfo(typeof(PlainWildcardControl))!;
        Assert.Contains("name=\"Value\"", XmlSchemaProjection.Export(plain, new()), StringComparison.Ordinal);
        var explicitInfo = plain.WithAnyElements(_ => throw new InvalidOperationException(), (_, _) => { });
        Assert.Throws<NotSupportedException>(() => XmlSchemaProjection.Export(explicitInfo, new()));
    }

    [Fact]
    public void Wildcard_contracts_cannot_become_polymorphic_in_either_order()
    {
        var resolver = ReflectionXmlTypeInfoResolver.Instance;
        XmlTypeInfo root = resolver.GetTypeInfo(typeof(OrdinaryRoot))!;
        XmlTypeInfo child = resolver.GetTypeInfo(typeof(OrdinaryChild))!;
        var polymorphic = root.WithDerivedTypes([new("child", child)]);
        Assert.Equal(typeof(OrdinaryChild), polymorphic.DerivedTypes!["child"].Type);
        Assert.Throws<InvalidOperationException>(() => polymorphic.WithAnyElements(_ => null, (_, _) => { }));
        var withAttributes = root.WithAnyAttributes(_ => null, (_, _) => { });
        Assert.Throws<NotSupportedException>(() => withAttributes.WithDerivedTypes([new("child", child)]));
        var childWithElements = child.WithAnyElements(_ => null, (_, _) => { });
        Assert.Throws<NotSupportedException>(() => root.WithDerivedTypes([new("child", childWithElements)]));
        Assert.Throws<NotSupportedException>(() => resolver.GetTypeInfo(typeof(AnnotatedWildcardRoot)));
        Assert.Throws<NotSupportedException>(() => resolver.GetTypeInfo(typeof(AnnotatedPlainRoot)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unwrapped_items_cannot_be_smuggled_back_as_wildcard_elements(bool generated)
    {
        const string xml = """<lines xmlns:d="urn:declared"><d:line>1</d:line><line>kept</line><d:line>2</d:line></lines>""";
        var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
        var context = new WildcardContext(new XmlSerializerOptions(options));
        WildcardLines Parse(string input) => generated
            ? XmlSerializer.Deserialize<WildcardLines>(input, context)!
            : XmlSerializer.Deserialize<WildcardLines>(input, options)!;
        string Serialize(WildcardLines value) => generated
            ? XmlSerializer.Serialize(value, context)
            : XmlSerializer.Serialize(value, options);
        var model = Parse(xml);
        var copy = Parse(Serialize(model));
        Assert.Equal(new[] { 1, 2 }, copy.Lines);
        Assert.Equal("", Assert.Single(copy.Unknown!).NamespaceUri);
        model.Unknown!.Add(new XmlElementNode("LINE", "urn:declared"));
        Assert.Throws<InvalidOperationException>(() => Serialize(model));
    }

    [Fact]
    public void Ambiguous_or_unsupported_reflection_contracts_fail()
    {
        Assert.Throws<InvalidOperationException>(() => XmlSerializer.Deserialize<WrongBucket>("<WrongBucket/>"));
        Assert.Throws<InvalidOperationException>(() => XmlSerializer.Deserialize<DuplicateBuckets>("<DuplicateBuckets/>"));
        Assert.Throws<InvalidOperationException>(() => XmlSerializer.Deserialize<MixedOverflow>("<MixedOverflow/>"));
        Assert.Throws<InvalidOperationException>(() => XmlSerializer.Deserialize<ConflictingMapping>("<ConflictingMapping/>"));
    }

    [Fact]
    public async Task A_cancelled_pipe_is_not_consumed_or_completed()
    {
        var pipe = PipeReader.Create(new ReadOnlySequence<byte>("<r/>"u8.ToArray()));
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                _ = await XmlSerializer.DeserializeAsync<WildcardBox>(pipe, new XmlSerializerOptions(), new CancellationToken(true));
            });
            Assert.NotNull(await XmlSerializer.DeserializeAsync<WildcardBox>(pipe));
        }
        finally { await pipe.CompleteAsync(); }
    }

    private static async Task<WildcardBox> Read(string text, XmlSerializerOptions options, WildcardContext? context, int route)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        try
        {
            if (route == 0)
                return (context is null ? XmlSerializer.Deserialize<WildcardBox>(bytes, options) :
                    XmlSerializer.Deserialize<WildcardBox>(bytes, context))!;
            if (route == 1)
            {
                using var stream = new MemoryStream(bytes, writable: false);
                return (context is null ? await XmlSerializer.DeserializeAsync<WildcardBox>(stream, options) :
                    await XmlSerializer.DeserializeAsync<WildcardBox>(stream, context))!;
            }
            var first = new Segment(bytes.AsMemory(0, 1));
            var last = first;
            for (int i = 1; i < bytes.Length; i++)
                last = last.Append(bytes.AsMemory(i, 1));
            var reader = PipeReader.Create(new ReadOnlySequence<byte>(first, 0, last, 1));
            try
            {
                return (context is null ? await XmlSerializer.DeserializeAsync<WildcardBox>(reader, options) :
                    await XmlSerializer.DeserializeAsync<WildcardBox>(reader, context))!;
            }
            finally { await reader.CompleteAsync(); }
        }
        finally { Array.Fill(bytes, (byte)'!'); }
    }

    private static async Task<string> Write(WildcardBox model, XmlSerializerOptions options, WildcardContext? context, int route)
    {
        if (route == 0)
            return Encoding.UTF8.GetString(context is null ? XmlSerializer.SerializeToUtf8Bytes(model, options) :
                XmlSerializer.SerializeToUtf8Bytes(model, context));
        using var stream = new MemoryStream();
        if (route == 1)
        {
            if (context is null) await XmlSerializer.SerializeAsync(stream, model, options);
            else await XmlSerializer.SerializeAsync(stream, model, context);
        }
        else
        {
            var writer = PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true));
            try
            {
                if (context is null) await XmlSerializer.SerializeAsync(writer, model, options);
                else await XmlSerializer.SerializeAsync(writer, model, context);
            }
            finally { await writer.CompleteAsync(); }
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        internal Segment(ReadOnlyMemory<byte> memory) => Memory = memory;
        internal Segment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new Segment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }

    public sealed class WrongBucket
    {
        [XmlAnyElement] public List<string>? Items { get; set; }
    }
    public class OrdinaryRoot { public int Id { get; set; } }
    public sealed class OrdinaryChild : OrdinaryRoot;

    [XmlDerivedType(typeof(AnnotatedChild), "child")]
    public class AnnotatedWildcardRoot
    {
        [XmlAnyElement] public List<XmlElementNode>? Other { get; set; }
    }
    public sealed class AnnotatedChild : AnnotatedWildcardRoot;

    [XmlDerivedType(typeof(AnnotatedWildcardChild), "child")]
    public class AnnotatedPlainRoot { public int Id { get; set; } }
    public sealed class AnnotatedWildcardChild : AnnotatedPlainRoot
    {
        [XmlAnyAttribute] public List<XmlAttributeNode>? Other { get; set; }
    }
    public sealed class DuplicateBuckets
    {
        [XmlAnyElement] public List<XmlElementNode>? First { get; set; }
        [XmlAnyElement] public List<XmlElementNode>? Second { get; set; }
    }
    public sealed class MixedOverflow
    {
        [XmlAnyAttribute] public List<XmlAttributeNode>? Named { get; set; }
        [XmlExtensionData] public Dictionary<string, string?>? Legacy { get; set; }
    }
    public sealed class ConflictingMapping
    {
        [XmlElement("item"), XmlAnyElement] public List<XmlElementNode>? Extras { get; set; }
    }
}

[XmlRoot("r")]
public sealed class WildcardBox
{
    [XmlAttribute("id")] public int Id { get; set; }
    [XmlElement("name")] public string? Name { get; set; }
    [XmlAnyElement] public List<XmlElementNode>? Others { get; set; }
    [XmlAnyAttribute] public List<XmlAttributeNode>? OtherAttributes { get; set; }
}

public sealed class PlainWildcardControl
{
    public int Value { get; set; }
}

[XmlSerializable(typeof(WildcardBox))]
[XmlSerializable(typeof(PlainWildcardControl))]
[XmlSerializable(typeof(WildcardWrapper))]
[XmlSerializable(typeof(WildcardLines))]
public partial class WildcardContext : XmlSerializerContext;

[XmlRoot("lines")]
public sealed class WildcardLines
{
    [XmlElement("line", Namespace = "urn:declared", IsUnwrapped = true)]
    public List<int>? Lines { get; set; }
    [XmlAnyElement] public List<XmlElementNode>? Unknown { get; set; }
}

[XmlRoot("wrapper")]
public sealed class WildcardWrapper
{
    [XmlElement("items")] public WildcardItems? Items { get; set; }
    [XmlElement("attrs")] public WildcardAttributes? Attributes { get; set; }
}

public sealed class WildcardItems
{
    [XmlAnyElement] public List<XmlElementNode>? Unknown { get; set; }
}

public sealed class WildcardAttributes
{
    [XmlAnyAttribute] public List<XmlAttributeNode>? Unknown { get; set; }
}
