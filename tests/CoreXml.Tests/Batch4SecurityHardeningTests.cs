using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using CoreXml.Dom;
using CoreXml.Internal;
using CoreXml.Mtom;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public enum Batch4PhiStatus
{
    Pending,
    Completed,
}

public sealed class Batch4PhiModel
{
    public int Amount { get; set; }
    public bool Approved { get; set; }
    public Batch4PhiStatus Status { get; set; }
}

[XmlSerializable(typeof(Batch4PhiModel))]
public partial class Batch4PhiContext : XmlSerializerContext
{
}

public sealed class Batch4MtomDto
{
    public string? Name { get; set; }
    public byte[]? Data { get; set; }
}

[XmlSerializable(typeof(Batch4MtomDto))]
public partial class Batch4MtomContext : XmlSerializerContext
{
}

public sealed class Batch4SecurityHardeningTests
{
    private const string SecretToken = "SECRET-PHI-12345";

    public sealed class RecursiveNode
    {
        public string? Name { get; set; }
        public RecursiveNode? Child { get; set; }
    }

    public sealed class FlatDto
    {
        public string? Name { get; set; }
    }

    public sealed class ExtensionHostDto
    {
        public string? Title { get; set; }

        [XmlExtensionData]
        public List<XElement>? Extra { get; set; }
    }

    private sealed class DummyDtdResolver : IXmlExternalResourceResolver
    {
        public XmlExternalResource? Resolve(XmlExternalResourceRequest request) => null;
    }

