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

public sealed class RuntimeTypeBytesTests
{
    [Fact]
    public void Public_signature_and_warning_contract_are_exact()
    {
        var method = typeof(S).GetMethod(nameof(S.SerializeToUtf8Bytes), BindingFlags.Public | BindingFlags.Static,
            binder: null, [typeof(object), typeof(Type), typeof(XmlSerializerOptions)], modifiers: null)!;
        Assert.NotNull(method);
        Assert.Equal(typeof(byte[]), method.ReturnType);
        Assert.False(method.IsGenericMethod);
        var args = method.GetParameters();
        Assert.Equal(new[] { "value", "inputType", "options" }, args.Select(p => p.Name), StringComparer.Ordinal);
        Assert.False(args[0].IsOptional); Assert.False(args[1].IsOptional);
        Assert.True(args[2].IsOptional); Assert.Null(args[2].DefaultValue);
        var nullability = new NullabilityInfoContext();
        Assert.Equal(NullabilityState.Nullable, nullability.Create(args[0]).ReadState);
        Assert.Equal(NullabilityState.NotNull, nullability.Create(args[1]).ReadState);
        Assert.Equal(NullabilityState.Nullable, nullability.Create(args[2]).ReadState);
        Assert.Equal("Nested XML contracts may reflect over members removed by trimming.", method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message);
        Assert.Equal("XML collection construction and nested contracts may require runtime code generation.", method.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message);
    }

