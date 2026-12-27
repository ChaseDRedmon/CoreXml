using System.Text;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class DtdExternalEntitySecurityTests
{
    [TestCase("<!ENTITY e PUBLIC 'p'>")]
    [TestCase("<!ENTITY e PUBLIC 'p' >")]
    [TestCase("<!ENTITY e PUBLIC 'p''s'>")]
    [TestCase("<!ENTITY e SYSTEM's'>")]
    [TestCase("<!ENTITY e PUBLIC'p' 's'>")]
    [TestCase("<!ENTITY e SYSTEM 's'NDATA n>")]
    [TestCase("<!ENTITY e SYSTEM 's' NDATA>")]
    [TestCase("<!ENTITY e SYSTEM 's' NDATA n extra>")]
    [TestCase("<!ENTITY e SYSTEM 's' NDATA n:bad>")]
    [TestCase("<!ENTITY e SYSTEM 's' NDATA :bad>")]
    [TestCase("<!ENTITY e SYSTEM 's' NDATA 1bad>")]
    [TestCase("<!ENTITY e SYSTEM 's' ndata n>")]
    [TestCase("<!ENTITY e SYSTEM 's' NDATA n NDATA n>")]
    [TestCase("<!ENTITY % e SYSTEM 's' NDATA n>")]
    [TestCase("<!ENTITY % e PUBLIC 'p' 's' NDATA n>")]
    [TestCase("<!ENTITY e 'text' NDATA n>")]
    [TestCase("<!ENTITY e PUBLIC 'a\"b' 's'>")]
    [TestCase("<!ENTITY e PUBLIC 'a\tb' 's'>")]
    [TestCase("<!ENTITY e PUBLIC 'é' 's'>")]
    [TestCase("<!ENTITY e SYSTEM 's#fragment'>")]
    [TestCase("<!ENTITY e PUBLIC 'p' 's#fragment'>")]
    [TestCase("<!ENTITY e SYSTEM '&#35;'>")]
    [TestCase("<!ENTITY e SYSTEM 's' 'extra'>")]
    [TestCase("<!ENTITY e system 's'>")]
    [TestCase("<!ENTITY e PUBLICX 'p' 's'>")]
    [TestCase("<!ENTITY e PUBLIC 'p' SYSTEM 's'>")]
    [TestCase("<!ENTITY e SYSTEM s>")]
    public void External_entity_grammar_and_literal_errors_are_not_approximated(string subset)
    {
        foreach (int buffer in new[] { 1, 2, 7, 64 })
        {
            using var source = new RecordingReader(subset, 1);
            using var input = new Utf16ParserInput(source, bufferSize: buffer);
            var code = subset switch
            {
                "<!ENTITY e SYSTEM 's' NDATA n:bad>" or "<!ENTITY e SYSTEM 's' NDATA :bad>" => ParserErrorCode.ColonInNDataNotationName,
                "<!ENTITY e SYSTEM 's#fragment'>" or "<!ENTITY e PUBLIC 'p' 's#fragment'>" or "<!ENTITY e SYSTEM '&#35;'>" => ParserErrorCode.SystemIdentifierFragment,
                _ => ParserErrorCode.MalformedSubset
            };
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code.ShouldBe(code);
            AssertInputTerminal(input, source);
        }
    }
    [TestCase("<!ENTITY e SYS","TEM 's'>")]
    [TestCase("<!ENTITY e PUBLI","C 'p' 's'>")]
    [TestCase("<!ENTITY e SYSTEM 's","ystem'>")]
    [TestCase("<!ENTITY e PUBLIC 'p","ublic' 's'>")]
    [TestCase("<!ENTITY e PUBLIC 'p' ","'s'>")]
    [TestCase("<!ENTITY e SYSTEM 's' NDA","TA n>")]
    [TestCase("<!ENTITY e SYSTEM 's' NDATA n",">")]
    public void External_tokens_cannot_join_parent_entity_frames(string fragment, string tail)
    {
        using var source = new RecordingReader(tail, 1);
        using var input = new Utf16ParserInput(source, bufferSize: 1);
        input.PushEntity(new EntityDefinition("fragment", true, fragment));
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code.ShouldBe(ParserErrorCode.TruncatedToken);
        source.Requests.ShouldBeEmpty();
        AssertInputTerminal(input, source);
    }
    [TestCase("<!ENTITY e SYSTEM ''>","<r>&e;</r>",false)]
    [TestCase("<!ENTITY e PUBLIC '' ''>","<r>&e;</r>",false)]
    [TestCase("<!ENTITY e SYSTEM 'file:///never-open'>","<r a='&e;'/>",false)]
    [TestCase("<!ENTITY e SYSTEM 'https://never-request.invalid/'><!ATTLIST r a CDATA '&e;'>","<r/>",false)]
    [TestCase("<!ENTITY e SYSTEM 's'><!ENTITY alias '&e;'>","<r>&alias;</r>",false)]
    [TestCase("<!ENTITY e SYSTEM 's'><!ENTITY alias '&e;'>","<r a='&alias;'/>",false)]
    [TestCase("<!ENTITY % e SYSTEM ''>%e;","<r/>",false)]
    [TestCase("<!ENTITY % e PUBLIC 'p' 's'><!ENTITY % alias '&#37;e;'>%alias;","<r/>",false)]
    [TestCase("<!ENTITY e SYSTEM 's' NDATA missing>","<r>&e;</r>",true)]
    [TestCase("<!ENTITY e SYSTEM '' NDATA missing>","<r a='&e;'/>",true)]
    [TestCase("<!ENTITY e PUBLIC 'p' 's' NDATA missing><!ATTLIST r a CDATA '&e;'>","<r/>",true)]
    [TestCase("<!ENTITY e SYSTEM 's' NDATA n><!ENTITY alias '&e;'>","<r>&alias;</r>",true)]
    public void Actual_external_or_unparsed_references_never_become_empty_expansions(string subset, string body, bool unparsed)
    {
        string document = "<!DOCTYPE r [" + subset + "]>" + body;
        foreach (int buffer in new[] { 1, 7, 64 })
        foreach (bool bytes in new[] { false, true })
        {
            using var source = new RecordingReader(document, 1);
            using var stream = new OneByteStream(Encoding.UTF8.GetBytes(document));
            using var reader = bytes ? new Utf16ConformanceXmlReader(stream, true, bufferSize: buffer, historicalExperimentalSemantics: true)
                : new Utf16ConformanceXmlReader(source, true, bufferSize: buffer, historicalExperimentalSemantics: true);
            // A raw alias EntityValue is checked before instance use; direct unparsed use is a WFC.
            var code = unparsed ? (subset.Contains("<!ENTITY alias", StringComparison.Ordinal)
                    ? ParserErrorCode.UnparsedEntityInEntityValue : ParserErrorCode.UnparsedEntityReference)
                : body.Contains(" a=", StringComparison.Ordinal) || subset.Contains("<!ATTLIST", StringComparison.Ordinal)
                    ? ParserErrorCode.ExternalParsedEntityInAttributeValue : ParserErrorCode.ExternalResource;
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)).Code.ShouldBe(code);
            int calls = bytes ? stream.ReadCalls : source.Requests.Count;
            reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.NodeType.ShouldBe(CoreXmlNodeType.None);
            reader.Input.EntityDepth.ShouldBe(0);
            reader.Read().ShouldBeFalse(); reader.Read().ShouldBeFalse();
            reader.Close(); reader.Close();
            (bytes ? stream.ReadCalls : source.Requests.Count).ShouldBe(calls);
            source.IsDisposed.ShouldBeFalse(); stream.IsDisposed.ShouldBeFalse();
        }
    }
    [TestCase("lt")]
    [TestCase("gt")]
    [TestCase("amp")]
    [TestCase("apos")]
    [TestCase("quot")]
    public void All_predefined_general_entities_must_be_internal_even_ignored_duplicates(string name)
    {
        string valid = name switch { "lt" => "&#38;#60;", "amp" => "&#38;#38;", "gt" => ">", "apos" => "&#39;", _ => "&#34;" };
        foreach (string prefix in new[] { "", $"<!ENTITY {name} '{valid}'>" })
        foreach (string identifier in new[] { "SYSTEM 's'", "PUBLIC 'p' 's'", "SYSTEM 's' NDATA n" })
        {
            using var input = new Utf16ParserInput(new StringReader(prefix + $"<!ENTITY {name} {identifier}>"), bufferSize: 1);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code.ShouldBe(ParserErrorCode.MalformedSubset);
        }
        using var parameter = new Utf16ParserInput(new StringReader($"<!ENTITY % {name} SYSTEM 's'>"));
        new InternalSubsetReader(parameter).ReadModel().Entities[(name, true)].IsExternal.ShouldBeTrue();
    }
    [TestCase(0,false)]
    [TestCase(0,true)]
    [TestCase(1,false)]
    [TestCase(1,true)]
    [TestCase(2,false)]
    [TestCase(2,true)]
    public void Shared_push_guard_precedes_recursion_depth_budget_and_frame_admission(int kind, bool sameName)
    {
        using var source = new RecordingReader("parent", 1);
        using var input = new Utf16ParserInput(source, documentLimit: 1, entityLimit: 1, entityDepthLimit: 1);
        input.PushEntity(new("active", false, "x"));
        var before = input.Location;
        var external = new EntityDefinition(sameName ? "active" : "other", false, "must never be admitted",
            PublicId: kind == 1 ? "" : null, SystemId: kind == 0 ? "" : null, NotationName: kind == 2 ? "" : null);
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => input.PushEntity(external)).Code.ShouldBe(kind == 2 ? ParserErrorCode.MalformedSubset : ParserErrorCode.ExternalResource);
        input.Budget.DocumentCharacters.ShouldBe(1); input.Budget.EntityCharacters.ShouldBe(1);
        input.Location.ShouldBe(before);
        AssertInputTerminal(input, source);
        source.Requests.ShouldBeEmpty();
    }
    [TestCase("<!ENTITY e 'first'>","<!ENTITY e SYSTEM 's'NDATA n>")]
    [TestCase("<!ENTITY e SYSTEM 'first'>","<!ENTITY e PUBLIC 'p'>")]
    [TestCase("<!ENTITY e SYSTEM 'first' NDATA n>","<!ENTITY e SYSTEM 's#fragment'>")]
    public void Ignored_duplicates_still_parse_the_entire_external_declaration(string first, string duplicate)
    {
        using var input = new Utf16ParserInput(new StringReader(first + duplicate), bufferSize: 1);
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code.ShouldBe(string.Equals(duplicate, "<!ENTITY e SYSTEM 's#fragment'>", StringComparison.Ordinal) ? ParserErrorCode.SystemIdentifierFragment : ParserErrorCode.MalformedSubset);
    }
    [TestCase(0xD800)]
    [TestCase(0xDC00)]
    [TestCase(0xFFFF)]
    [TestCase(0x0001)]
    public void Invalid_external_literal_code_units_are_constructed_at_execution(int codeUnit)
    {
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            using var input = new Utf16ParserInput(new StringReader("<!ENTITY e SYSTEM '" + (char)codeUnit + "'>"), bufferSize: buffer);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()).Code.ShouldBe(ParserErrorCode.MalformedSubset);
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Inert_external_metadata_shares_exact_physical_and_parameter_entity_quotas(bool parameter)
    {
        const string declaration = "<!ENTITY e PUBLIC '  p  ' 's%23&literal;' NDATA n>";
        // A percent in the PE's EntityValue must come from a CharRef, not a forbidden literal PE reference.
        string subset = parameter ? "<!ENTITY % p \"<!ENTITY e PUBLIC '  p  ' 's&#37;23&literal;' NDATA n>\">%p;" : declaration;
        int expanded = parameter ? declaration.Length : 0;
        foreach (int buffer in new[] { 1, 2, 7, 64 })
        {
            using var exact = new Utf16ParserInput(new StringReader(subset), documentLimit: subset.Length + expanded,
                entityLimit: Math.Max(1, expanded), bufferSize: buffer);
            var entity = new InternalSubsetReader(exact).ReadModel().Entities[("e", false)];
            entity.SystemId.ShouldBe("s%23&literal;"); entity.PublicId.ShouldBe("  p  ");
            exact.Budget.DocumentCharacters.ShouldBe(subset.Length + expanded);
            exact.Budget.EntityCharacters.ShouldBe(expanded);
            using var shortInput = new Utf16ParserInput(new StringReader(subset), documentLimit: subset.Length + expanded - 1, bufferSize: buffer);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(shortInput).ReadModel()).Code.ShouldBe(ParserErrorCode.DocumentLimit);
            if (parameter)
            {
                using var entityShort = new Utf16ParserInput(new StringReader(subset), entityLimit: expanded - 1, bufferSize: buffer);
                ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(entityShort).ReadModel()).Code.ShouldBe(ParserErrorCode.EntityLimit);
            }
        }
    }

    [Test]
    public void External_identifier_Eol_and_CharRef_layers_remain_distinct()
    {
        const string subset = "<!ENTITY root SYSTEM 'a\r\nb\rc'><!ENTITY % p \"<!ENTITY nested SYSTEM 'a&#13;b&#13;&#10;c'>\">%p;";
        using var input = new Utf16ParserInput(new StringReader(subset), bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadModel();
        model.Entities[("root", false)].SystemId.ShouldBe("a\nb\nc");
        model.Entities[("nested", false)].SystemId.ShouldBe("a\rb\r\nc");
        model.Entities[("nested", false)].Origin!.Value.IsFromParameterEntity.ShouldBeTrue();
    }

    [Test]
    public void Literal_refill_source_exceptions_keep_identity_and_unfinished_model_is_not_published()
    {
        var failure = new IOException("literal source");
        using var source = new FailingLiteralReader("<!ENTITY e SYSTEM 'unfinished", failure);
        using var input = new Utf16ParserInput(source, bufferSize: 1);
        DtdModel? model = null;
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => model = new InternalSubsetReader(input).ReadModel()).ShouldBeSameAs(failure);
        model.ShouldBeNull(); input.State.ShouldBe(ParserInputState.Error);
        int calls = source.ReadCalls;
        input.Read().ShouldBe(-1); input.Dispose();
        source.ReadCalls.ShouldBe(calls); source.IsDisposed.ShouldBeFalse();
    }

    private static void Drain(CoreXmlReader reader) { while (reader.Read()) { } }
    private static void AssertInputTerminal(Utf16ParserInput input, RecordingReader source)
    {
        int calls = source.Requests.Count;
        input.State.ShouldBe(ParserInputState.Error); input.EntityDepth.ShouldBe(0);
        input.Read().ShouldBe(-1); input.Peek().ShouldBe(-1); input.Dispose(); input.Dispose();
        source.Requests.Count.ShouldBe(calls); source.IsDisposed.ShouldBeFalse();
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
