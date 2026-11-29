using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class RuntimeTypeCharSpanTests
{
    // Native resource diagnostics are retired; assert the owned normalized failure and actual parser cause.
    private static void AssertParserFailure(XmlProcessingException error, ParserErrorCode code, string rawMessage)
    {
        var failure = Assert.IsType<ParserFailure>(error.InnerException);
        Assert.Equal(code, failure.Code); Assert.Equal(rawMessage, failure.RawMessage);
        Assert.Contains(rawMessage, error.Message);
    }

    private const string Ruc = "Nested XML contracts may reflect over members removed by trimming.";
    private const string Rdc = "XML collection construction and nested contracts may require runtime code generation.";

    [Fact]
    public void Public_signature_and_warnings_are_exact()
    {
        var method = typeof(S).GetMethod(nameof(S.Deserialize), BindingFlags.Public | BindingFlags.Static, null,
            [typeof(ReadOnlySpan<char>), typeof(Type), typeof(XmlSerializerOptions)], null)!;
        Assert.NotNull(method); Assert.False(method.IsGenericMethod); Assert.Equal(typeof(object), method.ReturnType);
        var p = method.GetParameters(); Assert.Equal(new[] { "xml", "returnType", "options" }, p.Select(x => x.Name));
        Assert.False(p[0].IsOptional); Assert.False(p[1].IsOptional); Assert.True(p[2].IsOptional); Assert.Null(p[2].DefaultValue);
        var n = new NullabilityInfoContext();
        Assert.Equal(NullabilityState.NotNull, n.Create(p[0]).ReadState); Assert.Equal(NullabilityState.NotNull, n.Create(p[1]).ReadState);
        Assert.Equal(NullabilityState.Nullable, n.Create(p[2]).ReadState); Assert.Equal(NullabilityState.Nullable, n.Create(method.ReturnParameter).ReadState);
        Assert.Equal("Xml", p[0].GetCustomAttribute<StringSyntaxAttribute>()!.Syntax);
        Assert.Equal(Ruc, method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message);
        Assert.Equal(Rdc, method.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message);
    }

    [Fact]
    public void Null_and_invalid_roots_precede_options_or_resolver_effects()
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => throw new Exception("resolver")) };
        Assert.Equal("returnType", Assert.Throws<ArgumentNullException>(() => S.Deserialize("<x/>".AsSpan(), (Type)null!, options)).ParamName);
        Assert.False(options.IsReadOnly);
        foreach (Type type in InvalidTypes())
        {
            Assert.Equal($"'{type}' cannot be used as an XML metadata root.", Assert.Throws<NotSupportedException>(() => S.Deserialize("<x/>".AsSpan(), type, options)).Message);
            Assert.False(options.IsReadOnly);
        }
        Assert.Equal(17, S.Deserialize("<Int32>17</Int32>".AsSpan(), typeof(int)));
        Assert.Equal(17, S.Deserialize("<Int32>17</Int32>".AsSpan(), typeof(int), (XmlSerializerOptions?)null));
    }

    [Fact]
    public void Empty_default_and_exact_slice_keep_input_unchanged()
    {
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(ReadOnlySpan<char>.Empty, typeof(int)));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(default(ReadOnlySpan<char>), typeof(int)));
        char[] chars = "noise<Int32>17</Int32>tail".ToCharArray(); char[] before = (char[])chars.Clone();
        Assert.Equal(17, S.Deserialize(chars.AsSpan(5, 17), typeof(int)));
        Assert.Equal(before, chars);
    }

    [Fact]
    public void Resolver_mutation_after_copy_cannot_change_parser_input()
    {
        char[] chars = ("<r><v>17</v></r>" + new string(' ', 200_000)).ToCharArray();
        var info = new XmlTypeInfo(typeof(Model), "r", () => new Model(), [
            new XmlPropertyInfo("v", typeof(int), _ => throw new Exception("getter"), (o,v) => ((Model)o).Value = (int)v!)]);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { chars.AsSpan().Fill('x'); return info; }) };
        Assert.Equal(17, Assert.IsType<Model>(S.Deserialize(chars, typeof(Model), options)).Value);
        Assert.All(chars, c => Assert.Equal('x', c));
    }

    [Fact]
    public void Decoded_text_matches_string_route_not_byte_encoding_detection()
    {
        foreach (string xml in new[] { "<String>Ω😀é</String>", "<?xml version='1.0' encoding='utf-16'?><String>Ω😀</String>", "<?xml version='1.0' encoding='iso-8859-1'?><String>é</String>" })
            Assert.Equal(S.Deserialize(xml, typeof(string)), S.Deserialize(xml.AsSpan(), typeof(string)));
        Assert.Equal("Ω😀\r\n", S.Deserialize("<String>Ω😀&#xD;&#xA;</String>".AsSpan(), typeof(string)));
        Assert.Equal("a\nb\nc\rd", S.Deserialize("<String>a\r\nb\rc&#xD;d</String>".AsSpan(), typeof(string)));
        Assert.Equal("é😀", S.Deserialize("<String>&#xE9;&#x1F600;</String>".AsSpan(), typeof(string)));
    }

    [Theory]
    [InlineData("nul")][InlineData("high")][InlineData("low")][InlineData("fffe")][InlineData("control")]
    public void Invalid_xml_characters_and_surrogates_are_rejected(string kind)
    {
        string bad = kind switch { "nul" => "\0", "high" => "\ud800", "low" => "\udc00", "fffe" => "\ufffe", _ => "\u0001" };
        string xml = "<String>" + bad + "</String>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml, typeof(string)));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml.AsSpan(), typeof(string)));
    }

    [Fact]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Native_security_depth_quota_and_root_rules_remain_active()
    {
        string dtd = "<!DOCTYPE String [<!ENTITY e 'ok'>]><String>&e;</String>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(dtd.AsSpan(), typeof(string)));
        Assert.Equal("ok", S.Deserialize(dtd.AsSpan(), typeof(string), new XmlSerializerOptions { AllowDtd = true }));
        foreach (string external in new[] { "<!DOCTYPE String SYSTEM 'urn:blocked'><String>ok</String>", "<!DOCTYPE String [<!ENTITY e SYSTEM 'urn:blocked'>]><String>&e;</String>" })
            AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(external.AsSpan(), typeof(string), new XmlSerializerOptions { AllowDtd = true })), ParserErrorCode.ExternalResource, "External XML entities and DTDs are not permitted.");

        string document = "<String>123456789</String>";
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(document.AsSpan(), typeof(string), new XmlSerializerOptions { MaxCharactersInDocument = 8 })), ParserErrorCode.DocumentLimit, "XML document character limit exceeded.");
        Assert.Equal("123456789", S.Deserialize(document.AsSpan(), typeof(string), new XmlSerializerOptions()));
        string entity = "<!DOCTYPE String [<!ENTITY e '123456789'>]><String>&e;</String>";
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(entity.AsSpan(), typeof(string), new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 })), ParserErrorCode.EntityLimit, "XML expanded entity character limit exceeded.");
        Assert.Equal("123456789", S.Deserialize(entity.AsSpan(), typeof(string), new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 9 }));

        var depthInfo = new XmlTypeInfo(typeof(Model), "r", () => new Model(), []);
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize("<r><missing><deeper/></missing></r>".AsSpan(), typeof(Model),
            new XmlSerializerOptions { MaxDepth = 2, TypeInfoResolver = new Resolver(_ => depthInfo) })), ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.");
        Assert.IsType<Model>(S.Deserialize("<r><missing><deeper/></missing></r>".AsSpan(), typeof(Model),
            new XmlSerializerOptions { MaxDepth = 8, TypeInfoResolver = new Resolver(_ => depthInfo) }));
        var selected = new XmlTypeInfo(typeof(Model), "r", () => new Model(), [], "urn:selected");
        var supplied = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => selected) };
        Assert.Contains("Expected root '{urn:selected}r'.", Assert.Throws<XmlProcessingException>(() => S.Deserialize("<r xmlns='wrong'/>".AsSpan(), typeof(Model), supplied)).Message);
    }

    [Theory]
    [InlineData("scalar")][InlineData("nullable")][InlineData("nil")][InlineData("array")][InlineData("list")][InlineData("dictionary")]
    public void Existing_string_engine_shapes_round_trip(string kind)
    {
        (object? Value, Type Type) item = kind switch
        {
            "scalar" => (11, typeof(int)), "nullable" => (17, typeof(int?)), "nil" => (null, typeof(string)),
            "array" => (new[] { 11, 17 }, typeof(int[])), "list" => (new List<int> { 11, 17 }, typeof(IList<int>)),
            _ => (new Dictionary<string, int> { ["Ω<&"] = 17 }, typeof(Dictionary<string, int>))
        };
        string xml = S.Serialize(item.Value, item.Type, new XmlSerializerOptions());
        object? result = S.Deserialize(xml.AsSpan(), item.Type, new XmlSerializerOptions());
        if (kind is "scalar" or "nullable") Assert.Equal(item.Value, result);
        else if (kind == "nil") Assert.Null(result);
        else if (kind == "dictionary") Assert.Equal(17, Assert.IsType<Dictionary<string, int>>(result)["Ω<&"]);
        else Assert.Equal(new[] { 11, 17 }, Assert.IsAssignableFrom<IEnumerable<int>>(result));
    }

    [Fact]
    public void Actual_definition_options_cache_converter_and_read_only_parallel_use()
    {
        int queries = 0; var info = new XmlTypeInfo(typeof(Model), "r", () => new Model(), [
            new XmlPropertyInfo("v", typeof(int), _ => throw new Exception("getter"), (o,v) => ((Model)o).Value = (int)v!)]);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { Interlocked.Increment(ref queries); return info; }) };
        Assert.Equal(17, Assert.IsType<Model>(S.Deserialize("<r><v>17</v></r>".AsSpan(), typeof(Model), options)).Value);
        Assert.Same(info, options.GetTypeInfo(typeof(Model))); Assert.Equal(1, queries);
        Assert.Equal(17, Assert.IsType<Model>(S.Deserialize("<r><v>17</v></r>".AsSpan(), typeof(Model), options)).Value); Assert.Equal(1, queries);
        var converter = new IntConverter(); var converted = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => throw new Exception("must not query")) }; converted.Converters.Add(converter);
        Assert.Equal(17, S.Deserialize("<Int32>17</Int32>".AsSpan(), typeof(int), converted)); Assert.Equal(1, converter.Reads); Assert.Equal(0, converter.Writes);
        Parallel.For(0, 8, _ => Assert.Equal(17, S.Deserialize("<Int32>17</Int32>".AsSpan(), typeof(int), converted)));
        Assert.Equal(9, converter.Reads); Assert.True(converted.IsReadOnly);
    }

    [Fact]
    public void Missing_and_wrong_contracts_and_converter_eof_follow_string_route()
    {
        var missing = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => null) };
        Assert.IsType<NotSupportedException>(Assert.Throws<NotSupportedException>(() => S.Deserialize("<r/>".AsSpan(), typeof(Model), missing)));
        var wrong = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => new XmlTypeInfo(typeof(string), "wrong", null, [])) };
        Assert.Equal("Resolver returned metadata for a different type.", Assert.Throws<InvalidOperationException>(() => S.Deserialize("<r/>".AsSpan(), typeof(Model), wrong)).Message);
        var converter = new IntConverter { Consume = false }; var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize("<Int32>17</Int32>".AsSpan(), typeof(int), options));
    }

    [Fact]
    public void Selected_immutable_definition_and_complete_options_are_authoritative()
    {
        var model = new Model(); Func<object> factory = () => model;
        var property = new XmlPropertyInfo("v", typeof(int), _ => throw new Exception("read getter"), (o,v) => ((Model)o).Value = (int)v!, XmlMemberKind.Element, "urn:member", true);
        var properties = new[] { property }; var info = new XmlTypeInfo(typeof(Model), "r", factory, properties, "urn:selected");
        properties[0] = new XmlPropertyInfo("wrong", typeof(string), _ => null, null);
        var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow, TypeInfoResolver = new Resolver(_ => info) };
        Assert.Same(factory, info.CreateObject); Assert.Same(property, Assert.Single(info.Properties));
        Assert.Same(model, S.Deserialize("<r xmlns='urn:selected'><V xmlns='urn:member'>17</V></r>".AsSpan(), typeof(Model), options));
        Assert.Equal(17, model.Value); Assert.Same(info, options.GetTypeInfo(typeof(Model)));
        Assert.Contains("Unmapped XML member", Assert.Throws<XmlProcessingException>(() => S.Deserialize("<r xmlns='urn:selected'><V xmlns='wrong'>17</V></r>".AsSpan(), typeof(Model), options)).Message);
        Assert.Throws<InvalidOperationException>(() => options.MaxDepth = 17);
    }

    [Theory]
    [InlineData("miss")][InlineData("wrong")][InlineData("fault")]
    public void Resolver_outcomes_are_cached_without_repair(string kind)
    {
        int calls = 0; var fault = new FormatException("resolver sentinel");
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; return kind switch {
            "miss" => null, "wrong" => new XmlTypeInfo(typeof(string), "wrong", null, []), _ => throw fault }; }) };
        Exception first = Xunit.Record.Exception(() => S.Deserialize("<r/>".AsSpan(), typeof(Model), options))!;
        Exception second = Xunit.Record.Exception(() => S.Deserialize("<r/>".AsSpan(), typeof(Model), options))!;
        Assert.NotNull(first); Assert.Same(first, second); Assert.Equal(1, calls); Assert.True(options.IsReadOnly);
        if (kind == "miss") Assert.IsType<NotSupportedException>(first);
        else if (kind == "wrong") Assert.Equal("Resolver returned metadata for a different type.", Assert.IsType<InvalidOperationException>(first).Message);
        else Assert.Same(fault, first);
    }

    [Fact]
    public void Unreached_child_contract_is_not_prevalidated_but_reached_child_fails()
    {
        var parent = new XmlTypeInfo(typeof(Model), "r", () => new Model(), [
            new XmlPropertyInfo("child", typeof(Child), _ => null, (_,_) => throw new Exception("unreached setter"))]);
        int misses = 0;
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(t => { if (t == typeof(Model)) return parent; misses++; return null; }) };
        Assert.IsType<Model>(S.Deserialize("<r/>".AsSpan(), typeof(Model), options)); Assert.Equal(0, misses);
        Assert.Throws<NotSupportedException>(() => S.Deserialize("<r><child/></r>".AsSpan(), typeof(Model), options)); Assert.Equal(1, misses);
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Decoded_UTF16_character_quotas_keep_exact_units(bool entity)
    {
        string xml = entity ? "<!DOCTYPE String [<!ENTITY e '😀é'>]><String>&e;</String>" : "<String>😀é</String>";
        long exact = entity ? 3 : xml.Length;
        var restricted = new XmlSerializerOptions { AllowDtd = true }; var relaxed = new XmlSerializerOptions { AllowDtd = true };
        if (entity) { restricted.MaxCharactersFromEntities = exact - 1; relaxed.MaxCharactersFromEntities = exact; }
        else { restricted.MaxCharactersInDocument = exact - 1; relaxed.MaxCharactersInDocument = exact; }
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml.AsSpan(), typeof(string), restricted)), entity ? ParserErrorCode.EntityLimit : ParserErrorCode.DocumentLimit, entity ? "XML expanded entity character limit exceeded." : "XML document character limit exceeded.");
        Assert.Equal("😀é", S.Deserialize(xml.AsSpan(), typeof(string), relaxed));
    }

    [Fact]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Consuming_converter_preserves_actual_options_and_depth_limits()
    {
        const string xml = "<String><a><b>value</b></a></String>";
        foreach (int maxDepth in new[] { 2, 8 })
        {
            var converter = new StringConverter(); var options = new XmlSerializerOptions { MaxDepth = maxDepth, TypeInfoResolver = new Resolver(_ => throw new Exception("converter metadata query")) };
            options.Converters.Add(converter);
            if (maxDepth == 2) AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml.AsSpan(), typeof(string), options)), ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.");
            else Assert.Equal("converted", S.Deserialize(xml.AsSpan(), typeof(string), options));
            Assert.Same(options, converter.SeenOptions); Assert.Equal(1, converter.Reads); Assert.True(options.IsReadOnly);
        }
    }

    [Theory]
    [InlineData("<r/>", "Required member 'v' is missing.")]
    [InlineData("<r><v>11</v><v>17</v></r>", "Duplicate member 'v'.")]
    [InlineData("<r><unknown/></r>", "Unmapped XML member '{}unknown'.")]
    public void Binding_failures_preserve_prior_model_effects(string xml, string message)
    {
        int factories = 0, before = 0, after = 0;
        var info = new XmlTypeInfo(typeof(Model), "r", () => { factories++; return new Model(); }, [
            new XmlPropertyInfo("v", typeof(int), _ => null, (o,v) => ((Model)o).Value = (int)v!, XmlMemberKind.Element, "", true)
        ], "", null, null, _ => before++, _ => after++);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info), UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        Assert.Contains(message, Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml.AsSpan(), typeof(Model), options)).Message);
        Assert.Equal(1, factories); Assert.Equal(1, before); Assert.Equal(0, after); Assert.True(options.IsReadOnly);
    }

    [Theory]
    [InlineData("<r/> <r/>")][InlineData("<r/> tail")][InlineData("<r/> <")]
    public void EOF_is_not_a_model_transaction(string suffix)
    {
        int factories = 0, before = 0, after = 0;
        var info = new XmlTypeInfo(typeof(Model), "r", () => { factories++; return new Model(); }, [], "", null, null, _ => before++, _ => after++);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info) };
        string xml = "<r/>" + new string(' ', 20_000) + suffix;
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml.AsSpan(), typeof(Model), options));
        Assert.Equal(1, factories); Assert.Equal(1, before); Assert.Equal(1, after); Assert.True(options.IsReadOnly);
    }

    private static IEnumerable<Type> InvalidTypes() => [typeof(void), typeof(List<>), typeof(List<>).GetGenericArguments()[0], typeof(int).MakeByRefType(), typeof(int).MakePointerType(), typeof(Span<int>), FunctionPointer()];
    private static Type FunctionPointer()
    {
        var compilation = CSharpCompilation.Create("CharSpanFunctionPointer", [CSharpSyntaxTree.ParseText("public unsafe class Holder { public delegate*<void> Value; }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        using var stream = new MemoryStream(); Assert.True(compilation.Emit(stream).Success);
        var type = Assembly.Load(stream.ToArray()).GetType("Holder")!.GetField("Value")!.FieldType;
        Assert.True(type.IsFunctionPointer); return type;
    }
    private sealed class Model { public int Value; }
    private sealed class Child { }
    private sealed class Resolver(Func<Type, XmlTypeInfo?> get) : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type type) => get(type); }
    private sealed class IntConverter : XmlConverter<int>
    {
        public int Reads, Writes; public bool Consume = true;
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) { Interlocked.Increment(ref Reads); return Consume ? XmlConvert.ToInt32(reader.ReadElementContentAsString()) : 0; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { Interlocked.Increment(ref Writes); writer.WriteString(XmlConvert.ToString(value)); }
    }
    private sealed class StringConverter : XmlConverter<string>
    {
        public int Reads; public XmlSerializerOptions? SeenOptions;
        public override string Read(CoreXmlReader reader, XmlSerializerOptions options) { Reads++; SeenOptions = options; while (reader.Read()) { } return "converted"; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, string value, XmlSerializerOptions options) => throw new Exception("write must not run");
    }
}
