using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using CoreXml;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using W = CoreXml.Utf8XmlWriter;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Finite API checks only: not backend adoption, package verification or corpus execution.
public sealed class P3TokenClosureTests
{
    private static W Writer(IBufferWriter<byte> sink, bool ns = false, bool lexical = false, long quota = 65536) =>
        new(sink, 8, 64, 16, quota, ns, lexical);
    private static Utf8XmlStreamWriter StreamWriter(Stream sink, int stage = 16384, bool ns = false,
        bool lexical = false, long quota = 65536) => new(sink, 8, 64, 16, quota, stage, ns, lexical);
    [TestCase(false)]
    [TestCase(true)]
    public async Task Utf8_values_match_string_escaping_and_native_values(bool ns)
    {
        const string attribute = "\r\n\t<&\"'>é😀\uFEFF";
        string text = new string('x', 1022) + "😀\r<&>\uFEFF";
        var expected = new ArrayBufferWriter<byte>();
        var strings = Writer(expected, ns);
        strings.StartElement("r"); strings.Attribute("a", attribute);
        strings.Text(text); strings.Text("]]"); strings.Text(">"); strings.EndElement(); strings.Complete();
        var actual = new ArrayBufferWriter<byte>();
        var utf8 = Writer(actual, ns);
        utf8.StartElement("r"); utf8.AttributeUtf8("a", Encoding.UTF8.GetBytes(attribute));
        utf8.TextUtf8(Encoding.UTF8.GetBytes(text)); utf8.TextUtf8("]]"u8); utf8.TextUtf8(">"u8);
        utf8.EndElement(); utf8.Complete();
        actual.WrittenSpan.ToArray().ShouldBe(expected.WrittenSpan.ToArray());
        utf8.BytesWritten.ShouldBe((long)actual.WrittenCount);
        using var output = new MemoryStream();
        var asynchronous = StreamWriter(output, ns: ns);
        await asynchronous.StartElementAsync("r");
        await asynchronous.AttributeUtf8Async("a", Encoding.UTF8.GetBytes(attribute));
        await asynchronous.TextUtf8Async(Encoding.UTF8.GetBytes(text));
        await asynchronous.TextUtf8Async("]]"u8.ToArray()); await asynchronous.TextUtf8Async(">"u8.ToArray());
        await asynchronous.EndElementAsync(); await asynchronous.CompleteAsync();
        output.ToArray().ShouldBe(expected.WrittenSpan.ToArray());
        asynchronous.BytesWritten.ShouldBe(output.Length);
        asynchronous.CompletedWriteBytes.ShouldBe(output.Length);
        using var native = Native(output.ToArray());
        native.MoveToContent().ShouldBe(XmlNodeType.Element);
        native.GetAttribute("a").ShouldBe(attribute);
        native.ReadElementContentAsString().ShouldBe(text + "]]>");
        native.Read().ShouldBeFalse(); native.EOF.ShouldBeTrue();
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Invalid_utf8_values_do_not_commit_a_pending_namespace_tag(bool attribute)
    {
        foreach (byte[] value in new[] { new byte[] { 0xC0 }, new byte[] { 0xE2, 0x82 }, new byte[] { 0 } })
        {
            var sink = new ArrayBufferWriter<byte>();
            var writer = Writer(sink, ns: true);
            writer.StartElement("r");
            Should.Throw<ArgumentException>(() =>
            {
                if (attribute) writer.AttributeUtf8("a", value); else writer.TextUtf8(value);
            });
            writer.BytesWritten.ShouldBe(0L); sink.WrittenCount.ShouldBe(0);
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.EndElement());
        }
    }

