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

public sealed class RuntimeTypeBytesTests
{
    [Test]
    public void Public_signature_and_warning_contract_are_exact()
    {
        var method = typeof(S).GetMethod(nameof(S.SerializeToUtf8Bytes), BindingFlags.Public | BindingFlags.Static,
            binder: null, [typeof(object), typeof(Type), typeof(XmlSerializerOptions)], modifiers: null)!;
        method.ShouldNotBeNull();
        method.ReturnType.ShouldBe(typeof(byte[]));
        method.IsGenericMethod.ShouldBeFalse();
        var args = method.GetParameters();
        NUnit.Framework.Assert.That(args.Select(p => p.Name), Is.EqualTo(new[] { "value", "inputType", "options" }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
        args[0].IsOptional.ShouldBeFalse(); args[1].IsOptional.ShouldBeFalse();
        args[2].IsOptional.ShouldBeTrue(); args[2].DefaultValue.ShouldBeNull();
        var nullability = new NullabilityInfoContext();
        nullability.Create(args[0]).ReadState.ShouldBe(NullabilityState.Nullable);
        nullability.Create(args[1]).ReadState.ShouldBe(NullabilityState.NotNull);
        nullability.Create(args[2]).ReadState.ShouldBe(NullabilityState.Nullable);
        method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message.ShouldBe("Nested XML contracts may reflect over members removed by trimming.");
        method.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message.ShouldBe("XML collection construction and nested contracts may require runtime code generation.");
    }

    [Test]
    public void Runtime_type_uses_declared_type_with_real_generated_context_and_exact_bomless_utf8()
    {
        var value = new Record { Id = 11, Label = "Ω😀<&\r\n", Numbers = [17] };
        var options = TestContext.Default.Options;
        var bytes = S.SerializeToUtf8Bytes((object?)value, typeof(Record), options);
        var expected = S.Serialize(value, options);
        bytes.ShouldBe(Encoding.UTF8.GetBytes(expected));
        bytes[0].ShouldBe((byte)'<');
        bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }).ShouldBeFalse();
        new UTF8Encoding(false, true).GetString(bytes).ShouldBe(expected);
        var copy = S.Deserialize<Record>(bytes.AsSpan(), options).ShouldBeOfType<Record>();
        copy.Id.ShouldBe(11); copy.Label.ShouldBe(value.Label); copy.Numbers.ShouldBe([17]);
        TestContext.Default.Options.ShouldBeSameAs(options);
    }

