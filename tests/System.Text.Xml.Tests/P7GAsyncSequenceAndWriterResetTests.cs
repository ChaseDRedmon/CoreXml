using System.Buffers;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml.Linq;
using Xunit;

namespace System.Text.Xml.Tests.P7GModels
{
    public sealed class SequenceItem
    {
        [XmlAttribute("id")]
        public int Id { get; set; }

        public string Label { get; set; } = string.Empty;
    }

    public sealed class NestedAsyncEnvelope
    {
        public string BatchId { get; set; } = string.Empty;

        [XmlArrayItem("Entry")]
        public IAsyncEnumerable<SequenceItem>? Entries { get; set; }

        [XmlElement("Num", IsUnwrapped = true)]
        public IAsyncEnumerable<int>? Numbers { get; set; }
    }

    public sealed class ConcreteIntAsyncSequence : IAsyncEnumerable<int>
    {
        private readonly int[] _values;

        public ConcreteIntAsyncSequence()
            : this([10, 20])
        {
        }

        public ConcreteIntAsyncSequence(params int[] values) => _values = values;

        public async IAsyncEnumerator<int> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        {
            foreach (int v in _values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Yield();
                yield return v;
            }
        }
    }

    public sealed class ConcreteAsyncEnvelope
    {
        public string Tag { get; set; } = string.Empty;

        public ConcreteIntAsyncSequence? Items { get; set; }
    }

    [XmlSerializable(typeof(SequenceItem))]
    [XmlSerializable(typeof(NestedAsyncEnvelope))]
    [XmlSerializable(typeof(ConcreteIntAsyncSequence))]
    [XmlSerializable(typeof(ConcreteAsyncEnvelope))]
    public partial class P7GSequenceContext : XmlSerializerContext;
}

namespace System.Text.Xml.Tests
{
    using System.Text.Xml.Tests.P7GModels;

    public sealed class P7GAsyncSequenceAndWriterResetTests
    {
        private sealed class TrackedAsyncEnumerable<T>(
            Func<CancellationToken, IAsyncEnumerable<T>> factory,
            Action onDisposed) : IAsyncEnumerable<T>
        {
            public int Disposals { get; private set; }

            public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default)
                => new Enumerator(factory(cancellationToken).GetAsyncEnumerator(cancellationToken), () =>
                {
                    Disposals++;
                    onDisposed();
                });

            private sealed class Enumerator(IAsyncEnumerator<T> inner, Action onDisposed) : IAsyncEnumerator<T>
            {
                public T Current => inner.Current;
                public ValueTask<bool> MoveNextAsync() => inner.MoveNextAsync();
                public async ValueTask DisposeAsync()
                {
                    try { await inner.DisposeAsync().ConfigureAwait(false); }
                    finally { onDisposed(); }
                }
            }
        }

