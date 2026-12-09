using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Xml;
using Xunit;
using RecordingReader = SystemTextXml.Tests.CandidateReaderTests.RecordingReader;

namespace SystemTextXml.Tests;

public sealed class CandidateDocumentTests
{
    public static IEnumerable<object[]> Documents()
    {
        string[] documents =
        [
            "<r/>", " \n<r> \t\n</r>\n", "<p:r xmlns:p='urn:p' a='v'><x xmlns='urn:x'/></p:r>",
            "<?xml version = '1.0'   ?><r/>",
            "<?xml version='1.0' encoding='utf-8' standalone='no'?><!--a--><?p data?><r><![CDATA[a]]]]><![CDATA[>b]]>&amp;&#x1F600;</r>",
            "<r xml:lang='en' xml:space=' preserve '><x xml:space='default'> </x> </r>",
            "<r>&#32;&#x9;&#xD;&#10;</r>", "<r xml:space='preserve'>&#32;&#x9;</r>",
            "<!DOCTYPE r><r/>",
            "<!DOCTYPE r [<!ENTITY e 'x'>]><r>&e;&e;</r>",
            "<!DOCTYPE r [<!ENTITY e '<a/>text<b>more</b>'>]><r>before&e;after</r>",
            "<!DOCTYPE r [<!ENTITY e '  '>]><r>&e;</r>",
            "<!DOCTYPE r [<!ATTLIST r a NMTOKENS '  a   b  ' d CDATA 'default'>]><r a=' x  y ' />",
            "<!DOCTYPE p:r [<!ATTLIST p:r xmlns:p CDATA 'urn:p' p:a CDATA 'v'>]><p:r/>",
            "<!DOCTYPE r [<!--]>--><?p ]?><!ENTITY e ']>'><!ATTLIST r a CDATA ']>'>]><r>&e;</r>",
            "<!DOCTYPE r [<!ENTITY % p \"<!ENTITY e 'text'>\">%p;]><r>&e;</r>",
            "<!DOCTYPE r [\r\n<!ENTITY e 'a&#13;b'>\r<!ATTLIST r a CDATA 'x\r\ny'>]><r a='a&#x9;b'>&e;\r\n</r>"
        ];
        foreach (int buffer in new[] { 1, 2, 7, 64 })
        foreach (string document in documents) yield return [buffer, document];
    }

