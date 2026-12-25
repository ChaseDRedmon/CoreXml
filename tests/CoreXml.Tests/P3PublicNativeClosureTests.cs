using System.Text;
using CoreXml;
using CoreXml.Serialization.Metadata;
using System.Xml;
using Xunit;
using XmlTools.Shared.HistoricalNativeReader;
using S = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

// Finite ordinary-input public API witnesses. Source authoring is not an executed gate.
public sealed class P3PublicNativeClosureTests
{
    private const string Nil = " xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'";
    private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";

    [Theory]
    [InlineData("", true)]
    [InlineData(" \t\r\n", true)]
    [InlineData("&#32;&#9;&#13;&#10;", true)]
    [InlineData("\u00a0", false)]
    [InlineData("\u0085", false)]
    [InlineData("\u2003", false)]
    [InlineData("&#160;", false)]
    public async Task Nil_and_structural_content_use_XML_S_not_Unicode_whitespace(string content, bool accepted)
    {
        // Text, cached CDATA and reference text all reach the real serializer readers.
        foreach (string body in new[] { content, "<![CDATA[" + content + "]]>" })
        {
            bool isCdata = body.StartsWith("<![CDATA[", StringComparison.Ordinal);
            // XSD Part 1 §3.3.4 (#1327): xsi:nil="true" rejects all CDATA sections (even empty/whitespace).
            bool nilAccepted = accepted && !isCdata;
            bool structuralWhitespace = accepted && (!isCdata || !content.Contains('&'));
            string xml = "<String" + Nil + ">" + body + "<!--note--><?probe ok?></String>";
            foreach (bool bytes in new[] { false, true })
            {
                using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
                if (nilAccepted) Assert.Null(bytes ? S.Deserialize<string>(input) : S.Deserialize<string>(xml));
                else Assert.Throws<XmlProcessingException>(() => { if (bytes) S.Deserialize<string>(input); else S.Deserialize<string>(xml); });
                Assert.True(input.CanRead);
            }
            using var asyncInput = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            if (nilAccepted) Assert.Null(await S.DeserializeAsync<string>(asyncInput));
            else await Assert.ThrowsAsync<XmlProcessingException>(async () => { await S.DeserializeAsync<string>(asyncInput); });
            Assert.True(asyncInput.CanRead);

            string ordinary = "<Child>" + body + "<Name>ok</Name></Child>";
            foreach (bool generated in new[] { false, true })
            {
                if (structuralWhitespace)
                    Assert.Equal("ok", (generated ? S.Deserialize<Child>(ordinary, TestContext.Default) : S.Deserialize<Child>(ordinary))!.Name);
                else Assert.Throws<XmlProcessingException>(() => { if (generated) S.Deserialize<Child>(ordinary, TestContext.Default); else S.Deserialize<Child>(ordinary); });
            }
        }
    }

