using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class DtdUnresolvedReferenceTests
{
    // Historical method names retain case IDs; assertions follow A3-P deferral/profile policy.
    private const string Base = "urn:stx:reference-test";
    public static IEnumerable<object?[]> Occurrences()
    {
        foreach (string context in new[] { "Content", "AttributeValue", "AttributeDefault" })
        foreach (string? standalone in new string?[] { null, "yes", "no" })
        foreach (string pe in new[] { "none", "before", "after" }) yield return [context, standalone, pe];
    }
    [TestCaseSource(nameof(Occurrences))]
    public void Context_location_and_admitted_PE_history_describe_the_occurrence_not_future_text(string context, string? standalone, string pe)
    {
        string declaration = standalone is null ? "" : "<?xml version='1.0' standalone='" + standalone + "'?>\r\n";
        bool delayedSyntax = string.Equals(standalone, "yes", StringComparison.Ordinal) && !string.Equals(context, "AttributeDefault", StringComparison.Ordinal);
        string owner = string.Equals(context, "AttributeDefault", StringComparison.Ordinal) ? "<!ATTLIST r a CDATA '&missing;'>"
            : delayedSyntax ? "<!ENTITY e '&#38;missing;'>" : "<!ENTITY e '&missing;'>";
        const string parameter = "<!ENTITY % p ''>%p;";
        string subset = string.Equals(pe, "before", StringComparison.Ordinal) ? parameter + owner : owner + (string.Equals(pe, "after", StringComparison.Ordinal) ? parameter : "");
        string body = string.Equals(context, "Content", StringComparison.Ordinal) ? "<r>&e;</r>" : string.Equals(context, "AttributeValue", StringComparison.Ordinal) ? "<r a='&e;'/>" : "<r/>";
        string xml = declaration + "<!DOCTYPE r [\n" + subset + "\n]>\n" + body;
        bool admitted = string.Equals(pe, "before", StringComparison.Ordinal) || (string.Equals(pe, "after", StringComparison.Ordinal) && !string.Equals(context, "AttributeDefault", StringComparison.Ordinal));
        long entityId = string.Equals(context, "AttributeDefault", StringComparison.Ordinal) ? 0 : admitted ? 2 : 1;
        var expected = Position(xml, xml.IndexOf(delayedSyntax ? "&#38;missing;" : "&missing;", StringComparison.Ordinal), entityId);
        foreach (int chunk in new[] { 1, 7, 64 })
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new RecordingReader(xml, chunk); using var stream = new ChunkStream(Encoding.UTF8.GetBytes(xml), chunk);
            using var reader = bytes ? new Utf16ConformanceXmlReader(stream, true, bufferSize: chunk, baseUri: Base, historicalExperimentalSemantics: true) : new Utf16ConformanceXmlReader(text, true, bufferSize: chunk, baseUri: Base, historicalExperimentalSemantics: true);
            ParserFailure? error = null;
            if (admitted && !string.Equals(standalone, "yes", StringComparison.Ordinal))
            {
                var reference = ReadReferences(reader).ShouldHaveSingleItem();
                reference.ShouldBe(new UnresolvedEntityReference("missing", Enum.Parse<EntityReferenceContext>(context), expected, true, false, false));
                reader.Dtd.ShouldNotBeNull();
                // #417 charges 1 + "a".Length + "&missing;".Length (11) for the materialized default attribute.
                reader.Input.Budget.EntityCharacters.ShouldBe(string.Equals(context, "AttributeDefault", StringComparison.Ordinal) ? 1 + "a".Length + "&missing;".Length : "&missing;".Length);
                reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
            }
            else
            {
                error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader));
                // Empty PE bindings admit the standalone DTD, never an unresolved actual use.
                AssertReference(error, "missing", context, expected, admitted, false);
                (reader.Dtd is null).ShouldBe(string.Equals(context, "AttributeDefault", StringComparison.Ordinal));
                reader.Input.Budget.EntityCharacters.ShouldBe(string.Equals(context, "AttributeDefault", StringComparison.Ordinal) ? 0 : "&missing;".Length);
            }
            reader.Standalone.ShouldBe(standalone is null ? (bool?)null : string.Equals(standalone, "yes", StringComparison.Ordinal));
            int calls = bytes ? stream.Calls : text.Requests.Count; (calls > 0).ShouldBeTrue();
            if (bytes && chunk > 1) stream.Sizes.Any(n => n > 1).ShouldBeTrue();
            if (error is not null) AssertStable(reader, error);
            else { reader.Read().ShouldBeFalse(); reader.Close(); reader.Close(); }
            (bytes ? stream.Calls : text.Requests.Count).ShouldBe(calls);
            text.IsDisposed.ShouldBeFalse(); stream.IsDisposed.ShouldBeFalse();
        }
    }
    [TestCase(false,false)] [TestCase(false,true)] [TestCase(true,false)] [TestCase(true,true)]
    public void Ordinary_and_fixed_CDATA_and_tokenized_defaults_keep_default_context(bool fixedValue, bool tokenized)
    {
        string xml = "<!DOCTYPE r [<!ATTLIST r a " + (tokenized ? "NMTOKENS " : "CDATA ") + (fixedValue ? "#FIXED " : "") + "'&missing;'>]><r/>";
        using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), true, bufferSize: 1, baseUri: Base, historicalExperimentalSemantics: true);
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader));
        AssertReference(error, "missing", "AttributeDefault", Position(xml, xml.IndexOf('&'), 0), false, false); reader.Dtd.ShouldBeNull();
    }
    [TestCase(false)] [TestCase(true)]
    public void PE_frame_metadata_is_current_frame_not_general_entity_declaration_ancestry(bool nestedGeneral)
    {
        string xml = "<!DOCTYPE r [" + (nestedGeneral ? "<!ENTITY g '&missing;'>" : "") +
            "<!ENTITY % p \"<!ATTLIST r a CDATA '&#38;" + (nestedGeneral ? "g" : "missing") + ";'>\">%p;]><r/>";
        foreach (int chunk in new[] { 1, 7, 64 })
        {
            using var input = new StringReader(xml); using var reader = new Utf16ConformanceXmlReader(input, true, bufferSize: chunk, baseUri: Base, historicalExperimentalSemantics: true);
            var reference = ReadReferences(reader).ShouldHaveSingleItem();
            int index = xml.IndexOf(nestedGeneral ? "&missing;" : "&#38;missing;", StringComparison.Ordinal);
            reference.ShouldBe(new UnresolvedEntityReference("missing", EntityReferenceContext.AttributeDefault,
                Position(xml, index, nestedGeneral ? 2 : 1), true, !nestedGeneral, true));
            reader.Dtd.ShouldNotBeNull(); reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
        }
    }

    [Test]
    public void Attribute_markup_supplied_by_a_general_entity_is_not_mislabeled_as_content()
    {
        const string xml = "<!DOCTYPE r [<!ENTITY e \"<child a='&missing;'/>\">]><r>&e;</r>";
        using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), true, bufferSize: 1, baseUri: Base, historicalExperimentalSemantics: true);
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader));
        AssertReference(error, "missing", "AttributeValue", Position(xml, xml.IndexOf("&missing;", StringComparison.Ordinal), 1), false, false);
        reader.Dtd.ShouldNotBeNull(); AssertStable(reader, error);
        // A CharRef-produced ampersand is not raw EntityValue syntax; later attribute parsing recognizes it.
        const string legalDeclaration = "<!DOCTYPE r [<!ENTITY e \"<child a='&#38;missing;'/>\">]><r>&e;</r>";
        using var later = new Utf16ConformanceXmlReader(new StringReader(legalDeclaration), true, bufferSize: 1, baseUri: Base, historicalExperimentalSemantics: true);
        var actual = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(later));
        later.Dtd.ShouldNotBeNull();
        AssertReference(actual, "missing", "AttributeValue", Position(legalDeclaration, legalDeclaration.IndexOf("&#38;", StringComparison.Ordinal), 1), false, false);
    }

    [Test]
    public void Shared_failure_does_not_append_erase_expand_or_charge_a_missing_replacement()
    {
        using var source = new RecordingReader("&missing;", 1);
        using var input = new Utf16ParserInput(source, documentLimit: 9, entityLimit: 1, bufferSize: 1, baseUri: Base);
        var value = new StringBuilder("kept"); var lexer = new InternalSubsetReader(input);
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => lexer.ReadValueReference(value, EntityReferenceContext.Content));
        value.ToString().ShouldBe("kept"); AssertReference(error, "missing", "Content", new(Base, 1, 1, 0), false, false);
        input.Budget.DocumentCharacters.ShouldBe(9); input.Budget.EntityCharacters.ShouldBe(0); input.EntityDepth.ShouldBe(0);
        input.Location.ShouldBe(new SourceLocation(Base, 1, 10, 0)); // Diagnostic location does not rewind the consumed cursor.
        int calls = source.Requests.Count; input.Read().ShouldBe(-1); input.Dispose(); source.Requests.Count.ShouldBe(calls); source.IsDisposed.ShouldBeFalse();

        const string subset = "<!ENTITY % p ''>%p;<!ATTLIST r a CDATA '&missing;'>";
        using var strictInput = new Utf16ParserInput(new StringReader(subset), entityLimit: 1, bufferSize: 1, baseUri: Base);
        var strictLexer = new InternalSubsetReader(strictInput);
        var strictError = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => strictLexer.ReadModel());
        AssertReference(strictError, "missing", "AttributeDefault", Position(subset, subset.IndexOf('&'), 0), true, false);
        strictInput.Budget.EntityCharacters.ShouldBe(0); strictInput.State.ShouldBe(ParserInputState.Error);
        strictInput.Read().ShouldBe(-1);
    }

    [Test]
    public void Bypass_forward_references_predefined_and_CharRef_output_keep_their_existing_processing_passes()
    {
        const string xml = "<!DOCTYPE r [<!ENTITY unused '&missing;'><!ENTITY e '&later;'><!ENTITY later 'ok'><!ATTLIST r d CDATA '&#38;missing;'>]>" +
            "<r a='&#38;missing; &amp;missing;'>&e;&#38;missing;&amp;missing;<![CDATA[&missing;]]><!--&missing;--><?p &missing;?></r>";
        foreach (int chunk in new[] { 1, 7, 64 })
        {
            const string bound = "<!DOCTYPE r [<!ENTITY missing 'not-used'><!ENTITY unused '&missing;'><!ENTITY e '&later;'><!ENTITY later 'ok'><!ATTLIST r d CDATA '&#38;missing;'>]>" +
                "<r a='&#38;missing; &amp;missing;'>&e;&#38;missing;&amp;missing;<![CDATA[&missing;]]><!--&missing;--><?p &missing;?></r>";
            foreach (string document in new[] { xml, bound })
            {
            using var reader = new Utf16ConformanceXmlReader(new StringReader(document), true, bufferSize: chunk, historicalExperimentalSemantics: true);
            var events = new List<(CoreXmlNodeType Type, string Value)>();
            while (reader.Read())
            {
                if (reader.NodeType == CoreXmlNodeType.Element) { reader.GetAttribute("a").ShouldBe("&missing; &missing;"); reader.GetAttribute("d").ShouldBe("&missing;"); }
                events.Add((reader.NodeType, reader.Value));
            }
            reader.Dtd!.Entities[("unused", false)].Text.ShouldBe("&missing;");
            events.ShouldContain((CoreXmlNodeType.Text, "ok&missing;&missing;")); events.ShouldContain((CoreXmlNodeType.CDATA, "&missing;"));
            events.ShouldContain((CoreXmlNodeType.Comment, "&missing;")); events.ShouldContain((CoreXmlNodeType.ProcessingInstruction, "&missing;"));
            }
        }
    }
    [TestCase(false)] [TestCase(true)]
    public void First_binding_is_used_without_looking_ahead_or_replacing_it_with_a_later_definition(bool missingFirst)
    {
        string xml = "<!DOCTYPE r [" + (missingFirst ? "<!ENTITY e '&missing;'><!ENTITY e 'ok'>" : "<!ENTITY e 'ok'><!ENTITY e '&missing;'>") + "]><r>&e;</r>";
        using var invalid = new Utf16ConformanceXmlReader(new StringReader(xml), true, bufferSize: 1, baseUri: Base, historicalExperimentalSemantics: true);
        if (missingFirst)
        {
            var original = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(invalid));
            AssertReference(original, "missing", "Content", Position(xml, xml.IndexOf("&missing;", StringComparison.Ordinal), 1), false, false);
            invalid.Dtd.ShouldNotBeNull(); AssertStable(invalid, original);
        }
        else { var values = new List<string>(); while (invalid.Read()) if (invalid.NodeType == CoreXmlNodeType.Text) values.Add(invalid.Value); values.ShouldHaveSingleItem().ShouldBe("ok"); }
        string deferred = "<!DOCTYPE r [" + (missingFirst ? "<!ENTITY e '&#38;missing;'><!ENTITY e 'ok'>" : "<!ENTITY e 'ok'><!ENTITY e '&#38;missing;'>") + "]><r>&e;</r>";
        using var reader = new Utf16ConformanceXmlReader(new StringReader(deferred), true, bufferSize: 1, baseUri: Base, historicalExperimentalSemantics: true);
        if (missingFirst)
        {
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader));
            AssertReference(error, "missing", "Content", Position(deferred, deferred.IndexOf("&#38;", StringComparison.Ordinal), 1), false, false);
            reader.Dtd.ShouldNotBeNull();
        }
        else { var values = new List<string>(); while (reader.Read()) if (reader.NodeType == CoreXmlNodeType.Text) values.Add(reader.Value); values.ShouldHaveSingleItem().ShouldBe("ok"); }
    }
    [TestCase("<r>&missing</r>","MalformedSubset")]
    [TestCase("<r>&</r>","MalformedSubset")]
    [TestCase("<r>&#x;</r>","MalformedSubset")]
    [TestCase("<r>&#0;</r>","MalformedSubset")]
    [TestCase("<r>&missing","TruncatedToken")]
    [TestCase("<r a='&missing'/>","MalformedSubset")]
    [TestCase("<!DOCTYPE r [<!ENTITY e SYSTEM 'urn:blocked'>]><r>&e;</r>","ExternalResource")]
    [TestCase("<!DOCTYPE r [<!ENTITY % p SYSTEM 'urn:blocked'>%p;]><r/>","ExternalResource")]
    [TestCase("<!DOCTYPE r [<!ENTITY e SYSTEM '' NDATA n>]><r>&e;</r>","UnparsedEntityReference")]
    [TestCase("<!DOCTYPE r [<!ENTITY e SYSTEM '' NDATA n><!ENTITY unused '&e;'>]><r/>","UnparsedEntityInEntityValue")]
    [TestCase("<!DOCTYPE r [<!ENTITY e '&e;'>]><r>&e;</r>","RecursiveEntity")]
    [TestCase("<!DOCTYPE r [%missing;]><r/>","MissingPriorParameterEntityBinding")]
    public void Other_failure_kinds_do_not_fabricate_unresolved_general_occurrences(string xml, string code)
    {
        foreach (int chunk in new[] { 1, 7, 64 })
        foreach (string document in new[] { xml, WithPrecedingPe(xml) })
        {
            using var reader = new Utf16ConformanceXmlReader(new StringReader(document), true, bufferSize: chunk, historicalExperimentalSemantics: true);
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader));
            error.Code.ShouldBe(Enum.Parse<ParserErrorCode>(code)); error.UnresolvedReference.ShouldBeNull(); AssertStable(reader, error);
        }
    }
    [TestCase("document")] [TestCase("entity")] [TestCase("depth")]
    public void Admission_quota_failure_precedes_a_possible_unresolved_replacement(string quota)
    {
        const string xml = "<!DOCTYPE r [<!ENTITY e '&f;'><!ENTITY f '&missing;'>]><r>&e;</r>";
        const string deferred = "<!DOCTYPE r [<!ENTITY e '&f;'><!ENTITY f '&#38;missing;'>]><r>&e;</r>";
        foreach (bool precedingPe in new[] { false, true })
        {
            using var reader = new Utf16ConformanceXmlReader(new StringReader(precedingPe ? WithPrecedingPe(xml) : xml), true, documentLimit: string.Equals(quota, "document", StringComparison.Ordinal) ? 1 : 1000,
                entityLimit: string.Equals(quota, "entity", StringComparison.Ordinal) ? 1 : 1000, entityDepthLimit: string.Equals(quota, "depth", StringComparison.Ordinal) ? 1 : 64, bufferSize: 1, historicalExperimentalSemantics: true);
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader));
            var expected = string.Equals(quota, "document", StringComparison.Ordinal) ? ParserErrorCode.DocumentLimit : string.Equals(quota, "entity", StringComparison.Ordinal) ? ParserErrorCode.EntityLimit : ParserErrorCode.EntityNestingLimit;
            error.Code.ShouldBe(expected); AssertStable(reader, error);
            if (!string.Equals(quota, "document", StringComparison.Ordinal)) reader.Dtd.ShouldNotBeNull();
            error.UnresolvedReference.ShouldBeNull(); reader.Input.EntityDepth.ShouldBe(0);
            using var later = new Utf16ConformanceXmlReader(new StringReader(precedingPe ? WithPrecedingPe(deferred) : deferred), true, documentLimit: string.Equals(quota, "document", StringComparison.Ordinal) ? 1 : 1000,
                entityLimit: string.Equals(quota, "entity", StringComparison.Ordinal) ? 1 : 1000, entityDepthLimit: string.Equals(quota, "depth", StringComparison.Ordinal) ? 1 : 64, bufferSize: 1, historicalExperimentalSemantics: true);
            var actual = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(later));
            actual.Code.ShouldBe(expected); actual.UnresolvedReference.ShouldBeNull(); AssertStable(later, actual);
            if (!string.Equals(quota, "document", StringComparison.Ordinal)) later.Dtd.ShouldNotBeNull();
        }
    }
    [TestCase(false)] [TestCase(true)]
    public void Decoder_errors_are_not_reported_as_unresolved_references(bool unsupported)
    {
        byte[] bytes = unsupported ? Encoding.UTF8.GetBytes("<?xml version='1.0' encoding='unknown-encoding'?><r/>") : [60, 114, 62, 255, 60, 47, 114, 62];
        using var stream = new ChunkStream(bytes, 1); using var reader = new Utf16ConformanceXmlReader(stream, bufferSize: 1, historicalExperimentalSemantics: true);
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)); error.Code.ShouldBe(unsupported ? ParserErrorCode.UnsupportedEncoding : ParserErrorCode.InvalidEncoding);
        error.UnresolvedReference.ShouldBeNull(); AssertStable(reader, error); stream.IsDisposed.ShouldBeFalse();
    }

    [Test]
    public void Source_exception_identity_and_swallowed_reentrancy_keep_their_own_failure_paths()
    {
        using var source = new RecordingReader("<r>&missing;</r>", 1); using var reader = new Utf16ConformanceXmlReader(source, bufferSize: 1, historicalExperimentalSemantics: true);
        reader.Read().ShouldBeTrue(); var sentinel = new IOException("source sentinel"); source.BeforeRead = () => throw sentinel;
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => reader.Read()).ShouldBeSameAs(sentinel); reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.Read().ShouldBeFalse();
        using var otherSource = new RecordingReader("<r>&missing;</r>", 1); using var other = new Utf16ConformanceXmlReader(otherSource, bufferSize: 1, historicalExperimentalSemantics: true);
        other.Read().ShouldBeTrue(); otherSource.SwallowCallbackError = true; otherSource.BeforeRead = () => other.Read();
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => other.Read()); error.Code.ShouldBe(ParserErrorCode.ReentrantOperation); error.UnresolvedReference.ShouldBeNull();
        AssertStable(other, error); source.IsDisposed.ShouldBeFalse(); otherSource.IsDisposed.ShouldBeFalse();
    }

    [CorpusFact, Category("Corpus")]
    public void Original_E13_keeps_its_unresolved_content_and_acceptance_mismatch_without_empty_substitution()
    {
        string root = CorpusRepository.CorpusRoot;
        string path = XmlConformance.LocalCatalogResolver.CheckedPath(root, new Uri(Path.Combine(root, "eduni/errata-3e/E13.xml")));
        byte[] bytes = new byte[252];
        using (var file = File.OpenRead(path)) { file.ReadExactly(bytes); file.ReadByte().ShouldBe(-1); }
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant().ShouldBe("40470ff5f2281476ed4521e066d85122e9cc240f1fa916f97bd095644540fa14");
        foreach (int chunk in new[] { 1, 7, 64 })
        {
            using var stream = new ChunkStream(bytes, chunk); using var reader = new Utf16ConformanceXmlReader(stream, true, bufferSize: chunk, baseUri: Base, historicalExperimentalSemantics: true);
            // Retain the historical test identity, but replace the old mismatch with lossless events.
            var reference = ReadReferences(reader).ShouldHaveSingleItem();
            reference.ShouldBe(new UnresolvedEntityReference("ent2", EntityReferenceContext.Content, new(Base, 7, 6, 0), true, false, false));
            reader.Standalone.ShouldBeNull(); reader.Dtd!.HasParameterEntityReferences.ShouldBeTrue();
            reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile); reader.Read().ShouldBeFalse(); stream.IsDisposed.ShouldBeFalse();
        }
    }

    [Test]
    public void Preceding_PE_preserves_adjacent_nested_and_escaped_content_references()
    {
        string xml = WithPrecedingPe("<!DOCTYPE r [<!ENTITY e 'X&nested;Y'>]><r>a&missing;&other;b&e;&amp;literal;&#38;literal;</r>");
        foreach (int chunk in new[] { 1, 7, 64 })
        {
            using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), true, bufferSize: chunk, baseUri: Base, historicalExperimentalSemantics: true);
            var nodes = new List<(CoreXmlNodeType Type, string Name, string Value)>();
            while (reader.Read())
            {
                if (reader.NodeType == CoreXmlNodeType.EntityReference) AssertReferenceNode(reader);
                if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.EntityReference) nodes.Add((reader.NodeType, reader.Name, reader.Value));
            }
            nodes.ShouldBe(new[] { (CoreXmlNodeType.Text, "", "a"), (CoreXmlNodeType.EntityReference, "missing", ""),
                (CoreXmlNodeType.EntityReference, "other", ""), (CoreXmlNodeType.Text, "", "bX"),
                (CoreXmlNodeType.EntityReference, "nested", ""), (CoreXmlNodeType.Text, "", "Y&literal;&literal;") });
            reader.Input.Budget.EntityCharacters.ShouldBe("X&nested;Y".Length);
        }
    }

    [Test]
    public void Attribute_segments_survive_partial_spelling_chunks_and_normalization()
    {
        const string literal = "  a   &missing;&other;  &amp;literal; 😀  ";
        foreach (int chunk in new[] { 1, 7, 64 })
        foreach (bool defaults in new[] { false, true })
        foreach (string type in new[] { "CDATA", "NMTOKENS", "NMTOKENS #FIXED" })
        {
            string xml = WithPrecedingPe("<!DOCTYPE r [<!ATTLIST r a " + type + " '" + literal + "'>]>" +
                (defaults ? "<r/>" : "<r a='" + literal + "'/>"));
            using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), true, bufferSize: chunk, historicalExperimentalSemantics: true);
            reader.Read().ShouldBeTrue(); reader.Read().ShouldBeTrue(); reader.MoveToAttribute("a").ShouldBeTrue(); reader.IsDefault.ShouldBe(defaults);
            string expected = string.Equals(type, "CDATA", StringComparison.Ordinal) ? "  a   &missing;&other;  &literal; 😀  " : "a &missing;&other; &literal; 😀";
            reader.Value.ShouldBe(expected);
            int consumed = expected.IndexOf('&') + 3;
            reader.ReadValueChunk(new char[consumed], 0, consumed).ShouldBe(consumed);
            reader.MoveToAttribute("absent").ShouldBeFalse(); reader.Value.ShouldBe(expected[consumed..]);
            for (int pass = 0; pass < 2; pass++)
            {
                var text = new StringBuilder(); var references = new List<string>();
                while (reader.ReadAttributeValue())
                {
                    if (reader.NodeType == CoreXmlNodeType.EntityReference) { AssertReferenceNode(reader); references.Add(reader.Name); text.Append('&').Append(reader.Name).Append(';'); }
                    else
                    {
                        var buffer = new char[3]; int count;
                        while ((count = reader.ReadValueChunk(buffer, 0, buffer.Length)) != 0) text.Append(buffer, 0, count);
                    }
                }
                text.ToString().ShouldBe(expected); (references).ToArray().ShouldBe((new[] { "missing", "other" }).ToArray());
                reader.ReadAttributeValue().ShouldBeFalse(); reader.MoveToAttribute("a").ShouldBeTrue();
            }
            reader.MoveToElement().ShouldBeTrue(); Drain(reader); reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
        }
    }

    [Test]
    public void Defaults_keep_encounter_time_reference_identity_and_first_binding()
    {
        foreach (bool explicitValue in new[] { false, true })
        {
            string xml = WithPrecedingPe("<!DOCTYPE r [<!ATTLIST r a CDATA '&late;'><!ENTITY late 'bound'>" +
                "<!ATTLIST r a CDATA '&losing;'>]>" + (explicitValue ? "<r a='&late;'/>": "<r/>"));
            using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), true, bufferSize: 1, historicalExperimentalSemantics: true);
            reader.Read().ShouldBeTrue(); reader.Read().ShouldBeTrue(); reader.GetAttribute("a").ShouldBe(explicitValue ? "bound" : "&late;");
            var declaration = reader.Dtd!.Attributes[("r", "a")]; declaration.DefaultValue.ShouldBe("&late;");
            (declaration.ValueParts!).ShouldHaveSingleItem().Reference!.Name.ShouldBe("late");
            reader.MoveToAttribute("a").ShouldBeTrue();
            var names = new List<string>(); while (reader.ReadAttributeValue()) if (reader.NodeType == CoreXmlNodeType.EntityReference) names.Add(reader.Name);
            (names).ToArray().ShouldBe((explicitValue ? Array.Empty<string>() : new[] { "late" }).ToArray());
            reader.MoveToElement().ShouldBeTrue(); Drain(reader);
        }
    }

    [Test]
    public void Unresolved_namespace_and_XML_context_attributes_are_explicitly_unsupported()
    {
        foreach (string name in new[] { "xmlns", "xmlns:p", "xml:space", "xml:lang" })
        foreach (bool defaults in new[] { false, true })
        {
            string xml = WithPrecedingPe("<!DOCTYPE r [" + (defaults ? "<!ATTLIST r " + name + " CDATA '&missing;'>" : "") + "]>" +
                (defaults ? "<r/>" : "<r " + name + "='&missing;'/>") );
            using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), true, bufferSize: 1, historicalExperimentalSemantics: true);
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)); error.Code.ShouldBe(ParserErrorCode.UnsupportedDtdProfile);
            AssertStable(reader, error);
        }
    }

    [Test]
    public void Pending_content_reference_is_cleared_on_close_or_chunk_fault()
    {
        foreach (bool fault in new[] { false, true })
        {
            string xml = WithPrecedingPe("<r>😀prefix&missing;</r>");
            using var stream = new ChunkStream(Encoding.UTF8.GetBytes(xml), 1);
            using var reader = new Utf16ConformanceXmlReader(stream, true, bufferSize: 1, historicalExperimentalSemantics: true);
            reader.Read().ShouldBeTrue(); reader.Read().ShouldBeTrue(); reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Text);
            int calls = stream.Calls; var cursor = reader.Input.Location; long position = stream.Position;
            long document = reader.Input.Budget.DocumentCharacters, entity = reader.Input.Budget.EntityCharacters;
            (stream.Position < stream.Length).ShouldBeTrue();
            if (fault)
            {
                var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.ReadValueChunk(new char[1], 0, 1));
                error.Code.ShouldBe(ParserErrorCode.ValueChunkCapacity); AssertStable(reader, error);
            }
            else reader.Close();
            reader.UnresolvedReference.ShouldBeNull(); reader.NodeType.ShouldBe(CoreXmlNodeType.None);
            for (int i = 0; i < 4; i++) { reader.Read().ShouldBeFalse(); reader.Close(); }
            stream.Calls.ShouldBe(calls); reader.Input.Location.ShouldBe(cursor); stream.Position.ShouldBe(position);
            reader.Input.Budget.DocumentCharacters.ShouldBe(document); reader.Input.Budget.EntityCharacters.ShouldBe(entity);
            stream.IsDisposed.ShouldBeFalse();
        }
    }

    [Test]
    public void Active_PE_inclusion_is_observation_not_declaration_origin_or_permission()
    {
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            using var source = new RecordingReader("unread root", buffer);
            using var input = new Utf16ParserInput(source, bufferSize: buffer);
            Observe(input, source, false);
            input.PushEntity(new EntityDefinition("same", true, ""));
            input.Peek().ShouldBe(-1); Observe(input, source, true); // Exhaustion is not Pop.
            input.PushEntity(new EntityDefinition("same", false, ""));
            input.InParameterEntity.ShouldBeFalse(); Observe(input, source, true); // Distinct Name+Kind keys.
            input.PushEntity(new EntityDefinition("inner", false, "")); Observe(input, source, true);
            input.PopEntity(); input.InParameterEntity.ShouldBeFalse(); Observe(input, source, true);
            input.PopEntity(); input.InParameterEntity.ShouldBeTrue(); Observe(input, source, true);
            input.PushEntity(new EntityDefinition("inner", true, "")); Observe(input, source, true);
            input.PopEntity(); Observe(input, source, true); // Outer PE survives inner PE exit.
            input.PopEntity(); Observe(input, source, false);
            input.PushEntity(new EntityDefinition("same", false, "")); Observe(input, source, false);
            input.PopEntity(); input.PushEntity(new EntityDefinition("same", true, "")); Observe(input, source, true);
            input.Dispose(); Observe(input, source, false); source.IsDisposed.ShouldBeFalse();

            const string xml = "<!DOCTYPE r [<!ENTITY % p \"<!ENTITY g '&#38;missing;'>\">%p;]><r>&g;</r>";
            using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), true, bufferSize: buffer, historicalExperimentalSemantics: true);
            var reference = ReadReferences(reader).ShouldHaveSingleItem();
            reader.Dtd!.Entities[("g", false)].Origin!.Value.IsFromParameterEntity.ShouldBeTrue();
            reference.HasParameterEntityReferences.ShouldBeTrue(); reference.IsInParameterEntity.ShouldBeFalse();
            reference.IsInParameterEntityExpansion.ShouldBeFalse(); // Declaration origin is not active inclusion.
            reader.Close(); reference.IsInParameterEntityExpansion.ShouldBeFalse();
        }
        foreach (int generalDepth in new[] { 0, 1, 2 })
        {
            using var source = new RecordingReader("unread root", 1);
            using var input = new Utf16ParserInput(source, bufferSize: 1);
            input.PushEntity(new EntityDefinition("p", true, generalDepth == 0 ? "&missing;" : "", Base, 3, 5));
            if (generalDepth > 0) input.PushEntity(new EntityDefinition("g", false, generalDepth == 1 ? "&missing;" : "", Base, 7, 9));
            if (generalDepth > 1) input.PushEntity(new EntityDefinition("h", false, "&missing;", Base, 11, 13));
            var value = new StringBuilder("kept"); var lexer = new InternalSubsetReader(input);
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => lexer.ReadValueReference(value, EntityReferenceContext.Content));
            AssertReference(error, "missing", "Content", new(Base, 3 + 4 * generalDepth, 5 + 4 * generalDepth, generalDepth + 1), false, generalDepth == 0);
            var reference = error.UnresolvedReference!; reference.IsInParameterEntityExpansion.ShouldBeTrue();
            value.ToString().ShouldBe("kept"); input.Budget.EntityCharacters.ShouldBe("&missing;".Length);
            input.State.ShouldBe(ParserInputState.Error); Observe(input, source, false);
            input.Dispose(); Observe(input, source, false); reference.IsInParameterEntityExpansion.ShouldBeTrue();
            source.Requests.ShouldBeEmpty(); source.IsDisposed.ShouldBeFalse();
        }
        foreach (string failure in new[] { "external", "unparsed", "recursive", "quota", "depth" })
        {
            using var source = new RecordingReader("unread root", 1);
            using var input = new Utf16ParserInput(source, entityLimit: 1, entityDepthLimit: string.Equals(failure, "depth", StringComparison.Ordinal) ? 1 : 64, bufferSize: 1);
            input.PushEntity(new EntityDefinition("same", true, "")); Observe(input, source, true);
            var entity = failure switch
            {
                "external" => new EntityDefinition("g", false, "", SystemId: ""),
                "unparsed" => new EntityDefinition("g", false, "", NotationName: "n"),
                "recursive" => new EntityDefinition("same", true, ""),
                _ => new EntityDefinition("g", false, "xx")
            };
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => input.PushEntity(entity));
            error.Code.ShouldBe(failure switch { "external" => ParserErrorCode.ExternalResource, "unparsed" => ParserErrorCode.MalformedSubset,
                "recursive" => ParserErrorCode.RecursiveEntity, "quota" => ParserErrorCode.EntityLimit, _ => ParserErrorCode.EntityNestingLimit });
            error.UnresolvedReference.ShouldBeNull(); input.State.ShouldBe(ParserInputState.Error);
            input.Budget.DocumentCharacters.ShouldBe(0); input.Budget.EntityCharacters.ShouldBe(0);
            Observe(input, source, false); source.Requests.ShouldBeEmpty(); source.IsDisposed.ShouldBeFalse();
        }

        static void Observe(Utf16ParserInput input, RecordingReader source, bool expected)
        {
            var before = (input.State, input.Location, input.EntityDepth, input.Budget.DocumentCharacters, input.Budget.EntityCharacters, source.Requests.Count);
            for (int i = 0; i < 5; i++) input.InParameterEntityExpansion.ShouldBe(expected);
            ((input.State, input.Location, input.EntityDepth, input.Budget.DocumentCharacters, input.Budget.EntityCharacters, source.Requests.Count)).ShouldBe(before);
        }
    }

    private static string WithPrecedingPe(string xml)
    {
        const string pe = "<!ENTITY % preceding ''>%preceding;";
        return xml.Contains("<!DOCTYPE r [", StringComparison.Ordinal)
            ? xml.Replace("<!DOCTYPE r [", "<!DOCTYPE r [" + pe, StringComparison.Ordinal) : "<!DOCTYPE r [" + pe + "]>" + xml;
    }
    private static List<UnresolvedEntityReference> ReadReferences(Utf16ConformanceXmlReader reader)
    {
        var references = new List<UnresolvedEntityReference>();
        while (reader.Read())
        {
            if (reader.NodeType == CoreXmlNodeType.EntityReference) { AssertReferenceNode(reader); references.Add(reader.UnresolvedReference!); }
            if (reader.NodeType != CoreXmlNodeType.Element) continue;
            for (int i = 0; i < reader.AttributeCount; i++)
            {
                reader.MoveToAttribute(i);
                while (reader.ReadAttributeValue())
                    if (reader.NodeType == CoreXmlNodeType.EntityReference) { AssertReferenceNode(reader); references.Add(reader.UnresolvedReference!); }
                reader.MoveToElement().ShouldBeTrue();
            }
        }
        return references;
    }
    private static void AssertReferenceNode(Utf16ConformanceXmlReader reader)
    {
        var reference = reader.UnresolvedReference.ShouldBeOfType<UnresolvedEntityReference>();
        reader.Name.ShouldBe(reference.Name); reader.LocalName.ShouldBe(reader.Name); reader.Prefix.ShouldBe(""); reader.NamespaceURI.ShouldBe("");
        reader.Value.ShouldBe(""); reader.HasValue.ShouldBeFalse(); reader.CanResolveEntity.ShouldBeFalse();
        reader.LineNumber.ShouldBe(reference.Location.Line); reader.LinePosition.ShouldBe(reference.Location.Column);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => reader.ReadValueChunk(new char[1], 0, 1));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => reader.ResolveEntity()); reader.ReadState.ShouldBe(CoreXmlReadState.Interactive);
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
    private static void AssertReference(ParserFailure error, string name, string context, SourceLocation location, bool hasPe, bool inPe)
    {
        error.Code.ShouldBe(ParserErrorCode.MalformedSubset); var reference = error.UnresolvedReference.ShouldBeOfType<UnresolvedEntityReference>();
        reference.Name.ShouldBe(name); reference.Context.ShouldBe(Enum.Parse<EntityReferenceContext>(context)); reference.Location.ShouldBe(location); error.Location.ShouldBe(location);
        error.LineNumber.ShouldBe(location.Line); error.LinePosition.ShouldBe(location.Column);
        reference.HasParameterEntityReferences.ShouldBe(hasPe); reference.IsInParameterEntity.ShouldBe(inPe);
        error.Message.ShouldContain("Undefined " + (string.Equals(context, "Content", StringComparison.Ordinal) ? "content" : "attribute-value") + " entity '" + name + "'",Shouldly.Case.Sensitive);
    }
    private static void AssertStable(Utf16ConformanceXmlReader reader, ParserFailure error)
    {
        var reference = error.UnresolvedReference; var location = reader.Input.Location;
        long document = reader.Input.Budget.DocumentCharacters, entities = reader.Input.Budget.EntityCharacters;
        reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.Input.State.ShouldBe(ParserInputState.Error); reader.Input.EntityDepth.ShouldBe(0);
        for (int i = 0; i < 8; i++) { error.UnresolvedReference.ShouldBeSameAs(reference); reader.Read().ShouldBeFalse(); reader.Input.Location.ShouldBe(location); }
        reader.Close(); reader.Close(); reader.ReadState.ShouldBe(CoreXmlReadState.Closed); error.UnresolvedReference.ShouldBeSameAs(reference);
        reader.Input.Budget.DocumentCharacters.ShouldBe(document); reader.Input.Budget.EntityCharacters.ShouldBe(entities);
    }
    private static void Drain(Utf16ConformanceXmlReader reader) { while (reader.Read()) { } }
    private sealed class ChunkStream(byte[] bytes, int chunk) : MemoryStream(bytes)
    {
        internal int Calls { get; private set; }
        internal bool IsDisposed { get; private set; }
        internal List<int> Sizes { get; } = [];
        public override int Read(byte[] buffer, int offset, int count) { Calls++; int read = base.Read(buffer, offset, Math.Min(count, chunk)); Sizes.Add(read); return read; }
        protected override void Dispose(bool disposing) { IsDisposed = true; base.Dispose(disposing); }
    }
}
