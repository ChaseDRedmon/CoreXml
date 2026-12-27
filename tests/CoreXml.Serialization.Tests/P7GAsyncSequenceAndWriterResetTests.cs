using System.Buffers;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml.Linq;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests.P7GModels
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

namespace CoreXml.Tests
{
    using CoreXml.Tests.P7GModels;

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

        [Test]
        public async Task SerializeAsyncEnumerable_WrappedDocument_Stream_And_Pipe_RoundTrip_Reflection_And_SourceGen()
        {
            // 1. Scalar IAsyncEnumerable<int> round-trips with DeserializeAsyncEnumerable<int> and Deserialize<List<int>>
            using var scalarStream = new MemoryStream();
            await XmlSerializer.SerializeAsyncEnumerable(scalarStream, YieldItems([10, 20, 30]));
            scalarStream.CanWrite.ShouldBeTrue();
            string scalarXml = Encoding.UTF8.GetString(scalarStream.ToArray());
            scalarXml.ShouldBe("<List><Item>10</Item><Item>20</Item><Item>30</Item></List>");

            scalarStream.Position = 0;
            var readBack = new List<int>();
            await foreach (int n in XmlSerializer.DeserializeAsyncEnumerable<int>(scalarStream))
                readBack.Add(n);
            readBack.ShouldBe([10, 20, 30]);

            // 2. Complex POCO sequence via Stream & PipeWriter (reflection vs source-gen vs explicit XmlTypeInfo<T>)
            SequenceItem[] payload = [new() { Id = 1, Label = "alpha" }, new() { Id = 2, Label = "beta\nline2" }];
            using var reflStream = new MemoryStream();
            await XmlSerializer.SerializeAsyncEnumerable(reflStream, YieldItems(payload), XmlAsyncSequenceMode.WrappedDocument);
            string reflXml = Encoding.UTF8.GetString(reflStream.ToArray());

            using var genStream = new MemoryStream();
            await XmlSerializer.SerializeAsyncEnumerable(genStream, YieldItems(payload), P7GSequenceContext.Default, XmlAsyncSequenceMode.WrappedDocument);
            string genXml = Encoding.UTF8.GetString(genStream.ToArray());
            genXml.ShouldBe(reflXml);

            var pipe = new Pipe();
            await XmlSerializer.SerializeAsyncEnumerable(pipe.Writer, YieldItems(payload), P7GSequenceContext.Default, XmlAsyncSequenceMode.WrappedDocument);
            await pipe.Writer.CompleteAsync();
            var pipeDeserialized = await XmlSerializer.DeserializeAsync<List<SequenceItem>>(pipe.Reader, P7GSequenceContext.Default);
            await pipe.Reader.CompleteAsync();
            pipeDeserialized!.Count.ShouldBe(2);
            pipeDeserialized[0].Label.ShouldBe("alpha");
            pipeDeserialized[1].Label.ShouldBe("beta\nline2");

            // 3. Explicit XmlTypeInfo<T> + indentation + empty sequence
            var indented = new XmlSerializerOptions { WriteIndented = true };
            using var emptyStream = new MemoryStream();
            await XmlSerializer.SerializeAsyncEnumerable(emptyStream, YieldItems(Array.Empty<SequenceItem>()), indented, P7GSequenceContext.Default.SequenceItem);
            Encoding.UTF8.GetString(emptyStream.ToArray()).ShouldBe("<List />");

            using var indentedStream = new MemoryStream();
            await XmlSerializer.SerializeAsyncEnumerable(indentedStream, YieldItems(payload), indented, P7GSequenceContext.Default.SequenceItem);
            string indentedXml = Encoding.UTF8.GetString(indentedStream.ToArray());
            XDocument.Parse(indentedXml).Root!.Elements("Item").Count().ShouldBe(2);

            // 4. Invalid mode rejected
            await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentOutOfRangeException>(() =>
                XmlSerializer.SerializeAsyncEnumerable(new MemoryStream(), YieldItems([1]), (XmlAsyncSequenceMode)99));
        }

        [Test]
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
                (data.Length > 0 && data[0] == 0x1E).ShouldBeTrue();
                var result = new List<SequenceItem>();
                int start = 0;
                while (start < data.Length)
                {
                    data[start].ShouldBe((byte)0x1E);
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
            fromStream.Count.ShouldBe(2);
            fromStream[0].Label.ShouldBe("line1\nline2\r\nline3");
            fromStream[1].Label.ShouldBe("second");

            List<SequenceItem> fromPipe = ParseFrames(pipeCopy.ToArray(), P7GSequenceContext.Default);
            fromPipe.Count.ShouldBe(2);
            fromPipe[1].Id.ShouldBe(2);

            // Empty FramedDocuments emits 0 bytes
            using var emptyFramed = new MemoryStream();
            await XmlSerializer.SerializeAsyncEnumerable(emptyFramed, YieldItems(Array.Empty<SequenceItem>()), XmlAsyncSequenceMode.FramedDocuments);
            emptyFramed.ToArray().ShouldBeEmpty();
        }

