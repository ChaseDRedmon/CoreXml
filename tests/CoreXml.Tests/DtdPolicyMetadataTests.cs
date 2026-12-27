using System.Text;
using CoreXml.Internal.Reader;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class DtdPolicyMetadataTests
{
    [TestCase("",false)]
    [TestCase("<!ENTITY % p ''>",false)]
    [TestCase("<!ENTITY % p SYSTEM 'file:///never-open'>",false)]
    [TestCase("<!ENTITY % p ''>%p;",true)]
    [TestCase("<!ENTITY % p ' '>%p;%p;",true)]
    [TestCase("<!ENTITY % p ''><!ENTITY % q '&#37;p;'>%q;",true)]
    [TestCase("<!ENTITY % p ''><!ENTITY % q '&#37;p;'>",false)]
    [TestCase("<!ENTITY % p ''><!ENTITY % q '&#38;#37;p;'>",false)]
    [TestCase("<!ENTITY % p ''><!--%p;--><?pi %p;?>",false)]
    [TestCase("<!NOTATION n SYSTEM '%missing;'><!NOTATION m PUBLIC '%missing;'>",false)]
    [TestCase("<!ENTITY e SYSTEM '%missing;'><!ENTITY f PUBLIC '%missing;' '%other;'>",false)]
    [TestCase("<!ATTLIST r a CDATA '%missing;'>",false)]
    [TestCase("<!ENTITY e '&#37;missing;'><!ATTLIST r a CDATA '&e;'>",false)]
    [TestCase("<!ENTITY % p ''><!ENTITY % p SYSTEM 'file:///never-open'>%p;",true)]
    [TestCase("<!ENTITY p 'general'><!ENTITY % p ''>%p;",true)]
    public void Only_admitted_subset_PE_references_set_the_model_flag(string subset, bool expected)
    {
        foreach (int buffer in new[] { 1, 2, 7, 64 })
        {
            using var source = new RecordingReader(subset, 1);
            using var input = new Utf16ParserInput(source, bufferSize: buffer);
            var model = new InternalSubsetReader(input).ReadModel();
            model.HasParameterEntityReferences.ShouldBe(expected);
            input.State.ShouldBe(ParserInputState.EndOfInput);
            input.Dispose(); source.IsDisposed.ShouldBeFalse();
        }
    }

    [Test]
    public void Matching_bracket_publication_and_ReadAll_projection_keep_existing_boundaries()
    {
        const string subset = "<!ENTITY % p '<!ENTITY e \"ok\">'>%p;";
        using var source = new StringReader(subset + "]tail");
        using var input = new Utf16ParserInput(source, bufferSize: 1);
        var scanner = new InternalSubsetReader(input);
        var model = scanner.ReadModel(stopAtEndBracket: true);
        model.HasParameterEntityReferences.ShouldBeTrue(); input.Peek().ShouldBe(']');
        model.Entities[("e", false)].Text.ShouldBe("ok");
        model.Entities[("e", false)].Origin!.Value.IsFromParameterEntity.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => scanner.ReadModel());
        using var other = new Utf16ParserInput(new StringReader(subset), bufferSize: 1);
        var projected = new InternalSubsetReader(other).ReadAll();
        projected[("e", false)].Text.ShouldBe("ok");
        other.State.ShouldBe(ParserInputState.EndOfInput);
    }
    [TestCase("%missing;",nameof(ParserErrorCode.MissingPriorParameterEntityBinding))]
    [TestCase("<!ENTITY % p SYSTEM ''>%p;",nameof(ParserErrorCode.ExternalResource))]
    [TestCase("<!ENTITY % p SYSTEM ''><!ENTITY % p ''>%p;",nameof(ParserErrorCode.ExternalResource))]
    [TestCase("<!ENTITY % p '&#37;p;'>%p;",nameof(ParserErrorCode.RecursiveEntity))]
    [TestCase("<!ENTITY % p '  '>%p;",nameof(ParserErrorCode.EntityLimit))]
    [TestCase("<!ENTITY % p ''>%p;<!ENTITY e '&u;'><!ENTITY u SYSTEM '' NDATA n>",nameof(ParserErrorCode.UnparsedEntityInEntityValue))]
    public void Failed_reference_or_publication_never_returns_a_partial_model(string subset, string codeName)
    {
        var code = Enum.Parse<ParserErrorCode>(codeName);
        using var source = new RecordingReader(subset, 1);
        using var input = new Utf16ParserInput(source, entityLimit: code == ParserErrorCode.EntityLimit ? 1 : 1024, bufferSize: 1);
        DtdModel? model = null;
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => model = new InternalSubsetReader(input).ReadModel());
        error.Code.ShouldBe(code); model.ShouldBeNull(); input.State.ShouldBe(ParserInputState.Error);
        int calls = source.Requests.Count;
        input.Read().ShouldBe(-1);
        source.Requests.Count.ShouldBe(calls);
    }
    [TestCase(false)] [TestCase(true)]
    public void Published_metadata_is_a_read_only_snapshot_with_no_budget_or_cursor_effects(bool bytes)
    {
        const string xml = "<?xml version='1.0' standalone='no'?><!DOCTYPE r [<!ENTITY % p '<!ATTLIST r a NMTOKENS \" x  y \">'>%p;]><r/>";
        using var text = new RecordingReader(xml, 1); using var stream = new OneByteStream(Encoding.UTF8.GetBytes(xml));
        using var reader = bytes ? new Utf16ConformanceXmlReader(stream, allowDtd: true, bufferSize: 1, historicalExperimentalSemantics: true) : new Utf16ConformanceXmlReader(text, allowDtd: true, bufferSize: 1, historicalExperimentalSemantics: true);
        reader.Standalone.ShouldBeNull(); reader.Dtd.ShouldBeNull();
        reader.Read().ShouldBeTrue(); reader.Standalone.ShouldBe(false);
        reader.Read().ShouldBeTrue(); var model = reader.Dtd.ShouldBeOfType<DtdModel>(); model.HasParameterEntityReferences.ShouldBeTrue();
        var before = (reader.Input.Location, reader.Input.Budget.DocumentCharacters, reader.Input.Budget.EntityCharacters, reader.NodeType, reader.Value);
        int calls = bytes ? stream.Calls : text.Requests.Count; (calls > 0).ShouldBeTrue();
        for (int i = 0; i < 10; i++) { reader.Standalone.ShouldBe(false); reader.Dtd!.HasParameterEntityReferences.ShouldBeTrue(); }
        ((reader.Input.Location, reader.Input.Budget.DocumentCharacters, reader.Input.Budget.EntityCharacters, reader.NodeType, reader.Value)).ShouldBe(before);
        (bytes ? stream.Calls : text.Requests.Count).ShouldBe(calls);
        reader.Read().ShouldBeTrue(); reader.GetAttribute("a").ShouldBe("x y");
        reader.Read().ShouldBeFalse(); reader.Dtd.ShouldBeSameAs(model);
        reader.Close(); reader.Close(); reader.Dtd.ShouldBeSameAs(model); model.HasParameterEntityReferences.ShouldBeTrue(); reader.Standalone.ShouldBe(false);
        text.IsDisposed.ShouldBeFalse(); stream.IsDisposed.ShouldBeFalse();
    }
    [TestCase("<r/>",null)]
    [TestCase("<?xml version='1.0'?><r/>",null)]
    [TestCase("<?xml version='1.0' encoding='utf-8'?><r/>",null)]
    [TestCase("<?xml version='1.0' standalone='yes'?><r/>",true)]
    [TestCase("<?xml version=\"1.0\" standalone=\"no\"?><r/>",false)]
    [TestCase("<?xml version='1.0' encoding='UTF-8' standalone='yes' ?><r/>",true)]
    public void Explicit_standalone_is_committed_once_and_retained_after_EOF_and_close(string xml, bool? expected)
    {
        foreach (bool bytes in new[] { false, true })
        foreach (int buffer in new[] { 1, 2, 7, 64 })
        {
            using var text = new RecordingReader(xml, 1); using var stream = new OneByteStream(Encoding.UTF8.GetBytes(xml));
            using var reader = bytes ? new Utf16ConformanceXmlReader(stream, bufferSize: buffer, historicalExperimentalSemantics: true) : new Utf16ConformanceXmlReader(text, bufferSize: buffer, historicalExperimentalSemantics: true);
            reader.Standalone.ShouldBeNull();
            reader.Read().ShouldBeTrue(); reader.Standalone.ShouldBe(expected);
            while (reader.Read()) reader.Standalone.ShouldBe(expected);
            reader.Standalone.ShouldBe(expected); reader.Dtd.ShouldBeNull();
            reader.Close(); reader.Close(); reader.Standalone.ShouldBe(expected);
            text.IsDisposed.ShouldBeFalse(); stream.IsDisposed.ShouldBeFalse();
        }
    }
    [TestCase("<?xml version='1.0' standalone='yes'")]
    [TestCase("<?xml version='1.0' standalone='maybe'?><r/>")]
    [TestCase("<?xml version='1.0' standalone='YES'?><r/>")]
    [TestCase("<?xml version='1.0' standalone='yes' standalone='no'?><r/>")]
    [TestCase("<?xml version='1.0' standalone='yes' encoding='utf-8'?><r/>")]
    [TestCase("<?xml standalone='yes' version='1.0'?><r/>")]
    [TestCase(" <?xml version='1.0' standalone='yes'?><r/>")]
    [TestCase("<?xml version='2.0' standalone='yes'?><r/>")]
    [TestCase("<?xml version='1.0' encoding='1bad' standalone='yes'?><r/>")]
    public void Malformed_or_misplaced_declaration_does_not_commit_standalone(string xml)
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new RecordingReader(xml, 1); using var stream = new OneByteStream(Encoding.UTF8.GetBytes(xml));
            using var reader = bytes ? new Utf16ConformanceXmlReader(stream, bufferSize: 1, historicalExperimentalSemantics: true) : new Utf16ConformanceXmlReader(text, bufferSize: 1, historicalExperimentalSemantics: true);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)); reader.Standalone.ShouldBeNull();
            reader.ReadState.ShouldBe(CoreXmlReadState.Error); int calls = bytes ? stream.Calls : text.Requests.Count;
            reader.Read().ShouldBeFalse(); (bytes ? stream.Calls : text.Requests.Count).ShouldBe(calls);
            reader.Close(); reader.Standalone.ShouldBeNull(); text.IsDisposed.ShouldBeFalse(); stream.IsDisposed.ShouldBeFalse();
        }
    }
    [TestCase("x-not-supported",false,nameof(ParserErrorCode.UnsupportedEncoding))]
    [TestCase("utf-16",false,nameof(ParserErrorCode.InvalidEncoding))]
    [TestCase("iso-8859-1",true,nameof(ParserErrorCode.InvalidEncoding))]
    public void Stream_encoding_selection_must_succeed_before_standalone_commit(string encoding, bool bom, string codeName)
    {
        var code = Enum.Parse<ParserErrorCode>(codeName);
        string xml = "<?xml version='1.0' encoding='" + encoding + "' standalone='yes'?><r/>";
        byte[] data = Encoding.UTF8.GetBytes(xml);
        if (bom) data = Encoding.UTF8.Preamble.ToArray().Concat(data).ToArray();
        using var stream = new OneByteStream(data); using var reader = new Utf16ConformanceXmlReader(stream, bufferSize: 1, historicalExperimentalSemantics: true);
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read()); error.Code.ShouldBe(code); reader.Standalone.ShouldBeNull();
        reader.ReadState.ShouldBe(CoreXmlReadState.Error); int calls = stream.Calls; reader.Read().ShouldBeFalse(); stream.Calls.ShouldBe(calls);
        reader.Close(); stream.IsDisposed.ShouldBeFalse();
        using var text = new StringReader(xml); using var decoded = new Utf16ConformanceXmlReader(text, bufferSize: 1, historicalExperimentalSemantics: true);
        decoded.Read().ShouldBeTrue(); decoded.Standalone.ShouldBe(true); // TextReader encoding metadata is syntax-only.
    }
    [TestCase(false)] [TestCase(true)]
    public void Committed_metadata_describes_parsed_parts_not_a_successful_document(bool completeDoctype)
    {
        string xml = "<?xml version='1.0' standalone='yes'?><!DOCTYPE r [<!ENTITY % p ''>%p;]" + (completeDoctype ? "><r></wrong>" : "");
        using var text = new RecordingReader(xml, 1); using var reader = new Utf16ConformanceXmlReader(text, allowDtd: true, bufferSize: 1, historicalExperimentalSemantics: true);
        reader.Read().ShouldBeTrue(); reader.Standalone.ShouldBe(true);
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader));
        error.Code.ShouldBe(completeDoctype ? ParserErrorCode.MalformedDocument : ParserErrorCode.TruncatedToken);
        reader.Standalone.ShouldBe(true); (reader.Dtd is not null).ShouldBe(completeDoctype); error.UnresolvedReference.ShouldBeNull();
        var published = reader.Dtd; reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        reader.Close(); reader.Dtd.ShouldBeSameAs(published); reader.Standalone.ShouldBe(true);
        if (completeDoctype)
        {
            // Separate non-yes counterpart retains committed-DTD/later-body-fault coverage; original input stays above.
            using var other = new Utf16ConformanceXmlReader(new StringReader(xml.Replace("standalone='yes'", "standalone='no'", StringComparison.Ordinal)), true, bufferSize: 1, historicalExperimentalSemantics: true);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(other)).Code.ShouldBe(ParserErrorCode.MalformedDocument);
            var model = other.Dtd.ShouldBeOfType<DtdModel>(); model.HasParameterEntityReferences.ShouldBeTrue();
            other.Close(); other.Dtd.ShouldBeSameAs(model); other.Standalone.ShouldBe(false);
        }
    }
    [TestCase("<!DOCTYPE r><r/>",false)]
    [TestCase("<!DOCTYPE r []><r/>",false)]
    [TestCase("<!DOCTYPE r [<!ENTITY % p ''>]><r/>",false)]
    [TestCase("<!DOCTYPE r [<!ENTITY % p ''>%p;]><r>%p;</r>",true)]
    public void Document_reader_propagates_the_subset_flag_including_no_subset_fallback(string xml, bool expected)
    {
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new StringReader(xml); using var stream = new OneByteStream(Encoding.UTF8.GetBytes(xml));
            using var reader = bytes ? new Utf16ConformanceXmlReader(stream, allowDtd: true, bufferSize: 1, historicalExperimentalSemantics: true) : new Utf16ConformanceXmlReader(text, allowDtd: true, bufferSize: 1, historicalExperimentalSemantics: true);
            Drain(reader); reader.Dtd!.HasParameterEntityReferences.ShouldBe(expected);
        }
    }
    [TestCase(null)] [TestCase("yes")] [TestCase("no")]
    public void Metadata_does_not_relax_missing_entities_in_content_attributes_or_defaults(string? standalone)
    {
        string declaration = standalone is null ? "" : "<?xml version='1.0' standalone='" + standalone + "'?>";
        foreach (string context in new[] { "content", "attribute", "default" })
        foreach (bool precedingPe in new[] { false, true })
        {
            string xml = declaration + "<!DOCTYPE r [" + (precedingPe ? "<!ENTITY % p ''>%p;" : "") + (string.Equals(context, "default", StringComparison.Ordinal) ? "<!ATTLIST r a CDATA '&missing;'>" : "") + "]>" +
                (string.Equals(context, "attribute", StringComparison.Ordinal) ? "<r a='&missing;'/>" : string.Equals(context, "content", StringComparison.Ordinal) ? "<r>&missing;</r>" : "<r/>");
            using var source = new StringReader(xml); using var reader = new Utf16ConformanceXmlReader(source, allowDtd: true, bufferSize: 1, historicalExperimentalSemantics: true);
            // Keep the historical test identity and all strict controls; preceding-PE non-yes is now supported.
            if (precedingPe && !string.Equals(standalone, "yes", StringComparison.Ordinal))
            {
                var references = new List<UnresolvedEntityReference>();
                while (reader.Read())
                {
                    if (reader.NodeType == CoreXmlNodeType.EntityReference) references.Add(reader.UnresolvedReference!);
                    if (reader.NodeType != CoreXmlNodeType.Element || !reader.MoveToAttribute("a")) continue;
                    while (reader.ReadAttributeValue()) if (reader.NodeType == CoreXmlNodeType.EntityReference) references.Add(reader.UnresolvedReference!);
                    reader.MoveToElement().ShouldBeTrue();
                }
                var reference = references.ShouldHaveSingleItem(); reference.Name.ShouldBe("missing");
                reference.Context.ShouldBe(context switch { "content" => EntityReferenceContext.Content, "attribute" => EntityReferenceContext.AttributeValue,
                    _ => EntityReferenceContext.AttributeDefault });
                reference.HasParameterEntityReferences.ShouldBeTrue(); reference.IsInParameterEntity.ShouldBeFalse();
                reference.Location.Column.ShouldBe(xml.IndexOf("&missing;", StringComparison.Ordinal) + 1);
                // #417 charges 1 + "a".Length + "&missing;".Length (11) when the default attribute is materialized.
                reader.Input.Budget.EntityCharacters.ShouldBe(string.Equals(context, "default", StringComparison.Ordinal) ? 1 + "a".Length + "&missing;".Length : 0); reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
                reader.Standalone.ShouldBe(standalone is null ? (bool?)null : false); reader.Read().ShouldBeFalse();
                continue;
            }
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader));
            error.Code.ShouldBe(ParserErrorCode.MalformedSubset);
            error.Message.ShouldContain(string.Equals(context, "content", StringComparison.Ordinal) ? "Undefined content entity 'missing'" : "Undefined attribute-value entity 'missing'",Shouldly.Case.Sensitive);
            (reader.Dtd is null).ShouldBe(string.Equals(context, "default", StringComparison.Ordinal));
            var occurrence = error.UnresolvedReference.ShouldBeOfType<UnresolvedEntityReference>();
            occurrence.HasParameterEntityReferences.ShouldBe(precedingPe);
            error.LinePosition.ShouldBe(xml.IndexOf("&missing;", StringComparison.Ordinal) + 1);
            reader.Standalone.ShouldBe(standalone is null ? (bool?)null : string.Equals(standalone, "yes", StringComparison.Ordinal));
            reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.Read().ShouldBeFalse();
        }
    }
    [TestCase("Content")]
    [TestCase("AttributeValue")]
    public void Standalone_yes_with_PE_references_rejects_the_DTD_profile_before_publication(string context)
    {
        string body = string.Equals(context, "Content", StringComparison.Ordinal) ? "<r>&missing;</r>" : "<r a='&missing;'/>";
        // Historical test identity: retain nonempty exclusion and the original empty input's now-strict lookup.
        foreach (string replacement in new[] { "", " " })
        {
            string xml = "<?xml version='1.0' standalone='yes'?><!DOCTYPE r [<!ENTITY % p '" + replacement + "'>%p;]>" + body;
            using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), allowDtd: true, bufferSize: 1, historicalExperimentalSemantics: true);
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader));
            error.Code.ShouldBe(replacement.Length == 0 ? ParserErrorCode.MalformedSubset : ParserErrorCode.UnsupportedDtdProfile);
            (error.UnresolvedReference is null).ShouldBe(replacement.Length != 0); (reader.Dtd is null).ShouldBe(replacement.Length != 0);
            error.LineNumber.ShouldBe(1);
            error.LinePosition.ShouldBe(xml.IndexOf(replacement.Length == 0 ? "&missing;" : "<!ENTITY % p", StringComparison.Ordinal) + 1);
        }
    }

    [Test]
    public void Exact_shared_document_and_PE_quotas_are_unchanged()
    {
        const string replacement = " "; const string subset = "<!ENTITY % p ' '>%p;";
        using var source = new StringReader(subset); using var exact = new Utf16ParserInput(source, documentLimit: subset.Length + replacement.Length, entityLimit: 1, bufferSize: 1);
        new InternalSubsetReader(exact).ReadModel().HasParameterEntityReferences.ShouldBeTrue();
        exact.Budget.DocumentCharacters.ShouldBe(subset.Length + 1); exact.Budget.EntityCharacters.ShouldBe(1);
        using var shortSource = new StringReader(subset); using var shortInput = new Utf16ParserInput(shortSource, documentLimit: subset.Length, entityLimit: 1, bufferSize: 1);
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(shortInput).ReadModel()); error.Code.ShouldBe(ParserErrorCode.DocumentLimit);
    }

    [Test]
    public void Later_source_exception_identity_does_not_erase_committed_standalone()
    {
        foreach (bool pe in new[] { false, true })
        {
            string xml = "<?xml version='1.0' standalone='yes'?>" + (pe ? "<!DOCTYPE r [<!ENTITY % p ''>%p;]>" : "") + "<r/>";
            using var source = new RecordingReader(xml, 1);
            using var reader = new Utf16ConformanceXmlReader(source, allowDtd: true, bufferSize: 1, historicalExperimentalSemantics: true);
            reader.Read().ShouldBeTrue(); if (pe) reader.Read().ShouldBeTrue();
            var expected = new IOException("source failure"); source.BeforeRead = () => throw expected;
            ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => reader.Read()).ShouldBeSameAs(expected); reader.Standalone.ShouldBe(true);
            (reader.Dtd is not null).ShouldBe(pe);
            int calls = source.Requests.Count; var cursor = reader.Input.Location;
            reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.Read().ShouldBeFalse(); reader.Close();
            source.Requests.Count.ShouldBe(calls); reader.Input.Location.ShouldBe(cursor); source.IsDisposed.ShouldBeFalse();
        }
    }

    [Test]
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
                oracle.GetAttribute("b").ShouldBe("T"); oracle.GetAttribute("a", "urn:p").ShouldBe("x T y");
                oracle.XmlLang.ShouldBe("en"); oracle.XmlSpace.ShouldBe(XmlSpace.Preserve);
            }
        }
        Check(xml, reader =>
        {
            reader.Read().ShouldBeTrue(); reader.Standalone.ShouldBe(true);
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.DocumentType);
            var model = reader.Dtd.ShouldBeOfType<DtdModel>(); model.HasParameterEntityReferences.ShouldBeTrue();
            model.Entities.Values.ShouldAllMatch(e => e.Origin!.Value.IsExternalMarkupDeclaration.ShouldBeFalse());
            model.Attributes.Values.ShouldAllMatch(a => a.Origin.IsExternalMarkupDeclaration.ShouldBeFalse());
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
            reader.GetAttribute("b").ShouldBe("T"); reader.GetAttribute("a", "urn:p").ShouldBe("x T y");
            reader.LookupNamespace("p").ShouldBe("urn:p"); reader.XmlLang.ShouldBe("en"); reader.XmlSpace.ShouldBe(CoreXmlSpace.Preserve);
            reader.MoveToAttribute("p:a").ShouldBeTrue(); reader.IsDefault.ShouldBeTrue();
            reader.ReadAttributeValue().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Text); reader.Value.ShouldBe("x T y");
            reader.ReadAttributeValue().ShouldBeFalse(); reader.MoveToElement().ShouldBeTrue();
            reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Text); reader.Value.ShouldBe("T");
            Drain(reader); reader.Dtd.ShouldBeSameAs(model); reader.Input.EntityDepth.ShouldBe(0);
            // #417 adds 51 for the 4 materialized default attributes (xmlns:p [13] + xml:lang [11] + xml:space [18] + p:a [9]).
            reader.Input.Budget.EntityCharacters.ShouldBe(3 + 51); reader.Input.Budget.DocumentCharacters.ShouldBe(xml.Length + 3 + 51);
        });
        foreach (string losing in new[] { "<!ENTITY % p 'never expanded'>", "<!ENTITY % p SYSTEM 'urn:never-open'>" })
            Check(Document("<!ENTITY % p ''>" + losing + "%p;%p;"), reader =>
            {
                Drain(reader); reader.Dtd!.HasParameterEntityReferences.ShouldBeTrue();
                reader.Dtd.Entities[("p", true)].Text.ShouldBe(""); reader.Dtd.Entities[("p", true)].IsExternal.ShouldBeFalse();
                reader.Input.Budget.EntityCharacters.ShouldBe(0);
            }, entityLimit: 1);
        Check(Document("<!ENTITY % p 'unused'><!ENTITY % q SYSTEM 'urn:never-open'>"), reader =>
        { Drain(reader); reader.Dtd!.HasParameterEntityReferences.ShouldBeFalse(); }); // No admitted history: unchanged.
        foreach (string subset in new[] {
            "<!ENTITY % p ' '>%p;", "<!ENTITY % p '<!--quiet-->'>%p;", "<!ENTITY % p ' '><!ENTITY % p ''>%p;",
            empty + "<!ENTITY % q 'unused'>", empty + "<!ENTITY % q ' '>", empty + "<!ENTITY % q SYSTEM ''>" })
            Check(Document(subset), reader =>
            {
                var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)); error.Code.ShouldBe(ParserErrorCode.UnsupportedDtdProfile);
                error.UnresolvedReference.ShouldBeNull(); reader.Dtd.ShouldBeNull();
                string binding = subset.StartsWith(empty, StringComparison.Ordinal) ? "<!ENTITY % q" : "<!ENTITY % p";
                error.LinePosition.ShouldBe(Document(subset).IndexOf(binding, StringComparison.Ordinal) + 1);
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
            { ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)).Code.ShouldBe(code); reader.Dtd.ShouldBeNull(); });
        foreach (var (definition, code) in new[] { ("<!ENTITY e SYSTEM 'urn:never-open'>", ParserErrorCode.ExternalResource),
            ("<!ENTITY e SYSTEM '' NDATA n>", ParserErrorCode.UnparsedEntityReference), ("<!ENTITY e '&e;'>", ParserErrorCode.RecursiveEntity) })
            Check(Document(empty + definition, "<r>&e;</r>"), reader =>
            { ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)).Code.ShouldBe(code); reader.Dtd!.HasParameterEntityReferences.ShouldBeTrue(); });
        Check(Document("<!ENTITY % p '  '>%p;"), reader =>
        { ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)).Code.ShouldBe(ParserErrorCode.EntityLimit); reader.Input.Budget.EntityCharacters.ShouldBe(0); }, entityLimit: 1);
        Check(Document("<!ENTITY % p ''><!ENTITY % q '&#37;p;'>%q;"), reader =>
        { ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)).Code.ShouldBe(ParserErrorCode.EntityNestingLimit); reader.Input.Budget.EntityCharacters.ShouldBe(3); }, entityDepthLimit: 1);
        string simple = Document(empty);
        Check(simple, reader => { Drain(reader); reader.Input.Budget.DocumentCharacters.ShouldBe(simple.Length); reader.Input.Budget.EntityCharacters.ShouldBe(0); }, documentLimit: simple.Length, entityLimit: 1);
        string unread = simple + "<!--" + new string('x', 8192) + "-->";
        Check(unread, reader =>
        {
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)).Code.ShouldBe(ParserErrorCode.DocumentLimit);
            reader.Dtd.ShouldNotBeNull(); reader.Input.Budget.DocumentCharacters.ShouldBe(simple.Length - 1); reader.Input.Budget.EntityCharacters.ShouldBe(0);
        }, documentLimit: simple.Length - 1);
        Check(unread, reader => { reader.Read().ShouldBeTrue(); reader.Read().ShouldBeTrue(); reader.Dtd.ShouldNotBeNull(); }, earlyClose: true);

        string Document(string subset, string body = "<r/>") => declaration + "<!DOCTYPE r [" + subset + "]>" + body;
        void Check(string input, Action<Utf16ConformanceXmlReader> check, long documentLimit = 16 * 1024 * 1024, long entityLimit = 1024, int entityDepthLimit = 64, bool earlyClose = false)
        {
            foreach (int buffer in new[] { 1, 7, 64 })
            foreach (bool bytes in new[] { false, true })
            {
                using var text = new RecordingReader(input, 1); using var stream = new OneByteStream(Encoding.UTF8.GetBytes(input));
                using var reader = bytes ? new Utf16ConformanceXmlReader(stream, true, documentLimit, entityLimit, entityDepthLimit: entityDepthLimit, bufferSize: buffer, historicalExperimentalSemantics: true)
                    : new Utf16ConformanceXmlReader(text, true, documentLimit, entityLimit, entityDepthLimit: entityDepthLimit, bufferSize: buffer, historicalExperimentalSemantics: true);
                check(reader); reader.Standalone.ShouldBe(true);
                int calls = bytes ? stream.Calls : text.Requests.Count; long position = stream.Position;
                var before = (reader.Input.Location, reader.Input.EntityDepth, reader.Input.Budget.DocumentCharacters, reader.Input.Budget.EntityCharacters);
                var model = reader.Dtd;
                if (earlyClose || documentLimit < input.Length)
                {
                    if (bytes) (position < stream.Length).ShouldBeTrue(); else (text.Supplied < input.Length).ShouldBeTrue();
                }
                if (earlyClose)
                {
                    reader.ReadState.ShouldBe(CoreXmlReadState.Interactive); reader.Close();
                }
                else (reader.ReadState is CoreXmlReadState.EndOfFile or CoreXmlReadState.Error).ShouldBeTrue();
                for (int i = 0; i < 4; i++) reader.Read().ShouldBeFalse(); reader.Close(); reader.Close();
                (bytes ? stream.Calls : text.Requests.Count).ShouldBe(calls); stream.Position.ShouldBe(position);
                ((reader.Input.Location, reader.Input.EntityDepth, reader.Input.Budget.DocumentCharacters, reader.Input.Budget.EntityCharacters)).ShouldBe(before);
                reader.Dtd.ShouldBeSameAs(model); text.IsDisposed.ShouldBeFalse(); stream.IsDisposed.ShouldBeFalse();
            }
        }
    }

    private static void Drain(Utf16ConformanceXmlReader reader) { while (reader.Read()) { } }
    private sealed class OneByteStream(byte[] bytes) : MemoryStream(bytes)
    {
        internal int Calls { get; private set; }
        internal bool IsDisposed { get; private set; }
        public override int Read(byte[] buffer, int offset, int count) { Calls++; return base.Read(buffer, offset, Math.Min(count, 1)); }
        protected override void Dispose(bool disposing) { IsDisposed = true; base.Dispose(disposing); }
    }
}
