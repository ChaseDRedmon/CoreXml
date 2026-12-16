using System.Buffers;
using System.IO.Pipelines;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SystemTextXml.TestSupport;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

[XmlRoot("async-order", Namespace = "urn:p7a")]
public sealed class RuntimeAsyncOrder
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    [XmlElement("customer", Namespace = "urn:p7a")]
    public string Customer { get; set; } = string.Empty;

    [XmlElement("item", Namespace = "urn:p7a", IsUnwrapped = true)]
    public List<string> Items { get; set; } = [];
}

[XmlSerializable(typeof(RuntimeAsyncOrder))]
public sealed partial class RuntimeAsyncOrderContext : XmlSerializerContext;

public sealed partial class RuntimeAsyncVerificationTests
{
    private const int RuntimeAsyncFlagBits = 0x2000;

    [Fact]
    public void Compiled_assembly_metadata_matches_expected_async_lowering_for_target_framework()
    {
        string assemblyPath = typeof(Serializer).Assembly.Location;
        Assert.False(string.IsNullOrWhiteSpace(assemblyPath));

        using FileStream fs = File.OpenRead(assemblyPath);
        using var peReader = new PEReader(fs);
        MetadataReader reader = peReader.GetMetadataReader();

        int runtimeAsyncMethodCount = 0;
        int compilerAsyncStateMachineCount = 0;
        int asyncIteratorStateMachineCount = 0;
        var runtimeAsyncMethodNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (MethodDefinitionHandle methodHandle in reader.MethodDefinitions)
        {
            MethodDefinition method = reader.GetMethodDefinition(methodHandle);
            if (((int)method.ImplAttributes & RuntimeAsyncFlagBits) != 0)
            {
                runtimeAsyncMethodCount++;
                TypeDefinition declaringType = reader.GetTypeDefinition(method.GetDeclaringType());
                string fullName = $"{reader.GetString(declaringType.Name)}.{reader.GetString(method.Name)}";
                runtimeAsyncMethodNames.Add(fullName);
            }

            foreach (CustomAttributeHandle attrHandle in method.GetCustomAttributes())
            {
                CustomAttribute attr = reader.GetCustomAttribute(attrHandle);
                string? attrName = GetCustomAttributeTypeName(reader, attr);
                if (string.Equals(attrName, "AsyncStateMachineAttribute", StringComparison.Ordinal))
                {
                    compilerAsyncStateMachineCount++;
                }
                else if (string.Equals(attrName, "AsyncIteratorStateMachineAttribute", StringComparison.Ordinal))
                {
                    asyncIteratorStateMachineCount++;
                }
            }
        }

        AssertCompiledAssemblyAsyncLowering(
            runtimeAsyncMethodCount,
            compilerAsyncStateMachineCount,
            asyncIteratorStateMachineCount,
            runtimeAsyncMethodNames);
    }

    [Fact]
    public void Task_awaits_use_ConfigureAwaitOptions_and_never_bool_ConfigureAwait()
    {
        var summary = AsyncMetadataInspector.InspectFile(typeof(Serializer).Assembly.Location);
        Assert.True(summary.OptionsTaskConfigureAwaitCount > 0, "Expected Task.ConfigureAwait(ConfigureAwaitOptions) references in System.Text.Xml.");
        Assert.Equal(0, summary.BoolTaskConfigureAwaitCount);
        Assert.Empty(summary.BoolTaskConfigureAwaitEntries);
    }

