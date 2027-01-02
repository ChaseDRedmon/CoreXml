using System.IO.Pipelines;
using System.Text;
using CoreXml.Nodes;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[TestFixture]
public sealed class XmlSerializerOptionsQuotasTests
{
    public sealed class QuotaSample
    {
        public string? Value { get; set; }
        public int Number { get; set; }
    }

    [Test]
    public void Defaults_PreserveExistingBehavior()
    {
        var xml10 = new XmlSerializerOptions();
        xml10.OmitXmlDeclaration.ShouldBeTrue();
        xml10.RejectProcessingInstructions.ShouldBeFalse();
        xml10.MaxAttributes.ShouldBe(256);
        xml10.MaxNameLength.ShouldBe(4096);
        xml10.MaxNamespaceDeclarations.ShouldBe(65_536);

        var xml11 = new XmlSerializerOptions { XmlVersion = XmlVersion.Xml11 };
        xml11.OmitXmlDeclaration.ShouldBeFalse();
    }

    [Test]
    public void Validation_RejectsNonPositiveQuotas_AndFreezesAllFiveProperties()
    {
        var options = new XmlSerializerOptions();
        int[] invalidValues = [0, -1, int.MinValue];
        foreach (int invalid in invalidValues)
        {
            Should.Throw<ArgumentOutOfRangeException>(() => options.MaxAttributes = invalid);
            Should.Throw<ArgumentOutOfRangeException>(() => options.MaxNameLength = invalid);
            Should.Throw<ArgumentOutOfRangeException>(() => options.MaxNamespaceDeclarations = invalid);
        }

        options.OmitXmlDeclaration = false;
        options.RejectProcessingInstructions = true;
        options.MaxAttributes = 5;
        options.MaxNameLength = 32;
        options.MaxNamespaceDeclarations = 7;

        var copy = new XmlSerializerOptions(options);
        copy.IsReadOnly.ShouldBeFalse();
        copy.OmitXmlDeclaration.ShouldBeFalse();
        copy.RejectProcessingInstructions.ShouldBeTrue();
        copy.MaxAttributes.ShouldBe(5);
        copy.MaxNameLength.ShouldBe(32);
        copy.MaxNamespaceDeclarations.ShouldBe(7);

        options.MakeReadOnly();
        Should.Throw<InvalidOperationException>(() => options.OmitXmlDeclaration = true);
        Should.Throw<InvalidOperationException>(() => options.RejectProcessingInstructions = false);
        Should.Throw<InvalidOperationException>(() => options.MaxAttributes = 10);
        Should.Throw<InvalidOperationException>(() => options.MaxNameLength = 64);
        Should.Throw<InvalidOperationException>(() => options.MaxNamespaceDeclarations = 10);
    }

    [Test]
    public void CopyConstructor_PreservesUnsetXml10AndXml11OmitXmlDeclarationDefaults()
    {
        var unset = new XmlSerializerOptions();
        var unsetCopy = new XmlSerializerOptions(unset);
        unsetCopy.OmitXmlDeclaration.ShouldBeTrue();
        unsetCopy.XmlVersion = XmlVersion.Xml11;
        unsetCopy.OmitXmlDeclaration.ShouldBeFalse();

        var explicitOmit = new XmlSerializerOptions { OmitXmlDeclaration = true };
        var explicitCopy = new XmlSerializerOptions(explicitOmit);
        explicitCopy.XmlVersion = XmlVersion.Xml11;
        explicitCopy.OmitXmlDeclaration.ShouldBeTrue();
    }

