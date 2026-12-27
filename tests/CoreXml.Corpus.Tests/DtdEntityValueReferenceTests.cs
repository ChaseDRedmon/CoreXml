using System.Text;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class DtdEntityValueReferenceTests
{
    [TestCase("<!ENTITY u SYSTEM 'unused' NDATA n><!ENTITY owner '&u;'>")]
    [TestCase("<!ENTITY owner '&u;'><!ENTITY u SYSTEM 'unused' NDATA n>")]
    [TestCase("<!ENTITY % owner '&u;'><!ENTITY u SYSTEM 'unused' NDATA n>")]
    [TestCase("<!ENTITY owner 'first'><!ENTITY owner '&u;'><!ENTITY u SYSTEM 'unused' NDATA n>")]
    [TestCase("<!ENTITY % owner 'first'><!ENTITY % owner '&u;'><!ENTITY u SYSTEM 'unused' NDATA n>")]
    [TestCase("<!ENTITY owner '&u;'><!ENTITY owner '&u;'><!ENTITY u SYSTEM 'unused' NDATA n>")]
    [TestCase("<!ENTITY a '&b;'><!ENTITY b '&u;'><!ENTITY u SYSTEM 'unused' NDATA n>")]
    [TestCase("<!ENTITY % u 'separate'><!ENTITY owner '&u;'><!ENTITY u SYSTEM '' NDATA missing>")]
    [TestCase("<!ENTITY owner '&u;'><!ENTITY u PUBLIC '' '' NDATA n>")]
    [TestCase("<!ENTITY % p \"<!ENTITY owner '&#38;u;'>\">%p;<!ENTITY u SYSTEM 'unused' NDATA n>")]
    public void Recognized_tokens_in_all_source_declarations_are_checked_before_publication(string subset)
    {
        foreach (int buffer in new[] { 1, 7, 64 })
        foreach (bool projection in new[] { false, true })
        {
            using var source = new RecordingReader(subset, 1);
            using var input = new Utf16ParserInput(source, bufferSize: buffer);
            object? result = null;
            var lexer = new InternalSubsetReader(input);
            var failure = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => result = projection ? lexer.ReadAll() : lexer.ReadModel());
            result.ShouldBeNull();
            failure.Code.ShouldBe(ParserErrorCode.UnparsedEntityInEntityValue);
            failure.Message.ShouldContain("EntityValue cannot reference unparsed entity 'u'",Shouldly.Case.Sensitive);
            AssertTerminal(input, source);
        }
    }
    [TestCase("<!ENTITY owner '&#38;u;'>","&u;")]
    [TestCase("<!ENTITY owner '&#x26;u;'>","&u;")]
    [TestCase("<!ENTITY owner '&#38;#38;u;'>","&#38;u;")]
    [TestCase("<!ENTITY % p \"<!ENTITY owner '&#38;#38;u;'>\">%p;","&u;")]
    [TestCase("<!ENTITY owner '&b;'><!ENTITY b '&#38;u;'>","&b;")]
    [TestCase("<!ENTITY owner '&missing;'>","&missing;")]
    [TestCase("<!ENTITY owner '&external;'><!ENTITY external SYSTEM 'https://never-request.invalid/'>","&external;")]
    [TestCase("<!ENTITY owner '&owner;'>","&owner;")]
    [TestCase("<!ENTITY owner '&b;'><!ENTITY b '&owner;'>","&b;")]
    [TestCase("<!ENTITY owner '&amp;&lt;&gt;&apos;&quot;'>","&amp;&lt;&gt;&apos;&quot;")]
    public void Non_targets_and_CharRef_output_remain_deferred_without_text_rescanning(string declarations, string expected)
    {
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            string subset = "<!ENTITY u SYSTEM 'unused' NDATA n>" + declarations;
            using var source = new RecordingReader(subset, 1);
            int expanded = declarations.StartsWith("<!ENTITY % p", StringComparison.Ordinal) ? "<!ENTITY owner '&#38;u;'>".Length : 0;
            using var input = new Utf16ParserInput(source, documentLimit: subset.Length + expanded, entityLimit: 1_000, bufferSize: buffer);
            var model = new InternalSubsetReader(input).ReadModel();
            model.Entities[("owner", false)].Text.ShouldBe(expected);
            input.State.ShouldBe(ParserInputState.EndOfInput);
            input.EntityDepth.ShouldBe(0);
        }
    }
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    public void First_general_target_binding_wins_across_all_three_kinds(int first)
    {
        string[] definitions = ["<!ENTITY u 'parsed'>", "<!ENTITY u SYSTEM 'external'>", "<!ENTITY u SYSTEM 'unparsed' NDATA n>"];
        foreach (int later in new[] { 0, 1, 2 })
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            string subset = "<!ENTITY owner '&u;'>" + definitions[first] + definitions[later] + "<!ENTITY % u SYSTEM 'separate'>";
            using var input = new Utf16ParserInput(new StringReader(subset), bufferSize: buffer);
            var lexer = new InternalSubsetReader(input);
            if (first == 2)
                ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => lexer.ReadModel()).Code.ShouldBe(ParserErrorCode.UnparsedEntityInEntityValue);
            else
            {
                var model = lexer.ReadModel();
                model.Entities[("u", false)].IsUnparsed.ShouldBeFalse();
                model.Entities[("u", false)].IsExternal.ShouldBe(first == 1);
                model.Entities[("u", true)].IsExternal.ShouldBeTrue();
            }
        }
    }

    [Test]
    public void Parameter_only_target_is_not_a_general_binding()
    {
        using var input = new Utf16ParserInput(new StringReader("<!ENTITY owner '&u;'><!ENTITY % u SYSTEM 'separate'>"));
        var model = new InternalSubsetReader(input).ReadModel();
        model.Entities[("owner", false)].Text.ShouldBe("&u;");
        model.Entities[("u", true)].IsExternal.ShouldBeTrue();
        input.State.ShouldBe(ParserInputState.EndOfInput);
        input.Budget.EntityCharacters.ShouldBe(0);
    }

    [Test]
    public void Unused_PE_text_and_non_EntityValue_contexts_are_not_rescanned()
    {
        const string subset = "<!ENTITY u SYSTEM 'unused' NDATA n>" +
            "<!ENTITY % unused \"<!ENTITY owner '&#38;u;'>\">" +
            "<!ENTITY % comments \"<!--&#38;u;--><?pi &#38;u;?>\">%comments;" +
            "<!--&u;--><?pi &u;?><!NOTATION n SYSTEM '&u;'><!ENTITY external SYSTEM '&u;'>";
        int comments = 0, instructions = 0;
        using var input = new Utf16ParserInput(new StringReader(subset), bufferSize: 1);
        var model = new InternalSubsetReader(input, (_, _) => comments++, (_, _, _) => instructions++).ReadModel();
        model.Entities.ContainsKey(("owner", false)).ShouldBeFalse();
        model.Entities[("unused", true)].Text.ShouldBe("<!ENTITY owner '&u;'>");
        comments.ShouldBe(2); instructions.ShouldBe(2);
        model.Entities[("external", false)].SystemId.ShouldBe("&u;");
        model.Notations["n"].SystemId.ShouldBe("&u;");
    }

    [Test]
    public void Legal_predefined_declarations_do_not_change_bypass_semantics()
    {
        const string subset = "<!ENTITY amp '&#38;#38;'><!ENTITY lt '&#38;#60;'><!ENTITY gt '&#62;'>" +
            "<!ENTITY apos '&#39;'><!ENTITY quot '&#34;'><!ENTITY owner '&amp;&lt;&gt;&apos;&quot;'>";
        using var input = new Utf16ParserInput(new StringReader(subset), bufferSize: 1);
        new InternalSubsetReader(input).ReadModel().Entities[("owner", false)].Text.ShouldBe("&amp;&lt;&gt;&apos;&quot;");
    }

    [Test]
    public void Deferred_diagnostic_reports_first_offending_recognized_token_at_its_opening()
    {
        const string subset = "<!ENTITY owner '&missing;\r\n &v;&u;'><!ENTITY u SYSTEM 'u' NDATA n><!ENTITY v SYSTEM 'v' NDATA n>";
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            using var source = new RecordingReader(subset, 1);
            using var input = new Utf16ParserInput(source, bufferSize: buffer, baseUri: "not a URI []");
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadModel());
            error.Code.ShouldBe(ParserErrorCode.UnparsedEntityInEntityValue); error.UnresolvedReference.ShouldBeNull();
            error.Message.ShouldContain("EntityValue cannot reference unparsed entity 'v'.",Shouldly.Case.Sensitive);
            error.Location.ShouldBe(new SourceLocation("not a URI []", 2, 2, 0));
            error.LineNumber.ShouldBe(2); error.LinePosition.ShouldBe(2);
            source.Supplied.ShouldBe(subset.Length); input.Budget.DocumentCharacters.ShouldBe(subset.Length);
            input.Budget.EntityCharacters.ShouldBe(0); AssertTerminal(input, source);
        }
    }

    [Test]
    public void Forward_bound_counterpart_preserves_unparsed_token_order_and_CRLF_location()
    {
        const string subset = "<!ENTITY owner '&missing;\r\n &v;&u;'><!ENTITY u SYSTEM 'u' NDATA n><!ENTITY v SYSTEM 'v' NDATA n><!ENTITY missing 'bound'>";
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            using var source = new RecordingReader(subset, 1);
            using var input = new Utf16ParserInput(source, bufferSize: buffer, baseUri: "not a URI []");
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadModel());
            error.Code.ShouldBe(ParserErrorCode.UnparsedEntityInEntityValue); error.UnresolvedReference.ShouldBeNull();
            error.Message.ShouldContain("EntityValue cannot reference unparsed entity 'v'.",Shouldly.Case.Sensitive);
            error.Location.ShouldBe(new SourceLocation("not a URI []", 2, 2, 0));
            error.LineNumber.ShouldBe(2); error.LinePosition.ShouldBe(2);
            source.Supplied.ShouldBe(subset.Length); input.Budget.DocumentCharacters.ShouldBe(subset.Length);
            input.Budget.EntityCharacters.ShouldBe(0); AssertTerminal(input, source);
        }
    }

    [Test]
    public void Reused_PE_keeps_the_first_reference_invocation_location_after_frames_are_popped()
    {
        const string subset = "<!ENTITY % p \"<!ENTITY owner '&#38;u;'>\">%p;%p;<!ENTITY u SYSTEM 'u' NDATA n>";
        const string replacement = "<!ENTITY owner '&u;'>";
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            using var source = new RecordingReader(subset, 1);
            using var input = new Utf16ParserInput(source, bufferSize: buffer, baseUri: "declared-here");
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadModel());
            error.Location.ShouldBe(new SourceLocation("declared-here", 1, subset.IndexOf("&#38;", StringComparison.Ordinal) + 1, 1));
            input.Location.EntityId.ShouldBe(0); // The saved reference belongs to an already popped frame.
            input.Budget.DocumentCharacters.ShouldBe(subset.Length + 2 * replacement.Length);
            input.Budget.EntityCharacters.ShouldBe(2 * replacement.Length);
            AssertTerminal(input, source);
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Candidate_DTD_failure_is_terminal_before_document_type_publication(bool bytes)
    {
        const string document = "<!DOCTYPE r [<!ENTITY owner '&u;'><!ENTITY u SYSTEM 'unused' NDATA n>]><r/>";
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            using var text = new RecordingReader(document, 1);
            using var stream = new OneByteStream(Encoding.UTF8.GetBytes(document));
            using var reader = bytes ? new Utf16ConformanceXmlReader(stream, true, bufferSize: buffer, baseUri: "document", historicalExperimentalSemantics: true)
                : new Utf16ConformanceXmlReader(text, true, bufferSize: buffer, baseUri: "document", historicalExperimentalSemantics: true);
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read());
            error.Location.ShouldBe(new SourceLocation("document", 1, document.IndexOf("&u;", StringComparison.Ordinal) + 1, 0));
            error.Code.ShouldBe(ParserErrorCode.UnparsedEntityInEntityValue);
            reader.Dtd.ShouldBeNull(); reader.NodeType.ShouldBe(CoreXmlNodeType.None);
            reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.Input.EntityDepth.ShouldBe(0);
            int calls = bytes ? stream.ReadCalls : text.Requests.Count;
            reader.Read().ShouldBeFalse(); reader.Read().ShouldBeFalse();
            reader.Close(); reader.Close();
            (bytes ? stream.ReadCalls : text.Requests.Count).ShouldBe(calls);
            stream.IsDisposed.ShouldBeFalse(); text.IsDisposed.ShouldBeFalse();
        }
    }
    [TestCase("<!ENTITY a '&#38;u;'><!ENTITY u SYSTEM 'unused' NDATA n>","UnparsedEntityReference")]
    [TestCase("<!ENTITY a '&u;'><!ENTITY u SYSTEM 'unused'>","ExternalResource")]
    [TestCase("<!ENTITY a '&a;'>","RecursiveEntity")]
    [TestCase("<!ENTITY a '&missing;'>","MalformedSubset")]
    public void Publication_does_not_replace_later_expansion_guards(string subset, string code)
    {
        using var reader = new Utf16ConformanceXmlReader(new StringReader("<!DOCTYPE r [" + subset + "]><r>&a;</r>"), true, bufferSize: 1, historicalExperimentalSemantics: true);
        if (string.Equals(subset, "<!ENTITY a '&missing;'>", StringComparison.Ordinal))
        {
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.DocumentType);
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (reader.Read()) { } });
            error.Code.ShouldBe(Enum.Parse<ParserErrorCode>(code));
            var reference = error.UnresolvedReference.ShouldBeOfType<UnresolvedEntityReference>();
            reference.Name.ShouldBe("missing"); reference.Context.ShouldBe(EntityReferenceContext.Content);
            error.Location.ShouldBe(new SourceLocation("", 1, "<!DOCTYPE r [<!ENTITY a '".Length + 1, 1));
            reference.Location.ShouldBe(error.Location); reference.HasParameterEntityReferences.ShouldBeFalse(); reference.IsInParameterEntity.ShouldBeFalse();
            error.Message.ShouldContain("Undefined content entity 'missing'.",Shouldly.Case.Sensitive);
            reader.Dtd.ShouldNotBeNull(); reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.Read().ShouldBeFalse(); return;
        }
        reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.DocumentType);
        reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (reader.Read()) { } }).Code.ShouldBe(Enum.Parse<ParserErrorCode>(code));
        reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.Read().ShouldBeFalse();
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Publication_does_not_expand_or_double_charge_recognized_tokens(bool recognized)
    {
        string sourceValue = recognized ? "&#38;u;" : "&#38;#38;u;";
        string replacement = recognized ? "<!ENTITY owner '&u;'>" : "<!ENTITY owner '&#38;u;'>";
        string subset = "<!ENTITY % p \"<!ENTITY owner '" + sourceValue + "'>\">%p;<!ENTITY u SYSTEM 'u' NDATA n>";
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            using var exact = new Utf16ParserInput(new StringReader(subset), documentLimit: subset.Length + replacement.Length,
                entityLimit: replacement.Length, bufferSize: buffer);
            var lexer = new InternalSubsetReader(exact);
            if (recognized) ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => lexer.ReadModel()).Code.ShouldBe(ParserErrorCode.UnparsedEntityInEntityValue);
            else lexer.ReadModel().Entities[("owner", false)].Text.ShouldBe("&u;");
            exact.Budget.DocumentCharacters.ShouldBe(subset.Length + replacement.Length);
            exact.Budget.EntityCharacters.ShouldBe(replacement.Length);
            using var shortDocument = new Utf16ParserInput(new StringReader(subset), documentLimit: subset.Length + replacement.Length - 1, bufferSize: buffer);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(shortDocument).ReadModel()).Code.ShouldBe(ParserErrorCode.DocumentLimit);
            using var shortEntity = new Utf16ParserInput(new StringReader(subset), entityLimit: replacement.Length - 1, bufferSize: buffer);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(shortEntity).ReadModel()).Code.ShouldBe(ParserErrorCode.EntityLimit);
        }
    }

    [Test]
    public void Source_failure_before_EOF_takes_precedence_and_preserves_exception_identity()
    {
        var failure = new IOException("end of subset");
        using var source = new FailingEofReader("<!ENTITY a '&u;'><!ENTITY u SYSTEM 'u' NDATA n>", failure);
        using var input = new Utf16ParserInput(source, bufferSize: 1);
        DtdModel? model = null;
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => model = new InternalSubsetReader(input).ReadModel()).ShouldBeSameAs(failure);
        model.ShouldBeNull(); input.State.ShouldBe(ParserInputState.Error);
        int calls = source.Calls;
        input.Read().ShouldBe(-1); input.Dispose();
        source.Calls.ShouldBe(calls); source.IsDisposed.ShouldBeFalse();
    }
    [TestCase("<!ENTITY u SYSTEM 'u' NDATA n><!ENTITY a '&u;'><!ENTITY b '&'>","MalformedSubset")]
    [TestCase("<!ENTITY u SYSTEM 'u' NDATA n><!ENTITY a '&u;'><!ENTITY b '&missing","TruncatedToken")]
    public void Syntax_errors_precede_deferred_publication_checks(string subset, string code)
    {
        using var input = new Utf16ParserInput(new StringReader(subset), bufferSize: 1);
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadModel());
        error.Code.ShouldBe(Enum.Parse<ParserErrorCode>(code));
        error.Message.ShouldNotContain("EntityValue cannot reference",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Wide_repeated_references_do_not_require_graph_recursion_or_expansion()
    {
        string references = string.Concat(Enumerable.Repeat("&u;", 10_000));
        string subset = "<!ENTITY owner '" + references + "'><!ENTITY u SYSTEM 'u'>";
        using var input = new Utf16ParserInput(new StringReader(subset), documentLimit: subset.Length, entityLimit: 1, bufferSize: 7);
        new InternalSubsetReader(input).ReadModel().Entities[("owner", false)].Text.ShouldBe(references);
        input.Budget.DocumentCharacters.ShouldBe(subset.Length); input.Budget.EntityCharacters.ShouldBe(0);
    }

    [CorpusFact, Category("Corpus")]
    public void Original_E55_error_fixture_reports_the_deferred_reference_without_a_corpus_expectation_change()
    {
        string root = CorpusRepository.CorpusRoot;
        string path = XmlConformance.LocalCatalogResolver.CheckedPath(root,
            new Uri(Path.Combine(root, "eduni/errata-2e/E55.xml")));
        byte[] bytes = new byte[174];
        using (var source = File.OpenRead(path))
        {
            source.ReadExactly(bytes);
            source.ReadByte().ShouldBe(-1); // At most the pinned size plus one probe, not unbounded loading.
        }
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant().ShouldBe("39d1a22f07a8cb4557b9687edcc71347f6aa1ad482bc2e11be2cd0c1d9ceed29");
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            using var source = new MemoryStream(bytes);
            using var reader = new Utf16ConformanceXmlReader(source, true, bufferSize: buffer, historicalExperimentalSemantics: true);
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read());
            error.Code.ShouldBe(ParserErrorCode.UnparsedEntityInEntityValue);
            error.Message.ShouldContain("EntityValue cannot reference unparsed entity 'unparsed'",Shouldly.Case.Sensitive);
            error.Location.Line.ShouldBe(3); error.Location.Column.ShouldBe(16);
            reader.Dtd.ShouldBeNull(); reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        }
    }

    private static void AssertTerminal(Utf16ParserInput input, RecordingReader source)
    {
        int calls = source.Requests.Count;
        input.State.ShouldBe(ParserInputState.Error); input.EntityDepth.ShouldBe(0);
        input.Read().ShouldBe(-1); input.Peek().ShouldBe(-1);
        input.Dispose(); input.Dispose();
        source.Requests.Count.ShouldBe(calls); source.IsDisposed.ShouldBeFalse();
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
