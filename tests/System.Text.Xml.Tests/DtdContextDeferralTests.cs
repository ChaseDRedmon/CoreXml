using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Xml;
using System.Xml.Linq;
using Xunit;
using XmlTools.Shared;
using RecordingReader = SystemTextXml.Tests.CandidateReaderTests.RecordingReader;

namespace SystemTextXml.Tests;

public sealed class DtdContextDeferralTests
{
    private const string Base = "not a URI [context]";

    [Theory]
    [InlineData("cdata")] [InlineData("comment")] [InlineData("pi")]
    [InlineData("raw")] [InlineData("charref")] [InlineData("relay")]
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
                Assert.Equal(string.Equals(kind, "cdata", StringComparison.Ordinal) ? "&missing;" : "", native);
            }
            Exercise(xml, reader =>
            {
                if (string.Equals(standalone, "yes", StringComparison.Ordinal) && !string.Equals(kind, "charref", StringComparison.Ordinal))
                {
                    RawMissing(Assert.Throws<ParserFailure>(() => Drain(reader)), xml, "missing"); Assert.Null(reader.Dtd);
                }
                else if (!inert)
                {
                    var error = Assert.Throws<ParserFailure>(() => Drain(reader));
                    Reference(error, "missing", "Content", string.Equals(kind, "relay", StringComparison.Ordinal) ? 2 : 1);
                    Assert.Equal(At(xml, string.Equals(kind, "charref", StringComparison.Ordinal) ? "&#38;" : "&missing;", string.Equals(kind, "relay", StringComparison.Ordinal) ? 2 : 1), error.Location);
                    Assert.NotNull(reader.Dtd);
                }
                else
                {
                    var document = XDocument.Load(new CoreXmlFrameworkReader(reader)); Drain(reader); Assert.Equal(native, document.Root!.Value);
                    var node = Assert.Single(document.Root.Nodes());
                    if (string.Equals(kind, "cdata", StringComparison.Ordinal)) Assert.Equal("&missing;", Assert.IsType<XCData>(node).Value);
                    else if (string.Equals(kind, "comment", StringComparison.Ordinal)) Assert.Equal("&missing;", Assert.IsType<XComment>(node).Value);
                    else Assert.Equal("&missing;", Assert.IsType<XProcessingInstruction>(node).Data);
                }
            });
        }
    }

    [Theory]
    [InlineData("empty")] [InlineData("unrelated")] [InlineData("nested")] [InlineData("default")]
    [InlineData("predefined")] [InlineData("late")] [InlineData("duplicate")] [InlineData("declaration-only")] [InlineData("inert-percent")]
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
                    RawMissing(Assert.Throws<ParserFailure>(() => { while (reader.Read()) events.Add(reader.NodeType); }), xml, "missing");
                    Assert.Null(reader.Dtd); Assert.DoesNotContain(CoreXmlNodeType.DocumentType, events); Assert.DoesNotContain(CoreXmlNodeType.Element, events);
                }
                else if (string.Equals(standalone, "yes", StringComparison.Ordinal) && admitted && kind is not ("empty" or "late" or "duplicate"))
                {
                    var error = Assert.Throws<ParserFailure>(() => { while (reader.Read()) events.Add(reader.NodeType); });
                    Assert.Equal(ParserErrorCode.UnsupportedDtdProfile, error.Code); Assert.Null(error.UnresolvedReference);
                    Assert.Equal(At(xml, "<!ENTITY % p"), error.Location); Assert.Equal(error.Location.Line, error.LineNumber); Assert.Equal(error.Location.Column, error.LinePosition);
                    Assert.Null(reader.Dtd); Assert.DoesNotContain(CoreXmlNodeType.DocumentType, events); Assert.DoesNotContain(CoreXmlNodeType.Element, events);
                    Assert.Equal(At(xml, "<r/>"), reader.Input.Location); Assert.Equal(0, reader.Input.EntityDepth);
                }
                else
                {
                    var document = XDocument.Load(new CoreXmlFrameworkReader(reader)); Drain(reader);
                    Assert.Equal(admitted, reader.Dtd!.HasParameterEntityReferences);
                    if (kind is "empty" or "late" or "duplicate") Assert.Equal(0, reader.Input.Budget.EntityCharacters);
                    if (string.Equals(kind, "default", StringComparison.Ordinal)) Assert.Equal("from-pe", document.Root!.Attribute("a")!.Value);
                    if (string.Equals(kind, "late", StringComparison.Ordinal)) Assert.Equal("&missing;", reader.Dtd.Entities[("unused", false)].Text);
                }
            });
        }
    }

    [Theory]
    [InlineData("raw")] [InlineData("charref")] [InlineData("relay")] [InlineData("cdata")]
    [InlineData("external")] [InlineData("escaped-less")] [InlineData("direct-less")]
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
                    var document = XDocument.Load(new CoreXmlFrameworkReader(reader)); Drain(reader); Assert.Equal("<", document.Root!.Attribute("a")!.Value);
                }
                else
                {
                    var error = Assert.Throws<ParserFailure>(() => Drain(reader));
                    bool rawFailure = string.Equals(standalone, "yes", StringComparison.Ordinal) && !defaults && (shape is "raw" or "relay" or "cdata");
                    Assert.Equal(defaults || rawFailure, reader.Dtd is null);
                    if (rawFailure) RawMissing(error, xml, "missing");
                    else if (string.Equals(shape, "external", StringComparison.Ordinal)) { Assert.Equal(ParserErrorCode.ExternalParsedEntityInAttributeValue, error.Code); Assert.Null(error.UnresolvedReference); }
                    else if (string.Equals(shape, "cdata", StringComparison.Ordinal)) { Assert.Equal(ParserErrorCode.MalformedSubset, error.Code); Assert.Contains("'<' is not permitted", error.Message); Assert.Null(error.UnresolvedReference); }
                    else
                    {
                        int id = string.Equals(shape, "relay", StringComparison.Ordinal) ? 2 : 1; Reference(error, "missing", context, id);
                        Assert.Equal(At(xml, string.Equals(shape, "charref", StringComparison.Ordinal) ? "&#38;" : "&missing;", id), error.Location);
                    }
                }
            });
        }
    }

    [Theory]
    [InlineData("missing", "Missing")] [InlineData("AMP", "Amp")]
    [InlineData("a\u0301", "\u00E1")] [InlineData("\U00010000", "other")]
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
                    Assert.Equal("known", string.Equals(context, "Content", StringComparison.Ordinal) ? document.Root!.Value : document.Root!.Attribute("a")!.Value);
                }
                else
                {
                    var error = Assert.Throws<ParserFailure>(() => Drain(reader));
                    if (!defaults) { RawMissing(error, xml, name); Assert.Null(reader.Dtd); }
                    else { Reference(error, name, context, 1); Assert.Equal(At(xml, "&" + name + ";", 1), error.Location); Assert.Null(reader.Dtd); }
                }
            });
        }
    }

    [Theory]
    [InlineData("CDATA")] [InlineData("NMTOKENS")] [InlineData("CDATA #FIXED")]
    public void Default_declaration_visibility_and_normalization_are_not_final_dictionary_lookups(string type)
    {
        string late = "<!ATTLIST r a " + type + " '&later;'><!ENTITY later '  a   b  '>";
        Exercise(Document(late, "<r/>", "yes"), reader =>
        {
            var error = Assert.Throws<ParserFailure>(() => Drain(reader)); Reference(error, "later", "AttributeDefault", 0); Assert.Null(reader.Dtd);
        });
        string early = "<!ENTITY later '  a   b  '><!ATTLIST r a " + type + " '&later;'>";
        Exercise(Document(early, "<r/>", "yes"), reader =>
        {
            var document = XDocument.Load(new CoreXmlFrameworkReader(reader)); Drain(reader);
            Assert.Equal(string.Equals(type, "NMTOKENS", StringComparison.Ordinal) ? "a b" : "  a   b  ", document.Root!.Attribute("a")!.Value);
        });
    }

    [Theory]
    [InlineData("default")] [InlineData("unparsed")] [InlineData("external")]
    [InlineData("closing")] [InlineData("truncated")]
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
            var error = Assert.Throws<ParserFailure>(() => Drain(reader));
            Assert.Equal(kind switch { "external" => ParserErrorCode.ExternalResource, "closing" => ParserErrorCode.MalformedDocument, "truncated" => ParserErrorCode.TruncatedToken, "unparsed" => ParserErrorCode.UnparsedEntityInEntityValue, _ => ParserErrorCode.MalformedSubset }, error.Code);
            Assert.Null(reader.Dtd);
            if (string.Equals(kind, "default", StringComparison.Ordinal)) { Reference(error, "missing", "AttributeDefault", 0, true); }
            else { Assert.Null(error.UnresolvedReference); if (string.Equals(kind, "unparsed", StringComparison.Ordinal)) Assert.Contains("unparsed entity 'u'", error.Message); }
        });
    }

    [Fact]
    public void Preloaded_fragment_metadata_is_not_whole_document_PE_or_standalone_proof()
    {
        const string replacement = "<!ENTITY owner '&missing;'>";
        using var input = new ParserInput(new StringReader(""), entityLimit: replacement.Length, bufferSize: 1);
        input.PushEntity(new EntityDefinition("preloaded", true, replacement));
        var model = new InternalSubsetReader(input).ReadModel();
        Assert.False(model.HasParameterEntityReferences); Assert.True(model.Entities[("owner", false)].Origin!.Value.IsFromParameterEntity);
        Assert.Equal("&missing;", model.Entities[("owner", false)].Text); Assert.Equal(replacement.Length, input.Budget.EntityCharacters);
        Assert.Equal(ParserInputState.EndOfInput, input.State); Assert.Equal(0, input.EntityDepth);
    }

    private static void Exercise(string xml, Action<CandidateXmlReader> check)
    {
        foreach (int buffer in new[] { 1, 7, 64 })
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new RecordingReader(xml, buffer); using var stream = new ChunkStream(Encoding.UTF8.GetBytes(xml), buffer);
            using var reader = bytes ? new CandidateXmlReader(stream, true, bufferSize: buffer, baseUri: Base, historicalExperimentalSemantics: true) : new CandidateXmlReader(text, true, bufferSize: buffer, baseUri: Base, historicalExperimentalSemantics: true);
            check(reader); Assert.True(reader.ReadState is CoreXmlReadState.Error or CoreXmlReadState.EndOfFile);
            int calls = bytes ? stream.Calls : text.Requests.Count; var cursor = reader.Input.Location;
            long document = reader.Input.Budget.DocumentCharacters, entity = reader.Input.Budget.EntityCharacters;
            for (int i = 0; i < 4; i++) Assert.False(reader.Read()); reader.Close(); reader.Close();
            Assert.Equal(calls, bytes ? stream.Calls : text.Requests.Count); Assert.Equal(cursor, reader.Input.Location);
            Assert.Equal(document, reader.Input.Budget.DocumentCharacters); Assert.Equal(entity, reader.Input.Budget.EntityCharacters);
            Assert.False(text.IsDisposed); Assert.False(stream.IsDisposed);
        }
    }
    private static string Pe(string replacement, string name = "p") => "<!ENTITY % " + name + " \"" + replacement.Replace("&", "&#38;", StringComparison.Ordinal).Replace("%", "&#37;", StringComparison.Ordinal).Replace("\"", "&#34;", StringComparison.Ordinal) + "\">%" + name + ";";
    private static string Document(string subset, string body, string? standalone) => "<?xml version='1.0'" + (standalone is null ? "" : " standalone='" + standalone + "'") + "?>\r\n<!DOCTYPE r [" + subset + "]>" + body;
    private static void Drain(CandidateXmlReader reader) { while (reader.Read()) { } }
    private static SourceLocation At(string xml, string token, long id = 0)
    {
        int index = xml.IndexOf(token, StringComparison.Ordinal); Assert.True(index >= 0);
        return new(Base, xml.AsSpan(0, index).Count('\n') + 1, index - xml.LastIndexOf('\n', index), id);
    }
    private static void RawMissing(ParserFailure error, string xml, string name)
    {
        Assert.Equal(ParserErrorCode.MalformedSubset, error.Code); Assert.Null(error.UnresolvedReference);
        Assert.Contains($"EntityValue references undeclared entity '{name}'.", error.Message);
        Assert.Equal(At(xml, "&" + name + ";"), error.Location);
        Assert.Equal(error.Location.Line, error.LineNumber); Assert.Equal(error.Location.Column, error.LinePosition);
    }
    private static void Reference(ParserFailure error, string name, string context, long id, bool hasPe = false)
    {
        Assert.Equal(ParserErrorCode.MalformedSubset, error.Code); var record = Assert.IsType<UnresolvedEntityReference>(error.UnresolvedReference);
        Assert.Equal(name, record.Name); Assert.Equal(Enum.Parse<EntityReferenceContext>(context), record.Context);
        Assert.Equal(id, record.Location.EntityId); Assert.Equal(hasPe, record.HasParameterEntityReferences); Assert.False(record.IsInParameterEntity);
        Assert.Equal(record.Location, error.Location); Assert.Equal(error.Location.Line, error.LineNumber); Assert.Equal(error.Location.Column, error.LinePosition);
    }
    private sealed class ChunkStream(byte[] bytes, int chunk) : MemoryStream(bytes)
    {
        internal int Calls { get; private set; }
        internal bool IsDisposed { get; private set; }
        public override int Read(byte[] buffer, int offset, int count) { Calls++; return base.Read(buffer, offset, Math.Min(chunk, count)); }
        protected override void Dispose(bool disposing) { IsDisposed = true; base.Dispose(disposing); }
    }
}
