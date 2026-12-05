using System.Text;
using System.Text.Xml.Internal.Reader;
using System.Threading.Channels;
using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class P3AwaitedReaderClosureTests
{
    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 3)]
    [InlineData(true, 1)]
    [InlineData(true, 3)]
    public async Task Actual_Core_candidate_awaits_split_grammar_through_EOF(bool bytes, int chunk)
    {
        const string subset = "<!ELEMENT p:root (#PCDATA)><!ATTLIST p:root label CDATA 'default'><!ENTITY word 'hello'>";
        const string xml = "<?xml version='1.0'?><!--before--><?note ready?><!DOCTYPE p:root [" + subset +
            "]><p:root xmlns:p='urn:p' a='é&#65;&amp;'>&word;<![CDATA[<é😀>]]></p:root><!--after-->";
        var gates = new P3RefillGates();
        using var stream = new P3AwaitedStream(xml, gates, chunk);
        using var text = new P3AwaitedTextReader(xml, gates, chunk);
        using var reader = bytes ? new CandidateXmlReader(stream, allowDtd: true, bufferSize: 1)
            : new CandidateXmlReader(text, allowDtd: true, bufferSize: 1);
        var nodes = new List<(CoreXmlNodeType Type, string Name, string Value)>();
        async Task ReadAll()
        {
            while (await reader.ReadAsync())
            {
                nodes.Add((reader.NodeType, reader.Name, reader.Value));
                if (reader.NodeType != CoreXmlNodeType.Element) continue;
                Assert.Equal("root", reader.LocalName);
                Assert.Equal("urn:p", reader.NamespaceURI);
                Assert.Equal("urn:p", reader.LookupNamespace("p"));
                Assert.Equal("éA&", reader.GetAttribute("a"));
                Assert.Equal("default", reader.GetAttribute("label"));
                Assert.True(reader.MoveToAttribute("label"));
                Assert.True(reader.IsDefault);
                Assert.True(reader.MoveToElement());
            }
        }
        await gates.Drive(ReadAll());
        Assert.Equal(new[] {
            (CoreXmlNodeType.XmlDeclaration, "xml", "version='1.0'"),
            (CoreXmlNodeType.Comment, "", "before"),
            (CoreXmlNodeType.ProcessingInstruction, "note", "ready"),
            (CoreXmlNodeType.DocumentType, "p:root", subset),
            (CoreXmlNodeType.Element, "p:root", ""),
            (CoreXmlNodeType.Text, "", "hello"),
            (CoreXmlNodeType.CDATA, "", "<é😀>"),
            (CoreXmlNodeType.EndElement, "p:root", ""),
            (CoreXmlNodeType.Comment, "", "after") }, nodes);
        Assert.True(reader.EOF);
        Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
        Assert.True(gates.Eof);
        Assert.True(gates.Reads > 10);
        Assert.Equal(0, gates.Active);
        reader.Close();
        Assert.False(stream.Closed);
        Assert.False(text.Closed);
    }

    [Theory]
    [InlineData(Xml10Edition.Fourth, 17, 8)]
    [InlineData(Xml10Edition.Fifth, 31, 22)]
    [InlineData(Xml10Edition.Fourth, 4096, 4087)]
    [InlineData(Xml10Edition.Fifth, 4096, 4087)]
    public async Task Configured_ASCII_runs_preserve_split_supplementary_text_and_exact_budget(Xml10Edition edition, int chunk, int prefixLength)
    {
        string prefix = new('a', prefixLength), suffix = new('z', 64);
        string xml = "<?xml version='1.0' encoding='utf-8'?><String>" + prefix + "😀" + suffix + "&amp;\r\n</String>";
        string expected = prefix + "😀" + suffix + "&\n";
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        var options = new XmlSerializerOptions { XmlEdition = edition, MaxCharactersInDocument = xml.Length };
        Assert.Equal(expected, XmlSerializer.Deserialize<string>(bytes.AsSpan(), options));
        var gates = new P3RefillGates();
        using var stream = new P3AwaitedStream(xml, gates, chunk);
        var pending = XmlSerializer.DeserializeAsync<string>(stream, options).AsTask();
        await gates.Drive(pending);
        Assert.Equal(expected, await pending);
        Assert.True(gates.Eof);
        Assert.True(gates.Reads > 10);
        Assert.Equal(0, gates.Active);
        Assert.False(stream.Closed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancellation_waits_for_the_borrowed_refill_to_settle(bool bytes)
    {
        var gates = new P3RefillGates();
        using var stream = new P3AwaitedStream("<root/>", gates);
        using var text = new P3AwaitedTextReader("<root/>", gates);
        using var reader = bytes ? new CandidateXmlReader(stream, bufferSize: 1) : new CandidateXmlReader(text, bufferSize: 1);
        using var cancellation = new CancellationTokenSource();
        Task<bool> pending = reader.ReadAsync(cancellation.Token).AsTask();
        var release = await gates.Next();
        try
        {
            Assert.False(pending.IsCompleted);
            Assert.Equal(cancellation.Token, gates.LastToken);
            cancellation.Cancel();
            Assert.False(pending.IsCompleted);
            Assert.Equal(1, gates.Active);
            Assert.False(stream.Closed);
            Assert.False(text.Closed);
        }
        finally { release.TrySetResult(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(P3RefillGates.Limit));
        Assert.Equal(0, gates.Active);
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        reader.Close();
        Assert.False(stream.Closed);
        Assert.False(text.Closed);
    }
}

// Every physical refill, including EOF, suspends on an unresolved gate. No Task.Run,
// completed ValueTask stand-in or synchronous read is used by either transport.
internal sealed class P3RefillGates
{
    internal static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private readonly Channel<TaskCompletionSource> requests = Channel.CreateUnbounded<TaskCompletionSource>();
    private bool released;
    internal int Reads, Active;
    internal bool Eof;
    internal CancellationToken LastToken;

    internal async Task Pause(CancellationToken token)
    {
        Reads++;
        LastToken = token;
        Active++;
        try
        {
            if (!released)
            {
                var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Assert.True(requests.Writer.TryWrite(gate));
                await gate.Task.ConfigureAwait(false); // Deliberately settles before observing cancellation.
            }
            token.ThrowIfCancellationRequested();
        }
        finally { Active--; }
    }

    internal async Task<TaskCompletionSource> Next() => await requests.Reader.ReadAsync().AsTask().WaitAsync(Limit);

    internal async Task Drive(Task operation)
    {
        try
        {
            while (!operation.IsCompleted)
            {
                await Task.WhenAny(operation, requests.Reader.WaitToReadAsync().AsTask()).WaitAsync(Limit);
                while (requests.Reader.TryRead(out var gate))
                {
                    try { Assert.False(operation.IsCompleted); }
                    finally { gate.TrySetResult(); }
                }
            }
            await operation;
        }
        finally
        {
            released = true;
            while (requests.Reader.TryRead(out var gate)) gate.TrySetResult();
            try { await operation.WaitAsync(Limit); }
            catch when (operation.IsCompleted) { }
        }
    }
}

internal sealed class P3AwaitedStream(string xml, P3RefillGates gates, int chunk = 1) : Stream
{
    private readonly byte[] source = Encoding.UTF8.GetBytes(xml);
    private int offset;
    internal bool Closed;
    public override bool CanRead => !Closed;
    public override bool CanWrite => false;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int start, int count) => throw new InvalidOperationException("synchronous read");
    public override int Read(Span<byte> buffer) => throw new InvalidOperationException("synchronous read");
    public override Task<int> ReadAsync(byte[] buffer, int start, int count, CancellationToken token) =>
        ReadAsync(buffer.AsMemory(start, count), token).AsTask();
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
    {
        await gates.Pause(token);
        int count = Math.Min(Math.Min(buffer.Length, chunk), source.Length - offset);
        source.AsMemory(offset, count).CopyTo(buffer);
        offset += count;
        gates.Eof |= count == 0;
        return count;
    }
    public override void Flush() => throw new NotSupportedException();
    public override void Write(byte[] buffer, int start, int count) => throw new NotSupportedException();
    public override long Seek(long value, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
}

internal sealed class P3AwaitedTextReader(string xml, P3RefillGates gates, int chunk = 1) : TextReader
{
    private int offset;
    internal bool Closed;
    public override int Read() => throw new InvalidOperationException("synchronous read");
    public override int Read(char[] buffer, int start, int count) => throw new InvalidOperationException("synchronous read");
    public override int Read(Span<char> buffer) => throw new InvalidOperationException("synchronous read");
    public override Task<int> ReadAsync(char[] buffer, int start, int count) => ReadAsync(buffer.AsMemory(start, count)).AsTask();
    public override async ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken token = default)
    {
        await gates.Pause(token);
        int count = Math.Min(Math.Min(buffer.Length, chunk), xml.Length - offset);
        xml.AsMemory(offset, count).CopyTo(buffer);
        offset += count;
        gates.Eof |= count == 0;
        return count;
    }
    protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
}