        [Test]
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
            (yielded < 40).ShouldBeTrue($"Expected backpressure to pause producer, but yielded={yielded}.");

            // Drain pipe and confirm producer finishes and disposes cleanly
            using var drained = new MemoryStream();
            Task readTask = bpPipe.Reader.CopyToAsync(drained);
            await writeTask;
            await bpPipe.Writer.CompleteAsync();
            await readTask;
            await bpPipe.Reader.CompleteAsync();
            yielded.ShouldBe(40);
            bpDisposed.ShouldBe(1);
            XmlSerializer.Deserialize<List<SequenceItem>>(drained.ToArray(), P7GSequenceContext.Default)!.Count.ShouldBe(40);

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
            stopDisposed.ShouldBe(1);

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

            await Should.ThrowAsync<OperationCanceledException>(() =>
                XmlSerializer.SerializeAsyncEnumerable(new MemoryStream(), cancelSeq, cancellationToken: cts.Token));
            cancelDisposed.ShouldBe(1);

            // 4. Producer fault propagates and disposes enumerator
            int faultDisposed = 0;
            var faultSeq = new TrackedAsyncEnumerable<int>(_ => Faulting(), () => faultDisposed++);

            static async IAsyncEnumerable<int> Faulting()
            {
                yield return 1;
                await Task.Yield();
                throw new InvalidOperationException("producer boom");
            }

