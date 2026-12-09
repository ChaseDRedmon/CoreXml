using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using XmlConformance;
using Xunit;
using static SystemTextXml.Tests.OwnedReaderFailureAssertions;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

// Differential test (issue #284): the synchronous byte reader must produce the same
// element/attribute/text event stream as CandidateXmlReader across XML 1.0 Fourth and
// Fifth Editions for well-formed, DTD-free XML. CandidateXmlReader is the oracle.
public sealed class XmlByteReaderDifferentialTests
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    [Theory]
    [InlineData(Xml10Edition.Fourth)]
    [InlineData(Xml10Edition.Fifth)]
    public void Byte_reader_matches_candidate_on_common_constructs(Xml10Edition edition)
    {
        bool fourthEdition = edition == Xml10Edition.Fourth;
        string[] samples =
        {
            "<r/>",
            "<r>a</r>",
            "<r><a>text</a></r>",
            "<r><a>1</a><b>2</b></r>",
            "<r xmlns='urn:d' xmlns:p='urn:p'><p:a>1</p:a><b>2</b></r>",
            "<r><a b='&amp;lt;&gt;&quot;' c='x'/>t</r>",
            "<r><![CDATA[x]]></r>",
            "<r><!--c--><?pi d?></r>",
            "<r><a>text</a><b></b></r>",
            "<r a='v'><b c='w'></b></r>",
            "<r xmlns='urn:d' xmlns:p='urn:p'><p:x/>y</r>",
            "<root><child attr='&#x41;&#65;'></child></root>",
            "<r><a>line1\r\nline2</a></r>",
            "<r><a>plain</a><a>more</a></r>",
            "<r><a><b>deep</b></a></r>",
            "<r a='v' b='w'><c/>d</r>",
            "<r xmlns:p='urn:p' p:a='1'><b/></r>",
            "<r xmlns='urn:1'><x/><y/></r>",
            "<r><!-- comment --></r>",
            "<r><?pi data?></r>",
            "<?xml version='1.0' encoding='UTF-8'?><r/>",
            "<?xml version='1.0' standalone='yes'?><r/>",
            "<r xml:lang='en'><a>text</a></r>",
            "<r xml:space='default'>text</r>",
            "<r attr='hello world' nl='a&#xD;b\tc'>😀Ω</r>",
            "<Ω café='😀'><_a>text</_a></Ω>",
            "<r xmlns='urn:a&amp;b'><child/></r>",
            "<r><!----></r>",
        };
        foreach (string xml in samples)
        {
            byte[] bytes = Utf8.GetBytes(xml);
            using var candidate = new CandidateXmlReader(new MemoryStream(bytes), bufferSize: 7, fourthEdition: fourthEdition);
            using var byteReader = new XmlByteReader(bytes, xmlEdition: edition);

            List<string>? candEvents = null; Exception? candErr = null;
            try { candEvents = ReadEvents(candidate); } catch (Exception e) { candErr = e; }
            List<string>? byteEvents = null; Exception? byteErr = null;
            try { byteEvents = ReadEvents(byteReader); } catch (Exception e) { byteErr = e; }

            string repro = $"edition={edition}, xml={xml}";
            Assert.True(candErr is null, repro + ", candidate threw: " + candErr);
            Assert.True(byteErr is null, repro + ", byte reader threw: " + byteErr);
            Assert.True(candEvents!.SequenceEqual(byteEvents!, StringComparer.Ordinal), repro + "\nexpected=" + string.Join("\n", candEvents!) +
                "\nactual=" + string.Join("\n", byteEvents!));
            Assert.Equal(candidate.EOF, byteReader.EOF);
            Assert.Equal(candidate.ReadState, byteReader.ReadState);
        }
    }

    [Fact]
    public void Byte_reader_edition_differences_match_candidate()
    {
        // Names allowed in Fifth Edition only (U+0370, U+203F, U+10000) and version='1.01'.
        string[] fifthOnlySamples =
        {
            "<Ͱ/>",
            "<a\u203Fb/>",
            "<𐀀/>",
            "<?xml version='1.01'?><r/>",
        };
        foreach (string xml in fifthOnlySamples)
        {
            byte[] bytes = Utf8.GetBytes(xml);

            // Fifth Edition: XmlByteReader succeeds and matches CandidateXmlReader.
            using var candFifth = new CandidateXmlReader(new MemoryStream(bytes), fourthEdition: false);
            using var byteFifth = new XmlByteReader(bytes, xmlEdition: Xml10Edition.Fifth);
            Assert.True(ReadEvents(candFifth).SequenceEqual(ReadEvents(byteFifth), StringComparer.Ordinal), $"Fifth failed on {xml}");

            // Fourth Edition: XmlByteReader falls back, CandidateXmlReader rejects.
            using var candFourth = new CandidateXmlReader(new MemoryStream(bytes), fourthEdition: true);
            Assert.Throws<ParserFailure>(() => ReadEvents(candFourth));
            using var byteFourth = new XmlByteReader(bytes, xmlEdition: Xml10Edition.Fourth);
            bool fellBack = false;
            try { while (byteFourth.Read()) { } }
            catch (XmlByteReaderFallbackException) { fellBack = true; }
            Assert.True(fellBack, $"Expected Fourth Edition fallback for: {xml}");
        }
    }

    [Fact]
    public void Byte_reader_falls_back_on_entity_reference()
    {
        string xml = "<r>&missing;</r>";
        byte[] bytes = Utf8.GetBytes(xml);
        var reader = new XmlByteReader(bytes);
        Assert.Equal(CoreXmlReadState.Initial, reader.ReadState);
        Assert.False(reader.EOF);
        Assert.True(reader.Read(), "First read should succeed (root element).");
        Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
        Assert.Throws<XmlByteReaderFallbackException>(() => reader.Read());
        Assert.True(reader.RequiresFallback, "RequiresFallback must be set after an entity reference.");
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        Assert.False(reader.Read());
    }

    [Theory]
    [InlineData(Xml10Edition.Fourth)]
    [InlineData(Xml10Edition.Fifth)]
    public void Byte_reader_attribute_api_matches_candidate_for_namespaced_attributes(Xml10Edition edition)
    {
        bool fourthEdition = edition == Xml10Edition.Fourth;
        string[] samples =
        {
            "<r><a b='x'/></r>",
            "<r xmlns:q='urn:key'><Entry q:key='k'/></r>",
            "<r xmlns='urn:d' xmlns:p='urn:p'><p:a>1</p:a></r>",
            "<r a='1' b='2'/>",
            "<r q:x='v' xmlns:q='urn:x'/>",
            "<r><Entry key='k'><Value>1</Value></Entry></r>",
            "<r xmlns:p='http://www.w3.org/2001/XMLSchema-instance' p:nil='true'/>",
            "<r xml:lang='en' xml:space='default' a=\"double\" b='single'><c/></r>",
        };
        foreach (string xml in samples)
        {
            byte[] bytes = Utf8.GetBytes(xml);
            using var candidate = new CandidateXmlReader(new MemoryStream(bytes), bufferSize: 7, fourthEdition: fourthEdition);
            using var byteReader = new XmlByteReader(bytes, xmlEdition: edition);
            string repro = $"edition={edition}, xml={xml}";
            var expected = ReadAttributeSignature(candidate);
            var actual = ReadAttributeSignature(byteReader);
            Assert.True(expected.SequenceEqual(actual, StringComparer.Ordinal), repro + "\nexpected=\n" + string.Join("\n", expected) + "\nactual=\n" + string.Join("\n", actual));
        }
    }

    [Fact]
    public void Byte_reader_namespace_and_chunk_api_match_candidate()
    {
        string xml = "<r xmlns='urn:d' xmlns:p='urn:p' xml:lang='fr' xml:space='default'><p:child a='hello'>abcdef</p:child><empty xmlns:q='urn:q'/></r>";
        byte[] bytes = Utf8.GetBytes(xml);
        using var cand = new CandidateXmlReader(new MemoryStream(bytes), fourthEdition: true);
        using var byteReader = new XmlByteReader(bytes, xmlEdition: Xml10Edition.Fourth);

        while (cand.Read())
        {
            Assert.True(byteReader.Read());
            Assert.Equal(cand.NodeType, byteReader.NodeType);
            Assert.Equal(cand.Depth, byteReader.Depth);
            Assert.Equal(cand.XmlLang, byteReader.XmlLang);
            Assert.Equal(cand.XmlSpace, byteReader.XmlSpace);
            Assert.Equal(cand.LookupNamespace(""), byteReader.LookupNamespace(""));
            Assert.Equal(cand.LookupNamespace("p"), byteReader.LookupNamespace("p"));
            Assert.Equal(cand.LookupNamespace("q"), byteReader.LookupNamespace("q"));
            Assert.Equal(cand.LookupPrefix("urn:p"), byteReader.LookupPrefix("urn:p"));
            Assert.Equal(
                cand.GetNamespacesInScope(CoreXmlNamespaceScope.ExcludeXml).OrderBy(k => k.Key, StringComparer.Ordinal),
                byteReader.GetNamespacesInScope(CoreXmlNamespaceScope.ExcludeXml).OrderBy(k => k.Key, StringComparer.Ordinal));
            if (cand.NodeType == CoreXmlNodeType.Text)
            {
                char[] bufC = new char[2], bufB = new char[2];
                Assert.Equal(cand.ReadValueChunk(bufC, 0, 2), byteReader.ReadValueChunk(bufB, 0, 2));
                Assert.Equal(bufC, bufB);
                Assert.Equal(cand.Value, byteReader.Value);
            }
            if (cand.NodeType == CoreXmlNodeType.Element && cand.MoveToAttribute("a"))
            {
                Assert.True(byteReader.MoveToAttribute("a"));
                Assert.Equal(cand.Depth, byteReader.Depth);
                Assert.True(cand.ReadAttributeValue());
                Assert.True(byteReader.ReadAttributeValue());
                Assert.Equal(cand.NodeType, byteReader.NodeType);
                Assert.Equal(cand.Depth, byteReader.Depth);
                Assert.Equal(cand.Value, byteReader.Value);
                Assert.True(cand.MoveToElement());
                Assert.True(byteReader.MoveToElement());
            }
        }
        Assert.False(byteReader.Read());
        Assert.Equal(CoreXmlReadState.EndOfFile, byteReader.ReadState);
        Assert.True(byteReader.EOF);
    }

    [Fact]
    public void Byte_reader_falls_back_or_throws_parser_failure_on_malformed_constructs()
    {
        string[] samples =
        {
            "<r><!--a---></r>",
            "<r><!-- -- -- --></r>",
            "<r><!-x--></r>",
            "<r><![ CDATA[x]]></r>",
            "<r><![CDATA [x]]></r>",
            "<r><![cdata[x]]></r>",
            "<?xml encoding='UTF-8' version='1.0'?><r/>",
            "<?xml version='1.0' standalone='yes' encoding='UTF-8'?><r/>",
            "<?xml version='1.0' version='1.0'?><r/>",
            "<?xml version='1.0'standalone='yes'?><r/>",
            "<r xmlns:xml='http://example.org/namespace'/>",
            "<r xmlns:xmlns='http://example.org/namespace'/>",
            "<r xmlns:yml='http://www.w3.org/XML/1998/namespace'/>",
            "<p:a xmlns:p='urn:p' xmlns:q='urn:p'></q:a>",
            "<r xmlns='urn:1' xmlns='urn:2'/>",
            "<r>&#X41;</r>",
            "<r>&#999999999999;</r>",
            "<xmlns:a/>",
            "<r><!</r>",
        };
        foreach (string xml in samples)
        {
            byte[] bytes = Utf8.GetBytes(xml);
            using var byteReader = new XmlByteReader(bytes);
            bool rejected = false;
            try { while (byteReader.Read()) { } }
            catch (XmlByteReaderFallbackException) { rejected = true; }
            catch (ParserFailure) { rejected = true; }
            Assert.True(rejected, "Expected the byte reader to reject or fall back for: " + xml);
        }
    }

    [Fact]
    public void Byte_reader_falls_back_on_xml_space_preserve()
    {
        string[] samples =
        {
            "<r xml:space='preserve'> text </r>",
            "<r><a xml:space='preserve'> x </a></r>",
            "<foo xml:space='discard-all-but-the-first-three-spaces'/>",
        };
        foreach (string xml in samples)
        {
            byte[] bytes = Utf8.GetBytes(xml);
            using var byteReader = new XmlByteReader(bytes);
            bool fellBack = false;
            try { while (byteReader.Read()) { } }
            catch (XmlByteReaderFallbackException) { fellBack = true; }
            Assert.True(fellBack, "Expected the byte reader to fall back for: " + xml);
        }
    }

    [Fact]
    public void Byte_reader_enforces_depth_and_character_limits_and_deserialize_preserves_parser_failure()
    {
        byte[] deep = "<Array><Item><Item>1</Item></Item></Array>"u8.ToArray();
        using (var reader = new XmlByteReader(deep, maxDepth: 2))
        {
            Assert.True(reader.Read());
            Assert.True(reader.Read());
            var failure = Assert.Throws<ParserFailure>(() => reader.Read());
            Assert.Equal(ParserErrorCode.ElementNestingLimit, failure.Code);
        }
        AssertParserFailure(
            Assert.Throws<XmlProcessingException>(() => S.Deserialize(deep, typeof(int[][]), new XmlSerializerOptions { MaxDepth = 2 })),
            ParserErrorCode.ElementNestingLimit,
            "XML element nesting limit exceeded.");

        byte[] multiByte = Utf8.GetBytes("<String>Ω😀</String>"); // 19 UTF-8 bytes, 20 UTF-16 chars? Wait: <String> (8) + Ω (1 char, 2 bytes) + 😀 (2 chars, 4 bytes) + </String> (9) = 20 chars, 23 bytes!
        Assert.Equal(20, "<String>Ω😀</String>".Length);
        Assert.Equal(23, multiByte.Length);
        Assert.Equal("Ω😀", S.Deserialize<string>(multiByte, new XmlSerializerOptions { MaxCharactersInDocument = 20 }));
        AssertParserFailure(
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(multiByte, new XmlSerializerOptions { MaxCharactersInDocument = 19 })),
            ParserErrorCode.DocumentLimit,
            "XML document character limit exceeded.");
    }

    [Fact]
    public void Span_deserialization_honors_single_execution_invariant_across_all_overloads_and_fallbacks()
    {
        var trace = new List<string>();
        var info = new XmlTypeInfo<TrackedPayload>("TrackedPayload", () => { trace.Add("ctor"); return new TrackedPayload(); },
            [new XmlPropertyInfo("Value", typeof(int), o => ((TrackedPayload)o).Value,
                (o, v) => { trace.Add("set"); ((TrackedPayload)o).Value = (int)v!; })],
            "", null, null, o => trace.Add("deserializing"), o => trace.Add("deserialized"));
        var options = new XmlSerializerOptions { TypeInfoResolver = new TrackedResolver(_ => info), AllowDtd = true };

        byte[] fastBytes = "<TrackedPayload><Value>42</Value></TrackedPayload>"u8.ToArray();
        byte[] fallbackDtdBytes = "<!DOCTYPE TrackedPayload [<!ENTITY n '42'>]><TrackedPayload><Value>&n;</Value></TrackedPayload>"u8.ToArray();
        byte[] fallbackSpaceBytes = "<TrackedPayload xml:space='preserve'><Value>42</Value></TrackedPayload>"u8.ToArray();
        byte[] preRootInvalidBytes = "<TrackedPayload><Value>42"u8.ToArray();
        byte[] postRootInvalidBytes = "<TrackedPayload><Value>42</Value></TrackedPayload><extra/>"u8.ToArray();

        foreach (byte[] payload in new[] { fastBytes, fallbackDtdBytes, fallbackSpaceBytes })
        {
            trace.Clear();
            var r1 = S.Deserialize<TrackedPayload>(payload.AsSpan(), options)!;
            Assert.Equal(42, r1.Value);
            Assert.Equal(new[] { "ctor", "deserializing", "set", "deserialized" }, trace, StringComparer.Ordinal);

            trace.Clear();
            var r2 = (TrackedPayload)S.Deserialize(payload.AsSpan(), typeof(TrackedPayload), options)!;
            Assert.Equal(42, r2.Value);
            Assert.Equal(new[] { "ctor", "deserializing", "set", "deserialized" }, trace, StringComparer.Ordinal);

            trace.Clear();
            var r3 = S.Deserialize(payload.AsSpan(), options, info)!;
            Assert.Equal(42, r3.Value);
            Assert.Equal(new[] { "ctor", "deserializing", "set", "deserialized" }, trace, StringComparer.Ordinal);

            trace.Clear();
            var r4 = (TrackedPayload)S.Deserialize(payload.AsSpan(), options, (XmlTypeInfo)info)!;
            Assert.Equal(42, r4.Value);
            Assert.Equal(new[] { "ctor", "deserializing", "set", "deserialized" }, trace, StringComparer.Ordinal);
        }

        // Pre-root DTD denial runs zero model callbacks.
        trace.Clear();
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<TrackedPayload>("<!DOCTYPE TrackedPayload><TrackedPayload/>"u8,
            new XmlSerializerOptions { TypeInfoResolver = options.TypeInfoResolver, AllowDtd = false }));
        Assert.Empty(trace);

        // Post-root/late errors: ByteReaderEligible runs 0 callbacks; CandidateXmlReader fallback runs at most once.
        trace.Clear();
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<TrackedPayload>(postRootInvalidBytes.AsSpan(), options));
        Assert.Equal(new[] { "ctor", "deserializing", "set" }, trace, StringComparer.Ordinal);

        trace.Clear();
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<TrackedPayload>(preRootInvalidBytes.AsSpan(), options));
        Assert.Equal(new[] { "ctor", "deserializing" }, trace, StringComparer.Ordinal);

        // Converter Read runs exactly once even when fallback happens (e.g. xml:space='preserve').
        var conv = new CountingConverter();
        var convOptions = new XmlSerializerOptions { Converters = { conv } };
        Assert.Equal(7, S.Deserialize<int>("<Int32 xml:space='preserve'>7</Int32>"u8, convOptions));
        Assert.Equal(1, conv.Reads);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<int>("<!DOCTYPE Int32><Int32>7</Int32>"u8, convOptions));
        Assert.Equal(1, conv.Reads);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<int>("<Int32>7</Int32><bad/>"u8, convOptions));
        Assert.Equal(2, conv.Reads);
    }

    [CorpusFact, Trait("Category", "Corpus")]
    public void Byte_reader_matches_candidate_on_w3c_corpus_subset()
    {
        string root = CorpusRepository.CorpusRoot;
        string manifest = Path.Combine(root, "xmlconf.xml");
        Assert.True(File.Exists(manifest), $"Missing corpus manifest: {manifest}");

        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = new LocalCatalogResolver(root) };
        XDocument catalog;
        using (var reader = XmlReader.Create(manifest, settings)) catalog = XDocument.Load(reader);
        var all = Catalog.Validate(catalog);
        CatalogOverlay.Apply(catalog, manifest,
            Path.Combine(CorpusRepository.Root, "tools/XmlConformance/overlays/w3c-20130923-paths.json"));

        int compared = 0;
        int fellBackOrRejected = 0;
        foreach (var test in all)
        {
            string kind = (string)test.Attribute("TYPE")!;
            string? skip = Selection.SkipReason(kind, (string?)test.Attribute("RECOMMENDATION") ?? "",
                (string?)test.Attribute("VERSION") ?? "", (string?)test.Attribute("EDITION") ?? "",
                (string?)test.Attribute("NAMESPACE") ?? "", (string?)test.Attribute("ENTITIES") ?? "");
            if (skip is not null) continue;

            Uri baseUri = Catalog.ResolveBaseUri(manifest, test.AncestorsAndSelf().Reverse());
            string id = (string)test.Attribute("ID")!;
            string editionAttr = (string?)test.Attribute("EDITION") ?? "";
            bool fourth = editionAttr.Contains('4') && !editionAttr.Contains('5');
            Xml10Edition edition = fourth ? Xml10Edition.Fourth : Xml10Edition.Fifth;

            void CheckBytes(string label, byte[] bytes)
            {
                List<string>? candEvents = null; Exception? candErr = null;
                using (var candidate = new CandidateXmlReader(new MemoryStream(bytes), allowDtd: false, strictUtf8Utf16: true, fourthEdition: fourth))
                {
                    try { candEvents = ReadEvents(candidate); } catch (Exception e) { candErr = e; }
                }

                bool byteRejected = false;
                List<string>? byteEvents = null; Exception? byteErr = null;
                try
                {
                    using var byteReader = new XmlByteReader(bytes, xmlEdition: edition);
                    byteEvents = ReadEvents(byteReader);
                }
                catch (XmlByteReaderFallbackException) { byteRejected = true; }
                catch (ParserFailure) { byteRejected = true; }
                catch (Exception e) { byteErr = e; }

                Assert.True(byteErr is null, $"{label} ({edition}) unexpected exception: {byteErr}");
                if (candErr is not null)
                {
                    Assert.True(byteRejected, $"{label} ({edition}) byte reader accepted input that candidate rejected with: {candErr.Message}");
                    fellBackOrRejected++;
                    return;
                }
                if (byteRejected)
                {
                    fellBackOrRejected++;
                    return;
                }
                Assert.True(candEvents!.SequenceEqual(byteEvents!, StringComparer.Ordinal),
                    $"{label} ({edition})\nexpected={string.Join("\n", candEvents!)}\nactual={string.Join("\n", byteEvents!)}");
                compared++;
            }

            string inputPath = LocalCatalogResolver.CheckedPath(root, new Uri(baseUri, (string)test.Attribute("URI")!));
            CheckBytes(id, File.ReadAllBytes(inputPath));

            if (test.Attribute("OUTPUT") is { } outputAttr)
            {
                var outUri = new Uri(baseUri, (string)outputAttr);
                if (File.Exists(outUri.LocalPath))
                {
                    string outPath = LocalCatalogResolver.CheckedPath(root, outUri);
                    CheckBytes(id + ":OUTPUT", File.ReadAllBytes(outPath));
                }
            }
        }
        Assert.True(compared >= 50, $"Expected >= 50 W3C corpus documents to compare cleanly, got {compared}.");
        Assert.True(fellBackOrRejected > 0, "Expected DTD-bearing or malformed W3C corpus documents to fall back or reject.");
    }

    [Theory]
    [InlineData(Xml10Edition.Fourth)]
    [InlineData(Xml10Edition.Fifth)]
    public void Byte_reader_and_span_deserialize_match_candidate_on_w3c_corpus_fourth_and_fifth_editions(Xml10Edition edition)
    {
        bool fourth = edition == Xml10Edition.Fourth;
        string root = CorpusRepository.CorpusRoot;
        string manifest = Path.Combine(root, "xmlconf.xml");
        Assert.True(File.Exists(manifest), $"Missing corpus manifest: {manifest}");

        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = new LocalCatalogResolver(root) };
        XDocument catalog;
        using (var reader = XmlReader.Create(manifest, settings)) catalog = XDocument.Load(reader);
        var all = Catalog.Validate(catalog);
        CatalogOverlay.Apply(catalog, manifest,
            Path.Combine(CorpusRepository.Root, "tools/XmlConformance/overlays/w3c-20130923-paths.json"));
        var historicalCohort = fourth ? HistoricalEditionAdjudication.Verify(all) : null;

        int selected = 0;
        int compared = 0;
        int fellBackOrRejected = 0;
        var serializerOptions = new XmlSerializerOptions { AllowDtd = false, XmlEdition = edition, MaxDepth = 1024 };

        foreach (var test in all)
        {
            string kind = (string)test.Attribute("TYPE")!;
            string recommendation = (string?)test.Attribute("RECOMMENDATION") ?? "";
            string version = (string?)test.Attribute("VERSION") ?? "";
            string editionAttr = (string?)test.Attribute("EDITION") ?? "";
            string namespaces = (string?)test.Attribute("NAMESPACE") ?? "";
            string entities = (string?)test.Attribute("ENTITIES") ?? "";

            string? skip = fourth
                ? Selection.FourthSkipReason(kind, recommendation, version, editionAttr, namespaces, entities,
                    historicalCohort!.Contains(test))
                : Selection.SkipReason(kind, recommendation, version, editionAttr, namespaces, entities);
            if (skip is not null) continue;
            selected++;

            Uri baseUri = Catalog.ResolveBaseUri(manifest, test.AncestorsAndSelf().Reverse());
            string id = (string)test.Attribute("ID")!;
            string inputPath = LocalCatalogResolver.CheckedPath(root, new Uri(baseUri, (string)test.Attribute("URI")!));
            byte[] bytes = File.ReadAllBytes(inputPath);

            List<string>? candEvents = null;
            Exception? candErr = null;
            using (var candidate = new CandidateXmlReader(new MemoryStream(bytes), allowDtd: false,
                elementDepthLimit: 1024, strictUtf8Utf16: true, fourthEdition: fourth))
            {
                try { candEvents = ReadEvents(candidate); } catch (Exception e) { candErr = e; }
            }

            bool byteRejected = false;
            List<string>? byteEvents = null;
            Exception? byteErr = null;
            try
            {
                using var byteReader = new XmlByteReader(bytes, maxDepth: 1024, xmlEdition: edition);
                byteEvents = ReadEvents(byteReader);
            }
            catch (XmlByteReaderFallbackException) { byteRejected = true; }
            catch (ParserFailure) { byteRejected = true; }
            catch (Exception e) { byteErr = e; }

            Assert.True(byteErr is null, $"{id} ({edition}) unexpected exception: {byteErr}");
            if (candErr is not null)
            {
                Assert.True(byteRejected, $"{id} ({edition}) byte reader accepted input that candidate rejected with: {candErr.Message}");
                fellBackOrRejected++;
            }
            else if (byteRejected)
            {
                fellBackOrRejected++;
            }
            else
            {
                Assert.True(candEvents!.SequenceEqual(byteEvents!, StringComparer.Ordinal),
                    $"{id} ({edition})\nexpected={string.Join("\n", candEvents!)}\nactual={string.Join("\n", byteEvents!)}");
                compared++;
            }

            Exception? streamDeserErr = null;
            int? streamVal = null;
            try
            {
                using var ms = new MemoryStream(bytes, false);
                streamVal = S.Deserialize<int>(ms, serializerOptions);
            }
            catch (Exception e) { streamDeserErr = e; }

            Exception? spanDeserErr = null;
            int? spanVal = null;
            try
            {
                spanVal = S.Deserialize<int>(bytes.AsSpan(), serializerOptions);
            }
            catch (Exception e) { spanDeserErr = e; }

            if (streamDeserErr is not null)
            {
                Assert.NotNull(spanDeserErr);
                Assert.IsAssignableFrom<XmlProcessingException>(spanDeserErr);
                Assert.IsType<XmlProcessingException>(spanDeserErr);
            }
            else
            {
                Assert.Null(spanDeserErr);
                Assert.Equal(streamVal, spanVal);
            }
        }

        Assert.Equal(fourth ? 1652 : 1718, selected);
        Assert.True(compared >= 50, $"Expected >= 50 {edition} corpus docs to compare cleanly, got {compared}.");
        Assert.True(fellBackOrRejected > 0, $"Expected {edition} fallback/reject docs.");
    }

    [Fact]
    public void Options_interaction_parity_limits_encodings_and_dtd()
    {
        byte[] multiByte = Utf8.GetBytes("<String>Ω😀</String>");
        Assert.Equal("Ω😀", S.Deserialize<string>(multiByte, new XmlSerializerOptions { MaxCharactersInDocument = 20 }));
        AssertParserFailure(
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(multiByte, new XmlSerializerOptions { MaxCharactersInDocument = 19 })),
            ParserErrorCode.DocumentLimit,
            "XML document character limit exceeded.");

        byte[] withBom = [0xEF, 0xBB, 0xBF, .. "<String>ab</String>"u8];
        Assert.Equal(19, "<String>ab</String>".Length);
        Assert.Equal("ab", S.Deserialize<string>(withBom, new XmlSerializerOptions { MaxCharactersInDocument = 19 }));
        AssertParserFailure(
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(withBom, new XmlSerializerOptions { MaxCharactersInDocument = 18 })),
            ParserErrorCode.DocumentLimit,
            "XML document character limit exceeded.");

        byte[] withCrLf = "<String>a\r\nb</String>"u8.ToArray();
        Assert.Equal(21, "<String>a\r\nb</String>".Length);
        Assert.Equal("a\nb", S.Deserialize<string>(withCrLf, new XmlSerializerOptions { MaxCharactersInDocument = 21 }));
        AssertParserFailure(
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(withCrLf, new XmlSerializerOptions { MaxCharactersInDocument = 20 })),
            ParserErrorCode.DocumentLimit,
            "XML document character limit exceeded.");

        Assert.Equal(42, S.Deserialize<int>("<Int32>42</Int32>"u8, new XmlSerializerOptions { MaxDepth = 1 }));
        Assert.Equal(42, S.Deserialize<int>("<!--c--><?pi d?><Int32 a='1'>42</Int32>"u8, new XmlSerializerOptions { MaxDepth = 1 }));
        Assert.Empty(S.Deserialize<int[]>("<Array/>"u8, new XmlSerializerOptions { MaxDepth = 1 })!);
        Assert.Equal(new[] { 1 }, S.Deserialize<int[]>("<Array><Item>1</Item></Array>"u8, new XmlSerializerOptions { MaxDepth = 2 }));
        Assert.Empty(S.Deserialize<int[][]>("<Array><Item/></Array>"u8, new XmlSerializerOptions { MaxDepth = 2 })![0]);
        AssertParserFailure(
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<int[]>("<Array><Item>1</Item></Array>"u8, new XmlSerializerOptions { MaxDepth = 1 })),
            ParserErrorCode.ElementNestingLimit,
            "XML element nesting limit exceeded.");
        AssertParserFailure(
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<int[][]>("<Array><Item><Item/></Item></Array>"u8, new XmlSerializerOptions { MaxDepth = 2 })),
            ParserErrorCode.ElementNestingLimit,
            "XML element nesting limit exceeded.");

        byte[] dtdXml = "<!DOCTYPE Int32 [<!ENTITY v '42'>]><Int32>&v;</Int32>"u8.ToArray();
        Assert.Equal(42, S.Deserialize<int>(dtdXml, new XmlSerializerOptions { AllowDtd = true }));
        AssertParserFailure(
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<int>(dtdXml, new XmlSerializerOptions { AllowDtd = false })),
            ParserErrorCode.DtdProhibited,
            "DTD processing is prohibited.");

        Assert.Equal(42, S.Deserialize<int>("<Int32>42</Int32>"u8, new XmlSerializerOptions { AllowDtd = true }));

        byte[] latin1Ascii = "<?xml version='1.0' encoding='ISO-8859-1'?><String>cafe</String>"u8.ToArray();
        byte[] latin1NonAscii = [.. "<?xml version='1.0' encoding='ISO-8859-1'?><String>caf"u8, 0xE9, .. "</String>"u8];
        byte[] win1252Euro = [.. "<?xml version='1.0' encoding='windows-1252'?><String>"u8, 0x80, .. "</String>"u8];

        Assert.Equal("cafe", S.Deserialize<string>(latin1Ascii, new XmlSerializerOptions { AllowLatin1AndWindows1252 = true }));
        Assert.Equal("café", S.Deserialize<string>(latin1NonAscii, new XmlSerializerOptions { AllowLatin1AndWindows1252 = true }));
        Assert.Equal("€", S.Deserialize<string>(win1252Euro, new XmlSerializerOptions { AllowLatin1AndWindows1252 = true }));

        Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(latin1Ascii, new XmlSerializerOptions { AllowLatin1AndWindows1252 = false }));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(latin1NonAscii, new XmlSerializerOptions { AllowLatin1AndWindows1252 = false }));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(win1252Euro, new XmlSerializerOptions { AllowLatin1AndWindows1252 = false }));

        byte[] withTrivia = "  \r\n<!--lead--><?pi a?>  <String xml:space='default'><!--in-->hello<?p?>world</String>  <!--trail--> "u8.ToArray();
        Assert.Equal("helloworld", S.Deserialize<string>(withTrivia));
        byte[] withPreserve = "<String xml:space='preserve'>  a  </String>"u8.ToArray();
        Assert.Equal("  a  ", S.Deserialize<string>(withPreserve));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>("<String xml:space='invalid'>a</String>"u8));
    }

    [Fact]
    public void Namespace_scope_lookup_unbinding_and_duplicate_expanded_attribute_parity()
    {
        string xml = "<r xmlns='urn:root' xmlns:a='urn:a' xmlns:b='urn:a' k='plain' a:x='1'>" +
                     "<c xmlns='' xmlns:a='urn:a2' m='2' a:x='3'/>" +
                     "<d xmlns:xml='http://www.w3.org/XML/1998/namespace' xml:lang='de'/>" +
                     "</r>";
        byte[] bytes = Utf8.GetBytes(xml);
        using var cand = new CandidateXmlReader(new MemoryStream(bytes), fourthEdition: true);
        using var br = new XmlByteReader(bytes, xmlEdition: Xml10Edition.Fourth);

        while (cand.Read())
        {
            Assert.True(br.Read());
            Assert.Equal(cand.NodeType, br.NodeType);
            Assert.Equal(cand.LocalName, br.LocalName);
            Assert.Equal(cand.NamespaceURI, br.NamespaceURI);
            Assert.Equal(cand.LookupNamespace(""), br.LookupNamespace(""));
            Assert.Equal(cand.LookupNamespace("a"), br.LookupNamespace("a"));
            Assert.Equal(cand.LookupNamespace("xml"), br.LookupNamespace("xml"));
            Assert.Equal(cand.LookupNamespace("xmlns"), br.LookupNamespace("xmlns"));
            Assert.Equal(cand.LookupPrefix("urn:root"), br.LookupPrefix("urn:root"));
            Assert.Equal(cand.LookupPrefix("urn:a"), br.LookupPrefix("urn:a"));
            Assert.Equal(cand.LookupPrefix("urn:a2"), br.LookupPrefix("urn:a2"));
            Assert.Equal(cand.LookupPrefix(""), br.LookupPrefix(""));
            foreach (var scope in new[] { CoreXmlNamespaceScope.All, CoreXmlNamespaceScope.ExcludeXml, CoreXmlNamespaceScope.Local })
            {
                Assert.Equal(
                    cand.GetNamespacesInScope(scope).OrderBy(kv => kv.Key, StringComparer.Ordinal),
                    br.GetNamespacesInScope(scope).OrderBy(kv => kv.Key, StringComparer.Ordinal));
            }
            if (cand.NodeType == CoreXmlNodeType.Element && cand.MoveToFirstAttribute())
            {
                Assert.True(br.MoveToFirstAttribute());
                do
                {
                    Assert.Equal(cand.Name, br.Name);
                    Assert.Equal(cand.LocalName, br.LocalName);
                    Assert.Equal(cand.Prefix, br.Prefix);
                    Assert.Equal(cand.NamespaceURI, br.NamespaceURI);
                    Assert.Equal(cand.Value, br.Value);
                } while (cand.MoveToNextAttribute() && br.MoveToNextAttribute());
                Assert.False(br.MoveToNextAttribute());
                cand.MoveToElement();
                br.MoveToElement();
            }
        }
        Assert.False(br.Read());

        byte[] dupExpanded = "<r xmlns:a='urn:x' xmlns:b='urn:x' a:k='1' b:k='2'/>"u8.ToArray();
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<int>(dupExpanded));
        using (var brDup = new XmlByteReader(dupExpanded))
        {
            var err = Assert.Throws<ParserFailure>(() => brDup.Read());
            Assert.Equal(ParserErrorCode.MalformedDocument, err.Code);
        }

        byte[] prefixUnbind = "<r xmlns:a='urn:x'><c xmlns:a=''/></r>"u8.ToArray();
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<int>(prefixUnbind));
    }

    [Fact]
    public void ReadValueChunk_and_Value_on_attribute_match_candidate()
    {
        byte[] bytes = "<r a='hello'/>"u8.ToArray();
        using var cand = new CandidateXmlReader(new MemoryStream(bytes));
        using var br = new XmlByteReader(bytes);

        Assert.True(cand.Read());
        Assert.True(br.Read());
        Assert.True(cand.MoveToFirstAttribute());
        Assert.True(br.MoveToFirstAttribute());

        char[] bufC = new char[2], bufB = new char[2];
        Assert.Equal(cand.ReadValueChunk(bufC, 0, 2), br.ReadValueChunk(bufB, 0, 2));
        Assert.Equal(bufC, bufB);
        Assert.Equal(cand.Value, br.Value);
        Assert.Equal("hello", cand.GetAttribute("a"));
        Assert.Equal(cand.GetAttribute("a"), br.GetAttribute("a"));
        Assert.True(cand.ReadAttributeValue());
        Assert.True(br.ReadAttributeValue());
        Assert.Equal(cand.Value, br.Value);
    }

    [Fact]
    public void RequiresFallback_is_set_for_all_fallback_reasons()
    {
        string[] fallbacks =
        {
            "<!DOCTYPE r><r/>",
            "<r>&custom;</r>",
            "<r xml:space='preserve'>x</r>",
            "<?xml version='1.1'?><r/>",
            "<?xml version='1.0' encoding='ISO-8859-1'?><r/>",
        };
        foreach (string xml in fallbacks)
        {
            using var reader = new XmlByteReader(Utf8.GetBytes(xml));
            Assert.Throws<XmlByteReaderFallbackException>(() => { while (reader.Read()) { } });
            Assert.True(reader.RequiresFallback, $"Expected RequiresFallback=true for: {xml}");
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        }
    }

    [Fact]
    public void Error_fault_and_security_boundaries_reach_deserialize_as_xml_processing_exception()
    {
        byte[][] invalidUtf8Payloads =
        {
            [.. "<String>"u8, 0xC0, 0x80, .. "</String>"u8],
            [.. "<String>"u8, 0xE2, 0x82, .. "</String>"u8],
            [.. "<String>"u8, 0x80, .. "</String>"u8],
            [.. "<String>"u8, 0xED, 0xA0, 0x80, .. "</String>"u8],
            [.. "<String>"u8, 0xF4, 0x90, 0x80, 0x80, .. "</String>"u8],
            [.. "<String>"u8, 0xFE, .. "</String>"u8],
            [.. "<String>a"u8, 0xF0, 0x9F, 0x98],
        };
        foreach (byte[] payload in invalidUtf8Payloads)
        {
            var err = Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(payload));
            Assert.IsType<XmlProcessingException>(err);
        }

        string[] badCharRefs =
        {
            "<String>&#0;</String>",
            "<String>&#x0;</String>",
            "<String>&#x8;</String>",
            "<String>&#xB;</String>",
            "<String>&#xC;</String>",
            "<String>&#x1F;</String>",
            "<String>&#xD800;</String>",
            "<String>&#xDFFF;</String>",
            "<String>&#xFFFE;</String>",
            "<String>&#xFFFF;</String>",
            "<String>&#x110000;</String>",
            "<String>&#99999999999999999;</String>",
            "<String>&#X41;</String>",
            "<String>&#;</String>",
            "<String>&#x;</String>",
            "<String>&#65</String>",
            "<String>&amp</String>",
            "<String>a]]>b</String>",
        };
        foreach (string xml in badCharRefs)
        {
            var err = Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(Utf8.GetBytes(xml)));
            Assert.IsType<XmlProcessingException>(err);
        }
        Assert.Equal("]]]", S.Deserialize<string>("<String>]]]</String>"u8));
        Assert.Equal("a]]>b", S.Deserialize<string>("<String>a]]&gt;b</String>"u8));
        Assert.Equal("a]]>b", S.Deserialize<string>("<String>a]]&#x3E;b</String>"u8));
        Assert.Equal("A", S.Deserialize<string>("<String>&#000000000000000000065;</String>"u8));
        Assert.Equal("&lt;", S.Deserialize<string>("<String>&#38;lt;</String>"u8));
        Assert.Equal("\uD7FF\uE000\uFFFD\U0010FFFF",
            S.Deserialize<string>("<String>&#xD7FF;&#xE000;&#xFFFD;&#x10FFFF;</String>"u8));

        Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(ReadOnlySpan<byte>.Empty));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(new byte[] { 0xEF, 0xBB, 0xBF }));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(new byte[] { 0xFF, 0xFE }));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(new byte[] { 0xFE, 0xFF }));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(new byte[] { 0xFF, 0xFE, 0x00, 0x00 }));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(new byte[] { 0x00, 0x00, 0xFE, 0xFF }));

        byte[] utf16LeNoBom = Encoding.Unicode.GetBytes("<?xml version='1.0' encoding='utf-16le'?><String>hi</String>");
        byte[] utf16BeNoBom = Encoding.BigEndianUnicode.GetBytes("<?xml version='1.0' encoding='utf-16be'?><String>hi</String>");
        Assert.Equal("hi", S.Deserialize<string>(utf16LeNoBom));
        Assert.Equal("hi", S.Deserialize<string>(utf16BeNoBom));

        Assert.Throws<XmlProcessingException>(() => S.Deserialize<int>("<Int32>1</Int32><x/>"u8));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<int>("<Int32>1</Int32>text"u8));
        Assert.Equal(1, S.Deserialize<int>("<Int32>1</Int32><!--c--><?pi d?>  \r\n "u8));

        var chunkOpts = new XmlSerializerOptions { Converters = { new SingleCharChunkConverter() } };
        var chunkErr = Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(Utf8.GetBytes("<String>😀</String>"), chunkOpts));
        Assert.IsType<ParserFailure>(chunkErr.InnerException);
    }

    [Fact]
    public void Fourth_vs_fifth_edition_edge_names_pi_targets_and_versions()
    {
        (string xml, bool validFourth, bool validFifth)[] cases =
        {
            ("<ı aı='1'><?ı?></ı>", true, true),
            ("<aː/>", true, true),
            ("<ː/>", false, true),
            ("<r ː='1'/>", false, true),
            ("<r><?ː?></r>", false, true),
            ("<\u200C/>", false, true),
            ("<r \u200C='1'/>", false, true),
            ("<r><?\u200C?></r>", false, true),
            ("<r a\u203Fb='1'/>", false, true),
            ("<r><?a\u203Fb?></r>", false, true),
            ("<r 𐀀='1'><?𐀀?></r>", false, true),
            ("<?xml version='1.01'?><r/>", false, true),
            ("<?xml version='1.1'?><r/>", false, true),
        };

        foreach (var (xml, validFourth, validFifth) in cases)
        {
            byte[] bytes = Utf8.GetBytes(xml);
            Check(Xml10Edition.Fourth, validFourth, xml, bytes);
            Check(Xml10Edition.Fifth, validFifth, xml, bytes);
        }

        static void Check(Xml10Edition edition, bool expectedValid, string xml, byte[] bytes)
        {
            bool fourth = edition == Xml10Edition.Fourth;
            using var cand = new CandidateXmlReader(new MemoryStream(bytes), fourthEdition: fourth);
            if (expectedValid)
            {
                var expectedEvents = ReadEvents(cand);
                using var br = new XmlByteReader(bytes, xmlEdition: edition);
                try
                {
                    Assert.True(expectedEvents.SequenceEqual(ReadEvents(br), StringComparer.Ordinal), $"{edition} mismatch on {xml}");
                }
                catch (XmlByteReaderFallbackException) when (xml.Contains("version='1.1'", StringComparison.Ordinal))
                {
                    // Fifth Edition accepts version='1.1' via CandidateXmlReader fallback; span Deserialize must succeed too.
                    Assert.Equal("", S.Deserialize<string>(Utf8.GetBytes("<?xml version='1.1'?><String/>"),
                        new XmlSerializerOptions { XmlEdition = edition }));
                }
            }
            else
            {
                Assert.Throws<ParserFailure>(() => ReadEvents(cand));
                using var br = new XmlByteReader(bytes, xmlEdition: edition);
                bool rejected = false;
                try { while (br.Read()) { } }
                catch (XmlByteReaderFallbackException) { rejected = true; }
                catch (ParserFailure) { rejected = true; }
                Assert.True(rejected, $"{edition} false accept on {xml}");
            }
        }
    }

    [Fact]
    public void Subtree_inner_outer_xml_and_line_info_match_candidate()
    {
        string xml = "<r a='1'>\n  <c b='2'>hi</c>\n</r>";
        byte[] bytes = Utf8.GetBytes(xml);
        using var cand = new CandidateXmlReader(new MemoryStream(bytes));
        using var br = new XmlByteReader(bytes);

        Assert.Equal(cand.HasLineInfo(), br.HasLineInfo());
        Assert.Equal(cand.LineNumber, br.LineNumber);
        Assert.Equal(cand.LinePosition, br.LinePosition);

        while (cand.Read())
        {
            Assert.True(br.Read());
            Assert.Equal(cand.HasLineInfo(), br.HasLineInfo());
            Assert.Equal(cand.LineNumber, br.LineNumber);
            Assert.Equal(cand.LinePosition, br.LinePosition);
            if (cand.NodeType == CoreXmlNodeType.Element && string.Equals(cand.LocalName, "c", StringComparison.Ordinal))
            {
                Assert.Equal(cand.ReadInnerXml(), br.ReadInnerXml());
            }
        }
        Assert.False(br.Read());
        Assert.Equal(cand.HasLineInfo(), br.HasLineInfo());
        Assert.Equal(cand.LineNumber, br.LineNumber);
        Assert.Equal(cand.LinePosition, br.LinePosition);

        // ReadOuterXml parity on fresh readers
        using var cand2 = new CandidateXmlReader(new MemoryStream(bytes));
        using var br2 = new XmlByteReader(bytes);
        Assert.True(cand2.Read());
        Assert.True(br2.Read());
        Assert.Equal(cand2.ReadOuterXml(), br2.ReadOuterXml());
    }

    [Fact]
    public void Concurrent_span_deserialize_is_thread_safe_across_fast_and_fallback_paths()
    {
        var options = new XmlSerializerOptions { AllowDtd = true };
        options.MakeReadOnly();
        byte[] fast = "<Int32>123</Int32>"u8.ToArray();
        byte[] dtd = "<!DOCTYPE Int32 [<!ENTITY n '456'>]><Int32>&n;</Int32>"u8.ToArray();
        byte[] bad = "<Int32>123"u8.ToArray();

        Parallel.For(0, 64, i =>
        {
            switch (i % 3)
            {
                case 0:
                    Assert.Equal(123, S.Deserialize<int>(fast.AsSpan(), options));
                    break;
                case 1:
                    Assert.Equal(456, S.Deserialize<int>(dtd.AsSpan(), options));
                    break;
                default:
                    Assert.Throws<XmlProcessingException>(() => S.Deserialize<int>(bad.AsSpan(), options));
                    break;
            }
        });
    }

    [Fact]
    public void Single_char_chunk_converter_stream_wraps_parser_failure_in_xml_processing_exception()
    {
        var chunkOpts = new XmlSerializerOptions { Converters = { new SingleCharChunkConverter() } };
        using var ms = new MemoryStream(Utf8.GetBytes("<String>😀</String>"));
        var streamErr = Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(ms, chunkOpts));
        Assert.IsType<XmlProcessingException>(streamErr);
        Assert.IsType<ParserFailure>(streamErr.InnerException);
    }

    private sealed class SingleCharChunkConverter : XmlConverter<string>
    {
        public override string Read(CoreXmlReader reader, XmlSerializerOptions options)
        {
            reader.ReadStartElement();
            char[] buf = new char[1];
            _ = reader.ReadValueChunk(buf, 0, 1);
            return new string(buf);
        }
        public override void Write(CoreXmlWriter writer, string value, XmlSerializerOptions options) =>
            writer.WriteString(value);
    }

    private static List<string> ReadAttributeSignature(CoreXmlReader reader)
    {
        var sig = new List<string>();
        while (reader.Read())
        {
            if (reader.NodeType != CoreXmlNodeType.Element) continue;
            sig.Add("element:" + reader.LocalName + "|" + reader.NamespaceURI);
            if (reader.MoveToFirstAttribute())
            {
                do
                {
                    sig.Add("attr:" + reader.Name + "|" + reader.LocalName + "|" + reader.Prefix + "|" + reader.NamespaceURI + "|" + reader.Value + "|" + reader.IsDefault + "|" + reader.QuoteChar + "|" + reader.HasValue + "|" + reader.Depth);
                }
                while (reader.MoveToNextAttribute());
                reader.MoveToElement();
            }
            sig.Add("ga:key=" + (reader.GetAttribute("key") ?? "<null>"));
            sig.Add("ga:key:null=" + (reader.GetAttribute("key", null) ?? "<null>"));
            sig.Add("ga:key:urnkey=" + (reader.GetAttribute("key", "urn:key") ?? "<null>"));
            sig.Add("ga:nil:xsi=" + (reader.GetAttribute("nil", Xsi) ?? "<null>"));
        }
        return sig;
    }

    private static List<string> ReadEvents(CoreXmlReader reader)
    {
        var events = new List<string>();
        var text = new StringBuilder();
        int textDepth = -1;
        while (reader.Read())
        {
            if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace)
            {
                if (textDepth != reader.Depth) Flush();
                textDepth = reader.Depth;
                text.Append(reader.Value);
                continue;
            }
            Flush();
            if (reader.NodeType == CoreXmlNodeType.Element)
            {
                string local = reader.LocalName, ns = reader.NamespaceURI;
                int depth = reader.Depth;
                bool empty = reader.IsEmptyElement;
                var attributes = new List<string>();
                if (reader.MoveToFirstAttribute())
                {
                    do { attributes.Add(Event("attribute", 0, reader.LocalName, reader.NamespaceURI, reader.Value)); }
                    while (reader.MoveToNextAttribute());
                    reader.MoveToElement();
                }
                attributes.Sort(StringComparer.Ordinal);
                events.Add(Start(depth, local, ns, empty, attributes));
            }
            else events.Add(Event(reader.NodeType.ToString(), reader.Depth, reader.LocalName, reader.NamespaceURI, reader.Value));
        }
        Flush();
        return events;
        void Flush()
        {
            if (textDepth < 0) return;
            events.Add(Event("text", textDepth, "", "", text.ToString()));
            text.Clear(); textDepth = -1;
        }
    }

    private static string Event(string kind, int depth, string local, string ns, string value) =>
        $"{kind}:{depth}:{local.Length}:{local}:{ns.Length}:{ns}:{value.Length}:{value}";

    private static string Start(int depth, string local, string ns, bool empty, List<string> attrs) =>
        Event("Element", depth, local, ns, empty.ToString()) + string.Concat(attrs.Select(a => $"|{a.Length}:{a}"));

    [Fact]
    public void Byte_reader_decodes_astral_character_references_and_large_escaped_text_matching_candidate()
    {
        // Regression for astral char refs (previously corrupted by new string(char, char) count overload),
        // large escaped spans (>256 bytes pooled buffer), and attribute whitespace + char ref ordering.
        string bigChunk = new string('x', 300) + "&amp;&lt;&gt;&quot;&apos;&#x1F600;&#128512;&#x10000;&#x10FFFF;\r\n\r&#13;&#9;Ω";
        string xml = $"<root a=\"&#x1F600;&#128512;\t\r\n&#9;&#10;&#13; &amp; {new string('y', 270)}\">prefix &#x1F600; &#128512; &#x10000; &#x10FFFF; {bigChunk}</root>";
        byte[] bytes = Utf8.GetBytes(xml);
        using var cand = new CandidateXmlReader(new MemoryStream(bytes), fourthEdition: false);
        using var byteReader = new XmlByteReader(bytes, xmlEdition: Xml10Edition.Fifth);
        var expected = ReadEvents(cand);
        var actual = ReadEvents(byteReader);
        Assert.Equal(expected, actual);

        string? deserialized = S.Deserialize<string>(Utf8.GetBytes("<String>&#x1F600;&#128512;</String>"), new XmlSerializerOptions());
        Assert.Equal("\U0001F600\U0001F600", deserialized);
    }

    [Fact]
    public void Byte_reader_handles_large_attribute_lists_and_duplicate_detection_across_hash_upgrade()
    {
        // >8 attributes triggers pairwise -> HashSet upgrade for both lexical and expanded duplicate detection,
        // and consecutive elements verify reusable buffer clearing.
        var ok = new StringBuilder("<r>");
        ok.Append("<a");
        for (int i = 0; i < 12; i++) ok.Append(System.Globalization.CultureInfo.InvariantCulture, $" k{i}=\"v{i}\"");
        ok.Append("/><b");
        for (int i = 0; i < 10; i++) ok.Append(System.Globalization.CultureInfo.InvariantCulture, $" m{i}=\"w{i}\"");
        ok.Append("/></r>");

        byte[] okBytes = Utf8.GetBytes(ok.ToString());
        using (var cand = new CandidateXmlReader(new MemoryStream(okBytes), fourthEdition: false))
        using (var byteReader = new XmlByteReader(okBytes, xmlEdition: Xml10Edition.Fifth))
        {
            Assert.Equal(ReadEvents(cand), ReadEvents(byteReader));
        }

        // Lexical duplicate after >8 attributes
        var dupLex = new StringBuilder("<r");
        for (int i = 0; i < 10; i++) dupLex.Append(System.Globalization.CultureInfo.InvariantCulture, $" k{i}=\"v{i}\"");
        dupLex.Append(" k2=\"dup\"/>");
        using (var r = new XmlByteReader(Utf8.GetBytes(dupLex.ToString())))
        {
            var ex = Assert.Throws<ParserFailure>(() => r.Read());
            Assert.Contains("Duplicate attribute", ex.RawMessage);
        }

        // Expanded namespace duplicate after >8 attributes
        var dupExp = new StringBuilder("<r xmlns:p=\"urn:same\" xmlns:q=\"urn:same\"");
        for (int i = 0; i < 8; i++) dupExp.Append(System.Globalization.CultureInfo.InvariantCulture, $" k{i}=\"v{i}\"");
        dupExp.Append(" p:x=\"1\" q:x=\"2\"/>");
        using (var r = new XmlByteReader(Utf8.GetBytes(dupExp.ToString())))
        {
            var ex = Assert.Throws<ParserFailure>(() => r.Read());
            Assert.Contains("Duplicate expanded attribute", ex.RawMessage);
        }

        // Exact 8 -> 9 upgrade boundary: duplicate on the exact 9th attribute (rawAttrs.Count == 8)
        var dupAt9 = new StringBuilder("<r");
        for (int i = 0; i < 8; i++) dupAt9.Append(System.Globalization.CultureInfo.InvariantCulture, $" k{i}=\"v{i}\"");
        dupAt9.Append(" k3=\"dup\"/>");
        using (var r = new XmlByteReader(Utf8.GetBytes(dupAt9.ToString())))
        {
            var ex = Assert.Throws<ParserFailure>(() => r.Read());
            Assert.Contains("Duplicate attribute", ex.RawMessage);
        }

        // Exact 8-attribute pairwise boundary (duplicate on 8th attribute)
        var dupAt8 = new StringBuilder("<r");
        for (int i = 0; i < 7; i++) dupAt8.Append(System.Globalization.CultureInfo.InvariantCulture, $" k{i}=\"v{i}\"");
        dupAt8.Append(" k0=\"dup\"/>");
        using (var r = new XmlByteReader(Utf8.GetBytes(dupAt8.ToString())))
        {
            var ex = Assert.Throws<ParserFailure>(() => r.Read());
            Assert.Contains("Duplicate attribute", ex.RawMessage);
        }

        // Consecutive attributed elements where first declares xmlns:p and second has attributes without xmlns:p
        byte[] consecNs = Utf8.GetBytes("<r><a xmlns:p=\"urn:p\" p:x=\"1\"/><b y=\"2\"/></r>");
        using (var cand = new CandidateXmlReader(new MemoryStream(consecNs), fourthEdition: false))
        using (var byteReader = new XmlByteReader(consecNs, xmlEdition: Xml10Edition.Fifth))
        {
            Assert.Equal(ReadEvents(cand), ReadEvents(byteReader));
        }
    }

    [Fact]
    public void Byte_reader_long_names_end_element_prefix_atomization_and_no_invalid_name_interning()
    {
        // Exercise pooled AddUtf8 (>128 bytes) for both ASCII and non-ASCII names, plus EndElement Name/Prefix atomization.
        string longAscii = "a" + new string('b', 140);
        string longUnicode = "Ω" + new string('α', 80); // >160 UTF-8 bytes
        string xml = $"<r xmlns:p=\"urn:p\"><{longAscii}><p:{longUnicode}>ok</p:{longUnicode}></{longAscii}></r>";
        byte[] bytes = Utf8.GetBytes(xml);
        using var cand = new CandidateXmlReader(new MemoryStream(bytes), fourthEdition: false);
        using var br = new XmlByteReader(bytes, xmlEdition: Xml10Edition.Fifth);
        while (cand.Read())
        {
            Assert.True(br.Read());
            Assert.Equal(cand.NodeType, br.NodeType);
            Assert.Equal(cand.Name, br.Name);
            Assert.Equal(cand.LocalName, br.LocalName);
            Assert.Equal(cand.Prefix, br.Prefix);
            Assert.Equal(cand.NamespaceURI, br.NamespaceURI);
            if (br.NodeType is CoreXmlNodeType.Element or CoreXmlNodeType.EndElement)
            {
                Assert.Same(br.Name, br.NameTable.Get(br.Name));
                Assert.Same(br.LocalName, br.NameTable.Get(br.LocalName));
                Assert.Same(br.Prefix, br.NameTable.Get(br.Prefix));
            }
        }
        Assert.False(br.Read());

        // Invalid names must not be interned into NameTable before validation rejects them.
        using var invalidReader = new XmlByteReader(Utf8.GetBytes("<1bad/>"));
        Assert.Throws<XmlByteReaderFallbackException>(() => invalidReader.Read());
        Assert.Null(invalidReader.NameTable.Get("1bad"));
    }

    private sealed class TrackedPayload { public int Value { get; set; } }
    private sealed class TrackedResolver(Func<Type, XmlTypeInfo?> f) : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type t) => f(t); }
    private sealed class CountingConverter : XmlConverter<int>
    {
        public int Reads;
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options)
        {
            Reads++;
            return XmlConvert.ToInt32(reader.ReadElementContentAsString());
        }
        public override void Write(CoreXmlWriter writer, int value, XmlSerializerOptions options) =>
            writer.WriteString(XmlConvert.ToString(value));
    }
}
