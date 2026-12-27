using System.Text;
using CoreXml;
using CoreXml.Serialization.Metadata;
using System.Xml;
using XmlTools.Shared.HistoricalNativeReader;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Finite ordinary-input public API witnesses. Source authoring is not an executed gate.
public sealed class P3PublicNativeClosureTests
{
    private const string Nil = " xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'";
    private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";
    [TestCase("",true)]
    [TestCase(" \t\r\n",true)]
    [TestCase("&#32;&#9;&#13;&#10;",true)]
    [TestCase("\u00a0",false)]
    [TestCase("\u0085",false)]
    [TestCase("\u2003",false)]
    [TestCase("&#160;",false)]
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
                if (nilAccepted) (bytes ? S.Deserialize<string>(input) : S.Deserialize<string>(xml)).ShouldBeNull();
                else ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { if (bytes) S.Deserialize<string>(input); else S.Deserialize<string>(xml); });
                input.CanRead.ShouldBeTrue();
            }
            using var asyncInput = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            if (nilAccepted) (await S.DeserializeAsync<string>(asyncInput)).ShouldBeNull();
            else await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => { await S.DeserializeAsync<string>(asyncInput); });
            asyncInput.CanRead.ShouldBeTrue();

            string ordinary = "<Child>" + body + "<Name>ok</Name></Child>";
            foreach (bool generated in new[] { false, true })
            {
                if (structuralWhitespace)
                    (generated ? S.Deserialize<Child>(ordinary, TestContext.Default) : S.Deserialize<Child>(ordinary))!.Name.ShouldBe("ok");
                else ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { if (generated) S.Deserialize<Child>(ordinary, TestContext.Default); else S.Deserialize<Child>(ordinary); });
            }
        }
    }

    [Test]
    public async Task Multi_chunk_nil_and_mapped_text_preserve_node_and_item_boundaries()
    {
        string spaces = new(' ', 2300);
        string body = spaces + "&#9;\r\n <!--note--><?probe ok?>";
        string xml = "<String" + Nil + ">" + body + "</String>";
        S.Deserialize<string>(xml).ShouldBeNull();
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        (await S.DeserializeAsync<string>(input)).ShouldBeNull();
        input.CanRead.ShouldBeTrue();
        string list = "<List><Item" + Nil + ">" + body + "</Item><Item>next</Item></List>";
        NUnit.Framework.Assert.That(S.Deserialize<List<string?>>(list), Is.EqualTo(new string?[] { null, "next" }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
        using var listInput = new MemoryStream(Encoding.UTF8.GetBytes(list));
        var items = new List<string?>();
        await foreach (var item in S.DeserializeAsyncEnumerable<string>(listInput)) items.Add(item);
        NUnit.Framework.Assert.That(items, Is.EqualTo(new string?[] { null, "next" }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
        listInput.CanRead.ShouldBeTrue();

        // Multi-chunk nil containing a CDATA section is rejected across sync/async/enumerable (#1327).
        string cdataBody = spaces + "&#9;<![CDATA[\r\n ]]><!--note--><?probe ok?>";
        string cdataXml = "<String" + Nil + ">" + cdataBody + "</String>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(cdataXml));
        using var cdataInput = new MemoryStream(Encoding.UTF8.GetBytes(cdataXml));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => { await S.DeserializeAsync<string>(cdataInput); });
        cdataInput.CanRead.ShouldBeTrue();

        string text = new('x', 2300);
        string mapped = "<TextRecord>" + text + "&#x10000;<![CDATA[\u00a0\u0085\u2003]]></TextRecord>";
        string expected = text + "\U00010000\u00a0\u0085\u2003";
        S.Deserialize<TextRecord>(mapped)!.Value.ShouldBe(expected);
        S.Deserialize<TextRecord>(mapped, TestContext.Default)!.Value.ShouldBe(expected);
        using var mappedInput = new MemoryStream(Encoding.UTF8.GetBytes(mapped));
        S.Deserialize<TextRecord>(mappedInput)!.Value.ShouldBe(expected);
        mappedInput.CanRead.ShouldBeTrue();
        S.Deserialize<string>("<String>\u00a0\u0085\u2003</String>").ShouldBe("\u00a0\u0085\u2003");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>("<String" + Nil + "><child/></String>"));
    }
    [TestCase(false)]
    [TestCase(true)]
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
                reader.CanReadValueChunk.ShouldBeTrue();
                reader.Read().ShouldBeTrue();
                reader.NamespaceURI.ShouldBe("urn:root");
                reader.LookupNamespace("p").ShouldBe("urn:outer");
                var resolver = reader.ShouldBeAssignableTo<ICoreXmlNamespaceResolver>();
                resolver.LookupPrefix("urn:outer").ShouldBe("p");
                resolver.GetNamespacesInScope(CoreXmlNamespaceScope.All)[""].ShouldBe("urn:root");
                foreach (var (index, name, attributeValue) in new[] { (2, "first", "a"), (3, "p:middle", "b"), (4, "last", "c") })
                {
                    reader.MoveToAttribute(index);
                    reader.Name.ShouldBe(name);
                    reader.Value.ShouldBe(attributeValue);
                    ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => reader.MoveToAttribute(reader.AttributeCount));
                    reader.Name.ShouldBe(name);
                    reader.ReadAttributeValue().ShouldBeTrue();
                    reader.Value.ShouldBe(attributeValue);
                    char[] attributeBuffer = new char[2];
                    reader.ReadValueChunk(attributeBuffer, 0, 2).ShouldBe(1);
                    new string(attributeBuffer, 0, 1).ShouldBe(attributeValue);
                    reader.ReadValueChunk(attributeBuffer, 0, 2).ShouldBe(0);
                    reader.MoveToElement().ShouldBeTrue();
                }
                reader.Read().ShouldBeTrue();
                reader.LookupNamespace("p").ShouldBe("urn:child");
                reader.Read().ShouldBeTrue();
                reader.NodeType.ShouldBe(CoreXmlNodeType.Text);
                if (cached) reader.Value.ShouldBe(value);
                char[] buffer = new char[7];
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => reader.ReadValueChunk(buffer, 0, -1));
                reader.ReadValueChunk(buffer, 0, 0).ShouldBe(0);
                var actual = new StringBuilder();
                int count;
                while ((count = reader.ReadValueChunk(buffer, 1, 5)) != 0) actual.Append(buffer, 1, count);
                actual.ToString().ShouldBe(value);
                reader.Read().ShouldBeTrue();
                reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
                reader.Read().ShouldBeTrue();
                reader.LocalName.ShouldBe("after");
                reader.LookupNamespace("p").ShouldBe("urn:outer");
                reader.NamespaceURI.ShouldBe("urn:root");
                while (reader.Read()) { }
            }
            stream.CanRead.ShouldBeTrue();
            if (!bytes) text.Peek().ShouldBe(-1);
        }
    }
    [TestCase(false,"cancel")]
    [TestCase(true,"cancel")]
    [TestCase(false,"fault")]
    [TestCase(true,"fault")]
    [TestCase(false,"cancel-fault")]
    [TestCase(true,"cancel-fault")]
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
            input.Position.ShouldBe((long)Encoding.UTF8.GetByteCount(prefix));
            input.Active.ShouldBe(1);
            pending.IsCompleted.ShouldBeFalse();
            input.LastToken.CanBeCanceled.ShouldBeTrue();
            if (!string.Equals(outcome, "fault", StringComparison.Ordinal))
            {
                cancellation.Cancel();
                input.LastToken.IsCancellationRequested.ShouldBeTrue();
                pending.IsCompleted.ShouldBeFalse();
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
            await Should.ThrowAsync<OperationCanceledException>(() => pending);
        else
            (await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() => pending)).ShouldBeSameAs(input.Fault);
        input.Active.ShouldBe(0);
        input.CanRead.ShouldBeTrue();
    }
    [TestCase("<!ENTITY lt '&#38;#60;'>")]
    [TestCase("<!ENTITY lt '&#38;#x3c;'>")]
    [TestCase("<!ENTITY amp '&#38;#38;'>")]
    [TestCase("<!ENTITY gt '&#62;'>")]
    [TestCase("<!ENTITY gt '&#38;#x3E;'>")]
    [TestCase("<!ENTITY apos '&#39;'>")]
    [TestCase("<!ENTITY quot '&#34;'>")]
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
                ReadLiteral(builtin).ShouldBe(expected);
                ReadLiteral(native).ShouldBe(expected);
                ReadCoreLiteral(reader).ShouldBe(expected);
            }
            stream.CanRead.ShouldBeTrue();
            if (!bytes) text.Peek().ShouldBe(-1);
        }

        static (string? Attribute, string Text) ReadCoreLiteral(CoreXmlReader reader)
        {
            reader.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            reader.Name.ShouldBe("r");
            string? attribute = reader.GetAttribute("a");
            string text = reader.ReadElementContentAsString();
            reader.Read().ShouldBeFalse();
            return (attribute, text);
        }

        static (string? Attribute, string Text) ReadLiteral(XmlReader reader)
        {
            reader.MoveToContent().ShouldBe(XmlNodeType.Element);
            reader.Name.ShouldBe("r");
            string? attribute = reader.GetAttribute("a");
            string text = reader.ReadElementContentAsString();
            reader.Read().ShouldBeFalse();
            return (attribute, text);
        }
    }

    [Test]
    public void Injected_native_reader_delegates_ordinary_namespace_resolver_queries_without_moving()
    {
        const string xml = "<r xmlns='urn:root' xmlns:p='urn:outer'><p:c xmlns:p='urn:child'/><p:after/></r>";
        using var source = new StringReader(xml);
        using var native = XmlReader.Create(source, new XmlReaderSettings { XmlResolver = null });
        using var reader = new FrameworkNativeReaderAdapter(new FrameworkNativeReaderGuard(native, 8));
        var resolver = reader.ShouldBeAssignableTo<IXmlNamespaceResolver>();
        var direct = native.ShouldBeAssignableTo<IXmlNamespaceResolver>();
        while (reader.Read())
        {
            var position = (reader.NodeType, reader.Name, reader.Depth, reader.ReadState);
            foreach (var scope in Enum.GetValues<XmlNamespaceScope>())
                resolver.GetNamespacesInScope(scope).OrderBy(x => x.Key, StringComparer.Ordinal).ShouldBe(direct.GetNamespacesInScope(scope).OrderBy(x => x.Key, StringComparer.Ordinal));
            string expected = string.Equals(reader.LocalName, "c", StringComparison.Ordinal) ? "urn:child" : "urn:outer";
            resolver.LookupNamespace("p").ShouldBe(expected);
            resolver.LookupPrefix(expected).ShouldBe("p");
            resolver.LookupNamespace("").ShouldBe("urn:root");
            resolver.LookupNamespace("missing").ShouldBeNull();
            resolver.LookupPrefix("urn:missing").ShouldBeNull();
            ((reader.NodeType, reader.Name, reader.Depth, reader.ReadState)).ShouldBe(position);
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

    [Test]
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
            Encoding.UTF8.GetString(output.ToArray()).ShouldBe(wire);
            using var reader = options.CreateReader(new StringReader(wire));
            reader.MoveToContent();
            reader.ReadElementContentAsString().ShouldBe(expected);
            output.CanWrite.ShouldBeTrue();
        }
        var wrong = Info(new XmlPropertyInfo("text", typeof(int), _ => "12", null, XmlMemberKind.Text));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.Serialize(new AsyncStreamContractTests.Flat(), new XmlSerializerOptions(), wrong));
        using var failedOutput = new MemoryStream();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentException>(() => S.SerializeAsync(failedOutput, new AsyncStreamContractTests.Flat(), new XmlSerializerOptions(), wrong));
        failedOutput.CanWrite.ShouldBeTrue();
    }

    [Test]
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
                if (asynchronous) await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => S.SerializeAsync(output, new AsyncStreamContractTests.Flat(), options, info));
                else ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(new AsyncStreamContractTests.Flat(), options, info));
            }
            else if (asynchronous) await S.SerializeAsync(output, new AsyncStreamContractTests.Flat(), options, info);
            else S.Serialize(new AsyncStreamContractTests.Flat(), options, info).ShouldBe("<root />");
            gets.ShouldBe(1);
            predicates.ShouldBe(1);
            output.CanWrite.ShouldBeTrue();
        }
        // Memory text is a synchronous contract only; the bounded async writer excludes it.
        var emptyMemory = Info(new XmlPropertyInfo("text", typeof(Memory<byte>?), _ => (Memory<byte>?)Memory<byte>.Empty, null, XmlMemberKind.Text));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(new AsyncStreamContractTests.Flat(), new XmlSerializerOptions(), emptyMemory));
        var nullMemory = Info(new XmlPropertyInfo("text", typeof(Memory<byte>?), _ => null, null, XmlMemberKind.Text));
        S.Serialize(new AsyncStreamContractTests.Flat(), new XmlSerializerOptions(), nullMemory).ShouldBe("<root />");
    }

    [Test]
    public async Task Ordinary_space_and_xml_lang_are_not_xml_space_tokens()
    {
        var info = Info(new XmlPropertyInfo("space", typeof(string), _ => " ordinary ", null, XmlMemberKind.Attribute),
            new XmlPropertyInfo("lang", typeof(string), _ => "en-US", null, XmlMemberKind.Attribute, XmlNamespace));
        var options = new XmlSerializerOptions();
        string wire = S.Serialize(new AsyncStreamContractTests.Flat(), options, info);
        using var output = new MemoryStream();
        await S.SerializeAsync(output, new AsyncStreamContractTests.Flat(), options, info);
        Encoding.UTF8.GetString(output.ToArray()).ShouldBe(wire);
        using var reader = options.CreateReader(new StringReader(wire));
        reader.Read().ShouldBeTrue();
        reader.GetAttribute("space").ShouldBe(" ordinary ");
        reader.XmlLang.ShouldBe("en-US");
        reader.XmlSpace.ShouldBe(CoreXmlSpace.None);
    }

    [Test]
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
            S.Serialize(new AsyncStreamContractTests.Flat(), options, info).ShouldBe(expected);
            using var output = new MemoryStream();
            await S.SerializeAsync(output, new AsyncStreamContractTests.Flat(), options, info);
            Encoding.UTF8.GetString(output.ToArray()).ShouldBe(expected);
            output.CanWrite.ShouldBeTrue();
            using var reader = options.CreateReader(new StringReader(expected));
            reader.Read().ShouldBeTrue();
            reader.XmlSpace.ShouldBe(string.Equals(space, "default", StringComparison.Ordinal) ? CoreXmlSpace.Default : CoreXmlSpace.Preserve);
        }
    }
    [TestCase("\u00a0preserve")]
    [TestCase("DEFAULT")]
    public async Task Invalid_xml_space_has_a_fixed_non_value_bearing_error(string space)
    {
        var info = Info(new XmlPropertyInfo("space", typeof(string), _ => space, null, XmlMemberKind.Attribute, XmlNamespace));
        const string expected = "xml:space must be 'default' or 'preserve'.";
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.Serialize(new AsyncStreamContractTests.Flat(), new XmlSerializerOptions(), info)).Message.ShouldBe(expected);
        using var output = new MemoryStream();
        var failure = await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentException>(() => S.SerializeAsync(output, new AsyncStreamContractTests.Flat(), new XmlSerializerOptions(), info));
        failure.Message.ShouldBe(expected);
        output.CanWrite.ShouldBeTrue();
    }
    [TestCase("root")]
    [TestCase("é")]
    [TestCase("item_2")]
    public void Ordinary_names_round_trip_through_public_metadata_writer_and_reader(string name)
    {
        var info = new XmlTypeInfo<AsyncStreamContractTests.Flat>(name, () => new(), []);
        var options = new XmlSerializerOptions();
        string wire = S.Serialize(new AsyncStreamContractTests.Flat(), options, info);
        using var reader = options.CreateReader(new StringReader(wire));
        reader.Read().ShouldBeTrue();
        reader.Name.ShouldBe(name);
        reader.NamespaceURI.ShouldBe("");
        reader.Read().ShouldBeFalse();
        S.Deserialize(wire, options, info).ShouldNotBeNull();
    }
}
