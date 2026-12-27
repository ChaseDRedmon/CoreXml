using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class RuntimeTypeContextBytesTests
{
    [Test]
    public void Public_signature_and_warning_contract_are_exact()
    {
        var method = typeof(S).GetMethod(nameof(S.SerializeToUtf8Bytes), BindingFlags.Public | BindingFlags.Static,
            null, [typeof(object), typeof(Type), typeof(XmlSerializerContext)], null)!;
        method.ShouldNotBeNull(); method.IsGenericMethod.ShouldBeFalse(); method.ReturnType.ShouldBe(typeof(byte[]));
        var args = method.GetParameters(); NUnit.Framework.Assert.That(args.Select(p => p.Name), Is.EqualTo(new[] { "value", "inputType", "context" }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
        args.ShouldAllMatch(p => { p.IsOptional.ShouldBeFalse(); p.HasDefaultValue.ShouldBeFalse(); });
        var n = new NullabilityInfoContext();
        n.Create(args[0]).ReadState.ShouldBe(NullabilityState.Nullable);
        n.Create(args[1]).ReadState.ShouldBe(NullabilityState.NotNull);
        n.Create(args[2]).ReadState.ShouldBe(NullabilityState.NotNull);
        n.Create(method.ReturnParameter).ReadState.ShouldBe(NullabilityState.NotNull);
        method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>().ShouldBeNull();
        method.GetCustomAttribute<RequiresDynamicCodeAttribute>().ShouldBeNull();
    }

    [Test]
    public void Generated_context_emits_owned_bomless_bytes_with_complete_values()
    {
        var value = new Record { Id = 11, Count = 17, Label = "Ω😀<&\r\n", Numbers = [17] };
        XmlSerializerContext context = TestContext.Default;
        byte[] bytes = S.SerializeToUtf8Bytes((object)value, typeof(Record), context);
        bytes.ShouldBe(S.SerializeToUtf8Bytes(value, typeof(Record), context.Options));
        var text = new UTF8Encoding(false, true).GetString(bytes);
        bytes[0].ShouldBe((byte)'<'); text.ShouldContain("Ω😀&lt;&amp;",Shouldly.Case.Sensitive); text.ShouldContain("&#xD;",Shouldly.Case.Sensitive);
        bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }).ShouldBeFalse();
        S.SerializeToUtf8Bytes(value, typeof(Record), context).ShouldNotBeSameAs(bytes);
        var copy = S.Deserialize(bytes.AsSpan(), typeof(Record), context.Options).ShouldBeOfType<Record>();
        copy.Id.ShouldBe(11); copy.Count.ShouldBe(17); copy.Label.ShouldBe(value.Label); copy.Numbers.ShouldBe(new[] { 17 });
    }

    [Test]
    public void Supplied_false_options_are_complete_exact_and_bypass_true_defaults()
    {
        var value = new Record { Count = 11, Label = null };
        var options = new XmlSerializerOptions { WriteIndented = false, IgnoreNullValues = false };
        var supplied = new OptionsContext(options, () => throw new Exception("must not create defaults"));
        var text = Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(value, typeof(Record), supplied));
        supplied.Options.ShouldBeSameAs(options); options.TypeInfoResolver.ShouldBeSameAs(supplied); options.IsReadOnly.ShouldBeTrue();
        options.WriteIndented.ShouldBeFalse(); options.IgnoreNullValues.ShouldBeFalse(); supplied.FactoryCalls.ShouldBe(0);
        text.ShouldContain("nil=\"true\"",Shouldly.Case.Sensitive); text.ShouldNotContain(Environment.NewLine,Shouldly.Case.Sensitive);
        var defaults = new OptionsContext(factory: () => new XmlSerializerOptions { WriteIndented = true, IgnoreNullValues = true });
        var indented = Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(value, typeof(Record), defaults));
        defaults.FactoryCalls.ShouldBe(1); defaults.Options.WriteIndented.ShouldBeTrue(); defaults.Options.IgnoreNullValues.ShouldBeTrue();
        indented.ShouldContain(Environment.NewLine,Shouldly.Case.Sensitive); indented.ShouldNotContain("nil=",Shouldly.Case.Sensitive); defaults.Options.ShouldNotBeSameAs(options);
    }

    [Test]
    public void Selected_untyped_definition_getter_predicate_hooks_and_cache_keep_authority()
    {
        int factories = 0; var trace = new List<string>();
        Func<object> factory = () => { factories++; return new Base(); };
        var info = new XmlTypeInfo(typeof(Base), "selected", factory, [
            new XmlPropertyInfo("v", typeof(int), o => { trace.Add("get"); return ((Base)o).Value; },
                (_, _) => throw new Exception("write must not set"), XmlMemberKind.Element, "", false, 0,
                (_, v) => { trace.Add("predicate"); return (int)v! == 17; })
        ], "", _ => trace.Add("before"), _ => trace.Add("after"), null, null);
        var context = new SelectiveContext(t => { t.ShouldBe(typeof(Base)); return info; });
        Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(new Base { Value = 17 }, typeof(Base), context)).ShouldBe("<selected><v>17</v></selected>");
        NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "before", "get", "predicate", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); factories.ShouldBe(0);
        info.CreateObject.ShouldBeSameAs(factory); context.Options.GetTypeInfo(typeof(Base)).ShouldBeSameAs(info); context.Queries.ShouldBe(1);
        trace.Clear();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.SerializeToUtf8Bytes(new Derived(), typeof(Base), context)).Message.ShouldBe("Polymorphism requires an explicit converter (not implicit type truncation).");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.SerializeToUtf8Bytes("wrong", typeof(Base), context));
        trace.ShouldBeEmpty(); factories.ShouldBe(0); context.Queries.ShouldBe(1);
    }
    [TestCase("void")] [TestCase("open")] [TestCase("generic parameter")] [TestCase("byref")]
    [TestCase("pointer")] [TestCase("byreflike")] [TestCase("function-pointer")]
    public void Invalid_root_precedes_lazy_options_and_metadata(string kind)
    {
        Type type = kind switch { "void" => typeof(void), "open" => typeof(List<>), "generic parameter" => typeof(List<>).GetGenericArguments()[0],
            "byref" => typeof(int).MakeByRefType(), "pointer" => typeof(int).MakePointerType(), "function-pointer" => FunctionPointer(), _ => typeof(Span<int>) };
        var context = new OptionsContext(factory: () => throw new Exception("unexpected defaults"));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.SerializeToUtf8Bytes(null, type, context)).Message.ShouldBe($"'{type}' cannot be used as an XML metadata root.");
        context.FactoryCalls.ShouldBe(0); context.Queries.ShouldBe(0);
    }

    [Test]
    public void Type_null_then_context_null_precede_validation_and_default_selection()
    {
        var context = new OptionsContext(factory: () => throw new Exception("unexpected defaults"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.SerializeToUtf8Bytes(null, (Type)null!, (XmlSerializerContext)null!)).ParamName.ShouldBe("inputType");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.SerializeToUtf8Bytes(null, (Type)null!, context)).ParamName.ShouldBe("inputType");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.SerializeToUtf8Bytes(null, typeof(void), (XmlSerializerContext)null!)).ParamName.ShouldBe("context");
        context.FactoryCalls.ShouldBe(0); context.Queries.ShouldBe(0);
    }

    [Test]
    public void Uncaught_lazy_factory_failure_is_cached_without_metadata_or_repair()
    {
        var fault = new InvalidOperationException("factory sentinel");
        var context = new OptionsContext(factory: () => throw fault);
        for (int i = 0; i < 2; i++)
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.SerializeToUtf8Bytes("x", typeof(string), context)).ShouldBeSameAs(fault);
        context.FactoryCalls.ShouldBe(1); context.Queries.ShouldBe(0);
    }

    [Test]
    public void Context_misses_wrong_type_and_actual_resolver_faults_do_not_fall_back()
    {
        var missing = new SelectiveContext(_ => null);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.SerializeToUtf8Bytes(new Record(), typeof(Record), missing));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => missing.Options.GetTypeInfo(typeof(Record)));
        missing.Queries.ShouldBe(1); missing.Options.IsReadOnly.ShouldBeTrue();
        var wrong = new SelectiveContext(_ => new XmlTypeInfo(typeof(string), "wrong", null, []));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.SerializeToUtf8Bytes(new Base(), typeof(Base), wrong)).Message.ShouldBe("Resolver returned metadata for a different type.");
        var fault = new InvalidOperationException("selected resolver fault"); var broken = new SelectiveContext(_ => throw fault);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.SerializeToUtf8Bytes(new Base(), typeof(Base), broken)).ShouldBeSameAs(fault);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => broken.Options.GetTypeInfo(typeof(Base))).ShouldBeSameAs(fault);
        broken.Queries.ShouldBe(1); broken.Options.IsReadOnly.ShouldBeTrue();
    }
    [TestCase("scalar")] [TestCase("nullable")] [TestCase("nil")]
    [TestCase("array")] [TestCase("list")] [TestCase("dictionary")]
    public void Scalar_nullable_nil_and_containers_need_no_eager_context_registration(string kind)
    {
        (object? Value, Type Type) profile = kind switch {
            "scalar" => (11, typeof(int)), "nullable" => (17, typeof(int?)), "nil" => (null, typeof(string)),
            "array" => (new[] { 11, 17 }, typeof(int[])), "list" => (new List<int> { 11, 17 }, typeof(IList<int>)),
            _ => (new Dictionary<string, int>(StringComparer.Ordinal) { ["Ω<&"] = 17 }, typeof(Dictionary<string, int>))
        };
        var context = new SelectiveContext(_ => throw new Exception("unreached metadata"));
        byte[] bytes = S.SerializeToUtf8Bytes(profile.Value, profile.Type, context);
        bytes.ShouldBe(S.SerializeToUtf8Bytes(profile.Value, profile.Type, new XmlSerializerOptions())); context.Queries.ShouldBe(0);
        bytes.ShouldBe(Encoding.UTF8.GetBytes(S.Serialize(profile.Value, profile.Type, context.Options)));
    }

    [Test]
    public void Declared_converter_accepts_derived_gets_actual_options_and_skips_metadata()
    {
        var converter = new Converter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var context = new SelectiveContext(_ => throw new Exception("must not query"), options);
        Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(new Derived { Value = 17 }, typeof(Base), context)).ShouldBe("<Base>17</Base>");
        converter.Options.ShouldBeSameAs(options); converter.Writes.ShouldBe(1); converter.Reads.ShouldBe(0); context.Queries.ShouldBe(0);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.SerializeToUtf8Bytes("wrong", typeof(Base), context));
        Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(null, typeof(Base), context)).ShouldContain("xsi:nil=\"true\"",Shouldly.Case.Sensitive);
        converter.Writes.ShouldBe(1);
    }
    [TestCase("getter")] [TestCase("predicate")] [TestCase("before")] [TestCase("after")] [TestCase("converter")]
    public void User_faults_keep_initialized_context_and_reached_effects(string phase)
    {
        var fault = new InvalidOperationException("user sentinel"); var trace = new List<string>(); int factories = 0;
        var info = new XmlTypeInfo(typeof(Base), "r", () => { factories++; return new Base(); }, [
            new XmlPropertyInfo("v", typeof(int), _ => { trace.Add("get"); if (string.Equals(phase, "getter", StringComparison.Ordinal)) throw fault; return 17; }, null,
                XmlMemberKind.Element, "", false, 0, (_, _) => { trace.Add("predicate"); if (string.Equals(phase, "predicate", StringComparison.Ordinal)) throw fault; return true; })
        ], "", _ => { trace.Add("before"); if (string.Equals(phase, "before", StringComparison.Ordinal)) throw fault; }, _ => { trace.Add("after"); if (string.Equals(phase, "after", StringComparison.Ordinal)) throw fault; }, null, null);
        var options = new XmlSerializerOptions(); var converter = new Converter { Fault = fault };
        if (string.Equals(phase, "converter", StringComparison.Ordinal)) options.Converters.Add(converter);
        var context = new SelectiveContext(_ => info, options);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.SerializeToUtf8Bytes(new Base(), typeof(Base), context)).ShouldBeSameAs(fault);
        context.Options.IsReadOnly.ShouldBeTrue(); factories.ShouldBe(0);
        string[] expected = phase switch { "before" => ["before"], "getter" => ["before", "get"],
            "predicate" => ["before", "get", "predicate"], "after" => ["before", "get", "predicate", "after"], _ => [] };
        NUnit.Framework.Assert.That(trace, Is.EqualTo(expected).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        if (string.Equals(phase, "converter", StringComparison.Ordinal)) { converter.Writes.ShouldBe(1); context.Queries.ShouldBe(0); }
    }

    [Test]
    public void Native_depth_invalid_character_and_cycle_failures_are_not_bypassed()
    {
        var value = new Record { Count = 17 };
        var shallow = new OptionsContext(new XmlSerializerOptions { MaxDepth = 1 });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.SerializeToUtf8Bytes(value, typeof(Record), shallow)).Message.ShouldContain("depth",Shouldly.Case.Insensitive);
        S.SerializeToUtf8Bytes(value, typeof(Record), new OptionsContext(new XmlSerializerOptions { MaxDepth = 64 })).ShouldNotBeEmpty();
        var text = new OptionsContext();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.SerializeToUtf8Bytes("\ud800", typeof(string), text)); text.Options.IsReadOnly.ShouldBeTrue();
        var node = new Node(); node.Next = node;
        var info = new XmlTypeInfo(typeof(Node), "node", null, [new XmlPropertyInfo("Next", typeof(Node), o => ((Node)o).Next, null)]);
        var cycle = new SelectiveContext(_ => info);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.SerializeToUtf8Bytes(node, typeof(Node), cycle)).Message.ShouldContain("cycle",Shouldly.Case.Insensitive);
        cycle.Options.IsReadOnly.ShouldBeTrue();
    }

    [Test]
    public void Safely_published_context_reuses_lazy_options_with_independent_owned_arrays()
    {
        var context = new OptionsContext(); var results = new byte[16][];
        Parallel.For(0, results.Length, i => results[i] = S.SerializeToUtf8Bytes(i, typeof(int), context));
        for (int i = 0; i < results.Length; i++) Encoding.UTF8.GetString(results[i]).ShouldBe($"<Int32>{i}</Int32>");
        context.FactoryCalls.ShouldBe(1); context.Queries.ShouldBe(0); results[1].ShouldNotBeSameAs(results[0]);
    }

    private static Type FunctionPointer()
    {
        var compilation = CSharpCompilation.Create("RuntimeTypeContextBytesPointer",
            [CSharpSyntaxTree.ParseText("public unsafe class Holder { public delegate*<void> Value; }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        using var image = new MemoryStream(); var emitted = compilation.Emit(image); emitted.Success.ShouldBeTrue(string.Join("\n", emitted.Diagnostics));
        var type = Assembly.Load(image.ToArray()).GetType("Holder")!.GetField("Value")!.FieldType;
        type.IsFunctionPointer.ShouldBeTrue(); return type;
    }
    private sealed class OptionsContext : XmlSerializerContext
    {
        private readonly Func<XmlSerializerOptions?> _factory;
        internal int FactoryCalls, Queries;
        internal OptionsContext(XmlSerializerOptions? options = null, Func<XmlSerializerOptions?>? factory = null) : base(options) => _factory = factory ?? (() => null);
        protected override XmlSerializerOptions? CreateGeneratedOptions() { Interlocked.Increment(ref FactoryCalls); return _factory(); }
        public override XmlTypeInfo? GetTypeInfo(Type type) { Interlocked.Increment(ref Queries); return TestContext.Default.GetTypeInfo(type); }
    }
    private sealed class SelectiveContext(Func<Type, XmlTypeInfo?> resolve, XmlSerializerOptions? options = null) : XmlSerializerContext(options)
    {
        public int Queries;
        public override XmlTypeInfo? GetTypeInfo(Type type) { Queries++; return resolve(type); }
    }
    private class Base { public int Value { get; set; } }
    private sealed class Derived : Base;
    private sealed class Node { public Node? Next; }
    private sealed class Converter : XmlConverter<Base>
    {
        public int Reads, Writes; public XmlSerializerOptions? Options; public Exception? Fault;
        public override Base? Read(CoreXmlReader reader, XmlSerializerOptions options) { Reads++; throw new NotSupportedException(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, Base value, XmlSerializerOptions options)
        { Writes++; Options = options; writer.WriteString(XmlConvert.ToString(value.Value)); if (Fault is not null) throw Fault; }
    }
}
