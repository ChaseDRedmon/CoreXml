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

public sealed class RuntimeTypeContextCharSpanTests
{

    [Test]
    public void Signature_annotations_and_validation_order_are_exact()
    {
        var method = typeof(S).GetMethod(nameof(S.Deserialize), BindingFlags.Public | BindingFlags.Static, null,
            [typeof(ReadOnlySpan<char>), typeof(Type), typeof(XmlSerializerContext)], null)!;
        method.ShouldNotBeNull(); method.IsGenericMethod.ShouldBeFalse(); method.ReturnType.ShouldBe(typeof(object));
        var p = method.GetParameters(); NUnit.Framework.Assert.That(p.Select(x => x.Name), Is.EqualTo(new[] { "xml", "returnType", "context" }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
        p.ShouldAllMatch(x => { x.IsOptional.ShouldBeFalse(); x.HasDefaultValue.ShouldBeFalse(); });
        p[0].GetCustomAttribute<StringSyntaxAttribute>()!.Syntax.ShouldBe("Xml");
        var n = new NullabilityInfoContext();
        p.ShouldAllMatch(x => n.Create(x).ReadState.ShouldBe(NullabilityState.NotNull));
        n.Create(method.ReturnParameter).ReadState.ShouldBe(NullabilityState.Nullable);
        method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>().ShouldBeNull();
        method.GetCustomAttribute<RequiresDynamicCodeAttribute>().ShouldBeNull();
        var context = new Context(factory: () => throw new Exception("must not run"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize("<x/>".AsSpan(), (Type)null!, (XmlSerializerContext)null!)).ParamName.ShouldBe("returnType");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize("<x/>".AsSpan(), typeof(void), (XmlSerializerContext)null!)).ParamName.ShouldBe("context");
        foreach (Type type in InvalidTypes())
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<x/>".AsSpan(), type, context)).Message.ShouldBe($"\'{type}\' cannot be used as an XML metadata root.");
        (context.FactoryCalls + context.Queries).ShouldBe(0); context.OptionsCreated.ShouldBeFalse();
    }

    [Test]
    public void Empty_default_slice_and_decoded_characters_use_string_engine()
    {
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(ReadOnlySpan<char>.Empty, typeof(string), new Context()));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(default(ReadOnlySpan<char>), typeof(string), new Context()));
        char[] input = "noise<String>Ω😀é</String>tail".ToCharArray(), before = (char[])input.Clone();
        S.Deserialize(input.AsSpan(5, 21), typeof(string), new Context()).ShouldBe("Ω😀é");
        input.ShouldBe(before);
        foreach (string xml in new[] { "<String>Ω😀é</String>", "<?xml version='1.0' encoding='utf-16'?><String>Ω😀</String>", "<String>a\r\nb\rc&#xD;d</String>" })
            S.Deserialize(xml.AsSpan(), typeof(string), new Context()).ShouldBe(S.Deserialize(xml, typeof(string)));
        S.Deserialize("<String>&#xD;&#xA;</String>".AsSpan(), typeof(string), new Context()).ShouldBe("\r\n");
        foreach (string bad in new[] { "\0", "\ud800", "\udc00", "\ufffe", "\u0001" })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(("<String>" + bad + "</String>").AsSpan(), typeof(string), new Context()));
    }
    [TestCase(false)][TestCase(true)]
    public void Options_factory_precedes_copy_but_later_mutations_do_not_change_owned_input(bool mutateInResolver)
    {
        char[] source = ("<r><v>11</v></r>" + new string(' ', 200_000)).ToCharArray();
        var info = new XmlTypeInfo(typeof(Model), "r", () => { if (!mutateInResolver) source.AsSpan().Fill('x'); return new Model(); },
            [new XmlPropertyInfo("v", typeof(int), _ => null, (o,v) => ((Model)o).Value = (int)v!)]);
        var context = new Context(factory: () => { source[6] = '1'; source[7] = '7'; return new XmlSerializerOptions(); },
            resolver: _ => { if (mutateInResolver) source.AsSpan().Fill('x'); return info; });
        S.Deserialize(source, typeof(Model), context).ShouldBeOfType<Model>().Value.ShouldBe(17);
        source.ShouldAllMatch(c => c.ShouldBe('x'));
        context.FactoryCalls.ShouldBe(1); context.Queries.ShouldBe(1);
    }

    [Test]
    public void Supplied_options_are_exact_frozen_authority_and_lazy_factory_fault_is_cached()
    {
        var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = false };
        var supplied = new Context(options, factory: () => throw new Exception("bypassed"));
        S.Deserialize("<Int32>17</Int32>".AsSpan(), typeof(int), supplied).ShouldBe(17);
        supplied.Options.ShouldBeSameAs(options); options.TypeInfoResolver.ShouldBeSameAs(supplied);
        options.IsReadOnly.ShouldBeTrue(); options.PropertyNameCaseInsensitive.ShouldBeFalse(); supplied.FactoryCalls.ShouldBe(0);
        int calls = 0; var fault = new InvalidOperationException("factory");
        var failing = new Context(factory: () => { calls++; throw fault; });
        for (int i = 0; i < 2; i++) ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize("<Int32>1</Int32>".AsSpan(), typeof(int), failing)).ShouldBeSameAs(fault);
        calls.ShouldBe(1);
    }

    [Test]
    public void Immutable_metadata_and_resolver_outcomes_are_cached_without_fallback()
    {
        var model = new Model(); Func<object> create = () => model;
        var property = new XmlPropertyInfo("v", typeof(int), _ => null, (o,v) => ((Model)o).Value = (int)v!);
        var members = new[] { property };
        var info = new XmlTypeInfo(typeof(Model), "r", create, members); members[0] = new XmlPropertyInfo("other", typeof(string), _ => null, null);
        var context = new Context(resolver: _ => info);
        S.Deserialize("<r><v>17</v></r>".AsSpan(), typeof(Model), context).ShouldBeSameAs(model);
        info.CreateObject.ShouldBeSameAs(create); info.Properties.ShouldHaveSingleItem().ShouldBeSameAs(property);
        model.Value.ShouldBe(17);
        S.Deserialize("<r><v>11</v></r>".AsSpan(), typeof(Model), context).ShouldBeSameAs(model); model.Value.ShouldBe(11);
        context.Options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(info); context.Queries.ShouldBe(1);
        foreach (string kind in new[] { "miss", "wrong", "fault" })
        {
            int count = 0; var fault = new FormatException("sentinel");
            var failed = new Context(resolver: _ => { count++; return kind switch { "miss" => null, "wrong" => new XmlTypeInfo(typeof(string), "wrong", null, []), _ => throw fault }; });
            Exception first = TestRecord.Exception(() => S.Deserialize("<r/>".AsSpan(), typeof(Model), failed))!;
            Exception again = TestRecord.Exception(() => failed.Options.GetTypeInfo(typeof(Model)))!;
            first.ShouldNotBeNull(); again.ShouldBeSameAs(first); count.ShouldBe(1);
            if (string.Equals(kind, "miss", StringComparison.Ordinal)) first.ShouldBeOfType<NotSupportedException>();
            else if (string.Equals(kind, "wrong", StringComparison.Ordinal)) first.ShouldBeOfType<InvalidOperationException>().Message.ShouldBe("Resolver returned metadata for a different type.");
            else first.ShouldBeSameAs(fault);
        }
    }

    [Test]
    public void Selected_definitions_and_cached_contracts_do_not_cross_context_options()
    {
        Func<object> firstFactory = () => new Model(), secondFactory = () => new Model();
        var property = new XmlPropertyInfo("v", typeof(int), _ => null, (o,v) => ((Model)o).Value = (int)v!);
        var first = new XmlTypeInfo(typeof(Model), "first", firstFactory, [property]);
        var second = new XmlTypeInfo(typeof(Model), "second", secondFactory, [property]);
        var a = new Context(resolver: _ => first); var b = new Context(resolver: _ => second);
        for (int i = 0; i < 2; i++)
        {
            S.Deserialize("<first><v>11</v></first>".AsSpan(), typeof(Model), a).ShouldBeOfType<Model>().Value.ShouldBe(11);
            S.Deserialize("<second><v>17</v></second>".AsSpan(), typeof(Model), b).ShouldBeOfType<Model>().Value.ShouldBe(17);
        }
        a.Options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(first); b.Options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(second);
        first.CreateObject.ShouldBeSameAs(firstFactory); second.CreateObject.ShouldBeSameAs(secondFactory);
        a.Queries.ShouldBe(1); b.Queries.ShouldBe(1); b.Options.ShouldNotBeSameAs(a.Options);
    }

    [Test]
    public void Converter_preempts_metadata_and_receives_actual_options_and_enforces_consumption()
    {
        var converter = new IntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var context = new Context(options, resolver: _ => throw new Exception("no metadata lookup"));
        S.Deserialize("<Int32>17</Int32>".AsSpan(), typeof(int), context).ShouldBe(17);
        converter.Seen.ShouldBeSameAs(options); converter.Reads.ShouldBe(1); converter.Writes.ShouldBe(0); context.Queries.ShouldBe(0);
        var partial = new IntConverter { Consume = false }; var badOptions = new XmlSerializerOptions(); badOptions.Converters.Add(partial);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<Int32>17</Int32>".AsSpan(), typeof(int), new Context(badOptions)));
    }

    [Test]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Dtd_and_character_quotas_retain_native_policy_and_utf16_units()
    {
        string dtd = "<!DOCTYPE String [<!ENTITY e 'ok'>]><String>&e;</String>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(dtd.AsSpan(), typeof(string), new Context()));
        S.Deserialize(dtd.AsSpan(), typeof(string), new Context(new XmlSerializerOptions { AllowDtd = true })).ShouldBe("ok");
        foreach (string external in new[] { "<!DOCTYPE String SYSTEM 'urn:blocked'><String>x</String>", "<!DOCTYPE String [<!ENTITY e SYSTEM 'urn:blocked'>]><String>&e;</String>" })
            AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(external.AsSpan(), typeof(string), new Context(new XmlSerializerOptions { AllowDtd = true }))), ParserErrorCode.ExternalResource, "External XML entities and DTDs are not permitted.");
        const string xml = "<String>😀é</String>";
        var tight = new XmlSerializerOptions { MaxCharactersInDocument = xml.Length - 1 };
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml.AsSpan(), typeof(string), new Context(tight))), ParserErrorCode.DocumentLimit, "XML document character limit exceeded.");
        S.Deserialize(xml.AsSpan(), typeof(string), new Context(new XmlSerializerOptions { MaxCharactersInDocument = xml.Length })).ShouldBe("😀é");
        string entity = "<!DOCTYPE String [<!ENTITY e '😀é'>]><String>&e;</String>";
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(entity.AsSpan(), typeof(string), new Context(new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }))), ParserErrorCode.EntityLimit, "XML expanded entity character limit exceeded.");
        S.Deserialize(entity.AsSpan(), typeof(string), new Context(new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 3 })).ShouldBe("😀é");
    }

    [Test]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Reached_metadata_binding_depth_and_late_eof_keep_native_effects()
    {
        int factories = 0, before = 0, after = 0;
        var info = new XmlTypeInfo(typeof(Model), "r", () => { factories++; return new Model(); }, [], "", null, null, _ => before++, _ => after++);
        var context = new Context(resolver: _ => info);
        S.Deserialize("<r/>".AsSpan(), typeof(Model), context).ShouldBeOfType<Model>();
        factories.ShouldBe(1); before.ShouldBe(1); after.ShouldBe(1);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(("<r/>" + new string(' ', 200_000) + "<broken").AsSpan(), typeof(Model), context));
        factories.ShouldBe(2); before.ShouldBe(2); after.ShouldBe(2);
        var depth = new Context(new XmlSerializerOptions { MaxDepth = 2 }, _ => info);
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<r><missing><deeper/></missing></r>".AsSpan(), typeof(Model), depth)), ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.");
        S.Deserialize("<r><missing><deeper/></missing></r>".AsSpan(), typeof(Model), new Context(new XmlSerializerOptions { MaxDepth = 8 }, _ => info)).ShouldBeOfType<Model>();
        var selected = new XmlTypeInfo(typeof(Model), "r", () => new Model(), [], "urn:selected");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<r xmlns='wrong'/>".AsSpan(), typeof(Model), new Context(resolver: _ => selected))).Message.ShouldContain("Expected root '{urn:selected}r'.",Shouldly.Case.Sensitive);
    }
    [TestCase("scalar")][TestCase("nullable")][TestCase("nil")][TestCase("array")][TestCase("list")][TestCase("dictionary")]
    public void Builtin_shapes_use_existing_engine(string shape)
    {
        (object? Value, Type Type) selected = shape switch { "scalar" => (11, typeof(int)), "nullable" => (17, typeof(int?)), "nil" => (null, typeof(string)),
            "array" => (new[] { 11, 17 }, typeof(int[])), "list" => (new List<int> { 11, 17 }, typeof(IList<int>)), _ => (new Dictionary<string, int>(StringComparer.Ordinal) { ["key"] = 17 }, typeof(Dictionary<string, int>)) };
        object? value = selected.Value; Type type = selected.Type;
        string xml = S.Serialize(value, type, new XmlSerializerOptions()); object? result = S.Deserialize(xml.AsSpan(), type, new Context());
        if (shape is "scalar" or "nullable") result.ShouldBe(value);
        else if (string.Equals(shape, "nil", StringComparison.Ordinal)) result.ShouldBeNull();
        else if (string.Equals(shape, "dictionary", StringComparison.Ordinal)) result.ShouldBeOfType<Dictionary<string, int>>()["key"].ShouldBe(17);
        else result.ShouldBeAssignableTo<IEnumerable<int>>().ShouldBe(new[] { 11, 17 });
    }

    [Test]
    public void Supplied_false_is_complete_configuration_not_merged_with_lazy_true()
    {
        var info = new XmlTypeInfo(typeof(Model), "r", () => new Model(),
            [new XmlPropertyInfo("v", typeof(int), _ => null, (o,v) => ((Model)o).Value = (int)v!)]);
        var defaults = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow, AllowDtd = true };
        var lazy = new Context(resolver: _ => info, factory: () => defaults);
        S.Deserialize("<r><V>17</V></r>".AsSpan(), typeof(Model), lazy).ShouldBeOfType<Model>().Value.ShouldBe(17);
        lazy.Options.ShouldBeSameAs(defaults); defaults.IsReadOnly.ShouldBeTrue(); lazy.FactoryCalls.ShouldBe(1);
        var exact = new XmlSerializerOptions { PropertyNameCaseInsensitive = false, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow, MaxDepth = 9 };
        var supplied = new Context(exact, _ => info, () => throw new Exception("supplied options bypass factory"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<r><V>17</V></r>".AsSpan(), typeof(Model), supplied)).Message.ShouldContain("Unmapped XML member",Shouldly.Case.Sensitive);
        S.Deserialize("<r><v>17</v></r>".AsSpan(), typeof(Model), supplied).ShouldBeOfType<Model>().Value.ShouldBe(17);
        supplied.Options.ShouldBeSameAs(exact); exact.PropertyNameCaseInsensitive.ShouldBeFalse(); exact.AllowDtd.ShouldBeFalse();
        exact.MaxDepth.ShouldBe(9); supplied.FactoryCalls.ShouldBe(0);
    }

    [Test]
    public void Unreached_child_is_not_prevalidated_and_reached_child_has_no_fallback()
    {
        var info = new XmlTypeInfo(typeof(Model), "r", () => new Model(),
            [new XmlPropertyInfo("child", typeof(Child), _ => null, (_,_) => throw new Exception("unreached setter"))]);
        int children = 0;
        var context = new Context(resolver: t => { if (t == typeof(Model)) return info; children++; return null; });
        S.Deserialize("<r/>".AsSpan(), typeof(Model), context).ShouldBeOfType<Model>(); children.ShouldBe(0);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<r><child/></r>".AsSpan(), typeof(Model), context)); children.ShouldBe(1);
    }
    [TestCase(2)][TestCase(8)]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Consuming_converter_keeps_context_options_and_depth(int maxDepth)
    {
        var converter = new StringConverter(); var options = new XmlSerializerOptions { MaxDepth = maxDepth };
        options.Converters.Add(converter);
        var context = new Context(options, _ => throw new Exception("no converter metadata query"));
        const string xml = "<String><a><b>value</b></a></String>";
        if (maxDepth == 2) AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml.AsSpan(), typeof(string), context)), ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.");
        else S.Deserialize(xml.AsSpan(), typeof(string), context).ShouldBe("converted");
        converter.Seen.ShouldBeSameAs(options); converter.Reads.ShouldBe(1); context.Queries.ShouldBe(0);
    }
    [TestCase("<r/>","Required member 'v' is missing.")]
    [TestCase("<r><v>11</v><v>17</v></r>","Duplicate member 'v'.")]
    [TestCase("<r><unknown/></r>","Unmapped XML member '{}unknown'.")]
    public void Binding_failures_retain_reached_factory_setter_and_callback_effects(string xml, string message)
    {
        int factories = 0, setters = 0, before = 0, after = 0;
        var info = new XmlTypeInfo(typeof(Model), "r", () => { factories++; return new Model(); },
            [new XmlPropertyInfo("v", typeof(int), _ => null, (o,v) => { setters++; ((Model)o).Value = (int)v!; }, XmlMemberKind.Element, "", true)],
            "", null, null, _ => before++, _ => after++);
        var context = new Context(new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, _ => info);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml.AsSpan(), typeof(Model), context)).Message.ShouldContain(message,Shouldly.Case.Sensitive);
        factories.ShouldBe(1); before.ShouldBe(1); after.ShouldBe(0); setters.ShouldBe(xml.Contains("<v>", StringComparison.Ordinal) ? 1 : 0);
    }

    [Test]
    public void Safely_published_context_options_support_this_finite_parallel_profile()
    {
        var converter = new IntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var context = new Context(factory: () => options, resolver: _ => throw new Exception("no metadata query"));
        Parallel.For(0, 8, _ => S.Deserialize("<Int32>17</Int32>".AsSpan(), typeof(int), context).ShouldBe(17));
        context.FactoryCalls.ShouldBe(1); context.Queries.ShouldBe(0); converter.Reads.ShouldBe(8);
        converter.Writes.ShouldBe(0); context.Options.ShouldBeSameAs(options);
    }

    private sealed class Child { }
    private sealed class StringConverter : XmlConverter<string>
    {
        public int Reads; public XmlSerializerOptions? Seen;
        public override string Read(CoreXmlReader reader, XmlSerializerOptions options)
        { Reads++; Seen = options; while (reader.Read()) { } return "converted"; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, string value, XmlSerializerOptions options) => throw new Exception("no writes");
    }

    private static IEnumerable<Type> InvalidTypes() => [typeof(void), typeof(int).MakeByRefType(), typeof(int).MakePointerType(), typeof(Span<int>), typeof(List<>), typeof(List<>).GetGenericArguments()[0], FunctionPointer()];
    private static Type FunctionPointer()
    {
        var compilation = CSharpCompilation.Create("ContextCharSpanFunctionPointer", [CSharpSyntaxTree.ParseText("public unsafe class Holder { public delegate*<void> Value; }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        using var stream = new MemoryStream(); compilation.Emit(stream).Success.ShouldBeTrue();
        Type type = Assembly.Load(stream.ToArray()).GetType("Holder")!.GetField("Value")!.FieldType; type.IsFunctionPointer.ShouldBeTrue(); return type;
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
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { Interlocked.Increment(ref Writes); }
    }
}
