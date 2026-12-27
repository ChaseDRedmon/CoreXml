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

public sealed class RuntimeTypeSpanTests
{
    [Test]
    public void Public_signature_and_warnings_are_exact()
    {
        var method = typeof(S).GetMethod(nameof(S.Deserialize), BindingFlags.Public | BindingFlags.Static, null,
            [typeof(ReadOnlySpan<byte>), typeof(Type), typeof(XmlSerializerOptions)], null)!;
        method.ShouldNotBeNull(); method.IsGenericMethod.ShouldBeFalse(); method.ReturnType.ShouldBe(typeof(object));
        NUnit.Framework.Assert.That(method.GetParameters().Select(p => p.Name), Is.EqualTo(new[] { "utf8Xml", "returnType", "options" }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
        var p = method.GetParameters();
        p[0].IsOptional.ShouldBeFalse(); p[1].IsOptional.ShouldBeFalse(); p[2].IsOptional.ShouldBeTrue(); p[2].DefaultValue.ShouldBeNull();
        var n = new NullabilityInfoContext();
        n.Create(p[0]).ReadState.ShouldBe(NullabilityState.NotNull);
        n.Create(p[1]).ReadState.ShouldBe(NullabilityState.NotNull);
        n.Create(p[2]).ReadState.ShouldBe(NullabilityState.Nullable);
        n.Create(method.ReturnParameter).ReadState.ShouldBe(NullabilityState.Nullable);
        method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message.ShouldBe("Nested XML contracts may reflect over members removed by trimming.");
        method.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message.ShouldBe("XML collection construction and nested contracts may require runtime code generation.");
    }
    [TestCase("void")][TestCase("open")][TestCase("generic parameter")][TestCase("byref")]
    [TestCase("pointer")][TestCase("byreflike")][TestCase("function-pointer")]
    public void Invalid_type_is_rejected_before_options_prepare(string kind)
    {
        Type type = kind switch { "void" => typeof(void), "open" => typeof(List<>), "generic parameter" => typeof(List<>).GetGenericArguments()[0],
            "byref" => typeof(int).MakeByRefType(), "pointer" => typeof(int).MakePointerType(),
            "function-pointer" => FunctionPointer(), _ => typeof(Span<int>) };
        int calls = 0;
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; throw new Exception(); }) };
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<x/>"u8, type, options)).Message.ShouldBe($"'{type}' cannot be used as an XML metadata root.");
        options.IsReadOnly.ShouldBeFalse(); calls.ShouldBe(0);
    }

    [Test]
    public void Null_type_and_null_default_options()
    {
        var options = new XmlSerializerOptions();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize("<Int32>17</Int32>"u8, (Type)null!, options)).ParamName.ShouldBe("returnType");
        options.IsReadOnly.ShouldBeFalse();
        S.Deserialize("<Int32>17</Int32>"u8, typeof(int)).ShouldBe(17);
        S.Deserialize("<Int32>17</Int32>"u8, typeof(int), (XmlSerializerOptions?)null).ShouldBe(17);
    }

    [Test]
    public void Exact_slice_and_input_ownership()
    {
        byte[] whole = "noise<Int32>17</Int32>tail"u8.ToArray(); byte[] before = (byte[])whole.Clone();
        S.Deserialize(whole.AsSpan(5, 17), typeof(int)).ShouldBe(17);
        whole.ShouldBe(before);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(ReadOnlySpan<byte>.Empty, typeof(int)));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(default(ReadOnlySpan<byte>), typeof(int)));
    }
    [TestCase(25)] [TestCase(4095)] [TestCase(4096)] [TestCase(4097)]
    public void Owned_span_capacity_boundaries_preserve_all_six_routes_and_exact_character_budget(int byteCount)
    {
        string tail = new('x', byteCount - 25);
        string xml = "<String>Ω😀\r\n" + tail + "</String>";
        string expected = "Ω😀\n" + tail;
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        bytes.Length.ShouldBe(byteCount);
        var options = new XmlSerializerOptions { MaxCharactersInDocument = xml.Length };
        var info = new XmlTypeInfo<string>("String", null, []);
        var context = new TestContext(new XmlSerializerOptions { MaxCharactersInDocument = xml.Length });
        S.Deserialize<string>(bytes.AsSpan(), options).ShouldBe(expected);
        S.Deserialize(bytes.AsSpan(), typeof(string), options).ShouldBe(expected);
        S.Deserialize(bytes.AsSpan(), options, info).ShouldBe(expected);
        S.Deserialize(bytes.AsSpan(), options, (XmlTypeInfo)info).ShouldBe(expected);
        S.Deserialize<string>(bytes.AsSpan(), context).ShouldBe(expected);
        S.Deserialize(bytes.AsSpan(), typeof(string), context).ShouldBe(expected);
        using var stream = new MemoryStream(bytes, writable: false);
        S.Deserialize<string>(stream, options).ShouldBe(expected);
        stream.CanRead.ShouldBeTrue();
    }

    [Test]
    public void Resolver_mutation_after_copy_cannot_change_parser_input()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("<r><v>17</v></r>" + new string(' ', 200_000));
        var info = new XmlTypeInfo(typeof(Model), "r", () => { bytes.AsSpan().Fill((byte)'x'); return new Model(); }, [
            new XmlPropertyInfo("v", typeof(int), _ => throw new Exception("read must not get"), (o,v) => ((Model)o).Value = (int)v!)
        ], "");
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info) };
        var result = S.Deserialize(bytes, typeof(Model), options).ShouldBeOfType<Model>();
        result.Value.ShouldBe(17); bytes.ShouldAllMatch(b => b.ShouldBe((byte)'x'));
    }

    [Test]
    public void Generated_context_and_scalar_wire_shape()
    {
        var options = TestContext.Default.Options;
        var value = new Record { Id = 11, Count = 17, Label = "Ω😀<&\r\n", Numbers = [17] };
        var bytes = S.SerializeToUtf8Bytes(value, options);
        var result = S.Deserialize(bytes, typeof(Record), options).ShouldBeOfType<Record>();
        result.Id.ShouldBe(11); result.Count.ShouldBe(17); result.Label.ShouldBe(value.Label); result.Numbers.ShouldBe(new[] { 17 });
        var reflected = S.Deserialize(bytes, typeof(Record), new XmlSerializerOptions()).ShouldBeOfType<Record>();
        reflected.Id.ShouldBe(11); reflected.Count.ShouldBe(17); reflected.Label.ShouldBe(value.Label);
        Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(17, typeof(int))).ShouldBe("<Int32>17</Int32>");
        S.Deserialize("<Int32>17</Int32>"u8, typeof(int), options).ShouldBe(17);
    }

    [Test]
    public void Selected_type_and_actual_options_reach_converter_and_cache()
    {
        var converter = new IntConverter(); var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => throw new Exception("must not resolve")) };
        options.Converters.Add(converter);
        S.Deserialize("<Int32>17</Int32>"u8, typeof(int), options).ShouldBe(17);
        converter.Options.ShouldBeSameAs(options); converter.Reads.ShouldBe(1); converter.Writes.ShouldBe(0); options.IsReadOnly.ShouldBeTrue();
    }

    [Test]
    public void Selected_custom_definition_is_cached_and_resolver_fault_is_cached()
    {
        int calls = 0, factories = 0, sets = 0; var trace = new List<string>();
        Func<object> factory = () => { factories++; trace.Add("factory"); return new Model(); };
        var info = new XmlTypeInfo(typeof(Model), "r", factory, [new XmlPropertyInfo("v", typeof(int), _ => throw new Exception("read must not get"),
            (o,v) => { sets++; trace.Add("set"); ((Model)o).Value = (int)v!; })], "", null, null,
            o => trace.Add("before:" + ((Model)o).Value), o => trace.Add("after:" + ((Model)o).Value));
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(t => { calls++; t.ShouldBe(typeof(Model)); return info; }) };
        S.Deserialize("<r><v>17</v></r>"u8, typeof(Model), options).ShouldBeOfType<Model>().Value.ShouldBe(17);
        options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(info); info.CreateObject.ShouldBeSameAs(factory); calls.ShouldBe(1);
        factories.ShouldBe(1); sets.ShouldBe(1); NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "factory", "before:0", "set", "after:17" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        S.Deserialize("<r><v>17</v></r>"u8, typeof(Model), options).ShouldBeOfType<Model>().Value.ShouldBe(17);
        calls.ShouldBe(1); factories.ShouldBe(2); sets.ShouldBe(2);
        int faults = 0; var exception = new InvalidOperationException("selected fault");
        var bad = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { faults++; throw exception; }) };
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize("<r/>"u8, typeof(Model), bad)).ShouldBeSameAs(exception);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => bad.GetTypeInfo(typeof(Model))).ShouldBeSameAs(exception); faults.ShouldBe(1);
    }
    [TestCase("utf8")][TestCase("utf8bom")][TestCase("utf16le")][TestCase("utf16be")][TestCase("latin1")]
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
                historical.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
                historical.LocalName.ShouldBe("String"); historical.NamespaceURI.ShouldBeEmpty();
                historical.ReadElementContentAsString().ShouldBe(profile is "utf16le" or "utf16be" ? "Ω😀" : "é");
                historical.MoveToContent().ShouldBe(CoreXmlNodeType.None);
                historical.EOF.ShouldBeTrue();
            }
            historicalInput.CanRead.ShouldBeTrue();
            AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(bytes, typeof(string), new XmlSerializerOptions())), ParserErrorCode.UnsupportedEncoding, "The public byte reader supports only UTF-8 and UTF-16 encoding declarations.");
        }
        else S.Deserialize(bytes, typeof(string), new XmlSerializerOptions()).ShouldBe(profile is "utf16le" or "utf16be" ? "Ω😀" : "é");
    }
    [TestCase("utf-8")][TestCase("utf-16")][TestCase("utf-16BE")]
    public void Default_span_accepts_supported_encoding_declarations(string declaration)
    {
        Encoding encoding = declaration switch { "utf-16" => Encoding.Unicode, "utf-16BE" => Encoding.BigEndianUnicode, _ => Encoding.UTF8 };
        byte[] bytes = encoding.GetPreamble().Concat(encoding.GetBytes($"<?xml version='1.0' encoding='{declaration}'?><String>éΩ😀</String>")).ToArray();
        S.Deserialize(bytes, typeof(string)).ShouldBe("éΩ😀");
    }

    [Test]
    // Owned failures retain the exact parser reason; legacy method identity is unchanged.
    public void Default_span_rejects_unsupported_Latin1_declaration()
    {
        byte[] bytes = Encoding.Latin1.GetBytes("<?xml version='1.0' encoding='iso-8859-1'?><String>é</String>");
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(bytes, typeof(string))), ParserErrorCode.UnsupportedEncoding, "The public byte reader supports only UTF-8 and UTF-16 encoding declarations.");
    }
    [TestCase(false)][TestCase(true)]
    public void Malformed_utf_encodings_fail(bool utf16)
    {
        byte[] bytes = utf16 ? Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("<String>" )).Concat(new byte[] { 0, 0xd8 }).Concat(Encoding.Unicode.GetBytes("</String>")).ToArray()
            : [60,83,116,114,105,110,103,62,0xc0,0xaf,60,47,83,116,114,105,110,103,62];
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(bytes, typeof(string)));
    }

    [Test]
    // Owned failures retain the exact parser reason; legacy method identity is unchanged.
    public void Dtd_and_document_security_are_preserved()
    {
        byte[] internalDtd = "<!DOCTYPE String [<!ENTITY e 'ok'>]><String>&e;</String>"u8.ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(internalDtd, typeof(string)));
        S.Deserialize(internalDtd, typeof(string), new XmlSerializerOptions { AllowDtd = true }).ShouldBe("ok");
        byte[] external = "<!DOCTYPE String SYSTEM 'urn:blocked'><String>ok</String>"u8.ToArray();
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(external, typeof(string), new XmlSerializerOptions { AllowDtd = true })), ParserErrorCode.ExternalResource, "External XML entities and DTDs are not permitted.");
        byte[] entity = "<!DOCTYPE String [<!ENTITY e SYSTEM 'urn:blocked'>]><String>&e;</String>"u8.ToArray();
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(entity, typeof(string), new XmlSerializerOptions { AllowDtd = true })), ParserErrorCode.ExternalResource, "External XML entities and DTDs are not permitted.");
        foreach (string bad in new[] { "<String>a</String><String>b</String>", "<String>a</String><", "<String>" })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(Encoding.UTF8.GetBytes(bad), typeof(string)));
    }

    [Test]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Depth_and_document_quota_failure_and_relaxed_control()
    {
        byte[] xml = S.SerializeToUtf8Bytes(new Record { Children = [new Child { Name = "x" }] }, TestContext.Default.Options);
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml, typeof(Record), new XmlSerializerOptions { MaxDepth = 2 })), ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.");
        S.Deserialize(xml, typeof(Record), new XmlSerializerOptions { MaxDepth = 64 }).ShouldBeOfType<Record>();
        byte[] text = "<String>123456789</String>"u8.ToArray();
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(text, typeof(string), new XmlSerializerOptions { MaxCharactersInDocument = 8 })), ParserErrorCode.DocumentLimit, "XML document character limit exceeded.");
        S.Deserialize(text, typeof(string), new XmlSerializerOptions()).ShouldBe("123456789");
    }
    [TestCase("scalar")] [TestCase("nullable")] [TestCase("nil")]
    [TestCase("array")] [TestCase("list")] [TestCase("dictionary")]
    public void Declared_shapes_use_existing_contracts(string kind)
    {
        (object? Value, Type Type) profile = kind switch {
            "scalar" => (11, typeof(int)), "nullable" => (17, typeof(int?)), "nil" => (null, typeof(string)),
            "array" => (new[] { 11, 17 }, typeof(int[])), "list" => (new List<int> { 11, 17 }, typeof(IList<int>)),
            _ => (new Dictionary<string, int>(StringComparer.Ordinal) { ["Ω<&"] = 17 }, typeof(Dictionary<string, int>))
        };
        var bytes = S.SerializeToUtf8Bytes(profile.Value, profile.Type, new XmlSerializerOptions());
        var copy = S.Deserialize(bytes, profile.Type, new XmlSerializerOptions());
        if (kind is "scalar" or "nullable") copy.ShouldBe(profile.Value);
        else if (string.Equals(kind, "nil", StringComparison.Ordinal)) copy.ShouldBeNull();
        else if (string.Equals(kind, "dictionary", StringComparison.Ordinal)) copy.ShouldBeOfType<Dictionary<string, int>>()["Ω<&"].ShouldBe(17);
        else copy.ShouldBeAssignableTo<IEnumerable<int>>().ShouldBe(new[] { 11, 17 });
    }
    [TestCase(false,false)] [TestCase(false,true)] [TestCase(true,false)] [TestCase(true,true)]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Document_and_entity_quotas_keep_character_units(bool entity, bool utf16)
    {
        string xml = entity ? "<!DOCTYPE String [<!ENTITY e '123456789'>]><String>&e;</String>" : "<String>123456789</String>";
        byte[] bytes = utf16 ? Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(xml)).ToArray() : Encoding.UTF8.GetBytes(xml);
        var restricted = new XmlSerializerOptions { AllowDtd = true };
        if (entity) restricted.MaxCharactersFromEntities = 2; else restricted.MaxCharactersInDocument = 8;
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(bytes, typeof(string), restricted)), entity ? ParserErrorCode.EntityLimit : ParserErrorCode.DocumentLimit, entity ? "XML expanded entity character limit exceeded." : "XML document character limit exceeded.");
        var relaxed = new XmlSerializerOptions { AllowDtd = true };
        if (utf16)
        {
            // A finite UTF-16 control, not an encoding-independent UTF-8 bootstrap-boundary promise.
            if (entity) relaxed.MaxCharactersFromEntities = 9; else relaxed.MaxCharactersInDocument = xml.Length;
            (bytes.Length > (entity ? 9 : xml.Length)).ShouldBeTrue();
        }
        S.Deserialize(bytes, typeof(string), relaxed).ShouldBe("123456789");
    }
    [TestCase("<r/>","Required member 'v' is missing.")]
    [TestCase("<r><v>11</v><v>17</v></r>","Duplicate member 'v'.")]
    [TestCase("<r><unknown/></r>","Unmapped XML member '{}unknown'.")]
    public void Binding_errors_preserve_model_effects(string xml, string message)
    {
        int factories = 0, before = 0, after = 0;
        var info = new XmlTypeInfo(typeof(Model), "r", () => { factories++; return new Model(); }, [
            new XmlPropertyInfo("v", typeof(int), _ => throw new Exception("read must not get"),
                (o,v) => ((Model)o).Value = (int)v!, XmlMemberKind.Element, "", true)
        ], "", null, null, _ => before++, _ => after++);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info), UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(Encoding.UTF8.GetBytes(xml), typeof(Model), options)).Message.ShouldContain(message,Shouldly.Case.Sensitive);
        factories.ShouldBe(1); before.ShouldBe(1); after.ShouldBe(0); options.IsReadOnly.ShouldBeTrue();
    }
    [TestCase("<r xmlns='wrong'/>")] [TestCase("<wrong xmlns='urn:selected'/>")]
    public void Root_expanded_name_is_authoritative(string xml)
    {
        int factories = 0;
        var info = new XmlTypeInfo(typeof(Model), "r", () => { factories++; return new Model(); }, [], "urn:selected");
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info) };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(Encoding.UTF8.GetBytes(xml), typeof(Model), options)).Message.ShouldContain("Expected root '{urn:selected}r'.",Shouldly.Case.Sensitive);
        factories.ShouldBe(0);
    }

    [Test]
    public void DTD_denial_precedes_model_effects()
    {
        int models = 0;
        var info = new XmlTypeInfo(typeof(Model), "r", () => { models++; return new Model(); }, [], "", null, null, _ => models++, _ => models++);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info) };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<!DOCTYPE r [<!ENTITY e 'x'>]><r/>"u8, typeof(Model), options)).Message.ShouldContain("DTD",Shouldly.Case.Sensitive);
        models.ShouldBe(0);
    }

    [Test]
    public void Completed_model_effects_are_not_rolled_back_after_late_document_error()
    {
        var trace = new List<string>();
        var info = new XmlTypeInfo(typeof(Model), "r", () => { trace.Add("factory"); return new Model(); }, [
            new XmlPropertyInfo("v", typeof(int), _ => throw new Exception("read must not get"), (o,v) => { trace.Add("set"); ((Model)o).Value = (int)v!; })
        ], "", null, null, _ => trace.Add("before"), _ => trace.Add("after"));
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info) };
        var bytes = Encoding.UTF8.GetBytes("<r><v>17</v></r>" + new string(' ', 200_000) + "<broken");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(bytes, typeof(Model), options));
        NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "factory", "before", "set", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }

    private static Type FunctionPointer()
    {
        var c = CSharpCompilation.Create("SpanFunctionPointer", [CSharpSyntaxTree.ParseText("public unsafe class Holder { public delegate*<void> Value; }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        using var stream = new MemoryStream(); c.Emit(stream).Success.ShouldBeTrue();
        var type = Assembly.Load(stream.ToArray()).GetType("Holder")!.GetField("Value")!.FieldType;
        type.IsFunctionPointer.ShouldBeTrue(); return type;
    }
    private sealed class Model { public int Value; }
    private sealed class Resolver(Func<Type, XmlTypeInfo?> f) : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type t) => f(t); }
    private sealed class IntConverter : XmlConverter<int>
    {
        public int Reads, Writes; public XmlSerializerOptions? Options;
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Options = options; return XmlConvert.ToInt32(reader.ReadElementContentAsString()); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { Writes++; writer.WriteString(XmlConvert.ToString(value)); }
    }
}