    /// <summary>
    /// Custom <see cref="CoreXmlReader"/> backed by a high-depth reader that intentionally reports Depth == 0
    /// on every node to verify that <see cref="XmlSerializer"/> enforces <see cref="XmlSerializerOptions.MaxDepth"/>
    /// independently of caller reader depth tracking.
    /// </summary>
    private sealed class ConstantZeroDepthCoreXmlReader(CoreXmlReader inner) : CoreXmlReader
    {
        public override CoreXmlNodeType NodeType => inner.NodeType;
        public override string Name => inner.Name;
        public override string LocalName => inner.LocalName;
        public override string Prefix => inner.Prefix;
        public override string NamespaceURI => inner.NamespaceURI;
        public override string Value => inner.Value;
        public override string BaseURI => inner.BaseURI;
        public override int Depth => 0;
        public override int AttributeCount => inner.AttributeCount;
        public override bool HasAttributes => inner.HasAttributes;
        public override bool HasValue => inner.HasValue;
        public override bool IsEmptyElement => inner.IsEmptyElement;
        public override bool IsDefault => inner.IsDefault;
        public override char QuoteChar => inner.QuoteChar;
        public override string XmlLang => inner.XmlLang;
        public override CoreXmlSpace XmlSpace => inner.XmlSpace;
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
        public override void ResolveEntity() => inner.ResolveEntity();
        public override bool Read() => inner.Read();
        public override Task<bool> ReadAsync() => inner.ReadAsync();
        public override string? LookupNamespace(string prefix) => inner.LookupNamespace(prefix);
        public override string? LookupPrefix(string namespaceName) => inner.LookupPrefix(namespaceName);
        public override IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) => inner.GetNamespacesInScope(scope);
        public override void Close() => inner.Close();
        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }
    }

    // ---- #1269: CoreXmlReader MaxDepth & iterative ReadXElement ----

    [Test]
    public void Issue1269_CustomCoreXmlReader_EnforcesSerializerOptionsMaxDepthOnSelfReferentialDto()
    {
        var sb = new StringBuilder();
        sb.Append("<RecursiveNode>");
        for (int i = 0; i < 10; i++) sb.Append("<Child>");
        sb.Append("<Name>leaf</Name>");
        for (int i = 0; i < 10; i++) sb.Append("</Child>");
        sb.Append("</RecursiveNode>");
        string xml = sb.ToString();

        var highReaderOpts = new XmlSerializerOptions { MaxDepth = 64 };
        var strictSerializerOpts = new XmlSerializerOptions { MaxDepth = 5 };

        using var sr = new StringReader(xml);
        using var inner = highReaderOpts.CreateReader(sr);
        using var zeroDepthReader = new ConstantZeroDepthCoreXmlReader(inner);

        XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            S.Deserialize<RecursiveNode>(zeroDepthReader, strictSerializerOpts));
        ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
    }

    [Test]
    public void Issue1269_CustomCoreXmlReader_EnforcesMaxDepthOnFastPlanAndSkippedUnmappedSubtree()
    {
        const string shallowXml = "<FlatDto><Name>ok</Name></FlatDto>";
        const string unmappedDeepXml = "<FlatDto><Unknown><A><B><C/></B></A></Unknown><Name>ok</Name></FlatDto>";

        var highReaderOpts = new XmlSerializerOptions { MaxDepth = 64 };
        var depth1Opts = new XmlSerializerOptions { MaxDepth = 1 };
        var depth3Opts = new XmlSerializerOptions { MaxDepth = 3 };

        // FlatDto requires depth 2; MaxDepth=1 must reject <Name> even over fast plan / custom reader
        using (var sr = new StringReader(shallowXml))
        using (var inner = highReaderOpts.CreateReader(sr))
        using (var reader = new ConstantZeroDepthCoreXmlReader(inner))
        {
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                S.Deserialize<FlatDto>(reader, depth1Opts));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        }

        // Unmapped subtree nested past MaxDepth=3 must be rejected during bounded skip (custom reader)
        using (var sr = new StringReader(unmappedDeepXml))
        using (var inner = highReaderOpts.CreateReader(sr))
        using (var reader = new ConstantZeroDepthCoreXmlReader(inner))
        {
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                S.Deserialize<FlatDto>(reader, depth3Opts));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        }

        // Unwrapped DepthLimitedXmlReader (TextReader) with MaxDepth=64 must still honor serializer options MaxDepth=3
        using (var sr = new StringReader(unmappedDeepXml))
        using (var reader = highReaderOpts.CreateReader(sr))
        {
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                S.Deserialize<FlatDto>(reader, depth3Opts));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        }

        // Unwrapped Utf8CoreXmlReader (Stream) with MaxDepth=64 must still honor serializer options MaxDepth=3
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(unmappedDeepXml)))
        using (var reader = highReaderOpts.CreateReader(ms))
        {
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                S.Deserialize<FlatDto>(reader, depth3Opts));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        }
    }

    [Test]
    public void Issue1269_IterativeReadXElement_EnforcesMaxDepthAndHandlesDeepNestingWithoutStackOverflow()
    {
        static string BuildNestedExtXml(int depth)
        {
            var sb = new StringBuilder();
            sb.Append("<ExtensionHostDto><Title>ok</Title><Ext>");
            for (int i = 0; i < depth; i++) sb.Append("<N>");
            sb.Append("leaf");
            for (int i = 0; i < depth; i++) sb.Append("</N>");
            sb.Append("</Ext></ExtensionHostDto>");
            return sb.ToString();
        }

        // Depth 10 inside <Ext> => total depth 12; MaxDepth=8 must reject even on custom depth-0 reader
        string mediumXml = BuildNestedExtXml(10);
        var highReaderOpts = new XmlSerializerOptions { MaxDepth = 1024 };
        var strictOpts = new XmlSerializerOptions { MaxDepth = 8 };
        using (var sr = new StringReader(mediumXml))
        using (var inner = highReaderOpts.CreateReader(sr))
        using (var reader = new ConstantZeroDepthCoreXmlReader(inner))
        {
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                S.Deserialize<ExtensionHostDto>(reader, strictOpts));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        }

        // Deep iterative nesting within MaxDepth=1024 succeeds without stack overflow
        string deepXml = BuildNestedExtXml(600);
        ExtensionHostDto? parsed = S.Deserialize<ExtensionHostDto>(deepXml, highReaderOpts);
        parsed.ShouldNotBeNull();
        parsed.Title.ShouldBe("ok");
        XElement ext = (parsed.Extra!).ShouldHaveSingleItem();
        ext.Name.LocalName.ShouldBe("Ext");
        ext.Value.ShouldBe("leaf");
    }

    // ---- #1275: XmlPooledBufferWriter WrittenMemory snapshot, Reset version, & CopyToAsync lease ----

    private sealed class BlockingWriteStream : Stream
    {
        private readonly TaskCompletionSource _writeEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly MemoryStream _captured = new();

        public Task WriteEntered => _writeEntered.Task;
        public void ReleaseWrite() => _releaseWrite.TrySetResult();
        public byte[] CapturedBytes => _captured.ToArray();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _captured.Length;
        public override long Position { get => _captured.Position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => _captured.Write(buffer, offset, count);

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _writeEntered.TrySetResult();
            await _releaseWrite.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            _captured.Write(buffer.Span);
        }
    }

    [Test]
    public async Task Issue1275_XmlPooledBufferWriter_WrittenMemoryIsolation_ResetInvalidation_AndDeferredDispose()
    {
        var writer = new XmlPooledBufferWriter(initialCapacity: 64, zeroBuffersOnDispose: true);
        byte[] payload = Encoding.UTF8.GetBytes("sensitive-pooled-payload");
        Span<byte> dest = writer.GetSpan(payload.Length);
        payload.CopyTo(dest);
        writer.Advance(payload.Length);

        // 1. WrittenMemory snapshot remains intact across growth, Reset(), and Dispose()
        ReadOnlyMemory<byte> snapshot = writer.WrittenMemory;
        byte[] initialBacking = writer.GetBackingArrayForTests();

        // Trigger buffer growth
        Span<byte> more = writer.GetSpan(4096);
        more[..2048].Fill((byte)'Z');
        writer.Advance(2048);
        snapshot.ToArray().ShouldBe(payload);

        // 2. PooledBufferReadStream invalidates cleanly on owner.Reset()
        using Stream staleReadStream = writer.AsReadStream(leaveOpen: true);
        staleReadStream.CanRead.ShouldBeTrue();
        writer.Reset();
        staleReadStream.CanRead.ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => _ = staleReadStream.Read(new byte[4], 0, 4));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => _ = staleReadStream.Length);
        snapshot.ToArray().ShouldBe(payload);

        // 3. Concurrent Dispose() during suspended CopyToAsync defers ArrayPool.Return until WriteAsync settles
        Span<byte> freshSpan = writer.GetSpan(payload.Length);
        payload.CopyTo(freshSpan);
        writer.Advance(payload.Length);
        byte[] liveBacking = writer.GetBackingArrayForTests();
        liveBacking.ShouldNotBeSameAs(initialBacking);

        using Stream readStream = writer.AsReadStream(leaveOpen: true);
        using var blockingSink = new BlockingWriteStream();
        Task copyTask = readStream.CopyToAsync(blockingSink);
        await blockingSink.WriteEntered;

        // Dispose while CopyToAsync is suspended inside WriteAsync: backing buffer must NOT be zeroed yet!
        writer.Dispose();
        liveBacking.AsSpan(0, payload.Length).ToArray().ShouldBe(payload);

        blockingSink.ReleaseWrite();
        await copyTask;

        // Captured bytes matched intact payload, and backing buffer is zeroed & returned once CopyToAsync exits
        blockingSink.CapturedBytes.ShouldBe(payload);
        for (int i = 0; i < payload.Length; i++)
            liveBacking[i].ShouldBe((byte)0);
        snapshot.ToArray().ShouldBe(payload);
    }

    // ---- #1279: Sync & Async XmlMtomSerializer DTD prohibition ----

    [Test]
    public async Task Issue1279_XmlMtomSerializer_RejectsAllowDtdAndExternalDtdResolver()
    {
        using var ms = new MemoryStream();
        const string ct = "multipart/related; type=\"application/xop+xml\"; boundary=\"b1\"; start-info=\"text/xml\"";

        var allowDtd = new XmlSerializerOptions { AllowDtd = true };
        var extDtd = new XmlSerializerOptions { ExternalDtdResolver = new DummyDtdResolver() };
        var allowDtdCtx = new Batch4MtomContext(new XmlSerializerOptions { AllowDtd = true });
        var extDtdCtx = new Batch4MtomContext(new XmlSerializerOptions { ExternalDtdResolver = new DummyDtdResolver() });

        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlMtomSerializer.Deserialize<Batch4MtomDto>(ms, ct, allowDtd));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlMtomSerializer.Deserialize<Batch4MtomDto>(ms, ct, extDtd));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlMtomSerializer.Deserialize<Batch4MtomDto>(ms, ct, allowDtdCtx));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlMtomSerializer.Deserialize<Batch4MtomDto>(ms, ct, extDtdCtx));

        await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() => XmlMtomSerializer.DeserializeAsync<Batch4MtomDto>(ms, ct, allowDtd).AsTask());
        await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() => XmlMtomSerializer.DeserializeAsync<Batch4MtomDto>(ms, ct, extDtd).AsTask());
        await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() => XmlMtomSerializer.DeserializeAsync<Batch4MtomDto>(ms, ct, allowDtdCtx).AsTask());
        await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() => XmlMtomSerializer.DeserializeAsync<Batch4MtomDto>(ms, ct, extDtdCtx).AsTask());
    }

    // ---- #1281: Value-free parse errors (no raw sensitive token leakage) ----

    [Test]
    public void Issue1281_MalformedSensitiveTokens_NeverLeakInCoreXmlExceptionMessages()
    {
        static void AssertNoSecret(Action action)
        {
            Exception? ex = TestRecord.Exception(action);
            ex.ShouldNotBeNull();
            for (Exception? cur = ex; cur is not null; cur = cur.InnerException)
                cur.Message.ShouldNotContain(SecretToken,Shouldly.Case.Sensitive);
        }

        AssertNoSecret(() => S.Deserialize<bool>($"<Boolean>{SecretToken}</Boolean>"));
        AssertNoSecret(() => S.Deserialize<int>($"<Int32>{SecretToken}</Int32>"));
        AssertNoSecret(() => S.Deserialize<ulong>($"<UInt64>{SecretToken}</UInt64>"));
        AssertNoSecret(() => S.Deserialize<decimal>($"<Decimal>{SecretToken}</Decimal>"));
        AssertNoSecret(() => S.Deserialize<double>($"<Double>{SecretToken}</Double>"));
        AssertNoSecret(() => S.Deserialize<Half>($"<Half>{SecretToken}</Half>"));
        AssertNoSecret(() => S.Deserialize<DateTime>($"<DateTime>{SecretToken}</DateTime>"));
        AssertNoSecret(() => S.Deserialize<DateTimeOffset>($"<DateTimeOffset>{SecretToken}</DateTimeOffset>"));
        AssertNoSecret(() => S.Deserialize<DateOnly>($"<DateOnly>{SecretToken}</DateOnly>"));
        AssertNoSecret(() => S.Deserialize<TimeOnly>($"<TimeOnly>{SecretToken}</TimeOnly>"));
        AssertNoSecret(() => S.Deserialize<TimeSpan>($"<TimeSpan>{SecretToken}</TimeSpan>"));
        AssertNoSecret(() => S.Deserialize<Guid>($"<Guid>{SecretToken}</Guid>"));
        AssertNoSecret(() => S.Deserialize<Uri>($"<Uri>http://[{SecretToken}</Uri>"));
        AssertNoSecret(() => S.Deserialize<Version>($"<Version>{SecretToken}</Version>"));
        AssertNoSecret(() => S.Deserialize<Version>($"<Version>1.{SecretToken}</Version>"));
        AssertNoSecret(() => S.Deserialize<XmlQualifiedName>($"<XmlQualifiedName>1{SecretToken}</XmlQualifiedName>"));
        AssertNoSecret(() => S.Deserialize<XmlQualifiedName>($"<XmlQualifiedName>{SecretToken}:local</XmlQualifiedName>"));
        AssertNoSecret(() =>
        {
            using var sr = new StringReader($"<Uri>http://[{SecretToken}</Uri>");
            using CoreXmlReader r = new XmlSerializerOptions().CreateReader(sr);
            r.MoveToContent();
            _ = r.ReadElementContentAs(typeof(Uri), null!);
        });
        AssertNoSecret(() => S.Deserialize<Batch4PhiStatus>($"<Batch4PhiStatus>{SecretToken}</Batch4PhiStatus>"));
        AssertNoSecret(() => S.Deserialize<Batch4PhiModel>(
            $"<Batch4PhiModel><Amount>1</Amount><Approved>true</Approved><Status>{SecretToken}</Status></Batch4PhiModel>",
            Batch4PhiContext.Default));
        AssertNoSecret(() => S.Deserialize<Dictionary<string, int>>(
            $"<Dictionary><Entry key='{SecretToken}'><Value>1</Value></Entry><Entry key='{SecretToken}'><Value>2</Value></Entry></Dictionary>"));
        AssertNoSecret(() => S.Deserialize<RecursiveNode>(
            $"<RecursiveNode xmlns:r='urn:system-text-xml:references:v1' r:ref='{SecretToken}'/>",
            new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve }));
        AssertNoSecret(() => S.Deserialize<RecursiveNode>(
            $"<RecursiveNode xmlns:r='urn:system-text-xml:references:v1' r:id='{SecretToken}'><Child r:id='{SecretToken}'/></RecursiveNode>",
            new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve }));
        AssertNoSecret(() => S.Deserialize<RecursiveNode>(
            $"<RecursiveNode xmlns:z='http://schemas.microsoft.com/2003/10/Serialization/' z:Ref='{SecretToken}'/>",
            new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.PreserveDataContract }));
        AssertNoSecret(() => S.Deserialize<RecursiveNode>(
            $"<RecursiveNode xmlns:r='urn:system-text-xml:references:v1' r:id='{SecretToken}'/>",
            new XmlSerializerOptions { ReferenceHandler = new ThrowingAddReferenceHandler() }));
        XmlProcessingException customRefEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<RecursiveNode>(
            $"<RecursiveNode xmlns:r='urn:system-text-xml:references:v1' r:id='{SecretToken}'/>",
            new XmlSerializerOptions { ReferenceHandler = new ThrowingAddReferenceHandler() }));
        customRefEx.Message.ShouldNotContain(SecretToken,Shouldly.Case.Sensitive);
        customRefEx.Message.ShouldNotContain("ResolverInternalDetail",Shouldly.Case.Sensitive);
        AssertNoSecret(() => CoreXml.Dom.XmlDocument.Parse(
            $"<root xml:id='1{SecretToken}'/>",
            new XmlDocumentOptions { XmlIdMode = XmlIdProcessingMode.Strict }));
        AssertNoSecret(() => CoreXml.Dom.XmlDocument.Parse(
            $"<root><a xml:id='{SecretToken}'/><b xml:id='{SecretToken}'/></root>",
            new XmlDocumentOptions { XmlIdMode = XmlIdProcessingMode.Strict }));
        AssertNoSecret(() => FastScalar.ParseInt32(SecretToken));
        AssertNoSecret(() => FastScalar.ParseDecimal(SecretToken));
        AssertNoSecret(() => FastScalar.ParseGuid(SecretToken));
    }

    // ---- #1282: XmlMultipartReader disposal race & SectionBodyStream lifecycle ----

    private sealed class UncooperativePendingReadStream : Stream
    {
        private readonly TaskCompletionSource _readEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<int> _completeRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Memory<byte> _pendingDestination;

        public Task ReadEntered => _readEntered.Task;
        public void WriteLateAndComplete(ReadOnlySpan<byte> bytes)
        {
            bytes.CopyTo(_pendingDestination.Span);
            _completeRead.TrySetResult(bytes.Length);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _pendingDestination = buffer;
            _readEntered.TrySetResult();
            // Intentionally ignores cancellationToken to simulate an uncooperative underlying transport
            return new ValueTask<int>(_completeRead.Task);
        }
    }

    private sealed class SlowChunkedStream(byte[] data, int chunkSize) : Stream
    {
        private int _pos;
        private CancellationTokenSource? _cancelOnNextRead;

        public void CancelOnNextRead(CancellationTokenSource cts) => _cancelOnNextRead = cts;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            CancellationTokenSource? toCancel = Interlocked.Exchange(ref _cancelOnNextRead, null);
            toCancel?.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            int n = Math.Min(Math.Min(chunkSize, buffer.Length), data.Length - _pos);
            if (n <= 0) return 0;
            data.AsSpan(_pos, n).CopyTo(buffer.Span);
            _pos += n;
            return n;
        }
    }

    [Test]
    public async Task Issue1282_SectionBodyStream_DisposesProperly_InvalidatesOnCanceledDrain_AndDefersDisposeDuringPendingRead()
    {
        // 1. Disposing SectionBodyStream sets CanRead = false and rejects reads, while reader still drains to next section
        const string mime =
            "--bnd\r\nContent-ID: <p1>\r\n\r\nhello-part-one\r\n" +
            "--bnd\r\nContent-ID: <p2>\r\n\r\nhello-part-two\r\n" +
            "--bnd--\r\n";
        using (var ms = new MemoryStream(Encoding.ASCII.GetBytes(mime)))
        using (var reader = new XmlMultipartReader(ms, "bnd"))
        {
            XmlMultipartSection? s1 = reader.ReadNextSection();
            s1.ShouldNotBeNull();
            s1.Body.CanRead.ShouldBeTrue();
            byte[] small = new byte[5];
            s1.Body.Read(small, 0, 5).ShouldBe(5);
            s1.Body.Dispose();
            s1.Body.CanRead.ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = s1.Body.Read(small, 0, 1));

            XmlMultipartSection? s2 = reader.ReadNextSection();
            s2.ShouldNotBeNull();
            using var sr = new StreamReader(s2.Body, Encoding.ASCII);
            (await sr.ReadToEndAsync()).ShouldBe("hello-part-two");
        }

        // 2. Canceled DrainAsync invalidates the prior SectionBodyStream immediately
        string largeMime =
            "--bnd\r\nContent-ID: <p1>\r\n\r\n" + new string('A', 200_000) + "\r\n" +
            "--bnd\r\nContent-ID: <p2>\r\n\r\ntwo\r\n--bnd--\r\n";
        using (var slow = new SlowChunkedStream(Encoding.ASCII.GetBytes(largeMime), chunkSize: 128))
        using (var reader = new XmlMultipartReader(slow, "bnd"))
        {
            XmlMultipartSection? s1 = await reader.ReadNextSectionAsync();
            s1.ShouldNotBeNull();
            using var cts = new CancellationTokenSource();
            slow.CancelOnNextRead(cts);
            await Should.ThrowAsync<OperationCanceledException>(() => reader.ReadNextSectionAsync(cts.Token).AsTask());
            s1.Body.CanRead.ShouldBeFalse();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => _ = s1.Body.Read(new byte[4], 0, 4));
        }

        // 3. Dispose() racing an uncooperative pending Stream.ReadAsync does not throw or corrupt before completion
        using var uncooperative = new UncooperativePendingReadStream();
        var racingReader = new XmlMultipartReader(uncooperative, "bnd");
        Task<XmlMultipartSection?> pendingRead = racingReader.ReadNextSectionAsync().AsTask();
        await uncooperative.ReadEntered;

        // Dispose while _input.ReadAsync is still pending (must defer buffer return)
        racingReader.Dispose();

        // Late completion writes into the still-owned buffer; reader observes disposed and cleans up cleanly
        uncooperative.WriteLateAndComplete("--bnd--\r\n"u8);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<ObjectDisposedException>(() => pendingRead);
    }

    // ---- #1283: Dom.XmlDocument concurrent read/dispose safety & PendingBuffer<T> copy safety ----

    [Test]
    public async Task Issue1283_DomXmlDocument_ConcurrentTraversalsAndDispose_NeverCorruptOrFaultUnexpectedly()
    {
        var sb = new StringBuilder("<root xmlns:p='urn:test'>");
        for (int i = 0; i < 64; i++)
            sb.Append(string.Create(CultureInfo.InvariantCulture, $"<p:item id='n{i}'>text-{i}</p:item>"));
        sb.Append("</root>");
        byte[] utf8 = Encoding.UTF8.GetBytes(sb.ToString());

        for (int round = 0; round < 30; round++)
        {
            var doc = CoreXml.Dom.XmlDocument.Parse(utf8);
            XmlElementView root = doc.RootElement;
            using var startGate = new ManualResetEventSlim(false);

            Task readerTask = Task.Run(() =>
            {
                startGate.Wait();
                try
                {
                    for (int iter = 0; iter < 16; iter++)
                    {
                        string inner = root.GetInnerText();
                        inner.ShouldStartWith("text-0",Shouldly.Case.Sensitive);
                        _ = root.EnumerateNamespaces();
                        _ = root.ToElementNode();
                        using var bw = new XmlPooledBufferWriter(256);
                        using var writer = new Utf8XmlWriter(bw, new XmlWriterOptions { NamespaceMode = true });
                        root.WriteTo(writer);
                        writer.Flush();
                    }
                }
                catch (ObjectDisposedException)
                {
                    // Expected once concurrent Dispose() takes effect
                }
            });

            Task disposeTask = Task.Run(() =>
            {
                startGate.Wait();
                Thread.SpinWait((round % 5) * 200);
                doc.Dispose();
            });

            startGate.Set();
            await Task.WhenAll(readerTask, disposeTask);
            ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = root.GetInnerText());
        }
    }

    [Test]
    public void Issue1283_PendingBuffer_ValueCopyDoubleDisposeAndStaleCopyAccess_FailClosed()
    {
        // Case 1: Page-sliced value-type buffer (1-2 elements)
        var small = new PendingBuffer<int>();
        small.AddSlot() = 11;
        small.AddSlot() = 22;
        PendingBuffer<int> smallCopy = small;

        small.Dispose();
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = smallCopy.Span.Length);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = smallCopy.MutableSpan.Length);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = smallCopy.AddSlot());
        smallCopy.Dispose(); // idempotent, no double-return

        // Case 2: Grown exclusive RentalBox buffer (>2 elements)
        var grown = new PendingBuffer<int>();
        for (int i = 0; i < 10; i++)
            grown.AddSlot() = i;
        PendingBuffer<int> grownCopy = grown;

        grown.Dispose();
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = grownCopy.Span.Length);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = grownCopy.MutableSpan.Length);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = grownCopy.AddSlot());
        grownCopy.Dispose(); // idempotent, no double-return

        // Case 3: Reference-type RentalBox buffer
        var refs = new PendingBuffer<string>();
        refs.AddSlot() = "alpha";
        PendingBuffer<string> refsCopy = refs;

        refs.Dispose();
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = refsCopy.Span.Length);
        refsCopy.Dispose();
    }

    private sealed class ThrowingAddReferenceHandler : XmlReferenceHandler
    {
        public override XmlReferenceResolver CreateResolver() => new ThrowingAddReferenceResolver();
    }

    private sealed class ThrowingAddReferenceResolver : XmlReferenceResolver
    {
        public override void AddReference(string referenceId, object value) =>
            throw new InvalidOperationException("ResolverInternalDetail");
        public override string GetReference(object value, out bool alreadyExists) { alreadyExists = false; return "1"; }
        public override object ResolveReference(string referenceId) => throw new InvalidOperationException();
    }

    [Test]
    public async Task Issue1283_DomXmlDocument_ConcurrentDeserializeViewAndDispose_NeverCorrupts()
    {
        byte[] utf8 = "<FlatDto><Name>safe-payload-value</Name></FlatDto>"u8.ToArray();
        for (int round = 0; round < 30; round++)
        {
            var doc = CoreXml.Dom.XmlDocument.Parse(utf8);
            XmlElementView root = doc.RootElement;
            using var startGate = new ManualResetEventSlim(false);

            Task readerTask = Task.Run(() =>
            {
                startGate.Wait();
                try
                {
                    for (int i = 0; i < 64; i++)
                    {
                        FlatDto? dto = root.Deserialize<FlatDto>();
                        (dto?.Name).ShouldBe("safe-payload-value");
                    }
                }
                catch (ObjectDisposedException)
                {
                    // Expected once concurrent Dispose() takes effect
                }
            });

            Task disposeTask = Task.Run(() =>
            {
                startGate.Wait();
                Thread.SpinWait((round % 5) * 150);
                doc.Dispose();
            });

            startGate.Set();
            await Task.WhenAll(readerTask, disposeTask);
            ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => root.Deserialize<FlatDto>());
        }
    }

    [Test]
    public async Task Issue1283_PendingBuffer_CrossThreadReleaseAndGrow_NeverCorruptsLiveSlices()
    {
        for (int round = 0; round < 40; round++)
        {
            var slice0 = new PendingBuffer<int>();
            slice0.AddSlot() = 101;
            slice0.AddSlot() = 202;

            var slice1 = new PendingBuffer<int>();
            slice1.AddSlot() = 303;
            slice1.AddSlot() = 404;

            using var startGate = new ManualResetEventSlim(false);
            Task releaseSlice1 = Task.Run(() =>
            {
                startGate.Wait();
                slice1.Dispose();
            });

            Task growSlice0 = Task.Run(() =>
            {
                startGate.Wait();
                for (int i = 0; i < 8; i++)
                    slice0.AddSlot() = 500 + i;
                slice0.Span[0].ShouldBe(101);
                slice0.Span[1].ShouldBe(202);
                slice0.Span[9].ShouldBe(507);
                slice0.Dispose();
            });

            startGate.Set();
            await Task.WhenAll(releaseSlice1, growSlice0);
        }
    }
}
