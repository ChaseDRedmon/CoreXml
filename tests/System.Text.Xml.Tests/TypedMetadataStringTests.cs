using System.Reflection;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class TypedMetadataStringTests
{
    [Fact]
    public void Public_overloads_require_options_and_metadata_and_keep_analysis_annotations()
    {
        var methods = typeof(Serializer).GetMethods(BindingFlags.Public | BindingFlags.Static);
        Check(nameof(Serializer.Serialize), typeof(string), typeof(Model), typeof(XmlSerializerOptions), typeof(XmlTypeInfo<Model>));
        Check(nameof(Serializer.Deserialize), typeof(Model), typeof(string), typeof(XmlSerializerOptions), typeof(XmlTypeInfo<Model>));

        void Check(string name, Type result, params Type[] parameters)
        {
            var method = Assert.Single(methods.Where(m => m.Name == name && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1)
                .Select(m => m.MakeGenericMethod(typeof(Model))), m => m.GetParameters().Select(p => p.ParameterType).SequenceEqual(parameters));
            Assert.Equal(result, method.ReturnType);
            Assert.Equal(new[] { name == nameof(Serializer.Serialize) ? "value" : "xml", "options", "typeInfo" }, method.GetParameters().Select(p => p.Name));
            Assert.All(method.GetParameters(), p => Assert.False(p.IsOptional));
            Assert.All(method.GetParameters().Skip(1), p => Assert.Equal(NullabilityState.NotNull, new NullabilityInfoContext().Create(p).ReadState));
            Assert.NotNull(method.GetCustomAttribute<System.Diagnostics.CodeAnalysis.RequiresUnreferencedCodeAttribute>());
            Assert.NotNull(method.GetCustomAttribute<System.Diagnostics.CodeAnalysis.RequiresDynamicCodeAttribute>());
        }
    }

    [Theory]
    [InlineData(true, true)] [InlineData(true, false)] [InlineData(false, true)] [InlineData(false, false)]
    public void Null_arguments_precede_freeze_resolver_factory_and_converter_effects(bool serialize, bool nullInfo)
    {
        var resolver = new CountingResolver(_ => null); var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        int conversions = 0;
        options.Converters.Add(new CountingConverter(() => conversions++));
        var info = Info("wire", () => throw new Xunit.Sdk.XunitException("factory ran"));
        var error = Assert.Throws<ArgumentNullException>(() =>
        {
            if (serialize) Serializer.Serialize(new Model(), nullInfo ? options : null!, nullInfo ? null! : info);
            else Serializer.Deserialize<Model>("<wire/>", nullInfo ? options : null!, nullInfo ? null! : info);
        });
        Assert.Equal(nullInfo ? "typeInfo" : "options", error.ParamName);
        Assert.False(options.IsReadOnly);
        Assert.Equal(0, resolver.Calls);
        Assert.Equal(0, conversions);
    }

    [Fact]
    public void Explicit_root_is_operation_local_and_authoritative_for_self_recursion_and_other_roots()
    {
        var options = new XmlSerializerOptions();
        var a = Info("alpha", () => new Model(), child: true, ns: "urn:a");
        var b = Info("beta", () => new Model(), child: true, ns: "urn:b");
        var value = new Model { Value = "v", Child = new Model { Value = "c" } };
        string ax = Serializer.Serialize(value, options, a), bx = Serializer.Serialize(value, options, b);
        Assert.Equal("alpha", System.Xml.Linq.XElement.Parse(ax).Name.LocalName);
        Assert.Equal("urn:a", System.Xml.Linq.XElement.Parse(ax).Name.NamespaceName);
        Assert.Equal("beta", System.Xml.Linq.XElement.Parse(bx).Name.LocalName);
        Assert.Equal("urn:b", System.Xml.Linq.XElement.Parse(bx).Name.NamespaceName);
        Assert.Contains("xmlns=\"\"", ax);
        Assert.Contains("<alpha", Serializer.Serialize(value, options, a));
        Assert.Contains("<beta", Serializer.Serialize(value, options, b));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Model>("<beta xmlns='urn:b'/>", options, a));
        Assert.Null(Serializer.Deserialize<Model>("<alpha xmlns='urn:a'><Value>v</Value></alpha>", options, a)!.Value);
        Assert.Equal("v", Serializer.Deserialize<Model>("<alpha xmlns='urn:a'><Value xmlns=''>v</Value></alpha>", options, a)!.Value);
    }

    [Fact]
    public void Explicit_metadata_skips_root_resolver_but_nested_other_types_still_resolve_or_fail()
    {
        var resolver = new CountingResolver(_ => null);
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var root = new XmlTypeInfo<Model>("wire", () => new Model(), [
            new XmlPropertyInfo("Child", typeof(ChildModel), o => ((Model)o).Other, (o,v) => ((Model)o).Other = (ChildModel?)v)]);
        Assert.Throws<NotSupportedException>(() => Serializer.Serialize(new Model { Other = new ChildModel() }, options, root));
        Assert.Equal(1, resolver.Calls);
        var throwing = new CountingResolver(_ => throw new InvalidOperationException("resolver"));
        Assert.Equal("resolver", Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<Model>("<wire><Child/>", new XmlSerializerOptions { TypeInfoResolver = throwing }, root)).Message);
    }

    [Fact]
    public void Explicit_metadata_does_not_poison_or_repair_options_contract_cache()
    {
        var resolver = new CountingResolver(_ => null); var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var first = Assert.Throws<NotSupportedException>(() => Serializer.Serialize(new Model(), options));
        var info = Info("new", () => new Model());
        Assert.Contains("<new", Serializer.Serialize(new Model(), options, info));
        Assert.NotNull(Serializer.Deserialize<Model>("<new/>", options, info));
        Assert.Same(first, Assert.Throws<NotSupportedException>(() => Serializer.Serialize(new Model(), options)));
        Assert.Same(first, Assert.Throws<NotSupportedException>(() => Serializer.Deserialize<Model>("<Model/>", options)));
        Assert.Equal(1, resolver.Calls);
    }

    [Fact]
    public void Resolver_fault_is_cached_and_no_reflection_fallback_occurs()
    {
        var fault = new InvalidOperationException("cached");
        var resolver = new CountingResolver(_ => throw fault); var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var info = new XmlTypeInfo<Model>("root", () => new Model(), [new XmlPropertyInfo("Other", typeof(ChildModel), o => ((Model)o).Other, (o,v) => ((Model)o).Other = (ChildModel?)v)]);
        Assert.Same(fault, Assert.Throws<InvalidOperationException>(() => Serializer.Deserialize<Model>("<root><Other/></root>", options, info)));
        Assert.Same(fault, Assert.Throws<InvalidOperationException>(() => Serializer.Serialize(new Model { Other = new() }, options, info)));
        Assert.Equal(1, resolver.Calls);
    }

    [Fact]
    public void Wrong_root_fails_before_factory_and_before_nested_resolution()
    {
        int made = 0; var resolver = new CountingResolver(_ => null); var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var info = Info("right", () => { made++; return new Model(); }, child: true);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Model>("<wrong/>", options, info));
        Assert.Equal(0, made); Assert.Equal(0, resolver.Calls);
    }

    [Fact]
    public void Factory_type_and_exception_behavior_is_preserved()
    {
        int made = 0; var options = new XmlSerializerOptions(); var derived = Info<Model>("wire", () => { made++; return new DerivedModel(); });
        Assert.IsType<DerivedModel>(Serializer.Deserialize<Model>("<wire/>", options, derived));
        Assert.IsType<DerivedModel>(Serializer.Deserialize<Model>("<wire/>", options, derived)); Assert.Equal(2, made);
        var error = new ApplicationException("factory"); int failed = 0; var broken = Info("wire", () => { failed++; throw error; });
        for (int i = 0; i < 2; i++) Assert.Same(error, Assert.Throws<ApplicationException>(() => Serializer.Deserialize<Model>("<wire/>", options, broken)));
        Assert.Equal(2, failed);
    }

    [Fact]
    public void Converter_gets_exact_caller_options_and_nil_bypasses_it()
    {
        var converter = new OptionsConverter(); var nullable = new NullableConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter); options.Converters.Add(nullable);
        Assert.Equal(12, Serializer.Deserialize<int>("<wire>12</wire>", options, Info<int>("wire", null)));
        Assert.Same(options, converter.Seen);
        Assert.Equal(8, Serializer.Deserialize<int?>("<wire>8</wire>", options, Info<int?>("wire", null))); Assert.Equal(1, nullable.Reads);
        Assert.Null(Serializer.Deserialize<int?>("<wire xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>", options, Info<int?>("wire", null)));
        Assert.Contains("nil=", Serializer.Serialize<int?>(null, options, Info<int?>("wire", null)));
        Assert.Equal(1, nullable.Reads); Assert.Equal(0, nullable.Writes); Assert.Equal(1, converter.Reads);
    }

    [Fact]
    public void Builtin_and_collection_root_names_use_metadata_but_item_names_and_nil_stay_native()
    {
        var options = new XmlSerializerOptions();
        var textXml = Serializer.Serialize("ok", options, Info<string>("text", null, "urn:x"));
        Assert.Equal(("urn:x", "text"), (System.Xml.Linq.XElement.Parse(textXml).Name.NamespaceName, System.Xml.Linq.XElement.Parse(textXml).Name.LocalName));
        Assert.Equal("ok", Serializer.Deserialize<string>("<text xmlns='urn:x'>ok</text>", options, Info<string>("text", null, "urn:x")));
        Assert.Equal("<items><Item>2</Item></items>", Serializer.Serialize(new List<int> { 2 }, options, Info<List<int>>("items", null)));
        Assert.Equal(new[] { 2 }, Serializer.Deserialize<List<int>>("<items><Item>2</Item></items>", options, Info<List<int>>("items", null)));
        Assert.Equal("<map><Entry key=\"k\"><Value>3</Value></Entry></map>", Serializer.Serialize(new Dictionary<string, int> { ["k"] = 3 }, options, Info<Dictionary<string, int>>("map", null)));
        var nilXml = System.Xml.Linq.XElement.Parse(Serializer.Serialize<string?>(null, options, Info<string?>("nil", null)));
        Assert.Equal("nil", nilXml.Name.LocalName);
        Assert.Equal("true", (string?)nilXml.Attribute(System.Xml.Linq.XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance")));
        var map = Info<Dictionary<string, int?>>("map", null);
        const string entryNil = "<map xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance'><Entry key='k' xsi:nil='false'><Value xsi:nil='true'/></Entry></map>";
        Assert.Contains("not supported", Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize(entryNil, options, map)).Message);
        Assert.Null(Serializer.Deserialize("<map xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance'><Entry key='k'><Value xsi:nil='true'/></Entry></map>", options, map)!["k"]);
    }

    [Fact]
    public void Metadata_properties_preserve_presence_duplicate_unmapped_and_required_rules()
    {
        var options = new XmlSerializerOptions(); var info = Info("wire", () => new Model());
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Model>("<wire><Value>1</Value><Value>2</Value></wire>", options, info));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Model>("<wire><extra/></wire>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, info));
        var required = new XmlTypeInfo<Model>("wire", () => new Model(), [new XmlPropertyInfo("Value", typeof(string), o => ((Model)o).Value, (o,v) => ((Model)o).Value=(string?)v, isRequired: true)]);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Model>("<wire/>", options, required));
        Assert.Equal("x", Serializer.Deserialize<Model>("<wire><Value>x</Value></wire>", options, info)!.Value);
    }

    [Fact]
    public void Depth_and_cycle_guards_remain_active_with_explicit_metadata()
    {
        var info = Info("node", () => new Model(), child: true); var model = new Model(); model.Child = model;
        Assert.Throws<XmlProcessingException>(() => Serializer.Serialize(model, new XmlSerializerOptions(), info));
        Assert.Throws<XmlProcessingException>(() => Serializer.Serialize(new Model { Child = new Model() }, new XmlSerializerOptions { MaxDepth = 1 }, info));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Dtd_policy_is_unchanged(bool allow)
    {
        var options = new XmlSerializerOptions { AllowDtd = allow }; string xml = "<!DOCTYPE wire [<!ENTITY x 'ok'>]><wire>&x;</wire>";
        if (allow) Assert.Equal("ok", Serializer.Deserialize<string>(xml, options, Info<string>("wire", null)));
        else Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<string>(xml, options, Info<string>("wire", null)));
    }

    [Fact]
    public void Malformed_trailing_content_and_wrong_root_have_nontransactional_factory_effects()
    {
        foreach (var (xml, expected) in new[] { ("<wrong/>", 0), ("<wire/><wire/>", 1), ("<wire>", 1) })
        {
            int made = 0; var info = Info("wire", () => { made++; return new Model(); });
            Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Model>(xml, new XmlSerializerOptions(), info));
            Assert.Equal(expected, made);
        }
    }

    [Fact]
    public void Manual_same_type_nested_contracts_keep_member_names_and_bypass_root_resolver()
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = new CountingResolver(_ => throw new Xunit.Sdk.XunitException("root resolver called")) };
        var nested = new XmlTypeInfo<ChildModel>("ignored", () => new ChildModel(), [
            new XmlPropertyInfo("Value", typeof(string), o => ((ChildModel)o).Value, (o,v) => ((ChildModel)o).Value = (string?)v)]);
        var root = new XmlTypeInfo<Model>("root", () => new Model(), [
            new XmlPropertyInfo("Other", typeof(ChildModel), o => ((Model)o).Other, (o,v) => ((Model)o).Other = (ChildModel?)v)]);
        options.TypeInfoResolver = new CountingResolver(t => t == typeof(ChildModel) ? nested : null);
        var xml = Serializer.Serialize(new Model { Other = new ChildModel { Value = "nested" } }, options, root);
        Assert.Equal("root", System.Xml.Linq.XElement.Parse(xml).Name.LocalName);
        Assert.Contains("<Other><Value>nested</Value></Other>", xml);
        Assert.Equal("nested", Serializer.Deserialize<Model>(xml, options, root)!.Other!.Value);
        Assert.Equal(1, ((CountingResolver)options.TypeInfoResolver!).Calls);
    }

    [Fact]
    public void Converter_reentry_uses_legacy_root_resolution_not_manual_root()
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = new CountingResolver(t => t == typeof(Model) ? Info("legacy", () => new Model()) : null) };
        var converter = new ReentrantConverter(); options.Converters.Add(converter);
        var manual = Info<ChildModel>("manual", () => new ChildModel());
        var xml = Serializer.Serialize(new ChildModel { Value = "x" }, options, manual);
        Assert.Equal("manual", System.Xml.Linq.XElement.Parse(xml).Name.LocalName);
        Assert.Equal("legacy", converter.NestedRoot); Assert.Same(options, converter.Seen);
        Assert.NotNull(Serializer.Deserialize(xml, options, manual)); Assert.Equal("legacy", converter.NestedRoot); Assert.Same(options, converter.Seen);
    }

    [Fact]
    public void String_reader_security_quotas_and_external_entities_remain_enforced()
    {
        var deep = new XmlSerializerOptions { MaxDepth = 2 };
        // Scalar child-shape rejection precedes traversal to the depth limit.
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<string>("<wire><unknown><x/></unknown></wire>", deep, Info<string>("wire", null)));
        AssertOwnedFailure(Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<Model>("<wire><unknown><x/></unknown></wire>", deep, Info("wire", () => new Model()))), ParserErrorCode.ElementNestingLimit);
        var quota = new XmlSerializerOptions { MaxCharactersInDocument = 8 };
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<string>("<wire>123456789</wire>", quota, Info<string>("wire", null)));
        var dtd = new XmlSerializerOptions { AllowDtd = true };
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<string>("<!DOCTYPE wire SYSTEM 'urn:blocked'><wire/>", dtd, Info<string>("wire", null)));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<string>("<!DOCTYPE wire [<!ENTITY e SYSTEM 'urn:blocked'>]><wire>&e;</wire>", dtd, Info<string>("wire", null)));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<string>("<!DOCTYPE wire [<!ENTITY e '12345'>]><wire>&e;</wire>", new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }, Info<string>("wire", null)));
    }

    [Fact]
    public void Interleaved_and_parallel_operations_do_not_share_explicit_root_definitions()
    {
        var options = new XmlSerializerOptions(); var a = Info("a", () => new Model()); var b = Info("b", () => new Model());
        Parallel.For(0, 32, i => { var info = i % 2 == 0 ? a : b; string root = i % 2 == 0 ? "a" : "b"; string xml = Serializer.Serialize(new Model { Value = root }, options, info); Assert.Equal(root, System.Xml.Linq.XElement.Parse(xml).Name.LocalName); Assert.Equal(root, Serializer.Deserialize(xml, options, info)!.Value); });
        Assert.Contains("<a", Serializer.Serialize(new Model(), options, a)); Assert.Contains("<b", Serializer.Serialize(new Model(), options, b));
    }

    [Fact]
    public void Combined_null_arguments_do_not_freeze_options_and_xml_null_precedes_metadata()
    {
        var options = new XmlSerializerOptions();
        Assert.Equal("typeInfo", Assert.Throws<ArgumentNullException>(() => Serializer.Serialize<Model>(value: null!, options: null!, typeInfo: null!)).ParamName);
        Assert.Equal("typeInfo", Assert.Throws<ArgumentNullException>(() => Serializer.Deserialize<Model>("<wire/>", null!, null!)).ParamName);
        Assert.Equal("xml", Assert.Throws<ArgumentNullException>(() => Serializer.Deserialize<Model>((string)null!, options, null!)).ParamName);
        Assert.False(options.IsReadOnly);
    }

    [Fact]
    public void Self_definition_survives_other_objects_lists_and_dictionaries_without_changing_host_names()
    {
        int made = 0; var root = new XmlTypeInfo<Model>("manual", () => { made++; return new Model(); }, [
            new XmlPropertyInfo("Provided", typeof(string), o => ((Model)o).Value, (o,v) => ((Model)o).Value = (string?)v),
            new XmlPropertyInfo("Via", typeof(ChildModel), o => ((Model)o).Other, (o,v) => ((Model)o).Other = (ChildModel?)v),
            new XmlPropertyInfo("Items", typeof(List<Model>), o => ((Model)o).Items, (o,v) => ((Model)o).Items = (List<Model>?)v),
            new XmlPropertyInfo("Map", typeof(Dictionary<string,Model>), o => ((Model)o).Map, (o,v) => ((Model)o).Map = (Dictionary<string,Model>?)v)], "urn:manual");
        var foreign = new XmlTypeInfo<ChildModel>("unused", () => new ChildModel(), [new XmlPropertyInfo("Back", typeof(Model), o => ((ChildModel)o).Back, (o,v) => ((ChildModel)o).Back = (Model?)v)]);
        var resolver = new CountingResolver(t => t == typeof(ChildModel) ? foreign : throw new Xunit.Sdk.XunitException("root rediscovery"));
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver, IgnoreNullValues = true };
        var value = new Model { Value = "root", Other = new ChildModel { Back = new Model { Value = "via" } }, Items = [new Model { Value = "list" }], Map = new() { ["k"] = new Model { Value = "dict" } } };
        string xml = Serializer.Serialize(value, options, root); var tree = System.Xml.Linq.XElement.Parse(xml);
        Assert.Equal("urn:manual", tree.Name.NamespaceName); Assert.Equal("via", tree.Element("Via")!.Element("Back")!.Element("Provided")!.Value);
        Assert.Equal("list", tree.Element("Items")!.Element("Item")!.Element("Provided")!.Value);
        Assert.Equal("dict", tree.Element("Map")!.Element("Entry")!.Element("Value")!.Element("Provided")!.Value);
        Assert.DoesNotContain("unused", xml); var result = Serializer.Deserialize(xml, options, root)!;
        Assert.Equal("via", result.Other!.Back!.Value); Assert.Equal("list", Assert.Single(result.Items!).Value); Assert.Equal("dict", result.Map!["k"].Value);
        Assert.Equal(4, made); Assert.Equal(1, resolver.Calls);
    }

    [Fact]
    public void Different_manual_properties_and_factories_do_not_contaminate_shared_options()
    {
        var options = new XmlSerializerOptions();
        XmlTypeInfo<Model> Definition(string name) => new(name, () => new Model { Origin = name }, [new XmlPropertyInfo(name, typeof(string), o => ((Model)o).Value, (o,v) => ((Model)o).Value = (string?)v)]);
        var a = Definition("a"); var b = Definition("b");
        foreach (var info in new[] { a, b, a }) {
            string xml = Serializer.Serialize(new Model { Value = "data" }, options, info); var tree = System.Xml.Linq.XElement.Parse(xml);
            Assert.Equal("data", tree.Element(info.RootName.Name)!.Value); Assert.Null(tree.Element("Value"));
            var result = Serializer.Deserialize(xml, options, info)!; Assert.Equal(info.RootName.Name, result.Origin); Assert.Equal("data", result.Value);
        }
    }

    // Native exception type/text is retired; these are owned parser reasons.
    private static void AssertOwnedFailure(XmlProcessingException error, ParserErrorCode code)
    {
        var cause = Assert.IsType<ParserFailure>(error.InnerException);
        Assert.Equal(code, cause.Code);
        string expected = code switch {
            ParserErrorCode.DocumentLimit => "XML document character limit exceeded.",
            ParserErrorCode.EntityLimit => "XML expanded entity character limit exceeded.",
            ParserErrorCode.ElementNestingLimit => "XML element nesting limit exceeded.",
            ParserErrorCode.DtdProhibited => "DTD processing is prohibited.",
            ParserErrorCode.ExternalResource => "External XML entities and DTDs are not permitted.",
            ParserErrorCode.UnsupportedEncoding => "The public byte reader supports only UTF-8 and UTF-16 encoding declarations.",
            _ => throw new ArgumentOutOfRangeException(nameof(code))
        };
        Assert.Equal(expected, cause.RawMessage);
        Assert.Equal(new XmlProcessingException(expected, null, cause.LineNumber, cause.LinePosition).Message, error.Message);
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
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
    private sealed class OptionsConverter : XmlConverter<int>
    {
        public XmlSerializerOptions? Seen; public int Reads;
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) { Seen = options; Reads++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteValue(value);
    }
    private sealed class NullableConverter : XmlConverter<int?>
    {
        public int Reads, Writes;
        public override int? Read(CoreXmlReader reader, XmlSerializerOptions options) { Reads++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int? value, XmlSerializerOptions options) { Writes++; writer.WriteValue(value ?? throw new InvalidOperationException("nil converter invoked")); }
    }
    private class Model { public string? Value { get; set; } public Model? Child { get; set; } public ChildModel? Other { get; set; } public List<Model>? Items { get; set; } public Dictionary<string,Model>? Map { get; set; } public string? Origin { get; set; } }
    private sealed class ChildModel { public string? Value { get; set; } public Model? Back { get; set; } }
    private sealed class DerivedModel : Model;
    private sealed class ReentrantConverter : XmlConverter<ChildModel>
    {
        public string? NestedRoot; public XmlSerializerOptions? Seen;
        public override ChildModel Read(CoreXmlReader reader, XmlSerializerOptions options) { Seen = options; NestedRoot = System.Xml.Linq.XElement.Parse(Serializer.Serialize(new Model(), options)).Name.LocalName; reader.Skip(); return new ChildModel(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, ChildModel value, XmlSerializerOptions options) { Seen = options; NestedRoot = System.Xml.Linq.XElement.Parse(Serializer.Serialize(new Model(), options)).Name.LocalName; writer.WriteString("x"); }
    }
}
