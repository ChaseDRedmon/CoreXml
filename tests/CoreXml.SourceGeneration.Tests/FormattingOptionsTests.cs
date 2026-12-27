using System.Collections;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class FormattingOptionsTests
{
    private readonly char character;
    private readonly int size;
    private readonly string N;
    public FormattingOptionsTests() : this(' ', 2, Environment.NewLine) { }
    private FormattingOptionsTests(char character, int size, string newline)
    { this.character = character; this.size = size; N = newline; }
    private string Pad(int depth) => new(character, checked(size * depth));
    private const string SpaceNamespace = "http://www.w3.org/XML/1998/namespace";
    private const string Nil = "xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"";

    [Test]
    public void Selected_layout_has_independent_wire_for_all_domains_and_all_eighteen_routes()
    {
        foreach (char c in new[] { ' ', '\t' }) foreach (int width in new[] { 0, 1, 2, 127 })
        foreach (string newline in new[] { "\n", "\r\n", Environment.NewLine })
            new FormattingOptionsTests(c, width, newline).Known_frames_have_literal_layout_compact_empty_omission_nil_and_all_eighteen_routes();
    }

    [Test]
    public void Nondefault_layout_retains_opaque_preserve_and_value_safety_without_normalizing_nodes()
    {
        foreach (var test in new[] { new FormattingOptionsTests('\t', 127, "\r\n"), new FormattingOptionsTests(' ', 0, "\n") })
        {
            test.Selected_converters_are_opaque_at_root_and_nested_even_for_scalar_collection_and_text_metadata();
            test.Effective_space_inherits_through_structures_resets_locally_restores_siblings_and_never_opens_opaque_frames();
            test.Preserve_walks_ordinary_and_dictionary_value_frames_until_a_native_default_reset();
            test.Data_newlines_unicode_escaping_and_node_values_are_not_layout_and_mixed_metadata_still_rejects();
        }
    }

    [Test]
    public void Nondefault_routes_retain_authority_effects_precedence_and_strict_observed_failure_phases()
    {
        foreach (var test in new[] { new FormattingOptionsTests('\t', 127, "\r\n"), new FormattingOptionsTests(' ', 0, "\n") })
        {
            test.Explicit_root_is_operation_local_while_other_types_use_actual_options_not_the_metadata_owner();
            test.Effects_run_once_in_attribute_content_callback_order_without_precount_or_replay();
            test.Converter_type_queries_follow_only_existing_validation_and_dispatch_seams();
            test.Selection_required_NRT_null_depth_cycle_and_key_errors_remain_real_and_precede_child_layout();
            test.Reached_callback_enumerator_and_key_policy_failures_preserve_primary_without_close_layout_or_replay();
            test.Borrowed_sink_prefix_IO_primary_cleanup_final_flush_and_callback_phase_do_not_claim_transactionality();
        }
    }

    // API/domain checks precede the layout/effect fixtures; none requires a generated options owner.
    [Test]
    public void Six_properties_have_exact_defaults_domains_storage_and_freeze_first_validation()
    {
        string[] names = ["IndentCharacter", "IndentSize", "NewLine"];
        Type[] types = [typeof(char), typeof(int), typeof(string)];
        foreach (Type owner in new[] { typeof(XmlSerializerOptions), typeof(XmlSourceGenerationOptionsAttribute) })
            for (int i = 0; i < names.Length; i++)
            {
                var property = owner.GetProperty(names[i], System.Reflection.BindingFlags.DeclaredOnly | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)!;
                property.PropertyType.ShouldBe(types[i]); property.GetIndexParameters().ShouldBeEmpty();
                (property.GetMethod!.IsPublic && !property.GetMethod.IsStatic).ShouldBeTrue();
                (property.SetMethod!.IsPublic && !property.SetMethod.IsStatic).ShouldBeTrue();
                property.SetMethod.ReturnParameter.GetRequiredCustomModifiers().ShouldBeEmpty();
            }
        var nullable = new System.Reflection.NullabilityInfoContext();
        nullable.Create(typeof(XmlSerializerOptions).GetProperty("NewLine")!).WriteState.ShouldBe(System.Reflection.NullabilityState.NotNull);
        nullable.Create(typeof(XmlSourceGenerationOptionsAttribute).GetProperty("NewLine")!).WriteState.ShouldBe(System.Reflection.NullabilityState.Nullable);
        var dto = new XmlSourceGenerationOptionsAttribute();
        dto.IndentCharacter.ShouldBe(' '); dto.IndentSize.ShouldBe(2); dto.NewLine.ShouldBe(Environment.NewLine);
        dto.IndentCharacter = 'x'; dto.IndentSize = -1; dto.NewLine = null;
        dto.IndentCharacter.ShouldBe('x'); dto.IndentSize.ShouldBe(-1); dto.NewLine.ShouldBeNull();
        foreach (bool indented in new[] { false, true })
        {
            var options = new XmlSerializerOptions { WriteIndented = indented };
            options.IndentCharacter.ShouldBe(' '); options.IndentSize.ShouldBe(2); options.NewLine.ShouldBe(Environment.NewLine);
            options.IndentCharacter = '\t'; options.IndentSize = 127; options.NewLine = "\r\n";
            foreach (char invalid in new[] { 'x', '\0', '\n', '\r', '\u00a0' })
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => options.IndentCharacter = invalid).ParamName.ShouldBe("value");
            foreach (int invalid in new[] { -1, 128, int.MinValue, int.MaxValue })
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => options.IndentSize = invalid).ParamName.ShouldBe("value");
            foreach (string invalid in new[] { "", "\r", "x", "\n\n", "\r\n\r\n" })
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => options.NewLine = invalid).ParamName.ShouldBe("value");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => options.NewLine = null!).ParamName.ShouldBe("value");
            options.IndentCharacter.ShouldBe('\t'); options.IndentSize.ShouldBe(127); options.NewLine.ShouldBe("\r\n");
            foreach (char valid in new[] { ' ', '\t' }) options.IndentCharacter = valid;
            foreach (int valid in new[] { 0, 1, 2, 127 }) options.IndentSize = valid;
            foreach (string valid in new[] { "\n", "\r\n" }) options.NewLine = valid;
            options.MakeReadOnly(); Frozen(options);
        }
        var defaults = XmlSerializerOptions.Default; Frozen(defaults);
        defaults.IndentCharacter.ShouldBe(' '); defaults.IndentSize.ShouldBe(2); defaults.NewLine.ShouldBe(Environment.NewLine);

        static void Frozen(XmlSerializerOptions options)
        {
            var before = (options.IndentCharacter, options.IndentSize, options.NewLine);
            foreach (char value in new[] { ' ', '\t', 'x', '\0', '\n' }) ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.IndentCharacter = value);
            foreach (int value in new[] { 0, 2, 127, -1, 128 }) ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.IndentSize = value);
            foreach (string? value in new string?[] { null, "", "\r", "\n", "\r\n" }) ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.NewLine = value!);
            ((options.IndentCharacter, options.IndentSize, options.NewLine)).ShouldBe(before);
        }
    }

    [Test]
    public void Copies_retain_controls_share_collaborators_but_not_collections_or_contract_caches()
    {
        var definition = new XmlTypeInfo<SafeLayoutEmpty>("r", null, []);
        var resolver = new Definitions(definition); var policy = new TracePolicy(); var converter = new FragmentConverter<int>(0);
        var source = new XmlSerializerOptions { IndentCharacter = '\t', IndentSize = 127, NewLine = "\r\n", TypeInfoResolver = resolver, DictionaryKeyPolicy = policy };
        source.Converters.Add(converter);
        _ = source.GetCollection(typeof(List<int>));
        var mutableCopy = new XmlSerializerOptions(source); source.IsReadOnly.ShouldBeFalse(); Check(mutableCopy);
        source.GetTypeInfo(typeof(SafeLayoutEmpty)).ShouldBeSameAs(definition); resolver.Trace.ShouldHaveSingleItem();
        var frozenCopy = new XmlSerializerOptions(source); Check(frozenCopy);
        foreach (var copy in new[] { mutableCopy, frozenCopy })
        {
            copy.GetTypeInfo(typeof(SafeLayoutEmpty)).ShouldBeSameAs(definition);
            copy.GetTypeInfo(typeof(SafeLayoutEmpty)).ShouldBeSameAs(definition);
        }
        resolver.Trace.Count.ShouldBe(3);
        var defaultsCopy = new XmlSerializerOptions(XmlSerializerOptions.Default);
        defaultsCopy.IsReadOnly.ShouldBeFalse(); defaultsCopy.NewLine = "\n"; defaultsCopy.IndentSize = 0; defaultsCopy.IndentCharacter = '\t';
        XmlSerializerOptions.Default.IndentSize.ShouldBe(2);

        void Check(XmlSerializerOptions copy)
        {
            copy.IsReadOnly.ShouldBeFalse(); copy.IndentCharacter.ShouldBe('\t'); copy.IndentSize.ShouldBe(127); copy.NewLine.ShouldBe("\r\n");
            copy.TypeInfoResolver.ShouldBeSameAs(resolver); copy.DictionaryKeyPolicy.ShouldBeSameAs(policy);
            copy.Converters.ShouldNotBeSameAs(source.Converters); copy.Converters.ShouldHaveSingleItem().ShouldBeSameAs(converter);
            foreach (string fieldName in new[] { "_contracts", "_collections" })
            {
                var field = typeof(XmlSerializerOptions).GetField(fieldName, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                object cache = field.GetValue(copy)!; cache.ShouldNotBeSameAs(field.GetValue(source));
                cache.GetType().GetProperty("Count")!.GetValue(cache).ShouldBe(0);
            }
            copy.Converters.Clear(); source.Converters.ShouldHaveSingleItem();
            copy.IndentCharacter = ' '; copy.IndentSize = 0; copy.NewLine = "\n";
            source.IndentCharacter.ShouldBe('\t'); source.IndentSize.ShouldBe(127); source.NewLine.ShouldBe("\r\n");
        }
    }

    [Test]
    public void Isolated_layout_chunk_reaches_the_bound_without_allocating_a_whole_deep_document()
    {
        var helper = typeof(S).GetMethod("WriteLayout", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        foreach (int width in new[] { 0, 1, 2, 127 }) foreach (int depth in new[] { 0, 1, 1023 })
        foreach (char indentChar in new[] { ' ', '\t' }) foreach (string newline in new[] { "\n", "\r\n" })
        {
            int length = checked(newline.Length + width * depth); length.ShouldBeInRange(1,129923);
            var text = new StringBuilder(); var options = new XmlSerializerOptions { IndentCharacter = indentChar, IndentSize = width, NewLine = newline, MaxDepth = 1024 };
            using (var writer = XmlWriter.Create(text, new XmlWriterSettings { ConformanceLevel = ConformanceLevel.Fragment, OmitXmlDeclaration = true, Indent = false, NewLineHandling = NewLineHandling.Entitize }))
                helper.Invoke(null, [new FrameworkNativeWriterAdapter(writer, options.XmlEdition), depth, options]);
            text.ToString().ShouldBe(newline + new string(indentChar, checked(width * depth)));
            text.Length.ShouldBe(length);
        }
        (checked(2 + 127 * 1023)).ShouldBe(129923);
        foreach (int invalid in new[] { -1, 1024, int.MaxValue })
        {
            var text = new StringBuilder();
            using var writer = XmlWriter.Create(text, new XmlWriterSettings { ConformanceLevel = ConformanceLevel.Fragment, OmitXmlDeclaration = true });
            var error = ShouldlyTestExtensions.ShouldThrowExact<System.Reflection.TargetInvocationException>(() => helper.Invoke(null, [new FrameworkNativeWriterAdapter(writer, Xml10Edition.Fifth), invalid, new XmlSerializerOptions { MaxDepth = 1024, IndentSize = 127, NewLine = "\r\n" }]));
            error.InnerException.ShouldBeOfType<XmlProcessingException>(); writer.Flush(); text.ToString().ShouldBe("");
        }
    }

    [Test]
    public void Local_directional_omission_and_required_members_precede_layout_under_nondefault_controls()
    {
        foreach (var test in new[] { new FormattingOptionsTests('\t', 127, "\r\n"), new FormattingOptionsTests(' ', 0, "\n") })
        {
            int gets = 0;
            var definition = new XmlTypeInfo<SafeLayoutEmpty>("r", null, [
                XmlPropertyInfo.Create<int>("hidden", _ => { gets++; return 9; }, null, XmlMemberKind.Element, "", false, 0, null, XmlIgnoreCondition.WhenWriting),
                XmlPropertyInfo.Create<int>("zero", _ => { gets++; return 0; }, null, XmlMemberKind.Element, "", false, 0, null, XmlIgnoreCondition.WhenWritingDefault),
                XmlPropertyInfo.Create<int>("visible", _ => { gets++; return 7; }, null, XmlMemberKind.Element, "", false, 0, null, XmlIgnoreCondition.WhenReading),
                new XmlPropertyInfo("required", typeof(string), _ => { gets++; return null; }, null, XmlMemberKind.Element, "", true)]);
            var options = new XmlSerializerOptions { WriteIndented = true, IndentCharacter = test.character, IndentSize = test.size, NewLine = test.N, IgnoreNullValues = true };
            string expected = "<r>" + test.N + test.Pad(1) + "<visible>7</visible>" + test.N + test.Pad(1) + "<required " + Nil + " />" + test.N + "</r>";
            S.Serialize(new SafeLayoutEmpty(), options, definition).ShouldBe(expected); gets.ShouldBe(4);
        }
    }

    private void Known_frames_have_literal_layout_compact_empty_omission_nil_and_all_eighteen_routes()
    {
        foreach (bool indented in new[] { false, true })
        {
            var value = new SafeLayoutRecord();
            var reflection = new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = indented };
            var definition = reflection.GetTypeInfo(typeof(SafeLayoutRecord));
            var options = new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = indented };
            var context = new DefinitionContext(options, definition);
            SafeIndentedWritingTests.AssertRoutes(value, options, definition, context, KnownWire(indented));
            string actual = S.Serialize(value, reflection); actual.ShouldBe(KnownWire(indented));
            var manual = new XmlTypeInfo<SafeLayoutRecord>("r", null, [
                new XmlPropertyInfo("A", typeof(int), o => ((SafeLayoutRecord)o).A, null),
                new XmlPropertyInfo("List", typeof(List<int>), o => ((SafeLayoutRecord)o).List, null),
                new XmlPropertyInfo("Map", typeof(Dictionary<string, int>), o => ((SafeLayoutRecord)o).Map, null),
                new XmlPropertyInfo("Empty", typeof(SafeLayoutEmpty), o => ((SafeLayoutRecord)o).Empty, null),
                new XmlPropertyInfo("Null", typeof(string), o => ((SafeLayoutRecord)o).Null, null)]);
            var manualOptions = new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = indented };
            SafeIndentedWritingTests.AssertRoutes(value, manualOptions, manual, new DefinitionContext(manualOptions, manual), KnownWire(indented));
            var root = XElement.Parse(actual, LoadOptions.PreserveWhitespace);
            NUnit.Framework.Assert.That(root.Elements().Select(e => e.Name.LocalName), Is.EqualTo(new[] { "A", "List", "Map", "Empty", "Null" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            root.Element("Map")!.Element("Entry")!.Element("Value")!.Value.ShouldBe("7");
            root.Element("Map")!.Element("Entry")!.Attribute("key")!.Value.ShouldBe("k");
            root.Element("Null")!.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance"))!.Value.ShouldBe("true");
            root.Element("Empty")!.Nodes().ShouldBeEmpty();
            var omitted = new XmlTypeInfo<SafeLayoutEmpty>("r", null, [
                new XmlPropertyInfo("skip", typeof(int), _ => 0, null, XmlMemberKind.Element, "", false, 0, (_, _) => false)]);
            S.Serialize(new SafeLayoutEmpty(), new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = indented }, omitted).ShouldBe("<r />");
            S.Serialize(new List<int>(), new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = indented }, new XmlTypeInfo<List<int>>("r", null, [])).ShouldBe("<r />");
            S.Serialize(new Dictionary<string, int>(StringComparer.Ordinal), new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = indented }, new XmlTypeInfo<Dictionary<string, int>>("r", null, [])).ShouldBe("<r />");
            var suppressedText = new XmlTypeInfo<SafeLayoutText>("r", null, [new XmlPropertyInfo("text", typeof(string), _ => "", null, XmlMemberKind.Text, "", false, 0, (_, _) => false)]);
            S.Serialize(new SafeLayoutText(), new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = indented }, suppressedText).ShouldBe("<r />");
        }
    }

    private string KnownWire(bool indented) => indented
        ? "<r>" + N + Pad(1) + "<A>1</A>" + N + Pad(1) + "<List>" + N + Pad(2) + "<Item>2</Item>" + N + Pad(2) + "<Item>3</Item>" + N + Pad(1) + "</List>" + N + Pad(1) + "<Map>" + N + Pad(2) + "<Entry key=\"k\">" + N + Pad(3) + "<Value>7</Value>" + N + Pad(2) + "</Entry>" + N + Pad(1) + "</Map>" + N + Pad(1) + "<Empty />" + N + Pad(1) + "<Null " + Nil + " />" + N + "</r>"
        : "<r><A>1</A><List><Item>2</Item><Item>3</Item></List><Map><Entry key=\"k\"><Value>7</Value></Entry></Map><Empty /><Null " + Nil + " /></r>";

    private void Selected_converters_are_opaque_at_root_and_nested_even_for_scalar_collection_and_text_metadata()
    {
        string[] contents = ["<e />tail", "head<e />", "<e />", " \t\n", "<e /><![CDATA[tail]]>", "<!--c--><?pi v?><e />", "<e/>tail", "<d xml:space=\"default\"><e /><f /></d>", "<e /> \t\n"];
        string[][] projections = [
            ["E:e", "T:tail"], ["T:head", "E:e"], ["E:e"], ["T: \t\n"],
            ["E:e", "C:tail"], ["!:c", "?:pi:v", "E:e"], ["E:e", "T:tail"], ["E:d", "E:e", "E:f"], ["E:e", "T: \t\n"]];
        for (int variant = 0; variant < contents.Length; variant++) foreach (bool indented in new[] { false, true })
        {
            var converter = new FragmentConverter<SafeLayoutPayload>(variant);
            var options = new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = indented }; options.Converters.Add(converter);
            var metadata = new XmlTypeInfo<SafeLayoutPayload>("r", null, [new XmlPropertyInfo("unreached", typeof(int), _ => throw new Exception("metadata getter"), null)]);
            string root = S.Serialize(new SafeLayoutPayload(), options, metadata);
            root.ShouldBe("<r>" + contents[variant] + "</r>");
            Nodes(XElement.Parse(root, LoadOptions.PreserveWhitespace)).ShouldBe(projections[variant]);
            var outer = new XmlTypeInfo<SafeLayoutEmpty>("r", null, [
                new XmlPropertyInfo("C", typeof(SafeLayoutPayload), _ => new SafeLayoutPayload(), null), new XmlPropertyInfo("A", typeof(int), _ => 1, null)]);
            string wire = S.Serialize(new SafeLayoutEmpty(), options, outer);
            wire.ShouldBe(indented ? "<r>" + N + Pad(1) + "<C>" + contents[variant] + "</C>" + N + Pad(1) + "<A>1</A>" + N + "</r>" : "<r><C>" + contents[variant] + "</C><A>1</A></r>");
            Nodes(XElement.Parse(wire, LoadOptions.PreserveWhitespace).Element("C")!).ShouldBe(projections[variant]);
            converter.Writes.ShouldBe(2); converter.Writer!.WriteState.ShouldBe(CoreXmlWriteState.Closed);
            converter.SeenIndented.ShouldBe(options.WriteIndented);
        }
        CheckOpaque(7, new FragmentConverter<int>(0));
        CheckOpaque(new List<int> { 1 }, new FragmentConverter<List<int>>(0));
        CheckOpaque(new Dictionary<string, int>(StringComparer.Ordinal) { ["k"] = 1 }, new FragmentConverter<Dictionary<string, int>>(0));
        var textOptions = new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = true }; textOptions.Converters.Add(new FragmentConverter<SafeLayoutText>(0));
        S.Serialize(new SafeLayoutText(), textOptions, new XmlTypeInfo<SafeLayoutText>("r", null, [new XmlPropertyInfo("text", typeof(string), _ => throw new Exception("text getter"), null, XmlMemberKind.Text)])).ShouldBe("<r><e />tail</r>");
    }

    private void CheckOpaque<T>(T value, XmlConverter<T> converter)
    {
        var options = new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = true }; options.Converters.Add(converter);
        S.Serialize(value, options, new XmlTypeInfo<T>("r", null, [])).ShouldBe("<r><e />tail</r>");
    }

    private void Effective_space_inherits_through_structures_resets_locally_restores_siblings_and_never_opens_opaque_frames()
    {
        var child = new XmlTypeInfo<SafeLayoutChild>("unused", null, [Space(_ => "default"), new XmlPropertyInfo("A", typeof(int), _ => 1, null)]);
        var opaque = new FragmentConverter<SafeLayoutPayload>(7);
        var options = new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = true, TypeInfoResolver = new Definitions(child) }; options.Converters.Add(opaque);
        var root = new XmlTypeInfo<SafeLayoutEmpty>("r", null, [Space(_ => "preserve"),
            new XmlPropertyInfo("d", typeof(SafeLayoutChild), _ => new SafeLayoutChild(), null),
            new XmlPropertyInfo("l", typeof(List<int>), _ => new List<int> { 1, 2 }, null),
            new XmlPropertyInfo("m", typeof(Dictionary<string, int>), _ => new Dictionary<string, int>(StringComparer.Ordinal) { ["k"] = 7 }, null),
            new XmlPropertyInfo("o", typeof(SafeLayoutPayload), _ => new SafeLayoutPayload(), null),
            new XmlPropertyInfo("z", typeof(int), _ => 2, null)]);
        string expected = "<r xml:space=\"preserve\"><d xml:space=\"default\">" + N + Pad(2) + "<A>1</A>" + N + Pad(1) + "</d><l><Item>1</Item><Item>2</Item></l><m><Entry key=\"k\"><Value>7</Value></Entry></m><o><d xml:space=\"default\"><e /><f /></d></o><z>2</z></r>";
        string wire = S.Serialize(new SafeLayoutEmpty(), options, root); wire.ShouldBe(expected);
        var parsed = XElement.Parse(wire, LoadOptions.PreserveWhitespace);
        parsed.Nodes().ShouldAllMatch(n => n.ShouldBeOfType<XElement>());
        // Literal CRLF layout parses as LF under XML end-of-line handling; no nodes are removed.
        Nodes(parsed.Element("d")!).ShouldBe(new[] { "T:\n" + Pad(2), "E:A", "T:1", "T:\n" + Pad(1) });
        Nodes(parsed.Element("o")!).ShouldBe(new[] { "E:d", "E:e", "E:f" });
        var preserveChild = new XmlTypeInfo<SafeLayoutChild>("unused", null, [Space(_ => "preserve"), new XmlPropertyInfo("A", typeof(int), _ => 1, null)]);
        var siblings = new XmlTypeInfo<SafeLayoutEmpty>("r", null, [new XmlPropertyInfo("p", typeof(SafeLayoutChild), _ => new SafeLayoutChild(), null), new XmlPropertyInfo("z", typeof(int), _ => 2, null)]);
        S.Serialize(new SafeLayoutEmpty(), new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = true, TypeInfoResolver = new Definitions(preserveChild) }, siblings).ShouldBe("<r>" + N + Pad(1) + "<p xml:space=\"preserve\"><A>1</A></p>" + N + Pad(1) + "<z>2</z>" + N + "</r>");
        foreach (string invalid in new[] { "invalid", "PRESERVE", "" })
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.Serialize(new SafeLayoutEmpty(), new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = true }, new XmlTypeInfo<SafeLayoutEmpty>("r", null, [Space(_ => invalid)])));
    }

    private void Preserve_walks_ordinary_and_dictionary_value_frames_until_a_native_default_reset()
    {
        var child = new XmlTypeInfo<SafeLayoutChild>("unused", null, [Space(o => ((SafeLayoutChild)o).Space), new XmlPropertyInfo("A", typeof(int), _ => 1, null)]);
        var info = new XmlTypeInfo<SafeLayoutEmpty>("r", null, [Space(_ => "preserve"),
            new XmlPropertyInfo("plain", typeof(SafeLayoutChild), _ => new SafeLayoutChild(), null),
            new XmlPropertyInfo("map", typeof(Dictionary<string, SafeLayoutChild>), _ => new Dictionary<string, SafeLayoutChild>(StringComparer.Ordinal) { ["k"] = new() { Space = "default" } }, null)]);
        var options = new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = true, TypeInfoResolver = new Definitions(child) };
        string wire = S.Serialize(new SafeLayoutEmpty(), options, info);
        wire.ShouldBe("<r xml:space=\"preserve\"><plain><A>1</A></plain><map><Entry key=\"k\"><Value xml:space=\"default\">" + N + Pad(4) + "<A>1</A>" + N + Pad(3) + "</Value></Entry></map></r>");
        var tree = XElement.Parse(wire, LoadOptions.PreserveWhitespace);
        tree.Element("plain")!.Nodes().ShouldAllMatch(n => n.ShouldBeOfType<XElement>());
        tree.Element("map")!.Element("Entry")!.Nodes().ShouldAllMatch(n => n.ShouldBeOfType<XElement>());
    }

    private void Data_newlines_unicode_escaping_and_node_values_are_not_layout_and_mixed_metadata_still_rejects()
    {
        const string value = "a\r\nb\nc\rd\t&<\"Ω😀";
        const string textWire = "a&#xD;\nb\nc&#xD;d\t&amp;&lt;\"Ω😀";
        const string attributeWire = "a&#xD;&#xA;b&#xA;c&#xD;d&#x9;&amp;&lt;&quot;Ω😀";
        foreach (bool indented in new[] { false, true })
        {
            var options = new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = indented };
            var text = new XmlTypeInfo<SafeLayoutText>("r", null, [new XmlPropertyInfo("a", typeof(string), _ => value, null, XmlMemberKind.Attribute), new XmlPropertyInfo("text", typeof(string), _ => value, null, XmlMemberKind.Text)]);
            string expected = "<r a=\"" + attributeWire + "\">" + textWire + "</r>";
            string actual = S.Serialize(new SafeLayoutText(), options, text); actual.ShouldBe(expected);
            var parsed = XElement.Parse(actual, LoadOptions.PreserveWhitespace); parsed.Value.ShouldBe(value); parsed.Attribute("a")!.Value.ShouldBe(value);
            var routeOptions = new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = indented };
            SafeIndentedWritingTests.AssertRoutes(new SafeLayoutText(), routeOptions, text, new DefinitionContext(routeOptions, text), expected);
            S.Serialize(value, options, new XmlTypeInfo<string>("r", null, [])).ShouldBe("<r>" + textWire + "</r>");
            string map = S.Serialize(new Dictionary<string, string>(StringComparer.Ordinal) { [value] = value }, options, new XmlTypeInfo<Dictionary<string, string>>("r", null, []));
            map.ShouldBe(indented ? "<r>" + N + Pad(1) + "<Entry key=\"" + attributeWire + "\">" + N + Pad(2) + "<Value>" + textWire + "</Value>" + N + Pad(1) + "</Entry>" + N + "</r>" : "<r><Entry key=\"" + attributeWire + "\"><Value>" + textWire + "</Value></Entry></r>");
            var entry = XElement.Parse(map, LoadOptions.PreserveWhitespace).Element("Entry")!; entry.Attribute("key")!.Value.ShouldBe(value); entry.Element("Value")!.Value.ShouldBe(value);
            foreach (string bad in new[] { "\u0001", "\ud800", "\udfff" })
            {
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.Serialize(bad, options));
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.Serialize(new SafeLayoutEmpty(), options, new XmlTypeInfo<SafeLayoutEmpty>("r", null, [new XmlPropertyInfo("a", typeof(string), _ => bad, null, XmlMemberKind.Attribute)])));
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.Serialize(new Dictionary<string, int>(StringComparer.Ordinal) { [bad] = 1 }, options));
            }
        }
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(new RuntimeTests.MixedContent(), new XmlSerializerOptions { WriteIndented = true, IndentCharacter = character, IndentSize = size, NewLine = N }));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => new XmlTypeInfo<SafeLayoutEmpty>("r", null, [new XmlPropertyInfo("t", typeof(string), _ => "", null, XmlMemberKind.Text), new XmlPropertyInfo("e", typeof(int), _ => 1, null)]));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => new XmlTypeInfo<SafeLayoutEmpty>("bad name", null, []));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlPropertyInfo("xmlns", typeof(string), _ => "x", null, XmlMemberKind.Attribute));
    }

    private void Explicit_root_is_operation_local_while_other_types_use_actual_options_not_the_metadata_owner()
    {
        var selectedChild = new XmlTypeInfo<SafeLayoutChild>("unused", null, [new XmlPropertyInfo("actual", typeof(int), _ => 9, null)]);
        var cachedRoot = new XmlTypeInfo<SafeLayoutEmpty>("cached", null, []);
        var resolver = new Definitions(cachedRoot, selectedChild);
        var authoritative = new XmlTypeInfo<SafeLayoutEmpty>("explicit", null, [new XmlPropertyInfo("C", typeof(SafeLayoutChild), _ => new SafeLayoutChild(), null)]);
        foreach (bool indented in new[] { false, true })
        {
            var options = new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = indented, TypeInfoResolver = resolver };
            options.GetTypeInfo(typeof(SafeLayoutEmpty)).ShouldBeSameAs(cachedRoot);
            string expected = indented ? "<explicit>" + N + Pad(1) + "<C>" + N + Pad(2) + "<actual>9</actual>" + N + Pad(1) + "</C>" + N + "</explicit>" : "<explicit><C><actual>9</actual></C></explicit>";
            S.Serialize(new SafeLayoutEmpty(), options, authoritative).ShouldBe(expected);
            S.Serialize(new SafeLayoutEmpty(), options, (XmlTypeInfo)authoritative).ShouldBe(expected);
            S.SerializeToUtf8Bytes(new SafeLayoutEmpty(), options, authoritative).ShouldBe(Encoding.UTF8.GetBytes(expected));
            options.GetTypeInfo(typeof(SafeLayoutEmpty)).ShouldBeSameAs(cachedRoot);
        }
        var recursive = new XmlTypeInfo<SafeLayoutLink>("local", null, [new XmlPropertyInfo("next", typeof(SafeLayoutLink), o => ((SafeLayoutLink)o).Next, null)]);
        var noContracts = new Definitions();
        S.Serialize(new SafeLayoutLink { Next = new SafeLayoutLink() }, new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = true, TypeInfoResolver = noContracts }, recursive).ShouldBe("<local>" + N + Pad(1) + "<next>" + N + Pad(2) + "<next " + Nil + " />" + N + Pad(1) + "</next>" + N + "</local>");
        noContracts.Trace.ShouldBeEmpty();
    }

    private void Effects_run_once_in_attribute_content_callback_order_without_precount_or_replay()
    {
        foreach (bool indented in new[] { false, true })
        {
            var trace = new List<string>();
            var sequence = new OnePass(trace);
            var child = new XmlTypeInfo<SafeLayoutChild>("unused", null, [new XmlPropertyInfo("x", typeof(int), _ => { trace.Add("get:x"); return 4; }, null)]);
            var resolver = new Definitions(child);
            var info = new XmlTypeInfo<SafeLayoutEmpty>("r", null, [
                new XmlPropertyInfo("c", typeof(SafeLayoutChild), _ => { trace.Add("get:c"); return new SafeLayoutChild(); }, null, XmlMemberKind.Element, "", false, 0, (_, _) => { trace.Add("predicate:c"); return true; }),
                new XmlPropertyInfo("a", typeof(int), _ => { trace.Add("get:a"); return 1; }, null, XmlMemberKind.Attribute, "", false, 0, (_, _) => { trace.Add("predicate:a"); return true; }),
                new XmlPropertyInfo("items", typeof(OnePass), _ => { trace.Add("get:items"); return sequence; }, null),
                XmlPropertyInfo.Create<EqualProbe>("zero", _ => { trace.Add("get:zero"); return new EqualProbe(trace); }, null, XmlMemberKind.Element, "", false, 0, (_, _) => { trace.Add("predicate:zero"); return true; }, XmlIgnoreCondition.WhenWritingDefault)
            ], "", _ => trace.Add("before"), _ => trace.Add("after"), null, null);
            string wire = S.Serialize(new SafeLayoutEmpty(), new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = indented, TypeInfoResolver = resolver }, info);
            NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "before", "get:a", "predicate:a", "get:c", "predicate:c", "get:x", "get:items", "enumerator", "move:0", "current", "move:1", "dispose", "get:zero", "predicate:zero", "equals:default-left", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            resolver.Trace.ShouldBe(new[] { typeof(SafeLayoutChild) });
            wire.ShouldBe(indented ? "<r a=\"1\">" + N + Pad(1) + "<c>" + N + Pad(2) + "<x>4</x>" + N + Pad(1) + "</c>" + N + Pad(1) + "<items>" + N + Pad(2) + "<Item>5</Item>" + N + Pad(1) + "</items>" + N + "</r>" : "<r a=\"1\"><c><x>4</x></c><items><Item>5</Item></items></r>");
        }
    }

    private void Converter_type_queries_follow_only_existing_validation_and_dispatch_seams()
    {
        foreach (bool indented in new[] { false, true })
        {
            var trace = new List<string>(); var converter = new CountedConverter(trace);
            var options = new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = indented }; options.Converters.Add(converter);
            XmlPropertyInfo Member(string name, Type type, object value) => new(name, type, _ => { trace.Add("get:" + name); return value; }, null,
                XmlMemberKind.Element, "", false, 0, (_, _) => { trace.Add("predicate:" + name); return true; });
            var info = new XmlTypeInfo<SafeLayoutEmpty>("r", null, [Member("A", typeof(int), 1), Member("C", typeof(SafeLayoutPayload), new SafeLayoutPayload())],
                "", _ => trace.Add("before"), _ => trace.Add("after"), null, null);
            S.Serialize(new SafeLayoutEmpty(), options, info).ShouldBe(indented ? "<r>" + N + Pad(1) + "<A>1</A>" + N + Pad(1) + "<C><e />tail</C>" + N + "</r>" : "<r><A>1</A><C><e />tail</C></r>");
            NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "type", "type", "before", "get:A", "predicate:A", "type", "get:C", "predicate:C", "type", "converter", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            converter.Queries.ShouldBe(4); converter.Writes.ShouldBe(1);
        }
    }

    private void Selection_required_NRT_null_depth_cycle_and_key_errors_remain_real_and_precede_child_layout()
    {
        foreach (bool indented in new[] { false, true })
        {
            foreach (string scenario in new[] { "required", "nrt", "predicate", "getter", "depth" })
            {
                var trace = new List<string>(); var primary = new ApplicationException(scenario);
                var property = new XmlPropertyInfo("bad", typeof(string), _ => { trace.Add("get"); if (string.Equals(scenario, "getter", StringComparison.Ordinal)) throw primary; return null; }, null,
                    XmlMemberKind.Element, "", string.Equals(scenario, "required", StringComparison.Ordinal), 0, (_, _) => { trace.Add("predicate"); if (string.Equals(scenario, "predicate", StringComparison.Ordinal)) throw primary; return !string.Equals(scenario, "required", StringComparison.Ordinal); }, false, false);
                var info = new XmlTypeInfo<SafeLayoutEmpty>("r", null, [property], "", _ => trace.Add("before"), _ => trace.Add("after"), null, null);
                using var sink = new ObservedStream();
                var failure = TestRecord.Exception(() => S.Serialize(sink, new SafeLayoutEmpty(), new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = indented, RespectNullableAnnotations = !string.Equals(scenario, "depth", StringComparison.Ordinal), MaxDepth = string.Equals(scenario, "depth", StringComparison.Ordinal) ? 1 : 64 }, info));
                if (scenario is "getter" or "predicate") failure.ShouldBeSameAs(primary); else failure.ShouldBeOfType<XmlProcessingException>();
                NUnit.Framework.Assert.That(trace, Is.EqualTo(string.Equals(scenario, "getter", StringComparison.Ordinal) ? new[] { "before", "get" } : new[] { "before", "get", "predicate" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
                Encoding.UTF8.GetString(sink.ToArray()).ShouldNotContain(N + Pad(1),Shouldly.Case.Sensitive); sink.Closes.ShouldBe(0);
            }
            var nullInfo = new XmlTypeInfo<SafeLayoutEmpty>("r", null, [new XmlPropertyInfo("n", typeof(string), _ => null, null)]);
            S.Serialize(new SafeLayoutEmpty(), new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = indented, IgnoreNullValues = true }, nullInfo).ShouldBe("<r />");
            S.Serialize(new SafeLayoutEmpty(), new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = indented }, nullInfo).ShouldBe(indented ? "<r>" + N + Pad(1) + "<n " + Nil + " />" + N + "</r>" : "<r><n " + Nil + " /></r>");
            var link = new SafeLayoutLink(); link.Next = link;
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(link, new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = indented }));
            foreach (int depth in new[] { 1, 2 })
            {
                using var sink = new ObservedStream();
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(sink, new Dictionary<string, int>(StringComparer.Ordinal) { ["k"] = 7 }, new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = indented, MaxDepth = depth }, new XmlTypeInfo<Dictionary<string, int>>("r", null, [])));
                string prefix = Encoding.UTF8.GetString(sink.ToArray());
                prefix.ShouldBe(depth == 1 ? "<r />" : "<r>" + (indented ? N + Pad(1) : "") + "<Entry key=\"k\" /></r>");
            }
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(new List<int> { 1 }, new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = indented, MaxDepth = 1 }));
            var policy = new TracePolicy();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1, ["b"] = 2 }, new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = indented, DictionaryKeyPolicy = policy }));
            NUnit.Framework.Assert.That(policy.Keys, Is.EqualTo(new[] { "a", "b" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            using var collisionSink = new ObservedStream();
            var collisionPolicy = new TracePolicy();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(collisionSink, new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1, ["b"] = 2 },
                new XmlSerializerOptions { WriteIndented = indented, IndentCharacter = character, IndentSize = size, NewLine = N, DictionaryKeyPolicy = collisionPolicy },
                new XmlTypeInfo<Dictionary<string, int>>("r", null, [])));
            NUnit.Framework.Assert.That(collisionPolicy.Keys, Is.EqualTo(new[] { "a", "b" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            Encoding.UTF8.GetString(collisionSink.ToArray()).ShouldBe("<r>" + (indented ? N + Pad(1) : "") + "<Entry key=\"same\">" + (indented ? N + Pad(2) : "") + "<Value>1</Value>" + (indented ? N + Pad(1) : "") + "</Entry></r>");
        }
    }

    private void Reached_callback_enumerator_and_key_policy_failures_preserve_primary_without_close_layout_or_replay()
    {
        foreach (bool indented in new[] { false, true }) foreach (string scenario in new[] { "before", "after", "enumerator", "policy" })
        {
            var primary = new ApplicationException(scenario); var secondary = new IOException("cleanup"); var trace = new List<string>();
            using var sink = new ObservedStream(secondary, failFlush: true, trace: trace);
            var options = new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = indented };
            Exception? observed;
            if (string.Equals(scenario, "enumerator", StringComparison.Ordinal))
                observed = TestRecord.Exception(() => S.Serialize(sink, new OnePass(trace, primary), options, new XmlTypeInfo<OnePass>("r", null, [])));
            else if (string.Equals(scenario, "policy", StringComparison.Ordinal))
            {
                options.DictionaryKeyPolicy = new ThrowingPolicy(trace, primary);
                observed = TestRecord.Exception(() => S.Serialize(sink, new Dictionary<string, int>(StringComparer.Ordinal) { ["k"] = 7 }, options, new XmlTypeInfo<Dictionary<string, int>>("r", null, [])));
            }
            else
            {
                var info = new XmlTypeInfo<SafeLayoutEmpty>("r", null, [new XmlPropertyInfo("v", typeof(int), _ => { trace.Add("get"); return 1; }, null)], "",
                    _ => { trace.Add("before"); if (string.Equals(scenario, "before", StringComparison.Ordinal)) throw primary; }, _ => { trace.Add("after"); throw primary; }, null, null);
                observed = TestRecord.Exception(() => S.Serialize(sink, new SafeLayoutEmpty(), options, info));
            }
            observed.ShouldBeSameAs(primary);
            sink.Flushes.ShouldBe(1); sink.Closes.ShouldBe(0); sink.Seeks.ShouldBe(0);
            // Utf8XmlWriter commits each delimiter/name/value run separately (1024-char chunks).
            var expectedTrace = new List<string>();
            if (string.Equals(scenario, "after", StringComparison.Ordinal)) expectedTrace.AddRange(["before", "get"]);
            else if (string.Equals(scenario, "enumerator", StringComparison.Ordinal)) expectedTrace.AddRange(["enumerator", "move:0", "current"]);
            else expectedTrace.Add(string.Equals(scenario, "before", StringComparison.Ordinal) ? "before" : "key:k");
            if (scenario is "after" or "enumerator")
            {
                expectedTrace.AddRange(Enumerable.Repeat("write", 4 + (indented ? 1 : 0)));
                if (string.Equals(scenario, "after", StringComparison.Ordinal)) expectedTrace.Add("after");
                else expectedTrace.AddRange(["move:1", "dispose"]);
            }
            expectedTrace.AddRange(["write", "flush"]);
            trace.ShouldBe(expectedTrace);
            sink.Writes.ShouldBe(scenario is "after" or "enumerator" ? 5 + (indented ? 1 : 0) : 1);
            string prefix = Encoding.UTF8.GetString(sink.ToArray());
            prefix.ShouldBe(scenario switch
            {
                "after" => "<r>" + (indented ? N + Pad(1) : "") + "<v>1</v></r>",
                "enumerator" => "<r>" + (indented ? N + Pad(1) : "") + "<Item>5</Item></r>",
                _ => "<r />"
            });
        }
    }

    [Test]
    public void Default_candidate_model_failures_close_healthy_output_without_replay_or_ownership_transfer()
    {
        foreach (bool indented in new[] { false, true }) foreach (string scenario in new[] { "before", "after", "enumerator", "policy" })
        {
            var primary = new ApplicationException(scenario); var trace = new List<string>();
            using var sink = new ObservedStream(trace: trace);
            var options = new XmlSerializerOptions { WriteIndented = indented, NewLine = "\n", IndentSize = 2 };
            Exception? observed;
            if (string.Equals(scenario, "enumerator", StringComparison.Ordinal))
                observed = TestRecord.Exception(() => S.Serialize(sink, new OnePass(trace, primary), options, new XmlTypeInfo<OnePass>("r", null, [])));
            else if (string.Equals(scenario, "policy", StringComparison.Ordinal))
            {
                options.DictionaryKeyPolicy = new ThrowingPolicy(trace, primary);
                observed = TestRecord.Exception(() => S.Serialize(sink, new Dictionary<string, int>(StringComparer.Ordinal) { ["k"] = 7 }, options, new XmlTypeInfo<Dictionary<string, int>>("r", null, [])));
            }
            else
            {
                var info = new XmlTypeInfo<SafeLayoutEmpty>("r", null, [new XmlPropertyInfo("v", typeof(int), _ => { trace.Add("get"); return 1; }, null)], "",
                    _ => { trace.Add("before"); if (string.Equals(scenario, "before", StringComparison.Ordinal)) throw primary; }, _ => { trace.Add("after"); throw primary; }, null, null);
                observed = TestRecord.Exception(() => S.Serialize(sink, new SafeLayoutEmpty(), options, info));
            }
            observed.ShouldBeSameAs(primary);
            string[] effects = scenario switch {
                "after" => ["before", "get", "after"],
                "enumerator" => ["enumerator", "move:0", "current", "move:1", "dispose"],
                _ => [string.Equals(scenario, "before", StringComparison.Ordinal) ? "before" : "key:k"] };
            NUnit.Framework.Assert.That(trace.Where(e => e is not ("write" or "flush")), Is.EqualTo(effects).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            string expected = scenario switch {
                "after" => indented ? "<r>\n  <v>1</v></r>" : "<r><v>1</v></r>",
                "enumerator" => indented ? "<r>\n  <Item>5</Item></r>" : "<r><Item>5</Item></r>",
                _ => "<r />" };
            Encoding.UTF8.GetString(sink.ToArray()).ShouldBe(expected);
            sink.Flushes.ShouldBe(1); sink.Closes.ShouldBe(0); sink.Seeks.ShouldBe(0); sink.CanWrite.ShouldBeTrue();
        }
    }

    private void Borrowed_sink_prefix_IO_primary_cleanup_final_flush_and_callback_phase_do_not_claim_transactionality()
    {
        foreach (bool indented in new[] { false, true }) foreach (int family in Enumerable.Range(0, 6))
        {
            foreach (string failureMode in new[] { "none", "primary", "write", "late-write", "flush", "primary-and-flush", "primary-prefix-and-flush" })
            {
                var primary = new ApplicationException("primary"); var io = new IOException("sink"); var trace = new List<string>();
                var payload = new FragmentConverter<SafeLayoutPayload>(0, failureMode.StartsWith("primary", StringComparison.Ordinal) ? primary : null, string.Equals(failureMode, "late-write", StringComparison.Ordinal) || failureMode.Contains("prefix", StringComparison.Ordinal) ? 40000 : 0, trace);
                var options = new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = indented }; options.Converters.Add(payload);
                var info = new XmlTypeInfo<SafeLayoutEnvelope>("r", null, [new XmlPropertyInfo("C", typeof(SafeLayoutPayload), _ => new SafeLayoutPayload(), null)], "", _ => trace.Add("before"), _ => trace.Add("after"), null, null);
                var context = new DefinitionContext(options, info);
                using var sink = new ObservedStream(io, failureMode is "write" ? 0 : string.Equals(failureMode, "late-write", StringComparison.Ordinal) ? 1 : -1, failureMode.Contains("flush", StringComparison.Ordinal), trace);
                var failure = TestRecord.Exception(() => Write(family, sink, new SafeLayoutEnvelope(), options, info, context));
                if (failureMode.StartsWith("primary", StringComparison.Ordinal)) failure.ShouldBeSameAs(primary);
                else if (!string.Equals(failureMode, "none", StringComparison.Ordinal)) failure.ShouldBeSameAs(io);
                else failure.ShouldBeNull();
                bool terminalWrite = failureMode is "write" or "late-write";
                bool converterReachedOnLateWrite = string.Equals(failureMode, "late-write", StringComparison.Ordinal) && !indented;
                payload.Writes.ShouldBe(terminalWrite && !converterReachedOnLateWrite ? 0 : 1);
                if (terminalWrite && !converterReachedOnLateWrite) payload.Writer.ShouldBeNull();
                else payload.Writer!.WriteState.ShouldBe(CoreXmlWriteState.Closed);
                sink.Closes.ShouldBe(0); sink.Seeks.ShouldBe(0); sink.CanWrite.ShouldBeTrue();
                if (terminalWrite)
                {
                    string[] expectedTerminalTrace = string.Equals(failureMode, "write", StringComparison.Ordinal)
                        ? ["before", "write"]
                        : indented ? ["before", "write", "write"] : ["before", "write", "converter", "write"];
                    NUnit.Framework.Assert.That(trace, Is.EqualTo(expectedTerminalTrace).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
                    Encoding.UTF8.GetString(sink.ToArray()).ShouldBe(string.Equals(failureMode, "write", StringComparison.Ordinal) ? "" : "<r>");
                    sink.Writes.ShouldBe(string.Equals(failureMode, "write", StringComparison.Ordinal) ? 1 : 2);
                    sink.Flushes.ShouldBe(0);
                }
                else
                {
                    bool modelFailure = failureMode.StartsWith("primary", StringComparison.Ordinal);
                    bool prefix = failureMode.Contains("prefix", StringComparison.Ordinal);
                    var expectedTrace = new List<string> { "before" };
                    expectedTrace.AddRange(Enumerable.Repeat("write", 1 + (indented ? 1 : 0)));
                    expectedTrace.Add("converter");
                    expectedTrace.AddRange(Enumerable.Repeat("write", 4 + (prefix ? 40 : 0)));
                    if (!modelFailure) expectedTrace.Add("after");
                    expectedTrace.AddRange(Enumerable.Repeat("write", 1 + (!modelFailure && indented ? 1 : 0)));
                    expectedTrace.Add("flush");
                    trace.ShouldBe(expectedTrace);
                    sink.Writes.ShouldBe(6 + (prefix ? 40 : 0) + (indented ? modelFailure ? 1 : 2 : 0));
                    sink.Flushes.ShouldBe(1);
                    Encoding.UTF8.GetString(sink.ToArray()).ShouldBe("<r>" + (indented ? N + Pad(1) : "") + "<C>" + (prefix ? new string('x', 40000) : "")
                        + "<e />tail</C>" + (!modelFailure && indented ? N : "") + "</r>");
                }
            }
        }
        // Owned facade failures also preserve the exact primary; no partial result is returned.
        foreach (int family in Enumerable.Range(0, 6))
        {
            var primary = new ApplicationException("owned"); var options = new XmlSerializerOptions { IndentCharacter = character, IndentSize = size, NewLine = N, WriteIndented = true };
            var converter = new FragmentConverter<SafeLayoutPayload>(0, primary); options.Converters.Add(converter);
            var info = new XmlTypeInfo<SafeLayoutPayload>("r", null, []); var context = new DefinitionContext(options, info);
            TestRecord.Exception(() => Text(family, new SafeLayoutPayload(), options, info, context)).ShouldBeSameAs(primary);
            converter.Writer!.WriteState.ShouldBe(CoreXmlWriteState.Closed);
            TestRecord.Exception(() => Bytes(family, new SafeLayoutPayload(), options, info, context)).ShouldBeSameAs(primary);
            converter.Writer!.WriteState.ShouldBe(CoreXmlWriteState.Closed);
        }
    }

    private XmlPropertyInfo Space(Func<object, object?> get) => new("space", typeof(string), get, null, XmlMemberKind.Attribute, SpaceNamespace);
    private string[] Nodes(XElement host) => host.Nodes().SelectMany(Project).ToArray();
    private IEnumerable<string> Project(XNode node)
    {
        switch (node)
        {
            case XElement e: yield return "E:" + e.Name.LocalName; foreach (var n in e.Nodes().SelectMany(Project)) yield return n; break;
            case XCData c: yield return "C:" + c.Value; break;
            case XText t: yield return "T:" + t.Value; break;
            case XComment c: yield return "!:" + c.Value; break;
            case XProcessingInstruction p: yield return "?:" + p.Target + ":" + p.Data; break;
            default: throw new Exception("Unexpected node " + node.NodeType);
        }
    }

    private string Text<T>(int route, T value, XmlSerializerOptions options, XmlTypeInfo<T> info, XmlSerializerContext context) => route switch
    {
        0 => S.Serialize(value, options), 1 => S.Serialize(value, typeof(T), options),
        2 => S.Serialize(value, options, info), 3 => S.Serialize(value, options, (XmlTypeInfo)info),
        4 => S.Serialize(value, context), _ => S.Serialize(value, typeof(T), context)
    };
    private byte[] Bytes<T>(int route, T value, XmlSerializerOptions options, XmlTypeInfo<T> info, XmlSerializerContext context) => route switch
    {
        0 => S.SerializeToUtf8Bytes(value, options), 1 => S.SerializeToUtf8Bytes(value, typeof(T), options),
        2 => S.SerializeToUtf8Bytes(value, options, info), 3 => S.SerializeToUtf8Bytes(value, options, (XmlTypeInfo)info),
        4 => S.SerializeToUtf8Bytes(value, context), _ => S.SerializeToUtf8Bytes(value, typeof(T), context)
    };
    private void Write<T>(int route, Stream sink, T value, XmlSerializerOptions options, XmlTypeInfo<T> info, XmlSerializerContext context)
    {
        switch (route)
        {
            case 0: S.Serialize(sink, value, options); break;
            case 1: S.Serialize(sink, value, typeof(T), options); break;
            case 2: S.Serialize(sink, value, options, info); break;
            case 3: S.Serialize(sink, value, options, (XmlTypeInfo)info); break;
            case 4: S.Serialize(sink, value, context); break;
            default: S.Serialize(sink, value, typeof(T), context); break;
        }
    }

    private sealed class DefinitionContext(XmlSerializerOptions options, XmlTypeInfo definition) : XmlSerializerContext(options)
    { public override XmlTypeInfo? GetTypeInfo(Type type) => type == definition.Type ? definition : ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type); }
    private sealed class Definitions(params XmlTypeInfo[] definitions) : IXmlTypeInfoResolver
    {
        public readonly List<Type> Trace = [];
        public XmlTypeInfo? GetTypeInfo(Type type) { Trace.Add(type); return definitions.SingleOrDefault(i => i.Type == type); }
    }
    private sealed class FragmentConverter<T>(int variant, Exception? failure = null, int prefix = 0, List<string>? trace = null) : XmlConverter<T>
    {
        public int Writes; public bool SeenIndented; public CoreXmlWriter? Writer;
        public override T? Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(CoreXmlWriter writer, T value, XmlSerializerOptions options)
        {
            Writes++; trace?.Add("converter"); SeenIndented = options.WriteIndented; Writer = writer;
            writer.Settings!.Indent.ShouldBeFalse(); writer.Settings.CheckCharacters.ShouldBeTrue(); writer.Settings.CloseOutput.ShouldBeFalse();
            writer.Settings.NewLineHandling.ShouldBe(CoreXmlNewLineHandling.Entitize);
            if (prefix != 0) writer.WriteString(new string('x', prefix));
            switch (variant)
            {
                case 0: writer.WriteStartElement("e"); writer.WriteEndElement(); writer.WriteString("tail"); break;
                case 1: writer.WriteString("head"); writer.WriteStartElement("e"); writer.WriteEndElement(); break;
                case 2: writer.WriteStartElement("e"); writer.WriteEndElement(); break;
                case 3: writer.WriteWhitespace(" \t\n"); break;
                case 4: writer.WriteStartElement("e"); writer.WriteEndElement(); writer.WriteCData("tail"); break;
                case 5: writer.WriteComment("c"); writer.WriteProcessingInstruction("pi", "v"); writer.WriteStartElement("e"); writer.WriteEndElement(); break;
                case 6: writer.WriteRaw("<e/>tail"); break;
                case 8: writer.WriteStartElement("e"); writer.WriteEndElement(); writer.WriteWhitespace(" \t\n"); break;
                case 7: writer.WriteStartElement("d"); writer.WriteAttributeString("xml", "space", SpaceNamespace, "default"); writer.WriteStartElement("e"); writer.WriteEndElement(); writer.WriteStartElement("f"); writer.WriteEndElement(); writer.WriteEndElement(); break;
            }
            if (failure is not null) throw failure;
        }
    }
    private readonly struct EqualProbe : IEquatable<EqualProbe>
    {
        private readonly List<string> trace;
        public EqualProbe(List<string> trace) => this.trace = trace;
        public bool Equals(EqualProbe other) { trace.ShouldBeNull(); other.trace.Add("equals:default-left"); return true; }
        public override bool Equals(object? obj) => obj is EqualProbe other && Equals(other);
        public override int GetHashCode() => 0;
    }
    private sealed class OnePass(List<string> trace, Exception? failure = null) : IEnumerable<int>, IList
    {
        // CollectionShape requires IList and a public parameterless constructor even for writes.
        public OnePass() : this([]) { }
        int ICollection.Count => throw new Exception("Count must not be queried");
        bool ICollection.IsSynchronized => false;
        object ICollection.SyncRoot => this;
        bool IList.IsReadOnly => true;
        bool IList.IsFixedSize => true;
        object? IList.this[int index] { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        int IList.Add(object? value) => throw new NotSupportedException();
        void IList.Clear() => throw new NotSupportedException();
        bool IList.Contains(object? value) => throw new NotSupportedException();
        int IList.IndexOf(object? value) => throw new NotSupportedException();
        void IList.Insert(int index, object? value) => throw new NotSupportedException();
        void IList.Remove(object? value) => throw new NotSupportedException();
        void IList.RemoveAt(int index) => throw new NotSupportedException();
        void ICollection.CopyTo(Array array, int index) => throw new NotSupportedException();
        private bool used;
        public IEnumerator<int> GetEnumerator() { used.ShouldBeFalse(); used = true; trace.Add("enumerator"); return new Cursor(trace, failure); }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        private sealed class Cursor(List<string> trace, Exception? failure) : IEnumerator<int>
        {
            private int index = -1;
            public int Current { get { trace.Add("current"); return 5; } }
            object IEnumerator.Current => Current;
            public bool MoveNext() { trace.Add("move:" + ++index); if (index == 1 && failure is not null) throw failure; return index == 0; }
            public void Reset() => throw new Exception("reset");
            public void Dispose() => trace.Add("dispose");
        }
    }
    // The existing test assembly has InternalsVisibleTo; no public converter API is added.
    private sealed class CountedConverter(List<string> trace) : XmlConverter
    {
        public int Queries, Writes;
        public override Type Type { get { Queries++; trace.Add("type"); return typeof(SafeLayoutPayload); } }
        internal override object? ReadCore(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        internal override bool IsDefaultValue(object value) => throw new Exception("unexpected equality");
        internal override void WriteCore(CoreXmlWriter writer, object value, XmlSerializerOptions options)
        { Writes++; trace.Add("converter"); writer.Settings!.Indent.ShouldBeFalse(); writer.WriteStartElement("e"); writer.WriteEndElement(); writer.WriteString("tail"); }
    }
    private sealed class ThrowingPolicy(List<string> trace, Exception failure) : XmlNamingPolicy
    { public override string ConvertName(string name) { trace.Add("key:" + name); throw failure; } }
    private sealed class TracePolicy : XmlNamingPolicy
    { public readonly List<string> Keys = []; public override string ConvertName(string name) { Keys.Add(name); return "same"; } }
    private sealed class ObservedStream(Exception? failure = null, int failAfterWrites = -1, bool failFlush = false, List<string>? trace = null) : MemoryStream
    {
        public int Writes, Flushes, Closes, Seeks;
        public override void Write(byte[] buffer, int offset, int count)
        { trace?.Add("write"); Writes++; if (failAfterWrites >= 0 && Writes > failAfterWrites) throw failure!; base.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer)
        { trace?.Add("write"); Writes++; if (failAfterWrites >= 0 && Writes > failAfterWrites) throw failure!; byte[] bytes = buffer.ToArray(); base.Write(bytes, 0, bytes.Length); }
        public override void Flush() { trace?.Add("flush"); Flushes++; if (failFlush) throw failure!; base.Flush(); }
        public override long Seek(long offset, SeekOrigin loc) { Seeks++; throw new Exception("Seek"); }
        protected override void Dispose(bool disposing) { Closes++; base.Dispose(disposing); }
    }
}
