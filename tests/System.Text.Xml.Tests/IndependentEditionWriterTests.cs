using System.Buffers;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

// Finite ordinary wire/edition witnesses, not full XML or Namespaces conformance.
// Native XML is an independent common-vocabulary oracle, not an edition selector.
public sealed class IndependentEditionWriterTests
{
    [Theory]
    [InlineData(Xml10Edition.Fourth, "Àname", true)]
    [InlineData(Xml10Edition.Fifth, "Àname", true)]
    [InlineData(Xml10Edition.Fourth, "\u037Fname", false)]
    [InlineData(Xml10Edition.Fifth, "\u037Fname", true)]
    [InlineData(Xml10Edition.Fourth, "\U00010000name", false)]
    [InlineData(Xml10Edition.Fifth, "\U00010000name", true)]
    public async Task Actual_token_and_stream_writers_select_names_in_every_name_position(
        Xml10Edition edition, string name, bool admitted)
    {
        // Element/attribute NCName, PI Name, and both halves of element/attribute QNames.
        for (int position = 0; position < 7; position++)
        {
            var bytes = new ArrayBufferWriter<byte>();
            var writer = Token(bytes, edition);
            using var stream = new MemoryStream();
            var asyncWriter = Streaming(stream, edition);
            if (!admitted)
            {
                Assert.Throws<ArgumentException>(() => WriteName(writer, position, name));
                await Assert.ThrowsAsync<ArgumentException>(() => WriteNameAsync(asyncWriter, position, name));
                continue;
            }
            WriteName(writer, position, name);
            writer.Complete();
            await WriteNameAsync(asyncWriter, position, name);
            await asyncWriter.CompleteAsync();
            Assert.Equal(Encoding.UTF8.GetBytes(NameWire(position, name)), bytes.WrittenSpan.ToArray());
            Assert.Equal(bytes.WrittenSpan.ToArray(), stream.ToArray());
            Assert.True(stream.CanWrite);
        }
    }

    [Theory]
    [InlineData(Xml10Edition.Fourth, "1.0", true)]
    [InlineData(Xml10Edition.Fifth, "1.0", true)]
    [InlineData(Xml10Edition.Fourth, "1.00", false)]
    [InlineData(Xml10Edition.Fifth, "1.00", true)]
    [InlineData(Xml10Edition.Fourth, "1.23", false)]
    [InlineData(Xml10Edition.Fifth, "1.23", true)]
    [InlineData(Xml10Edition.Fourth, "1.1", false)]
    [InlineData(Xml10Edition.Fifth, "1.1", true)]
    [InlineData(Xml10Edition.Fourth, "1.", false)]
    [InlineData(Xml10Edition.Fifth, "1.", false)]
    [InlineData(Xml10Edition.Fourth, "2.0", false)]
    [InlineData(Xml10Edition.Fifth, "2.0", false)]
    public async Task Production_26_VersionNum_is_selected_without_changing_XML_version_support(
        Xml10Edition edition, string version, bool admitted)
    {
        var bytes = new ArrayBufferWriter<byte>();
        var writer = Token(bytes, edition);
        using var stream = new MemoryStream();
        var asyncWriter = Streaming(stream, edition);
        if (!admitted)
        {
            Assert.Throws<ArgumentException>(() => writer.Xml10Declaration(version, true, false));
            await Assert.ThrowsAsync<ArgumentException>(() => asyncWriter.Xml10DeclarationAsync(version, true, false).AsTask());
            Assert.Empty(bytes.WrittenSpan.ToArray());
            Assert.Empty(stream.ToArray());
            return;
        }
        writer.Xml10Declaration(version, true, false);
        writer.StartElement("root"); writer.EndElement(); writer.Complete();
        await asyncWriter.Xml10DeclarationAsync(version, true, false);
        await asyncWriter.StartElementAsync("root"); await asyncWriter.EndElementAsync();
        await asyncWriter.CompleteAsync();
        byte[] expected = Encoding.UTF8.GetBytes($"<?xml version=\"{version}\" encoding=\"UTF-8\" standalone=\"no\"?><root/>");
        Assert.Equal(expected, bytes.WrittenSpan.ToArray());
        Assert.Equal(expected, stream.ToArray());
    }

