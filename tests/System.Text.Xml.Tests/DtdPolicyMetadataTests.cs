using System.Text;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using System.Xml;
using Xunit;
using RecordingReader = SystemTextXml.Tests.CandidateReaderTests.RecordingReader;

namespace SystemTextXml.Tests;

public sealed class DtdPolicyMetadataTests
{
    [Theory]
    [InlineData("", false)]
    [InlineData("<!ENTITY % p ''>", false)]
    [InlineData("<!ENTITY % p SYSTEM 'file:///never-open'>", false)]
    [InlineData("<!ENTITY % p ''>%p;", true)]
    [InlineData("<!ENTITY % p ' '>%p;%p;", true)]
    [InlineData("<!ENTITY % p ''><!ENTITY % q '&#37;p;'>%q;", true)]
    [InlineData("<!ENTITY % p ''><!ENTITY % q '&#37;p;'>", false)]
    [InlineData("<!ENTITY % p ''><!ENTITY % q '&#38;#37;p;'>", false)]
    [InlineData("<!ENTITY % p ''><!--%p;--><?pi %p;?>", false)]
    [InlineData("<!NOTATION n SYSTEM '%missing;'><!NOTATION m PUBLIC '%missing;'>", false)]
    [InlineData("<!ENTITY e SYSTEM '%missing;'><!ENTITY f PUBLIC '%missing;' '%other;'>", false)]
    [InlineData("<!ATTLIST r a CDATA '%missing;'>", false)]
    [InlineData("<!ENTITY e '&#37;missing;'><!ATTLIST r a CDATA '&e;'>", false)]
    [InlineData("<!ENTITY % p ''><!ENTITY % p SYSTEM 'file:///never-open'>%p;", true)]
    [InlineData("<!ENTITY p 'general'><!ENTITY % p ''>%p;", true)]
    public void Only_admitted_subset_PE_references_set_the_model_flag(string subset, bool expected)
    {
        foreach (int buffer in new[] { 1, 2, 7, 64 })
        {
            using var source = new RecordingReader(subset, 1);
            using var input = new ParserInput(source, bufferSize: buffer);
            var model = new InternalSubsetReader(input).ReadModel();
            Assert.Equal(expected, model.HasParameterEntityReferences);
            Assert.Equal(ParserInputState.EndOfInput, input.State);
            input.Dispose(); Assert.False(source.IsDisposed);
        }
    }

    [Fact]
    public void Matching_bracket_publication_and_ReadAll_projection_keep_existing_boundaries()
    {
        const string subset = "<!ENTITY % p '<!ENTITY e \"ok\">'>%p;";
        using var source = new StringReader(subset + "]tail");
        using var input = new ParserInput(source, bufferSize: 1);
        var scanner = new InternalSubsetReader(input);
        var model = scanner.ReadModel(stopAtEndBracket: true);
        Assert.True(model.HasParameterEntityReferences); Assert.Equal(']', input.Peek());
        Assert.Equal("ok", model.Entities[("e", false)].Text);
        Assert.True(model.Entities[("e", false)].Origin!.Value.IsFromParameterEntity);
        Assert.Throws<InvalidOperationException>(() => scanner.ReadModel());
        using var other = new ParserInput(new StringReader(subset), bufferSize: 1);
        var projected = new InternalSubsetReader(other).ReadAll();
        Assert.Equal("ok", projected[("e", false)].Text);
        Assert.Equal(ParserInputState.EndOfInput, other.State);
    }

