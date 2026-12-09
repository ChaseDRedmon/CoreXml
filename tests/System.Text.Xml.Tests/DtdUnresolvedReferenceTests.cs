using System.Security.Cryptography;
using System.Text;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using Xunit;
using RecordingReader = SystemTextXml.Tests.CandidateReaderTests.RecordingReader;

namespace SystemTextXml.Tests;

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

    [Theory]
    [MemberData(nameof(Occurrences))]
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
            using var reader = bytes ? new CandidateXmlReader(stream, true, bufferSize: chunk, baseUri: Base, historicalExperimentalSemantics: true) : new CandidateXmlReader(text, true, bufferSize: chunk, baseUri: Base, historicalExperimentalSemantics: true);
            ParserFailure? error = null;
            if (admitted && !string.Equals(standalone, "yes", StringComparison.Ordinal))
            {
                var reference = Assert.Single(ReadReferences(reader));
                Assert.Equal(new UnresolvedEntityReference("missing", Enum.Parse<EntityReferenceContext>(context), expected, true, false, false), reference);
                Assert.NotNull(reader.Dtd);
                // #417 charges 1 + "a".Length + "&missing;".Length (11) for the materialized default attribute.
                Assert.Equal(string.Equals(context, "AttributeDefault", StringComparison.Ordinal) ? 1 + "a".Length + "&missing;".Length : "&missing;".Length, reader.Input.Budget.EntityCharacters);
                Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
            }
            else
            {
                error = Assert.Throws<ParserFailure>(() => Drain(reader));
                // Empty PE bindings admit the standalone DTD, never an unresolved actual use.
                AssertReference(error, "missing", context, expected, admitted, false);
                Assert.Equal(string.Equals(context, "AttributeDefault", StringComparison.Ordinal), reader.Dtd is null);
                Assert.Equal(string.Equals(context, "AttributeDefault", StringComparison.Ordinal) ? 0 : "&missing;".Length, reader.Input.Budget.EntityCharacters);
            }
            Assert.Equal(standalone is null ? (bool?)null : string.Equals(standalone, "yes", StringComparison.Ordinal), reader.Standalone);
            int calls = bytes ? stream.Calls : text.Requests.Count; Assert.True(calls > 0);
            if (bytes && chunk > 1) Assert.Contains(stream.Sizes, n => n > 1);
            if (error is not null) AssertStable(reader, error);
            else { Assert.False(reader.Read()); reader.Close(); reader.Close(); }
            Assert.Equal(calls, bytes ? stream.Calls : text.Requests.Count);
            Assert.False(text.IsDisposed); Assert.False(stream.IsDisposed);
        }
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public void Ordinary_and_fixed_CDATA_and_tokenized_defaults_keep_default_context(bool fixedValue, bool tokenized)
    {
        string xml = "<!DOCTYPE r [<!ATTLIST r a " + (tokenized ? "NMTOKENS " : "CDATA ") + (fixedValue ? "#FIXED " : "") + "'&missing;'>]><r/>";
        using var reader = new CandidateXmlReader(new StringReader(xml), true, bufferSize: 1, baseUri: Base, historicalExperimentalSemantics: true);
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
            using var input = new StringReader(xml); using var reader = new CandidateXmlReader(input, true, bufferSize: chunk, baseUri: Base, historicalExperimentalSemantics: true);
            var reference = Assert.Single(ReadReferences(reader));
            int index = xml.IndexOf(nestedGeneral ? "&missing;" : "&#38;missing;", StringComparison.Ordinal);
            Assert.Equal(new UnresolvedEntityReference("missing", EntityReferenceContext.AttributeDefault,
                Position(xml, index, nestedGeneral ? 2 : 1), true, !nestedGeneral, true), reference);
            Assert.NotNull(reader.Dtd); Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
        }
    }

    [Fact]
    public void Attribute_markup_supplied_by_a_general_entity_is_not_mislabeled_as_content()
    {
        const string xml = "<!DOCTYPE r [<!ENTITY e \"<child a='&missing;'/>\">]><r>&e;</r>";
        using var reader = new CandidateXmlReader(new StringReader(xml), true, bufferSize: 1, baseUri: Base, historicalExperimentalSemantics: true);
        var error = Assert.Throws<ParserFailure>(() => Drain(reader));
        AssertReference(error, "missing", "AttributeValue", Position(xml, xml.IndexOf("&missing;", StringComparison.Ordinal), 1), false, false);
        Assert.NotNull(reader.Dtd); AssertStable(reader, error);
        // A CharRef-produced ampersand is not raw EntityValue syntax; later attribute parsing recognizes it.
        const string legalDeclaration = "<!DOCTYPE r [<!ENTITY e \"<child a='&#38;missing;'/>\">]><r>&e;</r>";
        using var later = new CandidateXmlReader(new StringReader(legalDeclaration), true, bufferSize: 1, baseUri: Base, historicalExperimentalSemantics: true);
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

        const string subset = "<!ENTITY % p ''>%p;<!ATTLIST r a CDATA '&missing;'>";
        using var strictInput = new ParserInput(new StringReader(subset), entityLimit: 1, bufferSize: 1, baseUri: Base);
        var strictLexer = new InternalSubsetReader(strictInput);
        var strictError = Assert.Throws<ParserFailure>(() => strictLexer.ReadModel());
        AssertReference(strictError, "missing", "AttributeDefault", Position(subset, subset.IndexOf('&'), 0), true, false);
        Assert.Equal(0, strictInput.Budget.EntityCharacters); Assert.Equal(ParserInputState.Error, strictInput.State);
        Assert.Equal(-1, strictInput.Read());
    }

    [Fact]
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
            using var reader = new CandidateXmlReader(new StringReader(document), true, bufferSize: chunk, historicalExperimentalSemantics: true);
            var events = new List<(CoreXmlNodeType Type, string Value)>();
            while (reader.Read())
            {
                if (reader.NodeType == CoreXmlNodeType.Element) { Assert.Equal("&missing; &missing;", reader.GetAttribute("a")); Assert.Equal("&missing;", reader.GetAttribute("d")); }
                events.Add((reader.NodeType, reader.Value));
            }
            Assert.Equal("&missing;", reader.Dtd!.Entities[("unused", false)].Text);
            Assert.Contains((CoreXmlNodeType.Text, "ok&missing;&missing;"), events); Assert.Contains((CoreXmlNodeType.CDATA, "&missing;"), events);
            Assert.Contains((CoreXmlNodeType.Comment, "&missing;"), events); Assert.Contains((CoreXmlNodeType.ProcessingInstruction, "&missing;"), events);
            }
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void First_binding_is_used_without_looking_ahead_or_replacing_it_with_a_later_definition(bool missingFirst)
    {
        string xml = "<!DOCTYPE r [" + (missingFirst ? "<!ENTITY e '&missing;'><!ENTITY e 'ok'>" : "<!ENTITY e 'ok'><!ENTITY e '&missing;'>") + "]><r>&e;</r>";
        using var invalid = new CandidateXmlReader(new StringReader(xml), true, bufferSize: 1, baseUri: Base, historicalExperimentalSemantics: true);
        if (missingFirst)
        {
            var original = Assert.Throws<ParserFailure>(() => Drain(invalid));
            AssertReference(original, "missing", "Content", Position(xml, xml.IndexOf("&missing;", StringComparison.Ordinal), 1), false, false);
            Assert.NotNull(invalid.Dtd); AssertStable(invalid, original);
        }
        else { var values = new List<string>(); while (invalid.Read()) if (invalid.NodeType == CoreXmlNodeType.Text) values.Add(invalid.Value); Assert.Equal("ok", Assert.Single(values)); }
        string deferred = "<!DOCTYPE r [" + (missingFirst ? "<!ENTITY e '&#38;missing;'><!ENTITY e 'ok'>" : "<!ENTITY e 'ok'><!ENTITY e '&#38;missing;'>") + "]><r>&e;</r>";
        using var reader = new CandidateXmlReader(new StringReader(deferred), true, bufferSize: 1, baseUri: Base, historicalExperimentalSemantics: true);
        if (missingFirst)
        {
            var error = Assert.Throws<ParserFailure>(() => Drain(reader));
            AssertReference(error, "missing", "Content", Position(deferred, deferred.IndexOf("&#38;", StringComparison.Ordinal), 1), false, false);
            Assert.NotNull(reader.Dtd);
        }
        else { var values = new List<string>(); while (reader.Read()) if (reader.NodeType == CoreXmlNodeType.Text) values.Add(reader.Value); Assert.Equal("ok", Assert.Single(values)); }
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
    [InlineData("<!DOCTYPE r [<!ENTITY e SYSTEM '' NDATA n>]><r>&e;</r>", "UnparsedEntityReference")]
    [InlineData("<!DOCTYPE r [<!ENTITY e SYSTEM '' NDATA n><!ENTITY unused '&e;'>]><r/>", "UnparsedEntityInEntityValue")]
    [InlineData("<!DOCTYPE r [<!ENTITY e '&e;'>]><r>&e;</r>", "RecursiveEntity")]
    [InlineData("<!DOCTYPE r [%missing;]><r/>", "MissingPriorParameterEntityBinding")]
    public void Other_failure_kinds_do_not_fabricate_unresolved_general_occurrences(string xml, string code)
    {
        foreach (int chunk in new[] { 1, 7, 64 })
        foreach (string document in new[] { xml, WithPrecedingPe(xml) })
        {
            using var reader = new CandidateXmlReader(new StringReader(document), true, bufferSize: chunk, historicalExperimentalSemantics: true);
            var error = Assert.Throws<ParserFailure>(() => Drain(reader));
            Assert.Equal(Enum.Parse<ParserErrorCode>(code), error.Code); Assert.Null(error.UnresolvedReference); AssertStable(reader, error);
        }
    }

    [Theory]
    [InlineData("document")] [InlineData("entity")] [InlineData("depth")]
    public void Admission_quota_failure_precedes_a_possible_unresolved_replacement(string quota)
    {
        const string xml = "<!DOCTYPE r [<!ENTITY e '&f;'><!ENTITY f '&missing;'>]><r>&e;</r>";
        const string deferred = "<!DOCTYPE r [<!ENTITY e '&f;'><!ENTITY f '&#38;missing;'>]><r>&e;</r>";
        foreach (bool precedingPe in new[] { false, true })
        {
            using var reader = new CandidateXmlReader(new StringReader(precedingPe ? WithPrecedingPe(xml) : xml), true, documentLimit: string.Equals(quota, "document", StringComparison.Ordinal) ? 1 : 1000,
                entityLimit: string.Equals(quota, "entity", StringComparison.Ordinal) ? 1 : 1000, entityDepthLimit: string.Equals(quota, "depth", StringComparison.Ordinal) ? 1 : 64, bufferSize: 1, historicalExperimentalSemantics: true);
            var error = Assert.Throws<ParserFailure>(() => Drain(reader));
            var expected = string.Equals(quota, "document", StringComparison.Ordinal) ? ParserErrorCode.DocumentLimit : string.Equals(quota, "entity", StringComparison.Ordinal) ? ParserErrorCode.EntityLimit : ParserErrorCode.EntityNestingLimit;
            Assert.Equal(expected, error.Code); AssertStable(reader, error);
            if (!string.Equals(quota, "document", StringComparison.Ordinal)) Assert.NotNull(reader.Dtd);
            Assert.Null(error.UnresolvedReference); Assert.Equal(0, reader.Input.EntityDepth);
            using var later = new CandidateXmlReader(new StringReader(precedingPe ? WithPrecedingPe(deferred) : deferred), true, documentLimit: string.Equals(quota, "document", StringComparison.Ordinal) ? 1 : 1000,
                entityLimit: string.Equals(quota, "entity", StringComparison.Ordinal) ? 1 : 1000, entityDepthLimit: string.Equals(quota, "depth", StringComparison.Ordinal) ? 1 : 64, bufferSize: 1, historicalExperimentalSemantics: true);
            var actual = Assert.Throws<ParserFailure>(() => Drain(later));
            Assert.Equal(expected, actual.Code); Assert.Null(actual.UnresolvedReference); AssertStable(later, actual);
            if (!string.Equals(quota, "document", StringComparison.Ordinal)) Assert.NotNull(later.Dtd);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Decoder_errors_are_not_reported_as_unresolved_references(bool unsupported)
    {
        byte[] bytes = unsupported ? Encoding.UTF8.GetBytes("<?xml version='1.0' encoding='unknown-encoding'?><r/>") : [60, 114, 62, 255, 60, 47, 114, 62];
        using var stream = new ChunkStream(bytes, 1); using var reader = new CandidateXmlReader(stream, bufferSize: 1, historicalExperimentalSemantics: true);
        var error = Assert.Throws<ParserFailure>(() => Drain(reader)); Assert.Equal(unsupported ? ParserErrorCode.UnsupportedEncoding : ParserErrorCode.InvalidEncoding, error.Code);
        Assert.Null(error.UnresolvedReference); AssertStable(reader, error); Assert.False(stream.IsDisposed);
    }

    [Fact]
    public void Source_exception_identity_and_swallowed_reentrancy_keep_their_own_failure_paths()
    {
        using var source = new RecordingReader("<r>&missing;</r>", 1); using var reader = new CandidateXmlReader(source, bufferSize: 1, historicalExperimentalSemantics: true);
        Assert.True(reader.Read()); var sentinel = new IOException("source sentinel"); source.BeforeRead = () => throw sentinel;
        Assert.Same(sentinel, Assert.Throws<IOException>(() => reader.Read())); Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.False(reader.Read());
        using var otherSource = new RecordingReader("<r>&missing;</r>", 1); using var other = new CandidateXmlReader(otherSource, bufferSize: 1, historicalExperimentalSemantics: true);
        Assert.True(other.Read()); otherSource.SwallowCallbackError = true; otherSource.BeforeRead = () => other.Read();
        var error = Assert.Throws<ParserFailure>(() => other.Read()); Assert.Equal(ParserErrorCode.ReentrantOperation, error.Code); Assert.Null(error.UnresolvedReference);
        AssertStable(other, error); Assert.False(source.IsDisposed); Assert.False(otherSource.IsDisposed);
    }

    [CorpusFact, Trait("Category", "Corpus")]
    public void Original_E13_keeps_its_unresolved_content_and_acceptance_mismatch_without_empty_substitution()
    {
        string root = CorpusRepository.CorpusRoot;
        string path = XmlConformance.LocalCatalogResolver.CheckedPath(root, new Uri(Path.Combine(root, "eduni/errata-3e/E13.xml")));
        byte[] bytes = new byte[252];
        using (var file = File.OpenRead(path)) { file.ReadExactly(bytes); Assert.Equal(-1, file.ReadByte()); }
        Assert.Equal("40470ff5f2281476ed4521e066d85122e9cc240f1fa916f97bd095644540fa14", Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        foreach (int chunk in new[] { 1, 7, 64 })
        {
            using var stream = new ChunkStream(bytes, chunk); using var reader = new CandidateXmlReader(stream, true, bufferSize: chunk, baseUri: Base, historicalExperimentalSemantics: true);
            // Retain the historical test identity, but replace the old mismatch with lossless events.
            var reference = Assert.Single(ReadReferences(reader));
            Assert.Equal(new UnresolvedEntityReference("ent2", EntityReferenceContext.Content, new(Base, 7, 6, 0), true, false, false), reference);
            Assert.Null(reader.Standalone); Assert.True(reader.Dtd!.HasParameterEntityReferences);
            Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState); Assert.False(reader.Read()); Assert.False(stream.IsDisposed);
        }
    }

    [Fact]
    public void Preceding_PE_preserves_adjacent_nested_and_escaped_content_references()
    {
        string xml = WithPrecedingPe("<!DOCTYPE r [<!ENTITY e 'X&nested;Y'>]><r>a&missing;&other;b&e;&amp;literal;&#38;literal;</r>");
        foreach (int chunk in new[] { 1, 7, 64 })
        {
            using var reader = new CandidateXmlReader(new StringReader(xml), true, bufferSize: chunk, baseUri: Base, historicalExperimentalSemantics: true);
            var nodes = new List<(CoreXmlNodeType Type, string Name, string Value)>();
            while (reader.Read())
            {
                if (reader.NodeType == CoreXmlNodeType.EntityReference) AssertReferenceNode(reader);
                if (reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.EntityReference) nodes.Add((reader.NodeType, reader.Name, reader.Value));
            }
            Assert.Equal(new[] { (CoreXmlNodeType.Text, "", "a"), (CoreXmlNodeType.EntityReference, "missing", ""),
                (CoreXmlNodeType.EntityReference, "other", ""), (CoreXmlNodeType.Text, "", "bX"),
                (CoreXmlNodeType.EntityReference, "nested", ""), (CoreXmlNodeType.Text, "", "Y&literal;&literal;") }, nodes);
            Assert.Equal("X&nested;Y".Length, reader.Input.Budget.EntityCharacters);
        }
    }

    [Fact]
    public void Attribute_segments_survive_partial_spelling_chunks_and_normalization()
    {
        const string literal = "  a   &missing;&other;  &amp;literal; 😀  ";
        foreach (int chunk in new[] { 1, 7, 64 })
        foreach (bool defaults in new[] { false, true })
        foreach (string type in new[] { "CDATA", "NMTOKENS", "NMTOKENS #FIXED" })
        {
            string xml = WithPrecedingPe("<!DOCTYPE r [<!ATTLIST r a " + type + " '" + literal + "'>]>" +
                (defaults ? "<r/>" : "<r a='" + literal + "'/>"));
            using var reader = new CandidateXmlReader(new StringReader(xml), true, bufferSize: chunk, historicalExperimentalSemantics: true);
            Assert.True(reader.Read()); Assert.True(reader.Read()); Assert.True(reader.MoveToAttribute("a")); Assert.Equal(defaults, reader.IsDefault);
            string expected = string.Equals(type, "CDATA", StringComparison.Ordinal) ? "  a   &missing;&other;  &literal; 😀  " : "a &missing;&other; &literal; 😀";
            Assert.Equal(expected, reader.Value);
            int consumed = expected.IndexOf('&') + 3;
            Assert.Equal(consumed, reader.ReadValueChunk(new char[consumed], 0, consumed));
            Assert.False(reader.MoveToAttribute("absent")); Assert.Equal(expected[consumed..], reader.Value);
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
                Assert.Equal(expected, text.ToString()); Assert.Equal(new[] { "missing", "other" }, references, StringComparer.Ordinal);
                Assert.False(reader.ReadAttributeValue()); Assert.True(reader.MoveToAttribute("a"));
            }
            Assert.True(reader.MoveToElement()); Drain(reader); Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
        }
    }

    [Fact]
    public void Defaults_keep_encounter_time_reference_identity_and_first_binding()
    {
        foreach (bool explicitValue in new[] { false, true })
        {
            string xml = WithPrecedingPe("<!DOCTYPE r [<!ATTLIST r a CDATA '&late;'><!ENTITY late 'bound'>" +
                "<!ATTLIST r a CDATA '&losing;'>]>" + (explicitValue ? "<r a='&late;'/>": "<r/>"));
            using var reader = new CandidateXmlReader(new StringReader(xml), true, bufferSize: 1, historicalExperimentalSemantics: true);
            Assert.True(reader.Read()); Assert.True(reader.Read()); Assert.Equal(explicitValue ? "bound" : "&late;", reader.GetAttribute("a"));
            var declaration = reader.Dtd!.Attributes[("r", "a")]; Assert.Equal("&late;", declaration.DefaultValue);
            Assert.Equal("late", Assert.Single(declaration.ValueParts!).Reference!.Name);
            Assert.True(reader.MoveToAttribute("a"));
            var names = new List<string>(); while (reader.ReadAttributeValue()) if (reader.NodeType == CoreXmlNodeType.EntityReference) names.Add(reader.Name);
            Assert.Equal(explicitValue ? Array.Empty<string>() : new[] { "late" }, names, StringComparer.Ordinal);
            Assert.True(reader.MoveToElement()); Drain(reader);
        }
    }

    [Fact]
    public void Unresolved_namespace_and_XML_context_attributes_are_explicitly_unsupported()
    {
        foreach (string name in new[] { "xmlns", "xmlns:p", "xml:space", "xml:lang" })
        foreach (bool defaults in new[] { false, true })
        {
            string xml = WithPrecedingPe("<!DOCTYPE r [" + (defaults ? "<!ATTLIST r " + name + " CDATA '&missing;'>" : "") + "]>" +
                (defaults ? "<r/>" : "<r " + name + "='&missing;'/>") );
            using var reader = new CandidateXmlReader(new StringReader(xml), true, bufferSize: 1, historicalExperimentalSemantics: true);
            var error = Assert.Throws<ParserFailure>(() => Drain(reader)); Assert.Equal(ParserErrorCode.UnsupportedDtdProfile, error.Code);
            AssertStable(reader, error);
        }
    }

    [Fact]
    public void Pending_content_reference_is_cleared_on_close_or_chunk_fault()
    {
        foreach (bool fault in new[] { false, true })
        {
            string xml = WithPrecedingPe("<r>😀prefix&missing;</r>");
            using var stream = new ChunkStream(Encoding.UTF8.GetBytes(xml), 1);
            using var reader = new CandidateXmlReader(stream, true, bufferSize: 1, historicalExperimentalSemantics: true);
            Assert.True(reader.Read()); Assert.True(reader.Read()); Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Text, reader.NodeType);
            int calls = stream.Calls; var cursor = reader.Input.Location; long position = stream.Position;
            long document = reader.Input.Budget.DocumentCharacters, entity = reader.Input.Budget.EntityCharacters;
            Assert.True(stream.Position < stream.Length);
            if (fault)
            {
                var error = Assert.Throws<ParserFailure>(() => reader.ReadValueChunk(new char[1], 0, 1));
                Assert.Equal(ParserErrorCode.ValueChunkCapacity, error.Code); AssertStable(reader, error);
            }
            else reader.Close();
            Assert.Null(reader.UnresolvedReference); Assert.Equal(CoreXmlNodeType.None, reader.NodeType);
            for (int i = 0; i < 4; i++) { Assert.False(reader.Read()); reader.Close(); }
            Assert.Equal(calls, stream.Calls); Assert.Equal(cursor, reader.Input.Location); Assert.Equal(position, stream.Position);
            Assert.Equal(document, reader.Input.Budget.DocumentCharacters); Assert.Equal(entity, reader.Input.Budget.EntityCharacters);
            Assert.False(stream.IsDisposed);
        }
    }

    [Fact]
    public void Active_PE_inclusion_is_observation_not_declaration_origin_or_permission()
    {
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            using var source = new RecordingReader("unread root", buffer);
            using var input = new ParserInput(source, bufferSize: buffer);
            Observe(input, source, false);
            input.PushEntity(new EntityDefinition("same", true, ""));
            Assert.Equal(-1, input.Peek()); Observe(input, source, true); // Exhaustion is not Pop.
            input.PushEntity(new EntityDefinition("same", false, ""));
            Assert.False(input.InParameterEntity); Observe(input, source, true); // Distinct Name+Kind keys.
            input.PushEntity(new EntityDefinition("inner", false, "")); Observe(input, source, true);
            input.PopEntity(); Assert.False(input.InParameterEntity); Observe(input, source, true);
            input.PopEntity(); Assert.True(input.InParameterEntity); Observe(input, source, true);
            input.PushEntity(new EntityDefinition("inner", true, "")); Observe(input, source, true);
            input.PopEntity(); Observe(input, source, true); // Outer PE survives inner PE exit.
            input.PopEntity(); Observe(input, source, false);
            input.PushEntity(new EntityDefinition("same", false, "")); Observe(input, source, false);
            input.PopEntity(); input.PushEntity(new EntityDefinition("same", true, "")); Observe(input, source, true);
            input.Dispose(); Observe(input, source, false); Assert.False(source.IsDisposed);

            const string xml = "<!DOCTYPE r [<!ENTITY % p \"<!ENTITY g '&#38;missing;'>\">%p;]><r>&g;</r>";
            using var reader = new CandidateXmlReader(new StringReader(xml), true, bufferSize: buffer, historicalExperimentalSemantics: true);
            var reference = Assert.Single(ReadReferences(reader));
            Assert.True(reader.Dtd!.Entities[("g", false)].Origin!.Value.IsFromParameterEntity);
            Assert.True(reference.HasParameterEntityReferences); Assert.False(reference.IsInParameterEntity);
            Assert.False(reference.IsInParameterEntityExpansion); // Declaration origin is not active inclusion.
            reader.Close(); Assert.False(reference.IsInParameterEntityExpansion);
        }
        foreach (int generalDepth in new[] { 0, 1, 2 })
        {
            using var source = new RecordingReader("unread root", 1);
            using var input = new ParserInput(source, bufferSize: 1);
            input.PushEntity(new EntityDefinition("p", true, generalDepth == 0 ? "&missing;" : "", Base, 3, 5));
            if (generalDepth > 0) input.PushEntity(new EntityDefinition("g", false, generalDepth == 1 ? "&missing;" : "", Base, 7, 9));
            if (generalDepth > 1) input.PushEntity(new EntityDefinition("h", false, "&missing;", Base, 11, 13));
            var value = new StringBuilder("kept"); var lexer = new InternalSubsetReader(input);
            var error = Assert.Throws<ParserFailure>(() => lexer.ReadValueReference(value, EntityReferenceContext.Content));
            AssertReference(error, "missing", "Content", new(Base, 3 + 4 * generalDepth, 5 + 4 * generalDepth, generalDepth + 1), false, generalDepth == 0);
            var reference = error.UnresolvedReference!; Assert.True(reference.IsInParameterEntityExpansion);
            Assert.Equal("kept", value.ToString()); Assert.Equal("&missing;".Length, input.Budget.EntityCharacters);
            Assert.Equal(ParserInputState.Error, input.State); Observe(input, source, false);
            input.Dispose(); Observe(input, source, false); Assert.True(reference.IsInParameterEntityExpansion);
            Assert.Empty(source.Requests); Assert.False(source.IsDisposed);
        }
        foreach (string failure in new[] { "external", "unparsed", "recursive", "quota", "depth" })
        {
            using var source = new RecordingReader("unread root", 1);
            using var input = new ParserInput(source, entityLimit: 1, entityDepthLimit: string.Equals(failure, "depth", StringComparison.Ordinal) ? 1 : 64, bufferSize: 1);
            input.PushEntity(new EntityDefinition("same", true, "")); Observe(input, source, true);
            var entity = failure switch
            {
                "external" => new EntityDefinition("g", false, "", SystemId: ""),
                "unparsed" => new EntityDefinition("g", false, "", NotationName: "n"),
                "recursive" => new EntityDefinition("same", true, ""),
                _ => new EntityDefinition("g", false, "xx")
            };
            var error = Assert.Throws<ParserFailure>(() => input.PushEntity(entity));
            Assert.Equal(failure switch { "external" => ParserErrorCode.ExternalResource, "unparsed" => ParserErrorCode.MalformedSubset,
                "recursive" => ParserErrorCode.RecursiveEntity, "quota" => ParserErrorCode.EntityLimit, _ => ParserErrorCode.EntityNestingLimit }, error.Code);
            Assert.Null(error.UnresolvedReference); Assert.Equal(ParserInputState.Error, input.State);
            Assert.Equal(0, input.Budget.DocumentCharacters); Assert.Equal(0, input.Budget.EntityCharacters);
            Observe(input, source, false); Assert.Empty(source.Requests); Assert.False(source.IsDisposed);
        }

        static void Observe(ParserInput input, RecordingReader source, bool expected)
        {
            var before = (input.State, input.Location, input.EntityDepth, input.Budget.DocumentCharacters, input.Budget.EntityCharacters, source.Requests.Count);
            for (int i = 0; i < 5; i++) Assert.Equal(expected, input.InParameterEntityExpansion);
            Assert.Equal(before, (input.State, input.Location, input.EntityDepth, input.Budget.DocumentCharacters, input.Budget.EntityCharacters, source.Requests.Count));
        }
    }

    private static string WithPrecedingPe(string xml)
    {
        const string pe = "<!ENTITY % preceding ''>%preceding;";
        return xml.Contains("<!DOCTYPE r [", StringComparison.Ordinal)
            ? xml.Replace("<!DOCTYPE r [", "<!DOCTYPE r [" + pe, StringComparison.Ordinal) : "<!DOCTYPE r [" + pe + "]>" + xml;
    }
    private static List<UnresolvedEntityReference> ReadReferences(CandidateXmlReader reader)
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
                Assert.True(reader.MoveToElement());
            }
        }
        return references;
    }
    private static void AssertReferenceNode(CandidateXmlReader reader)
    {
        var reference = Assert.IsType<UnresolvedEntityReference>(reader.UnresolvedReference);
        Assert.Equal(reference.Name, reader.Name); Assert.Equal(reader.Name, reader.LocalName); Assert.Equal("", reader.Prefix); Assert.Equal("", reader.NamespaceURI);
        Assert.Equal("", reader.Value); Assert.False(reader.HasValue); Assert.False(reader.CanResolveEntity);
        Assert.Equal(reference.Location.Line, reader.LineNumber); Assert.Equal(reference.Location.Column, reader.LinePosition);
        Assert.Throws<InvalidOperationException>(() => reader.ReadValueChunk(new char[1], 0, 1));
        Assert.Throws<InvalidOperationException>(() => reader.ResolveEntity()); Assert.Equal(CoreXmlReadState.Interactive, reader.ReadState);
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
        Assert.Equal(ParserErrorCode.MalformedSubset, error.Code); var reference = Assert.IsType<UnresolvedEntityReference>(error.UnresolvedReference);
        Assert.Equal(name, reference.Name); Assert.Equal(Enum.Parse<EntityReferenceContext>(context), reference.Context); Assert.Equal(location, reference.Location); Assert.Equal(location, error.Location);
        Assert.Equal(location.Line, error.LineNumber); Assert.Equal(location.Column, error.LinePosition);
        Assert.Equal(hasPe, reference.HasParameterEntityReferences); Assert.Equal(inPe, reference.IsInParameterEntity);
        Assert.Contains("Undefined " + (string.Equals(context, "Content", StringComparison.Ordinal) ? "content" : "attribute-value") + " entity '" + name + "'", error.Message);
    }
    private static void AssertStable(CandidateXmlReader reader, ParserFailure error)
    {
        var reference = error.UnresolvedReference; var location = reader.Input.Location;
        long document = reader.Input.Budget.DocumentCharacters, entities = reader.Input.Budget.EntityCharacters;
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.Equal(ParserInputState.Error, reader.Input.State); Assert.Equal(0, reader.Input.EntityDepth);
        for (int i = 0; i < 8; i++) { Assert.Same(reference, error.UnresolvedReference); Assert.False(reader.Read()); Assert.Equal(location, reader.Input.Location); }
        reader.Close(); reader.Close(); Assert.Equal(CoreXmlReadState.Closed, reader.ReadState); Assert.Same(reference, error.UnresolvedReference);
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
