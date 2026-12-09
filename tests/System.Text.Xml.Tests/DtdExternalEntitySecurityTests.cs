using System.Text;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using Xunit;
using RecordingReader = SystemTextXml.Tests.CandidateReaderTests.RecordingReader;

namespace SystemTextXml.Tests;

public sealed class DtdExternalEntitySecurityTests
{
    [Theory]
    [InlineData("<!ENTITY e PUBLIC 'p'>")]
    [InlineData("<!ENTITY e PUBLIC 'p' >")]
    [InlineData("<!ENTITY e PUBLIC 'p''s'>")]
    [InlineData("<!ENTITY e SYSTEM's'>")]
    [InlineData("<!ENTITY e PUBLIC'p' 's'>")]
    [InlineData("<!ENTITY e SYSTEM 's'NDATA n>")]
    [InlineData("<!ENTITY e SYSTEM 's' NDATA>")]
    [InlineData("<!ENTITY e SYSTEM 's' NDATA n extra>")]
    [InlineData("<!ENTITY e SYSTEM 's' NDATA n:bad>")]
    [InlineData("<!ENTITY e SYSTEM 's' NDATA :bad>")]
    [InlineData("<!ENTITY e SYSTEM 's' NDATA 1bad>")]
    [InlineData("<!ENTITY e SYSTEM 's' ndata n>")]
    [InlineData("<!ENTITY e SYSTEM 's' NDATA n NDATA n>")]
    [InlineData("<!ENTITY % e SYSTEM 's' NDATA n>")]
    [InlineData("<!ENTITY % e PUBLIC 'p' 's' NDATA n>")]
    [InlineData("<!ENTITY e 'text' NDATA n>")]
    [InlineData("<!ENTITY e PUBLIC 'a\"b' 's'>")]
    [InlineData("<!ENTITY e PUBLIC 'a\tb' 's'>")]
    [InlineData("<!ENTITY e PUBLIC 'é' 's'>")]
    [InlineData("<!ENTITY e SYSTEM 's#fragment'>")]
    [InlineData("<!ENTITY e PUBLIC 'p' 's#fragment'>")]
    [InlineData("<!ENTITY e SYSTEM '&#35;'>")]
    [InlineData("<!ENTITY e SYSTEM 's' 'extra'>")]
    [InlineData("<!ENTITY e system 's'>")]
    [InlineData("<!ENTITY e PUBLICX 'p' 's'>")]
    [InlineData("<!ENTITY e PUBLIC 'p' SYSTEM 's'>")]
    [InlineData("<!ENTITY e SYSTEM s>")]
    public void External_entity_grammar_and_literal_errors_are_not_approximated(string subset)
    {
        foreach (int buffer in new[] { 1, 2, 7, 64 })
        {
            using var source = new RecordingReader(subset, 1);
            using var input = new ParserInput(source, bufferSize: buffer);
            var code = subset switch
            {
                "<!ENTITY e SYSTEM 's' NDATA n:bad>" or "<!ENTITY e SYSTEM 's' NDATA :bad>" => ParserErrorCode.ColonInNDataNotationName,
                "<!ENTITY e SYSTEM 's#fragment'>" or "<!ENTITY e PUBLIC 'p' 's#fragment'>" or "<!ENTITY e SYSTEM '&#35;'>" => ParserErrorCode.SystemIdentifierFragment,
                _ => ParserErrorCode.MalformedSubset
            };
            Assert.Equal(code, Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code);
            AssertInputTerminal(input, source);
        }
    }

    [Theory]
    [InlineData("<!ENTITY e SYS", "TEM 's'>")]
    [InlineData("<!ENTITY e PUBLI", "C 'p' 's'>")]
    [InlineData("<!ENTITY e SYSTEM 's", "ystem'>")]
    [InlineData("<!ENTITY e PUBLIC 'p", "ublic' 's'>")]
    [InlineData("<!ENTITY e PUBLIC 'p' ", "'s'>")]
    [InlineData("<!ENTITY e SYSTEM 's' NDA", "TA n>")]
    [InlineData("<!ENTITY e SYSTEM 's' NDATA n", ">")]
    public void External_tokens_cannot_join_parent_entity_frames(string fragment, string tail)
    {
        using var source = new RecordingReader(tail, 1);
        using var input = new ParserInput(source, bufferSize: 1);
        input.PushEntity(new EntityDefinition("fragment", true, fragment));
        Assert.Equal(ParserErrorCode.TruncatedToken, Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code);
        Assert.Empty(source.Requests);
        AssertInputTerminal(input, source);
    }

