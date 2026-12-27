using System.Globalization;
using System.Text;
using CoreXml.Catalogs;
using CoreXml.DtdInfoset;
using CoreXml.Publishing;
using CoreXml.RelaxNg;
using CoreXml.RelaxNg.Nvdl;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Publishing.Tests;

public sealed class PublishingTests
{
    [Test]
    public void OnixFeedReader_StreamsReferenceAndShortTagsWithList196AndSkipsExtensions()
    {
        const string onixXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <ONIXMessage release="3.1" xmlns="http://ns.editeur.org/onix/3.1/reference">
              <Header>
                <Sender><SenderName>Synthetic Press</SenderName></Sender>
                <SentDateTime>20260101T1200Z</SentDateTime>
                <CustomHeaderExt><Nested>ignored</Nested></CustomHeaderExt>
                <DefaultLanguageOfText>eng</DefaultLanguageOfText>
              </Header>
              <Product>
                <RecordReference>REF-1</RecordReference>
                <NotificationType>03</NotificationType>
                <ProductIdentifier><ProductIDType>15</ProductIDType><IDValue>9780000000001</IDValue></ProductIdentifier>
                <UnknownExt><Payload>skip me</Payload></UnknownExt>
                <DescriptiveDetail>
                  <ProductComposition>00</ProductComposition>
                  <ProductForm>EA</ProductForm>
                  <TitleDetail><TitleElement><TitleText>Accessible Book</TitleText></TitleElement></TitleDetail>
                  <ProductFormFeature><ProductFormFeatureType>09</ProductFormFeatureType><ProductFormFeatureValue>00</ProductFormFeatureValue><ProductFormFeatureDescription>Full alt text.</ProductFormFeatureDescription></ProductFormFeature>
                  <ProductFormFeature><ProductFormFeatureType>09</ProductFormFeatureType><ProductFormFeatureValue>03</ProductFormFeatureValue></ProductFormFeature>
                  <ProductFormFeature><ProductFormFeatureType>09</ProductFormFeatureType><ProductFormFeatureValue>94</ProductFormFeatureValue><ProductFormFeatureDescription>Synthetic Certifier</ProductFormFeatureDescription></ProductFormFeature>
                </DescriptiveDetail>
                <PublishingDetail><PublishingStatus>04</PublishingStatus></PublishingDetail>
              </Product>
              <Product>
                <RecordReference>REF-2</RecordReference>
                <DescriptiveDetail>
                  <ProductFormFeature><ProductFormFeatureType>09</ProductFormFeatureType><ProductFormFeatureValue>09</ProductFormFeatureValue></ProductFormFeature>
                </DescriptiveDetail>
              </Product>
              <Product>
                <RecordReference>REF-3</RecordReference>
                <DescriptiveDetail/>
              </Product>
            </ONIXMessage>
            """;

        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(onixXml));
        using var reader = OnixFeedReader.Open(ms, new OnixFeedReaderOptions { BufferSize = 4096 });
        List<OnixProductRecord> products = reader.ReadProducts().ToList();

        reader.Release.ShouldBe("3.1");
        (reader.Header?.SenderName).ShouldBe("Synthetic Press");
        (reader.Header?.DefaultLanguageOfText).ShouldBe("eng");
        products.Count.ShouldBe(3);

        products[0].RecordReference.ShouldBe("REF-1");
        products[0].Title.ShouldBe("Accessible Book");
        products[0].Identifiers[0].IdValue.ShouldBe("9780000000001");
        products[0].Accessibility!.MeetsEaaBaseline.ShouldBeTrue();
        products[0].Accessibility!.HasAccessibilitySummary.ShouldBeTrue();
        products[0].Accessibility!.HasCertificationOrTesting.ShouldBeTrue();

        products[1].Accessibility!.IsMarkedInaccessible.ShouldBeTrue();
        products[1].Accessibility!.MeetsEaaBaseline.ShouldBeFalse();

        products[2].Accessibility!.HasList196Features.ShouldBeFalse();
        products[2].Accessibility!.MeetsEaaBaseline.ShouldBeFalse();
    }

    [Test]
    public void OnixFeedReader_Streams5000Products_RejectsDuplicateHeaderAndDtd()
    {
        var sb = new StringBuilder();
        sb.Append("<ONIXMessage release=\"3.0\"><Header><SentDateTime>20260101</SentDateTime></Header>");
        for (int i = 0; i < 5000; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<Product><RecordReference>R-{i}</RecordReference><DescriptiveDetail><TitleDetail><TitleElement><TitleText>Title {i}</TitleText></TitleElement></TitleDetail><ProductFormFeature><ProductFormFeatureType>09</ProductFormFeatureType><ProductFormFeatureValue>81</ProductFormFeatureValue></ProductFormFeature></DescriptiveDetail></Product>");
        }
        sb.Append("</ONIXMessage>");

        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(sb.ToString())))
        using (var reader = OnixFeedReader.Open(ms, new OnixFeedReaderOptions { BufferSize = 4096 }))
        {
            int count = 0;
            while (reader.TryReadNextProduct(out OnixProductRecord? rec))
            {
                rec.ShouldNotBeNull();
                rec!.Accessibility!.MeetsEaaBaseline.ShouldBeTrue();
                count++;
            }
            count.ShouldBe(5000);
            reader.ProductCount.ShouldBe(5000);
        }

        const string dupHeader = "<ONIXMessage release=\"3.1\"><Header/><Header/></ONIXMessage>";
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(dupHeader)))
        using (var reader = OnixFeedReader.Open(ms))
        {
            PublishingException ex = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() => reader.TryReadNextProduct(out _));
            ex.FailureKind.ShouldBe(PublishingFailureKind.DuplicateDefinition);
        }

        const string dtdOnix = "<!DOCTYPE ONIXMessage [<!ENTITY xxe SYSTEM \"file:///etc/passwd\">]><ONIXMessage release=\"3.1\"/>";
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(dtdOnix)))
        using (var reader = OnixFeedReader.Open(ms))
        {
            PublishingException ex = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() => reader.TryReadNextProduct(out _));
            ex.FailureKind.ShouldBe(PublishingFailureKind.DtdProhibited);
        }
    }

    [Test]
    public void OnixFeedReader_RejectsDuplicateSingletons_EmptyRequiredFields_AndHandlesSplitLargeTokens()
    {
        // Duplicate ProductFormFeatureValue (09 inaccessible -> 03 accessible) must NOT flip MeetsEaaBaseline.
        const string dupFeatureVal = """
            <ONIXMessage release="3.1">
              <Product>
                <RecordReference>R-1</RecordReference>
                <DescriptiveDetail>
                  <ProductFormFeature>
                    <ProductFormFeatureType>09</ProductFormFeatureType>
                    <ProductFormFeatureValue>09</ProductFormFeatureValue>
                    <ProductFormFeatureValue>03</ProductFormFeatureValue>
                  </ProductFormFeature>
                </DescriptiveDetail>
              </Product>
            </ONIXMessage>
            """;
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(dupFeatureVal)))
        using (var reader = OnixFeedReader.Open(ms))
        {
            PublishingException ex = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() => reader.TryReadNextProduct(out _));
            ex.FailureKind.ShouldBe(PublishingFailureKind.DuplicateDefinition);
        }

        // Duplicate RecordReference, NotificationType, ProductForm, PublishingStatus, SenderName.
        string[] dupCases =
        [
            "<ONIXMessage release=\"3.1\"><Product><RecordReference>A</RecordReference><RecordReference>B</RecordReference></Product></ONIXMessage>",
            "<ONIXMessage release=\"3.1\"><Product><RecordReference>A</RecordReference><NotificationType>03</NotificationType><NotificationType>05</NotificationType></Product></ONIXMessage>",
            "<ONIXMessage release=\"3.1\"><Product><RecordReference>A</RecordReference><DescriptiveDetail><ProductForm>EA</ProductForm><ProductForm>BB</ProductForm></DescriptiveDetail></Product></ONIXMessage>",
            "<ONIXMessage release=\"3.1\"><Product><RecordReference>A</RecordReference><PublishingDetail><PublishingStatus>04</PublishingStatus><PublishingStatus>07</PublishingStatus></PublishingDetail></Product></ONIXMessage>",
            "<ONIXMessage release=\"3.1\"><Header><Sender><SenderName>One</SenderName><SenderName>Two</SenderName></Sender></Header></ONIXMessage>",
        ];
        foreach (string xml in dupCases)
        {
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using var reader = OnixFeedReader.Open(ms);
            PublishingException ex = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() => reader.TryReadNextProduct(out _));
            ex.FailureKind.ShouldBe(PublishingFailureKind.DuplicateDefinition);
        }

        // Empty / self-closing / whitespace-only required elements rejected on EndElement.
        string[] emptyCases =
        [
            "<ONIXMessage release=\"3.1\"><Product><RecordReference/></Product></ONIXMessage>",
            "<ONIXMessage release=\"3.1\"><Product><RecordReference>   </RecordReference></Product></ONIXMessage>",
            "<ONIXMessage release=\"3.1\"><Product/></ONIXMessage>",
            "<ONIXMessage release=\"3.1\"><Product><RecordReference>A</RecordReference><ProductIdentifier><ProductIDType>15</ProductIDType><IDValue/></ProductIdentifier></Product></ONIXMessage>",
            "<ONIXMessage release=\"3.1\"><Product><RecordReference>A</RecordReference><DescriptiveDetail><ProductFormFeature><ProductFormFeatureType/></ProductFormFeature></DescriptiveDetail></Product></ONIXMessage>",
        ];
        foreach (string xml in emptyCases)
        {
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            using var reader = OnixFeedReader.Open(ms);
            PublishingException ex = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() => reader.TryReadNextProduct(out _));
            ex.FailureKind.ShouldBe(PublishingFailureKind.InvalidProfile);
        }

        // Split-token partial-read stream: BufferSize=4096, max chunk=173 bytes, >3200-byte token.
        string longTitle = new('T', 3600);
        string longDesc = new('D', 3400);
        string splitXml =
            $"<ONIXMessage release=\"3.1\"><Product><RecordReference>SPLIT-1</RecordReference>"
            + $"<DescriptiveDetail><TitleDetail><TitleElement><TitleText>{longTitle}</TitleText></TitleElement></TitleDetail>"
            + $"<ProductFormFeature><ProductFormFeatureType>09</ProductFormFeatureType><ProductFormFeatureValue>00</ProductFormFeatureValue>"
            + $"<ProductFormFeatureDescription>{longDesc}</ProductFormFeatureDescription></ProductFormFeature>"
            + "</DescriptiveDetail></Product></ONIXMessage>";
        using (var chunked = new ChunkedReadStream(Encoding.UTF8.GetBytes(splitXml), maxChunkBytes: 173))
        using (var reader = OnixFeedReader.Open(chunked, new OnixFeedReaderOptions { BufferSize = 4096 }))
        {
            reader.TryReadNextProduct(out OnixProductRecord? rec).ShouldBeTrue();
            rec.ShouldNotBeNull();
            rec!.RecordReference.ShouldBe("SPLIT-1");
            rec.Title.ShouldBe(longTitle);
            rec.FormFeatures[0].FeatureDescription.ShouldBe(longDesc);
            reader.TryReadNextProduct(out _).ShouldBeFalse();
        }
    }

    [Test]
    public void DitaElementClassifier_MatchesExactTokensOnly()
    {
        DitaElementClassifier.HasClass("- topic/p ", "topic/p").ShouldBeTrue();
        DitaElementClassifier.HasClass("+ topic/p hi-d/b ", "hi-d/b").ShouldBeTrue();
        DitaElementClassifier.HasClass("- topic/pre ", "topic/p").ShouldBeFalse();
        DitaElementClassifier.GetClassTokens("+ topic/p hi-d/b ").ShouldBe(["topic/p", "hi-d/b"]);
    }

    [Test]
    public void DitaMapResolver_ResolvesDtdClassDefaults_Keyscopes_Conref_Conkeyref_AndDitaval()
    {
        byte[] catalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public">
              <public publicId="-//STX//DTD DITA Map//EN" uri="dtd/map.dtd"/>
              <public publicId="-//STX//DTD DITA Topic//EN" uri="dtd/topic.dtd"/>
            </catalog>
            """u8.ToArray();

        byte[] mapDtd = """
            <!ATTLIST map class CDATA "- map/map ">
            <!ATTLIST topicref class CDATA "- map/topicref ">
            <!ATTLIST topicgroup class CDATA "+ map/topicref mapgroup-d/topicgroup ">
            <!ATTLIST keydef class CDATA "+ map/topicref mapgroup-d/keydef ">
            <!ATTLIST keyword class CDATA "- topic/keyword ">
            """u8.ToArray();

        byte[] topicDtd = """
            <!ATTLIST topic class CDATA "- topic/topic ">
            <!ATTLIST title class CDATA "- topic/title ">
            <!ATTLIST p class CDATA "- topic/p ">
            <!ATTLIST ph class CDATA "- topic/ph ">
            <!ATTLIST keyword class CDATA "- topic/keyword ">
            """u8.ToArray();

        var dtdFiles = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["dtd/map.dtd"] = mapDtd,
            ["dtd/topic.dtd"] = topicDtd,
        };
        CatalogJailedDtdResolver dtdResolver = CatalogJailedDtdResolver.FromInMemoryCatalog(catalogXml, dtdFiles);

