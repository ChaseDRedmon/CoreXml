using System.Text;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using Xunit;
using RecordingReader = SystemTextXml.Tests.CandidateReaderTests.RecordingReader;

namespace SystemTextXml.Tests;

public sealed class DtdEntityValueReferenceTests
{
    // Historical method names retain case IDs; assertions follow A3-P deferral/profile policy.
    // XML §4.4.9 calls this an error (E55 is TYPE=error), not a new mandatory WFC/validity check.
    [Theory]
    [InlineData("<!ENTITY u SYSTEM 'unused' NDATA n><!ENTITY owner '&u;'>")]
    [InlineData("<!ENTITY owner '&u;'><!ENTITY u SYSTEM 'unused' NDATA n>")]
    [InlineData("<!ENTITY % owner '&u;'><!ENTITY u SYSTEM 'unused' NDATA n>")]
    [InlineData("<!ENTITY owner 'first'><!ENTITY owner '&u;'><!ENTITY u SYSTEM 'unused' NDATA n>")]
    [InlineData("<!ENTITY % owner 'first'><!ENTITY % owner '&u;'><!ENTITY u SYSTEM 'unused' NDATA n>")]
    [InlineData("<!ENTITY owner '&u;'><!ENTITY owner '&u;'><!ENTITY u SYSTEM 'unused' NDATA n>")]
    [InlineData("<!ENTITY a '&b;'><!ENTITY b '&u;'><!ENTITY u SYSTEM 'unused' NDATA n>")]
    [InlineData("<!ENTITY % u 'separate'><!ENTITY owner '&u;'><!ENTITY u SYSTEM '' NDATA missing>")]
    [InlineData("<!ENTITY owner '&u;'><!ENTITY u PUBLIC '' '' NDATA n>")]
    [InlineData("<!ENTITY % p \"<!ENTITY owner '&#38;u;'>\">%p;<!ENTITY u SYSTEM 'unused' NDATA n>")]
    public void Recognized_tokens_in_all_source_declarations_are_checked_before_publication(string subset)
    {
        foreach (int buffer in new[] { 1, 7, 64 })
        foreach (bool projection in new[] { false, true })
        {
            using var source = new RecordingReader(subset, 1);
            using var input = new ParserInput(source, bufferSize: buffer);
            object? result = null;
            var lexer = new InternalSubsetReader(input);
            var failure = Assert.Throws<ParserFailure>(() => result = projection ? lexer.ReadAll() : lexer.ReadModel());
            Assert.Null(result);
            Assert.Equal(ParserErrorCode.UnparsedEntityInEntityValue, failure.Code);
            Assert.Contains("EntityValue cannot reference unparsed entity 'u'", failure.Message);
            AssertTerminal(input, source);
        }
    }

    [Theory]
    [InlineData("<!ENTITY owner '&#38;u;'>", "&u;")]
    [InlineData("<!ENTITY owner '&#x26;u;'>", "&u;")]
    [InlineData("<!ENTITY owner '&#38;#38;u;'>", "&#38;u;")]
    [InlineData("<!ENTITY % p \"<!ENTITY owner '&#38;#38;u;'>\">%p;", "&u;")]
    [InlineData("<!ENTITY owner '&b;'><!ENTITY b '&#38;u;'>", "&b;")]
    [InlineData("<!ENTITY owner '&missing;'>", "&missing;")]
    [InlineData("<!ENTITY owner '&external;'><!ENTITY external SYSTEM 'https://never-request.invalid/'>", "&external;")]
    [InlineData("<!ENTITY owner '&owner;'>", "&owner;")]
    [InlineData("<!ENTITY owner '&b;'><!ENTITY b '&owner;'>", "&b;")]
    [InlineData("<!ENTITY owner '&amp;&lt;&gt;&apos;&quot;'>", "&amp;&lt;&gt;&apos;&quot;")]
    public void Non_targets_and_CharRef_output_remain_deferred_without_text_rescanning(string declarations, string expected)
    {
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            string subset = "<!ENTITY u SYSTEM 'unused' NDATA n>" + declarations;
            using var source = new RecordingReader(subset, 1);
            int expanded = declarations.StartsWith("<!ENTITY % p", StringComparison.Ordinal) ? "<!ENTITY owner '&#38;u;'>".Length : 0;
            using var input = new ParserInput(source, documentLimit: subset.Length + expanded, entityLimit: 1_000, bufferSize: buffer);
            var model = new InternalSubsetReader(input).ReadModel();
            Assert.Equal(expected, model.Entities[("owner", false)].Text);
            Assert.Equal(ParserInputState.EndOfInput, input.State);
            Assert.Equal(0, input.EntityDepth);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void First_general_target_binding_wins_across_all_three_kinds(int first)
    {
        string[] definitions = ["<!ENTITY u 'parsed'>", "<!ENTITY u SYSTEM 'external'>", "<!ENTITY u SYSTEM 'unparsed' NDATA n>"];
        foreach (int later in new[] { 0, 1, 2 })
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            string subset = "<!ENTITY owner '&u;'>" + definitions[first] + definitions[later] + "<!ENTITY % u SYSTEM 'separate'>";
            using var input = new ParserInput(new StringReader(subset), bufferSize: buffer);
            var lexer = new InternalSubsetReader(input);
            if (first == 2)
                Assert.Equal(ParserErrorCode.UnparsedEntityInEntityValue, Assert.Throws<ParserFailure>(() => lexer.ReadModel()).Code);
            else
            {
                var model = lexer.ReadModel();
                Assert.False(model.Entities[("u", false)].IsUnparsed);
                Assert.Equal(first == 1, model.Entities[("u", false)].IsExternal);
                Assert.True(model.Entities[("u", true)].IsExternal);
            }
        }
    }