    [Fact]
    public async Task Old_constructor_signatures_and_omitted_serializer_options_remain_Fifth()
    {
        const string name = "\u037Fname";
        for (int signature = 0; signature < 3; signature++)
        {
            var bytes = new ArrayBufferWriter<byte>();
            var writer = signature switch
            {
                0 => new Utf8XmlWriter(bytes, 8, 64, 8, 4096),
                1 => new Utf8XmlWriter(bytes, 8, 64, 8, 4096, true),
                _ => new Utf8XmlWriter(bytes, 8, 64, 8, 4096, true, true)
            };
            if (signature == 2) writer.XmlDeclaration(false, null);
            writer.StartElement(name); writer.EndElement(); writer.Complete();
            Assert.Equal((signature == 2 ? "<?xml version=\"1.0\"?>" : "") + $"<{name}/>", Encoding.UTF8.GetString(bytes.WrittenSpan));
        }
        using var stream = new MemoryStream();
        var oldStream = new Utf8XmlStreamWriter(stream, 8, 64, 8, 4096, 1024, true, true);
        await oldStream.XmlDeclarationAsync(false, null);
        await oldStream.StartElementAsync(name); await oldStream.EndElementAsync(); await oldStream.CompleteAsync();
        Assert.Equal($"<?xml version=\"1.0\"?><{name}/>", Encoding.UTF8.GetString(stream.ToArray()));
        Assert.Equal(Xml10Edition.Fifth, new XmlSerializerOptions().XmlEdition);
        Assert.Equal("<\u037Froot><value>7</value></\u037Froot>", S.Serialize(new IndependentEditionOnlyModel()));
    }

    [Theory]
    [InlineData(Xml10Edition.Fourth, 0)] [InlineData(Xml10Edition.Fifth, 0)]
    [InlineData(Xml10Edition.Fourth, 1)] [InlineData(Xml10Edition.Fifth, 1)]
    [InlineData(Xml10Edition.Fourth, 2)] [InlineData(Xml10Edition.Fifth, 2)]
    [InlineData(Xml10Edition.Fourth, 3)] [InlineData(Xml10Edition.Fifth, 3)]
    public async Task Common_legal_wire_is_exact_for_reflection_metadata_and_both_context_modes(Xml10Edition edition, int mode)
    {
        const string expected = "<wire><value>7</value><text>é &amp; &lt;</text></wire>";
        var value = new IndependentEditionWireModel { Value = 7, Text = "é & <" };
        var options = new XmlSerializerOptions { XmlEdition = edition };
        var info = WireInfo();
        XmlSerializerContext? context = mode switch
        {
            2 => new IndependentEditionDefaultContext(options),
            3 => new IndependentEditionMetadataContext(options),
            _ => null
        };
        if (context is not null)
        {
            Assert.Same(options, context.Options);
            info = Assert.IsType<XmlTypeInfo<IndependentEditionWireModel>>(context.GetTypeInfo(typeof(IndependentEditionWireModel)));
        }
        string text = mode == 0 ? S.Serialize(value, options) : context is not null ? S.Serialize(value, context) : S.Serialize(value, options, info);
        byte[] bytes = mode == 0 ? S.SerializeToUtf8Bytes(value, options) : context is not null ? S.SerializeToUtf8Bytes(value, context) : S.SerializeToUtf8Bytes(value, options, info);
        using var sync = new MemoryStream();
        if (mode == 0) S.Serialize(sync, value, options);
        else if (context is not null) S.Serialize(sync, value, context);
        else S.Serialize(sync, value, options, info);
        using var asyncOutput = new MemoryStream();
        if (mode == 0) await S.SerializeAsync(asyncOutput, value, options);
        else await S.SerializeAsync(asyncOutput, value, options, info);
        Assert.Equal(expected, text);
        Assert.Equal(Encoding.UTF8.GetBytes(expected), bytes);
        Assert.Equal(bytes, sync.ToArray()); Assert.Equal(bytes, asyncOutput.ToArray());
        Assert.True(sync.CanWrite); Assert.True(asyncOutput.CanWrite);
        AssertFrozen(options, edition);
        using var reader = XmlReader.Create(new StringReader(text));
        reader.MoveToContent(); Assert.Equal("wire", reader.LocalName);
        reader.ReadStartElement(); Assert.Equal(7, reader.ReadElementContentAsInt("value", ""));
        Assert.Equal(value.Text, reader.ReadElementContentAsString("text", ""));
        reader.ReadEndElement(); Assert.False(reader.Read());
    }