    [Fact]
    public void AsyncMetadataInspector_detects_bool_Task_ConfigureAwait_and_allows_ConfigureAwaitOptions_and_ValueTask()
    {
        const string badSource = """
            using System.Threading.Tasks;
            public static class BadProbe
            {
                public static async Task RunAsync()
                {
                    await Task.CompletedTask.ConfigureAwait(false);
                    _ = await Task.FromResult(42).ConfigureAwait(false);
                }
            }
            """;
        const string goodSource = """
            using System.Threading.Tasks;
            public static class GoodProbe
            {
                public static async Task RunAsync()
                {
                    await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.None);
                    _ = await Task.FromResult(42).ConfigureAwait(ConfigureAwaitOptions.None);
                    await ValueTask.CompletedTask.ConfigureAwait(false);
                    _ = await ValueTask.FromResult(42).ConfigureAwait(false);
                }
            }
            """;

        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(p => MetadataReference.CreateFromFile(p))
            .ToArray();

        static byte[] CompileProbe(string name, string source, MetadataReference[] refs)
        {
            var compilation = CSharpCompilation.Create(
                name,
                [CSharpSyntaxTree.ParseText(source)],
                refs,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            using var pe = new MemoryStream();
            var emit = compilation.Emit(pe);
            Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
            return pe.ToArray();
        }

        var bad = AsyncMetadataInspector.InspectBytes(CompileProbe("BadConfigureAwaitProbe", badSource, references));
        Assert.Equal(2, bad.BoolTaskConfigureAwaitCount);
        Assert.Equal(0, bad.OptionsTaskConfigureAwaitCount);
        Assert.Contains(bad.BoolTaskConfigureAwaitEntries, e => e.StartsWith("System.Threading.Tasks.Task::ConfigureAwait(", StringComparison.Ordinal));
        Assert.Contains(bad.BoolTaskConfigureAwaitEntries, e => e.StartsWith("System.Threading.Tasks.Task`1<", StringComparison.Ordinal));

        var good = AsyncMetadataInspector.InspectBytes(CompileProbe("GoodConfigureAwaitProbe", goodSource, references));
        Assert.Equal(0, good.BoolTaskConfigureAwaitCount);
        Assert.Equal(2, good.OptionsTaskConfigureAwaitCount);
    }

    private static partial void AssertCompiledAssemblyAsyncLowering(
        int runtimeAsyncMethodCount,
        int compilerAsyncStateMachineCount,
        int asyncIteratorStateMachineCount,
        HashSet<string> runtimeAsyncMethodNames);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SerializeAsync_and_DeserializeAsync_Stream_suspend_resume_and_preserve_ownership(bool useSourceGen)
    {
        var original = new RuntimeAsyncOrder
        {
            Id = 42,
            Customer = "Café & Tea — 日本語",
            Items = ["alpha", "beta <gamma>", "delta & epsilon", new string('z', 256)],
        };

        using var backing = new MemoryStream();
        using var writeStream = new YieldingWriteStream(backing, maxChunkSize: 13);

        if (useSourceGen)
        {
            await Serializer.SerializeAsync(writeStream, original, RuntimeAsyncOrderContext.Default);
        }
        else
        {
            await Serializer.SerializeAsync(writeStream, original);
        }

        Assert.False(writeStream.Disposed, "SerializeAsync must not dispose caller-owned Stream.");
        Assert.True(writeStream.AsyncWriteCount >= 1, "Expected async write suspension.");

        backing.Position = 0;
        using var readStream = new YieldingReadStream(backing.ToArray(), maxChunkSize: 7);

        RuntimeAsyncOrder? roundTrip = useSourceGen
            ? await Serializer.DeserializeAsync<RuntimeAsyncOrder>(readStream, RuntimeAsyncOrderContext.Default)
            : await Serializer.DeserializeAsync<RuntimeAsyncOrder>(readStream);

        Assert.False(readStream.Disposed, "DeserializeAsync must not dispose caller-owned Stream.");
        Assert.True(readStream.AsyncReadCount > 5, "Expected multiple suspended chunk reads across UTF-8/tag boundaries.");
        Assert.NotNull(roundTrip);
        Assert.Equal(original.Id, roundTrip.Id);
        Assert.Equal(original.Customer, roundTrip.Customer);
        Assert.Equal(original.Items, roundTrip.Items);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SerializeAsync_and_DeserializeAsync_Pipe_handle_backpressure_suspension(bool useSourceGen)
    {
        var original = new RuntimeAsyncOrder
        {
            Id = 9001,
            Customer = "Streaming Pipe — Ωmega",
            Items = Enumerable.Range(0, 400).Select(i => $"entry-{i}-payload-{new string('x', 64)}").ToList(),
        };

        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 1024, resumeWriterThreshold: 512, minimumSegmentSize: 128));
        var options = new XmlSerializerOptions();
        var ctx = new RuntimeAsyncOrderContext(options);

        Task writeTask = Task.Run(async () =>
        {
            if (useSourceGen)
            {
                await Serializer.SerializeAsync(pipe.Writer, original, ctx);
            }
            else
            {
                await Serializer.SerializeAsync(pipe.Writer, original, options);
            }

            await pipe.Writer.CompleteAsync();
        });

        RuntimeAsyncOrder? result = useSourceGen
            ? await Serializer.DeserializeAsync<RuntimeAsyncOrder>(pipe.Reader, ctx)
            : await Serializer.DeserializeAsync<RuntimeAsyncOrder>(pipe.Reader, options);

        await writeTask;
        await pipe.Reader.CompleteAsync();

        Assert.NotNull(result);
        Assert.Equal(original.Id, result.Id);
        Assert.Equal(original.Customer, result.Customer);
        Assert.Equal(original.Items, result.Items);
    }

    [Fact]
    public async Task Async_stream_paths_propagate_cancellation_and_exceptions_across_awaits()
    {
        var payload = new RuntimeAsyncOrder { Id = 1, Customer = "CancelTest", Items = ["a", "b", "c"] };
        byte[] bytes = Serializer.SerializeToUtf8Bytes(payload, RuntimeAsyncOrderContext.Default);

        // Pre-canceled token on write
        using var canceledCts = new CancellationTokenSource();
        await canceledCts.CancelAsync();
        using var sink = new YieldingWriteStream(new MemoryStream(), maxChunkSize: 8);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await Serializer.SerializeAsync(sink, payload, RuntimeAsyncOrderContext.Default, canceledCts.Token));

