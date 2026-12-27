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

public sealed class SafeIndentedWritingTests
{
    private static readonly string N = Environment.NewLine;
    private const string SpaceNamespace = "http://www.w3.org/XML/1998/namespace";
    private const string Nil = "xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"";

    // Shared with the source/PE test: every call exercises six families x three transports.
    public static string AssertRoutes<T>(T value, XmlSerializerOptions options, XmlTypeInfo definition,
        XmlSerializerContext context, string expected)
    {
        var typed = definition as XmlTypeInfo<T> ?? new XmlTypeInfo<T>(definition.RootName.Name, null, definition.Properties, definition.RootName.Namespace);
        context.Options.ShouldBeSameAs(options);
        string? actual = null;
        for (int family = 0; family < 6; family++)
        {
            string text = family == 3 ? S.Serialize(value, options, definition) : Text(family, value, options, typed, context);
            text.ShouldBe(expected); actual ??= text;
            (family == 3 ? S.SerializeToUtf8Bytes(value, options, definition) : Bytes(family, value, options, typed, context)).ShouldBe(Encoding.UTF8.GetBytes(expected));
            using var sink = new ObservedStream();
            if (family == 3) S.Serialize(sink, value, options, definition);
            else Write(family, sink, value, options, typed, context);
            sink.ToArray().ShouldBe(Encoding.UTF8.GetBytes(expected));
            sink.Flushes.ShouldBe(1);
            sink.Closes.ShouldBe(0); sink.Seeks.ShouldBe(0);
            sink.CanWrite.ShouldBeTrue(); options.IsReadOnly.ShouldBeTrue();
            // Historical direct framework control, not a second serializer/binder.
            using var nativeSink = new ObservedStream();
            using (var native = XmlWriter.Create(nativeSink, new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(false, true), OmitXmlDeclaration = true,
                CloseOutput = false, Indent = false, NewLineHandling = NewLineHandling.Entitize
            }))
                native.WriteRaw(expected);
            nativeSink.ToArray().ShouldBe(Encoding.UTF8.GetBytes(expected));
            nativeSink.Flushes.ShouldBe(2); nativeSink.Closes.ShouldBe(0); nativeSink.Seeks.ShouldBe(0);
            nativeSink.CanWrite.ShouldBeTrue();
        }
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.WriteIndented = !options.WriteIndented);
        var copy = new XmlSerializerOptions(options);
        copy.IsReadOnly.ShouldBeFalse(); copy.WriteIndented.ShouldBe(options.WriteIndented);
        copy.TypeInfoResolver.ShouldBeSameAs(context);
        copy.WriteIndented = !options.WriteIndented;
        copy.WriteIndented.ShouldNotBe(options.WriteIndented);
        return actual!;
    }

    [Test]
    public void Known_frames_have_literal_layout_compact_empty_omission_nil_and_all_eighteen_routes()
    {
        foreach (bool indented in new[] { false, true })
        {
            var value = new SafeLayoutRecord();
            var reflection = new XmlSerializerOptions { WriteIndented = indented };
            var definition = reflection.GetTypeInfo(typeof(SafeLayoutRecord));
            var options = new XmlSerializerOptions { WriteIndented = indented };
            var context = new DefinitionContext(options, definition);
            AssertRoutes(value, options, definition, context, KnownWire(indented));
            string actual = S.Serialize(value, reflection); actual.ShouldBe(KnownWire(indented));
            var manual = new XmlTypeInfo<SafeLayoutRecord>("r", null, [
                new XmlPropertyInfo("A", typeof(int), o => ((SafeLayoutRecord)o).A, null),
                new XmlPropertyInfo("List", typeof(List<int>), o => ((SafeLayoutRecord)o).List, null),
                new XmlPropertyInfo("Map", typeof(Dictionary<string, int>), o => ((SafeLayoutRecord)o).Map, null),
                new XmlPropertyInfo("Empty", typeof(SafeLayoutEmpty), o => ((SafeLayoutRecord)o).Empty, null),
                new XmlPropertyInfo("Null", typeof(string), o => ((SafeLayoutRecord)o).Null, null)]);
            var manualOptions = new XmlSerializerOptions { WriteIndented = indented };
            AssertRoutes(value, manualOptions, manual, new DefinitionContext(manualOptions, manual), KnownWire(indented));
            var root = XElement.Parse(actual, LoadOptions.PreserveWhitespace);
            NUnit.Framework.Assert.That(root.Elements().Select(e => e.Name.LocalName), Is.EqualTo(new[] { "A", "List", "Map", "Empty", "Null" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            root.Element("Map")!.Element("Entry")!.Element("Value")!.Value.ShouldBe("7");
            root.Element("Map")!.Element("Entry")!.Attribute("key")!.Value.ShouldBe("k");
            root.Element("Null")!.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance"))!.Value.ShouldBe("true");
            root.Element("Empty")!.Nodes().ShouldBeEmpty();
            var omitted = new XmlTypeInfo<SafeLayoutEmpty>("r", null, [
                new XmlPropertyInfo("skip", typeof(int), _ => 0, null, XmlMemberKind.Element, "", false, 0, (_, _) => false)]);
            S.Serialize(new SafeLayoutEmpty(), new XmlSerializerOptions { WriteIndented = indented }, omitted).ShouldBe("<r />");
            S.Serialize(new List<int>(), new XmlSerializerOptions { WriteIndented = indented }, new XmlTypeInfo<List<int>>("r", null, [])).ShouldBe("<r />");
            S.Serialize(new Dictionary<string, int>(StringComparer.Ordinal), new XmlSerializerOptions { WriteIndented = indented }, new XmlTypeInfo<Dictionary<string, int>>("r", null, [])).ShouldBe("<r />");
            var suppressedText = new XmlTypeInfo<SafeLayoutText>("r", null, [new XmlPropertyInfo("text", typeof(string), _ => "", null, XmlMemberKind.Text, "", false, 0, (_, _) => false)]);
            S.Serialize(new SafeLayoutText(), new XmlSerializerOptions { WriteIndented = indented }, suppressedText).ShouldBe("<r />");
        }
    }

    public static string KnownWire(bool indented) => indented
        ? "<r>" + N + "  <A>1</A>" + N + "  <List>" + N + "    <Item>2</Item>" + N + "    <Item>3</Item>" + N + "  </List>" + N + "  <Map>" + N + "    <Entry key=\"k\">" + N + "      <Value>7</Value>" + N + "    </Entry>" + N + "  </Map>" + N + "  <Empty />" + N + "  <Null " + Nil + " />" + N + "</r>"
        : "<r><A>1</A><List><Item>2</Item><Item>3</Item></List><Map><Entry key=\"k\"><Value>7</Value></Entry></Map><Empty /><Null " + Nil + " /></r>";

    [Test]
    public void Selected_converters_are_opaque_at_root_and_nested_even_for_scalar_collection_and_text_metadata()
    {
        string[] contents = ["<e />tail", "head<e />", "<e />", " \t\n", "<e /><![CDATA[tail]]>", "<!--c--><?pi v?><e />", "<e/>tail", "<d xml:space=\"default\"><e /><f /></d>"];
        string[][] projections = [
            ["E:e", "T:tail"], ["T:head", "E:e"], ["E:e"], ["T: \t\n"],
            ["E:e", "C:tail"], ["!:c", "?:pi:v", "E:e"], ["E:e", "T:tail"], ["E:d", "E:e", "E:f"]];
        for (int variant = 0; variant < contents.Length; variant++) foreach (bool indented in new[] { false, true })
        {
            var converter = new FragmentConverter<SafeLayoutPayload>(variant);
            var options = new XmlSerializerOptions { WriteIndented = indented }; options.Converters.Add(converter);
            var metadata = new XmlTypeInfo<SafeLayoutPayload>("r", null, [new XmlPropertyInfo("unreached", typeof(int), _ => throw new Exception("metadata getter"), null)]);
            string root = S.Serialize(new SafeLayoutPayload(), options, metadata);
            root.ShouldBe("<r>" + contents[variant] + "</r>");
            Nodes(XElement.Parse(root, LoadOptions.PreserveWhitespace)).ShouldBe(projections[variant]);
            var outer = new XmlTypeInfo<SafeLayoutEmpty>("r", null, [
                new XmlPropertyInfo("C", typeof(SafeLayoutPayload), _ => new SafeLayoutPayload(), null), new XmlPropertyInfo("A", typeof(int), _ => 1, null)]);
            string wire = S.Serialize(new SafeLayoutEmpty(), options, outer);
            wire.ShouldBe(indented ? "<r>" + N + "  <C>" + contents[variant] + "</C>" + N + "  <A>1</A>" + N + "</r>" : "<r><C>" + contents[variant] + "</C><A>1</A></r>");
            Nodes(XElement.Parse(wire, LoadOptions.PreserveWhitespace).Element("C")!).ShouldBe(projections[variant]);
            converter.Writes.ShouldBe(2); converter.Writer!.WriteState.ShouldBe(CoreXmlWriteState.Closed);
            converter.SeenIndented.ShouldBe(options.WriteIndented);
        }
        CheckOpaque(7, new FragmentConverter<int>(0));
        CheckOpaque(new List<int> { 1 }, new FragmentConverter<List<int>>(0));
        CheckOpaque(new Dictionary<string, int>(StringComparer.Ordinal) { ["k"] = 1 }, new FragmentConverter<Dictionary<string, int>>(0));
        var textOptions = new XmlSerializerOptions { WriteIndented = true }; textOptions.Converters.Add(new FragmentConverter<SafeLayoutText>(0));
        S.Serialize(new SafeLayoutText(), textOptions, new XmlTypeInfo<SafeLayoutText>("r", null, [new XmlPropertyInfo("text", typeof(string), _ => throw new Exception("text getter"), null, XmlMemberKind.Text)])).ShouldBe("<r><e />tail</r>");
    }

    private static void CheckOpaque<T>(T value, XmlConverter<T> converter)
    {
        var options = new XmlSerializerOptions { WriteIndented = true }; options.Converters.Add(converter);
        S.Serialize(value, options, new XmlTypeInfo<T>("r", null, [])).ShouldBe("<r><e />tail</r>");
    }

    [Test]
    public void Effective_space_inherits_through_structures_resets_locally_restores_siblings_and_never_opens_opaque_frames()
    {
        var child = new XmlTypeInfo<SafeLayoutChild>("unused", null, [Space(_ => "default"), new XmlPropertyInfo("A", typeof(int), _ => 1, null)]);
        var opaque = new FragmentConverter<SafeLayoutPayload>(7);
        var options = new XmlSerializerOptions { WriteIndented = true, TypeInfoResolver = new Definitions(child) }; options.Converters.Add(opaque);
        var root = new XmlTypeInfo<SafeLayoutEmpty>("r", null, [Space(_ => "preserve"),
            new XmlPropertyInfo("d", typeof(SafeLayoutChild), _ => new SafeLayoutChild(), null),
            new XmlPropertyInfo("l", typeof(List<int>), _ => new List<int> { 1, 2 }, null),
            new XmlPropertyInfo("m", typeof(Dictionary<string, int>), _ => new Dictionary<string, int>(StringComparer.Ordinal) { ["k"] = 7 }, null),
            new XmlPropertyInfo("o", typeof(SafeLayoutPayload), _ => new SafeLayoutPayload(), null),
            new XmlPropertyInfo("z", typeof(int), _ => 2, null)]);
        string expected = "<r xml:space=\"preserve\"><d xml:space=\"default\">" + N + "    <A>1</A>" + N + "  </d><l><Item>1</Item><Item>2</Item></l><m><Entry key=\"k\"><Value>7</Value></Entry></m><o><d xml:space=\"default\"><e /><f /></d></o><z>2</z></r>";
        string wire = S.Serialize(new SafeLayoutEmpty(), options, root); wire.ShouldBe(expected);
        var parsed = XElement.Parse(wire, LoadOptions.PreserveWhitespace);
        parsed.Nodes().ShouldAllMatch(n => n.ShouldBeOfType<XElement>());
        // XML 1.0 §2.11 normalizes wire CRLF to LF during XElement.Parse.
        Nodes(parsed.Element("d")!).ShouldBe(new[] { "T:\n    ", "E:A", "T:1", "T:\n  " });
        Nodes(parsed.Element("o")!).ShouldBe(new[] { "E:d", "E:e", "E:f" });
        var preserveChild = new XmlTypeInfo<SafeLayoutChild>("unused", null, [Space(_ => "preserve"), new XmlPropertyInfo("A", typeof(int), _ => 1, null)]);
        var siblings = new XmlTypeInfo<SafeLayoutEmpty>("r", null, [new XmlPropertyInfo("p", typeof(SafeLayoutChild), _ => new SafeLayoutChild(), null), new XmlPropertyInfo("z", typeof(int), _ => 2, null)]);
        S.Serialize(new SafeLayoutEmpty(), new XmlSerializerOptions { WriteIndented = true, TypeInfoResolver = new Definitions(preserveChild) }, siblings).ShouldBe("<r>" + N + "  <p xml:space=\"preserve\"><A>1</A></p>" + N + "  <z>2</z>" + N + "</r>");
        foreach (string invalid in new[] { "invalid", "PRESERVE", "" })
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.Serialize(new SafeLayoutEmpty(), new XmlSerializerOptions { WriteIndented = true }, new XmlTypeInfo<SafeLayoutEmpty>("r", null, [Space(_ => invalid)])));
    }

    [Test]
    public void Preserve_walks_ordinary_and_dictionary_value_frames_until_a_native_default_reset()
    {
        var child = new XmlTypeInfo<SafeLayoutChild>("unused", null, [Space(o => ((SafeLayoutChild)o).Space), new XmlPropertyInfo("A", typeof(int), _ => 1, null)]);
        var info = new XmlTypeInfo<SafeLayoutEmpty>("r", null, [Space(_ => "preserve"),
            new XmlPropertyInfo("plain", typeof(SafeLayoutChild), _ => new SafeLayoutChild(), null),
            new XmlPropertyInfo("map", typeof(Dictionary<string, SafeLayoutChild>), _ => new Dictionary<string, SafeLayoutChild>(StringComparer.Ordinal) { ["k"] = new() { Space = "default" } }, null)]);
        var options = new XmlSerializerOptions { WriteIndented = true, TypeInfoResolver = new Definitions(child) };
        string wire = S.Serialize(new SafeLayoutEmpty(), options, info);
        wire.ShouldBe("<r xml:space=\"preserve\"><plain><A>1</A></plain><map><Entry key=\"k\"><Value xml:space=\"default\">" + N + "        <A>1</A>" + N + "      </Value></Entry></map></r>");
        var tree = XElement.Parse(wire, LoadOptions.PreserveWhitespace);
        tree.Element("plain")!.Nodes().ShouldAllMatch(n => n.ShouldBeOfType<XElement>());
        tree.Element("map")!.Element("Entry")!.Nodes().ShouldAllMatch(n => n.ShouldBeOfType<XElement>());
    }

    [Test]
    public void Data_newlines_unicode_escaping_and_node_values_are_not_layout_and_mixed_metadata_still_rejects()
    {
        const string value = "a\r\nb\nc\rd\t&<\"Ω😀";
        const string textWire = "a&#xD;\nb\nc&#xD;d\t&amp;&lt;\"Ω😀";
        const string attributeWire = "a&#xD;&#xA;b&#xA;c&#xD;d&#x9;&amp;&lt;&quot;Ω😀";
        foreach (bool indented in new[] { false, true })
        {
            var options = new XmlSerializerOptions { WriteIndented = indented };
            var text = new XmlTypeInfo<SafeLayoutText>("r", null, [new XmlPropertyInfo("a", typeof(string), _ => value, null, XmlMemberKind.Attribute), new XmlPropertyInfo("text", typeof(string), _ => value, null, XmlMemberKind.Text)]);
            string expected = "<r a=\"" + attributeWire + "\">" + textWire + "</r>";
            string actual = S.Serialize(new SafeLayoutText(), options, text); actual.ShouldBe(expected);
            var parsed = XElement.Parse(actual, LoadOptions.PreserveWhitespace); parsed.Value.ShouldBe(value); parsed.Attribute("a")!.Value.ShouldBe(value);
            var routeOptions = new XmlSerializerOptions { WriteIndented = indented };
            AssertRoutes(new SafeLayoutText(), routeOptions, text, new DefinitionContext(routeOptions, text), expected);
            S.Serialize(value, options, new XmlTypeInfo<string>("r", null, [])).ShouldBe("<r>" + textWire + "</r>");
            string map = S.Serialize(new Dictionary<string, string>(StringComparer.Ordinal) { [value] = value }, options, new XmlTypeInfo<Dictionary<string, string>>("r", null, []));
            map.ShouldBe(indented ? "<r>" + N + "  <Entry key=\"" + attributeWire + "\">" + N + "    <Value>" + textWire + "</Value>" + N + "  </Entry>" + N + "</r>" : "<r><Entry key=\"" + attributeWire + "\"><Value>" + textWire + "</Value></Entry></r>");
            var entry = XElement.Parse(map, LoadOptions.PreserveWhitespace).Element("Entry")!; entry.Attribute("key")!.Value.ShouldBe(value); entry.Element("Value")!.Value.ShouldBe(value);
            foreach (string bad in new[] { "\u0001", "\ud800", "\udfff" })
            {
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.Serialize(bad, options));
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.Serialize(new SafeLayoutEmpty(), options, new XmlTypeInfo<SafeLayoutEmpty>("r", null, [new XmlPropertyInfo("a", typeof(string), _ => bad, null, XmlMemberKind.Attribute)])));
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.Serialize(new Dictionary<string, int>(StringComparer.Ordinal) { [bad] = 1 }, options));
            }
        }
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => new XmlTypeInfo<SafeLayoutEmpty>("r", null, [new XmlPropertyInfo("t", typeof(string), _ => "", null, XmlMemberKind.Text), new XmlPropertyInfo("e", typeof(int), _ => 1, null)]));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => new XmlTypeInfo<SafeLayoutEmpty>("bad name", null, []));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlPropertyInfo("xmlns", typeof(string), _ => "x", null, XmlMemberKind.Attribute));
    }

    [Test]
    public void Explicit_root_is_operation_local_while_other_types_use_actual_options_not_the_metadata_owner()
    {
        var selectedChild = new XmlTypeInfo<SafeLayoutChild>("unused", null, [new XmlPropertyInfo("actual", typeof(int), _ => 9, null)]);
        var cachedRoot = new XmlTypeInfo<SafeLayoutEmpty>("cached", null, []);
        var resolver = new Definitions(cachedRoot, selectedChild);
        var authoritative = new XmlTypeInfo<SafeLayoutEmpty>("explicit", null, [new XmlPropertyInfo("C", typeof(SafeLayoutChild), _ => new SafeLayoutChild(), null)]);
        foreach (bool indented in new[] { false, true })
        {
            var options = new XmlSerializerOptions { WriteIndented = indented, TypeInfoResolver = resolver };
            options.GetTypeInfo(typeof(SafeLayoutEmpty)).ShouldBeSameAs(cachedRoot);
            string expected = indented ? "<explicit>" + N + "  <C>" + N + "    <actual>9</actual>" + N + "  </C>" + N + "</explicit>" : "<explicit><C><actual>9</actual></C></explicit>";
            S.Serialize(new SafeLayoutEmpty(), options, authoritative).ShouldBe(expected);
            S.Serialize(new SafeLayoutEmpty(), options, (XmlTypeInfo)authoritative).ShouldBe(expected);
            S.SerializeToUtf8Bytes(new SafeLayoutEmpty(), options, authoritative).ShouldBe(Encoding.UTF8.GetBytes(expected));
            options.GetTypeInfo(typeof(SafeLayoutEmpty)).ShouldBeSameAs(cachedRoot);
        }
        var recursive = new XmlTypeInfo<SafeLayoutLink>("local", null, [new XmlPropertyInfo("next", typeof(SafeLayoutLink), o => ((SafeLayoutLink)o).Next, null)]);
        var noContracts = new Definitions();
        S.Serialize(new SafeLayoutLink { Next = new SafeLayoutLink() }, new XmlSerializerOptions { WriteIndented = true, TypeInfoResolver = noContracts }, recursive).ShouldBe("<local>" + N + "  <next>" + N + "    <next " + Nil + " />" + N + "  </next>" + N + "</local>");
        noContracts.Trace.ShouldBeEmpty();
    }

    [Test]
    public void Effects_run_once_in_attribute_content_callback_order_without_precount_or_replay()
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
            string wire = S.Serialize(new SafeLayoutEmpty(), new XmlSerializerOptions { WriteIndented = indented, TypeInfoResolver = resolver }, info);
            NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "before", "get:a", "predicate:a", "get:c", "predicate:c", "get:x", "get:items", "enumerator", "move:0", "current", "move:1", "dispose", "get:zero", "predicate:zero", "equals:default-left", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            resolver.Trace.ShouldBe(new[] { typeof(SafeLayoutChild) });
            wire.ShouldBe(indented ? "<r a=\"1\">" + N + "  <c>" + N + "    <x>4</x>" + N + "  </c>" + N + "  <items>" + N + "    <Item>5</Item>" + N + "  </items>" + N + "</r>" : "<r a=\"1\"><c><x>4</x></c><items><Item>5</Item></items></r>");
        }
    }

    [Test]
    public void Converter_type_queries_follow_only_existing_validation_and_dispatch_seams()
    {
        foreach (bool indented in new[] { false, true })
        {
            var trace = new List<string>(); var converter = new CountedConverter(trace);
            var options = new XmlSerializerOptions { WriteIndented = indented }; options.Converters.Add(converter);
            XmlPropertyInfo Member(string name, Type type, object value) => new(name, type, _ => { trace.Add("get:" + name); return value; }, null,
                XmlMemberKind.Element, "", false, 0, (_, _) => { trace.Add("predicate:" + name); return true; });
            var info = new XmlTypeInfo<SafeLayoutEmpty>("r", null, [Member("A", typeof(int), 1), Member("C", typeof(SafeLayoutPayload), new SafeLayoutPayload())],
                "", _ => trace.Add("before"), _ => trace.Add("after"), null, null);
            S.Serialize(new SafeLayoutEmpty(), options, info).ShouldBe(indented ? "<r>" + N + "  <A>1</A>" + N + "  <C><e />tail</C>" + N + "</r>" : "<r><A>1</A><C><e />tail</C></r>");
            NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "type", "type", "before", "get:A", "predicate:A", "type", "get:C", "predicate:C", "type", "converter", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            converter.Queries.ShouldBe(4); converter.Writes.ShouldBe(1);
        }
    }

    [Test]
    public void Selection_required_NRT_null_depth_cycle_and_key_errors_remain_real_and_precede_child_layout()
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
                var failure = TestRecord.Exception(() => S.Serialize(sink, new SafeLayoutEmpty(), new XmlSerializerOptions { WriteIndented = indented, RespectNullableAnnotations = !string.Equals(scenario, "depth", StringComparison.Ordinal), MaxDepth = string.Equals(scenario, "depth", StringComparison.Ordinal) ? 1 : 64 }, info));
                if (scenario is "getter" or "predicate") failure.ShouldBeSameAs(primary); else failure.ShouldBeOfType<XmlProcessingException>();
                NUnit.Framework.Assert.That(trace, Is.EqualTo(string.Equals(scenario, "getter", StringComparison.Ordinal) ? new[] { "before", "get" } : new[] { "before", "get", "predicate" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
                Encoding.UTF8.GetString(sink.ToArray()).ShouldNotContain(N + "  ",Shouldly.Case.Sensitive); sink.Closes.ShouldBe(0);
            }
            var nullInfo = new XmlTypeInfo<SafeLayoutEmpty>("r", null, [new XmlPropertyInfo("n", typeof(string), _ => null, null)]);
            S.Serialize(new SafeLayoutEmpty(), new XmlSerializerOptions { WriteIndented = indented, IgnoreNullValues = true }, nullInfo).ShouldBe("<r />");
            S.Serialize(new SafeLayoutEmpty(), new XmlSerializerOptions { WriteIndented = indented }, nullInfo).ShouldBe(indented ? "<r>" + N + "  <n " + Nil + " />" + N + "</r>" : "<r><n " + Nil + " /></r>");
            var link = new SafeLayoutLink(); link.Next = link;
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(link, new XmlSerializerOptions { WriteIndented = indented }));
            foreach (int depth in new[] { 1, 2 })
            {
                using var sink = new ObservedStream();
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(sink, new Dictionary<string, int>(StringComparer.Ordinal) { ["k"] = 7 }, new XmlSerializerOptions { WriteIndented = indented, MaxDepth = depth }, new XmlTypeInfo<Dictionary<string, int>>("r", null, [])));
                string prefix = Encoding.UTF8.GetString(sink.ToArray());
                if (depth == 1) prefix.ShouldNotContain("Entry",Shouldly.Case.Sensitive);
                else { prefix.ShouldContain("key=\"k\"",Shouldly.Case.Sensitive); prefix.ShouldNotContain("Value",Shouldly.Case.Sensitive); prefix.ShouldNotContain(N + "    ",Shouldly.Case.Sensitive); }
            }
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(new List<int> { 1 }, new XmlSerializerOptions { WriteIndented = indented, MaxDepth = 1 }));
            var policy = new TracePolicy();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1, ["b"] = 2 }, new XmlSerializerOptions { WriteIndented = indented, DictionaryKeyPolicy = policy }));
            NUnit.Framework.Assert.That(policy.Keys, Is.EqualTo(new[] { "a", "b" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }
    }

    [Test]
    public void Reached_callback_enumerator_and_key_policy_failures_preserve_primary_without_close_layout_or_replay()
    {
        foreach (bool indented in new[] { false, true }) foreach (string scenario in new[] { "before", "after", "enumerator", "policy" })
        {
            var primary = new ApplicationException(scenario); var secondary = new IOException("cleanup"); var trace = new List<string>();
            using var sink = new ObservedStream(secondary, failFlush: true, trace: trace);
            var options = new XmlSerializerOptions { WriteIndented = indented };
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
                "after" => "<r>" + (indented ? N + "  " : "") + "<v>1</v></r>",
                "enumerator" => "<r>" + (indented ? N + "  " : "") + "<Item>5</Item></r>",
                _ => "<r />"
            });
        }
    }

    [Test]
    public void Borrowed_sink_prefix_IO_primary_cleanup_final_flush_and_callback_phase_do_not_claim_transactionality()
    {
        foreach (bool indented in new[] { false, true }) foreach (int family in Enumerable.Range(0, 6))
        {
            foreach (string failureMode in new[] { "none", "primary", "write", "late-write", "flush", "primary-and-flush", "primary-prefix-and-flush" })
            {
                var primary = new ApplicationException("primary"); var io = new IOException("sink"); var trace = new List<string>();
                var payload = new FragmentConverter<SafeLayoutPayload>(0, failureMode.StartsWith("primary", StringComparison.Ordinal) ? primary : null, string.Equals(failureMode, "late-write", StringComparison.Ordinal) || failureMode.Contains("prefix", StringComparison.Ordinal) ? 40000 : 0, trace);
                var options = new XmlSerializerOptions { WriteIndented = indented }; options.Converters.Add(payload);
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
                    Encoding.UTF8.GetString(sink.ToArray()).ShouldBe("<r>" + (indented ? N + "  " : "") + "<C>" + (prefix ? new string('x', 40000) : "")
                        + "<e />tail</C>" + (!modelFailure && indented ? N : "") + "</r>");
                }
            }
        }
        // Owned facade failures also preserve the exact primary; no partial result is returned.
        foreach (int family in Enumerable.Range(0, 6))
        {
            var primary = new ApplicationException("owned"); var options = new XmlSerializerOptions { WriteIndented = true };
            var converter = new FragmentConverter<SafeLayoutPayload>(0, primary); options.Converters.Add(converter);
            var info = new XmlTypeInfo<SafeLayoutPayload>("r", null, []); var context = new DefinitionContext(options, info);
            TestRecord.Exception(() => Text(family, new SafeLayoutPayload(), options, info, context)).ShouldBeSameAs(primary);
            converter.Writer!.WriteState.ShouldBe(CoreXmlWriteState.Closed);
            TestRecord.Exception(() => Bytes(family, new SafeLayoutPayload(), options, info, context)).ShouldBeSameAs(primary);
            converter.Writer!.WriteState.ShouldBe(CoreXmlWriteState.Closed);
        }
    }

    private static XmlPropertyInfo Space(Func<object, object?> get) => new("space", typeof(string), get, null, XmlMemberKind.Attribute, SpaceNamespace);
    private static string[] Nodes(XElement host) => host.Nodes().SelectMany(Project).ToArray();
    private static IEnumerable<string> Project(XNode node)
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

    private static string Text<T>(int route, T value, XmlSerializerOptions options, XmlTypeInfo<T> info, XmlSerializerContext context) => route switch
    {
        0 => S.Serialize(value, options), 1 => S.Serialize(value, typeof(T), options),
        2 => S.Serialize(value, options, info), 3 => S.Serialize(value, options, (XmlTypeInfo)info),
        4 => S.Serialize(value, context), _ => S.Serialize(value, typeof(T), context)
    };
    private static byte[] Bytes<T>(int route, T value, XmlSerializerOptions options, XmlTypeInfo<T> info, XmlSerializerContext context) => route switch
    {
        0 => S.SerializeToUtf8Bytes(value, options), 1 => S.SerializeToUtf8Bytes(value, typeof(T), options),
        2 => S.SerializeToUtf8Bytes(value, options, info), 3 => S.SerializeToUtf8Bytes(value, options, (XmlTypeInfo)info),
        4 => S.SerializeToUtf8Bytes(value, context), _ => S.SerializeToUtf8Bytes(value, typeof(T), context)
    };
    private static void Write<T>(int route, Stream sink, T value, XmlSerializerOptions options, XmlTypeInfo<T> info, XmlSerializerContext context)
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

[XmlRoot("r")]
public class SafeLayoutRecord
{
    public int A { get; set; } = 1;
    public List<int> List { get; set; } = [2, 3];
    public Dictionary<string, int> Map { get; set; } = new(StringComparer.Ordinal) { ["k"] = 7 };
    public SafeLayoutEmpty Empty { get; set; } = new();
    public string? Null { get; set; }
}
[XmlRoot("r")] public class SafeLayoutEnvelope { public SafeLayoutPayload C { get; set; } = new(); }
public class SafeLayoutEmpty;
public class SafeLayoutChild { public string? Space { get; set; } }
public class SafeLayoutText;
public class SafeLayoutPayload;
public class SafeLayoutLink { public SafeLayoutLink? Next { get; set; } }
