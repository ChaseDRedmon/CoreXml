using System.Text;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using System.Xml;
using Xunit;
using RecordingReader = SystemTextXml.Tests.CandidateReaderTests.RecordingReader;

namespace SystemTextXml.Tests;

public sealed class DtdStandaloneMissingEntityValueTests
{
    // Historical method names retain case IDs; assertions follow A3-P deferral/profile policy.
    private const string Base = "not a URI []";
    private const string Comment = "<!--admitted-->";
    public static IEnumerable<object[]> MissingOwners()
    {
        foreach (string history in new[] { "none", "prior", "after" })
        foreach (bool parameter in new[] { false, true })
        foreach (bool duplicate in new[] { false, true }) yield return [history, parameter, duplicate];
    }

    [Theory]
    [MemberData(nameof(MissingOwners))]
    public void Standalone_requires_a_general_binding_for_unused_and_losing_root_occurrences(string history, bool parameter, bool duplicate)
    {
        string owner = (duplicate ? "<!ENTITY " + (parameter ? "% " : "") + "owner 'kept'>" : "") +
            "<!ENTITY " + (parameter ? "% " : "") + "owner 'prefix\r\n&missing;'>";
        string subset = (string.Equals(history, "prior", StringComparison.Ordinal) ? Pe(Comment) : "") + owner + (string.Equals(history, "after", StringComparison.Ordinal) ? Pe(Comment) : "");
        string xml = "<?xml version='1.0' standalone='yes'?><!DOCTYPE r [" + subset + "]><r/>";
        foreach (int chunk in new[] { 1, 7, 64 })
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new RecordingReader(xml, chunk); using var stream = new ChunkStream(Encoding.UTF8.GetBytes(xml), chunk);
            using var reader = bytes ? new CandidateXmlReader(stream, true, bufferSize: chunk, baseUri: Base, historicalExperimentalSemantics: true)
                : new CandidateXmlReader(text, true, bufferSize: chunk, baseUri: Base, historicalExperimentalSemantics: true);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.XmlDeclaration, reader.NodeType); Assert.True(reader.Standalone);
            if (string.Equals(history, "none", StringComparison.Ordinal))
            {
                var error = Assert.Throws<ParserFailure>(() => reader.Read());
                Assert.Equal(ParserErrorCode.MalformedSubset, error.Code); Assert.Null(error.UnresolvedReference); Assert.Null(reader.Dtd);
                Assert.Contains("EntityValue references undeclared entity 'missing'.", error.Message); Assert.Equal(Location(xml, "&missing;"), error.Location);
            }
            else
            {
                var error = Assert.Throws<ParserFailure>(() => reader.Read());
                Assert.Equal(ParserErrorCode.UnsupportedDtdProfile, error.Code); Assert.Null(error.UnresolvedReference); Assert.Null(reader.Dtd);
                // The profile gate precedes missing-reference checks and reports the first nonempty effective PE binding.
                Assert.Equal(Location(xml, "<!ENTITY % "), error.Location); Assert.Equal(error.Location.Line, error.LineNumber); Assert.Equal(error.Location.Column, error.LinePosition);
            }
            Assert.Equal(string.Equals(history, "none", StringComparison.Ordinal) ? 0 : Comment.Length, reader.Input.Budget.EntityCharacters);
            int calls = bytes ? stream.Calls : text.Requests.Count; Assert.True(calls > 0);
            if (bytes && chunk > 1) Assert.Contains(stream.Sizes, size => size > 1);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.Equal(0, reader.Input.EntityDepth);
            var location = reader.Input.Location; long budget = reader.Input.Budget.DocumentCharacters;
            for (int i = 0; i < 8; i++) Assert.False(reader.Read()); reader.Close(); reader.Close();
            Assert.True(reader.Standalone); Assert.Equal(CoreXmlReadState.Closed, reader.ReadState); Assert.Equal(location, reader.Input.Location);
            Assert.Equal(budget, reader.Input.Budget.DocumentCharacters); Assert.Equal(calls, bytes ? stream.Calls : text.Requests.Count);
            Assert.False(text.IsDisposed); Assert.False(stream.IsDisposed);
        }
    }

    [Theory]
    [InlineData(null)] [InlineData("no")]
    public void Non_yes_contexts_keep_current_deferral_not_a_full_Entity_Declared_policy(string? standalone)
    {
        foreach (string history in new[] { "none", "prior", "after" })
        foreach (bool bytes in new[] { false, true })
        {
            string subset = (string.Equals(history, "prior", StringComparison.Ordinal) ? Pe(Comment) : "") + "<!ENTITY owner '&missing;'>" + (string.Equals(history, "after", StringComparison.Ordinal) ? Pe(Comment) : "");
            string xml = "<?xml version='1.0'" + (standalone is null ? "" : " standalone='no'") + "?><!DOCTYPE r [" + subset + "]><r/>";
            using var text = new StringReader(xml); using var stream = new ChunkStream(Encoding.UTF8.GetBytes(xml), 7);
            using var reader = bytes ? new CandidateXmlReader(stream, true, bufferSize: 7, historicalExperimentalSemantics: true) : new CandidateXmlReader(text, true, bufferSize: 7, historicalExperimentalSemantics: true);
            while (reader.Read()) { }
            Assert.Equal("&missing;", reader.Dtd!.Entities[("owner", false)].Text);
            Assert.False(reader.Dtd.Entities.ContainsKey(("missing", false)));
            Assert.Equal(!string.Equals(history, "none", StringComparison.Ordinal), reader.Dtd.HasParameterEntityReferences);
            Assert.Equal(standalone is null ? (bool?)null : false, reader.Standalone);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void EOF_and_bracket_publication_fail_at_saved_ampersand_after_PE_pop_with_exact_quotas(bool bracket)
    {
        string subset = "<!ENTITY owner '&missing;'>" + Pe(Comment);
        using var source = new RecordingReader(subset + (bracket ? "]unread" : ""), 1);
        using var input = new ParserInput(source, documentLimit: subset.Length + Comment.Length + (bracket ? 1 : 0), entityLimit: Comment.Length, bufferSize: 1, baseUri: Base);
        var lexer = new InternalSubsetReader(input); DtdModel? model = null;
        model = lexer.ReadModel(stopAtEndBracket: bracket);
        Assert.NotNull(model); Assert.Equal("&missing;", model.Entities[("owner", false)].Text); Assert.Equal(0, input.EntityDepth);
        Assert.Equal(subset.Length + (bracket ? 1 : 0), source.Supplied);
        Assert.Equal(subset.Length + Comment.Length + (bracket ? 1 : 0), input.Budget.DocumentCharacters); Assert.Equal(Comment.Length, input.Budget.EntityCharacters);
        int calls = source.Requests.Count; var cursor = input.Location; long budget = input.Budget.DocumentCharacters;
        Assert.Equal(bracket ? ParserInputState.Active : ParserInputState.EndOfInput, input.State); Assert.Equal(bracket ? ']' : -1, input.Peek());
        Assert.Throws<InvalidOperationException>(() => lexer.ReadModel()); input.Dispose();
        Assert.Equal(cursor, input.Location); Assert.Equal(budget, input.Budget.DocumentCharacters); Assert.Equal(calls, source.Requests.Count); Assert.False(source.IsDisposed);
    }

    [Fact]
    public void ReadAll_default_context_rejects_missing_targets_without_PE_references()
    {
        using var input = new ParserInput(new StringReader("<!ENTITY owner '&missing;'>"), bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadAll();
        Assert.Equal("&missing;", model[("owner", false)].Text);
    }

    [Theory]
    [InlineData("amp")] [InlineData("lt")] [InlineData("gt")] [InlineData("apos")] [InlineData("quot")]
    public void Predefined_names_need_no_explicit_binding(string name)
    {
        string subset = "<!ENTITY owner '&" + name + ";'>";
        using var input = new ParserInput(new StringReader(subset), documentLimit: subset.Length, bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadModel();
        Assert.Single(model.Entities); Assert.False(model.Entities.ContainsKey((name, false))); Assert.Equal("&" + name + ";", model.Entities[("owner", false)].Text);
        Assert.Equal(0, input.Budget.EntityCharacters);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Actual_PE_occurrences_remain_exempt_even_in_losing_owners(bool parameter)
    {
        foreach (bool duplicate in new[] { false, true })
        {
            string replacement = (duplicate ? "<!ENTITY " + (parameter ? "% " : "") + "owner 'kept'>" : "") + "<!ENTITY " + (parameter ? "% " : "") + "owner '&missing;'>";
            using var input = new ParserInput(new StringReader(Pe(replacement)), entityLimit: replacement.Length, bufferSize: 1);
            var model = new InternalSubsetReader(input).ReadModel();
            Assert.Equal(duplicate ? "kept" : "&missing;", model.Entities[("owner", parameter)].Text);
            Assert.True(model.Entities[("owner", parameter)].Origin!.Value.IsFromParameterEntity); Assert.True(model.HasParameterEntityReferences);
            Assert.False(model.Entities.ContainsKey(("missing", false))); Assert.Equal(replacement.Length, input.Budget.EntityCharacters);
        }
    }

    [Theory]
    [InlineData("&#38;missing;")] [InlineData("&#x26;missing;")]
    public void CharRef_produced_ampersands_are_not_rescanned(string literal)
    {
        using var input = new ParserInput(new StringReader("<!ENTITY owner '" + literal + "'>"), bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadModel();
        Assert.Equal("&missing;", model.Entities[("owner", false)].Text); Assert.Single(model.Entities);
    }

    [Theory]
    [InlineData("unused-pe")] [InlineData("comment")] [InlineData("pi")] [InlineData("identifiers")]
    public void Unrecognized_replacement_syntax_and_non_EntityValue_contexts_are_not_scanned(string kind)
    {
        string subset = kind switch
        {
            "unused-pe" => Pe("<!ENTITY owner '&missing;'>", invoke: false),
            "comment" => "<!--&missing;-->",
            "pi" => "<?pi &missing;?>",
            _ => "<!ENTITY external SYSTEM '&missing;'><!NOTATION n SYSTEM '&missing;'>"
        };
        using var input = new ParserInput(new StringReader(subset), bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadModel();
        Assert.False(model.Entities.ContainsKey(("owner", false))); Assert.False(model.Entities.ContainsKey(("missing", false)));
        if (string.Equals(kind, "unused-pe", StringComparison.Ordinal)) Assert.Equal("<!ENTITY owner '&missing;'>", model.Entities[("p", true)].Text);
        if (string.Equals(kind, "identifiers", StringComparison.Ordinal)) { Assert.Equal("&missing;", model.Entities[("external", false)].SystemId); Assert.Equal("&missing;", model.Notations["n"].SystemId); }
    }

    [Theory]
    [InlineData("missing", "Missing")] [InlineData("AMP", "Amp")]
    [InlineData("a\u0301", "\u00E1")] [InlineData("\U00010000", "other")]
    public void Lookup_is_exact_not_case_folded_or_Unicode_normalized(string missing, string different)
    {
        string subset = "<!ENTITY owner 'é&" + missing + ";'><!ENTITY " + different + " 'known'>";
        foreach (bool bytes in new[] { false, true })
        {
            string xml = "<?xml version='1.0' standalone='yes'?><!DOCTYPE r [" + subset + "]><r/>";
            using var text = new StringReader(xml); using var stream = new ChunkStream(Encoding.UTF8.GetBytes(xml), 1);
            using var reader = bytes ? new CandidateXmlReader(stream, true, bufferSize: 1, baseUri: Base, historicalExperimentalSemantics: true) : new CandidateXmlReader(text, true, bufferSize: 1, baseUri: Base, historicalExperimentalSemantics: true);
            Assert.True(reader.Read()); var error = Assert.Throws<ParserFailure>(() => reader.Read());
            Assert.Equal(ParserErrorCode.MalformedSubset, error.Code); Assert.Null(error.UnresolvedReference); Assert.Null(reader.Dtd);
            Assert.Contains($"EntityValue references undeclared entity '{missing}'.", error.Message);
            Assert.Equal(Location(xml, "&" + missing + ";"), error.Location);
        }
    }

    [Theory]
    [InlineData("missing-unparsed")] [InlineData("unparsed-missing")] [InlineData("missing-pe")] [InlineData("pe-missing")]
    public void First_offending_raw_token_wins_without_global_unparsed_priority(string order)
    {
        bool missingFirst = order.StartsWith("missing", StringComparison.Ordinal), unparsed = order.Contains("unparsed", StringComparison.Ordinal);
        string subset = "<!ENTITY owner '" + (missingFirst ? "&missing;&target;" : "&target;&missing;") + "'>" +
            (unparsed ? "<!ENTITY target SYSTEM 'urn:unused' NDATA n>" : Pe("<!ENTITY target 'known'>"));
        using var input = new ParserInput(new StringReader(subset), bufferSize: 1, baseUri: Base);
        if (!unparsed) { var model = new InternalSubsetReader(input).ReadModel(); Assert.Equal(missingFirst ? "&missing;&target;" : "&target;&missing;", model.Entities[("owner", false)].Text); return; }
        var error = Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel());
        {
            Assert.Contains("EntityValue cannot reference unparsed entity 'target'.", error.Message);
            Assert.Equal(Location(subset, "&target;"), error.Location); Assert.Equal(ParserErrorCode.UnparsedEntityInEntityValue, error.Code); Assert.Null(error.UnresolvedReference);
        }
    }

    [Theory]
    [InlineData("document")] [InlineData("entity")] [InlineData("depth")]
    public void Parsing_limits_precede_pending_missing_reference_diagnostics(string kind)
    {
        string subset = "<!ENTITY owner '&missing;'>" + (string.Equals(kind, "depth", StringComparison.Ordinal) ? Pe(Pe(Comment, "inner"), "outer") : Pe(Comment));
        using var input = new ParserInput(new StringReader(subset), documentLimit: string.Equals(kind, "document", StringComparison.Ordinal) ? subset.Length + Comment.Length - 1 : 10_000,
            entityLimit: string.Equals(kind, "entity", StringComparison.Ordinal) ? Comment.Length - 1 : 10_000, entityDepthLimit: string.Equals(kind, "depth", StringComparison.Ordinal) ? 1 : 64, bufferSize: 1);
        var error = Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel());
        Assert.Equal(string.Equals(kind, "document", StringComparison.Ordinal) ? ParserErrorCode.DocumentLimit : string.Equals(kind, "entity", StringComparison.Ordinal) ? ParserErrorCode.EntityLimit : ParserErrorCode.EntityNestingLimit, error.Code);
        Assert.Null(error.UnresolvedReference); Assert.Equal(0, input.EntityDepth);
    }

    [Fact]
    public void Earlier_source_failure_and_swallowed_callback_reentry_do_not_publish_pending_missing_references()
    {
        string subset = "<!ENTITY owner '&missing;'>" + Pe(Comment);
        var sentinel = new IOException("EOF source failure"); using var source = new FailingEofReader(subset, sentinel); using var input = new ParserInput(source, bufferSize: 1);
        Assert.Same(sentinel, Assert.Throws<IOException>(() => new InternalSubsetReader(input).ReadModel()));
        Assert.Equal(ParserInputState.Error, input.State); int calls = source.Calls; Assert.Equal(-1, input.Read()); input.Dispose(); Assert.Equal(calls, source.Calls); Assert.False(source.IsDisposed);
        using var callbackSource = new RecordingReader(subset, 1); using var callbackInput = new ParserInput(callbackSource, bufferSize: 1);
        ParserFailure? observed = null; int callbacks = 0;
        var lexer = new InternalSubsetReader(callbackInput, (_, _) => { callbacks++; try { callbackInput.Read(); } catch (ParserFailure error) { observed = error; } });
        var failure = Assert.Throws<ParserFailure>(() => lexer.ReadModel());
        Assert.Equal(1, callbacks); Assert.NotNull(observed); Assert.Equal(ParserErrorCode.ReentrantOperation, observed.Code);
        Assert.Equal(ParserErrorCode.ReentrantOperation, failure.Code); Assert.Null(failure.UnresolvedReference); Assert.Equal(ParserInputState.Error, callbackInput.State);
        calls = callbackSource.Requests.Count; Assert.Equal(-1, callbackInput.Read()); callbackInput.Dispose(); Assert.Equal(calls, callbackSource.Requests.Count); Assert.False(callbackSource.IsDisposed);
    }

    [Theory]
    [InlineData("Content", false)] [InlineData("Content", true)]
    [InlineData("AttributeValue", false)] [InlineData("AttributeValue", true)]
    public void Direct_missing_uses_still_keep_expansion_occurrence_records_after_DTD_publication(string context, bool pe)
    {
        string xml = "<?xml version='1.0' standalone='yes'?><!DOCTYPE r [" + (pe ? Pe(Comment) : "") + "]>" +
            (string.Equals(context, "Content", StringComparison.Ordinal) ? "<r>&missing;</r>" : "<r a='&missing;'/>");
        foreach (int chunk in new[] { 1, 7, 64 })
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new RecordingReader(xml, chunk); using var stream = new ChunkStream(Encoding.UTF8.GetBytes(xml), chunk);
            using var reader = bytes ? new CandidateXmlReader(stream, true, bufferSize: chunk, baseUri: Base, historicalExperimentalSemantics: true)
                : new CandidateXmlReader(text, true, bufferSize: chunk, baseUri: Base, historicalExperimentalSemantics: true);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.XmlDeclaration, reader.NodeType);
            if (pe)
            {
                var profile = Assert.Throws<ParserFailure>(() => reader.Read());
                Assert.Equal(ParserErrorCode.UnsupportedDtdProfile, profile.Code); Assert.Null(profile.UnresolvedReference); Assert.Null(reader.Dtd);
                Assert.Equal(Location(xml, "<!ENTITY % p"), profile.Location);
                Assert.Equal(profile.Location.Line, profile.LineNumber); Assert.Equal(profile.Location.Column, profile.LinePosition);
                Assert.Equal(Comment.Length, reader.Input.Budget.EntityCharacters);
                var profileCursor = reader.Input.Location; long profileBudget = reader.Input.Budget.DocumentCharacters;
                Assert.Equal(Location(xml, string.Equals(context, "Content", StringComparison.Ordinal) ? "<r>" : "<r a"), profileCursor);
                int profileCalls = bytes ? stream.Calls : text.Requests.Count;
                Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.Equal(0, reader.Input.EntityDepth);
                for (int i = 0; i < 8; i++) Assert.False(reader.Read()); reader.Close(); reader.Close();
                Assert.Equal(CoreXmlReadState.Closed, reader.ReadState); Assert.Equal(profileCursor, reader.Input.Location);
                Assert.Equal(profileBudget, reader.Input.Budget.DocumentCharacters); Assert.Equal(profileCalls, bytes ? stream.Calls : text.Requests.Count);
                Assert.False(text.IsDisposed); Assert.False(stream.IsDisposed); continue;
            }
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.DocumentType, reader.NodeType); Assert.NotNull(reader.Dtd);
            Assert.False(reader.Dtd.HasParameterEntityReferences);
            if (string.Equals(context, "Content", StringComparison.Ordinal)) { Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Element, reader.NodeType); }
            var error = Assert.Throws<ParserFailure>(() => reader.Read()); var record = Assert.IsType<UnresolvedEntityReference>(error.UnresolvedReference);
            Assert.Equal(ParserErrorCode.MalformedSubset, error.Code); Assert.Equal("missing", record.Name);
            Assert.Equal(Enum.Parse<EntityReferenceContext>(context), record.Context); Assert.Equal(pe, record.HasParameterEntityReferences); Assert.False(record.IsInParameterEntity);
            Assert.Equal(Location(xml, "&missing;"), record.Location); Assert.Equal(record.Location, error.Location);
            Assert.Contains("Undefined " + (string.Equals(context, "Content", StringComparison.Ordinal) ? "content" : "attribute-value") + " entity 'missing'.", error.Message);
            Assert.True(reader.Standalone); Assert.Equal(pe ? Comment.Length : 0, reader.Input.Budget.EntityCharacters);
            long budget = reader.Input.Budget.DocumentCharacters; var cursor = reader.Input.Location; int calls = bytes ? stream.Calls : text.Requests.Count; Assert.True(calls > 0);
            Assert.Equal(record.Location with { Column = record.Location.Column + "&missing;".Length }, cursor);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.Equal(0, reader.Input.EntityDepth);
            for (int i = 0; i < 8; i++) Assert.False(reader.Read()); reader.Close(); reader.Close();
            Assert.Same(record, error.UnresolvedReference); Assert.Equal(cursor, reader.Input.Location); Assert.Equal(budget, reader.Input.Budget.DocumentCharacters);
            Assert.Equal(calls, bytes ? stream.Calls : text.Requests.Count); Assert.False(text.IsDisposed); Assert.False(stream.IsDisposed);
        }
    }

    [Fact]
    public void Standalone_raw_EntityValue_declaration_check_is_final_unexpanded_and_profile_bounded()
    {
        string Document(string subset, string ending = "]><r/>") => "<?xml version='1.0' standalone='yes'?><!DOCTYPE r [" + subset + ending;
        foreach (var (literal, definitions, expected) in new[] {
            ("&later;", "<!ENTITY later 'first'><!ENTITY later 'second'>", "&later;"),
            ("&amp;&lt;&gt;&apos;&quot;", "", "&amp;&lt;&gt;&apos;&quot;"),
            ("&#38;missing;", "", "&missing;"), ("&#x26;missing;", "", "&missing;"),
            ("&external;", "<!ENTITY external SYSTEM 'urn:never-open'>", "&external;") })
        {
            string xml = Document("<!ENTITY owner '" + literal + "'>" + definitions + Pe(""));
            using (var oracle = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null }))
                while (oracle.Read()) { } // Positive oracle only; native permissiveness is not the negative specification.
            Check(xml, reader =>
            {
                while (reader.Read()) { }
                Assert.Equal(expected, reader.Dtd!.Entities[("owner", false)].Text); Assert.True(reader.Dtd.HasParameterEntityReferences);
                if (definitions.Contains("later", StringComparison.Ordinal)) Assert.Equal("first", reader.Dtd.Entities[("later", false)].Text);
                Assert.Equal(0, reader.Input.Budget.EntityCharacters); Assert.Equal(xml.Length, reader.Input.Budget.DocumentCharacters);
            });
        }
        foreach (string subset in new[] {
            "<!ENTITY owner '&missing;'>" + Pe(""), Pe("") + "<!ENTITY owner '&missing;'>",
            "<!ENTITY owner 'kept'><!ENTITY owner '&missing;'>", "<!ENTITY % owner '&missing;'>",
            "<!ENTITY % owner ''><!ENTITY % owner '&missing;'>" + Pe(""),
            "<!ENTITY owner '&missing;'><!ENTITY % missing ''>",
            "<!ENTITY owner '<![CDATA[&missing;]]>'>" })
            Check(Document(subset), reader =>
            {
                var error = Assert.Throws<ParserFailure>(() => { while (reader.Read()) { } });
                Assert.Equal(ParserErrorCode.MalformedSubset, error.Code); Assert.Null(error.UnresolvedReference); Assert.Null(reader.Dtd);
                Assert.Contains("EntityValue references undeclared entity 'missing'.", error.Message);
                Assert.Equal(Location(Document(subset), "&missing;"), error.Location); Assert.Equal(0, reader.Input.Budget.EntityCharacters);
            });
        foreach (var (extra, ending, code, token) in new[] {
            ("", "]x><r/>", ParserErrorCode.MalformedDocument, ""), ("", "]", ParserErrorCode.TruncatedToken, ""),
            (Pe(Comment), "]><r/>", ParserErrorCode.UnsupportedDtdProfile, "<!ENTITY % p"),
            ("<!ENTITY owner2 '&u;'><!ENTITY u SYSTEM '' NDATA n>", "]><r/>", ParserErrorCode.UnparsedEntityInEntityValue, "&u;") })
        {
            string xml = Document("<!ENTITY owner '&missing;'>" + extra, ending);
            Check(xml, reader =>
            {
                var error = Assert.Throws<ParserFailure>(() => { while (reader.Read()) { } });
                Assert.Equal(code, error.Code); Assert.Null(reader.UnresolvedReference); Assert.Null(reader.Dtd);
                Assert.Null(error.UnresolvedReference); Assert.DoesNotContain("undeclared entity 'missing'", error.Message);
                if (token.Length != 0) Assert.Equal(Location(xml, token), error.Location);
            });
        }
        // No final publication scan may outrank a late source failure or acquire the borrowed source.
        var sentinel = new IOException("closing source failure");
        using (var source = new FailingEofReader(Document("<!ENTITY owner '&missing;'>", "]"), sentinel))
        using (var reader = new CandidateXmlReader(source, true, bufferSize: 1, historicalExperimentalSemantics: true))
        {
            Assert.Same(sentinel, Assert.Throws<IOException>(() => { while (reader.Read()) { } })); Assert.Null(reader.Dtd);
            int calls = source.Calls; Assert.False(reader.Read()); reader.Close(); Assert.Equal(calls, source.Calls); Assert.False(source.IsDisposed);
        }
        void Check(string xml, Action<CandidateXmlReader> check)
        {
            foreach (int buffer in new[] { 1, 7, 64 })
            foreach (bool bytes in new[] { false, true })
            {
                using var text = new RecordingReader(xml, buffer); using var stream = new ChunkStream(Encoding.UTF8.GetBytes(xml), buffer);
                using var reader = bytes ? new CandidateXmlReader(stream, true, bufferSize: buffer, baseUri: Base, historicalExperimentalSemantics: true)
                    : new CandidateXmlReader(text, true, bufferSize: buffer, baseUri: Base, historicalExperimentalSemantics: true);
                check(reader); Assert.True(reader.ReadState is CoreXmlReadState.Error or CoreXmlReadState.EndOfFile);
                int calls = bytes ? stream.Calls : text.Requests.Count; long position = stream.Position;
                var snapshot = (reader.Input.Location, reader.Input.Budget.DocumentCharacters, reader.Input.Budget.EntityCharacters, reader.Input.EntityDepth);
                var model = reader.Dtd;
                for (int i = 0; i < 4; i++) Assert.False(reader.Read()); reader.Close(); reader.Close();
                Assert.Equal(calls, bytes ? stream.Calls : text.Requests.Count); Assert.Equal(position, stream.Position);
                Assert.Equal(snapshot, (reader.Input.Location, reader.Input.Budget.DocumentCharacters, reader.Input.Budget.EntityCharacters, reader.Input.EntityDepth));
                Assert.Same(model, reader.Dtd); Assert.False(text.IsDisposed); Assert.False(stream.IsDisposed);
            }
        }
    }

    // Fixture construction preserves syntax through the outer EntityValue's CharRef decoding pass.
    private static string Pe(string replacement, string name = "p", bool invoke = true) => "<!ENTITY % " + name + " \"" +
        replacement.Replace("&", "&#38;", StringComparison.Ordinal).Replace("%", "&#37;", StringComparison.Ordinal).Replace("\"", "&#34;", StringComparison.Ordinal) + "\">" + (invoke ? "%" + name + ";" : "");
    private static SourceLocation Location(string source, string token)
    {
        int index = source.IndexOf(token, StringComparison.Ordinal); Assert.True(index >= 0);
        return new(Base, source.AsSpan(0, index).Count('\n') + 1, index - source.LastIndexOf('\n', index), 0);
    }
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
