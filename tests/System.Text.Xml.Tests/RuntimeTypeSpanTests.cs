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

public sealed class RuntimeTypeSpanTests
{
    [Fact]
    public void Public_signature_and_warnings_are_exact()
    {
        var method = typeof(S).GetMethod(nameof(S.Deserialize), BindingFlags.Public | BindingFlags.Static, null,
            [typeof(ReadOnlySpan<byte>), typeof(Type), typeof(XmlSerializerOptions)], null)!;
        Assert.NotNull(method); Assert.False(method.IsGenericMethod); Assert.Equal(typeof(object), method.ReturnType);
        Assert.Equal(new[] { "utf8Xml", "returnType", "options" }, method.GetParameters().Select(p => p.Name), StringComparer.Ordinal);
        var p = method.GetParameters();
        Assert.False(p[0].IsOptional); Assert.False(p[1].IsOptional); Assert.True(p[2].IsOptional); Assert.Null(p[2].DefaultValue);
        var n = new NullabilityInfoContext();
        Assert.Equal(NullabilityState.NotNull, n.Create(p[0]).ReadState);
        Assert.Equal(NullabilityState.NotNull, n.Create(p[1]).ReadState);
        Assert.Equal(NullabilityState.Nullable, n.Create(p[2]).ReadState);
        Assert.Equal(NullabilityState.Nullable, n.Create(method.ReturnParameter).ReadState);
        Assert.Equal("Nested XML contracts may reflect over members removed by trimming.", method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message);
        Assert.Equal("XML collection construction and nested contracts may require runtime code generation.", method.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message);
    }

