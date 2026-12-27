using System.Reflection;
using CoreXml;
using CoreXml.Internal.Reader;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using static CoreXml.Tests.OwnedReaderFailureAssertions;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class TypedMetadataStringTests
{
    [Test]
    public void Public_overloads_require_options_and_metadata_and_keep_analysis_annotations()
    {
        var methods = typeof(Serializer).GetMethods(BindingFlags.Public | BindingFlags.Static);
        Check(nameof(Serializer.Serialize), typeof(string), typeof(Model), typeof(XmlSerializerOptions), typeof(XmlTypeInfo<Model>));
        Check(nameof(Serializer.Deserialize), typeof(Model), typeof(string), typeof(XmlSerializerOptions), typeof(XmlTypeInfo<Model>));

        void Check(string name, Type result, params Type[] parameters)
        {
            var method = methods.Where(m => string.Equals(m.Name, name, StringComparison.Ordinal) && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1)
                .Select(m => m.MakeGenericMethod(typeof(Model))).Where(m => m.GetParameters().Select(p => p.ParameterType).SequenceEqual(parameters)).ShouldHaveSingleItem();
            method.ReturnType.ShouldBe(result);
            NUnit.Framework.Assert.That(method.GetParameters().Select(p => p.Name), Is.EqualTo(new[] { string.Equals(name, nameof(Serializer.Serialize), StringComparison.Ordinal) ? "value" : "xml", "options", "typeInfo" }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
            method.GetParameters().ShouldAllMatch(p => p.IsOptional.ShouldBeFalse());
            method.GetParameters().Skip(1).ShouldAllMatch(p => new NullabilityInfoContext().Create(p).ReadState.ShouldBe(NullabilityState.NotNull));
            method.GetCustomAttribute<System.Diagnostics.CodeAnalysis.RequiresUnreferencedCodeAttribute>().ShouldNotBeNull();
            method.GetCustomAttribute<System.Diagnostics.CodeAnalysis.RequiresDynamicCodeAttribute>().ShouldNotBeNull();
        }
    }
    [TestCase(true,true)] [TestCase(true,false)] [TestCase(false,true)] [TestCase(false,false)]
    public void Null_arguments_precede_freeze_resolver_factory_and_converter_effects(bool serialize, bool nullInfo)
    {
        var resolver = new CountingResolver(_ => null); var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        int conversions = 0;
        options.Converters.Add(new CountingConverter(() => conversions++));
        var info = Info("wire", () => throw new ShouldAssertException("factory ran"));
        var error = ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() =>
        {
            if (serialize) Serializer.Serialize(new Model(), nullInfo ? options : null!, nullInfo ? null! : info);
            else Serializer.Deserialize<Model>("<wire/>", nullInfo ? options : null!, nullInfo ? null! : info);
        });
        error.ParamName.ShouldBe(nullInfo ? "typeInfo" : "options");
        options.IsReadOnly.ShouldBeFalse();
        resolver.Calls.ShouldBe(0);
        conversions.ShouldBe(0);
    }

    [Test]
    public void Explicit_root_is_operation_local_and_authoritative_for_self_recursion_and_other_roots()
    {
        var options = new XmlSerializerOptions();
        var a = Info("alpha", () => new Model(), child: true, ns: "urn:a");
        var b = Info("beta", () => new Model(), child: true, ns: "urn:b");
        var value = new Model { Value = "v", Child = new Model { Value = "c" } };
        string ax = Serializer.Serialize(value, options, a), bx = Serializer.Serialize(value, options, b);
        System.Xml.Linq.XElement.Parse(ax).Name.LocalName.ShouldBe("alpha");
        System.Xml.Linq.XElement.Parse(ax).Name.NamespaceName.ShouldBe("urn:a");
        System.Xml.Linq.XElement.Parse(bx).Name.LocalName.ShouldBe("beta");
        System.Xml.Linq.XElement.Parse(bx).Name.NamespaceName.ShouldBe("urn:b");
        ax.ShouldContain("xmlns=\"\"",Shouldly.Case.Sensitive);
        Serializer.Serialize(value, options, a).ShouldContain("<alpha",Shouldly.Case.Sensitive);
        Serializer.Serialize(value, options, b).ShouldContain("<beta",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Model>("<beta xmlns='urn:b'/>", options, a));
        Serializer.Deserialize<Model>("<alpha xmlns='urn:a'><Value>v</Value></alpha>", options, a)!.Value.ShouldBeNull();
        Serializer.Deserialize<Model>("<alpha xmlns='urn:a'><Value xmlns=''>v</Value></alpha>", options, a)!.Value.ShouldBe("v");
    }

    [Test]
    public void Explicit_metadata_skips_root_resolver_but_nested_other_types_still_resolve_or_fail()
    {
        var resolver = new CountingResolver(_ => null);
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var root = new XmlTypeInfo<Model>("wire", () => new Model(), [
            new XmlPropertyInfo("Child", typeof(ChildModel), o => ((Model)o).Other, (o,v) => ((Model)o).Other = (ChildModel?)v)]);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new Model { Other = new ChildModel() }, options, root));
        resolver.Calls.ShouldBe(1);
        var throwing = new CountingResolver(_ => throw new InvalidOperationException("resolver"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize<Model>("<wire><Child/>", new XmlSerializerOptions { TypeInfoResolver = throwing }, root)).Message.ShouldBe("resolver");
    }

    [Test]
    public void Explicit_metadata_does_not_poison_or_repair_options_contract_cache()
    {
        var resolver = new CountingResolver(_ => null); var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var first = ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new Model(), options));
        var info = Info("new", () => new Model());
        Serializer.Serialize(new Model(), options, info).ShouldContain("<new",Shouldly.Case.Sensitive);
        Serializer.Deserialize<Model>("<new/>", options, info).ShouldNotBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new Model(), options)).ShouldBeSameAs(first);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Deserialize<Model>("<Model/>", options)).ShouldBeSameAs(first);
        resolver.Calls.ShouldBe(1);
    }

    [Test]
    public void Resolver_fault_is_cached_and_no_reflection_fallback_occurs()
    {
        var fault = new InvalidOperationException("cached");
        var resolver = new CountingResolver(_ => throw fault); var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var info = new XmlTypeInfo<Model>("root", () => new Model(), [new XmlPropertyInfo("Other", typeof(ChildModel), o => ((Model)o).Other, (o,v) => ((Model)o).Other = (ChildModel?)v)]);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Deserialize<Model>("<root><Other/></root>", options, info)).ShouldBeSameAs(fault);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Serialize(new Model { Other = new() }, options, info)).ShouldBeSameAs(fault);
        resolver.Calls.ShouldBe(1);
    }

    [Test]
    public void Wrong_root_fails_before_factory_and_before_nested_resolution()
    {
        int made = 0; var resolver = new CountingResolver(_ => null); var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var info = Info("right", () => { made++; return new Model(); }, child: true);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Model>("<wrong/>", options, info));
        made.ShouldBe(0); resolver.Calls.ShouldBe(0);
    }

    [Test]
    public void Factory_type_and_exception_behavior_is_preserved()
    {
        int made = 0; var options = new XmlSerializerOptions(); var derived = Info<Model>("wire", () => { made++; return new DerivedModel(); });
        Serializer.Deserialize<Model>("<wire/>", options, derived).ShouldBeOfType<DerivedModel>();
        Serializer.Deserialize<Model>("<wire/>", options, derived).ShouldBeOfType<DerivedModel>(); made.ShouldBe(2);
        var error = new ApplicationException("factory"); int failed = 0; var broken = Info("wire", () => { failed++; throw error; });
        for (int i = 0; i < 2; i++) ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => Serializer.Deserialize<Model>("<wire/>", options, broken)).ShouldBeSameAs(error);
        failed.ShouldBe(2);
    }

    [Test]
    public void Converter_gets_exact_caller_options_and_nil_bypasses_it()
    {
        var converter = new OptionsConverter(); var nullable = new NullableConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter); options.Converters.Add(nullable);
        Serializer.Deserialize<int>("<wire>12</wire>", options, Info<int>("wire", null)).ShouldBe(12);
        converter.Seen.ShouldBeSameAs(options);
        Serializer.Deserialize<int?>("<wire>8</wire>", options, Info<int?>("wire", null)).ShouldBe(8); nullable.Reads.ShouldBe(1);
        Serializer.Deserialize<int?>("<wire xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>", options, Info<int?>("wire", null)).ShouldBeNull();
        Serializer.Serialize<int?>(null, options, Info<int?>("wire", null)).ShouldContain("nil=",Shouldly.Case.Sensitive);
        nullable.Reads.ShouldBe(1); nullable.Writes.ShouldBe(0); converter.Reads.ShouldBe(1);
    }

    [Test]
    public void Builtin_and_collection_root_names_use_metadata_but_item_names_and_nil_stay_native()
    {
        var options = new XmlSerializerOptions();
        var textXml = Serializer.Serialize("ok", options, Info<string>("text", null, "urn:x"));
        ((System.Xml.Linq.XElement.Parse(textXml).Name.NamespaceName, System.Xml.Linq.XElement.Parse(textXml).Name.LocalName)).ShouldBe(("urn:x", "text"));
        Serializer.Deserialize<string>("<text xmlns='urn:x'>ok</text>", options, Info<string>("text", null, "urn:x")).ShouldBe("ok");
        Serializer.Serialize(new List<int> { 2 }, options, Info<List<int>>("items", null)).ShouldBe("<items><Item>2</Item></items>");
        Serializer.Deserialize<List<int>>("<items><Item>2</Item></items>", options, Info<List<int>>("items", null)).ShouldBe(new[] { 2 });
        Serializer.Serialize(new Dictionary<string, int>(StringComparer.Ordinal) { ["k"] = 3 }, options, Info<Dictionary<string, int>>("map", null)).ShouldBe("<map><Entry key=\"k\"><Value>3</Value></Entry></map>");
        var nilXml = System.Xml.Linq.XElement.Parse(Serializer.Serialize<string?>(null, options, Info<string?>("nil", null)));
        nilXml.Name.LocalName.ShouldBe("nil");
        ((string?)nilXml.Attribute(System.Xml.Linq.XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance"))).ShouldBe("true");
        var map = Info<Dictionary<string, int?>>("map", null);
        const string entryNil = "<map xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance'><Entry key='k' xsi:nil='false'><Value xsi:nil='true'/></Entry></map>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize(entryNil, options, map)).Message.ShouldContain("not supported",Shouldly.Case.Sensitive);
        Serializer.Deserialize("<map xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance'><Entry key='k'><Value xsi:nil='true'/></Entry></map>", options, map)!["k"].ShouldBeNull();
    }

    [Test]
    public void Metadata_properties_preserve_presence_duplicate_unmapped_and_required_rules()
    {
        var options = new XmlSerializerOptions(); var info = Info("wire", () => new Model());
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Model>("<wire><Value>1</Value><Value>2</Value></wire>", options, info));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Model>("<wire><extra/></wire>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, info));
        var required = new XmlTypeInfo<Model>("wire", () => new Model(), [new XmlPropertyInfo("Value", typeof(string), o => ((Model)o).Value, (o,v) => ((Model)o).Value=(string?)v, isRequired: true)]);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Model>("<wire/>", options, required));
        Serializer.Deserialize<Model>("<wire><Value>x</Value></wire>", options, info)!.Value.ShouldBe("x");
    }

    [Test]
    public void Depth_and_cycle_guards_remain_active_with_explicit_metadata()
    {
        var info = Info("node", () => new Model(), child: true); var model = new Model(); model.Child = model;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(model, new XmlSerializerOptions(), info));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(new Model { Child = new Model() }, new XmlSerializerOptions { MaxDepth = 1 }, info));
    }
    [TestCase(false)] [TestCase(true)]
    public void Dtd_policy_is_unchanged(bool allow)
    {
        var options = new XmlSerializerOptions { AllowDtd = allow }; string xml = "<!DOCTYPE wire [<!ENTITY x 'ok'>]><wire>&x;</wire>";
        if (allow) Serializer.Deserialize<string>(xml, options, Info<string>("wire", null)).ShouldBe("ok");
        else ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<string>(xml, options, Info<string>("wire", null)));
    }

    [Test]
    public void Malformed_trailing_content_and_wrong_root_have_nontransactional_factory_effects()
    {
        foreach (var (xml, expected) in new[] { ("<wrong/>", 0), ("<wire/><wire/>", 1), ("<wire>", 1) })
        {
            int made = 0; var info = Info("wire", () => { made++; return new Model(); });
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Model>(xml, new XmlSerializerOptions(), info));
            made.ShouldBe(expected);
        }
    }

    [Test]
    public void Manual_same_type_nested_contracts_keep_member_names_and_bypass_root_resolver()
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = new CountingResolver(_ => throw new ShouldAssertException("root resolver called")) };
        var nested = new XmlTypeInfo<ChildModel>("ignored", () => new ChildModel(), [
            new XmlPropertyInfo("Value", typeof(string), o => ((ChildModel)o).Value, (o,v) => ((ChildModel)o).Value = (string?)v)]);
        var root = new XmlTypeInfo<Model>("root", () => new Model(), [
            new XmlPropertyInfo("Other", typeof(ChildModel), o => ((Model)o).Other, (o,v) => ((Model)o).Other = (ChildModel?)v)]);
        options.TypeInfoResolver = new CountingResolver(t => t == typeof(ChildModel) ? nested : null);
        var xml = Serializer.Serialize(new Model { Other = new ChildModel { Value = "nested" } }, options, root);
        System.Xml.Linq.XElement.Parse(xml).Name.LocalName.ShouldBe("root");
        xml.ShouldContain("<Other><Value>nested</Value></Other>",Shouldly.Case.Sensitive);
        Serializer.Deserialize<Model>(xml, options, root)!.Other!.Value.ShouldBe("nested");
        ((CountingResolver)options.TypeInfoResolver!).Calls.ShouldBe(1);
    }

    [Test]
    public void Converter_reentry_uses_legacy_root_resolution_not_manual_root()
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = new CountingResolver(t => t == typeof(Model) ? Info("legacy", () => new Model()) : null) };
        var converter = new ReentrantConverter(); options.Converters.Add(converter);
        var manual = Info<ChildModel>("manual", () => new ChildModel());
        var xml = Serializer.Serialize(new ChildModel { Value = "x" }, options, manual);
        System.Xml.Linq.XElement.Parse(xml).Name.LocalName.ShouldBe("manual");
        converter.NestedRoot.ShouldBe("legacy"); converter.Seen.ShouldBeSameAs(options);
        Serializer.Deserialize(xml, options, manual).ShouldNotBeNull(); converter.NestedRoot.ShouldBe("legacy"); converter.Seen.ShouldBeSameAs(options);
    }

    [Test]
    public void String_reader_security_quotas_and_external_entities_remain_enforced()
    {
        var deep = new XmlSerializerOptions { MaxDepth = 2 };
        // Scalar child-shape rejection precedes traversal to the depth limit.
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<string>("<wire><unknown><x/></unknown></wire>", deep, Info<string>("wire", null)));
        AssertOwnedFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<Model>("<wire><unknown><x/></unknown></wire>", deep, Info("wire", () => new Model()))), ParserErrorCode.ElementNestingLimit);
        var quota = new XmlSerializerOptions { MaxCharactersInDocument = 8 };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<string>("<wire>123456789</wire>", quota, Info<string>("wire", null)));
        var dtd = new XmlSerializerOptions { AllowDtd = true };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<string>("<!DOCTYPE wire SYSTEM 'urn:blocked'><wire/>", dtd, Info<string>("wire", null)));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<string>("<!DOCTYPE wire [<!ENTITY e SYSTEM 'urn:blocked'>]><wire>&e;</wire>", dtd, Info<string>("wire", null)));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<string>("<!DOCTYPE wire [<!ENTITY e '12345'>]><wire>&e;</wire>", new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }, Info<string>("wire", null)));
    }

    [Test]
    public void Interleaved_and_parallel_operations_do_not_share_explicit_root_definitions()
    {
        var options = new XmlSerializerOptions(); var a = Info("a", () => new Model()); var b = Info("b", () => new Model());
        Parallel.For(0, 32, i => { var info = i % 2 == 0 ? a : b; string root = i % 2 == 0 ? "a" : "b"; string xml = Serializer.Serialize(new Model { Value = root }, options, info); System.Xml.Linq.XElement.Parse(xml).Name.LocalName.ShouldBe(root); Serializer.Deserialize(xml, options, info)!.Value.ShouldBe(root); });
        Serializer.Serialize(new Model(), options, a).ShouldContain("<a",Shouldly.Case.Sensitive); Serializer.Serialize(new Model(), options, b).ShouldContain("<b",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Combined_null_arguments_do_not_freeze_options_and_xml_null_precedes_metadata()
    {
        var options = new XmlSerializerOptions();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => Serializer.Serialize<Model>(value: null!, options: null!, typeInfo: null!)).ParamName.ShouldBe("typeInfo");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => Serializer.Deserialize<Model>("<wire/>", null!, null!)).ParamName.ShouldBe("typeInfo");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => Serializer.Deserialize<Model>((string)null!, options, null!)).ParamName.ShouldBe("xml");
        options.IsReadOnly.ShouldBeFalse();
    }

    [Test]
    public void Self_definition_survives_other_objects_lists_and_dictionaries_without_changing_host_names()
    {
        int made = 0; var root = new XmlTypeInfo<Model>("manual", () => { made++; return new Model(); }, [
            new XmlPropertyInfo("Provided", typeof(string), o => ((Model)o).Value, (o,v) => ((Model)o).Value = (string?)v),
            new XmlPropertyInfo("Via", typeof(ChildModel), o => ((Model)o).Other, (o,v) => ((Model)o).Other = (ChildModel?)v),
            new XmlPropertyInfo("Items", typeof(List<Model>), o => ((Model)o).Items, (o,v) => ((Model)o).Items = (List<Model>?)v),
            new XmlPropertyInfo("Map", typeof(Dictionary<string,Model>), o => ((Model)o).Map, (o,v) => ((Model)o).Map = (Dictionary<string,Model>?)v)], "urn:manual");
        var foreign = new XmlTypeInfo<ChildModel>("unused", () => new ChildModel(), [new XmlPropertyInfo("Back", typeof(Model), o => ((ChildModel)o).Back, (o,v) => ((ChildModel)o).Back = (Model?)v)]);
        var resolver = new CountingResolver(t => t == typeof(ChildModel) ? foreign : throw new ShouldAssertException("root rediscovery"));
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver, IgnoreNullValues = true };
        var value = new Model { Value = "root", Other = new ChildModel { Back = new Model { Value = "via" } }, Items = [new Model { Value = "list" }], Map = new(StringComparer.Ordinal) { ["k"] = new Model { Value = "dict" } } };
        string xml = Serializer.Serialize(value, options, root); var tree = System.Xml.Linq.XElement.Parse(xml);
        tree.Name.NamespaceName.ShouldBe("urn:manual"); tree.Element("Via")!.Element("Back")!.Element("Provided")!.Value.ShouldBe("via");
        tree.Element("Items")!.Element("Item")!.Element("Provided")!.Value.ShouldBe("list");
        tree.Element("Map")!.Element("Entry")!.Element("Value")!.Element("Provided")!.Value.ShouldBe("dict");
        xml.ShouldNotContain("unused",Shouldly.Case.Sensitive); var result = Serializer.Deserialize(xml, options, root)!;
        result.Other!.Back!.Value.ShouldBe("via"); (result.Items!).ShouldHaveSingleItem().Value.ShouldBe("list"); result.Map!["k"].Value.ShouldBe("dict");
        made.ShouldBe(4); resolver.Calls.ShouldBe(1);
    }

    [Test]
    public void Different_manual_properties_and_factories_do_not_contaminate_shared_options()
    {
        var options = new XmlSerializerOptions();
        XmlTypeInfo<Model> Definition(string name) => new(name, () => new Model { Origin = name }, [new XmlPropertyInfo(name, typeof(string), o => ((Model)o).Value, (o,v) => ((Model)o).Value = (string?)v)]);
        var a = Definition("a"); var b = Definition("b");
        foreach (var info in new[] { a, b, a }) {
            string xml = Serializer.Serialize(new Model { Value = "data" }, options, info); var tree = System.Xml.Linq.XElement.Parse(xml);
            tree.Element(info.RootName.Name)!.Value.ShouldBe("data"); tree.Element("Value").ShouldBeNull();
            var result = Serializer.Deserialize(xml, options, info)!; result.Origin.ShouldBe(info.RootName.Name); result.Value.ShouldBe("data");
        }
    }

    private static XmlTypeInfo<T> Info<T>(string root, Func<T>? factory, string ns = "", bool child = false)
    {
        var properties = new List<XmlPropertyInfo> { new("Value", typeof(string), o => ((Model)(object)o).Value, (o,v) => ((Model)(object)o).Value = (string?)v) };
        if (child) properties.Add(new XmlPropertyInfo("Child", typeof(Model), o => ((Model)(object)o).Child, (o,v) => ((Model)(object)o).Child = (Model?)v));
        return new XmlTypeInfo<T>(root, factory, typeof(T) == typeof(Model) ? properties : [], ns);
    }
    private static XmlTypeInfo<Model> Info(string root, Func<Model>? factory, bool child = false, string ns = "") => Info<Model>(root, factory, ns, child);

    private sealed class CountingResolver(Func<Type, XmlTypeInfo?> resolve) : IXmlTypeInfoResolver
    {
        private int _calls;
        public int Calls => _calls;
        public XmlTypeInfo? GetTypeInfo(Type type) { Interlocked.Increment(ref _calls); return resolve(type); }
    }
    private sealed class CountingConverter(Action? called = null) : XmlConverter<int>
    {
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) { called?.Invoke(); return reader.ReadElementContentAsInt(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
    private sealed class OptionsConverter : XmlConverter<int>
    {
        public XmlSerializerOptions? Seen; public int Reads;
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) { Seen = options; Reads++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
    private sealed class NullableConverter : XmlConverter<int?>
    {
        public int Reads, Writes;
        public override int? Read(CoreXmlReader reader, XmlSerializerOptions options) { Reads++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int? value, XmlSerializerOptions options) { Writes++; writer.WriteValue(value ?? throw new InvalidOperationException("nil converter invoked")); }
    }
    private class Model { public string? Value { get; set; } public Model? Child { get; set; } public ChildModel? Other { get; set; } public List<Model>? Items { get; set; } public Dictionary<string,Model>? Map { get; set; } public string? Origin { get; set; } }
    private sealed class ChildModel { public string? Value { get; set; } public Model? Back { get; set; } }
    private sealed class DerivedModel : Model;
    private sealed class ReentrantConverter : XmlConverter<ChildModel>
    {
        public string? NestedRoot; public XmlSerializerOptions? Seen;
        public override ChildModel Read(CoreXmlReader reader, XmlSerializerOptions options) { Seen = options; NestedRoot = System.Xml.Linq.XElement.Parse(Serializer.Serialize(new Model(), options)).Name.LocalName; reader.Skip(); return new ChildModel(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, ChildModel value, XmlSerializerOptions options) { Seen = options; NestedRoot = System.Xml.Linq.XElement.Parse(Serializer.Serialize(new Model(), options)).Name.LocalName; writer.WriteString("x"); }
    }
}