    [Theory]
    [InlineData(Xml10Edition.Fourth, 0)] [InlineData(Xml10Edition.Fifth, 0)]
    [InlineData(Xml10Edition.Fourth, 1)] [InlineData(Xml10Edition.Fifth, 1)]
    [InlineData(Xml10Edition.Fourth, 2)] [InlineData(Xml10Edition.Fifth, 2)]
    [InlineData(Xml10Edition.Fourth, 3)] [InlineData(Xml10Edition.Fifth, 3)]
    public async Task Fifth_only_member_is_selected_before_model_effects_on_all_owned_routes(Xml10Edition edition, int mode)
    {
        var options = new XmlSerializerOptions { XmlEdition = edition };
        XmlSerializerContext? context = mode switch
        {
            2 => new IndependentEditionDefaultContext(options),
            3 => new IndependentEditionMetadataContext(options),
            _ => null
        };
        var info = context is null
            ? new XmlTypeInfo<IndependentEditionObservedModel>("wire", null,
                [new XmlPropertyInfo("\u037Fvalue", typeof(int), o => ((IndependentEditionObservedModel)o).Value, null)], "",
                o => ((IXmlOnSerializing)o).OnSerializing(), o => ((IXmlOnSerialized)o).OnSerialized(), null, null)
            : Assert.IsType<XmlTypeInfo<IndependentEditionObservedModel>>(context.GetTypeInfo(typeof(IndependentEditionObservedModel)));
        for (int route = 0; route < 4; route++)
        {
            var value = new IndependentEditionObservedModel();
            using var output = new MemoryStream();
            async Task<string> Write()
            {
                if (route == 0) return mode == 0 ? S.Serialize(value, options) : context is not null ? S.Serialize(value, context) : S.Serialize(value, options, info);
                if (route == 1) return Encoding.UTF8.GetString(mode == 0 ? S.SerializeToUtf8Bytes(value, options) : context is not null ? S.SerializeToUtf8Bytes(value, context) : S.SerializeToUtf8Bytes(value, options, info));
                if (route == 2)
                {
                    if (mode == 0) S.Serialize(output, value, options);
                    else if (context is not null) S.Serialize(output, value, context);
                    else S.Serialize(output, value, options, info);
                }
                else if (mode == 0) await S.SerializeAsync(output, value, options);
                else await S.SerializeAsync(output, value, options, info);
                return Encoding.UTF8.GetString(output.ToArray());
            }
            if (edition == Xml10Edition.Fourth)
            {
                await Assert.ThrowsAsync<XmlProcessingException>(Write);
                Assert.Equal((0, 0, 0), (value.Getters, value.Before, value.After));
                // Synchronous owned writers may close a root already started before member admission.
            }
            else
            {
                Assert.Equal("<wire><\u037Fvalue>7</\u037Fvalue></wire>", await Write());
                Assert.Equal((1, 1, 1), (value.Getters, value.Before, value.After));
            }
            Assert.True(output.CanWrite);
            AssertFrozen(options, edition);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Selected_Fourth_contract_refusal_precedes_callbacks_and_getters(bool memberName)
    {
        int getters = 0, before = 0, after = 0;
        var info = new XmlTypeInfo<IndependentEditionWireModel>(memberName ? "wire" : "\u037Froot", null,
            [new XmlPropertyInfo(memberName ? "\u037Fvalue" : "value", typeof(int), _ => { getters++; return 7; }, null)], "",
            _ => before++, _ => after++, null, null);
        var value = new IndependentEditionWireModel();
        for (int route = 0; route < 4; route++)
        {
            var options = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
            using var output = new ObservedStream();
            if (route == 0) Assert.Throws<XmlProcessingException>(() => S.Serialize(value, options, info));
            else if (route == 1) Assert.Throws<XmlProcessingException>(() => S.SerializeToUtf8Bytes(value, options, info));
            else if (route == 2) Assert.Throws<XmlProcessingException>(() => S.Serialize(output, value, options, info));
            else await Assert.ThrowsAsync<XmlProcessingException>(() => S.SerializeAsync(output, value, options, info));
            Assert.Equal((0, 0, 0), (getters, before, after));
            // Contract refusal promises no model effects, not rollback of an already started root.
            Assert.True(output.CanWrite);
            AssertFrozen(options, Xml10Edition.Fourth);
        }
    }

    [Theory]
    [InlineData(Xml10Edition.Fourth, false)] [InlineData(Xml10Edition.Fifth, false)]
    [InlineData(Xml10Edition.Fourth, true)] [InlineData(Xml10Edition.Fifth, true)]
    public void Actual_direct_handler_honors_root_and_member_edition_before_invocation(Xml10Edition edition, bool memberName)
    {
        int handlers = 0;
        var model = new IndependentEditionHandlerModel();
        string root = memberName ? "wire" : "\u037Froot";
        string member = memberName ? "\u037Fvalue" : "value";
        var info = new XmlTypeInfo<IndependentEditionHandlerModel>(root, null,
            [new XmlPropertyInfo(member, typeof(int), o => ((IndependentEditionHandlerModel)o).Value, null)], "",
            (writer, value) =>
            {
                handlers++;
                writer.StartElement(root); writer.StartElement(member);
                writer.Text(value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)); writer.EndElement(); writer.EndElement();
            });
        var options = new XmlSerializerOptions { XmlEdition = edition };
        if (edition == Xml10Edition.Fourth)
        {
            Assert.Throws<XmlProcessingException>(() => S.SerializeToUtf8Bytes(model, options, info));
            Assert.Equal(0, handlers);
        }
        else
        {
            Assert.Equal($"<{root}><{member}>7</{member}></{root}>", Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(model, options, info)));
            Assert.Equal(1, handlers); // A fallback to ordinary metadata cannot satisfy this assertion.
        }
        Assert.Equal(edition == Xml10Edition.Fourth ? 0 : 1, model.Getters);
        AssertFrozen(options, edition);
    }

