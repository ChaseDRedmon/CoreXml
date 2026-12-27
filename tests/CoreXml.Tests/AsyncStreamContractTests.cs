using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class AsyncStreamContractTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static Task Bounded(Task task) => task.WaitAsync(Limit);
    private static Task<T> Bounded<T>(Task<T> task) => task.WaitAsync(Limit);
    [TestCase("<Int32>42</Int32><!--tail-->",42)]
    [TestCase("<?xml version='1.0'?><!--head--><Int32> -7 </Int32><?tail ok?>",-7)]
    public async Task Scalar_reads_literal_bytes_asynchronously_to_eof(string xml, int expected)
    {
        using var stream = new Transport(xml, chunk: 1);
        (await Bounded(XmlSerializer.DeserializeAsync<int>(stream).AsTask())).ShouldBe(expected);
        (stream.Reads > 1).ShouldBeTrue();
        stream.EofObserved.ShouldBeTrue();
        stream.Closed.ShouldBeFalse();
    }
    [TestCase(Xml10Edition.Fourth,"ISO-8859-1",false)]
    [TestCase(Xml10Edition.Fourth,"LaTiN1",false)]
    [TestCase(Xml10Edition.Fourth,"Windows-1252",true)]
    [TestCase(Xml10Edition.Fourth,"CP1252",true)]
    [TestCase(Xml10Edition.Fifth,"ISO-8859-1",false)]
    [TestCase(Xml10Edition.Fifth,"LaTiN1",false)]
    [TestCase(Xml10Edition.Fifth,"Windows-1252",true)]
    [TestCase(Xml10Edition.Fifth,"CP1252",true)]
    public async Task Optional_document_byte_encodings_deliver_literal_text(Xml10Edition edition, string encoding, bool windows)
    {
        byte[] payload = windows ? [0x93, 0x80, 0x94] : [0xE9, 0x20, 0xF1];
        string expected = windows ? "\u201C\u20AC\u201D" : "\u00E9 \u00F1";
        byte[] bytes = [.. Encoding.ASCII.GetBytes($"<?xml version='1.0' encoding='{encoding}'?><String>"),
            .. payload, .. "</String>"u8.ToArray()];
        var options = new XmlSerializerOptions { XmlEdition = edition, AllowLatin1AndWindows1252 = true };
        var copy = new XmlSerializerOptions(options);
        copy.AllowLatin1AndWindows1252.ShouldBeTrue();
        new XmlSerializerOptions().AllowLatin1AndWindows1252.ShouldBeFalse();

        foreach (bool events in new[] { false, true })
        {
            using var input = new BorrowedStream(bytes, 1, seekable: false);
            using var reader = events ? copy.CreateEventReader(input) : copy.CreateReader(input);
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.XmlDeclaration);
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Element); reader.Name.ShouldBe("String");
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Text); reader.Value.ShouldBe(expected);
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
            reader.Read().ShouldBeFalse(); reader.EOF.ShouldBeTrue(); reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
            reader.Close(); input.Disposals.ShouldBe(0);
        }
        copy.IsReadOnly.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => copy.AllowLatin1AndWindows1252 = false);
        using var sync = new BorrowedStream(bytes);
        XmlSerializer.Deserialize<string>(sync, copy).ShouldBe(expected);
        sync.Disposals.ShouldBe(0);
        XmlSerializer.Deserialize<string>(bytes.AsSpan(), copy).ShouldBe(expected);
        using var asyncInput = new Transport(chunk: 1, sourceBytes: bytes) { BlockRead = true };
        var pending = XmlSerializer.DeserializeAsync<string>(asyncInput, copy).AsTask();
        await Bounded(asyncInput.Entered.Task);
        pending.IsCompleted.ShouldBeFalse();
        asyncInput.Release.SetResult();
        (await Bounded(pending)).ShouldBe(expected);
        asyncInput.EofObserved.ShouldBeTrue(); asyncInput.Offset.ShouldBe(bytes.Length);
        asyncInput.Active.ShouldBe(0); asyncInput.Closed.ShouldBeFalse();
    }

    [Test]
    public async Task Scalar_preserves_text_and_nil_rules()
    {
        using var text = new Transport("<String> a &amp; <![CDATA[<b>]]><!--x--> Ω </String>", chunk: 2);
        (await Bounded(XmlSerializer.DeserializeAsync<string>(text).AsTask())).ShouldBe(" a & <b> Ω ");
        using var nil = new Transport($"<String xmlns:xsi='{Xsi}' xsi:nil='true'/>");
        (await Bounded(XmlSerializer.DeserializeAsync<string>(nil).AsTask())).ShouldBeNull();
        using var nullable = new Transport($"<Int32 xmlns:xsi='{Xsi}' xsi:nil='true'/>");
        (await Bounded(XmlSerializer.DeserializeAsync<int?>(nullable).AsTask())).ShouldBeNull();
    }
    [TestCase("<Int32 xmlns='urn:wrong'>1</Int32>")]
    [TestCase("<Int32><child/></Int32>")]
    [TestCase("<!DOCTYPE Int32 [<!ENTITY x '1'>]><Int32>&x;</Int32>")]
    [TestCase("<Int32>1</Int32><Other/>")]
    [TestCase("<Int32 xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>")]
    [TestCase("<String xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'>bad</String>")]
    public async Task Malformed_or_forbidden_documents_fail(string xml)
    {
        using var stream = new Transport(xml);
        if (xml.StartsWith("<String", StringComparison.Ordinal))
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => Bounded(XmlSerializer.DeserializeAsync<string>(stream).AsTask()));
        else
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => Bounded(XmlSerializer.DeserializeAsync<int>(stream).AsTask()));
        stream.Closed.ShouldBeFalse();
    }

    [Test]
    public async Task Depth_and_document_quota_are_enforced()
    {
        const string valid = "<List><Item>ok</Item></List>";
        using var control = new Transport(valid, chunk: 1);
        await using var allowed = XmlSerializer.DeserializeAsyncEnumerable<string>(control,
            new XmlSerializerOptions { MaxDepth = 2 }).GetAsyncEnumerator();
        (await Bounded(allowed.MoveNextAsync().AsTask())).ShouldBeTrue();
        allowed.Current.ShouldBe("ok");
        (await Bounded(allowed.MoveNextAsync().AsTask())).ShouldBeFalse();
        using var depth = new Transport(valid, chunk: 1);
        await using var denied = XmlSerializer.DeserializeAsyncEnumerable<string>(depth,
            new XmlSerializerOptions { MaxDepth = 1 }).GetAsyncEnumerator();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => Bounded(denied.MoveNextAsync().AsTask()));
        // Child-element rejection is a separate scalar-shape oracle, not proof of depth enforcement.
        using var child = new Transport("<String><child/></String>");
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => Bounded(XmlSerializer.DeserializeAsync<string>(child,
            new XmlSerializerOptions { MaxDepth = 1 }).AsTask()));
        using var quota = new Transport("<String>" + new string('x', 64) + "</String>", chunk: 1);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => Bounded(XmlSerializer.DeserializeAsync<string>(quota,
            new XmlSerializerOptions { MaxCharactersInDocument = 32 }).AsTask()));
    }

    [Test]
    public async Task Scalar_conversion_precedes_later_document_failure()
    {
        // The first post-root node is valid; conversion must fail before scanning the malformed tail.
        using var stream = new Transport("<Int32>bad</Int32><!--ok-->", tail: "<broken");
        var pending = XmlSerializer.DeserializeAsync<int>(stream).AsTask();
        await Released(stream, pending, async () =>
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<FormatException>(() => Bounded(pending));
            stream.Entered.Task.IsCompleted.ShouldBeFalse();
            stream.EofObserved.ShouldBeFalse();
        });
    }

    [Test]
    public async Task Unsupported_and_converter_contracts_fail_before_transport_or_getters()
    {
        using var stream = new Transport();
        var missingResolver = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() };
        await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() => XmlSerializer.DeserializeAsync<Flat>(stream, missingResolver).AsTask());
        var converted = new XmlSerializerOptions();
        converted.Converters.Add(new IntConverter());
        await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() => XmlSerializer.DeserializeAsync<int>(stream, converted).AsTask());
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.DeserializeAsyncEnumerable<int>(stream, converted));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() => XmlSerializer.DeserializeAsync<int>(stream,
            new XmlSerializerOptions { AllowDtd = true }).AsTask());
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.DeserializeAsyncEnumerable<int>(stream,
            new XmlSerializerOptions { AllowDtd = true }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlSerializerOptions().MaxCharactersInDocument = 0);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => { _ = XmlSerializer.SerializeAsync(stream, new Flat(), missingResolver); });
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => { _ = XmlSerializer.SerializeAsync<object>(stream, new object()); });
        stream.Reads.ShouldBe(0);
        stream.Writes.ShouldBe(0);
        stream.Flushes.ShouldBe(0);
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task Cancellation_waits_for_noncooperative_read_settlement(bool lateFault)
    {
        using var cts = new CancellationTokenSource();
        using var stream = new Transport("<Int32>1</Int32>") { BlockRead = true };
        Task<int> pending = XmlSerializer.DeserializeAsync<int>(stream, cancellationToken: cts.Token).AsTask();
        await AtGate(stream, pending, () =>
        {
            cts.Cancel();
            pending.IsCompleted.ShouldBeFalse();
            stream.Active.ShouldBe(1);
            stream.LastToken.CanBeCanceled.ShouldBeTrue();
            stream.LastToken.IsCancellationRequested.ShouldBeTrue();
            if (lateFault) stream.Fault = new IOException("late read");
        });
        if (lateFault)
            (await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() => Bounded(pending))).ShouldBeSameAs(stream.Fault);
        else
            await Should.ThrowAsync<OperationCanceledException>(() => Bounded(pending));
        stream.Active.ShouldBe(0);
        stream.Closed.ShouldBeFalse();
    }

    [Test]
    public async Task Enumeration_is_cold_single_acquire_and_rejects_overlapping_operations()
    {
        using var stream = new Transport("<List><Item>1</Item></List>") { BlockRead = true };
        var sequence = XmlSerializer.DeserializeAsyncEnumerable<int>(stream);
        stream.Reads.ShouldBe(0);
        var iterator = sequence.GetAsyncEnumerator();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => sequence.GetAsyncEnumerator());
        stream.Reads.ShouldBe(0);
        var pending = iterator.MoveNextAsync().AsTask();
        await AtGate(stream, pending, () =>
        {
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => { ValueTask<bool> _ = iterator.MoveNextAsync(); });
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => { ValueTask _ = iterator.DisposeAsync(); });
            pending.IsCompleted.ShouldBeFalse();
        });
        (await Bounded(pending)).ShouldBeTrue();
        iterator.Current.ShouldBe(1);
        await Bounded(iterator.DisposeAsync().AsTask());
        (await Bounded(iterator.MoveNextAsync().AsTask())).ShouldBeFalse();
        stream.Closed.ShouldBeFalse();
    }

    [Test]
    public async Task Enumeration_yields_before_tail_and_early_disposal_does_not_drain()
    {
        const string first = "<List><Item>7</Item>";
        using var stream = new Transport(first + "<!--ready-->", tail: "<Item>bad</Item></List>");
        var iterator = XmlSerializer.DeserializeAsyncEnumerable<int>(stream).GetAsyncEnumerator();
        var pending = iterator.MoveNextAsync().AsTask();
        await Released(stream, pending, async () =>
        {
            (await Bounded(pending)).ShouldBeTrue();
            iterator.Current.ShouldBe(7);
            int reads = stream.Reads;
            stream.Entered.Task.IsCompleted.ShouldBeFalse();
            stream.EofObserved.ShouldBeFalse();
            await Bounded(iterator.DisposeAsync().AsTask());
            stream.Reads.ShouldBe(reads);
            stream.Closed.ShouldBeFalse();
        });
    }

    [Test]
    public async Task Enumeration_keeps_partial_yield_then_reports_bad_item_and_validates_eof()
    {
        using var stream = new Transport("<List><Item>1</Item><Item>bad</Item></List>", chunk: 1);
        await using var iterator = XmlSerializer.DeserializeAsyncEnumerable<int>(stream).GetAsyncEnumerator();
        (await Bounded(iterator.MoveNextAsync().AsTask())).ShouldBeTrue();
        iterator.Current.ShouldBe(1);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<FormatException>(() => Bounded(iterator.MoveNextAsync().AsTask()));
        (await Bounded(iterator.MoveNextAsync().AsTask())).ShouldBeFalse();
        using var trailing = new Transport("<List/><extra/>", chunk: 1);
        await using var empty = XmlSerializer.DeserializeAsyncEnumerable<int>(trailing).GetAsyncEnumerator();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => Bounded(empty.MoveNextAsync().AsTask()));
    }

    [Test]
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
        stream.Text.ShouldBe("<chosen id=\"a&quot;b\">\n\t<first>ok</first>\n\t<later>&lt;&amp;</later>\n</chosen>");
        NUnit.Framework.Assert.That(calls, Is.EqualTo(new[] { "id", "first", "later" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        (stream.Flushes > 0).ShouldBeTrue();
        stream.Closed.ShouldBeFalse();
    }
    [TestCase(" preserve ","<root xml:space=\"preserve\"><value>x</value></root>")]
    [TestCase("default","<root xml:space=\"default\">\n  <value>x</value>\n</root>")]
    [TestCase("\t\r\npreserve\t\n","<root xml:space=\"preserve\"><value>x</value></root>")]
    public async Task Xml_space_controls_layout(string space, string expected)
    {
        var info = new XmlTypeInfo<Flat>("root", () => new(), new[] {
            new XmlPropertyInfo("space", typeof(string), _ => space, null, XmlMemberKind.Attribute, "http://www.w3.org/XML/1998/namespace"),
            new XmlPropertyInfo("value", typeof(string), _ => "x", null) });
        using var stream = new Transport();
        await Bounded(XmlSerializer.SerializeAsync(stream, new Flat(), new XmlSerializerOptions { WriteIndented = true, NewLine = "\n" }, info));
        stream.Text.ShouldBe(expected);
    }

    [Test]
    public async Task Long_text_applies_backpressure_before_later_getter_and_preserves_utf8()
    {
        string text = string.Concat(Enumerable.Repeat("Ω<&😀", 10000));
        int later = 0;
        var info = new XmlTypeInfo<Flat>("root", () => new(), new[] {
            new XmlPropertyInfo("text", typeof(string), _ => text, null),
            new XmlPropertyInfo("later", typeof(int), _ => { later++; return 2; }, null) });
        using var stream = new Transport() { BlockWrite = true };
        var pending = XmlSerializer.SerializeAsync(stream, new Flat(), new(), info);
        await AtGate(stream, pending, () => { pending.IsCompleted.ShouldBeFalse(); later.ShouldBe(0); stream.Active.ShouldBe(1); });
        await Bounded(pending);
        stream.Text.ShouldBe("<root><text>" + text.Replace("&", "&amp;").Replace("<", "&lt;") + "</text><later>2</later></root>");
        later.ShouldBe(1);
        stream.Active.ShouldBe(0);
    }
    [TestCase(0)]
    [TestCase(127)]
    [TestCase(511)]
    [TestCase(512)]
    [TestCase(513)]
    [TestCase(1023)]
    [TestCase(4095)]
    [TestCase(8191)]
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
        stream.Text.ShouldBe(expected);
        stream.MaxWrite.ShouldBeInRange(1,4096);
        stream.Flushes.ShouldBe(1);
        stream.Closed.ShouldBeFalse();
    }

    [Test]
    public async Task Extended_writer_charges_the_whole_attribute_against_the_shared_tag_budget()
    {
        string half = new('a', 512 * 1024);
        var info = new XmlTypeInfo<Flat>("root", null, [
            new XmlPropertyInfo("a", typeof(string), _ => half, null, XmlMemberKind.Attribute),
            new XmlPropertyInfo("b", typeof(string), _ => half, null, XmlMemberKind.Attribute)]);
        using var stream = new Transport();
        var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() =>
            Bounded(XmlSerializer.SerializeAsync(stream, new Flat(), new(), info)));
        error.Message.ShouldBe("Attribute staging quota exceeded.");
        stream.Writes.ShouldBe(0);
        stream.Flushes.ShouldBe(0);
        stream.Closed.ShouldBeFalse();
    }

    [Test]
    public async Task Primary_write_fault_has_no_cleanup_tail_or_flush()
    {
        var fault = new IOException("primary");
        using var stream = new Transport() { Fault = fault };
        var info = new XmlTypeInfo<Flat>("root", () => new(), new[] {
            new XmlPropertyInfo("text", typeof(string), _ => new string('x', 50000), null) });
        (await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() => Bounded(XmlSerializer.SerializeAsync(stream, new Flat(), new(), info)))).ShouldBeSameAs(fault);
        stream.Writes.ShouldBe(1);
        stream.Flushes.ShouldBe(0);
        stream.Text.ShouldBeEmpty();
        stream.Closed.ShouldBeFalse();
    }
    [TestCase(false)]
    [TestCase(true)]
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
            pending.IsCompleted.ShouldBeFalse();
            stream.LastToken.IsCancellationRequested.ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => { ValueTask _ = iterator.DisposeAsync(); });
        });
        await Should.ThrowAsync<OperationCanceledException>(() => Bounded(pending));
        await Bounded(iterator.DisposeAsync().AsTask());
        stream.Active.ShouldBe(0);
        stream.Closed.ShouldBeFalse();
    }
    [TestCase(false,false)]
    [TestCase(true,false)]
    [TestCase(false,true)]
    [TestCase(true,true)]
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
            pending.IsCompleted.ShouldBeFalse();
            stream.Active.ShouldBe(1);
            stream.LastToken.IsCancellationRequested.ShouldBeTrue();
            if (lateFault)
            {
                if (flush) stream.FlushFault = fault;
                else stream.Fault = fault;
            }
        });
        if (lateFault)
            (await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() => Bounded(pending))).ShouldBeSameAs(fault);
        else
            await Should.ThrowAsync<OperationCanceledException>(() => Bounded(pending));
        stream.Active.ShouldBe(0);
        stream.Closed.ShouldBeFalse();
        if (!flush) { stream.Writes.ShouldBe(1); stream.Flushes.ShouldBe(0); }
        else stream.Flushes.ShouldBe(1);
    }
    [TestCase(Xml10Edition.Fourth,false)]
    [TestCase(Xml10Edition.Fourth,true)]
    [TestCase(Xml10Edition.Fifth,false)]
    [TestCase(Xml10Edition.Fifth,true)]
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
            pending.IsCompleted.ShouldBeFalse();
            stream.Active.ShouldBe(1);
            later.ShouldBe(0);
            stream.Text.ShouldBeEmpty();
            stream.LastToken.CanBeCanceled.ShouldBeTrue();
            stream.LastToken.IsCancellationRequested.ShouldBeTrue();
            stream.MaxWrite.ShouldBe(4096);
            if (lateFault) stream.Fault = fault;
        });
        if (lateFault)
            (await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() => Bounded(pending))).ShouldBeSameAs(fault);
        else
            await Should.ThrowAsync<OperationCanceledException>(() => Bounded(pending));
        // A noncooperative successful slice commits before cancellation is observed;
        // no subsequent slice, getter, flush or cleanup is allowed.
        stream.Text.ShouldBe(lateFault ? "" : ("<root id=\"" + attribute)[..4096]);
        stream.Writes.ShouldBe(1); stream.Flushes.ShouldBe(0);
        later.ShouldBe(0); stream.Active.ShouldBe(0);
        stream.Closed.ShouldBeFalse(); stream.CanWrite.ShouldBeTrue();
        options.IsReadOnly.ShouldBeTrue(); options.XmlEdition.ShouldBe(edition);
    }

    [Test]
    public async Task Precanceled_operations_have_no_transport_effects()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var stream = new Transport();
        await Should.ThrowAsync<OperationCanceledException>(() => XmlSerializer.DeserializeAsync<int>(stream, cancellationToken: cts.Token).AsTask());
        Should.Throw<OperationCanceledException>(() => XmlSerializer.DeserializeAsyncEnumerable<int>(stream, cancellationToken: cts.Token));
        Should.Throw<OperationCanceledException>(() => { _ = XmlSerializer.SerializeAsync(stream, new Flat(), cancellationToken: cts.Token); });
        stream.Reads.ShouldBe(0);
        stream.Writes.ShouldBe(0);
        stream.Flushes.ShouldBe(0);
    }
    [TestCase("<List xmlns='urn:wrong'><Item>1</Item></List>")]
    [TestCase("<List><Item xmlns='urn:wrong'>1</Item></List>")]
    [TestCase("<List xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>")]
    [TestCase("<!DOCTYPE List><List/>")]
    public async Task Enumeration_enforces_namespaces_nil_and_dtd(string xml)
    {
        using var stream = new Transport(xml, chunk: 1);
        await using var iterator = XmlSerializer.DeserializeAsyncEnumerable<int>(stream).GetAsyncEnumerator();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => Bounded(iterator.MoveNextAsync().AsTask()));
        stream.Closed.ShouldBeFalse();
    }

    [Test]
    public async Task Enumeration_enforces_depth_and_quota_before_yield()
    {
        foreach (var options in new[] {
            new XmlSerializerOptions { MaxDepth = 1 },
            new XmlSerializerOptions { MaxCharactersInDocument = 32 } })
        {
            using var stream = new Transport("<List><Item>" + new string('x', 64) + "</Item></List>", chunk: 1);
            await using var iterator = XmlSerializer.DeserializeAsyncEnumerable<string>(stream, options).GetAsyncEnumerator();
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => Bounded(iterator.MoveNextAsync().AsTask()));
        }
    }

    [Test]
    public async Task Null_root_and_nullable_member_have_literal_nil_output()
    {
        var info = new XmlTypeInfo<Flat>("root", () => new(), new[] {
            new XmlPropertyInfo("value", typeof(int?), _ => null, null) });
        using var member = new Transport();
        await Bounded(XmlSerializer.SerializeAsync(member, new Flat(), new(), info));
        member.Text.ShouldBe("<root><value xsi:nil=\"true\" xmlns:xsi=\"" + Xsi + "\" /></root>");
        using var root = new Transport();
        await Bounded(XmlSerializer.SerializeAsync<Flat>(root, null!, new(), info));
        root.Text.ShouldBe("<root xsi:nil=\"true\" xmlns:xsi=\"" + Xsi + "\" />");
    }

    [Test]
    public async Task Getter_failure_preserves_primary_fault_and_discards_buffered_tail()
    {
        var primary = new InvalidOperationException("getter primary");
        int later = 0;
        var info = new XmlTypeInfo<Flat>("root", () => new(), new[] {
            new XmlPropertyInfo("first", typeof(string), _ => "buffered", null),
            new XmlPropertyInfo("bad", typeof(string), _ => throw primary, null),
            new XmlPropertyInfo("later", typeof(string), _ => { later++; return "never"; }, null) });
        using var stream = new Transport();
        (await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => Bounded(XmlSerializer.SerializeAsync(stream, new Flat(), P3PublicWriterProfileTests.NativeOptions(), info)))).ShouldBeSameAs(primary);
        later.ShouldBe(0);
        // The unrelated registration no longer selects a buffered framework writer.
        stream.Writes.ShouldBe(3);
        stream.Flushes.ShouldBe(0);
        stream.Text.ShouldBe("<root><first>buffered</first>");
        stream.Active.ShouldBe(0);
        stream.Closed.ShouldBeFalse();
    }

    [Test]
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
        (await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => Bounded(WriteThenFail()))).ShouldBeSameAs(primary);
        // Deliberately do not dispose/flush the healthy writer: that would commit its buffer.
        stream.Writes.ShouldBe(0);
        stream.Flushes.ShouldBe(0);
        stream.Text.ShouldBeEmpty();
        stream.Active.ShouldBe(0);
        stream.Closed.ShouldBeFalse();
    }
    [TestCase("\u00a0preserve\u00a0")]
    [TestCase("\vdefault\v")]
    [TestCase("large")]
    public async Task Invalid_xml_space_fails_before_later_getter_or_output(string space)
    {
        if (string.Equals(space, "large", StringComparison.Ordinal)) space = new string(' ', 100000) + "invalid" + new string(' ', 100000);
        int later = 0;
        var info = new XmlTypeInfo<Flat>("root", () => new(), new[] {
            new XmlPropertyInfo("space", typeof(string), _ => space, null, XmlMemberKind.Attribute, "http://www.w3.org/XML/1998/namespace"),
            new XmlPropertyInfo("later", typeof(string), _ => { later++; return "never"; }, null) });
        using var stream = new Transport();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentException>(() => Bounded(XmlSerializer.SerializeAsync(stream, new Flat(), new(), info)));
        later.ShouldBe(0);
        stream.Writes.ShouldBe(0);
        stream.Flushes.ShouldBe(0);
        stream.Closed.ShouldBeFalse();
    }

    [Test]
    public async Task Caller_flush_fault_is_preserved_without_retry_or_close()
    {
        var fault = new IOException("caller flush");
        using var stream = new Transport() { FlushFault = fault };
        var info = new XmlTypeInfo<Flat>("root", () => new(), new[] {
            new XmlPropertyInfo("value", typeof(int), _ => 1, null) });
        (await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() => Bounded(XmlSerializer.SerializeAsync(stream, new Flat(), P3PublicWriterProfileTests.NativeOptions(), info)))).ShouldBeSameAs(fault);
        stream.Text.ShouldBe("<root><value>1</value></root>");
        stream.Writes.ShouldBe(4);
        stream.Flushes.ShouldBe(1);
        stream.Active.ShouldBe(0);
        stream.Closed.ShouldBeFalse();

        // The former native one-write flush observation remains an independent control.
        using var native = new Transport { FlushFault = fault };
        var writer = XmlWriter.Create(native, new XmlWriterSettings {
            Async = true, Encoding = new UTF8Encoding(false, true), OmitXmlDeclaration = true, CloseOutput = false });
        await writer.WriteStartElementAsync(null, "root", "");
        await writer.WriteElementStringAsync(null, "value", "", "1");
        await writer.WriteEndElementAsync();
        (await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() => Bounded(writer.FlushAsync()))).ShouldBeSameAs(fault);
        native.Text.ShouldBe("<root><value>1</value></root>");
        native.Writes.ShouldBe(1); native.Flushes.ShouldBe(1);
        native.Active.ShouldBe(0); native.Closed.ShouldBeFalse();
        // No retry or disposal output after an intentionally failed flush.
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task Candidate_int_has_four_submissions_one_flush_and_no_cleanup_retry(bool failFlush)
    {
        var fault = new IOException("candidate flush");
        using var stream = new Transport { FlushFault = failFlush ? fault : null };
        var info = new XmlTypeInfo<Flat>("root", () => new(), [
            new XmlPropertyInfo("value", typeof(int), _ => 1, null)]);
        var pending = XmlSerializer.SerializeAsync(stream, new Flat(), new(), info);
        if (failFlush) (await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() => Bounded(pending))).ShouldBeSameAs(fault);
        else await Bounded(pending);
        stream.Text.ShouldBe("<root><value>1</value></root>");
        stream.Writes.ShouldBe(4);
        stream.Flushes.ShouldBe(1);
        stream.Active.ShouldBe(0);
        stream.Closed.ShouldBeFalse();
        stream.CanWrite.ShouldBeTrue();
    }

    [Test]
    public async Task Candidate_getter_fault_has_three_submissions_and_no_cleanup()
    {
        var primary = new InvalidOperationException("candidate getter");
        int later = 0;
        var info = new XmlTypeInfo<Flat>("root", () => new(), [
            new XmlPropertyInfo("first", typeof(string), _ => "buffered", null),
            new XmlPropertyInfo("bad", typeof(string), _ => throw primary, null),
            new XmlPropertyInfo("later", typeof(string), _ => { later++; return "never"; }, null)]);
        using var stream = new Transport();
        (await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => Bounded(XmlSerializer.SerializeAsync(stream, new Flat(), new(), info)))).ShouldBeSameAs(primary);
        stream.Text.ShouldBe("<root><first>buffered</first>");
        stream.Writes.ShouldBe(3);
        stream.Flushes.ShouldBe(0);
        later.ShouldBe(0);
        stream.Active.ShouldBe(0);
        stream.Closed.ShouldBeFalse();
        stream.CanWrite.ShouldBeTrue();
    }
    [TestCase(false,"\n",0)]
    [TestCase(true,"\n",2)]
    [TestCase(true,"\r\n",1)]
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
            stream.Text.ShouldBe(expected);
            stream.Flushes.ShouldBe(1);
            stream.Active.ShouldBe(0);
            stream.Closed.ShouldBeFalse();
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
        Encoding.UTF8.GetString(nativeOutput.ToArray()).ShouldBe(expected);
        nativeOutput.CanWrite.ShouldBeTrue();
    }
    [TestCase(Xml10Edition.Fourth,false,false)]
    [TestCase(Xml10Edition.Fourth,false,true)]
    [TestCase(Xml10Edition.Fourth,true,false)]
    [TestCase(Xml10Edition.Fourth,true,true)]
    [TestCase(Xml10Edition.Fifth,false,false)]
    [TestCase(Xml10Edition.Fifth,false,true)]
    [TestCase(Xml10Edition.Fifth,true,false)]
    [TestCase(Xml10Edition.Fifth,true,true)]
    public async Task Every_legal_scalar_is_emitted_through_public_async_staging(Xml10Edition edition, bool metadata, bool element)
    {
        var options = new XmlSerializerOptions { XmlEdition = edition, MaxDepth = 2 };
        var context = metadata ? new LegalCharAsyncMetadataContext(options) : null;
        if (context is not null) context.Options.ShouldBeSameAs(options);
        Type modelType = element ? typeof(LegalCharElementModel) : typeof(LegalCharTextModel);
        // Actual admitted metadata selects the compact element route or the extended
        // attribute/Text route. Async writing does not invoke a generated direct handler.
        XmlTypeInfo info = context is null ? options.GetTypeInfo(modelType) : context.GetTypeInfo(modelType)!;
        info.Type.ShouldBe(modelType);
        info.RootName.Name.ShouldBe("scalar");
        info.RootName.Namespace.ShouldBe("");
        info.SerializeHandler.ShouldBeNull();
        info.Properties.ShouldAllMatch(p => p.PropertyType.ShouldBe(typeof(string)));
        if (element)
        {
            var property = info.Properties.ShouldHaveSingleItem();
            property.Kind.ShouldBe(XmlMemberKind.Element);
            property.Name.ShouldBe("value");
            property.NamespaceUri.ShouldBe("");
        }
        else
        {
            info.Properties.Count.ShouldBe(2);
            var attribute = info.Properties.Where(p => p.Kind == XmlMemberKind.Attribute).ShouldHaveSingleItem();
            attribute.Name.ShouldBe("a");
            attribute.NamespaceUri.ShouldBe("");
            info.Properties.Where(p => p.Kind == XmlMemberKind.Text).ShouldHaveSingleItem();
        }

        using var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        var utf8 = new UTF8Encoding(false, true);
        int blocks = 0, scalars = 0, units = 0;
        foreach (string value in LegalXmlCharacterCoverageTests.Blocks())
        {
            int count = 0;
            foreach (Rune rune in value.EnumerateRunes()) count++;
            count.ShouldBeInRange(1,4096);
            scalars += count;
            units += value.Length;
            await Check(value);
            blocks++;
        }
        blocks.ShouldBe(272);
        scalars.ShouldBe(1_112_033);
        units.ShouldBe(2_160_609);
        await Check("\r\n\r\t\n&<>\"'");
        options.IsReadOnly.ShouldBeTrue();
        options.XmlEdition.ShouldBe(edition);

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
                pending.IsCompleted.ShouldBeFalse();
                stream.Active.ShouldBe(1);
                stream.Writes.ShouldBe(1);
                stream.Flushes.ShouldBe(0);
                stream.LastToken.ShouldBe(token);
                stream.Bytes.ShouldBeEmpty();
            });
            await Bounded(pending);
            (stream.Writes > 0).ShouldBeTrue();
            stream.MaxWrite.ShouldBeInRange(1,4096);
            stream.Flushes.ShouldBe(1);
            stream.Active.ShouldBe(0);
            stream.LastToken.ShouldBe(token);
            stream.Closed.ShouldBeFalse();
            stream.CanWrite.ShouldBeTrue();
            byte[] actual = stream.Bytes;
            actual.ShouldBe(utf8.GetBytes(expected));
            (actual.Length <= LegalXmlCharacterEmissionTests.DocumentLimit).ShouldBeTrue();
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
    [TestCase("root",1024,false)]
    [TestCase("root",1025,true)]
    [TestCase("element",1024,false)]
    [TestCase("element",1025,true)]
    [TestCase("attribute",1024,false)]
    [TestCase("attribute",1025,true)]
    public async Task Async_name_bound_selects_candidate_or_native_before_model_effects(string mapping, int bytes, bool native)
    {
        string name = new string('é', bytes / 2) + (bytes % 2 == 0 ? "" : "a");
        Encoding.UTF8.GetByteCount(name).ShouldBe(bytes);
        int gets = 0;
        string root = string.Equals(mapping, "root", StringComparison.Ordinal) ? name : "root";
        string member = string.Equals(mapping, "element", StringComparison.Ordinal) ? name : "value";
        var members = new List<XmlPropertyInfo>();
        if (string.Equals(mapping, "attribute", StringComparison.Ordinal)) members.Add(new(name, typeof(int), _ => 4, null, XmlMemberKind.Attribute));
        members.Add(new(member, typeof(int), _ => { gets++; return 1; }, null));
        var info = new XmlTypeInfo<Flat>(root, () => new(), members);
        using var stream = new Transport();
        await Bounded(XmlSerializer.SerializeAsync(stream, new Flat(), new(), info));
        stream.Text.ShouldBe("<" + root + (string.Equals(mapping, "attribute", StringComparison.Ordinal) ? " " + name + "=\"4\"" : "") + "><" + member + ">1</" + member + "></" + root + ">");
        // Historical bool labels identify compact versus extended owned staging.
        native.ShouldBe(bytes > 1024);
        stream.Writes.ShouldBe(4);
        stream.MaxWrite.ShouldBeInRange(1,4096);
        gets.ShouldBe(1);
        stream.Flushes.ShouldBe(1);
        stream.Active.ShouldBe(0);
        stream.Closed.ShouldBeFalse();
    }
    [TestCase(27,false)]
    [TestCase(28,true)]
    public async Task Ordinary_root_tag_plus_layout_selects_at_the_4096_staging_bound(int width, bool native)
    {
        // Four Int32 attributes: each worst-case contribution is 4 + 1000 + 11 bytes.
        // rootTag = 1 + 4 + 4060 + 3; LF + 27 spaces reaches exactly 4096.
        (1 + 4 + 4 * (4 + 1000 + 11) + 3 + 1 + width).ShouldBe(native ? 4097 : 4096);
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
        stream.Text.ShouldBe("<root" + attributes + ">\n" + new string(' ', width) + "<value>1</value>\n</root>");
        NUnit.Framework.Assert.That(effects, Is.EqualTo(members.Select(p => p.Name)).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        // Both owned routes submit layout separately. Actual '<root...>' is two
        // bytes shorter than selection's conservative spaced-close bound, so even
        // the extended row's root plus layout fits one physical <=4096-byte slice.
        stream.Writes.ShouldBe(5);
        stream.MaxWrite.ShouldBeInRange(1,4096);
        stream.Flushes.ShouldBe(1); stream.Active.ShouldBe(0); stream.Closed.ShouldBeFalse();
        options.IsReadOnly.ShouldBeTrue();
    }
    [TestCase(null)]
    [TestCase("before")]
    [TestCase("get:id")]
    [TestCase("predicate:id")]
    [TestCase("get:first")]
    [TestCase("predicate:first")]
    [TestCase("get:skip")]
    [TestCase("predicate:skip")]
    [TestCase("get:later")]
    [TestCase("predicate:later")]
    [TestCase("after")]
    public async Task Callbacks_getters_and_predicates_have_exact_order_and_primary_fault(string? failAt)
    {
        var calls = new List<string>();
        var fault = new InvalidOperationException("model primary");
        void Step(string name) { calls.Add(name); if (string.Equals(name, failAt, StringComparison.Ordinal)) throw fault; }
        XmlPropertyInfo Member(string name, XmlMemberKind kind, int order, bool include = true) =>
            new(name, typeof(string), _ => { Step("get:" + name); return name; }, null, kind, "", false, order,
                (_, value) => { value.ShouldBe(name); Step("predicate:" + name); return include; });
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
            stream.Text.ShouldBe("<root id=\"id\"><first>first</first><later>later</later></root>");
            NUnit.Framework.Assert.That(calls, Is.EqualTo(expected).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }
        else
        {
            (await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => Bounded(pending))).ShouldBeSameAs(fault);
            NUnit.Framework.Assert.That(calls, Is.EqualTo(expected.Take(Array.IndexOf(expected, failAt) + 1)).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            int failure = Array.IndexOf(expected, failAt);
            string prefix = failure < 5 ? "" : failure < 9
                ? "<root id=\"id\"><first>first</first>"
                : "<root id=\"id\"><first>first</first><later>later</later>";
            // The root is already committed when the second child starts; its
            // start operation stages no bytes until its text is written.
            stream.Writes.ShouldBe(failure < 5 ? 0 : failure < 9 ? 3 : 5);
            stream.Flushes.ShouldBe(0);
            stream.Text.ShouldBe(prefix);
        }
        stream.Active.ShouldBe(0);
        stream.Closed.ShouldBeFalse();
    }

    [Test]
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
                (_, value) => { value.ShouldBe(name); calls.Add("predicate:" + name); return include; });
        var info = new XmlTypeInfo<Flat>("root", null, [
            Member("later", XmlMemberKind.Element, 2),
            Member("id", XmlMemberKind.Attribute, 99),
            Member("skip", XmlMemberKind.Element, 0, false),
            Member("first", XmlMemberKind.Element, -1)], "",
            _ => calls.Add("before"), _ => calls.Add("after"), null, null);
        using var stream = new Transport { Fault = transport };
        (await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() => Bounded(XmlSerializer.SerializeAsync(stream, new Flat(), new(), info)))).ShouldBeSameAs(transport);
        NUnit.Framework.Assert.That(calls, Is.EqualTo(new[] { "before", "get:id", "predicate:id", "get:first", "predicate:first" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        stream.Writes.ShouldBe(1);
        stream.Flushes.ShouldBe(0);
        stream.Text.ShouldBeEmpty();
        stream.Active.ShouldBe(0);
        stream.Closed.ShouldBeFalse();
    }

    [Test]
    public async Task Enumeration_completion_waits_for_tail_and_observes_eof()
    {
        using var stream = new Transport("<List><Item>7</Item><!--ready-->", tail: "</List><!--tail-->");
        var iterator = XmlSerializer.DeserializeAsyncEnumerable<int>(stream).GetAsyncEnumerator();
        var first = iterator.MoveNextAsync().AsTask();
        await Released(stream, first, async () =>
        {
            (await Bounded(first)).ShouldBeTrue();
            iterator.Current.ShouldBe(7);
            stream.Entered.Task.IsCompleted.ShouldBeFalse();
            stream.EofObserved.ShouldBeFalse();
            var next = iterator.MoveNextAsync().AsTask();
            await AtGate(stream, next, () =>
            {
                next.IsCompleted.ShouldBeFalse();
                stream.EofObserved.ShouldBeFalse();
                stream.Active.ShouldBe(1);
            });
            (await Bounded(next)).ShouldBeFalse();
        });
        stream.EofObserved.ShouldBeTrue();
        await Bounded(iterator.DisposeAsync().AsTask());
        stream.Closed.ShouldBeFalse();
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
        public override int Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => throw new InvalidOperationException("converter ran");
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => throw new InvalidOperationException("converter ran");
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
