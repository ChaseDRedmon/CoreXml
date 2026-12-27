using System.Globalization;
using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
    private static Pair Read(string xml, XmlSerializerOptions options, XmlTypeInfo info) => Serializer.Deserialize(xml, options, info).ShouldBeOfType<Pair>();
    private const string Alias = "<wire iD='11'><vALuE>17</vALuE></wire>";

    [Test]
    public void Public_bool_shape_default_and_copy_cover_mutability_and_freeze_boundaries()
    {
        var property = typeof(XmlSerializerOptions).GetProperty(nameof(XmlSerializerOptions.PropertyNameCaseInsensitive))!;
        property.PropertyType.ShouldBe(typeof(bool)); property.GetMethod!.IsPublic.ShouldBeTrue(); property.SetMethod!.IsPublic.ShouldBeTrue();
        property.GetMethod.IsStatic.ShouldBeFalse(); property.SetMethod.IsStatic.ShouldBeFalse(); property.GetIndexParameters().ShouldBeEmpty();
        property.CustomAttributes.ShouldBeEmpty(); property.GetMethod.CustomAttributes.ShouldBeEmpty(); property.SetMethod.CustomAttributes.ShouldBeEmpty();
        new XmlSerializerOptions().PropertyNameCaseInsensitive.ShouldBeFalse(); XmlSerializerOptions.Default.PropertyNameCaseInsensitive.ShouldBeFalse();
        var setting = typeof(XmlSourceGenerationOptionsAttribute).GetProperty(nameof(XmlSerializerOptions.PropertyNameCaseInsensitive))!;
        setting.PropertyType.ShouldBe(typeof(bool)); setting.GetMethod!.IsPublic.ShouldBeTrue(); setting.SetMethod!.IsPublic.ShouldBeTrue();
        setting.GetMethod.IsStatic.ShouldBeFalse(); setting.SetMethod.IsStatic.ShouldBeFalse(); setting.GetIndexParameters().ShouldBeEmpty();
        new XmlSourceGenerationOptionsAttribute().PropertyNameCaseInsensitive.ShouldBeFalse();
        foreach (bool enabled in new[] { false, true })
        {
            var source = new XmlSerializerOptions { PropertyNameCaseInsensitive = enabled }; var copy = new XmlSerializerOptions(source);
            copy.PropertyNameCaseInsensitive.ShouldBe(enabled); copy.IsReadOnly.ShouldBeFalse();
            copy.PropertyNameCaseInsensitive = !enabled; source.PropertyNameCaseInsensitive.ShouldBe(enabled);
            source.MakeReadOnly(); var fromFrozen = new XmlSerializerOptions(source); fromFrozen.PropertyNameCaseInsensitive.ShouldBe(enabled);
            fromFrozen.PropertyNameCaseInsensitive = !enabled;
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => source.PropertyNameCaseInsensitive = enabled);
        }
        var info = Info();
        foreach (var freeze in new Action<XmlSerializerOptions>[] { o => o.GetTypeInfo(typeof(Pair)), o => o.TryGetTypeInfo(typeof(Pair), out _),
            o => Serializer.Serialize(new Pair(), o), o => Read("<wire/>", o, info), o => { using var reader = o.CreateReader(new StringReader("<wire/>")); } })
        {
            var options = Options(info); freeze(options); options.IsReadOnly.ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.PropertyNameCaseInsensitive = true);
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.PropertyNameCaseInsensitive = false);
        }
    }
    [TestCase(false,false)] [TestCase(false,true)] [TestCase(true,false)] [TestCase(true,true)]
    public void Reflection_reads_use_XML_mapping_names_and_preserve_false_skip_or_disallow(bool enabled, bool disallow)
    {
        var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = enabled,
            UnmappedMemberHandling = disallow ? XmlUnmappedMemberHandling.Disallow : XmlUnmappedMemberHandling.Skip };
        if (!enabled && disallow) ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => Serializer.Deserialize<Pair>(Alias, options)).Message.ShouldContain("Unmapped XML member",Shouldly.Case.Sensitive);
        else
        {
            var value = Serializer.Deserialize<Pair>(Alias, options)!; ((value.A, value.B)).ShouldBe(enabled ? (11, 17) : (0, 0));
            Serializer.Serialize(new Pair { A = 11, B = 17 }, options).ShouldBe("<wire Id=\"11\"><Value>17</Value></wire>");
        }
    }

    [Test]
    public void Real_generated_context_retains_supplied_options_and_exact_definition_with_runtime_only_setting()
    {
        var supplied = new XmlSerializerOptions { PropertyNameCaseInsensitive = true }; var context = new OwnedOptionsContext(supplied);
        var info = context.GetTypeInfo(typeof(ContextOptionsModel)).ShouldBeOfType<XmlTypeInfo<ContextOptionsModel>>();
        context.Options.ShouldBeSameAs(supplied); supplied.TypeInfoResolver.ShouldBeSameAs(context); supplied.IsReadOnly.ShouldBeTrue();
        supplied.GetTypeInfo(typeof(ContextOptionsModel)).ShouldBeSameAs(info);
        var value = Serializer.Deserialize<ContextOptionsModel>("<wire><vALuE>17</vALuE><lABEL>eleven</lABEL></wire>", context)!;
        value.Value.ShouldBe(17); value.Label.ShouldBe("eleven");
        new OwnedOptionsContext().Options.PropertyNameCaseInsensitive.ShouldBeFalse();
        var copy = new XmlSerializerOptions(supplied) { PropertyNameCaseInsensitive = false, UnmappedMemberHandling = XmlUnmappedMemberHandling.Skip };
        Serializer.Deserialize<ContextOptionsModel>("<wire><VALUE>17</VALUE></wire>", copy)!.Value.ShouldBe(0);
        context.Options.ShouldBeSameAs(supplied); supplied.PropertyNameCaseInsensitive.ShouldBeTrue();
    }
    [TestCase("en-US")] [TestCase("tr-TR")]
    public void Ordinal_name_matching_keeps_namespace_kind_and_Turkish_letters_distinct(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture); var assigned = new Dictionary<string, int>(StringComparer.Ordinal);
            XmlPropertyInfo P(string name, string key, string ns, XmlMemberKind kind = XmlMemberKind.Element) =>
                Member(name, (_, v) => assigned.Add(key, (int)v!), kind, ns);
            var info = new XmlTypeInfo(typeof(Pair), "wire", () => new Pair(), [P("I", "attribute", "urn:A", XmlMemberKind.Attribute),
                P("i", "element", "urn:A"), P("I", "namespace", "urn:a"), P("ı", "dotless", "urn:A"), P("İ", "dotted", "urn:A")]);
            Read("<wire xmlns:a='urn:A' xmlns:b='urn:a' a:i='11'><a:I>17</a:I><b:i>19</b:i><a:ı>23</a:ı><a:İ>29</a:İ></wire>", Options(info), info);
            assigned["attribute"].ShouldBe(11); assigned["element"].ShouldBe(17); assigned["namespace"].ShouldBe(19);
            assigned["dotless"].ShouldBe(23); assigned["dotted"].ShouldBe(29);
            StringComparer.OrdinalIgnoreCase.Equals("i", "ı").ShouldBeFalse(); StringComparer.OrdinalIgnoreCase.Equals("i", "İ").ShouldBeFalse();
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }
    [TestCase(false,false)] [TestCase(false,true)] [TestCase(true,false)] [TestCase(true,true)]
    public void Selected_folded_collisions_reject_before_this_objects_factory_and_read_hooks(bool attribute, bool disallow)
    {
        int factories = 0, before = 0, after = 0, sets = 0; var kind = attribute ? XmlMemberKind.Attribute : XmlMemberKind.Element;
        var info = new XmlTypeInfo(typeof(Pair), "wire", () => { factories++; return new Pair(); },
            [Member("Name", (_, _) => sets++, kind), Member("name", (_, _) => sets++, kind)], "", null, null, _ => before++, _ => after++);
        var enabled = Options(info, unmapped: disallow ? XmlUnmappedMemberHandling.Disallow : XmlUnmappedMemberHandling.Skip);
        enabled.GetTypeInfo(typeof(Pair)).ShouldBeSameAs(info); enabled.TryGetTypeInfo(typeof(Pair), out var queried).ShouldBeTrue(); queried.ShouldBeSameAs(info);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Read("<wire/>", enabled, info)).Message.ShouldContain("Case-insensitive XML member name 'name' is ambiguous",Shouldly.Case.Sensitive);
        ((factories, before, after, sets)).ShouldBe((0, 0, 0, 0));
        var sensitive = Options(info, false); Read("<wire/>", sensitive, info); ((factories, before, after, sets)).ShouldBe((1, 1, 1, 0));
        Serializer.Serialize(new Pair { A = 11, B = 17 }, enabled, info).ShouldBe(Serializer.Serialize(new Pair { A = 11, B = 17 }, sensitive, info));
        NUnit.Framework.Assert.That(info.Properties.Select(p => p.Name), Is.EqualTo(new[] { "Name", "name" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }

    [Test]
    public void Legacy_null_text_name_remains_index_dispatched_without_hashing_failure()
    {
        var info = new XmlTypeInfo(typeof(Pair), "wire", () => new Pair(), [Member("Id", kind: XmlMemberKind.Attribute),
            new XmlPropertyInfo(null!, typeof(string), o => ((Pair)o).Text, (o, v) => ((Pair)o).Text = (string?)v, XmlMemberKind.Text)]);
        var value = Read("<wire ID='11'>seventeen</wire>", Options(info), info); value.A.ShouldBe(11); value.Text.ShouldBe("seventeen");
        info.Properties.Single(p => p.Kind == XmlMemberKind.Text).Name.ShouldBeNull();
    }
    [TestCase(false)] [TestCase(true)]
    public void Alias_input_duplicates_keep_first_assignment_and_do_not_call_second_setter(bool attribute)
    {
        var receiver = new Pair(); int sets = 0, after = 0; var kind = attribute ? XmlMemberKind.Attribute : XmlMemberKind.Element;
        var info = new XmlTypeInfo(typeof(Pair), "wire", () => receiver, [Member("Value", (o, v) => { sets++; ((Pair)o).B = (int)v!; }, kind)],
            "", null, null, null, _ => after++);
        string xml = attribute ? "<wire Value='11' vALUE='17'/>" : "<wire><Value>11</Value><vALUE>17</vALUE></wire>";
        ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => Read(xml, Options(info), info)).Message.ShouldContain("Duplicate member",Shouldly.Case.Sensitive);
        sets.ShouldBe(1); receiver.B.ShouldBe(11); after.ShouldBe(0);
    }

    [Test]
    public void Duplicate_alias_child_is_rejected_before_a_second_child_factory()
    {
        int children = 0, sets = 0; var parent = new Pair();
        var child = new XmlTypeInfo(typeof(Child), "child", () => { children++; return new Child(); },
            [new("Value", typeof(int), o => ((Child)o).Value, (o, v) => ((Child)o).Value = (int)v!)]);
        var info = new XmlTypeInfo(typeof(Pair), "wire", () => parent,
            [new("Child", typeof(Child), o => ((Pair)o).Child, (o, v) => { sets++; ((Pair)o).Child = (Child?)v; })]);
        var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, TypeInfoResolver = new Probe(t => t == typeof(Child) ? child : null) };
        ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => Read("<wire><Child><Value>11</Value></Child><cHILD><Value>17</Value></cHILD></wire>", options, info)).Message.ShouldContain("Duplicate member",Shouldly.Case.Sensitive);
        children.ShouldBe(1); sets.ShouldBe(1); parent.Child!.Value.ShouldBe(11);
    }
    [TestCase("root")] [TestCase("end-tag")] [TestCase("attributes")] [TestCase("expanded")]
    [TestCase("item")] [TestCase("entry")] [TestCase("value")] [TestCase("key")] [TestCase("nil-alias")] [TestCase("root-namespace")]
    public void Root_parser_and_collection_structure_do_not_inherit_member_case_matching(string kind)
    {
        var info = Info(); var options = Options(info);
        string xml = kind switch { "root" => "<WIRE/>", "end-tag" => "<wire><Value>11</value></wire>", "attributes" => "<wire Id='11' Id='17'/>",
            "expanded" => "<wire xmlns:a='urn:a' xmlns:b='urn:a' a:Id='11' b:Id='17'/>", "item" => "<wire><item>17</item></wire>",
            "entry" => "<wire><entry key='x'><Value>17</Value></entry></wire>", "value" => "<wire><Entry key='x'><value>17</value></Entry></wire>",
            "key" => "<wire><Entry Key='x'><Value>17</Value></Entry></wire>", "nil-alias" => "<wire xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:NIL='true'/>",
            _ => "<wire xmlns='urn:wrong'/>" };
        if (string.Equals(kind, "item", StringComparison.Ordinal)) ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => Serializer.Deserialize(xml, options, new XmlTypeInfo<List<int>>("wire", () => [], [])));
        else if (kind is "entry" or "value" or "key") ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => Serializer.Deserialize(xml, options, new XmlTypeInfo<Dictionary<string, int>>("wire", () => new(StringComparer.Ordinal), [])));
        else ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => Read(xml, options, info));
    }
    [TestCase(false)] [TestCase(true)]
    public void Required_and_definition_unmapped_policy_still_govern_ordinary_binding(bool disallow)
    {
        var info = new XmlTypeInfo(typeof(Pair), "wire", () => new Pair(), [Member("Value", required: true)], "", null, null, null, null,
            disallow ? XmlUnmappedMemberHandling.Disallow : XmlUnmappedMemberHandling.Skip);
        var options = Options(info, unmapped: disallow ? XmlUnmappedMemberHandling.Skip : XmlUnmappedMemberHandling.Disallow);
        Read("<wire><vALUE>17</vALUE></wire>", options, info).B.ShouldBe(17);
        ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => Read("<wire/>", options, info)).Message.ShouldContain("Required member",Shouldly.Case.Sensitive);
        const string unknown = "<wire><Value>17</Value><Mystery>11</Mystery></wire>";
        if (disallow) ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => Read(unknown, options, info)).Message.ShouldContain("Unmapped XML member",Shouldly.Case.Sensitive);
        else Read(unknown, options, info).B.ShouldBe(17);
    }

    [Test]
    public void Nested_collision_precedes_child_effects_not_enclosing_factory_hooks_or_prior_assignments()
    {
        var parent = new Pair(); int parents = 0, parentBefore = 0, childFactories = 0, childBefore = 0, childQueries = 0;
        var child = new XmlTypeInfo(typeof(Child), "child", () => { childFactories++; return new Child(); },
            [new("Value", typeof(int), _ => 0, (_, _) => { }), new("value", typeof(int), _ => 0, (_, _) => { })], "", null, null, _ => childBefore++, null);
        var info = new XmlTypeInfo(typeof(Pair), "wire", () => { parents++; return parent; }, [Member("Id", kind: XmlMemberKind.Attribute),
            new("Child", typeof(Child), o => ((Pair)o).Child, (o, v) => ((Pair)o).Child = (Child?)v)], "", null, null, _ => parentBefore++, null);
        var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, TypeInfoResolver = new Probe(_ => { childQueries++; return child; }) };
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Read("<wire iD='11'><cHILD/></wire>", options, info));
        ((parents, parentBefore, childQueries, childFactories, childBefore)).ShouldBe((1, 1, 1, 0, 0)); parent.A.ShouldBe(11); parent.Child.ShouldBeNull();
    }

    [Test]
    public void Explicit_self_recursive_definition_bypasses_cached_absence_without_warming_or_repairing_it()
    {
        int factories = 0; var info = new XmlTypeInfo(typeof(Pair), "wire", () => { factories++; return new Pair(); },
            [new("Next", typeof(Pair), o => ((Pair)o).Next, (o, v) => ((Pair)o).Next = (Pair?)v)]);
        var probe = new Probe(_ => null); var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, TypeInfoResolver = probe };
        Read("<wire><nEXT/></wire>", options, info).Next.ShouldNotBeNull(); probe.Calls.ShouldBe(0); factories.ShouldBe(2);
        options.TryGetTypeInfo(typeof(Pair), out var absent).ShouldBeFalse(); absent.ShouldBeNull(); probe.Calls.ShouldBe(1);
        Read("<wire><NEXT/></wire>", options, info).Next.ShouldNotBeNull(); probe.Calls.ShouldBe(1); factories.ShouldBe(4);
    }

    [Test]
    public void Converter_nil_scalar_and_collection_bypasses_do_not_bind_unselected_colliding_metadata()
    {
        var properties = new[] { Member("Value"), Member("value") }; int factories = 0;
        var info = new XmlTypeInfo(typeof(Pair), "wire", () => { factories++; return new Pair(); }, properties);
        var options = Options(info); options.Converters.Add(new Converter());
        Read("<wire>converted</wire>", options, info).B.ShouldBe(17); factories.ShouldBe(0);
        var nil = Options(info); Serializer.Deserialize("<wire xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>", nil, info).ShouldBeNull();
        Serializer.Deserialize("<wire>17</wire>", new XmlSerializerOptions { PropertyNameCaseInsensitive = true }, new XmlTypeInfo<int>("wire", () => 0, properties)).ShouldBe(17);
        Serializer.Deserialize("<wire><Item>17</Item></wire>", new XmlSerializerOptions { PropertyNameCaseInsensitive = true }, new XmlTypeInfo<List<int>>("wire", () => [], properties)).ShouldBe(new[] { 17 });
        factories.ShouldBe(0);
    }
    private sealed class Converter : XmlConverter<Pair>
    {
        public override Pair Read(CoreXmlReader reader, XmlSerializerOptions options) { reader.ReadElementContentAsString().ShouldBe("converted"); return new Pair { B = 17 }; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, Pair value, XmlSerializerOptions options) => writer.WriteString("converted");
    }

    [Test]
    public void Modified_and_same_type_definitions_keep_their_own_maps_without_CLR_rediscovery()
    {
        var first = new XmlTypeInfo(typeof(Pair), "wire", () => new Pair(), [Member("First")]);
        var second = new XmlTypeInfo(typeof(Pair), "wire", () => new Pair(), [Member("Replacement")]);
        var a = Options(first); var b = Options(second);
        Serializer.Deserialize<Pair>("<wire><FIRST>11</FIRST></wire>", a)!.B.ShouldBe(11);
        Serializer.Deserialize<Pair>("<wire><rEPLACEMENT>17</rEPLACEMENT></wire>", b)!.B.ShouldBe(17);
        ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => Serializer.Deserialize<Pair>("<wire><FIRST>11</FIRST></wire>", b));
        var original = new XmlTypeInfo(typeof(Pair), "wire", () => new Pair(), [Member("Name"), Member("name")]);
        var resolver = new Probe(_ => original).WithAddedModifier(_ => second);
        var modified = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, TypeInfoResolver = resolver };
        Serializer.Deserialize<Pair>("<wire><REPLACEMENT>17</REPLACEMENT></wire>", modified)!.B.ShouldBe(17);
        modified.GetTypeInfo(typeof(Pair)).ShouldBeSameAs(second); NUnit.Framework.Assert.That(original.Properties.Select(p => p.Name), Is.EqualTo(new[] { "Name", "name" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }
    [TestCase("dtd")] [TestCase("external")] [TestCase("depth")] [TestCase("document")] [TestCase("entity")]
    public void Reader_security_and_borrowed_stream_or_text_ownership_are_not_relaxed(string policy)
    {
        foreach (bool stream in new[] { false, true })
        {
            var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, AllowDtd = policy is "external" or "entity" };
            if (string.Equals(policy, "depth", StringComparison.Ordinal)) options.MaxDepth = 1; if (string.Equals(policy, "document", StringComparison.Ordinal)) options.MaxCharactersInDocument = 16; if (string.Equals(policy, "entity", StringComparison.Ordinal)) options.MaxCharactersFromEntities = 1;
            string xml = policy switch { "external" => "<!DOCTYPE r SYSTEM 'urn:blocked'><r/>", "depth" => "<r><c/></r>", "document" => "<r>012345678901234567890123456789</r>",
                _ => "<!DOCTYPE r [<!ENTITY x 'long'>]><r>&x;</r>" };
            string reason = policy switch { "dtd" => "DTD", "external" => "External XML entities and DTDs are not permitted.", "depth" => "XML element nesting limit exceeded.",
                "document" => "XML document character limit exceeded.", _ => "XML expanded entity character limit exceeded." };
            var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Drain(options, xml, stream));
            error.ToString().ShouldContain(reason,Shouldly.Case.Sensitive);
            if (policy is "depth" or "document" or "entity")
            {
                var cause = error.InnerException.ShouldBeOfType<CoreXml.Internal.Reader.ParserFailure>();
                cause.RawMessage.ShouldBe(reason);
                cause.Code.ShouldBe(policy switch
                {
                    "depth" => CoreXml.Internal.Reader.ParserErrorCode.ElementNestingLimit,
                    "document" => CoreXml.Internal.Reader.ParserErrorCode.DocumentLimit,
                    _ => CoreXml.Internal.Reader.ParserErrorCode.EntityLimit
                });
            }
            var relaxed = new XmlSerializerOptions(options) { AllowDtd = true, MaxDepth = 64, MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 128 };
            Drain(relaxed, "<!DOCTYPE r [<!ENTITY x 'ok'>]><r>&x;</r>", stream).ShouldBe("ok");
        }
    }
    private static string Drain(XmlSerializerOptions options, string xml, bool stream)
    {
        using var text = new StringReader(xml); using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        try { using var reader = stream ? options.CreateReader(input) : options.CreateReader(text); var result = new StringBuilder();
            while (reader.Read()) if (reader.NodeType == CoreXmlNodeType.Text) result.Append(reader.Value); return result.ToString(); }
        finally { input.CanRead.ShouldBeTrue(); _ = text.Peek(); }
    }

    [Test]
    public void Frozen_parallel_reads_share_definition_but_not_enabled_and_disabled_dispatch_maps()
    {
        var info = Info(); var probe = new Probe(_ => info);
        var enabled = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, TypeInfoResolver = probe };
        var disabled = new XmlSerializerOptions { PropertyNameCaseInsensitive = false, TypeInfoResolver = probe };
        enabled.GetTypeInfo(typeof(Pair)).ShouldBeSameAs(info); disabled.GetTypeInfo(typeof(Pair)).ShouldBeSameAs(info);
        Parallel.For(0, 64, i => { var value = Serializer.Deserialize<Pair>(Alias, i % 2 == 0 ? enabled : disabled)!;
            ((value.A, value.B)).ShouldBe(i % 2 == 0 ? (11, 17) : (0, 0)); });
        probe.Calls.ShouldBe(2); NUnit.Framework.Assert.That(info.Properties.Select(p => p.Name), Is.EqualTo(new[] { "Id", "Value" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }
}