    [Fact]
    public async Task Fourth_converter_selected_native_routes_refuse_before_writer_or_model_effects()
    {
        int getters = 0, callbacks = 0;
        var converter = new UnrelatedConverter();
        var info = new XmlTypeInfo<IndependentEditionWireModel>("wire", null,
            [new XmlPropertyInfo("value", typeof(int), _ => { getters++; return 7; }, null)], "",
            _ => callbacks++, _ => callbacks++, null, null);
        for (int route = 0; route < 4; route++)
        {
            var options = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
            options.Converters.Add(converter);
            Assert.Same(converter, Assert.Single(options.Converters));
            using var output = new ObservedStream(asyncOnly: route == 3);
            var value = new IndependentEditionWireModel();
            getters = callbacks = 0;
            converter.Probes.Clear();
            const string wire = "<wire><value>7</value></wire>";
            // Historical identity retained; all four routes now use owned output.
            if (route == 0) Assert.Equal(wire, S.Serialize(value, options, info));
            else if (route == 1) Assert.Equal(Encoding.UTF8.GetBytes(wire), S.SerializeToUtf8Bytes(value, options, info));
            else if (route == 2)
            {
                S.Serialize(output, value, options, info);
                Assert.Equal(Encoding.UTF8.GetBytes(wire), output.ToArray());
            }
            else
            {
                await S.SerializeAsync(output, value, options, info);
                Assert.Equal(Encoding.UTF8.GetBytes(wire), output.ToArray());
                Assert.Equal((4, 1), (output.Writes, output.Flushes));
            }
            Assert.Equal((1, 2), (getters, callbacks));
            Assert.Equal(0, converter.Calls);
            // Ordinary resolution may query the factory, once per type in these fresh options;
            // no CreateConverter call is permitted for the unrelated registration.
            Assert.Equal(new[] { typeof(IndependentEditionWireModel), typeof(int) }, converter.Probes);
            if (route == 2)
            {
                Assert.True(output.Writes > 0);
                Assert.Equal(1, output.Flushes);
            }
            else if (route < 2)
            {
                Assert.Equal((0, 0), (output.Writes, output.Flushes));
                Assert.Empty(output.ToArray());
            }
            Assert.True(output.CanWrite);
            AssertFrozen(options, Xml10Edition.Fourth);
        }
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task Fourth_async_residual_native_contracts_remain_unsupported_without_effects(int residual)
    {
        int getters = 0, callbacks = 0;
        var property = new XmlPropertyInfo("text", typeof(string), _ => { getters++; return "ordinary"; }, null,
            kind: residual == 0 ? XmlMemberKind.Text : residual == 1 ? XmlMemberKind.Attribute : XmlMemberKind.Element);
        var info = new XmlTypeInfo<IndependentEditionWireModel>("wire", null, [property], residual == 2 ? "urn:wire" : "",
            _ => callbacks++, _ => callbacks++, null, null);
        var options = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        using var output = new ObservedStream(asyncOnly: true);
        await S.SerializeAsync(output, new IndependentEditionWireModel(), options, info);
        Assert.Equal((1, 2), (getters, callbacks));
        string wire = residual switch {
            0 => "<wire>ordinary</wire>",
            1 => "<wire text=\"ordinary\" />",
            _ => "<wire xmlns=\"urn:wire\"><text xmlns=\"\">ordinary</text></wire>"
        };
        Assert.Equal(Encoding.UTF8.GetBytes(wire), output.ToArray());
        Assert.Equal((residual == 0 ? 2 : residual == 1 ? 1 : 4, 1), (output.Writes, output.Flushes));
        Assert.True(output.CanWrite);
        AssertFrozen(options, Xml10Edition.Fourth);
    }

    [Theory]
    [InlineData(Xml10Edition.Fourth)] [InlineData(Xml10Edition.Fifth)]
    public void Ordinary_native_writer_bytes_are_readable_with_the_selected_owned_reader(Xml10Edition edition)
    {
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), OmitXmlDeclaration = true, CloseOutput = false }))
        {
            writer.WriteStartElement("wire");
            writer.WriteElementString("value", "7"); writer.WriteElementString("text", "é & <");
            writer.WriteEndElement();
        }
        Assert.Equal("<wire><value>7</value><text>é &amp; &lt;</text></wire>", Encoding.UTF8.GetString(stream.ToArray()));
        var options = new XmlSerializerOptions { XmlEdition = edition };
        var value = S.Deserialize<IndependentEditionWireModel>(stream.ToArray().AsSpan(), options);
        Assert.NotNull(value); Assert.Equal(7, value.Value); Assert.Equal("é & <", value.Text);
        AssertFrozen(options, edition);
    }

    private static Utf8XmlWriter Token(IBufferWriter<byte> bytes, Xml10Edition edition) => new(bytes, edition, 8, 64, 8, 4096, true, true);
    private static Utf8XmlStreamWriter Streaming(Stream stream, Xml10Edition edition) => new(stream, edition, 8, 64, 8, 4096, 1024, true, true);

    private static void WriteName(Utf8XmlWriter writer, int position, string name)
    {
        if (position == 2) writer.ProcessingInstruction(name, "ok");
        writer.StartElement(position == 0 ? name : position == 3 ? name + ":root" : position == 4 ? "p:" + name : "root");
        if (position is 3 or 5) writer.Attribute("xmlns:" + name, "urn:name");
        if (position is 4 or 6) writer.Attribute("xmlns:p", "urn:name");
        if (position is 1 or 5 or 6) writer.Attribute(position == 1 ? name : position == 5 ? name + ":value" : "p:" + name, "7");
        writer.EndElement();
    }

    private static async Task WriteNameAsync(Utf8XmlStreamWriter writer, int position, string name)
    {
        if (position == 2) await writer.ProcessingInstructionAsync(name, "ok");
        await writer.StartElementAsync(position == 0 ? name : position == 3 ? name + ":root" : position == 4 ? "p:" + name : "root");
        if (position is 3 or 5) await writer.AttributeAsync("xmlns:" + name, "urn:name");
        if (position is 4 or 6) await writer.AttributeAsync("xmlns:p", "urn:name");
        if (position is 1 or 5 or 6) await writer.AttributeAsync(position == 1 ? name : position == 5 ? name + ":value" : "p:" + name, "7");
        await writer.EndElementAsync();
    }

    private static string NameWire(int position, string name) => position switch
    {
        0 => $"<{name}/>",
        1 => $"<root {name}=\"7\"/>",
        2 => $"<?{name} ok?><root/>",
        3 => $"<{name}:root xmlns:{name}=\"urn:name\"/>",
        4 => $"<p:{name} xmlns:p=\"urn:name\"/>",
        5 => $"<root xmlns:{name}=\"urn:name\" {name}:value=\"7\"/>",
        _ => $"<root xmlns:p=\"urn:name\" p:{name}=\"7\"/>"
    };

    private static XmlTypeInfo<IndependentEditionWireModel> WireInfo() => new("wire", () => new(),
        [new XmlPropertyInfo("value", typeof(int), o => ((IndependentEditionWireModel)o).Value, (o, v) => ((IndependentEditionWireModel)o).Value = (int)v!),
         new XmlPropertyInfo("text", typeof(string), o => ((IndependentEditionWireModel)o).Text, (o, v) => ((IndependentEditionWireModel)o).Text = (string?)v)]);

    private static void AssertFrozen(XmlSerializerOptions options, Xml10Edition edition)
    {
        Assert.True(options.IsReadOnly); Assert.Equal(edition, options.XmlEdition);
        Assert.Throws<InvalidOperationException>(() => options.XmlEdition = edition == Xml10Edition.Fourth ? Xml10Edition.Fifth : Xml10Edition.Fourth);
    }

    private sealed class UnrelatedConverter : XmlConverterFactory
    {
        internal int Calls;
        internal readonly List<Type> Probes = [];
        public override bool CanConvert(Type type) { Probes.Add(type); return false; }
        public override XmlConverter CreateConverter(Type type, XmlSerializerOptions options) { Calls++; throw new InvalidOperationException("Unrelated factory called."); }
    }

    private sealed class ObservedStream(bool asyncOnly = false) : MemoryStream
    {
        internal int Writes, Flushes;
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (asyncOnly) throw new InvalidOperationException("Synchronous write is excluded.");
            Writes++; base.Write(buffer, offset, count);
        }
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (asyncOnly) throw new InvalidOperationException("Synchronous write is excluded.");
            Writes++; base.Write(buffer);
        }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            Writes++;
            // Call the non-virtual base byte[] implementation, not MemoryStream's
            // async/span bridge back into this stream's sync-rejection overrides.
            byte[] bytes = buffer.ToArray();
            base.Write(bytes, 0, bytes.Length);
            return ValueTask.CompletedTask;
        }
        public override void Flush()
        {
            if (asyncOnly) throw new InvalidOperationException("Synchronous flush is excluded.");
            Flushes++; base.Flush();
        }
        public override Task FlushAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Flushes++; return Task.CompletedTask;
        }
    }
}