    [Fact]
    public void Parameter_only_target_is_not_a_general_binding()
    {
        using var input = new ParserInput(new StringReader("<!ENTITY owner '&u;'><!ENTITY % u SYSTEM 'separate'>"));
        var model = new InternalSubsetReader(input).ReadModel();
        Assert.Equal("&u;", model.Entities[("owner", false)].Text);
        Assert.True(model.Entities[("u", true)].IsExternal);
        Assert.Equal(ParserInputState.EndOfInput, input.State);
        Assert.Equal(0, input.Budget.EntityCharacters);
    }

    [Fact]
    public void Unused_PE_text_and_non_EntityValue_contexts_are_not_rescanned()
    {
        const string subset = "<!ENTITY u SYSTEM 'unused' NDATA n>" +
            "<!ENTITY % unused \"<!ENTITY owner '&#38;u;'>\">" +
            "<!ENTITY % comments \"<!--&#38;u;--><?pi &#38;u;?>\">%comments;" +
            "<!--&u;--><?pi &u;?><!NOTATION n SYSTEM '&u;'><!ENTITY external SYSTEM '&u;'>";
        int comments = 0, instructions = 0;
        using var input = new ParserInput(new StringReader(subset), bufferSize: 1);
        var model = new InternalSubsetReader(input, (_, _) => comments++, (_, _, _) => instructions++).ReadModel();
        Assert.False(model.Entities.ContainsKey(("owner", false)));
        Assert.Equal("<!ENTITY owner '&u;'>", model.Entities[("unused", true)].Text);
        Assert.Equal(2, comments); Assert.Equal(2, instructions);
        Assert.Equal("&u;", model.Entities[("external", false)].SystemId);
        Assert.Equal("&u;", model.Notations["n"].SystemId);
    }

    [Fact]
    public void Legal_predefined_declarations_do_not_change_bypass_semantics()
    {
        const string subset = "<!ENTITY amp '&#38;#38;'><!ENTITY lt '&#38;#60;'><!ENTITY gt '&#62;'>" +
            "<!ENTITY apos '&#39;'><!ENTITY quot '&#34;'><!ENTITY owner '&amp;&lt;&gt;&apos;&quot;'>";
        using var input = new ParserInput(new StringReader(subset), bufferSize: 1);
        Assert.Equal("&amp;&lt;&gt;&apos;&quot;", new InternalSubsetReader(input).ReadModel().Entities[("owner", false)].Text);
    }

