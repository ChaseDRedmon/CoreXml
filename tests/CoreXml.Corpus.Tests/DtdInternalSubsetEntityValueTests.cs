using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal.Reader;
using System.Xml;
using System.Xml.Linq;
using XmlTools.Shared;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class DtdInternalSubsetEntityValueTests
{
    // Historical method names retain case IDs; assertions follow A3-P deferral/profile policy.
    private const string Base = "not a URI []";
    private const string Comment = "<!--admitted-->";

    public static IEnumerable<object?[]> Documents()
    {
        foreach (string? standalone in new string?[] { null, "no" })
        foreach (bool parameter in new[] { false, true })
        foreach (bool duplicate in new[] { false, true })
        foreach (string history in new[] { "none", "empty-before", "comment-after" })
            yield return [standalone, parameter, duplicate, history];
    }
    [TestCaseSource(nameof(Documents))]
    public void Final_PE_history_controls_unused_and_losing_root_references(string? standalone, bool parameter, bool duplicate, string history)
    {
        string owner = (duplicate ? "<!ENTITY " + (parameter ? "% " : "") + "owner 'kept'>" : "") +
            "<!ENTITY " + (parameter ? "% " : "") + "owner 'é😀&missing;'>";
        string subset = "<!ENTITY % unused ''>" + (string.Equals(history, "empty-before", StringComparison.Ordinal) ? Pe("") : "") + owner +
            (string.Equals(history, "comment-after", StringComparison.Ordinal) ? Pe(Comment) : "");
        string xml = Declaration(standalone) + "<!DOCTYPE r [\r\n<!--😀-->\r\n" + subset + "\r\n]>\r\n<r/>";
        foreach (int chunk in new[] { 1, 7, 64 })
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new RecordingReader(xml, chunk); using var stream = new ChunkStream(Encoding.UTF8.GetBytes(xml), chunk);
            using var reader = bytes ? new Utf16ConformanceXmlReader(stream, true, bufferSize: chunk, baseUri: Base, historicalExperimentalSemantics: true)
                : new Utf16ConformanceXmlReader(text, true, bufferSize: chunk, baseUri: Base, historicalExperimentalSemantics: true);
            Drain(reader); reader.Dtd.ShouldNotBeNull();
            reader.Dtd.HasParameterEntityReferences.ShouldBe(!string.Equals(history, "none", StringComparison.Ordinal));
            reader.Dtd.Entities[("owner", parameter)].Text.ShouldBe(duplicate ? "kept" : "é😀&missing;");
            reader.Dtd.Entities.ContainsKey(("missing", false)).ShouldBeFalse(); reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
            long expanded = string.Equals(history, "comment-after", StringComparison.Ordinal) ? Comment.Length : 0;
            reader.Input.Budget.EntityCharacters.ShouldBe(expanded);
            reader.Input.Budget.DocumentCharacters.ShouldBe(xml.Length + expanded);
            reader.Standalone.ShouldBe(standalone is null ? (bool?)null : false);
            int calls = bytes ? stream.Calls : text.Requests.Count; (calls > 0).ShouldBeTrue();
            var cursor = reader.Input.Location; long budget = reader.Input.Budget.DocumentCharacters;
            reader.Input.EntityDepth.ShouldBe(0);
            for (int i = 0; i < 3; i++) reader.Read().ShouldBeFalse(); reader.Close(); reader.Close();
            reader.Input.Location.ShouldBe(cursor); reader.Input.Budget.DocumentCharacters.ShouldBe(budget);
            (bytes ? stream.Calls : text.Requests.Count).ShouldBe(calls); text.IsDisposed.ShouldBeFalse(); stream.IsDisposed.ShouldBeFalse();
        }
    }
    [TestCase("missing","<!ENTITY missing 'bound'>",true)]
    [TestCase("missing","<!ENTITY % missing 'bound'>",false)]
    [TestCase("missing","<!ENTITY Missing 'bound'>",false)]
    [TestCase("a\u0301","<!ENTITY á 'bound'>",false)]
    [TestCase("\U00010000","<!ENTITY other 'bound'>",false)]
    public void Final_general_bindings_are_forward_and_ordinal_not_parameter_case_or_normalization_aliases(string name, string target, bool bound)
    {
        foreach (string? standalone in new string?[] { null, "no" })
        {
            string xml = Declaration(standalone) + "<!DOCTYPE r [<!ENTITY owner 'é😀&" + name + ";'>" + target + "]><r/>";
            using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), true, bufferSize: 1, baseUri: Base, historicalExperimentalSemantics: true);
            Drain(reader); reader.Dtd!.HasParameterEntityReferences.ShouldBeFalse();
            reader.Dtd.Entities[("owner", false)].Text.ShouldBe("é😀&" + name + ";");
            reader.Dtd.Entities.ContainsKey((name, false)).ShouldBe(bound);
            reader.Input.Budget.EntityCharacters.ShouldBe(0);
        }
    }
    [TestCase("<!ENTITY % p ''>")]
    [TestCase("<!--%p;-->")]
    [TestCase("<?p %p;?>")]
    [TestCase("<!NOTATION n SYSTEM '%p;'>")]
    [TestCase("<!ENTITY external SYSTEM '%p;'>")]
    [TestCase("<!ENTITY % unused '&#37;p;'>")]
    public void Declarations_and_inert_percent_text_do_not_establish_PE_reference_history(string prefix)
    {
        string subset = prefix + "<!ENTITY owner '&missing;'>";
        using var input = new Utf16ParserInput(new StringReader(subset), bufferSize: 1, baseUri: Base);
        var model = new InternalSubsetReader(input).ReadModel();
        model.HasParameterEntityReferences.ShouldBeFalse(); model.Entities[("owner", false)].Text.ShouldBe("&missing;");
        input.Budget.EntityCharacters.ShouldBe(0);
    }
    [TestCase("amp")] [TestCase("lt")] [TestCase("gt")] [TestCase("apos")] [TestCase("quot")]
    public void Predefined_names_need_no_declaration_in_the_internal_no_PE_profile(string name)
    {
        string subset = "<!ENTITY owner '&" + name + ";'>";
        using var input = new Utf16ParserInput(new StringReader(subset), documentLimit: subset.Length, entityLimit: 1, bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadModel();
        model.HasParameterEntityReferences.ShouldBeFalse(); (model.Entities).ShouldHaveSingleItem();
        model.Entities[("owner", false)].Text.ShouldBe("&" + name + ";"); input.Budget.EntityCharacters.ShouldBe(0);
    }
    [TestCase("eof")] [TestCase("bracket")] [TestCase("projection")]
    public void All_publication_paths_fail_at_the_saved_token_without_rewinding_or_charging(string mode)
    {
        const string subset = "\r\n<!ENTITY owner 'é😀&missing;'>";
        bool bracket = string.Equals(mode, "bracket", StringComparison.Ordinal);
        using var source = new RecordingReader(subset + (bracket ? "]unread" : ""), 1);
        using var input = new Utf16ParserInput(source, documentLimit: subset.Length + (bracket ? 1 : 0), entityLimit: 1, bufferSize: 1, baseUri: Base);
        var lexer = new InternalSubsetReader(input);
        var entities = string.Equals(mode, "projection", StringComparison.Ordinal) ? lexer.ReadAll() : lexer.ReadModel(stopAtEndBracket: bracket).Entities;
        entities[("owner", false)].Text.ShouldBe("é😀&missing;");
        source.Supplied.ShouldBe(subset.Length + (bracket ? 1 : 0));
        input.Budget.DocumentCharacters.ShouldBe(source.Supplied); input.Budget.EntityCharacters.ShouldBe(0);
        input.Location.ShouldBe(new SourceLocation(Base, 2, subset.Length - 1, 0));
        int calls = source.Requests.Count; var cursor = input.Location; long budget = input.Budget.DocumentCharacters;
        input.State.ShouldBe(bracket ? ParserInputState.Active : ParserInputState.EndOfInput);
        input.EntityDepth.ShouldBe(0); input.Peek().ShouldBe(bracket ? ']' : -1);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => lexer.ReadModel()); input.Dispose(); input.Dispose();
        input.Location.ShouldBe(cursor); input.Budget.DocumentCharacters.ShouldBe(budget);
        source.Requests.Count.ShouldBe(calls); source.IsDisposed.ShouldBeFalse();
    }
    [TestCase("document")] [TestCase("entity")] [TestCase("depth")]
    public void Failed_admission_limits_precede_pending_publication_checks(string kind)
    {
        string subset = "<!ENTITY owner '&missing;'>" + (string.Equals(kind, "depth", StringComparison.Ordinal) ? Pe(Pe(Comment, "q")) : Pe(Comment));
        using var input = new Utf16ParserInput(new StringReader(subset), documentLimit: string.Equals(kind, "document", StringComparison.Ordinal) ? subset.Length + Comment.Length - 1 : 10_000,
            entityLimit: string.Equals(kind, "entity", StringComparison.Ordinal) ? Comment.Length - 1 : 10_000, entityDepthLimit: string.Equals(kind, "depth", StringComparison.Ordinal) ? 1 : 64, bufferSize: 1);
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadModel());
        error.Code.ShouldBe(string.Equals(kind, "document", StringComparison.Ordinal) ? ParserErrorCode.DocumentLimit : string.Equals(kind, "entity", StringComparison.Ordinal) ? ParserErrorCode.EntityLimit : ParserErrorCode.EntityNestingLimit);
        error.UnresolvedReference.ShouldBeNull(); input.State.ShouldBe(ParserInputState.Error); input.EntityDepth.ShouldBe(0);
    }

    [Test]
    public void Source_failure_and_swallowed_comment_reentry_precede_pending_publication()
    {
        const string subset = "<!ENTITY owner '&missing;'>" + Comment;
        var sentinel = new IOException("EOF failure"); using var source = new FailingEofReader(subset, sentinel); using var input = new Utf16ParserInput(source, bufferSize: 1);
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => new InternalSubsetReader(input).ReadModel()).ShouldBeSameAs(sentinel);
        input.State.ShouldBe(ParserInputState.Error); int calls = source.Calls; input.Read().ShouldBe(-1); input.Dispose(); source.Calls.ShouldBe(calls); source.IsDisposed.ShouldBeFalse();
        using var callbackSource = new RecordingReader(subset, 1); using var callbackInput = new Utf16ParserInput(callbackSource, bufferSize: 1);
        ParserFailure? caught = null; int callbacks = 0;
        var lexer = new InternalSubsetReader(callbackInput, (_, _) => { callbacks++; try { callbackInput.Read(); } catch (ParserFailure error) { caught = error; } });
        var failure = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => lexer.ReadModel());
        callbacks.ShouldBe(1); caught.ShouldNotBeNull(); caught.Code.ShouldBe(ParserErrorCode.ReentrantOperation);
        failure.Code.ShouldBe(ParserErrorCode.ReentrantOperation); failure.UnresolvedReference.ShouldBeNull(); callbackInput.State.ShouldBe(ParserInputState.Error);
        calls = callbackSource.Requests.Count; callbackInput.Read().ShouldBe(-1); callbackInput.Dispose(); callbackSource.Requests.Count.ShouldBe(calls); callbackSource.IsDisposed.ShouldBeFalse();
    }
    [TestCase("Content")] [TestCase("AttributeValue")]
    public void Direct_uses_without_invalid_raw_declarations_still_publish_DTD_then_report_occurrences(string context)
    {
        foreach (string? standalone in new string?[] { null, "no" })
        {
            string xml = Declaration(standalone) + "<!DOCTYPE r []>" + (string.Equals(context, "Content", StringComparison.Ordinal) ? "<r>&missing;</r>" : "<r a='&missing;'/>");
            using var reader = new Utf16ConformanceXmlReader(new StringReader(xml), true, bufferSize: 1, baseUri: Base, historicalExperimentalSemantics: true);
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)); reader.Dtd.ShouldNotBeNull();
            var reference = error.UnresolvedReference.ShouldBeOfType<UnresolvedEntityReference>();
            reference.Context.ShouldBe(Enum.Parse<EntityReferenceContext>(context)); reference.Name.ShouldBe("missing");
            reference.HasParameterEntityReferences.ShouldBeFalse(); reference.IsInParameterEntity.ShouldBeFalse();
            reference.Location.ShouldBe(Location(xml, "&missing;")); error.Location.ShouldBe(reference.Location);
            reader.Input.Location.ShouldBe(reference.Location with { Column = reference.Location.Column + "&missing;".Length });
        }
    }

    [CorpusFact, Category("Corpus")]
    public void Original_valid_sa_114_accepts_entity_supplied_CDATA_without_resolving_its_text()
    {
        string root = CorpusRepository.CorpusRoot;
        string path = XmlConformance.LocalCatalogResolver.CheckedPath(root, new Uri(Path.Combine(root, "xmltest/valid/sa/114.xml")));
        byte[] bytes = new byte[96];
        using (var source = File.OpenRead(path)) { source.ReadExactly(bytes); source.ReadByte().ShouldBe(-1); }
        Convert.ToHexStringLower(SHA256.HashData(bytes)).ShouldBe("90bf2a83c85d898c2fa631aea149a44dd8621feeb37dfaea4e2a30a2fbc7488d");
        using var nativeSource = new MemoryStream(bytes);
        using var native = XmlReader.Create(nativeSource, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Parse, XmlResolver = null, MaxCharactersInDocument = 1024, MaxCharactersFromEntities = 1024
        });
        XDocument.Load(native).Root!.Value.ShouldBe("&foo;");
        foreach (int chunk in new[] { 1, 7, 64 })
        {
            using var source = new ChunkStream(bytes, chunk);
            using var reader = new Utf16ConformanceXmlReader(source, true, bufferSize: chunk, historicalExperimentalSemantics: true);
            XDocument.Load(new CoreXmlFrameworkReader(reader)).Root!.Value.ShouldBe("&foo;");
            source.IsDisposed.ShouldBeFalse();
        }
    }

    private static string Declaration(string? standalone) => standalone is null ? "" : "<?xml version='1.0' standalone='no'?>\r\n";
    private static string Pe(string text, string name = "p") => "<!ENTITY % " + name + " \"" +
        text.Replace("&", "&#38;", StringComparison.Ordinal).Replace("%", "&#37;", StringComparison.Ordinal).Replace("\"", "&#34;", StringComparison.Ordinal) + "\">%" + name + ";";
    private static SourceLocation Location(string source, string token)
    {
        int index = source.IndexOf(token, StringComparison.Ordinal); (index >= 0).ShouldBeTrue();
        return new(Base, source.AsSpan(0, index).Count('\n') + 1, index - source.LastIndexOf('\n', index), 0);
    }
    private static void Drain(Utf16ConformanceXmlReader reader) { while (reader.Read()) { } }
    private sealed class ChunkStream(byte[] bytes, int chunk) : MemoryStream(bytes)
    {
        internal int Calls { get; private set; }
        internal bool IsDisposed { get; private set; }
        public override int Read(byte[] buffer, int offset, int count) { Calls++; return base.Read(buffer, offset, Math.Min(count, chunk)); }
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