    [Test]
    public async Task OmitXmlDeclaration_ControlsDeclarationAcrossAllWritePaths()
    {
        var sample = new QuotaSample { Value = "hello", Number = 42 };
        var omit = new XmlSerializerOptions { OmitXmlDeclaration = true };
        var emit = new XmlSerializerOptions { OmitXmlDeclaration = false };

        // Default XML 1.0 remains declaration-free
        XmlSerializer.Serialize(sample).ShouldNotStartWith("<?xml");

        // String
        XmlSerializer.Serialize(sample, omit).ShouldNotStartWith("<?xml");
        XmlSerializer.Serialize(sample, emit).ShouldStartWith("<?xml version=\"1.0\"");

        // UTF-8 bytes
        Encoding.UTF8.GetString(XmlSerializer.SerializeToUtf8Bytes(sample, omit)).ShouldNotStartWith("<?xml");
        Encoding.UTF8.GetString(XmlSerializer.SerializeToUtf8Bytes(sample, emit)).ShouldStartWith("<?xml version=\"1.0\"");

        // Stream (sync)
        using (var omitStream = new MemoryStream())
        {
            XmlSerializer.Serialize(omitStream, sample, omit);
            Encoding.UTF8.GetString(omitStream.ToArray()).ShouldNotStartWith("<?xml");
        }
        using (var emitStream = new MemoryStream())
        {
            XmlSerializer.Serialize(emitStream, sample, emit);
            Encoding.UTF8.GetString(emitStream.ToArray()).ShouldStartWith("<?xml version=\"1.0\"");
        }

        // Stream (async flat path)
        using (var omitAsyncStream = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(omitAsyncStream, sample, omit);
            Encoding.UTF8.GetString(omitAsyncStream.ToArray()).ShouldNotStartWith("<?xml");
        }
        using (var emitAsyncStream = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(emitAsyncStream, sample, emit);
            Encoding.UTF8.GetString(emitAsyncStream.ToArray()).ShouldStartWith("<?xml version=\"1.0\"");
        }

        // PipeWriter (async)
        var omitPipe = new Pipe();
        Task omitPipeTask = XmlSerializer.SerializeAsync(omitPipe.Writer, sample, omit);
        await omitPipeTask;
        await omitPipe.Writer.CompleteAsync();
        string omitPipeText = await ReadPipeToStringAsync(omitPipe.Reader);
        omitPipeText.ShouldNotStartWith("<?xml");

        var emitPipe = new Pipe();
        Task emitPipeTask = XmlSerializer.SerializeAsync(emitPipe.Writer, sample, emit);
        await emitPipeTask;
        await emitPipe.Writer.CompleteAsync();
        string emitPipeText = await ReadPipeToStringAsync(emitPipe.Reader);
        emitPipeText.ShouldStartWith("<?xml version=\"1.0\"");

        // XML 1.1 default emits declaration; explicit OmitXmlDeclaration = true suppresses it
        var xml11Default = new XmlSerializerOptions { XmlVersion = XmlVersion.Xml11 };
        var xml11Omit = new XmlSerializerOptions { XmlVersion = XmlVersion.Xml11, OmitXmlDeclaration = true };
        XmlSerializer.Serialize(sample, xml11Default).ShouldStartWith("<?xml version=\"1.1\"");
        XmlSerializer.Serialize(sample, xml11Omit).ShouldNotStartWith("<?xml");

        // Source-generated context respects OmitXmlDeclaration = false
        var emitCtx = new QuotaTestContext(new XmlSerializerOptions { OmitXmlDeclaration = false });
        XmlSerializer.Serialize(sample, emitCtx).ShouldStartWith("<?xml version=\"1.0\"");
        Encoding.UTF8.GetString(XmlSerializer.SerializeToUtf8Bytes(sample, emitCtx)).ShouldStartWith("<?xml version=\"1.0\"");
    }

