using System.Text;
using System.Text.Xml.Experimental.Reader;
using System.Xml;
using Xunit;
using RecordingReader = SystemTextXml.Tests.CandidateReaderTests.RecordingReader;

namespace SystemTextXml.Tests;

public sealed class DtdStandaloneEntityValueTests
{
    private const string Base = "urn:stx:standalone-entityvalue";
    public static IEnumerable<object[]> Violations()
    {
        foreach (string storage in new[] { "internal", "system", "public" })
        foreach (bool prior in new[] { false, true })
        foreach (bool parameterOwner in new[] { false, true })
        foreach (bool duplicateOwner in new[] { false, true }) yield return [storage, prior, parameterOwner, duplicateOwner];
    }

    [Theory]
    [MemberData(nameof(Violations))]
    public void Standalone_raw_references_outside_PE_require_a_non_PE_binding_even_in_unused_or_losing_owners(string storage, bool prior, bool parameterOwner, bool duplicateOwner)
    {
        string target = Target(storage), definitions = Pe(target);
        string marker = parameterOwner ? "% " : "";
        string owner = (duplicateOwner ? "<!ENTITY " + marker + "owner 'kept'>" : "") + "<!ENTITY " + marker + "owner 'line\r\n&target;'>";
        string xml = "<?xml version='1.0' standalone='yes'?>\r\n<!DOCTYPE r [" + (prior ? definitions + owner : owner + definitions) + "]><r/>";
        foreach (int chunk in new[] { 1, 7, 64 })
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new RecordingReader(xml, chunk); using var stream = new ChunkStream(Encoding.UTF8.GetBytes(xml), chunk);
            using var reader = bytes ? new CandidateXmlReader(stream, true, bufferSize: chunk, baseUri: Base) : new CandidateXmlReader(text, true, bufferSize: chunk, baseUri: Base);
            Assert.True(reader.Read()); Assert.True(reader.Standalone); Assert.Equal(XmlNodeType.XmlDeclaration, reader.NodeType);
            Assert.True(reader.Read()); Assert.Equal(XmlNodeType.Whitespace, reader.NodeType); Assert.Equal("\n", reader.Value);
            var error = Assert.Throws<ParserFailure>(() => reader.Read());
            AssertViolation(error, "target", Position(xml, "&target;")); Assert.Null(reader.Dtd);
            Assert.Equal(target.Length, reader.Input.Budget.EntityCharacters); // Only the PE, never its general target or unused owner.
            int calls = bytes ? stream.Calls : text.Requests.Count; Assert.True(calls > 0);
            if (bytes && chunk > 1) Assert.Contains(stream.Sizes, size => size > 1);
            AssertTerminal(reader); Assert.True(reader.Standalone); Assert.Equal(calls, bytes ? stream.Calls : text.Requests.Count);
            Assert.False(text.IsDisposed); Assert.False(stream.IsDisposed);
        }
    }

    [Theory]
    [InlineData(null)] [InlineData("no")]
    public void Absent_and_no_standalone_keep_the_existing_bypassed_reference_semantics(string? standalone)
    {
        foreach (string storage in new[] { "internal", "system", "public" })
        foreach (bool bytes in new[] { false, true })
        {
            string xml = (standalone is null ? "" : "<?xml version='1.0' standalone='no'?>") + "<!DOCTYPE r [<!ENTITY owner '&target;'>" + Pe(Target(storage)) + "]><r/>";
            using var text = new StringReader(xml); using var stream = new ChunkStream(Encoding.UTF8.GetBytes(xml), 7);
            using var reader = bytes ? new CandidateXmlReader(stream, true, bufferSize: 7) : new CandidateXmlReader(text, true, bufferSize: 7);
            Drain(reader); Assert.Equal(standalone is null ? (bool?)null : false, reader.Standalone);
            Assert.Equal("&target;", reader.Dtd!.Entities[("owner", false)].Text); Assert.True(reader.Dtd.Entities[("target", false)].Origin!.Value.IsExternalMarkupDeclaration);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Both_publication_exits_report_saved_reference_after_target_PE_pop_without_extra_charging(bool bracket)
    {
        const string target = "<!ENTITY target 'value'>";
        string subset = "<!ENTITY owner '&target;'>" + Pe(target);
        using var source = new RecordingReader(subset + (bracket ? "]unread" : ""), 1);
        using var input = new ParserInput(source, documentLimit: subset.Length + target.Length + (bracket ? 1 : 0), entityLimit: target.Length, bufferSize: 1, baseUri: Base);
        var lexer = new InternalSubsetReader(input); DtdModel? model = null;
        var error = Assert.Throws<ParserFailure>(() => model = lexer.ReadModel(stopAtEndBracket: bracket, standalone: true));
        Assert.Null(model); AssertViolation(error, "target", Position(subset, "&target;"));
        Assert.Equal(subset.Length + (bracket ? 1 : 0), source.Supplied);
        Assert.Equal(subset.Length + target.Length + (bracket ? 1 : 0), input.Budget.DocumentCharacters); Assert.Equal(target.Length, input.Budget.EntityCharacters);
        Assert.Equal(0, input.EntityDepth); int calls = source.Requests.Count;
        Assert.Equal(ParserInputState.Error, input.State); Assert.Equal(-1, input.Read());
        Assert.Throws<InvalidOperationException>(() => lexer.ReadModel(standalone: true)); input.Dispose(); Assert.Equal(calls, source.Requests.Count); Assert.False(source.IsDisposed);
    }

    [Fact]
    public void ReadAll_arity_and_default_non_yes_context_are_preserved()
    {
        string subset = "<!ENTITY owner '&target;'>" + Pe(Target("internal"));
        using var input = new ParserInput(new StringReader(subset), bufferSize: 1);
        Assert.Equal("&target;", new InternalSubsetReader(input).ReadAll()[("owner", false)].Text);
    }

    [Theory]
    [InlineData("forward-root")] [InlineData("missing")] [InlineData("unused-cycle")] [InlineData("root-external")]
    [InlineData("charref-amp")] [InlineData("reference-in-pe")] [InlineData("parameter-name-only")]
    public void Narrow_check_does_not_expand_rescan_or_validate_unimplemented_reference_cases(string kind)
    {
        string subset = kind switch
        {
            "forward-root" => "<!ENTITY owner '&target;'><!ENTITY target 'root'>",
            "missing" => "<!ENTITY owner '&target;'>",
            "unused-cycle" => "<!ENTITY owner '&owner;'>",
            "root-external" => "<!ENTITY owner '&target;'><!ENTITY target SYSTEM 'urn:never-resolved'>",
            "charref-amp" => "<!ENTITY owner '&#38;target;'>" + Pe(Target("internal")),
            "reference-in-pe" => Pe("<!ENTITY target 'value'><!ENTITY owner '&target;'>"),
            _ => "<!ENTITY % target 'not-general'><!ENTITY owner '&target;'>"
        };
        using var input = new ParserInput(new StringReader(subset), bufferSize: 1);
        // M22 corrects these two missing-name expectations; inputs and test identities are retained.
        if (kind is "missing" or "parameter-name-only")
        {
            var error = Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel(standalone: true));
            Assert.Equal(ParserErrorCode.MalformedSubset, error.Code); Assert.Null(error.UnresolvedReference);
            Assert.Contains("Standalone EntityValue references undeclared entity 'target'.", error.Message);
            Assert.Equal(new SourceLocation("", 1, subset.IndexOf("&target;", StringComparison.Ordinal) + 1, 0), error.Location);
            Assert.Equal(0, input.Budget.EntityCharacters);
            return;
        }
        var model = new InternalSubsetReader(input).ReadModel(standalone: true);
        Assert.Equal(kind == "unused-cycle" ? "&owner;" : "&target;", model.Entities[("owner", false)].Text);
        Assert.Equal(kind is "charref-amp" or "reference-in-pe", model.HasParameterEntityReferences);
        if (kind == "reference-in-pe") Assert.True(model.Entities[("owner", false)].Origin!.Value.IsFromParameterEntity);
        if (kind is "forward-root" or "missing" or "unused-cycle" or "root-external" or "parameter-name-only") Assert.Equal(0, input.Budget.EntityCharacters);
    }

    [Theory]
    [InlineData("amp", "&#38;#38;")] [InlineData("lt", "&#38;#60;")]
    [InlineData("gt", "&#62;")] [InlineData("apos", "&#39;")] [InlineData("quot", "&#34;")]
    public void Every_predefined_name_is_exempt_even_with_a_legal_PE_declaration(string name, string literal)
    {
        string replacement = "<!ENTITY " + name + " '" + literal + "'>";
        string subset = "<!ENTITY owner '&" + name + ";'>" + Pe(replacement);
        using var input = new ParserInput(new StringReader(subset), entityLimit: replacement.Length, bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadModel(standalone: true);
        Assert.Equal("&" + name + ";", model.Entities[("owner", false)].Text);
        Assert.True(model.Entities[(name, false)].Origin!.Value.IsFromParameterEntity); Assert.Equal(replacement.Length, input.Budget.EntityCharacters);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void First_general_binding_not_the_last_or_the_parameter_namespace_controls_the_check(bool rootFirst)
    {
        const string root = "<!ENTITY target 'root'>";
        string pe = Pe("<!ENTITY target 'pe'>");
        string subset = (rootFirst ? root + pe : pe + root) + "<!ENTITY % target 'separate'><!ENTITY owner '&target;'>";
        using var input = new ParserInput(new StringReader(subset), bufferSize: 1, baseUri: Base);
        if (rootFirst)
        {
            var model = new InternalSubsetReader(input).ReadModel(standalone: true);
            Assert.Equal("root", model.Entities[("target", false)].Text); Assert.False(model.Entities[("target", false)].Origin!.Value.IsFromParameterEntity);
        }
        else AssertViolation(Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel(standalone: true)), "target", Position(subset, "&target;"));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Unparsed_target_keeps_its_existing_diagnostic_and_reference_order_is_left_to_right(bool unparsedFirst)
    {
        string subset = "<!ENTITY owner '" + (unparsedFirst ? "&u;&target;" : "&target;&u;") + "'>" + Pe("<!ENTITY target 'value'><!ENTITY u SYSTEM 'urn:unused' NDATA n>");
        using var input = new ParserInput(new StringReader(subset), bufferSize: 1, baseUri: Base);
        var error = Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel(standalone: true));
        if (unparsedFirst) { Assert.Contains("EntityValue cannot reference unparsed entity 'u'", error.Message); Assert.Equal(Position(subset, "&u;"), error.Location); }
        else AssertViolation(error, "target", Position(subset, "&target;"));
        Assert.Null(error.UnresolvedReference);
    }

    [Theory]
    [InlineData("document")] [InlineData("entity")]
    public void Quota_failure_during_parsing_precedes_publication_check(string quota)
    {
        const string target = "<!ENTITY target 'value'>"; string subset = "<!ENTITY owner '&target;'>" + Pe(target);
        using var input = new ParserInput(new StringReader(subset), documentLimit: subset.Length + target.Length - (quota == "document" ? 1 : 0),
            entityLimit: target.Length - (quota == "entity" ? 1 : 0), bufferSize: 1);
        var error = Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel(standalone: true));
        Assert.Equal(quota == "document" ? ParserErrorCode.DocumentLimit : ParserErrorCode.EntityLimit, error.Code); Assert.Null(error.UnresolvedReference);
        Assert.DoesNotContain("Standalone EntityValue", error.Message); Assert.Equal(0, input.EntityDepth);
    }

    [Fact]
    public void Syntax_and_source_failure_before_publication_keep_precedence_and_original_exception_identity()
    {
        string subset = "<!ENTITY owner '&target;'>" + Pe(Target("internal"));
        using var invalid = new ParserInput(new StringReader(subset + "<!ELEMENT r (a|)>"), bufferSize: 1);
        var syntax = Assert.Throws<ParserFailure>(() => new InternalSubsetReader(invalid).ReadModel(standalone: true)); Assert.DoesNotContain("Standalone EntityValue", syntax.Message);
        var sentinel = new IOException("source EOF"); using var source = new FailingEofReader(subset, sentinel); using var input = new ParserInput(source, bufferSize: 1);
        Assert.Same(sentinel, Assert.Throws<IOException>(() => new InternalSubsetReader(input).ReadModel(standalone: true)));
        Assert.Equal(ParserInputState.Error, input.State); int calls = source.Calls; Assert.Equal(-1, input.Read()); input.Dispose(); Assert.Equal(calls, source.Calls); Assert.False(source.IsDisposed);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Declaration_or_stream_encoding_failure_does_not_commit_standalone_or_reach_DTD_checks(bool unsupported)
    {
        string xml = "<?xml version='1.0' encoding='" + (unsupported ? "unknown-encoding" : "utf-16") + "' standalone='yes'?>" +
            "<!DOCTYPE r [<!ENTITY owner '&target;'>" + Pe(Target("internal")) + "]><r/>";
        using var source = new ChunkStream(Encoding.UTF8.GetBytes(xml), 1); using var reader = new CandidateXmlReader(source, true, bufferSize: 1);
        var error = Assert.Throws<ParserFailure>(() => reader.Read());
        Assert.Equal(unsupported ? ParserErrorCode.UnsupportedEncoding : ParserErrorCode.InvalidEncoding, error.Code);
        Assert.Null(reader.Standalone); Assert.Null(reader.Dtd); Assert.DoesNotContain("Standalone EntityValue", error.Message); AssertTerminal(reader); Assert.False(source.IsDisposed);
    }

    [Theory]
    [InlineData("yes")] [InlineData("no")]
    public void Root_declared_external_reference_still_rejects_on_actual_use_without_resource_access(string standalone)
    {
        string xml = "<?xml version='1.0' standalone='" + standalone + "'?><!DOCTYPE r [<!ENTITY owner '&target;'><!ENTITY target SYSTEM 'urn:never-resolved'>]><r>&target;</r>";
        using var reader = new CandidateXmlReader(new StringReader(xml), true, bufferSize: 1);
        var error = Assert.Throws<ParserFailure>(() => Drain(reader)); Assert.Equal(ParserErrorCode.ExternalResource, error.Code); Assert.Null(error.UnresolvedReference); AssertTerminal(reader);
    }

    private static string Target(string storage) => storage switch { "system" => "<!ENTITY target SYSTEM 'urn:never-resolved'>", "public" => "<!ENTITY target PUBLIC '' 'urn:never-resolved'>", _ => "<!ENTITY target 'value'>" };
    // Fixture construction: preserve literal syntax through the outer EntityValue decoding pass.
    private static string Pe(string replacement) => "<!ENTITY % defs \"" + replacement.Replace("&", "&#38;", StringComparison.Ordinal).Replace("%", "&#37;", StringComparison.Ordinal).Replace("\"", "&#34;", StringComparison.Ordinal) + "\">%defs;";
    private static SourceLocation Position(string source, string token)
    {
        int index = source.IndexOf(token, StringComparison.Ordinal); Assert.True(index >= 0);
        int line = source.AsSpan(0, index).Count('\n') + 1, column = index - source.LastIndexOf('\n', index);
        return new(Base, line, column, 0);
    }
    private static void AssertViolation(ParserFailure error, string name, SourceLocation location)
    {
        Assert.Equal(ParserErrorCode.MalformedSubset, error.Code); Assert.Equal(location, error.Location);
        Assert.Equal(location.Line, error.LineNumber); Assert.Equal(location.Column, error.LinePosition); Assert.Null(error.UnresolvedReference);
        Assert.Contains("Standalone EntityValue cannot reference entity '" + name + "' declared in a parameter entity.", error.Message);
    }
    private static void AssertTerminal(CandidateXmlReader reader)
    {
        var location = reader.Input.Location; long document = reader.Input.Budget.DocumentCharacters, entity = reader.Input.Budget.EntityCharacters;
        Assert.Equal(ReadState.Error, reader.ReadState); Assert.Equal(0, reader.Input.EntityDepth);
        for (int i = 0; i < 8; i++) Assert.False(reader.Read()); reader.Close(); reader.Close();
        Assert.Equal(ReadState.Closed, reader.ReadState); Assert.Equal(location, reader.Input.Location); Assert.Equal(document, reader.Input.Budget.DocumentCharacters); Assert.Equal(entity, reader.Input.Budget.EntityCharacters);
    }
    private static void Drain(CandidateXmlReader reader) { while (reader.Read()) { } }
    private sealed class ChunkStream(byte[] bytes, int chunk) : MemoryStream(bytes)
    {
        internal int Calls { get; private set; }
        internal List<int> Sizes { get; } = [];
        internal bool IsDisposed { get; private set; }
        public override int Read(byte[] buffer, int offset, int count) { Calls++; int read = base.Read(buffer, offset, Math.Min(count, chunk)); Sizes.Add(read); return read; }
        protected override void Dispose(bool disposing) { IsDisposed = true; base.Dispose(disposing); }
    }
    private sealed class FailingEofReader(string text, IOException error) : StringReader(text)
    {
        internal int Calls { get; private set; }
        internal bool IsDisposed { get; private set; }
        public override int Read(char[] buffer, int index, int count) { Calls++; int read = base.Read(buffer, index, Math.Min(1, count)); if (read == 0) throw error; return read; }
        protected override void Dispose(bool disposing) { IsDisposed = true; base.Dispose(disposing); }
    }
}