    [Test]
    public void Null_and_omitted_options_use_the_same_runtime_declared_root_and_existing_scalars()
    {
        S.SerializeToUtf8Bytes((object?)17, typeof(int)).ShouldBe(Encoding.UTF8.GetBytes("<Int32>17</Int32>"));
        S.SerializeToUtf8Bytes((object?)17, typeof(int), (XmlSerializerOptions?)null).ShouldBe(Encoding.UTF8.GetBytes("<Int32>17</Int32>"));
        S.SerializeToUtf8Bytes((object?)"hello", typeof(string), new XmlSerializerOptions()).ShouldBe(Encoding.UTF8.GetBytes("<String>hello</String>"));
        S.SerializeToUtf8Bytes(null, typeof(int?), new XmlSerializerOptions()).ShouldBe(Encoding.UTF8.GetBytes("<Int32 xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.SerializeToUtf8Bytes(null, typeof(int))).Message.ShouldContain("Null cannot represent",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Explicit_runtime_type_is_authoritative_and_options_cache_is_not_replaced()
    {
        int resolverCalls = 0, factories = 0;
        var trace = new List<string>();
        var selected = new XmlTypeInfo(typeof(Base), "selected", () => { factories++; return new Base(); }, [
            new XmlPropertyInfo("b", typeof(int), o => { trace.Add("get"); return ((Base)o).Value; },
                (_, _) => throw new Exception("write must not set"), XmlMemberKind.Element, "", false, 0,
                (_, v) => { trace.Add("predicate"); return (int)v! == 17; })
        ], "", _ => trace.Add("before"), _ => trace.Add("after"), null, null);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(t => { resolverCalls++; t.ShouldBe(typeof(Base)); return selected; }) };
        var bytes = S.SerializeToUtf8Bytes(new Base { Value = 17 }, typeof(Base), options);
        new UTF8Encoding(false, true).GetString(bytes).ShouldBe("<selected><b>17</b></selected>");
        NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "before", "get", "predicate", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        factories.ShouldBe(0);
        options.GetTypeInfo(typeof(Base)).ShouldBeSameAs(selected); resolverCalls.ShouldBe(1);
        trace.Clear();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.SerializeToUtf8Bytes(new Derived { Value = 17 }, typeof(Base), options)).Message.ShouldBe("Polymorphism requires an explicit converter (not implicit type truncation).");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.SerializeToUtf8Bytes("wrong", typeof(Base), options));
        trace.ShouldBeEmpty(); factories.ShouldBe(0); resolverCalls.ShouldBe(1);
        options.IsReadOnly.ShouldBeTrue();
    }
    [TestCase("void")]
    [TestCase("open")]
    [TestCase("generic parameter")]
    [TestCase("byref")]
    [TestCase("pointer")]
    [TestCase("byreflike")]
    [TestCase("function-pointer")]
    public void Invalid_runtime_root_fails_before_options_prepare(string kind)
    {
        Type type = kind switch {
            "void" => typeof(void), "open" => typeof(List<>), "generic parameter" => typeof(List<>).GetGenericArguments()[0],
            "byref" => typeof(int).MakeByRefType(), "pointer" => typeof(int).MakePointerType(),
            "function-pointer" => FunctionPointer(), _ => typeof(Span<int>)
        };
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => throw new Exception("unexpected lookup")) };
        var error = ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.SerializeToUtf8Bytes(null, type, options));
        error.Message.ShouldBe($"'{type}' cannot be used as an XML metadata root.");
        options.IsReadOnly.ShouldBeFalse();
    }

    [Test]
    public void Null_runtime_type_fails_before_options_prepare()
    {
        var options = new XmlSerializerOptions();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.SerializeToUtf8Bytes(null, (Type)null!, options)).ParamName.ShouldBe("inputType");
        options.IsReadOnly.ShouldBeFalse();
    }

    [Test]
    public void Native_writer_policies_and_formatting_are_applied_to_returned_bytes()
    {
        var options = new XmlSerializerOptions { WriteIndented = true, MaxDepth = 1 };
        var value = new Record { Id = 11, Label = "Ω😀<&", Numbers = [17] };
        var compact = Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(value, typeof(Record)));
        var indented = Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(value, typeof(Record), new XmlSerializerOptions { WriteIndented = true }));
        string.Equals(compact, indented, StringComparison.Ordinal).ShouldBeFalse();
        indented.ShouldContain(Environment.NewLine + "  <",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.SerializeToUtf8Bytes(value, typeof(Record), options));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.SerializeToUtf8Bytes("\ud800", typeof(string)));
    }
    [TestCase("scalar")] [TestCase("nullable")] [TestCase("nil")]
    [TestCase("array")] [TestCase("list")] [TestCase("dictionary")]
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
        bytes.ShouldBe(Encoding.UTF8.GetBytes(S.Serialize(value, type, options)));
        using var input = new MemoryStream(bytes);
        if (kind is "scalar" or "nullable") S.Deserialize<int?>(input).ShouldBe(value);
        else if (string.Equals(kind, "nil", StringComparison.Ordinal)) S.Deserialize<string>(input).ShouldBeNull();
        else if (string.Equals(kind, "dictionary", StringComparison.Ordinal)) S.Deserialize<Dictionary<string, int>>(input)!["Ω<&"].ShouldBe(17);
        else if (string.Equals(kind, "array", StringComparison.Ordinal)) S.Deserialize<int[]>(input).ShouldBe(new[] { 11, 17 });
        else S.Deserialize<IList<int>>(input).ShouldBe(new[] { 11, 17 });
        input.CanRead.ShouldBeTrue();
    }

    [Test]
    public void Declared_base_converter_accepts_derived_without_resolver_or_object_callbacks()
    {
        var converter = new BaseConverter();
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => throw new Exception("unselected metadata")) };
        options.Converters.Add(converter);
        Encoding.UTF8.GetString(
            S.SerializeToUtf8Bytes(new Derived { Value = 17 }, typeof(Base), options)).ShouldBe("<Base>17</Base>");
        converter.Writes.ShouldBe(1); converter.Options.ShouldBeSameAs(options);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => S.SerializeToUtf8Bytes("wrong", typeof(Base), options));
        converter.Writes.ShouldBe(1);
        var nil = S.SerializeToUtf8Bytes(null, typeof(Base), options);
        Encoding.UTF8.GetString(nil).ShouldContain("xsi:nil=\"true\"",Shouldly.Case.Sensitive);
        converter.Writes.ShouldBe(1);
    }

    [Test]
    public void Resolver_fault_is_frozen_and_shared_with_existing_type_string_lookup()
    {
        int calls = 0; var fault = new InvalidOperationException("selected fault");
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; throw fault; }) };
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.SerializeToUtf8Bytes(new Base(), typeof(Base), options)).ShouldBeSameAs(fault);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Serialize(new Base(), typeof(Base), options)).ShouldBeSameAs(fault);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => options.GetTypeInfo(typeof(Base))).ShouldBeSameAs(fault);
        calls.ShouldBe(1); options.IsReadOnly.ShouldBeTrue();
    }

    [Test]
    public void Native_roundtrip_reader_security_and_borrowed_input_are_not_bypassed()
    {
        byte[] bytes = S.SerializeToUtf8Bytes("tea Ω😀<&", typeof(string), new XmlSerializerOptions());
        using var input = new MemoryStream(bytes);
        S.Deserialize<string>(input).ShouldBe("tea Ω😀<&"); input.CanRead.ShouldBeTrue();
        var dtd = Encoding.UTF8.GetBytes("<!DOCTYPE String [<!ENTITY e SYSTEM 'urn:stx:must-not-open'>]>" +
            "<String>&e;</String>");
        using var denied = new MemoryStream(dtd);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(denied)).Message.ShouldContain("DTD",Shouldly.Case.Sensitive);
        denied.CanRead.ShouldBeTrue();
        using var external = new MemoryStream(dtd);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(external, new XmlSerializerOptions { AllowDtd = true })).ToString().ShouldContain("External XML entities and DTDs are not permitted.",Shouldly.Case.Sensitive);
        external.CanRead.ShouldBeTrue();
        using var bounded = new MemoryStream(bytes);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(bounded, new XmlSerializerOptions { MaxCharactersInDocument = 8 }));
        bounded.CanRead.ShouldBeTrue();
    }

    private static Type FunctionPointer()
    {
        var compilation = CSharpCompilation.Create("RuntimeTypeBytesFunctionPointer",
            [CSharpSyntaxTree.ParseText("public unsafe class FunctionPointerHolder { public delegate*<void> Value; }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image);
        emitted.Success.ShouldBeTrue(string.Join("\n", emitted.Diagnostics));
        var type = Assembly.Load(image.ToArray()).GetType("FunctionPointerHolder")!.GetField("Value")!.FieldType;
        type.IsFunctionPointer.ShouldBeTrue();
        return type;
    }

    private sealed class BaseConverter : XmlConverter<Base>
    {
        public int Writes; public XmlSerializerOptions? Options;
        public override Base Read(CoreXmlReader reader, XmlSerializerOptions options) => throw new Exception("write must not read");
        public override void Write(global::CoreXml.CoreXmlWriter writer, Base value, XmlSerializerOptions options)
        { Writes++; Options = options; writer.WriteString(XmlConvert.ToString(value.Value)); }
    }

    private class Base { public int Value { get; set; } public Base? Child { get; set; } }
    private sealed class Derived : Base;
    private sealed class Resolver(Func<Type, XmlTypeInfo?> resolve) : IXmlTypeInfoResolver
    {
        public XmlTypeInfo? GetTypeInfo(Type type) => resolve(type);
    }
}
