using System.Text;
using CoreXml.Internal.Reader;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
    [TestCaseSource(nameof(MissingOwners))]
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
            using var reader = bytes ? new Utf16ConformanceXmlReader(stream, true, bufferSize: chunk, baseUri: Base, historicalExperimentalSemantics: true)
                : new Utf16ConformanceXmlReader(text, true, bufferSize: chunk, baseUri: Base, historicalExperimentalSemantics: true);
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.XmlDeclaration); reader.Standalone.ShouldBe(true);
            if (string.Equals(history, "none", StringComparison.Ordinal))
            {
                var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read());
                error.Code.ShouldBe(ParserErrorCode.MalformedSubset); error.UnresolvedReference.ShouldBeNull(); reader.Dtd.ShouldBeNull();
                error.Message.ShouldContain("EntityValue references undeclared entity 'missing'.",Shouldly.Case.Sensitive); error.Location.ShouldBe(Location(xml, "&missing;"));
            }
            else
            {
                var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read());
                error.Code.ShouldBe(ParserErrorCode.UnsupportedDtdProfile); error.UnresolvedReference.ShouldBeNull(); reader.Dtd.ShouldBeNull();
                // The profile gate precedes missing-reference checks and reports the first nonempty effective PE binding.
                error.Location.ShouldBe(Location(xml, "<!ENTITY % ")); error.LineNumber.ShouldBe(error.Location.Line); error.LinePosition.ShouldBe(error.Location.Column);
            }
            reader.Input.Budget.EntityCharacters.ShouldBe(string.Equals(history, "none", StringComparison.Ordinal) ? 0 : Comment.Length);
            int calls = bytes ? stream.Calls : text.Requests.Count; (calls > 0).ShouldBeTrue();
            if (bytes && chunk > 1) stream.Sizes.Any(size => size > 1).ShouldBeTrue();
            reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.Input.EntityDepth.ShouldBe(0);
            var location = reader.Input.Location; long budget = reader.Input.Budget.DocumentCharacters;
            for (int i = 0; i < 8; i++) reader.Read().ShouldBeFalse(); reader.Close(); reader.Close();
            reader.Standalone.ShouldBe(true); reader.ReadState.ShouldBe(CoreXmlReadState.Closed); reader.Input.Location.ShouldBe(location);
            reader.Input.Budget.DocumentCharacters.ShouldBe(budget); (bytes ? stream.Calls : text.Requests.Count).ShouldBe(calls);
            text.IsDisposed.ShouldBeFalse(); stream.IsDisposed.ShouldBeFalse();
        }
    }
    [TestCase(null)] [TestCase("no")]
    public void Non_yes_contexts_keep_current_deferral_not_a_full_Entity_Declared_policy(string? standalone)
    {
        foreach (string history in new[] { "none", "prior", "after" })
        foreach (bool bytes in new[] { false, true })
        {
            string subset = (string.Equals(history, "prior", StringComparison.Ordinal) ? Pe(Comment) : "") + "<!ENTITY owner '&missing;'>" + (string.Equals(history, "after", StringComparison.Ordinal) ? Pe(Comment) : "");
            string xml = "<?xml version='1.0'" + (standalone is null ? "" : " standalone='no'") + "?><!DOCTYPE r [" + subset + "]><r/>";
            using var text = new StringReader(xml); using var stream = new ChunkStream(Encoding.UTF8.GetBytes(xml), 7);
            using var reader = bytes ? new Utf16ConformanceXmlReader(stream, true, bufferSize: 7, historicalExperimentalSemantics: true) : new Utf16ConformanceXmlReader(text, true, bufferSize: 7, historicalExperimentalSemantics: true);
            while (reader.Read()) { }
            reader.Dtd!.Entities[("owner", false)].Text.ShouldBe("&missing;");
            reader.Dtd.Entities.ContainsKey(("missing", false)).ShouldBeFalse();
            reader.Dtd.HasParameterEntityReferences.ShouldBe(!string.Equals(history, "none", StringComparison.Ordinal));
            reader.Standalone.ShouldBe(standalone is null ? (bool?)null : false);
        }
    }
    [TestCase(false)] [TestCase(true)]
    public void EOF_and_bracket_publication_fail_at_saved_ampersand_after_PE_pop_with_exact_quotas(bool bracket)
    {
        string subset = "<!ENTITY owner '&missing;'>" + Pe(Comment);
        using var source = new RecordingReader(subset + (bracket ? "]unread" : ""), 1);
        using var input = new Utf16ParserInput(source, documentLimit: subset.Length + Comment.Length + (bracket ? 1 : 0), entityLimit: Comment.Length, bufferSize: 1, baseUri: Base);
        var lexer = new InternalSubsetReader(input); DtdModel? model = null;
        model = lexer.ReadModel(stopAtEndBracket: bracket);
        model.ShouldNotBeNull(); model.Entities[("owner", false)].Text.ShouldBe("&missing;"); input.EntityDepth.ShouldBe(0);
        source.Supplied.ShouldBe(subset.Length + (bracket ? 1 : 0));
        input.Budget.DocumentCharacters.ShouldBe(subset.Length + Comment.Length + (bracket ? 1 : 0)); input.Budget.EntityCharacters.ShouldBe(Comment.Length);
        int calls = source.Requests.Count; var cursor = input.Location; long budget = input.Budget.DocumentCharacters;
        input.State.ShouldBe(bracket ? ParserInputState.Active : ParserInputState.EndOfInput); input.Peek().ShouldBe(bracket ? ']' : -1);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => lexer.ReadModel()); input.Dispose();
        input.Location.ShouldBe(cursor); input.Budget.DocumentCharacters.ShouldBe(budget); source.Requests.Count.ShouldBe(calls); source.IsDisposed.ShouldBeFalse();
    }

    [Test]
    public void ReadAll_default_context_rejects_missing_targets_without_PE_references()
    {
        using var input = new Utf16ParserInput(new StringReader("<!ENTITY owner '&missing;'>"), bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadAll();
        model[("owner", false)].Text.ShouldBe("&missing;");
    }
    [TestCase("amp")] [TestCase("lt")] [TestCase("gt")] [TestCase("apos")] [TestCase("quot")]
    public void Predefined_names_need_no_explicit_binding(string name)
    {
        string subset = "<!ENTITY owner '&" + name + ";'>";
        using var input = new Utf16ParserInput(new StringReader(subset), documentLimit: subset.Length, bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadModel();
        (model.Entities).ShouldHaveSingleItem(); model.Entities.ContainsKey((name, false)).ShouldBeFalse(); model.Entities[("owner", false)].Text.ShouldBe("&" + name + ";");
        input.Budget.EntityCharacters.ShouldBe(0);
    }
    [TestCase(false)] [TestCase(true)]
    public void Actual_PE_occurrences_remain_exempt_even_in_losing_owners(bool parameter)
    {
        foreach (bool duplicate in new[] { false, true })
        {
            string replacement = (duplicate ? "<!ENTITY " + (parameter ? "% " : "") + "owner 'kept'>" : "") + "<!ENTITY " + (parameter ? "% " : "") + "owner '&missing;'>";
            using var input = new Utf16ParserInput(new StringReader(Pe(replacement)), entityLimit: replacement.Length, bufferSize: 1);
            var model = new InternalSubsetReader(input).ReadModel();
            model.Entities[("owner", parameter)].Text.ShouldBe(duplicate ? "kept" : "&missing;");
            model.Entities[("owner", parameter)].Origin!.Value.IsFromParameterEntity.ShouldBeTrue(); model.HasParameterEntityReferences.ShouldBeTrue();
            model.Entities.ContainsKey(("missing", false)).ShouldBeFalse(); input.Budget.EntityCharacters.ShouldBe(replacement.Length);
        }
    }
    [TestCase("&#38;missing;")] [TestCase("&#x26;missing;")]
    public void CharRef_produced_ampersands_are_not_rescanned(string literal)
    {
        using var input = new Utf16ParserInput(new StringReader("<!ENTITY owner '" + literal + "'>"), bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadModel();
        model.Entities[("owner", false)].Text.ShouldBe("&missing;"); (model.Entities).ShouldHaveSingleItem();
    }
    [TestCase("unused-pe")] [TestCase("comment")] [TestCase("pi")] [TestCase("identifiers")]
    public void Unrecognized_replacement_syntax_and_non_EntityValue_contexts_are_not_scanned(string kind)
    {
        string subset = kind switch
        {
            "unused-pe" => Pe("<!ENTITY owner '&missing;'>", invoke: false),
            "comment" => "<!--&missing;-->",
            "pi" => "<?pi &missing;?>",
            _ => "<!ENTITY external SYSTEM '&missing;'><!NOTATION n SYSTEM '&missing;'>"
        };
        using var input = new Utf16ParserInput(new StringReader(subset), bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadModel();
        model.Entities.ContainsKey(("owner", false)).ShouldBeFalse(); model.Entities.ContainsKey(("missing", false)).ShouldBeFalse();
        if (string.Equals(kind, "unused-pe", StringComparison.Ordinal)) model.Entities[("p", true)].Text.ShouldBe("<!ENTITY owner '&missing;'>");
        if (string.Equals(kind, "identifiers", StringComparison.Ordinal)) { model.Entities[("external", false)].SystemId.ShouldBe("&missing;"); model.Notations["n"].SystemId.ShouldBe("&missing;"); }
    }
    [TestCase("missing","Missing")] [TestCase("AMP","Amp")]
    [TestCase("a\u0301","\u00E1")] [TestCase("\U00010000","other")]
    public void Lookup_is_exact_not_case_folded_or_Unicode_normalized(string missing, string different)
    {
        string subset = "<!ENTITY owner 'é&" + missing + ";'><!ENTITY " + different + " 'known'>";
        foreach (bool bytes in new[] { false, true })
        {
            string xml = "<?xml version='1.0' standalone='yes'?><!DOCTYPE r [" + subset + "]><r/>";
            using var text = new StringReader(xml); using var stream = new ChunkStream(Encoding.UTF8.GetBytes(xml), 1);
            using var reader = bytes ? new Utf16ConformanceXmlReader(stream, true, bufferSize: 1, baseUri: Base, historicalExperimentalSemantics: true) : new Utf16ConformanceXmlReader(text, true, bufferSize: 1, baseUri: Base, historicalExperimentalSemantics: true);
            reader.Read().ShouldBeTrue(); var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read());
            error.Code.ShouldBe(ParserErrorCode.MalformedSubset); error.UnresolvedReference.ShouldBeNull(); reader.Dtd.ShouldBeNull();
            error.Message.ShouldContain($"EntityValue references undeclared entity '{missing}'.",Shouldly.Case.Sensitive);
            error.Location.ShouldBe(Location(xml, "&" + missing + ";"));
        }
    }
    [TestCase("missing-unparsed")] [TestCase("unparsed-missing")] [TestCase("missing-pe")] [TestCase("pe-missing")]
    public void First_offending_raw_token_wins_without_global_unparsed_priority(string order)
    {
        bool missingFirst = order.StartsWith("missing", StringComparison.Ordinal), unparsed = order.Contains("unparsed", StringComparison.Ordinal);
        string subset = "<!ENTITY owner '" + (missingFirst ? "&missing;&target;" : "&target;&missing;") + "'>" +
            (unparsed ? "<!ENTITY target SYSTEM 'urn:unused' NDATA n>" : Pe("<!ENTITY target 'known'>"));
        using var input = new Utf16ParserInput(new StringReader(subset), bufferSize: 1, baseUri: Base);
        if (!unparsed) { var model = new InternalSubsetReader(input).ReadModel(); model.Entities[("owner", false)].Text.ShouldBe(missingFirst ? "&missing;&target;" : "&target;&missing;"); return; }
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadModel());
        {
            error.Message.ShouldContain("EntityValue cannot reference unparsed entity 'target'.",Shouldly.Case.Sensitive);
            error.Location.ShouldBe(Location(subset, "&target;")); error.Code.ShouldBe(ParserErrorCode.UnparsedEntityInEntityValue); error.UnresolvedReference.ShouldBeNull();
        }
    }
    [TestCase("document")] [TestCase("entity")] [TestCase("depth")]
    public void Parsing_limits_precede_pending_missing_reference_diagnostics(string kind)
    {
        string subset = "<!ENTITY owner '&missing;'>" + (string.Equals(kind, "depth", StringComparison.Ordinal) ? Pe(Pe(Comment, "inner"), "outer") : Pe(Comment));
        using var input = new Utf16ParserInput(new StringReader(subset), documentLimit: string.Equals(kind, "document", StringComparison.Ordinal) ? subset.Length + Comment.Length - 1 : 10_000,
            entityLimit: string.Equals(kind, "entity", StringComparison.Ordinal) ? Comment.Length - 1 : 10_000, entityDepthLimit: string.Equals(kind, "depth", StringComparison.Ordinal) ? 1 : 64, bufferSize: 1);
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadModel());
        error.Code.ShouldBe(string.Equals(kind, "document", StringComparison.Ordinal) ? ParserErrorCode.DocumentLimit : string.Equals(kind, "entity", StringComparison.Ordinal) ? ParserErrorCode.EntityLimit : ParserErrorCode.EntityNestingLimit);
        error.UnresolvedReference.ShouldBeNull(); input.EntityDepth.ShouldBe(0);
    }

    [Test]
    public void Earlier_source_failure_and_swallowed_callback_reentry_do_not_publish_pending_missing_references()
    {
        string subset = "<!ENTITY owner '&missing;'>" + Pe(Comment);
        var sentinel = new IOException("EOF source failure"); using var source = new FailingEofReader(subset, sentinel); using var input = new Utf16ParserInput(source, bufferSize: 1);
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => new InternalSubsetReader(input).ReadModel()).ShouldBeSameAs(sentinel);
        input.State.ShouldBe(ParserInputState.Error); int calls = source.Calls; input.Read().ShouldBe(-1); input.Dispose(); source.Calls.ShouldBe(calls); source.IsDisposed.ShouldBeFalse();
        using var callbackSource = new RecordingReader(subset, 1); using var callbackInput = new Utf16ParserInput(callbackSource, bufferSize: 1);
        ParserFailure? observed = null; int callbacks = 0;
        var lexer = new InternalSubsetReader(callbackInput, (_, _) => { callbacks++; try { callbackInput.Read(); } catch (ParserFailure error) { observed = error; } });
        var failure = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => lexer.ReadModel());
        callbacks.ShouldBe(1); observed.ShouldNotBeNull(); observed.Code.ShouldBe(ParserErrorCode.ReentrantOperation);
        failure.Code.ShouldBe(ParserErrorCode.ReentrantOperation); failure.UnresolvedReference.ShouldBeNull(); callbackInput.State.ShouldBe(ParserInputState.Error);
        calls = callbackSource.Requests.Count; callbackInput.Read().ShouldBe(-1); callbackInput.Dispose(); callbackSource.Requests.Count.ShouldBe(calls); callbackSource.IsDisposed.ShouldBeFalse();
    }
    [TestCase("Content",false)] [TestCase("Content",true)]
    [TestCase("AttributeValue",false)] [TestCase("AttributeValue",true)]
    public void Direct_missing_uses_still_keep_expansion_occurrence_records_after_DTD_publication(string context, bool pe)
    {
        string xml = "<?xml version='1.0' standalone='yes'?><!DOCTYPE r [" + (pe ? Pe(Comment) : "") + "]>" +
            (string.Equals(context, "Content", StringComparison.Ordinal) ? "<r>&missing;</r>" : "<r a='&missing;'/>");
        foreach (int chunk in new[] { 1, 7, 64 })
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new RecordingReader(xml, chunk); using var stream = new ChunkStream(Encoding.UTF8.GetBytes(xml), chunk);
            using var reader = bytes ? new Utf16ConformanceXmlReader(stream, true, bufferSize: chunk, baseUri: Base, historicalExperimentalSemantics: true)
                : new Utf16ConformanceXmlReader(text, true, bufferSize: chunk, baseUri: Base, historicalExperimentalSemantics: true);
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.XmlDeclaration);
            if (pe)
            {
                var profile = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read());
                profile.Code.ShouldBe(ParserErrorCode.UnsupportedDtdProfile); profile.UnresolvedReference.ShouldBeNull(); reader.Dtd.ShouldBeNull();
                profile.Location.ShouldBe(Location(xml, "<!ENTITY % p"));
                profile.LineNumber.ShouldBe(profile.Location.Line); profile.LinePosition.ShouldBe(profile.Location.Column);
                reader.Input.Budget.EntityCharacters.ShouldBe(Comment.Length);
                var profileCursor = reader.Input.Location; long profileBudget = reader.Input.Budget.DocumentCharacters;
                profileCursor.ShouldBe(Location(xml, string.Equals(context, "Content", StringComparison.Ordinal) ? "<r>" : "<r a"));
                int profileCalls = bytes ? stream.Calls : text.Requests.Count;
                reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.Input.EntityDepth.ShouldBe(0);
                for (int i = 0; i < 8; i++) reader.Read().ShouldBeFalse(); reader.Close(); reader.Close();
                reader.ReadState.ShouldBe(CoreXmlReadState.Closed); reader.Input.Location.ShouldBe(profileCursor);
                reader.Input.Budget.DocumentCharacters.ShouldBe(profileBudget); (bytes ? stream.Calls : text.Requests.Count).ShouldBe(profileCalls);
                text.IsDisposed.ShouldBeFalse(); stream.IsDisposed.ShouldBeFalse(); continue;
            }
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.DocumentType); reader.Dtd.ShouldNotBeNull();
            reader.Dtd.HasParameterEntityReferences.ShouldBeFalse();
            if (string.Equals(context, "Content", StringComparison.Ordinal)) { reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Element); }
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read()); var record = error.UnresolvedReference.ShouldBeOfType<UnresolvedEntityReference>();
            error.Code.ShouldBe(ParserErrorCode.MalformedSubset); record.Name.ShouldBe("missing");
            record.Context.ShouldBe(Enum.Parse<EntityReferenceContext>(context)); record.HasParameterEntityReferences.ShouldBe(pe); record.IsInParameterEntity.ShouldBeFalse();
            record.Location.ShouldBe(Location(xml, "&missing;")); error.Location.ShouldBe(record.Location);
            error.Message.ShouldContain("Undefined " + (string.Equals(context, "Content", StringComparison.Ordinal) ? "content" : "attribute-value") + " entity 'missing'.",Shouldly.Case.Sensitive);
            reader.Standalone.ShouldBe(true); reader.Input.Budget.EntityCharacters.ShouldBe(pe ? Comment.Length : 0);
            long budget = reader.Input.Budget.DocumentCharacters; var cursor = reader.Input.Location; int calls = bytes ? stream.Calls : text.Requests.Count; (calls > 0).ShouldBeTrue();
            cursor.ShouldBe(record.Location with { Column = record.Location.Column + "&missing;".Length });
            reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.Input.EntityDepth.ShouldBe(0);
            for (int i = 0; i < 8; i++) reader.Read().ShouldBeFalse(); reader.Close(); reader.Close();
            error.UnresolvedReference.ShouldBeSameAs(record); reader.Input.Location.ShouldBe(cursor); reader.Input.Budget.DocumentCharacters.ShouldBe(budget);
            (bytes ? stream.Calls : text.Requests.Count).ShouldBe(calls); text.IsDisposed.ShouldBeFalse(); stream.IsDisposed.ShouldBeFalse();
        }
    }

    [Test]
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
                reader.Dtd!.Entities[("owner", false)].Text.ShouldBe(expected); reader.Dtd.HasParameterEntityReferences.ShouldBeTrue();
                if (definitions.Contains("later", StringComparison.Ordinal)) reader.Dtd.Entities[("later", false)].Text.ShouldBe("first");
                reader.Input.Budget.EntityCharacters.ShouldBe(0); reader.Input.Budget.DocumentCharacters.ShouldBe(xml.Length);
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
                var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (reader.Read()) { } });
                error.Code.ShouldBe(ParserErrorCode.MalformedSubset); error.UnresolvedReference.ShouldBeNull(); reader.Dtd.ShouldBeNull();
                error.Message.ShouldContain("EntityValue references undeclared entity 'missing'.",Shouldly.Case.Sensitive);
                error.Location.ShouldBe(Location(Document(subset), "&missing;")); reader.Input.Budget.EntityCharacters.ShouldBe(0);
            });
        foreach (var (extra, ending, code, token) in new[] {
            ("", "]x><r/>", ParserErrorCode.MalformedDocument, ""), ("", "]", ParserErrorCode.TruncatedToken, ""),
            (Pe(Comment), "]><r/>", ParserErrorCode.UnsupportedDtdProfile, "<!ENTITY % p"),
            ("<!ENTITY owner2 '&u;'><!ENTITY u SYSTEM '' NDATA n>", "]><r/>", ParserErrorCode.UnparsedEntityInEntityValue, "&u;") })
        {
            string xml = Document("<!ENTITY owner '&missing;'>" + extra, ending);
            Check(xml, reader =>
            {
                var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (reader.Read()) { } });
                error.Code.ShouldBe(code); reader.UnresolvedReference.ShouldBeNull(); reader.Dtd.ShouldBeNull();
                error.UnresolvedReference.ShouldBeNull(); error.Message.ShouldNotContain("undeclared entity 'missing'",Shouldly.Case.Sensitive);
                if (token.Length != 0) error.Location.ShouldBe(Location(xml, token));
            });
        }
        // No final publication scan may outrank a late source failure or acquire the borrowed source.
        var sentinel = new IOException("closing source failure");
        using (var source = new FailingEofReader(Document("<!ENTITY owner '&missing;'>", "]"), sentinel))
        using (var reader = new Utf16ConformanceXmlReader(source, true, bufferSize: 1, historicalExperimentalSemantics: true))
        {
            ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => { while (reader.Read()) { } }).ShouldBeSameAs(sentinel); reader.Dtd.ShouldBeNull();
            int calls = source.Calls; reader.Read().ShouldBeFalse(); reader.Close(); source.Calls.ShouldBe(calls); source.IsDisposed.ShouldBeFalse();
        }
        void Check(string xml, Action<Utf16ConformanceXmlReader> check)
        {
            foreach (int buffer in new[] { 1, 7, 64 })
            foreach (bool bytes in new[] { false, true })
            {
                using var text = new RecordingReader(xml, buffer); using var stream = new ChunkStream(Encoding.UTF8.GetBytes(xml), buffer);
                using var reader = bytes ? new Utf16ConformanceXmlReader(stream, true, bufferSize: buffer, baseUri: Base, historicalExperimentalSemantics: true)
                    : new Utf16ConformanceXmlReader(text, true, bufferSize: buffer, baseUri: Base, historicalExperimentalSemantics: true);
                check(reader); (reader.ReadState is CoreXmlReadState.Error or CoreXmlReadState.EndOfFile).ShouldBeTrue();
                int calls = bytes ? stream.Calls : text.Requests.Count; long position = stream.Position;
                var snapshot = (reader.Input.Location, reader.Input.Budget.DocumentCharacters, reader.Input.Budget.EntityCharacters, reader.Input.EntityDepth);
                var model = reader.Dtd;
                for (int i = 0; i < 4; i++) reader.Read().ShouldBeFalse(); reader.Close(); reader.Close();
                (bytes ? stream.Calls : text.Requests.Count).ShouldBe(calls); stream.Position.ShouldBe(position);
                ((reader.Input.Location, reader.Input.Budget.DocumentCharacters, reader.Input.Budget.EntityCharacters, reader.Input.EntityDepth)).ShouldBe(snapshot);
                reader.Dtd.ShouldBeSameAs(model); text.IsDisposed.ShouldBeFalse(); stream.IsDisposed.ShouldBeFalse();
            }
        }
    }

    // Fixture construction preserves syntax through the outer EntityValue's CharRef decoding pass.
    private static string Pe(string replacement, string name = "p", bool invoke = true) => "<!ENTITY % " + name + " \"" +
        replacement.Replace("&", "&#38;", StringComparison.Ordinal).Replace("%", "&#37;", StringComparison.Ordinal).Replace("\"", "&#34;", StringComparison.Ordinal) + "\">" + (invoke ? "%" + name + ";" : "");
    private static SourceLocation Location(string source, string token)
    {
        int index = source.IndexOf(token, StringComparison.Ordinal); (index >= 0).ShouldBeTrue();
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