    [Fact]
    public void Deferred_diagnostic_reports_first_offending_recognized_token_at_its_opening()
    {
        const string subset = "<!ENTITY owner '&missing;\r\n &v;&u;'><!ENTITY u SYSTEM 'u' NDATA n><!ENTITY v SYSTEM 'v' NDATA n>";
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            using var source = new RecordingReader(subset, 1);
            using var input = new ParserInput(source, bufferSize: buffer, baseUri: "not a URI []");
            var error = Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel());
            Assert.Equal(ParserErrorCode.UnparsedEntityInEntityValue, error.Code); Assert.Null(error.UnresolvedReference);
            Assert.Contains("EntityValue cannot reference unparsed entity 'v'.", error.Message);
            Assert.Equal(new SourceLocation("not a URI []", 2, 2, 0), error.Location);
            Assert.Equal(2, error.LineNumber); Assert.Equal(2, error.LinePosition);
            Assert.Equal(subset.Length, source.Supplied); Assert.Equal(subset.Length, input.Budget.DocumentCharacters);
            Assert.Equal(0, input.Budget.EntityCharacters); AssertTerminal(input, source);
        }
    }

    [Fact]
    public void Forward_bound_counterpart_preserves_unparsed_token_order_and_CRLF_location()
    {
        const string subset = "<!ENTITY owner '&missing;\r\n &v;&u;'><!ENTITY u SYSTEM 'u' NDATA n><!ENTITY v SYSTEM 'v' NDATA n><!ENTITY missing 'bound'>";
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            using var source = new RecordingReader(subset, 1);
            using var input = new ParserInput(source, bufferSize: buffer, baseUri: "not a URI []");
            var error = Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel());
            Assert.Equal(ParserErrorCode.UnparsedEntityInEntityValue, error.Code); Assert.Null(error.UnresolvedReference);
            Assert.Contains("EntityValue cannot reference unparsed entity 'v'.", error.Message);
            Assert.Equal(new SourceLocation("not a URI []", 2, 2, 0), error.Location);
            Assert.Equal(2, error.LineNumber); Assert.Equal(2, error.LinePosition);
            Assert.Equal(subset.Length, source.Supplied); Assert.Equal(subset.Length, input.Budget.DocumentCharacters);
            Assert.Equal(0, input.Budget.EntityCharacters); AssertTerminal(input, source);
        }
    }

    [Fact]
    public void Reused_PE_keeps_the_first_reference_invocation_location_after_frames_are_popped()
    {
        const string subset = "<!ENTITY % p \"<!ENTITY owner '&#38;u;'>\">%p;%p;<!ENTITY u SYSTEM 'u' NDATA n>";
        const string replacement = "<!ENTITY owner '&u;'>";
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            using var source = new RecordingReader(subset, 1);
            using var input = new ParserInput(source, bufferSize: buffer, baseUri: "declared-here");
            var error = Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel());
            Assert.Equal(new SourceLocation("declared-here", 1, subset.IndexOf("&#38;", StringComparison.Ordinal) + 1, 1), error.Location);
            Assert.Equal(0, input.Location.EntityId); // The saved reference belongs to an already popped frame.
            Assert.Equal(subset.Length + 2 * replacement.Length, input.Budget.DocumentCharacters);
            Assert.Equal(2 * replacement.Length, input.Budget.EntityCharacters);
            AssertTerminal(input, source);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Candidate_DTD_failure_is_terminal_before_document_type_publication(bool bytes)
    {
        const string document = "<!DOCTYPE r [<!ENTITY owner '&u;'><!ENTITY u SYSTEM 'unused' NDATA n>]><r/>";
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            using var text = new RecordingReader(document, 1);
            using var stream = new OneByteStream(Encoding.UTF8.GetBytes(document));
            using var reader = bytes ? new CandidateXmlReader(stream, true, bufferSize: buffer, baseUri: "document", historicalExperimentalSemantics: true)
                : new CandidateXmlReader(text, true, bufferSize: buffer, baseUri: "document", historicalExperimentalSemantics: true);
            var error = Assert.Throws<ParserFailure>(() => reader.Read());
            Assert.Equal(new SourceLocation("document", 1, document.IndexOf("&u;", StringComparison.Ordinal) + 1, 0), error.Location);
            Assert.Equal(ParserErrorCode.UnparsedEntityInEntityValue, error.Code);
            Assert.Null(reader.Dtd); Assert.Equal(CoreXmlNodeType.None, reader.NodeType);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.Equal(0, reader.Input.EntityDepth);
            int calls = bytes ? stream.ReadCalls : text.Requests.Count;
            Assert.False(reader.Read()); Assert.False(reader.Read());
            reader.Close(); reader.Close();
            Assert.Equal(calls, bytes ? stream.ReadCalls : text.Requests.Count);
            Assert.False(stream.IsDisposed); Assert.False(text.IsDisposed);
        }
    }

    [Theory]
    [InlineData("<!ENTITY a '&#38;u;'><!ENTITY u SYSTEM 'unused' NDATA n>", "UnparsedEntityReference")]
    [InlineData("<!ENTITY a '&u;'><!ENTITY u SYSTEM 'unused'>", "ExternalResource")]
    [InlineData("<!ENTITY a '&a;'>", "RecursiveEntity")]
    [InlineData("<!ENTITY a '&missing;'>", "MalformedSubset")]
    public void Publication_does_not_replace_later_expansion_guards(string subset, string code)
    {
        using var reader = new CandidateXmlReader(new StringReader("<!DOCTYPE r [" + subset + "]><r>&a;</r>"), true, bufferSize: 1, historicalExperimentalSemantics: true);
        if (string.Equals(subset, "<!ENTITY a '&missing;'>", StringComparison.Ordinal))
        {
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.DocumentType, reader.NodeType);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
            var error = Assert.Throws<ParserFailure>(() => { while (reader.Read()) { } });
            Assert.Equal(Enum.Parse<ParserErrorCode>(code), error.Code);
            var reference = Assert.IsType<UnresolvedEntityReference>(error.UnresolvedReference);
            Assert.Equal("missing", reference.Name); Assert.Equal(EntityReferenceContext.Content, reference.Context);
            Assert.Equal(new SourceLocation("", 1, "<!DOCTYPE r [<!ENTITY a '".Length + 1, 1), error.Location);
            Assert.Equal(error.Location, reference.Location); Assert.False(reference.HasParameterEntityReferences); Assert.False(reference.IsInParameterEntity);
            Assert.Contains("Undefined content entity 'missing'.", error.Message);
            Assert.NotNull(reader.Dtd); Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.False(reader.Read()); return;
        }
        Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.DocumentType, reader.NodeType);
        Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
        Assert.Equal(Enum.Parse<ParserErrorCode>(code), Assert.Throws<ParserFailure>(() => { while (reader.Read()) { } }).Code);
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.False(reader.Read());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Publication_does_not_expand_or_double_charge_recognized_tokens(bool recognized)
    {
        string sourceValue = recognized ? "&#38;u;" : "&#38;#38;u;";
        string replacement = recognized ? "<!ENTITY owner '&u;'>" : "<!ENTITY owner '&#38;u;'>";
        string subset = "<!ENTITY % p \"<!ENTITY owner '" + sourceValue + "'>\">%p;<!ENTITY u SYSTEM 'u' NDATA n>";
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            using var exact = new ParserInput(new StringReader(subset), documentLimit: subset.Length + replacement.Length,
                entityLimit: replacement.Length, bufferSize: buffer);
            var lexer = new InternalSubsetReader(exact);
            if (recognized) Assert.Equal(ParserErrorCode.UnparsedEntityInEntityValue, Assert.Throws<ParserFailure>(() => lexer.ReadModel()).Code);
            else Assert.Equal("&u;", lexer.ReadModel().Entities[("owner", false)].Text);
            Assert.Equal(subset.Length + replacement.Length, exact.Budget.DocumentCharacters);
            Assert.Equal(replacement.Length, exact.Budget.EntityCharacters);
            using var shortDocument = new ParserInput(new StringReader(subset), documentLimit: subset.Length + replacement.Length - 1, bufferSize: buffer);
            Assert.Equal(ParserErrorCode.DocumentLimit, Assert.Throws<ParserFailure>(() => new InternalSubsetReader(shortDocument).ReadModel()).Code);
            using var shortEntity = new ParserInput(new StringReader(subset), entityLimit: replacement.Length - 1, bufferSize: buffer);
            Assert.Equal(ParserErrorCode.EntityLimit, Assert.Throws<ParserFailure>(() => new InternalSubsetReader(shortEntity).ReadModel()).Code);
        }
    }

    [Fact]
    public void Source_failure_before_EOF_takes_precedence_and_preserves_exception_identity()
    {
        var failure = new IOException("end of subset");
        using var source = new FailingEofReader("<!ENTITY a '&u;'><!ENTITY u SYSTEM 'u' NDATA n>", failure);
        using var input = new ParserInput(source, bufferSize: 1);
        DtdModel? model = null;
        Assert.Same(failure, Assert.Throws<IOException>(() => model = new InternalSubsetReader(input).ReadModel()));
        Assert.Null(model); Assert.Equal(ParserInputState.Error, input.State);
        int calls = source.Calls;
        Assert.Equal(-1, input.Read()); input.Dispose();
        Assert.Equal(calls, source.Calls); Assert.False(source.IsDisposed);
    }

    [Theory]
    [InlineData("<!ENTITY u SYSTEM 'u' NDATA n><!ENTITY a '&u;'><!ENTITY b '&'>", "MalformedSubset")]
    [InlineData("<!ENTITY u SYSTEM 'u' NDATA n><!ENTITY a '&u;'><!ENTITY b '&missing", "TruncatedToken")]
    public void Syntax_errors_precede_deferred_publication_checks(string subset, string code)
    {
        using var input = new ParserInput(new StringReader(subset), bufferSize: 1);
        var error = Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel());
        Assert.Equal(Enum.Parse<ParserErrorCode>(code), error.Code);
        Assert.DoesNotContain("EntityValue cannot reference", error.Message);
    }

    [Fact]
    public void Wide_repeated_references_do_not_require_graph_recursion_or_expansion()
    {
        string references = string.Concat(Enumerable.Repeat("&u;", 10_000));
        string subset = "<!ENTITY owner '" + references + "'><!ENTITY u SYSTEM 'u'>";
        using var input = new ParserInput(new StringReader(subset), documentLimit: subset.Length, entityLimit: 1, bufferSize: 7);
        Assert.Equal(references, new InternalSubsetReader(input).ReadModel().Entities[("owner", false)].Text);
        Assert.Equal(subset.Length, input.Budget.DocumentCharacters); Assert.Equal(0, input.Budget.EntityCharacters);
    }

    [CorpusFact, Trait("Category", "Corpus")]
    public void Original_E55_error_fixture_reports_the_deferred_reference_without_a_corpus_expectation_change()
    {
        string root = CorpusRepository.CorpusRoot;
        string path = XmlConformance.LocalCatalogResolver.CheckedPath(root,
            new Uri(Path.Combine(root, "eduni/errata-2e/E55.xml")));
        byte[] bytes = new byte[174];
        using (var source = File.OpenRead(path))
        {
            source.ReadExactly(bytes);
            Assert.Equal(-1, source.ReadByte()); // At most the pinned size plus one probe, not unbounded loading.
        }
        Assert.Equal("39d1a22f07a8cb4557b9687edcc71347f6aa1ad482bc2e11be2cd0c1d9ceed29",
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant());
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            using var source = new MemoryStream(bytes);
            using var reader = new CandidateXmlReader(source, true, bufferSize: buffer, historicalExperimentalSemantics: true);
            var error = Assert.Throws<ParserFailure>(() => reader.Read());
            Assert.Equal(ParserErrorCode.UnparsedEntityInEntityValue, error.Code);
            Assert.Contains("EntityValue cannot reference unparsed entity 'unparsed'", error.Message);
            Assert.Equal(3, error.Location.Line); Assert.Equal(16, error.Location.Column);
            Assert.Null(reader.Dtd); Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        }
    }

    private static void AssertTerminal(ParserInput input, RecordingReader source)
    {
        int calls = source.Requests.Count;
        Assert.Equal(ParserInputState.Error, input.State); Assert.Equal(0, input.EntityDepth);
        Assert.Equal(-1, input.Read()); Assert.Equal(-1, input.Peek());
        input.Dispose(); input.Dispose();
        Assert.Equal(calls, source.Requests.Count); Assert.False(source.IsDisposed);
    }

    private sealed class OneByteStream(byte[] bytes) : MemoryStream(bytes)
    {
        internal int ReadCalls { get; private set; }
        internal bool IsDisposed { get; private set; }
        public override int Read(byte[] buffer, int offset, int count) { ReadCalls++; return base.Read(buffer, offset, Math.Min(1, count)); }
        protected override void Dispose(bool disposing) { IsDisposed = true; base.Dispose(disposing); }
    }
    private sealed class FailingEofReader(string text, IOException failure) : StringReader(text)
    {
        internal int Calls { get; private set; }
        internal bool IsDisposed { get; private set; }
        public override int Read(char[] buffer, int index, int count)
        {
            Calls++;
            int read = base.Read(buffer, index, Math.Min(1, count));
            if (read == 0) throw failure;
            return read;
        }
        protected override void Dispose(bool disposing) { IsDisposed = true; base.Dispose(disposing); }
    }
}
