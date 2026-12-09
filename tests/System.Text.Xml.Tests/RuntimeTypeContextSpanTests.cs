using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XmlTools.Shared.HistoricalNativeReader;
using Xunit;
using static SystemTextXml.Tests.OwnedReaderFailureAssertions;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class RuntimeTypeContextSpanTests
{
    private const string Ruc = "Nested XML contracts may reflect over members removed by trimming.";
    private const string Rdc = "XML collection construction and nested contracts may require runtime code generation.";

    [Fact]
    public void Public_signature_and_warning_contract_are_exact()
    {
        var method = typeof(S).GetMethod(nameof(S.Deserialize), BindingFlags.Public | BindingFlags.Static, null,
            [typeof(ReadOnlySpan<byte>), typeof(Type), typeof(XmlSerializerContext)], null)!;
        Assert.NotNull(method); Assert.False(method.IsGenericMethod); Assert.Equal(typeof(object), method.ReturnType);
        var p = method.GetParameters(); Assert.Equal(new[] { "utf8Xml", "returnType", "context" }, p.Select(x => x.Name), StringComparer.Ordinal);
        Assert.All(p, x => { Assert.False(x.IsOptional); Assert.False(x.HasDefaultValue); });
        var n = new NullabilityInfoContext();
        Assert.Equal(NullabilityState.NotNull, n.Create(p[0]).ReadState); Assert.Equal(NullabilityState.NotNull, n.Create(p[1]).ReadState);
        Assert.Equal(NullabilityState.NotNull, n.Create(p[2]).ReadState); Assert.Equal(NullabilityState.Nullable, n.Create(method.ReturnParameter).ReadState);
        Assert.Equal(Ruc, method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message);
        Assert.Equal(Rdc, method.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message);
    }

    [Fact]
    public void Type_null_precedes_context_null_and_context_null_precedes_invalid_type()
    {
        var context = new ProbeContext(factory: () => throw new Exception("must not run"));
        Assert.Equal("returnType", Assert.Throws<ArgumentNullException>(() => S.Deserialize("<Int32>17</Int32>"u8, (Type)null!, (XmlSerializerContext)null!)).ParamName);
        Assert.Equal("returnType", Assert.Throws<ArgumentNullException>(() => S.Deserialize("<Int32>17</Int32>"u8, (Type)null!, context)).ParamName);
        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => S.Deserialize("<x/>"u8, typeof(void), (XmlSerializerContext)null!)).ParamName);
        Assert.Equal(0, context.FactoryCalls + context.Queries); Assert.False(context.OptionsCreated);
    }

    [Theory]
    [InlineData("void")][InlineData("open")][InlineData("generic parameter")][InlineData("byref")]
    [InlineData("pointer")][InlineData("byreflike")][InlineData("function-pointer")]
    public void Invalid_root_fails_before_lazy_options(string kind)
    {
        Type type = InvalidType(kind); var context = new ProbeContext(factory: () => throw new Exception("must not run"));
        Assert.Equal($"'{type}' cannot be used as an XML metadata root.", Assert.Throws<NotSupportedException>(() => S.Deserialize("<x/>"u8, type, context)).Message);
        Assert.Equal(0, context.FactoryCalls + context.Queries); Assert.False(context.OptionsCreated);
    }

    [Fact]
    public void Default_context_options_and_empty_spans_use_normal_parser_errors()
    {
        Assert.Equal(17, S.Deserialize("<Int32>17</Int32>"u8, typeof(int), new ProbeContext()));
        Assert.Throws<XmlProcessingException>(() => DeserializeEmpty());
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(default(ReadOnlySpan<byte>), typeof(int), new ProbeContext()));
    }
    private static object? DeserializeEmpty() => S.Deserialize(ReadOnlySpan<byte>.Empty, typeof(int), new ProbeContext());

    [Fact]
    public void Copy_is_exact_slice_and_preserves_original_storage()
    {
        byte[] bytes = "noise<Int32>17</Int32>tail"u8.ToArray(), before = (byte[])bytes.Clone();
        Assert.Equal(17, S.Deserialize(bytes.AsSpan(5, 17), typeof(int), new ProbeContext())); Assert.Equal(before, bytes);
    }

    [Fact]
    public void Lazy_options_mutate_before_copy_and_model_factory_mutation_cannot_change_copy()
    {
        byte[] source = Encoding.UTF8.GetBytes("<r><v>11</v></r>" + new string(' ', 200_000) + "outside");
        var info = new XmlTypeInfo(typeof(Base), "r", () => { source.AsSpan().Fill((byte)'x'); return new Base(); }, [
            new XmlPropertyInfo("v", typeof(int), _ => throw new Exception("getter"), (o,v) => ((Base)o).Value = (int)v!)
        ]);
        // Lazy options mutate before copying; the later model factory overwrites the original, not the owned copy.
        var generated = new ProbeContext(resolver: _ => info, factory: () => { source[6] = (byte)'1'; source[7] = (byte)'7'; return new XmlSerializerOptions(); });
        var result = Assert.IsType<Base>(S.Deserialize(source.AsSpan(0, source.Length - 7), typeof(Base), generated));
        Assert.Equal(17, result.Value); Assert.All(source, b => Assert.Equal((byte)'x', b)); Assert.Equal(1, generated.FactoryCalls); Assert.Equal(1, generated.Queries);
    }

    [Fact]
    public void Supplied_options_are_exact_authority_and_skip_factory()
    {
        var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = false, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        var context = new ProbeContext(options, factory: () => throw new Exception("bypass"));
        Assert.Equal(17, S.Deserialize("<Int32>17</Int32>"u8, typeof(int), context));
        Assert.Same(options, context.Options); Assert.Same(context, options.TypeInfoResolver); Assert.True(options.IsReadOnly);
        Assert.False(options.PropertyNameCaseInsensitive); Assert.Equal(0, context.FactoryCalls);
    }

    [Fact]
    public void Supplied_false_and_lazy_true_case_settings_are_not_merged()
    {
        var info = new XmlTypeInfo(typeof(Base), "b", () => new Base(), [new XmlPropertyInfo("Value", typeof(int), _ => throw new Exception(), (o,v) => ((Base)o).Value = (int)v!)]);
        var supplied = new XmlSerializerOptions { PropertyNameCaseInsensitive = false, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        var exact = new ProbeContext(supplied, _ => info, () => throw new Exception("bypass"));
        byte[] input = "<b><value>17</value></b>"u8.ToArray();
        Assert.Contains("Unmapped XML member '{}value'.", Assert.Throws<XmlProcessingException>(() => S.Deserialize(input, typeof(Base), exact)).Message);
        Assert.Same(supplied, exact.Options); Assert.True(supplied.IsReadOnly); Assert.Equal(0, exact.FactoryCalls);
        var lazy = new ProbeContext(resolver: _ => info, factory: () => new XmlSerializerOptions { PropertyNameCaseInsensitive = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow });
        Assert.Equal(17, Assert.IsType<Base>(S.Deserialize(input, typeof(Base), lazy)).Value);
        Assert.True(lazy.Options.PropertyNameCaseInsensitive); Assert.Same(lazy, lazy.Options.TypeInfoResolver); Assert.Equal(1, lazy.FactoryCalls);
    }

    [Fact]
    public void Actual_context_metadata_effects_and_successful_cache_are_retained()
    {
        int factories = 0, sets = 0, reads = 0, predicates = 0; var trace = new List<string>();
        Func<object> create = () => { factories++; trace.Add("factory"); return new Base(); };
        var info = new XmlTypeInfo(typeof(Base), "selected", create, [new XmlPropertyInfo("v", typeof(int), _ => { reads++; throw new Exception("read"); },
            (o,v) => { sets++; trace.Add("set"); ((Base)o).Value = (int)v!; }, XmlMemberKind.Element, "", false, 0,
            (_,_) => { predicates++; throw new Exception("write predicate"); })], "", null, null,
            o => trace.Add("before:" + ((Base)o).Value), o => trace.Add("after:" + ((Base)o).Value));
        var context = new ProbeContext(resolver: t => { Assert.Equal(typeof(Base), t); return info; });
        var result = Assert.IsType<Base>(S.Deserialize("<selected><v>17</v></selected>"u8, typeof(Base), context));
        Assert.Equal(17, result.Value); Assert.Equal(new[] { "factory", "before:0", "set", "after:17" }, trace, StringComparer.Ordinal);
        Assert.Equal(0, reads + predicates); Assert.Same(create, info.CreateObject); Assert.Same(info, context.Options.GetTypeInfo(typeof(Base)));
        Assert.Equal(1, context.Queries); Assert.Equal(1, factories); Assert.Equal(1, sets);
        Assert.Equal(17, Assert.IsType<Base>(S.Deserialize("<selected><v>17</v></selected>"u8, typeof(Base), context)).Value);
        Assert.Equal(1, context.Queries); Assert.Equal(2, factories); Assert.Equal(2, sets);
    }

    [Fact]
    public void Lazy_factory_fault_is_cached()
    {
        int calls = 0; var fault = new InvalidOperationException("factory sentinel");
        var context = new ProbeContext(factory: () => { calls++; throw fault; });
        for (int i = 0; i < 2; i++) Assert.Same(fault, Assert.Throws<InvalidOperationException>(() => S.Deserialize("<Int32>17</Int32>"u8, typeof(int), context)));
        Assert.Equal(1, calls); Assert.Equal(0, context.Queries);
    }

    [Fact]
    public void Resolver_fault_miss_and_wrong_type_are_cached_without_fallback()
    {
        var fault = new InvalidOperationException("resolver"); int calls = 0;
        var bad = new ProbeContext(resolver: _ => { calls++; throw fault; });
        Assert.Same(fault, Assert.Throws<InvalidOperationException>(() => S.Deserialize("<r/>"u8, typeof(Base), bad)));
        Assert.Same(fault, Assert.Throws<InvalidOperationException>(() => bad.Options.GetTypeInfo(typeof(Base)))); Assert.Equal(1, calls);
        var miss = new ProbeContext(resolver: _ => null);
        var missing = Assert.Throws<NotSupportedException>(() => S.Deserialize("<r/>"u8, typeof(Base), miss));
        Assert.Same(missing, Assert.Throws<NotSupportedException>(() => miss.Options.GetTypeInfo(typeof(Base)))); Assert.Equal(1, miss.Queries);
        var wrong = new ProbeContext(resolver: _ => new XmlTypeInfo(typeof(string), "wrong", null, []));
        var error = Assert.Throws<InvalidOperationException>(() => S.Deserialize("<r/>"u8, typeof(Base), wrong));
        Assert.Equal("Resolver returned metadata for a different type.", error.Message);
        Assert.Same(error, Assert.Throws<InvalidOperationException>(() => wrong.Options.GetTypeInfo(typeof(Base)))); Assert.Equal(1, wrong.Queries);
    }

    [Fact]
    public void Converter_uses_actual_options_without_resolver_query()
    {
        var converter = new IntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var context = new ProbeContext(options, resolver: _ => throw new Exception("converter should skip metadata"));
        Assert.Equal(17, S.Deserialize("<Int32>17</Int32>"u8, typeof(int), context));
        Assert.Same(options, converter.Options); Assert.Equal(1, converter.Reads); Assert.Equal(0, converter.Writes); Assert.Equal(0, context.Queries);
    }

    [Fact]
    public void Generated_context_reads_complete_record_and_scalar_wire_shape()
    {
        var value = new Record { Id = 11, Count = 17, Label = "Ω😀<&\r\n", Numbers = [17] };
        byte[] bytes = S.SerializeToUtf8Bytes(value, TestContext.Default.Options);
        var result = Assert.IsType<Record>(S.Deserialize(bytes, typeof(Record), TestContext.Default));
        Assert.Equal(11, result.Id); Assert.Equal(17, result.Count); Assert.Equal(value.Label, result.Label); Assert.Equal(new[] { 17 }, result.Numbers);
        Assert.Equal(17, S.Deserialize("<Int32>17</Int32>"u8, typeof(int), TestContext.Default));
    }

    [Theory]
    [InlineData("scalar")][InlineData("nullable")][InlineData("nil")][InlineData("array")][InlineData("list")][InlineData("dictionary")]
    public void Native_scalar_and_container_shapes(string shape)
    {
        (object? Value, Type Type) profile = shape switch {
            "scalar" => (11, typeof(int)), "nullable" => (17, typeof(int?)), "nil" => (null, typeof(string)),
            "array" => (new[] { 11, 17 }, typeof(int[])), "list" => (new List<int> { 11, 17 }, typeof(IList<int>)),
            _ => (new Dictionary<string, int>(StringComparer.Ordinal) { ["Ω<&"] = 17 }, typeof(Dictionary<string, int>)) };
        byte[] bytes = S.SerializeToUtf8Bytes(profile.Value, profile.Type, new XmlSerializerOptions());
        object? copy = S.Deserialize(bytes, profile.Type, new ProbeContext());
        if (shape is "scalar" or "nullable") Assert.Equal(profile.Value, copy);
        else if (string.Equals(shape, "nil", StringComparison.Ordinal)) Assert.Null(copy);
        else if (string.Equals(shape, "dictionary", StringComparison.Ordinal)) Assert.Equal(17, Assert.IsType<Dictionary<string, int>>(copy)["Ω<&"]);
        else Assert.Equal(new[] { 11, 17 }, Assert.IsAssignableFrom<IEnumerable<int>>(copy));
    }

    [Theory]
    [InlineData("utf8")][InlineData("utf8bom")][InlineData("utf16le")][InlineData("utf16be")][InlineData("latin1")]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Native_encodings_are_detected(string profile)
    {
        Encoding encoding = profile switch { "utf16le" => Encoding.Unicode, "utf16be" => Encoding.BigEndianUnicode, "latin1" => Encoding.Latin1, "utf8bom" => new UTF8Encoding(true), _ => new UTF8Encoding(false) };
        string value = profile is "utf16le" or "utf16be" ? "Ω😀" : string.Equals(profile, "latin1", StringComparison.Ordinal) ? "é" : "Ω😀";
        string decl = string.Equals(profile, "latin1", StringComparison.Ordinal) ? "<?xml version='1.0' encoding='iso-8859-1'?>" : "";
        byte[] bytes = (profile is "utf8bom" or "utf16le" or "utf16be" ? encoding.GetPreamble() : []).Concat(encoding.GetBytes(decl + $"<String>{value}</String>")).ToArray();
        // Retain the Latin1 row/value through the genuine historical reader, not a shipping fallback.
        if (string.Equals(profile, "latin1", StringComparison.Ordinal))
        {
            using var historicalInput = new MemoryStream(bytes, writable: false);
            using (var historical = HistoricalNativeReaderFactory.CreateReader(historicalInput, new XmlSerializerOptions()))
            {
                Assert.Equal(CoreXmlNodeType.Element, historical.MoveToContent());
                Assert.Equal("String", historical.LocalName); Assert.Empty(historical.NamespaceURI);
                Assert.Equal(value, historical.ReadElementContentAsString());
                Assert.Equal(CoreXmlNodeType.None, historical.MoveToContent());
                Assert.True(historical.EOF);
            }
            Assert.True(historicalInput.CanRead);
            AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(bytes, typeof(string), new ProbeContext(new XmlSerializerOptions()))), ParserErrorCode.UnsupportedEncoding, "The public byte reader supports only UTF-8 and UTF-16 encoding declarations.");
        }
        else Assert.Equal(value, S.Deserialize(bytes, typeof(string), new ProbeContext(new XmlSerializerOptions())));
    }

    [Theory]
    [InlineData("utf-8")][InlineData("utf-16")][InlineData("utf-16BE")]
    public void Default_context_span_accepts_supported_encoding_declarations(string declaration)
    {
        Encoding encoding = declaration switch { "utf-16" => Encoding.Unicode, "utf-16BE" => Encoding.BigEndianUnicode, _ => Encoding.UTF8 };
        byte[] bytes = encoding.GetPreamble().Concat(encoding.GetBytes($"<?xml version='1.0' encoding='{declaration}'?><String>éΩ😀</String>")).ToArray();
        Assert.Equal("éΩ😀", S.Deserialize(bytes, typeof(string), new ProbeContext()));
    }

    [Fact]
    // Owned failures retain the exact parser reason; legacy method identity is unchanged.
    public void Default_context_span_rejects_unsupported_Latin1_declaration()
    {
        byte[] bytes = Encoding.Latin1.GetBytes("<?xml version='1.0' encoding='iso-8859-1'?><String>é</String>");
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(bytes, typeof(string), new ProbeContext())), ParserErrorCode.UnsupportedEncoding, "The public byte reader supports only UTF-8 and UTF-16 encoding declarations.");
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public void Malformed_utf_encodings_fail(bool utf16)
    {
        byte[] bytes = utf16 ? Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("<String>" )).Concat(new byte[] { 0, 0xd8 }).Concat(Encoding.Unicode.GetBytes("</String>")).ToArray()
            : [60,83,116,114,105,110,103,62,0xc0,0xaf,60,47,83,116,114,105,110,103,62];
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(bytes, typeof(string), new ProbeContext()));
    }

    [Theory]
    [InlineData("<String>a</String><String>b</String>")][InlineData("<String>a</String><")][InlineData("<String>")][InlineData("<String>a</String>\u0001")][InlineData("<wrong/>")]
    public void Full_document_and_root_errors(string xml) => Assert.Throws<XmlProcessingException>(() => S.Deserialize(Encoding.UTF8.GetBytes(xml), typeof(string), TestContext.Default));

    [Fact]
    public void Dtd_policy_precedes_factory_and_internal_entities_can_be_allowed()
    {
        int factories = 0; var info = new XmlTypeInfo(typeof(Base), "r", () => { factories++; return new Base(); }, []);
        var denied = new ProbeContext(resolver: _ => info);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize("<!DOCTYPE r [<!ENTITY e 'x'>]><r/>"u8, typeof(Base), denied)); Assert.Equal(0, factories);
        Assert.Equal("ok", S.Deserialize("<!DOCTYPE String [<!ENTITY e 'ok'>]><String>&e;</String>"u8, typeof(string), new ProbeContext(new XmlSerializerOptions { AllowDtd = true })));
    }

    [Theory]
    [InlineData("<!DOCTYPE String SYSTEM 'urn:blocked'><String>x</String>")][InlineData("<!DOCTYPE String [<!ENTITY e SYSTEM 'urn:blocked'>]><String>&e;</String>")]
    // Owned failures retain the exact parser reason; legacy method identity is unchanged.
    public void External_subset_and_entity_are_rejected(string xml) => AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(Encoding.UTF8.GetBytes(xml), typeof(string), new ProbeContext(new XmlSerializerOptions { AllowDtd = true }))), ParserErrorCode.ExternalResource, "External XML entities and DTDs are not permitted.");

    [Theory]
    [InlineData(false, false)][InlineData(false, true)][InlineData(true, false)][InlineData(true, true)]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Character_quotas_use_character_units(bool entity, bool utf16)
    {
        string xml = entity ? "<!DOCTYPE String [<!ENTITY e '123456789'>]><String>&e;</String>" : "<String>123456789</String>";
        byte[] bytes = utf16 ? Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(xml)).ToArray() : Encoding.UTF8.GetBytes(xml);
        var restricted = new XmlSerializerOptions { AllowDtd = true };
        if (entity) restricted.MaxCharactersFromEntities = 2; else restricted.MaxCharactersInDocument = 8;
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(bytes, typeof(string), new ProbeContext(restricted))), entity ? ParserErrorCode.EntityLimit : ParserErrorCode.DocumentLimit, entity ? "XML expanded entity character limit exceeded." : "XML document character limit exceeded.");
        var relaxed = new XmlSerializerOptions { AllowDtd = true };
        if (utf16) { if (entity) relaxed.MaxCharactersFromEntities = 9; else relaxed.MaxCharactersInDocument = xml.Length; Assert.True(bytes.Length > (entity ? 9 : xml.Length)); }
        Assert.Equal("123456789", S.Deserialize(bytes, typeof(string), new ProbeContext(relaxed)));
    }

    [Fact]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Depth_limit_is_enforced_with_relaxed_control()
    {
        byte[] bytes = S.SerializeToUtf8Bytes(new Record { Children = [new Child { Name = "x" }] }, TestContext.Default.Options);
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(bytes, typeof(Record), new ProbeContext(new XmlSerializerOptions { MaxDepth = 2 }))), ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.");
        Assert.Equal("x", Assert.Single(Assert.IsType<Record>(S.Deserialize(bytes, typeof(Record), new ProbeContext(new XmlSerializerOptions { MaxDepth = 64 }))).Children).Name);
    }

    [Fact]
    public void Binding_errors_keep_reached_model_effects()
    {
        foreach ((string xml, string message) in new[] { ("<r/>", "Required member 'v' is missing."), ("<r><v>11</v><v>17</v></r>", "Duplicate member 'v'."), ("<r><unknown/></r>", "Unmapped XML member '{}unknown'.") })
        {
            int factories = 0, before = 0, after = 0;
            var info = new XmlTypeInfo(typeof(Base), "r", () => { factories++; return new Base(); }, [new XmlPropertyInfo("v", typeof(int), _ => throw new Exception(), (o,v) => ((Base)o).Value = (int)v!, XmlMemberKind.Element, "", true)], "", null, null, _ => before++, _ => after++);
            var options = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
            var context = new ProbeContext(options, _ => info);
            Assert.Contains(message, Assert.Throws<XmlProcessingException>(() => S.Deserialize(Encoding.UTF8.GetBytes(xml), typeof(Base), context)).Message);
            Assert.Equal(1, factories); Assert.Equal(1, before); Assert.Equal(0, after); Assert.True(options.IsReadOnly);
        }
    }

    [Fact]
    public void DTD_and_late_document_errors_preserve_effect_order()
    {
        var trace = new List<string>(); var info = new XmlTypeInfo(typeof(Base), "r", () => { trace.Add("factory"); return new Base(); },
            [new XmlPropertyInfo("v", typeof(int), _ => throw new Exception(), (o,v) => { trace.Add("set"); ((Base)o).Value = (int)v!; })], "", null, null,
            _ => trace.Add("before"), _ => trace.Add("after"));
        var context = new ProbeContext(resolver: _ => info);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize("<!DOCTYPE r [<!ENTITY e 'x'>]><r/>"u8, typeof(Base), context)); Assert.Empty(trace);
        byte[] late = Encoding.UTF8.GetBytes("<r><v>17</v></r>" + new string(' ', 200_000) + "<broken");
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(late, typeof(Base), context));
        Assert.Equal(new[] { "factory", "before", "set", "after" }, trace, StringComparer.Ordinal);
    }

    private static Type InvalidType(string kind) => kind switch
    { "void" => typeof(void), "open" => typeof(List<>), "generic parameter" => typeof(List<>).GetGenericArguments()[0], "byref" => typeof(int).MakeByRefType(), "pointer" => typeof(int).MakePointerType(), "function-pointer" => FunctionPointer(), _ => typeof(Span<int>) };
    private static Type FunctionPointer()
    {
        var c = CSharpCompilation.Create("ContextSpanFunctionPointer", [CSharpSyntaxTree.ParseText("public unsafe class Holder { public delegate*<void> Value; }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        using var stream = new MemoryStream(); Assert.True(c.Emit(stream).Success);
        var type = Assembly.Load(stream.ToArray()).GetType("Holder")!.GetField("Value")!.FieldType; Assert.True(type.IsFunctionPointer); return type;
    }
    private sealed class Base { public int Value; }
    private sealed class ProbeContext : XmlSerializerContext
    {
        private readonly Func<XmlSerializerOptions?> _factory; private readonly Func<Type, XmlTypeInfo?> _resolver;
        internal int FactoryCalls, Queries; internal bool OptionsCreated;
        internal ProbeContext(XmlSerializerOptions? options = null, Func<Type, XmlTypeInfo?>? resolver = null, Func<XmlSerializerOptions?>? factory = null) : base(options)
        { _resolver = resolver ?? (_ => TestContext.Default.GetTypeInfo(_)); _factory = factory ?? (() => null); }
        protected override XmlSerializerOptions? CreateGeneratedOptions() { Interlocked.Increment(ref FactoryCalls); OptionsCreated = true; return _factory(); }
        public override XmlTypeInfo? GetTypeInfo(Type type) { Interlocked.Increment(ref Queries); return _resolver(type); }
    }
    private sealed class IntConverter : XmlConverter<int>
    {
        public int Reads, Writes; public XmlSerializerOptions? Options;
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Options = options; return XmlConvert.ToInt32(reader.ReadElementContentAsString()); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { Writes++; }
    }
}
