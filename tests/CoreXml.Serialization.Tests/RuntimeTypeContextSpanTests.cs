using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Internal.Reader;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XmlTools.Shared.HistoricalNativeReader;
using static CoreXml.Tests.OwnedReaderFailureAssertions;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class RuntimeTypeContextSpanTests
{

    [Test]
    public void Public_signature_and_warning_contract_are_exact()
    {
        var method = typeof(S).GetMethod(nameof(S.Deserialize), BindingFlags.Public | BindingFlags.Static, null,
            [typeof(ReadOnlySpan<byte>), typeof(Type), typeof(XmlSerializerContext)], null)!;
        method.ShouldNotBeNull(); method.IsGenericMethod.ShouldBeFalse(); method.ReturnType.ShouldBe(typeof(object));
        var p = method.GetParameters(); NUnit.Framework.Assert.That(p.Select(x => x.Name), Is.EqualTo(new[] { "utf8Xml", "returnType", "context" }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
        p.ShouldAllMatch(x => { x.IsOptional.ShouldBeFalse(); x.HasDefaultValue.ShouldBeFalse(); });
        var n = new NullabilityInfoContext();
        n.Create(p[0]).ReadState.ShouldBe(NullabilityState.NotNull); n.Create(p[1]).ReadState.ShouldBe(NullabilityState.NotNull);
        n.Create(p[2]).ReadState.ShouldBe(NullabilityState.NotNull); n.Create(method.ReturnParameter).ReadState.ShouldBe(NullabilityState.Nullable);
        method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>().ShouldBeNull();
        method.GetCustomAttribute<RequiresDynamicCodeAttribute>().ShouldBeNull();
    }

    [Test]
    public void Type_null_precedes_context_null_and_context_null_precedes_invalid_type()
    {
        var context = new ProbeContext(factory: () => throw new Exception("must not run"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize("<Int32>17</Int32>"u8, (Type)null!, (XmlSerializerContext)null!)).ParamName.ShouldBe("returnType");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize("<Int32>17</Int32>"u8, (Type)null!, context)).ParamName.ShouldBe("returnType");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize("<x/>"u8, typeof(void), (XmlSerializerContext)null!)).ParamName.ShouldBe("context");
        (context.FactoryCalls + context.Queries).ShouldBe(0); context.OptionsCreated.ShouldBeFalse();
    }
    [TestCase("void")][TestCase("open")][TestCase("generic parameter")][TestCase("byref")]
    [TestCase("pointer")][TestCase("byreflike")][TestCase("function-pointer")]
    public void Invalid_root_fails_before_lazy_options(string kind)
    {
        Type type = InvalidType(kind); var context = new ProbeContext(factory: () => throw new Exception("must not run"));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<x/>"u8, type, context)).Message.ShouldBe($"'{type}' cannot be used as an XML metadata root.");
        (context.FactoryCalls + context.Queries).ShouldBe(0); context.OptionsCreated.ShouldBeFalse();
    }

    [Test]
    public void Default_context_options_and_empty_spans_use_normal_parser_errors()
    {
        S.Deserialize("<Int32>17</Int32>"u8, typeof(int), new ProbeContext()).ShouldBe(17);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => DeserializeEmpty());
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(default(ReadOnlySpan<byte>), typeof(int), new ProbeContext()));
    }
    private static object? DeserializeEmpty() => S.Deserialize(ReadOnlySpan<byte>.Empty, typeof(int), new ProbeContext());

    [Test]
    public void Copy_is_exact_slice_and_preserves_original_storage()
    {
        byte[] bytes = "noise<Int32>17</Int32>tail"u8.ToArray(), before = (byte[])bytes.Clone();
        S.Deserialize(bytes.AsSpan(5, 17), typeof(int), new ProbeContext()).ShouldBe(17); bytes.ShouldBe(before);
    }

    [Test]
    public void Lazy_options_mutate_before_copy_and_model_factory_mutation_cannot_change_copy()
    {
        byte[] source = Encoding.UTF8.GetBytes("<r><v>11</v></r>" + new string(' ', 200_000) + "outside");
        var info = new XmlTypeInfo(typeof(Base), "r", () => { source.AsSpan().Fill((byte)'x'); return new Base(); }, [
            new XmlPropertyInfo("v", typeof(int), _ => throw new Exception("getter"), (o,v) => ((Base)o).Value = (int)v!)
        ]);
        // Lazy options mutate before copying; the later model factory overwrites the original, not the owned copy.
        var generated = new ProbeContext(resolver: _ => info, factory: () => { source[6] = (byte)'1'; source[7] = (byte)'7'; return new XmlSerializerOptions(); });
        var result = S.Deserialize(source.AsSpan(0, source.Length - 7), typeof(Base), generated).ShouldBeOfType<Base>();
        result.Value.ShouldBe(17); source.ShouldAllMatch(b => b.ShouldBe((byte)'x')); generated.FactoryCalls.ShouldBe(1); generated.Queries.ShouldBe(1);
    }

    [Test]
    public void Supplied_options_are_exact_authority_and_skip_factory()
    {
        var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = false, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        var context = new ProbeContext(options, factory: () => throw new Exception("bypass"));
        S.Deserialize("<Int32>17</Int32>"u8, typeof(int), context).ShouldBe(17);
        context.Options.ShouldBeSameAs(options); options.TypeInfoResolver.ShouldBeSameAs(context); options.IsReadOnly.ShouldBeTrue();
        options.PropertyNameCaseInsensitive.ShouldBeFalse(); context.FactoryCalls.ShouldBe(0);
    }

    [Test]
    public void Supplied_false_and_lazy_true_case_settings_are_not_merged()
    {
        var info = new XmlTypeInfo(typeof(Base), "b", () => new Base(), [new XmlPropertyInfo("Value", typeof(int), _ => throw new Exception(), (o,v) => ((Base)o).Value = (int)v!)]);
        var supplied = new XmlSerializerOptions { PropertyNameCaseInsensitive = false, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        var exact = new ProbeContext(supplied, _ => info, () => throw new Exception("bypass"));
        byte[] input = "<b><value>17</value></b>"u8.ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(input, typeof(Base), exact)).Message.ShouldContain("Unmapped XML member '{}value'.",Shouldly.Case.Sensitive);
        exact.Options.ShouldBeSameAs(supplied); supplied.IsReadOnly.ShouldBeTrue(); exact.FactoryCalls.ShouldBe(0);
        var lazy = new ProbeContext(resolver: _ => info, factory: () => new XmlSerializerOptions { PropertyNameCaseInsensitive = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow });
        S.Deserialize(input, typeof(Base), lazy).ShouldBeOfType<Base>().Value.ShouldBe(17);
        lazy.Options.PropertyNameCaseInsensitive.ShouldBeTrue(); lazy.Options.TypeInfoResolver.ShouldBeSameAs(lazy); lazy.FactoryCalls.ShouldBe(1);
    }

    [Test]
    public void Actual_context_metadata_effects_and_successful_cache_are_retained()
    {
        int factories = 0, sets = 0, reads = 0, predicates = 0; var trace = new List<string>();
        Func<object> create = () => { factories++; trace.Add("factory"); return new Base(); };
        var info = new XmlTypeInfo(typeof(Base), "selected", create, [new XmlPropertyInfo("v", typeof(int), _ => { reads++; throw new Exception("read"); },
            (o,v) => { sets++; trace.Add("set"); ((Base)o).Value = (int)v!; }, XmlMemberKind.Element, "", false, 0,
            (_,_) => { predicates++; throw new Exception("write predicate"); })], "", null, null,
            o => trace.Add("before:" + ((Base)o).Value), o => trace.Add("after:" + ((Base)o).Value));
        var context = new ProbeContext(resolver: t => { t.ShouldBe(typeof(Base)); return info; });
        var result = S.Deserialize("<selected><v>17</v></selected>"u8, typeof(Base), context).ShouldBeOfType<Base>();
        result.Value.ShouldBe(17); NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "factory", "before:0", "set", "after:17" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        (reads + predicates).ShouldBe(0); info.CreateObject.ShouldBeSameAs(create); context.Options.GetTypeInfo(typeof(Base)).ShouldBeSameAs(info);
        context.Queries.ShouldBe(1); factories.ShouldBe(1); sets.ShouldBe(1);
        S.Deserialize("<selected><v>17</v></selected>"u8, typeof(Base), context).ShouldBeOfType<Base>().Value.ShouldBe(17);
        context.Queries.ShouldBe(1); factories.ShouldBe(2); sets.ShouldBe(2);
    }

    [Test]
    public void Lazy_factory_fault_is_cached()
    {
        int calls = 0; var fault = new InvalidOperationException("factory sentinel");
        var context = new ProbeContext(factory: () => { calls++; throw fault; });
        for (int i = 0; i < 2; i++) ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize("<Int32>17</Int32>"u8, typeof(int), context)).ShouldBeSameAs(fault);
        calls.ShouldBe(1); context.Queries.ShouldBe(0);
    }

    [Test]
    public void Resolver_fault_miss_and_wrong_type_are_cached_without_fallback()
    {
        var fault = new InvalidOperationException("resolver"); int calls = 0;
        var bad = new ProbeContext(resolver: _ => { calls++; throw fault; });
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize("<r/>"u8, typeof(Base), bad)).ShouldBeSameAs(fault);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => bad.Options.GetTypeInfo(typeof(Base))).ShouldBeSameAs(fault); calls.ShouldBe(1);
        var miss = new ProbeContext(resolver: _ => null);
        var missing = ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<r/>"u8, typeof(Base), miss));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => miss.Options.GetTypeInfo(typeof(Base))).ShouldBeSameAs(missing); miss.Queries.ShouldBe(1);
        var wrong = new ProbeContext(resolver: _ => new XmlTypeInfo(typeof(string), "wrong", null, []));
        var error = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize("<r/>"u8, typeof(Base), wrong));
        error.Message.ShouldBe("Resolver returned metadata for a different type.");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => wrong.Options.GetTypeInfo(typeof(Base))).ShouldBeSameAs(error); wrong.Queries.ShouldBe(1);
    }

    [Test]
    public void Converter_uses_actual_options_without_resolver_query()
    {
        var converter = new IntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var context = new ProbeContext(options, resolver: _ => throw new Exception("converter should skip metadata"));
        S.Deserialize("<Int32>17</Int32>"u8, typeof(int), context).ShouldBe(17);
        converter.Options.ShouldBeSameAs(options); converter.Reads.ShouldBe(1); converter.Writes.ShouldBe(0); context.Queries.ShouldBe(0);
    }

    [Test]
    public void Generated_context_reads_complete_record_and_scalar_wire_shape()
    {
        var value = new Record { Id = 11, Count = 17, Label = "Ω😀<&\r\n", Numbers = [17] };
        byte[] bytes = S.SerializeToUtf8Bytes(value, TestContext.Default.Options);
        var result = S.Deserialize(bytes, typeof(Record), TestContext.Default).ShouldBeOfType<Record>();
        result.Id.ShouldBe(11); result.Count.ShouldBe(17); result.Label.ShouldBe(value.Label); result.Numbers.ShouldBe(new[] { 17 });
        S.Deserialize("<Int32>17</Int32>"u8, typeof(int), TestContext.Default).ShouldBe(17);
    }
    [TestCase("scalar")][TestCase("nullable")][TestCase("nil")][TestCase("array")][TestCase("list")][TestCase("dictionary")]
    public void Native_scalar_and_container_shapes(string shape)
    {
        (object? Value, Type Type) profile = shape switch {
            "scalar" => (11, typeof(int)), "nullable" => (17, typeof(int?)), "nil" => (null, typeof(string)),
            "array" => (new[] { 11, 17 }, typeof(int[])), "list" => (new List<int> { 11, 17 }, typeof(IList<int>)),
            _ => (new Dictionary<string, int>(StringComparer.Ordinal) { ["Ω<&"] = 17 }, typeof(Dictionary<string, int>)) };
        byte[] bytes = S.SerializeToUtf8Bytes(profile.Value, profile.Type, new XmlSerializerOptions());
        object? copy = S.Deserialize(bytes, profile.Type, new ProbeContext());
        if (shape is "scalar" or "nullable") copy.ShouldBe(profile.Value);
        else if (string.Equals(shape, "nil", StringComparison.Ordinal)) copy.ShouldBeNull();
        else if (string.Equals(shape, "dictionary", StringComparison.Ordinal)) copy.ShouldBeOfType<Dictionary<string, int>>()["Ω<&"].ShouldBe(17);
        else copy.ShouldBeAssignableTo<IEnumerable<int>>().ShouldBe(new[] { 11, 17 });
    }
    [TestCase("utf8")][TestCase("utf8bom")][TestCase("utf16le")][TestCase("utf16be")][TestCase("latin1")]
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
                historical.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
                historical.LocalName.ShouldBe("String"); historical.NamespaceURI.ShouldBeEmpty();
                historical.ReadElementContentAsString().ShouldBe(value);
                historical.MoveToContent().ShouldBe(CoreXmlNodeType.None);
                historical.EOF.ShouldBeTrue();
            }
            historicalInput.CanRead.ShouldBeTrue();
            AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(bytes, typeof(string), new ProbeContext(new XmlSerializerOptions()))), ParserErrorCode.UnsupportedEncoding, "The public byte reader supports only UTF-8 and UTF-16 encoding declarations.");
        }
        else S.Deserialize(bytes, typeof(string), new ProbeContext(new XmlSerializerOptions())).ShouldBe(value);
    }
    [TestCase("utf-8")][TestCase("utf-16")][TestCase("utf-16BE")]
    public void Default_context_span_accepts_supported_encoding_declarations(string declaration)
    {
        Encoding encoding = declaration switch { "utf-16" => Encoding.Unicode, "utf-16BE" => Encoding.BigEndianUnicode, _ => Encoding.UTF8 };
        byte[] bytes = encoding.GetPreamble().Concat(encoding.GetBytes($"<?xml version='1.0' encoding='{declaration}'?><String>éΩ😀</String>")).ToArray();
        S.Deserialize(bytes, typeof(string), new ProbeContext()).ShouldBe("éΩ😀");
    }

    [Test]
    // Owned failures retain the exact parser reason; legacy method identity is unchanged.
    public void Default_context_span_rejects_unsupported_Latin1_declaration()
    {
        byte[] bytes = Encoding.Latin1.GetBytes("<?xml version='1.0' encoding='iso-8859-1'?><String>é</String>");
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(bytes, typeof(string), new ProbeContext())), ParserErrorCode.UnsupportedEncoding, "The public byte reader supports only UTF-8 and UTF-16 encoding declarations.");
    }
    [TestCase(false)][TestCase(true)]
    public void Malformed_utf_encodings_fail(bool utf16)
    {
        byte[] bytes = utf16 ? Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("<String>" )).Concat(new byte[] { 0, 0xd8 }).Concat(Encoding.Unicode.GetBytes("</String>")).ToArray()
            : [60,83,116,114,105,110,103,62,0xc0,0xaf,60,47,83,116,114,105,110,103,62];
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(bytes, typeof(string), new ProbeContext()));
    }
    [TestCase("<String>a</String><String>b</String>")][TestCase("<String>a</String><")][TestCase("<String>")][TestCase("<String>a</String>\u0001")][TestCase("<wrong/>")]
    public void Full_document_and_root_errors(string xml) => ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(Encoding.UTF8.GetBytes(xml), typeof(string), TestContext.Default));

    [Test]
    public void Dtd_policy_precedes_factory_and_internal_entities_can_be_allowed()
    {
        int factories = 0; var info = new XmlTypeInfo(typeof(Base), "r", () => { factories++; return new Base(); }, []);
        var denied = new ProbeContext(resolver: _ => info);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<!DOCTYPE r [<!ENTITY e 'x'>]><r/>"u8, typeof(Base), denied)); factories.ShouldBe(0);
        S.Deserialize("<!DOCTYPE String [<!ENTITY e 'ok'>]><String>&e;</String>"u8, typeof(string), new ProbeContext(new XmlSerializerOptions { AllowDtd = true })).ShouldBe("ok");
    }
    [TestCase("<!DOCTYPE String SYSTEM 'urn:blocked'><String>x</String>")][TestCase("<!DOCTYPE String [<!ENTITY e SYSTEM 'urn:blocked'>]><String>&e;</String>")]
    // Owned failures retain the exact parser reason; legacy method identity is unchanged.
    public void External_subset_and_entity_are_rejected(string xml) => AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(Encoding.UTF8.GetBytes(xml), typeof(string), new ProbeContext(new XmlSerializerOptions { AllowDtd = true }))), ParserErrorCode.ExternalResource, "External XML entities and DTDs are not permitted.");
    [TestCase(false,false)][TestCase(false,true)][TestCase(true,false)][TestCase(true,true)]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Character_quotas_use_character_units(bool entity, bool utf16)
    {
        string xml = entity ? "<!DOCTYPE String [<!ENTITY e '123456789'>]><String>&e;</String>" : "<String>123456789</String>";
        byte[] bytes = utf16 ? Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(xml)).ToArray() : Encoding.UTF8.GetBytes(xml);
        var restricted = new XmlSerializerOptions { AllowDtd = true };
        if (entity) restricted.MaxCharactersFromEntities = 2; else restricted.MaxCharactersInDocument = 8;
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(bytes, typeof(string), new ProbeContext(restricted))), entity ? ParserErrorCode.EntityLimit : ParserErrorCode.DocumentLimit, entity ? "XML expanded entity character limit exceeded." : "XML document character limit exceeded.");
        var relaxed = new XmlSerializerOptions { AllowDtd = true };
        if (utf16) { if (entity) relaxed.MaxCharactersFromEntities = 9; else relaxed.MaxCharactersInDocument = xml.Length; (bytes.Length > (entity ? 9 : xml.Length)).ShouldBeTrue(); }
        S.Deserialize(bytes, typeof(string), new ProbeContext(relaxed)).ShouldBe("123456789");
    }

    [Test]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Depth_limit_is_enforced_with_relaxed_control()
    {
        byte[] bytes = S.SerializeToUtf8Bytes(new Record { Children = [new Child { Name = "x" }] }, TestContext.Default.Options);
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(bytes, typeof(Record), new ProbeContext(new XmlSerializerOptions { MaxDepth = 2 }))), ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.");
        S.Deserialize(bytes, typeof(Record), new ProbeContext(new XmlSerializerOptions { MaxDepth = 64 })).ShouldBeOfType<Record>().Children.ShouldHaveSingleItem().Name.ShouldBe("x");
    }

    [Test]
    public void Binding_errors_keep_reached_model_effects()
    {
        foreach ((string xml, string message) in new[] { ("<r/>", "Required member 'v' is missing."), ("<r><v>11</v><v>17</v></r>", "Duplicate member 'v'."), ("<r><unknown/></r>", "Unmapped XML member '{}unknown'.") })
        {
            int factories = 0, before = 0, after = 0;
            var info = new XmlTypeInfo(typeof(Base), "r", () => { factories++; return new Base(); }, [new XmlPropertyInfo("v", typeof(int), _ => throw new Exception(), (o,v) => ((Base)o).Value = (int)v!, XmlMemberKind.Element, "", true)], "", null, null, _ => before++, _ => after++);
            var options = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
            var context = new ProbeContext(options, _ => info);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(Encoding.UTF8.GetBytes(xml), typeof(Base), context)).Message.ShouldContain(message,Shouldly.Case.Sensitive);
            factories.ShouldBe(1); before.ShouldBe(1); after.ShouldBe(0); options.IsReadOnly.ShouldBeTrue();
        }
    }

    [Test]
    public void DTD_and_late_document_errors_preserve_effect_order()
    {
        var trace = new List<string>(); var info = new XmlTypeInfo(typeof(Base), "r", () => { trace.Add("factory"); return new Base(); },
            [new XmlPropertyInfo("v", typeof(int), _ => throw new Exception(), (o,v) => { trace.Add("set"); ((Base)o).Value = (int)v!; })], "", null, null,
            _ => trace.Add("before"), _ => trace.Add("after"));
        var context = new ProbeContext(resolver: _ => info);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<!DOCTYPE r [<!ENTITY e 'x'>]><r/>"u8, typeof(Base), context)); trace.ShouldBeEmpty();
        byte[] late = Encoding.UTF8.GetBytes("<r><v>17</v></r>" + new string(' ', 200_000) + "<broken");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(late, typeof(Base), context));
        NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "factory", "before", "set", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }

    private static Type InvalidType(string kind) => kind switch
    { "void" => typeof(void), "open" => typeof(List<>), "generic parameter" => typeof(List<>).GetGenericArguments()[0], "byref" => typeof(int).MakeByRefType(), "pointer" => typeof(int).MakePointerType(), "function-pointer" => FunctionPointer(), _ => typeof(Span<int>) };
    private static Type FunctionPointer()
    {
        var c = CSharpCompilation.Create("ContextSpanFunctionPointer", [CSharpSyntaxTree.ParseText("public unsafe class Holder { public delegate*<void> Value; }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        using var stream = new MemoryStream(); c.Emit(stream).Success.ShouldBeTrue();
        var type = Assembly.Load(stream.ToArray()).GetType("Holder")!.GetField("Value")!.FieldType; type.IsFunctionPointer.ShouldBeTrue(); return type;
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
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { Writes++; }
    }
}
