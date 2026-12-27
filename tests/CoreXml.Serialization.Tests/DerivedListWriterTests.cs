using System.Buffers;
using System.Collections;
using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Internal;
using CoreXml.Internal.Writer;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class DerivedListWriterTests
{
    // The declared List<T> has different storage from its non-generic enumerator.
    // Reading the list count, indexing or borrowing a span would change the wire.
    private sealed class Source<T>(params object?[] items) : List<T>, IEnumerable
    {
        internal int Started, Yielded, Disposed;
        internal Action? BeforeItem;

        IEnumerator IEnumerable.GetEnumerator()
        {
            Started++;
            try
            {
                foreach (object? item in items)
                {
                    BeforeItem?.Invoke();
                    Yielded++;
                    yield return item;
                }
            }
            finally
            {
                Disposed++;
            }
        }
    }

    public sealed class Packet
    {
        [XmlAttribute("url"), XmlRequired]
        public string Url { get; set; } = "urn:packet";

        public List<string>? Wrapped { get; set; }

        [XmlElement("name", IsUnwrapped = true)]
        public List<string>? Names { get; set; }
    }

    public sealed class Entry
    {
        [XmlAttribute("url"), XmlRequired]
        public string Url { get; set; } = "urn:item";
    }

    public sealed class Directory
    {
        public List<Entry>? Wrapped { get; set; }

        [XmlElement("entry", IsUnwrapped = true)]
        public List<Entry>? Entries { get; set; }
    }

    public sealed class OptionalPacket
    {
        public List<string> Names { get; set; } = [];
    }
    [TestCase(false,false)]
    [TestCase(true,false)]
    [TestCase(false,true)]
    [TestCase(true,true)]
    public async Task Uses_derived_enumerator_when_parent_or_child_has_required_members(bool unwrapped, bool indent)
    {
        var strings = new Source<string>("a<&", null, "", new string('b', 20_000));
        var packet = unwrapped ? new Packet { Names = strings } : new Packet { Wrapped = strings };
        await Check(packet, strings, indent);
        var entries = new Source<Entry>(new Entry(), null, new Entry { Url = "urn:<&>" });
        var directory = unwrapped ? new Directory { Entries = entries } : new Directory { Wrapped = entries };
        await Check(directory, entries, indent);

        var empty = new Source<string> { "hidden" };
        await Check(unwrapped ? new Packet { Names = empty } : new Packet { Wrapped = empty }, empty, indent);
    }

    [Test]
    public async Task Speculative_pipe_sizing_and_compiled_writers_do_not_replay_or_bypass_a_derived_list()
    {
        var source = new Source<string>("wire");
        await Check(new OptionalPacket { Names = source }, source, indent: false);
    }

    private static async Task Check<T, TItem>(T model, Source<TItem> source, bool indent)
    {
        var options = new XmlSerializerOptions
        {
            WriteIndented = indent, DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull,
        };
        var general = new XmlSerializerOptions(options) { UseXsiTypeDiscriminator = true };
        byte[] expected = XmlSerializer.SerializeToUtf8Bytes(model, general);
        source.Started.ShouldBe(1);
        source.Disposed.ShouldBe(1);
        int calls = 1;
        void Verify(byte[] actual)
        {
            actual.ShouldBe(expected);
            source.Started.ShouldBe(++calls);
            source.Disposed.ShouldBe(calls);
        }

        for (int i = 0; i < 3; i++)
        {
            Verify(XmlSerializer.SerializeToUtf8Bytes(model, options));
            Verify(Encoding.UTF8.GetBytes(XmlSerializer.Serialize(model, options)));
            if (indent) continue;
            var sink = new ArrayBufferWriter<byte>();
            using (var writer = CoreUtf8XmlWriter.Create(sink, options))
                XmlSerializer.Serialize(writer, model, options);
            Verify(sink.WrittenSpan.ToArray());
        }
        ReflectionFastWrite.TryGetStreamingPlan(model, typeof(T), options, null, out _).ShouldBeTrue();
        using var memory = new MemoryStream();
        XmlSerializer.Serialize(memory, model, options);
        Verify(memory.ToArray());
        memory.SetLength(0);
        await XmlSerializer.SerializeAsync(memory, model, options);
        Verify(memory.ToArray());
        memory.SetLength(0);
        var pipe = PipeWriter.Create(memory, new StreamPipeWriterOptions(leaveOpen: true));
        await XmlSerializer.SerializeAsync(pipe, model, options);
        await pipe.CompleteAsync();
        Verify(memory.ToArray());

        memory.SetLength(0);
        var root = new List<T> { model };
        byte[] rootXml = XmlSerializer.SerializeToUtf8Bytes(root, general);
        calls++;
        await XmlSerializer.SerializeAsync(memory, root, options);
        memory.ToArray().ShouldBe(rootXml);
        source.Started.ShouldBe(calls + 1);
        source.Disposed.ShouldBe(source.Started);
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task Optional_list_cancellation_bypasses_synchronous_memory_and_size_shortcuts(bool usePipe)
    {
        using var cts = new CancellationTokenSource();
        var source = new Source<string>("first", "second") { BeforeItem = cts.Cancel };
        var value = new OptionalPacket { Names = source };
        using var memory = new MemoryStream();
        if (usePipe)
        {
            var pipe = PipeWriter.Create(memory, new StreamPipeWriterOptions(leaveOpen: true));
            await Should.ThrowAsync<OperationCanceledException>(() =>
                XmlSerializer.SerializeAsync(pipe, value, cancellationToken: cts.Token));
            await pipe.CompleteAsync();
        }
        else
        {
            await Should.ThrowAsync<OperationCanceledException>(() =>
                XmlSerializer.SerializeAsync(memory, value, cancellationToken: cts.Token));
        }
        ((source.Started, source.Yielded, source.Disposed)).ShouldBe((1, 1, 1));
    }

    [Test]
    public async Task Enumeration_stops_on_cancellation_and_completed_reader()
    {
        using var cts = new CancellationTokenSource();
        var canceling = new Source<string>("first", "second") { BeforeItem = cts.Cancel };
        using var memory = new MemoryStream();
        await Should.ThrowAsync<OperationCanceledException>(() =>
            XmlSerializer.SerializeAsync(memory, new Packet { Names = canceling }, cancellationToken: cts.Token));
        ((canceling.Started, canceling.Yielded, canceling.Disposed)).ShouldBe((1, 1, 1));

        var stopping = new Source<string>(new string('a', 100_000), "second");
        var pipe = new Pipe();
        await pipe.Reader.CompleteAsync();
        await XmlSerializer.SerializeAsync(pipe.Writer, new Packet { Names = stopping },
            new XmlSerializerOptions { DefaultBufferSize = 256 });
        await pipe.Writer.CompleteAsync();
        ((stopping.Started, stopping.Yielded, stopping.Disposed)).ShouldBe((1, 1, 1));
    }

    [Test]
    public async Task Invalid_element_type_and_missing_required_attribute_dispose_the_enumerator()
    {
        var invalid = new Source<string>(123);
        var packet = new Packet { Wrapped = invalid };
        var expected = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() =>
            XmlSerializer.Serialize(packet, new XmlSerializerOptions { UseXsiTypeDiscriminator = true }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlSerializer.Serialize(packet)).Message.ShouldBe(expected.Message);
        using var memory = new MemoryStream();
        (await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentException>(() =>
            XmlSerializer.SerializeAsync(memory, packet))).Message.ShouldBe(expected.Message);
        ((invalid.Started, invalid.Disposed)).ShouldBe((3, 3));

        var entries = new Source<Entry>(new Entry { Url = null! }, new Entry());
        var directory = new Directory { Entries = entries };
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => XmlSerializer.SerializeAsync(memory, directory));
        ((entries.Started, entries.Yielded, entries.Disposed)).ShouldBe((1, 1, 1));
    }
}
