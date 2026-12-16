using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal;
using System.Text.Xml.Nodes;
using System.Text.Xml.Schema;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Text.Xml.SourceGeneration;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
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
            Assert.True(options.GraphContainsUnionCache.TryGetValue(typeof(WildcardBox), out bool buffered) && !buffered);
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

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    public async Task Xsi_type_and_custom_discriminators_are_skipped_without_crashing_when_disabled(bool generated, int route)
    {
        // UseXsiTypeDiscriminator defaults to false; xsi:type on a wildcard element must not crash read.
        const string xsiInput = """<r xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:type="SomeType" id="7" extra="ok"><name>n</name></r>""";
        var defaultOptions = new XmlSerializerOptions();
        var defaultContext = generated ? new WildcardContext(defaultOptions) : null;
        var model = await Read(xsiInput, defaultOptions, defaultContext, route);
        Assert.Equal(7, model.Id);
        Assert.Equal("n", model.Name);
        Assert.Equal("ok", Assert.Single(model.OtherAttributes!).Value);

        // Configured custom TypeDiscriminatorAttribute is skipped on read and rejected on wildcard write.
        var customOptions = new XmlSerializerOptions { TypeDiscriminatorAttribute = new XmlExpandedName("kind", "urn:disc") };
        var customContext = generated ? new WildcardContext(customOptions) : null;
        const string customInput = """<r xmlns:d="urn:disc" d:kind="custom" extra="ok"><name>n</name></r>""";
        var customModel = await Read(customInput, customOptions, customContext, route);
        Assert.Equal("ok", Assert.Single(customModel.OtherAttributes!).Value);
        var smuggled = new WildcardBox { OtherAttributes = [new XmlAttributeNode("kind", "custom", "urn:disc", "d")] };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Write(smuggled, customOptions, customContext, route));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Declared_namespaced_attribute_does_not_collide_with_p1_wildcard_prefix_or_qname(bool generated)
    {
        var options = new XmlSerializerOptions();
        var context = generated ? new WildcardContext(options) : null;
        const string xml = """<p1box xmlns:d="urn:decl" xmlns:p1="urn:wild" d:declared="1" p1:extra="2" flag="p1:Code"/>""";
        var model = context is not null
            ? XmlSerializer.Deserialize<DeclaredNsWildcardBox>(xml, context)!
            : XmlSerializer.Deserialize<DeclaredNsWildcardBox>(xml, options)!;
        Assert.Equal("1", model.Declared);
        Assert.Equal(2, model.Extra!.Count);

        foreach (bool streaming in new[] { false, true })
        {
            string wire;
            if (!streaming)
            {
                wire = context is not null
                    ? XmlSerializer.Serialize(model, context)
                    : XmlSerializer.Serialize(model, options);
            }
            else
            {
                using var ms = new MemoryStream();
                if (context is not null) await XmlSerializer.SerializeAsync(ms, model, context);
                else await XmlSerializer.SerializeAsync(ms, model, options);
                wire = Encoding.UTF8.GetString(ms.ToArray());
            }
            XElement parsed = XElement.Parse(wire);
            Assert.Equal("1", parsed.Attribute(XName.Get("declared", "urn:decl"))!.Value);
            Assert.Equal("2", parsed.Attribute(XName.Get("extra", "urn:wild"))!.Value);
            Assert.Equal("p1:Code", parsed.Attribute("flag")!.Value);
            Assert.Equal("urn:wild", parsed.GetNamespaceOfPrefix("p1")!.NamespaceName);
        }
    }

    [Fact]
    public void Moving_captured_plain_attribute_does_not_leak_unrelated_ancestor_prefixes()
    {
        var source = XmlSerializer.Deserialize<WildcardBox>("""<r xmlns:u="urn:one" plain="hello"/>""")!;
        XmlAttributeNode plain = Assert.Single(source.OtherAttributes!);
        var target = new WildcardBox
        {
            OtherAttributes = [plain, new XmlAttributeNode("k", "v", "urn:two", "u")]
        };
        XElement parsed = XElement.Parse(XmlSerializer.Serialize(target));
        Assert.Equal("hello", parsed.Attribute("plain")!.Value);
        Assert.Equal("v", parsed.Attribute(XName.Get("k", "urn:two"))!.Value);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    public async Task Filtered_any_element_buckets_route_validate_and_round_trip(bool generated, int route)
    {
        const string xml = """
            <envelope xmlns:h="urn:hdr" xmlns:m="urn:meta">
              <h:header id="1">first</h:header>
              <m:tag>t1</m:tag>
              <extra>catch</extra>
              <h:header id="2">second</h:header>
              <m:note>n1</m:note>
              <bodyText>hello</bodyText>
            </envelope>
            """;
        var options = new XmlSerializerOptions { WriteIndented = true };
        var context = generated ? new WildcardContext(options) : null;

        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        FilteredWildcardEnvelope model;
        if (route == 0)
        {
            model = (context is not null
                ? XmlSerializer.Deserialize<FilteredWildcardEnvelope>(bytes, context)
                : XmlSerializer.Deserialize<FilteredWildcardEnvelope>(bytes, options))!;
        }
        else if (route == 1)
        {
            using var ms = new MemoryStream(bytes, writable: false);
            model = (context is not null
                ? await XmlSerializer.DeserializeAsync<FilteredWildcardEnvelope>(ms, context)
                : await XmlSerializer.DeserializeAsync<FilteredWildcardEnvelope>(ms, options))!;
        }
        else
        {
            var first = new Segment(bytes.AsMemory(0, 1));
            var last = first;
            for (int i = 1; i < bytes.Length; i++) last = last.Append(bytes.AsMemory(i, 1));
            var pipe = PipeReader.Create(new ReadOnlySequence<byte>(first, 0, last, 1));
            try
            {
                model = (context is not null
                    ? await XmlSerializer.DeserializeAsync<FilteredWildcardEnvelope>(pipe, context)
                    : await XmlSerializer.DeserializeAsync<FilteredWildcardEnvelope>(pipe, options))!;
            }
            finally { await pipe.CompleteAsync(); }
        }

        Assert.Equal("hello", model.BodyText);
        Assert.Equal(2, model.Headers!.Count);
        Assert.Equal(["first", "second"], model.Headers.Select(h => h.GetInnerText()).ToArray());
        Assert.Equal(["tag", "note"], model.Meta!.Select(m => m.LocalName).ToArray());
        Assert.Equal("extra", Assert.Single(model.Rest!).LocalName);

        // Round-trip write preserves all buckets.
        string wire = context is not null
            ? XmlSerializer.Serialize(model, context)
            : XmlSerializer.Serialize(model, options);
        XElement copy = XElement.Parse(wire);
        Assert.Equal(2, copy.Elements(XName.Get("header", "urn:hdr")).Count());
        Assert.Single(copy.Elements(XName.Get("tag", "urn:meta")));
        Assert.Single(copy.Elements(XName.Get("note", "urn:meta")));
        Assert.Single(copy.Elements("extra"));

        // Putting a mismatched element into a filtered bucket must fail on write.
        model.Headers.Add(new XmlElementNode("wrong", "urn:hdr"));
        Assert.Throws<InvalidOperationException>(() =>
            context is not null ? XmlSerializer.Serialize(model, context) : XmlSerializer.Serialize(model, options));
    }

    [Fact]
    public void Reflection_rejects_nullable_element_type_and_propagates_setter_exceptions_directly()
    {
        Assert.Throws<InvalidOperationException>(() => XmlSerializer.Deserialize<NullableElementBucket>("<NullableElementBucket/>"));
        Assert.Throws<ArgumentException>(() => XmlSerializer.Deserialize<ThrowingWildcardSetter>("<ThrowingWildcardSetter><u/></ThrowingWildcardSetter>"));
    }

    [Fact]
    public void Strongly_typed_WithAnyElements_and_WithAnyAttributes_work()
    {
        var baseInfo = new XmlTypeInfo<ManualWildcardDto>("ManualWildcardDto", static () => new ManualWildcardDto(), []);
        Func<ManualWildcardDto, List<XmlElementNode>?> getSpecials = static x => x.Specials;
        Action<ManualWildcardDto, List<XmlElementNode>> setSpecials = static (x, v) => x.Specials = v;
        Func<ManualWildcardDto, List<XmlElementNode>?> getRest = static x => x.Rest;
        Action<ManualWildcardDto, List<XmlElementNode>> setRest = static (x, v) => x.Rest = v;

        XmlTypeInfo<ManualWildcardDto> info = baseInfo
            .WithAnyAttributes(static x => x.Attrs, static (x, v) => x.Attrs = v)
            .WithAnyElements("special", "urn:s", getSpecials, setSpecials)
            .WithAnyElements("note", "urn:s", getSpecials, setSpecials)
            .WithAnyElements(getRest, setRest);

        // Chaining filtered and catch-all on the same strongly-typed accessor pair must fail.
        Assert.Throws<InvalidOperationException>(() => info.WithAnyElements("extra", "urn:s", getRest, setRest));
        Assert.Throws<InvalidOperationException>(() => baseInfo
            .WithAnyElements("special", "urn:s", getSpecials, setSpecials)
            .WithAnyElements(getSpecials, setSpecials));

        var opts = new XmlSerializerOptions();
        var model = XmlSerializer.Deserialize(
            "<ManualWildcardDto k='1'><s:special xmlns:s='urn:s'>ok</s:special><s:note xmlns:s='urn:s'>two</s:note><other/></ManualWildcardDto>",
            opts, info)!;
        Assert.Equal("1", Assert.Single(model.Attrs!).Value);
        Assert.Equal(["special", "note"], model.Specials!.Select(e => e.LocalName).ToArray());
        Assert.Equal("other", Assert.Single(model.Rest!).LocalName);

        // Round-trip write must preserve merged bucket entries without throwing.
        string wire = XmlSerializer.Serialize(model, opts, info);
        XElement copy = XElement.Parse(wire);
        Assert.Single(copy.Elements(XName.Get("special", "urn:s")));
        Assert.Single(copy.Elements(XName.Get("note", "urn:s")));
        Assert.Single(copy.Elements("other"));
    }

    [Fact]
    public void Non_CoreUtf8XmlWriter_does_not_emit_duplicate_xmlns_for_wildcard_attributes()
    {
        WildcardBox box = XmlSerializer.Deserialize<WildcardBox>(Input)!;
        var sb = new StringBuilder();
        using (var inner = XmlWriter.Create(sb, new XmlWriterSettings { OmitXmlDeclaration = true }))
        using (var customWriter = new ForwardingCoreXmlWriter(inner))
        {
            XmlSerializer.Serialize(customWriter, box);
        }
        XElement parsed = XElement.Parse(sb.ToString());
        Assert.Equal("42", (string?)parsed.Attribute("id"));
        Assert.Equal("x&y", (string?)parsed.Attribute(Vendor + "id"));
        Assert.Equal("q:Code", (string?)parsed.Attribute("flag"));
        Assert.Equal("urn:codes", parsed.GetNamespaceOfPrefix("q")?.NamespaceName);
    }

    [Fact]
    public void Conflicting_QName_value_binding_with_current_start_tag_prefix_throws()
    {
        WildcardBox captured = XmlSerializer.Deserialize<WildcardBox>(
            "<r xmlns:p1='urn:codes' id='1' flag='p1:Code'/>")!;
        XmlTypeInfo<ManualWildcardUnion> unionInfo = XmlTypeInfo.CreateUnion(
            "Wrap",
            [new XmlUnionCaseInfo(typeof(WildcardBox), "Box")],
            static (t, v) => new ManualWildcardUnion((WildcardBox)v!),
            static u => (typeof(WildcardBox), u.Box),
            representation: XmlUnionRepresentation.DiscriminatorAttribute);
        var resolver = new StaticUnionResolver(unionInfo, new ReflectionXmlTypeInfoResolver());
        var opts = new XmlSerializerOptions { TypeInfoResolver = resolver };
        // DiscriminatorAttribute binds p1 to urn:system-text-xml:polymorphism:v1 on the start tag;
        // captured flag="p1:Code" requires p1 -> urn:codes and cannot be silently corrupted.
        Assert.Throws<InvalidOperationException>(() => XmlSerializer.Serialize(new ManualWildcardUnion(captured), opts));
    }

    [Fact]
    public void Reflection_rejects_static_wildcard_and_collection_subclass_wildcards()
    {
        Assert.Throws<InvalidOperationException>(() => XmlSerializer.Deserialize<StaticWildcardOwner>("<StaticWildcardOwner/>"));
        Assert.Throws<InvalidOperationException>(() => XmlSerializer.Deserialize<StaticAttrWildcardOwner>("<StaticAttrWildcardOwner/>"));
        var resolver = new ReflectionXmlTypeInfoResolver();
        Assert.Throws<InvalidOperationException>(() => resolver.GetTypeInfo(typeof(CollectionWildcardOwner)));
        var manualCollection = new XmlTypeInfo<CollectionWildcardOwner>("CollectionWildcardOwner", static () => new CollectionWildcardOwner(), []);
        Assert.Throws<InvalidOperationException>(() => manualCollection.WithAnyElements(static x => x.Extras, static (x, v) => x.Extras = v));
    }

    [Fact]
    public void ContainsQNamePrefixToken_ignores_non_QName_colons_and_URI_schemes()
    {
        Assert.False(XmlSerializer.ContainsQNamePrefixToken("http://example.com", "http"));
        Assert.False(XmlSerializer.ContainsQNamePrefixToken("q:", "q"));
        Assert.False(XmlSerializer.ContainsQNamePrefixToken("q:123", "q"));
        Assert.False(XmlSerializer.ContainsQNamePrefixToken("q::x", "q"));
        Assert.True(XmlSerializer.ContainsQNamePrefixToken("q:Code", "q"));
        Assert.True(XmlSerializer.ContainsQNamePrefixToken("a:One q:Two", "q"));

        // Moving href="http://example.com" from xmlns:http="urn:one" onto xmlns:http="urn:two" must not fail.
        WildcardBox fromOne = XmlSerializer.Deserialize<WildcardBox>(
            "<r xmlns:http='urn:one' href='http://example.com'/>")!;
        WildcardBox fromTwo = XmlSerializer.Deserialize<WildcardBox>(
            "<r xmlns:http='urn:two' code='http:Code'/>")!;
        fromTwo.OtherAttributes!.Add(fromOne.OtherAttributes!.Single());
        string wire = XmlSerializer.Serialize(fromTwo);
        XElement parsed = XElement.Parse(wire);
        Assert.Equal("http://example.com", (string?)parsed.Attribute("href"));
        Assert.Equal("http:Code", (string?)parsed.Attribute("code"));
        Assert.Equal("urn:two", parsed.GetNamespaceOfPrefix("http")?.NamespaceName);
    }

    [Theory]
    [InlineData("[XmlAnyElement(\"123bad\")] public List<XmlElementNode>? X { get; set; }")]
    [InlineData("[XmlAnyElement(\"bad\", \"urn:\\0bad\")] public List<XmlElementNode>? X { get; set; }")]
    [InlineData("[XmlElement(\"hdr\", Namespace = \"urn:h\")] public string? H { get; set; } [XmlAnyElement(\"hdr\", \"urn:h\")] public List<XmlElementNode>? X { get; set; }")]
    [InlineData("public static List<XmlElementNode>? S { get; set; }")]
    public void Source_generator_reports_diagnostic_for_invalid_wildcard_filters_and_collisions(string memberDecl)
    {
        string body = memberDecl.Contains("static", StringComparison.Ordinal)
            ? "[XmlAnyElement] " + memberDecl
            : memberDecl;
        string source = $$"""
            using System.Collections.Generic;
            using System.Text.Xml.Nodes;
            using System.Text.Xml.Serialization;
            public sealed class BadWildcardModel { {{body}} }
            [XmlSerializable(typeof(BadWildcardModel))]
            public partial class BadWildcardCtx : XmlSerializerContext;
            """;
        var (_, run) = RunWildcardGenerator(source);
        Assert.Contains(run.Diagnostics, d => d.Id.StartsWith("STX", StringComparison.Ordinal));
    }

    [Fact]
    public void Source_generator_rejects_collection_subclass_wildcard_and_casts_inherited_wildcard_to_model_type()
    {
        const string badCollection = """
            using System.Collections.Generic;
            using System.Text.Xml.Nodes;
            using System.Text.Xml.Serialization;
            public sealed class BadList : List<int>
            {
                [XmlAnyElement] public List<XmlElementNode>? Extras { get; set; }
            }
            [XmlSerializable(typeof(BadList))]
            public partial class BadListCtx : XmlSerializerContext;
            """;
        var (_, badRun) = RunWildcardGenerator(badCollection);
        Assert.Contains(badRun.Diagnostics, d => d.Id.StartsWith("STX", StringComparison.Ordinal));

        const string inheritedBase = """
            using System.Collections.Generic;
            using System.Text.Xml.Nodes;
            using System.Text.Xml.Serialization;
            public class WildcardHolderBase
            {
                [XmlAnyElement] public List<XmlElementNode>? Extras { get; set; }
            }
            public sealed class PublicDerived : WildcardHolderBase
            {
                public int Id { get; set; }
            }
            [XmlSerializable(typeof(PublicDerived))]
            public partial class DerivedWildcardCtx : XmlSerializerContext;
            """;
        var (output, okRun) = RunWildcardGenerator(inheritedBase);
        Assert.DoesNotContain(okRun.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
        using var pe = new MemoryStream();
        var emit = output.Emit(pe);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        // Generated code casts to PublicDerived, not WildcardHolderBase.
        string generated = string.Join("\n", okRun.GeneratedTrees.Select(t => t.ToString()));
        Assert.Contains("((global::PublicDerived)o).Extras", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("((global::WildcardHolderBase)o).Extras", generated, StringComparison.Ordinal);
    }

    private static readonly MetadataReference[] s_generatorReferences = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator)
        .Where(p => !string.Equals(p, typeof(XmlSerializerContext).Assembly.Location, StringComparison.Ordinal))
        .Select(p => MetadataReference.CreateFromFile(p))
        .Append(MetadataReference.CreateFromFile(typeof(XmlSerializerContext).Assembly.Location))
        .ToArray();

    private static (Compilation Output, GeneratorDriverRunResult Run) RunWildcardGenerator(string source)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Latest);
        var input = CSharpCompilation.Create(
            "WildcardGenProbe",
            [CSharpSyntaxTree.ParseText(source, parse)],
            s_generatorReferences,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parse);
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out Compilation output, out _);
        return (output, driver.GetRunResult());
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
    public sealed class NullableElementBucket
    {
        [XmlAnyElement] public List<XmlElementNode?>? Items { get; set; }
    }
    public sealed class ThrowingWildcardSetter
    {
        [XmlAnyElement]
        public List<XmlElementNode>? Items
        {
            get => null;
            set => throw new ArgumentException("direct setter failure", nameof(value));
        }
    }
    public sealed class ManualWildcardDto
    {
        public List<XmlAttributeNode>? Attrs { get; set; }
        public List<XmlElementNode>? Specials { get; set; }
        public List<XmlElementNode>? Rest { get; set; }
    }
    public sealed class StaticWildcardOwner
    {
        [XmlAnyElement] public static List<XmlElementNode>? Extras { get; set; }
    }
    public sealed class StaticAttrWildcardOwner
    {
        [XmlAnyAttribute] public static List<XmlAttributeNode>? Attrs { get; set; }
    }
    public sealed class CollectionWildcardOwner : List<int>
    {
        [XmlAnyElement] public List<XmlElementNode>? Extras { get; set; }
    }
    private sealed class ManualWildcardUnion(WildcardBox box)
    {
        public WildcardBox Box { get; } = box;
    }
    private sealed class StaticUnionResolver(XmlTypeInfo unionInfo, IXmlTypeInfoResolver inner) : IXmlTypeInfoResolver
    {
        public XmlTypeInfo? GetTypeInfo(Type type) =>
            type == typeof(ManualWildcardUnion) ? unionInfo : inner.GetTypeInfo(type);
    }
    private sealed class ForwardingCoreXmlWriter(XmlWriter inner) : CoreXmlWriter
    {
        public override CoreXmlWriteState WriteState => (CoreXmlWriteState)(int)inner.WriteState;
        public override void WriteStartDocument() => inner.WriteStartDocument();
        public override void WriteStartDocument(bool standalone) => inner.WriteStartDocument(standalone);
        public override void WriteEndDocument() => inner.WriteEndDocument();
        public override void WriteDocType(string name, string? pubid, string? sysid, string? subset) => inner.WriteDocType(name, pubid, sysid, subset);
        public override void WriteStartElement(string? prefix, string localName, string? ns) => inner.WriteStartElement(prefix, localName, ns);
        public override void WriteEndElement() => inner.WriteEndElement();
        public override void WriteFullEndElement() => inner.WriteFullEndElement();
        public override void WriteStartAttribute(string? prefix, string localName, string? ns) => inner.WriteStartAttribute(prefix, localName, ns);
        public override void WriteEndAttribute() => inner.WriteEndAttribute();
        public override void WriteCData(string? text) => inner.WriteCData(text);
        public override void WriteComment(string? text) => inner.WriteComment(text);
        public override void WriteProcessingInstruction(string name, string? text) => inner.WriteProcessingInstruction(name, text);
        public override void WriteEntityRef(string name) => inner.WriteEntityRef(name);
        public override void WriteCharEntity(char ch) => inner.WriteCharEntity(ch);
        public override void WriteWhitespace(string? ws) => inner.WriteWhitespace(ws);
        public override void WriteString(string? text) => inner.WriteString(text);
        public override void WriteSurrogateCharEntity(char lowChar, char highChar) => inner.WriteSurrogateCharEntity(lowChar, highChar);
        public override void WriteChars(char[] buffer, int index, int count) => inner.WriteChars(buffer, index, count);
        public override void WriteRaw(char[] buffer, int index, int count) => inner.WriteRaw(buffer, index, count);
        public override void WriteRaw(string data) => inner.WriteRaw(data);
        public override void WriteBase64(byte[] buffer, int index, int count) => inner.WriteBase64(buffer, index, count);
        public override void WriteBinHex(byte[] buffer, int index, int count) => inner.WriteBinHex(buffer, index, count);
        public override void WriteNmToken(string name) => inner.WriteNmToken(name);
        public override void WriteName(string name) => inner.WriteName(name);
        public override void WriteQualifiedName(string localName, string? ns) => inner.WriteQualifiedName(localName, ns);
        public override void Flush() => inner.Flush();
        public override string? LookupPrefix(string ns) => inner.LookupPrefix(ns);
    }
}

[XmlRoot("p1box")]
public sealed class DeclaredNsWildcardBox
{
    [XmlAttribute("declared", Namespace = "urn:decl")] public string? Declared { get; set; }
    [XmlAnyAttribute] public List<XmlAttributeNode>? Extra { get; set; }
}

[XmlRoot("envelope")]
public sealed class FilteredWildcardEnvelope
{
    [XmlElement("bodyText")] public string? BodyText { get; set; }
    [XmlAnyElement("header", "urn:hdr")] public List<XmlElementNode>? Headers { get; set; }
    [XmlAnyElement("tag", "urn:meta")]
    [XmlAnyElement("note", "urn:meta")]
    public List<XmlElementNode>? Meta { get; set; }
    [XmlAnyElement] public List<XmlElementNode>? Rest { get; set; }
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
[XmlSerializable(typeof(DeclaredNsWildcardBox))]
[XmlSerializable(typeof(FilteredWildcardEnvelope))]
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