    [Test]
    public async Task RejectProcessingInstructions_RejectsPrologContentEpilog_AllowsLeadingXmlDecl()
    {
        var allow = new XmlSerializerOptions { RejectProcessingInstructions = false };
        var reject = new XmlSerializerOptions { RejectProcessingInstructions = true };

        const string declOnly = "<?xml version=\"1.0\" encoding=\"utf-8\"?><QuotaSample><Value>ok</Value><Number>1</Number></QuotaSample>";
        byte[] declOnlyBytes = Encoding.UTF8.GetBytes(declOnly);

        // Leading XML declaration remains allowed across all entry points
        XmlSerializer.Deserialize<QuotaSample>(declOnly, reject)!.Value.ShouldBe("ok");
        XmlSerializer.Deserialize<QuotaSample>(declOnlyBytes.AsSpan(), reject)!.Value.ShouldBe("ok");
        using (var ms = new MemoryStream(declOnlyBytes))
            XmlSerializer.Deserialize<QuotaSample>(ms, reject)!.Value.ShouldBe("ok");
        (await DeserializePipeOneByteChunksAsync<QuotaSample>(declOnlyBytes, reject))!.Value.ShouldBe("ok");
        using (var ms = new MemoryStream(declOnlyBytes))
        using (CoreXmlReader reader = reject.CreateReader(ms))
            ReadAll(reader);

        string[] withPi =
        [
            "<?pi data?><QuotaSample><Value>ok</Value><Number>1</Number></QuotaSample>",
            "<?xml version=\"1.0\" encoding=\"utf-8\"?><?pi data?><QuotaSample><Value>ok</Value><Number>1</Number></QuotaSample>",
            "<QuotaSample><?pi data?><Value>ok</Value><Number>1</Number></QuotaSample>",
            "<QuotaSample><Value>o<?pi data?>k</Value><Number>1</Number></QuotaSample>",
            "<QuotaSample><Value>ok</Value><Number>1</Number></QuotaSample><?pi data?>",
        ];

        foreach (string xml in withPi)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(xml);

            // Default (false) continues allowing PIs
            XmlSerializer.Deserialize<QuotaSample>(xml, allow).ShouldNotBeNull();
            XmlSerializer.Deserialize<QuotaSample>(utf8.AsSpan(), allow).ShouldNotBeNull();

            // reject (true) fails across string, span, stream, 1-byte PipeReader, CreateReader, XmlElementNode.Parse
            Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<QuotaSample>(xml, reject));
            Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<QuotaSample>(utf8.AsSpan(), reject));
            using (var ms = new MemoryStream(utf8))
                Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<QuotaSample>(ms, reject));
            await Should.ThrowAsync<XmlProcessingException>(async () =>
                await DeserializePipeOneByteChunksAsync<QuotaSample>(utf8, reject));
            using (var ms = new MemoryStream(utf8))
            using (CoreXmlReader reader = reject.CreateReader(ms))
                Should.Throw<XmlProcessingException>(() => ReadAll(reader));
            Should.Throw<XmlProcessingException>(() => XmlElementNode.Parse(utf8.AsSpan(), reject));
        }

        // Source-generated context fast-path gate cannot bypass RejectProcessingInstructions
        var rejectCtx = new QuotaTestContext(new XmlSerializerOptions { RejectProcessingInstructions = true });
        byte[] contentPiBytes = Encoding.UTF8.GetBytes("<QuotaSample><Value>ok</Value><?pi x?><Number>1</Number></QuotaSample>");
        Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<QuotaSample>(contentPiBytes.AsSpan(), rejectCtx));
        Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<QuotaSample>(Encoding.UTF8.GetString(contentPiBytes), rejectCtx));
    }

    [Test]
    public async Task MaxAttributes_EnforcesExactBoundary_IndependentlyFromXmlns()
    {
        const int limit = 3;
        var opts = new XmlSerializerOptions { MaxAttributes = limit, MaxNamespaceDeclarations = 2 };

        // 3 ordinary attributes + 2 xmlns declarations => exact boundary succeeds
        string exactXml = "<QuotaSample a0=\"0\" a1=\"1\" a2=\"2\" xmlns:p0=\"urn:0\" xmlns:p1=\"urn:1\"><Value>ok</Value><Number>7</Number></QuotaSample>";
        byte[] exactUtf8 = Encoding.UTF8.GetBytes(exactXml);

        XmlSerializer.Deserialize<QuotaSample>(exactXml, opts)!.Number.ShouldBe(7);
        XmlSerializer.Deserialize<QuotaSample>(exactUtf8.AsSpan(), opts)!.Number.ShouldBe(7);
        using (var ms = new MemoryStream(exactUtf8))
            XmlSerializer.Deserialize<QuotaSample>(ms, opts)!.Number.ShouldBe(7);
        (await DeserializePipeOneByteChunksAsync<QuotaSample>(exactUtf8, opts))!.Number.ShouldBe(7);
        using (var ms = new MemoryStream(exactUtf8))
        using (CoreXmlReader reader = opts.CreateReader(ms))
            ReadAll(reader);

        // 4 ordinary attributes => throws MaxAttributesExceeded everywhere
        string overXml = "<QuotaSample a0=\"0\" a1=\"1\" a2=\"2\" a3=\"3\" xmlns:p0=\"urn:0\"><Value>ok</Value><Number>7</Number></QuotaSample>";
        byte[] overUtf8 = Encoding.UTF8.GetBytes(overXml);

        Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<QuotaSample>(overXml, opts))
            .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);
        Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<QuotaSample>(overUtf8.AsSpan(), opts))
            .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);
        using (var ms = new MemoryStream(overUtf8))
            Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<QuotaSample>(ms, opts))
                .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);
        (await Should.ThrowAsync<XmlProcessingException>(async () =>
            await DeserializePipeOneByteChunksAsync<QuotaSample>(overUtf8, opts)))
            .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);
        using (var ms = new MemoryStream(overUtf8))
        using (CoreXmlReader reader = opts.CreateReader(ms))
            Should.Throw<XmlProcessingException>(() => ReadAll(reader))
                .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);

        // Source-generated context fast-path gate cannot bypass MaxAttributes
        var ctx = new QuotaTestContext(new XmlSerializerOptions { MaxAttributes = limit });
        Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<QuotaSample>(overUtf8.AsSpan(), ctx))
            .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);
    }

    [Test]
    public async Task MaxNameLength_EnforcesExactBoundary_ForElementAndAttributeNames()
    {
        const int limit = 12;
        var opts = new XmlSerializerOptions { MaxNameLength = limit };
        string exactElem = new('e', limit);
        string overElem = new('e', limit + 1);
        string exactAttr = new('a', limit);
        string overAttr = new('a', limit + 1);

        // Exact element and attribute names succeed (12 <= 12)
        string exactXml = $"<QuotaSample {exactAttr}=\"v\"><{exactElem}>x</{exactElem}><Value>ok</Value><Number>2</Number></QuotaSample>";
        byte[] exactUtf8 = Encoding.UTF8.GetBytes(exactXml);

        XmlSerializer.Deserialize<QuotaSample>(exactXml, opts)!.Number.ShouldBe(2);
        XmlSerializer.Deserialize<QuotaSample>(exactUtf8.AsSpan(), opts)!.Number.ShouldBe(2);
        using (var ms = new MemoryStream(exactUtf8))
            XmlSerializer.Deserialize<QuotaSample>(ms, opts)!.Number.ShouldBe(2);
        (await DeserializePipeOneByteChunksAsync<QuotaSample>(exactUtf8, opts))!.Number.ShouldBe(2);
        using (var ms = new MemoryStream(exactUtf8))
        using (CoreXmlReader reader = opts.CreateReader(ms))
            ReadAll(reader);

        // Over-limit element name throws MaxNameLengthExceeded across all entry points
        string overElemXml = $"<QuotaSample><{overElem}>x</{overElem}><Value>ok</Value><Number>2</Number></QuotaSample>";
        byte[] overElemUtf8 = Encoding.UTF8.GetBytes(overElemXml);

        Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<QuotaSample>(overElemXml, opts))
            .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
        Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<QuotaSample>(overElemUtf8.AsSpan(), opts))
            .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
        using (var ms = new MemoryStream(overElemUtf8))
            Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<QuotaSample>(ms, opts))
                .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
        (await Should.ThrowAsync<XmlProcessingException>(async () =>
            await DeserializePipeOneByteChunksAsync<QuotaSample>(overElemUtf8, opts)))
            .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
        using (var ms = new MemoryStream(overElemUtf8))
        using (CoreXmlReader reader = opts.CreateReader(ms))
            Should.Throw<XmlProcessingException>(() => ReadAll(reader))
                .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);

        // Over-limit attribute name throws MaxNameLengthExceeded across all entry points
        string overAttrXml = $"<QuotaSample {overAttr}=\"v\"><Value>ok</Value><Number>2</Number></QuotaSample>";
        byte[] overAttrUtf8 = Encoding.UTF8.GetBytes(overAttrXml);

        Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<QuotaSample>(overAttrXml, opts))
            .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
        Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<QuotaSample>(overAttrUtf8.AsSpan(), opts))
            .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
        using (var ms = new MemoryStream(overAttrUtf8))
            Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<QuotaSample>(ms, opts))
                .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
        (await Should.ThrowAsync<XmlProcessingException>(async () =>
            await DeserializePipeOneByteChunksAsync<QuotaSample>(overAttrUtf8, opts)))
            .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
        using (var ms = new MemoryStream(overAttrUtf8))
        using (CoreXmlReader reader = opts.CreateReader(ms))
            Should.Throw<XmlProcessingException>(() => ReadAll(reader))
                .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);

        // UTF-8 byte length is enforced consistently for multi-byte UTF-16 names (5 * 3 = 15 > 12 bytes, only 5 chars)
        string multiByteName = new('中', 5);
        string multiByteXml = $"<QuotaSample><{multiByteName}/></QuotaSample>";
        Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<QuotaSample>(multiByteXml, opts))
            .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
        (await Should.ThrowAsync<XmlProcessingException>(async () =>
            await DeserializePipeOneByteChunksAsync<QuotaSample>(Encoding.UTF8.GetBytes(multiByteXml), opts)))
            .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);

        // Source-generated context fast-path gate cannot bypass MaxNameLength
        var ctx = new QuotaTestContext(new XmlSerializerOptions { MaxNameLength = limit });
        Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<QuotaSample>(overElemUtf8.AsSpan(), ctx))
            .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
    }

    [Test]
    public async Task MaxNamespaceDeclarations_EnforcesExactBoundary_AcrossAllEntryPoints()
    {
        const int limit = 2;
        var opts = new XmlSerializerOptions { MaxNamespaceDeclarations = limit };

        string exactXml = "<QuotaSample xmlns:p0=\"urn:0\" xmlns:p1=\"urn:1\"><Value>ok</Value><Number>3</Number></QuotaSample>";
        byte[] exactUtf8 = Encoding.UTF8.GetBytes(exactXml);

        XmlSerializer.Deserialize<QuotaSample>(exactXml, opts)!.Number.ShouldBe(3);
        XmlSerializer.Deserialize<QuotaSample>(exactUtf8.AsSpan(), opts)!.Number.ShouldBe(3);
        using (var ms = new MemoryStream(exactUtf8))
            XmlSerializer.Deserialize<QuotaSample>(ms, opts)!.Number.ShouldBe(3);
        (await DeserializePipeOneByteChunksAsync<QuotaSample>(exactUtf8, opts))!.Number.ShouldBe(3);
        using (var ms = new MemoryStream(exactUtf8))
        using (CoreXmlReader reader = opts.CreateReader(ms))
            ReadAll(reader);

        string overXml = "<QuotaSample xmlns:p0=\"urn:0\" xmlns:p1=\"urn:1\" xmlns:p2=\"urn:2\"><Value>ok</Value><Number>3</Number></QuotaSample>";
        byte[] overUtf8 = Encoding.UTF8.GetBytes(overXml);

        Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<QuotaSample>(overXml, opts))
            .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded);
        Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<QuotaSample>(overUtf8.AsSpan(), opts))
            .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded);
        using (var ms = new MemoryStream(overUtf8))
            Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<QuotaSample>(ms, opts))
                .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded);
        (await Should.ThrowAsync<XmlProcessingException>(async () =>
            await DeserializePipeOneByteChunksAsync<QuotaSample>(overUtf8, opts)))
            .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded);
        using (var ms = new MemoryStream(overUtf8))
        using (CoreXmlReader reader = opts.CreateReader(ms))
            Should.Throw<XmlProcessingException>(() => ReadAll(reader))
                .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded);

        // Source-generated context fast-path gate cannot bypass MaxNamespaceDeclarations
        var ctx = new QuotaTestContext(new XmlSerializerOptions { MaxNamespaceDeclarations = limit });
        Should.Throw<XmlProcessingException>(() => XmlSerializer.Deserialize<QuotaSample>(overUtf8.AsSpan(), ctx))
            .FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded);
    }

    private static void ReadAll(CoreXmlReader reader)
    {
        while (reader.Read())
        {
        }
    }

    private static async Task<string> ReadPipeToStringAsync(PipeReader reader)
    {
        using var ms = new MemoryStream();
        while (true)
        {
            ReadResult result = await reader.ReadAsync();
            foreach (ReadOnlyMemory<byte> segment in result.Buffer)
                ms.Write(segment.Span);
            reader.AdvanceTo(result.Buffer.End);
            if (result.IsCompleted) break;
        }
        await reader.CompleteAsync();
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static async Task<T?> DeserializePipeOneByteChunksAsync<T>(byte[] data, XmlSerializerOptions options)
    {
        var pipe = new Pipe();
        Task writerTask = Task.Run(async () =>
        {
            try
            {
                for (int i = 0; i < data.Length; i++)
                {
                    await pipe.Writer.WriteAsync(data.AsMemory(i, 1));
                }
                await pipe.Writer.CompleteAsync();
            }
            catch (Exception ex)
            {
                await pipe.Writer.CompleteAsync(ex);
            }
        });

        try
        {
            return await XmlSerializer.DeserializeAsync<T>(pipe.Reader, options);
        }
        finally
        {
            await pipe.Reader.CompleteAsync();
            await writerTask;
        }
    }
}

[XmlSerializable(typeof(XmlSerializerOptionsQuotasTests.QuotaSample))]
internal sealed partial class QuotaTestContext : XmlSerializerContext;
