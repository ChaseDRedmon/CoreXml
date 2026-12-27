using System.Buffers;
using System.IO.Pipelines;
using System.Runtime.Serialization;
using System.Text;
using CoreXml;
using CoreXml.Internal;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Dedicated models & source-gen contexts for Low1 (#1320, #1323, #1324, #1327).

[XmlRoot("Low1NilModel")]
public sealed class Low1NilModel
{
    [XmlElement("Text")] public string? Text { get; set; }
    [XmlElement("Count")] public int? Count { get; set; }
    [XmlElement("Child")] public Low1NilChild? Child { get; set; }
    [XmlElement("Items")] public List<string?>? Items { get; set; }
}

public sealed class Low1NilChild
{
    [XmlElement("Label")] public string? Label { get; set; }
}

[XmlSerializable(typeof(Low1NilModel))]
[XmlSerializable(typeof(Low1NilChild))]
public sealed partial class Low1NilContext : XmlSerializerContext;

[DataContract(Name = "Low1DcNilModel", Namespace = "urn:low1:dc")]
public sealed class Low1DcNilModel
{
    [DataMember(Order = 1)] public string? Text { get; set; }
    [DataMember(Order = 2)] public int? Count { get; set; }
    [DataMember(Order = 3)] public Low1DcNilChild? Child { get; set; }
}

[DataContract(Name = "Low1DcNilChild", Namespace = "urn:low1:dc")]
public sealed class Low1DcNilChild
{
    [DataMember(Order = 1)] public string? Label { get; set; }
}

[XmlSourceGenerationOptions(UseDataContractAttributes = true)]
[XmlSerializable(typeof(Low1DcNilModel))]
[XmlSerializable(typeof(Low1DcNilChild))]
public sealed partial class Low1DcNilContext : XmlSerializerContext;

[DataContract(Name = "Low1DcNode", Namespace = "urn:low1:cycle")]
public sealed class Low1DcNode
{
    [DataMember(Order = 1)] public string Name { get; set; } = string.Empty;
    [DataMember(Order = 2)] public Low1DcNode? Next { get; set; }
}

[DataContract(Name = "Low1DcRefNode", Namespace = "urn:low1:cycle", IsReference = true)]
public sealed class Low1DcRefNode
{
    [DataMember(Order = 1)] public string Name { get; set; } = string.Empty;
    [DataMember(Order = 2)] public Low1DcRefNode? Next { get; set; }
}

[DataContract(Name = "Low1DcDictHost", Namespace = "urn:low1:cycle")]
public sealed class Low1DcDictHost
{
    [DataMember(Order = 1)] public string Name { get; set; } = string.Empty;
    [DataMember(Order = 2)] public Dictionary<string, Low1DcDictHost>? Links { get; set; }
}

[DataContract(Name = "Low1DcDictDagHost", Namespace = "urn:low1:cycle")]
public sealed class Low1DcDictDagHost
{
    [DataMember(Order = 1)] public Dictionary<string, string>? First { get; set; }
    [DataMember(Order = 2)] public Dictionary<string, string>? Second { get; set; }
}

[CollectionDataContract(Name = "Low1SelfDict", Namespace = "urn:low1:cycle", ItemName = "Entry", KeyName = "K", ValueName = "V")]
public sealed class Low1SelfDcDict : Dictionary<string, Low1SelfDcDict>;

[XmlSourceGenerationOptions(UseDataContractAttributes = true)]
[XmlSerializable(typeof(Low1DcNode))]
[XmlSerializable(typeof(Low1DcRefNode))]
[XmlSerializable(typeof(Low1DcDictHost))]
[XmlSerializable(typeof(Low1DcDictDagHost))]
public sealed partial class Low1DcCycleContext : XmlSerializerContext;

public sealed class Low1SerializerEncodingWriterTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    [TestCase("unicode")]
    [TestCase("UNICODE")]
    [TestCase("unicodeFFFE")]
    [TestCase("UNICODEFFFE")]
    [TestCase("\"unicode\"")]
    [TestCase("\"unicodeFFFE\"")]
    [TestCase("ucs-2")]
    [TestCase("iso-10646-ucs-2")]
    public void Issue1320_TryResolveTransportCharset_RejectsNonStandardBclOnlyAliases(string charset)
    {
        XmlEncoding.TryResolveTransportCharset(charset, out Encoding? enc, out XmlTransportCharsetKind kind).ShouldBeFalse();
        enc.ShouldBeNull();
        kind.ShouldBe(XmlTransportCharsetKind.Utf8);
    }
    [TestCase("utf-8",65001,XmlTransportCharsetKind.Utf8,0)]
    [TestCase("utf-16",1200,XmlTransportCharsetKind.Utf16Ambiguous,2)]
    [TestCase("utf-16le",1200,XmlTransportCharsetKind.Utf16LittleEndian,2)]
    [TestCase("utf-16be",1201,XmlTransportCharsetKind.Utf16BigEndian,2)]
    [TestCase("utf-32",12000,XmlTransportCharsetKind.Other,4)]
    [TestCase("utf-32le",12000,XmlTransportCharsetKind.Other,0)]
    [TestCase("utf-32be",12001,XmlTransportCharsetKind.Other,0)]
    [TestCase("us-ascii",20127,XmlTransportCharsetKind.Other,0)]
    [TestCase("iso-8859-1",28591,XmlTransportCharsetKind.Other,0)]
    [TestCase("windows-1252",1252,XmlTransportCharsetKind.Other,0)]
    public void Issue1320_TryResolveTransportCharset_ResolvesStandardIanaXmlCharsetsWithStrictCodecs(
        string charset,
        int expectedCodePage,
        XmlTransportCharsetKind expectedKind,
        int expectedPreambleLength)
    {
        XmlEncoding.TryResolveTransportCharset(charset, out Encoding? enc, out XmlTransportCharsetKind kind).ShouldBeTrue();
        enc.ShouldNotBeNull();
        enc!.CodePage.ShouldBe(expectedCodePage);
        kind.ShouldBe(expectedKind);
        enc.Preamble.Length.ShouldBe(expectedPreambleLength);
        enc.DecoderFallback.ShouldBeOfType<DecoderExceptionFallback>();
        enc.EncoderFallback.ShouldBeOfType<EncoderExceptionFallback>();
    }

    [Test]
    public async Task Issue1320_NonTransportTranscodingStream_WrapsDecoderFallbackExceptionAcrossAllAsyncPaths()
    {
        // Invalid non-ASCII byte (0xFF) inside US-ASCII transcoded stream.
        byte[] badObject = [.. "<Low1NilModel><Text>ok"u8, 0xFF, .. "</Text></Low1NilModel>"u8];
        byte[] badScalar = [.. "<String>ok"u8, 0xFF, .. "</String>"u8];
        byte[] badWrapped = [.. "<List><Item><Text>ok"u8, 0xFF, .. "</Text></Item></List>"u8];
        byte[] badFramed = [0x1E, .. badObject];

        // 1. Default buffer size object streaming (DeserializeDecodedAsync)
        using (var raw = new MemoryStream(badObject))
        using (Stream trans = XmlEncoding.CreateTranscodingReadStream(raw, Encoding.ASCII, isTransportEncoding: false))
        {
            XmlProcessingException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(                () => S.DeserializeAsync<Low1NilModel>(trans).AsTask());
            ex.InnerException.ShouldBeOfType<DecoderFallbackException>();
        }

        // 2. Custom buffer size object streaming (DeserializeFromPipeCoreAsync)
        using (var raw = new MemoryStream(badObject))
        using (Stream trans = XmlEncoding.CreateTranscodingReadStream(raw, Encoding.ASCII, isTransportEncoding: false))
        {
            var customBuf = new XmlSerializerOptions { DefaultBufferSize = 4096 };
            XmlProcessingException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(                () => S.DeserializeAsync<Low1NilModel>(trans, customBuf).AsTask());
            ex.InnerException.ShouldBeOfType<DecoderFallbackException>();
        }

        // 3. Scalar async path (XmlSerializer.AsyncRead -> XmlStreamTextReader)
        using (var raw = new MemoryStream(badScalar))
        using (Stream trans = XmlEncoding.CreateTranscodingReadStream(raw, Encoding.ASCII, isTransportEncoding: false))
        {
            XmlProcessingException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(                () => S.DeserializeAsync<string>(trans).AsTask());
            (ex.InnerException is DecoderFallbackException || ex.InnerException?.InnerException is DecoderFallbackException).ShouldBeTrue(                $"Expected DecoderFallbackException in InnerException chain, got {ex.InnerException?.GetType().FullName} -> {ex.InnerException?.InnerException?.GetType().FullName}");
        }

        // 4. Wrapped sequence async path (XmlSerializer.AsyncSequenceRead)
        using (var raw = new MemoryStream(badWrapped))
        using (Stream trans = XmlEncoding.CreateTranscodingReadStream(raw, Encoding.ASCII, isTransportEncoding: false))
        {
            XmlProcessingException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            {
                await foreach (Low1NilModel? _ in S.DeserializeAsyncEnumerable<Low1NilModel>(trans))
                {
                }
            });
            ex.InnerException.ShouldBeOfType<DecoderFallbackException>();
        }

        // 5. Framed sequence async path (XmlSerializer.AsyncSequenceRead.MoveFramedAsync)
        using (var raw = new MemoryStream(badFramed))
        using (Stream trans = XmlEncoding.CreateTranscodingReadStream(raw, Encoding.ASCII, isTransportEncoding: false))
        {
            XmlProcessingException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            {
                await foreach (Low1NilModel? _ in S.DeserializeAsyncEnumerable<Low1NilModel>(trans, XmlAsyncSequenceMode.FramedDocuments))
                {
                }
            });
            ex.InnerException.ShouldBeOfType<DecoderFallbackException>();
        }

        // 6. PreservesReferences / Union stream path (DeserializeUnionFromStreamAsync)
        using (var raw = new MemoryStream(badObject))
        using (Stream trans = XmlEncoding.CreateTranscodingReadStream(raw, Encoding.ASCII, isTransportEncoding: false))
        {
            var refOpts = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve };
            XmlProcessingException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(                () => S.DeserializeAsync<Low1NilModel>(trans, refOpts).AsTask());
            ex.InnerException.ShouldBeOfType<DecoderFallbackException>();
        }
    }

    [Test]
    public async Task Issue1320_Utf8TransportStreamAndPipe_RejectContradictoryDeclarationsAndUtf32BomEvenWithOptInOptions()
    {
        var optIn = new XmlSerializerOptions
        {
            AllowLatin1AndWindows1252 = true,
            AllowAdditionalEncodings = true,
            EncodingProvider = CodePagesEncodingProvider.Instance,
        };

        byte[][] contradictoryPayloads =
        [
            Encoding.ASCII.GetBytes("<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><Low1NilModel><Text>x</Text></Low1NilModel>"),
            [0xEF, 0xBB, 0xBF, .. Encoding.ASCII.GetBytes("<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><Low1NilModel><Text>x</Text></Low1NilModel>")],
            [0xEF, 0xBB, 0xBF, .. Encoding.ASCII.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-16\"?><Low1NilModel><Text>x</Text></Low1NilModel>")],
            [0xFF, 0xFE, 0x00, 0x00, .. new UTF32Encoding(false, false).GetBytes("<Low1NilModel><Text>x</Text></Low1NilModel>")],
            [0x00, 0x00, 0xFE, 0xFF, .. new UTF32Encoding(true, false).GetBytes("<Low1NilModel><Text>x</Text></Low1NilModel>")],
            Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16le\"?><Low1NilModel><Text>x</Text></Low1NilModel>"),
        ];

        foreach (byte[] payload in contradictoryPayloads)
        {
            // Stream via XmlUtf8TransportStream
            using (var ms = new MemoryStream(payload))
            using (Stream labelled = XmlEncoding.CreateUtf8TransportStream(ms))
            {
                await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => S.DeserializeAsync<Low1NilModel>(labelled, optIn).AsTask());
            }

            // PipeReader via DeserializeUtf8TransportAsync
            PipeReader pipeReader = PipeReader.Create(new ReadOnlySequence<byte>(payload));
            try
            {
                await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(                    () => S.DeserializeUtf8TransportAsync(pipeReader, typeof(Low1NilModel), optIn).AsTask());
            }
            finally
            {
                await pipeReader.CompleteAsync();
            }
        }
    }
    [TestCase('>')]
    [TestCase(' ')]
    [TestCase('\0')]
    [TestCase('<')]
    [TestCase('x')]
    public async Task Issue1323_FragmentRenderer_RejectsInvalidQuoteCharOnElementAndAttribute(char badQuote)
    {
        // Element node returning bad QuoteChar:
        // - ReadOuterXml / ReadOuterXmlAsync on <r a="val"/> rejects elementQuote
        // - ReadInnerXml / ReadInnerXmlAsync on <r><c a="val"/></r> rejects child elementQuote
        for (int mode = 0; mode < 4; mode++)
        {
            bool isInner = mode is 0 or 2;
            using var reader = new MaliciousFragmentReader(
                elementQuote: badQuote,
                attrQuote: '"',
                emitAttributeOnElement: true,
                childNodeType: isInner ? CoreXmlNodeType.Element : null,
                childName: isInner ? "c" : "");
            reader.Read().ShouldBeTrue();

            switch (mode)
            {
                case 0:
                    ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => reader.ReadInnerXml());
                    break;
                case 1:
                    ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => reader.ReadOuterXml());
                    break;
                case 2:
                    await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentException>(() => reader.ReadInnerXmlAsync());
                    break;
                default:
                    await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentException>(() => reader.ReadOuterXmlAsync());
                    break;
            }
        }

        // Attribute node returning bad QuoteChar even when element QuoteChar is valid '"'
        for (int mode = 0; mode < 4; mode++)
        {
            bool isInner = mode is 0 or 2;
            using var reader = new MaliciousFragmentReader(
                elementQuote: '"',
                attrQuote: badQuote,
                emitAttributeOnElement: true,
                childNodeType: isInner ? CoreXmlNodeType.Element : null,
                childName: isInner ? "c" : "");
            reader.Read().ShouldBeTrue();

            switch (mode)
            {
                case 0:
                    ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => reader.ReadInnerXml());
                    break;
                case 1:
                    ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => reader.ReadOuterXml());
                    break;
                case 2:
                    await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentException>(() => reader.ReadInnerXmlAsync());
                    break;
                default:
                    await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentException>(() => reader.ReadOuterXmlAsync());
                    break;
            }
        }

        // Directly positioned on Attribute node with bad QuoteChar (sync + async)
        using (var directInner = new MaliciousFragmentReader(elementQuote: '"', attrQuote: badQuote, emitAttributeOnElement: true))
        {
            directInner.Read().ShouldBeTrue();
            directInner.MoveToFirstAttribute().ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => directInner.ReadInnerXml());
        }
        using (var directOuter = new MaliciousFragmentReader(elementQuote: '"', attrQuote: badQuote, emitAttributeOnElement: true))
        {
            directOuter.Read().ShouldBeTrue();
            directOuter.MoveToFirstAttribute().ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => directOuter.ReadOuterXml());
        }
        using (var directInnerAsync = new MaliciousFragmentReader(elementQuote: '"', attrQuote: badQuote, emitAttributeOnElement: true))
        {
            directInnerAsync.Read().ShouldBeTrue();
            directInnerAsync.MoveToFirstAttribute().ShouldBeTrue();
            await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentException>(() => directInnerAsync.ReadInnerXmlAsync());
        }
        using (var directOuterAsync = new MaliciousFragmentReader(elementQuote: '"', attrQuote: badQuote, emitAttributeOnElement: true))
        {
            directOuterAsync.Read().ShouldBeTrue();
            directOuterAsync.MoveToFirstAttribute().ShouldBeTrue();
            await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentException>(() => directOuterAsync.ReadOuterXmlAsync());
        }
    }
    [TestCase("xml")]
    [TestCase("XML")]
    [TestCase("XmL")]
    [TestCase("xMl")]
    [TestCase("a:b")]
    [TestCase("1bad")]
    [TestCase("a b")]
    [TestCase("")]
    [TestCase("pi?>")]
    public async Task Issue1323_FragmentRenderer_RejectsInvalidOrReservedPiTarget(string badTarget)
    {
        foreach (bool outer in new[] { false, true })
        {
            using var syncReader = new MaliciousFragmentReader(
                childNodeType: CoreXmlNodeType.ProcessingInstruction,
                childName: badTarget,
                childValue: "data");
            syncReader.Read().ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => _=outer ? syncReader.ReadOuterXml() : syncReader.ReadInnerXml());

            using var asyncReader = new MaliciousFragmentReader(
                childNodeType: CoreXmlNodeType.ProcessingInstruction,
                childName: badTarget,
                childValue: "data");
            asyncReader.Read().ShouldBeTrue();
            await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentException>(() => outer ? asyncReader.ReadOuterXmlAsync() : asyncReader.ReadInnerXmlAsync());
        }
    }

    [Test]
    public void Issue1323_FragmentRenderer_RejectsXmlDeclarationPiDataBreakoutAndCommentBreakout()
    {
        // XmlDeclaration node injected inside element
        using (var xmlDeclReader = new MaliciousFragmentReader(
            childNodeType: CoreXmlNodeType.XmlDeclaration,
            childName: "xml",
            childValue: "version=\"1.0\""))
        {
            xmlDeclReader.Read().ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => xmlDeclReader.ReadOuterXml());
        }

        // PI data containing "?>"
        using (var piBreakout = new MaliciousFragmentReader(
            childNodeType: CoreXmlNodeType.ProcessingInstruction,
            childName: "target",
            childValue: "bad?>evil"))
        {
            piBreakout.Read().ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => piBreakout.ReadOuterXml());
        }

        // Comment containing "--"
        using (var commentDoubleDash = new MaliciousFragmentReader(
            childNodeType: CoreXmlNodeType.Comment,
            childName: "",
            childValue: "a--b"))
        {
            commentDoubleDash.Read().ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => commentDoubleDash.ReadOuterXml());
        }

        // Comment ending with "-"
        using (var commentTrailingDash = new MaliciousFragmentReader(
            childNodeType: CoreXmlNodeType.Comment,
            childName: "",
            childValue: "trailing-"))
        {
            commentTrailingDash.Read().ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => commentTrailingDash.ReadOuterXml());
        }

        // Comment TOCTOU: custom reader mutates Value on second read; renderer must read Value only once
        using (var toctouComment = new MaliciousFragmentReader(
            childNodeType: CoreXmlNodeType.Comment,
            childName: "",
            childValue: "safe",
            secondValueRead: "mutated--evil-"))
        {
            toctouComment.Read().ShouldBeTrue();
            string rendered = toctouComment.ReadOuterXml();
            rendered.ShouldBe("<r><!--safe--></r>");
        }

        // CDATA containing "]]>"
        using (var cdataBreakout = new MaliciousFragmentReader(
            childNodeType: CoreXmlNodeType.CDATA,
            childName: "",
            childValue: "x]]>y"))
        {
            cdataBreakout.Read().ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => cdataBreakout.ReadOuterXml());
        }

        // Valid PI target (including "xml-stylesheet") and single-quote QuoteChar succeed
        using (var validReader = new MaliciousFragmentReader(
            elementQuote: '\'',
            attrQuote: '\'',
            emitAttributeOnElement: true,
            childNodeType: CoreXmlNodeType.ProcessingInstruction,
            childName: "xml-stylesheet",
            childValue: "type=\"text/xsl\""))
        {
            validReader.Read().ShouldBeTrue();
            string inner = validReader.ReadInnerXml();
            inner.ShouldBe("<?xml-stylesheet type=\"text/xsl\"?>");
        }
    }

    // =========================================================================
    // Issue #1324: DataContract active-cycle tracking through SerializeAsync
    // =========================================================================

    [Test]
    public async Task Issue1324_DataContractSelfReferentialDictionary_AsyncMatchesSyncAcrossAllModesAndOverloads()
    {
        var selfDict = new Low1SelfDcDict();
        selfDict["loop"] = selfDict;

        // 1. Default DataContract options (PreserveDataContractIsReference, IsReference=false): immediate cycle detection
        XmlSerializerOptions dcDefault = DataContractXmlTypeInfoResolver.CreateOptions();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(selfDict, dcDefault));
        await AssertAllSerializeAsyncRoutesThrowAsync<XmlProcessingException, Low1SelfDcDict>(selfDict, dcDefault);

        // 2. ReferenceHandler = IgnoreCycles: exact byte-for-byte parity with sync (no extra duplicated nesting level!)
        XmlSerializerOptions dcIgnore = DataContractXmlTypeInfoResolver.CreateOptions();
        dcIgnore.ReferenceHandler = XmlReferenceHandler.IgnoreCycles;
        byte[] expectedIgnore = S.SerializeToUtf8Bytes(selfDict, dcIgnore);
        string ignoreXml = Encoding.UTF8.GetString(expectedIgnore);
        // Must contain exactly one <Entry> with <V xsi:nil="true" .../>, never a second expanded <Entry>.
        CountOccurrences(ignoreXml, "<Entry").ShouldBe(1);
        ignoreXml.ShouldContain("xsi:nil=\"true\"",Shouldly.Case.Sensitive);
        await AssertAllSerializeAsyncRoutesEqualSyncAsync(selfDict, dcIgnore, expectedIgnore);

        // 3. ReferenceHandler = PreserveDataContract: z:Id / z:Ref exact byte-for-byte parity + round-trip
        XmlSerializerOptions dcPreserve = DataContractXmlTypeInfoResolver.CreateOptions(new XmlDataContractOptions { PreserveObjectReferences = true });
        byte[] expectedPreserve = S.SerializeToUtf8Bytes(selfDict, dcPreserve);
        string preserveXml = Encoding.UTF8.GetString(expectedPreserve);
        preserveXml.ShouldContain("Id=",Shouldly.Case.Sensitive);
        preserveXml.ShouldContain("Ref=",Shouldly.Case.Sensitive);
        await AssertAllSerializeAsyncRoutesEqualSyncAsync(selfDict, dcPreserve, expectedPreserve);

        Low1SelfDcDict? restored = S.Deserialize<Low1SelfDcDict>(expectedPreserve, dcPreserve);
        restored.ShouldNotBeNull();
        restored!["loop"].ShouldBeSameAs(restored);

        // 4. ReferenceHandler = Preserve: z:id / z:ref exact byte-for-byte parity
        XmlSerializerOptions stxPreserve = DataContractXmlTypeInfoResolver.CreateOptions();
        stxPreserve.ReferenceHandler = XmlReferenceHandler.Preserve;
        byte[] expectedStxPreserve = S.SerializeToUtf8Bytes(selfDict, stxPreserve);
        await AssertAllSerializeAsyncRoutesEqualSyncAsync(selfDict, stxPreserve, expectedStxPreserve);
    }

    [Test]
    public async Task Issue1324_DataContractObjectAndDictCycleAndDag_AsyncMatchesSyncAcrossAllOverloads()
    {
        // A. Object -> DataContractDictionary -> Object back-reference
        var host = new Low1DcDictHost { Name = "root" };
        host.Links = new Dictionary<string, Low1DcDictHost>(StringComparer.Ordinal) { ["self"] = host };

        XmlSerializerOptions dcDefault = DataContractXmlTypeInfoResolver.CreateOptions();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(host, dcDefault));
        await AssertAllSerializeAsyncRoutesThrowAsync<XmlProcessingException, Low1DcDictHost>(host, dcDefault, Low1DcCycleContext.Default);

        XmlSerializerOptions dcIgnore = DataContractXmlTypeInfoResolver.CreateOptions();
        dcIgnore.ReferenceHandler = XmlReferenceHandler.IgnoreCycles;
        byte[] expectedHostIgnore = S.SerializeToUtf8Bytes(host, dcIgnore);
        await AssertAllSerializeAsyncRoutesEqualSyncAsync(host, dcIgnore, expectedHostIgnore);

        XmlSerializerOptions dcPreserve = DataContractXmlTypeInfoResolver.CreateOptions(new XmlDataContractOptions { PreserveObjectReferences = true });
        byte[] expectedHostPreserve = S.SerializeToUtf8Bytes(host, dcPreserve);
        await AssertAllSerializeAsyncRoutesEqualSyncAsync(host, dcPreserve, expectedHostPreserve);

        // B. Direct [DataContract] self-cycle (IsReference = false vs IsReference = true)
        var node = new Low1DcNode { Name = "n1" };
        node.Next = node;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(node, dcDefault));
        await AssertAllSerializeAsyncRoutesThrowAsync<XmlProcessingException, Low1DcNode>(node, dcDefault, Low1DcCycleContext.Default);

        byte[] expectedNodeIgnore = S.SerializeToUtf8Bytes(node, dcIgnore);
        await AssertAllSerializeAsyncRoutesEqualSyncAsync(node, dcIgnore, expectedNodeIgnore);

        var refNode = new Low1DcRefNode { Name = "r1" };
        refNode.Next = refNode;
        byte[] expectedRefNode = S.SerializeToUtf8Bytes(refNode, dcDefault);
        Encoding.UTF8.GetString(expectedRefNode).ShouldContain("Id=",Shouldly.Case.Sensitive);
        Encoding.UTF8.GetString(expectedRefNode).ShouldContain("Ref=",Shouldly.Case.Sensitive);
        await AssertAllSerializeAsyncRoutesEqualSyncAsync(refNode, dcDefault, expectedRefNode, Low1DcCycleContext.Default);

        // C. Non-cyclic shared dictionary DAG must NOT falsely throw cycle error
        var sharedDict = new Dictionary<string, string>(StringComparer.Ordinal) { ["k"] = "v" };
        var dag = new Low1DcDictDagHost { First = sharedDict, Second = sharedDict };
        byte[] expectedDag = S.SerializeToUtf8Bytes(dag, dcDefault);
        await AssertAllSerializeAsyncRoutesEqualSyncAsync(dag, dcDefault, expectedDag, Low1DcCycleContext.Default);

        // D. SerializeAsyncEnumerable also enforces DataContract converter cycle tracking
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
        {
            using var ms = new MemoryStream();
            await S.SerializeAsyncEnumerable(ms, SingleAsync(host), XmlAsyncSequenceMode.WrappedDocument, dcDefault);
        });
    }
    [TestCase("<![CDATA[]]>")]
    [TestCase("<![CDATA[   ]]>")]
    [TestCase("<![CDATA[abc]]>")]
    [TestCase("<!-- comment --><![CDATA[]]>")]
    [TestCase("<Child/>")]
    [TestCase("non-whitespace")]
    [TestCase("&#x41;")]
    public async Task Issue1327_NilElement_RejectsCdataChildElementsAndNonWhitespaceIdenticallyAcrossAllTiers(string interior)
    {
        string xml = $"<Low1NilModel xmlns:xsi=\"{Xsi}\"><Text xsi:nil=\"true\">{interior}</Text><Count>7</Count></Low1NilModel>";
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);

        string dcXml = $"<Low1DcNilModel xmlns=\"urn:low1:dc\" xmlns:xsi=\"{Xsi}\"><Text xsi:nil=\"true\">{interior}</Text><Count>7</Count></Low1DcNilModel>";
        byte[] dcUtf8 = Encoding.UTF8.GetBytes(dcXml);

        var opts = new XmlSerializerOptions();
        var dcOpts = DataContractXmlTypeInfoResolver.CreateOptions();

        // Warm up compiled IL reflection fast path (Call #1 interpreted, Call #2+ compiled IL) with valid inputs
        byte[] validUtf8 = Encoding.UTF8.GetBytes($"<Low1NilModel xmlns:xsi=\"{Xsi}\"><Text xsi:nil=\"true\"/><Count>1</Count></Low1NilModel>");
        for (int warm = 0; warm < 3; warm++)
        {
            Low1NilModel? warmed = S.Deserialize<Low1NilModel>(validUtf8.AsSpan(), opts);
            warmed.ShouldNotBeNull();
            warmed!.Text.ShouldBeNull();
            warmed.Count.ShouldBe(1);
        }

        // 1. Reflection string / span (hits Compiled IL fast path -> declines -> Reflection)
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Low1NilModel>(xml, opts));
        for (int call = 0; call < 3; call++)
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Low1NilModel>(utf8.AsSpan(), opts));
        }

        // 2. Reflection CoreXmlReader (CanReadValueChunk = true) & Fast CoreReader path
        using (var sr = new StringReader(xml))
        using (CoreXmlReader reader = opts.CreateReader(sr))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Low1NilModel>(reader, opts));
        }

        // 3. Reflection CoreXmlReader with CanReadValueChunk = false
        using (var sr = new StringReader(xml))
        using (CoreXmlReader inner = opts.CreateReader(sr))
        using (var noChunk = new NoChunkCoreXmlReader(inner))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Low1NilModel>(noChunk, opts));
        }

        // 4. SourceGeneration (FastRead span + CoreXmlReader path)
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Low1NilModel>(utf8.AsSpan(), Low1NilContext.Default));
        using (var sr = new StringReader(xml))
        using (CoreXmlReader reader = opts.CreateReader(sr))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Low1NilModel>(reader, Low1NilContext.Default));
        }

        // 5. DataContract Reflection & SourceGeneration
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Low1DcNilModel>(dcUtf8.AsSpan(), dcOpts));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Low1DcNilModel>(dcUtf8.AsSpan(), Low1DcNilContext.Default));

        // 6. Async Stream & PipeReader (Object + SourceGen + DataContract)
        using (var ms = new MemoryStream(utf8))
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => S.DeserializeAsync<Low1NilModel>(ms, opts).AsTask());
        using (var ms = new MemoryStream(utf8))
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => S.DeserializeAsync<Low1NilModel>(ms, Low1NilContext.Default).AsTask());
        PipeReader pr = PipeReader.Create(new ReadOnlySequence<byte>(utf8));
        try
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => S.DeserializeAsync<Low1NilModel>(pr, opts).AsTask());
        }
        finally
        {
            await pr.CompleteAsync();
        }
        using (var dcMs = new MemoryStream(dcUtf8))
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => S.DeserializeAsync<Low1DcNilModel>(dcMs, dcOpts).AsTask());

        // 7. Scalar async Stream & AsyncEnumerable (XmlSerializer.AsyncRead + AsyncEnumerable)
        byte[] scalarUtf8 = Encoding.UTF8.GetBytes($"<String xmlns:xsi=\"{Xsi}\" xsi:nil=\"true\">{interior}</String>");
        using (var sms = new MemoryStream(scalarUtf8))
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => S.DeserializeAsync<string>(sms, opts).AsTask());

        byte[] seqUtf8 = Encoding.UTF8.GetBytes($"<List xmlns:xsi=\"{Xsi}\"><Item xsi:nil=\"true\">{interior}</Item></List>");
        using (var lms = new MemoryStream(seqUtf8))
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            {
                await foreach (string? _ in S.DeserializeAsyncEnumerable<string>(lms, opts))
                {
                }
            });
        }
    }
    [TestCase("")]
    [TestCase("   \t\r\n  ")]
    [TestCase("<!-- comment -->")]
    [TestCase("<?pi data?>")]
    [TestCase(" <!-- a --> <?pi?> ")]
    public async Task Issue1327_NilElement_AcceptsEmptyWhitespaceCommentsAndPisIdenticallyAcrossAllTiers(string interior)
    {
        string xml = $"<Low1NilModel xmlns:xsi=\"{Xsi}\"><Text xsi:nil=\"true\">{interior}</Text><Count xsi:nil=\"true\">{interior}</Count><Child xsi:nil=\"true\">{interior}</Child><Items xsi:nil=\"true\">{interior}</Items></Low1NilModel>";
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);

        string dcXml = $"<Low1DcNilModel xmlns=\"urn:low1:dc\" xmlns:xsi=\"{Xsi}\"><Text xsi:nil=\"true\">{interior}</Text><Count xsi:nil=\"true\">{interior}</Count><Child xsi:nil=\"true\">{interior}</Child></Low1DcNilModel>";
        byte[] dcUtf8 = Encoding.UTF8.GetBytes(dcXml);

        var opts = new XmlSerializerOptions();
        var dcOpts = DataContractXmlTypeInfoResolver.CreateOptions();

        // Call #1 (interpreted) + Call #2/#3 (compiled IL) parity
        for (int call = 0; call < 3; call++)
        {
            Low1NilModel? m = S.Deserialize<Low1NilModel>(utf8.AsSpan(), opts);
            m.ShouldNotBeNull();
            m!.Text.ShouldBeNull();
            m.Count.ShouldBeNull();
            m.Child.ShouldBeNull();
            m.Items.ShouldBeNull();
        }

        // SourceGeneration span + CoreXmlReader
        Low1NilModel? sgSpan = S.Deserialize<Low1NilModel>(utf8.AsSpan(), Low1NilContext.Default);
        sgSpan.ShouldNotBeNull();
        sgSpan!.Text.ShouldBeNull();
        sgSpan.Count.ShouldBeNull();
        sgSpan.Child.ShouldBeNull();
        sgSpan.Items.ShouldBeNull();

        using (var sr = new StringReader(xml))
        using (CoreXmlReader reader = opts.CreateReader(sr))
        {
            Low1NilModel? sgReader = S.Deserialize<Low1NilModel>(reader, Low1NilContext.Default);
            sgReader.ShouldNotBeNull();
            sgReader!.Text.ShouldBeNull();
            sgReader.Count.ShouldBeNull();
        }

        // DataContract Reflection + SourceGeneration
        Low1DcNilModel? dcRefl = S.Deserialize<Low1DcNilModel>(dcUtf8.AsSpan(), dcOpts);
        dcRefl.ShouldNotBeNull();
        dcRefl!.Text.ShouldBeNull();
        dcRefl.Count.ShouldBeNull();
        dcRefl.Child.ShouldBeNull();

        Low1DcNilModel? dcSg = S.Deserialize<Low1DcNilModel>(dcUtf8.AsSpan(), Low1DcNilContext.Default);
        dcSg.ShouldNotBeNull();
        dcSg!.Text.ShouldBeNull();
        dcSg.Count.ShouldBeNull();
        dcSg.Child.ShouldBeNull();

        // Async Stream + PipeReader + Scalar
        using (var ms = new MemoryStream(utf8))
        {
            Low1NilModel? asyncObj = await S.DeserializeAsync<Low1NilModel>(ms, opts);
            asyncObj.ShouldNotBeNull();
            asyncObj!.Text.ShouldBeNull();
            asyncObj.Count.ShouldBeNull();
            asyncObj.Child.ShouldBeNull();
            asyncObj.Items.ShouldBeNull();
        }

        byte[] scalarUtf8 = Encoding.UTF8.GetBytes($"<String xmlns:xsi=\"{Xsi}\" xsi:nil=\"true\">{interior}</String>");
        using (var sms = new MemoryStream(scalarUtf8))
        {
            (await S.DeserializeAsync<string>(sms, opts)).ShouldBeNull();
        }
    }

    [Test]
    public void Issue1327_ConsumeNilElement_RejectsEntityReferenceInsideNil()
    {
        using var reader = new MaliciousFragmentReader(
            childNodeType: CoreXmlNodeType.EntityReference,
            childName: "ent",
            childValue: "");
        reader.Read().ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => CoreXmlFastHelper.ConsumeNilElement(reader));
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    private static async Task AssertAllSerializeAsyncRoutesThrowAsync<TException, TValue>(
        TValue value,
        XmlSerializerOptions options,
        XmlSerializerContext? context = null)
        where TException : Exception
    {
        using (var ms = new MemoryStream())
            await ShouldlyTestExtensions.ShouldThrowExactAsync<TException>(() => S.SerializeAsync(ms, value, options));
        using (var ms = new MemoryStream())
            await ShouldlyTestExtensions.ShouldThrowExactAsync<TException>(() => S.SerializeAsync(ms, value, typeof(TValue), options));

        var pipe1 = new Pipe();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<TException>(() => S.SerializeAsync(pipe1.Writer, value, options));
        await pipe1.Writer.CompleteAsync();
        await pipe1.Reader.CompleteAsync();

        var pipe2 = new Pipe();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<TException>(() => S.SerializeAsync(pipe2.Writer, value, typeof(TValue), options));
        await pipe2.Writer.CompleteAsync();
        await pipe2.Reader.CompleteAsync();

        if (context is not null)
        {
            using (var ms = new MemoryStream())
                await ShouldlyTestExtensions.ShouldThrowExactAsync<TException>(() => S.SerializeAsync(ms, value, context));
            using (var ms = new MemoryStream())
                await ShouldlyTestExtensions.ShouldThrowExactAsync<TException>(() => S.SerializeAsync(ms, value, typeof(TValue), context));

            var pipe3 = new Pipe();
            await ShouldlyTestExtensions.ShouldThrowExactAsync<TException>(() => S.SerializeAsync(pipe3.Writer, value, context));
            await pipe3.Writer.CompleteAsync();
            await pipe3.Reader.CompleteAsync();

            var pipe4 = new Pipe();
            await ShouldlyTestExtensions.ShouldThrowExactAsync<TException>(() => S.SerializeAsync(pipe4.Writer, value, typeof(TValue), context));
            await pipe4.Writer.CompleteAsync();
            await pipe4.Reader.CompleteAsync();
        }
    }

    private static async Task AssertAllSerializeAsyncRoutesEqualSyncAsync<TValue>(
        TValue value,
        XmlSerializerOptions options,
        byte[] expected,
        XmlSerializerContext? context = null)
    {
        using (var ms = new MemoryStream())
        {
            await S.SerializeAsync(ms, value, options);
            ms.ToArray().ShouldBe(expected);
        }
        using (var ms = new MemoryStream())
        {
            await S.SerializeAsync(ms, value, typeof(TValue), options);
            ms.ToArray().ShouldBe(expected);
        }
        (await SerializeToPipeAsync(pw => S.SerializeAsync(pw, value, options))).ShouldBe(expected);
        (await SerializeToPipeAsync(pw => S.SerializeAsync(pw, value, typeof(TValue), options))).ShouldBe(expected);

        if (context is not null)
        {
            using (var ms = new MemoryStream())
            {
                await S.SerializeAsync(ms, value, context);
                ms.ToArray().ShouldBe(expected);
            }
            using (var ms = new MemoryStream())
            {
                await S.SerializeAsync(ms, value, typeof(TValue), context);
                ms.ToArray().ShouldBe(expected);
            }
            (await SerializeToPipeAsync(pw => S.SerializeAsync(pw, value, context))).ShouldBe(expected);
            (await SerializeToPipeAsync(pw => S.SerializeAsync(pw, value, typeof(TValue), context))).ShouldBe(expected);
        }
    }

    private static async Task<byte[]> SerializeToPipeAsync(Func<PipeWriter, Task> serialize)
    {
        var pipe = new Pipe();
        Task writeTask = Task.Run(async () =>
        {
            try
            {
                await serialize(pipe.Writer).ConfigureAwait(false);
                await pipe.Writer.CompleteAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await pipe.Writer.CompleteAsync(ex).ConfigureAwait(false);
                throw;
            }
        });
        using var ms = new MemoryStream();
        await pipe.Reader.CopyToAsync(ms);
        await pipe.Reader.CompleteAsync();
        await writeTask;
        return ms.ToArray();
    }

    private static async IAsyncEnumerable<T> SingleAsync<T>(T item)
    {
        await Task.Yield();
        yield return item;
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        int count = 0;
        int idx = 0;
        while ((idx = haystack.IndexOf(needle, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += needle.Length;
        }
        return count;
    }

    private sealed class NoChunkCoreXmlReader(CoreXmlReader inner) : CoreXmlReader
    {
        public override bool CanReadValueChunk => false;
        public override CoreXmlNodeType NodeType => inner.NodeType;
        public override string Name => inner.Name;
        public override string LocalName => inner.LocalName;
        public override string Prefix => inner.Prefix;
        public override string NamespaceURI => inner.NamespaceURI;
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
        public override bool HasValue => inner.HasValue;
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
        public override CoreXmlNameTable NameTable => inner.NameTable;
        public override string? LookupNamespace(string prefix) => inner.LookupNamespace(prefix);
        public override string? LookupPrefix(string namespaceName) => inner.LookupPrefix(namespaceName);
        public override IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) => inner.GetNamespacesInScope(scope);
        public override void ResolveEntity() => inner.ResolveEntity();
        public override void Close() => inner.Close();
    }

    /// <summary>Custom untrusted CoreXmlReader subclass for testing CoreXmlFragmentRenderer and ConsumeNilElement hardening.</summary>
    private sealed class MaliciousFragmentReader(
        char elementQuote = '"',
        char attrQuote = '"',
        bool emitAttributeOnElement = false,
        CoreXmlNodeType? childNodeType = null,
        string childName = "",
        string childValue = "",
        string? secondValueRead = null) : CoreXmlReader
    {
        // States: 0=Initial, 1=Element <r>, 2=Child node, 3=EndElement </r>, 4=EOF
        private int _state;
        private int _attrPos = -1; // -1=element, 0=attr, 1=attr value
        private int _childValueReads;

        public override CoreXmlNodeType NodeType => _attrPos switch
        {
            0 => CoreXmlNodeType.Attribute,
            1 => CoreXmlNodeType.Text,
            _ => _state switch
            {
                1 => CoreXmlNodeType.Element,
                2 => childNodeType!.Value,
                3 => CoreXmlNodeType.EndElement,
                _ => CoreXmlNodeType.None,
            },
        };

        public override string Name => _attrPos == 0 ? "a" : _state switch
        {
            1 or 3 => "r",
            2 => childName,
            _ => string.Empty,
        };

        public override string LocalName => Name;
        public override string Prefix => string.Empty;
        public override string NamespaceURI => string.Empty;

        public override string Value
        {
            get
            {
                if (_attrPos is 0 or 1) return "val";
                if (_state == 2)
                {
                    int reads = ++_childValueReads;
                    return reads > 1 && secondValueRead is not null ? secondValueRead : childValue;
                }
                return string.Empty;
            }
        }

        public override int Depth => _attrPos switch
        {
            0 => 1,
            1 => 2,
            _ => _state == 2 ? 1 : 0,
        };

        public override string BaseURI => string.Empty;
        public override bool IsEmptyElement => _attrPos < 0 && ((_state == 1 && childNodeType is null) || (_state == 2 && childNodeType == CoreXmlNodeType.Element));
        public override bool IsDefault => false;
        public override char QuoteChar => _attrPos >= 0 ? attrQuote : elementQuote;
        public override CoreXmlSpace XmlSpace => CoreXmlSpace.None;
        public override string XmlLang => string.Empty;
        private bool HasElementAttribute => emitAttributeOnElement && (_state == 1 || (_state == 2 && childNodeType == CoreXmlNodeType.Element));
        public override int AttributeCount => HasElementAttribute ? 1 : 0;
        public override bool EOF => _state == 4;
        public override CoreXmlReadState ReadState => _state switch
        {
            0 => CoreXmlReadState.Initial,
            4 => CoreXmlReadState.EndOfFile,
            _ => CoreXmlReadState.Interactive,
        };
        public override bool HasValue => _attrPos is 0 or 1 || (_state == 2 && childNodeType != CoreXmlNodeType.Element);
        public override string? GetAttribute(string name) => HasElementAttribute && string.Equals(name, "a", StringComparison.Ordinal) ? "val" : null;
        public override string? GetAttribute(string name, string? namespaceURI) => string.IsNullOrEmpty(namespaceURI) ? GetAttribute(name) : null;
        public override string GetAttribute(int i) => i == 0 && HasElementAttribute ? "val" : throw new ArgumentOutOfRangeException(nameof(i));
        public override bool MoveToAttribute(string name)
        {
            if (HasElementAttribute && string.Equals(name, "a", StringComparison.Ordinal))
            {
                _attrPos = 0;
                return true;
            }
            return false;
        }
        public override bool MoveToAttribute(string name, string? ns) => string.IsNullOrEmpty(ns) && MoveToAttribute(name);
        public override void MoveToAttribute(int i)
        {
            if (i != 0 || !HasElementAttribute) throw new ArgumentOutOfRangeException(nameof(i));
            _attrPos = 0;
        }
        public override bool MoveToFirstAttribute()
        {
            if (HasElementAttribute)
            {
                _attrPos = 0;
                return true;
            }
            return false;
        }
        public override bool MoveToNextAttribute() => false;
        public override bool MoveToElement()
        {
            if (_attrPos >= 0)
            {
                _attrPos = -1;
                return true;
            }
            return false;
        }
        public override bool ReadAttributeValue()
        {
            if (_attrPos == 0)
            {
                _attrPos = 1;
                return true;
            }
            return false;
        }
        public override bool Read()
        {
            _attrPos = -1;
            if (_state == 0)
            {
                _state = 1;
                return true;
            }
            if (_state == 1)
            {
                if (childNodeType is not null)
                {
                    _state = 2;
                    return true;
                }
                _state = 4;
                return false;
            }
            if (_state == 2)
            {
                _state = 3;
                return true;
            }
            _state = 4;
            return false;
        }
        public override Task<bool> ReadAsync() => Task.FromResult(Read());
        public override CoreXmlNameTable NameTable { get; } = new SimpleNameTable();
        public override string? LookupNamespace(string prefix) => null;
        public override string? LookupPrefix(string namespaceName) => null;
        public override IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) => new Dictionary<string, string>(StringComparer.Ordinal);
        public override void ResolveEntity() => throw new NotSupportedException();
        public override void Close() => _state = 4;
    }

    private sealed class SimpleNameTable : CoreXmlNameTable
    {
        public override string Add(string value) => value;
        public override string Add(char[] array, int offset, int length) => new(array, offset, length);
        public override string? Get(string value) => value;
        public override string? Get(char[] array, int offset, int length) => new(array, offset, length);
    }
}
