using System.Security.Cryptography;
using System.Text;
using System.Text.Xml.Experimental.Reader;
using System.Xml;
using Xunit;
using RecordingReader = SystemTextXml.Tests.CandidateReaderTests.RecordingReader;

namespace SystemTextXml.Tests;

public sealed class DtdUnresolvedReferenceTests
{
    private const string Base = "urn:stx:reference-test";
    public static IEnumerable<object?[]> Occurrences()
    {
        foreach (string context in new[] { "Content", "AttributeValue", "AttributeDefault" })
        foreach (string? standalone in new string?[] { null, "yes", "no" })
        foreach (string pe in new[] { "none", "before", "after" }) yield return [context, standalone, pe];
    }

    [Theory]
    [MemberData(nameof(Occurrences))]
    public void Context_location_and_admitted_PE_history_describe_the_occurrence_not_future_text(string context, string? standalone, string pe)
    {
        string declaration = standalone is null ? "" : "<?xml version='1.0' standalone='" + standalone + "'?>\r\n";
        string owner = context == "AttributeDefault" ? "<!ATTLIST r a CDATA '&missing;'>" : "<!ENTITY e '&missing;'>";
        const string parameter = "<!ENTITY % p ''>%p;";
        string subset = pe == "before" ? parameter + owner : owner + (pe == "after" ? parameter : "");
        string body = context == "Content" ? "<r>&e;</r>" : context == "AttributeValue" ? "<r a='&e;'/>" : "<r/>";
        string xml = declaration + "<!DOCTYPE r [\n" + subset + "\n]>\n" + body;
        // M23 also rejects raw missing bindings with no PE references; original matrix inputs stay.
        bool declarationFailure = (standalone == "yes" || pe == "none") && context != "AttributeDefault";
        // Otherwise EntityValue expansion is deferred: lexically later PEs run before document use.
        bool admitted = pe == "before" || (pe == "after" && context != "AttributeDefault");
        long entityId = context == "AttributeDefault" ? 0 : admitted ? 2 : 1;
        var expected = Position(xml, xml.IndexOf("&missing;", StringComparison.Ordinal), entityId);
        foreach (int chunk in new[] { 1, 7, 64 })
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new RecordingReader(xml, chunk); using var stream = new ChunkStream(Encoding.UTF8.GetBytes(xml), chunk);
            using var reader = bytes ? new CandidateXmlReader(stream, true, bufferSize: chunk, baseUri: Base) : new CandidateXmlReader(text, true, bufferSize: chunk, baseUri: Base);
            var error = Assert.Throws<ParserFailure>(() => Drain(reader));
            if (declarationFailure)
            {
                Assert.Equal(ParserErrorCode.MalformedSubset, error.Code); Assert.Null(error.UnresolvedReference);
                Assert.Contains(standalone == "yes" ? "Standalone EntityValue references undeclared entity 'missing'."
                    : "EntityValue references undeclared entity 'missing' in an internal subset without parameter entity references.", error.Message);
                Assert.Equal(expected with { EntityId = 0 }, error.Location);
                Assert.Equal(expected.Line, error.LineNumber); Assert.Equal(expected.Column, error.LinePosition);
                Assert.Null(reader.Dtd); Assert.Equal(0, reader.Input.Budget.EntityCharacters); // The admitted PE is empty; e is never expanded.
            }
            else
            {
                AssertReference(error, "missing", context, expected, admitted, false);
                Assert.Equal(context == "AttributeDefault", reader.Dtd is null);
                Assert.Equal(context == "AttributeDefault" ? 0 : "&missing;".Length, reader.Input.Budget.EntityCharacters);
            }
            Assert.Equal(standalone is null ? (bool?)null : standalone == "yes", reader.Standalone);
            int calls = bytes ? stream.Calls : text.Requests.Count; Assert.True(calls > 0);
            if (bytes && chunk > 1) Assert.Contains(stream.Sizes, n => n > 1);
            AssertStable(reader, error);
            Assert.Equal(calls, bytes ? stream.Calls : text.Requests.Count);
            Assert.False(text.IsDisposed); Assert.False(stream.IsDisposed);
        }
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public void Ordinary_and_fixed_CDATA_and_tokenized_defaults_keep_default_context(bool fixedValue, bool tokenized)
    {
        string xml = "<!DOCTYPE r [<!ATTLIST r a " + (tokenized ? "NMTOKENS " : "CDATA ") + (fixedValue ? "#FIXED " : "") + "'&missing;'>]><r/>";
        using var reader = new CandidateXmlReader(new StringReader(xml), true, bufferSize: 1, baseUri: Base);
        var error = Assert.Throws<ParserFailure>(() => Drain(reader));
        AssertReference(error, "missing", "AttributeDefault", Position(xml, xml.IndexOf('&'), 0), false, false); Assert.Null(reader.Dtd);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void PE_frame_metadata_is_current_frame_not_general_entity_declaration_ancestry(bool nestedGeneral)
    {
        string xml = "<!DOCTYPE r [" + (nestedGeneral ? "<!ENTITY g '&missing;'>" : "") +
            "<!ENTITY % p \"<!ATTLIST r a CDATA '&#38;" + (nestedGeneral ? "g" : "missing") + ";'>\">%p;]><r/>";
        foreach (int chunk in new[] { 1, 7, 64 })
        {
            using var input = new StringReader(xml); using var reader = new CandidateXmlReader(input, true, bufferSize: chunk, baseUri: Base);
            var error = Assert.Throws<ParserFailure>(() => Drain(reader));
            int index = xml.IndexOf(nestedGeneral ? "&missing;" : "&#38;missing;", StringComparison.Ordinal);
            AssertReference(error, "missing", "AttributeDefault", Position(xml, index, nestedGeneral ? 2 : 1), true, !nestedGeneral);
            Assert.Null(reader.Dtd); AssertStable(reader, error);
        }
    }

    [Fact]
    public void Attribute_markup_supplied_by_a_general_entity_is_not_mislabeled_as_content()
    {
        const string xml = "<!DOCTYPE r [<!ENTITY e \"<child a='&missing;'/>\">]><r>&e;</r>";
        using var reader = new CandidateXmlReader(new StringReader(xml), true, bufferSize: 1, baseUri: Base);
        var error = Assert.Throws<ParserFailure>(() => Drain(reader));
        AssertDeclaration(error, reader, Position(xml, xml.IndexOf("&missing;", StringComparison.Ordinal), 0));
        // A CharRef-produced ampersand is not raw EntityValue syntax; later attribute parsing recognizes it.
        const string legalDeclaration = "<!DOCTYPE r [<!ENTITY e \"<child a='&#38;missing;'/>\">]><r>&e;</r>";
        using var later = new CandidateXmlReader(new StringReader(legalDeclaration), true, bufferSize: 1, baseUri: Base);
        var actual = Assert.Throws<ParserFailure>(() => Drain(later));
        Assert.NotNull(later.Dtd);
        AssertReference(actual, "missing", "AttributeValue", Position(legalDeclaration, legalDeclaration.IndexOf("&#38;", StringComparison.Ordinal), 1), false, false);
    }

    [Fact]
    public void Shared_failure_does_not_append_erase_expand_or_charge_a_missing_replacement()
    {
        using var source = new RecordingReader("&missing;", 1);
        using var input = new ParserInput(source, documentLimit: 9, entityLimit: 1, bufferSize: 1, baseUri: Base);
        var value = new StringBuilder("kept"); var lexer = new InternalSubsetReader(input);
        var error = Assert.Throws<ParserFailure>(() => lexer.ReadValueReference(value, EntityReferenceContext.Content));
        Assert.Equal("kept", value.ToString()); AssertReference(error, "missing", "Content", new(Base, 1, 1, 0), false, false);
        Assert.Equal(9, input.Budget.DocumentCharacters); Assert.Equal(0, input.Budget.EntityCharacters); Assert.Equal(0, input.EntityDepth);
        Assert.Equal(new SourceLocation(Base, 1, 10, 0), input.Location); // Diagnostic location does not rewind the consumed cursor.
        int calls = source.Requests.Count; Assert.Equal(-1, input.Read()); input.Dispose(); Assert.Equal(calls, source.Requests.Count); Assert.False(source.IsDisposed);
    }

    [Fact]
    public void Bypass_forward_references_predefined_and_CharRef_output_keep_their_existing_processing_passes()
    {
        const string xml = "<!DOCTYPE r [<!ENTITY unused '&missing;'><!ENTITY e '&later;'><!ENTITY later 'ok'><!ATTLIST r d CDATA '&#38;missing;'>]>" +
            "<r a='&#38;missing; &amp;missing;'>&e;&#38;missing;&amp;missing;<![CDATA[&missing;]]><!--&missing;--><?p &missing;?></r>";
        foreach (int chunk in new[] { 1, 7, 64 })
        {
            using var invalid = new CandidateXmlReader(new StringReader(xml), true, bufferSize: chunk, baseUri: Base);
            AssertDeclaration(Assert.Throws<ParserFailure>(() => Drain(invalid)), invalid, Position(xml, xml.IndexOf("&missing;", StringComparison.Ordinal), 0));
            const string bound = "<!DOCTYPE r [<!ENTITY missing 'not-used'><!ENTITY unused '&missing;'><!ENTITY e '&later;'><!ENTITY later 'ok'><!ATTLIST r d CDATA '&#38;missing;'>]>" +
                "<r a='&#38;missing; &amp;missing;'>&e;&#38;missing;&amp;missing;<![CDATA[&missing;]]><!--&missing;--><?p &missing;?></r>";
            using var reader = new CandidateXmlReader(new StringReader(bound), true, bufferSize: chunk);
            var events = new List<(XmlNodeType Type, string Value)>();
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element) { Assert.Equal("&missing; &missing;", reader.GetAttribute("a")); Assert.Equal("&missing;", reader.GetAttribute("d")); }
                events.Add((reader.NodeType, reader.Value));
            }
            Assert.Equal("&missing;", reader.Dtd!.Entities[("unused", false)].Text);
            Assert.Contains((XmlNodeType.Text, "ok&missing;&missing;"), events); Assert.Contains((XmlNodeType.CDATA, "&missing;"), events);
            Assert.Contains((XmlNodeType.Comment, "&missing;"), events); Assert.Contains((XmlNodeType.ProcessingInstruction, "&missing;"), events);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void First_binding_is_used_without_looking_ahead_or_replacing_it_with_a_later_definition(bool missingFirst)
    {
        string xml = "<!DOCTYPE r [" + (missingFirst ? "<!ENTITY e '&missing;'><!ENTITY e 'ok'>" : "<!ENTITY e 'ok'><!ENTITY e '&missing;'>") + "]><r>&e;</r>";
        using var invalid = new CandidateXmlReader(new StringReader(xml), true, bufferSize: 1, baseUri: Base);
        AssertDeclaration(Assert.Throws<ParserFailure>(() => Drain(invalid)), invalid, Position(xml, xml.IndexOf("&missing;", StringComparison.Ordinal), 0));
        string deferred = "<!DOCTYPE r [" + (missingFirst ? "<!ENTITY e '&#38;missing;'><!ENTITY e 'ok'>" : "<!ENTITY e 'ok'><!ENTITY e '&#38;missing;'>") + "]><r>&e;</r>";
        using var reader = new CandidateXmlReader(new StringReader(deferred), true, bufferSize: 1, baseUri: Base);
        if (missingFirst)
        {
            var error = Assert.Throws<ParserFailure>(() => Drain(reader));
            AssertReference(error, "missing", "Content", Position(deferred, deferred.IndexOf("&#38;", StringComparison.Ordinal), 1), false, false);
            Assert.NotNull(reader.Dtd);
        }
        else { var values = new List<string>(); while (reader.Read()) if (reader.NodeType == XmlNodeType.Text) values.Add(reader.Value); Assert.Equal("ok", Assert.Single(values)); }
    }

    [Theory]
    [InlineData("<r>&missing</r>", "MalformedSubset")]
    [InlineData("<r>&</r>", "MalformedSubset")]
    [InlineData("<r>&#x;</r>", "MalformedSubset")]
    [InlineData("<r>&#0;</r>", "MalformedSubset")]
    [InlineData("<r>&missing", "TruncatedToken")]
    [InlineData("<r a='&missing'/>", "MalformedSubset")]
    [InlineData("<!DOCTYPE r [<!ENTITY e SYSTEM 'urn:blocked'>]><r>&e;</r>", "ExternalResource")]
    [InlineData("<!DOCTYPE r [<!ENTITY % p SYSTEM 'urn:blocked'>%p;]><r/>", "ExternalResource")]
    [InlineData("<!DOCTYPE r [<!ENTITY e SYSTEM '' NDATA n>]><r>&e;</r>", "MalformedSubset")]
    [InlineData("<!DOCTYPE r [<!ENTITY e SYSTEM '' NDATA n><!ENTITY unused '&e;'>]><r/>", "MalformedSubset")]
    [InlineData("<!DOCTYPE r [<!ENTITY e '&e;'>]><r>&e;</r>", "RecursiveEntity")]
    [InlineData("<!DOCTYPE r [%missing;]><r/>", "MalformedSubset")]
    public void Other_failure_kinds_do_not_fabricate_unresolved_general_occurrences(string xml, string code)
    {
        foreach (int chunk in new[] { 1, 7, 64 })
        {
            using var reader = new CandidateXmlReader(new StringReader(xml), true, bufferSize: chunk);
            var error = Assert.Throws<ParserFailure>(() => Drain(reader));
            Assert.Equal(Enum.Parse<ParserErrorCode>(code), error.Code); Assert.Null(error.UnresolvedReference); AssertStable(reader, error);
        }
    }

    [Theory]
    [InlineData("document")] [InlineData("entity")] [InlineData("depth")]
    public void Admission_quota_failure_precedes_a_possible_unresolved_replacement(string quota)
    {
        const string xml = "<!DOCTYPE r [<!ENTITY e '&f;'><!ENTITY f '&missing;'>]><r>&e;</r>";
        using var reader = new CandidateXmlReader(new StringReader(xml), true, documentLimit: quota == "document" ? 1 : 1000,
            entityLimit: quota == "entity" ? 1 : 1000, entityDepthLimit: quota == "depth" ? 1 : 64, bufferSize: 1);
        var error = Assert.Throws<ParserFailure>(() => Drain(reader));
        var expected = quota == "document" ? ParserErrorCode.DocumentLimit : quota == "entity" ? ParserErrorCode.EntityLimit : ParserErrorCode.EntityNestingLimit;
        if (quota == "document") { Assert.Equal(expected, error.Code); AssertStable(reader, error); }
        else AssertDeclaration(error, reader, Position(xml, xml.IndexOf("&missing;", StringComparison.Ordinal), 0) with { BaseUri = "" });
        Assert.Null(error.UnresolvedReference); Assert.Equal(0, reader.Input.EntityDepth);
        const string deferred = "<!DOCTYPE r [<!ENTITY e '&f;'><!ENTITY f '&#38;missing;'>]><r>&e;</r>";
        using var later = new CandidateXmlReader(new StringReader(deferred), true, documentLimit: quota == "document" ? 1 : 1000,
            entityLimit: quota == "entity" ? 1 : 1000, entityDepthLimit: quota == "depth" ? 1 : 64, bufferSize: 1);
        var actual = Assert.Throws<ParserFailure>(() => Drain(later));
        Assert.Equal(expected, actual.Code); Assert.Null(actual.UnresolvedReference); AssertStable(later, actual);
        if (quota != "document") Assert.NotNull(later.Dtd);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Decoder_errors_are_not_reported_as_unresolved_references(bool unsupported)
    {
        byte[] bytes = unsupported ? Encoding.UTF8.GetBytes("<?xml version='1.0' encoding='unknown-encoding'?><r/>") : [60, 114, 62, 255, 60, 47, 114, 62];
        using var stream = new ChunkStream(bytes, 1); using var reader = new CandidateXmlReader(stream, bufferSize: 1);
        var error = Assert.Throws<ParserFailure>(() => Drain(reader)); Assert.Equal(unsupported ? ParserErrorCode.UnsupportedEncoding : ParserErrorCode.InvalidEncoding, error.Code);
        Assert.Null(error.UnresolvedReference); AssertStable(reader, error); Assert.False(stream.IsDisposed);
    }

    [Fact]
    public void Source_exception_identity_and_swallowed_reentrancy_keep_their_own_failure_paths()
    {
        using var source = new RecordingReader("<r>&missing;</r>", 1); using var reader = new CandidateXmlReader(source, bufferSize: 1);
        Assert.True(reader.Read()); var sentinel = new IOException("source sentinel"); source.BeforeRead = () => throw sentinel;
        Assert.Same(sentinel, Assert.Throws<IOException>(() => reader.Read())); Assert.Equal(ReadState.Error, reader.ReadState); Assert.False(reader.Read());
        using var otherSource = new RecordingReader("<r>&missing;</r>", 1); using var other = new CandidateXmlReader(otherSource, bufferSize: 1);
        Assert.True(other.Read()); otherSource.SwallowCallbackError = true; otherSource.BeforeRead = () => other.Read();
        var error = Assert.Throws<ParserFailure>(() => other.Read()); Assert.Equal(ParserErrorCode.ReentrantOperation, error.Code); Assert.Null(error.UnresolvedReference);
        AssertStable(other, error); Assert.False(source.IsDisposed); Assert.False(otherSource.IsDisposed);
    }

    [CorpusFact]
    public void Original_E13_keeps_its_unresolved_content_and_acceptance_mismatch_without_empty_substitution()
    {
        string root = Path.GetFullPath(Environment.GetEnvironmentVariable("STX_XML5_CORPUS_ROOT")!);
        string path = XmlConformance.LocalCatalogResolver.CheckedPath(root, new Uri(Path.Combine(root, "eduni/errata-3e/E13.xml")));
        byte[] bytes = new byte[252];
        using (var file = File.OpenRead(path)) { file.ReadExactly(bytes); Assert.Equal(-1, file.ReadByte()); }
        Assert.Equal("40470ff5f2281476ed4521e066d85122e9cc240f1fa916f97bd095644540fa14", Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        foreach (int chunk in new[] { 1, 7, 64 })
        {
            using var stream = new ChunkStream(bytes, chunk); using var reader = new CandidateXmlReader(stream, true, bufferSize: chunk, baseUri: Base);
            var error = Assert.Throws<ParserFailure>(() => Drain(reader));
            AssertReference(error, "ent2", "Content", new(Base, 7, 6, 0), true, false); Assert.Null(reader.Standalone);
            Assert.True(reader.Dtd!.HasParameterEntityReferences); AssertStable(reader, error); Assert.False(stream.IsDisposed);
        }
    }

    private static SourceLocation Position(string text, int index, long entityId)
    {
        int line = 1, column = 1; bool cr = false;
        foreach (char ch in text.AsSpan(0, index))
        {
            if (ch == '\r' || (ch == '\n' && !cr)) { line++; column = 1; } else if (ch != '\n') column++;
            cr = ch == '\r';
        }
        return new(Base, line, column, entityId);
    }
    private static void AssertDeclaration(ParserFailure error, CandidateXmlReader reader, SourceLocation location)
    {
        Assert.Equal(ParserErrorCode.MalformedSubset, error.Code); Assert.Null(error.UnresolvedReference);
        Assert.Contains("EntityValue references undeclared entity 'missing' in an internal subset without parameter entity references.", error.Message);
        Assert.Equal(location, error.Location); Assert.Null(reader.Dtd); Assert.Equal(0, reader.Input.Budget.EntityCharacters); AssertStable(reader, error);
    }

    private static void AssertReference(ParserFailure error, string name, string context, SourceLocation location, bool hasPe, bool inPe)
    {
        Assert.Equal(ParserErrorCode.MalformedSubset, error.Code); var reference = Assert.IsType<UnresolvedEntityReference>(error.UnresolvedReference);
        Assert.Equal(name, reference.Name); Assert.Equal(Enum.Parse<EntityReferenceContext>(context), reference.Context); Assert.Equal(location, reference.Location); Assert.Equal(location, error.Location);
        Assert.Equal(location.Line, error.LineNumber); Assert.Equal(location.Column, error.LinePosition);
        Assert.Equal(hasPe, reference.HasParameterEntityReferences); Assert.Equal(inPe, reference.IsInParameterEntity);
        Assert.Contains("Undefined " + (context == "Content" ? "content" : "attribute-value") + " entity '" + name + "'", error.Message);
    }
    private static void AssertStable(CandidateXmlReader reader, ParserFailure error)
    {
        var reference = error.UnresolvedReference; var location = reader.Input.Location;
        long document = reader.Input.Budget.DocumentCharacters, entities = reader.Input.Budget.EntityCharacters;
        Assert.Equal(ReadState.Error, reader.ReadState); Assert.Equal(ParserInputState.Error, reader.Input.State); Assert.Equal(0, reader.Input.EntityDepth);
        for (int i = 0; i < 8; i++) { Assert.Same(reference, error.UnresolvedReference); Assert.False(reader.Read()); Assert.Equal(location, reader.Input.Location); }
        reader.Close(); reader.Close(); Assert.Equal(ReadState.Closed, reader.ReadState); Assert.Same(reference, error.UnresolvedReference);
        Assert.Equal(document, reader.Input.Budget.DocumentCharacters); Assert.Equal(entities, reader.Input.Budget.EntityCharacters);
    }
    private static void Drain(CandidateXmlReader reader) { while (reader.Read()) { } }
    private sealed class ChunkStream(byte[] bytes, int chunk) : MemoryStream(bytes)
    {
        internal int Calls { get; private set; }
        internal bool IsDisposed { get; private set; }
        internal List<int> Sizes { get; } = [];
        public override int Read(byte[] buffer, int offset, int count) { Calls++; int read = base.Read(buffer, offset, Math.Min(count, chunk)); Sizes.Add(read); return read; }
        protected override void Dispose(bool disposing) { IsDisposed = true; base.Dispose(disposing); }
    }
}
