using System.Text;
using CoreXml;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class CoreXmlReaderCancellationTests
{
    private static CoreXmlReader CreateReader(Stream stream) =>
        new XmlSerializerOptions().CreateReader(stream);

    [Test]
    public async Task ReadAsync_And_Navigation_Methods_ThrowImmediately_WhenPreCanceled()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        CancellationToken ct = cts.Token;

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("<root><item>hello</item></root>"));
        using CoreXmlReader reader = CreateReader(stream);

        await Should.ThrowAsync<OperationCanceledException>(async () => await reader.ReadAsync(ct));
        await Should.ThrowAsync<OperationCanceledException>(() => reader.MoveToContentAsync(ct));
        await Should.ThrowAsync<OperationCanceledException>(() => reader.SkipAsync(ct));
        await Should.ThrowAsync<OperationCanceledException>(() => reader.ReadInnerXmlAsync(ct));
        await Should.ThrowAsync<OperationCanceledException>(() => reader.ReadOuterXmlAsync(ct));
        reader.ReadContentAsObjectAsync(ct).IsCanceled.ShouldBeTrue();
        reader.ReadContentAsStringAsync(ct).IsCanceled.ShouldBeTrue();
        reader.ReadContentAsAsync(typeof(string), null, ct).IsCanceled.ShouldBeTrue();
        reader.ReadElementContentAsObjectAsync(ct).IsCanceled.ShouldBeTrue();
        reader.ReadElementContentAsStringAsync(ct).IsCanceled.ShouldBeTrue();
        reader.ReadElementContentAsAsync(typeof(string), reader, ct).IsCanceled.ShouldBeTrue();
    }

    [Test]
    public async Task ReadAsync_CancelsInFlightStreamRead()
    {
        using var stream = new BlockingReadStream("<root>"u8.ToArray());
        using CoreXmlReader reader = CreateReader(stream);
        (await reader.ReadAsync(CancellationToken.None)).ShouldBeTrue();
        using var cts = new CancellationTokenSource();

        ValueTask<bool> pending = reader.ReadAsync(cts.Token);
        await stream.EnteredBlockedRead.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await cts.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(async () => await pending.AsTask().WaitAsync(TimeSpan.FromSeconds(15)));
    }

    [Test]
    public async Task MoveToContentAsync_CancelsInFlightStreamRead()
    {
        using var stream = new BlockingReadStream("<!--comment-->"u8.ToArray());
        using CoreXmlReader reader = CreateReader(stream);
        (await reader.ReadAsync(CancellationToken.None)).ShouldBeTrue();

        using var cts = new CancellationTokenSource();
        Task<CoreXmlNodeType> pending = reader.MoveToContentAsync(cts.Token);
        await stream.EnteredBlockedRead.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await cts.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(15)));
    }

    [Test]
    public async Task SkipAsync_CancelsInFlightStreamRead()
    {
        using var stream = new BlockingReadStream("<root><child>"u8.ToArray());
        using CoreXmlReader reader = CreateReader(stream);
        (await reader.ReadAsync(CancellationToken.None)).ShouldBeTrue();

        using var cts = new CancellationTokenSource();
        Task pending = reader.SkipAsync(cts.Token);
        await stream.EnteredBlockedRead.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await cts.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(15)));
    }

    [Test]
    public async Task ReadInnerXmlAsync_And_ReadOuterXmlAsync_CancelInFlightStreamRead()
    {
        foreach (bool outer in new[] { false, true })
        {
            using var stream = new BlockingReadStream("<root><child>"u8.ToArray());
            using CoreXmlReader reader = CreateReader(stream);
            (await reader.ReadAsync(CancellationToken.None)).ShouldBeTrue();

            using var cts = new CancellationTokenSource();
            Task<string> pending = outer ? reader.ReadOuterXmlAsync(cts.Token) : reader.ReadInnerXmlAsync(cts.Token);
            await stream.EnteredBlockedRead.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await cts.CancelAsync();

            await Should.ThrowAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(15)));
        }
    }

    [Test]
    public async Task ReadElementContentAsStringAsync_CancelsInFlightStreamRead()
    {
        using var stream = new BlockingReadStream("<root>abc"u8.ToArray());
        using CoreXmlReader reader = CreateReader(stream);
        (await reader.ReadAsync(CancellationToken.None)).ShouldBeTrue();

        using var cts = new CancellationTokenSource();
        Task<string> pending = reader.ReadElementContentAsStringAsync(cts.Token);
        await stream.EnteredBlockedRead.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await cts.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(15)));
    }

    [Test]
    public async Task ReadContentAsStringAsync_CancelsInFlightStreamRead()
    {
        using var stream = new BlockingReadStream("<root><![CDATA[abc]]>"u8.ToArray());
        using CoreXmlReader reader = CreateReader(stream);
        (await reader.ReadAsync(CancellationToken.None)).ShouldBeTrue();
        (await reader.ReadAsync(CancellationToken.None)).ShouldBeTrue();
        reader.NodeType.ShouldBe(CoreXmlNodeType.CDATA);

        using var cts = new CancellationTokenSource();
        Task<string> pending = reader.ReadContentAsStringAsync(cts.Token);
        await stream.EnteredBlockedRead.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await cts.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(15)));
    }

    [Test]
    public async Task SubtreeReader_ReadAsync_And_SkipAsync_CancelInFlightStreamRead()
    {
        foreach (bool useSkip in new[] { false, true })
        {
            using var stream = new BlockingReadStream("<root><child>"u8.ToArray());
            using CoreXmlReader outer = CreateReader(stream);
            (await outer.ReadAsync(CancellationToken.None)).ShouldBeTrue();
            using CoreXmlReader subtree = outer.ReadSubtree();
            (await subtree.ReadAsync(CancellationToken.None)).ShouldBeTrue();
            if (!useSkip) (await subtree.ReadAsync(CancellationToken.None)).ShouldBeTrue();

            using var cts = new CancellationTokenSource();
            Task pending = useSkip ? subtree.SkipAsync(cts.Token) : subtree.ReadAsync(cts.Token).AsTask();
            await stream.EnteredBlockedRead.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await cts.CancelAsync();

            await Should.ThrowAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(15)));
        }
    }

    private sealed class BlockingReadStream(byte[] initialBytes) : Stream
    {
        private int _offset;
        public TaskCompletionSource EnteredBlockedRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_offset < initialBytes.Length)
            {
                int copy = Math.Min(count, initialBytes.Length - _offset);
                initialBytes.AsSpan(_offset, copy).CopyTo(buffer.AsSpan(offset));
                _offset += copy;
                return copy;
            }

            throw new NotSupportedException("Unexpected synchronous Read after initialBytes priming.");
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_offset < initialBytes.Length)
            {
                int copy = Math.Min(buffer.Length, initialBytes.Length - _offset);
                initialBytes.AsSpan(_offset, copy).CopyTo(buffer.Span);
                _offset += copy;
                return ValueTask.FromResult(copy);
            }

            return ReadBlockedAsync(cancellationToken);
        }

        private async ValueTask<int> ReadBlockedAsync(CancellationToken cancellationToken)
        {
            var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            using CancellationTokenRegistration reg = cancellationToken.Register(static state =>
            {
                var (source, token) = ((TaskCompletionSource<int>, CancellationToken))state!;
                source.TrySetCanceled(token);
            }, (tcs, cancellationToken));
            EnteredBlockedRead.TrySetResult();
            return await tcs.Task.ConfigureAwait(false);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Test]
    public async Task SubtreeReader_PreservesVirtualDispatch_ToParameterlessOverrides_WhenNotCancelable()
    {
        using var innerStream = new MemoryStream("<root><child>text</child></root>"u8.ToArray());
        using CoreXmlReader inner = CreateReader(innerStream);
        (await inner.ReadAsync()).ShouldBeTrue();
        using var tracking = new ParameterlessOnlyTrackingReader(inner);
        using CoreXmlReader subtree = tracking.ReadSubtree();
        (await subtree.ReadAsync()).ShouldBeTrue();
        (await subtree.ReadAsync()).ShouldBeTrue();
        (await subtree.ReadAsync()).ShouldBeTrue();
        (await subtree.ReadContentAsStringAsync()).ShouldBe("text");
        tracking.ParameterlessReadContentAsStringCalls.ShouldBe(1);
        await subtree.SkipAsync();
        (tracking.ParameterlessSkipCalls >= 1).ShouldBeTrue();
    }

    private sealed class ParameterlessOnlyTrackingReader(CoreXmlReader inner) : CoreXmlReader
    {
        public int ParameterlessSkipCalls { get; private set; }
        public int ParameterlessReadContentAsStringCalls { get; private set; }

        public override CoreXmlReaderSettings? Settings => inner.Settings;
        public override CoreXmlNodeType NodeType => inner.NodeType;
        public override string Name => inner.Name;
        public override string LocalName => inner.LocalName;
        public override string NamespaceURI => inner.NamespaceURI;
        public override string Prefix => inner.Prefix;
        public override bool HasValue => inner.HasValue;
        public override string Value => inner.Value;
        public override int Depth => inner.Depth;
        public override string BaseURI => inner.BaseURI;
        public override bool IsEmptyElement => inner.IsEmptyElement;
        public override bool IsDefault => inner.IsDefault;
        public override char QuoteChar => inner.QuoteChar;
        public override CoreXmlSpace XmlSpace => inner.XmlSpace;
        public override string XmlLang => inner.XmlLang;
        public override int AttributeCount => inner.AttributeCount;
        public override bool EOF => inner.EOF;
        public override CoreXmlReadState ReadState => inner.ReadState;
        public override CoreXmlNameTable NameTable => inner.NameTable;
        public override string? GetAttribute(string name) => inner.GetAttribute(name);
        public override string? GetAttribute(string name, string? namespaceURI) => inner.GetAttribute(name, namespaceURI);
        public override string GetAttribute(int i) => inner.GetAttribute(i);
        public override bool MoveToAttribute(string name) => inner.MoveToAttribute(name);
        public override bool MoveToAttribute(string name, string? ns) => inner.MoveToAttribute(name, ns);
        public override void MoveToAttribute(int i) => inner.MoveToAttribute(i);
        public override bool MoveToFirstAttribute() => inner.MoveToFirstAttribute();
        public override bool MoveToNextAttribute() => inner.MoveToNextAttribute();
        public override bool MoveToElement() => inner.MoveToElement();
        public override bool ReadAttributeValue() => inner.ReadAttributeValue();
        public override bool Read() => inner.Read();
        public override Task<bool> ReadAsync() => inner.ReadAsync();
        public override void Close() => inner.Close();
        public override string? LookupNamespace(string prefix) => inner.LookupNamespace(prefix);
        public override string? LookupPrefix(string namespaceName) => inner.LookupPrefix(namespaceName);
        public override IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) => inner.GetNamespacesInScope(scope);

        public override Task<string> ReadContentAsStringAsync()
        {
            ParameterlessReadContentAsStringCalls++;
            return inner.ReadContentAsStringAsync();
        }

        public override Task SkipAsync()
        {
            ParameterlessSkipCalls++;
            return inner.SkipAsync();
        }
    }
}