    [Fact]
    public void Runtime_type_uses_declared_type_with_real_generated_context_and_exact_bomless_utf8()
    {
        var value = new Record { Id = 11, Label = "Ω😀<&\r\n", Numbers = [17] };
        var options = TestContext.Default.Options;
        var bytes = S.SerializeToUtf8Bytes((object?)value, typeof(Record), options);
        var expected = S.Serialize(value, options);
        Assert.Equal(Encoding.UTF8.GetBytes(expected), bytes);
        Assert.Equal((byte)'<', bytes[0]);
        Assert.False(bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }));
        Assert.Equal(expected, new UTF8Encoding(false, true).GetString(bytes));
        var copy = Assert.IsType<Record>(S.Deserialize<Record>(bytes.AsSpan(), options));
        Assert.Equal(11, copy.Id); Assert.Equal(value.Label, copy.Label); Assert.Equal([17], copy.Numbers);
        Assert.Same(options, TestContext.Default.Options);
    }

    [Fact]
    public void Null_and_omitted_options_use_the_same_runtime_declared_root_and_existing_scalars()
    {
        Assert.Equal(Encoding.UTF8.GetBytes("<Int32>17</Int32>"), S.SerializeToUtf8Bytes((object?)17, typeof(int)));
        Assert.Equal(Encoding.UTF8.GetBytes("<Int32>17</Int32>"), S.SerializeToUtf8Bytes((object?)17, typeof(int), (XmlSerializerOptions?)null));
        Assert.Equal(Encoding.UTF8.GetBytes("<String>hello</String>"), S.SerializeToUtf8Bytes((object?)"hello", typeof(string), new XmlSerializerOptions()));
        Assert.Equal(Encoding.UTF8.GetBytes("<Int32 xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />"), S.SerializeToUtf8Bytes(null, typeof(int?), new XmlSerializerOptions()));
        Assert.Contains("Null cannot represent", Assert.Throws<InvalidOperationException>(() => S.SerializeToUtf8Bytes(null, typeof(int))).Message);
    }

    [Fact]
    public void Explicit_runtime_type_is_authoritative_and_options_cache_is_not_replaced()
    {
        int resolverCalls = 0, factories = 0;
        var trace = new List<string>();
        var selected = new XmlTypeInfo(typeof(Base), "selected", () => { factories++; return new Base(); }, [
            new XmlPropertyInfo("b", typeof(int), o => { trace.Add("get"); return ((Base)o).Value; },
                (_, _) => throw new Exception("write must not set"), XmlMemberKind.Element, "", false, 0,
                (_, v) => { trace.Add("predicate"); return (int)v! == 17; })
        ], "", _ => trace.Add("before"), _ => trace.Add("after"), null, null);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(t => { resolverCalls++; Assert.Equal(typeof(Base), t); return selected; }) };
        var bytes = S.SerializeToUtf8Bytes(new Base { Value = 17 }, typeof(Base), options);
        Assert.Equal("<selected><b>17</b></selected>", new UTF8Encoding(false, true).GetString(bytes));
        Assert.Equal(new[] { "before", "get", "predicate", "after" }, trace, StringComparer.Ordinal);
        Assert.Equal(0, factories);
        Assert.Same(selected, options.GetTypeInfo(typeof(Base))); Assert.Equal(1, resolverCalls);
        trace.Clear();
        Assert.Equal("Polymorphism requires an explicit converter (not implicit type truncation).",
            Assert.Throws<NotSupportedException>(() => S.SerializeToUtf8Bytes(new Derived { Value = 17 }, typeof(Base), options)).Message);
        Assert.Throws<ArgumentException>(() => S.SerializeToUtf8Bytes("wrong", typeof(Base), options));
        Assert.Empty(trace); Assert.Equal(0, factories); Assert.Equal(1, resolverCalls);
        Assert.True(options.IsReadOnly);
    }

    [Theory]
    [InlineData("void")]
    [InlineData("open")]
    [InlineData("generic parameter")]
    [InlineData("byref")]
    [InlineData("pointer")]
    [InlineData("byreflike")]
    [InlineData("function-pointer")]
    public void Invalid_runtime_root_fails_before_options_prepare(string kind)
    {
        Type type = kind switch {
            "void" => typeof(void), "open" => typeof(List<>), "generic parameter" => typeof(List<>).GetGenericArguments()[0],
            "byref" => typeof(int).MakeByRefType(), "pointer" => typeof(int).MakePointerType(),
            "function-pointer" => FunctionPointer(), _ => typeof(Span<int>)
        };
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => throw new Exception("unexpected lookup")) };
        var error = Assert.Throws<NotSupportedException>(() => S.SerializeToUtf8Bytes(null, type, options));
        Assert.Equal($"'{type}' cannot be used as an XML metadata root.", error.Message);
        Assert.False(options.IsReadOnly);
    }

    [Fact]
    public void Null_runtime_type_fails_before_options_prepare()
    {
        var options = new XmlSerializerOptions();
        Assert.Equal("inputType", Assert.Throws<ArgumentNullException>(() => S.SerializeToUtf8Bytes(null, (Type)null!, options)).ParamName);
        Assert.False(options.IsReadOnly);
    }

    [Fact]
    public void Native_writer_policies_and_formatting_are_applied_to_returned_bytes()
    {
        var options = new XmlSerializerOptions { WriteIndented = true, MaxDepth = 1 };
        var value = new Record { Id = 11, Label = "Ω😀<&", Numbers = [17] };
        var compact = Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(value, typeof(Record)));
        var indented = Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(value, typeof(Record), new XmlSerializerOptions { WriteIndented = true }));
        Assert.NotEqual(compact, indented, StringComparer.Ordinal);
        Assert.Contains(Environment.NewLine + "  <", indented);
        Assert.Throws<XmlProcessingException>(() => S.SerializeToUtf8Bytes(value, typeof(Record), options));
        Assert.Throws<ArgumentException>(() => S.SerializeToUtf8Bytes("\ud800", typeof(string)));
    }

    [Theory]
    [InlineData("scalar")] [InlineData("nullable")] [InlineData("nil")]
    [InlineData("array")] [InlineData("list")] [InlineData("dictionary")]
    public void Existing_scalar_and_container_wire_shapes_use_declared_type(string kind)
    {
        (object? value, Type type) profile = kind switch {
            "scalar" => (11, typeof(int)), "nullable" => (17, typeof(int?)), "nil" => (null, typeof(string)),
            "array" => (new[] { 11, 17 }, typeof(int[])), "list" => (new List<int> { 11, 17 }, typeof(IList<int>)),
            _ => (new Dictionary<string, int>(StringComparer.Ordinal) { ["Ω<&"] = 17 }, typeof(Dictionary<string, int>))
        };
        var (value, type) = profile;
        var options = new XmlSerializerOptions();
        var bytes = S.SerializeToUtf8Bytes(value, type, options);
        Assert.Equal(Encoding.UTF8.GetBytes(S.Serialize(value, type, options)), bytes);
        using var input = new MemoryStream(bytes);
        if (kind is "scalar" or "nullable") Assert.Equal(value, S.Deserialize<int?>(input));
        else if (string.Equals(kind, "nil", StringComparison.Ordinal)) Assert.Null(S.Deserialize<string>(input));
        else if (string.Equals(kind, "dictionary", StringComparison.Ordinal)) Assert.Equal(17, S.Deserialize<Dictionary<string, int>>(input)!["Ω<&"]);
        else if (string.Equals(kind, "array", StringComparison.Ordinal)) Assert.Equal(new[] { 11, 17 }, S.Deserialize<int[]>(input));
        else Assert.Equal(new[] { 11, 17 }, S.Deserialize<IList<int>>(input));
        Assert.True(input.CanRead);
    }

    [Fact]
    public void Declared_base_converter_accepts_derived_without_resolver_or_object_callbacks()
    {
        var converter = new BaseConverter();
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => throw new Exception("unselected metadata")) };
        options.Converters.Add(converter);
        Assert.Equal("<Base>17</Base>", Encoding.UTF8.GetString(
            S.SerializeToUtf8Bytes(new Derived { Value = 17 }, typeof(Base), options)));
        Assert.Equal(1, converter.Writes); Assert.Same(options, converter.Options);
        Assert.Throws<ArgumentException>(() => S.SerializeToUtf8Bytes("wrong", typeof(Base), options));
        Assert.Equal(1, converter.Writes);
        var nil = S.SerializeToUtf8Bytes(null, typeof(Base), options);
        Assert.Contains("xsi:nil=\"true\"", Encoding.UTF8.GetString(nil));
        Assert.Equal(1, converter.Writes);
    }

    [Fact]
    public void Resolver_fault_is_frozen_and_shared_with_existing_type_string_lookup()
    {
        int calls = 0; var fault = new InvalidOperationException("selected fault");
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; throw fault; }) };
        Assert.Same(fault, Assert.Throws<InvalidOperationException>(() => S.SerializeToUtf8Bytes(new Base(), typeof(Base), options)));
        Assert.Same(fault, Assert.Throws<InvalidOperationException>(() => S.Serialize(new Base(), typeof(Base), options)));
        Assert.Same(fault, Assert.Throws<InvalidOperationException>(() => options.GetTypeInfo(typeof(Base))));
        Assert.Equal(1, calls); Assert.True(options.IsReadOnly);
    }

    [Fact]
    public void Native_roundtrip_reader_security_and_borrowed_input_are_not_bypassed()
    {
        byte[] bytes = S.SerializeToUtf8Bytes("tea Ω😀<&", typeof(string), new XmlSerializerOptions());
        using var input = new MemoryStream(bytes);
        Assert.Equal("tea Ω😀<&", S.Deserialize<string>(input)); Assert.True(input.CanRead);
        var dtd = Encoding.UTF8.GetBytes("<!DOCTYPE String [<!ENTITY e SYSTEM 'urn:stx:must-not-open'>]>" +
            "<String>&e;</String>");
        using var denied = new MemoryStream(dtd);
        Assert.Contains("DTD", Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(denied)).Message);
        Assert.True(denied.CanRead);
        using var external = new MemoryStream(dtd);
        Assert.Contains("External XML entities and DTDs are not permitted.",
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(external, new XmlSerializerOptions { AllowDtd = true })).ToString());
        Assert.True(external.CanRead);
        using var bounded = new MemoryStream(bytes);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(bounded, new XmlSerializerOptions { MaxCharactersInDocument = 8 }));
        Assert.True(bounded.CanRead);
    }

    private static Type FunctionPointer()
    {
        var compilation = CSharpCompilation.Create("RuntimeTypeBytesFunctionPointer",
            [CSharpSyntaxTree.ParseText("public unsafe class FunctionPointerHolder { public delegate*<void> Value; }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        var type = Assembly.Load(image.ToArray()).GetType("FunctionPointerHolder")!.GetField("Value")!.FieldType;
        Assert.True(type.IsFunctionPointer);
        return type;
    }

    private sealed class BaseConverter : XmlConverter<Base>
    {
        public int Writes; public XmlSerializerOptions? Options;
        public override Base Read(CoreXmlReader reader, XmlSerializerOptions options) => throw new Exception("write must not read");
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Base value, XmlSerializerOptions options)
        { Writes++; Options = options; writer.WriteString(XmlConvert.ToString(value.Value)); }
    }

    private class Base { public int Value { get; set; } public Base? Child { get; set; } }
    private sealed class Derived : Base;
    private sealed class Resolver(Func<Type, XmlTypeInfo?> resolve) : IXmlTypeInfoResolver
    {
        public XmlTypeInfo? GetTypeInfo(Type type) => resolve(type);
    }
}
