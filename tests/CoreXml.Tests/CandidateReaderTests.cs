using System.Text;
using CoreXml.Internal.Reader;
using System.Xml;
using System.Xml.Linq;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CandidateReaderTests
{
    [Test]
    public void Budget_is_atomic_and_cannot_overflow()
    {
        var budget = new CharacterBudget(long.MaxValue, long.MaxValue);
        budget.TryCharge(long.MaxValue - 1, true, out _).ShouldBeTrue();
        budget.TryCharge(2, true, out var documentError).ShouldBeFalse();
        documentError.ShouldBe(ParserErrorCode.DocumentLimit);
        budget.DocumentCharacters.ShouldBe(long.MaxValue - 1);
        budget.EntityCharacters.ShouldBe(long.MaxValue - 1);
        budget.TryCharge(1, true, out _).ShouldBeTrue();
        budget.TryCharge(0, true, out _).ShouldBeTrue();
        budget.TryCharge(1, false, out _).ShouldBeFalse();
        budget.DocumentCharacters.ShouldBe(long.MaxValue);
        budget.EntityCharacters.ShouldBe(long.MaxValue);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => budget.TryCharge(-1, false, out _));

        var entityBudget = new CharacterBudget(100, 1);
        entityBudget.TryCharge(2, true, out var entityError).ShouldBeFalse();
        entityError.ShouldBe(ParserErrorCode.EntityLimit);
        entityBudget.DocumentCharacters.ShouldBe(0);
        entityBudget.EntityCharacters.ShouldBe(0);
    }
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(8)]
    public void Root_quota_is_charged_on_admission_with_at_most_one_excess_character(int buffer)
    {
        using var source = new RecordingReader("abcdef", maxChunk: 1);
        using var input = new Utf16ParserInput(source, documentLimit: 5, bufferSize: buffer);
        var output = new StringBuilder();
        var failure = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { int ch; while ((ch = input.Read()) >= 0) output.Append((char)ch); });
        failure.Code.ShouldBe(ParserErrorCode.DocumentLimit);
        output.ToString().ShouldBe("abcde");
        source.Supplied.ShouldBe(6);
        input.Budget.DocumentCharacters.ShouldBe(5);
        source.Requests.ShouldAllMatch(request => request.ShouldBeInRange(1,buffer));
        AssertFaulted(input, source);
    }

    [Test]
    public void Excess_read_ahead_is_rejected_before_any_of_the_batch_is_published()
    {
        using var source = new RecordingReader("abcdef");
        using var input = new Utf16ParserInput(source, documentLimit: 5, bufferSize: 64);
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => input.Peek()).Code.ShouldBe(ParserErrorCode.DocumentLimit);
        source.Requests.ShouldHaveSingleItem().ShouldBe(6);
        input.Budget.DocumentCharacters.ShouldBe(0);
        AssertFaulted(input, source);
    }
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(64)]
    public void Exact_limit_can_probe_eof_and_close_never_owns_the_input(int buffer)
    {
        using var source = new RecordingReader("abcde");
        using var input = new Utf16ParserInput(source, documentLimit: 5, bufferSize: buffer);
        DrainFrame(input).ShouldBe("abcde");
        input.State.ShouldBe(ParserInputState.EndOfInput);
        input.Budget.DocumentCharacters.ShouldBe(5);
        input.Budget.EntityCharacters.ShouldBe(0);
        source.Requests[^1].ShouldBe(1);
        int calls = source.Requests.Count;
        input.Read().ShouldBe(-1);
        source.Requests.Count.ShouldBe(calls);
        input.Dispose();
        input.Dispose();
        input.State.ShouldBe(ParserInputState.Closed);
        source.IsDisposed.ShouldBeFalse();
    }
    [TestCase(13,10,"")]
    [TestCase(12,10,"DocumentLimit")]
    [TestCase(13,9,"EntityLimit")]
    public void Nested_replacement_syntax_and_repeated_invocations_are_eagerly_charged(int document, int entities, string error)
    {
        // Scripted general-content expansion exercises accounting, not a full document grammar.
        using var source = new RecordingReader("&a;");
        using var input = new Utf16ParserInput(source, documentLimit: document, entityLimit: entities);
        var definitions = new Dictionary<string, EntityDefinition>(StringComparer.Ordinal)
        {
            ["a"] = new("a", false, "&b;&b;"), ["b"] = new("b", false, "xy")
        };
        if (error.Length == 0)
        {
            ExpandScript(input, definitions).ShouldBe("xyxy");
            input.Budget.DocumentCharacters.ShouldBe(13); // root3 + a6 + b2 + b2
            input.Budget.EntityCharacters.ShouldBe(10);
        }
        else
        {
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => ExpandScript(input, definitions)).Code.ShouldBe(Enum.Parse<ParserErrorCode>(error));
            input.Budget.DocumentCharacters.ShouldBe(11);
            input.Budget.EntityCharacters.ShouldBe(8);
            AssertFaulted(input, source);
        }
    }

    [Test]
    public void Complete_parent_state_survives_nested_empty_and_reused_entities()
    {
        using var source = new RecordingReader("R\r\nS");
        using var input = new Utf16ParserInput(source, bufferSize: 8, baseUri: "root");
        input.Read().ShouldBe('R');
        input.Read().ShouldBe('\r');
        var parent = input.Location;
        parent.ShouldBe(new SourceLocation("root", 2, 1, 0));
        input.BufferedCharacters.ShouldBe(2);
        input.SourceExhausted.ShouldBeFalse();
        input.EolNormalized.ShouldBeFalse();
        input.EntityDepth.ShouldBe(0);

        input.PushEntity(new("a", false, "a\r\n", "entity:a", 5, 7));
        long firstId = input.Location.EntityId;
        input.SourceExhausted.ShouldBeTrue(); // Source EOF does not mean the buffered replacement is consumed.
        input.EolNormalized.ShouldBeTrue();
        input.Read().ShouldBe('a');
        var suspended = input.Location;
        input.PushEntity(new("b", true, "", "entity:b", 20, 2));
        input.EntityDepth.ShouldBe(2);
        input.Location.EntityId.ShouldNotBe(firstId);
        input.Read().ShouldBe(-1);
        input.Read().ShouldBe(-1);
        input.State.ShouldBe(ParserInputState.Active);
        input.PopEntity();
        input.Location.ShouldBe(suspended);
        input.Read().ShouldBe('\r');
        input.Read().ShouldBe('\n');
        input.Location.Line.ShouldBe(6);
        input.Peek().ShouldBe(-1);
        input.PopEntity();
        input.Location.ShouldBe(parent);
        input.BufferedCharacters.ShouldBe(2);
        input.EolNormalized.ShouldBeFalse();
        input.SourceExhausted.ShouldBeFalse();

        input.PushEntity(new("a", false, "A"));
        input.Location.EntityId.ShouldNotBe(firstId);
        input.Read().ShouldBe('A');
        input.PopEntity();
        input.Read().ShouldBe('\n'); // Restored PreviousCr avoids counting CRLF twice.
        input.Location.Line.ShouldBe(2);
        input.Read().ShouldBe('S');
        input.Location.ShouldBe(new SourceLocation("root", 2, 2, 0));
        input.Read().ShouldBe(-1);
        input.Budget.DocumentCharacters.ShouldBe(8);
        input.Budget.EntityCharacters.ShouldBe(4);
    }

    [Test]
    public void Entity_kind_depth_and_premature_pop_have_distinct_semantics()
    {
        using var source = new RecordingReader("");
        using var input = new Utf16ParserInput(source, entityDepthLimit: 2);
        input.PushEntity(new("same", false, "x"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => input.PopEntity());
        input.State.ShouldBe(ParserInputState.Active);
        input.PushEntity(new("same", true, ""));
        input.EntityDepth.ShouldBe(2);
        input.PopEntity();
        input.Read().ShouldBe('x');
        input.PopEntity();

        input.PushEntity(new("a", false, ""));
        input.PushEntity(new("b", false, ""));
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => input.PushEntity(new("c", false, ""))).Code.ShouldBe(ParserErrorCode.EntityNestingLimit);
        AssertFaulted(input, source);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Logical_entity_identity_detects_direct_and_indirect_cycles(bool indirect)
    {
        using var source = new RecordingReader("&a;");
        using var input = new Utf16ParserInput(source);
        var entities = new Dictionary<string, EntityDefinition>(StringComparer.Ordinal)
        {
            ["a"] = new("a", false, indirect ? "&b;" : "&a;"), ["b"] = new("b", false, "&a;")
        };
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => ExpandScript(input, entities)).Code.ShouldBe(ParserErrorCode.RecursiveEntity);
        AssertFaulted(input, source);

        using var anotherSource = new StringReader("");
        using var another = new Utf16ParserInput(anotherSource);
        another.PushEntity(new("same", false, ""));
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => another.PushEntity(new("same", false, "new instance"))).Code.ShouldBe(ParserErrorCode.RecursiveEntity);
    }
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(7)]
    [TestCase(64)]
    public void Supported_lexical_slice_matches_native_entity_content_across_refills(int buffer)
    {
        const string subset = "<!ENTITY % defs \"<!ENTITY result 'ok'>\">\r\n%defs;\r\n<!ENTITY tail '😀\r\nx'>";
        using var source = new RecordingReader(subset, maxChunk: 2);
        using var input = new Utf16ParserInput(source, bufferSize: buffer, baseUri: "subset");
        var lexer = new InternalSubsetReader(input);
        var entities = lexer.ReadAll();
        entities.Count.ShouldBe(3);
        entities[("result", false)].Text.ShouldBe("ok");
        entities[("tail", false)].Text.ShouldBe("😀\nx");
        input.State.ShouldBe(ParserInputState.EndOfInput);

        using var document = new StringReader("<!DOCTYPE r [" + subset + "]><r>&result;|&tail;</r>");
        using var native = XmlReader.Create(document, new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null });
        XDocument.Load(native).Root!.Value.ShouldBe(entities[("result", false)].Text + "|" + entities[("tail", false)].Text);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => lexer.ReadAll());
        var mutable = entities.ShouldBeAssignableTo<IDictionary<(string, bool), EntityDefinition>>();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => mutable.Add(("new", false), new("new", false, "")));
    }

    [Test]
    public void Declaration_precedence_kind_and_value_origin_are_preserved()
    {
        const string subset = "<!ENTITY SYSTEM 'first'><!ENTITY SYSTEM 'second'><!ENTITY % SYSTEM 'parameter'>\r\n<!ENTITY PUBLIC 'value'>";
        using var source = new StringReader(subset);
        using var input = new Utf16ParserInput(source, bufferSize: 1, baseUri: "decls");
        var entities = new InternalSubsetReader(input).ReadAll();
        entities[("SYSTEM", false)].Text.ShouldBe("first");
        entities[("SYSTEM", true)].Text.ShouldBe("parameter");
        entities[("PUBLIC", false)].Text.ShouldBe("value");
        entities[("PUBLIC", false)].BaseUri.ShouldBe("decls");
        entities[("PUBLIC", false)].Line.ShouldBe(2);
        entities[("PUBLIC", false)].Column.ShouldBe(18); // First value character, after its quote.
    }
    [TestCase("<!ENTITY n SYSTEM 'file:///never-open'>")]
    [TestCase("<!ENTITY n PUBLIC 'id' 'https://example.invalid/never-open'>")]
    [TestCase("<!ENTITY % n SYSTEM 'file:///never-open'>")]
    public void Unused_external_declarations_publish_inert_metadata_not_empty_expansions(string subset)
    {
        using var source = new RecordingReader(subset);
        using var input = new Utf16ParserInput(source, bufferSize: 1);
        var entity = (new InternalSubsetReader(input).ReadAll()).ShouldHaveSingleItem().Value;
        entity.IsExternal.ShouldBeTrue();
        entity.Text.ShouldBeEmpty();
        entity.SystemId.ShouldNotBeNull();
        input.State.ShouldBe(ParserInputState.EndOfInput);
        source.IsDisposed.ShouldBeFalse();
    }
    [TestCase("<!ENTITY é 'x'>")]
    [TestCase("<!ENTITY aſ 'x'>")]
    [TestCase("<!ENTITY n '&é;'>")]
    [TestCase("<?é data?>")]
    public void Fifth_edition_names_in_entity_declarations_references_and_PI_are_supported(string subset)
    {
        using var source = new RecordingReader(subset);
        using var input = new Utf16ParserInput(source, bufferSize: 1);
        if (subset.Contains("&é;", StringComparison.Ordinal))
        {
            var entities = new InternalSubsetReader(input).ReadAll();
            entities[("n", false)].Text.ShouldBe("&é;");
            input.Budget.EntityCharacters.ShouldBe(0);
            using var bound = new Utf16ParserInput(new StringReader("<!ENTITY n '&é;'><!ENTITY é 'x'>"), bufferSize: 1);
            new InternalSubsetReader(bound).ReadAll()[("n", false)].Text.ShouldBe("&é;");
        }
        else
        {
            new InternalSubsetReader(input).ReadAll();
            input.State.ShouldBe(ParserInputState.EndOfInput);
        }
        source.IsDisposed.ShouldBeFalse();
    }
    [TestCase("%missing;","MissingPriorParameterEntityBinding")]
    [TestCase("<!ENTITY 1bad 'x'>","MalformedSubset")]
    [TestCase("<!ENTITY a:b 'x'>","ColonInDtdDeclarationName")]
    [TestCase("<!ENTITY :a 'x'>","ColonInDtdDeclarationName")]
    [TestCase("<!ENTITY %n 'x'>","MalformedSubset")]
    [TestCase("<!ENTITY n '%p;'>","MalformedSubset")]
    [TestCase("<!ENTITY % p 'text'><!ENTITY n '%p;'>","MalformedSubset")]
    [TestCase("<!ENTITY % defs \"<!ENTITY n '&#37;p;'>\">%defs;","MalformedSubset")]
    [TestCase("<!--a--b-->","MalformedSubset")]
    [TestCase("<!--a--->","MalformedSubset")]
    [TestCase("<?xml?>","MalformedSubset")]
    [TestCase("<?XmL ?>","MalformedSubset")]
    [TestCase("<?p:data?>","ColonInProcessingInstructionTarget")]
    [TestCase("<?1bad?>","MalformedSubset")]
    [TestCase("<?pi/data?>","MalformedSubset")]
    [TestCase("<?pi?x?>","MalformedSubset")]
    [TestCase("<!-","TruncatedToken")]
    [TestCase("<!--x--","TruncatedToken")]
    [TestCase("<?pi x?","TruncatedToken")]
    [TestCase("<?pi","TruncatedToken")]
    [TestCase("<!ENTITY n '&#x4","TruncatedToken")]
    [TestCase("<!ENTITY n '&am","TruncatedToken")]
    [TestCase("<!ENTITY n 'x'x>","MalformedSubset")]
    [TestCase("<","TruncatedToken")]
    [TestCase("<!ENT","TruncatedToken")]
    [TestCase("<!ENTITY n","TruncatedToken")]
    [TestCase("<!ENTITY n 'x","TruncatedToken")]
    [TestCase("<!ENTITY n 'x'","TruncatedToken")]
    [TestCase("%name","TruncatedToken")]
    public void Malformed_and_truncated_inputs_have_structured_errors(string subset, string code)
    {
        using var source = new RecordingReader(subset);
        using var input = new Utf16ParserInput(source, bufferSize: 1);
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadAll());
        error.Code.ShouldBe(Enum.Parse<ParserErrorCode>(code));
        (error.LineNumber > 0).ShouldBeTrue();
        AssertFaulted(input, source);
    }
    [TestCase("<!ENT","ITY n 'x'>")]
    [TestCase("<!ENTITY n"," 'x'>")]
    [TestCase("<!ENTITY n 'x","'>")]
    [TestCase("%name",";")]
    [TestCase("<!ENTITY n '&#x4","1;'>")]
    [TestCase("<!ENTITY n '&am","p;'>")]
    [TestCase("<!--x--",">")]
    [TestCase("<?pi x?",">")]
    [TestCase("<?p","i?>")]
    [TestCase("<!ENTITY n 'x'",">")]
    public void Parent_text_cannot_complete_a_token_from_an_exhausted_entity(string fragment, string parent)
    {
        using var source = new RecordingReader(parent);
        using var input = new Utf16ParserInput(source);
        input.PushEntity(new("fragment", true, fragment, "entity", 8, 4));
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadAll());
        error.Code.ShouldBe(ParserErrorCode.TruncatedToken);
        error.Location.BaseUri.ShouldBe("entity");
        source.Supplied.ShouldBe(0);
        AssertFaulted(input, source);
    }

    [Test]
    public void Literal_character_checks_reject_invalid_xml_and_never_join_surrogates_across_entities()
    {
        foreach (char ch in new[] { '\0', '\u0001', '\uFFFE', '\uFFFF', '\uDC00', '\uD800' })
        {
            using var source = new RecordingReader("<!ENTITY n '" + ch + "'>");
            using var input = new Utf16ParserInput(source, bufferSize: 1);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadAll()).Code.ShouldBe(ParserErrorCode.MalformedSubset);
            AssertFaulted(input, source);
        }
        foreach (string prefix in new[] { "<!ENTITY n '", "<!--", "<?pi " })
        {
            using var parent = new RecordingReader("\uDC00'>--><?>");
            using var split = new Utf16ParserInput(parent);
            split.PushEntity(new("fragment", true, prefix + "\uD800"));
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(split).ReadAll()).Code.ShouldBe(ParserErrorCode.TruncatedToken);
            parent.Supplied.ShouldBe(0);
            AssertFaulted(split, parent);
        }
    }
    [TestCase(-1)]
    [TestCase(int.MaxValue)]
    public void Broken_reader_counts_terminally_fault_without_publication(int count)
    {
        using var source = new BrokenReader(count);
        using var input = new Utf16ParserInput(source);
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => input.Read());
        input.State.ShouldBe(ParserInputState.Error);
        input.Read().ShouldBe(-1);
        source.Calls.ShouldBe(1);
    }

    [Test]
    public void Source_exceptions_and_location_overflow_are_terminal()
    {
        using var source = new RecordingReader("x") { BeforeRead = () => throw new IOException("injected") };
        using var input = new Utf16ParserInput(source);
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => input.Read()).Message.ShouldBe("injected");
        AssertFaulted(input, source);

        using var second = new StringReader("");
        using var located = new Utf16ParserInput(second);
        located.PushEntity(new("location", false, "x", Column: int.MaxValue));
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => located.Read()).Code.ShouldBe(ParserErrorCode.LocationLimit);
        located.State.ShouldBe(ParserInputState.Error);
        located.Read().ShouldBe(-1);
    }
    [TestCase("peek",false)]
    [TestCase("peek",true)]
    [TestCase("read",false)]
    [TestCase("read",true)]
    [TestCase("push",false)]
    [TestCase("push",true)]
    [TestCase("pop",false)]
    [TestCase("pop",true)]
    [TestCase("dispose",false)]
    [TestCase("dispose",true)]
    [TestCase("callback",false)]
    [TestCase("callback",true)]
    public void Source_callbacks_cannot_reenter_or_hide_a_terminal_failure(string operation, bool swallow)
    {
        using var source = new RecordingReader("x") { SwallowCallbackError = swallow };
        using var input = new Utf16ParserInput(source);
        source.BeforeRead = operation switch
        {
            "peek" => () => input.Peek(),
            "read" => () => input.Read(),
            "push" => () => input.PushEntity(new("callback", false, "")),
            "pop" => () => input.PopEntity(),
            "dispose" => () => input.Dispose(),
            _ => () => input.InvokeCallback(() => { })
        };
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => input.Read()).Code.ShouldBe(ParserErrorCode.ReentrantOperation);
        input.Budget.DocumentCharacters.ShouldBe(0);
        AssertFaulted(input, source);
    }

    [Test]
    public void Experimental_assembly_does_not_shadow_framework_xml_types_or_depend_on_production()
    {
        var assembly = typeof(Utf16ParserInput).Assembly;
        // Identity-only migration: the historical parser is now internal to shipping Core.
        assembly.ShouldBeSameAs(typeof(CoreXml.CoreXmlReader).Assembly);
        typeof(Utf16ParserInput).IsVisible.ShouldBeFalse();
        assembly.GetExportedTypes().Any(type => type.Namespace is
            "System.Xml" or "CoreXml.Internal.Reader").ShouldBeFalse();
        assembly.GetReferencedAssemblies().Any(a => string.Equals(a.Name, "CoreXml.Reader.Experimental", StringComparison.Ordinal)).ShouldBeFalse();
        typeof(ParserFailure).BaseType.ShouldBe(typeof(CoreXml.XmlProcessingException));
    }
    [TestCase("&#65;&#x42;&#00067;","ABC")]
    [TestCase("a\r\nb\rc\nd\t","a\nb\nc\nd\t")]
    [TestCase("&#13;&#xD;&#10;&#9;","\r\r\n\t")]
    [TestCase("&#x1f600;&#128512;","😀😀")]
    [TestCase("&#x10FFFF;","\U0010FFFF")]
    [TestCase("&#x1FFFE;","\U0001FFFE")]
    [TestCase("&#34;&#39;&#37;&#38;&#60;&#62;","\"'%&<>")]
    [TestCase("&amp; &lt; &gt; &quot; &apos;","&amp; &lt; &gt; &quot; &apos;")]
    [TestCase("&forward;&e;","&forward;&e;")]
    [TestCase("&#38;#13;","&#13;")]
    [TestCase("&#37;unused;","%unused;")]
    [TestCase("<tag>text</tag>","<tag>text</tag>")]
    public void Entity_values_decode_only_character_references_once(string literal, string replacement)
    {
        foreach (int buffer in new[] { 1, 2, 7, 64 })
        {
            using var source = new RecordingReader("<!ENTITY e \"" + literal + "\">", maxChunk: 3);
            using var input = new Utf16ParserInput(source, bufferSize: buffer);
            new InternalSubsetReader(input).ReadAll()[("e", false)].Text.ShouldBe(replacement);
            if (string.Equals(literal, "&forward;&e;", StringComparison.Ordinal))
            {
                using var bound = new Utf16ParserInput(new StringReader("<!ENTITY e '" + literal + "'><!ENTITY forward 'bound'>"), bufferSize: buffer);
                new InternalSubsetReader(bound).ReadAll()[("e", false)].Text.ShouldBe(replacement);
                bound.Budget.EntityCharacters.ShouldBe(0);
            }
            input.Budget.EntityCharacters.ShouldBe(0); // Construction is not expansion.
        }
    }
    [TestCase("&#;")]
    [TestCase("&#x;")]
    [TestCase("&#X41;")]
    [TestCase("&#-1;")]
    [TestCase("&# +1;")]
    [TestCase("&#xG;")]
    [TestCase("&#0;")]
    [TestCase("&#1;")]
    [TestCase("&#xB;")]
    [TestCase("&#xD800;")]
    [TestCase("&#xDC00;")]
    [TestCase("&#xFFFE;")]
    [TestCase("&#xFFFF;")]
    [TestCase("&#x110000;")]
    [TestCase("&#999999999999999999999999;")]
    [TestCase("&;")]
    [TestCase("&a:b;")]
    [TestCase("&1bad;")]
    [TestCase("&amp")]
    [TestCase("&#65")]
    public void Invalid_value_references_are_malformed_not_repaired(string literal)
    {
        using var source = new RecordingReader("<!ENTITY e \"" + literal + "\">");
        using var input = new Utf16ParserInput(source, bufferSize: 1);
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadAll()).Code.ShouldBe(string.Equals(literal, "&a:b;", StringComparison.Ordinal) ? ParserErrorCode.ColonInGeneralEntityReference : ParserErrorCode.MalformedSubset);
        AssertFaulted(input, source);
    }
    [TestCase("A&#xD;B","A\rB")]
    [TestCase("A\r\nB","A\nB")]
    [TestCase("&#x1f600;","😀")]
    [TestCase("&amp;|&lt;|&later;","&|<|tail")]
    public void New_entity_value_fixtures_have_expected_native_content(string literal, string content)
    {
        string subset = "<!ENTITY e \"" + literal + "\"><!ENTITY later 'tail'>";
        using var source = new StringReader(subset);
        using var input = new Utf16ParserInput(source, bufferSize: 1);
        var entities = new InternalSubsetReader(input).ReadAll();
        entities[("e", false)].Text.ShouldBe(literal.Contains("&later;", StringComparison.Ordinal) ? literal : content);
        using var document = new StringReader("<!DOCTYPE r [" + subset + "]><r>&e;</r>");
        using var native = XmlReader.Create(document, new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null });
        XDocument.Load(native).Root!.Value.ShouldBe(content);
    }
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(7)]
    [TestCase(64)]
    public void Comment_and_PI_callbacks_match_native_markup_values_across_refills(int buffer)
    {
        const string markup = "\r\n<!--a-b &amp; %unknown; \r\n😀--><?target \t\r\nv??x &#13; &amp; %unknown; \rX?><?xml-stylesheet?><?empty ?><!---->";
        var actual = new List<(XmlNodeType Type, string Name, string Value)>();
        var origins = new List<SourceLocation>();
        using var source = new RecordingReader(markup, maxChunk: 2);
        using var input = new Utf16ParserInput(source, bufferSize: buffer, baseUri: "subset");
        var entities = new InternalSubsetReader(input,
            (value, location) => { actual.Add((XmlNodeType.Comment, "", value)); origins.Add(location); },
            (name, value, location) => { actual.Add((XmlNodeType.ProcessingInstruction, name, value)); origins.Add(location); }).ReadAll();
        entities.ShouldBeEmpty();
        actual.Count.ShouldBe(5);
        actual[0].Value.ShouldBe("a-b &amp; %unknown; \n😀");
        actual[1].Value.ShouldBe("v??x &#13; &amp; %unknown; \nX");
        origins[0].ShouldBe(new SourceLocation("subset", 2, 1, 0)); // Opening '<', not value location.
        origins.ShouldAllMatch(location => { location.BaseUri.ShouldBe("subset"); location.EntityId.ShouldBe(0); });
        var expected = new List<(XmlNodeType, string, string)>();
        using var native = XmlReader.Create(new StringReader(markup + "<r/>"));
        while (native.Read())
            if (native.NodeType is XmlNodeType.Comment or XmlNodeType.ProcessingInstruction)
                expected.Add((native.NodeType, native.Name, native.Value));
        actual.ShouldBe(expected);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Internal_PE_boundaries_separate_complete_markup_and_charge_only_replacement_text(bool denyLastExpansion)
    {
        const string subset = "<!ENTITY % leaf \"<!--leaf--><?p leaf?><!ENTITY answer 'A&#38;#x42;'>\">"
            + "<!ENTITY % mid '&#37;leaf;'><!ENTITY % empty ''>%empty;%mid;%leaf;";
        const string leaf = "<!--leaf--><?p leaf?><!ENTITY answer 'A&#x42;'>";
        long expanded = "%leaf;".Length + 2 * leaf.Length;
        var origins = new List<SourceLocation>();
        int callbacks = 0;
        using var source = new RecordingReader(subset);
        using var input = new Utf16ParserInput(source, entityLimit: expanded - (denyLastExpansion ? 1 : 0), bufferSize: 1, baseUri: "subset");
        var lexer = new InternalSubsetReader(input,
            (_, location) => { callbacks++; origins.Add(location); },
            (_, _, location) => { callbacks++; origins.Add(location); });
        if (denyLastExpansion)
        {
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => lexer.ReadAll()).Code.ShouldBe(ParserErrorCode.EntityLimit);
            input.Budget.EntityCharacters.ShouldBe("%leaf;".Length + leaf.Length);
            callbacks.ShouldBe(2); // No callback for a rejected replacement.
            AssertFaulted(input, source);
        }
        else
        {
            var entities = lexer.ReadAll();
            entities[("answer", false)].Text.ShouldBe("AB");
            callbacks.ShouldBe(4);
            origins[1].EntityId.ShouldBe(origins[0].EntityId);
            origins[2].EntityId.ShouldNotBe(origins[0].EntityId);
            origins.ShouldAllMatch(location => { location.BaseUri.ShouldBe("subset"); (location.EntityId > 0).ShouldBeTrue(); });
            input.Budget.EntityCharacters.ShouldBe(expanded);
            input.Budget.DocumentCharacters.ShouldBe(subset.Length + expanded);
        }
    }
    [TestCase("&#13;","\r")]
    [TestCase("&#13;&#10;","\r\n")]
    public void Already_normalized_PE_text_preserves_character_reference_line_endings(string reference, string expected)
    {
        string subset = "<!ENTITY % defs \"<!ENTITY e '" + reference + "'><!--" + reference + "--><?pi a" + reference + "x?>\">%defs;";
        string? comment = null, pi = null;
        using var source = new StringReader(subset);
        using var input = new Utf16ParserInput(source, bufferSize: 1);
        var entities = new InternalSubsetReader(input, (value, _) => comment = value, (_, value, _) => pi = value).ReadAll();
        entities[("e", false)].Text.ShouldBe(expected);
        comment.ShouldBe(expected);
        pi.ShouldBe("a" + expected + "x");
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Actual_PE_reference_cycles_are_rejected_when_they_are_expanded(bool indirect)
    {
        string subset = "<!ENTITY % a '&#37;" + (indirect ? "b" : "a") + ";'><!ENTITY % b '&#37;a;'>%a;";
        using var source = new RecordingReader(subset);
        using var input = new Utf16ParserInput(source, bufferSize: 1);
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadAll()).Code.ShouldBe(ParserErrorCode.RecursiveEntity);
        AssertFaulted(input, source);
    }
    [TestCase("peek",false)]
    [TestCase("peek",true)]
    [TestCase("read",false)]
    [TestCase("read",true)]
    [TestCase("push",false)]
    [TestCase("push",true)]
    [TestCase("pop",false)]
    [TestCase("pop",true)]
    [TestCase("dispose",false)]
    [TestCase("dispose",true)]
    [TestCase("callback",false)]
    [TestCase("callback",true)]
    public void Markup_callbacks_cannot_reenter_or_swallow_input_failures(string operation, bool swallow)
    {
        foreach (string markup in new[] { "<!--first--><?later?>", "<?first?><!--later-->" })
        {
            using var source = new RecordingReader(markup);
            using var input = new Utf16ParserInput(source, bufferSize: 1);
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
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => lexer.ReadAll()).Code.ShouldBe(ParserErrorCode.ReentrantOperation);
            callbacks.ShouldBe(1);
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => lexer.ReadAll());
            AssertFaulted(input, source);
        }
    }
    [TestCase("<!--first--><?later?>")]
    [TestCase("<?first?><!--later-->")]
    public void Callback_exceptions_are_preserved_and_terminal(string markup)
    {
        using var source = new RecordingReader(markup);
        using var input = new Utf16ParserInput(source, bufferSize: 1);
        var injected = new IOException("callback failure");
        int callbacks = 0;
        void Callback() { callbacks++; throw injected; }
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => new InternalSubsetReader(input, (_, _) => Callback(), (_, _, _) => Callback()).ReadAll()).ShouldBeSameAs(injected);
        callbacks.ShouldBe(1);
        AssertFaulted(input, source);
    }
    [TestCase("<!--a--b-->")]
    [TestCase("<!--a--->")]
    [TestCase("<!--a--")]
    [TestCase("<?pi data?")]
    public void Incomplete_or_malformed_markup_does_not_emit_a_callback(string markup)
    {
        using var source = new RecordingReader(markup);
        using var input = new Utf16ParserInput(source, bufferSize: 1);
        int callbacks = 0;
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input, (_, _) => callbacks++, (_, _, _) => callbacks++).ReadAll());
        callbacks.ShouldBe(0);
        AssertFaulted(input, source);
    }

    [Test]
    public void Shared_character_checks_cover_comments_and_PI_data_and_long_references_remain_bounded()
    {
        foreach (char ch in new[] { '\0', '\u0001', '\uFFFE', '\uFFFF', '\uDC00', '\uD800' })
        foreach (string markup in new[] { "<!--" + ch + "-->", "<?pi " + ch + "?>" })
        {
            using var source = new RecordingReader(markup);
            using var input = new Utf16ParserInput(source, bufferSize: 1);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(input).ReadAll()).Code.ShouldBe(ParserErrorCode.MalformedSubset);
            AssertFaulted(input, source);
        }

        using var largeSource = new RecordingReader("<!ENTITY e '&#" + new string('0', 1024) + "65;'>");
        using var bounded = new Utf16ParserInput(largeSource, documentLimit: 128, bufferSize: 1);
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => new InternalSubsetReader(bounded).ReadAll()).Code.ShouldBe(ParserErrorCode.DocumentLimit);
        bounded.Budget.DocumentCharacters.ShouldBe(128);
        AssertFaulted(bounded, largeSource);
    }

    private static string DrainFrame(Utf16ParserInput input)
    {
        var result = new StringBuilder();
        int ch;
        while ((ch = input.Read()) >= 0) result.Append((char)ch);
        return result.ToString();
    }

    private static string ExpandScript(Utf16ParserInput input, Dictionary<string, EntityDefinition> entities)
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

    private static void AssertFaulted(Utf16ParserInput input, RecordingReader source)
    {
        int calls = source.Requests.Count;
        input.State.ShouldBe(ParserInputState.Error);
        input.EntityDepth.ShouldBe(0);
        input.BufferedCharacters.ShouldBe(0);
        input.Peek().ShouldBe(-1);
        input.Read().ShouldBe(-1);
        source.Requests.Count.ShouldBe(calls);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => input.PushEntity(new("later", false, "")));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => input.PopEntity());
        input.Dispose();
        input.Dispose();
        input.State.ShouldBe(ParserInputState.Closed);
        source.IsDisposed.ShouldBeFalse();
    }

    private sealed class BrokenReader(int count) : TextReader
    {
        internal int Calls { get; private set; }
        public override int Read(char[] buffer, int index, int length) { Calls++; return count; }
    }
}