        var content = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["main.ditamap"] = Encoding.UTF8.GetBytes("""
                <!DOCTYPE map PUBLIC "-//STX//DTD DITA Map//EN" "http://example.invalid/map.dtd">
                <map title="Sample Guide">
                  <keydef keys="prod"><topicmeta><keywords><keyword>RootProduct</keyword></keywords></topicmeta></keydef>
                  <keydef keys="reuse" href="shared.dita#shared"/>
                  <topicgroup keyscope="sub">
                    <keydef keys="prod"><topicmeta><keywords><keyword>SubProduct</keyword></keywords></topicmeta></keydef>
                    <keydef keys="localReuse" href="shared.dita#shared"/>
                    <topicref href="t1.dita" audience="admin"/>
                    <topicref href="secret.dita" audience="internal"/>
                  </topicgroup>
                </map>
                """),
            ["shared.dita"] = Encoding.UTF8.GetBytes("""
                <!DOCTYPE topic PUBLIC "-//STX//DTD DITA Topic//EN" "http://example.invalid/topic.dtd">
                <topic id="shared"><title>Shared</title><body><p id="note">&alpha; reusable snippet</p></body></topic>
                """),
            ["t1.dita"] = Encoding.UTF8.GetBytes("""
                <!DOCTYPE topic PUBLIC "-//STX//DTD DITA Topic//EN" "http://example.invalid/topic.dtd">
                <topic id="t1">
                  <title>Topic 1</title>
                  <body>
                    <p><keyword keyref="prod"/></p>
                    <p conref="shared.dita#shared/note"/>
                    <p conkeyref="reuse/note"/>
                    <p conkeyref="sub.localReuse/note"/>
                  </body>
                </topic>
                """),
            ["secret.dita"] = Encoding.UTF8.GetBytes("<topic id=\"s\"><title>Hidden</title></topic>"),
        };

        DitavalFilter filter = DitavalFilter.Parse("""
            <val>
              <prop att="audience" val="internal" action="exclude"/>
              <prop att="audience" val="admin" action="include"/>
            </val>
            """);

        var resolver = new DitaMapResolver(
            uri => content.TryGetValue(uri, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null,
            new DitaMapOptions
            {
                DtdResolver = dtdResolver,
                NamedEntityTable = DtdNamedEntityTable.MathMlAndJats,
                DitavalFilter = filter,
                IsPreReleaseDita20 = true,
            });

        DitaResolvedMap map = resolver.Resolve("main.ditamap");
        map.RootClass.ShouldBe("- map/map ");
        map.IsDita20PreRelease.ShouldBeTrue();
        map.Topics.Count.ShouldBe(2);
        map.Keys.ContainsKey("sub.prod").ShouldBeTrue();
        map.Keys["sub.prod"].KeywordText.ShouldBe("SubProduct");
        // Parent scope key wins inside child scope!
        map.Topics[0].ResolvedText.ShouldContain("RootProduct",Shouldly.Case.Sensitive);
        map.Topics[0].ResolvedText.ShouldContain("\u03B1 reusable snippet",Shouldly.Case.Sensitive);
        map.TotalConrefExpansions.ShouldBe(3);
        map.Topics[1].ExcludedByDitaval.ShouldBeTrue();

        // Multi-whitespace DITAVAL tokens (tabs, CR/LF, spaces) evaluate identically to String.Split(null).
        using CoreXml.Dom.XmlDocument multiWsDoc = CoreXml.Dom.XmlDocument.Parse("<topic id=\"mw\" audience=\" \tinternal\r\n  admin \"/>");
        filter.ShouldInclude(multiWsDoc.RootElement).ShouldBeTrue();
        using CoreXml.Dom.XmlDocument excludedDoc = CoreXml.Dom.XmlDocument.Parse("<topic id=\"ex\" audience=\"\tinternal\ninternal\"/>");
        filter.ShouldInclude(excludedDoc.RootElement).ShouldBeFalse();
    }

    [Test]
    public void DitaMapResolver_EnforcesCycles_Caps_OfflineSecurity_AndDtdRefusal()
    {
        // 1. Conref cycle.
        var cyclic = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["m.ditamap"] = "<map><topicref href=\"a.dita\"/></map>"u8.ToArray(),
            ["a.dita"] = "<topic id=\"a\"><p id=\"p1\" conref=\"b.dita#b/p2\"/></topic>"u8.ToArray(),
            ["b.dita"] = "<topic id=\"b\"><p id=\"p2\" conref=\"a.dita#a/p1\"/></topic>"u8.ToArray(),
        };
        var cyclicResolver = new DitaMapResolver(u => cyclic.TryGetValue(u, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null);
        PublishingException exCycle = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() => cyclicResolver.Resolve("m.ditamap"));
        exCycle.FailureKind.ShouldBe(PublishingFailureKind.CycleDetected);

        // 2. Network fetch refused.
        var netMap = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["m.ditamap"] = "<map><topicref href=\"https://evil.example/remote.dita\"/></map>"u8.ToArray(),
        };
        var netResolver = new DitaMapResolver(u => netMap.TryGetValue(u, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null);
        PublishingException exNet = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() => netResolver.Resolve("m.ditamap"));
        exNet.FailureKind.ShouldBe(PublishingFailureKind.NetworkSchemeProhibited);

        // 3. Path traversal refused.
        var travMap = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["m.ditamap"] = "<map><topicref href=\"../outside.dita\"/></map>"u8.ToArray(),
        };
        var travResolver = new DitaMapResolver(u => travMap.TryGetValue(u, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null);
        PublishingException exTrav = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() => travResolver.Resolve("m.ditamap"));
        exTrav.FailureKind.ShouldBe(PublishingFailureKind.PathTraversal);

        // 4. DTD prohibited when DtdResolver is null.
        var dtdMap = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["m.ditamap"] = "<!DOCTYPE map [<!ENTITY x \"boom\">]><map/>"u8.ToArray(),
        };
        var dtdRefuseResolver = new DitaMapResolver(u => dtdMap.TryGetValue(u, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null);
        PublishingException exDtd = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() => dtdRefuseResolver.Resolve("m.ditamap"));
        exDtd.FailureKind.ShouldBe(PublishingFailureKind.DtdProhibited);

        // 5. Duplicate DITAVAL rule refused.
        PublishingException exDup = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() =>
            DitavalFilter.Parse("<val><prop att=\"a\" val=\"1\" action=\"include\"/><prop att=\"a\" val=\"1\" action=\"exclude\"/></val>"));
        exDup.FailureKind.ShouldBe(PublishingFailureKind.DuplicateDefinition);

        // 6. Conref expansion cap enforced.
        var fanout = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["m.ditamap"] = "<map><topicref href=\"a.dita\"/></map>"u8.ToArray(),
            ["a.dita"] = "<topic id=\"a\"><p conref=\"s.dita#s/x\"/><p conref=\"s.dita#s/x\"/><p conref=\"s.dita#s/x\"/></topic>"u8.ToArray(),
            ["s.dita"] = "<topic id=\"s\"><p id=\"x\">ok</p></topic>"u8.ToArray(),
        };
        var cappedResolver = new DitaMapResolver(u => fanout.TryGetValue(u, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null, new DitaMapOptions { MaxConrefExpansions = 2 });
        PublishingException exCap = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() => cappedResolver.Resolve("m.ditamap"));
        exCap.FailureKind.ShouldBe(PublishingFailureKind.LimitExceeded);
    }

    [Test]
    public void DitaMapResolver_CrossDirectoryKeydefSubmapAndConkeyref_DoNotDoublePrependDirectory()
    {
        var content = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["main.ditamap"] = """
                <map title="Root">
                  <keydef keys="commonTopic" href="shared/common.dita#common"/>
                  <keydef keys="subTopic" href="topics/ch1/t1.dita"/>
                  <keydef keys="ext" href="https://evil.example/ext.dita" scope="external"/>
                  <topicref href="sub/sub.ditamap" format="ditamap"/>
                </map>
                """u8.ToArray(),
            ["sub/sub.ditamap"] = """
                <map title="Sub">
                  <topicref keyref="subTopic"/>
                </map>
                """u8.ToArray(),
            ["shared/common.dita"] = """
                <topic id="common"><title>Common</title><body><p id="note">Shared cross-dir text</p></body></topic>
                """u8.ToArray(),
            ["topics/ch1/t1.dita"] = """
                <topic id="t1"><title>Chapter 1</title><body><p conkeyref="commonTopic/note"/></body></topic>
                """u8.ToArray(),
        };

        var resolver = new DitaMapResolver(uri => content.TryGetValue(uri, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null);
        DitaResolvedMap map = resolver.Resolve("main.ditamap");
        map.Topics.ShouldHaveSingleItem();
        map.Topics[0].ResolvedUri.ShouldBe("topics/ch1/t1.dita");
        map.Topics[0].ResolvedText.ShouldContain("Shared cross-dir text",Shouldly.Case.Sensitive);

        // External keydef referenced as topicref must still fail with NetworkSchemeProhibited.
        var extContent = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["main.ditamap"] = """
                <map>
                  <keydef keys="ext" href="https://evil.example/ext.dita" scope="external"/>
                  <topicref keyref="ext"/>
                </map>
                """u8.ToArray(),
        };
        var extResolver = new DitaMapResolver(uri => extContent.TryGetValue(uri, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null);
        PublishingException exNet = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() => extResolver.Resolve("main.ditamap"));
        exNet.FailureKind.ShouldBe(PublishingFailureKind.NetworkSchemeProhibited);
    }
    [TestCase(0)]
    [TestCase(-1)]
    [TestCase(int.MinValue)]
    public void DitaMapOptions_RejectsNonPositiveMaxXmlDepth(int invalidDepth)
    {
        var content = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["m.ditamap"] = "<map/>"u8.ToArray(),
        };

        InvalidOperationException ex = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            new DitaMapResolver(u => content.TryGetValue(u, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null, new DitaMapOptions { MaxXmlDepth = invalidDepth }));
        ex.Message.ShouldContain("MaxXmlDepth",Shouldly.Case.Sensitive);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void DitaMapResolver_MaxDepthUpperBound_Accepts1024AndRejectsAbove1024(bool useDtdResolver)
    {
        new DitaMapOptions().MaxXmlDepth.ShouldBe(64);

        CatalogJailedDtdResolver? dtdResolver = useDtdResolver ? CreateSimpleDitaDtdResolver() : null;
        string doctype = useDtdResolver
            ? "<!DOCTYPE map PUBLIC \"-//STX//DTD DITA Map//EN\" \"http://example.invalid/map.dtd\">\n"
            : string.Empty;
        string topicDoctype = useDtdResolver
            ? "<!DOCTYPE topic PUBLIC \"-//STX//DTD DITA Topic//EN\" \"http://example.invalid/topic.dtd\">\n"
            : string.Empty;

        var content = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["m.ditamap"] = Encoding.UTF8.GetBytes($$"""
                {{doctype}}<map title="MaxDepth">
                  <topicref href="t.dita"/>
                </map>
                """),
            ["t.dita"] = Encoding.UTF8.GetBytes($$"""
                {{topicDoctype}}<topic id="t"><title>Topic</title><body><p>OK</p></body></topic>
                """),
        };

        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => new DitaMapResolver(
            u => content.TryGetValue(u, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null,
            new DitaMapOptions { MaxDepth = int.MaxValue, DtdResolver = dtdResolver }));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => new DitaMapResolver(
            u => content.TryGetValue(u, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null,
            new DitaMapOptions { MaxDepth = 1025, DtdResolver = dtdResolver }));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => new DitaMapResolver(
            u => content.TryGetValue(u, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null,
            new DitaMapOptions { MaxXmlDepth = 1025, DtdResolver = dtdResolver }));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => new DitaMapResolver(
            u => content.TryGetValue(u, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null,
            new DitaMapOptions { MaxKeyscopeDepth = 1025, DtdResolver = dtdResolver }));

        var resolver = new DitaMapResolver(
            u => content.TryGetValue(u, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null,
            new DitaMapOptions { MaxDepth = 1024, DtdResolver = dtdResolver });

        DitaResolvedMap resolved = resolver.Resolve("m.ditamap");
        resolved.Title.ShouldBe("MaxDepth");
        resolved.Topics.ShouldHaveSingleItem();
        resolved.Topics[0].Title.ShouldBe("Topic");
        resolved.Topics[0].ResolvedText.ShouldBe("Topic OK");
    }
    [TestCase(false)]
    [TestCase(true)]
    public void DitaMapResolver_EnforcesMaxXmlDepthIndependentlyOfMaxDepth(bool useDtdResolver)
    {
        CatalogJailedDtdResolver? dtdResolver = useDtdResolver ? CreateSimpleDitaDtdResolver() : null;
        string doctype = useDtdResolver
            ? "<!DOCTYPE map PUBLIC \"-//STX//DTD DITA Map//EN\" \"http://example.invalid/map.dtd\">\n"
            : string.Empty;
        string topicDoctype = useDtdResolver
            ? "<!DOCTYPE topic PUBLIC \"-//STX//DTD DITA Topic//EN\" \"http://example.invalid/topic.dtd\">\n"
            : string.Empty;

        // 7 levels of nested elements exceeds MaxXmlDepth=4 while staying far below MaxDepth=100.
        var nestedMap = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["m.ditamap"] = Encoding.UTF8.GetBytes($$"""
                {{doctype}}<map><topicgroup><topicgroup><topicgroup><topicgroup><topicgroup><topicgroup/></topicgroup></topicgroup></topicgroup></topicgroup></topicgroup></map>
                """),
        };

        var mapResolver = new DitaMapResolver(
            u => nestedMap.TryGetValue(u, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null,
            new DitaMapOptions { MaxDepth = 100, MaxXmlDepth = 4, DtdResolver = dtdResolver });
        PublishingException mapEx = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() => mapResolver.Resolve("m.ditamap"));
        mapEx.FailureKind.ShouldBe(PublishingFailureKind.InvalidXml);

        // Shallow map referencing a deeply nested topic must also enforce MaxXmlDepth.
        var nestedTopic = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["m.ditamap"] = Encoding.UTF8.GetBytes($$"""
                {{doctype}}<map><topicref href="deep.dita"/></map>
                """),
            ["deep.dita"] = Encoding.UTF8.GetBytes($$"""
                {{topicDoctype}}<topic id="d"><title>Deep</title><body><section><p><ph><ph><ph>x</ph></ph></ph></p></section></body></topic>
                """),
        };

        var topicResolver = new DitaMapResolver(
            u => nestedTopic.TryGetValue(u, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null,
            new DitaMapOptions { MaxDepth = 100, MaxXmlDepth = 4, DtdResolver = dtdResolver });
        PublishingException topicEx = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() => topicResolver.Resolve("m.ditamap"));
        topicEx.FailureKind.ShouldBe(PublishingFailureKind.InvalidXml);

        // Same shallow map + nested topic succeeds when MaxXmlDepth is high enough.
        var allowedResolver = new DitaMapResolver(
            u => nestedTopic.TryGetValue(u, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null,
            new DitaMapOptions { MaxDepth = 100, MaxXmlDepth = 16, DtdResolver = dtdResolver });
        DitaResolvedMap ok = allowedResolver.Resolve("m.ditamap");
        ok.Topics.ShouldHaveSingleItem();
        ok.Topics[0].Title.ShouldBe("Deep");
        ok.Topics[0].ResolvedText.ShouldBe("Deep x");
    }

    [Test]
    public void DitaMapResolver_EnforcesMaxDepthIndependentlyOfMaxXmlDepth()
    {
        // Map recursion depth reaches 3 (m0 -> m1 -> m2 -> m3) while each XML file is only depth 2.
        var content = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["m0.ditamap"] = "<map><topicref href=\"m1.ditamap\" format=\"ditamap\"/></map>"u8.ToArray(),
            ["m1.ditamap"] = "<map><topicref href=\"m2.ditamap\" format=\"ditamap\"/></map>"u8.ToArray(),
            ["m2.ditamap"] = "<map><topicref href=\"m3.ditamap\" format=\"ditamap\"/></map>"u8.ToArray(),
            ["m3.ditamap"] = "<map><topicref href=\"t.dita\"/></map>"u8.ToArray(),
            ["t.dita"] = "<topic id=\"t\"><title>Leaf</title><body><p>Done</p></body></topic>"u8.ToArray(),
        };

        var capped = new DitaMapResolver(
            u => content.TryGetValue(u, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null,
            new DitaMapOptions { MaxDepth = 2, MaxXmlDepth = 64 });
        PublishingException ex = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() => capped.Resolve("m0.ditamap"));
        ex.FailureKind.ShouldBe(PublishingFailureKind.LimitExceeded);

        var allowed = new DitaMapResolver(
            u => content.TryGetValue(u, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null,
            new DitaMapOptions { MaxDepth = 4, MaxXmlDepth = 64 });
        DitaResolvedMap ok = allowed.Resolve("m0.ditamap");
        ok.Topics.ShouldHaveSingleItem();
        ok.Topics[0].Title.ShouldBe("Leaf");
        ok.Topics[0].ResolvedText.ShouldBe("Leaf Done");
    }

    private static CatalogJailedDtdResolver CreateSimpleDitaDtdResolver()
    {
        byte[] catalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public">
              <public publicId="-//STX//DTD DITA Map//EN" uri="dtd/map.dtd"/>
              <public publicId="-//STX//DTD DITA Topic//EN" uri="dtd/topic.dtd"/>
            </catalog>
            """u8.ToArray();

        var dtdFiles = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["dtd/map.dtd"] = "<!ATTLIST map class CDATA \"- map/map \">\n<!ATTLIST topicref class CDATA \"- map/topicref \">\n<!ATTLIST topicgroup class CDATA \"+ map/topicref mapgroup-d/topicgroup \">"u8.ToArray(),
            ["dtd/topic.dtd"] = "<!ATTLIST topic class CDATA \"- topic/topic \">\n<!ATTLIST title class CDATA \"- topic/title \">\n<!ATTLIST p class CDATA \"- topic/p \">"u8.ToArray(),
        };

        return CatalogJailedDtdResolver.FromInMemoryCatalog(catalogXml, dtdFiles);
    }

    [Test]
    public void DocBookAssemblyProcessor_OfflineXInclude_RelaxNg_Nvdl_AndAssemblyChecks()
    {
        const string catalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="chapters/ch1.xml" uri="chapters/ch1.xml"/>
              <uri name="chapters/ch2.xml" uri="chapters/ch2.xml"/>
            </catalog>
            """;

        var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["chapters/ch1.xml"] = "<chapter xmlns=\"http://docbook.org/ns/docbook\"><title>Intro</title><para>Hello DocBook 5.2.</para></chapter>"u8.ToArray(),
            ["chapters/ch2.xml"] = "<chapter xmlns=\"http://docbook.org/ns/docbook\"><title>Ch2</title><para>Included.</para></chapter>"u8.ToArray(),
        };

        var resolver = new CatalogIncludeResolver(XmlCatalog.Parse(catalogXml), k => files.TryGetValue(k, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null);

        byte[] bookXml = """
            <book xmlns="http://docbook.org/ns/docbook" xmlns:xi="http://www.w3.org/2001/XInclude" version="5.2">
              <title>Sample Book</title>
              <xi:include href="chapters/ch1.xml"/>
            </book>
            """u8.ToArray();

        NvdlSchema nvdl = NvdlSchema.Compile(
            """
            <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0">
              <namespace ns="http://docbook.org/ns/docbook">
                <validate schema="db.rnc" schemaType="application/relax-ng-compact-syntax"/>
              </namespace>
            </rules>
            """,
            new NvdlCompilationOptions
            {
                ResourceResolver = new DictionaryRelaxNgResourceResolver()
                    .Add("db.rnc", DocBookAssemblyProcessor.MinimalDocBookCompactSchema),
            });

        DocBookProcessResult ok = DocBookAssemblyProcessor.Process(bookXml, resolver, new DocBookProcessOptions { NvdlSchema = nvdl });
        ok.IsValid.ShouldBeTrue(string.Join("; ", ok.Diagnostics));
        ok.RelaxNgResult.ShouldBeNull();
        ok.NvdlResult.ShouldNotBeNull();
        Encoding.UTF8.GetString(ok.ExpandedUtf8Bytes).ShouldContain("Hello DocBook 5.2.",Shouldly.Case.Sensitive);

        // Valid assembly with resource/@fileref resolved relative to opts.BaseUri directory.
        byte[] relAssemblyXml = """
            <assembly xmlns="http://docbook.org/ns/docbook" version="5.2">
              <resources>
                <resource xml:id="r1" fileref="ch1.xml"/>
              </resources>
              <structure>
                <module resourceref="r1"/>
              </structure>
            </assembly>
            """u8.ToArray();
        DocBookAssemblyProcessor.Process(relAssemblyXml, resolver, new DocBookProcessOptions { BaseUri = "chapters/assembly.xml" }).IsValid.ShouldBeTrue();

        // Valid assembly.
        byte[] assemblyXml = """
            <assembly xmlns="http://docbook.org/ns/docbook" version="5.2">
              <resources>
                <resource xml:id="r1" fileref="chapters/ch1.xml"/>
              </resources>
              <structure>
                <module resourceref="r1"/>
              </structure>
            </assembly>
            """u8.ToArray();
        DocBookAssemblyProcessor.Process(assemblyXml, resolver).IsValid.ShouldBeTrue();

        // Duplicate resource ID rejected.
        byte[] dupAssembly = """
            <assembly xmlns="http://docbook.org/ns/docbook" version="5.2">
              <resources>
                <resource xml:id="r1" fileref="chapters/ch1.xml"/>
                <resource xml:id="r1" fileref="chapters/ch2.xml"/>
              </resources>
              <structure><module resourceref="r1"/></structure>
            </assembly>
            """u8.ToArray();
        DocBookProcessResult dupRes = DocBookAssemblyProcessor.Process(dupAssembly, resolver);
        dupRes.IsValid.ShouldBeFalse();
        dupRes.Diagnostics.Any(d => string.Equals(d.Code, "DOCBOOK_ASSEMBLY_DUPLICATE_ID", StringComparison.Ordinal)).ShouldBeTrue();

        // DTD refused.
        byte[] dtdBook = "<!DOCTYPE book [<!ENTITY x \"bad\">]><book xmlns=\"http://docbook.org/ns/docbook\"><title>&x;</title></book>"u8.ToArray();
        PublishingException docBookDtdEx = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() => DocBookAssemblyProcessor.Process(dtdBook, resolver));
        docBookDtdEx.FailureKind.ShouldBe(PublishingFailureKind.DtdProhibited);

        // MappedNotFound fails closed without falling through to <system>; NotMapped falls through to <system>.
        const string fbCatalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <system systemId="chapters/sys-ch1.xml" uri="chapters/ch1.xml"/>
              <uri name="chapters/broken.xml" uri="chapters/missing.xml"/>
              <system systemId="chapters/broken.xml" uri="chapters/ch1.xml"/>
              <system systemId="sys-map.ditamap" uri="maps/ok.ditamap"/>
              <uri name="broken-map.ditamap" uri="maps/missing.ditamap"/>
              <system systemId="broken-map.ditamap" uri="maps/ok.ditamap"/>
            </catalog>
            """;
        var fbFiles = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["chapters/ch1.xml"] = "<chapter xmlns=\"http://docbook.org/ns/docbook\"><title>Intro</title><para>Hello.</para></chapter>"u8.ToArray(),
            ["maps/ok.ditamap"] = "<map title=\"OK\"/>"u8.ToArray(),
        };
        var fbRequested = new List<string>();
        var fbRestricted = new CatalogRestrictedResolver(
            XmlCatalog.Parse(fbCatalogXml),
            k =>
            {
                fbRequested.Add(k);
                return fbFiles.TryGetValue(k, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null;
            });
        var fbInclude = new CatalogIncludeResolver(fbRestricted);

        byte[] sysAssembly = """
            <assembly xmlns="http://docbook.org/ns/docbook" version="5.2">
              <resources><resource xml:id="r1" fileref="chapters/sys-ch1.xml"/></resources>
              <structure><module resourceref="r1"/></structure>
            </assembly>
            """u8.ToArray();
        DocBookAssemblyProcessor.Process(sysAssembly, fbInclude).IsValid.ShouldBeTrue();

        fbRequested.Clear();
        byte[] brokenAssembly = """
            <assembly xmlns="http://docbook.org/ns/docbook" version="5.2">
              <resources><resource xml:id="r1" fileref="chapters/broken.xml"/></resources>
              <structure><module resourceref="r1"/></structure>
            </assembly>
            """u8.ToArray();
        DocBookProcessResult brokenRes = DocBookAssemblyProcessor.Process(brokenAssembly, fbInclude);
        brokenRes.IsValid.ShouldBeFalse();
        brokenRes.Diagnostics.Any(d => string.Equals(d.Code, "DOCBOOK_ASSEMBLY_MISSING_RESOURCE", StringComparison.Ordinal)).ShouldBeTrue();
        fbRequested.ShouldBe(["chapters/missing.xml"]);

        var dita = new DitaMapResolver(fbRestricted);
        DitaResolvedMap sysMap = dita.Resolve("sys-map.ditamap");
        sysMap.Title.ShouldBe("OK");

        fbRequested.Clear();
        PublishingException ditaEx = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() => dita.Resolve("broken-map.ditamap"));
        ditaEx.FailureKind.ShouldBe(PublishingFailureKind.UnresolvedReference);
        fbRequested.ShouldBe(["maps/missing.ditamap"]);
    }

    [Test]
    public void PublishingProfileValidator_JatsBitsCrossrefDataCite_AndDtdRefusal()
    {
        // JATS 1.4 valid & catalog-jailed DTD entities.
        byte[] jatsValid = """
            <article dtd-version="1.4">
              <front><article-meta><article-id pub-id-type="doi">10.1234/jats-001</article-id><title-group><article-title>Sample JATS</article-title></title-group></article-meta></front>
              <body><p id="p1">Content</p></body>
            </article>
            """u8.ToArray();
        PublishingProfileValidator.Validate(jatsValid, PublishingProfileKind.Jats14).IsValid.ShouldBeTrue();

        byte[] jatsDtdCatalog = """<catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public"><public publicId="-//STX//DTD JATS//EN" uri="jats.dtd"/></catalog>"""u8.ToArray();
        var jatsDtdRes = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { ["jats.dtd"] = "<!ATTLIST article dtd-version CDATA \"1.4\">"u8.ToArray() };
        byte[] jatsWithEnt = """
            <!DOCTYPE article PUBLIC "-//STX//DTD JATS//EN" "http://example.invalid/jats.dtd">
            <article><front><article-meta><title-group><article-title>&alpha; &le; &beta;</article-title></title-group></article-meta></front><body><p>ok</p></body></article>
            """u8.ToArray();
        PublishingProfileValidator.ValidateJatsWithCatalogDtd(jatsWithEnt, CatalogJailedDtdResolver.FromInMemoryCatalog(jatsDtdCatalog, jatsDtdRes)).IsValid.ShouldBeTrue();

        // BITS 2.2 valid.
        byte[] bitsValid = """<book dtd-version="2.2"><book-meta><book-title-group><book-title>Sample BITS</book-title></book-title-group></book-meta><book-body/></book>"""u8.ToArray();
        PublishingProfileValidator.Validate(bitsValid, PublishingProfileKind.Bits22).IsValid.ShouldBeTrue();

        // Crossref 5.5.0 valid + duplicate DOI failure.
        byte[] crossrefValid = """
            <doi_batch xmlns="http://www.crossref.org/schema/5.5.0" version="5.5.0">
              <head>
                <doi_batch_id>batch-1</doi_batch_id>
                <timestamp>20260101120000</timestamp>
                <depositor><depositor_name>Synthetic</depositor_name><email_address>ops@example.invalid</email_address></depositor>
              </head>
              <body>
                <journal><doi>10.5555/example-1</doi></journal>
              </body>
            </doi_batch>
            """u8.ToArray();
        PublishingProfileValidator.Validate(crossrefValid, PublishingProfileKind.Crossref550).IsValid.ShouldBeTrue();

        byte[] crossrefDup = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(crossrefValid)
            .Replace("<doi>10.5555/example-1</doi>", "<doi>10.5555/dup</doi><doi>10.5555/dup</doi>", StringComparison.Ordinal));
        PublishingProfileValidationResult dupCr = PublishingProfileValidator.Validate(crossrefDup, PublishingProfileKind.Crossref550);
        dupCr.IsValid.ShouldBeFalse();
        dupCr.Diagnostics.Any(d => string.Equals(d.Code, "PUB_CROSSREF_DUPLICATE_DOI", StringComparison.Ordinal)).ShouldBeTrue();

        // DataCite 4.6 valid + invalid non-numeric year (tests castable as xs:integer guard).
        byte[] dataciteValid = """
            <resource xmlns="http://datacite.org/schema/kernel-4">
              <identifier identifierType="DOI">10.5555/dc-1</identifier>
              <creators><creator><creatorName>Doe, Jane</creatorName></creator></creators>
              <titles><title>Synthetic Dataset</title></titles>
              <publisher>Synthetic Archive</publisher>
              <publicationYear>2026</publicationYear>
              <resourceType resourceTypeGeneral="Dataset">Dataset</resourceType>
            </resource>
            """u8.ToArray();
        PublishingProfileValidator.Validate(dataciteValid, PublishingProfileKind.DataCite46).IsValid.ShouldBeTrue();

        byte[] dataciteBadYear = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(dataciteValid).Replace("2026", "not-a-year", StringComparison.Ordinal));
        PublishingProfileValidator.Validate(dataciteBadYear, PublishingProfileKind.DataCite46).IsValid.ShouldBeFalse();

        // DTD refused by default.
        byte[] dtdInput = "<!DOCTYPE resource [<!ENTITY x \"bad\">]><resource xmlns=\"http://datacite.org/schema/kernel-4\"/>"u8.ToArray();
        PublishingException ex = ShouldlyTestExtensions.ShouldThrowExact<PublishingException>(() => PublishingProfileValidator.Validate(dtdInput, PublishingProfileKind.DataCite46));
        ex.FailureKind.ShouldBe(PublishingFailureKind.DtdProhibited);
    }

    private sealed class ChunkedReadStream(byte[] data, int maxChunkBytes) : Stream
    {
        private int _pos;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int remaining = data.Length - _pos;
            if (remaining <= 0)
                return 0;

            int toCopy = Math.Min(Math.Min(count, maxChunkBytes), remaining);
            Buffer.BlockCopy(data, _pos, buffer, offset, toCopy);
            _pos += toCopy;
            return toCopy;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