    [Test]
    public async Task Text_range_ignores_outside_surrogates_but_not_split_pairs()
    {
        const string value = "\uD800é😀<&\r\uDC00";
        var sink = new ArrayBufferWriter<byte>();
        var writer = Writer(sink);
        writer.StartElement("r"); writer.Text(value, 1, value.Length - 2); writer.EndElement(); writer.Complete();
        byte[] expected = "<r>é😀&lt;&amp;&#xD;</r>"u8.ToArray();
        sink.WrittenSpan.ToArray().ShouldBe(expected);
        using var stream = new MemoryStream();
        var asyncWriter = StreamWriter(stream);
        await asyncWriter.StartElementAsync("r"); await asyncWriter.TextAsync(value, 1, value.Length - 2);
        await asyncWriter.EndElementAsync(); await asyncWriter.CompleteAsync();
        stream.ToArray().ShouldBe(expected);
        foreach ((int index, int count) in new[] { (-1, 1), (0, -1), (int.MaxValue, 1), (1, int.MaxValue) })
        {
            var invalid = Writer(new ArrayBufferWriter<byte>()); invalid.StartElement("r");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => invalid.Text(value, index, count));
        }
        foreach ((int index, int count) in new[] { (2, 1), (3, 1) })
        {
            var invalid = Writer(new ArrayBufferWriter<byte>()); invalid.StartElement("r");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => invalid.Text(value, index, count));
        }
    }
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(511)]
    [TestCase(512)]
    [TestCase(513)]
    [TestCase(767)]
    [TestCase(768)]
    [TestCase(769)]
    [TestCase(2047)]
    [TestCase(2048)]
    [TestCase(2049)]
    [TestCase(3071)]
    [TestCase(3072)]
    [TestCase(3073)]
    public async Task Binary_values_have_standard_encoding_across_internal_chunks(int length)
    {
        byte[] source = Enumerable.Range(0, length + 2).Select(i => (byte)(i % 256)).ToArray();
        byte[] value = source.AsSpan(1, length).ToArray();
        foreach (bool base64 in new[] { false, true })
        {
            string encoded = base64 ? Convert.ToBase64String(value) : Convert.ToHexString(value);
            byte[] expected = Encoding.UTF8.GetBytes("<r>" + encoded + "</r>");
            var sink = new ArrayBufferWriter<byte>(); var writer = Writer(sink);
            writer.StartElement("r");
            if (base64) writer.Base64Value(source.AsSpan(1, length)); else writer.BinHex(source.AsSpan(1, length));
            writer.EndElement(); writer.Complete();
            sink.WrittenSpan.ToArray().ShouldBe(expected);
            writer.BytesWritten.ShouldBe((long)expected.Length);
            using var stream = new MemoryStream(); var asynchronous = StreamWriter(stream);
            await asynchronous.StartElementAsync("r");
            if (base64) await asynchronous.Base64ValueAsync(source.AsMemory(1, length));
            else await asynchronous.BinHexAsync(source.AsMemory(1, length));
            await asynchronous.EndElementAsync(); await asynchronous.CompleteAsync();
            stream.ToArray().ShouldBe(expected);
            asynchronous.CompletedWriteBytes.ShouldBe(stream.Length);
            using var native = Native(expected); native.MoveToContent();
            native.ReadElementContentAsString().ShouldBe(encoded); native.Read().ShouldBeFalse(); native.EOF.ShouldBeTrue();
        }
    }

    [Test]
    public async Task Core_base64_values_do_not_carry_between_calls_and_empty_values_seal_tags()
    {
        using var sink = new MemoryStream(); var writer = StreamWriter(sink);
        await writer.StartElementAsync("r");
        await writer.Base64ValueAsync(new byte[] { 1 }); await writer.Base64ValueAsync(new byte[] { 2, 3 });
        await writer.EndElementAsync(); await writer.CompleteAsync();
        sink.ToArray().ShouldBe("<r>AQ==AgM=</r>"u8.ToArray());
        foreach (bool base64 in new[] { false, true })
        {
            var buffer = new ArrayBufferWriter<byte>(); var empty = Writer(buffer); empty.StartElement("r");
            if (base64) empty.Base64Value([]); else empty.BinHex([]);
            empty.EndElement(); empty.Complete();
            buffer.WrittenSpan.ToArray().ShouldBe("<r></r>"u8.ToArray());
        }
    }
    [TestCase(false,3,1)]
    [TestCase(false,4,2)]
    [TestCase(false,5,2)]
    [TestCase(true,3,0)]
    [TestCase(true,4,3)]
    [TestCase(true,7,3)]
    [TestCase(true,8,6)]
    public async Task Binary_stage_capacity_checks_raw_length_before_borrowing_memory(bool base64, int capacity, int fits)
    {
        using var stream = new MemoryStream(); var writer = StreamWriter(stream, capacity);
        await writer.StartElementAsync("r"); await writer.TextAsync(""); // Exclude pending markup from the value stage.
        byte[] value = Enumerable.Range(0, fits).Select(i => (byte)i).ToArray();
        if (base64) await writer.Base64ValueAsync(value); else await writer.BinHexAsync(value);
        stream.Length.ShouldBe(3 + (base64 ? 4 * ((fits + 2) / 3) : 2 * fits));
        writer.BytesWritten.ShouldBe(stream.Length); writer.CompletedWriteBytes.ShouldBe(stream.Length);
        using var refusedStream = new MemoryStream(); var refused = StreamWriter(refusedStream, capacity);
        using var memory = new UnreadableMemory(fits + 1);
        // No element is open: the raw staging preflight must still win before GetSpan or model state.
        var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(async () =>
        {
            if (base64) await refused.Base64ValueAsync(memory.Borrowed); else await refused.BinHexAsync(memory.Borrowed);
        });
        error.Message.ShouldContain("staging budget",Shouldly.Case.Sensitive);
        memory.Reads.ShouldBe(0); refused.BytesWritten.ShouldBe(0L);
        refused.CompletedWriteBytes.ShouldBe(0L); refusedStream.ToArray().ShouldBeEmpty();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => refused.StartElementAsync("r").AsTask());
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task Utf8_stage_preflight_does_not_touch_oversized_memory(bool attribute)
    {
        using var stream = new MemoryStream(); var writer = StreamWriter(stream, 4);
        using var memory = new UnreadableMemory(5);
        var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(async () =>
        {
            if (attribute) await writer.AttributeUtf8Async("a", memory.Borrowed);
            else await writer.TextUtf8Async(memory.Borrowed);
        });
        error.Message.ShouldContain("staging budget",Shouldly.Case.Sensitive); memory.Reads.ShouldBe(0);
        writer.BytesWritten.ShouldBe(0L); writer.CompletedWriteBytes.ShouldBe(0L); stream.ToArray().ShouldBeEmpty();
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task Exact_raw_utf8_length_does_not_bypass_escaping_or_markup_budget(bool attribute)
    {
        using var stream = new MemoryStream(); var writer = StreamWriter(stream, 4);
        await writer.StartElementAsync("r");
        byte[] before = stream.ToArray(); long completed = writer.CompletedWriteBytes;
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(async () =>
        {
            if (attribute) await writer.AttributeUtf8Async("a", "&&&&"u8.ToArray());
            else await writer.TextUtf8Async("&&&&"u8.ToArray());
        });
        stream.ToArray().ShouldBe(before); writer.CompletedWriteBytes.ShouldBe(completed);
        (writer.BytesWritten >= completed).ShouldBeTrue(); // Private staging may have a partial model prefix.
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => writer.EndElementAsync().AsTask());
    }

    [Test]
    public async Task Exact_ascii_stage_succeeds_but_pending_markup_still_counts_for_binary()
    {
        using var stream = new MemoryStream(); var writer = StreamWriter(stream, 4);
        await writer.StartElementAsync("r"); await writer.TextAsync("");
        await writer.TextUtf8Async("abcd"u8.ToArray()); await writer.EndElementAsync(); await writer.CompleteAsync();
        stream.ToArray().ShouldBe("<r>abcd</r>"u8.ToArray());
        writer.BytesWritten.ShouldBe(stream.Length); writer.CompletedWriteBytes.ShouldBe(stream.Length);
        using var pending = new MemoryStream(); var binary = StreamWriter(pending, 4);
        await binary.StartElementAsync("r");
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => binary.Base64ValueAsync(new byte[] { 1, 2, 3 }).AsTask());
        pending.ToArray().ShouldBe("<r"u8.ToArray());
        binary.CompletedWriteBytes.ShouldBe(2L); binary.BytesWritten.ShouldBe(3L);
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task Completed_writes_exclude_pending_bytes_but_include_success_before_cancellation(bool cancelAfterWrite)
    {
        using var cancellation = new CancellationTokenSource();
        using var stream = new PendingWrite(cancelAfterWrite ? () => cancellation.Cancel() : () => { });
        var writer = StreamWriter(stream, 8);
        Task operation = writer.StartElementAsync("r", cancellation.Token).AsTask();
        try
        {
            await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            operation.IsCompleted.ShouldBeFalse(); writer.CompletedWriteBytes.ShouldBe(0L);
            using var canceled = new CancellationTokenSource(); canceled.Cancel();
            using var memory = new UnreadableMemory(9);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => writer.TextUtf8Async(memory.Borrowed, canceled.Token).AsTask());
            memory.Reads.ShouldBe(0); // Busy wins over pre-cancel and raw-length preflight.
        }
        finally
        {
            stream.Release.TrySetResult(true);
            try { await operation.WaitAsync(TimeSpan.FromSeconds(10)); }
            catch { } // Settle the finite transport before preserving the assertion or checking its result below.
        }
        if (cancelAfterWrite)
        {
            await Should.ThrowAsync<OperationCanceledException>(() => operation.WaitAsync(TimeSpan.FromSeconds(10)));
            await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => writer.EndElementAsync().AsTask());
            stream.ToArray().ShouldBe("<r"u8.ToArray());
            writer.BytesWritten.ShouldBe(2L); writer.CompletedWriteBytes.ShouldBe(2L);
        }
        else
        {
            await operation.WaitAsync(TimeSpan.FromSeconds(10));
            await writer.EndElementAsync(); await writer.CompleteAsync();
            stream.ToArray().ShouldBe("<r/>"u8.ToArray());
            writer.BytesWritten.ShouldBe(4L); writer.CompletedWriteBytes.ShouldBe(4L);
        }
    }

    [Test]
    public async Task Precancelled_utf8_operation_does_not_borrow_memory_or_emit_bytes()
    {
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        using var stream = new MemoryStream(); var writer = StreamWriter(stream, 4);
        using var memory = new UnreadableMemory(5);
        await Should.ThrowAsync<OperationCanceledException>(() => writer.TextUtf8Async(memory.Borrowed, cancellation.Token).AsTask());
        memory.Reads.ShouldBe(0); writer.BytesWritten.ShouldBe(0L); writer.CompletedWriteBytes.ShouldBe(0L);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => writer.StartElementAsync("r").AsTask());
        stream.ToArray().ShouldBeEmpty();
    }
    [TestCase(7,7,true)]
    [TestCase(6,7,false)]
    [TestCase(7,6,false)]
    public async Task Namespace_full_end_reserves_whole_wire_before_transport(int stage, int quota, bool fits)
    {
        using var stream = new MemoryStream(); var writer = StreamWriter(stream, stage, ns: true, quota: quota);
        await writer.StartElementAsync("r");
        stream.ToArray().ShouldBeEmpty(); writer.CompletedWriteBytes.ShouldBe(0L);
        if (fits)
        {
            await writer.FullEndElementAsync(); await writer.CompleteAsync();
            stream.ToArray().ShouldBe("<r></r>"u8.ToArray());
            writer.BytesWritten.ShouldBe(7L); writer.CompletedWriteBytes.ShouldBe(7L);
        }
        else
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => writer.FullEndElementAsync().AsTask());
            stream.ToArray().ShouldBeEmpty(); writer.BytesWritten.ShouldBe(0L); writer.CompletedWriteBytes.ShouldBe(0L);
        }
    }
    [TestCase("1.0")]
    [TestCase("1.00")]
    [TestCase("1.7")]
    [TestCase("1.1")]
    public async Task Preamble_version_and_document_whitespace_have_exact_wire_and_admitted_counts(string version)
    {
        string declaration = "<?xml version=\"" + version + "\" encoding=\"UTF-8\" standalone=\"no\"?>";
        byte[] expected = Encoding.UTF8.GetBytes("\uFEFF" + declaration + "\r\n<r></r>\t");
        var sink = new ArrayBufferWriter<byte>(); var sync = Writer(sink, lexical: true);
        sync.Utf8Preamble(); sync.Xml10Declaration(version, true, false); sync.DocumentWhitespace("\r\n");
        sync.StartElement("r"); sync.FullEndElement(); sync.DocumentWhitespace("\t"); sync.Complete();
        sink.WrittenSpan.ToArray().ShouldBe(expected);
        using var stream = new MemoryStream(); var writer = StreamWriter(stream, lexical: true);
        await writer.Utf8PreambleAsync(); await writer.Xml10DeclarationAsync(version, true, false);
        await writer.DocumentWhitespaceAsync("\r\n"); await writer.StartElementAsync("r");
        await writer.FullEndElementAsync(); await writer.DocumentWhitespaceAsync("\t"); await writer.CompleteAsync();
        stream.ToArray().ShouldBe(expected); writer.CompletedWriteBytes.ShouldBe(stream.Length);
        var reader = new Utf8XmlReader(expected, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions { Edition = Xml10Edition.Fifth }));
        var kinds = new List<XmlTokenType>();
        var wsValues = new List<string>();
        while (reader.Read())
        {
            kinds.Add(reader.TokenType);
            if (reader.TokenType == XmlTokenType.Whitespace)
                wsValues.Add(reader.GetString());
        }
        reader.BytesConsumed.ShouldBe(expected.Length);
        kinds.ShouldBe(new[] { XmlTokenType.XmlDeclaration, XmlTokenType.Whitespace, XmlTokenType.StartElement,
            XmlTokenType.EndElement, XmlTokenType.Whitespace });
        NUnit.Framework.Assert.That(wsValues, Is.EqualTo(new[] { "\n", "\t" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }
    [TestCase(2,false)]
    [TestCase(3,true)]
    public async Task Preamble_stage_boundary_and_repeated_operation_are_terminal(int stage, bool fits)
    {
        using var stream = new MemoryStream(); var writer = StreamWriter(stream, stage, lexical: true);
        if (!fits)
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => writer.Utf8PreambleAsync().AsTask());
            stream.ToArray().ShouldBeEmpty(); writer.CompletedWriteBytes.ShouldBe(0L);
        }
        else
        {
            await writer.Utf8PreambleAsync(); stream.ToArray().ShouldBe(new byte[] { 0xEF, 0xBB, 0xBF });
            writer.BytesWritten.ShouldBe(3L); writer.CompletedWriteBytes.ShouldBe(3L);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => writer.Utf8PreambleAsync().AsTask());
            stream.Length.ShouldBe(3L);
        }
    }

    [Test]
    public void Supplementary_names_and_nested_prefix_rebinding_restore_parent_identity()
    {
        var sink = new ArrayBufferWriter<byte>(); var writer = Writer(sink, ns: true);
        writer.StartElement("p:\U00010000"); writer.Attribute("xmlns:p", "u");
        writer.StartElement("p:c"); writer.Attribute("xmlns:p", "v"); writer.FullEndElement();
        writer.StartElement("p:d"); writer.EndElement(); writer.FullEndElement(); writer.Complete();
        byte[] expected = "<p:\U00010000 xmlns:p=\"u\"><p:c xmlns:p=\"v\"></p:c><p:d/></p:\U00010000>"u8.ToArray();
        sink.WrittenSpan.ToArray().ShouldBe(expected);
        var tokens = PullTokenTestHelper.ReadAll(expected);
        var elements = tokens.Where(t => t.Kind is PullTokenKind.StartElement or PullTokenKind.EndElement).ToArray();
        NUnit.Framework.Assert.That(elements.Select(t => t.Name), Is.EqualTo(new[] { "p:\U00010000", "p:c", "p:c", "p:d", "p:d", "p:\U00010000" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        NUnit.Framework.Assert.That(elements.Select(t => t.NamespaceUri), Is.EqualTo(new[] { "u", "v", "v", "u", "u", "u" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }

    [Test]
    public void Predefined_references_and_split_cdata_preserve_native_text_without_raw_markup()
    {
        var sink = new ArrayBufferWriter<byte>(); var writer = Writer(sink, lexical: true);
        writer.StartElement("r");
        foreach (string name in new[] { "lt", "gt", "amp", "apos", "quot" }) writer.PredefinedEntityReference(name);
        writer.CDataSections("x]]>y]]>z"); writer.EndElement(); writer.Complete();
        sink.WrittenSpan.ToArray().ShouldBe("<r>&lt;&gt;&amp;&apos;&quot;<![CDATA[x]]]]><![CDATA[>y]]]]><![CDATA[>z]]></r>"u8.ToArray());
        using var native = Native(sink.WrittenSpan.ToArray()); native.MoveToContent();
        native.ReadElementContentAsString().ShouldBe("<>&'\"x]]>y]]>z"); native.Read().ShouldBeFalse();
    }
    [TestCase("lt","&lt;","<")]
    [TestCase("gt","&gt;",">")]
    [TestCase("amp","&amp;","&")]
    [TestCase("apos","&apos;","'")]
    [TestCase("quot","&quot;","\"")]
    public async Task Each_predefined_reference_has_literal_wire_and_native_typed_readback(string name, string wire, string value)
    {
        byte[] expected = Encoding.UTF8.GetBytes("<r>" + wire + "</r>");
        foreach (bool ns in new[] { false, true })
        {
            var sink = new ArrayBufferWriter<byte>(); var writer = Writer(sink, ns, lexical: true);
            writer.StartElement("r"); writer.PredefinedEntityReference(name); writer.EndElement(); writer.Complete();
            sink.WrittenSpan.ToArray().ShouldBe(expected);
            using var stream = new MemoryStream(); var asynchronous = StreamWriter(stream, ns: ns, lexical: true);
            await asynchronous.StartElementAsync("r"); await asynchronous.PredefinedEntityReferenceAsync(name);
            await asynchronous.EndElementAsync(); await asynchronous.CompleteAsync();
            stream.ToArray().ShouldBe(expected); asynchronous.CompletedWriteBytes.ShouldBe(stream.Length);
            using var native = Native(stream.ToArray()); native.MoveToContent();
            native.ReadElementContentAs(typeof(string), null!).ShouldBeOfType<string>().ShouldBe(value);
            native.EOF.ShouldBeTrue();
        }
    }
    [TestCase("","<![CDATA[]]>")]
    [TestCase("a<&é","<![CDATA[a<&é]]>")]
    [TestCase("a]]>b]]>c","<![CDATA[a]]]]><![CDATA[>b]]]]><![CDATA[>c]]>")]
    public async Task Split_cdata_retains_lexical_sections_and_concatenated_content(string value, string wire)
    {
        byte[] expected = Encoding.UTF8.GetBytes("<r>" + wire + "</r>");
        var sink = new ArrayBufferWriter<byte>(); var writer = Writer(sink, lexical: true);
        writer.StartElement("r"); writer.CDataSections(value); writer.EndElement(); writer.Complete();
        sink.WrittenSpan.ToArray().ShouldBe(expected);
        using var stream = new MemoryStream(); var asynchronous = StreamWriter(stream, lexical: true);
        await asynchronous.StartElementAsync("r"); await asynchronous.CDataSectionsAsync(value);
        await asynchronous.EndElementAsync(); await asynchronous.CompleteAsync();
        stream.ToArray().ShouldBe(expected);
        var tokens = PullTokenTestHelper.ReadAll(expected, resolveNamespaces: false);
        tokens[0].Kind.ShouldBe(PullTokenKind.StartElement); tokens[^1].Kind.ShouldBe(PullTokenKind.EndElement);
        tokens[1..^1].ShouldAllMatch(token => token.Kind.ShouldBe(PullTokenKind.CData));
        string[] sections = string.Equals(value, "a]]>b]]>c", StringComparison.Ordinal) ? new[] { "a]]", ">b]]", ">c" } : new[] { value };
        NUnit.Framework.Assert.That(tokens[1..^1].Select(token => token.Value), Is.EqualTo(sections).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        using var native = Native(expected); native.MoveToContent();
        native.ReadElementContentAsString().ShouldBe(value); native.EOF.ShouldBeTrue();
    }

    [Test]
    public async Task Document_xml_s_is_literal_on_wire_and_normalized_only_when_preserved()
    {
        const string prolog = " \t\r\n\r", epilog = "\r\n\t ";
        byte[] expected = Encoding.UTF8.GetBytes(prolog + "<r/>" + epilog);
        var sink = new ArrayBufferWriter<byte>(); var writer = Writer(sink, lexical: true);
        writer.DocumentWhitespace(prolog); writer.StartElement("r"); writer.EndElement();
        writer.DocumentWhitespace(epilog); writer.Complete();
        sink.WrittenSpan.ToArray().ShouldBe(expected);
        using var output = new MemoryStream(); var asynchronous = StreamWriter(output, lexical: true);
        await asynchronous.DocumentWhitespaceAsync(prolog); await asynchronous.StartElementAsync("r");
        await asynchronous.EndElementAsync(); await asynchronous.DocumentWhitespaceAsync(epilog); await asynchronous.CompleteAsync();
        output.ToArray().ShouldBe(expected);

        var rKeep = new Utf8XmlReader(expected, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions { SkipWhitespace = false }));
        var kept = new List<(XmlTokenType Kind, string Value)>();
        while (rKeep.Read()) kept.Add((rKeep.TokenType, rKeep.TokenType == XmlTokenType.Whitespace ? rKeep.GetString() : ""));
        kept.Select(t => t.Kind).ShouldBe(new[] { XmlTokenType.Whitespace, XmlTokenType.StartElement, XmlTokenType.EndElement, XmlTokenType.Whitespace });
        kept[0].Value.ShouldBe(" \t\n\n"); kept[^1].Value.ShouldBe("\n\t ");
        rKeep.BytesConsumed.ShouldBe(expected.Length);

        var rSkip = new Utf8XmlReader(expected, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions { SkipWhitespace = true }));
        var skipped = new List<XmlTokenType>();
        while (rSkip.Read()) skipped.Add(rSkip.TokenType);
        skipped.ShouldBe(new[] { XmlTokenType.StartElement, XmlTokenType.EndElement });
    }

    private static XmlReader Native(byte[] bytes) => XmlReader.Create(new MemoryStream(bytes, writable: false),
        new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CloseInput = true });

    private sealed class UnreadableMemory(int length) : MemoryManager<byte>
    {
        public int Reads;
        public Memory<byte> Borrowed => CreateMemory(length);
        public override Span<byte> GetSpan() { Reads++; throw new InvalidOperationException("GetSpan must not run"); }
        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();
        public override void Unpin() { }
        protected override void Dispose(bool disposing) { }
    }

    private sealed class PendingWrite(Action afterWrite) : MemoryStream
    {
        public readonly TaskCompletionSource<bool> Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult(true);
            await Release.Task;
            base.Write(buffer.Span);
            afterWrite(); // A successful transport return must count even if it makes cancellation visible.
        }
    }
}