    [Theory]
    [MemberData(nameof(Documents))]
    public void Bounded_native_document_event_and_attribute_traces_match(int buffer, string document)
    {
        using var candidate = new CandidateXmlReader(new StringReader(document), allowDtd: true, bufferSize: buffer, historicalExperimentalSemantics: true);
        using var native = XmlReader.Create(new StringReader(document), new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null });
        Assert.Equal(Trace(native), Trace(candidate));
        Assert.Equal(CoreXmlReadState.EndOfFile, candidate.ReadState);
        Assert.True(candidate.EOF);
        Assert.False(candidate.Read());
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("1.00")]
    [InlineData("1.1")]
    [InlineData("1.7")]
    [InlineData("1.123456789")]
    public void Complete_fifth_edition_version_tokens_are_accepted_without_native_retry(string version)
    {
        using var reader = new CandidateXmlReader(new StringReader($"<?xml version='{version}'?><r/>"), bufferSize: 1, historicalExperimentalSemantics: true);
        Assert.True(reader.Read());
        Assert.Equal(version, reader.GetAttribute("version"));
        Assert.True(reader.Read());
        Assert.False(reader.Read());
    }

    public static IEnumerable<object[]> BadDocuments()
    {
        string[] documents =
        [
            "", "  ", "text<r/>", "<r/>text", "<r/><x/>", "</r>", "<r>", "<r></x>",
            "<r a='1'a='2'/>", "<r a='1' a='2'/>", "<r a='<bad'/>", "<r a='&missing;'/>",
            "<r p:a='v'/>", "<p:r/>", "<xmlns:r/>", "<r xmlns:p=''/>",
            "<r xmlns:xml='urn:bad'/>", "<r xmlns:p='http://www.w3.org/XML/1998/namespace'/>",
            "<r xmlns='http://www.w3.org/2000/xmlns/'/>", "<r xmlns:xmlns='urn:bad'/>",
            "<r xmlns:p='urn:x' xmlns:q='urn:x' p:a='1' q:a='2'/>",
            "<r>]]></r>", "<r>&#0;</r>", "<r>&#x110000;</r>", "<r>&#X20;</r>",
            "<r>\u0001</r>", "<r><!--bad--x--></r>", "<r><?XML?></r>",
            "<![CDATA[x]]><r/>", "<r><![CDATA[x</r>", " <r/><?xml version='1.0'?>",
            "<?xml?><r/>", "<?xml encoding='utf-8' version='1.0'?><r/>",
            "<?xml version='1.0foo'?><r/>", "<?xml version='1.'?><r/>", "<?xml version='2.0'?><r/>",
            "<?xml version='1.0' standalone='maybe'?><r/>", "<?xml version='1.0' encoding='1bad'?><r/>",
            "<?xml version='1.0' version='1.0'?><r/>",
            "<!DOCTYPE r [<!ENTITY e 'x'>><r/>", "<!DOCTYPE r [ ]><!DOCTYPE r><r/>",
            "<r><!DOCTYPE r></r>", "<!DOCTYPE r [%missing;]><r/>",
            "<!DOCTYPE r [<!ENTITY % p ']'>%p;]><r/>",
            "<!DOCTYPE r [<!ENTITY e '<a'>]><r>&e;/></r>",
            "<!DOCTYPE r [<!ENTITY e '<a>'>]><r>&e;</a></r>",
            "<!DOCTYPE r [<!ENTITY e '</r>'>]><r>&e;",
            "<!DOCTYPE r [<!ENTITY e '<a></a'><!ENTITY f '>'>]><r>&e;&f;</r>",
            "<!DOCTYPE r [<!ENTITY e '&am'>]><r>&e;p;</r>",
            "<!DOCTYPE r [<!ATTLIST r xmlns:p NMTOKENS #IMPLIED xmlns:q NMTOKENS #IMPLIED>]><r xmlns:p=' urn:x ' xmlns:q='urn:x' p:a='1' q:a='2'/>"
        ];
        foreach (int buffer in new[] { 1, 7, 64 })
        foreach (string document in documents) yield return [buffer, document];
    }

    [Theory]
    [MemberData(nameof(BadDocuments))]
    public void Malformed_or_strict_profile_documents_fault_terminally(int buffer, string document)
    {
        using var source = new RecordingReader(document);
        using var reader = new CandidateXmlReader(source, allowDtd: true, bufferSize: buffer, historicalExperimentalSemantics: true);
        var error = Assert.Throws<ParserFailure>(() => Drain(reader));
        var boundaryReason = document switch
        {
            "<!DOCTYPE r [<!ENTITY e '<a>'>]><r>&e;</a></r>" => EntityBoundaryFailureReason.ReplacementEndsWithUnclosedElement,
            "<!DOCTYPE r [<!ENTITY e '</r>'>]><r>&e;" => EntityBoundaryFailureReason.MatchingEndTagCrossesEntity,
            _ => (EntityBoundaryFailureReason?)null
        };
        if (boundaryReason is { } reason)
        {
            Assert.Equal(ParserErrorCode.EntityBoundaryMismatch, error.Code);
            Assert.Equal(reason, error.EntityBoundaryReason);
            Assert.True(error.IsInGeneralEntityReplacement); Assert.True(error.Location.EntityId > 0);
        }
        else if (string.Equals(document, "<r></x>", StringComparison.Ordinal)) Assert.Null(error.EntityBoundaryReason);
        AssertTerminal(reader, source);
    }

    // Construct invalid UTF-16 in the test, not theory discovery's serialized string payload.
    [Theory]
    [InlineData(0xD800)]
    [InlineData(0xDC00)]
    [InlineData(0xFFFE)]
    [InlineData(0xFFFF)]
    [InlineData(0x0001)]
    public void Invalid_XML_code_units_in_text_and_attributes_fault_without_replacement(int codeUnit)
    {
        foreach (int buffer in new[] { 1, 7, 64 })
        foreach (string document in new[] { "<r>" + (char)codeUnit + "</r>", "<r a='" + (char)codeUnit + "'/>" })
        {
            using var source = new RecordingReader(document);
            using var reader = new CandidateXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
            Assert.Equal(ParserErrorCode.MalformedSubset, Assert.Throws<ParserFailure>(() => Drain(reader)).Code);
            AssertTerminal(reader, source);
        }
    }

    [Theory]
    [InlineData("<!DOCTYPE r SYSTEM 'file:///must-not-open'><r/>")]
    [InlineData("<!DOCTYPE r PUBLIC 'id' 'https://must-not-request.invalid/'><r/>")]
    [InlineData("<!DOCTYPE r [<!ENTITY % e SYSTEM 'https://must-not-request.invalid/'>%e;]><r/>")]
    public void External_identifiers_are_denied_before_any_resolver_or_uri_operation(string document)
    {
        using var source = new RecordingReader(document, 1);
        using var reader = new CandidateXmlReader(source, allowDtd: true, bufferSize: 1, historicalExperimentalSemantics: true);
        Assert.Equal(ParserErrorCode.ExternalResource, Assert.Throws<ParserFailure>(() => Drain(reader)).Code);
        AssertTerminal(reader, source);
    }

    [Theory]
    [InlineData("<!DOCTYPE r [<!ENTITY e SYSTEM 'file:///must-not-open'>]><r/>")]
    [InlineData("<!DOCTYPE r [<!ENTITY e SYSTEM 'file:///must-not-open' NDATA n>]><r/>")]
    public void Unused_external_or_unparsed_declarations_are_inert_document_metadata(string document)
    {
        using var source = new RecordingReader(document, 1);
        using var reader = new CandidateXmlReader(source, allowDtd: true, bufferSize: 1, historicalExperimentalSemantics: true);
        Drain(reader);
        Assert.True(reader.Dtd!.Entities[("e", false)].IsExternal);
        Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
        Assert.False(source.IsDisposed);
    }

    [Fact]
    public void Dtd_is_prohibited_by_default_but_fifth_edition_names_are_supported()
    {
        using var prohibited = new CandidateXmlReader(new StringReader("<!DOCTYPE r><r/>"), historicalExperimentalSemantics: true);
        Assert.Equal(ParserErrorCode.DtdProhibited, Assert.Throws<ParserFailure>(() => prohibited.Read()).Code);
        using var supported = new CandidateXmlReader(new StringReader("<\u037F/>"), historicalExperimentalSemantics: true);
        Assert.True(supported.Read());
        Assert.Equal("\u037F", supported.LocalName);
        Assert.False(supported.Read());
        Assert.Equal(CoreXmlReadState.EndOfFile, supported.ReadState);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(64)]
    public void Shared_subset_and_document_budgets_have_no_reparse_or_reset(int buffer)
    {
        const string replacement = "<!ENTITY e 'xy'><!ATTLIST r d CDATA '&e;'>";
        const string document = "<!DOCTYPE r [<!ENTITY % p \"" + replacement + "\">%p;]><r>&e;&e;</r>";
        // Include 1 + "d".Length + "xy".Length (4) for the materialized DTD default attribute (#417).
        int expanded = replacement.Length + 6 + 4;
        using var exact = new CandidateXmlReader(new StringReader(document), true,
            documentLimit: document.Length + expanded, entityLimit: expanded, bufferSize: buffer, historicalExperimentalSemantics: true);
        Drain(exact);
        Assert.Equal(document.Length + expanded, exact.Input.Budget.DocumentCharacters);
        Assert.Equal(expanded, exact.Input.Budget.EntityCharacters);
        Assert.NotNull(exact.Dtd);
        Assert.True(exact.Dtd.Attributes[("r", "d")].Origin.IsFromParameterEntity);
        Assert.True(exact.Dtd.Entities[("e", false)].Origin!.Value.IsFromParameterEntity);
        foreach (bool documentQuota in new[] { true, false })
        {
            using var source = new RecordingReader(document);
            using var excess = new CandidateXmlReader(source, true,
                documentLimit: document.Length + expanded - (documentQuota ? 1 : 0),
                entityLimit: expanded - (documentQuota ? 0 : 1), bufferSize: buffer, historicalExperimentalSemantics: true);
            Assert.Equal(documentQuota ? ParserErrorCode.DocumentLimit : ParserErrorCode.EntityLimit,
                Assert.Throws<ParserFailure>(() => Drain(excess)).Code);
            AssertTerminal(excess, source);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(64)]
    public void Element_depth_is_independent_from_entity_and_content_model_depth(int depth)
    {
        string document = string.Concat(Enumerable.Repeat("<r>", depth)) + string.Concat(Enumerable.Repeat("</r>", depth));
        using var exact = new CandidateXmlReader(new StringReader(document), elementDepthLimit: depth, bufferSize: 1, historicalExperimentalSemantics: true);
        Drain(exact);
        using var excess = new CandidateXmlReader(new StringReader("<r>" + document + "</r>"), elementDepthLimit: depth, historicalExperimentalSemantics: true);
        Assert.Equal(ParserErrorCode.ElementNestingLimit, Assert.Throws<ParserFailure>(() => Drain(excess)).Code);
        using var model = new CandidateXmlReader(new StringReader("<!DOCTYPE r [<!ELEMENT r ((a))>]><r/>"), true, contentModelDepthLimit: 1, historicalExperimentalSemantics: true);
        Assert.Equal(ParserErrorCode.ContentModelNestingLimit, Assert.Throws<ParserFailure>(() => model.Read()).Code);
    }

    [Theory]
    [InlineData("<!ENTITY e '&e;'>", "&e;", "RecursiveEntity")]
    [InlineData("<!ENTITY a '&b;'><!ENTITY b 'x'>", "&a;", "EntityNestingLimit")]
    public void General_expansion_reuses_shared_recursion_and_depth_policy(string declarations, string text, string code)
    {
        using var reader = new CandidateXmlReader(new StringReader($"<!DOCTYPE r [{declarations}]><r>{text}</r>"), true, entityDepthLimit: 1, historicalExperimentalSemantics: true);
        Assert.Equal(Enum.Parse<ParserErrorCode>(code), Assert.Throws<ParserFailure>(() => Drain(reader)).Code);
        Assert.Equal(0, reader.Input.EntityDepth);
    }

    [Fact]
    public void Internal_subset_value_uses_XML_EOL_normalization_even_for_lone_CR_in_literals()
    {
        const string subset = "<!ENTITY e 'a\rb'><!--x\ry-->";
        using var reader = new CandidateXmlReader(new StringReader("<!DOCTYPE r [" + subset + "]><r>&e;</r>"), true, bufferSize: 1, historicalExperimentalSemantics: true);
        Assert.True(reader.Read());
        Assert.Equal(subset.Replace('\r', '\n'), reader.Value);
        Assert.Equal("a\nb", reader.Dtd!.Entities[("e", false)].Text);
        Assert.True(reader.Read());
        Assert.True(reader.Read());
        Assert.Equal("a\nb", reader.Value);
        Assert.True(reader.Read());
        Assert.False(reader.Read());
    }

    [Fact]
    public void Root_refills_and_entity_token_eof_do_not_consume_parent_completion()
    {
        using var source = new RecordingReader("<r><a/>tail</r>", 1);
        using var reader = new CandidateXmlReader(source, bufferSize: 1, historicalExperimentalSemantics: true);
        Assert.True(reader.Read());
        Assert.Equal(3, source.Supplied);
        const string prefix = "<!DOCTYPE r [<!ENTITY e '<a'>]><r>&e;";
        using var other = new RecordingReader(prefix + "/></r>", 1);
        using var bad = new CandidateXmlReader(other, true, bufferSize: 1, historicalExperimentalSemantics: true);
        Assert.Throws<ParserFailure>(() => Drain(bad));
        Assert.Equal(prefix.Length, other.Supplied);
        AssertTerminal(bad, other);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void Swallowed_source_callback_reentry_still_faults_the_reader(int operation)
    {
        using var source = new RecordingReader("<r/>") { SwallowCallbackError = true };
        using var reader = new CandidateXmlReader(source, bufferSize: 1, historicalExperimentalSemantics: true);
        source.BeforeRead = () =>
        {
            switch (operation)
            {
                case 0: reader.Read(); break;
                case 1: reader.Close(); break;
                case 2: reader.MoveToFirstAttribute(); break;
                case 3: reader.ReadAttributeValue(); break;
                case 4: reader.MoveToElement(); break;
                case 5: reader.Input.BeginCapture(); break;
                case 6: reader.ResolveEntity(); break;
            }
        };
        Assert.Equal(ParserErrorCode.ReentrantOperation, Assert.Throws<ParserFailure>(() => reader.Read()).Code);
        AssertTerminal(reader, source);
    }

    [Fact]
    public void Escaping_source_exception_identity_and_caller_ownership_are_preserved()
    {
        var failure = new IOException("source failure");
        using var source = new RecordingReader("<r/>") { BeforeRead = () => throw failure };
        using var reader = new CandidateXmlReader(source, historicalExperimentalSemantics: true);
        Assert.Same(failure, Assert.Throws<IOException>(() => reader.Read()));
        AssertTerminal(reader, source);
    }

    private static List<string> Trace(CoreXmlReader reader)
    {
        var result = new List<string>();
        while (reader.Read())
        {
            result.Add($"{reader.NodeType}|{reader.Name}|{reader.LocalName}|{reader.Prefix}|{reader.NamespaceURI}|{reader.Value}|{reader.Depth}|{reader.IsEmptyElement}|{reader.XmlLang}|{reader.XmlSpace}");
            for (int i = 0; i < reader.AttributeCount; i++)
            {
                reader.MoveToAttribute(i);
                result.Add($"@{reader.Name}|{reader.LocalName}|{reader.Prefix}|{reader.NamespaceURI}|{reader.Value}|{reader.Depth}|{reader.IsDefault}|{reader.QuoteChar}");
            }
            reader.MoveToElement();
        }
        return result;
    }

    private static List<string> Trace(XmlReader reader)
    {
        var result = new List<string>();
        while (reader.Read())
        {
            result.Add($"{reader.NodeType}|{reader.Name}|{reader.LocalName}|{reader.Prefix}|{reader.NamespaceURI}|{reader.Value}|{reader.Depth}|{reader.IsEmptyElement}|{reader.XmlLang}|{reader.XmlSpace}");
            for (int i = 0; i < reader.AttributeCount; i++)
            {
                reader.MoveToAttribute(i);
                result.Add($"@{reader.Name}|{reader.LocalName}|{reader.Prefix}|{reader.NamespaceURI}|{reader.Value}|{reader.Depth}|{reader.IsDefault}|{reader.QuoteChar}");
            }
            reader.MoveToElement();
        }
        return result;
    }

    private static void Drain(CoreXmlReader reader) { while (reader.Read()) { } }
    private static void AssertTerminal(CandidateXmlReader reader, RecordingReader source)
    {
        int calls = source.Requests.Count;
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        Assert.False(reader.EOF);
        Assert.Equal(CoreXmlNodeType.None, reader.NodeType);
        Assert.Equal(0, reader.Input.EntityDepth);
        Assert.False(reader.Read());
        Assert.False(reader.Read());
        Assert.Equal(calls, source.Requests.Count);
        reader.Close();
        reader.Close();
        Assert.Equal(CoreXmlReadState.Closed, reader.ReadState);
        Assert.False(source.IsDisposed);
    }
}
