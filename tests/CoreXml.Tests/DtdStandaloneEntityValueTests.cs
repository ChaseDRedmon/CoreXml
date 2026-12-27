using System.Text;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class DtdStandaloneEntityValueTests
{
    // Historical method names retain case IDs; assertions follow A3-P deferral/profile policy.
    private const string Base = "urn:stx:standalone-entityvalue";
    public static IEnumerable<object[]> Violations()
    {
        foreach (string storage in new[] { "internal", "system", "public" })
        foreach (bool prior in new[] { false, true })
        foreach (bool parameterOwner in new[] { false, true })
        foreach (bool duplicateOwner in new[] { false, true }) yield return [storage, prior, parameterOwner, duplicateOwner];
    }
    [TestCaseSource(nameof(Violations))]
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
            using var reader = bytes ? new Utf16ConformanceXmlReader(stream, true, bufferSize: chunk, baseUri: Base, historicalExperimentalSemantics: true) : new Utf16ConformanceXmlReader(text, true, bufferSize: chunk, baseUri: Base, historicalExperimentalSemantics: true);
            reader.Read().ShouldBeTrue(); reader.Standalone.ShouldBe(true); reader.NodeType.ShouldBe(CoreXmlNodeType.XmlDeclaration);
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Whitespace); reader.Value.ShouldBe("\n");
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read());
            error.Code.ShouldBe(ParserErrorCode.UnsupportedDtdProfile); error.UnresolvedReference.ShouldBeNull(); reader.Dtd.ShouldBeNull();
            // The profile gate reports the first nonempty effective PE binding, including an unused owner.
            error.Location.ShouldBe(Position(xml, "<!ENTITY % ")); error.LineNumber.ShouldBe(error.Location.Line); error.LinePosition.ShouldBe(error.Location.Column);
            reader.Input.Budget.EntityCharacters.ShouldBe(target.Length); // Only the PE, never its general target or unused owner.
            int calls = bytes ? stream.Calls : text.Requests.Count; (calls > 0).ShouldBeTrue();
            if (bytes && chunk > 1) stream.Sizes.Any(size => size > 1).ShouldBeTrue();
            AssertTerminal(reader); reader.Standalone.ShouldBe(true); (bytes ? stream.Calls : text.Requests.Count).ShouldBe(calls);
            text.IsDisposed.ShouldBeFalse(); stream.IsDisposed.ShouldBeFalse();
        }
    }
    [TestCase(null)] [TestCase("no")]
    public void Absent_and_no_standalone_keep_the_existing_bypassed_reference_semantics(string? standalone)
    {
        foreach (string storage in new[] { "internal", "system", "public" })
        foreach (bool bytes in new[] { false, true })
        {
            string xml = (standalone is null ? "" : "<?xml version='1.0' standalone='no'?>") + "<!DOCTYPE r [<!ENTITY owner '&target;'>" + Pe(Target(storage)) + "]><r/>";
            using var text = new StringReader(xml); using var stream = new ChunkStream(Encoding.UTF8.GetBytes(xml), 7);
            using var reader = bytes ? new Utf16ConformanceXmlReader(stream, true, bufferSize: 7, historicalExperimentalSemantics: true) : new Utf16ConformanceXmlReader(text, true, bufferSize: 7, historicalExperimentalSemantics: true);
            Drain(reader); reader.Standalone.ShouldBe(standalone is null ? (bool?)null : false);
            reader.Dtd!.Entities[("owner", false)].Text.ShouldBe("&target;"); reader.Dtd.Entities[("target", false)].Origin!.Value.IsExternalMarkupDeclaration.ShouldBeTrue();
        }
    }
    [TestCase(false)] [TestCase(true)]
    public void Both_publication_exits_report_saved_reference_after_target_PE_pop_without_extra_charging(bool bracket)
    {
        const string target = "<!ENTITY target 'value'>";
        string subset = "<!ENTITY owner '&target;'>" + Pe(target);
        using var source = new RecordingReader(subset + (bracket ? "]unread" : ""), 1);
        using var input = new Utf16ParserInput(source, documentLimit: subset.Length + target.Length + (bracket ? 1 : 0), entityLimit: target.Length, bufferSize: 1, baseUri: Base);
        var lexer = new InternalSubsetReader(input); DtdModel? model = null;
        model = lexer.ReadModel(stopAtEndBracket: bracket);
        model.ShouldNotBeNull(); model.Entities[("owner", false)].Text.ShouldBe("&target;");
        source.Supplied.ShouldBe(subset.Length + (bracket ? 1 : 0));
        input.Budget.DocumentCharacters.ShouldBe(subset.Length + target.Length + (bracket ? 1 : 0)); input.Budget.EntityCharacters.ShouldBe(target.Length);
        input.EntityDepth.ShouldBe(0); int calls = source.Requests.Count;
        input.State.ShouldBe(bracket ? ParserInputState.Active : ParserInputState.EndOfInput);
        input.Peek().ShouldBe(bracket ? ']' : -1);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => lexer.ReadModel()); input.Dispose(); source.Requests.Count.ShouldBe(calls); source.IsDisposed.ShouldBeFalse();
    }

    [Test]
    public void ReadAll_arity_and_default_non_yes_context_are_preserved()
    {
        string subset = "<!ENTITY owner '&target;'>" + Pe(Target("internal"));
        using var input = new Utf16ParserInput(new StringReader(subset), bufferSize: 1);
        new InternalSubsetReader(input).ReadAll()[("owner", false)].Text.ShouldBe("&target;");
    }
    [TestCase("forward-root")] [TestCase("missing")] [TestCase("unused-cycle")] [TestCase("root-external")]
    [TestCase("charref-amp")] [TestCase("reference-in-pe")] [TestCase("parameter-name-only")]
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
        using var input = new Utf16ParserInput(new StringReader(subset), bufferSize: 1);
        // Historical M22 missing-name cases now publish as raw EntityValue data.
        var model = new InternalSubsetReader(input).ReadModel();
        model.Entities[("owner", false)].Text.ShouldBe(string.Equals(kind, "unused-cycle", StringComparison.Ordinal) ? "&owner;" : "&target;");
        model.HasParameterEntityReferences.ShouldBe(kind is "charref-amp" or "reference-in-pe");
        if (string.Equals(kind, "reference-in-pe", StringComparison.Ordinal)) model.Entities[("owner", false)].Origin!.Value.IsFromParameterEntity.ShouldBeTrue();
        if (kind is "forward-root" or "missing" or "unused-cycle" or "root-external" or "parameter-name-only") input.Budget.EntityCharacters.ShouldBe(0);
    }
    [TestCase("amp","&#38;#38;")] [TestCase("lt","&#38;#60;")]
    [TestCase("gt","&#62;")] [TestCase("apos","&#39;")] [TestCase("quot","&#34;")]
    public void Every_predefined_name_is_exempt_even_with_a_legal_PE_declaration(string name, string literal)
    {
        string replacement = "<!ENTITY " + name + " '" + literal + "'>";
        string subset = "<!ENTITY owner '&" + name + ";'>" + Pe(replacement);
        using var input = new Utf16ParserInput(new StringReader(subset), entityLimit: replacement.Length, bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadModel();
        model.Entities[("owner", false)].Text.ShouldBe("&" + name + ";");
        model.Entities[(name, false)].Origin!.Value.IsFromParameterEntity.ShouldBeTrue(); input.Budget.EntityCharacters.ShouldBe(replacement.Length);
    }
    [TestCase(false)] [TestCase(true)]
    public void First_general_binding_not_the_last_or_the_parameter_namespace_controls_the_check(bool rootFirst)
    {
        const string root = "<!ENTITY target 'root'>";
        string pe = Pe("<!ENTITY target 'pe'>");
        string subset = (rootFirst ? root + pe : pe + root) + "<!ENTITY % target 'separate'><!ENTITY owner '&target;'>";
        using var input = new Utf16ParserInput(new StringReader(subset), bufferSize: 1, baseUri: Base);
        if (rootFirst)
        {
            var model = new InternalSubsetReader(input).ReadModel();
            model.Entities[("target", false)].Text.ShouldBe("root"); model.Entities[("target", false)].Origin!.Value.IsFromParameterEntity.ShouldBeFalse();
        }
        else { var model = new InternalSubsetReader(input).ReadModel(); model.Entities[("target", false)].Text.ShouldBe("pe"); model.Entities[("target", false)].Origin!.Value.IsFromParameterEntity.ShouldBeTrue(); }
    }
    [TestCase(false)] [TestCase(true)]
    public void Unparsed_target_keeps_its_existing_diagnostic_and_reference_order_is_left_to_right(bool unparsedFirst)
    {
        string subset = "<!ENTITY owner '" + (unparsedFirst ? "&u;&target;" : "&target;&u;") + "'>" + Pe("<!ENTITY target 'value'><!ENTITY u SYSTEM 'urn:unused' NDATA n>");
        using var input = new Utf16ParserInput(new StringReader(subset), bufferSize: 1, baseUri: Base);
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadModel());
        error.Message.ShouldContain("EntityValue cannot reference unparsed entity 'u'",Shouldly.Case.Sensitive); error.Location.ShouldBe(Position(subset, "&u;"));
        error.UnresolvedReference.ShouldBeNull();
    }
    [TestCase("document")] [TestCase("entity")]
    public void Quota_failure_during_parsing_precedes_publication_check(string quota)
    {
        const string target = "<!ENTITY target 'value'>"; string subset = "<!ENTITY owner '&target;'>" + Pe(target);
        using var input = new Utf16ParserInput(new StringReader(subset), documentLimit: subset.Length + target.Length - (string.Equals(quota, "document", StringComparison.Ordinal) ? 1 : 0),
            entityLimit: target.Length - (string.Equals(quota, "entity", StringComparison.Ordinal) ? 1 : 0), bufferSize: 1);
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadModel());
        error.Code.ShouldBe(string.Equals(quota, "document", StringComparison.Ordinal) ? ParserErrorCode.DocumentLimit : ParserErrorCode.EntityLimit); error.UnresolvedReference.ShouldBeNull();
        error.Message.ShouldNotContain("Standalone EntityValue",Shouldly.Case.Sensitive); input.EntityDepth.ShouldBe(0);
    }

    [Test]
    public void Syntax_and_source_failure_before_publication_keep_precedence_and_original_exception_identity()
    {
        string subset = "<!ENTITY owner '&target;'>" + Pe(Target("internal"));
        using var invalid = new Utf16ParserInput(new StringReader(subset + "<!ELEMENT r (a|)>"), bufferSize: 1);
        var syntax = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(invalid).ReadModel()); syntax.Message.ShouldNotContain("Standalone EntityValue",Shouldly.Case.Sensitive);
        var sentinel = new IOException("source EOF"); using var source = new FailingEofReader(subset, sentinel); using var input = new Utf16ParserInput(source, bufferSize: 1);
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => new InternalSubsetReader(input).ReadModel()).ShouldBeSameAs(sentinel);
        input.State.ShouldBe(ParserInputState.Error); int calls = source.Calls; input.Read().ShouldBe(-1); input.Dispose(); source.Calls.ShouldBe(calls); source.IsDisposed.ShouldBeFalse();
    }
    [TestCase(false)] [TestCase(true)]
    public void Declaration_or_stream_encoding_failure_does_not_commit_standalone_or_reach_DTD_checks(bool unsupported)
    {
        string xml = "<?xml version='1.0' encoding='" + (unsupported ? "unknown-encoding" : "utf-16") + "' standalone='yes'?>" +
            "<!DOCTYPE r [<!ENTITY owner '&target;'>" + Pe(Target("internal")) + "]><r/>";
        using var source = new ChunkStream(Encoding.UTF8.GetBytes(xml), 1); using var reader = new Utf16ConformanceXmlReader(source, true, bufferSize: 1, historicalExperimentalSemantics: true);
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read());
        error.Code.ShouldBe(unsupported ? ParserErrorCode.UnsupportedEncoding : ParserErrorCode.InvalidEncoding);
        reader.Standalone.ShouldBeNull(); reader.Dtd.ShouldBeNull(); error.Message.ShouldNotContain("Standalone EntityValue",Shouldly.Case.Sensitive); AssertTerminal(reader); source.IsDisposed.ShouldBeFalse();
    }
    [TestCase("yes")] [TestCase("no")]
    public void Root_declared_external_reference_still_rejects_on_actual_use_without_resource_access(string standalone)
    {
        string xml = "<?xml version='1.0' standalone='" + standalone + "'?><!DOCTYPE r [<!ENTITY owner '&target;'><!ENTITY target SYSTEM 'urn:never-resolved'>]><r>&target;</r>";
        using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), true, bufferSize: 1, historicalExperimentalSemantics: true);
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)); error.Code.ShouldBe(ParserErrorCode.ExternalResource); error.UnresolvedReference.ShouldBeNull(); AssertTerminal(reader);
    }

    private static string Target(string storage) => storage switch { "system" => "<!ENTITY target SYSTEM 'urn:never-resolved'>", "public" => "<!ENTITY target PUBLIC '' 'urn:never-resolved'>", _ => "<!ENTITY target 'value'>" };
    // Fixture construction: preserve literal syntax through the outer EntityValue decoding pass.
    private static string Pe(string replacement) => "<!ENTITY % defs \"" + replacement.Replace("&", "&#38;", StringComparison.Ordinal).Replace("%", "&#37;", StringComparison.Ordinal).Replace("\"", "&#34;", StringComparison.Ordinal) + "\">%defs;";
    private static SourceLocation Position(string source, string token)
    {
        int index = source.IndexOf(token, StringComparison.Ordinal); (index >= 0).ShouldBeTrue();
        int line = source.AsSpan(0, index).Count('\n') + 1, column = index - source.LastIndexOf('\n', index);
        return new(Base, line, column, 0);
    }
    private static void AssertTerminal(Utf16ConformanceXmlReader reader)
    {
        var location = reader.Input.Location; long document = reader.Input.Budget.DocumentCharacters, entity = reader.Input.Budget.EntityCharacters;
        reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.Input.EntityDepth.ShouldBe(0);
        for (int i = 0; i < 8; i++) reader.Read().ShouldBeFalse(); reader.Close(); reader.Close();
        reader.ReadState.ShouldBe(CoreXmlReadState.Closed); reader.Input.Location.ShouldBe(location); reader.Input.Budget.DocumentCharacters.ShouldBe(document); reader.Input.Budget.EntityCharacters.ShouldBe(entity);
    }
    private static void Drain(Utf16ConformanceXmlReader reader) { while (reader.Read()) { } }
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