    [Fact]
    public async Task Multi_chunk_nil_and_mapped_text_preserve_node_and_item_boundaries()
    {
        string spaces = new(' ', 2300);
        string body = spaces + "&#9;\r\n <!--note--><?probe ok?>";
        string xml = "<String" + Nil + ">" + body + "</String>";
        Assert.Null(S.Deserialize<string>(xml));
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        Assert.Null(await S.DeserializeAsync<string>(input));
        Assert.True(input.CanRead);
        string list = "<List><Item" + Nil + ">" + body + "</Item><Item>next</Item></List>";
        Assert.Equal(new string?[] { null, "next" }, S.Deserialize<List<string?>>(list), StringComparer.Ordinal);
        using var listInput = new MemoryStream(Encoding.UTF8.GetBytes(list));
        var items = new List<string?>();
        await foreach (var item in S.DeserializeAsyncEnumerable<string>(listInput)) items.Add(item);
        Assert.Equal(new string?[] { null, "next" }, items, StringComparer.Ordinal);
        Assert.True(listInput.CanRead);

        // Multi-chunk nil containing a CDATA section is rejected across sync/async/enumerable (#1327).
        string cdataBody = spaces + "&#9;<![CDATA[\r\n ]]><!--note--><?probe ok?>";
        string cdataXml = "<String" + Nil + ">" + cdataBody + "</String>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(cdataXml));
        using var cdataInput = new MemoryStream(Encoding.UTF8.GetBytes(cdataXml));
        await Assert.ThrowsAsync<XmlProcessingException>(async () => { await S.DeserializeAsync<string>(cdataInput); });
        Assert.True(cdataInput.CanRead);

        string text = new('x', 2300);
        string mapped = "<TextRecord>" + text + "&#x10000;<![CDATA[\u00a0\u0085\u2003]]></TextRecord>";
        string expected = text + "\U00010000\u00a0\u0085\u2003";
        Assert.Equal(expected, S.Deserialize<TextRecord>(mapped)!.Value);
        Assert.Equal(expected, S.Deserialize<TextRecord>(mapped, TestContext.Default)!.Value);
        using var mappedInput = new MemoryStream(Encoding.UTF8.GetBytes(mapped));
        Assert.Equal(expected, S.Deserialize<TextRecord>(mappedInput)!.Value);
        Assert.True(mappedInput.CanRead);
        Assert.Equal("\u00a0\u0085\u2003", S.Deserialize<string>("<String>\u00a0\u0085\u2003</String>"));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>("<String" + Nil + "><child/></String>"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Public_reader_chunks_indexed_attributes_and_namespace_scopes_are_ordinary_native_behavior(bool cached)
    {
        string value = new string('x', 5000) + "\U00010000end";
        string xml = "<r xmlns='urn:root' xmlns:p='urn:outer' first='a' p:middle='b' last='c'>"
            + "<p:c xmlns:p='urn:child'>" + value + "</p:c><after/></r>";
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new StringReader(xml);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            var options = new XmlSerializerOptions();
            using (var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, options) : HistoricalNativeReaderFactory.CreateReader(text, options))
            {
                Assert.True(reader.CanReadValueChunk);
                Assert.True(reader.Read());
                Assert.Equal("urn:root", reader.NamespaceURI);
                Assert.Equal("urn:outer", reader.LookupNamespace("p"));
                var resolver = Assert.IsAssignableFrom<ICoreXmlNamespaceResolver>(reader);
                Assert.Equal("p", resolver.LookupPrefix("urn:outer"));
                Assert.Equal("urn:root", resolver.GetNamespacesInScope(CoreXmlNamespaceScope.All)[""]);
                foreach (var (index, name, attributeValue) in new[] { (2, "first", "a"), (3, "p:middle", "b"), (4, "last", "c") })
                {
                    reader.MoveToAttribute(index);
                    Assert.Equal(name, reader.Name);
                    Assert.Equal(attributeValue, reader.Value);
                    Assert.Throws<ArgumentOutOfRangeException>(() => reader.MoveToAttribute(reader.AttributeCount));
                    Assert.Equal(name, reader.Name);
                    Assert.True(reader.ReadAttributeValue());
                    Assert.Equal(attributeValue, reader.Value);
                    char[] attributeBuffer = new char[2];
                    Assert.Equal(1, reader.ReadValueChunk(attributeBuffer, 0, 2));
                    Assert.Equal(attributeValue, new string(attributeBuffer, 0, 1));
                    Assert.Equal(0, reader.ReadValueChunk(attributeBuffer, 0, 2));
                    Assert.True(reader.MoveToElement());
                }
                Assert.True(reader.Read());
                Assert.Equal("urn:child", reader.LookupNamespace("p"));
                Assert.True(reader.Read());
                Assert.Equal(CoreXmlNodeType.Text, reader.NodeType);
                if (cached) Assert.Equal(value, reader.Value);
                char[] buffer = new char[7];
                Assert.Throws<ArgumentOutOfRangeException>(() => reader.ReadValueChunk(buffer, 0, -1));
                Assert.Equal(0, reader.ReadValueChunk(buffer, 0, 0));
                var actual = new StringBuilder();
                int count;
                while ((count = reader.ReadValueChunk(buffer, 1, 5)) != 0) actual.Append(buffer, 1, count);
                Assert.Equal(value, actual.ToString());
                Assert.True(reader.Read());
                Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
                Assert.True(reader.Read());
                Assert.Equal("after", reader.LocalName);
                Assert.Equal("urn:outer", reader.LookupNamespace("p"));
                Assert.Equal("urn:root", reader.NamespaceURI);
                while (reader.Read()) { }
            }
            Assert.True(stream.CanRead);
            if (!bytes) Assert.Equal(-1, text.Peek());
        }
    }

