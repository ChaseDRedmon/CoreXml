using System.Buffers;
using System.Text;
using CoreXml.Internal.Writer;
using CoreXml.Nodes;
using CoreXml.Serialization;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[TestFixture]
public sealed class WriterDelimiterAndSurrogateContainmentTests
{
    [XmlRoot("Payload")]
    public sealed class SurrogatePoco
    {
        [XmlAttribute("attr")]
        public string? Attr { get; set; }

        [XmlElement("Text")]
        public string? Text { get; set; }
    }

    private sealed class PassthroughStringConverter : XmlConverter<string>
    {
        public override string? Read(CoreXmlReader reader, XmlSerializerOptions options) =>
            reader.ReadElementContentAsString();

        public override void Write(CoreXmlWriter writer, string value, XmlSerializerOptions options) =>
            writer.WriteString(value);
    }

    [TestCase("safe]]>injected<evil/>")]
    [TestCase("]]]]><![CDATA[>")]
    [TestCase("]]>]]>]]>")]
    [TestCase("]]]>")]
    public void Utf8XmlWriter_CData_RejectsDelimiterBreakout_And_CDataSections_SplitsWithoutBreakout(string payload)
    {
        // 1. Direct Utf8XmlWriter.CData rejects ]]> before emitting bytes and faults the writer
        var directSink = new ArrayBufferWriter<byte>();
        using (var direct = new Utf8XmlWriter(directSink, new XmlWriterOptions { LexicalMode = true }))
        {
            direct.StartElement("root");
            direct.Text("");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => direct.CData(payload));
            Encoding.UTF8.GetString(directSink.WrittenSpan).ShouldBe("<root>");
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => direct.EndElement());
        }

        // 2. CoreUtf8XmlWriter with splitCDataSections: false rejects ]]>
        var strictSink = new ArrayBufferWriter<byte>();
        using (var strict = new CoreUtf8XmlWriter(strictSink, splitCDataSections: false))
        {
            strict.WriteStartElement("root");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => strict.WriteCData(payload));
        }

        // 3. Utf8XmlWriter.CDataSections splits safely and re-parses with 0 injected child elements
        var splitSink = new ArrayBufferWriter<byte>();
        using (var split = new Utf8XmlWriter(splitSink, new XmlWriterOptions { LexicalMode = true }))
        {
            split.StartElement("root");
            split.CDataSections(payload);
            split.EndElement();
            split.Complete();
        }
        AssertReparseContainment(splitSink.WrittenSpan, payload);

        // 4. CoreUtf8XmlWriter(splitCDataSections: true) splits safely and re-parses cleanly
        var coreSplitSink = new ArrayBufferWriter<byte>();
        using (var coreSplit = new CoreUtf8XmlWriter(coreSplitSink, splitCDataSections: true))
        {
            coreSplit.WriteStartElement("root");
            coreSplit.WriteCData(payload);
            coreSplit.WriteEndElement();
            coreSplit.Flush();
        }
        AssertReparseContainment(coreSplitSink.WrittenSpan, payload);

        // 5. XmlSerializerOptions.CreateCandidateWriter splits safely and re-parses cleanly
        using var ms = new MemoryStream();
        using (CoreXmlWriter candidate = new XmlSerializerOptions().CreateCandidateWriter(ms))
        {
            candidate.WriteStartElement("root");
            candidate.WriteCData(payload);
            candidate.WriteEndElement();
            candidate.Flush();
        }
        AssertReparseContainment(ms.ToArray(), payload);
    }

    [Test]
    public void Utf8XmlWriter_SequentialSplitDelimiterCalls_MaintainContainment()
    {
        // CData("a]]") + CData(">b") emits two self-contained CDATA sections
        var cdataSink = new ArrayBufferWriter<byte>();
        using (var w = new Utf8XmlWriter(cdataSink, new XmlWriterOptions { LexicalMode = true }))
        {
            w.StartElement("root");
            w.CData("a]]");
            w.CData(">b");
            w.EndElement();
            w.Complete();
        }
        AssertReparseContainment(cdataSink.WrittenSpan, "a]]>b");

        // Text("a]]") + Text(">b") escapes '>' as &gt;
        var textSink = new ArrayBufferWriter<byte>();
        using (var w = new Utf8XmlWriter(textSink, new XmlWriterOptions { LexicalMode = true }))
        {
            w.StartElement("root");
            w.Text("a]]");
            w.Text(">b");
            w.EndElement();
            w.Complete();
        }
        Encoding.UTF8.GetString(textSink.WrittenSpan).ShouldBe("<root>a]]&gt;b</root>");
        AssertReparseContainment(textSink.WrittenSpan, "a]]>b");

        // Text("a]]") + ElementContentFragment(">b") rejects split ]]> across raw fragment boundary
        var rawSink = new ArrayBufferWriter<byte>();
        using (var w = new Utf8XmlWriter(rawSink, new XmlWriterOptions { NamespaceMode = true, LexicalMode = true }))
        {
            w.StartElement("root");
            w.Text("a]]");
            Should.Throw<XmlProcessingException>(() => w.ElementContentFragment(">b"));
        }
    }

    [TestCase("bad--comment")]
    [TestCase("trailing-hyphen-")]
    [TestCase("--><injected/><!--")]
    [TestCase("-")]
    public void Writers_Comment_RejectsDelimiterBreakout(string payload)
    {
        var sink = new ArrayBufferWriter<byte>();
        using (var w = new Utf8XmlWriter(sink, new XmlWriterOptions { LexicalMode = true }))
        {
            w.StartElement("root");
            w.Text("");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w.Comment(payload));
            Encoding.UTF8.GetString(sink.WrittenSpan).ShouldBe("<root>");
        }

        var coreSink = new ArrayBufferWriter<byte>();
        using (var core = new CoreUtf8XmlWriter(coreSink))
        {
            core.WriteStartElement("root");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => core.WriteComment(payload));
        }

        using var ms = new MemoryStream();
        using (CoreXmlWriter candidate = new XmlSerializerOptions().CreateCandidateWriter(ms))
        {
            candidate.WriteStartElement("root");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => candidate.WriteComment(payload));
        }
    }

    [TestCase("target", "data?>injected<evil/>")]
    [TestCase("xml", "version=\"1.0\"")]
    [TestCase("XmL", "case-variant-reserved")]
    [TestCase("bad target", "spaces-not-allowed")]
    [TestCase("", "empty-target")]
    [TestCase("a:b", "colon-in-pi-target")]
    public void Writers_ProcessingInstruction_RejectsDelimiterBreakoutAndReservedTargets(string target, string data)
    {
        var sink = new ArrayBufferWriter<byte>();
        using (var w = new Utf8XmlWriter(sink, new XmlWriterOptions { LexicalMode = true }))
        {
            w.StartElement("root");
            w.Text("");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w.ProcessingInstruction(target, data));
            Encoding.UTF8.GetString(sink.WrittenSpan).ShouldBe("<root>");
        }

        var coreSink = new ArrayBufferWriter<byte>();
        using (var core = new CoreUtf8XmlWriter(coreSink))
        {
            core.WriteStartElement("root");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => core.WriteProcessingInstruction(target, data));
        }

        using var ms = new MemoryStream();
        using (CoreXmlWriter candidate = new XmlSerializerOptions().CreateCandidateWriter(ms))
        {
            candidate.WriteStartElement("root");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => candidate.WriteProcessingInstruction(target, data));
        }
    }

    [Test]
    public void CandidateWriter_XmlDeclarationProcessingInstruction_RejectsInjectionAttempt()
    {
        using var ms = new MemoryStream();
        using CoreXmlWriter candidate = new XmlSerializerOptions().CreateCandidateWriter(ms);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() =>
            candidate.WriteProcessingInstruction("xml", "version='1.0'?>injected<evil/>"));
    }

    public static IEnumerable<object[]> InvalidDynamicNames()
    {
        yield return ["name with spaces"];
        yield return ["a><injected/>"];
        yield return ["attr=\"1\""];
        yield return ["bad\0nul"];
        yield return ["1startsWithDigit"];
        yield return ["bad" + '\uD800' + "name"];
        yield return ["bad" + '\uDC00' + "name"];
    }

    [TestCaseSource(nameof(InvalidDynamicNames))]
    public void Writers_DynamicNames_RejectInjectionAndSurrogates(string invalidName)
    {
        foreach (bool nsMode in new[] { false, true })
        {
            var elemSink = new ArrayBufferWriter<byte>();
            using (var w = new Utf8XmlWriter(elemSink, new XmlWriterOptions { NamespaceMode = nsMode }))
            {
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w.StartElement(invalidName));
                elemSink.WrittenSpan.IsEmpty.ShouldBeTrue();
            }

            var attrSink = new ArrayBufferWriter<byte>();
            using (var w = new Utf8XmlWriter(attrSink, new XmlWriterOptions { NamespaceMode = nsMode }))
            {
                w.StartElement("root");
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w.Attribute(invalidName, "v"));
            }
        }

        var coreElemSink = new ArrayBufferWriter<byte>();
        using (var core = new CoreUtf8XmlWriter(coreElemSink))
        {
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => core.WriteStartElement(invalidName));
        }

        var coreAttrSink = new ArrayBufferWriter<byte>();
        using (var core = new CoreUtf8XmlWriter(coreAttrSink))
        {
            core.WriteStartElement("root");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => core.WriteAttributeString(invalidName, "v"));
        }

        using var ms = new MemoryStream();
        using (CoreXmlWriter candidate = new XmlSerializerOptions().CreateCandidateWriter(ms))
        {
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => candidate.WriteStartElement(invalidName));
        }
    }

    [Test]
    public void Writers_UnpairedSurrogatesInPrefixesAndNamespaceUris_ThrowArgumentException()
    {
        foreach (string badUri in new[] { "urn:a\uD800b", "urn:a\uDC00b", "urn:\uDC00\uD800" })
        {
            var sink = new ArrayBufferWriter<byte>();
            using (var w = new Utf8XmlWriter(sink, new XmlWriterOptions { NamespaceMode = true }))
            {
                w.StartElement("p:root");
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w.Attribute("xmlns:p", badUri));
            }

            var coreSink = new ArrayBufferWriter<byte>();
            using (var core = new CoreUtf8XmlWriter(coreSink, namespaceAware: true))
            {
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => core.WriteStartElement("p", "root", badUri));
            }

            using var ms = new MemoryStream();
            using (CoreXmlWriter candidate = new XmlSerializerOptions().CreateCandidateWriter(ms))
            {
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => candidate.WriteStartElement("p", "root", badUri));
            }
        }
    }

    public static IEnumerable<object[]> UnpairedSurrogateCases()
    {
        int[] padLengths = [0, 32, 192, 1088];
        foreach (int pad in padLengths)
        {
            string pfx = pad == 0 ? "p" : new string('a', pad);
            yield return [$"loneHigh_pad{pad}", pfx + "\uD800suffix"];
            yield return [$"loneLow_pad{pad}", pfx + "\uDC00suffix"];
            yield return [$"reversed_pad{pad}", pfx + "\uDC00\uD800"];
            yield return [$"trailingHigh_pad{pad}", pfx + "\uD800"];
            yield return [$"leadingLow_pad{pad}", "\uDC00" + pfx];
        }
    }

    private static readonly byte[] ReplacementUtf8 = [0xEF, 0xBF, 0xBD];

    [TestCaseSource(nameof(UnpairedSurrogateCases))]
    public async Task Writers_And_XmlSerializer_UnpairedSurrogates_AlwaysThrow_NeverEmitReplacementChar(
        string caseName,
        string badValue)
    {
        _ = caseName;

        // 1. Direct Utf8XmlWriter across Text, Attribute (both namespace modes), Comment, CData, CDataSections, PI
        foreach (bool nsMode in new[] { false, true })
        {
            var textSink = new ArrayBufferWriter<byte>();
            using (var w = new Utf8XmlWriter(textSink, new XmlWriterOptions { NamespaceMode = nsMode }))
            {
                w.StartElement("root");
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w.Text(badValue));
                textSink.WrittenSpan.IndexOf(ReplacementUtf8).ShouldBe(-1);
            }

            var attrSink = new ArrayBufferWriter<byte>();
            using (var w = new Utf8XmlWriter(attrSink, new XmlWriterOptions { NamespaceMode = nsMode }))
            {
                w.StartElement("root");
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w.Attribute("a", badValue));
                attrSink.WrittenSpan.IndexOf(ReplacementUtf8).ShouldBe(-1);
            }
        }

        foreach (Action<Utf8XmlWriter> op in new Action<Utf8XmlWriter>[]
        {
            w => w.Comment(badValue),
            w => w.CData(badValue),
            w => w.CDataSections(badValue),
            w => w.ProcessingInstruction("pi", badValue),
        })
        {
            var lexSink = new ArrayBufferWriter<byte>();
            using var w = new Utf8XmlWriter(lexSink, new XmlWriterOptions { LexicalMode = true });
            w.StartElement("root");
            w.Text("");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => op(w));
            lexSink.WrittenSpan.IndexOf(ReplacementUtf8).ShouldBe(-1);
        }

        // 2. Utf8XmlStreamWriter async text & attribute
        using (var ms = new MemoryStream())
        using (var sw = new Utf8XmlStreamWriter(ms, new XmlWriterOptions { NamespaceMode = true }))
        {
            await sw.StartElementAsync("root");
            await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentException>(() => sw.TextAsync(badValue).AsTask());
            ms.ToArray().AsSpan().IndexOf(ReplacementUtf8).ShouldBe(-1);
        }

        // 3. CoreUtf8XmlWriter & CreateCandidateWriter
        var coreSink = new ArrayBufferWriter<byte>();
        using (var core = new CoreUtf8XmlWriter(coreSink))
        {
            core.WriteStartElement("root");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => core.WriteString(badValue));
            coreSink.WrittenSpan.IndexOf(ReplacementUtf8).ShouldBe(-1);
        }

        using (var ms = new MemoryStream())
        using (CoreXmlWriter candidate = new XmlSerializerOptions().CreateCandidateWriter(ms))
        {
            candidate.WriteStartElement("root");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => candidate.WriteAttributeString("a", badValue));
            ms.ToArray().AsSpan().IndexOf(ReplacementUtf8).ShouldBe(-1);
        }

        // 4. XmlSerializer Tier-1 fast path (SerializeToUtf8Bytes & Serialize)
        var elemModel = new SurrogatePoco { Text = badValue };
        var attrModel = new SurrogatePoco { Attr = badValue };
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlSerializer.SerializeToUtf8Bytes(elemModel));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlSerializer.Serialize(elemModel));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlSerializer.SerializeToUtf8Bytes(attrModel));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlSerializer.Serialize(attrModel));

        // 5. XmlSerializer general fallback path (custom converter disables Tier-1 fast write)
        var fallbackOpts = new XmlSerializerOptions();
        fallbackOpts.Converters.Add(new PassthroughStringConverter());
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlSerializer.SerializeToUtf8Bytes(elemModel, fallbackOpts));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlSerializer.Serialize(elemModel, fallbackOpts));
    }

    [Test]
    public void XmlElementNode_FastSerialize_DoesNotAllowCustomReaderDelimiterBreakout()
    {
        var converter = new XmlElementNodeConverter();
        var options = new XmlSerializerOptions();

        XmlElementNode ReadMalicious(
            CoreXmlNodeType childType,
            string childName,
            string childValue,
            (string Name, string Value)[]? childAttributes = null)
        {
            using var reader = new MaliciousSingleChildReader("root", childType, childName, childValue, childAttributes);
            reader.Read().ShouldBeTrue();
            return converter.Read(reader, options);
        }

        // 1. Custom CoreXmlReader yielding CDATA with ]]> -> must split safely on serialize (zero <evil/> child element)
        {
            XmlElementNode node = ReadMalicious(CoreXmlNodeType.CDATA, string.Empty, "safe]]>injected<evil/>");
            using var ms = new MemoryStream();
            using (CoreXmlWriter writer = options.CreateCandidateWriter(ms))
            {
                writer.WriteStartElement("root");
                converter.Write(writer, node, options);
                writer.WriteEndElement();
                writer.Flush();
            }
            AssertReparseContainment(ms.ToArray(), "safe]]>injected<evil/>");
        }

        // 2. Custom CoreXmlReader yielding Comment with -- -> must fail closed rather than emit broken comment
        {
            XmlElementNode node = ReadMalicious(CoreXmlNodeType.Comment, string.Empty, "bad--comment");
            using var ms = new MemoryStream();
            using CoreXmlWriter writer = options.CreateCandidateWriter(ms);
            writer.WriteStartElement("root");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => converter.Write(writer, node, options));
        }

        // 3. Custom CoreXmlReader yielding Comment with trailing '-' -> must fail closed
        {
            XmlElementNode node = ReadMalicious(CoreXmlNodeType.Comment, string.Empty, "trailing-");
            using var ms = new MemoryStream();
            using CoreXmlWriter writer = options.CreateCandidateWriter(ms);
            writer.WriteStartElement("root");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => converter.Write(writer, node, options));
        }

        // 4. Custom CoreXmlReader yielding PI with ?> breakout -> must fail closed
        {
            XmlElementNode node = ReadMalicious(CoreXmlNodeType.ProcessingInstruction, "target", "data?>injected<evil/>");
            using var ms = new MemoryStream();
            using CoreXmlWriter writer = options.CreateCandidateWriter(ms);
            writer.WriteStartElement("root");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => converter.Write(writer, node, options));
        }

        // 5. Custom CoreXmlReader yielding PI with reserved target "XmL" -> must fail closed
        {
            XmlElementNode node = ReadMalicious(CoreXmlNodeType.ProcessingInstruction, "XmL", "data");
            using var ms = new MemoryStream();
            using CoreXmlWriter writer = options.CreateCandidateWriter(ms);
            writer.WriteStartElement("root");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => converter.Write(writer, node, options));
        }

        // 6. Custom CoreXmlReader yielding invalid child element name -> fast path must bail and writer must throw
        {
            XmlElementNode node = ReadMalicious(CoreXmlNodeType.Element, "a><evil", string.Empty);
            using var ms = new MemoryStream();
            using CoreXmlWriter writer = options.CreateCandidateWriter(ms);
            writer.WriteStartElement("root");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => converter.Write(writer, node, options));
        }

        // 7. Custom CoreXmlReader yielding invalid child attribute name -> fast path must bail and writer must throw
        {
            XmlElementNode node = ReadMalicious(
                CoreXmlNodeType.Element,
                "child",
                string.Empty,
                [("a=\"1\" b", "v")]);
            using var ms = new MemoryStream();
            using CoreXmlWriter writer = options.CreateCandidateWriter(ms);
            writer.WriteStartElement("root");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => converter.Write(writer, node, options));
        }

        // 8. Custom CoreXmlReader yielding duplicate child attribute names -> fast path must bail and writer must throw
        {
            XmlElementNode node = ReadMalicious(
                CoreXmlNodeType.Element,
                "child",
                string.Empty,
                [("dup", "1"), ("dup", "2")]);
            using var ms = new MemoryStream();
            using CoreXmlWriter writer = options.CreateCandidateWriter(ms);
            writer.WriteStartElement("root");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => converter.Write(writer, node, options));
        }

        // 9. Custom CoreXmlReader yielding bare "xmlns" attribute with empty NamespaceURI -> fast path must bail and writer must throw
        {
            XmlElementNode node = ReadMalicious(
                CoreXmlNodeType.Element,
                "child",
                string.Empty,
                [("xmlns", "urn:evil")]);
            using var ms = new MemoryStream();
            using CoreXmlWriter writer = options.CreateCandidateWriter(ms);
            writer.WriteStartElement("root");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => converter.Write(writer, node, options));
        }

        // 10. Custom CoreXmlReader yielding bare "xmlns" among multiple child attributes -> fast path must bail and writer must throw
        {
            XmlElementNode node = ReadMalicious(
                CoreXmlNodeType.Element,
                "child",
                string.Empty,
                [("ok", "1"), ("xmlns", "urn:evil")]);
            using var ms = new MemoryStream();
            using CoreXmlWriter writer = options.CreateCandidateWriter(ms);
            writer.WriteStartElement("root");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => converter.Write(writer, node, options));
        }

        // 11. Custom CoreXmlReader yielding leading-whitespace PI data -> fast path must bail to strict CoreUtf8XmlWriter policy
        {
            XmlElementNode node = ReadMalicious(CoreXmlNodeType.ProcessingInstruction, "target", " leading");
            var sink = new ArrayBufferWriter<byte>();
            using var strict = new CoreUtf8XmlWriter(sink);
            strict.WriteStartElement("root");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => converter.Write(strict, node, options));
        }
    }

    private static void AssertReparseContainment(ReadOnlySpan<byte> xmlUtf8, string expectedText)
    {
        var reader = new Utf8XmlReader(xmlUtf8, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            SkipComments = false,
            SkipProcessingInstructions = false,
        }));

        int startElementCount = 0;
        var coalesced = new StringBuilder();
        while (reader.Read())
        {
            if (reader.TokenType == XmlTokenType.StartElement)
            {
                startElementCount++;
                reader.GetLocalName().ShouldBe("root");
            }
            else if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData)
            {
                coalesced.Append(reader.GetString());
            }
        }

        startElementCount.ShouldBe(1);
        coalesced.ToString().ShouldBe(expectedText);
    }

    private sealed class SimpleNameTable : CoreXmlNameTable
    {
        public override string Add(string value) => value;
        public override string Add(char[] array, int offset, int length) => new(array, offset, length);
        public override string? Get(string value) => value;
        public override string? Get(char[] array, int offset, int length) => new(array, offset, length);
    }

    private sealed class MaliciousSingleChildReader(
        string rootName,
        CoreXmlNodeType childType,
        string childName,
        string childValue,
        (string Name, string Value)[]? childAttributes = null) : CoreXmlReader
    {
        private readonly CoreXmlNameTable _nameTable = new SimpleNameTable();
        private int _step;
        private int _attrIndex = -1;

        public override CoreXmlNodeType NodeType => _attrIndex >= 0
            ? CoreXmlNodeType.Attribute
            : _step switch
            {
                1 => CoreXmlNodeType.Element,
                2 => childType,
                3 => CoreXmlNodeType.EndElement,
                _ => CoreXmlNodeType.None,
            };

        public override string Name => _attrIndex >= 0
            ? childAttributes![_attrIndex].Name
            : _step switch
            {
                1 or 3 => rootName,
                2 => childName,
                _ => string.Empty,
            };

        public override string LocalName => Name;
        public override string Prefix => string.Empty;
        public override string NamespaceURI => string.Empty;
        public override string Value => _attrIndex >= 0
            ? childAttributes![_attrIndex].Value
            : (_step == 2 ? childValue : string.Empty);
        public override string BaseURI => string.Empty;
        public override int Depth => _attrIndex >= 0 ? 2 : (_step == 2 ? 1 : 0);
        public override int AttributeCount => _step == 2 && childAttributes is not null ? childAttributes.Length : 0;
        public override bool HasValue => _attrIndex >= 0 || (_step == 2 && childType != CoreXmlNodeType.Element);
        public override bool IsEmptyElement => _attrIndex < 0 && _step == 2 && childType == CoreXmlNodeType.Element;
        public override bool IsDefault => false;
        public override char QuoteChar => '"';
        public override string XmlLang => string.Empty;
        public override CoreXmlSpace XmlSpace => CoreXmlSpace.None;
        public override bool EOF => _step > 3;
        public override CoreXmlReadState ReadState => _step switch
        {
            0 => CoreXmlReadState.Initial,
            1 or 2 or 3 => CoreXmlReadState.Interactive,
            _ => CoreXmlReadState.EndOfFile,
        };
        public override CoreXmlNameTable NameTable => _nameTable;
        public override string? GetAttribute(string name) => null;
        public override string? GetAttribute(string name, string? namespaceURI) => null;
        public override string GetAttribute(int i) =>
            _step == 2 && childAttributes is not null && (uint)i < (uint)childAttributes.Length
                ? childAttributes[i].Value
                : throw new ArgumentOutOfRangeException(nameof(i));
        public override bool MoveToAttribute(string name) => false;
        public override bool MoveToAttribute(string name, string? ns) => false;
        public override void MoveToAttribute(int i) => throw new ArgumentOutOfRangeException(nameof(i));
        public override bool MoveToFirstAttribute()
        {
            if (_step != 2 || childAttributes is null || childAttributes.Length == 0)
                return false;
            _attrIndex = 0;
            return true;
        }

        public override bool MoveToNextAttribute()
        {
            if (_step != 2 || childAttributes is null || _attrIndex < 0 || _attrIndex + 1 >= childAttributes.Length)
                return false;
            _attrIndex++;
            return true;
        }

        public override bool MoveToElement()
        {
            if (_attrIndex < 0) return false;
            _attrIndex = -1;
            return true;
        }

        public override bool ReadAttributeValue() => false;

        public override bool Read()
        {
            _attrIndex = -1;
            if (_step > 3) return false;
            _step++;
            return _step <= 3;
        }

        public override Task<bool> ReadAsync() => Task.FromResult(Read());
        public override void Close() => _step = 4;
        public override string? LookupNamespace(string prefix) => null;
        public override string? LookupPrefix(string namespaceName) => null;
        public override IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) =>
            new Dictionary<string, string>(StringComparer.Ordinal);
    }
}
