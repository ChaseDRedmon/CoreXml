using System.Text;
using CoreXml.Internal.Reader;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using XmlConformance;
using static CoreXml.Tests.OwnedReaderFailureAssertions;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Differential test (issue #284): the synchronous byte reader must produce the same
// element/attribute/text event stream as Utf16ConformanceXmlReader across XML 1.0 Fourth and
// Fifth Editions for well-formed, DTD-free XML. Utf16ConformanceXmlReader is the oracle.
public sealed class XmlByteReaderDifferentialTests
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    [TestCase(Xml10Edition.Fourth)]
    [TestCase(Xml10Edition.Fifth)]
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
            using var candidate = new Utf16ConformanceXmlReader(new MemoryStream(bytes), bufferSize: 7, fourthEdition: fourthEdition);
            using var byteReader = new Utf8CoreXmlReader(bytes, xmlEdition: edition);

            List<string>? candEvents = null; Exception? candErr = null;
            try { candEvents = ReadEvents(candidate); } catch (Exception e) { candErr = e; }
            List<string>? byteEvents = null; Exception? byteErr = null;
            try { byteEvents = ReadEvents(byteReader); } catch (Exception e) { byteErr = e; }

            string repro = $"edition={edition}, xml={xml}";
            (candErr is null).ShouldBeTrue(repro + ", candidate threw: " + candErr);
            (byteErr is null).ShouldBeTrue(repro + ", byte reader threw: " + byteErr);
            candEvents!.SequenceEqual(byteEvents!, StringComparer.Ordinal).ShouldBeTrue(repro + "\nexpected=" + string.Join("\n", candEvents!) +
                "\nactual=" + string.Join("\n", byteEvents!));
            byteReader.EOF.ShouldBe(candidate.EOF);
            byteReader.ReadState.ShouldBe(candidate.ReadState);
        }
    }

    [Test]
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

            // Fifth Edition: Utf8CoreXmlReader succeeds and matches Utf16ConformanceXmlReader.
            using var candFifth = new Utf16ConformanceXmlReader(new MemoryStream(bytes), fourthEdition: false);
            using var byteFifth = new Utf8CoreXmlReader(bytes, xmlEdition: Xml10Edition.Fifth);
            ReadEvents(candFifth).SequenceEqual(ReadEvents(byteFifth), StringComparer.Ordinal).ShouldBeTrue($"Fifth failed on {xml}");

            // Fourth Edition: Utf8CoreXmlReader falls back, Utf16ConformanceXmlReader rejects.
            using var candFourth = new Utf16ConformanceXmlReader(new MemoryStream(bytes), fourthEdition: true);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => ReadEvents(candFourth));
            using var byteFourth = new Utf8CoreXmlReader(bytes, xmlEdition: Xml10Edition.Fourth);
            bool fellBack = false;
            try { while (byteFourth.Read()) { } }
            catch (Utf8CoreXmlReaderFallbackException) { fellBack = true; }
            fellBack.ShouldBeTrue($"Expected Fourth Edition fallback for: {xml}");
        }
    }

    [Test]
    public void Byte_reader_falls_back_on_entity_reference()
    {
        string xml = "<r>&missing;</r>";
        byte[] bytes = Utf8.GetBytes(xml);
        var reader = new Utf8CoreXmlReader(bytes);
        reader.ReadState.ShouldBe(CoreXmlReadState.Initial);
        reader.EOF.ShouldBeFalse();
        reader.Read().ShouldBeTrue("First read should succeed (root element).");
        reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
        ShouldlyTestExtensions.ShouldThrowExact<Utf8CoreXmlReaderFallbackException>(() => reader.Read());
        reader.RequiresFallback.ShouldBeTrue("RequiresFallback must be set after an entity reference.");
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        reader.Read().ShouldBeFalse();
    }
    [TestCase(Xml10Edition.Fourth)]
    [TestCase(Xml10Edition.Fifth)]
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
            using var candidate = new Utf16ConformanceXmlReader(new MemoryStream(bytes), bufferSize: 7, fourthEdition: fourthEdition);
            using var byteReader = new Utf8CoreXmlReader(bytes, xmlEdition: edition);
            string repro = $"edition={edition}, xml={xml}";
            var expected = ReadAttributeSignature(candidate);
            var actual = ReadAttributeSignature(byteReader);
            expected.SequenceEqual(actual, StringComparer.Ordinal).ShouldBeTrue(repro + "\nexpected=\n" + string.Join("\n", expected) + "\nactual=\n" + string.Join("\n", actual));
        }
    }

    [Test]
    public void Byte_reader_namespace_and_chunk_api_match_candidate()
    {
        string xml = "<r xmlns='urn:d' xmlns:p='urn:p' xml:lang='fr' xml:space='default'><p:child a='hello'>abcdef</p:child><empty xmlns:q='urn:q'/></r>";
        byte[] bytes = Utf8.GetBytes(xml);
        using var cand = new Utf16ConformanceXmlReader(new MemoryStream(bytes), fourthEdition: true);
        using var byteReader = new Utf8CoreXmlReader(bytes, xmlEdition: Xml10Edition.Fourth);

        while (cand.Read())
        {
            byteReader.Read().ShouldBeTrue();
            byteReader.NodeType.ShouldBe(cand.NodeType);
            byteReader.Depth.ShouldBe(cand.Depth);
            byteReader.XmlLang.ShouldBe(cand.XmlLang);
            byteReader.XmlSpace.ShouldBe(cand.XmlSpace);
            byteReader.LookupNamespace("").ShouldBe(cand.LookupNamespace(""));
            byteReader.LookupNamespace("p").ShouldBe(cand.LookupNamespace("p"));
            byteReader.LookupNamespace("q").ShouldBe(cand.LookupNamespace("q"));
            byteReader.LookupPrefix("urn:p").ShouldBe(cand.LookupPrefix("urn:p"));
            byteReader.GetNamespacesInScope(CoreXmlNamespaceScope.ExcludeXml).OrderBy(k => k.Key, StringComparer.Ordinal).ShouldBe(                cand.GetNamespacesInScope(CoreXmlNamespaceScope.ExcludeXml).OrderBy(k => k.Key, StringComparer.Ordinal));
            if (cand.NodeType == CoreXmlNodeType.Text)
            {
                char[] bufC = new char[2], bufB = new char[2];
                byteReader.ReadValueChunk(bufB, 0, 2).ShouldBe(cand.ReadValueChunk(bufC, 0, 2));
                bufB.ShouldBe(bufC);
                byteReader.Value.ShouldBe(cand.Value);
            }
            if (cand.NodeType == CoreXmlNodeType.Element && cand.MoveToAttribute("a"))
            {
                byteReader.MoveToAttribute("a").ShouldBeTrue();
                byteReader.Depth.ShouldBe(cand.Depth);
                cand.ReadAttributeValue().ShouldBeTrue();
                byteReader.ReadAttributeValue().ShouldBeTrue();
                byteReader.NodeType.ShouldBe(cand.NodeType);
                byteReader.Depth.ShouldBe(cand.Depth);
                byteReader.Value.ShouldBe(cand.Value);
                cand.MoveToElement().ShouldBeTrue();
                byteReader.MoveToElement().ShouldBeTrue();
            }
        }
        byteReader.Read().ShouldBeFalse();
        byteReader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
        byteReader.EOF.ShouldBeTrue();
    }

    [Test]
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
            using var byteReader = new Utf8CoreXmlReader(bytes);
            bool rejected = false;
            try { while (byteReader.Read()) { } }
            catch (Utf8CoreXmlReaderFallbackException) { rejected = true; }
            catch (ParserFailure) { rejected = true; }
            rejected.ShouldBeTrue("Expected the byte reader to reject or fall back for: " + xml);
        }
    }

    [Test]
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
            using var byteReader = new Utf8CoreXmlReader(bytes);
            bool fellBack = false;
            try { while (byteReader.Read()) { } }
            catch (Utf8CoreXmlReaderFallbackException) { fellBack = true; }
            fellBack.ShouldBeTrue("Expected the byte reader to fall back for: " + xml);
        }
    }

    [Test]
    public void Byte_reader_enforces_depth_and_character_limits_and_deserialize_preserves_parser_failure()
    {
        byte[] deep = "<Array><Item><Item>1</Item></Item></Array>"u8.ToArray();
        using (var reader = new Utf8CoreXmlReader(deep, maxDepth: 2))
        {
            reader.Read().ShouldBeTrue();
            reader.Read().ShouldBeTrue();
            var failure = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read());
            failure.Code.ShouldBe(ParserErrorCode.ElementNestingLimit);
        }
        AssertParserFailure(
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(deep, typeof(int[][]), new XmlSerializerOptions { MaxDepth = 2 })),
            ParserErrorCode.ElementNestingLimit,
            "XML element nesting limit exceeded.");

        byte[] multiByte = Utf8.GetBytes("<String>Ω😀</String>"); // 19 UTF-8 bytes, 20 UTF-16 chars? Wait: <String> (8) + Ω (1 char, 2 bytes) + 😀 (2 chars, 4 bytes) + </String> (9) = 20 chars, 23 bytes!
        "<String>Ω😀</String>".Length.ShouldBe(20);
        multiByte.Length.ShouldBe(23);
        S.Deserialize<string>(multiByte, new XmlSerializerOptions { MaxCharactersInDocument = 20 }).ShouldBe("Ω😀");
        AssertParserFailure(
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(multiByte, new XmlSerializerOptions { MaxCharactersInDocument = 19 })),
            ParserErrorCode.DocumentLimit,
            "XML document character limit exceeded.");
    }

    [Test]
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
            r1.Value.ShouldBe(42);
            (trace).ToArray().ShouldBe((new[] { "ctor", "deserializing", "set", "deserialized" }).ToArray());

            trace.Clear();
            var r2 = (TrackedPayload)S.Deserialize(payload.AsSpan(), typeof(TrackedPayload), options)!;
            r2.Value.ShouldBe(42);
            (trace).ToArray().ShouldBe((new[] { "ctor", "deserializing", "set", "deserialized" }).ToArray());

            trace.Clear();
            var r3 = S.Deserialize(payload.AsSpan(), options, info)!;
            r3.Value.ShouldBe(42);
            (trace).ToArray().ShouldBe((new[] { "ctor", "deserializing", "set", "deserialized" }).ToArray());

            trace.Clear();
            var r4 = (TrackedPayload)S.Deserialize(payload.AsSpan(), options, (XmlTypeInfo)info)!;
            r4.Value.ShouldBe(42);
            (trace).ToArray().ShouldBe((new[] { "ctor", "deserializing", "set", "deserialized" }).ToArray());
        }

        // Pre-root DTD denial runs zero model callbacks.
        trace.Clear();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<TrackedPayload>("<!DOCTYPE TrackedPayload><TrackedPayload/>"u8,
            new XmlSerializerOptions { TypeInfoResolver = options.TypeInfoResolver, AllowDtd = false }));
        trace.ShouldBeEmpty();

        // Post-root/late errors: ByteReaderEligible runs 0 callbacks; Utf16ConformanceXmlReader fallback runs at most once.
        trace.Clear();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<TrackedPayload>(postRootInvalidBytes.AsSpan(), options));
        (trace).ToArray().ShouldBe((new[] { "ctor", "deserializing", "set" }).ToArray());

        trace.Clear();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<TrackedPayload>(preRootInvalidBytes.AsSpan(), options));
        (trace).ToArray().ShouldBe((new[] { "ctor", "deserializing" }).ToArray());

        // Converter Read runs exactly once even when fallback happens (e.g. xml:space='preserve').
        var conv = new CountingConverter();
        var convOptions = new XmlSerializerOptions { Converters = { conv } };
        S.Deserialize<int>("<Int32 xml:space='preserve'>7</Int32>"u8, convOptions).ShouldBe(7);
        conv.Reads.ShouldBe(1);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<int>("<!DOCTYPE Int32><Int32>7</Int32>"u8, convOptions));
        conv.Reads.ShouldBe(1);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<int>("<Int32>7</Int32><bad/>"u8, convOptions));
        conv.Reads.ShouldBe(2);
    }

    [CorpusFact, Category("Corpus")]
    public void Byte_reader_matches_candidate_on_w3c_corpus_subset()
    {
        string root = CorpusRepository.CorpusRoot;
        string manifest = Path.Combine(root, "xmlconf.xml");
        File.Exists(manifest).ShouldBeTrue($"Missing corpus manifest: {manifest}");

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
                using (var candidate = new Utf16ConformanceXmlReader(new MemoryStream(bytes), allowDtd: false, strictUtf8Utf16: true, fourthEdition: fourth))
                {
                    try { candEvents = ReadEvents(candidate); } catch (Exception e) { candErr = e; }
                }

                bool byteRejected = false;
                List<string>? byteEvents = null; Exception? byteErr = null;
                try
                {
                    using var byteReader = new Utf8CoreXmlReader(bytes, xmlEdition: edition);
                    byteEvents = ReadEvents(byteReader);
                }
                catch (Utf8CoreXmlReaderFallbackException) { byteRejected = true; }
                catch (ParserFailure) { byteRejected = true; }
                catch (Exception e) { byteErr = e; }

                (byteErr is null).ShouldBeTrue($"{label} ({edition}) unexpected exception: {byteErr}");
                if (candErr is not null)
                {
                    byteRejected.ShouldBeTrue($"{label} ({edition}) byte reader accepted input that candidate rejected with: {candErr.Message}");
                    fellBackOrRejected++;
                    return;
                }
                if (byteRejected)
                {
                    fellBackOrRejected++;
                    return;
                }
                candEvents!.SequenceEqual(byteEvents!, StringComparer.Ordinal).ShouldBeTrue(                    $"{label} ({edition})\nexpected={string.Join("\n", candEvents!)}\nactual={string.Join("\n", byteEvents!)}");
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
        (compared >= 50).ShouldBeTrue($"Expected >= 50 W3C corpus documents to compare cleanly, got {compared}.");
        (fellBackOrRejected > 0).ShouldBeTrue("Expected DTD-bearing or malformed W3C corpus documents to fall back or reject.");
    }

    [Category("Corpus")]
    [TestCase(Xml10Edition.Fourth)]
    [TestCase(Xml10Edition.Fifth)]
    public void Byte_reader_and_span_deserialize_match_candidate_on_w3c_corpus_fourth_and_fifth_editions(Xml10Edition edition)
    {
        bool fourth = edition == Xml10Edition.Fourth;
        string root = CorpusRepository.CorpusRoot;
        string manifest = Path.Combine(root, "xmlconf.xml");
        File.Exists(manifest).ShouldBeTrue($"Missing corpus manifest: {manifest}");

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
            using (var candidate = new Utf16ConformanceXmlReader(new MemoryStream(bytes), allowDtd: false,
                elementDepthLimit: 1024, strictUtf8Utf16: true, fourthEdition: fourth))
            {
                try { candEvents = ReadEvents(candidate); } catch (Exception e) { candErr = e; }
            }

            bool byteRejected = false;
            List<string>? byteEvents = null;
            Exception? byteErr = null;
            try
            {
                using var byteReader = new Utf8CoreXmlReader(bytes, maxDepth: 1024, xmlEdition: edition);
                byteEvents = ReadEvents(byteReader);
            }
            catch (Utf8CoreXmlReaderFallbackException) { byteRejected = true; }
            catch (ParserFailure) { byteRejected = true; }
            catch (Exception e) { byteErr = e; }

            (byteErr is null).ShouldBeTrue($"{id} ({edition}) unexpected exception: {byteErr}");
            if (candErr is not null)
            {
                byteRejected.ShouldBeTrue($"{id} ({edition}) byte reader accepted input that candidate rejected with: {candErr.Message}");
                fellBackOrRejected++;
            }
            else if (byteRejected)
            {
                fellBackOrRejected++;
            }
            else
            {
                candEvents!.SequenceEqual(byteEvents!, StringComparer.Ordinal).ShouldBeTrue(                    $"{id} ({edition})\nexpected={string.Join("\n", candEvents!)}\nactual={string.Join("\n", byteEvents!)}");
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
                spanDeserErr.ShouldNotBeNull();
                spanDeserErr.ShouldBeAssignableTo<XmlProcessingException>();
                spanDeserErr.ShouldBeOfType<XmlProcessingException>();
            }
            else
            {
                spanDeserErr.ShouldBeNull();
                spanVal.ShouldBe(streamVal);
            }
        }

        selected.ShouldBe(fourth ? 1652 : 1718);
        (compared >= 50).ShouldBeTrue($"Expected >= 50 {edition} corpus docs to compare cleanly, got {compared}.");
        (fellBackOrRejected > 0).ShouldBeTrue($"Expected {edition} fallback/reject docs.");
    }

    [Test]
    public void Options_interaction_parity_limits_encodings_and_dtd()
    {
        byte[] multiByte = Utf8.GetBytes("<String>Ω😀</String>");
        S.Deserialize<string>(multiByte, new XmlSerializerOptions { MaxCharactersInDocument = 20 }).ShouldBe("Ω😀");
        AssertParserFailure(
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(multiByte, new XmlSerializerOptions { MaxCharactersInDocument = 19 })),
            ParserErrorCode.DocumentLimit,
            "XML document character limit exceeded.");

        byte[] withBom = [0xEF, 0xBB, 0xBF, .. "<String>ab</String>"u8];
        "<String>ab</String>".Length.ShouldBe(19);
        S.Deserialize<string>(withBom, new XmlSerializerOptions { MaxCharactersInDocument = 19 }).ShouldBe("ab");
        AssertParserFailure(
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(withBom, new XmlSerializerOptions { MaxCharactersInDocument = 18 })),
            ParserErrorCode.DocumentLimit,
            "XML document character limit exceeded.");

        byte[] withCrLf = "<String>a\r\nb</String>"u8.ToArray();
        "<String>a\r\nb</String>".Length.ShouldBe(21);
        S.Deserialize<string>(withCrLf, new XmlSerializerOptions { MaxCharactersInDocument = 21 }).ShouldBe("a\nb");
        AssertParserFailure(
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(withCrLf, new XmlSerializerOptions { MaxCharactersInDocument = 20 })),
            ParserErrorCode.DocumentLimit,
            "XML document character limit exceeded.");

        S.Deserialize<int>("<Int32>42</Int32>"u8, new XmlSerializerOptions { MaxDepth = 1 }).ShouldBe(42);
        S.Deserialize<int>("<!--c--><?pi d?><Int32 a='1'>42</Int32>"u8, new XmlSerializerOptions { MaxDepth = 1 }).ShouldBe(42);
        (S.Deserialize<int[]>("<Array/>"u8, new XmlSerializerOptions { MaxDepth = 1 })!).ShouldBeEmpty();
        S.Deserialize<int[]>("<Array><Item>1</Item></Array>"u8, new XmlSerializerOptions { MaxDepth = 2 }).ShouldBe(new[] { 1 });
        S.Deserialize<int[][]>("<Array><Item/></Array>"u8, new XmlSerializerOptions { MaxDepth = 2 })![0].ShouldBeEmpty();
        AssertParserFailure(
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<int[]>("<Array><Item>1</Item></Array>"u8, new XmlSerializerOptions { MaxDepth = 1 })),
            ParserErrorCode.ElementNestingLimit,
            "XML element nesting limit exceeded.");
        AssertParserFailure(
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<int[][]>("<Array><Item><Item/></Item></Array>"u8, new XmlSerializerOptions { MaxDepth = 2 })),
            ParserErrorCode.ElementNestingLimit,
            "XML element nesting limit exceeded.");

        byte[] dtdXml = "<!DOCTYPE Int32 [<!ENTITY v '42'>]><Int32>&v;</Int32>"u8.ToArray();
        S.Deserialize<int>(dtdXml, new XmlSerializerOptions { AllowDtd = true }).ShouldBe(42);
        AssertParserFailure(
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<int>(dtdXml, new XmlSerializerOptions { AllowDtd = false })),
            ParserErrorCode.DtdProhibited,
            "DTD processing is prohibited.");

        S.Deserialize<int>("<Int32>42</Int32>"u8, new XmlSerializerOptions { AllowDtd = true }).ShouldBe(42);

        byte[] latin1Ascii = "<?xml version='1.0' encoding='ISO-8859-1'?><String>cafe</String>"u8.ToArray();
        byte[] latin1NonAscii = [.. "<?xml version='1.0' encoding='ISO-8859-1'?><String>caf"u8, 0xE9, .. "</String>"u8];
        byte[] win1252Euro = [.. "<?xml version='1.0' encoding='windows-1252'?><String>"u8, 0x80, .. "</String>"u8];

        S.Deserialize<string>(latin1Ascii, new XmlSerializerOptions { AllowLatin1AndWindows1252 = true }).ShouldBe("cafe");
        S.Deserialize<string>(latin1NonAscii, new XmlSerializerOptions { AllowLatin1AndWindows1252 = true }).ShouldBe("café");
        S.Deserialize<string>(win1252Euro, new XmlSerializerOptions { AllowLatin1AndWindows1252 = true }).ShouldBe("€");

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(latin1Ascii, new XmlSerializerOptions { AllowLatin1AndWindows1252 = false }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(latin1NonAscii, new XmlSerializerOptions { AllowLatin1AndWindows1252 = false }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(win1252Euro, new XmlSerializerOptions { AllowLatin1AndWindows1252 = false }));

        byte[] withTrivia = "  \r\n<!--lead--><?pi a?>  <String xml:space='default'><!--in-->hello<?p?>world</String>  <!--trail--> "u8.ToArray();
        S.Deserialize<string>(withTrivia).ShouldBe("helloworld");
        byte[] withPreserve = "<String xml:space='preserve'>  a  </String>"u8.ToArray();
        S.Deserialize<string>(withPreserve).ShouldBe("  a  ");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>("<String xml:space='invalid'>a</String>"u8));
    }

    [Test]
    public void Namespace_scope_lookup_unbinding_and_duplicate_expanded_attribute_parity()
    {
        string xml = "<r xmlns='urn:root' xmlns:a='urn:a' xmlns:b='urn:a' k='plain' a:x='1'>" +
                     "<c xmlns='' xmlns:a='urn:a2' m='2' a:x='3'/>" +
                     "<d xmlns:xml='http://www.w3.org/XML/1998/namespace' xml:lang='de'/>" +
                     "</r>";
        byte[] bytes = Utf8.GetBytes(xml);
        using var cand = new Utf16ConformanceXmlReader(new MemoryStream(bytes), fourthEdition: true);
        using var br = new Utf8CoreXmlReader(bytes, xmlEdition: Xml10Edition.Fourth);

        while (cand.Read())
        {
            br.Read().ShouldBeTrue();
            br.NodeType.ShouldBe(cand.NodeType);
            br.LocalName.ShouldBe(cand.LocalName);
            br.NamespaceURI.ShouldBe(cand.NamespaceURI);
            br.LookupNamespace("").ShouldBe(cand.LookupNamespace(""));
            br.LookupNamespace("a").ShouldBe(cand.LookupNamespace("a"));
            br.LookupNamespace("xml").ShouldBe(cand.LookupNamespace("xml"));
            br.LookupNamespace("xmlns").ShouldBe(cand.LookupNamespace("xmlns"));
            br.LookupPrefix("urn:root").ShouldBe(cand.LookupPrefix("urn:root"));
            br.LookupPrefix("urn:a").ShouldBe(cand.LookupPrefix("urn:a"));
            br.LookupPrefix("urn:a2").ShouldBe(cand.LookupPrefix("urn:a2"));
            br.LookupPrefix("").ShouldBe(cand.LookupPrefix(""));
            foreach (var scope in new[] { CoreXmlNamespaceScope.All, CoreXmlNamespaceScope.ExcludeXml, CoreXmlNamespaceScope.Local })
            {
                br.GetNamespacesInScope(scope).OrderBy(kv => kv.Key, StringComparer.Ordinal).ShouldBe(                    cand.GetNamespacesInScope(scope).OrderBy(kv => kv.Key, StringComparer.Ordinal));
            }
            if (cand.NodeType == CoreXmlNodeType.Element && cand.MoveToFirstAttribute())
            {
                br.MoveToFirstAttribute().ShouldBeTrue();
                do
                {
                    br.Name.ShouldBe(cand.Name);
                    br.LocalName.ShouldBe(cand.LocalName);
                    br.Prefix.ShouldBe(cand.Prefix);
                    br.NamespaceURI.ShouldBe(cand.NamespaceURI);
                    br.Value.ShouldBe(cand.Value);
                } while (cand.MoveToNextAttribute() && br.MoveToNextAttribute());
                br.MoveToNextAttribute().ShouldBeFalse();
                cand.MoveToElement();
                br.MoveToElement();
            }
        }
        br.Read().ShouldBeFalse();

        byte[] dupExpanded = "<r xmlns:a='urn:x' xmlns:b='urn:x' a:k='1' b:k='2'/>"u8.ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<int>(dupExpanded));
        using (var brDup = new Utf8CoreXmlReader(dupExpanded))
        {
            var err = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => brDup.Read());
            err.Code.ShouldBe(ParserErrorCode.MalformedDocument);
        }

        byte[] prefixUnbind = "<r xmlns:a='urn:x'><c xmlns:a=''/></r>"u8.ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<int>(prefixUnbind));
    }

    [Test]
    public void ReadValueChunk_and_Value_on_attribute_match_candidate()
    {
        byte[] bytes = "<r a='hello'/>"u8.ToArray();
        using var cand = new Utf16ConformanceXmlReader(new MemoryStream(bytes));
        using var br = new Utf8CoreXmlReader(bytes);

        cand.Read().ShouldBeTrue();
        br.Read().ShouldBeTrue();
        cand.MoveToFirstAttribute().ShouldBeTrue();
        br.MoveToFirstAttribute().ShouldBeTrue();

        char[] bufC = new char[2], bufB = new char[2];
        br.ReadValueChunk(bufB, 0, 2).ShouldBe(cand.ReadValueChunk(bufC, 0, 2));
        bufB.ShouldBe(bufC);
        br.Value.ShouldBe(cand.Value);
        cand.GetAttribute("a").ShouldBe("hello");
        br.GetAttribute("a").ShouldBe(cand.GetAttribute("a"));
        cand.ReadAttributeValue().ShouldBeTrue();
        br.ReadAttributeValue().ShouldBeTrue();
        br.Value.ShouldBe(cand.Value);
    }

    [Test]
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
            using var reader = new Utf8CoreXmlReader(Utf8.GetBytes(xml));
            ShouldlyTestExtensions.ShouldThrowExact<Utf8CoreXmlReaderFallbackException>(() => { while (reader.Read()) { } });
            reader.RequiresFallback.ShouldBeTrue($"Expected RequiresFallback=true for: {xml}");
            reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        }
    }

    [Test]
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
            var err = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(payload));
            err.ShouldBeOfType<XmlProcessingException>();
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
            var err = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(Utf8.GetBytes(xml)));
            err.ShouldBeOfType<XmlProcessingException>();
        }
        S.Deserialize<string>("<String>]]]</String>"u8).ShouldBe("]]]");
        S.Deserialize<string>("<String>a]]&gt;b</String>"u8).ShouldBe("a]]>b");
        S.Deserialize<string>("<String>a]]&#x3E;b</String>"u8).ShouldBe("a]]>b");
        S.Deserialize<string>("<String>&#000000000000000000065;</String>"u8).ShouldBe("A");
        S.Deserialize<string>("<String>&#38;lt;</String>"u8).ShouldBe("&lt;");
        S.Deserialize<string>("<String>&#xD7FF;&#xE000;&#xFFFD;&#x10FFFF;</String>"u8).ShouldBe("\uD7FF\uE000\uFFFD\U0010FFFF");

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(ReadOnlySpan<byte>.Empty));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(new byte[] { 0xEF, 0xBB, 0xBF }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(new byte[] { 0xFF, 0xFE }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(new byte[] { 0xFE, 0xFF }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(new byte[] { 0xFF, 0xFE, 0x00, 0x00 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(new byte[] { 0x00, 0x00, 0xFE, 0xFF }));

        byte[] utf16LeNoBom = Encoding.Unicode.GetBytes("<?xml version='1.0' encoding='utf-16le'?><String>hi</String>");
        byte[] utf16BeNoBom = Encoding.BigEndianUnicode.GetBytes("<?xml version='1.0' encoding='utf-16be'?><String>hi</String>");
        S.Deserialize<string>(utf16LeNoBom).ShouldBe("hi");
        S.Deserialize<string>(utf16BeNoBom).ShouldBe("hi");

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<int>("<Int32>1</Int32><x/>"u8));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<int>("<Int32>1</Int32>text"u8));
        S.Deserialize<int>("<Int32>1</Int32><!--c--><?pi d?>  \r\n "u8).ShouldBe(1);

        var chunkOpts = new XmlSerializerOptions { Converters = { new SingleCharChunkConverter() } };
        var chunkErr = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(Utf8.GetBytes("<String>😀</String>"), chunkOpts));
        chunkErr.InnerException.ShouldBeOfType<ParserFailure>();
    }

    [Test]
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
            using var cand = new Utf16ConformanceXmlReader(new MemoryStream(bytes), fourthEdition: fourth);
            if (expectedValid)
            {
                var expectedEvents = ReadEvents(cand);
                using var br = new Utf8CoreXmlReader(bytes, xmlEdition: edition);
                try
                {
                    expectedEvents.SequenceEqual(ReadEvents(br), StringComparer.Ordinal).ShouldBeTrue($"{edition} mismatch on {xml}");
                }
                catch (Utf8CoreXmlReaderFallbackException) when (xml.Contains("version='1.1'", StringComparison.Ordinal))
                {
                    // Fifth Edition accepts version='1.1' via Utf16ConformanceXmlReader fallback; span Deserialize must succeed too.
                    S.Deserialize<string>(Utf8.GetBytes("<?xml version='1.1'?><String/>"),
                        new XmlSerializerOptions { XmlEdition = edition }).ShouldBe("");
                }
            }
            else
            {
                ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => ReadEvents(cand));
                using var br = new Utf8CoreXmlReader(bytes, xmlEdition: edition);
                bool rejected = false;
                try { while (br.Read()) { } }
                catch (Utf8CoreXmlReaderFallbackException) { rejected = true; }
                catch (ParserFailure) { rejected = true; }
                rejected.ShouldBeTrue($"{edition} false accept on {xml}");
            }
        }
    }

    [Test]
    public void Subtree_inner_outer_xml_and_line_info_match_candidate()
    {
        string xml = "<r a='1'>\n  <c b='2'>hi</c>\n</r>";
        byte[] bytes = Utf8.GetBytes(xml);
        using var cand = new Utf16ConformanceXmlReader(new MemoryStream(bytes));
        using var br = new Utf8CoreXmlReader(bytes);

        br.HasLineInfo().ShouldBe(cand.HasLineInfo());
        br.LineNumber.ShouldBe(cand.LineNumber);
        br.LinePosition.ShouldBe(cand.LinePosition);

        while (cand.Read())
        {
            br.Read().ShouldBeTrue();
            br.HasLineInfo().ShouldBe(cand.HasLineInfo());
            br.LineNumber.ShouldBe(cand.LineNumber);
            br.LinePosition.ShouldBe(cand.LinePosition);
            if (cand.NodeType == CoreXmlNodeType.Element && string.Equals(cand.LocalName, "c", StringComparison.Ordinal))
            {
                br.ReadInnerXml().ShouldBe(cand.ReadInnerXml());
            }
        }
        br.Read().ShouldBeFalse();
        br.HasLineInfo().ShouldBe(cand.HasLineInfo());
        br.LineNumber.ShouldBe(cand.LineNumber);
        br.LinePosition.ShouldBe(cand.LinePosition);

        // ReadOuterXml parity on fresh readers
        using var cand2 = new Utf16ConformanceXmlReader(new MemoryStream(bytes));
        using var br2 = new Utf8CoreXmlReader(bytes);
        cand2.Read().ShouldBeTrue();
        br2.Read().ShouldBeTrue();
        br2.ReadOuterXml().ShouldBe(cand2.ReadOuterXml());
    }

    [Test]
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
                    S.Deserialize<int>(fast.AsSpan(), options).ShouldBe(123);
                    break;
                case 1:
                    S.Deserialize<int>(dtd.AsSpan(), options).ShouldBe(456);
                    break;
                default:
                    ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<int>(bad.AsSpan(), options));
                    break;
            }
        });
    }

    [Test]
    public void Single_char_chunk_converter_stream_wraps_parser_failure_in_xml_processing_exception()
    {
        var chunkOpts = new XmlSerializerOptions { Converters = { new SingleCharChunkConverter() } };
        using var ms = new MemoryStream(Utf8.GetBytes("<String>😀</String>"));
        var streamErr = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(ms, chunkOpts));
        streamErr.ShouldBeOfType<XmlProcessingException>();
        streamErr.InnerException.ShouldBeOfType<ParserFailure>();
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

    [Test]
    public void Byte_reader_decodes_astral_character_references_and_large_escaped_text_matching_candidate()
    {
        // Regression for astral char refs (previously corrupted by new string(char, char) count overload),
        // large escaped spans (>256 bytes pooled buffer), and attribute whitespace + char ref ordering.
        string bigChunk = new string('x', 300) + "&amp;&lt;&gt;&quot;&apos;&#x1F600;&#128512;&#x10000;&#x10FFFF;\r\n\r&#13;&#9;Ω";
        string xml = $"<root a=\"&#x1F600;&#128512;\t\r\n&#9;&#10;&#13; &amp; {new string('y', 270)}\">prefix &#x1F600; &#128512; &#x10000; &#x10FFFF; {bigChunk}</root>";
        byte[] bytes = Utf8.GetBytes(xml);
        using var cand = new Utf16ConformanceXmlReader(new MemoryStream(bytes), fourthEdition: false);
        using var byteReader = new Utf8CoreXmlReader(bytes, xmlEdition: Xml10Edition.Fifth);
        var expected = ReadEvents(cand);
        var actual = ReadEvents(byteReader);
        actual.ShouldBe(expected);

        string? deserialized = S.Deserialize<string>(Utf8.GetBytes("<String>&#x1F600;&#128512;</String>"), new XmlSerializerOptions());
        deserialized.ShouldBe("\U0001F600\U0001F600");
    }

    [Test]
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
        using (var cand = new Utf16ConformanceXmlReader(new MemoryStream(okBytes), fourthEdition: false))
        using (var byteReader = new Utf8CoreXmlReader(okBytes, xmlEdition: Xml10Edition.Fifth))
        {
            ReadEvents(byteReader).ShouldBe(ReadEvents(cand));
        }

        // Lexical duplicate after >8 attributes
        var dupLex = new StringBuilder("<r");
        for (int i = 0; i < 10; i++) dupLex.Append(System.Globalization.CultureInfo.InvariantCulture, $" k{i}=\"v{i}\"");
        dupLex.Append(" k2=\"dup\"/>");
        using (var r = new Utf8CoreXmlReader(Utf8.GetBytes(dupLex.ToString())))
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => r.Read());
            ex.RawMessage.ShouldContain("Duplicate attribute",Shouldly.Case.Sensitive);
        }

        // Expanded namespace duplicate after >8 attributes
        var dupExp = new StringBuilder("<r xmlns:p=\"urn:same\" xmlns:q=\"urn:same\"");
        for (int i = 0; i < 8; i++) dupExp.Append(System.Globalization.CultureInfo.InvariantCulture, $" k{i}=\"v{i}\"");
        dupExp.Append(" p:x=\"1\" q:x=\"2\"/>");
        using (var r = new Utf8CoreXmlReader(Utf8.GetBytes(dupExp.ToString())))
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => r.Read());
            ex.RawMessage.ShouldContain("Duplicate expanded attribute",Shouldly.Case.Sensitive);
        }

        // Exact 8 -> 9 upgrade boundary: duplicate on the exact 9th attribute (rawAttrs.Count == 8)
        var dupAt9 = new StringBuilder("<r");
        for (int i = 0; i < 8; i++) dupAt9.Append(System.Globalization.CultureInfo.InvariantCulture, $" k{i}=\"v{i}\"");
        dupAt9.Append(" k3=\"dup\"/>");
        using (var r = new Utf8CoreXmlReader(Utf8.GetBytes(dupAt9.ToString())))
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => r.Read());
            ex.RawMessage.ShouldContain("Duplicate attribute",Shouldly.Case.Sensitive);
        }

        // Exact 8-attribute pairwise boundary (duplicate on 8th attribute)
        var dupAt8 = new StringBuilder("<r");
        for (int i = 0; i < 7; i++) dupAt8.Append(System.Globalization.CultureInfo.InvariantCulture, $" k{i}=\"v{i}\"");
        dupAt8.Append(" k0=\"dup\"/>");
        using (var r = new Utf8CoreXmlReader(Utf8.GetBytes(dupAt8.ToString())))
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => r.Read());
            ex.RawMessage.ShouldContain("Duplicate attribute",Shouldly.Case.Sensitive);
        }

        // Consecutive attributed elements where first declares xmlns:p and second has attributes without xmlns:p
        byte[] consecNs = Utf8.GetBytes("<r><a xmlns:p=\"urn:p\" p:x=\"1\"/><b y=\"2\"/></r>");
        using (var cand = new Utf16ConformanceXmlReader(new MemoryStream(consecNs), fourthEdition: false))
        using (var byteReader = new Utf8CoreXmlReader(consecNs, xmlEdition: Xml10Edition.Fifth))
        {
            ReadEvents(byteReader).ShouldBe(ReadEvents(cand));
        }
    }

    [Test]
    public void Byte_reader_long_names_end_element_prefix_atomization_and_no_invalid_name_interning()
    {
        // Exercise pooled AddUtf8 (>128 bytes) for both ASCII and non-ASCII names, plus EndElement Name/Prefix atomization.
        string longAscii = "a" + new string('b', 140);
        string longUnicode = "Ω" + new string('α', 80); // >160 UTF-8 bytes
        string xml = $"<r xmlns:p=\"urn:p\"><{longAscii}><p:{longUnicode}>ok</p:{longUnicode}></{longAscii}></r>";
        byte[] bytes = Utf8.GetBytes(xml);
        using var cand = new Utf16ConformanceXmlReader(new MemoryStream(bytes), fourthEdition: false);
        using var br = new Utf8CoreXmlReader(bytes, xmlEdition: Xml10Edition.Fifth);
        while (cand.Read())
        {
            br.Read().ShouldBeTrue();
            br.NodeType.ShouldBe(cand.NodeType);
            br.Name.ShouldBe(cand.Name);
            br.LocalName.ShouldBe(cand.LocalName);
            br.Prefix.ShouldBe(cand.Prefix);
            br.NamespaceURI.ShouldBe(cand.NamespaceURI);
            if (br.NodeType is CoreXmlNodeType.Element or CoreXmlNodeType.EndElement)
            {
                br.NameTable.Get(br.Name).ShouldBeSameAs(br.Name);
                br.NameTable.Get(br.LocalName).ShouldBeSameAs(br.LocalName);
                br.NameTable.Get(br.Prefix).ShouldBeSameAs(br.Prefix);
            }
        }
        br.Read().ShouldBeFalse();

        // Invalid names must not be interned into NameTable before validation rejects them.
        using var invalidReader = new Utf8CoreXmlReader(Utf8.GetBytes("<1bad/>"));
        ShouldlyTestExtensions.ShouldThrowExact<Utf8CoreXmlReaderFallbackException>(() => invalidReader.Read());
        invalidReader.NameTable.Get("1bad").ShouldBeNull();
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
