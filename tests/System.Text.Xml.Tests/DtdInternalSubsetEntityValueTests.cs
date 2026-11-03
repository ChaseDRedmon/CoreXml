using System.Security.Cryptography;
using System.Text;
using System.Text.Xml.Experimental.Reader;
using System.Xml;
using System.Xml.Linq;
using Xunit;
using RecordingReader = SystemTextXml.Tests.CandidateReaderTests.RecordingReader;

namespace SystemTextXml.Tests;

public sealed class DtdInternalSubsetEntityValueTests
{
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

    [Theory]
    [MemberData(nameof(Documents))]
    public void Final_PE_history_controls_unused_and_losing_root_references(string? standalone, bool parameter, bool duplicate, string history)
    {
        string owner = (duplicate ? "<!ENTITY " + (parameter ? "% " : "") + "owner 'kept'>" : "") +
            "<!ENTITY " + (parameter ? "% " : "") + "owner 'é😀&missing;'>";
        string subset = "<!ENTITY % unused ''>" + (history == "empty-before" ? Pe("") : "") + owner +
            (history == "comment-after" ? Pe(Comment) : "");
        string xml = Declaration(standalone) + "<!DOCTYPE r [\r\n<!--😀-->\r\n" + subset + "\r\n]>\r\n<r/>";
        foreach (int chunk in new[] { 1, 7, 64 })
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new RecordingReader(xml, chunk); using var stream = new ChunkStream(Encoding.UTF8.GetBytes(xml), chunk);
            using var reader = bytes ? new CandidateXmlReader(stream, true, bufferSize: chunk, baseUri: Base)
                : new CandidateXmlReader(text, true, bufferSize: chunk, baseUri: Base);
            if (history == "none")
            {
                var error = Assert.Throws<ParserFailure>(() => Drain(reader));
                AssertMissing(error, "missing", Location(xml, "&missing;")); Assert.Null(reader.Dtd);
                Assert.Equal(0, reader.Input.Budget.EntityCharacters); Assert.Equal(ReadState.Error, reader.ReadState);
            }
            else
            {
                Drain(reader); Assert.NotNull(reader.Dtd); Assert.True(reader.Dtd.HasParameterEntityReferences);
                Assert.Equal(duplicate ? "kept" : "é😀&missing;", reader.Dtd.Entities[("owner", parameter)].Text);
                Assert.False(reader.Dtd.Entities.ContainsKey(("missing", false))); Assert.Equal(ReadState.EndOfFile, reader.ReadState);
                long expanded = history == "comment-after" ? Comment.Length : 0;
                Assert.Equal(expanded, reader.Input.Budget.EntityCharacters);
                Assert.Equal(xml.Length + expanded, reader.Input.Budget.DocumentCharacters);
            }
            Assert.Equal(standalone is null ? (bool?)null : false, reader.Standalone);
            int calls = bytes ? stream.Calls : text.Requests.Count; Assert.True(calls > 0);
            var cursor = reader.Input.Location; long budget = reader.Input.Budget.DocumentCharacters;
            Assert.Equal(0, reader.Input.EntityDepth);
            for (int i = 0; i < 3; i++) Assert.False(reader.Read()); reader.Close(); reader.Close();
            Assert.Equal(cursor, reader.Input.Location); Assert.Equal(budget, reader.Input.Budget.DocumentCharacters);
            Assert.Equal(calls, bytes ? stream.Calls : text.Requests.Count); Assert.False(text.IsDisposed); Assert.False(stream.IsDisposed);
        }
    }

    [Theory]
    [InlineData("missing", "<!ENTITY missing 'bound'>", true)]
    [InlineData("missing", "<!ENTITY % missing 'bound'>", false)]
    [InlineData("missing", "<!ENTITY Missing 'bound'>", false)]
    [InlineData("a\u0301", "<!ENTITY á 'bound'>", false)]
    [InlineData("\U00010000", "<!ENTITY other 'bound'>", false)]
    public void Final_general_bindings_are_forward_and_ordinal_not_parameter_case_or_normalization_aliases(string name, string target, bool bound)
    {
        foreach (string? standalone in new string?[] { null, "no" })
        {
            string xml = Declaration(standalone) + "<!DOCTYPE r [<!ENTITY owner 'é😀&" + name + ";'>" + target + "]><r/>";
            using var reader = new CandidateXmlReader(new StringReader(xml), true, bufferSize: 1, baseUri: Base);
            if (bound)
            {
                Drain(reader); Assert.False(reader.Dtd!.HasParameterEntityReferences);
                Assert.Equal("é😀&" + name + ";", reader.Dtd.Entities[("owner", false)].Text);
                Assert.Equal(0, reader.Input.Budget.EntityCharacters);
            }
            else { AssertMissing(Assert.Throws<ParserFailure>(() => Drain(reader)), name, Location(xml, "&" + name + ";")); Assert.Null(reader.Dtd); }
        }
    }

    [Theory]
    [InlineData("<!ENTITY % p ''>")]
    [InlineData("<!--%p;-->")]
    [InlineData("<?p %p;?>")]
    [InlineData("<!NOTATION n SYSTEM '%p;'>")]
    [InlineData("<!ENTITY external SYSTEM '%p;'>")]
    [InlineData("<!ENTITY % unused '&#37;p;'>")]
    public void Declarations_and_inert_percent_text_do_not_establish_PE_reference_history(string prefix)
    {
        string subset = prefix + "<!ENTITY owner '&missing;'>";
        using var input = new ParserInput(new StringReader(subset), bufferSize: 1, baseUri: Base);
        AssertMissing(Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel()), "missing", Location(subset, "&missing;"));
        Assert.Equal(0, input.Budget.EntityCharacters);
    }

    [Theory]
    [InlineData("amp")] [InlineData("lt")] [InlineData("gt")] [InlineData("apos")] [InlineData("quot")]
    public void Predefined_names_need_no_declaration_in_the_internal_no_PE_profile(string name)
    {
        string subset = "<!ENTITY owner '&" + name + ";'>";
        using var input = new ParserInput(new StringReader(subset), documentLimit: subset.Length, entityLimit: 1, bufferSize: 1);
        var model = new InternalSubsetReader(input).ReadModel();
        Assert.False(model.HasParameterEntityReferences); Assert.Single(model.Entities);
        Assert.Equal("&" + name + ";", model.Entities[("owner", false)].Text); Assert.Equal(0, input.Budget.EntityCharacters);
    }

    [Theory]
    [InlineData("eof")] [InlineData("bracket")] [InlineData("projection")]
    public void All_publication_paths_fail_at_the_saved_token_without_rewinding_or_charging(string mode)
    {
        const string subset = "\r\n<!ENTITY owner 'é😀&missing;'>";
        bool bracket = mode == "bracket";
        using var source = new RecordingReader(subset + (bracket ? "]unread" : ""), 1);
        using var input = new ParserInput(source, documentLimit: subset.Length + (bracket ? 1 : 0), entityLimit: 1, bufferSize: 1, baseUri: Base);
        var lexer = new InternalSubsetReader(input); object? model = null;
        var error = Assert.Throws<ParserFailure>(() => model = mode == "projection" ? lexer.ReadAll() : lexer.ReadModel(stopAtEndBracket: bracket));
        AssertMissing(error, "missing", Location(subset, "&missing;")); Assert.Null(model);
        Assert.Equal(subset.Length + (bracket ? 1 : 0), source.Supplied);
        Assert.Equal(source.Supplied, input.Budget.DocumentCharacters); Assert.Equal(0, input.Budget.EntityCharacters);
        Assert.Equal(new SourceLocation(Base, 2, subset.Length - 1, 0), input.Location);
        int calls = source.Requests.Count; var cursor = input.Location; long budget = input.Budget.DocumentCharacters;
        Assert.Equal(ParserInputState.Error, input.State); Assert.Equal(0, input.EntityDepth); Assert.Equal(-1, input.Read()); Assert.Equal(-1, input.Peek());
        Assert.Throws<InvalidOperationException>(() => lexer.ReadModel()); input.Dispose(); input.Dispose();
        Assert.Equal(cursor, input.Location); Assert.Equal(budget, input.Budget.DocumentCharacters);
        Assert.Equal(calls, source.Requests.Count); Assert.False(source.IsDisposed);
    }

    [Theory]
    [InlineData("document")] [InlineData("entity")] [InlineData("depth")]
    public void Failed_admission_limits_precede_pending_publication_checks(string kind)
    {
        string subset = "<!ENTITY owner '&missing;'>" + (kind == "depth" ? Pe(Pe(Comment, "q")) : Pe(Comment));
        using var input = new ParserInput(new StringReader(subset), documentLimit: kind == "document" ? subset.Length + Comment.Length - 1 : 10_000,
            entityLimit: kind == "entity" ? Comment.Length - 1 : 10_000, entityDepthLimit: kind == "depth" ? 1 : 64, bufferSize: 1);
        var error = Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadModel());
        Assert.Equal(kind == "document" ? ParserErrorCode.DocumentLimit : kind == "entity" ? ParserErrorCode.EntityLimit : ParserErrorCode.EntityNestingLimit, error.Code);
        Assert.Null(error.UnresolvedReference); Assert.Equal(ParserInputState.Error, input.State); Assert.Equal(0, input.EntityDepth);
    }

    [Fact]
    public void Source_failure_and_swallowed_comment_reentry_precede_pending_publication()
    {
        const string subset = "<!ENTITY owner '&missing;'>" + Comment;
        var sentinel = new IOException("EOF failure"); using var source = new FailingEofReader(subset, sentinel); using var input = new ParserInput(source, bufferSize: 1);
        Assert.Same(sentinel, Assert.Throws<IOException>(() => new InternalSubsetReader(input).ReadModel()));
        Assert.Equal(ParserInputState.Error, input.State); int calls = source.Calls; Assert.Equal(-1, input.Read()); input.Dispose(); Assert.Equal(calls, source.Calls); Assert.False(source.IsDisposed);
        using var callbackSource = new RecordingReader(subset, 1); using var callbackInput = new ParserInput(callbackSource, bufferSize: 1);
        ParserFailure? caught = null; int callbacks = 0;
        var lexer = new InternalSubsetReader(callbackInput, (_, _) => { callbacks++; try { callbackInput.Read(); } catch (ParserFailure error) { caught = error; } });
        var failure = Assert.Throws<ParserFailure>(() => lexer.ReadModel());
        Assert.Equal(1, callbacks); Assert.NotNull(caught); Assert.Equal(ParserErrorCode.ReentrantOperation, caught.Code);
        Assert.Equal(ParserErrorCode.ReentrantOperation, failure.Code); Assert.Null(failure.UnresolvedReference); Assert.Equal(ParserInputState.Error, callbackInput.State);
        calls = callbackSource.Requests.Count; Assert.Equal(-1, callbackInput.Read()); callbackInput.Dispose(); Assert.Equal(calls, callbackSource.Requests.Count); Assert.False(callbackSource.IsDisposed);
    }

    [Theory]
    [InlineData("Content")] [InlineData("AttributeValue")]
    public void Direct_uses_without_invalid_raw_declarations_still_publish_DTD_then_report_occurrences(string context)
    {
        foreach (string? standalone in new string?[] { null, "no" })
        {
            string xml = Declaration(standalone) + "<!DOCTYPE r []>" + (context == "Content" ? "<r>&missing;</r>" : "<r a='&missing;'/>");
            using var reader = new CandidateXmlReader(new StringReader(xml), true, bufferSize: 1, baseUri: Base);
            var error = Assert.Throws<ParserFailure>(() => Drain(reader)); Assert.NotNull(reader.Dtd);
            var reference = Assert.IsType<UnresolvedEntityReference>(error.UnresolvedReference);
            Assert.Equal(Enum.Parse<EntityReferenceContext>(context), reference.Context); Assert.Equal("missing", reference.Name);
            Assert.False(reference.HasParameterEntityReferences); Assert.False(reference.IsInParameterEntity);
            Assert.Equal(Location(xml, "&missing;"), reference.Location); Assert.Equal(reference.Location, error.Location);
            Assert.Equal(reference.Location with { Column = reference.Location.Column + "&missing;".Length }, reader.Input.Location);
        }
    }

    [CorpusFact]
    public void Original_valid_sa_114_accepts_entity_supplied_CDATA_without_resolving_its_text()
    {
        string root = Path.GetFullPath(Environment.GetEnvironmentVariable("STX_XML5_CORPUS_ROOT")!);
        string path = XmlConformance.LocalCatalogResolver.CheckedPath(root, new Uri(Path.Combine(root, "xmltest/valid/sa/114.xml")));
        byte[] bytes = new byte[96];
        using (var source = File.OpenRead(path)) { source.ReadExactly(bytes); Assert.Equal(-1, source.ReadByte()); }
        Assert.Equal("90bf2a83c85d898c2fa631aea149a44dd8621feeb37dfaea4e2a30a2fbc7488d", Convert.ToHexStringLower(SHA256.HashData(bytes)));
        using var nativeSource = new MemoryStream(bytes);
        using var native = XmlReader.Create(nativeSource, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Parse, XmlResolver = null, MaxCharactersInDocument = 1024, MaxCharactersFromEntities = 1024
        });
        Assert.Equal("&foo;", XDocument.Load(native).Root!.Value);
        foreach (int chunk in new[] { 1, 7, 64 })
        {
            using var source = new ChunkStream(bytes, chunk);
            using var reader = new CandidateXmlReader(source, true, bufferSize: chunk);
            Assert.Equal("&foo;", XDocument.Load(reader).Root!.Value);
            Assert.False(source.IsDisposed);
        }
    }

    private static string Declaration(string? standalone) => standalone is null ? "" : "<?xml version='1.0' standalone='no'?>\r\n";
    private static string Pe(string text, string name = "p") => "<!ENTITY % " + name + " \"" +
        text.Replace("&", "&#38;", StringComparison.Ordinal).Replace("%", "&#37;", StringComparison.Ordinal).Replace("\"", "&#34;", StringComparison.Ordinal) + "\">%" + name + ";";
    private static SourceLocation Location(string source, string token)
    {
        int index = source.IndexOf(token, StringComparison.Ordinal); Assert.True(index >= 0);
        return new(Base, source.AsSpan(0, index).Count('\n') + 1, index - source.LastIndexOf('\n', index), 0);
    }
    private static void AssertMissing(ParserFailure error, string name, SourceLocation location)
    {
        Assert.Equal(ParserErrorCode.MalformedSubset, error.Code); Assert.Equal(location, error.Location); Assert.Null(error.UnresolvedReference);
        Assert.Equal(location.Line, error.LineNumber); Assert.Equal(location.Column, error.LinePosition);
        Assert.Contains("EntityValue references undeclared entity '" + name + "' in an internal subset without parameter entity references.", error.Message);
    }
    private static void Drain(CandidateXmlReader reader) { while (reader.Read()) { } }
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