            var ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() =>
                XmlSerializer.SerializeAsyncEnumerable(new MemoryStream(), faultSeq));
            ex.Message.ShouldBe("producer boom");
            faultDisposed.ShouldBe(1);
        }

        [Test]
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

            genXml.ShouldBe(reflXml);
            genXml.ShouldBe(                "<NestedAsyncEnvelope><BatchId>b-42</BatchId><Entries><Entry id=\"1\"><Label>one</Label></Entry><Entry id=\"2\"><Label>two</Label></Entry></Entries><Num>7</Num><Num>8</Num><Num>9</Num></NestedAsyncEnvelope>");
            entriesDisposed.ShouldBe(2);
            numsDisposed.ShouldBe(2);

            // Sync Serialize rejects nested and root IAsyncEnumerable<T>
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Serialize(MakeEnvelope()));
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Serialize(MakeEnvelope(), P7GSequenceContext.Default));
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Serialize(YieldItems([1, 2])));

            // Sync deserialization and root IAsyncEnumerable<T> remain rejected; async nested IAsyncEnumerable<T> pull reads succeed (P18.5)
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Deserialize<NestedAsyncEnvelope>(genXml));
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Deserialize<IAsyncEnumerable<int>>("<List><Item>1</Item></List>"));
            await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(async () =>
                await XmlSerializer.DeserializeAsync<IAsyncEnumerable<int>>(new MemoryStream("<List><Item>1</Item></List>"u8.ToArray())));

            byte[] genBytes = Encoding.UTF8.GetBytes(genXml);
            NestedAsyncEnvelope? reflBack = await XmlSerializer.DeserializeAsync<NestedAsyncEnvelope>(new MemoryStream(genBytes));
            reflBack.ShouldNotBeNull();
            reflBack!.BatchId.ShouldBe("b-42");
            List<SequenceItem> reflEntries = [];
            await foreach (SequenceItem e in reflBack.Entries!) reflEntries.Add(e);
            reflEntries.Count.ShouldBe(2);
            ((reflEntries[0].Id, reflEntries[0].Label)).ShouldBe((1, "one"));
            ((reflEntries[1].Id, reflEntries[1].Label)).ShouldBe((2, "two"));
            List<int> reflNums = [];
            await foreach (int n in reflBack.Numbers!) reflNums.Add(n);
            reflNums.ShouldBe([7, 8, 9]);

            NestedAsyncEnvelope? genBack = await XmlSerializer.DeserializeAsync<NestedAsyncEnvelope>(new MemoryStream(genBytes), P7GSequenceContext.Default);
            genBack.ShouldNotBeNull();
            genBack!.BatchId.ShouldBe("b-42");
            List<SequenceItem> genEntries = [];
            await foreach (SequenceItem e in genBack.Entries!) genEntries.Add(e);
            genEntries.Count.ShouldBe(2);
            ((genEntries[1].Id, genEntries[1].Label)).ShouldBe((2, "two"));
            List<int> genNums = [];
            await foreach (int n in genBack.Numbers!) genNums.Add(n);
            genNums.ShouldBe([7, 8, 9]);
        }

        [Test]
        public async Task Concrete_IAsyncEnumerable_Class_Never_Misclassified_As_Poco_In_FastPath_Or_SourceGen()
        {
            // Root concrete IAsyncEnumerable<int> class (does NOT implement non-generic IEnumerable)
            using (var rootStream = new MemoryStream())
            {
                await XmlSerializer.SerializeAsync(rootStream, new ConcreteIntAsyncSequence(4, 5));
                Encoding.UTF8.GetString(rootStream.ToArray()).ShouldBe("<ConcreteIntAsyncSequence><Item>4</Item><Item>5</Item></ConcreteIntAsyncSequence>");
            }

            // Nested concrete IAsyncEnumerable<int> property (reflection + source-gen)
            var env = new ConcreteAsyncEnvelope { Tag = "t1", Items = new ConcreteIntAsyncSequence(11, 22) };
            using (var reflStream = new MemoryStream())
            {
                await XmlSerializer.SerializeAsync(reflStream, env);
                Encoding.UTF8.GetString(reflStream.ToArray()).ShouldBe("<ConcreteAsyncEnvelope><Tag>t1</Tag><Items><Item>11</Item><Item>22</Item></Items></ConcreteAsyncEnvelope>");
            }

            using (var genStream = new MemoryStream())
            {
                await XmlSerializer.SerializeAsync(genStream, env, P7GSequenceContext.Default);
                Encoding.UTF8.GetString(genStream.ToArray()).ShouldBe("<ConcreteAsyncEnvelope><Tag>t1</Tag><Items><Item>11</Item><Item>22</Item></Items></ConcreteAsyncEnvelope>");
            }

            // List<ConcreteIntAsyncSequence> streams asynchronously rather than emitting empty POCOs
            using (var listStream = new MemoryStream())
            {
                var list = new List<ConcreteIntAsyncSequence> { new(1, 2) };
                await XmlSerializer.SerializeAsync(listStream, list);
                Encoding.UTF8.GetString(listStream.ToArray()).ShouldBe("<List><Item><Item>1</Item><Item>2</Item></Item></List>");
            }

            // Sync Serialize must throw NotSupportedException (never emit empty <ConcreteIntAsyncSequence /> or <Items />)
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Serialize(new ConcreteIntAsyncSequence(1)));
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Serialize(new ConcreteIntAsyncSequence(1), P7GSequenceContext.Default));
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Serialize(env));
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Serialize(env, P7GSequenceContext.Default));
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Serialize(new List<ConcreteIntAsyncSequence> { new(1) }));

            // Sync & Async Deserialize must throw NotSupportedException (never instantiate ConcreteIntAsyncSequence as a POCO)
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Deserialize<ConcreteIntAsyncSequence>("<List><Item>1</Item></List>"));
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Deserialize<ConcreteIntAsyncSequence>("<List><Item>1</Item></List>", P7GSequenceContext.Default));
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Deserialize<ConcreteAsyncEnvelope>("<ConcreteAsyncEnvelope><Tag>t1</Tag><Items /></ConcreteAsyncEnvelope>"));
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Deserialize<ConcreteAsyncEnvelope>("<ConcreteAsyncEnvelope><Tag>t1</Tag><Items /></ConcreteAsyncEnvelope>", P7GSequenceContext.Default));
            await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(async () =>
                await XmlSerializer.DeserializeAsync<ConcreteIntAsyncSequence>(new MemoryStream("<List><Item>1</Item></List>"u8.ToArray())));
            await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(async () =>
                await XmlSerializer.DeserializeAsync<ConcreteAsyncEnvelope>(new MemoryStream("<ConcreteAsyncEnvelope><Tag>t1</Tag><Items /></ConcreteAsyncEnvelope>"u8.ToArray())));
        }

        [Test]
        public void Utf8XmlWriter_Reset_Options_StateIsolation_FaultRecovery_Reentry_And_Disposal()
        {
            // Options defaults & validation
            XmlWriterOptions defaults = default;
            defaults.XmlEdition.ShouldBe(Xml10Edition.Fifth);
            defaults.MaxDepth.ShouldBe(64);
            defaults.MaxNameLength.ShouldBe(1024);
            defaults.MaxAttributes.ShouldBe(256);
            defaults.MaxDocumentBytes.ShouldBe(16 * 1024 * 1024);
            defaults.NamespaceMode.ShouldBeFalse();
            defaults.LexicalMode.ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlWriterOptions { XmlEdition = (Xml10Edition)99 });
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlWriterOptions { MaxDepth = -1 });
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlWriterOptions { MaxAttributes = -1 });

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
            doc1.ShouldContain("<!--doc1-->",Shouldly.Case.Sensitive);
            doc1.ShouldContain("p:r\u2070",Shouldly.Case.Sensitive);
            (writer.BytesWritten > 0).ShouldBeTrue();

            // Reset to sink2 with Fourth Edition, NamespaceMode=false, LexicalMode=false, MaxAttributes=0
            var sink2 = new ArrayBufferWriter<byte>();
            writer.Reset(sink2, new XmlWriterOptions
            {
                XmlEdition = Xml10Edition.Fourth,
                NamespaceMode = false,
                LexicalMode = false,
                MaxAttributes = 0
            });
            writer.BytesWritten.ShouldBe(0);

            // Verify zero edition/name-cache leakage: 5e-only name rejected under 4e
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => writer.StartElement("r\u2070"));

            // Writer is now faulted; confirm faulted state rejects writes until Reset
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.StartElement("ok"));

            // Recover via Reset() on a fresh sink3 with MaxAttributes=0 and verify lexical/namespace/attribute isolation
            var sink3 = new ArrayBufferWriter<byte>();
            writer.Reset(sink3);
            writer.BytesWritten.ShouldBe(0);
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.Comment("not allowed"));

            // Recover again, verify NamespaceMode=false rejects colons and MaxAttributes=0 rejects attributes
            var sink4 = new ArrayBufferWriter<byte>();
            writer.Reset(sink4);
            writer.StartElement("clean");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => writer.Attribute("a", "1"));

            // Recover with NamespaceMode=true and verify previous prefix 'p' from doc1 did NOT leak
            var sink5 = new ArrayBufferWriter<byte>();
            writer.Reset(sink5, new XmlWriterOptions { NamespaceMode = true });
            writer.StartElement("p:unbound");
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => writer.EndElement());

            // Recover and write a clean complete doc5
            var sink6 = new ArrayBufferWriter<byte>();
            writer.Reset(sink6, new XmlWriterOptions { NamespaceMode = true });
            writer.StartElement("root");
            writer.Attribute("xmlns", "urn:fresh");
            writer.Text("ok");
            writer.EndElement();
            writer.Complete();
            Encoding.UTF8.GetString(sink6.WrittenSpan).ShouldBe("<root xmlns=\"urn:fresh\">ok</root>");

            // Null sink rejected before mutating state
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => writer.Reset(null!));

            // Sink callback reentry rejected
            var reentrySink = new ReentrantSink();
            writer.Reset(reentrySink, default);
            reentrySink.OnAdvance = () => ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.Reset());
            writer.StartElement("x");
            writer.EndElement();
            writer.Complete();
            reentrySink.CallbackRan.ShouldBeTrue();

            // Dispose releases state, leaves borrowed sink intact, rejects further ops, and is idempotent
            writer.Dispose();
            writer.Dispose();
            ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => writer.Reset());
            ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => writer.StartElement("after"));
        }

        [Test]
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
            Encoding.UTF8.GetString(s1.ToArray()).ShouldBe("<p:root xmlns:p=\"urn:s1\">v1</p:root>");
            (writer.CompletedWriteBytes > 0).ShouldBeTrue();
            s1.CanWrite.ShouldBeTrue();

            // Reset to s2 with Fourth Edition + NamespaceMode=false + LexicalMode=false
            using var s2 = new MemoryStream();
            writer.Reset(s2, new XmlWriterOptions { XmlEdition = Xml10Edition.Fourth, NamespaceMode = false, LexicalMode = false });
            writer.BytesWritten.ShouldBe(0);
            writer.CompletedWriteBytes.ShouldBe(0);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => writer.CommentAsync("blocked").AsTask());

            // Recover from fault via Reset(Stream)
            using var s3 = new MemoryStream();
            writer.Reset(s3);
            await writer.StartElementAsync("ok");
            await writer.TextAsync("recovered");
            await writer.EndElementAsync();
            await writer.CompleteAsync();
            Encoding.UTF8.GetString(s3.ToArray()).ShouldBe("<ok>recovered</ok>");

            // In-flight overlap guard: Reset/Dispose during active WriteAsync throws InvalidOperationException
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var blocking = new BlockingWriteStream(entered, gate);
            writer.Reset(blocking);
            ValueTask inFlight = writer.StartElementAsync("inflight");
            await entered.Task;
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.Reset());
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.Dispose());
            gate.SetResult();
            await inFlight;
            await writer.EndElementAsync();
            await writer.CompleteAsync();

            // DisposeAsync leaves borrowed streams open and rejects post-disposal calls
            await writer.DisposeAsync();
            await writer.DisposeAsync();
            (s1.CanWrite && s2.CanWrite && s3.CanWrite).ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => writer.Reset());
            await ShouldlyTestExtensions.ShouldThrowExactAsync<ObjectDisposedException>(() => writer.StartElementAsync("after").AsTask());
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