    [Theory]
    [InlineData("<!ENTITY e SYSTEM ''>", "<r>&e;</r>", false)]
    [InlineData("<!ENTITY e PUBLIC '' ''>", "<r>&e;</r>", false)]
    [InlineData("<!ENTITY e SYSTEM 'file:///never-open'>", "<r a='&e;'/>", false)]
    [InlineData("<!ENTITY e SYSTEM 'https://never-request.invalid/'><!ATTLIST r a CDATA '&e;'>", "<r/>", false)]
    [InlineData("<!ENTITY e SYSTEM 's'><!ENTITY alias '&e;'>", "<r>&alias;</r>", false)]
    [InlineData("<!ENTITY e SYSTEM 's'><!ENTITY alias '&e;'>", "<r a='&alias;'/>", false)]
    [InlineData("<!ENTITY % e SYSTEM ''>%e;", "<r/>", false)]
    [InlineData("<!ENTITY % e PUBLIC 'p' 's'><!ENTITY % alias '&#37;e;'>%alias;", "<r/>", false)]
    [InlineData("<!ENTITY e SYSTEM 's' NDATA missing>", "<r>&e;</r>", true)]
    [InlineData("<!ENTITY e SYSTEM '' NDATA missing>", "<r a='&e;'/>", true)]
    [InlineData("<!ENTITY e PUBLIC 'p' 's' NDATA missing><!ATTLIST r a CDATA '&e;'>", "<r/>", true)]
    [InlineData("<!ENTITY e SYSTEM 's' NDATA n><!ENTITY alias '&e;'>", "<r>&alias;</r>", true)]
    public void Actual_external_or_unparsed_references_never_become_empty_expansions(string subset, string body, bool unparsed)
    {
        string document = "<!DOCTYPE r [" + subset + "]>" + body;
        foreach (int buffer in new[] { 1, 7, 64 })
        foreach (bool bytes in new[] { false, true })
        {
            using var source = new RecordingReader(document, 1);
            using var stream = new OneByteStream(Encoding.UTF8.GetBytes(document));
            using var reader = bytes ? new CandidateXmlReader(stream, true, bufferSize: buffer, historicalExperimentalSemantics: true)
                : new CandidateXmlReader(source, true, bufferSize: buffer, historicalExperimentalSemantics: true);
            // A raw alias EntityValue is checked before instance use; direct unparsed use is a WFC.
            var code = unparsed ? (subset.Contains("<!ENTITY alias", StringComparison.Ordinal)
                    ? ParserErrorCode.UnparsedEntityInEntityValue : ParserErrorCode.UnparsedEntityReference)
                : body.Contains(" a=", StringComparison.Ordinal) || subset.Contains("<!ATTLIST", StringComparison.Ordinal)
                    ? ParserErrorCode.ExternalParsedEntityInAttributeValue : ParserErrorCode.ExternalResource;
            Assert.Equal(code, Assert.Throws<ParserFailure>(() => Drain(reader)).Code);
            int calls = bytes ? stream.ReadCalls : source.Requests.Count;
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.Equal(CoreXmlNodeType.None, reader.NodeType);
            Assert.Equal(0, reader.Input.EntityDepth);
            Assert.False(reader.Read()); Assert.False(reader.Read());
            reader.Close(); reader.Close();
            Assert.Equal(calls, bytes ? stream.ReadCalls : source.Requests.Count);
            Assert.False(source.IsDisposed); Assert.False(stream.IsDisposed);
        }
    }

