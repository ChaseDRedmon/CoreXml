using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class RuntimeTypeContextBytesTests
{
    [Fact]
    public void Public_signature_and_warning_contract_are_exact()
    {
        var method = typeof(S).GetMethod(nameof(S.SerializeToUtf8Bytes), BindingFlags.Public | BindingFlags.Static,
            null, [typeof(object), typeof(Type), typeof(XmlSerializerContext)], null)!;
        Assert.NotNull(method); Assert.False(method.IsGenericMethod); Assert.Equal(typeof(byte[]), method.ReturnType);
        var args = method.GetParameters(); Assert.Equal(new[] { "value", "inputType", "context" }, args.Select(p => p.Name), StringComparer.Ordinal);
        Assert.All(args, p => { Assert.False(p.IsOptional); Assert.False(p.HasDefaultValue); });
        var n = new NullabilityInfoContext();
        Assert.Equal(NullabilityState.Nullable, n.Create(args[0]).ReadState);
        Assert.Equal(NullabilityState.NotNull, n.Create(args[1]).ReadState);
        Assert.Equal(NullabilityState.NotNull, n.Create(args[2]).ReadState);
        Assert.Equal(NullabilityState.NotNull, n.Create(method.ReturnParameter).ReadState);
        Assert.Equal("Nested XML contracts may reflect over members removed by trimming.", method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message);
        Assert.Equal("XML collection construction and nested contracts may require runtime code generation.", method.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message);
    }

    [Fact]
    public void Generated_context_emits_owned_bomless_bytes_with_complete_values()
    {
        var value = new Record { Id = 11, Count = 17, Label = "Ω😀<&\r\n", Numbers = [17] };
        XmlSerializerContext context = TestContext.Default;
        byte[] bytes = S.SerializeToUtf8Bytes((object)value, typeof(Record), context);
        Assert.Equal(S.SerializeToUtf8Bytes(value, typeof(Record), context.Options), bytes);
        var text = new UTF8Encoding(false, true).GetString(bytes);
        Assert.Equal((byte)'<', bytes[0]); Assert.Contains("Ω😀&lt;&amp;", text); Assert.Contains("&#xD;", text);
        Assert.False(bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }));
        Assert.NotSame(bytes, S.SerializeToUtf8Bytes(value, typeof(Record), context));
        var copy = Assert.IsType<Record>(S.Deserialize(bytes.AsSpan(), typeof(Record), context.Options));
        Assert.Equal(11, copy.Id); Assert.Equal(17, copy.Count); Assert.Equal(value.Label, copy.Label); Assert.Equal(new[] { 17 }, copy.Numbers);
    }

    [Fact]
    public void Supplied_false_options_are_complete_exact_and_bypass_true_defaults()
    {
        var value = new Record { Count = 11, Label = null };
        var options = new XmlSerializerOptions { WriteIndented = false, IgnoreNullValues = false };
        var supplied = new OptionsContext(options, () => throw new Exception("must not create defaults"));
        var text = Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(value, typeof(Record), supplied));
        Assert.Same(options, supplied.Options); Assert.Same(supplied, options.TypeInfoResolver); Assert.True(options.IsReadOnly);
        Assert.False(options.WriteIndented); Assert.False(options.IgnoreNullValues); Assert.Equal(0, supplied.FactoryCalls);
        Assert.Contains("nil=\"true\"", text); Assert.DoesNotContain(Environment.NewLine, text);
        var defaults = new OptionsContext(factory: () => new XmlSerializerOptions { WriteIndented = true, IgnoreNullValues = true });
        var indented = Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(value, typeof(Record), defaults));
        Assert.Equal(1, defaults.FactoryCalls); Assert.True(defaults.Options.WriteIndented); Assert.True(defaults.Options.IgnoreNullValues);
        Assert.Contains(Environment.NewLine, indented); Assert.DoesNotContain("nil=", indented); Assert.NotSame(options, defaults.Options);
    }

    [Fact]
    public void Selected_untyped_definition_getter_predicate_hooks_and_cache_keep_authority()
    {
        int factories = 0; var trace = new List<string>();
        Func<object> factory = () => { factories++; return new Base(); };
        var info = new XmlTypeInfo(typeof(Base), "selected", factory, [
            new XmlPropertyInfo("v", typeof(int), o => { trace.Add("get"); return ((Base)o).Value; },
                (_, _) => throw new Exception("write must not set"), XmlMemberKind.Element, "", false, 0,
                (_, v) => { trace.Add("predicate"); return (int)v! == 17; })
        ], "", _ => trace.Add("before"), _ => trace.Add("after"), null, null);
        var context = new SelectiveContext(t => { Assert.Equal(typeof(Base), t); return info; });
        Assert.Equal("<selected><v>17</v></selected>", Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(new Base { Value = 17 }, typeof(Base), context)));
        Assert.Equal(new[] { "before", "get", "predicate", "after" }, trace, StringComparer.Ordinal); Assert.Equal(0, factories);
        Assert.Same(factory, info.CreateObject); Assert.Same(info, context.Options.GetTypeInfo(typeof(Base))); Assert.Equal(1, context.Queries);
        trace.Clear();
        Assert.Equal("Polymorphism requires an explicit converter (not implicit type truncation).",
            Assert.Throws<NotSupportedException>(() => S.SerializeToUtf8Bytes(new Derived(), typeof(Base), context)).Message);
        Assert.Throws<ArgumentException>(() => S.SerializeToUtf8Bytes("wrong", typeof(Base), context));
        Assert.Empty(trace); Assert.Equal(0, factories); Assert.Equal(1, context.Queries);
    }

    [Theory]
    [InlineData("void")] [InlineData("open")] [InlineData("generic parameter")] [InlineData("byref")]
    [InlineData("pointer")] [InlineData("byreflike")] [InlineData("function-pointer")]
    public void Invalid_root_precedes_lazy_options_and_metadata(string kind)
    {
        Type type = kind switch { "void" => typeof(void), "open" => typeof(List<>), "generic parameter" => typeof(List<>).GetGenericArguments()[0],
            "byref" => typeof(int).MakeByRefType(), "pointer" => typeof(int).MakePointerType(), "function-pointer" => FunctionPointer(), _ => typeof(Span<int>) };
        var context = new OptionsContext(factory: () => throw new Exception("unexpected defaults"));
        Assert.Equal($"'{type}' cannot be used as an XML metadata root.",
            Assert.Throws<NotSupportedException>(() => S.SerializeToUtf8Bytes(null, type, context)).Message);
        Assert.Equal(0, context.FactoryCalls); Assert.Equal(0, context.Queries);
    }

    [Fact]
    public void Type_null_then_context_null_precede_validation_and_default_selection()
    {
        var context = new OptionsContext(factory: () => throw new Exception("unexpected defaults"));
        Assert.Equal("inputType", Assert.Throws<ArgumentNullException>(() => S.SerializeToUtf8Bytes(null, (Type)null!, (XmlSerializerContext)null!)).ParamName);
        Assert.Equal("inputType", Assert.Throws<ArgumentNullException>(() => S.SerializeToUtf8Bytes(null, (Type)null!, context)).ParamName);
        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => S.SerializeToUtf8Bytes(null, typeof(void), (XmlSerializerContext)null!)).ParamName);
        Assert.Equal(0, context.FactoryCalls); Assert.Equal(0, context.Queries);
    }

    [Fact]
    public void Uncaught_lazy_factory_failure_is_cached_without_metadata_or_repair()
    {
        var fault = new InvalidOperationException("factory sentinel");
        var context = new OptionsContext(factory: () => throw fault);
        for (int i = 0; i < 2; i++)
            Assert.Same(fault, Assert.Throws<InvalidOperationException>(() => S.SerializeToUtf8Bytes("x", typeof(string), context)));
        Assert.Equal(1, context.FactoryCalls); Assert.Equal(0, context.Queries);
    }

    [Fact]
    public void Context_misses_wrong_type_and_actual_resolver_faults_do_not_fall_back()
    {
        var missing = new SelectiveContext(_ => null);
        Assert.Throws<NotSupportedException>(() => S.SerializeToUtf8Bytes(new Record(), typeof(Record), missing));
        Assert.Throws<NotSupportedException>(() => missing.Options.GetTypeInfo(typeof(Record)));
        Assert.Equal(1, missing.Queries); Assert.True(missing.Options.IsReadOnly);
        var wrong = new SelectiveContext(_ => new XmlTypeInfo(typeof(string), "wrong", null, []));
        Assert.Equal("Resolver returned metadata for a different type.",
            Assert.Throws<InvalidOperationException>(() => S.SerializeToUtf8Bytes(new Base(), typeof(Base), wrong)).Message);
        var fault = new InvalidOperationException("selected resolver fault"); var broken = new SelectiveContext(_ => throw fault);
        Assert.Same(fault, Assert.Throws<InvalidOperationException>(() => S.SerializeToUtf8Bytes(new Base(), typeof(Base), broken)));
        Assert.Same(fault, Assert.Throws<InvalidOperationException>(() => broken.Options.GetTypeInfo(typeof(Base))));
        Assert.Equal(1, broken.Queries); Assert.True(broken.Options.IsReadOnly);
    }

    [Theory]
    [InlineData("scalar")] [InlineData("nullable")] [InlineData("nil")]
    [InlineData("array")] [InlineData("list")] [InlineData("dictionary")]
    public void Scalar_nullable_nil_and_containers_need_no_eager_context_registration(string kind)
    {
        (object? Value, Type Type) profile = kind switch {
            "scalar" => (11, typeof(int)), "nullable" => (17, typeof(int?)), "nil" => (null, typeof(string)),
            "array" => (new[] { 11, 17 }, typeof(int[])), "list" => (new List<int> { 11, 17 }, typeof(IList<int>)),
            _ => (new Dictionary<string, int>(StringComparer.Ordinal) { ["Ω<&"] = 17 }, typeof(Dictionary<string, int>))
        };
        var context = new SelectiveContext(_ => throw new Exception("unreached metadata"));
        byte[] bytes = S.SerializeToUtf8Bytes(profile.Value, profile.Type, context);
        Assert.Equal(S.SerializeToUtf8Bytes(profile.Value, profile.Type, new XmlSerializerOptions()), bytes); Assert.Equal(0, context.Queries);
        Assert.Equal(Encoding.UTF8.GetBytes(S.Serialize(profile.Value, profile.Type, context.Options)), bytes);
    }

    [Fact]
    public void Declared_converter_accepts_derived_gets_actual_options_and_skips_metadata()
    {
        var converter = new Converter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var context = new SelectiveContext(_ => throw new Exception("must not query"), options);
        Assert.Equal("<Base>17</Base>", Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(new Derived { Value = 17 }, typeof(Base), context)));
        Assert.Same(options, converter.Options); Assert.Equal(1, converter.Writes); Assert.Equal(0, converter.Reads); Assert.Equal(0, context.Queries);
        Assert.Throws<ArgumentException>(() => S.SerializeToUtf8Bytes("wrong", typeof(Base), context));
        Assert.Contains("xsi:nil=\"true\"", Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(null, typeof(Base), context)));
        Assert.Equal(1, converter.Writes);
    }

    [Theory]
    [InlineData("getter")] [InlineData("predicate")] [InlineData("before")] [InlineData("after")] [InlineData("converter")]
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
        Assert.Same(fault, Assert.Throws<InvalidOperationException>(() => S.SerializeToUtf8Bytes(new Base(), typeof(Base), context)));
        Assert.True(context.Options.IsReadOnly); Assert.Equal(0, factories);
        string[] expected = phase switch { "before" => ["before"], "getter" => ["before", "get"],
            "predicate" => ["before", "get", "predicate"], "after" => ["before", "get", "predicate", "after"], _ => [] };
        Assert.Equal(expected, trace, StringComparer.Ordinal);
        if (string.Equals(phase, "converter", StringComparison.Ordinal)) { Assert.Equal(1, converter.Writes); Assert.Equal(0, context.Queries); }
    }

    [Fact]
    public void Native_depth_invalid_character_and_cycle_failures_are_not_bypassed()
    {
        var value = new Record { Count = 17 };
        var shallow = new OptionsContext(new XmlSerializerOptions { MaxDepth = 1 });
        Assert.Contains("depth", Assert.Throws<XmlProcessingException>(() => S.SerializeToUtf8Bytes(value, typeof(Record), shallow)).Message, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(S.SerializeToUtf8Bytes(value, typeof(Record), new OptionsContext(new XmlSerializerOptions { MaxDepth = 64 })));
        var text = new OptionsContext();
        Assert.Throws<ArgumentException>(() => S.SerializeToUtf8Bytes("\ud800", typeof(string), text)); Assert.True(text.Options.IsReadOnly);
        var node = new Node(); node.Next = node;
        var info = new XmlTypeInfo(typeof(Node), "node", null, [new XmlPropertyInfo("Next", typeof(Node), o => ((Node)o).Next, null)]);
        var cycle = new SelectiveContext(_ => info);
        Assert.Contains("cycle", Assert.Throws<XmlProcessingException>(() => S.SerializeToUtf8Bytes(node, typeof(Node), cycle)).Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(cycle.Options.IsReadOnly);
    }

    [Fact]
    public void Safely_published_context_reuses_lazy_options_with_independent_owned_arrays()
    {
        var context = new OptionsContext(); var results = new byte[16][];
        Parallel.For(0, results.Length, i => results[i] = S.SerializeToUtf8Bytes(i, typeof(int), context));
        for (int i = 0; i < results.Length; i++) Assert.Equal($"<Int32>{i}</Int32>", Encoding.UTF8.GetString(results[i]));
        Assert.Equal(1, context.FactoryCalls); Assert.Equal(0, context.Queries); Assert.NotSame(results[0], results[1]);
    }

    private static Type FunctionPointer()
    {
        var compilation = CSharpCompilation.Create("RuntimeTypeContextBytesPointer",
            [CSharpSyntaxTree.ParseText("public unsafe class Holder { public delegate*<void> Value; }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        using var image = new MemoryStream(); var emitted = compilation.Emit(image); Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        var type = Assembly.Load(image.ToArray()).GetType("Holder")!.GetField("Value")!.FieldType;
        Assert.True(type.IsFunctionPointer); return type;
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
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Base value, XmlSerializerOptions options)
        { Writes++; Options = options; writer.WriteString(XmlConvert.ToString(value.Value)); if (Fault is not null) throw Fault; }
    }
}
