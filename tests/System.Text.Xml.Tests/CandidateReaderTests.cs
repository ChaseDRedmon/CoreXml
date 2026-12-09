using System.Text;
using System.Text.Xml.Internal.Reader;
using System.Xml;
using System.Xml.Linq;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class CandidateReaderTests
{
    [Fact]
    public void Budget_is_atomic_and_cannot_overflow()
    {
        var budget = new CharacterBudget(long.MaxValue, long.MaxValue);
        Assert.True(budget.TryCharge(long.MaxValue - 1, true, out _));
        Assert.False(budget.TryCharge(2, true, out var documentError));
        Assert.Equal(ParserErrorCode.DocumentLimit, documentError);
        Assert.Equal(long.MaxValue - 1, budget.DocumentCharacters);
        Assert.Equal(long.MaxValue - 1, budget.EntityCharacters);
        Assert.True(budget.TryCharge(1, true, out _));
        Assert.True(budget.TryCharge(0, true, out _));
        Assert.False(budget.TryCharge(1, false, out _));
        Assert.Equal(long.MaxValue, budget.DocumentCharacters);
        Assert.Equal(long.MaxValue, budget.EntityCharacters);
        Assert.Throws<ArgumentOutOfRangeException>(() => budget.TryCharge(-1, false, out _));

        var entityBudget = new CharacterBudget(100, 1);
        Assert.False(entityBudget.TryCharge(2, true, out var entityError));
        Assert.Equal(ParserErrorCode.EntityLimit, entityError);
        Assert.Equal(0, entityBudget.DocumentCharacters);
        Assert.Equal(0, entityBudget.EntityCharacters);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(8)]
    public void Root_quota_is_charged_on_admission_with_at_most_one_excess_character(int buffer)
    {
        using var source = new RecordingReader("abcdef", maxChunk: 1);
        using var input = new ParserInput(source, documentLimit: 5, bufferSize: buffer);
        var output = new StringBuilder();
        var failure = Assert.Throws<ParserFailure>(() => { int ch; while ((ch = input.Read()) >= 0) output.Append((char)ch); });
        Assert.Equal(ParserErrorCode.DocumentLimit, failure.Code);
        Assert.Equal("abcde", output.ToString());
        Assert.Equal(6, source.Supplied);
        Assert.Equal(5, input.Budget.DocumentCharacters);
        Assert.All(source.Requests, request => Assert.InRange(request, 1, buffer));
        AssertFaulted(input, source);
    }

    [Fact]
    public void Excess_read_ahead_is_rejected_before_any_of_the_batch_is_published()
    {
        using var source = new RecordingReader("abcdef");
        using var input = new ParserInput(source, documentLimit: 5, bufferSize: 64);
        Assert.Equal(ParserErrorCode.DocumentLimit, Assert.Throws<ParserFailure>(() => input.Peek()).Code);
        Assert.Equal(6, Assert.Single(source.Requests));
        Assert.Equal(0, input.Budget.DocumentCharacters);
        AssertFaulted(input, source);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(64)]
    public void Exact_limit_can_probe_eof_and_close_never_owns_the_input(int buffer)
    {
        using var source = new RecordingReader("abcde");
        using var input = new ParserInput(source, documentLimit: 5, bufferSize: buffer);
        Assert.Equal("abcde", DrainFrame(input));
        Assert.Equal(ParserInputState.EndOfInput, input.State);
        Assert.Equal(5, input.Budget.DocumentCharacters);
        Assert.Equal(0, input.Budget.EntityCharacters);
        Assert.Equal(1, source.Requests[^1]);
        int calls = source.Requests.Count;
        Assert.Equal(-1, input.Read());
        Assert.Equal(calls, source.Requests.Count);
        input.Dispose();
        input.Dispose();
        Assert.Equal(ParserInputState.Closed, input.State);
        Assert.False(source.IsDisposed);
    }

    [Theory]
    [InlineData(13, 10, "")]
    [InlineData(12, 10, "DocumentLimit")]
    [InlineData(13, 9, "EntityLimit")]
    public void Nested_replacement_syntax_and_repeated_invocations_are_eagerly_charged(int document, int entities, string error)
    {
        // Scripted general-content expansion exercises accounting, not a full document grammar.
        using var source = new RecordingReader("&a;");
        using var input = new ParserInput(source, documentLimit: document, entityLimit: entities);
        var definitions = new Dictionary<string, EntityDefinition>(StringComparer.Ordinal)
        {
            ["a"] = new("a", false, "&b;&b;"), ["b"] = new("b", false, "xy")
        };
        if (error.Length == 0)
        {
            Assert.Equal("xyxy", ExpandScript(input, definitions));
            Assert.Equal(13, input.Budget.DocumentCharacters); // root3 + a6 + b2 + b2
            Assert.Equal(10, input.Budget.EntityCharacters);
        }
        else
        {
            Assert.Equal(Enum.Parse<ParserErrorCode>(error), Assert.Throws<ParserFailure>(() => ExpandScript(input, definitions)).Code);
            Assert.Equal(11, input.Budget.DocumentCharacters);
            Assert.Equal(8, input.Budget.EntityCharacters);
            AssertFaulted(input, source);
        }
    }

    [Fact]
    public void Complete_parent_state_survives_nested_empty_and_reused_entities()
    {
        using var source = new RecordingReader("R\r\nS");
        using var input = new ParserInput(source, bufferSize: 8, baseUri: "root");
        Assert.Equal('R', input.Read());
        Assert.Equal('\r', input.Read());
        var parent = input.Location;
        Assert.Equal(new SourceLocation("root", 2, 1, 0), parent);
        Assert.Equal(2, input.BufferedCharacters);
        Assert.False(input.SourceExhausted);
        Assert.False(input.EolNormalized);
        Assert.Equal(0, input.EntityDepth);

        input.PushEntity(new("a", false, "a\r\n", "entity:a", 5, 7));
        long firstId = input.Location.EntityId;
        Assert.True(input.SourceExhausted); // Source EOF does not mean the buffered replacement is consumed.
        Assert.True(input.EolNormalized);
        Assert.Equal('a', input.Read());
        var suspended = input.Location;
        input.PushEntity(new("b", true, "", "entity:b", 20, 2));
        Assert.Equal(2, input.EntityDepth);
        Assert.NotEqual(firstId, input.Location.EntityId);
        Assert.Equal(-1, input.Read());
        Assert.Equal(-1, input.Read());
        Assert.Equal(ParserInputState.Active, input.State);
        input.PopEntity();
        Assert.Equal(suspended, input.Location);
        Assert.Equal('\r', input.Read());
        Assert.Equal('\n', input.Read());
        Assert.Equal(6, input.Location.Line);
        Assert.Equal(-1, input.Peek());
        input.PopEntity();
        Assert.Equal(parent, input.Location);
        Assert.Equal(2, input.BufferedCharacters);
        Assert.False(input.EolNormalized);
        Assert.False(input.SourceExhausted);

        input.PushEntity(new("a", false, "A"));
        Assert.NotEqual(firstId, input.Location.EntityId);
        Assert.Equal('A', input.Read());
        input.PopEntity();
        Assert.Equal('\n', input.Read()); // Restored PreviousCr avoids counting CRLF twice.
        Assert.Equal(2, input.Location.Line);
        Assert.Equal('S', input.Read());
        Assert.Equal(new SourceLocation("root", 2, 2, 0), input.Location);
        Assert.Equal(-1, input.Read());
        Assert.Equal(8, input.Budget.DocumentCharacters);
        Assert.Equal(4, input.Budget.EntityCharacters);
    }

    [Fact]
    public void Entity_kind_depth_and_premature_pop_have_distinct_semantics()
    {
        using var source = new RecordingReader("");
        using var input = new ParserInput(source, entityDepthLimit: 2);
        input.PushEntity(new("same", false, "x"));
        Assert.Throws<InvalidOperationException>(() => input.PopEntity());
        Assert.Equal(ParserInputState.Active, input.State);
        input.PushEntity(new("same", true, ""));
        Assert.Equal(2, input.EntityDepth);
        input.PopEntity();
        Assert.Equal('x', input.Read());
        input.PopEntity();

        input.PushEntity(new("a", false, ""));
        input.PushEntity(new("b", false, ""));
        Assert.Equal(ParserErrorCode.EntityNestingLimit, Assert.Throws<ParserFailure>(() => input.PushEntity(new("c", false, ""))).Code);
        AssertFaulted(input, source);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Logical_entity_identity_detects_direct_and_indirect_cycles(bool indirect)
    {
        using var source = new RecordingReader("&a;");
        using var input = new ParserInput(source);
        var entities = new Dictionary<string, EntityDefinition>(StringComparer.Ordinal)
        {
            ["a"] = new("a", false, indirect ? "&b;" : "&a;"), ["b"] = new("b", false, "&a;")
        };
        Assert.Equal(ParserErrorCode.RecursiveEntity, Assert.Throws<ParserFailure>(() => ExpandScript(input, entities)).Code);
        AssertFaulted(input, source);

        using var anotherSource = new StringReader("");
        using var another = new ParserInput(anotherSource);
        another.PushEntity(new("same", false, ""));
        Assert.Equal(ParserErrorCode.RecursiveEntity,
            Assert.Throws<ParserFailure>(() => another.PushEntity(new("same", false, "new instance"))).Code);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(64)]
    public void Supported_lexical_slice_matches_native_entity_content_across_refills(int buffer)
    {
        const string subset = "<!ENTITY % defs \"<!ENTITY result 'ok'>\">\r\n%defs;\r\n<!ENTITY tail '😀\r\nx'>";
        using var source = new RecordingReader(subset, maxChunk: 2);
        using var input = new ParserInput(source, bufferSize: buffer, baseUri: "subset");
        var lexer = new InternalSubsetReader(input);
        var entities = lexer.ReadAll();
        Assert.Equal(3, entities.Count);
        Assert.Equal("ok", entities[("result", false)].Text);
        Assert.Equal("😀\nx", entities[("tail", false)].Text);
        Assert.Equal(ParserInputState.EndOfInput, input.State);

        using var document = new StringReader("<!DOCTYPE r [" + subset + "]><r>&result;|&tail;</r>");
        using var native = XmlReader.Create(document, new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null });
        Assert.Equal(entities[("result", false)].Text + "|" + entities[("tail", false)].Text, XDocument.Load(native).Root!.Value);
        Assert.Throws<InvalidOperationException>(() => lexer.ReadAll());
        var mutable = Assert.IsAssignableFrom<IDictionary<(string, bool), EntityDefinition>>(entities);
        Assert.Throws<NotSupportedException>(() => mutable.Add(("new", false), new("new", false, "")));
    }

    [Fact]
    public void Declaration_precedence_kind_and_value_origin_are_preserved()
    {
        const string subset = "<!ENTITY SYSTEM 'first'><!ENTITY SYSTEM 'second'><!ENTITY % SYSTEM 'parameter'>\r\n<!ENTITY PUBLIC 'value'>";
        using var source = new StringReader(subset);
        using var input = new ParserInput(source, bufferSize: 1, baseUri: "decls");
        var entities = new InternalSubsetReader(input).ReadAll();
        Assert.Equal("first", entities[("SYSTEM", false)].Text);
        Assert.Equal("parameter", entities[("SYSTEM", true)].Text);
        Assert.Equal("value", entities[("PUBLIC", false)].Text);
        Assert.Equal("decls", entities[("PUBLIC", false)].BaseUri);
        Assert.Equal(2, entities[("PUBLIC", false)].Line);
        Assert.Equal(18, entities[("PUBLIC", false)].Column); // First value character, after its quote.
    }

    [Theory]
    [InlineData("<!ENTITY n SYSTEM 'file:///never-open'>")]
    [InlineData("<!ENTITY n PUBLIC 'id' 'https://example.invalid/never-open'>")]
    [InlineData("<!ENTITY % n SYSTEM 'file:///never-open'>")]
    public void Unused_external_declarations_publish_inert_metadata_not_empty_expansions(string subset)
    {
        using var source = new RecordingReader(subset);
        using var input = new ParserInput(source, bufferSize: 1);
        var entity = Assert.Single(new InternalSubsetReader(input).ReadAll()).Value;
        Assert.True(entity.IsExternal);
        Assert.Empty(entity.Text);
        Assert.NotNull(entity.SystemId);
        Assert.Equal(ParserInputState.EndOfInput, input.State);
        Assert.False(source.IsDisposed);
    }

    [Theory]
    [InlineData("<!ENTITY é 'x'>")]
    [InlineData("<!ENTITY aſ 'x'>")]
    [InlineData("<!ENTITY n '&é;'>")]
    [InlineData("<?é data?>")]
    public void Fifth_edition_names_in_entity_declarations_references_and_PI_are_supported(string subset)
    {
        using var source = new RecordingReader(subset);
        using var input = new ParserInput(source, bufferSize: 1);
        if (subset.Contains("&é;", StringComparison.Ordinal))
        {
            var entities = new InternalSubsetReader(input).ReadAll();
            Assert.Equal("&é;", entities[("n", false)].Text);
            Assert.Equal(0, input.Budget.EntityCharacters);
            using var bound = new ParserInput(new StringReader("<!ENTITY n '&é;'><!ENTITY é 'x'>"), bufferSize: 1);
            Assert.Equal("&é;", new InternalSubsetReader(bound).ReadAll()[("n", false)].Text);
        }
        else
        {
            new InternalSubsetReader(input).ReadAll();
            Assert.Equal(ParserInputState.EndOfInput, input.State);
        }
        Assert.False(source.IsDisposed);
    }

    [Theory]
    [InlineData("%missing;", "MissingPriorParameterEntityBinding")]
    [InlineData("<!ENTITY 1bad 'x'>", "MalformedSubset")]
    [InlineData("<!ENTITY a:b 'x'>", "ColonInDtdDeclarationName")]
    [InlineData("<!ENTITY :a 'x'>", "ColonInDtdDeclarationName")]
    [InlineData("<!ENTITY %n 'x'>", "MalformedSubset")]
    [InlineData("<!ENTITY n '%p;'>", "MalformedSubset")]
    [InlineData("<!ENTITY % p 'text'><!ENTITY n '%p;'>", "MalformedSubset")]
    [InlineData("<!ENTITY % defs \"<!ENTITY n '&#37;p;'>\">%defs;", "MalformedSubset")]
    [InlineData("<!--a--b-->", "MalformedSubset")]
    [InlineData("<!--a--->", "MalformedSubset")]
    [InlineData("<?xml?>", "MalformedSubset")]
    [InlineData("<?XmL ?>", "MalformedSubset")]
    [InlineData("<?p:data?>", "ColonInProcessingInstructionTarget")]
    [InlineData("<?1bad?>", "MalformedSubset")]
    [InlineData("<?pi/data?>", "MalformedSubset")]
    [InlineData("<?pi?x?>", "MalformedSubset")]
    [InlineData("<!-", "TruncatedToken")]
    [InlineData("<!--x--", "TruncatedToken")]
    [InlineData("<?pi x?", "TruncatedToken")]
    [InlineData("<?pi", "TruncatedToken")]
    [InlineData("<!ENTITY n '&#x4", "TruncatedToken")]
    [InlineData("<!ENTITY n '&am", "TruncatedToken")]
    [InlineData("<!ENTITY n 'x'x>", "MalformedSubset")]
    [InlineData("<", "TruncatedToken")]
    [InlineData("<!ENT", "TruncatedToken")]
    [InlineData("<!ENTITY n", "TruncatedToken")]
    [InlineData("<!ENTITY n 'x", "TruncatedToken")]
    [InlineData("<!ENTITY n 'x'", "TruncatedToken")]
    [InlineData("%name", "TruncatedToken")]
    public void Malformed_and_truncated_inputs_have_structured_errors(string subset, string code)
    {
        using var source = new RecordingReader(subset);
        using var input = new ParserInput(source, bufferSize: 1);
        var error = Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadAll());
        Assert.Equal(Enum.Parse<ParserErrorCode>(code), error.Code);
        Assert.True(error.LineNumber > 0);
        AssertFaulted(input, source);
    }

    [Theory]
    [InlineData("<!ENT", "ITY n 'x'>")]
    [InlineData("<!ENTITY n", " 'x'>")]
    [InlineData("<!ENTITY n 'x", "'>")]
    [InlineData("%name", ";")]
    [InlineData("<!ENTITY n '&#x4", "1;'>")]
    [InlineData("<!ENTITY n '&am", "p;'>")]
    [InlineData("<!--x--", ">")]
    [InlineData("<?pi x?", ">")]
    [InlineData("<?p", "i?>")]
    [InlineData("<!ENTITY n 'x'", ">")]
    public void Parent_text_cannot_complete_a_token_from_an_exhausted_entity(string fragment, string parent)
    {
        using var source = new RecordingReader(parent);
        using var input = new ParserInput(source);
        input.PushEntity(new("fragment", true, fragment, "entity", 8, 4));
        var error = Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadAll());
        Assert.Equal(ParserErrorCode.TruncatedToken, error.Code);
        Assert.Equal("entity", error.Location.BaseUri);
        Assert.Equal(0, source.Supplied);
        AssertFaulted(input, source);
    }

    [Fact]
    public void Literal_character_checks_reject_invalid_xml_and_never_join_surrogates_across_entities()
    {
        foreach (char ch in new[] { '\0', '\u0001', '\uFFFE', '\uFFFF', '\uDC00', '\uD800' })
        {
            using var source = new RecordingReader("<!ENTITY n '" + ch + "'>");
            using var input = new ParserInput(source, bufferSize: 1);
            Assert.Equal(ParserErrorCode.MalformedSubset,
                Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadAll()).Code);
            AssertFaulted(input, source);
        }
        foreach (string prefix in new[] { "<!ENTITY n '", "<!--", "<?pi " })
        {
            using var parent = new RecordingReader("\uDC00'>--><?>");
            using var split = new ParserInput(parent);
            split.PushEntity(new("fragment", true, prefix + "\uD800"));
            Assert.Equal(ParserErrorCode.TruncatedToken,
                Assert.Throws<ParserFailure>(() => new InternalSubsetReader(split).ReadAll()).Code);
            Assert.Equal(0, parent.Supplied);
            AssertFaulted(split, parent);
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public void Broken_reader_counts_terminally_fault_without_publication(int count)
    {
        using var source = new BrokenReader(count);
        using var input = new ParserInput(source);
        Assert.Throws<IOException>(() => input.Read());
        Assert.Equal(ParserInputState.Error, input.State);
        Assert.Equal(-1, input.Read());
        Assert.Equal(1, source.Calls);
    }

    [Fact]
    public void Source_exceptions_and_location_overflow_are_terminal()
    {
        using var source = new RecordingReader("x") { BeforeRead = () => throw new IOException("injected") };
        using var input = new ParserInput(source);
        Assert.Equal("injected", Assert.Throws<IOException>(() => input.Read()).Message);
        AssertFaulted(input, source);

        using var second = new StringReader("");
        using var located = new ParserInput(second);
        located.PushEntity(new("location", false, "x", Column: int.MaxValue));
        Assert.Equal(ParserErrorCode.LocationLimit, Assert.Throws<ParserFailure>(() => located.Read()).Code);
        Assert.Equal(ParserInputState.Error, located.State);
        Assert.Equal(-1, located.Read());
    }

    [Theory]
    [InlineData("peek", false)]
    [InlineData("peek", true)]
    [InlineData("read", false)]
    [InlineData("read", true)]
    [InlineData("push", false)]
    [InlineData("push", true)]
    [InlineData("pop", false)]
    [InlineData("pop", true)]
    [InlineData("dispose", false)]
    [InlineData("dispose", true)]
    [InlineData("callback", false)]
    [InlineData("callback", true)]
    public void Source_callbacks_cannot_reenter_or_hide_a_terminal_failure(string operation, bool swallow)
    {
        using var source = new RecordingReader("x") { SwallowCallbackError = swallow };
        using var input = new ParserInput(source);
        source.BeforeRead = operation switch
        {
            "peek" => () => input.Peek(),
            "read" => () => input.Read(),
            "push" => () => input.PushEntity(new("callback", false, "")),
            "pop" => () => input.PopEntity(),
            "dispose" => () => input.Dispose(),
            _ => () => input.InvokeCallback(() => { })
        };
        Assert.Equal(ParserErrorCode.ReentrantOperation, Assert.Throws<ParserFailure>(() => input.Read()).Code);
        Assert.Equal(0, input.Budget.DocumentCharacters);
        AssertFaulted(input, source);
    }

    [Fact]
    public void Experimental_assembly_does_not_shadow_framework_xml_types_or_depend_on_production()
    {
        var assembly = typeof(ParserInput).Assembly;
        // Identity-only migration: the historical parser is now internal to shipping Core.
        Assert.Same(typeof(System.Text.Xml.CoreXmlReader).Assembly, assembly);
        Assert.False(typeof(ParserInput).IsVisible);
        Assert.DoesNotContain(assembly.GetExportedTypes(), type => type.Namespace is
            "System.Xml" or "System.Text.Xml.Internal.Reader");
        Assert.DoesNotContain(assembly.GetReferencedAssemblies(), a => string.Equals(a.Name, "System.Text.Xml.Reader.Experimental", StringComparison.Ordinal));
        Assert.Equal(typeof(System.Text.Xml.XmlProcessingException), typeof(ParserFailure).BaseType);
    }

    [Theory]
    [InlineData("&#65;&#x42;&#00067;", "ABC")]
    [InlineData("a\r\nb\rc\nd\t", "a\nb\nc\nd\t")]
    [InlineData("&#13;&#xD;&#10;&#9;", "\r\r\n\t")]
    [InlineData("&#x1f600;&#128512;", "😀😀")]
    [InlineData("&#x10FFFF;", "\U0010FFFF")]
    [InlineData("&#x1FFFE;", "\U0001FFFE")]
    [InlineData("&#34;&#39;&#37;&#38;&#60;&#62;", "\"'%&<>")]
    [InlineData("&amp; &lt; &gt; &quot; &apos;", "&amp; &lt; &gt; &quot; &apos;")]
    [InlineData("&forward;&e;", "&forward;&e;")]
    [InlineData("&#38;#13;", "&#13;")]
    [InlineData("&#37;unused;", "%unused;")]
    [InlineData("<tag>text</tag>", "<tag>text</tag>")]
    public void Entity_values_decode_only_character_references_once(string literal, string replacement)
    {
        foreach (int buffer in new[] { 1, 2, 7, 64 })
        {
            using var source = new RecordingReader("<!ENTITY e \"" + literal + "\">", maxChunk: 3);
            using var input = new ParserInput(source, bufferSize: buffer);
            Assert.Equal(replacement, new InternalSubsetReader(input).ReadAll()[("e", false)].Text);
            if (string.Equals(literal, "&forward;&e;", StringComparison.Ordinal))
            {
                using var bound = new ParserInput(new StringReader("<!ENTITY e '" + literal + "'><!ENTITY forward 'bound'>"), bufferSize: buffer);
                Assert.Equal(replacement, new InternalSubsetReader(bound).ReadAll()[("e", false)].Text);
                Assert.Equal(0, bound.Budget.EntityCharacters);
            }
            Assert.Equal(0, input.Budget.EntityCharacters); // Construction is not expansion.
        }
    }

    [Theory]
    [InlineData("&#;")]
    [InlineData("&#x;")]
    [InlineData("&#X41;")]
    [InlineData("&#-1;")]
    [InlineData("&# +1;")]
    [InlineData("&#xG;")]
    [InlineData("&#0;")]
    [InlineData("&#1;")]
    [InlineData("&#xB;")]
    [InlineData("&#xD800;")]
    [InlineData("&#xDC00;")]
    [InlineData("&#xFFFE;")]
    [InlineData("&#xFFFF;")]
    [InlineData("&#x110000;")]
    [InlineData("&#999999999999999999999999;")]
    [InlineData("&;")]
    [InlineData("&a:b;")]
    [InlineData("&1bad;")]
    [InlineData("&amp")]
    [InlineData("&#65")]
    public void Invalid_value_references_are_malformed_not_repaired(string literal)
    {
        using var source = new RecordingReader("<!ENTITY e \"" + literal + "\">");
        using var input = new ParserInput(source, bufferSize: 1);
        Assert.Equal(string.Equals(literal, "&a:b;", StringComparison.Ordinal) ? ParserErrorCode.ColonInGeneralEntityReference : ParserErrorCode.MalformedSubset,
            Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadAll()).Code);
        AssertFaulted(input, source);
    }

    [Theory]
    [InlineData("A&#xD;B", "A\rB")]
    [InlineData("A\r\nB", "A\nB")]
    [InlineData("&#x1f600;", "😀")]
    [InlineData("&amp;|&lt;|&later;", "&|<|tail")]
    public void New_entity_value_fixtures_have_expected_native_content(string literal, string content)
    {
        string subset = "<!ENTITY e \"" + literal + "\"><!ENTITY later 'tail'>";
        using var source = new StringReader(subset);
        using var input = new ParserInput(source, bufferSize: 1);
        var entities = new InternalSubsetReader(input).ReadAll();
        Assert.Equal(literal.Contains("&later;", StringComparison.Ordinal) ? literal : content, entities[("e", false)].Text);
        using var document = new StringReader("<!DOCTYPE r [" + subset + "]><r>&e;</r>");
        using var native = XmlReader.Create(document, new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null });
        Assert.Equal(content, XDocument.Load(native).Root!.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(64)]
    public void Comment_and_PI_callbacks_match_native_markup_values_across_refills(int buffer)
    {
        const string markup = "\r\n<!--a-b &amp; %unknown; \r\n😀--><?target \t\r\nv??x &#13; &amp; %unknown; \rX?><?xml-stylesheet?><?empty ?><!---->";
        var actual = new List<(XmlNodeType Type, string Name, string Value)>();
        var origins = new List<SourceLocation>();
        using var source = new RecordingReader(markup, maxChunk: 2);
        using var input = new ParserInput(source, bufferSize: buffer, baseUri: "subset");
        var entities = new InternalSubsetReader(input,
            (value, location) => { actual.Add((XmlNodeType.Comment, "", value)); origins.Add(location); },
            (name, value, location) => { actual.Add((XmlNodeType.ProcessingInstruction, name, value)); origins.Add(location); }).ReadAll();
        Assert.Empty(entities);
        Assert.Equal(5, actual.Count);
        Assert.Equal("a-b &amp; %unknown; \n😀", actual[0].Value);
        Assert.Equal("v??x &#13; &amp; %unknown; \nX", actual[1].Value);
        Assert.Equal(new SourceLocation("subset", 2, 1, 0), origins[0]); // Opening '<', not value location.
        Assert.All(origins, location => { Assert.Equal("subset", location.BaseUri); Assert.Equal(0, location.EntityId); });
        var expected = new List<(XmlNodeType, string, string)>();
        using var native = XmlReader.Create(new StringReader(markup + "<r/>"));
        while (native.Read())
            if (native.NodeType is XmlNodeType.Comment or XmlNodeType.ProcessingInstruction)
                expected.Add((native.NodeType, native.Name, native.Value));
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Internal_PE_boundaries_separate_complete_markup_and_charge_only_replacement_text(bool denyLastExpansion)
    {
        const string subset = "<!ENTITY % leaf \"<!--leaf--><?p leaf?><!ENTITY answer 'A&#38;#x42;'>\">"
            + "<!ENTITY % mid '&#37;leaf;'><!ENTITY % empty ''>%empty;%mid;%leaf;";
        const string leaf = "<!--leaf--><?p leaf?><!ENTITY answer 'A&#x42;'>";
        long expanded = "%leaf;".Length + 2 * leaf.Length;
        var origins = new List<SourceLocation>();
        int callbacks = 0;
        using var source = new RecordingReader(subset);
        using var input = new ParserInput(source, entityLimit: expanded - (denyLastExpansion ? 1 : 0), bufferSize: 1, baseUri: "subset");
        var lexer = new InternalSubsetReader(input,
            (_, location) => { callbacks++; origins.Add(location); },
            (_, _, location) => { callbacks++; origins.Add(location); });
        if (denyLastExpansion)
        {
            Assert.Equal(ParserErrorCode.EntityLimit, Assert.Throws<ParserFailure>(() => lexer.ReadAll()).Code);
            Assert.Equal("%leaf;".Length + leaf.Length, input.Budget.EntityCharacters);
            Assert.Equal(2, callbacks); // No callback for a rejected replacement.
            AssertFaulted(input, source);
        }
        else
        {
            var entities = lexer.ReadAll();
            Assert.Equal("AB", entities[("answer", false)].Text);
            Assert.Equal(4, callbacks);
            Assert.Equal(origins[0].EntityId, origins[1].EntityId);
            Assert.NotEqual(origins[0].EntityId, origins[2].EntityId);
            Assert.All(origins, location => { Assert.Equal("subset", location.BaseUri); Assert.True(location.EntityId > 0); });
            Assert.Equal(expanded, input.Budget.EntityCharacters);
            Assert.Equal(subset.Length + expanded, input.Budget.DocumentCharacters);
        }
    }

    [Theory]
    [InlineData("&#13;", "\r")]
    [InlineData("&#13;&#10;", "\r\n")]
    public void Already_normalized_PE_text_preserves_character_reference_line_endings(string reference, string expected)
    {
        string subset = "<!ENTITY % defs \"<!ENTITY e '" + reference + "'><!--" + reference + "--><?pi a" + reference + "x?>\">%defs;";
        string? comment = null, pi = null;
        using var source = new StringReader(subset);
        using var input = new ParserInput(source, bufferSize: 1);
        var entities = new InternalSubsetReader(input, (value, _) => comment = value, (_, value, _) => pi = value).ReadAll();
        Assert.Equal(expected, entities[("e", false)].Text);
        Assert.Equal(expected, comment);
        Assert.Equal("a" + expected + "x", pi);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Actual_PE_reference_cycles_are_rejected_when_they_are_expanded(bool indirect)
    {
        string subset = "<!ENTITY % a '&#37;" + (indirect ? "b" : "a") + ";'><!ENTITY % b '&#37;a;'>%a;";
        using var source = new RecordingReader(subset);
        using var input = new ParserInput(source, bufferSize: 1);
        Assert.Equal(ParserErrorCode.RecursiveEntity, Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadAll()).Code);
        AssertFaulted(input, source);
    }

    [Theory]
    [InlineData("peek", false)]
    [InlineData("peek", true)]
    [InlineData("read", false)]
    [InlineData("read", true)]
    [InlineData("push", false)]
    [InlineData("push", true)]
    [InlineData("pop", false)]
    [InlineData("pop", true)]
    [InlineData("dispose", false)]
    [InlineData("dispose", true)]
    [InlineData("callback", false)]
    [InlineData("callback", true)]
    public void Markup_callbacks_cannot_reenter_or_swallow_input_failures(string operation, bool swallow)
    {
        foreach (string markup in new[] { "<!--first--><?later?>", "<?first?><!--later-->" })
        {
            using var source = new RecordingReader(markup);
            using var input = new ParserInput(source, bufferSize: 1);
            int callbacks = 0;
            Action action = operation switch
            {
                "peek" => () => input.Peek(),
                "read" => () => input.Read(),
                "push" => () => input.PushEntity(new("callback", false, "")),
                "pop" => () => input.PopEntity(),
                "dispose" => () => input.Dispose(),
                _ => () => input.InvokeCallback(() => { })
            };
            void Callback()
            {
                callbacks++;
                try { action(); } catch when (swallow) { }
            }
            var lexer = new InternalSubsetReader(input, (_, _) => Callback(), (_, _, _) => Callback());
            Assert.Equal(ParserErrorCode.ReentrantOperation, Assert.Throws<ParserFailure>(() => lexer.ReadAll()).Code);
            Assert.Equal(1, callbacks);
            Assert.Throws<InvalidOperationException>(() => lexer.ReadAll());
            AssertFaulted(input, source);
        }
    }

    [Theory]
    [InlineData("<!--first--><?later?>")]
    [InlineData("<?first?><!--later-->")]
    public void Callback_exceptions_are_preserved_and_terminal(string markup)
    {
        using var source = new RecordingReader(markup);
        using var input = new ParserInput(source, bufferSize: 1);
        var injected = new IOException("callback failure");
        int callbacks = 0;
        void Callback() { callbacks++; throw injected; }
        Assert.Same(injected, Assert.Throws<IOException>(() => new InternalSubsetReader(input, (_, _) => Callback(), (_, _, _) => Callback()).ReadAll()));
        Assert.Equal(1, callbacks);
        AssertFaulted(input, source);
    }

    [Theory]
    [InlineData("<!--a--b-->")]
    [InlineData("<!--a--->")]
    [InlineData("<!--a--")]
    [InlineData("<?pi data?")]
    public void Incomplete_or_malformed_markup_does_not_emit_a_callback(string markup)
    {
        using var source = new RecordingReader(markup);
        using var input = new ParserInput(source, bufferSize: 1);
        int callbacks = 0;
        Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input, (_, _) => callbacks++, (_, _, _) => callbacks++).ReadAll());
        Assert.Equal(0, callbacks);
        AssertFaulted(input, source);
    }

    [Fact]
    public void Shared_character_checks_cover_comments_and_PI_data_and_long_references_remain_bounded()
    {
        foreach (char ch in new[] { '\0', '\u0001', '\uFFFE', '\uFFFF', '\uDC00', '\uD800' })
        foreach (string markup in new[] { "<!--" + ch + "-->", "<?pi " + ch + "?>" })
        {
            using var source = new RecordingReader(markup);
            using var input = new ParserInput(source, bufferSize: 1);
            Assert.Equal(ParserErrorCode.MalformedSubset,
                Assert.Throws<ParserFailure>(() => new InternalSubsetReader(input).ReadAll()).Code);
            AssertFaulted(input, source);
        }

        using var largeSource = new RecordingReader("<!ENTITY e '&#" + new string('0', 1024) + "65;'>");
        using var bounded = new ParserInput(largeSource, documentLimit: 128, bufferSize: 1);
        Assert.Equal(ParserErrorCode.DocumentLimit, Assert.Throws<ParserFailure>(() => new InternalSubsetReader(bounded).ReadAll()).Code);
        Assert.Equal(128, bounded.Budget.DocumentCharacters);
        AssertFaulted(bounded, largeSource);
    }

    private static string DrainFrame(ParserInput input)
    {
        var result = new StringBuilder();
        int ch;
        while ((ch = input.Read()) >= 0) result.Append((char)ch);
        return result.ToString();
    }

    private static string ExpandScript(ParserInput input, Dictionary<string, EntityDefinition> entities)
    {
        var result = new StringBuilder();
        while (true)
        {
            int ch = input.Peek();
            if (ch < 0)
            {
                if (input.InEntity) { input.PopEntity(); continue; }
                return result.ToString();
            }
            if (input.Read() != '&') { result.Append((char)ch); continue; }
            var name = new StringBuilder();
            while ((ch = input.Read()) >= 0 && ch != ';') name.Append((char)ch);
            if (ch < 0) input.Throw(ParserErrorCode.TruncatedToken, "Truncated scripted reference.");
            input.PushEntity(entities[name.ToString()]);
        }
    }

    private static void AssertFaulted(ParserInput input, RecordingReader source)
    {
        int calls = source.Requests.Count;
        Assert.Equal(ParserInputState.Error, input.State);
        Assert.Equal(0, input.EntityDepth);
        Assert.Equal(0, input.BufferedCharacters);
        Assert.Equal(-1, input.Peek());
        Assert.Equal(-1, input.Read());
        Assert.Equal(calls, source.Requests.Count);
        Assert.Throws<InvalidOperationException>(() => input.PushEntity(new("later", false, "")));
        Assert.Throws<InvalidOperationException>(() => input.PopEntity());
        input.Dispose();
        input.Dispose();
        Assert.Equal(ParserInputState.Closed, input.State);
        Assert.False(source.IsDisposed);
    }

    internal sealed class RecordingReader(string text, int maxChunk = int.MaxValue) : StringReader(text)
    {
        internal List<int> Requests { get; } = [];
        internal int Supplied { get; private set; }
        internal bool IsDisposed { get; private set; }
        internal Action? BeforeRead { get; set; }
        internal bool SwallowCallbackError { get; set; }

        public override int Read(char[] buffer, int index, int count)
        {
            Requests.Add(count);
            var callback = BeforeRead;
            BeforeRead = null;
            try { callback?.Invoke(); }
            catch when (SwallowCallbackError) { }
            int read = base.Read(buffer, index, Math.Min(count, maxChunk));
            Supplied += read;
            return read;
        }

        protected override void Dispose(bool disposing) { IsDisposed = true; base.Dispose(disposing); }
    }

    private sealed class BrokenReader(int count) : TextReader
    {
        internal int Calls { get; private set; }
        public override int Read(char[] buffer, int index, int length) { Calls++; return count; }
    }
}