    [Theory]
    [InlineData("lt")]
    [InlineData("gt")]
    [InlineData("amp")]
    [InlineData("apos")]
    [InlineData("quot")]
    public void All_predefined_general_entities_must_be_internal_even_ignored_duplicates(string name)
    {
        string valid = name switch { "lt" => "&#38;#60;", "amp" => "&#38;#38;", "gt" => ">", "apos" => "&#39;", _ => "&#34;" };
        foreach (string prefix in new[] { "", $"<!ENTITY {name} '{valid}'>" })
        foreach (string identifier in new[] { "SYSTEM 's'", "PUBLIC 'p' 's'", "SYSTEM 's' NDATA n" })
        {
            using var input = new ParserInput(new StringReader(prefix + $"<!ENTITY {name} {identifier}>"), bufferSize: 1);
            Assert.Equal(ParserErrorCode.MalformedSubset, Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code);
        }
        using var parameter = new ParserInput(new StringReader($"<!ENTITY % {name} SYSTEM 's'>"));
        Assert.True(new InternalSubsetReader(parameter).ReadModel().Entities[(name, true)].IsExternal);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public void Shared_push_guard_precedes_recursion_depth_budget_and_frame_admission(int kind, bool sameName)
    {
        using var source = new RecordingReader("parent", 1);
        using var input = new ParserInput(source, documentLimit: 1, entityLimit: 1, entityDepthLimit: 1);
        input.PushEntity(new("active", false, "x"));
        var before = input.Location;
        var external = new EntityDefinition(sameName ? "active" : "other", false, "must never be admitted",
            PublicId: kind == 1 ? "" : null, SystemId: kind == 0 ? "" : null, NotationName: kind == 2 ? "" : null);
        Assert.Equal(kind == 2 ? ParserErrorCode.MalformedSubset : ParserErrorCode.ExternalResource,
            Assert.Throws<ParserFailure>(() => input.PushEntity(external)).Code);
        Assert.Equal(1, input.Budget.DocumentCharacters); Assert.Equal(1, input.Budget.EntityCharacters);
        Assert.Equal(before, input.Location);
        AssertInputTerminal(input, source);
        Assert.Empty(source.Requests);
    }

    [Theory]
    [InlineData("<!ENTITY e 'first'>", "<!ENTITY e SYSTEM 's'NDATA n>")]
    [InlineData("<!ENTITY e SYSTEM 'first'>", "<!ENTITY e PUBLIC 'p'>")]
    [InlineData("<!ENTITY e SYSTEM 'first' NDATA n>", "<!ENTITY e SYSTEM 's#fragment'>")]
    public void Ignored_duplicates_still_parse_the_entire_external_declaration(string first, string duplicate)
    {
        using var input = new ParserInput(new StringReader(first + duplicate), bufferSize: 1);
        Assert.Equal(string.Equals(duplicate, "<!ENTITY e SYSTEM 's#fragment'>", StringComparison.Ordinal) ? ParserErrorCode.SystemIdentifierFragment : ParserErrorCode.MalformedSubset,
            Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code);
    }

    [Theory]
    [InlineData(0xD800)]
    [InlineData(0xDC00)]
    [InlineData(0xFFFF)]
    [InlineData(0x0001)]
    public void Invalid_external_literal_code_units_are_constructed_at_execution(int codeUnit)
    {
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            using var input = new ParserInput(new StringReader("<!ENTITY e SYSTEM '" + (char)codeUnit + "'>"), bufferSize: buffer);
            Assert.Equal(ParserErrorCode.MalformedSubset, Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Inert_external_metadata_shares_exact_physical_and_parameter_entity_quotas(bool parameter)
    {
        const string declaration = "<!ENTITY e PUBLIC '  p  ' 's%23&literal;' NDATA n>";
        // A percent in the PE's EntityValue must come from a CharRef, not a forbidden literal PE reference.
        string subset = parameter ? "<!ENTITY % p \"<!ENTITY e PUBLIC '  p  ' 's&#37;23&literal;' NDATA n>\">%p;" : declaration;
        int expanded = parameter ? declaration.Length : 0;
        foreach (int buffer in new[] { 1, 2, 7, 64 })
        {
            using var exact = new ParserInput(new StringReader(subset), documentLimit: subset.Length + expanded,
                entityLimit: Math.Max(1, expanded), bufferSize: buffer);
            var entity = new InternalSubsetReader(exact).ReadModel().Entities[("e", false)];
            Assert.Equal("s%23&literal;", entity.SystemId); Assert.Equal("  p  ", entity.PublicId);
            Assert.Equal(subset.Length + expanded, exact.Budget.DocumentCharacters);
            Assert.Equal(expanded, exact.Budget.EntityCharacters);
            using var shortInput = new ParserInput(new StringReader(subset), documentLimit: subset.Length + expanded - 1, bufferSize: buffer);
            Assert.Equal(ParserErrorCode.DocumentLimit, Assert.Throws<ParserFailure>(() => new InternalSubsetReader(shortInput).ReadModel()).Code);
            if (parameter)
            {
                using var entityShort = new ParserInput(new StringReader(subset), entityLimit: expanded - 1, bufferSize: buffer);
                Assert.Equal(ParserErrorCode.EntityLimit, Assert.Throws<ParserFailure>(() => new InternalSubsetReader(entityShort).ReadModel()).Code);
            }
        }
    }

    [Fact]
    public void External_identifier_Eol_and_CharRef_layers_remain_distinct()
    {
        const string subset = "<!ENTITY root SYSTEM 'a\r\nb\rc'><!ENTITY % p \"<!ENTITY nested SYSTEM 'a&#13;b&#13;&#10;c'>\">%p;";
        using var input = new ParserInput(new StringReader(subset), bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadModel();
        Assert.Equal("a\nb\nc", model.Entities[("root", false)].SystemId);
        Assert.Equal("a\rb\r\nc", model.Entities[("nested", false)].SystemId);
        Assert.True(model.Entities[("nested", false)].Origin!.Value.IsFromParameterEntity);
    }

    [Fact]
    public void Literal_refill_source_exceptions_keep_identity_and_unfinished_model_is_not_published()
    {
        var failure = new IOException("literal source");
        using var source = new FailingLiteralReader("<!ENTITY e SYSTEM 'unfinished", failure);
        using var input = new ParserInput(source, bufferSize: 1);
        DtdModel? model = null;
        Assert.Same(failure, Assert.Throws<IOException>(() => model = new InternalSubsetReader(input).ReadModel()));
        Assert.Null(model); Assert.Equal(ParserInputState.Error, input.State);
        int calls = source.ReadCalls;
        Assert.Equal(-1, input.Read()); input.Dispose();
        Assert.Equal(calls, source.ReadCalls); Assert.False(source.IsDisposed);
    }

    private static void Drain(CoreXmlReader reader) { while (reader.Read()) { } }
    private static void AssertInputTerminal(ParserInput input, RecordingReader source)
    {
        int calls = source.Requests.Count;
        Assert.Equal(ParserInputState.Error, input.State); Assert.Equal(0, input.EntityDepth);
        Assert.Equal(-1, input.Read()); Assert.Equal(-1, input.Peek()); input.Dispose(); input.Dispose();
        Assert.Equal(calls, source.Requests.Count); Assert.False(source.IsDisposed);
    }
    private sealed class OneByteStream(byte[] bytes) : MemoryStream(bytes)
    {
        internal int ReadCalls { get; private set; }
        internal bool IsDisposed { get; private set; }
        public override int Read(byte[] buffer, int offset, int count) { ReadCalls++; return base.Read(buffer, offset, Math.Min(1, count)); }
        protected override void Dispose(bool disposing) { IsDisposed = true; base.Dispose(disposing); }
    }
    private sealed class FailingLiteralReader(string text, IOException failure) : StringReader(text)
    {
        internal int ReadCalls { get; private set; }
        internal bool IsDisposed { get; private set; }
        public override int Read(char[] buffer, int index, int count)
        {
            ReadCalls++;
            int read = base.Read(buffer, index, Math.Min(1, count));
            if (read == 0) throw failure;
            return read;
        }
        protected override void Dispose(bool disposing) { IsDisposed = true; base.Dispose(disposing); }
    }
}
