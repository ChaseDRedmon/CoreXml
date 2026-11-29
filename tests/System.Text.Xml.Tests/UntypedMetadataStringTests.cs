using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class UntypedMetadataStringTests
{
    [Fact]
    public void Non_generic_string_overloads_require_actual_options_and_nullable_value_result()
    {
        foreach (string name in new[] { nameof(S.Serialize), nameof(S.Deserialize) }) {
            Type first = name == nameof(S.Serialize) ? typeof(object) : typeof(string);
            var method = Assert.Single(typeof(S).GetMethods(BindingFlags.Public | BindingFlags.Static), m =>
                !m.IsGenericMethod && m.Name == name && m.GetParameters().Select(p => p.ParameterType).SequenceEqual(new[] { first, typeof(XmlSerializerOptions), typeof(XmlTypeInfo) }));
            var nullable = new NullabilityInfoContext();
            Assert.Equal(name == nameof(S.Serialize) ? typeof(string) : typeof(object), method.ReturnType);
            Assert.Equal(name == nameof(S.Serialize) ? NullabilityState.NotNull : NullabilityState.Nullable, nullable.Create(method.ReturnParameter).ReadState);
            Assert.Equal(name == nameof(S.Serialize) ? NullabilityState.Nullable : NullabilityState.NotNull, nullable.Create(method.GetParameters()[0]).ReadState);
            Assert.Equal(new[] { name == nameof(S.Serialize) ? "value" : "xml", "options", "typeInfo" }, method.GetParameters().Select(p => p.Name));
            Assert.All(method.GetParameters(), p => Assert.False(p.IsOptional));
            Assert.All(method.GetParameters().Skip(1), p => Assert.Equal(NullabilityState.NotNull, nullable.Create(p).ReadState));
            Assert.NotNull(method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()); Assert.NotNull(method.GetCustomAttribute<RequiresDynamicCodeAttribute>());
        }
    }

    [Theory]
    [InlineData(true, true)] [InlineData(true, false)] [InlineData(false, true)] [InlineData(false, false)]
    public void Null_guards_precede_preparation_and_callbacks(bool write, bool nullInfo)
    {
        int calls = 0; var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; return null; }) };
        var info = new XmlTypeInfo(typeof(Model), "m", () => { calls++; return new Model(); }, []);
        var error = Assert.Throws<ArgumentNullException>(() => {
            if (write) S.Serialize(new Model(), nullInfo ? options : null!, nullInfo ? null! : info);
            else S.Deserialize("<m/>", nullInfo ? options : null!, nullInfo ? null! : info);
        });
        Assert.Equal(nullInfo ? "typeInfo" : "options", error.ParamName); Assert.False(options.IsReadOnly); Assert.Equal(0, calls);
    }

    [Fact]
    public void Combined_nulls_and_invalid_roots_retain_argument_precedence()
    {
        var options = new XmlSerializerOptions(); XmlTypeInfo invalid = new(typeof(void), "bad", null, []);
        Assert.Equal("typeInfo", Assert.Throws<ArgumentNullException>(() => S.Serialize(value: null, options: null!, typeInfo: (XmlTypeInfo)null!)).ParamName);
        Assert.Equal("xml", Assert.Throws<ArgumentNullException>(() => S.Deserialize(xml: (string)null!, options: null!, typeInfo: invalid)).ParamName);
        Assert.Equal("typeInfo", Assert.Throws<ArgumentNullException>(() => S.Deserialize("<badxml", options, (XmlTypeInfo)null!)).ParamName);
        Assert.Equal("options", Assert.Throws<ArgumentNullException>(() => S.Deserialize("<badxml", null!, invalid)).ParamName);
        Assert.False(options.IsReadOnly);
    }

    [Theory]
    [InlineData("void")] [InlineData("open")] [InlineData("parameter")] [InlineData("byref")] [InlineData("pointer")] [InlineData("byreflike")]
    public void Unrepresentable_root_types_cannot_bypass_validation_with_null_or_nil(string kind)
    {
        Type type = kind switch { "void" => typeof(void), "open" => typeof(List<>), "parameter" => typeof(List<>).GetGenericArguments()[0], "byref" => typeof(int).MakeByRefType(), "pointer" => typeof(int).MakePointerType(), _ => typeof(Span<int>) };
        int calls = 0; var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; return null; }) };
        options.Converters.Add(new IntConverter(options));
        var info = new XmlTypeInfo(type, "bad", () => { calls++; return new Model(); }, []);
        Assert.Contains("XML metadata root", Assert.Throws<NotSupportedException>(() => S.Serialize(null, options, info)).Message);
        foreach (string xml in new[] { "<badxml", "<bad xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>" })
            Assert.Contains("XML metadata root", Assert.Throws<NotSupportedException>(() => S.Deserialize(xml, options, info)).Message);
        Assert.False(options.IsReadOnly); Assert.Equal(0, calls); Assert.Equal(0, ((IntConverter)options.Converters[0]).Calls);
    }

    [Fact]
    public void Root_type_and_definition_not_static_object_or_runtime_rediscovery_govern_recursion()
    {
        var foreign = new XmlTypeInfo(typeof(Foreign), "unused", () => new Foreign(), [new XmlPropertyInfo("Back", typeof(Model), o => ((Foreign)o).Back, (o,v) => ((Foreign)o).Back = (Model?)v)]);
        var resolver = new Resolver(t => t == typeof(Foreign) ? foreign : null); var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var info = ModelInfo("manual", "urn:meta"); object value = new Model { Name = "root", Next = new Model { Name = "nested" }, Other = new Foreign { Back = new Model { Name = "back" } }, Items = [new Model { Name = "list" }], Map = new() { ["k"] = new Model { Name = "dict" } } };
        string xml = S.Serialize(value, options, info); var tree = System.Xml.Linq.XElement.Parse(xml);
        Assert.Equal(("urn:meta", "manual"), (tree.Name.NamespaceName, tree.Name.LocalName));
        Assert.Equal("nested", tree.Element("Next")!.Element("Name")!.Value); Assert.Equal("back", tree.Element("Other")!.Element("Back")!.Element("Name")!.Value);
        var copy = Assert.IsType<Model>(S.Deserialize(xml, options, info)); Assert.Equal("list", copy.Items![0].Name); Assert.Equal("dict", copy.Map!["k"].Name); Assert.Equal(1, resolver.Calls);
        var denied = new Resolver(_ => null); var missing = new XmlSerializerOptions { TypeInfoResolver = denied };
        Assert.Throws<NotSupportedException>(() => S.Serialize(value, missing, info)); Assert.Equal(1, denied.Calls);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize("<manual/>", options, info));
    }

    [Fact]
    public void Runtime_value_compatibility_and_nullable_boxing_retain_dispatch()
    {
        var options = new XmlSerializerOptions(); var converter = new IntConverter(options); options.Converters.Add(converter);
        XmlTypeInfo wrong = new XmlTypeInfo<string>("wrong", null, []);
        Assert.Throws<ArgumentException>(() => S.Serialize(new Model(), options, wrong));
        Assert.Throws<ArgumentException>(() => S.Serialize("wrong", options, new XmlTypeInfo(typeof(int), "n", null, [])));
        Assert.Equal(0, converter.Calls); Assert.True(options.IsReadOnly);
        var number = new XmlTypeInfo(typeof(int), "n", null, []);
        Assert.Throws<InvalidOperationException>(() => S.Serialize(null, new XmlSerializerOptions(), number));
        var nullable = new XmlTypeInfo(typeof(int?), "n", null, []);
        Assert.Equal("<n>4</n>", S.Serialize((object?)(int?)4, new XmlSerializerOptions(), nullable)); Assert.Equal(4, S.Deserialize("<n>4</n>", new XmlSerializerOptions(), nullable));
        foreach (var info in new[] { nullable, new XmlTypeInfo(typeof(string), "n", null, []) }) {
            string xml = S.Serialize(null, new XmlSerializerOptions(), info); Assert.Contains("nil=", xml); Assert.Null(S.Deserialize(xml, new XmlSerializerOptions(), info));
        }
        Assert.Throws<NotSupportedException>(() => S.Serialize(new Derived(), new XmlSerializerOptions(), new XmlTypeInfo(typeof(Model), "m", null, [])));
        Assert.Throws<NotSupportedException>(() => S.Serialize(new Model(), new XmlSerializerOptions(), new XmlTypeInfo(typeof(object), "o", null, [])));
        var collection = new XmlTypeInfo(typeof(IEnumerable<int>), "items", () => throw new Exception("collection factory must not be used"), []);
        string list = S.Serialize(new List<int> { 2, 3 }, new XmlSerializerOptions(), collection);
        Assert.Equal(new[] { 2, 3 }, Assert.IsAssignableFrom<IEnumerable<int>>(S.Deserialize(list, new XmlSerializerOptions(), collection)));
    }

    [Fact]
    public void Factories_getters_and_setters_retain_assignability_and_exception_identity()
    {
        Assert.IsType<Derived>(S.Deserialize("<m/>", new XmlSerializerOptions(), new XmlTypeInfo(typeof(Model), "m", () => new Derived(), [])));
        Assert.Throws<InvalidOperationException>(() => S.Deserialize("<m/>", new XmlSerializerOptions(), new XmlTypeInfo(typeof(Model), "m", () => new Foreign(), [])));
        foreach (Func<object>? factory in new Func<object>?[] { null, () => null! })
            Assert.Throws<NotSupportedException>(() => S.Deserialize("<m/>", new XmlSerializerOptions(), new XmlTypeInfo(typeof(Model), "m", factory, [])));
        var failure = new InvalidOperationException("user effect");
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => S.Deserialize("<m/>", new XmlSerializerOptions(), new XmlTypeInfo(typeof(Model), "m", () => throw failure, []))));
        var property = new XmlPropertyInfo("Name", typeof(string), _ => throw failure, (_,_) => throw failure);
        var info = new XmlTypeInfo(typeof(Model), "m", () => new Model(), [property]);
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => S.Serialize(new Model(), new XmlSerializerOptions(), info)));
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => S.Deserialize("<m><Name>x</Name></m>", new XmlSerializerOptions(), info)));
    }

    [Fact]
    public void Converters_keep_options_root_name_reentry_nil_and_consumption_rules()
    {
        var options = new XmlSerializerOptions(); var converter = new IntConverter(options) { Reenter = true }; options.Converters.Add(converter);
        var info = new XmlTypeInfo(typeof(int), "chosen", null, []);
        Assert.Equal("<chosen>8</chosen>", S.Serialize(3, options, info)); Assert.Equal(3, S.Deserialize("<chosen>8</chosen>", options, info)); Assert.Equal(2, converter.Calls);
        var incomplete = new XmlSerializerOptions(); incomplete.Converters.Add(new IntConverter(incomplete) { Consume = false });
        Assert.Throws<XmlProcessingException>(() => S.Deserialize("<chosen>8</chosen>", incomplete, info));
        var nullableOptions = new XmlSerializerOptions(); var nullable = new NullableConverter(nullableOptions); nullableOptions.Converters.Add(nullable);
        var nil = new XmlTypeInfo(typeof(int?), "n", null, []); string xml = S.Serialize(null, nullableOptions, nil);
        Assert.Null(S.Deserialize(xml, nullableOptions, nil)); Assert.Equal(0, nullable.Calls);
        Assert.Equal(4, S.Deserialize(S.Serialize((object)4, nullableOptions, nil), nullableOptions, nil)); Assert.Equal(2, nullable.Calls);
        var objectOptions = new XmlSerializerOptions(); objectOptions.Converters.Add(new ModelConverter());
        var abstractRoot = new XmlTypeInfo(typeof(Model), "base", null, []);
        Assert.Equal("<base>derived</base>", S.Serialize(new Derived(), objectOptions, abstractRoot)); Assert.IsType<Derived>(S.Deserialize("<base>derived</base>", objectOptions, abstractRoot));
    }

    [Theory]
    [InlineData("<r><missing><deeper/></missing></r>", false, 2, 4096, 1024, "depth")]
    [InlineData("<r>123456789</r>", false, 64, 8, 1024, "MaxCharactersInDocument")]
    [InlineData("<!DOCTYPE r [<!ENTITY e '123456'>]><r>&e;</r>", true, 64, 4096, 2, "MaxCharactersFromEntities")]
    [InlineData("<!DOCTYPE r [<!ENTITY e 'ok'>]><r>&e;</r>", false, 64, 4096, 1024, "DTD")]
    [InlineData("<!DOCTYPE r SYSTEM 'urn:blocked'><r/>", true, 64, 4096, 1024, "")]
    [InlineData("<!DOCTYPE r [<!ENTITY e SYSTEM 'urn:blocked'>]><r>&e;</r>", true, 64, 4096, 1024, "")]
    public void Native_reader_policy_rejection_has_valid_relaxed_counterparts_without_external_permission(string xml, bool dtd, int depth, int document, int entities, string message)
    {
        var options = new XmlSerializerOptions { AllowDtd = dtd, MaxDepth = depth, MaxCharactersInDocument = document, MaxCharactersFromEntities = entities };
        var info = message == "depth" ? new XmlTypeInfo(typeof(Model), "r", () => new Model(), []) : new XmlTypeInfo(typeof(string), "r", null, []);
        var error = Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml, options, info));
        // Legacy row labels retain their original binding and relaxed-value selection.
        ParserErrorCode reason = message switch {
            "depth" => ParserErrorCode.ElementNestingLimit,
            "MaxCharactersInDocument" => ParserErrorCode.DocumentLimit,
            "MaxCharactersFromEntities" => ParserErrorCode.EntityLimit,
            "DTD" => ParserErrorCode.DtdProhibited,
            "" => ParserErrorCode.ExternalResource,
            _ => throw new ArgumentOutOfRangeException(nameof(message))
        };
        AssertOwnedFailure(error, reason);
        if (message.Length == 0) return;
        object? result = S.Deserialize(xml, new XmlSerializerOptions { AllowDtd = true }, info);
        if (message == "depth") Assert.IsType<Model>(result);
        else Assert.Equal(message == "MaxCharactersInDocument" ? "123456789" : message == "MaxCharactersFromEntities" ? "123456" : "ok", result);
    }

    [Fact]
    public void Required_unknown_duplicate_malformed_trailing_and_decoded_string_rules_remain_active()
    {
        var info = new XmlTypeInfo(typeof(Model), "m", () => new Model(), [new XmlPropertyInfo("Name", typeof(string), o => ((Model)o).Name, (o,v) => ((Model)o).Name = (string?)v, isRequired: true)]);
        foreach (string xml in new[] { "<m/>", "<m><Name>a</Name><Name>b</Name></m>", "<m><Name>", "<wrong/>", "<m><Name>a</Name></m><m/>" })
            Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml, new XmlSerializerOptions(), info));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize("<m><Name>a</Name><unknown/></m>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, info));
        Assert.Equal("ok", Assert.IsType<Model>(S.Deserialize("<m><Name>ok</Name></m>", new XmlSerializerOptions(), info)).Name);
        Assert.Equal("😀", S.Deserialize("<?xml version='1.0' encoding='iso-8859-1'?><r>😀</r>", new XmlSerializerOptions(), new XmlTypeInfo(typeof(string), "r", null, [])));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Manual_operations_do_not_replace_cached_normal_success_or_failure(bool success)
    {
        var normal = ModelInfo("normal"); var resolver = new Resolver(_ => success ? normal : null); var options = new XmlSerializerOptions { TypeInfoResolver = resolver }; object value = new Model { Name = "value" };
        Exception? failure = success ? null : Assert.Throws<NotSupportedException>(() => S.Serialize(value, typeof(Model), options));
        string? original = success ? S.Serialize(value, typeof(Model), options) : null;
        var a = ModelInfo("a"); var b = ModelInfo("b");
        Parallel.For(0, 32, i => {
            var info = i % 2 == 0 ? a : b; string xml = S.Serialize(value, options, info);
            Assert.Equal(info.RootName.Name, System.Xml.Linq.XElement.Parse(xml).Name.LocalName); Assert.Equal("value", Assert.IsType<Model>(S.Deserialize(xml, options, info)).Name);
        });
        if (success) Assert.Equal(original, S.Serialize(value, typeof(Model), options));
        else Assert.Same(failure, Assert.Throws<NotSupportedException>(() => S.Serialize(value, typeof(Model), options)));
        Assert.Equal(1, resolver.Calls);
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

    private static XmlTypeInfo ModelInfo(string root, string ns = "") => new(typeof(Model), root, () => new Model(), [
        new XmlPropertyInfo("Name", typeof(string), o => ((Model)o).Name, (o,v) => ((Model)o).Name = (string?)v),
        new XmlPropertyInfo("Next", typeof(Model), o => ((Model)o).Next, (o,v) => ((Model)o).Next = (Model?)v),
        new XmlPropertyInfo("Other", typeof(Foreign), o => ((Model)o).Other, (o,v) => ((Model)o).Other = (Foreign?)v),
        new XmlPropertyInfo("Items", typeof(List<Model>), o => ((Model)o).Items, (o,v) => ((Model)o).Items = (List<Model>?)v),
        new XmlPropertyInfo("Map", typeof(Dictionary<string, Model>), o => ((Model)o).Map, (o,v) => ((Model)o).Map = (Dictionary<string, Model>?)v)], ns);
    private sealed class Resolver(Func<Type, XmlTypeInfo?> get) : IXmlTypeInfoResolver { private int calls; public int Calls => calls; public XmlTypeInfo? GetTypeInfo(Type type) { Interlocked.Increment(ref calls); return get(type); } }
    private sealed class IntConverter(XmlSerializerOptions expected) : XmlConverter<int>
    {
        public int Calls; public bool Reenter; public bool Consume = true;
        private void Check(XmlSerializerOptions options) { Assert.Same(expected, options); Calls++; if (Reenter) { var inner = new XmlTypeInfo(typeof(string), "inner", null, []); string xml = S.Serialize("nested", options, inner); Assert.Equal("<inner>nested</inner>", xml); Assert.Equal("nested", S.Deserialize(xml, options, inner)); } }
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) { Check(options); return Consume ? reader.ReadElementContentAsInt() - 5 : 0; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { Check(options); writer.WriteValue(value + 5); }
    }
    private sealed class NullableConverter(XmlSerializerOptions expected) : XmlConverter<int?>
    {
        public int Calls;
        public override int? Read(CoreXmlReader reader, XmlSerializerOptions options) { Assert.Same(expected, options); Calls++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int? value, XmlSerializerOptions options) { Assert.Same(expected, options); Calls++; writer.WriteValue(value ?? throw new InvalidOperationException("nil conversion")); }
    }
    private sealed class ModelConverter : XmlConverter<Model>
    {
        public override Model Read(CoreXmlReader reader, XmlSerializerOptions options) { Assert.Equal("derived", reader.ReadElementContentAsString()); return new Derived(); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Model value, XmlSerializerOptions options) => writer.WriteString(value is Derived ? "derived" : "base");
    }
    private class Model { public string? Name { get; set; } public Model? Next { get; set; } public Foreign? Other { get; set; } public List<Model>? Items { get; set; } public Dictionary<string, Model>? Map { get; set; } }
    private sealed class Derived : Model;
    private sealed class Foreign { public Model? Back { get; set; } }
}
