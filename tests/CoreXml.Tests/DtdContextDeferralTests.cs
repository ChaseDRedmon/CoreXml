using System.Text;
using CoreXml.Internal.Reader;
using System.Xml;
using System.Xml.Linq;
using XmlTools.Shared;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class DtdContextDeferralTests
{
    private const string Base = "not a URI [context]";
    [TestCase("cdata")] [TestCase("comment")] [TestCase("pi")]
    [TestCase("raw")] [TestCase("charref")] [TestCase("relay")]
    public void Entity_supplied_markup_uses_the_real_scanner_not_raw_binding(string kind)
    {
        string replacement = kind switch { "cdata" => "<![CDATA[&missing;]]>", "comment" => "<!--&missing;-->", "pi" => "<?pi &missing;?>", "charref" => "&#38;missing;", "relay" => "&relay;", _ => "&missing;" };
        string subset = "<!ENTITY e '" + replacement + "'>" + (string.Equals(kind, "relay", StringComparison.Ordinal) ? "<!ENTITY relay '&missing;'>" : "");
        foreach (string? standalone in new string?[] { null, "no", "yes" })
        {
            string xml = Document(subset, "<r>&e;</r>", standalone);
            bool inert = kind is "cdata" or "comment" or "pi";
            string? native = null;
            if (inert && !string.Equals(standalone, "yes", StringComparison.Ordinal))
            {
                using var oracle = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
                { DtdProcessing = DtdProcessing.Parse, XmlResolver = null, MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 1024 });
                native = XDocument.Load(oracle).Root!.Value;
                native.ShouldBe(string.Equals(kind, "cdata", StringComparison.Ordinal) ? "&missing;" : "");
            }
            Exercise(xml, reader =>
            {
                if (string.Equals(standalone, "yes", StringComparison.Ordinal) && !string.Equals(kind, "charref", StringComparison.Ordinal))
                {
                    RawMissing(ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)), xml, "missing"); reader.Dtd.ShouldBeNull();
                }
                else if (!inert)
                {
                    var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader));
                    Reference(error, "missing", "Content", string.Equals(kind, "relay", StringComparison.Ordinal) ? 2 : 1);
                    error.Location.ShouldBe(At(xml, string.Equals(kind, "charref", StringComparison.Ordinal) ? "&#38;" : "&missing;", string.Equals(kind, "relay", StringComparison.Ordinal) ? 2 : 1));
                    reader.Dtd.ShouldNotBeNull();
                }
                else
                {
                    var document = XDocument.Load(new CoreXmlFrameworkReader(reader)); Drain(reader); document.Root!.Value.ShouldBe(native);
                    var node = document.Root.Nodes().ShouldHaveSingleItem();
                    if (string.Equals(kind, "cdata", StringComparison.Ordinal)) node.ShouldBeOfType<XCData>().Value.ShouldBe("&missing;");
                    else if (string.Equals(kind, "comment", StringComparison.Ordinal)) node.ShouldBeOfType<XComment>().Value.ShouldBe("&missing;");
                    else node.ShouldBeOfType<XProcessingInstruction>().Data.ShouldBe("&missing;");
                }
            });
        }
    }
    [TestCase("empty")] [TestCase("unrelated")] [TestCase("nested")] [TestCase("default")]
    [TestCase("predefined")] [TestCase("late")] [TestCase("duplicate")] [TestCase("declaration-only")] [TestCase("inert-percent")]
    public void Profile_exclusion_depends_on_admitted_PE_not_reference_relevance(string kind)
    {
        string subset = kind switch
        {
            "unrelated" => Pe("<!--quiet-->"), "nested" => Pe(Pe("<!--nested-->", "q")),
            "default" => Pe("<!ATTLIST r a CDATA 'from-pe'>"),
            "predefined" => Pe("<!ENTITY amp '&#38;#38;'>"),
            "late" => "<!ENTITY unused '&missing;'>" + Pe(""),
            "duplicate" => "<!ENTITY % p ''><!ENTITY % p 'never expanded'>%p;",
            "declaration-only" => "<!ENTITY % p ''>", "inert-percent" => "<!--%p;--><?pi %p;?>", _ => Pe("")
        };
        bool admitted = kind is not ("declaration-only" or "inert-percent");
        foreach (string? standalone in new string?[] { null, "no", "yes" })
        {
            string xml = Document(subset, "<r/>", standalone);
            Exercise(xml, reader =>
            {
                var events = new List<CoreXmlNodeType>();
                // Preserve historical case identities; empty effective bindings no longer exclude standalone=yes.
                if (string.Equals(standalone, "yes", StringComparison.Ordinal) && string.Equals(kind, "late", StringComparison.Ordinal))
                {
                    RawMissing(ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (reader.Read()) events.Add(reader.NodeType); }), xml, "missing");
                    reader.Dtd.ShouldBeNull(); events.ShouldNotContain(CoreXmlNodeType.DocumentType); events.ShouldNotContain(CoreXmlNodeType.Element);
                }
                else if (string.Equals(standalone, "yes", StringComparison.Ordinal) && admitted && kind is not ("empty" or "late" or "duplicate"))
                {
                    var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (reader.Read()) events.Add(reader.NodeType); });
                    error.Code.ShouldBe(ParserErrorCode.UnsupportedDtdProfile); error.UnresolvedReference.ShouldBeNull();
                    error.Location.ShouldBe(At(xml, "<!ENTITY % p")); error.LineNumber.ShouldBe(error.Location.Line); error.LinePosition.ShouldBe(error.Location.Column);
                    reader.Dtd.ShouldBeNull(); events.ShouldNotContain(CoreXmlNodeType.DocumentType); events.ShouldNotContain(CoreXmlNodeType.Element);
                    reader.Input.Location.ShouldBe(At(xml, "<r/>")); reader.Input.EntityDepth.ShouldBe(0);
                }
                else
                {
                    var document = XDocument.Load(new CoreXmlFrameworkReader(reader)); Drain(reader);
                    reader.Dtd!.HasParameterEntityReferences.ShouldBe(admitted);
                    if (kind is "empty" or "late" or "duplicate") reader.Input.Budget.EntityCharacters.ShouldBe(0);
                    if (string.Equals(kind, "default", StringComparison.Ordinal)) document.Root!.Attribute("a")!.Value.ShouldBe("from-pe");
                    if (string.Equals(kind, "late", StringComparison.Ordinal)) reader.Dtd.Entities[("unused", false)].Text.ShouldBe("&missing;");
                }
            });
        }
    }
    [TestCase("raw")] [TestCase("charref")] [TestCase("relay")] [TestCase("cdata")]
    [TestCase("external")] [TestCase("escaped-less")] [TestCase("direct-less")]
    public void Explicit_attributes_and_defaults_apply_literal_rules_not_content_markup_rules(string shape)
    {
        string definitions = shape switch
        {
            "charref" => "<!ENTITY e '&#38;missing;'>", "relay" => "<!ENTITY e '&relay;'><!ENTITY relay '&missing;'>",
            "cdata" => "<!ENTITY e '<![CDATA[&missing;]]>'>", "external" => "<!ENTITY e SYSTEM 'urn:blocked'>",
            "escaped-less" => "<!ENTITY e '&lt;'>", "direct-less" => "", _ => "<!ENTITY e '&missing;'>"
        };
        string literal = string.Equals(shape, "direct-less", StringComparison.Ordinal) ? "&#60;" : "&e;";
        foreach (string context in new[] { "AttributeValue", "AttributeDefault" })
        foreach (string? standalone in new string?[] { null, "no", "yes" })
        {
            bool defaults = string.Equals(context, "AttributeDefault", StringComparison.Ordinal);
            string xml = Document(definitions + (defaults ? "<!ATTLIST r a CDATA '" + literal + "'>" : ""), defaults ? "<r/>" : "<r a='" + literal + "'/>", standalone);
            Exercise(xml, reader =>
            {
                if (shape is "escaped-less" or "direct-less")
                {
                    var document = XDocument.Load(new CoreXmlFrameworkReader(reader)); Drain(reader); document.Root!.Attribute("a")!.Value.ShouldBe("<");
                }
                else
                {
                    var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader));
                    bool rawFailure = string.Equals(standalone, "yes", StringComparison.Ordinal) && !defaults && (shape is "raw" or "relay" or "cdata");
                    (reader.Dtd is null).ShouldBe(defaults || rawFailure);
                    if (rawFailure) RawMissing(error, xml, "missing");
                    else if (string.Equals(shape, "external", StringComparison.Ordinal)) { error.Code.ShouldBe(ParserErrorCode.ExternalParsedEntityInAttributeValue); error.UnresolvedReference.ShouldBeNull(); }
                    else if (string.Equals(shape, "cdata", StringComparison.Ordinal)) { error.Code.ShouldBe(ParserErrorCode.MalformedSubset); error.Message.ShouldContain("'<' is not permitted",Shouldly.Case.Sensitive); error.UnresolvedReference.ShouldBeNull(); }
                    else
                    {
                        int id = string.Equals(shape, "relay", StringComparison.Ordinal) ? 2 : 1; Reference(error, "missing", context, id);
                        error.Location.ShouldBe(At(xml, string.Equals(shape, "charref", StringComparison.Ordinal) ? "&#38;" : "&missing;", id));
                    }
                }
            });
        }
    }
    [TestCase("missing","Missing")] [TestCase("AMP","Amp")]
    [TestCase("a\u0301","\u00E1")] [TestCase("\U00010000","other")]
    public void Actual_lookups_use_ordinal_general_names_in_all_three_contexts(string name, string alias)
    {
        foreach (string context in new[] { "Content", "AttributeValue", "AttributeDefault" })
        foreach (bool matching in new[] { false, true })
        {
            string definitions = "<!ENTITY " + (matching ? name : alias) + " 'known'><!ENTITY owner '&" + name + ";'>";
            bool defaults = string.Equals(context, "AttributeDefault", StringComparison.Ordinal);
            string xml = Document(definitions + (defaults ? "<!ATTLIST r a CDATA '&owner;'>" : ""), string.Equals(context, "Content", StringComparison.Ordinal) ? "<r>&owner;</r>" : defaults ? "<r/>" : "<r a='&owner;'/>", "yes");
            Exercise(xml, reader =>
            {
                if (matching)
                {
                    var document = XDocument.Load(new CoreXmlFrameworkReader(reader)); Drain(reader);
                    (string.Equals(context, "Content", StringComparison.Ordinal) ? document.Root!.Value : document.Root!.Attribute("a")!.Value).ShouldBe("known");
                }
                else
                {
                    var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader));
                    if (!defaults) { RawMissing(error, xml, name); reader.Dtd.ShouldBeNull(); }
                    else { Reference(error, name, context, 1); error.Location.ShouldBe(At(xml, "&" + name + ";", 1)); reader.Dtd.ShouldBeNull(); }
                }
            });
        }
    }
    [TestCase("CDATA")] [TestCase("NMTOKENS")] [TestCase("CDATA #FIXED")]
    public void Default_declaration_visibility_and_normalization_are_not_final_dictionary_lookups(string type)
    {
        string late = "<!ATTLIST r a " + type + " '&later;'><!ENTITY later '  a   b  '>";
        Exercise(Document(late, "<r/>", "yes"), reader =>
        {
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)); Reference(error, "later", "AttributeDefault", 0); reader.Dtd.ShouldBeNull();
        });
        string early = "<!ENTITY later '  a   b  '><!ATTLIST r a " + type + " '&later;'>";
        Exercise(Document(early, "<r/>", "yes"), reader =>
        {
            var document = XDocument.Load(new CoreXmlFrameworkReader(reader)); Drain(reader);
            document.Root!.Attribute("a")!.Value.ShouldBe(string.Equals(type, "NMTOKENS", StringComparison.Ordinal) ? "a b" : "  a   b  ");
        });
    }
    [TestCase("default")] [TestCase("unparsed")] [TestCase("external")]
    [TestCase("closing")] [TestCase("truncated")]
    public void Earlier_failures_win_over_the_standalone_profile_gate(string kind)
    {
        string extra = kind switch
        {
            "default" => "<!ATTLIST r a CDATA '&missing;'>",
            "unparsed" => "<!ENTITY owner '&missing;&u;'><!ENTITY u SYSTEM 'urn:unused' NDATA n>",
            "external" => "<!ENTITY % x SYSTEM 'urn:blocked'>%x;", _ => ""
        };
        string xml = Document(Pe("") + extra, "<r/>", "yes");
        if (string.Equals(kind, "closing", StringComparison.Ordinal)) xml = xml.Replace("]>", "]x>", StringComparison.Ordinal);
        if (string.Equals(kind, "truncated", StringComparison.Ordinal)) xml = xml[..(xml.IndexOf("]>", StringComparison.Ordinal) + 1)];
        Exercise(xml, reader =>
        {
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader));
            error.Code.ShouldBe(kind switch { "external" => ParserErrorCode.ExternalResource, "closing" => ParserErrorCode.MalformedDocument, "truncated" => ParserErrorCode.TruncatedToken, "unparsed" => ParserErrorCode.UnparsedEntityInEntityValue, _ => ParserErrorCode.MalformedSubset });
            reader.Dtd.ShouldBeNull();
            if (string.Equals(kind, "default", StringComparison.Ordinal)) { Reference(error, "missing", "AttributeDefault", 0, true); }
            else { error.UnresolvedReference.ShouldBeNull(); if (string.Equals(kind, "unparsed", StringComparison.Ordinal)) error.Message.ShouldContain("unparsed entity 'u'",Shouldly.Case.Sensitive); }
        });
    }

    [Test]
    public void Preloaded_fragment_metadata_is_not_whole_document_PE_or_standalone_proof()
    {
        const string replacement = "<!ENTITY owner '&missing;'>";
        using var input = new Utf16ParserInput(new StringReader(""), entityLimit: replacement.Length, bufferSize: 1);
        input.PushEntity(new EntityDefinition("preloaded", true, replacement));
        var model = new InternalSubsetReader(input).ReadModel();
        model.HasParameterEntityReferences.ShouldBeFalse(); model.Entities[("owner", false)].Origin!.Value.IsFromParameterEntity.ShouldBeTrue();
        model.Entities[("owner", false)].Text.ShouldBe("&missing;"); input.Budget.EntityCharacters.ShouldBe(replacement.Length);
        input.State.ShouldBe(ParserInputState.EndOfInput); input.EntityDepth.ShouldBe(0);
    }

    private static void Exercise(string xml, Action<Utf16ConformanceXmlReader> check)
    {
        foreach (int buffer in new[] { 1, 7, 64 })
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new RecordingReader(xml, buffer); using var stream = new ChunkStream(Encoding.UTF8.GetBytes(xml), buffer);
            using var reader = bytes ? new Utf16ConformanceXmlReader(stream, true, bufferSize: buffer, baseUri: Base, historicalExperimentalSemantics: true) : new Utf16ConformanceXmlReader(text, true, bufferSize: buffer, baseUri: Base, historicalExperimentalSemantics: true);
            check(reader); (reader.ReadState is CoreXmlReadState.Error or CoreXmlReadState.EndOfFile).ShouldBeTrue();
            int calls = bytes ? stream.Calls : text.Requests.Count; var cursor = reader.Input.Location;
            long document = reader.Input.Budget.DocumentCharacters, entity = reader.Input.Budget.EntityCharacters;
            for (int i = 0; i < 4; i++) reader.Read().ShouldBeFalse(); reader.Close(); reader.Close();
            (bytes ? stream.Calls : text.Requests.Count).ShouldBe(calls); reader.Input.Location.ShouldBe(cursor);
            reader.Input.Budget.DocumentCharacters.ShouldBe(document); reader.Input.Budget.EntityCharacters.ShouldBe(entity);
            text.IsDisposed.ShouldBeFalse(); stream.IsDisposed.ShouldBeFalse();
        }
    }
    private static string Pe(string replacement, string name = "p") => "<!ENTITY % " + name + " \"" + replacement.Replace("&", "&#38;", StringComparison.Ordinal).Replace("%", "&#37;", StringComparison.Ordinal).Replace("\"", "&#34;", StringComparison.Ordinal) + "\">%" + name + ";";
    private static string Document(string subset, string body, string? standalone) => "<?xml version='1.0'" + (standalone is null ? "" : " standalone='" + standalone + "'") + "?>\r\n<!DOCTYPE r [" + subset + "]>" + body;
    private static void Drain(Utf16ConformanceXmlReader reader) { while (reader.Read()) { } }
    private static SourceLocation At(string xml, string token, long id = 0)
    {
        int index = xml.IndexOf(token, StringComparison.Ordinal); (index >= 0).ShouldBeTrue();
        return new(Base, xml.AsSpan(0, index).Count('\n') + 1, index - xml.LastIndexOf('\n', index), id);
    }
    private static void RawMissing(ParserFailure error, string xml, string name)
    {
        error.Code.ShouldBe(ParserErrorCode.MalformedSubset); error.UnresolvedReference.ShouldBeNull();
        error.Message.ShouldContain($"EntityValue references undeclared entity '{name}'.",Shouldly.Case.Sensitive);
        error.Location.ShouldBe(At(xml, "&" + name + ";"));
        error.LineNumber.ShouldBe(error.Location.Line); error.LinePosition.ShouldBe(error.Location.Column);
    }
    private static void Reference(ParserFailure error, string name, string context, long id, bool hasPe = false)
    {
        error.Code.ShouldBe(ParserErrorCode.MalformedSubset); var record = error.UnresolvedReference.ShouldBeOfType<UnresolvedEntityReference>();
        record.Name.ShouldBe(name); record.Context.ShouldBe(Enum.Parse<EntityReferenceContext>(context));
        record.Location.EntityId.ShouldBe(id); record.HasParameterEntityReferences.ShouldBe(hasPe); record.IsInParameterEntity.ShouldBeFalse();
        error.Location.ShouldBe(record.Location); error.LineNumber.ShouldBe(error.Location.Line); error.LinePosition.ShouldBe(error.Location.Column);
    }
    private sealed class ChunkStream(byte[] bytes, int chunk) : MemoryStream(bytes)
    {
        internal int Calls { get; private set; }
        internal bool IsDisposed { get; private set; }
        public override int Read(byte[] buffer, int offset, int count) { Calls++; return base.Read(buffer, offset, Math.Min(chunk, count)); }
        protected override void Dispose(bool disposing) { IsDisposed = true; base.Dispose(disposing); }
    }
}