    [Theory]
    [InlineData("%missing;", nameof(ParserErrorCode.MissingPriorParameterEntityBinding))]
    [InlineData("<!ENTITY % p SYSTEM ''>%p;", nameof(ParserErrorCode.ExternalResource))]
    [InlineData("<!ENTITY % p SYSTEM ''><!ENTITY % p ''>%p;", nameof(ParserErrorCode.ExternalResource))]
    [InlineData("<!ENTITY % p '&#37;p;'>%p;", nameof(ParserErrorCode.RecursiveEntity))]
    [InlineData("<!ENTITY % p '  '>%p;", nameof(ParserErrorCode.EntityLimit))]
    [InlineData("<!ENTITY % p ''>%p;<!ENTITY e '&u;'><!ENTITY u SYSTEM '' NDATA n>", nameof(ParserErrorCode.UnparsedEntityInEntityValue))]
    public void Failed_reference_or_publication_never_returns_a_partial_model(string subset, string codeName)
    {
        var code = Enum.Parse<ParserErrorCode>(codeName);
        using var source = new RecordingReader(subset, 1);
        using var input = new ParserInput(source, entityLimit: code == ParserErrorCode.EntityLimit ? 1 : 1024, bufferSize: 1);
        DtdModel? model = null;
        var error = Assert.Throws<ParserFailure>(() => model = new InternalSubsetReader(input).ReadModel());
        Assert.Equal(code, error.Code); Assert.Null(model); Assert.Equal(ParserInputState.Error, input.State);
        int calls = source.Requests.Count;
        Assert.Equal(-1, input.Read());
        Assert.Equal(calls, source.Requests.Count);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Published_metadata_is_a_read_only_snapshot_with_no_budget_or_cursor_effects(bool bytes)
    {
        const string xml = "<?xml version='1.0' standalone='no'?><!DOCTYPE r [<!ENTITY % p '<!ATTLIST r a NMTOKENS \" x  y \">'>%p;]><r/>";
        using var text = new RecordingReader(xml, 1); using var stream = new OneByteStream(Encoding.UTF8.GetBytes(xml));
        using var reader = bytes ? new CandidateXmlReader(stream, allowDtd: true, bufferSize: 1, historicalExperimentalSemantics: true) : new CandidateXmlReader(text, allowDtd: true, bufferSize: 1, historicalExperimentalSemantics: true);
        Assert.Null(reader.Standalone); Assert.Null(reader.Dtd);
        Assert.True(reader.Read()); Assert.False(reader.Standalone);
        Assert.True(reader.Read()); var model = Assert.IsType<DtdModel>(reader.Dtd); Assert.True(model.HasParameterEntityReferences);
        var before = (reader.Input.Location, reader.Input.Budget.DocumentCharacters, reader.Input.Budget.EntityCharacters, reader.NodeType, reader.Value);
        int calls = bytes ? stream.Calls : text.Requests.Count; Assert.True(calls > 0);
        for (int i = 0; i < 10; i++) { Assert.False(reader.Standalone); Assert.True(reader.Dtd!.HasParameterEntityReferences); }
        Assert.Equal(before, (reader.Input.Location, reader.Input.Budget.DocumentCharacters, reader.Input.Budget.EntityCharacters, reader.NodeType, reader.Value));
        Assert.Equal(calls, bytes ? stream.Calls : text.Requests.Count);
        Assert.True(reader.Read()); Assert.Equal("x y", reader.GetAttribute("a"));
        Assert.False(reader.Read()); Assert.Same(model, reader.Dtd);
        reader.Close(); reader.Close(); Assert.Same(model, reader.Dtd); Assert.True(model.HasParameterEntityReferences); Assert.False(reader.Standalone);
        Assert.False(text.IsDisposed); Assert.False(stream.IsDisposed);
    }

    [Theory]
    [InlineData("<r/>", null)]
    [InlineData("<?xml version='1.0'?><r/>", null)]
    [InlineData("<?xml version='1.0' encoding='utf-8'?><r/>", null)]
    [InlineData("<?xml version='1.0' standalone='yes'?><r/>", true)]
    [InlineData("<?xml version=\"1.0\" standalone=\"no\"?><r/>", false)]
    [InlineData("<?xml version='1.0' encoding='UTF-8' standalone='yes' ?><r/>", true)]
    public void Explicit_standalone_is_committed_once_and_retained_after_EOF_and_close(string xml, bool? expected)
    {
        foreach (bool bytes in new[] { false, true })
        foreach (int buffer in new[] { 1, 2, 7, 64 })
        {
            using var text = new RecordingReader(xml, 1); using var stream = new OneByteStream(Encoding.UTF8.GetBytes(xml));
            using var reader = bytes ? new CandidateXmlReader(stream, bufferSize: buffer, historicalExperimentalSemantics: true) : new CandidateXmlReader(text, bufferSize: buffer, historicalExperimentalSemantics: true);
            Assert.Null(reader.Standalone);
            Assert.True(reader.Read()); Assert.Equal(expected, reader.Standalone);
            while (reader.Read()) Assert.Equal(expected, reader.Standalone);
            Assert.Equal(expected, reader.Standalone); Assert.Null(reader.Dtd);
            reader.Close(); reader.Close(); Assert.Equal(expected, reader.Standalone);
            Assert.False(text.IsDisposed); Assert.False(stream.IsDisposed);
        }
    }

    [Theory]
    [InlineData("<?xml version='1.0' standalone='yes'")]
    [InlineData("<?xml version='1.0' standalone='maybe'?><r/>")]
    [InlineData("<?xml version='1.0' standalone='YES'?><r/>")]
    [InlineData("<?xml version='1.0' standalone='yes' standalone='no'?><r/>")]
    [InlineData("<?xml version='1.0' standalone='yes' encoding='utf-8'?><r/>")]
    [InlineData("<?xml standalone='yes' version='1.0'?><r/>")]
    [InlineData(" <?xml version='1.0' standalone='yes'?><r/>")]
    [InlineData("<?xml version='2.0' standalone='yes'?><r/>")]
    [InlineData("<?xml version='1.0' encoding='1bad' standalone='yes'?><r/>")]
    public void Malformed_or_misplaced_declaration_does_not_commit_standalone(string xml)
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new RecordingReader(xml, 1); using var stream = new OneByteStream(Encoding.UTF8.GetBytes(xml));
            using var reader = bytes ? new CandidateXmlReader(stream, bufferSize: 1, historicalExperimentalSemantics: true) : new CandidateXmlReader(text, bufferSize: 1, historicalExperimentalSemantics: true);
            Assert.Throws<ParserFailure>(() => Drain(reader)); Assert.Null(reader.Standalone);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState); int calls = bytes ? stream.Calls : text.Requests.Count;
            Assert.False(reader.Read()); Assert.Equal(calls, bytes ? stream.Calls : text.Requests.Count);
            reader.Close(); Assert.Null(reader.Standalone); Assert.False(text.IsDisposed); Assert.False(stream.IsDisposed);
        }
    }

    [Theory]
    [InlineData("x-not-supported", false, nameof(ParserErrorCode.UnsupportedEncoding))]
    [InlineData("utf-16", false, nameof(ParserErrorCode.InvalidEncoding))]
    [InlineData("iso-8859-1", true, nameof(ParserErrorCode.InvalidEncoding))]
    public void Stream_encoding_selection_must_succeed_before_standalone_commit(string encoding, bool bom, string codeName)
    {
        var code = Enum.Parse<ParserErrorCode>(codeName);
        string xml = "<?xml version='1.0' encoding='" + encoding + "' standalone='yes'?><r/>";
        byte[] data = Encoding.UTF8.GetBytes(xml);
        if (bom) data = Encoding.UTF8.Preamble.ToArray().Concat(data).ToArray();
        using var stream = new OneByteStream(data); using var reader = new CandidateXmlReader(stream, bufferSize: 1, historicalExperimentalSemantics: true);
        var error = Assert.Throws<ParserFailure>(() => reader.Read()); Assert.Equal(code, error.Code); Assert.Null(reader.Standalone);
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState); int calls = stream.Calls; Assert.False(reader.Read()); Assert.Equal(calls, stream.Calls);
        reader.Close(); Assert.False(stream.IsDisposed);
        using var text = new StringReader(xml); using var decoded = new CandidateXmlReader(text, bufferSize: 1, historicalExperimentalSemantics: true);
        Assert.True(decoded.Read()); Assert.True(decoded.Standalone); // TextReader encoding metadata is syntax-only.
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Committed_metadata_describes_parsed_parts_not_a_successful_document(bool completeDoctype)
    {
        string xml = "<?xml version='1.0' standalone='yes'?><!DOCTYPE r [<!ENTITY % p ''>%p;]" + (completeDoctype ? "><r></wrong>" : "");
        using var text = new RecordingReader(xml, 1); using var reader = new CandidateXmlReader(text, allowDtd: true, bufferSize: 1, historicalExperimentalSemantics: true);
        Assert.True(reader.Read()); Assert.True(reader.Standalone);
        var error = Assert.Throws<ParserFailure>(() => Drain(reader));
        Assert.Equal(completeDoctype ? ParserErrorCode.MalformedDocument : ParserErrorCode.TruncatedToken, error.Code);
        Assert.True(reader.Standalone); Assert.Equal(completeDoctype, reader.Dtd is not null); Assert.Null(error.UnresolvedReference);
        var published = reader.Dtd; Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        reader.Close(); Assert.Same(published, reader.Dtd); Assert.True(reader.Standalone);
        if (completeDoctype)
        {
            // Separate non-yes counterpart retains committed-DTD/later-body-fault coverage; original input stays above.
            using var other = new CandidateXmlReader(new StringReader(xml.Replace("standalone='yes'", "standalone='no'", StringComparison.Ordinal)), true, bufferSize: 1, historicalExperimentalSemantics: true);
            Assert.Equal(ParserErrorCode.MalformedDocument, Assert.Throws<ParserFailure>(() => Drain(other)).Code);
            var model = Assert.IsType<DtdModel>(other.Dtd); Assert.True(model.HasParameterEntityReferences);
            other.Close(); Assert.Same(model, other.Dtd); Assert.False(other.Standalone);
        }
    }

    [Theory]
    [InlineData("<!DOCTYPE r><r/>", false)]
    [InlineData("<!DOCTYPE r []><r/>", false)]
    [InlineData("<!DOCTYPE r [<!ENTITY % p ''>]><r/>", false)]
    [InlineData("<!DOCTYPE r [<!ENTITY % p ''>%p;]><r>%p;</r>", true)]
    public void Document_reader_propagates_the_subset_flag_including_no_subset_fallback(string xml, bool expected)
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new StringReader(xml); using var stream = new OneByteStream(Encoding.UTF8.GetBytes(xml));
            using var reader = bytes ? new CandidateXmlReader(stream, allowDtd: true, bufferSize: 1, historicalExperimentalSemantics: true) : new CandidateXmlReader(text, allowDtd: true, bufferSize: 1, historicalExperimentalSemantics: true);
            Drain(reader); Assert.Equal(expected, reader.Dtd!.HasParameterEntityReferences);
        }
    }

    [Theory]
    [InlineData(null)] [InlineData("yes")] [InlineData("no")]
    public void Metadata_does_not_relax_missing_entities_in_content_attributes_or_defaults(string? standalone)
    {
        string declaration = standalone is null ? "" : "<?xml version='1.0' standalone='" + standalone + "'?>";
        foreach (string context in new[] { "content", "attribute", "default" })
        foreach (bool precedingPe in new[] { false, true })
        {
            string xml = declaration + "<!DOCTYPE r [" + (precedingPe ? "<!ENTITY % p ''>%p;" : "") + (string.Equals(context, "default", StringComparison.Ordinal) ? "<!ATTLIST r a CDATA '&missing;'>" : "") + "]>" +
                (string.Equals(context, "attribute", StringComparison.Ordinal) ? "<r a='&missing;'/>" : string.Equals(context, "content", StringComparison.Ordinal) ? "<r>&missing;</r>" : "<r/>");
            using var source = new StringReader(xml); using var reader = new CandidateXmlReader(source, allowDtd: true, bufferSize: 1, historicalExperimentalSemantics: true);
            // Keep the historical test identity and all strict controls; preceding-PE non-yes is now supported.
            if (precedingPe && !string.Equals(standalone, "yes", StringComparison.Ordinal))
            {
                var references = new List<UnresolvedEntityReference>();
                while (reader.Read())
                {
                    if (reader.NodeType == CoreXmlNodeType.EntityReference) references.Add(reader.UnresolvedReference!);
                    if (reader.NodeType != CoreXmlNodeType.Element || !reader.MoveToAttribute("a")) continue;
                    while (reader.ReadAttributeValue()) if (reader.NodeType == CoreXmlNodeType.EntityReference) references.Add(reader.UnresolvedReference!);
                    Assert.True(reader.MoveToElement());
                }
                var reference = Assert.Single(references); Assert.Equal("missing", reference.Name);
                Assert.Equal(context switch { "content" => EntityReferenceContext.Content, "attribute" => EntityReferenceContext.AttributeValue,
                    _ => EntityReferenceContext.AttributeDefault }, reference.Context);
                Assert.True(reference.HasParameterEntityReferences); Assert.False(reference.IsInParameterEntity);
                Assert.Equal(xml.IndexOf("&missing;", StringComparison.Ordinal) + 1, reference.Location.Column);
                // #417 charges 1 + "a".Length + "&missing;".Length (11) when the default attribute is materialized.
                Assert.Equal(string.Equals(context, "default", StringComparison.Ordinal) ? 1 + "a".Length + "&missing;".Length : 0, reader.Input.Budget.EntityCharacters); Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
                Assert.Equal(standalone is null ? (bool?)null : false, reader.Standalone); Assert.False(reader.Read());
                continue;
            }
            var error = Assert.Throws<ParserFailure>(() => Drain(reader));
            Assert.Equal(ParserErrorCode.MalformedSubset, error.Code);
            Assert.Contains(string.Equals(context, "content", StringComparison.Ordinal) ? "Undefined content entity 'missing'" : "Undefined attribute-value entity 'missing'", error.Message);
            Assert.Equal(string.Equals(context, "default", StringComparison.Ordinal), reader.Dtd is null);
            var occurrence = Assert.IsType<UnresolvedEntityReference>(error.UnresolvedReference);
            Assert.Equal(precedingPe, occurrence.HasParameterEntityReferences);
            Assert.Equal(xml.IndexOf("&missing;", StringComparison.Ordinal) + 1, error.LinePosition);
            Assert.Equal(standalone is null ? (bool?)null : string.Equals(standalone, "yes", StringComparison.Ordinal), reader.Standalone);
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.False(reader.Read());
        }
    }

    [Theory]
    [InlineData("Content")]
    [InlineData("AttributeValue")]
    public void Standalone_yes_with_PE_references_rejects_the_DTD_profile_before_publication(string context)
    {
        string body = string.Equals(context, "Content", StringComparison.Ordinal) ? "<r>&missing;</r>" : "<r a='&missing;'/>";
        // Historical test identity: retain nonempty exclusion and the original empty input's now-strict lookup.
        foreach (string replacement in new[] { "", " " })
        {
            string xml = "<?xml version='1.0' standalone='yes'?><!DOCTYPE r [<!ENTITY % p '" + replacement + "'>%p;]>" + body;
            using var reader = new CandidateXmlReader(new StringReader(xml), allowDtd: true, bufferSize: 1, historicalExperimentalSemantics: true);
            var error = Assert.Throws<ParserFailure>(() => Drain(reader));
            Assert.Equal(replacement.Length == 0 ? ParserErrorCode.MalformedSubset : ParserErrorCode.UnsupportedDtdProfile, error.Code);
            Assert.Equal(replacement.Length != 0, error.UnresolvedReference is null); Assert.Equal(replacement.Length != 0, reader.Dtd is null);
            Assert.Equal(1, error.LineNumber);
            Assert.Equal(xml.IndexOf(replacement.Length == 0 ? "&missing;" : "<!ENTITY % p", StringComparison.Ordinal) + 1, error.LinePosition);
        }
    }

    [Fact]
    public void Exact_shared_document_and_PE_quotas_are_unchanged()
    {
        const string replacement = " "; const string subset = "<!ENTITY % p ' '>%p;";
        using var source = new StringReader(subset); using var exact = new ParserInput(source, documentLimit: subset.Length + replacement.Length, entityLimit: 1, bufferSize: 1);
        Assert.True(new InternalSubsetReader(exact).ReadModel().HasParameterEntityReferences);
        Assert.Equal(subset.Length + 1, exact.Budget.DocumentCharacters); Assert.Equal(1, exact.Budget.EntityCharacters);
        using var shortSource = new StringReader(subset); using var shortInput = new ParserInput(shortSource, documentLimit: subset.Length, entityLimit: 1, bufferSize: 1);
        var error = Assert.Throws<ParserFailure>(() => new InternalSubsetReader(shortInput).ReadModel()); Assert.Equal(ParserErrorCode.DocumentLimit, error.Code);
    }

    [Fact]
    public void Later_source_exception_identity_does_not_erase_committed_standalone()
    {
        foreach (bool pe in new[] { false, true })
        {
            string xml = "<?xml version='1.0' standalone='yes'?>" + (pe ? "<!DOCTYPE r [<!ENTITY % p ''>%p;]>" : "") + "<r/>";
            using var source = new RecordingReader(xml, 1);
            using var reader = new CandidateXmlReader(source, allowDtd: true, bufferSize: 1, historicalExperimentalSemantics: true);
            Assert.True(reader.Read()); if (pe) Assert.True(reader.Read());
            var expected = new IOException("source failure"); source.BeforeRead = () => throw expected;
            Assert.Same(expected, Assert.Throws<IOException>(() => reader.Read())); Assert.True(reader.Standalone);
            Assert.Equal(pe, reader.Dtd is not null);
            int calls = source.Requests.Count; var cursor = reader.Input.Location;
            Assert.Equal(CoreXmlReadState.Error, reader.ReadState); Assert.False(reader.Read()); reader.Close();
            Assert.Equal(calls, source.Requests.Count); Assert.Equal(cursor, reader.Input.Location); Assert.False(source.IsDisposed);
        }
    }

    [Fact]
    public void Standalone_empty_parameter_bindings_admit_only_the_closed_profile()
    {
        const string declaration = "<?xml version='1.0' standalone='yes'?>";
        const string empty = "<!ENTITY % p ''>%p;";
        string xml = Document(empty + "<!ENTITY % q ''>%q;%p;<!ENTITY g 'T'>" +
            "<!ELEMENT r (#PCDATA)><!ATTLIST r xmlns:p CDATA 'urn:p' xml:lang CDATA 'en' xml:space (default|preserve) 'preserve' p:a NMTOKENS ' x &g; y '>", "<r b='&g;'>&g;</r>");
        using (var oracle = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null }))
        {
            while (oracle.Read()) if (oracle.NodeType == XmlNodeType.Element)
            {
                Assert.Equal("T", oracle.GetAttribute("b")); Assert.Equal("x T y", oracle.GetAttribute("a", "urn:p"));
                Assert.Equal("en", oracle.XmlLang); Assert.Equal(XmlSpace.Preserve, oracle.XmlSpace);
            }
        }
        Check(xml, reader =>
        {
            Assert.True(reader.Read()); Assert.True(reader.Standalone);
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.DocumentType, reader.NodeType);
            var model = Assert.IsType<DtdModel>(reader.Dtd); Assert.True(model.HasParameterEntityReferences);
            Assert.All(model.Entities.Values, e => Assert.False(e.Origin!.Value.IsExternalMarkupDeclaration));
            Assert.All(model.Attributes.Values, a => Assert.False(a.Origin.IsExternalMarkupDeclaration));
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
            Assert.Equal("T", reader.GetAttribute("b")); Assert.Equal("x T y", reader.GetAttribute("a", "urn:p"));
            Assert.Equal("urn:p", reader.LookupNamespace("p")); Assert.Equal("en", reader.XmlLang); Assert.Equal(CoreXmlSpace.Preserve, reader.XmlSpace);
            Assert.True(reader.MoveToAttribute("p:a")); Assert.True(reader.IsDefault);
            Assert.True(reader.ReadAttributeValue()); Assert.Equal(CoreXmlNodeType.Text, reader.NodeType); Assert.Equal("x T y", reader.Value);
            Assert.False(reader.ReadAttributeValue()); Assert.True(reader.MoveToElement());
            Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.Text, reader.NodeType); Assert.Equal("T", reader.Value);
            Drain(reader); Assert.Same(model, reader.Dtd); Assert.Equal(0, reader.Input.EntityDepth);
            // #417 adds 51 for the 4 materialized default attributes (xmlns:p [13] + xml:lang [11] + xml:space [18] + p:a [9]).
            Assert.Equal(3 + 51, reader.Input.Budget.EntityCharacters); Assert.Equal(xml.Length + 3 + 51, reader.Input.Budget.DocumentCharacters);
        });
        foreach (string losing in new[] { "<!ENTITY % p 'never expanded'>", "<!ENTITY % p SYSTEM 'urn:never-open'>" })
            Check(Document("<!ENTITY % p ''>" + losing + "%p;%p;"), reader =>
            {
                Drain(reader); Assert.True(reader.Dtd!.HasParameterEntityReferences);
                Assert.Equal("", reader.Dtd.Entities[("p", true)].Text); Assert.False(reader.Dtd.Entities[("p", true)].IsExternal);
                Assert.Equal(0, reader.Input.Budget.EntityCharacters);
            }, entityLimit: 1);
        Check(Document("<!ENTITY % p 'unused'><!ENTITY % q SYSTEM 'urn:never-open'>"), reader =>
        { Drain(reader); Assert.False(reader.Dtd!.HasParameterEntityReferences); }); // No admitted history: unchanged.
        foreach (string subset in new[] {
            "<!ENTITY % p ' '>%p;", "<!ENTITY % p '<!--quiet-->'>%p;", "<!ENTITY % p ' '><!ENTITY % p ''>%p;",
            empty + "<!ENTITY % q 'unused'>", empty + "<!ENTITY % q ' '>", empty + "<!ENTITY % q SYSTEM ''>" })
            Check(Document(subset), reader =>
            {
                var error = Assert.Throws<ParserFailure>(() => Drain(reader)); Assert.Equal(ParserErrorCode.UnsupportedDtdProfile, error.Code);
                Assert.Null(error.UnresolvedReference); Assert.Null(reader.Dtd);
                string binding = subset.StartsWith(empty, StringComparison.Ordinal) ? "<!ENTITY % q" : "<!ENTITY % p";
                Assert.Equal(Document(subset).IndexOf(binding, StringComparison.Ordinal) + 1, error.LinePosition);
            });
        foreach (var (subset, code) in new[] {
            ("<!ENTITY % p SYSTEM ''><!ENTITY % p ''>%p;", ParserErrorCode.ExternalResource),
            ("<!ENTITY % p '&#37;p;'>%p;", ParserErrorCode.RecursiveEntity),
            ("<!ENTITY % p ''><!ENTITY e '%p;'>%p;", ParserErrorCode.MalformedSubset),
            ("<!ENTITY % p ''><!ELEMENT r (%p;)>%p;", ParserErrorCode.MalformedSubset),
            ("<!ENTITY % p ''><!ATTLIST r a CDATA %p;>%p;", ParserErrorCode.MalformedSubset),
            ("<!ENTITY % p ''><!ENTITY % p '&u;'><!ENTITY u SYSTEM '' NDATA n>%p;", ParserErrorCode.UnparsedEntityInEntityValue),
            ("<!ENTITY % p ''><!ENTITY % p '&#0;'>%p;", ParserErrorCode.MalformedSubset) })
            Check(Document(subset), reader =>
            { Assert.Equal(code, Assert.Throws<ParserFailure>(() => Drain(reader)).Code); Assert.Null(reader.Dtd); });
        foreach (var (definition, code) in new[] { ("<!ENTITY e SYSTEM 'urn:never-open'>", ParserErrorCode.ExternalResource),
            ("<!ENTITY e SYSTEM '' NDATA n>", ParserErrorCode.UnparsedEntityReference), ("<!ENTITY e '&e;'>", ParserErrorCode.RecursiveEntity) })
            Check(Document(empty + definition, "<r>&e;</r>"), reader =>
            { Assert.Equal(code, Assert.Throws<ParserFailure>(() => Drain(reader)).Code); Assert.True(reader.Dtd!.HasParameterEntityReferences); });
        Check(Document("<!ENTITY % p '  '>%p;"), reader =>
        { Assert.Equal(ParserErrorCode.EntityLimit, Assert.Throws<ParserFailure>(() => Drain(reader)).Code); Assert.Equal(0, reader.Input.Budget.EntityCharacters); }, entityLimit: 1);
        Check(Document("<!ENTITY % p ''><!ENTITY % q '&#37;p;'>%q;"), reader =>
        { Assert.Equal(ParserErrorCode.EntityNestingLimit, Assert.Throws<ParserFailure>(() => Drain(reader)).Code); Assert.Equal(3, reader.Input.Budget.EntityCharacters); }, entityDepthLimit: 1);
        string simple = Document(empty);
        Check(simple, reader => { Drain(reader); Assert.Equal(simple.Length, reader.Input.Budget.DocumentCharacters); Assert.Equal(0, reader.Input.Budget.EntityCharacters); }, documentLimit: simple.Length, entityLimit: 1);
        string unread = simple + "<!--" + new string('x', 8192) + "-->";
        Check(unread, reader =>
        {
            Assert.Equal(ParserErrorCode.DocumentLimit, Assert.Throws<ParserFailure>(() => Drain(reader)).Code);
            Assert.NotNull(reader.Dtd); Assert.Equal(simple.Length - 1, reader.Input.Budget.DocumentCharacters); Assert.Equal(0, reader.Input.Budget.EntityCharacters);
        }, documentLimit: simple.Length - 1);
        Check(unread, reader => { Assert.True(reader.Read()); Assert.True(reader.Read()); Assert.NotNull(reader.Dtd); }, earlyClose: true);

        string Document(string subset, string body = "<r/>") => declaration + "<!DOCTYPE r [" + subset + "]>" + body;
        void Check(string input, Action<CandidateXmlReader> check, long documentLimit = 16 * 1024 * 1024, long entityLimit = 1024, int entityDepthLimit = 64, bool earlyClose = false)
        {
            foreach (int buffer in new[] { 1, 7, 64 })
            foreach (bool bytes in new[] { false, true })
            {
                using var text = new RecordingReader(input, 1); using var stream = new OneByteStream(Encoding.UTF8.GetBytes(input));
                using var reader = bytes ? new CandidateXmlReader(stream, true, documentLimit, entityLimit, entityDepthLimit: entityDepthLimit, bufferSize: buffer, historicalExperimentalSemantics: true)
                    : new CandidateXmlReader(text, true, documentLimit, entityLimit, entityDepthLimit: entityDepthLimit, bufferSize: buffer, historicalExperimentalSemantics: true);
                check(reader); Assert.True(reader.Standalone);
                int calls = bytes ? stream.Calls : text.Requests.Count; long position = stream.Position;
                var before = (reader.Input.Location, reader.Input.EntityDepth, reader.Input.Budget.DocumentCharacters, reader.Input.Budget.EntityCharacters);
                var model = reader.Dtd;
                if (earlyClose || documentLimit < input.Length)
                {
                    if (bytes) Assert.True(position < stream.Length); else Assert.True(text.Supplied < input.Length);
                }
                if (earlyClose)
                {
                    Assert.Equal(CoreXmlReadState.Interactive, reader.ReadState); reader.Close();
                }
                else Assert.True(reader.ReadState is CoreXmlReadState.EndOfFile or CoreXmlReadState.Error);
                for (int i = 0; i < 4; i++) Assert.False(reader.Read()); reader.Close(); reader.Close();
                Assert.Equal(calls, bytes ? stream.Calls : text.Requests.Count); Assert.Equal(position, stream.Position);
                Assert.Equal(before, (reader.Input.Location, reader.Input.EntityDepth, reader.Input.Budget.DocumentCharacters, reader.Input.Budget.EntityCharacters));
                Assert.Same(model, reader.Dtd); Assert.False(text.IsDisposed); Assert.False(stream.IsDisposed);
            }
        }
    }

    private static void Drain(CandidateXmlReader reader) { while (reader.Read()) { } }
    private sealed class OneByteStream(byte[] bytes) : MemoryStream(bytes)
    {
        internal int Calls { get; private set; }
        internal bool IsDisposed { get; private set; }
        public override int Read(byte[] buffer, int offset, int count) { Calls++; return base.Read(buffer, offset, Math.Min(count, 1)); }
        protected override void Dispose(bool disposing) { IsDisposed = true; base.Dispose(disposing); }
    }
}
