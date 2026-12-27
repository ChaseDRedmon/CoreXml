using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using CoreXml;
using CoreXml.Internal.Reader;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static CoreXml.Tests.OwnedReaderFailureAssertions;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class RuntimeTypeCharSpanTests
{
    private const string Ruc = "Nested XML contracts may reflect over members removed by trimming.";
    private const string Rdc = "XML collection construction and nested contracts may require runtime code generation.";

    [Test]
    public void Public_signature_and_warnings_are_exact()
    {
        var method = typeof(S).GetMethod(nameof(S.Deserialize), BindingFlags.Public | BindingFlags.Static, null,
            [typeof(ReadOnlySpan<char>), typeof(Type), typeof(XmlSerializerOptions)], null)!;
        method.ShouldNotBeNull(); method.IsGenericMethod.ShouldBeFalse(); method.ReturnType.ShouldBe(typeof(object));
        var p = method.GetParameters(); NUnit.Framework.Assert.That(p.Select(x => x.Name), Is.EqualTo(new[] { "xml", "returnType", "options" }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
        p[0].IsOptional.ShouldBeFalse(); p[1].IsOptional.ShouldBeFalse(); p[2].IsOptional.ShouldBeTrue(); p[2].DefaultValue.ShouldBeNull();
        var n = new NullabilityInfoContext();
        n.Create(p[0]).ReadState.ShouldBe(NullabilityState.NotNull); n.Create(p[1]).ReadState.ShouldBe(NullabilityState.NotNull);
        n.Create(p[2]).ReadState.ShouldBe(NullabilityState.Nullable); n.Create(method.ReturnParameter).ReadState.ShouldBe(NullabilityState.Nullable);
        p[0].GetCustomAttribute<StringSyntaxAttribute>()!.Syntax.ShouldBe("Xml");
        method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message.ShouldBe(Ruc);
        method.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message.ShouldBe(Rdc);
    }

    [Test]
    public void Null_and_invalid_roots_precede_options_or_resolver_effects()
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => throw new Exception("resolver")) };
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize("<x/>".AsSpan(), (Type)null!, options)).ParamName.ShouldBe("returnType");
        options.IsReadOnly.ShouldBeFalse();
        foreach (Type type in InvalidTypes())
        {
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<x/>".AsSpan(), type, options)).Message.ShouldBe($"'{type}' cannot be used as an XML metadata root.");
            options.IsReadOnly.ShouldBeFalse();
        }
        S.Deserialize("<Int32>17</Int32>".AsSpan(), typeof(int)).ShouldBe(17);
        S.Deserialize("<Int32>17</Int32>".AsSpan(), typeof(int), (XmlSerializerOptions?)null).ShouldBe(17);
    }

    [Test]
    public void Empty_default_and_exact_slice_keep_input_unchanged()
    {
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(ReadOnlySpan<char>.Empty, typeof(int)));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(default(ReadOnlySpan<char>), typeof(int)));
        char[] chars = "noise<Int32>17</Int32>tail".ToCharArray(); char[] before = (char[])chars.Clone();
        S.Deserialize(chars.AsSpan(5, 17), typeof(int)).ShouldBe(17);
        chars.ShouldBe(before);
    }

    [Test]
    public void Resolver_mutation_after_copy_cannot_change_parser_input()
    {
        char[] chars = ("<r><v>17</v></r>" + new string(' ', 200_000)).ToCharArray();
        var info = new XmlTypeInfo(typeof(Model), "r", () => new Model(), [
            new XmlPropertyInfo("v", typeof(int), _ => throw new Exception("getter"), (o,v) => ((Model)o).Value = (int)v!)]);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { chars.AsSpan().Fill('x'); return info; }) };
        S.Deserialize(chars, typeof(Model), options).ShouldBeOfType<Model>().Value.ShouldBe(17);
        chars.ShouldAllMatch(c => c.ShouldBe('x'));
    }

    [Test]
    public void Decoded_text_matches_string_route_not_byte_encoding_detection()
    {
        foreach (string xml in new[] { "<String>Ω😀é</String>", "<?xml version='1.0' encoding='utf-16'?><String>Ω😀</String>", "<?xml version='1.0' encoding='iso-8859-1'?><String>é</String>" })
            S.Deserialize(xml.AsSpan(), typeof(string)).ShouldBe(S.Deserialize(xml, typeof(string)));
        S.Deserialize("<String>Ω😀&#xD;&#xA;</String>".AsSpan(), typeof(string)).ShouldBe("Ω😀\r\n");
        S.Deserialize("<String>a\r\nb\rc&#xD;d</String>".AsSpan(), typeof(string)).ShouldBe("a\nb\nc\rd");
        S.Deserialize("<String>&#xE9;&#x1F600;</String>".AsSpan(), typeof(string)).ShouldBe("é😀");
    }
    [TestCase("nul")][TestCase("high")][TestCase("low")][TestCase("fffe")][TestCase("control")]
    public void Invalid_xml_characters_and_surrogates_are_rejected(string kind)
    {
        string bad = kind switch { "nul" => "\0", "high" => "\ud800", "low" => "\udc00", "fffe" => "\ufffe", _ => "\u0001" };
        string xml = "<String>" + bad + "</String>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml, typeof(string)));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml.AsSpan(), typeof(string)));
    }

    [Test]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Native_security_depth_quota_and_root_rules_remain_active()
    {
        string dtd = "<!DOCTYPE String [<!ENTITY e 'ok'>]><String>&e;</String>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(dtd.AsSpan(), typeof(string)));
        S.Deserialize(dtd.AsSpan(), typeof(string), new XmlSerializerOptions { AllowDtd = true }).ShouldBe("ok");
        foreach (string external in new[] { "<!DOCTYPE String SYSTEM 'urn:blocked'><String>ok</String>", "<!DOCTYPE String [<!ENTITY e SYSTEM 'urn:blocked'>]><String>&e;</String>" })
            AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(external.AsSpan(), typeof(string), new XmlSerializerOptions { AllowDtd = true })), ParserErrorCode.ExternalResource, "External XML entities and DTDs are not permitted.");

        string document = "<String>123456789</String>";
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(document.AsSpan(), typeof(string), new XmlSerializerOptions { MaxCharactersInDocument = 8 })), ParserErrorCode.DocumentLimit, "XML document character limit exceeded.");
        S.Deserialize(document.AsSpan(), typeof(string), new XmlSerializerOptions()).ShouldBe("123456789");
        string entity = "<!DOCTYPE String [<!ENTITY e '123456789'>]><String>&e;</String>";
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(entity.AsSpan(), typeof(string), new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 })), ParserErrorCode.EntityLimit, "XML expanded entity character limit exceeded.");
        S.Deserialize(entity.AsSpan(), typeof(string), new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 9 }).ShouldBe("123456789");

        var depthInfo = new XmlTypeInfo(typeof(Model), "r", () => new Model(), []);
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<r><missing><deeper/></missing></r>".AsSpan(), typeof(Model),
            new XmlSerializerOptions { MaxDepth = 2, TypeInfoResolver = new Resolver(_ => depthInfo) })), ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.");
        S.Deserialize("<r><missing><deeper/></missing></r>".AsSpan(), typeof(Model),
            new XmlSerializerOptions { MaxDepth = 8, TypeInfoResolver = new Resolver(_ => depthInfo) }).ShouldBeOfType<Model>();
        var selected = new XmlTypeInfo(typeof(Model), "r", () => new Model(), [], "urn:selected");
        var supplied = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => selected) };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<r xmlns='wrong'/>".AsSpan(), typeof(Model), supplied)).Message.ShouldContain("Expected root '{urn:selected}r'.",Shouldly.Case.Sensitive);
    }
    [TestCase("scalar")][TestCase("nullable")][TestCase("nil")][TestCase("array")][TestCase("list")][TestCase("dictionary")]
    public void Existing_string_engine_shapes_round_trip(string kind)
    {
        (object? Value, Type Type) item = kind switch
        {
            "scalar" => (11, typeof(int)), "nullable" => (17, typeof(int?)), "nil" => (null, typeof(string)),
            "array" => (new[] { 11, 17 }, typeof(int[])), "list" => (new List<int> { 11, 17 }, typeof(IList<int>)),
            _ => (new Dictionary<string, int>(StringComparer.Ordinal) { ["Ω<&"] = 17 }, typeof(Dictionary<string, int>))
        };
        string xml = S.Serialize(item.Value, item.Type, new XmlSerializerOptions());
        object? result = S.Deserialize(xml.AsSpan(), item.Type, new XmlSerializerOptions());
        if (kind is "scalar" or "nullable") result.ShouldBe(item.Value);
        else if (string.Equals(kind, "nil", StringComparison.Ordinal)) result.ShouldBeNull();
        else if (string.Equals(kind, "dictionary", StringComparison.Ordinal)) result.ShouldBeOfType<Dictionary<string, int>>()["Ω<&"].ShouldBe(17);
        else result.ShouldBeAssignableTo<IEnumerable<int>>().ShouldBe(new[] { 11, 17 });
    }

    [Test]
    public void Actual_definition_options_cache_converter_and_read_only_parallel_use()
    {
        int queries = 0; var info = new XmlTypeInfo(typeof(Model), "r", () => new Model(), [
            new XmlPropertyInfo("v", typeof(int), _ => throw new Exception("getter"), (o,v) => ((Model)o).Value = (int)v!)]);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { Interlocked.Increment(ref queries); return info; }) };
        S.Deserialize("<r><v>17</v></r>".AsSpan(), typeof(Model), options).ShouldBeOfType<Model>().Value.ShouldBe(17);
        options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(info); queries.ShouldBe(1);
        S.Deserialize("<r><v>17</v></r>".AsSpan(), typeof(Model), options).ShouldBeOfType<Model>().Value.ShouldBe(17); queries.ShouldBe(1);
        var converter = new IntConverter(); var converted = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => throw new Exception("must not query")) }; converted.Converters.Add(converter);
        S.Deserialize("<Int32>17</Int32>".AsSpan(), typeof(int), converted).ShouldBe(17); converter.Reads.ShouldBe(1); converter.Writes.ShouldBe(0);
        Parallel.For(0, 8, _ => S.Deserialize("<Int32>17</Int32>".AsSpan(), typeof(int), converted).ShouldBe(17));
        converter.Reads.ShouldBe(9); converted.IsReadOnly.ShouldBeTrue();
    }

    [Test]
    public void Missing_and_wrong_contracts_and_converter_eof_follow_string_route()
    {
        var missing = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => null) };
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<r/>".AsSpan(), typeof(Model), missing)).ShouldBeOfType<NotSupportedException>();
        var wrong = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => new XmlTypeInfo(typeof(string), "wrong", null, [])) };
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize("<r/>".AsSpan(), typeof(Model), wrong)).Message.ShouldBe("Resolver returned metadata for a different type.");
        var converter = new IntConverter { Consume = false }; var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<Int32>17</Int32>".AsSpan(), typeof(int), options));
    }

    [Test]
    public void Selected_immutable_definition_and_complete_options_are_authoritative()
    {
        var model = new Model(); Func<object> factory = () => model;
        var property = new XmlPropertyInfo("v", typeof(int), _ => throw new Exception("read getter"), (o,v) => ((Model)o).Value = (int)v!, XmlMemberKind.Element, "urn:member", true);
        var properties = new[] { property }; var info = new XmlTypeInfo(typeof(Model), "r", factory, properties, "urn:selected");
        properties[0] = new XmlPropertyInfo("wrong", typeof(string), _ => null, null);
        var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow, TypeInfoResolver = new Resolver(_ => info) };
        info.CreateObject.ShouldBeSameAs(factory); info.Properties.ShouldHaveSingleItem().ShouldBeSameAs(property);
        S.Deserialize("<r xmlns='urn:selected'><V xmlns='urn:member'>17</V></r>".AsSpan(), typeof(Model), options).ShouldBeSameAs(model);
        model.Value.ShouldBe(17); options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(info);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<r xmlns='urn:selected'><V xmlns='wrong'>17</V></r>".AsSpan(), typeof(Model), options)).Message.ShouldContain("Unmapped XML member",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.MaxDepth = 17);
    }
    [TestCase("miss")][TestCase("wrong")][TestCase("fault")]
    public void Resolver_outcomes_are_cached_without_repair(string kind)
    {
        int calls = 0; var fault = new FormatException("resolver sentinel");
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; return kind switch {
            "miss" => null, "wrong" => new XmlTypeInfo(typeof(string), "wrong", null, []), _ => throw fault }; }) };
        Exception first = TestRecord.Exception(() => S.Deserialize("<r/>".AsSpan(), typeof(Model), options))!;
        Exception second = TestRecord.Exception(() => S.Deserialize("<r/>".AsSpan(), typeof(Model), options))!;
        first.ShouldNotBeNull(); second.ShouldBeSameAs(first); calls.ShouldBe(1); options.IsReadOnly.ShouldBeTrue();
        if (string.Equals(kind, "miss", StringComparison.Ordinal)) first.ShouldBeOfType<NotSupportedException>();
        else if (string.Equals(kind, "wrong", StringComparison.Ordinal)) first.ShouldBeOfType<InvalidOperationException>().Message.ShouldBe("Resolver returned metadata for a different type.");
        else first.ShouldBeSameAs(fault);
    }

    [Test]
    public void Unreached_child_contract_is_not_prevalidated_but_reached_child_fails()
    {
        var parent = new XmlTypeInfo(typeof(Model), "r", () => new Model(), [
            new XmlPropertyInfo("child", typeof(Child), _ => null, (_,_) => throw new Exception("unreached setter"))]);
        int misses = 0;
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(t => { if (t == typeof(Model)) return parent; misses++; return null; }) };
        S.Deserialize("<r/>".AsSpan(), typeof(Model), options).ShouldBeOfType<Model>(); misses.ShouldBe(0);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<r><child/></r>".AsSpan(), typeof(Model), options)); misses.ShouldBe(1);
    }
    [TestCase(false)][TestCase(true)]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Decoded_UTF16_character_quotas_keep_exact_units(bool entity)
    {
        string xml = entity ? "<!DOCTYPE String [<!ENTITY e '😀é'>]><String>&e;</String>" : "<String>😀é</String>";
        long exact = entity ? 3 : xml.Length;
        var restricted = new XmlSerializerOptions { AllowDtd = true }; var relaxed = new XmlSerializerOptions { AllowDtd = true };
        if (entity) { restricted.MaxCharactersFromEntities = exact - 1; relaxed.MaxCharactersFromEntities = exact; }
        else { restricted.MaxCharactersInDocument = exact - 1; relaxed.MaxCharactersInDocument = exact; }
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml.AsSpan(), typeof(string), restricted)), entity ? ParserErrorCode.EntityLimit : ParserErrorCode.DocumentLimit, entity ? "XML expanded entity character limit exceeded." : "XML document character limit exceeded.");
        S.Deserialize(xml.AsSpan(), typeof(string), relaxed).ShouldBe("😀é");
    }

    [Test]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Consuming_converter_preserves_actual_options_and_depth_limits()
    {
        const string xml = "<String><a><b>value</b></a></String>";
        foreach (int maxDepth in new[] { 2, 8 })
        {
            var converter = new StringConverter(); var options = new XmlSerializerOptions { MaxDepth = maxDepth, TypeInfoResolver = new Resolver(_ => throw new Exception("converter metadata query")) };
            options.Converters.Add(converter);
            if (maxDepth == 2) AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml.AsSpan(), typeof(string), options)), ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.");
            else S.Deserialize(xml.AsSpan(), typeof(string), options).ShouldBe("converted");
            converter.SeenOptions.ShouldBeSameAs(options); converter.Reads.ShouldBe(1); options.IsReadOnly.ShouldBeTrue();
        }
    }
    [TestCase("<r/>","Required member 'v' is missing.")]
    [TestCase("<r><v>11</v><v>17</v></r>","Duplicate member 'v'.")]
    [TestCase("<r><unknown/></r>","Unmapped XML member '{}unknown'.")]
    public void Binding_failures_preserve_prior_model_effects(string xml, string message)
    {
        int factories = 0, before = 0, after = 0;
        var info = new XmlTypeInfo(typeof(Model), "r", () => { factories++; return new Model(); }, [
            new XmlPropertyInfo("v", typeof(int), _ => null, (o,v) => ((Model)o).Value = (int)v!, XmlMemberKind.Element, "", true)
        ], "", null, null, _ => before++, _ => after++);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info), UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml.AsSpan(), typeof(Model), options)).Message.ShouldContain(message,Shouldly.Case.Sensitive);
        factories.ShouldBe(1); before.ShouldBe(1); after.ShouldBe(0); options.IsReadOnly.ShouldBeTrue();
    }
    [TestCase("<r/> <r/>")][TestCase("<r/> tail")][TestCase("<r/> <")]
    public void EOF_is_not_a_model_transaction(string suffix)
    {
        int factories = 0, before = 0, after = 0;
        var info = new XmlTypeInfo(typeof(Model), "r", () => { factories++; return new Model(); }, [], "", null, null, _ => before++, _ => after++);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info) };
        string xml = "<r/>" + new string(' ', 20_000) + suffix;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml.AsSpan(), typeof(Model), options));
        factories.ShouldBe(1); before.ShouldBe(1); after.ShouldBe(1); options.IsReadOnly.ShouldBeTrue();
    }

    private static IEnumerable<Type> InvalidTypes() => [typeof(void), typeof(List<>), typeof(List<>).GetGenericArguments()[0], typeof(int).MakeByRefType(), typeof(int).MakePointerType(), typeof(Span<int>), FunctionPointer()];
    private static Type FunctionPointer()
    {
        var compilation = CSharpCompilation.Create("CharSpanFunctionPointer", [CSharpSyntaxTree.ParseText("public unsafe class Holder { public delegate*<void> Value; }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        using var stream = new MemoryStream(); compilation.Emit(stream).Success.ShouldBeTrue();
        var type = Assembly.Load(stream.ToArray()).GetType("Holder")!.GetField("Value")!.FieldType;
        type.IsFunctionPointer.ShouldBeTrue(); return type;
    }
    private sealed class Model { public int Value; }
    private sealed class Child { }
    private sealed class Resolver(Func<Type, XmlTypeInfo?> get) : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type type) => get(type); }
    private sealed class IntConverter : XmlConverter<int>
    {
        public int Reads, Writes; public bool Consume = true;
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) { Interlocked.Increment(ref Reads); return Consume ? XmlConvert.ToInt32(reader.ReadElementContentAsString()) : 0; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { Interlocked.Increment(ref Writes); writer.WriteString(XmlConvert.ToString(value)); }
    }
    private sealed class StringConverter : XmlConverter<string>
    {
        public int Reads; public XmlSerializerOptions? SeenOptions;
        public override string Read(CoreXmlReader reader, XmlSerializerOptions options) { Reads++; SeenOptions = options; while (reader.Read()) { } return "converted"; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, string value, XmlSerializerOptions options) => throw new Exception("write must not run");
    }
}