    [Theory]
    [InlineData(false, "cancel")]
    [InlineData(true, "cancel")]
    [InlineData(false, "fault")]
    [InlineData(true, "fault")]
    [InlineData(false, "cancel-fault")]
    [InlineData(true, "cancel-fault")]
    public async Task Ordinary_nil_chunks_observe_cancellation_and_settled_transport_errors(bool cdata, string outcome)
    {
        string prefix = "<String" + Nil + ">" + (cdata ? "<![CDATA[" : "&#32;") + new string(' ', 12000);
        string suffix = " \t\r\n" + (cdata ? "]]>" : "") + "</String>";
        using var cancellation = new CancellationTokenSource();
        using var input = new NilChunkTransport(prefix, suffix);
        Task<string?> pending = S.DeserializeAsync<string>(input, cancellationToken: cancellation.Token).AsTask();
        try
        {
            await input.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal((long)Encoding.UTF8.GetByteCount(prefix), input.Position);
            Assert.Equal(1, input.Active);
            Assert.False(pending.IsCompleted);
            Assert.True(input.LastToken.CanBeCanceled);
            if (!string.Equals(outcome, "fault", StringComparison.Ordinal))
            {
                cancellation.Cancel();
                Assert.True(input.LastToken.IsCancellationRequested);
                Assert.False(pending.IsCompleted);
            }
            if (!string.Equals(outcome, "cancel", StringComparison.Ordinal)) input.Fault = new IOException("ordinary nil chunk transport");
        }
        finally
        {
            input.Release.TrySetResult();
            _ = pending.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            try { await pending.WaitAsync(TimeSpan.FromSeconds(10)); }
            catch when (pending.IsCompleted) { }
        }
        if (string.Equals(outcome, "cancel", StringComparison.Ordinal))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        else
            Assert.Same(input.Fault, await Assert.ThrowsAsync<IOException>(() => pending));
        Assert.Equal(0, input.Active);
        Assert.True(input.CanRead);
    }