[XmlRoot("wire")]
public sealed class IndependentEditionWireModel
{
    [XmlElement("value")] public int Value { get; set; }
    [XmlElement("text")] public string? Text { get; set; }
}

[XmlRoot("\u037Froot")]
public sealed class IndependentEditionOnlyModel
{
    [XmlElement("value")] public int Value { get; set; } = 7;
}

public sealed class IndependentEditionHandlerModel
{
    internal int Getters;
    public int Value { get { Getters++; return 7; } set { } }
}

[XmlRoot("wire")]
public sealed class IndependentEditionObservedModel : IXmlOnSerializing, IXmlOnSerialized
{
    internal int Getters, Before, After;
    [XmlElement("\u037Fvalue")] public int Value { get { Getters++; return 7; } set { } }
    void IXmlOnSerializing.OnSerializing() => Before++;
    void IXmlOnSerialized.OnSerialized() => After++;
}

[XmlSerializable(typeof(IndependentEditionWireModel))]
[XmlSerializable(typeof(IndependentEditionObservedModel))]
public partial class IndependentEditionDefaultContext : XmlSerializerContext;

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(IndependentEditionWireModel))]
[XmlSerializable(typeof(IndependentEditionObservedModel))]
public partial class IndependentEditionMetadataContext : XmlSerializerContext;
