using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class AsyncStreamContractTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static Task Bounded(Task task) => task.WaitAsync(Limit);
    private static Task<T> Bounded<T>(Task<T> task) => task.WaitAsync(Limit);

    [Theory]
    [InlineData("<Int32>42</Int32><!--tail-->", 42)]
    [InlineData("<?xml version='1.0'?><!--head--><Int32> -7 </Int32><?tail ok?>", -7)]
    public async Task Scalar_reads_literal_bytes_asynchronously_to_eof(string xml, int expected)
    {
        using var stream = new Transport(xml, chunk: 1);
        Assert.Equal(expected, await Bounded(XmlSerializer.DeserializeAsync<int>(stream).AsTask()));
        Assert.True(stream.Reads > 1);
        Assert.True(stream.EofObserved);
        Assert.False(stream.Closed);
    }

    // The payload bytes and their expected characters are independent of the decoder under test.
    [Theory]
    [InlineData(Xml10Edition.Fourth, "ISO-8859-1", false)]
    [InlineData(Xml10Edition.Fourth, "LaTiN1", false)]
    [InlineData(Xml10Edition.Fourth, "Windows-1252", true)]
    [InlineData(Xml10Edition.Fourth, "CP1252", true)]
    [InlineData(Xml10Edition.Fifth, "ISO-8859-1", false)]
    [InlineData(Xml10Edition.Fifth, "LaTiN1", false)]
    [InlineData(Xml10Edition.Fifth, "Windows-1252", true)]
    [InlineData(Xml10Edition.Fifth, "CP1252", true)]
    public async Task Optional_document_byte_encodings_deliver_literal_text(Xml10Edition edition, string encoding, bool windows)
    {
        byte[] payload = windows ? [0x93, 0x80, 0x94] : [0xE9, 0x20, 0xF1];
        string expected = windows ? "\u201C\u20AC\u201D" : "\u00E9 \u00F1";
        byte[] bytes = [.. Encoding.ASCII.GetBytes($"<?xml version='1.0' encoding='{encoding}'?><String>"),
            .. payload, .. "</String>"u8.ToArray()];
        var options = new XmlSerializerOptions { XmlEdition = edition, AllowLatin1AndWindows1252 = true };
        var copy = new XmlSerializerOptions(options);
        Assert.True(copy.AllowLatin1AndWindows1252);
        Assert.False(new XmlSerializerOptions().AllowLatin1AndWindows1252);

        foreach (bool events in new[] { false, true })
        {
            using var input = new P3InternalDtdValidationTests.BorrowedStream(bytes, 1, seekable: false);
            using var reader = events ? copy.CreateEventReader(input) : copy.CreateReader(input);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.XmlDeclaration, reader.NodeType);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Element, reader.NodeType); Assert.Equal("String", reader.Name);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Text, reader.NodeType); Assert.Equal(expected, reader.Value);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
            Assert.False(reader.Read()); Assert.True(reader.EOF); Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
            reader.Close(); Assert.Equal(0, input.Disposals);
        }
        Assert.True(copy.IsReadOnly);
        Assert.Throws<InvalidOperationException>(() => copy.AllowLatin1AndWindows1252 = false);
        using var sync = new P3InternalDtdValidationTests.BorrowedStream(bytes);
        Assert.Equal(expected, XmlSerializer.Deserialize<string>(sync, copy));
        Assert.Equal(0, sync.Disposals);
        Assert.Equal(expected, XmlSerializer.Deserialize<string>(bytes.AsSpan(), copy));
        using var asyncInput = new Transport(chunk: 1, sourceBytes: bytes) { BlockRead = true };
        var pending = XmlSerializer.DeserializeAsync<string>(asyncInput, copy).AsTask();
        await Bounded(asyncInput.Entered.Task);
        Assert.False(pending.IsCompleted);
        asyncInput.Release.SetResult();
        Assert.Equal(expected, await Bounded(pending));
        Assert.True(asyncInput.EofObserved); Assert.Equal(bytes.Length, asyncInput.Offset);
        Assert.Equal(0, asyncInput.Active); Assert.False(asyncInput.Closed);
    }

    [Fact]
    public async Task Scalar_preserves_text_and_nil_rules()
    {
        using var text = new Transport("<String> a &amp; <![CDATA[<b>]]><!--x--> Ω </String>", chunk: 2);
        Assert.Equal(" a & <b> Ω ", await Bounded(XmlSerializer.DeserializeAsync<string>(text).AsTask()));
        using var nil = new Transport($"<String xmlns:xsi='{Xsi}' xsi:nil='true'/>");
        Assert.Null(await Bounded(XmlSerializer.DeserializeAsync<string>(nil).AsTask()));
        using var nullable = new Transport($"<Int32 xmlns:xsi='{Xsi}' xsi:nil='true'/>");
        Assert.Null(await Bounded(XmlSerializer.DeserializeAsync<int?>(nullable).AsTask()));
    }

    [Theory]
    [InlineData("<Int32 xmlns='urn:wrong'>1</Int32>")]
    [InlineData("<Int32><child/></Int32>")]
    [InlineData("<!DOCTYPE Int32 [<!ENTITY x '1'>]><Int32>&x;</Int32>")]
    [InlineData("<Int32>1</Int32><Other/>")]
    [InlineData("<Int32 xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>")]
    [InlineData("<String xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'>bad</String>")]
    public async Task Malformed_or_forbidden_documents_fail(string xml)
    {
        using var stream = new Transport(xml);
        if (xml.StartsWith("<String", StringComparison.Ordinal))
            await Assert.ThrowsAsync<XmlProcessingException>(() => Bounded(XmlSerializer.DeserializeAsync<string>(stream).AsTask()));
        else
            await Assert.ThrowsAsync<XmlProcessingException>(() => Bounded(XmlSerializer.DeserializeAsync<int>(stream).AsTask()));
        Assert.False(stream.Closed);
    }

    [Fact]
    public async Task Depth_and_document_quota_are_enforced()
    {
        const string valid = "<List><Item>ok</Item></List>";
        using var control = new Transport(valid, chunk: 1);
        await using var allowed = XmlSerializer.DeserializeAsyncEnumerable<string>(control,
            new XmlSerializerOptions { MaxDepth = 2 }).GetAsyncEnumerator();
        Assert.True(await Bounded(allowed.MoveNextAsync().AsTask()));
        Assert.Equal("ok", allowed.Current);
        Assert.False(await Bounded(allowed.MoveNextAsync().AsTask()));
        using var depth = new Transport(valid, chunk: 1);
        await using var denied = XmlSerializer.DeserializeAsyncEnumerable<string>(depth,
            new XmlSerializerOptions { MaxDepth = 1 }).GetAsyncEnumerator();
        await Assert.ThrowsAsync<XmlProcessingException>(() => Bounded(denied.MoveNextAsync().AsTask()));
        // Child-element rejection is a separate scalar-shape oracle, not proof of depth enforcement.
        using var child = new Transport("<String><child/></String>");
        await Assert.ThrowsAsync<XmlProcessingException>(() => Bounded(XmlSerializer.DeserializeAsync<string>(child,
            new XmlSerializerOptions { MaxDepth = 1 }).AsTask()));
        using var quota = new Transport("<String>" + new string('x', 64) + "</String>", chunk: 1);
        await Assert.ThrowsAsync<XmlProcessingException>(() => Bounded(XmlSerializer.DeserializeAsync<string>(quota,
            new XmlSerializerOptions { MaxCharactersInDocument = 32 }).AsTask()));
    }

    [Fact]
    public async Task Scalar_conversion_precedes_later_document_failure()
    {
        // The first post-root node is valid; conversion must fail before scanning the malformed tail.
        using var stream = new Transport("<Int32>bad</Int32><!--ok-->", tail: "<broken");
        var pending = XmlSerializer.DeserializeAsync<int>(stream).AsTask();
        await Released(stream, pending, async () =>
        {
            await Assert.ThrowsAsync<FormatException>(() => Bounded(pending));
            Assert.False(stream.Entered.Task.IsCompleted);
            Assert.False(stream.EofObserved);
        });
    }

    [Fact]
    public async Task Unsupported_and_converter_contracts_fail_before_transport_or_getters()
    {
        using var stream = new Transport();
        var missingResolver = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() };
        await Assert.ThrowsAsync<NotSupportedException>(() => XmlSerializer.DeserializeAsync<Flat>(stream, missingResolver).AsTask());
        var converted = new XmlSerializerOptions();
        converted.Converters.Add(new IntConverter());
        await Assert.ThrowsAsync<NotSupportedException>(() => XmlSerializer.DeserializeAsync<int>(stream, converted).AsTask());
        Assert.Throws<NotSupportedException>(() => XmlSerializer.DeserializeAsyncEnumerable<int>(stream, converted));
        await Assert.ThrowsAsync<NotSupportedException>(() => XmlSerializer.DeserializeAsync<int>(stream,
            new XmlSerializerOptions { AllowDtd = true }).AsTask());
        Assert.Throws<NotSupportedException>(() => XmlSerializer.DeserializeAsyncEnumerable<int>(stream,
            new XmlSerializerOptions { AllowDtd = true }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlSerializerOptions().MaxCharactersInDocument = 0);
        Assert.Throws<NotSupportedException>(() => { _ = XmlSerializer.SerializeAsync(stream, new Flat(), missingResolver); });
        Assert.Throws<NotSupportedException>(() => { _ = XmlSerializer.SerializeAsync<object>(stream, new object()); });
        Assert.Equal(0, stream.Reads);
        Assert.Equal(0, stream.Writes);
        Assert.Equal(0, stream.Flushes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancellation_waits_for_noncooperative_read_settlement(bool lateFault)
    {
        using var cts = new CancellationTokenSource();
        using var stream = new Transport("<Int32>1</Int32>") { BlockRead = true };
        Task<int> pending = XmlSerializer.DeserializeAsync<int>(stream, cancellationToken: cts.Token).AsTask();
        await AtGate(stream, pending, () =>
        {
            cts.Cancel();
            Assert.False(pending.IsCompleted);
            Assert.Equal(1, stream.Active);
            Assert.True(stream.LastToken.CanBeCanceled);
            Assert.True(stream.LastToken.IsCancellationRequested);
            if (lateFault) stream.Fault = new IOException("late read");
        });
        if (lateFault)
            Assert.Same(stream.Fault, await Assert.ThrowsAsync<IOException>(() => Bounded(pending)));
        else
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Bounded(pending));
        Assert.Equal(0, stream.Active);
        Assert.False(stream.Closed);
    }

    [Fact]
    public async Task Enumeration_is_cold_single_acquire_and_rejects_overlapping_operations()
    {
        using var stream = new Transport("<List><Item>1</Item></List>") { BlockRead = true };
        var sequence = XmlSerializer.DeserializeAsyncEnumerable<int>(stream);
        Assert.Equal(0, stream.Reads);
        var iterator = sequence.GetAsyncEnumerator();
        Assert.Throws<InvalidOperationException>(() => sequence.GetAsyncEnumerator());
        Assert.Equal(0, stream.Reads);
        var pending = iterator.MoveNextAsync().AsTask();
        await AtGate(stream, pending, () =>
        {
            Assert.Throws<InvalidOperationException>(() => iterator.MoveNextAsync());
            Assert.Throws<InvalidOperationException>(() => iterator.DisposeAsync());
            Assert.False(pending.IsCompleted);
        });
        Assert.True(await Bounded(pending));
        Assert.Equal(1, iterator.Current);
        await Bounded(iterator.DisposeAsync().AsTask());
        Assert.False(await Bounded(iterator.MoveNextAsync().AsTask()));
        Assert.False(stream.Closed);
    }

    [Fact]
    public async Task Enumeration_yields_before_tail_and_early_disposal_does_not_drain()
    {
        const string first = "<List><Item>7</Item>";
        using var stream = new Transport(first + "<!--ready-->", tail: "<Item>bad</Item></List>");
        var iterator = XmlSerializer.DeserializeAsyncEnumerable<int>(stream).GetAsyncEnumerator();
        var pending = iterator.MoveNextAsync().AsTask();
        await Released(stream, pending, async () =>
        {
            Assert.True(await Bounded(pending));
            Assert.Equal(7, iterator.Current);
            int reads = stream.Reads;
            Assert.False(stream.Entered.Task.IsCompleted);
            Assert.False(stream.EofObserved);
            await Bounded(iterator.DisposeAsync().AsTask());
            Assert.Equal(reads, stream.Reads);
            Assert.False(stream.Closed);
        });
    }

    [Fact]
    public async Task Enumeration_keeps_partial_yield_then_reports_bad_item_and_validates_eof()
    {
        using var stream = new Transport("<List><Item>1</Item><Item>bad</Item></List>", chunk: 1);
        await using var iterator = XmlSerializer.DeserializeAsyncEnumerable<int>(stream).GetAsyncEnumerator();
        Assert.True(await Bounded(iterator.MoveNextAsync().AsTask()));
        Assert.Equal(1, iterator.Current);
        await Assert.ThrowsAsync<FormatException>(() => Bounded(iterator.MoveNextAsync().AsTask()));
        Assert.False(await Bounded(iterator.MoveNextAsync().AsTask()));
        using var trailing = new Transport("<List/><extra/>", chunk: 1);
        await using var empty = XmlSerializer.DeserializeAsyncEnumerable<int>(trailing).GetAsyncEnumerator();
        await Assert.ThrowsAsync<XmlProcessingException>(() => Bounded(empty.MoveNextAsync().AsTask()));
    }

    [Fact]
    public async Task Actual_options_and_explicit_metadata_control_attribute_phase_order_and_layout()
    {
        var calls = new List<string>();
        XmlPropertyInfo Member(string name, string value, XmlMemberKind kind, int order) =>
            new(name, typeof(string), _ => { calls.Add(name); return value; }, null, kind, "", false, order);
        var info = new XmlTypeInfo<Flat>("chosen", () => new(), new[] {
            Member("later", "<&", XmlMemberKind.Element, 2),
            Member("id", "a\"b", XmlMemberKind.Attribute, 99),
            Member("first", "ok", XmlMemberKind.Element, -1) });
        using var stream = new Transport();
        await Bounded(XmlSerializer.SerializeAsync(stream, new Flat(),
            new XmlSerializerOptions { WriteIndented = true, IndentCharacter = '\t', IndentSize = 1, NewLine = "\n" }, info));
        Assert.Equal("<chosen id=\"a&quot;b\">\n\t<first>ok</first>\n\t<later>&lt;&amp;</later>\n</chosen>", stream.Text);
        Assert.Equal(new[] { "id", "first", "later" }, calls, StringComparer.Ordinal);
        Assert.True(stream.Flushes > 0);
        Assert.False(stream.Closed);
    }

    [Theory]
    [InlineData(" preserve ", "<root xml:space=\"preserve\"><value>x</value></root>")]
    [InlineData("default", "<root xml:space=\"default\">\n  <value>x</value>\n</root>")]
    [InlineData("\t\r\npreserve\t\n", "<root xml:space=\"preserve\"><value>x</value></root>")]
    public async Task Xml_space_controls_layout(string space, string expected)
    {
        var info = new XmlTypeInfo<Flat>("root", () => new(), new[] {
            new XmlPropertyInfo("space", typeof(string), _ => space, null, XmlMemberKind.Attribute, "http://www.w3.org/XML/1998/namespace"),
            new XmlPropertyInfo("value", typeof(string), _ => "x", null) });
        using var stream = new Transport();
        await Bounded(XmlSerializer.SerializeAsync(stream, new Flat(), new XmlSerializerOptions { WriteIndented = true, NewLine = "\n" }, info));
        Assert.Equal(expected, stream.Text);
    }

    [Fact]
    public async Task Long_text_applies_backpressure_before_later_getter_and_preserves_utf8()
    {
        string text = string.Concat(Enumerable.Repeat("Ω<&😀", 10000));
        int later = 0;
        var info = new XmlTypeInfo<Flat>("root", () => new(), new[] {
            new XmlPropertyInfo("text", typeof(string), _ => text, null),
            new XmlPropertyInfo("later", typeof(int), _ => { later++; return 2; }, null) });
        using var stream = new Transport() { BlockWrite = true };
        var pending = XmlSerializer.SerializeAsync(stream, new Flat(), new(), info);
        await AtGate(stream, pending, () => { Assert.False(pending.IsCompleted); Assert.Equal(0, later); Assert.Equal(1, stream.Active); });
        await Bounded(pending);
        Assert.Equal("<root><text>" + text.Replace("&", "&amp;").Replace("<", "&lt;") + "</text><later>2</later></root>", stream.Text);
        Assert.Equal(1, later);
        Assert.Equal(0, stream.Active);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(127)]
    [InlineData(511)]
    [InlineData(512)]
    [InlineData(513)]
    [InlineData(1023)]
    [InlineData(4095)]
    [InlineData(8191)]
    public async Task Extended_writer_preserves_ranges_and_attribute_values(int length)
    {
        string prefix = new('x', length);
        string attribute = prefix + "😀\"&";
        string text = prefix + "😀<&";
        var info = new XmlTypeInfo<Flat>("root", null, [
            new XmlPropertyInfo("a", typeof(string), _ => attribute, null, XmlMemberKind.Attribute),
            new XmlPropertyInfo("t", typeof(string), _ => text, null)]);
        using var stream = new Transport();
        await Bounded(XmlSerializer.SerializeAsync(stream, new Flat(), new(), info));

        string expected = $"<root a=\"{prefix}😀&quot;&amp;\"><t>{prefix}😀&lt;&amp;</t></root>";
        Assert.Equal(expected, stream.Text);
        Assert.InRange(stream.MaxWrite, 1, 4096);
        Assert.Equal(1, stream.Flushes);
        Assert.False(stream.Closed);
    }

    [Fact]
    public async Task Extended_writer_charges_the_whole_attribute_against_the_shared_tag_budget()
    {
        string half = new('a', 512 * 1024);
        var info = new XmlTypeInfo<Flat>("root", null, [
            new XmlPropertyInfo("a", typeof(string), _ => half, null, XmlMemberKind.Attribute),
            new XmlPropertyInfo("b", typeof(string), _ => half, null, XmlMemberKind.Attribute)]);
        using var stream = new Transport();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Bounded(XmlSerializer.SerializeAsync(stream, new Flat(), new(), info)));
        Assert.Equal("Attribute staging quota exceeded.", error.Message);
        Assert.Equal(0, stream.Writes);
        Assert.Equal(0, stream.Flushes);
        Assert.False(stream.Closed);
    }

    [Fact]
    public async Task Primary_write_fault_has_no_cleanup_tail_or_flush()
    {
        var fault = new IOException("primary");
        using var stream = new Transport() { Fault = fault };
        var info = new XmlTypeInfo<Flat>("root", () => new(), new[] {
            new XmlPropertyInfo("text", typeof(string), _ => new string('x', 50000), null) });
        Assert.Same(fault, await Assert.ThrowsAsync<IOException>(() => Bounded(XmlSerializer.SerializeAsync(stream, new Flat(), new(), info))));
        Assert.Equal(1, stream.Writes);
        Assert.Equal(0, stream.Flushes);
        Assert.Empty(stream.Text);
        Assert.False(stream.Closed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Enumeration_links_method_and_enumerator_cancellation_and_waits_for_read(bool cancelMethod)
    {
        using var method = new CancellationTokenSource();
        using var consumer = new CancellationTokenSource();
        using var stream = new Transport("<List><Item>1</Item></List>") { BlockRead = true };
        var iterator = XmlSerializer.DeserializeAsyncEnumerable<int>(stream, cancellationToken: method.Token)
            .GetAsyncEnumerator(consumer.Token);
        var pending = iterator.MoveNextAsync().AsTask();
        await AtGate(stream, pending, () =>
        {
            (cancelMethod ? method : consumer).Cancel();
            Assert.False(pending.IsCompleted);
            Assert.True(stream.LastToken.IsCancellationRequested);
            Assert.Throws<InvalidOperationException>(() => iterator.DisposeAsync());
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Bounded(pending));
        await Bounded(iterator.DisposeAsync().AsTask());
        Assert.Equal(0, stream.Active);
        Assert.False(stream.Closed);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Write_and_flush_cancellation_wait_for_noncooperative_transport(bool flush, bool lateFault)
    {
        using var cts = new CancellationTokenSource();
        var fault = new IOException("late transport");
        using var stream = new Transport() { BlockWrite = !flush, BlockFlush = flush };
        var info = new XmlTypeInfo<Flat>("root", () => new(), new[] {
            new XmlPropertyInfo("text", typeof(string), _ => new string('x', 50000), null) });
        var pending = XmlSerializer.SerializeAsync(stream, new Flat(), new(), info, cts.Token);
        await AtGate(stream, pending, () =>
        {
            cts.Cancel();
            Assert.False(pending.IsCompleted);
            Assert.Equal(1, stream.Active);
            Assert.True(stream.LastToken.IsCancellationRequested);
            if (lateFault)
            {
                if (flush) stream.FlushFault = fault;
                else stream.Fault = fault;
            }
        });
        if (lateFault)
            Assert.Same(fault, await Assert.ThrowsAsync<IOException>(() => Bounded(pending)));
        else
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Bounded(pending));
        Assert.Equal(0, stream.Active);
        Assert.False(stream.Closed);
        if (!flush) { Assert.Equal(1, stream.Writes); Assert.Equal(0, stream.Flushes); }
        else Assert.Equal(1, stream.Flushes);
    }

    [Theory]
    [InlineData(Xml10Edition.Fourth, false)]
    [InlineData(Xml10Edition.Fourth, true)]
    [InlineData(Xml10Edition.Fifth, false)]
    [InlineData(Xml10Edition.Fifth, true)]
    public async Task Extended_attribute_cancellation_settles_noncooperative_slice_and_preserves_late_fault(Xml10Edition edition, bool lateFault)
    {
        using var cts = new CancellationTokenSource();
        string attribute = new('a', 6000);
        int later = 0;
        var info = new XmlTypeInfo<Flat>("root", null, [
            new XmlPropertyInfo("id", typeof(string), _ => attribute, null, XmlMemberKind.Attribute),
            new XmlPropertyInfo("text", typeof(string), _ => "ordinary", null),
            new XmlPropertyInfo("later", typeof(int), _ => { later++; return 1; }, null)]);
        var options = new XmlSerializerOptions { XmlEdition = edition };
        var fault = new IOException("late extended write");
        using var stream = new Transport { BlockWrite = true };
        var pending = XmlSerializer.SerializeAsync(stream, new Flat(), options, info, cts.Token);
        await AtGate(stream, pending, () =>
        {
            cts.Cancel();
            Assert.False(pending.IsCompleted);
            Assert.Equal(1, stream.Active);
            Assert.Equal(0, later);
            Assert.Empty(stream.Text);
            Assert.True(stream.LastToken.CanBeCanceled);
            Assert.True(stream.LastToken.IsCancellationRequested);
            Assert.Equal(4096, stream.MaxWrite);
            if (lateFault) stream.Fault = fault;
        });
        if (lateFault)
            Assert.Same(fault, await Assert.ThrowsAsync<IOException>(() => Bounded(pending)));
        else
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Bounded(pending));
        // A noncooperative successful slice commits before cancellation is observed;
        // no subsequent slice, getter, flush or cleanup is allowed.
        Assert.Equal(lateFault ? "" : ("<root id=\"" + attribute)[..4096], stream.Text);
        Assert.Equal(1, stream.Writes); Assert.Equal(0, stream.Flushes);
        Assert.Equal(0, later); Assert.Equal(0, stream.Active);
        Assert.False(stream.Closed); Assert.True(stream.CanWrite);
        Assert.True(options.IsReadOnly); Assert.Equal(edition, options.XmlEdition);
    }

    [Fact]
    public async Task Precanceled_operations_have_no_transport_effects()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var stream = new Transport();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => XmlSerializer.DeserializeAsync<int>(stream, cancellationToken: cts.Token).AsTask());
        Assert.ThrowsAny<OperationCanceledException>(() => XmlSerializer.DeserializeAsyncEnumerable<int>(stream, cancellationToken: cts.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => { _ = XmlSerializer.SerializeAsync(stream, new Flat(), cancellationToken: cts.Token); });
        Assert.Equal(0, stream.Reads);
        Assert.Equal(0, stream.Writes);
        Assert.Equal(0, stream.Flushes);
    }

    [Theory]
    [InlineData("<List xmlns='urn:wrong'><Item>1</Item></List>")]
    [InlineData("<List><Item xmlns='urn:wrong'>1</Item></List>")]
    [InlineData("<List xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>")]
    [InlineData("<!DOCTYPE List><List/>")]
    public async Task Enumeration_enforces_namespaces_nil_and_dtd(string xml)
    {
        using var stream = new Transport(xml, chunk: 1);
        await using var iterator = XmlSerializer.DeserializeAsyncEnumerable<int>(stream).GetAsyncEnumerator();
        await Assert.ThrowsAsync<XmlProcessingException>(() => Bounded(iterator.MoveNextAsync().AsTask()));
        Assert.False(stream.Closed);
    }

    [Fact]
    public async Task Enumeration_enforces_depth_and_quota_before_yield()
    {
        foreach (var options in new[] {
            new XmlSerializerOptions { MaxDepth = 1 },
            new XmlSerializerOptions { MaxCharactersInDocument = 32 } })
        {
            using var stream = new Transport("<List><Item>" + new string('x', 64) + "</Item></List>", chunk: 1);
            await using var iterator = XmlSerializer.DeserializeAsyncEnumerable<string>(stream, options).GetAsyncEnumerator();
            await Assert.ThrowsAsync<XmlProcessingException>(() => Bounded(iterator.MoveNextAsync().AsTask()));
        }
    }

    [Fact]
    public async Task Null_root_and_nullable_member_have_literal_nil_output()
    {
        var info = new XmlTypeInfo<Flat>("root", () => new(), new[] {
            new XmlPropertyInfo("value", typeof(int?), _ => null, null) });
        using var member = new Transport();
        await Bounded(XmlSerializer.SerializeAsync(member, new Flat(), new(), info));
        Assert.Equal("<root><value xsi:nil=\"true\" xmlns:xsi=\"" + Xsi + "\" /></root>", member.Text);
        using var root = new Transport();
        await Bounded(XmlSerializer.SerializeAsync<Flat>(root, null!, new(), info));
        Assert.Equal("<root xsi:nil=\"true\" xmlns:xsi=\"" + Xsi + "\" />", root.Text);
    }

    [Fact]
    public async Task Getter_failure_preserves_primary_fault_and_discards_buffered_tail()
    {
        var primary = new InvalidOperationException("getter primary");
        int later = 0;
        var info = new XmlTypeInfo<Flat>("root", () => new(), new[] {
            new XmlPropertyInfo("first", typeof(string), _ => "buffered", null),
            new XmlPropertyInfo("bad", typeof(string), _ => throw primary, null),
            new XmlPropertyInfo("later", typeof(string), _ => { later++; return "never"; }, null) });
        using var stream = new Transport();
        Assert.Same(primary, await Assert.ThrowsAsync<InvalidOperationException>(() => Bounded(XmlSerializer.SerializeAsync(stream, new Flat(), P3PublicWriterProfileTests.NativeOptions(), info))));
        Assert.Equal(0, later);
        // The unrelated registration no longer selects a buffered framework writer.
        Assert.Equal(3, stream.Writes);
        Assert.Equal(0, stream.Flushes);
        Assert.Equal("<root><first>buffered</first>", stream.Text);
        Assert.Equal(0, stream.Active);
        Assert.False(stream.Closed);
    }

    [Fact]
    public async Task Direct_framework_writer_retains_unflushed_prefix_on_primary_failure()
    {
        var primary = new InvalidOperationException("getter primary");
        using var stream = new Transport();
        // Independent framework control, not a serializer route or a second binder.
        var writer = XmlWriter.Create(stream, new XmlWriterSettings {
            Async = true, Encoding = new UTF8Encoding(false), OmitXmlDeclaration = true, CloseOutput = false });
        async Task WriteThenFail()
        {
            await writer.WriteStartElementAsync(null, "root", "");
            await writer.WriteStartElementAsync(null, "first", "");
            await writer.WriteStringAsync("buffered");
            await writer.WriteEndElementAsync();
            throw primary;
        }
        Assert.Same(primary, await Assert.ThrowsAsync<InvalidOperationException>(() => Bounded(WriteThenFail())));
        // Deliberately do not dispose/flush the healthy writer: that would commit its buffer.
        Assert.Equal(0, stream.Writes);
        Assert.Equal(0, stream.Flushes);
        Assert.Empty(stream.Text);
        Assert.Equal(0, stream.Active);
        Assert.False(stream.Closed);
    }

    [Theory]
    [InlineData("\u00a0preserve\u00a0")]
    [InlineData("\vdefault\v")]
    [InlineData("large")]
    public async Task Invalid_xml_space_fails_before_later_getter_or_output(string space)
    {
        if (string.Equals(space, "large", StringComparison.Ordinal)) space = new string(' ', 100000) + "invalid" + new string(' ', 100000);
        int later = 0;
        var info = new XmlTypeInfo<Flat>("root", () => new(), new[] {
            new XmlPropertyInfo("space", typeof(string), _ => space, null, XmlMemberKind.Attribute, "http://www.w3.org/XML/1998/namespace"),
            new XmlPropertyInfo("later", typeof(string), _ => { later++; return "never"; }, null) });
        using var stream = new Transport();
        await Assert.ThrowsAsync<ArgumentException>(() => Bounded(XmlSerializer.SerializeAsync(stream, new Flat(), new(), info)));
        Assert.Equal(0, later);
        Assert.Equal(0, stream.Writes);
        Assert.Equal(0, stream.Flushes);
        Assert.False(stream.Closed);
    }

    [Fact]
    public async Task Caller_flush_fault_is_preserved_without_retry_or_close()
    {
        var fault = new IOException("caller flush");
        using var stream = new Transport() { FlushFault = fault };
        var info = new XmlTypeInfo<Flat>("root", () => new(), new[] {
            new XmlPropertyInfo("value", typeof(int), _ => 1, null) });
        Assert.Same(fault, await Assert.ThrowsAsync<IOException>(() => Bounded(XmlSerializer.SerializeAsync(stream, new Flat(), P3PublicWriterProfileTests.NativeOptions(), info))));
        Assert.Equal("<root><value>1</value></root>", stream.Text);
        Assert.Equal(4, stream.Writes);
        Assert.Equal(1, stream.Flushes);
        Assert.Equal(0, stream.Active);
        Assert.False(stream.Closed);

        // The former native one-write flush observation remains an independent control.
        using var native = new Transport { FlushFault = fault };
        var writer = XmlWriter.Create(native, new XmlWriterSettings {
            Async = true, Encoding = new UTF8Encoding(false, true), OmitXmlDeclaration = true, CloseOutput = false });
        await writer.WriteStartElementAsync(null, "root", "");
        await writer.WriteElementStringAsync(null, "value", "", "1");
        await writer.WriteEndElementAsync();
        Assert.Same(fault, await Assert.ThrowsAsync<IOException>(() => Bounded(writer.FlushAsync())));
        Assert.Equal("<root><value>1</value></root>", native.Text);
        Assert.Equal(1, native.Writes); Assert.Equal(1, native.Flushes);
        Assert.Equal(0, native.Active); Assert.False(native.Closed);
        // No retry or disposal output after an intentionally failed flush.
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Candidate_int_has_four_submissions_one_flush_and_no_cleanup_retry(bool failFlush)
    {
        var fault = new IOException("candidate flush");
        using var stream = new Transport { FlushFault = failFlush ? fault : null };
        var info = new XmlTypeInfo<Flat>("root", () => new(), [
            new XmlPropertyInfo("value", typeof(int), _ => 1, null)]);
        var pending = XmlSerializer.SerializeAsync(stream, new Flat(), new(), info);
        if (failFlush) Assert.Same(fault, await Assert.ThrowsAsync<IOException>(() => Bounded(pending)));
        else await Bounded(pending);
        Assert.Equal("<root><value>1</value></root>", stream.Text);
        Assert.Equal(4, stream.Writes);
        Assert.Equal(1, stream.Flushes);
        Assert.Equal(0, stream.Active);
        Assert.False(stream.Closed);
        Assert.True(stream.CanWrite);
    }

    [Fact]
    public async Task Candidate_getter_fault_has_three_submissions_and_no_cleanup()
    {
        var primary = new InvalidOperationException("candidate getter");
        int later = 0;
        var info = new XmlTypeInfo<Flat>("root", () => new(), [
            new XmlPropertyInfo("first", typeof(string), _ => "buffered", null),
            new XmlPropertyInfo("bad", typeof(string), _ => throw primary, null),
            new XmlPropertyInfo("later", typeof(string), _ => { later++; return "never"; }, null)]);
        using var stream = new Transport();
        Assert.Same(primary, await Assert.ThrowsAsync<InvalidOperationException>(() => Bounded(XmlSerializer.SerializeAsync(stream, new Flat(), new(), info))));
        Assert.Equal("<root><first>buffered</first>", stream.Text);
        Assert.Equal(3, stream.Writes);
        Assert.Equal(0, stream.Flushes);
        Assert.Equal(0, later);
        Assert.Equal(0, stream.Active);
        Assert.False(stream.Closed);
        Assert.True(stream.CanWrite);
    }

    [Theory]
    [InlineData(false, "\n", 0)]
    [InlineData(true, "\n", 2)]
    [InlineData(true, "\r\n", 1)]
    public async Task Candidate_strings_scalar_attributes_and_layout_match_native_without_value_cap(bool indented, string newline, int width)
    {
        string value = string.Concat(Enumerable.Repeat("é😀<&>\r\n\t", 1200));
        var info = new XmlTypeInfo<Flat>("root", () => new(), [
            new XmlPropertyInfo("minimum", typeof(int), _ => int.MinValue, null, XmlMemberKind.Attribute),
            new XmlPropertyInfo("flag", typeof(bool), _ => false, null, XmlMemberKind.Attribute),
            new XmlPropertyInfo("text", typeof(string), _ => value, null),
            new XmlPropertyInfo("empty", typeof(string), _ => "", null)]);
        string layout = indented ? newline + new string(' ', width) : "";
        string escaped = value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\r", "&#xD;");
        string expected = "<root minimum=\"-2147483648\" flag=\"false\">" + layout + "<text>" + escaped + "</text>" + layout + "<empty />" + (indented ? newline : "") + "</root>";
        // Historical 'native' label now exercises an unrelated registration on the
        // same compact owned route. The actual independent framework control follows.
        foreach (bool native in new[] { false, true })
        {
            var options = new XmlSerializerOptions { WriteIndented = indented, NewLine = newline, IndentSize = width };
            if (native) P3PublicWriterProfileTests.NativeOptions(options);
            using var stream = new Transport();
            await Bounded(XmlSerializer.SerializeAsync(stream, new Flat(), options, info));
            Assert.Equal(expected, stream.Text);
            Assert.Equal(1, stream.Flushes);
            Assert.Equal(0, stream.Active);
            Assert.False(stream.Closed);
        }
        using var nativeOutput = new MemoryStream();
        using var writer = XmlWriter.Create(nativeOutput, new XmlWriterSettings {
            Async = true, Encoding = new UTF8Encoding(false, true), OmitXmlDeclaration = true,
            CloseOutput = false, NewLineHandling = NewLineHandling.Entitize });
        await writer.WriteStartElementAsync(null, "root", "");
        await writer.WriteAttributeStringAsync(null, "minimum", "", "-2147483648");
        await writer.WriteAttributeStringAsync(null, "flag", "", "false");
        if (indented) await writer.WriteRawAsync(layout);
        await writer.WriteElementStringAsync(null, "text", "", value);
        if (indented) await writer.WriteRawAsync(layout);
        await writer.WriteStartElementAsync(null, "empty", "");
        // #392: the stock serializer skips the text write for an empty value so its element self-closes;
        // this raw-writer control mirrors that skip instead of committing an explicit close.
        await writer.WriteEndElementAsync();
        if (indented) await writer.WriteRawAsync(newline);
        await writer.WriteEndElementAsync();
        await Bounded(writer.FlushAsync());
        Assert.Equal(expected, Encoding.UTF8.GetString(nativeOutput.ToArray()));
        Assert.True(nativeOutput.CanWrite);
    }

    [Theory]
    [InlineData(Xml10Edition.Fourth, false, false)]
    [InlineData(Xml10Edition.Fourth, false, true)]
    [InlineData(Xml10Edition.Fourth, true, false)]
    [InlineData(Xml10Edition.Fourth, true, true)]
    [InlineData(Xml10Edition.Fifth, false, false)]
    [InlineData(Xml10Edition.Fifth, false, true)]
    [InlineData(Xml10Edition.Fifth, true, false)]
    [InlineData(Xml10Edition.Fifth, true, true)]
    public async Task Every_legal_scalar_is_emitted_through_public_async_staging(Xml10Edition edition, bool metadata, bool element)
    {
        var options = new XmlSerializerOptions { XmlEdition = edition, MaxDepth = 2 };
        var context = metadata ? new LegalCharAsyncMetadataContext(options) : null;
        if (context is not null) Assert.Same(options, context.Options);
        Type modelType = element ? typeof(LegalCharElementModel) : typeof(LegalCharTextModel);
        // Actual admitted metadata selects the compact element route or the extended
        // attribute/Text route. Async writing does not invoke a generated direct handler.
        XmlTypeInfo info = context is null ? options.GetTypeInfo(modelType) : context.GetTypeInfo(modelType)!;
        Assert.Equal(modelType, info.Type);
        Assert.Equal("scalar", info.RootName.Name);
        Assert.Equal("", info.RootName.Namespace);
        Assert.Null(info.SerializeHandler);
        Assert.All(info.Properties, p => Assert.Equal(typeof(string), p.PropertyType));
        if (element)
        {
            var property = Assert.Single(info.Properties);
            Assert.Equal(XmlMemberKind.Element, property.Kind);
            Assert.Equal("value", property.Name);
            Assert.Equal("", property.NamespaceUri);
        }
        else
        {
            Assert.Equal(2, info.Properties.Count);
            var attribute = Assert.Single(info.Properties, p => p.Kind == XmlMemberKind.Attribute);
            Assert.Equal("a", attribute.Name);
            Assert.Equal("", attribute.NamespaceUri);
            Assert.Single(info.Properties, p => p.Kind == XmlMemberKind.Text);
        }

        using var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        var utf8 = new UTF8Encoding(false, true);
        int blocks = 0, scalars = 0, units = 0;
        foreach (string value in LegalXmlCharacterCoverageTests.Blocks())
        {
            int count = 0;
            foreach (Rune rune in value.EnumerateRunes()) count++;
            Assert.InRange(count, 1, 4096);
            scalars += count;
            units += value.Length;
            await Check(value);
            blocks++;
        }
        Assert.Equal(272, blocks);
        Assert.Equal(1_112_033, scalars);
        Assert.Equal(2_160_609, units);
        await Check("\r\n\r\t\n&<>\"'");
        Assert.True(options.IsReadOnly);
        Assert.Equal(edition, options.XmlEdition);

        async Task Check(string value)
        {
            string text = LegalXmlCharacterEmissionTests.EscapeText(value);
            string expected = element
                ? "<scalar><value>" + text + "</value></scalar>"
                : "<scalar a=\"" + LegalXmlCharacterEmissionTests.EscapeAttribute(value) + "\">" + text + "</scalar>";
            using var stream = new Transport { BlockWrite = true };
            Task pending;
            if (element)
            {
                var model = new LegalCharElementModel { Value = value };
                pending = metadata
                    ? XmlSerializer.SerializeAsync(stream, model, options, (XmlTypeInfo<LegalCharElementModel>)info, token)
                    : XmlSerializer.SerializeAsync(stream, model, options, token);
            }
            else
            {
                var model = new LegalCharTextModel { Attribute = value, Text = value };
                pending = metadata
                    ? XmlSerializer.SerializeAsync(stream, model, options, (XmlTypeInfo<LegalCharTextModel>)info, token)
                    : XmlSerializer.SerializeAsync(stream, model, options, token);
            }
            await AtGate(stream, pending, () =>
            {
                Assert.False(pending.IsCompleted);
                Assert.Equal(1, stream.Active);
                Assert.Equal(1, stream.Writes);
                Assert.Equal(0, stream.Flushes);
                Assert.Equal(token, stream.LastToken);
                Assert.Empty(stream.Bytes);
            });
            await Bounded(pending);
            Assert.True(stream.Writes > 0);
            Assert.InRange(stream.MaxWrite, 1, 4096);
            Assert.Equal(1, stream.Flushes);
            Assert.Equal(0, stream.Active);
            Assert.Equal(token, stream.LastToken);
            Assert.False(stream.Closed);
            Assert.True(stream.CanWrite);
            byte[] actual = stream.Bytes;
            Assert.Equal(utf8.GetBytes(expected), actual);
            Assert.True(actual.Length <= LegalXmlCharacterEmissionTests.DocumentLimit);
            using var peer = XmlReader.Create(new MemoryStream(actual, writable: false), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = LegalXmlCharacterEmissionTests.DocumentLimit,
                CloseInput = true
            });
            LegalXmlCharacterEmissionTests.CheckPeer(peer, value, element);
        }
    }

    [Theory]
    [InlineData("root", 1024, false)]
    [InlineData("root", 1025, true)]
    [InlineData("element", 1024, false)]
    [InlineData("element", 1025, true)]
    [InlineData("attribute", 1024, false)]
    [InlineData("attribute", 1025, true)]
    public async Task Async_name_bound_selects_candidate_or_native_before_model_effects(string mapping, int bytes, bool native)
    {
        string name = new string('é', bytes / 2) + (bytes % 2 == 0 ? "" : "a");
        Assert.Equal(bytes, Encoding.UTF8.GetByteCount(name));
        int gets = 0;
        string root = string.Equals(mapping, "root", StringComparison.Ordinal) ? name : "root";
        string member = string.Equals(mapping, "element", StringComparison.Ordinal) ? name : "value";
        var members = new List<XmlPropertyInfo>();
        if (string.Equals(mapping, "attribute", StringComparison.Ordinal)) members.Add(new(name, typeof(int), _ => 4, null, XmlMemberKind.Attribute));
        members.Add(new(member, typeof(int), _ => { gets++; return 1; }, null));
        var info = new XmlTypeInfo<Flat>(root, () => new(), members);
        using var stream = new Transport();
        await Bounded(XmlSerializer.SerializeAsync(stream, new Flat(), new(), info));
        Assert.Equal("<" + root + (string.Equals(mapping, "attribute", StringComparison.Ordinal) ? " " + name + "=\"4\"" : "") + "><" + member + ">1</" + member + "></" + root + ">", stream.Text);
        // Historical bool labels identify compact versus extended owned staging.
        Assert.Equal(bytes > 1024, native);
        Assert.Equal(4, stream.Writes);
        Assert.InRange(stream.MaxWrite, 1, 4096);
        Assert.Equal(1, gets);
        Assert.Equal(1, stream.Flushes);
        Assert.Equal(0, stream.Active);
        Assert.False(stream.Closed);
    }

    [Theory]
    [InlineData(27, false)]
    [InlineData(28, true)]
    public async Task Ordinary_root_tag_plus_layout_selects_at_the_4096_staging_bound(int width, bool native)
    {
        // Four Int32 attributes: each worst-case contribution is 4 + 1000 + 11 bytes.
        // rootTag = 1 + 4 + 4060 + 3; LF + 27 spaces reaches exactly 4096.
        Assert.Equal(native ? 4097 : 4096, 1 + 4 + 4 * (4 + 1000 + 11) + 3 + 1 + width);
        var effects = new List<string>();
        var members = new List<XmlPropertyInfo>();
        string attributes = "";
        for (int i = 0; i < 4; i++)
        {
            string name = new string('a', 999) + (char)('a' + i);
            members.Add(new(name, typeof(int), _ => { effects.Add(name); return int.MinValue; }, null, XmlMemberKind.Attribute));
            attributes += " " + name + "=\"-2147483648\"";
        }
        members.Add(new("value", typeof(int), _ => { effects.Add("value"); return 1; }, null));
        var info = new XmlTypeInfo<Flat>("root", () => new(), members);
        var options = new XmlSerializerOptions { WriteIndented = true, NewLine = "\n", IndentSize = width };
        using var stream = new Transport();
        await Bounded(XmlSerializer.SerializeAsync(stream, new Flat(), options, info));
        Assert.Equal("<root" + attributes + ">\n" + new string(' ', width) + "<value>1</value>\n</root>", stream.Text);
        Assert.Equal(members.Select(p => p.Name), effects, StringComparer.Ordinal);
        // Both owned routes submit layout separately. Actual '<root...>' is two
        // bytes shorter than selection's conservative spaced-close bound, so even
        // the extended row's root plus layout fits one physical <=4096-byte slice.
        Assert.Equal(5, stream.Writes);
        Assert.InRange(stream.MaxWrite, 1, 4096);
        Assert.Equal(1, stream.Flushes); Assert.Equal(0, stream.Active); Assert.False(stream.Closed);
        Assert.True(options.IsReadOnly);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("before")]
    [InlineData("get:id")]
    [InlineData("predicate:id")]
    [InlineData("get:first")]
    [InlineData("predicate:first")]
    [InlineData("get:skip")]
    [InlineData("predicate:skip")]
    [InlineData("get:later")]
    [InlineData("predicate:later")]
    [InlineData("after")]
    public async Task Callbacks_getters_and_predicates_have_exact_order_and_primary_fault(string? failAt)
    {
        var calls = new List<string>();
        var fault = new InvalidOperationException("model primary");
        void Step(string name) { calls.Add(name); if (string.Equals(name, failAt, StringComparison.Ordinal)) throw fault; }
        XmlPropertyInfo Member(string name, XmlMemberKind kind, int order, bool include = true) =>
            new(name, typeof(string), _ => { Step("get:" + name); return name; }, null, kind, "", false, order,
                (_, value) => { Assert.Equal(name, value); Step("predicate:" + name); return include; });
        var info = new XmlTypeInfo<Flat>("root", () => new(), new[] {
            Member("later", XmlMemberKind.Element, 2),
            Member("id", XmlMemberKind.Attribute, 99),
            Member("skip", XmlMemberKind.Element, 0, false),
            Member("first", XmlMemberKind.Element, -1) }, "",
            _ => Step("before"), _ => Step("after"), null, null);
        using var stream = new Transport();
        var pending = XmlSerializer.SerializeAsync(stream, new Flat(), new(), info);
        string[] expected = { "before", "get:id", "predicate:id", "get:first", "predicate:first",
            "get:skip", "predicate:skip", "get:later", "predicate:later", "after" };
        if (failAt is null)
        {
            await Bounded(pending);
            Assert.Equal("<root id=\"id\"><first>first</first><later>later</later></root>", stream.Text);
            Assert.Equal(expected, calls, StringComparer.Ordinal);
        }
        else
        {
            Assert.Same(fault, await Assert.ThrowsAsync<InvalidOperationException>(() => Bounded(pending)));
            Assert.Equal(expected.Take(Array.IndexOf(expected, failAt) + 1), calls, StringComparer.Ordinal);
            int failure = Array.IndexOf(expected, failAt);
            string prefix = failure < 5 ? "" : failure < 9
                ? "<root id=\"id\"><first>first</first>"
                : "<root id=\"id\"><first>first</first><later>later</later>";
            // The root is already committed when the second child starts; its
            // start operation stages no bytes until its text is written.
            Assert.Equal(failure < 5 ? 0 : failure < 9 ? 3 : 5, stream.Writes);
            Assert.Equal(0, stream.Flushes);
            Assert.Equal(prefix, stream.Text);
        }
        Assert.Equal(0, stream.Active);
        Assert.False(stream.Closed);
    }

    [Fact]
    public async Task Residual_attribute_transport_failure_precedes_later_model_failure()
    {
        var calls = new List<string>();
        var primary = new InvalidOperationException("model primary");
        var transport = new IOException("cleanup must not mask model");
        XmlPropertyInfo Member(string name, XmlMemberKind kind, int order, bool include = true) =>
            new(name, typeof(string), _ =>
            {
                calls.Add("get:" + name);
                if (string.Equals(name, "later", StringComparison.Ordinal)) throw primary;
                return name;
            }, null, kind, "", false, order,
                (_, value) => { Assert.Equal(name, value); calls.Add("predicate:" + name); return include; });
        var info = new XmlTypeInfo<Flat>("root", null, [
            Member("later", XmlMemberKind.Element, 2),
            Member("id", XmlMemberKind.Attribute, 99),
            Member("skip", XmlMemberKind.Element, 0, false),
            Member("first", XmlMemberKind.Element, -1)], "",
            _ => calls.Add("before"), _ => calls.Add("after"), null, null);
        using var stream = new Transport { Fault = transport };
        Assert.Same(transport, await Assert.ThrowsAsync<IOException>(() => Bounded(XmlSerializer.SerializeAsync(stream, new Flat(), new(), info))));
        Assert.Equal(new[] { "before", "get:id", "predicate:id", "get:first", "predicate:first" }, calls, StringComparer.Ordinal);
        Assert.Equal(1, stream.Writes);
        Assert.Equal(0, stream.Flushes);
        Assert.Empty(stream.Text);
        Assert.Equal(0, stream.Active);
        Assert.False(stream.Closed);
    }

    [Fact]
    public async Task Enumeration_completion_waits_for_tail_and_observes_eof()
    {
        using var stream = new Transport("<List><Item>7</Item><!--ready-->", tail: "</List><!--tail-->");
        var iterator = XmlSerializer.DeserializeAsyncEnumerable<int>(stream).GetAsyncEnumerator();
        var first = iterator.MoveNextAsync().AsTask();
        await Released(stream, first, async () =>
        {
            Assert.True(await Bounded(first));
            Assert.Equal(7, iterator.Current);
            Assert.False(stream.Entered.Task.IsCompleted);
            Assert.False(stream.EofObserved);
            var next = iterator.MoveNextAsync().AsTask();
            await AtGate(stream, next, () =>
            {
                Assert.False(next.IsCompleted);
                Assert.False(stream.EofObserved);
                Assert.Equal(1, stream.Active);
            });
            Assert.False(await Bounded(next));
        });
        Assert.True(stream.EofObserved);
        await Bounded(iterator.DisposeAsync().AsTask());
        Assert.False(stream.Closed);
    }

    private static Task AtGate(Transport stream, Task pending, Action assertions) =>
        Released(stream, pending, async () => { await Bounded(stream.Entered.Task); assertions(); });

    private static async Task Released(Transport stream, Task pending, Func<Task> assertions)
    {
        bool primaryFailure = false;
        try { await assertions(); }
        catch { primaryFailure = true; throw; }
        finally
        {
            stream.Release.TrySetResult();
            _ = pending.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            try { await Bounded(pending); }
            catch when (pending.IsCompleted || primaryFailure) { }
        }
    }

    public sealed class Flat { public int Value { get; set; } }
    private sealed class IntConverter : XmlConverter<int>
    {
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) => throw new InvalidOperationException("converter ran");
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => throw new InvalidOperationException("converter ran");
    }

    // The gates deliberately ignore cancellation: completion must await transport settlement.
    private sealed class Transport(string input = "", int chunk = int.MaxValue, string? tail = null, byte[]? sourceBytes = null) : Stream
    {
        private readonly byte[] source = sourceBytes ?? Encoding.UTF8.GetBytes(input + tail);
        private readonly int tailStart = Encoding.UTF8.GetByteCount(input);
        private readonly MemoryStream output = new();
        public readonly TaskCompletionSource Entered = Gate();
        public readonly TaskCompletionSource Release = Gate();
        public bool BlockRead, BlockWrite, BlockFlush, Closed, EofObserved;
        public Exception? Fault, FlushFault;
        public int Reads, Writes, Flushes, Offset, Active, MaxWrite;
        public CancellationToken LastToken { get; private set; }
        public byte[] Bytes => output.ToArray();
        public string Text => Encoding.UTF8.GetString(Bytes);
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("sync read");
        public override void Write(byte[] buffer, int offset, int count) => throw new InvalidOperationException("sync write");
        public override void Flush() => throw new InvalidOperationException("sync flush");
        public override long Seek(long offset, SeekOrigin origin) => throw new InvalidOperationException("seek");
        public override void SetLength(long value) => throw new NotSupportedException();
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) => ReadAsync(buffer.AsMemory(offset, count), token).AsTask();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            Reads++; Active++; LastToken = token;
            try
            {
                if (BlockRead || (tail is not null && Offset >= tailStart)) { Entered.TrySetResult(); await Release.Task.WaitAsync(Limit, CancellationToken.None); }
                if (Fault is not null) throw Fault;
                int count = Math.Min(Math.Min(buffer.Length, chunk), source.Length - Offset);
                if (tail is not null && Offset < tailStart) count = Math.Min(count, tailStart - Offset);
                source.AsMemory(Offset, count).CopyTo(buffer); Offset += count;
                if (count == 0) EofObserved = true;
                return count;
            }
            finally { Active--; }
        }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token) => WriteAsync(buffer.AsMemory(offset, count), token).AsTask();
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            Writes++; Active++; LastToken = token;
            MaxWrite = Math.Max(MaxWrite, buffer.Length);
            try
            {
                if (BlockWrite) { Entered.TrySetResult(); await Release.Task.WaitAsync(Limit, CancellationToken.None); }
                if (Fault is not null) throw Fault;
                await output.WriteAsync(buffer, CancellationToken.None);
            }
            finally { Active--; }
        }
        public override async Task FlushAsync(CancellationToken token)
        {
            Flushes++; Active++; LastToken = token;
            try
            {
                if (BlockFlush) { Entered.TrySetResult(); await Release.Task.WaitAsync(Limit, CancellationToken.None); }
                if (FlushFault is not null) throw FlushFault;
                if (Fault is not null) throw Fault;
            }
            finally { Active--; }
        }
        protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
    }
}

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(LegalCharElementModel))]
[XmlSerializable(typeof(LegalCharTextModel))]
public partial class LegalCharAsyncMetadataContext : XmlSerializerContext;
