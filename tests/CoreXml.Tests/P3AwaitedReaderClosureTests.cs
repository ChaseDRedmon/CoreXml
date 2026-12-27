using System.Text;
using CoreXml.Internal.Reader;
using System.Threading.Channels;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class P3AwaitedReaderClosureTests
{
    [TestCase(false,1)]
    [TestCase(false,3)]
    [TestCase(true,1)]
    [TestCase(true,3)]
    public async Task Actual_Core_candidate_awaits_split_grammar_through_EOF(bool bytes, int chunk)
    {
        const string subset = "<!ELEMENT p:root (#PCDATA)><!ATTLIST p:root label CDATA 'default'><!ENTITY word 'hello'>";
        const string xml = "<?xml version='1.0'?><!--before--><?note ready?><!DOCTYPE p:root [" + subset +
            "]><p:root xmlns:p='urn:p' a='é&#65;&amp;'>&word;<![CDATA[<é😀>]]></p:root><!--after-->";
        var gates = new P3RefillGates();
        using var stream = new P3AwaitedStream(xml, gates, chunk);
        using var text = new P3AwaitedTextReader(xml, gates, chunk);
        using var reader = bytes ? new Utf16ConformanceXmlReader(stream, allowDtd: true, bufferSize: 1)
            : new Utf16ConformanceXmlReader(text, allowDtd: true, bufferSize: 1);
        var nodes = new List<(CoreXmlNodeType Type, string Name, string Value)>();
        async Task ReadAll()
        {
            while (await reader.ReadAsync())
            {
                nodes.Add((reader.NodeType, reader.Name, reader.Value));
                if (reader.NodeType != CoreXmlNodeType.Element) continue;
                reader.LocalName.ShouldBe("root");
                reader.NamespaceURI.ShouldBe("urn:p");
                reader.LookupNamespace("p").ShouldBe("urn:p");
                reader.GetAttribute("a").ShouldBe("éA&");
                reader.GetAttribute("label").ShouldBe("default");
                reader.MoveToAttribute("label").ShouldBeTrue();
                reader.IsDefault.ShouldBeTrue();
                reader.MoveToElement().ShouldBeTrue();
            }
        }
        await gates.Drive(ReadAll());
        nodes.ShouldBe(new[] {
            (CoreXmlNodeType.XmlDeclaration, "xml", "version='1.0'"),
            (CoreXmlNodeType.Comment, "", "before"),
            (CoreXmlNodeType.ProcessingInstruction, "note", "ready"),
            (CoreXmlNodeType.DocumentType, "p:root", subset),
            (CoreXmlNodeType.Element, "p:root", ""),
            (CoreXmlNodeType.Text, "", "hello"),
            (CoreXmlNodeType.CDATA, "", "<é😀>"),
            (CoreXmlNodeType.EndElement, "p:root", ""),
            (CoreXmlNodeType.Comment, "", "after") });
        reader.EOF.ShouldBeTrue();
        reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
        gates.Eof.ShouldBeTrue();
        (gates.Reads > 10).ShouldBeTrue();
        gates.Active.ShouldBe(0);
        reader.Close();
        stream.Closed.ShouldBeFalse();
        text.Closed.ShouldBeFalse();
    }
    [TestCase(Xml10Edition.Fourth,17,8)]
    [TestCase(Xml10Edition.Fifth,31,22)]
    [TestCase(Xml10Edition.Fourth,4096,4087)]
    [TestCase(Xml10Edition.Fifth,4096,4087)]
    public async Task Configured_ASCII_runs_preserve_split_supplementary_text_and_exact_budget(Xml10Edition edition, int chunk, int prefixLength)
    {
        string prefix = new('a', prefixLength), suffix = new('z', 64);
        string xml = "<?xml version='1.0' encoding='utf-8'?><String>" + prefix + "😀" + suffix + "&amp;\r\n</String>";
        string expected = prefix + "😀" + suffix + "&\n";
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        var options = new XmlSerializerOptions { XmlEdition = edition, MaxCharactersInDocument = xml.Length };
        XmlSerializer.Deserialize<string>(bytes.AsSpan(), options).ShouldBe(expected);
        var gates = new P3RefillGates();
        using var stream = new P3AwaitedStream(xml, gates, chunk);
        var pending = XmlSerializer.DeserializeAsync<string>(stream, options).AsTask();
        await gates.Drive(pending);
        (await pending).ShouldBe(expected);
        gates.Eof.ShouldBeTrue();
        (gates.Reads > 10).ShouldBeTrue();
        gates.Active.ShouldBe(0);
        stream.Closed.ShouldBeFalse();
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task Cancellation_waits_for_the_borrowed_refill_to_settle(bool bytes)
    {
        var gates = new P3RefillGates();
        using var stream = new P3AwaitedStream("<root/>", gates);
        using var text = new P3AwaitedTextReader("<root/>", gates);
        using var reader = bytes ? new Utf16ConformanceXmlReader(stream, bufferSize: 1) : new Utf16ConformanceXmlReader(text, bufferSize: 1);
        using var cancellation = new CancellationTokenSource();
        Task<bool> pending = reader.ReadAsync(cancellation.Token).AsTask();
        var release = await gates.Next();
        try
        {
            pending.IsCompleted.ShouldBeFalse();
            gates.LastToken.ShouldBe(cancellation.Token);
            cancellation.Cancel();
            pending.IsCompleted.ShouldBeFalse();
            gates.Active.ShouldBe(1);
            stream.Closed.ShouldBeFalse();
            text.Closed.ShouldBeFalse();
        }
        finally { release.TrySetResult(); }
        await Should.ThrowAsync<OperationCanceledException>(() => pending.WaitAsync(P3RefillGates.Limit));
        gates.Active.ShouldBe(0);
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        reader.Close();
        stream.Closed.ShouldBeFalse();
        text.Closed.ShouldBeFalse();
    }
}

// Every physical refill, including EOF, suspends on an unresolved gate. No Task.Run,
// completed ValueTask stand-in or synchronous read is used by either transport.
internal sealed class P3RefillGates
{
    internal static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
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
                requests.Writer.TryWrite(gate).ShouldBeTrue();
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
                    try { operation.IsCompleted.ShouldBeFalse(); }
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