    [Theory]
    [InlineData("<!ENTITY lt '&#38;#60;'>")]
    [InlineData("<!ENTITY lt '&#38;#x3c;'>")]
    [InlineData("<!ENTITY amp '&#38;#38;'>")]
    [InlineData("<!ENTITY gt '&#62;'>")]
    [InlineData("<!ENTITY gt '&#38;#x3E;'>")]
    [InlineData("<!ENTITY apos '&#39;'>")]
    [InlineData("<!ENTITY quot '&#34;'>")]
    public void Trusted_internal_predefined_declarations_preserve_builtin_output_and_literal_normalization(string declaration)
    {
        const string body = "<r a=\" A\tB\r\nC\rD &#9;&#10;&#13; &amp;&lt;&gt;&apos;&quot; \">"
            + "A\r\nB\rC &amp;&lt;&gt;&apos;&quot;<![CDATA[\r\nend\r]]></r>";
        var expected = (Attribute: " A B C D \t\n\r &<>'\" ", Text: "A\nB\nC &<>'\"\nend\n");
        string xml = "<!DOCTYPE r [" + declaration + "]>" + body;
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new StringReader(xml);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using var nativeText = new StringReader(xml);
            using var nativeStream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using var builtinText = new StringReader(body);
            using var builtinStream = new MemoryStream(Encoding.UTF8.GetBytes(body));
            var options = new XmlSerializerOptions { AllowDtd = true };
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null };
            using (var reader = bytes ? HistoricalNativeReaderFactory.CreateReader(stream, options) : HistoricalNativeReaderFactory.CreateReader(text, options))
            using (var native = bytes ? XmlReader.Create(nativeStream, settings) : XmlReader.Create(nativeText, settings))
            using (var builtin = bytes ? XmlReader.Create(builtinStream, settings) : XmlReader.Create(builtinText, settings))
            {
                Assert.Equal(expected, ReadLiteral(builtin));
                Assert.Equal(expected, ReadLiteral(native));
                Assert.Equal(expected, ReadCoreLiteral(reader));
            }
            Assert.True(stream.CanRead);
            if (!bytes) Assert.Equal(-1, text.Peek());
        }

        static (string? Attribute, string Text) ReadCoreLiteral(CoreXmlReader reader)
        {
            Assert.Equal(CoreXmlNodeType.Element, reader.MoveToContent());
            Assert.Equal("r", reader.Name);
            string? attribute = reader.GetAttribute("a");
            string text = reader.ReadElementContentAsString();
            Assert.False(reader.Read());
            return (attribute, text);
        }

        static (string? Attribute, string Text) ReadLiteral(XmlReader reader)
        {
            Assert.Equal(XmlNodeType.Element, reader.MoveToContent());
            Assert.Equal("r", reader.Name);
            string? attribute = reader.GetAttribute("a");
            string text = reader.ReadElementContentAsString();
            Assert.False(reader.Read());
            return (attribute, text);
        }
    }

    [Fact]
    public void Injected_native_reader_delegates_ordinary_namespace_resolver_queries_without_moving()
    {
        const string xml = "<r xmlns='urn:root' xmlns:p='urn:outer'><p:c xmlns:p='urn:child'/><p:after/></r>";
        using var source = new StringReader(xml);
        using var native = XmlReader.Create(source, new XmlReaderSettings { XmlResolver = null });
        using var reader = new FrameworkNativeReaderAdapter(new FrameworkNativeReaderGuard(native, 8));
        var resolver = Assert.IsAssignableFrom<IXmlNamespaceResolver>(reader);
        var direct = Assert.IsAssignableFrom<IXmlNamespaceResolver>(native);
        while (reader.Read())
        {
            var position = (reader.NodeType, reader.Name, reader.Depth, reader.ReadState);
            foreach (var scope in Enum.GetValues<XmlNamespaceScope>())
                Assert.Equal(direct.GetNamespacesInScope(scope).OrderBy(x => x.Key, StringComparer.Ordinal),
                    resolver.GetNamespacesInScope(scope).OrderBy(x => x.Key, StringComparer.Ordinal));
            string expected = string.Equals(reader.LocalName, "c", StringComparison.Ordinal) ? "urn:child" : "urn:outer";
            Assert.Equal(expected, resolver.LookupNamespace("p"));
            Assert.Equal("p", resolver.LookupPrefix(expected));
            Assert.Equal("urn:root", resolver.LookupNamespace(""));
            Assert.Null(resolver.LookupNamespace("missing"));
            Assert.Null(resolver.LookupPrefix("urn:missing"));
            Assert.Equal(position, (reader.NodeType, reader.Name, reader.Depth, reader.ReadState));
        }
    }

    // Like the existing async transport controls, the gate ignores cancellation until released.
    private sealed class NilChunkTransport(string prefix, string suffix)
        : MemoryStream(Encoding.UTF8.GetBytes(prefix + suffix), writable: false)
    {
        private readonly int boundary = Encoding.UTF8.GetByteCount(prefix);
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal IOException? Fault;
        internal int Active;
        internal CancellationToken LastToken { get; private set; }
        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("sync read");
        public override int Read(Span<byte> buffer) => throw new InvalidOperationException("sync read");
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Active++;
            LastToken = cancellationToken;
            try
            {
                if (Position >= boundary)
                {
                    Entered.TrySetResult();
                    await Release.Task.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
                    if (Fault is not null) throw Fault;
                }
                int count = Position < boundary ? Math.Min(buffer.Length, boundary - (int)Position) : buffer.Length;
                // Call the array overload directly: MemoryStream's Span overload
                // dispatches back to virtual Read for derived streams.
                byte[] bytes = new byte[count];
                int read = base.Read(bytes, 0, count);
                bytes.AsSpan(0, read).CopyTo(buffer.Span);
                return read;
            }
            finally { Active--; }
        }
    }

    private static XmlTypeInfo<AsyncStreamContractTests.Flat> Info(params XmlPropertyInfo[] properties) =>
        new("root", () => new AsyncStreamContractTests.Flat(), properties);

    [Fact]
    public async Task Declared_text_scalars_check_assignability_in_both_write_engines()
    {
        foreach (var (type, value, expected) in new (Type, object?, string)[]
        {
            (typeof(string), "text", "text"), (typeof(int), 12, "12"), (typeof(bool), true, "true"),
            (typeof(int?), 12, "12"), (typeof(bool?), false, "false"), (typeof(int?), null, "")
        })
        {
            var info = Info(new XmlPropertyInfo("text", type, _ => value, null, XmlMemberKind.Text));
            var options = new XmlSerializerOptions();
            string wire = S.Serialize(new AsyncStreamContractTests.Flat(), options, info);
            using var output = new MemoryStream();
            await S.SerializeAsync(output, new AsyncStreamContractTests.Flat(), options, info);
            Assert.Equal(wire, Encoding.UTF8.GetString(output.ToArray()));
            using var reader = options.CreateReader(new StringReader(wire));
            reader.MoveToContent();
            Assert.Equal(expected, reader.ReadElementContentAsString());
            Assert.True(output.CanWrite);
        }
        var wrong = Info(new XmlPropertyInfo("text", typeof(int), _ => "12", null, XmlMemberKind.Text));
        Assert.Throws<ArgumentException>(() => S.Serialize(new AsyncStreamContractTests.Flat(), new XmlSerializerOptions(), wrong));
        using var failedOutput = new MemoryStream();
        await Assert.ThrowsAsync<ArgumentException>(() => S.SerializeAsync(failedOutput, new AsyncStreamContractTests.Flat(), new XmlSerializerOptions(), wrong));
        Assert.True(failedOutput.CanWrite);
    }

    [Fact]
    public async Task Suppressed_declared_text_does_not_format_and_getters_run_once()
    {
        foreach (bool required in new[] { false, true })
        foreach (bool asynchronous in new[] { false, true })
        {
            int gets = 0, predicates = 0;
            var info = Info(new XmlPropertyInfo("text", typeof(int), _ => { gets++; return "12"; }, null,
                XmlMemberKind.Text, "", required, 0, (_, _) => { predicates++; return false; }));
            var options = new XmlSerializerOptions();
            using var output = new MemoryStream();
            if (required)
            {
                if (asynchronous) await Assert.ThrowsAsync<XmlProcessingException>(() => S.SerializeAsync(output, new AsyncStreamContractTests.Flat(), options, info));
                else Assert.Throws<XmlProcessingException>(() => S.Serialize(new AsyncStreamContractTests.Flat(), options, info));
            }
            else if (asynchronous) await S.SerializeAsync(output, new AsyncStreamContractTests.Flat(), options, info);
            else Assert.Equal("<root />", S.Serialize(new AsyncStreamContractTests.Flat(), options, info));
            Assert.Equal(1, gets);
            Assert.Equal(1, predicates);
            Assert.True(output.CanWrite);
        }
        // Memory text is a synchronous contract only; the bounded async writer excludes it.
        var emptyMemory = Info(new XmlPropertyInfo("text", typeof(Memory<byte>?), _ => (Memory<byte>?)Memory<byte>.Empty, null, XmlMemberKind.Text));
        Assert.Throws<XmlProcessingException>(() => S.Serialize(new AsyncStreamContractTests.Flat(), new XmlSerializerOptions(), emptyMemory));
        var nullMemory = Info(new XmlPropertyInfo("text", typeof(Memory<byte>?), _ => null, null, XmlMemberKind.Text));
        Assert.Equal("<root />", S.Serialize(new AsyncStreamContractTests.Flat(), new XmlSerializerOptions(), nullMemory));
    }

    [Fact]
    public async Task Ordinary_space_and_xml_lang_are_not_xml_space_tokens()
    {
        var info = Info(new XmlPropertyInfo("space", typeof(string), _ => " ordinary ", null, XmlMemberKind.Attribute),
            new XmlPropertyInfo("lang", typeof(string), _ => "en-US", null, XmlMemberKind.Attribute, XmlNamespace));
        var options = new XmlSerializerOptions();
        string wire = S.Serialize(new AsyncStreamContractTests.Flat(), options, info);
        using var output = new MemoryStream();
        await S.SerializeAsync(output, new AsyncStreamContractTests.Flat(), options, info);
        Assert.Equal(wire, Encoding.UTF8.GetString(output.ToArray()));
        using var reader = options.CreateReader(new StringReader(wire));
        Assert.True(reader.Read());
        Assert.Equal(" ordinary ", reader.GetAttribute("space"));
        Assert.Equal("en-US", reader.XmlLang);
        Assert.Equal(CoreXmlSpace.None, reader.XmlSpace);
    }

    [Fact]
    public async Task Flat_layout_has_literal_wire_for_both_engines_and_xml_space_tokens()
    {
        foreach (string newline in new[] { "\n", "\r\n" })
        foreach (char indent in new[] { ' ', '\t' })
        foreach (int width in new[] { 0, 127 })
        foreach (string space in new[] { "default", "preserve" })
        {
            var info = Info(new XmlPropertyInfo("space", typeof(string), _ => " \t" + space + "\r\n", null, XmlMemberKind.Attribute, XmlNamespace),
                new XmlPropertyInfo("value", typeof(int), _ => 12, null));
            var options = new XmlSerializerOptions { WriteIndented = true, NewLine = newline, IndentCharacter = indent, IndentSize = width };
            string expected = "<root xml:space=\"" + space + "\">"
                + (string.Equals(space, "default", StringComparison.Ordinal) ? newline + new string(indent, width) : "") + "<value>12</value>"
                + (string.Equals(space, "default", StringComparison.Ordinal) ? newline : "") + "</root>";
            Assert.Equal(expected, S.Serialize(new AsyncStreamContractTests.Flat(), options, info));
            using var output = new MemoryStream();
            await S.SerializeAsync(output, new AsyncStreamContractTests.Flat(), options, info);
            Assert.Equal(expected, Encoding.UTF8.GetString(output.ToArray()));
            Assert.True(output.CanWrite);
            using var reader = options.CreateReader(new StringReader(expected));
            Assert.True(reader.Read());
            Assert.Equal(string.Equals(space, "default", StringComparison.Ordinal) ? CoreXmlSpace.Default : CoreXmlSpace.Preserve, reader.XmlSpace);
        }
    }

    [Theory]
    [InlineData("\u00a0preserve")]
    [InlineData("DEFAULT")]
    public async Task Invalid_xml_space_has_a_fixed_non_value_bearing_error(string space)
    {
        var info = Info(new XmlPropertyInfo("space", typeof(string), _ => space, null, XmlMemberKind.Attribute, XmlNamespace));
        const string expected = "xml:space must be 'default' or 'preserve'.";
        Assert.Equal(expected, Assert.Throws<ArgumentException>(() => S.Serialize(new AsyncStreamContractTests.Flat(), new XmlSerializerOptions(), info)).Message);
        using var output = new MemoryStream();
        var failure = await Assert.ThrowsAsync<ArgumentException>(() => S.SerializeAsync(output, new AsyncStreamContractTests.Flat(), new XmlSerializerOptions(), info));
        Assert.Equal(expected, failure.Message);
        Assert.True(output.CanWrite);
    }

    [Theory]
    [InlineData("root")]
    [InlineData("é")]
    [InlineData("item_2")]
    public void Ordinary_names_round_trip_through_public_metadata_writer_and_reader(string name)
    {
        var info = new XmlTypeInfo<AsyncStreamContractTests.Flat>(name, () => new(), []);
        var options = new XmlSerializerOptions();
        string wire = S.Serialize(new AsyncStreamContractTests.Flat(), options, info);
        using var reader = options.CreateReader(new StringReader(wire));
        Assert.True(reader.Read());
        Assert.Equal(name, reader.Name);
        Assert.Equal("", reader.NamespaceURI);
        Assert.False(reader.Read());
        Assert.NotNull(S.Deserialize(wire, options, info));
    }
}
