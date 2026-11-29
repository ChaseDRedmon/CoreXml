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

public sealed class RuntimeTypeContextCharSpanTests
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
    public void Signature_annotations_and_validation_order_are_exact()
    {
        var method = typeof(S).GetMethod(nameof(S.Deserialize), BindingFlags.Public | BindingFlags.Static, null,
            [typeof(ReadOnlySpan<char>), typeof(Type), typeof(XmlSerializerContext)], null)!;
        Assert.NotNull(method); Assert.False(method.IsGenericMethod); Assert.Equal(typeof(object), method.ReturnType);
        var p = method.GetParameters(); Assert.Equal(new[] { "xml", "returnType", "context" }, p.Select(x => x.Name));
        Assert.All(p, x => { Assert.False(x.IsOptional); Assert.False(x.HasDefaultValue); });
        Assert.Equal("Xml", p[0].GetCustomAttribute<StringSyntaxAttribute>()!.Syntax);
        var n = new NullabilityInfoContext();
        Assert.All(p, x => Assert.Equal(NullabilityState.NotNull, n.Create(x).ReadState));
        Assert.Equal(NullabilityState.Nullable, n.Create(method.ReturnParameter).ReadState);
        Assert.Equal(Ruc, method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message);
        Assert.Equal(Rdc, method.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message);
        var context = new Context(factory: () => throw new Exception("must not run"));
        Assert.Equal("returnType", Assert.Throws<ArgumentNullException>(() => S.Deserialize("<x/>".AsSpan(), (Type)null!, (XmlSerializerContext)null!)).ParamName);
        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => S.Deserialize("<x/>".AsSpan(), typeof(void), (XmlSerializerContext)null!)).ParamName);
        foreach (Type type in InvalidTypes())
            Assert.Equal($"\'{type}\' cannot be used as an XML metadata root.", Assert.Throws<NotSupportedException>(() => S.Deserialize("<x/>".AsSpan(), type, context)).Message);
        Assert.Equal(0, context.FactoryCalls + context.Queries); Assert.False(context.OptionsCreated);
    }

    [Fact]
    public void Empty_default_slice_and_decoded_characters_use_string_engine()
    {
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(ReadOnlySpan<char>.Empty, typeof(string), new Context()));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(default(ReadOnlySpan<char>), typeof(string), new Context()));
        char[] input = "noise<String>Ω😀é</String>tail".ToCharArray(), before = (char[])input.Clone();
        Assert.Equal("Ω😀é", S.Deserialize(input.AsSpan(5, 21), typeof(string), new Context()));
        Assert.Equal(before, input);
        foreach (string xml in new[] { "<String>Ω😀é</String>", "<?xml version='1.0' encoding='utf-16'?><String>Ω😀</String>", "<String>a\r\nb\rc&#xD;d</String>" })
            Assert.Equal(S.Deserialize(xml, typeof(string)), S.Deserialize(xml.AsSpan(), typeof(string), new Context()));
        Assert.Equal("\r\n", S.Deserialize("<String>&#xD;&#xA;</String>".AsSpan(), typeof(string), new Context()));
        foreach (string bad in new[] { "\0", "\ud800", "\udc00", "\ufffe", "\u0001" })
            Assert.Throws<XmlProcessingException>(() => S.Deserialize(("<String>" + bad + "</String>").AsSpan(), typeof(string), new Context()));
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public void Options_factory_precedes_copy_but_later_mutations_do_not_change_owned_input(bool mutateInResolver)
    {
        char[] source = ("<r><v>11</v></r>" + new string(' ', 200_000)).ToCharArray();
        var info = new XmlTypeInfo(typeof(Model), "r", () => { if (!mutateInResolver) source.AsSpan().Fill('x'); return new Model(); },
            [new XmlPropertyInfo("v", typeof(int), _ => null, (o,v) => ((Model)o).Value = (int)v!)]);
        var context = new Context(factory: () => { source[6] = '1'; source[7] = '7'; return new XmlSerializerOptions(); },
            resolver: _ => { if (mutateInResolver) source.AsSpan().Fill('x'); return info; });
        Assert.Equal(17, Assert.IsType<Model>(S.Deserialize(source, typeof(Model), context)).Value);
        Assert.All(source, c => Assert.Equal('x', c));
        Assert.Equal(1, context.FactoryCalls); Assert.Equal(1, context.Queries);
    }

    [Fact]
    public void Supplied_options_are_exact_frozen_authority_and_lazy_factory_fault_is_cached()
    {
        var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = false };
        var supplied = new Context(options, factory: () => throw new Exception("bypassed"));
        Assert.Equal(17, S.Deserialize("<Int32>17</Int32>".AsSpan(), typeof(int), supplied));
        Assert.Same(options, supplied.Options); Assert.Same(supplied, options.TypeInfoResolver);
        Assert.True(options.IsReadOnly); Assert.False(options.PropertyNameCaseInsensitive); Assert.Equal(0, supplied.FactoryCalls);
        int calls = 0; var fault = new InvalidOperationException("factory");
        var failing = new Context(factory: () => { calls++; throw fault; });
        for (int i = 0; i < 2; i++) Assert.Same(fault, Assert.Throws<InvalidOperationException>(() => S.Deserialize("<Int32>1</Int32>".AsSpan(), typeof(int), failing)));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Immutable_metadata_and_resolver_outcomes_are_cached_without_fallback()
    {
        var model = new Model(); Func<object> create = () => model;
        var property = new XmlPropertyInfo("v", typeof(int), _ => null, (o,v) => ((Model)o).Value = (int)v!);
        var members = new[] { property };
        var info = new XmlTypeInfo(typeof(Model), "r", create, members); members[0] = new XmlPropertyInfo("other", typeof(string), _ => null, null);
        var context = new Context(resolver: _ => info);
        Assert.Same(model, S.Deserialize("<r><v>17</v></r>".AsSpan(), typeof(Model), context));
        Assert.Same(create, info.CreateObject); Assert.Same(property, Assert.Single(info.Properties));
        Assert.Equal(17, model.Value);
        Assert.Same(model, S.Deserialize("<r><v>11</v></r>".AsSpan(), typeof(Model), context)); Assert.Equal(11, model.Value);
        Assert.Same(info, context.Options.GetTypeInfo(typeof(Model))); Assert.Equal(1, context.Queries);
        foreach (string kind in new[] { "miss", "wrong", "fault" })
        {
            int count = 0; var fault = new FormatException("sentinel");
            var failed = new Context(resolver: _ => { count++; return kind switch { "miss" => null, "wrong" => new XmlTypeInfo(typeof(string), "wrong", null, []), _ => throw fault }; });
            Exception first = Xunit.Record.Exception(() => S.Deserialize("<r/>".AsSpan(), typeof(Model), failed))!;
            Exception again = Xunit.Record.Exception(() => failed.Options.GetTypeInfo(typeof(Model)))!;
            Assert.NotNull(first); Assert.Same(first, again); Assert.Equal(1, count);
            if (kind == "miss") Assert.IsType<NotSupportedException>(first);
            else if (kind == "wrong") Assert.Equal("Resolver returned metadata for a different type.", Assert.IsType<InvalidOperationException>(first).Message);
            else Assert.Same(fault, first);
        }
    }

    [Fact]
    public void Selected_definitions_and_cached_contracts_do_not_cross_context_options()
    {
        Func<object> firstFactory = () => new Model(), secondFactory = () => new Model();
        var property = new XmlPropertyInfo("v", typeof(int), _ => null, (o,v) => ((Model)o).Value = (int)v!);
        var first = new XmlTypeInfo(typeof(Model), "first", firstFactory, [property]);
        var second = new XmlTypeInfo(typeof(Model), "second", secondFactory, [property]);
        var a = new Context(resolver: _ => first); var b = new Context(resolver: _ => second);
        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(11, Assert.IsType<Model>(S.Deserialize("<first><v>11</v></first>".AsSpan(), typeof(Model), a)).Value);
            Assert.Equal(17, Assert.IsType<Model>(S.Deserialize("<second><v>17</v></second>".AsSpan(), typeof(Model), b)).Value);
        }
        Assert.Same(first, a.Options.GetTypeInfo(typeof(Model))); Assert.Same(second, b.Options.GetTypeInfo(typeof(Model)));
        Assert.Same(firstFactory, first.CreateObject); Assert.Same(secondFactory, second.CreateObject);
        Assert.Equal(1, a.Queries); Assert.Equal(1, b.Queries); Assert.NotSame(a.Options, b.Options);
    }

    [Fact]
    public void Converter_preempts_metadata_and_receives_actual_options_and_enforces_consumption()
    {
        var converter = new IntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var context = new Context(options, resolver: _ => throw new Exception("no metadata lookup"));
        Assert.Equal(17, S.Deserialize("<Int32>17</Int32>".AsSpan(), typeof(int), context));
        Assert.Same(options, converter.Seen); Assert.Equal(1, converter.Reads); Assert.Equal(0, converter.Writes); Assert.Equal(0, context.Queries);
        var partial = new IntConverter { Consume = false }; var badOptions = new XmlSerializerOptions(); badOptions.Converters.Add(partial);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize("<Int32>17</Int32>".AsSpan(), typeof(int), new Context(badOptions)));
    }

    [Fact]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Dtd_and_character_quotas_retain_native_policy_and_utf16_units()
    {
        string dtd = "<!DOCTYPE String [<!ENTITY e 'ok'>]><String>&e;</String>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(dtd.AsSpan(), typeof(string), new Context()));
        Assert.Equal("ok", S.Deserialize(dtd.AsSpan(), typeof(string), new Context(new XmlSerializerOptions { AllowDtd = true })));
        foreach (string external in new[] { "<!DOCTYPE String SYSTEM 'urn:blocked'><String>x</String>", "<!DOCTYPE String [<!ENTITY e SYSTEM 'urn:blocked'>]><String>&e;</String>" })
            AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(external.AsSpan(), typeof(string), new Context(new XmlSerializerOptions { AllowDtd = true }))), ParserErrorCode.ExternalResource, "External XML entities and DTDs are not permitted.");
        const string xml = "<String>😀é</String>";
        var tight = new XmlSerializerOptions { MaxCharactersInDocument = xml.Length - 1 };
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml.AsSpan(), typeof(string), new Context(tight))), ParserErrorCode.DocumentLimit, "XML document character limit exceeded.");
        Assert.Equal("😀é", S.Deserialize(xml.AsSpan(), typeof(string), new Context(new XmlSerializerOptions { MaxCharactersInDocument = xml.Length })));
        string entity = "<!DOCTYPE String [<!ENTITY e '😀é'>]><String>&e;</String>";
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(entity.AsSpan(), typeof(string), new Context(new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }))), ParserErrorCode.EntityLimit, "XML expanded entity character limit exceeded.");
        Assert.Equal("😀é", S.Deserialize(entity.AsSpan(), typeof(string), new Context(new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 3 })));
    }

    [Fact]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Reached_metadata_binding_depth_and_late_eof_keep_native_effects()
    {
        int factories = 0, before = 0, after = 0;
        var info = new XmlTypeInfo(typeof(Model), "r", () => { factories++; return new Model(); }, [], "", null, null, _ => before++, _ => after++);
        var context = new Context(resolver: _ => info);
        Assert.IsType<Model>(S.Deserialize("<r/>".AsSpan(), typeof(Model), context));
        Assert.Equal(1, factories); Assert.Equal(1, before); Assert.Equal(1, after);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(("<r/>" + new string(' ', 200_000) + "<broken").AsSpan(), typeof(Model), context));
        Assert.Equal(2, factories); Assert.Equal(2, before); Assert.Equal(2, after);
        var depth = new Context(new XmlSerializerOptions { MaxDepth = 2 }, _ => info);
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize("<r><missing><deeper/></missing></r>".AsSpan(), typeof(Model), depth)), ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.");
        Assert.IsType<Model>(S.Deserialize("<r><missing><deeper/></missing></r>".AsSpan(), typeof(Model), new Context(new XmlSerializerOptions { MaxDepth = 8 }, _ => info)));
        var selected = new XmlTypeInfo(typeof(Model), "r", () => new Model(), [], "urn:selected");
        Assert.Contains("Expected root '{urn:selected}r'.", Assert.Throws<XmlProcessingException>(() => S.Deserialize("<r xmlns='wrong'/>".AsSpan(), typeof(Model), new Context(resolver: _ => selected))).Message);
    }

    [Theory]
    [InlineData("scalar")][InlineData("nullable")][InlineData("nil")][InlineData("array")][InlineData("list")][InlineData("dictionary")]
    public void Builtin_shapes_use_existing_engine(string shape)
    {
        (object? Value, Type Type) selected = shape switch { "scalar" => (11, typeof(int)), "nullable" => (17, typeof(int?)), "nil" => (null, typeof(string)),
            "array" => (new[] { 11, 17 }, typeof(int[])), "list" => (new List<int> { 11, 17 }, typeof(IList<int>)), _ => (new Dictionary<string, int> { ["key"] = 17 }, typeof(Dictionary<string, int>)) };
        object? value = selected.Value; Type type = selected.Type;
        string xml = S.Serialize(value, type, new XmlSerializerOptions()); object? result = S.Deserialize(xml.AsSpan(), type, new Context());
        if (shape is "scalar" or "nullable") Assert.Equal(value, result);
        else if (shape == "nil") Assert.Null(result);
        else if (shape == "dictionary") Assert.Equal(17, Assert.IsType<Dictionary<string, int>>(result)["key"]);
        else Assert.Equal(new[] { 11, 17 }, Assert.IsAssignableFrom<IEnumerable<int>>(result));
    }

    [Fact]
    public void Supplied_false_is_complete_configuration_not_merged_with_lazy_true()
    {
        var info = new XmlTypeInfo(typeof(Model), "r", () => new Model(),
            [new XmlPropertyInfo("v", typeof(int), _ => null, (o,v) => ((Model)o).Value = (int)v!)]);
        var defaults = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow, AllowDtd = true };
        var lazy = new Context(resolver: _ => info, factory: () => defaults);
        Assert.Equal(17, Assert.IsType<Model>(S.Deserialize("<r><V>17</V></r>".AsSpan(), typeof(Model), lazy)).Value);
        Assert.Same(defaults, lazy.Options); Assert.True(defaults.IsReadOnly); Assert.Equal(1, lazy.FactoryCalls);
        var exact = new XmlSerializerOptions { PropertyNameCaseInsensitive = false, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow, MaxDepth = 9 };
        var supplied = new Context(exact, _ => info, () => throw new Exception("supplied options bypass factory"));
        Assert.Contains("Unmapped XML member", Assert.Throws<XmlProcessingException>(() => S.Deserialize("<r><V>17</V></r>".AsSpan(), typeof(Model), supplied)).Message);
        Assert.Equal(17, Assert.IsType<Model>(S.Deserialize("<r><v>17</v></r>".AsSpan(), typeof(Model), supplied)).Value);
        Assert.Same(exact, supplied.Options); Assert.False(exact.PropertyNameCaseInsensitive); Assert.False(exact.AllowDtd);
        Assert.Equal(9, exact.MaxDepth); Assert.Equal(0, supplied.FactoryCalls);
    }

    [Fact]
    public void Unreached_child_is_not_prevalidated_and_reached_child_has_no_fallback()
    {
        var info = new XmlTypeInfo(typeof(Model), "r", () => new Model(),
            [new XmlPropertyInfo("child", typeof(Child), _ => null, (_,_) => throw new Exception("unreached setter"))]);
        int children = 0;
        var context = new Context(resolver: t => { if (t == typeof(Model)) return info; children++; return null; });
        Assert.IsType<Model>(S.Deserialize("<r/>".AsSpan(), typeof(Model), context)); Assert.Equal(0, children);
        Assert.Throws<NotSupportedException>(() => S.Deserialize("<r><child/></r>".AsSpan(), typeof(Model), context)); Assert.Equal(1, children);
    }

    [Theory]
    [InlineData(2)][InlineData(8)]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Consuming_converter_keeps_context_options_and_depth(int maxDepth)
    {
        var converter = new StringConverter(); var options = new XmlSerializerOptions { MaxDepth = maxDepth };
        options.Converters.Add(converter);
        var context = new Context(options, _ => throw new Exception("no converter metadata query"));
        const string xml = "<String><a><b>value</b></a></String>";
        if (maxDepth == 2) AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml.AsSpan(), typeof(string), context)), ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.");
        else Assert.Equal("converted", S.Deserialize(xml.AsSpan(), typeof(string), context));
        Assert.Same(options, converter.Seen); Assert.Equal(1, converter.Reads); Assert.Equal(0, context.Queries);
    }

    [Theory]
    [InlineData("<r/>", "Required member 'v' is missing.")]
    [InlineData("<r><v>11</v><v>17</v></r>", "Duplicate member 'v'.")]
    [InlineData("<r><unknown/></r>", "Unmapped XML member '{}unknown'.")]
    public void Binding_failures_retain_reached_factory_setter_and_callback_effects(string xml, string message)
    {
        int factories = 0, setters = 0, before = 0, after = 0;
        var info = new XmlTypeInfo(typeof(Model), "r", () => { factories++; return new Model(); },
            [new XmlPropertyInfo("v", typeof(int), _ => null, (o,v) => { setters++; ((Model)o).Value = (int)v!; }, XmlMemberKind.Element, "", true)],
            "", null, null, _ => before++, _ => after++);
        var context = new Context(new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, _ => info);
        Assert.Contains(message, Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml.AsSpan(), typeof(Model), context)).Message);
        Assert.Equal(1, factories); Assert.Equal(1, before); Assert.Equal(0, after); Assert.Equal(xml.Contains("<v>", StringComparison.Ordinal) ? 1 : 0, setters);
    }

    [Fact]
    public void Safely_published_context_options_support_this_finite_parallel_profile()
    {
        var converter = new IntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var context = new Context(factory: () => options, resolver: _ => throw new Exception("no metadata query"));
        Parallel.For(0, 8, _ => Assert.Equal(17, S.Deserialize("<Int32>17</Int32>".AsSpan(), typeof(int), context)));
        Assert.Equal(1, context.FactoryCalls); Assert.Equal(0, context.Queries); Assert.Equal(8, converter.Reads);
        Assert.Equal(0, converter.Writes); Assert.Same(options, context.Options);
    }

    private sealed class Child { }
    private sealed class StringConverter : XmlConverter<string>
    {
        public int Reads; public XmlSerializerOptions? Seen;
        public override string Read(CoreXmlReader reader, XmlSerializerOptions options)
        { Reads++; Seen = options; while (reader.Read()) { } return "converted"; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, string value, XmlSerializerOptions options) => throw new Exception("no writes");
    }

    private static IEnumerable<Type> InvalidTypes() => [typeof(void), typeof(int).MakeByRefType(), typeof(int).MakePointerType(), typeof(Span<int>), typeof(List<>), typeof(List<>).GetGenericArguments()[0], FunctionPointer()];
    private static Type FunctionPointer()
    {
        var compilation = CSharpCompilation.Create("ContextCharSpanFunctionPointer", [CSharpSyntaxTree.ParseText("public unsafe class Holder { public delegate*<void> Value; }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        using var stream = new MemoryStream(); Assert.True(compilation.Emit(stream).Success);
        Type type = Assembly.Load(stream.ToArray()).GetType("Holder")!.GetField("Value")!.FieldType; Assert.True(type.IsFunctionPointer); return type;
    }
    private sealed class Model { public int Value; }
    private sealed class Context : XmlSerializerContext
    {
        private readonly Func<Type, XmlTypeInfo?> _resolver; private readonly Func<XmlSerializerOptions?> _factory;
        internal int FactoryCalls, Queries; internal bool OptionsCreated;
        internal Context(XmlSerializerOptions? options = null, Func<Type, XmlTypeInfo?>? resolver = null, Func<XmlSerializerOptions?>? factory = null) : base(options)
        { _resolver = resolver ?? (_ => null); _factory = factory ?? (() => null); }
        protected override XmlSerializerOptions? CreateGeneratedOptions() { Interlocked.Increment(ref FactoryCalls); OptionsCreated = true; return _factory(); }
        public override XmlTypeInfo? GetTypeInfo(Type type) { Interlocked.Increment(ref Queries); return _resolver(type); }
    }
    private sealed class IntConverter : XmlConverter<int>
    {
        public int Reads, Writes; public bool Consume = true; public XmlSerializerOptions? Seen;
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) { Interlocked.Increment(ref Reads); Seen = options; return Consume ? XmlConvert.ToInt32(reader.ReadElementContentAsString()) : 0; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { Interlocked.Increment(ref Writes); }
    }
}