        // Mid-stream cancellation on read
        using var midCts = new CancellationTokenSource();
        using var cancelAfterTwoReads = new YieldingReadStream(bytes, maxChunkSize: 5, onRead: n =>
        {
            if (n == 2)
            {
                midCts.Cancel();
            }
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await Serializer.DeserializeAsync<RuntimeAsyncOrder>(cancelAfterTwoReads, RuntimeAsyncOrderContext.Default, midCts.Token));

        // IOException propagation mid-stream
        using var faultReadStream = new YieldingReadStream(bytes, maxChunkSize: 5, failOnRead: 3);
        await Assert.ThrowsAsync<IOException>(async () =>
            await Serializer.DeserializeAsync<RuntimeAsyncOrder>(faultReadStream, RuntimeAsyncOrderContext.Default));

        // Malformed XML across suspended reads
        byte[] malformed = Encoding.UTF8.GetBytes("<async-order xmlns=\"urn:p7a\" id=\"1\"><customer>unclosed");
        using var malformedStream = new YieldingReadStream(malformed, maxChunkSize: 6);
        await Assert.ThrowsAsync<XmlProcessingException>(async () =>
            await Serializer.DeserializeAsync<RuntimeAsyncOrder>(malformedStream, RuntimeAsyncOrderContext.Default));
    }

    [Fact]
    public async Task DeserializeAsyncEnumerable_suspends_enumerates_and_disposes_cleanly_on_early_exit()
    {
        byte[] xml = Encoding.UTF8.GetBytes("<List><Item>10</Item><Item>20</Item><Item>30</Item><Item>40</Item></List>");
        using var stream = new YieldingReadStream(xml, maxChunkSize: 7);

        var collected = new List<int>();
        await foreach (int value in Serializer.DeserializeAsyncEnumerable<int>(stream))
        {
            collected.Add(value);
            if (collected.Count == 2)
            {
                break;
            }
        }

        Assert.Equal([10, 20], collected);
        Assert.False(stream.Disposed, "DeserializeAsyncEnumerable must not dispose caller-owned Stream.");
        Assert.True(stream.AsyncReadCount >= 2);
    }

    [Fact]
    public async Task Synchronous_completion_fast_paths_succeed_on_prebuffered_inputs()
    {
        var original = new RuntimeAsyncOrder { Id = 7, Customer = "SyncFastPath", Items = ["x", "y"] };
        using var ms = new MemoryStream();
        await Serializer.SerializeAsync(ms, original, RuntimeAsyncOrderContext.Default);

        ms.Position = 0;
        RuntimeAsyncOrder? decoded = await Serializer.DeserializeAsync<RuntimeAsyncOrder>(ms, RuntimeAsyncOrderContext.Default);
        Assert.NotNull(decoded);
        Assert.Equal(original.Id, decoded.Id);
        Assert.Equal(original.Customer, decoded.Customer);
        Assert.Equal(original.Items, decoded.Items);
    }

    private static string? GetCustomAttributeTypeName(MetadataReader reader, CustomAttribute attr)
    {
        if (attr.Constructor.Kind == HandleKind.MemberReference)
        {
            MemberReference memberRef = reader.GetMemberReference((MemberReferenceHandle)attr.Constructor);
            if (memberRef.Parent.Kind == HandleKind.TypeReference)
            {
                TypeReference typeRef = reader.GetTypeReference((TypeReferenceHandle)memberRef.Parent);
                return reader.GetString(typeRef.Name);
            }
        }
        else if (attr.Constructor.Kind == HandleKind.MethodDefinition)
        {
            MethodDefinition methodDef = reader.GetMethodDefinition((MethodDefinitionHandle)attr.Constructor);
            TypeDefinition typeDef = reader.GetTypeDefinition(methodDef.GetDeclaringType());
            return reader.GetString(typeDef.Name);
        }

        return null;
    }

    private sealed class YieldingReadStream(byte[] data, int maxChunkSize, Action<int>? onRead = null, int failOnRead = -1) : Stream
    {
        private int _offset;

        public int AsyncReadCount { get; private set; }
        public bool Disposed { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Expected async read.");

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            AsyncReadCount++;
            onRead?.Invoke(AsyncReadCount);
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            if (failOnRead > 0 && AsyncReadCount == failOnRead)
            {
                throw new IOException("Simulated yielding stream read failure.");
            }

            int remaining = data.Length - _offset;
            if (remaining <= 0)
            {
                return 0;
            }

            int toCopy = Math.Min(Math.Min(remaining, buffer.Length), maxChunkSize);
            data.AsSpan(_offset, toCopy).CopyTo(buffer.Span);
            _offset += toCopy;
            return toCopy;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class YieldingWriteStream(Stream inner, int maxChunkSize) : Stream
    {
        public int AsyncWriteCount { get; private set; }
        public bool Disposed { get; private set; }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int offset = 0;
            while (offset < buffer.Length)
            {
                AsyncWriteCount++;
                await Task.Yield();
                cancellationToken.ThrowIfCancellationRequested();
                int chunk = Math.Min(maxChunkSize, buffer.Length - offset);
                await inner.WriteAsync(buffer.Slice(offset, chunk), cancellationToken).ConfigureAwait(false);
                offset += chunk;
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            await Task.Yield();
            await inner.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
