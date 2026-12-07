using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class CaseInsensitiveMemberTests
{
    [XmlRoot("wire")]
    public sealed class Pair
    {
        [XmlAttribute("Id")] public int A { get; set; }
        [XmlElement("Value")] public int B { get; set; }
        [XmlIgnore] public string? Text { get; set; }
        [XmlIgnore] public Pair? Next { get; set; }
        [XmlIgnore] public Child? Child { get; set; }
    }
    public sealed class Child { public int Value { get; set; } }
    private sealed class Probe(Func<Type, XmlTypeInfo?> get) : IXmlTypeInfoResolver
    { public int Calls; public XmlTypeInfo? GetTypeInfo(Type type) { Interlocked.Increment(ref Calls); return get(type); } }
    private static XmlPropertyInfo Member(string name, Action<object, object?>? set = null, XmlMemberKind kind = XmlMemberKind.Element, string ns = "", bool required = false) =>
        new(name, typeof(int), o => kind == XmlMemberKind.Attribute ? ((Pair)o).A : ((Pair)o).B,
            set ?? ((o, v) => { if (kind == XmlMemberKind.Attribute) ((Pair)o).A = (int)v!; else ((Pair)o).B = (int)v!; }), kind, ns, required);
    private static XmlTypeInfo Info() => new(typeof(Pair), "wire", () => new Pair(), [Member("Id", kind: XmlMemberKind.Attribute), Member("Value")]);
    private static XmlSerializerOptions Options(XmlTypeInfo info, bool enabled = true, XmlUnmappedMemberHandling unmapped = XmlUnmappedMemberHandling.Disallow) =>
        new() { PropertyNameCaseInsensitive = enabled, UnmappedMemberHandling = unmapped, TypeInfoResolver = new Probe(t => t == info.Type ? info : null) };
    private static Pair Read(string xml, XmlSerializerOptions options, XmlTypeInfo info) => Assert.IsType<Pair>(Serializer.Deserialize(xml, options, info));
    private const string Alias = "<wire iD='11'><vALuE>17</vALuE></wire>";

    [Fact]
    public void Public_bool_shape_default_and_copy_cover_mutability_and_freeze_boundaries()
    {
        var property = typeof(XmlSerializerOptions).GetProperty(nameof(XmlSerializerOptions.PropertyNameCaseInsensitive))!;
        Assert.Equal(typeof(bool), property.PropertyType); Assert.True(property.GetMethod!.IsPublic); Assert.True(property.SetMethod!.IsPublic);
        Assert.False(property.GetMethod.IsStatic); Assert.False(property.SetMethod.IsStatic); Assert.Empty(property.GetIndexParameters());
        Assert.Empty(property.CustomAttributes); Assert.Empty(property.GetMethod.CustomAttributes); Assert.Empty(property.SetMethod.CustomAttributes);
        Assert.False(new XmlSerializerOptions().PropertyNameCaseInsensitive); Assert.False(XmlSerializerOptions.Default.PropertyNameCaseInsensitive);
        var setting = typeof(XmlSourceGenerationOptionsAttribute).GetProperty(nameof(XmlSerializerOptions.PropertyNameCaseInsensitive))!;
        Assert.Equal(typeof(bool), setting.PropertyType); Assert.True(setting.GetMethod!.IsPublic); Assert.True(setting.SetMethod!.IsPublic);
        Assert.False(setting.GetMethod.IsStatic); Assert.False(setting.SetMethod.IsStatic); Assert.Empty(setting.GetIndexParameters());
        Assert.False(new XmlSourceGenerationOptionsAttribute().PropertyNameCaseInsensitive);
        foreach (bool enabled in new[] { false, true })
        {
            var source = new XmlSerializerOptions { PropertyNameCaseInsensitive = enabled }; var copy = new XmlSerializerOptions(source);
            Assert.Equal(enabled, copy.PropertyNameCaseInsensitive); Assert.False(copy.IsReadOnly);
            copy.PropertyNameCaseInsensitive = !enabled; Assert.Equal(enabled, source.PropertyNameCaseInsensitive);
            source.MakeReadOnly(); var fromFrozen = new XmlSerializerOptions(source); Assert.Equal(enabled, fromFrozen.PropertyNameCaseInsensitive);
            fromFrozen.PropertyNameCaseInsensitive = !enabled;
            Assert.Throws<InvalidOperationException>(() => source.PropertyNameCaseInsensitive = enabled);
        }
        var info = Info();
        foreach (var freeze in new Action<XmlSerializerOptions>[] { o => o.GetTypeInfo(typeof(Pair)), o => o.TryGetTypeInfo(typeof(Pair), out _),
            o => Serializer.Serialize(new Pair(), o), o => Read("<wire/>", o, info), o => { using var reader = o.CreateReader(new StringReader("<wire/>")); } })
        {
            var options = Options(info); freeze(options); Assert.True(options.IsReadOnly);
            Assert.Throws<InvalidOperationException>(() => options.PropertyNameCaseInsensitive = true);
            Assert.Throws<InvalidOperationException>(() => options.PropertyNameCaseInsensitive = false);
        }
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public void Reflection_reads_use_XML_mapping_names_and_preserve_false_skip_or_disallow(bool enabled, bool disallow)
    {
        var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = enabled,
            UnmappedMemberHandling = disallow ? XmlUnmappedMemberHandling.Disallow : XmlUnmappedMemberHandling.Skip };
        if (!enabled && disallow) Assert.Contains("Unmapped XML member", Assert.Throws<System.Text.Xml.XmlProcessingException>(() => Serializer.Deserialize<Pair>(Alias, options)).Message);
        else
        {
            var value = Serializer.Deserialize<Pair>(Alias, options)!; Assert.Equal(enabled ? (11, 17) : (0, 0), (value.A, value.B));
            Assert.Equal("<wire Id=\"11\"><Value>17</Value></wire>", Serializer.Serialize(new Pair { A = 11, B = 17 }, options));
        }
    }

    [Fact]
    public void Real_generated_context_retains_supplied_options_and_exact_definition_with_runtime_only_setting()
    {
        var supplied = new XmlSerializerOptions { PropertyNameCaseInsensitive = true }; var context = new OwnedOptionsContext(supplied);
        var info = Assert.IsType<XmlTypeInfo<ContextOptionsModel>>(context.GetTypeInfo(typeof(ContextOptionsModel)));
        Assert.Same(supplied, context.Options); Assert.Same(context, supplied.TypeInfoResolver); Assert.True(supplied.IsReadOnly);
        Assert.Same(info, supplied.GetTypeInfo(typeof(ContextOptionsModel)));
        var value = Serializer.Deserialize<ContextOptionsModel>("<wire><vALuE>17</vALuE><lABEL>eleven</lABEL></wire>", context)!;
        Assert.Equal(17, value.Value); Assert.Equal("eleven", value.Label);
        Assert.False(new OwnedOptionsContext().Options.PropertyNameCaseInsensitive);
        var copy = new XmlSerializerOptions(supplied) { PropertyNameCaseInsensitive = false, UnmappedMemberHandling = XmlUnmappedMemberHandling.Skip };
        Assert.Equal(0, Serializer.Deserialize<ContextOptionsModel>("<wire><VALUE>17</VALUE></wire>", copy)!.Value);
        Assert.Same(supplied, context.Options); Assert.True(supplied.PropertyNameCaseInsensitive);
    }

    [Theory]
    [InlineData("en-US")] [InlineData("tr-TR")]
    public void Ordinal_name_matching_keeps_namespace_kind_and_Turkish_letters_distinct(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture); var assigned = new Dictionary<string, int>();
            XmlPropertyInfo P(string name, string key, string ns, XmlMemberKind kind = XmlMemberKind.Element) =>
                Member(name, (_, v) => assigned.Add(key, (int)v!), kind, ns);
            var info = new XmlTypeInfo(typeof(Pair), "wire", () => new Pair(), [P("I", "attribute", "urn:A", XmlMemberKind.Attribute),
                P("i", "element", "urn:A"), P("I", "namespace", "urn:a"), P("ı", "dotless", "urn:A"), P("İ", "dotted", "urn:A")]);
            Read("<wire xmlns:a='urn:A' xmlns:b='urn:a' a:i='11'><a:I>17</a:I><b:i>19</b:i><a:ı>23</a:ı><a:İ>29</a:İ></wire>", Options(info), info);
            Assert.Equal(11, assigned["attribute"]); Assert.Equal(17, assigned["element"]); Assert.Equal(19, assigned["namespace"]);
            Assert.Equal(23, assigned["dotless"]); Assert.Equal(29, assigned["dotted"]);
            Assert.False(StringComparer.OrdinalIgnoreCase.Equals("i", "ı")); Assert.False(StringComparer.OrdinalIgnoreCase.Equals("i", "İ"));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public void Selected_folded_collisions_reject_before_this_objects_factory_and_read_hooks(bool attribute, bool disallow)
    {
        int factories = 0, before = 0, after = 0, sets = 0; var kind = attribute ? XmlMemberKind.Attribute : XmlMemberKind.Element;
        var info = new XmlTypeInfo(typeof(Pair), "wire", () => { factories++; return new Pair(); },
            [Member("Name", (_, _) => sets++, kind), Member("name", (_, _) => sets++, kind)], "", null, null, _ => before++, _ => after++);
        var enabled = Options(info, unmapped: disallow ? XmlUnmappedMemberHandling.Disallow : XmlUnmappedMemberHandling.Skip);
        Assert.Same(info, enabled.GetTypeInfo(typeof(Pair))); Assert.True(enabled.TryGetTypeInfo(typeof(Pair), out var queried)); Assert.Same(info, queried);
        Assert.Contains("Case-insensitive XML member name 'name' is ambiguous", Assert.Throws<InvalidOperationException>(() => Read("<wire/>", enabled, info)).Message);
        Assert.Equal((0, 0, 0, 0), (factories, before, after, sets));
        var sensitive = Options(info, false); Read("<wire/>", sensitive, info); Assert.Equal((1, 1, 1, 0), (factories, before, after, sets));
        Assert.Equal(Serializer.Serialize(new Pair { A = 11, B = 17 }, sensitive, info), Serializer.Serialize(new Pair { A = 11, B = 17 }, enabled, info));
        Assert.Equal(new[] { "Name", "name" }, info.Properties.Select(p => p.Name));
    }

    [Fact]
    public void Legacy_null_text_name_remains_index_dispatched_without_hashing_failure()
    {
        var info = new XmlTypeInfo(typeof(Pair), "wire", () => new Pair(), [Member("Id", kind: XmlMemberKind.Attribute),
            new XmlPropertyInfo(null!, typeof(string), o => ((Pair)o).Text, (o, v) => ((Pair)o).Text = (string?)v, XmlMemberKind.Text)]);
        var value = Read("<wire ID='11'>seventeen</wire>", Options(info), info); Assert.Equal(11, value.A); Assert.Equal("seventeen", value.Text);
        Assert.Null(info.Properties.Single(p => p.Kind == XmlMemberKind.Text).Name);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Alias_input_duplicates_keep_first_assignment_and_do_not_call_second_setter(bool attribute)
    {
        var receiver = new Pair(); int sets = 0, after = 0; var kind = attribute ? XmlMemberKind.Attribute : XmlMemberKind.Element;
        var info = new XmlTypeInfo(typeof(Pair), "wire", () => receiver, [Member("Value", (o, v) => { sets++; ((Pair)o).B = (int)v!; }, kind)],
            "", null, null, null, _ => after++);
        string xml = attribute ? "<wire Value='11' vALUE='17'/>" : "<wire><Value>11</Value><vALUE>17</vALUE></wire>";
        Assert.Contains("Duplicate member", Assert.Throws<System.Text.Xml.XmlProcessingException>(() => Read(xml, Options(info), info)).Message);
        Assert.Equal(1, sets); Assert.Equal(11, receiver.B); Assert.Equal(0, after);
    }

    [Fact]
    public void Duplicate_alias_child_is_rejected_before_a_second_child_factory()
    {
        int children = 0, sets = 0; var parent = new Pair();
        var child = new XmlTypeInfo(typeof(Child), "child", () => { children++; return new Child(); },
            [new("Value", typeof(int), o => ((Child)o).Value, (o, v) => ((Child)o).Value = (int)v!)]);
        var info = new XmlTypeInfo(typeof(Pair), "wire", () => parent,
            [new("Child", typeof(Child), o => ((Pair)o).Child, (o, v) => { sets++; ((Pair)o).Child = (Child?)v; })]);
        var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, TypeInfoResolver = new Probe(t => t == typeof(Child) ? child : null) };
        Assert.Contains("Duplicate member", Assert.Throws<System.Text.Xml.XmlProcessingException>(() => Read("<wire><Child><Value>11</Value></Child><cHILD><Value>17</Value></cHILD></wire>", options, info)).Message);
        Assert.Equal(1, children); Assert.Equal(1, sets); Assert.Equal(11, parent.Child!.Value);
    }

    [Theory]
    [InlineData("root")] [InlineData("end-tag")] [InlineData("attributes")] [InlineData("expanded")]
    [InlineData("item")] [InlineData("entry")] [InlineData("value")] [InlineData("key")] [InlineData("nil-alias")] [InlineData("root-namespace")]
    public void Root_parser_and_collection_structure_do_not_inherit_member_case_matching(string kind)
    {
        var info = Info(); var options = Options(info);
        string xml = kind switch { "root" => "<WIRE/>", "end-tag" => "<wire><Value>11</value></wire>", "attributes" => "<wire Id='11' Id='17'/>",
            "expanded" => "<wire xmlns:a='urn:a' xmlns:b='urn:a' a:Id='11' b:Id='17'/>", "item" => "<wire><item>17</item></wire>",
            "entry" => "<wire><entry key='x'><Value>17</Value></entry></wire>", "value" => "<wire><Entry key='x'><value>17</value></Entry></wire>",
            "key" => "<wire><Entry Key='x'><Value>17</Value></Entry></wire>", "nil-alias" => "<wire xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:NIL='true'/>",
            _ => "<wire xmlns='urn:wrong'/>" };
        if (kind == "item") Assert.Throws<System.Text.Xml.XmlProcessingException>(() => Serializer.Deserialize(xml, options, new XmlTypeInfo<List<int>>("wire", () => [], [])));
        else if (kind is "entry" or "value" or "key") Assert.Throws<System.Text.Xml.XmlProcessingException>(() => Serializer.Deserialize(xml, options, new XmlTypeInfo<Dictionary<string, int>>("wire", () => [], [])));
        else Assert.Throws<System.Text.Xml.XmlProcessingException>(() => Read(xml, options, info));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Required_and_definition_unmapped_policy_still_govern_ordinary_binding(bool disallow)
    {
        var info = new XmlTypeInfo(typeof(Pair), "wire", () => new Pair(), [Member("Value", required: true)], "", null, null, null, null,
            disallow ? XmlUnmappedMemberHandling.Disallow : XmlUnmappedMemberHandling.Skip);
        var options = Options(info, unmapped: disallow ? XmlUnmappedMemberHandling.Skip : XmlUnmappedMemberHandling.Disallow);
        Assert.Equal(17, Read("<wire><vALUE>17</vALUE></wire>", options, info).B);
        Assert.Contains("Required member", Assert.Throws<System.Text.Xml.XmlProcessingException>(() => Read("<wire/>", options, info)).Message);
        const string unknown = "<wire><Value>17</Value><Mystery>11</Mystery></wire>";
        if (disallow) Assert.Contains("Unmapped XML member", Assert.Throws<System.Text.Xml.XmlProcessingException>(() => Read(unknown, options, info)).Message);
        else Assert.Equal(17, Read(unknown, options, info).B);
    }

    [Fact]
    public void Nested_collision_precedes_child_effects_not_enclosing_factory_hooks_or_prior_assignments()
    {
        var parent = new Pair(); int parents = 0, parentBefore = 0, childFactories = 0, childBefore = 0, childQueries = 0;
        var child = new XmlTypeInfo(typeof(Child), "child", () => { childFactories++; return new Child(); },
            [new("Value", typeof(int), _ => 0, (_, _) => { }), new("value", typeof(int), _ => 0, (_, _) => { })], "", null, null, _ => childBefore++, null);
        var info = new XmlTypeInfo(typeof(Pair), "wire", () => { parents++; return parent; }, [Member("Id", kind: XmlMemberKind.Attribute),
            new("Child", typeof(Child), o => ((Pair)o).Child, (o, v) => ((Pair)o).Child = (Child?)v)], "", null, null, _ => parentBefore++, null);
        var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, TypeInfoResolver = new Probe(_ => { childQueries++; return child; }) };
        Assert.Throws<InvalidOperationException>(() => Read("<wire iD='11'><cHILD/></wire>", options, info));
        Assert.Equal((1, 1, 1, 0, 0), (parents, parentBefore, childQueries, childFactories, childBefore)); Assert.Equal(11, parent.A); Assert.Null(parent.Child);
    }

    [Fact]
    public void Explicit_self_recursive_definition_bypasses_cached_absence_without_warming_or_repairing_it()
    {
        int factories = 0; var info = new XmlTypeInfo(typeof(Pair), "wire", () => { factories++; return new Pair(); },
            [new("Next", typeof(Pair), o => ((Pair)o).Next, (o, v) => ((Pair)o).Next = (Pair?)v)]);
        var probe = new Probe(_ => null); var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, TypeInfoResolver = probe };
        Assert.NotNull(Read("<wire><nEXT/></wire>", options, info).Next); Assert.Equal(0, probe.Calls); Assert.Equal(2, factories);
        Assert.False(options.TryGetTypeInfo(typeof(Pair), out var absent)); Assert.Null(absent); Assert.Equal(1, probe.Calls);
        Assert.NotNull(Read("<wire><NEXT/></wire>", options, info).Next); Assert.Equal(1, probe.Calls); Assert.Equal(4, factories);
    }

    [Fact]
    public void Converter_nil_scalar_and_collection_bypasses_do_not_bind_unselected_colliding_metadata()
    {
        var properties = new[] { Member("Value"), Member("value") }; int factories = 0;
        var info = new XmlTypeInfo(typeof(Pair), "wire", () => { factories++; return new Pair(); }, properties);
        var options = Options(info); options.Converters.Add(new Converter());
        Assert.Equal(17, Read("<wire>converted</wire>", options, info).B); Assert.Equal(0, factories);
        var nil = Options(info); Assert.Null(Serializer.Deserialize("<wire xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>", nil, info));
        Assert.Equal(17, Serializer.Deserialize("<wire>17</wire>", new XmlSerializerOptions { PropertyNameCaseInsensitive = true }, new XmlTypeInfo<int>("wire", () => 0, properties)));
        Assert.Equal(new[] { 17 }, Serializer.Deserialize("<wire><Item>17</Item></wire>", new XmlSerializerOptions { PropertyNameCaseInsensitive = true }, new XmlTypeInfo<List<int>>("wire", () => [], properties)));
        Assert.Equal(0, factories);
    }
    private sealed class Converter : XmlConverter<Pair>
    {
        public override Pair Read(CoreXmlReader reader, XmlSerializerOptions options) { Assert.Equal("converted", reader.ReadElementContentAsString()); return new Pair { B = 17 }; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Pair value, XmlSerializerOptions options) => writer.WriteString("converted");
    }

    [Fact]
    public void Modified_and_same_type_definitions_keep_their_own_maps_without_CLR_rediscovery()
    {
        var first = new XmlTypeInfo(typeof(Pair), "wire", () => new Pair(), [Member("First")]);
        var second = new XmlTypeInfo(typeof(Pair), "wire", () => new Pair(), [Member("Replacement")]);
        var a = Options(first); var b = Options(second);
        Assert.Equal(11, Serializer.Deserialize<Pair>("<wire><FIRST>11</FIRST></wire>", a)!.B);
        Assert.Equal(17, Serializer.Deserialize<Pair>("<wire><rEPLACEMENT>17</rEPLACEMENT></wire>", b)!.B);
        Assert.Throws<System.Text.Xml.XmlProcessingException>(() => Serializer.Deserialize<Pair>("<wire><FIRST>11</FIRST></wire>", b));
        var original = new XmlTypeInfo(typeof(Pair), "wire", () => new Pair(), [Member("Name"), Member("name")]);
        var resolver = new Probe(_ => original).WithAddedModifier(_ => second);
        var modified = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, TypeInfoResolver = resolver };
        Assert.Equal(17, Serializer.Deserialize<Pair>("<wire><REPLACEMENT>17</REPLACEMENT></wire>", modified)!.B);
        Assert.Same(second, modified.GetTypeInfo(typeof(Pair))); Assert.Equal(new[] { "Name", "name" }, original.Properties.Select(p => p.Name));
    }

    [Theory]
    [InlineData("dtd")] [InlineData("external")] [InlineData("depth")] [InlineData("document")] [InlineData("entity")]
    public void Reader_security_and_borrowed_stream_or_text_ownership_are_not_relaxed(string policy)
    {
        foreach (bool stream in new[] { false, true })
        {
            var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, AllowDtd = policy is "external" or "entity" };
            if (policy == "depth") options.MaxDepth = 1; if (policy == "document") options.MaxCharactersInDocument = 16; if (policy == "entity") options.MaxCharactersFromEntities = 1;
            string xml = policy switch { "external" => "<!DOCTYPE r SYSTEM 'urn:blocked'><r/>", "depth" => "<r><c/></r>", "document" => "<r>012345678901234567890123456789</r>",
                _ => "<!DOCTYPE r [<!ENTITY x 'long'>]><r>&x;</r>" };
            string reason = policy switch { "dtd" => "DTD", "external" => "External XML entities and DTDs are not permitted.", "depth" => "XML element nesting limit exceeded.",
                "document" => "XML document character limit exceeded.", _ => "XML expanded entity character limit exceeded." };
            var error = Assert.Throws<XmlProcessingException>(() => Drain(options, xml, stream));
            Assert.Contains(reason, error.ToString());
            if (policy is "depth" or "document" or "entity")
            {
                var cause = Assert.IsType<System.Text.Xml.Internal.Reader.ParserFailure>(error.InnerException);
                Assert.Equal(reason, cause.RawMessage);
                Assert.Equal(policy switch
                {
                    "depth" => System.Text.Xml.Internal.Reader.ParserErrorCode.ElementNestingLimit,
                    "document" => System.Text.Xml.Internal.Reader.ParserErrorCode.DocumentLimit,
                    _ => System.Text.Xml.Internal.Reader.ParserErrorCode.EntityLimit
                }, cause.Code);
            }
            var relaxed = new XmlSerializerOptions(options) { AllowDtd = true, MaxDepth = 64, MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 128 };
            Assert.Equal("ok", Drain(relaxed, "<!DOCTYPE r [<!ENTITY x 'ok'>]><r>&x;</r>", stream));
        }
    }
    private static string Drain(XmlSerializerOptions options, string xml, bool stream)
    {
        using var text = new StringReader(xml); using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        try { using var reader = stream ? options.CreateReader(input) : options.CreateReader(text); var result = new StringBuilder();
            while (reader.Read()) if (reader.NodeType == CoreXmlNodeType.Text) result.Append(reader.Value); return result.ToString(); }
        finally { Assert.True(input.CanRead); _ = text.Peek(); }
    }

    // Inspect, do not initialize, the actual definition's lazy map after public reads.
    private static object? CachedMap(XmlTypeInfo info) =>
        typeof(XmlTypeInfo).GetField("_caseInsensitiveLookup", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(info);

    [Fact]
    public void Cache_is_lazy_per_definition_and_reused_for_self_recursive_aliases()
    {
        int factories = 0;
        var info = new XmlTypeInfo(typeof(Pair), "wire", () => { factories++; return new Pair(); },
            [Member("Value"), new("Next", typeof(Pair), o => ((Pair)o).Next, (o, v) => ((Pair)o).Next = (Pair?)v)]);
        Assert.Equal(11, Read("<wire><Value>11</Value></wire>", Options(info, false), info).B);
        Assert.Null(CachedMap(info));
        var options = Options(info);
        var first = Read("<wire><VALUE>17</VALUE><nEXT><vALUE>19</vALUE></nEXT></wire>", options, info);
        Assert.Equal((17, 19), (first.B, first.Next!.B));
        object map = Assert.IsType<Dictionary<(string, string, XmlMemberKind), int>>(CachedMap(info));
        Assert.Equal(23, Read("<wire><vALuE>23</vALuE></wire>", options, info).B);
        Assert.Same(map, CachedMap(info));
        Assert.Equal(4, factories);

        var replacement = new XmlTypeInfo(typeof(Pair), "wire", () => new Pair(), [Member("Replacement")]);
        var modified = new XmlSerializerOptions { PropertyNameCaseInsensitive = true,
            TypeInfoResolver = new Probe(_ => info).WithAddedModifier(_ => replacement) };
        Assert.Equal(29, Serializer.Deserialize<Pair>("<wire><REPLACEMENT>29</REPLACEMENT></wire>", modified)!.B);
        Assert.NotNull(CachedMap(replacement));
        Assert.NotSame(map, CachedMap(replacement));
        Assert.Same(map, CachedMap(info));
    }

    [Fact]
    public void Cache_publishes_only_successful_complete_maps_and_preserves_collision_timing()
    {
        int factories = 0, before = 0, after = 0, sets = 0;
        var info = new XmlTypeInfo(typeof(Pair), "wire", () => { factories++; return new Pair(); },
            [Member("Name", (_, _) => sets++), Member("name", (_, _) => sets++)], "", null, null, _ => before++, _ => after++);
        var options = Options(info);
        for (int i = 0; i < 2; i++)
        {
            Assert.Equal("Case-insensitive XML member name 'name' is ambiguous.",
                Assert.Throws<InvalidOperationException>(() => Read("<wire/>", options, info)).Message);
            Assert.Null(CachedMap(info));
            Assert.Equal((0, 0, 0, 0), (factories, before, after, sets));
        }
        Read("<wire><Name>11</Name><name>17</name></wire>", Options(info, false), info);
        Assert.Equal((1, 1, 1, 2), (factories, before, after, sets));
        Assert.Null(CachedMap(info));
    }

    [Fact]
    public void Cache_tracks_selected_polymorphic_definition_not_the_root_wrapper()
    {
        var baseInfo = new XmlTypeInfo<EverydayTypedContractsTests.Animal>("animal", () => new(), []);
        var dog = new XmlTypeInfo<EverydayTypedContractsTests.Dog>("dog", () => new(),
            [new("age", typeof(int), o => ((EverydayTypedContractsTests.Dog)o).Age, (o, v) => ((EverydayTypedContractsTests.Dog)o).Age = (int)v!)],
            "", null, null, null, o => ((EverydayTypedContractsTests.Dog)o).Done = true);
        var root = baseInfo.WithDerivedTypes([new("dog", dog)]);
        var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
        for (int i = 0; i < 2; i++)
        {
            var value = Assert.IsType<EverydayTypedContractsTests.Dog>(Serializer.Deserialize(
                "<animal xmlns:p='urn:system-text-xml:polymorphism:v1' p:type='dog'><AGE>17</AGE></animal>", options, root));
            Assert.Equal(17, value.Age);
            Assert.True(value.Done);
        }
        Assert.NotNull(CachedMap(dog)); Assert.Null(CachedMap(root)); Assert.Null(CachedMap(baseInfo));
        Assert.IsType<EverydayTypedContractsTests.Animal>(Serializer.Deserialize("<animal/>", options, root));
        Assert.NotNull(CachedMap(baseInfo)); Assert.NotSame(CachedMap(dog), CachedMap(baseInfo));
    }

    [Fact]
    public void Cold_parallel_reads_retain_one_map_and_reuse_it_after_a_setter_failure()
    {
        var primary = new InvalidOperationException("setter");
        bool fail = false;
        int factories = 0, before = 0, after = 0, sets = 0;
        var info = new XmlTypeInfo(typeof(Pair), "wire", () => { Interlocked.Increment(ref factories); return new Pair(); },
            [Member("Value", (o, v) => { Interlocked.Increment(ref sets); if (fail) throw primary; ((Pair)o).B = (int)v!; })],
            "", null, null, _ => Interlocked.Increment(ref before), _ => Interlocked.Increment(ref after));
        var options = Options(info);
        Assert.Null(CachedMap(info));
        object?[] maps = new object?[32];
        Parallel.For(0, maps.Length, i =>
        {
            Assert.Equal(17, Read("<wire><VALUE>17</VALUE></wire>", options, info).B);
            maps[i] = CachedMap(info);
        });
        object map = Assert.IsType<Dictionary<(string, string, XmlMemberKind), int>>(CachedMap(info));
        Assert.All(maps, observed => Assert.Same(map, observed));
        Assert.Equal((32, 32, 32, 32), (factories, before, after, sets));
        fail = true;
        Assert.Same(primary, Assert.Throws<InvalidOperationException>(() => Read("<wire><VALUE>29</VALUE></wire>", options, info)));
        Assert.Equal((33, 33, 32, 33), (factories, before, after, sets));
        Assert.Same(map, CachedMap(info));
        fail = false;
        Assert.Equal(31, Read("<wire><VALUE>31</VALUE></wire>", options, info).B);
        Assert.Equal((34, 34, 33, 34), (factories, before, after, sets));
        Assert.Same(map, CachedMap(info));
    }

    [Fact]
    public void Frozen_parallel_reads_share_definition_but_not_enabled_and_disabled_dispatch_maps()
    {
        var info = Info(); var probe = new Probe(_ => info);
        var enabled = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, TypeInfoResolver = probe };
        var disabled = new XmlSerializerOptions { PropertyNameCaseInsensitive = false, TypeInfoResolver = probe };
        Assert.Same(info, enabled.GetTypeInfo(typeof(Pair))); Assert.Same(info, disabled.GetTypeInfo(typeof(Pair)));
        Parallel.For(0, 64, i => { var value = Serializer.Deserialize<Pair>(Alias, i % 2 == 0 ? enabled : disabled)!;
            Assert.Equal(i % 2 == 0 ? (11, 17) : (0, 0), (value.A, value.B)); });
        Assert.Equal(2, probe.Calls); Assert.Equal(new[] { "Id", "Value" }, info.Properties.Select(p => p.Name));
    }
}