        private static async IAsyncEnumerable<T> YieldItems<T>(IEnumerable<T> items, [EnumeratorCancellation] CancellationToken ct = default)
        {
            foreach (T item in items)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Yield();
                yield return item;
            }
        }

        [Fact]
        public async Task SerializeAsyncEnumerable_WrappedDocument_Stream_And_Pipe_RoundTrip_Reflection_And_SourceGen()
        {
            // 1. Scalar IAsyncEnumerable<int> round-trips with DeserializeAsyncEnumerable<int> and Deserialize<List<int>>
            using var scalarStream = new MemoryStream();
            await XmlSerializer.SerializeAsyncEnumerable(scalarStream, YieldItems([10, 20, 30]));
            Assert.True(scalarStream.CanWrite);
            string scalarXml = Encoding.UTF8.GetString(scalarStream.ToArray());
            Assert.Equal("<List><Item>10</Item><Item>20</Item><Item>30</Item></List>", scalarXml);

            scalarStream.Position = 0;
            var readBack = new List<int>();
            await foreach (int n in XmlSerializer.DeserializeAsyncEnumerable<int>(scalarStream))
                readBack.Add(n);
            Assert.Equal([10, 20, 30], readBack);

            // 2. Complex POCO sequence via Stream & PipeWriter (reflection vs source-gen vs explicit XmlTypeInfo<T>)
            SequenceItem[] payload = [new() { Id = 1, Label = "alpha" }, new() { Id = 2, Label = "beta\nline2" }];
            using var reflStream = new MemoryStream();
            await XmlSerializer.SerializeAsyncEnumerable(reflStream, YieldItems(payload), XmlAsyncSequenceMode.WrappedDocument);
            string reflXml = Encoding.UTF8.GetString(reflStream.ToArray());

            using var genStream = new MemoryStream();
            await XmlSerializer.SerializeAsyncEnumerable(genStream, YieldItems(payload), P7GSequenceContext.Default, XmlAsyncSequenceMode.WrappedDocument);
            string genXml = Encoding.UTF8.GetString(genStream.ToArray());
            Assert.Equal(reflXml, genXml);

            var pipe = new Pipe();
            await XmlSerializer.SerializeAsyncEnumerable(pipe.Writer, YieldItems(payload), P7GSequenceContext.Default, XmlAsyncSequenceMode.WrappedDocument);
            await pipe.Writer.CompleteAsync();
            var pipeDeserialized = await XmlSerializer.DeserializeAsync<List<SequenceItem>>(pipe.Reader, P7GSequenceContext.Default);
            await pipe.Reader.CompleteAsync();
            Assert.Equal(2, pipeDeserialized!.Count);
            Assert.Equal("alpha", pipeDeserialized[0].Label);
            Assert.Equal("beta\nline2", pipeDeserialized[1].Label);

            // 3. Explicit XmlTypeInfo<T> + indentation + empty sequence
            var indented = new XmlSerializerOptions { WriteIndented = true };
            using var emptyStream = new MemoryStream();
            await XmlSerializer.SerializeAsyncEnumerable(emptyStream, YieldItems(Array.Empty<SequenceItem>()), indented, P7GSequenceContext.Default.SequenceItem);
            Assert.Equal("<List />", Encoding.UTF8.GetString(emptyStream.ToArray()));

            using var indentedStream = new MemoryStream();
            await XmlSerializer.SerializeAsyncEnumerable(indentedStream, YieldItems(payload), indented, P7GSequenceContext.Default.SequenceItem);
            string indentedXml = Encoding.UTF8.GetString(indentedStream.ToArray());
            Assert.Equal(2, XDocument.Parse(indentedXml).Root!.Elements("Item").Count());

            // 4. Invalid mode rejected
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                XmlSerializer.SerializeAsyncEnumerable(new MemoryStream(), YieldItems([1]), (XmlAsyncSequenceMode)99));
        }

        [Fact]
        public async Task SerializeAsyncEnumerable_FramedDocuments_Uses_RecordSeparator_And_Never_Collides_With_Newlines()
        {
            SequenceItem[] payload =
            [
                new() { Id = 1, Label = "line1\nline2\r\nline3" },
                new() { Id = 2, Label = "second" }
            ];
            var indented = new XmlSerializerOptions { WriteIndented = true };

            // Stream + PipeWriter with indentation & embedded newlines in content
            using var stream = new MemoryStream();
            await XmlSerializer.SerializeAsyncEnumerable(stream, YieldItems(payload), XmlAsyncSequenceMode.FramedDocuments, indented);
            byte[] streamBytes = stream.ToArray();

            var pipe = new Pipe();
            await XmlSerializer.SerializeAsyncEnumerable(pipe.Writer, YieldItems(payload), P7GSequenceContext.Default, XmlAsyncSequenceMode.FramedDocuments);
            await pipe.Writer.CompleteAsync();
            using var pipeCopy = new MemoryStream();
            await pipe.Reader.CopyToAsync(pipeCopy);
            await pipe.Reader.CompleteAsync();

            // Verify 0x1E framing cleanly splits into independent well-formed XML documents
            static List<SequenceItem> ParseFrames(byte[] data, XmlSerializerContext? ctx = null)
            {
                Assert.True(data.Length > 0 && data[0] == 0x1E);
                var result = new List<SequenceItem>();
                int start = 0;
                while (start < data.Length)
                {
                    Assert.Equal(0x1E, data[start]);
                    int next = Array.IndexOf(data, (byte)0x1E, start + 1);
                    int end = next < 0 ? data.Length : next;
                    string docText = Encoding.UTF8.GetString(data, start + 1, end - start - 1);
                    // Each frame must be an independent well-formed XML 1.0 document
                    _ = XDocument.Parse(docText);
                    var item = ctx is null
                        ? XmlSerializer.Deserialize<SequenceItem>(docText)!
                        : XmlSerializer.Deserialize<SequenceItem>(docText, ctx)!;
                    result.Add(item);
                    start = end;
                }
                return result;
            }

            List<SequenceItem> fromStream = ParseFrames(streamBytes);
            Assert.Equal(2, fromStream.Count);
            Assert.Equal("line1\nline2\r\nline3", fromStream[0].Label);
            Assert.Equal("second", fromStream[1].Label);

            List<SequenceItem> fromPipe = ParseFrames(pipeCopy.ToArray(), P7GSequenceContext.Default);
            Assert.Equal(2, fromPipe.Count);
            Assert.Equal(2, fromPipe[1].Id);

            // Empty FramedDocuments emits 0 bytes
            using var emptyFramed = new MemoryStream();
            await XmlSerializer.SerializeAsyncEnumerable(emptyFramed, YieldItems(Array.Empty<SequenceItem>()), XmlAsyncSequenceMode.FramedDocuments);
            Assert.Empty(emptyFramed.ToArray());
        }

        [Fact]
        public async Task SerializeAsyncEnumerable_Enforces_Backpressure_EarlyStop_Cancellation_And_Disposal()
        {
            // 1. Backpressure: tiny Pipe pauses producer until reader drains
            var bpPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 64, resumeWriterThreshold: 32, useSynchronizationContext: false));
            int yielded = 0;
            int bpDisposed = 0;
            var producerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var bpSeq = new TrackedAsyncEnumerable<SequenceItem>(ct => ProduceMany(ct), () => bpDisposed++);

            async IAsyncEnumerable<SequenceItem> ProduceMany([EnumeratorCancellation] CancellationToken ct)
            {
                for (int i = 0; i < 40; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    yielded++;
                    if (yielded == 1) producerStarted.TrySetResult();
                    yield return new SequenceItem { Id = i, Label = new string('x', 40) };
                    await Task.Yield();
                }
            }

            Task writeTask = XmlSerializer.SerializeAsyncEnumerable(bpPipe.Writer, bpSeq, P7GSequenceContext.Default);
            await producerStarted.Task;
            await Task.Delay(30);
            Assert.True(yielded < 40, $"Expected backpressure to pause producer, but yielded={yielded}.");

            // Drain pipe and confirm producer finishes and disposes cleanly
            using var drained = new MemoryStream();
            Task readTask = bpPipe.Reader.CopyToAsync(drained);
            await writeTask;
            await bpPipe.Writer.CompleteAsync();
            await readTask;
            await bpPipe.Reader.CompleteAsync();
            Assert.Equal(40, yielded);
            Assert.Equal(1, bpDisposed);
            Assert.Equal(40, XmlSerializer.Deserialize<List<SequenceItem>>(drained.ToArray(), P7GSequenceContext.Default)!.Count);

            // 2. Early PipeReader completion stops producer and disposes enumerator
            var stopPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 32, resumeWriterThreshold: 16, useSynchronizationContext: false));
            int stopDisposed = 0;
            int stopYielded = 0;
            var firstItemYielded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var stopSeq = new TrackedAsyncEnumerable<SequenceItem>(ct => Infinite(ct), () => stopDisposed++);

            async IAsyncEnumerable<SequenceItem> Infinite([EnumeratorCancellation] CancellationToken ct)
            {
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    stopYielded++;
                    if (stopYielded == 1) firstItemYielded.TrySetResult();
                    yield return new SequenceItem { Id = stopYielded, Label = new string('z', 48) };
                    await Task.Yield();
                }
            }

            Task stopWrite = XmlSerializer.SerializeAsyncEnumerable(stopPipe.Writer, stopSeq, P7GSequenceContext.Default);
            await firstItemYielded.Task;
            await stopPipe.Reader.CompleteAsync();
            await stopWrite;
            Assert.Equal(1, stopDisposed);

            // 3. Cancellation disposes enumerator cleanly
            using var cts = new CancellationTokenSource();
            int cancelDisposed = 0;
            var cancelSeq = new TrackedAsyncEnumerable<int>(ct => CancelAfterTwo(ct), () => cancelDisposed++);

            async IAsyncEnumerable<int> CancelAfterTwo([EnumeratorCancellation] CancellationToken ct)
            {
                yield return 1;
                yield return 2;
                await cts.CancelAsync();
                ct.ThrowIfCancellationRequested();
                yield return 3;
            }

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                XmlSerializer.SerializeAsyncEnumerable(new MemoryStream(), cancelSeq, cancellationToken: cts.Token));
            Assert.Equal(1, cancelDisposed);

            // 4. Producer fault propagates and disposes enumerator
            int faultDisposed = 0;
            var faultSeq = new TrackedAsyncEnumerable<int>(_ => Faulting(), () => faultDisposed++);

            static async IAsyncEnumerable<int> Faulting()
            {
                yield return 1;
                await Task.Yield();
                throw new InvalidOperationException("producer boom");
            }

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                XmlSerializer.SerializeAsyncEnumerable(new MemoryStream(), faultSeq));
            Assert.Equal("producer boom", ex.Message);
            Assert.Equal(1, faultDisposed);
        }

        [Fact]
        public async Task Nested_IAsyncEnumerable_Streams_Async_And_Rejects_Sync_And_Deserialize()
        {
            int entriesDisposed = 0;
            int numsDisposed = 0;

            NestedAsyncEnvelope MakeEnvelope() => new()
            {
                BatchId = "b-42",
                Entries = new TrackedAsyncEnumerable<SequenceItem>(
                    ct => YieldItems([new SequenceItem { Id = 1, Label = "one" }, new SequenceItem { Id = 2, Label = "two" }], ct),
                    () => entriesDisposed++),
                Numbers = new TrackedAsyncEnumerable<int>(
                    ct => YieldItems([7, 8, 9], ct),
                    () => numsDisposed++)
            };

            // Reflection Stream
            using var reflStream = new MemoryStream();
            await XmlSerializer.SerializeAsync(reflStream, MakeEnvelope());
            string reflXml = Encoding.UTF8.GetString(reflStream.ToArray());

            // Source-generated PipeWriter (AOT-safe WithAsyncEnumerable<TItem>())
            var pipe = new Pipe();
            await XmlSerializer.SerializeAsync(pipe.Writer, MakeEnvelope(), P7GSequenceContext.Default);
            await pipe.Writer.CompleteAsync();
            using var genStream = new MemoryStream();
            await pipe.Reader.CopyToAsync(genStream);
            await pipe.Reader.CompleteAsync();
            string genXml = Encoding.UTF8.GetString(genStream.ToArray());

            Assert.Equal(reflXml, genXml);
            Assert.Equal(
                "<NestedAsyncEnvelope><BatchId>b-42</BatchId><Entries><Entry id=\"1\"><Label>one</Label></Entry><Entry id=\"2\"><Label>two</Label></Entry></Entries><Num>7</Num><Num>8</Num><Num>9</Num></NestedAsyncEnvelope>",
                genXml);
            Assert.Equal(2, entriesDisposed);
            Assert.Equal(2, numsDisposed);

            // Sync Serialize rejects nested and root IAsyncEnumerable<T>
            Assert.Throws<NotSupportedException>(() => XmlSerializer.Serialize(MakeEnvelope()));
            Assert.Throws<NotSupportedException>(() => XmlSerializer.Serialize(MakeEnvelope(), P7GSequenceContext.Default));
            Assert.Throws<NotSupportedException>(() => XmlSerializer.Serialize(YieldItems([1, 2])));

            // Sync deserialization and root IAsyncEnumerable<T> remain rejected; async nested IAsyncEnumerable<T> pull reads succeed (P18.5)
            Assert.Throws<NotSupportedException>(() => XmlSerializer.Deserialize<NestedAsyncEnvelope>(genXml));
            Assert.Throws<NotSupportedException>(() => XmlSerializer.Deserialize<IAsyncEnumerable<int>>("<List><Item>1</Item></List>"));
            await Assert.ThrowsAsync<NotSupportedException>(async () =>
                await XmlSerializer.DeserializeAsync<IAsyncEnumerable<int>>(new MemoryStream("<List><Item>1</Item></List>"u8.ToArray())));

            byte[] genBytes = Encoding.UTF8.GetBytes(genXml);
            NestedAsyncEnvelope? reflBack = await XmlSerializer.DeserializeAsync<NestedAsyncEnvelope>(new MemoryStream(genBytes));
            Assert.NotNull(reflBack);
            Assert.Equal("b-42", reflBack!.BatchId);
            List<SequenceItem> reflEntries = [];
            await foreach (SequenceItem e in reflBack.Entries!) reflEntries.Add(e);
            Assert.Equal(2, reflEntries.Count);
            Assert.Equal((1, "one"), (reflEntries[0].Id, reflEntries[0].Label));
            Assert.Equal((2, "two"), (reflEntries[1].Id, reflEntries[1].Label));
            List<int> reflNums = [];
            await foreach (int n in reflBack.Numbers!) reflNums.Add(n);
            Assert.Equal([7, 8, 9], reflNums);

            NestedAsyncEnvelope? genBack = await XmlSerializer.DeserializeAsync<NestedAsyncEnvelope>(new MemoryStream(genBytes), P7GSequenceContext.Default);
            Assert.NotNull(genBack);
            Assert.Equal("b-42", genBack!.BatchId);
            List<SequenceItem> genEntries = [];
            await foreach (SequenceItem e in genBack.Entries!) genEntries.Add(e);
            Assert.Equal(2, genEntries.Count);
            Assert.Equal((2, "two"), (genEntries[1].Id, genEntries[1].Label));
            List<int> genNums = [];
            await foreach (int n in genBack.Numbers!) genNums.Add(n);
            Assert.Equal([7, 8, 9], genNums);
        }

        [Fact]
        public async Task Concrete_IAsyncEnumerable_Class_Never_Misclassified_As_Poco_In_FastPath_Or_SourceGen()
        {
            // Root concrete IAsyncEnumerable<int> class (does NOT implement non-generic IEnumerable)
            using (var rootStream = new MemoryStream())
            {
                await XmlSerializer.SerializeAsync(rootStream, new ConcreteIntAsyncSequence(4, 5));
                Assert.Equal("<ConcreteIntAsyncSequence><Item>4</Item><Item>5</Item></ConcreteIntAsyncSequence>", Encoding.UTF8.GetString(rootStream.ToArray()));
            }

            // Nested concrete IAsyncEnumerable<int> property (reflection + source-gen)
            var env = new ConcreteAsyncEnvelope { Tag = "t1", Items = new ConcreteIntAsyncSequence(11, 22) };
            using (var reflStream = new MemoryStream())
            {
                await XmlSerializer.SerializeAsync(reflStream, env);
                Assert.Equal("<ConcreteAsyncEnvelope><Tag>t1</Tag><Items><Item>11</Item><Item>22</Item></Items></ConcreteAsyncEnvelope>",
                    Encoding.UTF8.GetString(reflStream.ToArray()));
            }

            using (var genStream = new MemoryStream())
            {
                await XmlSerializer.SerializeAsync(genStream, env, P7GSequenceContext.Default);
                Assert.Equal("<ConcreteAsyncEnvelope><Tag>t1</Tag><Items><Item>11</Item><Item>22</Item></Items></ConcreteAsyncEnvelope>",
                    Encoding.UTF8.GetString(genStream.ToArray()));
            }

            // List<ConcreteIntAsyncSequence> streams asynchronously rather than emitting empty POCOs
            using (var listStream = new MemoryStream())
            {
                var list = new List<ConcreteIntAsyncSequence> { new(1, 2) };
                await XmlSerializer.SerializeAsync(listStream, list);
                Assert.Equal("<List><Item><Item>1</Item><Item>2</Item></Item></List>", Encoding.UTF8.GetString(listStream.ToArray()));
            }

            // Sync Serialize must throw NotSupportedException (never emit empty <ConcreteIntAsyncSequence /> or <Items />)
            Assert.Throws<NotSupportedException>(() => XmlSerializer.Serialize(new ConcreteIntAsyncSequence(1)));
            Assert.Throws<NotSupportedException>(() => XmlSerializer.Serialize(new ConcreteIntAsyncSequence(1), P7GSequenceContext.Default));
            Assert.Throws<NotSupportedException>(() => XmlSerializer.Serialize(env));
            Assert.Throws<NotSupportedException>(() => XmlSerializer.Serialize(env, P7GSequenceContext.Default));
            Assert.Throws<NotSupportedException>(() => XmlSerializer.Serialize(new List<ConcreteIntAsyncSequence> { new(1) }));

            // Sync & Async Deserialize must throw NotSupportedException (never instantiate ConcreteIntAsyncSequence as a POCO)
            Assert.Throws<NotSupportedException>(() => XmlSerializer.Deserialize<ConcreteIntAsyncSequence>("<List><Item>1</Item></List>"));
            Assert.Throws<NotSupportedException>(() => XmlSerializer.Deserialize<ConcreteIntAsyncSequence>("<List><Item>1</Item></List>", P7GSequenceContext.Default));
            Assert.Throws<NotSupportedException>(() => XmlSerializer.Deserialize<ConcreteAsyncEnvelope>("<ConcreteAsyncEnvelope><Tag>t1</Tag><Items /></ConcreteAsyncEnvelope>"));
            Assert.Throws<NotSupportedException>(() => XmlSerializer.Deserialize<ConcreteAsyncEnvelope>("<ConcreteAsyncEnvelope><Tag>t1</Tag><Items /></ConcreteAsyncEnvelope>", P7GSequenceContext.Default));
            await Assert.ThrowsAsync<NotSupportedException>(async () =>
                await XmlSerializer.DeserializeAsync<ConcreteIntAsyncSequence>(new MemoryStream("<List><Item>1</Item></List>"u8.ToArray())));
            await Assert.ThrowsAsync<NotSupportedException>(async () =>
                await XmlSerializer.DeserializeAsync<ConcreteAsyncEnvelope>(new MemoryStream("<ConcreteAsyncEnvelope><Tag>t1</Tag><Items /></ConcreteAsyncEnvelope>"u8.ToArray())));
        }

        [Fact]
        public void Utf8XmlWriter_Reset_Options_StateIsolation_FaultRecovery_Reentry_And_Disposal()
        {
            // Options defaults & validation
            XmlWriterOptions defaults = default;
            Assert.Equal(Xml10Edition.Fifth, defaults.XmlEdition);
            Assert.Equal(64, defaults.MaxDepth);
            Assert.Equal(1024, defaults.MaxNameLength);
            Assert.Equal(256, defaults.MaxAttributes);
            Assert.Equal(16 * 1024 * 1024, defaults.MaxDocumentBytes);
            Assert.False(defaults.NamespaceMode);
            Assert.False(defaults.LexicalMode);
            Assert.Throws<ArgumentOutOfRangeException>(() => new XmlWriterOptions { XmlEdition = (Xml10Edition)99 });
            Assert.Throws<ArgumentOutOfRangeException>(() => new XmlWriterOptions { MaxDepth = -1 });
            Assert.Throws<ArgumentOutOfRangeException>(() => new XmlWriterOptions { MaxAttributes = -1 });

            var sink1 = new ArrayBufferWriter<byte>();
            using var writer = new Utf8XmlWriter(sink1, new XmlWriterOptions
            {
                XmlEdition = Xml10Edition.Fifth,
                NamespaceMode = true,
                LexicalMode = true,
                MaxDepth = 8
            });

            // Doc 1: Fifth Edition name (\u2070 is valid 5e NameChar, invalid 4e), namespace prefix p, lexical comment
            writer.XmlDeclaration(includeEncoding: true, standalone: null);
            writer.Comment("doc1");
            writer.StartElement("p:r\u2070");
            writer.Attribute("xmlns:p", "urn:one");
            writer.Attribute("p:a", "1");
            writer.EndElement();
            writer.Complete();
            string doc1 = Encoding.UTF8.GetString(sink1.WrittenSpan);
            Assert.Contains("<!--doc1-->", doc1);
            Assert.Contains("p:r\u2070", doc1);
            Assert.True(writer.BytesWritten > 0);

            // Reset to sink2 with Fourth Edition, NamespaceMode=false, LexicalMode=false, MaxAttributes=0
            var sink2 = new ArrayBufferWriter<byte>();
            writer.Reset(sink2, new XmlWriterOptions
            {
                XmlEdition = Xml10Edition.Fourth,
                NamespaceMode = false,
                LexicalMode = false,
                MaxAttributes = 0
            });
            Assert.Equal(0, writer.BytesWritten);

            // Verify zero edition/name-cache leakage: 5e-only name rejected under 4e
            Assert.Throws<ArgumentException>(() => writer.StartElement("r\u2070"));

            // Writer is now faulted; confirm faulted state rejects writes until Reset
            Assert.Throws<InvalidOperationException>(() => writer.StartElement("ok"));

            // Recover via Reset() on a fresh sink3 with MaxAttributes=0 and verify lexical/namespace/attribute isolation
            var sink3 = new ArrayBufferWriter<byte>();
            writer.Reset(sink3);
            Assert.Equal(0, writer.BytesWritten);
            Assert.Throws<InvalidOperationException>(() => writer.Comment("not allowed"));

            // Recover again, verify NamespaceMode=false rejects colons and MaxAttributes=0 rejects attributes
            var sink4 = new ArrayBufferWriter<byte>();
            writer.Reset(sink4);
            writer.StartElement("clean");
            Assert.Throws<InvalidOperationException>(() => writer.Attribute("a", "1"));

            // Recover with NamespaceMode=true and verify previous prefix 'p' from doc1 did NOT leak
            var sink5 = new ArrayBufferWriter<byte>();
            writer.Reset(sink5, new XmlWriterOptions { NamespaceMode = true });
            writer.StartElement("p:unbound");
            Assert.Throws<FormatException>(() => writer.EndElement());

            // Recover and write a clean complete doc5
            var sink6 = new ArrayBufferWriter<byte>();
            writer.Reset(sink6, new XmlWriterOptions { NamespaceMode = true });
            writer.StartElement("root");
            writer.Attribute("xmlns", "urn:fresh");
            writer.Text("ok");
            writer.EndElement();
            writer.Complete();
            Assert.Equal("<root xmlns=\"urn:fresh\">ok</root>", Encoding.UTF8.GetString(sink6.WrittenSpan));

            // Null sink rejected before mutating state
            Assert.Throws<ArgumentNullException>(() => writer.Reset(null!));

            // Sink callback reentry rejected
            var reentrySink = new ReentrantSink();
            writer.Reset(reentrySink, default);
            reentrySink.OnAdvance = () => Assert.Throws<InvalidOperationException>(() => writer.Reset());
            writer.StartElement("x");
            writer.EndElement();
            writer.Complete();
            Assert.True(reentrySink.CallbackRan);

            // Dispose releases state, leaves borrowed sink intact, rejects further ops, and is idempotent
            writer.Dispose();
            writer.Dispose();
            Assert.Throws<ObjectDisposedException>(() => writer.Reset());
            Assert.Throws<ObjectDisposedException>(() => writer.StartElement("after"));
        }

        [Fact]
        public async Task Utf8XmlStreamWriter_Reset_Options_InFlightGuard_And_Disposal()
        {
            using var s1 = new MemoryStream();
            await using var writer = new Utf8XmlStreamWriter(s1, new XmlWriterOptions
            {
                XmlEdition = Xml10Edition.Fifth,
                NamespaceMode = true,
                LexicalMode = true
            });
            await writer.StartElementAsync("p:root");
            await writer.AttributeAsync("xmlns:p", "urn:s1");
            await writer.TextAsync("v1");
            await writer.EndElementAsync();
            await writer.CompleteAsync();
            Assert.Equal("<p:root xmlns:p=\"urn:s1\">v1</p:root>", Encoding.UTF8.GetString(s1.ToArray()));
            Assert.True(writer.CompletedWriteBytes > 0);
            Assert.True(s1.CanWrite);

            // Reset to s2 with Fourth Edition + NamespaceMode=false + LexicalMode=false
            using var s2 = new MemoryStream();
            writer.Reset(s2, new XmlWriterOptions { XmlEdition = Xml10Edition.Fourth, NamespaceMode = false, LexicalMode = false });
            Assert.Equal(0, writer.BytesWritten);
            Assert.Equal(0, writer.CompletedWriteBytes);
            await Assert.ThrowsAsync<InvalidOperationException>(() => writer.CommentAsync("blocked").AsTask());

            // Recover from fault via Reset(Stream)
            using var s3 = new MemoryStream();
            writer.Reset(s3);
            await writer.StartElementAsync("ok");
            await writer.TextAsync("recovered");
            await writer.EndElementAsync();
            await writer.CompleteAsync();
            Assert.Equal("<ok>recovered</ok>", Encoding.UTF8.GetString(s3.ToArray()));

            // In-flight overlap guard: Reset/Dispose during active WriteAsync throws InvalidOperationException
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var blocking = new BlockingWriteStream(entered, gate);
            writer.Reset(blocking);
            ValueTask inFlight = writer.StartElementAsync("inflight");
            await entered.Task;
            Assert.Throws<InvalidOperationException>(() => writer.Reset());
            Assert.Throws<InvalidOperationException>(() => writer.Dispose());
            gate.SetResult();
            await inFlight;
            await writer.EndElementAsync();
            await writer.CompleteAsync();

            // DisposeAsync leaves borrowed streams open and rejects post-disposal calls
            await writer.DisposeAsync();
            await writer.DisposeAsync();
            Assert.True(s1.CanWrite && s2.CanWrite && s3.CanWrite);
            Assert.Throws<ObjectDisposedException>(() => writer.Reset());
            await Assert.ThrowsAsync<ObjectDisposedException>(() => writer.StartElementAsync("after").AsTask());
        }

        private sealed class ReentrantSink : IBufferWriter<byte>
        {
            private readonly ArrayBufferWriter<byte> _inner = new();
            public Action? OnAdvance { get; set; }
            public bool CallbackRan { get; private set; }
            public void Advance(int count)
            {
                _inner.Advance(count);
                if (!CallbackRan && OnAdvance is not null)
                {
                    CallbackRan = true;
                    OnAdvance();
                }
            }
            public Memory<byte> GetMemory(int sizeHint = 0) => _inner.GetMemory(sizeHint);
            public Span<byte> GetSpan(int sizeHint = 0) => _inner.GetSpan(sizeHint);
        }

        private sealed class BlockingWriteStream(TaskCompletionSource entered, TaskCompletionSource gate) : Stream
        {
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => 0;
            public override long Position { get => 0; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) { }
            public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                entered.TrySetResult();
                await gate.Task.ConfigureAwait(false);
            }
        }
    }
}