    [Theory]
    [InlineData("void")][InlineData("open")][InlineData("generic parameter")][InlineData("byref")]
    [InlineData("pointer")][InlineData("byreflike")][InlineData("function-pointer")]
    public void Invalid_type_is_rejected_before_options_prepare(string kind)
    {
        Type type = kind switch { "void" => typeof(void), "open" => typeof(List<>), "generic parameter" => typeof(List<>).GetGenericArguments()[0],
            "byref" => typeof(int).MakeByRefType(), "pointer" => typeof(int).MakePointerType(),
            "function-pointer" => FunctionPointer(), _ => typeof(Span<int>) };
        int calls = 0;
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; throw new Exception(); }) };
        Assert.Equal($"'{type}' cannot be used as an XML metadata root.", Assert.Throws<NotSupportedException>(() => S.Deserialize("<x/>"u8, type, options)).Message);
        Assert.False(options.IsReadOnly); Assert.Equal(0, calls);
    }

    [Fact]
    public void Null_type_and_null_default_options()
    {
        var options = new XmlSerializerOptions();
        Assert.Equal("returnType", Assert.Throws<ArgumentNullException>(() => S.Deserialize("<Int32>17</Int32>"u8, (Type)null!, options)).ParamName);
        Assert.False(options.IsReadOnly);
        Assert.Equal(17, S.Deserialize("<Int32>17</Int32>"u8, typeof(int)));
        Assert.Equal(17, S.Deserialize("<Int32>17</Int32>"u8, typeof(int), (XmlSerializerOptions?)null));
    }

    [Fact]
    public void Exact_slice_and_input_ownership()
    {
        byte[] whole = "noise<Int32>17</Int32>tail"u8.ToArray(); byte[] before = (byte[])whole.Clone();
        Assert.Equal(17, S.Deserialize(whole.AsSpan(5, 17), typeof(int)));
        Assert.Equal(before, whole);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(ReadOnlySpan<byte>.Empty, typeof(int)));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(default(ReadOnlySpan<byte>), typeof(int)));
    }

    [Theory]
    [InlineData(25)] [InlineData(4095)] [InlineData(4096)] [InlineData(4097)]
    public void Owned_span_capacity_boundaries_preserve_all_six_routes_and_exact_character_budget(int byteCount)
    {
        string tail = new('x', byteCount - 25);
        string xml = "<String>Ω😀\r\n" + tail + "</String>";
        string expected = "Ω😀\n" + tail;
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        Assert.Equal(byteCount, bytes.Length);
        var options = new XmlSerializerOptions { MaxCharactersInDocument = xml.Length };
        var info = new XmlTypeInfo<string>("String", null, []);
        var context = new TestContext(new XmlSerializerOptions { MaxCharactersInDocument = xml.Length });
        Assert.Equal(expected, S.Deserialize<string>(bytes.AsSpan(), options));
        Assert.Equal(expected, S.Deserialize(bytes.AsSpan(), typeof(string), options));
        Assert.Equal(expected, S.Deserialize(bytes.AsSpan(), options, info));
        Assert.Equal(expected, S.Deserialize(bytes.AsSpan(), options, (XmlTypeInfo)info));
        Assert.Equal(expected, S.Deserialize<string>(bytes.AsSpan(), context));
        Assert.Equal(expected, S.Deserialize(bytes.AsSpan(), typeof(string), context));
        using var stream = new MemoryStream(bytes, writable: false);
        Assert.Equal(expected, S.Deserialize<string>(stream, options));
        Assert.True(stream.CanRead);
    }

    [Fact]
    public void Resolver_mutation_after_copy_cannot_change_parser_input()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("<r><v>17</v></r>" + new string(' ', 200_000));
        var info = new XmlTypeInfo(typeof(Model), "r", () => { bytes.AsSpan().Fill((byte)'x'); return new Model(); }, [
            new XmlPropertyInfo("v", typeof(int), _ => throw new Exception("read must not get"), (o,v) => ((Model)o).Value = (int)v!)
        ], "");
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info) };
        var result = Assert.IsType<Model>(S.Deserialize(bytes, typeof(Model), options));
        Assert.Equal(17, result.Value); Assert.All(bytes, b => Assert.Equal((byte)'x', b));
    }

    [Fact]
    public void Generated_context_and_scalar_wire_shape()
    {
        var options = TestContext.Default.Options;
        var value = new Record { Id = 11, Count = 17, Label = "Ω😀<&\r\n", Numbers = [17] };
        var bytes = S.SerializeToUtf8Bytes(value, options);
        var result = Assert.IsType<Record>(S.Deserialize(bytes, typeof(Record), options));
        Assert.Equal(11, result.Id); Assert.Equal(17, result.Count); Assert.Equal(value.Label, result.Label); Assert.Equal(new[] { 17 }, result.Numbers);
        var reflected = Assert.IsType<Record>(S.Deserialize(bytes, typeof(Record), new XmlSerializerOptions()));
        Assert.Equal(11, reflected.Id); Assert.Equal(17, reflected.Count); Assert.Equal(value.Label, reflected.Label);
        Assert.Equal("<Int32>17</Int32>", Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(17, typeof(int))));
        Assert.Equal(17, S.Deserialize("<Int32>17</Int32>"u8, typeof(int), options));
    }

    [Fact]
    public void Selected_type_and_actual_options_reach_converter_and_cache()
    {
        var converter = new IntConverter(); var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => throw new Exception("must not resolve")) };
        options.Converters.Add(converter);
        Assert.Equal(17, S.Deserialize("<Int32>17</Int32>"u8, typeof(int), options));
        Assert.Same(options, converter.Options); Assert.Equal(1, converter.Reads); Assert.Equal(0, converter.Writes); Assert.True(options.IsReadOnly);
    }

    [Fact]
    public void Selected_custom_definition_is_cached_and_resolver_fault_is_cached()
    {
        int calls = 0, factories = 0, sets = 0; var trace = new List<string>();
        Func<object> factory = () => { factories++; trace.Add("factory"); return new Model(); };
        var info = new XmlTypeInfo(typeof(Model), "r", factory, [new XmlPropertyInfo("v", typeof(int), _ => throw new Exception("read must not get"),
            (o,v) => { sets++; trace.Add("set"); ((Model)o).Value = (int)v!; })], "", null, null,
            o => trace.Add("before:" + ((Model)o).Value), o => trace.Add("after:" + ((Model)o).Value));
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(t => { calls++; Assert.Equal(typeof(Model), t); return info; }) };
        Assert.Equal(17, Assert.IsType<Model>(S.Deserialize("<r><v>17</v></r>"u8, typeof(Model), options)).Value);
        Assert.Same(info, options.GetTypeInfo(typeof(Model))); Assert.Same(factory, info.CreateObject); Assert.Equal(1, calls);
        Assert.Equal(1, factories); Assert.Equal(1, sets); Assert.Equal(new[] { "factory", "before:0", "set", "after:17" }, trace, StringComparer.Ordinal);
        Assert.Equal(17, Assert.IsType<Model>(S.Deserialize("<r><v>17</v></r>"u8, typeof(Model), options)).Value);
        Assert.Equal(1, calls); Assert.Equal(2, factories); Assert.Equal(2, sets);
        int faults = 0; var exception = new InvalidOperationException("selected fault");
        var bad = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { faults++; throw exception; }) };
        Assert.Same(exception, Assert.Throws<InvalidOperationException>(() => S.Deserialize("<r/>"u8, typeof(Model), bad)));
        Assert.Same(exception, Assert.Throws<InvalidOperationException>(() => bad.GetTypeInfo(typeof(Model)))); Assert.Equal(1, faults);
    }

    [Theory]
    [InlineData("utf8")][InlineData("utf8bom")][InlineData("utf16le")][InlineData("utf16be")][InlineData("latin1")]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Native_encoding_detection(string profile)
    {
        Encoding encoding = profile switch { "utf16le" => Encoding.Unicode, "utf16be" => Encoding.BigEndianUnicode, "latin1" => Encoding.Latin1, _ => new UTF8Encoding(string.Equals(profile, "utf8bom", StringComparison.Ordinal)) };
        string xml = (string.Equals(profile, "latin1", StringComparison.Ordinal) ? "<?xml version='1.0' encoding='iso-8859-1'?>" : "") + "<String>" + (profile is "utf16le" or "utf16be" ? "Ω😀" : "é") + "</String>";
        byte[] bytes = encoding.GetPreamble().Concat(encoding.GetBytes(xml)).ToArray();
        // Retain the Latin1 row/value through the genuine historical reader, not a shipping fallback.
        if (string.Equals(profile, "latin1", StringComparison.Ordinal))
        {
            using var historicalInput = new MemoryStream(bytes, writable: false);
            using (var historical = HistoricalNativeReaderFactory.CreateReader(historicalInput, new XmlSerializerOptions()))
            {
                Assert.Equal(CoreXmlNodeType.Element, historical.MoveToContent());
                Assert.Equal("String", historical.LocalName); Assert.Empty(historical.NamespaceURI);
                Assert.Equal(profile is "utf16le" or "utf16be" ? "Ω😀" : "é", historical.ReadElementContentAsString());
                Assert.Equal(CoreXmlNodeType.None, historical.MoveToContent());
                Assert.True(historical.EOF);
            }
            Assert.True(historicalInput.CanRead);
            AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(bytes, typeof(string), new XmlSerializerOptions())), ParserErrorCode.UnsupportedEncoding, "The public byte reader supports only UTF-8 and UTF-16 encoding declarations.");
        }
        else Assert.Equal(profile is "utf16le" or "utf16be" ? "Ω😀" : "é", S.Deserialize(bytes, typeof(string), new XmlSerializerOptions()));
    }

    [Theory]
    [InlineData("utf-8")][InlineData("utf-16")][InlineData("utf-16BE")]
    public void Default_span_accepts_supported_encoding_declarations(string declaration)
    {
        Encoding encoding = declaration switch { "utf-16" => Encoding.Unicode, "utf-16BE" => Encoding.BigEndianUnicode, _ => Encoding.UTF8 };
        byte[] bytes = encoding.GetPreamble().Concat(encoding.GetBytes($"<?xml version='1.0' encoding='{declaration}'?><String>éΩ😀</String>")).ToArray();
        Assert.Equal("éΩ😀", S.Deserialize(bytes, typeof(string)));
    }

    [Fact]
    // Owned failures retain the exact parser reason; legacy method identity is unchanged.
    public void Default_span_rejects_unsupported_Latin1_declaration()
    {
        byte[] bytes = Encoding.Latin1.GetBytes("<?xml version='1.0' encoding='iso-8859-1'?><String>é</String>");
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(bytes, typeof(string))), ParserErrorCode.UnsupportedEncoding, "The public byte reader supports only UTF-8 and UTF-16 encoding declarations.");
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public void Malformed_utf_encodings_fail(bool utf16)
    {
        byte[] bytes = utf16 ? Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("<String>" )).Concat(new byte[] { 0, 0xd8 }).Concat(Encoding.Unicode.GetBytes("</String>")).ToArray()
            : [60,83,116,114,105,110,103,62,0xc0,0xaf,60,47,83,116,114,105,110,103,62];
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(bytes, typeof(string)));
    }

    [Fact]
    // Owned failures retain the exact parser reason; legacy method identity is unchanged.
    public void Dtd_and_document_security_are_preserved()
    {
        byte[] internalDtd = "<!DOCTYPE String [<!ENTITY e 'ok'>]><String>&e;</String>"u8.ToArray();
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(internalDtd, typeof(string)));
        Assert.Equal("ok", S.Deserialize(internalDtd, typeof(string), new XmlSerializerOptions { AllowDtd = true }));
        byte[] external = "<!DOCTYPE String SYSTEM 'urn:blocked'><String>ok</String>"u8.ToArray();
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(external, typeof(string), new XmlSerializerOptions { AllowDtd = true })), ParserErrorCode.ExternalResource, "External XML entities and DTDs are not permitted.");
        byte[] entity = "<!DOCTYPE String [<!ENTITY e SYSTEM 'urn:blocked'>]><String>&e;</String>"u8.ToArray();
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(entity, typeof(string), new XmlSerializerOptions { AllowDtd = true })), ParserErrorCode.ExternalResource, "External XML entities and DTDs are not permitted.");
        foreach (string bad in new[] { "<String>a</String><String>b</String>", "<String>a</String><", "<String>" })
            Assert.Throws<XmlProcessingException>(() => S.Deserialize(Encoding.UTF8.GetBytes(bad), typeof(string)));
    }

    [Fact]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Depth_and_document_quota_failure_and_relaxed_control()
    {
        byte[] xml = S.SerializeToUtf8Bytes(new Record { Children = [new Child { Name = "x" }] }, TestContext.Default.Options);
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml, typeof(Record), new XmlSerializerOptions { MaxDepth = 2 })), ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.");
        Assert.IsType<Record>(S.Deserialize(xml, typeof(Record), new XmlSerializerOptions { MaxDepth = 64 }));
        byte[] text = "<String>123456789</String>"u8.ToArray();
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(text, typeof(string), new XmlSerializerOptions { MaxCharactersInDocument = 8 })), ParserErrorCode.DocumentLimit, "XML document character limit exceeded.");
        Assert.Equal("123456789", S.Deserialize(text, typeof(string), new XmlSerializerOptions()));
    }

    [Theory]
    [InlineData("scalar")] [InlineData("nullable")] [InlineData("nil")]
    [InlineData("array")] [InlineData("list")] [InlineData("dictionary")]
    public void Declared_shapes_use_existing_contracts(string kind)
    {
        (object? Value, Type Type) profile = kind switch {
            "scalar" => (11, typeof(int)), "nullable" => (17, typeof(int?)), "nil" => (null, typeof(string)),
            "array" => (new[] { 11, 17 }, typeof(int[])), "list" => (new List<int> { 11, 17 }, typeof(IList<int>)),
            _ => (new Dictionary<string, int>(StringComparer.Ordinal) { ["Ω<&"] = 17 }, typeof(Dictionary<string, int>))
        };
        var bytes = S.SerializeToUtf8Bytes(profile.Value, profile.Type, new XmlSerializerOptions());
        var copy = S.Deserialize(bytes, profile.Type, new XmlSerializerOptions());
        if (kind is "scalar" or "nullable") Assert.Equal(profile.Value, copy);
        else if (string.Equals(kind, "nil", StringComparison.Ordinal)) Assert.Null(copy);
        else if (string.Equals(kind, "dictionary", StringComparison.Ordinal)) Assert.Equal(17, Assert.IsType<Dictionary<string, int>>(copy)["Ω<&"]);
        else Assert.Equal(new[] { 11, 17 }, Assert.IsAssignableFrom<IEnumerable<int>>(copy));
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Document_and_entity_quotas_keep_character_units(bool entity, bool utf16)
    {
        string xml = entity ? "<!DOCTYPE String [<!ENTITY e '123456789'>]><String>&e;</String>" : "<String>123456789</String>";
        byte[] bytes = utf16 ? Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(xml)).ToArray() : Encoding.UTF8.GetBytes(xml);
        var restricted = new XmlSerializerOptions { AllowDtd = true };
        if (entity) restricted.MaxCharactersFromEntities = 2; else restricted.MaxCharactersInDocument = 8;
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(bytes, typeof(string), restricted)), entity ? ParserErrorCode.EntityLimit : ParserErrorCode.DocumentLimit, entity ? "XML expanded entity character limit exceeded." : "XML document character limit exceeded.");
        var relaxed = new XmlSerializerOptions { AllowDtd = true };
        if (utf16)
        {
            // A finite UTF-16 control, not an encoding-independent UTF-8 bootstrap-boundary promise.
            if (entity) relaxed.MaxCharactersFromEntities = 9; else relaxed.MaxCharactersInDocument = xml.Length;
            Assert.True(bytes.Length > (entity ? 9 : xml.Length));
        }
        Assert.Equal("123456789", S.Deserialize(bytes, typeof(string), relaxed));
    }

    [Theory]
    [InlineData("<r/>", "Required member 'v' is missing.")]
    [InlineData("<r><v>11</v><v>17</v></r>", "Duplicate member 'v'.")]
    [InlineData("<r><unknown/></r>", "Unmapped XML member '{}unknown'.")]
    public void Binding_errors_preserve_model_effects(string xml, string message)
    {
        int factories = 0, before = 0, after = 0;
        var info = new XmlTypeInfo(typeof(Model), "r", () => { factories++; return new Model(); }, [
            new XmlPropertyInfo("v", typeof(int), _ => throw new Exception("read must not get"),
                (o,v) => ((Model)o).Value = (int)v!, XmlMemberKind.Element, "", true)
        ], "", null, null, _ => before++, _ => after++);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info), UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        Assert.Contains(message, Assert.Throws<XmlProcessingException>(() => S.Deserialize(Encoding.UTF8.GetBytes(xml), typeof(Model), options)).Message);
        Assert.Equal(1, factories); Assert.Equal(1, before); Assert.Equal(0, after); Assert.True(options.IsReadOnly);
    }

    [Theory]
    [InlineData("<r xmlns='wrong'/>")] [InlineData("<wrong xmlns='urn:selected'/>")]
    public void Root_expanded_name_is_authoritative(string xml)
    {
        int factories = 0;
        var info = new XmlTypeInfo(typeof(Model), "r", () => { factories++; return new Model(); }, [], "urn:selected");
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info) };
        Assert.Contains("Expected root '{urn:selected}r'.", Assert.Throws<XmlProcessingException>(() => S.Deserialize(Encoding.UTF8.GetBytes(xml), typeof(Model), options)).Message);
        Assert.Equal(0, factories);
    }

    [Fact]
    public void DTD_denial_precedes_model_effects()
    {
        int models = 0;
        var info = new XmlTypeInfo(typeof(Model), "r", () => { models++; return new Model(); }, [], "", null, null, _ => models++, _ => models++);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info) };
        Assert.Contains("DTD", Assert.Throws<XmlProcessingException>(() => S.Deserialize("<!DOCTYPE r [<!ENTITY e 'x'>]><r/>"u8, typeof(Model), options)).Message);
        Assert.Equal(0, models);
    }

    [Fact]
    public void Completed_model_effects_are_not_rolled_back_after_late_document_error()
    {
        var trace = new List<string>();
        var info = new XmlTypeInfo(typeof(Model), "r", () => { trace.Add("factory"); return new Model(); }, [
            new XmlPropertyInfo("v", typeof(int), _ => throw new Exception("read must not get"), (o,v) => { trace.Add("set"); ((Model)o).Value = (int)v!; })
        ], "", null, null, _ => trace.Add("before"), _ => trace.Add("after"));
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info) };
        var bytes = Encoding.UTF8.GetBytes("<r><v>17</v></r>" + new string(' ', 200_000) + "<broken");
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(bytes, typeof(Model), options));
        Assert.Equal(new[] { "factory", "before", "set", "after" }, trace, StringComparer.Ordinal);
    }

    private static Type FunctionPointer()
    {
        var c = CSharpCompilation.Create("SpanFunctionPointer", [CSharpSyntaxTree.ParseText("public unsafe class Holder { public delegate*<void> Value; }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        using var stream = new MemoryStream(); Assert.True(c.Emit(stream).Success);
        var type = Assembly.Load(stream.ToArray()).GetType("Holder")!.GetField("Value")!.FieldType;
        Assert.True(type.IsFunctionPointer); return type;
    }
    private sealed class Model { public int Value; }
    private sealed class Resolver(Func<Type, XmlTypeInfo?> f) : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type t) => f(t); }
    private sealed class IntConverter : XmlConverter<int>
    {
        public int Reads, Writes; public XmlSerializerOptions? Options;
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Options = options; return XmlConvert.ToInt32(reader.ReadElementContentAsString()); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { Writes++; writer.WriteString(XmlConvert.ToString(value)); }
    }
}
