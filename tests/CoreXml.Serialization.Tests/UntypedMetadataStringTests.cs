using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using CoreXml;
using CoreXml.Internal.Reader;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using static CoreXml.Tests.OwnedReaderFailureAssertions;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class UntypedMetadataStringTests
{
    [Test]
    public void Non_generic_string_overloads_require_actual_options_and_nullable_value_result()
    {
        foreach (string name in new[] { nameof(S.Serialize), nameof(S.Deserialize) }) {
            Type first = string.Equals(name, nameof(S.Serialize), StringComparison.Ordinal) ? typeof(object) : typeof(string);
            var method = typeof(S).GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m =>
                !m.IsGenericMethod && string.Equals(m.Name, name, StringComparison.Ordinal) && m.GetParameters().Select(p => p.ParameterType).SequenceEqual(new[] { first, typeof(XmlSerializerOptions), typeof(XmlTypeInfo) })).ShouldHaveSingleItem();
            var nullable = new NullabilityInfoContext();
            method.ReturnType.ShouldBe(string.Equals(name, nameof(S.Serialize), StringComparison.Ordinal) ? typeof(string) : typeof(object));
            nullable.Create(method.ReturnParameter).ReadState.ShouldBe(string.Equals(name, nameof(S.Serialize), StringComparison.Ordinal) ? NullabilityState.NotNull : NullabilityState.Nullable);
            nullable.Create(method.GetParameters()[0]).ReadState.ShouldBe(string.Equals(name, nameof(S.Serialize), StringComparison.Ordinal) ? NullabilityState.Nullable : NullabilityState.NotNull);
            NUnit.Framework.Assert.That(method.GetParameters().Select(p => p.Name), Is.EqualTo(new[] { string.Equals(name, nameof(S.Serialize), StringComparison.Ordinal) ? "value" : "xml", "options", "typeInfo" }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
            method.GetParameters().ShouldAllMatch(p => p.IsOptional.ShouldBeFalse());
            method.GetParameters().Skip(1).ShouldAllMatch(p => nullable.Create(p).ReadState.ShouldBe(NullabilityState.NotNull));
            method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>().ShouldNotBeNull(); method.GetCustomAttribute<RequiresDynamicCodeAttribute>().ShouldNotBeNull();
        }
    }
    [TestCase(true,true)] [TestCase(true,false)] [TestCase(false,true)] [TestCase(false,false)]
    public void Null_guards_precede_preparation_and_callbacks(bool write, bool nullInfo)
    {
        int calls = 0; var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; return null; }) };
        var info = new XmlTypeInfo(typeof(Model), "m", () => { calls++; return new Model(); }, []);
        var error = ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => {
            if (write) S.Serialize(new Model(), nullInfo ? options : null!, nullInfo ? null! : info);
            else S.Deserialize("<m/>", nullInfo ? options : null!, nullInfo ? null! : info);
        });
        error.ParamName.ShouldBe(nullInfo ? "typeInfo" : "options"); options.IsReadOnly.ShouldBeFalse(); calls.ShouldBe(0);
    }

    [Test]
    public void Combined_nulls_and_invalid_roots_retain_argument_precedence()
    {
        var options = new XmlSerializerOptions(); XmlTypeInfo invalid = new(typeof(void), "bad", null, []);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Serialize(value: null, options: null!, typeInfo: (XmlTypeInfo)null!)).ParamName.ShouldBe("typeInfo");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize(xml: (string)null!, options: null!, typeInfo: invalid)).ParamName.ShouldBe("xml");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize("<badxml", options, (XmlTypeInfo)null!)).ParamName.ShouldBe("typeInfo");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize("<badxml", null!, invalid)).ParamName.ShouldBe("options");
        options.IsReadOnly.ShouldBeFalse();
    }
    [TestCase("void")] [TestCase("open")] [TestCase("parameter")] [TestCase("byref")] [TestCase("pointer")] [TestCase("byreflike")]
    public void Unrepresentable_root_types_cannot_bypass_validation_with_null_or_nil(string kind)
    {
        Type type = kind switch { "void" => typeof(void), "open" => typeof(List<>), "parameter" => typeof(List<>).GetGenericArguments()[0], "byref" => typeof(int).MakeByRefType(), "pointer" => typeof(int).MakePointerType(), _ => typeof(Span<int>) };
        int calls = 0; var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; return null; }) };
        options.Converters.Add(new IntConverter(options));
        var info = new XmlTypeInfo(type, "bad", () => { calls++; return new Model(); }, []);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(null, options, info)).Message.ShouldContain("XML metadata root",Shouldly.Case.Sensitive);
        foreach (string xml in new[] { "<badxml", "<bad xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>" })
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize(xml, options, info)).Message.ShouldContain("XML metadata root",Shouldly.Case.Sensitive);
        options.IsReadOnly.ShouldBeFalse(); calls.ShouldBe(0); ((IntConverter)options.Converters[0]).Calls.ShouldBe(0);
    }

    [Test]
    public void Root_type_and_definition_not_static_object_or_runtime_rediscovery_govern_recursion()
    {
        var foreign = new XmlTypeInfo(typeof(Foreign), "unused", () => new Foreign(), [new XmlPropertyInfo("Back", typeof(Model), o => ((Foreign)o).Back, (o,v) => ((Foreign)o).Back = (Model?)v)]);
        var resolver = new Resolver(t => t == typeof(Foreign) ? foreign : null); var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var info = ModelInfo("manual", "urn:meta"); object value = new Model { Name = "root", Next = new Model { Name = "nested" }, Other = new Foreign { Back = new Model { Name = "back" } }, Items = [new Model { Name = "list" }], Map = new(StringComparer.Ordinal) { ["k"] = new Model { Name = "dict" } } };
        string xml = S.Serialize(value, options, info); var tree = System.Xml.Linq.XElement.Parse(xml);
        ((tree.Name.NamespaceName, tree.Name.LocalName)).ShouldBe(("urn:meta", "manual"));
        tree.Element("Next")!.Element("Name")!.Value.ShouldBe("nested"); tree.Element("Other")!.Element("Back")!.Element("Name")!.Value.ShouldBe("back");
        var copy = S.Deserialize(xml, options, info).ShouldBeOfType<Model>(); copy.Items![0].Name.ShouldBe("list"); copy.Map!["k"].Name.ShouldBe("dict"); resolver.Calls.ShouldBe(1);
        var denied = new Resolver(_ => null); var missing = new XmlSerializerOptions { TypeInfoResolver = denied };
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(value, missing, info)); denied.Calls.ShouldBe(1);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<manual/>", options, info));
    }

    [Test]
    public void Runtime_value_compatibility_and_nullable_boxing_retain_dispatch()
    {
        var options = new XmlSerializerOptions(); var converter = new IntConverter(options); options.Converters.Add(converter);
        XmlTypeInfo wrong = new XmlTypeInfo<string>("wrong", null, []);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.Serialize(new Model(), options, wrong));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.Serialize("wrong", options, new XmlTypeInfo(typeof(int), "n", null, [])));
        converter.Calls.ShouldBe(0); options.IsReadOnly.ShouldBeTrue();
        var number = new XmlTypeInfo(typeof(int), "n", null, []);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize(null, new XmlSerializerOptions(), number));
        var nullable = new XmlTypeInfo(typeof(int?), "n", null, []);
        S.Serialize((object?)(int?)4, new XmlSerializerOptions(), nullable).ShouldBe("<n>4</n>"); S.Deserialize("<n>4</n>", new XmlSerializerOptions(), nullable).ShouldBe(4);
        foreach (var info in new[] { nullable, new XmlTypeInfo(typeof(string), "n", null, []) }) {
            string xml = S.Serialize(null, new XmlSerializerOptions(), info); xml.ShouldContain("nil=",Shouldly.Case.Sensitive); S.Deserialize(xml, new XmlSerializerOptions(), info).ShouldBeNull();
        }
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(new Derived(), new XmlSerializerOptions(), new XmlTypeInfo(typeof(Model), "m", null, [])));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(new Model(), new XmlSerializerOptions(), new XmlTypeInfo(typeof(object), "o", null, [])));
        var collection = new XmlTypeInfo(typeof(IEnumerable<int>), "items", () => throw new Exception("collection factory must not be used"), []);
        string list = S.Serialize(new List<int> { 2, 3 }, new XmlSerializerOptions(), collection);
        S.Deserialize(list, new XmlSerializerOptions(), collection).ShouldBeAssignableTo<IEnumerable<int>>().ShouldBe(new[] { 2, 3 });
    }

    [Test]
    public void Factories_getters_and_setters_retain_assignability_and_exception_identity()
    {
        S.Deserialize("<m/>", new XmlSerializerOptions(), new XmlTypeInfo(typeof(Model), "m", () => new Derived(), [])).ShouldBeOfType<Derived>();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize("<m/>", new XmlSerializerOptions(), new XmlTypeInfo(typeof(Model), "m", () => new Foreign(), [])));
        foreach (Func<object>? factory in new Func<object>?[] { null, () => null! })
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<m/>", new XmlSerializerOptions(), new XmlTypeInfo(typeof(Model), "m", factory, [])));
        var failure = new InvalidOperationException("user effect");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize("<m/>", new XmlSerializerOptions(), new XmlTypeInfo(typeof(Model), "m", () => throw failure, []))).ShouldBeSameAs(failure);
        var property = new XmlPropertyInfo("Name", typeof(string), _ => throw failure, (_,_) => throw failure);
        var info = new XmlTypeInfo(typeof(Model), "m", () => new Model(), [property]);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize(new Model(), new XmlSerializerOptions(), info)).ShouldBeSameAs(failure);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize("<m><Name>x</Name></m>", new XmlSerializerOptions(), info)).ShouldBeSameAs(failure);
    }

    [Test]
    public void Converters_keep_options_root_name_reentry_nil_and_consumption_rules()
    {
        var options = new XmlSerializerOptions(); var converter = new IntConverter(options) { Reenter = true }; options.Converters.Add(converter);
        var info = new XmlTypeInfo(typeof(int), "chosen", null, []);
        S.Serialize(3, options, info).ShouldBe("<chosen>8</chosen>"); S.Deserialize("<chosen>8</chosen>", options, info).ShouldBe(3); converter.Calls.ShouldBe(2);
        var incomplete = new XmlSerializerOptions(); incomplete.Converters.Add(new IntConverter(incomplete) { Consume = false });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<chosen>8</chosen>", incomplete, info));
        var nullableOptions = new XmlSerializerOptions(); var nullable = new NullableConverter(nullableOptions); nullableOptions.Converters.Add(nullable);
        var nil = new XmlTypeInfo(typeof(int?), "n", null, []); string xml = S.Serialize(null, nullableOptions, nil);
        S.Deserialize(xml, nullableOptions, nil).ShouldBeNull(); nullable.Calls.ShouldBe(0);
        S.Deserialize(S.Serialize((object)4, nullableOptions, nil), nullableOptions, nil).ShouldBe(4); nullable.Calls.ShouldBe(2);
        var objectOptions = new XmlSerializerOptions(); objectOptions.Converters.Add(new ModelConverter());
        var abstractRoot = new XmlTypeInfo(typeof(Model), "base", null, []);
        S.Serialize(new Derived(), objectOptions, abstractRoot).ShouldBe("<base>derived</base>"); S.Deserialize("<base>derived</base>", objectOptions, abstractRoot).ShouldBeOfType<Derived>();
    }
    [TestCase("<r><missing><deeper/></missing></r>",false,2,4096,1024,"depth")]
    [TestCase("<r>123456789</r>",false,64,8,1024,"MaxCharactersInDocument")]
    [TestCase("<!DOCTYPE r [<!ENTITY e '123456'>]><r>&e;</r>",true,64,4096,2,"MaxCharactersFromEntities")]
    [TestCase("<!DOCTYPE r [<!ENTITY e 'ok'>]><r>&e;</r>",false,64,4096,1024,"DTD")]
    [TestCase("<!DOCTYPE r SYSTEM 'urn:blocked'><r/>",true,64,4096,1024,"")]
    [TestCase("<!DOCTYPE r [<!ENTITY e SYSTEM 'urn:blocked'>]><r>&e;</r>",true,64,4096,1024,"")]
    public void Native_reader_policy_rejection_has_valid_relaxed_counterparts_without_external_permission(string xml, bool dtd, int depth, int document, int entities, string message)
    {
        var options = new XmlSerializerOptions { AllowDtd = dtd, MaxDepth = depth, MaxCharactersInDocument = document, MaxCharactersFromEntities = entities };
        var info = string.Equals(message, "depth", StringComparison.Ordinal) ? new XmlTypeInfo(typeof(Model), "r", () => new Model(), []) : new XmlTypeInfo(typeof(string), "r", null, []);
        var error = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml, options, info));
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
        if (string.Equals(message, "depth", StringComparison.Ordinal)) result.ShouldBeOfType<Model>();
        else result.ShouldBe(string.Equals(message, "MaxCharactersInDocument", StringComparison.Ordinal) ? "123456789" : string.Equals(message, "MaxCharactersFromEntities", StringComparison.Ordinal) ? "123456" : "ok");
    }

    [Test]
    public void Required_unknown_duplicate_malformed_trailing_and_decoded_string_rules_remain_active()
    {
        var info = new XmlTypeInfo(typeof(Model), "m", () => new Model(), [new XmlPropertyInfo("Name", typeof(string), o => ((Model)o).Name, (o,v) => ((Model)o).Name = (string?)v, isRequired: true)]);
        foreach (string xml in new[] { "<m/>", "<m><Name>a</Name><Name>b</Name></m>", "<m><Name>", "<wrong/>", "<m><Name>a</Name></m><m/>" })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml, new XmlSerializerOptions(), info));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<m><Name>a</Name><unknown/></m>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, info));
        S.Deserialize("<m><Name>ok</Name></m>", new XmlSerializerOptions(), info).ShouldBeOfType<Model>().Name.ShouldBe("ok");
        S.Deserialize("<?xml version='1.0' encoding='iso-8859-1'?><r>😀</r>", new XmlSerializerOptions(), new XmlTypeInfo(typeof(string), "r", null, [])).ShouldBe("😀");
    }
    [TestCase(false)] [TestCase(true)]
    public void Manual_operations_do_not_replace_cached_normal_success_or_failure(bool success)
    {
        var normal = ModelInfo("normal"); var resolver = new Resolver(_ => success ? normal : null); var options = new XmlSerializerOptions { TypeInfoResolver = resolver }; object value = new Model { Name = "value" };
        Exception? failure = success ? null : ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(value, typeof(Model), options));
        string? original = success ? S.Serialize(value, typeof(Model), options) : null;
        var a = ModelInfo("a"); var b = ModelInfo("b");
        Parallel.For(0, 32, i => {
            var info = i % 2 == 0 ? a : b; string xml = S.Serialize(value, options, info);
            System.Xml.Linq.XElement.Parse(xml).Name.LocalName.ShouldBe(info.RootName.Name); S.Deserialize(xml, options, info).ShouldBeOfType<Model>().Name.ShouldBe("value");
        });
        if (success) S.Serialize(value, typeof(Model), options).ShouldBe(original);
        else ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(value, typeof(Model), options)).ShouldBeSameAs(failure);
        resolver.Calls.ShouldBe(1);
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
        private void Check(XmlSerializerOptions options) { options.ShouldBeSameAs(expected); Calls++; if (Reenter) { var inner = new XmlTypeInfo(typeof(string), "inner", null, []); string xml = S.Serialize("nested", options, inner); xml.ShouldBe("<inner>nested</inner>"); S.Deserialize(xml, options, inner).ShouldBe("nested"); } }
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) { Check(options); return Consume ? reader.ReadElementContentAsInt() - 5 : 0; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { Check(options); writer.WriteValue(value + 5); }
    }
    private sealed class NullableConverter(XmlSerializerOptions expected) : XmlConverter<int?>
    {
        public int Calls;
        public override int? Read(CoreXmlReader reader, XmlSerializerOptions options) { options.ShouldBeSameAs(expected); Calls++; return reader.ReadElementContentAsInt(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int? value, XmlSerializerOptions options) { options.ShouldBeSameAs(expected); Calls++; writer.WriteValue(value ?? throw new InvalidOperationException("nil conversion")); }
    }
    private sealed class ModelConverter : XmlConverter<Model>
    {
        public override Model Read(CoreXmlReader reader, XmlSerializerOptions options) { reader.ReadElementContentAsString().ShouldBe("derived"); return new Derived(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, Model value, XmlSerializerOptions options) => writer.WriteString(value is Derived ? "derived" : "base");
    }
    private class Model { public string? Name { get; set; } public Model? Next { get; set; } public Foreign? Other { get; set; } public List<Model>? Items { get; set; } public Dictionary<string, Model>? Map { get; set; } }
    private sealed class Derived : Model;
    private sealed class Foreign { public Model? Back { get; set; } }
}
