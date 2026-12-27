using System.Text;
using CoreXml.Internal.Reader;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CandidateMarkupByteBoundaryTests
{
    private const string Document = "<!--pre é😀--><?pré before?><r xmlns='urn:r'><!--a-b &amp; &#xD; \r\n😀--><?π \t\r\nv??x &#13; &amp; \rX?><![CDATA[é€😀\r\nx\rY &amp; &#xD; ]]]]><![CDATA[>tail]]><e/></r><?end?>";

    private static readonly (XmlNodeType Type, string Name, string Uri, string Value, int Depth, bool Empty)[] Events =
    [
        (XmlNodeType.Comment, "", "", "pre é😀", 0, false),
        (XmlNodeType.ProcessingInstruction, "pré", "", "before", 0, false),
        (XmlNodeType.Element, "r", "urn:r", "", 0, false),
        (XmlNodeType.Comment, "", "", "a-b &amp; &#xD; \n😀", 1, false),
        (XmlNodeType.ProcessingInstruction, "π", "", "v??x &#13; &amp; \nX", 1, false),
        (XmlNodeType.CDATA, "", "", "é€😀\nx\nY &amp; &#xD; ]]", 1, false),
        (XmlNodeType.CDATA, "", "", ">tail", 1, false),
        (XmlNodeType.Element, "e", "urn:r", "", 1, true),
        (XmlNodeType.EndElement, "r", "urn:r", "", 0, false),
        (XmlNodeType.ProcessingInstruction, "end", "", "", 0, false)
    ];
    [TestCase(1)] [TestCase(2)] [TestCase(7)] [TestCase(64)]
    public void Complete_markup_events_survive_every_byte_cut_without_partial_publication(int buffer)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(Document);
        foreach (var (cut, chunk) in Partitions(bytes.Length))
        {
            using var source = new BoundaryStream(bytes, cut, chunk);
            using var reader = new Utf16ConformanceXmlReader(source, bufferSize: buffer, documentLimit: Document.Length, historicalExperimentalSemantics: true);
            source.Observe = () => AssertUnpublished(reader);
            AssertEvents(reader);
            reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
            reader.Input.Budget.DocumentCharacters.ShouldBe(Document.Length);
            reader.Input.Budget.EntityCharacters.ShouldBe(0);
            (source.ReadCalls > 0).ShouldBeTrue();
            AssertClosedWithoutSourceIO(reader, source);
        }
    }

    [Test]
    public void Independent_markup_oracle_also_matches_native_for_this_fixture()
    {
        using var reader = XmlReader.Create(new StringReader(Document), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            IgnoreComments = false, IgnoreProcessingInstructions = false
        });
        AssertEvents(reader);
    }

    private static void AssertEvents(CoreXmlReader reader)
    {
        foreach (var expected in Events)
        {
            reader.Read().ShouldBeTrue();
            reader.NodeType.ShouldBe((CoreXmlNodeType)(int)expected.Type); reader.Name.ShouldBe(expected.Name);
            reader.NamespaceURI.ShouldBe(expected.Uri); reader.Value.ShouldBe(expected.Value);
            reader.Depth.ShouldBe(expected.Depth); reader.IsEmptyElement.ShouldBe(expected.Empty);
            if (expected.Type is XmlNodeType.Comment or XmlNodeType.ProcessingInstruction or XmlNodeType.CDATA)
            {
                reader.HasValue.ShouldBeTrue(); reader.AttributeCount.ShouldBe(0);
                reader.Prefix.ShouldBeEmpty(); reader.LocalName.ShouldBe(expected.Name);
            }
        }
        reader.Read().ShouldBeFalse();
    }

    private static void AssertEvents(XmlReader reader)
    {
        foreach (var expected in Events)
        {
            reader.Read().ShouldBeTrue();
            reader.NodeType.ShouldBe(expected.Type); reader.Name.ShouldBe(expected.Name);
            reader.NamespaceURI.ShouldBe(expected.Uri); reader.Value.ShouldBe(expected.Value);
            reader.Depth.ShouldBe(expected.Depth); reader.IsEmptyElement.ShouldBe(expected.Empty);
            if (expected.Type is XmlNodeType.Comment or XmlNodeType.ProcessingInstruction or XmlNodeType.CDATA)
            {
                reader.HasValue.ShouldBeTrue(); reader.AttributeCount.ShouldBe(0);
                reader.Prefix.ShouldBeEmpty(); reader.LocalName.ShouldBe(expected.Name);
            }
        }
        reader.Read().ShouldBeFalse();
    }

    public static IEnumerable<object[]> InvalidMarkup()
    {
        yield return [Encoding.UTF8.GetBytes("<r><!--bad--x--></r>"), "MalformedSubset"];
        yield return [Encoding.UTF8.GetBytes("<r><!--bad---></r>"), "MalformedSubset"];
        yield return [Encoding.UTF8.GetBytes("<r><?XML?></r>"), "MalformedSubset"];
        yield return [Encoding.UTF8.GetBytes("<r><?p?bad?></r>"), "MalformedSubset"];
        yield return [Encoding.UTF8.GetBytes("<r><!--unterminated"), "TruncatedToken"];
        yield return [Encoding.UTF8.GetBytes("<r><?p data?"), "TruncatedToken"];
        yield return [Encoding.UTF8.GetBytes("<r><![CDATA[body]]"), "TruncatedToken"];
        yield return [Encoding.UTF8.GetBytes("<![CDATA[x]]><r/>"), "MalformedDocument"];
        yield return [Encoding.UTF8.GetBytes("<r><!--bad\0--></r>"), "MalformedSubset"];
        yield return [Encoding.UTF8.GetBytes("<r><!--é😀").Concat(Convert.FromHexString("C0AF")).Concat(Encoding.UTF8.GetBytes("--></r>")).ToArray(), "InvalidEncoding"];
        yield return [Encoding.UTF8.GetBytes("<r><?p é😀").Concat(Convert.FromHexString("F09F92")).ToArray(), "InvalidEncoding"];
        yield return [Encoding.UTF8.GetBytes("<r><![CDATA[é😀").Concat(Convert.FromHexString("EDA080")).Concat(Encoding.UTF8.GetBytes("]]></r>")).ToArray(), "InvalidEncoding"];
    }
    [TestCaseSource(nameof(InvalidMarkup))]
    public void Malformed_or_final_truncated_markup_faults_terminally_at_every_byte_cut(byte[] bytes, string code)
    {
        foreach (int buffer in new[] { 1, 64 })
        foreach (var (cut, chunk) in Partitions(bytes.Length))
        {
            using var source = new BoundaryStream(bytes, cut, chunk);
            using var reader = new Utf16ConformanceXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
            source.Observe = () => AssertUnpublished(reader);
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (reader.Read()) { } });
            error.Code.ShouldBe(Enum.Parse<ParserErrorCode>(code));
            if (string.Equals(code, "InvalidEncoding", StringComparison.Ordinal)) error.InnerException.ShouldBeOfType<DecoderFallbackException>();
            AssertTerminal(reader, source);
        }
    }

    [Test]
    public void Markup_refills_do_not_reset_the_raw_UTF16_document_budget()
    {
        byte[] bytes = Encoding.UTF8.GetBytes(Document);
        foreach (int buffer in new[] { 1, 64 })
        foreach (var (cut, chunk) in Partitions(bytes.Length))
        {
            using var exactSource = new BoundaryStream(bytes, cut, chunk);
            using var exact = new Utf16ConformanceXmlReader(exactSource, documentLimit: Document.Length, bufferSize: buffer, historicalExperimentalSemantics: true);
            AssertEvents(exact); exact.Input.Budget.DocumentCharacters.ShouldBe(Document.Length);
            exact.Input.Budget.EntityCharacters.ShouldBe(0); AssertClosedWithoutSourceIO(exact, exactSource);
            using var shortSource = new BoundaryStream(bytes, cut, chunk);
            using var shortReader = new Utf16ConformanceXmlReader(shortSource, documentLimit: Document.Length - 1, bufferSize: buffer, historicalExperimentalSemantics: true);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (shortReader.Read()) { } }).Code.ShouldBe(ParserErrorCode.DocumentLimit);
            AssertTerminal(shortReader, shortSource);
        }
    }
    [TestCase("comment")] [TestCase("pi")] [TestCase("cdata")]
    public void Source_IO_failure_inside_markup_keeps_primary_and_never_publishes_the_token(string kind)
    {
        string open = kind switch { "comment" => "<!--", "pi" => "<?p ", _ => "<![CDATA[" };
        string close = kind switch { "comment" => "-->", "pi" => "?>", _ => "]]>" };
        byte[] bytes = Encoding.UTF8.GetBytes("<r>" + open + new string('x', 80) + close + "</r>");
        int failureAt = 3 + open.Length + 8;
        foreach (int buffer in new[] { 1, 64 })
        foreach (var (cut, chunk) in Partitions(bytes.Length))
        {
            var failure = new IOException("injected inside " + kind);
            using var source = new BoundaryStream(bytes, cut, chunk) { FailureAt = failureAt, Failure = failure };
            using var reader = new Utf16ConformanceXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
            source.Observe = () => AssertUnpublished(reader);
            ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => reader.Read()).ShouldBeSameAs(failure); source.Position.ShouldBe(failureAt);
            AssertTerminal(reader, source);
        }
    }
    [TestCase("utf-16le")] [TestCase("utf-16be")] [TestCase("utf-32le")] [TestCase("utf-32be")]
    public void Non_UTF8_markup_events_and_raw_UTF16_quotas_survive_every_byte_cut(string codec)
    {
        string declaration = $"<?xml version='1.0' encoding='{codec}'?>";
        string document = declaration + Document;
        foreach (bool bom in new[] { false, true })
        {
            byte[] bytes = EncodeMarkup(codec, document, bom);
            using (var native = XmlReader.Create(new MemoryStream(bytes, writable: false), new XmlReaderSettings
            { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
            {
                ReadDeclaration(native); AssertEvents(native);
            }
            foreach (int buffer in new[] { 1, 64 })
            foreach (var (cut, chunk) in Partitions(bytes.Length))
            {
                using var source = new BoundaryStream(bytes, cut, chunk);
                using var reader = new Utf16ConformanceXmlReader(source, bufferSize: buffer, documentLimit: document.Length, historicalExperimentalSemantics: true);
                source.Observe = () => AssertUnpublished(reader);
                ReadDeclaration(reader); AssertEvents(reader);
                reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
                reader.Input.Budget.DocumentCharacters.ShouldBe(document.Length); // The byte BOM is not an XML character.
                reader.Input.Budget.EntityCharacters.ShouldBe(0); AssertClosedWithoutSourceIO(reader, source);
                using var shortSource = new BoundaryStream(bytes, cut, chunk);
                using var shortReader = new Utf16ConformanceXmlReader(shortSource, bufferSize: buffer, documentLimit: document.Length - 1, historicalExperimentalSemantics: true);
                ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (shortReader.Read()) { } }).Code.ShouldBe(ParserErrorCode.DocumentLimit);
                AssertTerminal(shortReader, shortSource);
            }
        }
    }
    [TestCase("utf-16le")] [TestCase("utf-16be")] [TestCase("utf-32le")] [TestCase("utf-32be")]
    public void Non_UTF8_final_EOF_distinguishes_incomplete_markup_from_incomplete_code_units(string codec)
    {
        foreach (string suffix in new[] { "<!--é😀tail--", "<?p é😀tail?", "<![CDATA[é😀tail]]" })
        foreach (bool bom in new[] { false, true })
        foreach (bool partialUnit in new[] { false, true })
        {
            byte[] completeUnits = EncodeMarkup(codec, $"<?xml version='1.0' encoding='{codec}'?><r>" + suffix, bom);
            byte[] bytes = partialUnit ? completeUnits[..^1] : completeUnits;
            foreach (int buffer in new[] { 1, 64 })
            foreach (var (cut, chunk) in Partitions(bytes.Length))
            {
                using var source = new BoundaryStream(bytes, cut, chunk);
                using var reader = new Utf16ConformanceXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
                source.Observe = () => AssertUnpublished(reader);
                var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (reader.Read()) { } });
                error.Code.ShouldBe(partialUnit ? ParserErrorCode.InvalidEncoding : ParserErrorCode.TruncatedToken);
                if (partialUnit) error.InnerException.ShouldBeOfType<DecoderFallbackException>();
                AssertTerminal(reader, source);
            }
        }
    }
    [TestCase("utf-16le")] [TestCase("utf-16be")] [TestCase("utf-32le")] [TestCase("utf-32be")]
    public void Non_UTF8_source_exceptions_inside_a_supplementary_scalar_keep_identity(string codec)
    {
        foreach (var (open, close) in new[] { ("<!--", "-->"), ("<?p ", "?>"), ("<![CDATA[", "]]>") })
        foreach (bool bom in new[] { false, true })
        {
            string prefix = $"<?xml version='1.0' encoding='{codec}'?><r>" + open + "é";
            byte[] bytes = EncodeMarkup(codec, prefix + "😀tail" + close + "</r>", bom);
            int failureAt = EncodeMarkup(codec, prefix, bom).Length + 1;
            foreach (bool decoderException in new[] { false, true })
            foreach (int buffer in new[] { 1, 64 })
            foreach (var (cut, chunk) in Partitions(bytes.Length))
            {
                Exception failure = decoderException ? new DecoderFallbackException("source fault") : new IOException("source fault");
                using var source = new BoundaryStream(bytes, cut, chunk) { FailureAt = failureAt, Failure = failure };
                using var reader = new Utf16ConformanceXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
                ReadDeclaration(reader); reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
                source.Observe = () => AssertUnpublished(reader);
                TestRecord.Exception(() => { reader.Read(); }).ShouldBeSameAs(failure); source.Position.ShouldBe(failureAt);
                AssertTerminal(reader, source);
            }
        }
    }

    private static byte[] EncodeMarkup(string codec, string document, bool bom)
    {
        Encoding encoding = codec switch
        {
            "utf-16le" => new UnicodeEncoding(false, bom, true), "utf-16be" => new UnicodeEncoding(true, bom, true),
            "utf-32le" => new UTF32Encoding(false, bom, true), "utf-32be" => new UTF32Encoding(true, bom, true),
            _ => throw new ArgumentOutOfRangeException(nameof(codec))
        };
        return encoding.GetPreamble().Concat(encoding.GetBytes(document)).ToArray();
    }

    private static void ReadDeclaration(CoreXmlReader reader)
    {
        reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.XmlDeclaration);
        reader.Name.ShouldBe("xml"); reader.NamespaceURI.ShouldBeEmpty(); reader.Depth.ShouldBe(0);
    }

    private static void ReadDeclaration(XmlReader reader)
    {
        reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(XmlNodeType.XmlDeclaration);
        reader.Name.ShouldBe("xml"); reader.NamespaceURI.ShouldBeEmpty(); reader.Depth.ShouldBe(0);
    }

    private static void AssertUnpublished(Utf16ConformanceXmlReader reader)
    {
        reader.NodeType.ShouldBe(CoreXmlNodeType.None); reader.Value.ShouldBeEmpty(); reader.AttributeCount.ShouldBe(0);
    }

    private static void AssertTerminal(Utf16ConformanceXmlReader reader, BoundaryStream source)
    {
        reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.EOF.ShouldBeFalse();
        AssertUnpublished(reader); reader.Name.ShouldBeEmpty(); reader.Input.EntityDepth.ShouldBe(0);
        int calls = source.ReadCalls; reader.Read().ShouldBeFalse(); reader.Read().ShouldBeFalse(); source.ReadCalls.ShouldBe(calls);
        AssertClosedWithoutSourceIO(reader, source);
    }

    private static void AssertClosedWithoutSourceIO(Utf16ConformanceXmlReader reader, BoundaryStream source)
    {
        int calls = source.ReadCalls; reader.Close(); reader.Close(); reader.ReadState.ShouldBe(CoreXmlReadState.Closed);
        reader.Read().ShouldBeFalse(); source.ReadCalls.ShouldBe(calls); source.CanRead.ShouldBeTrue();
    }

    // Stream transport partitions, not ReadOnlySequence or nonfinal parser checkpoints.
    private static IEnumerable<(int Cut, int Chunk)> Partitions(int length)
    {
        yield return (length, int.MaxValue);
        for (int cut = 1; cut < length; cut++) yield return (cut, int.MaxValue);
        yield return (length, 1);
    }

    private sealed class BoundaryStream(byte[] bytes, int cut, int chunk) : MemoryStream(bytes, writable: false)
    {
        internal int ReadCalls { get; private set; }
        internal Action? Observe { get; set; }
        internal long FailureAt { get; init; } = long.MaxValue;
        internal Exception? Failure { get; init; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            ReadCalls++; Observe?.Invoke();
            if (Position >= FailureAt) throw Failure!;
            long end = Math.Min(Position < cut ? cut : Length, FailureAt);
            return base.Read(buffer, offset, Math.Min(count, Math.Min(chunk, (int)(end - Position))));
        }
    }
}
