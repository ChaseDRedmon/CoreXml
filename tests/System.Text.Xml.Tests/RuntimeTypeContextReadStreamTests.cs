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

public sealed class RuntimeTypeContextReadStreamTests
{
    private const string Ruc = "Nested XML contracts may reflect over members removed by trimming.";
    private const string Rdc = "XML collection construction and nested contracts may require runtime code generation.";

    [Fact]
    public void Public_signature_and_warning_contract_are_exact()
    {
        var method = typeof(S).GetMethod(nameof(S.Deserialize), BindingFlags.Public | BindingFlags.Static,
            null, [typeof(Stream), typeof(Type), typeof(XmlSerializerContext)], null)!;
        Assert.False(method.IsGenericMethod); Assert.Equal(typeof(object), method.ReturnType);
        var p = method.GetParameters(); Assert.Equal(new[] { "xml", "returnType", "context" }, p.Select(x => x.Name), StringComparer.Ordinal);
        Assert.All(p, x => { Assert.False(x.IsOptional); Assert.False(x.HasDefaultValue); });
        var n = new NullabilityInfoContext();
        Assert.Equal(NullabilityState.NotNull, n.Create(p[0]).ReadState);
        Assert.Equal(NullabilityState.NotNull, n.Create(p[1]).ReadState);
        Assert.Equal(NullabilityState.NotNull, n.Create(p[2]).ReadState);
        Assert.Equal(NullabilityState.Nullable, n.Create(method.ReturnParameter).ReadState);
        Assert.Equal(Ruc, method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message);
        Assert.Equal(Rdc, method.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message);
    }

    [Theory]
    [InlineData(0, "xml")][InlineData(1, "returnType")][InlineData(2, "context")]
    [InlineData(3, "xml")][InlineData(4, "returnType")]
    public void Null_guards_precede_lazy_options_and_all_stream_operations(int which, string parameter)
    {
        var context = new ProbeContext(factory: () => throw new Exception("factory must not run"));
        using var stream = new SpyStream("<Int32>17</Int32>"u8.ToArray());
        var error = Assert.Throws<ArgumentNullException>(() => S.Deserialize(
            which is 0 or 3 ? null! : stream, which is 1 or 3 or 4 ? null! : typeof(int), which >= 2 ? null! : context));
        Assert.Equal(parameter, error.ParamName); AssertNoStreamOperation(stream);
        Assert.Equal(0, context.FactoryCalls + context.Queries); Assert.False(context.OptionsCreated);
    }

    [Theory]
    [InlineData("void")][InlineData("open")][InlineData("generic parameter")][InlineData("byref")]
    [InlineData("pointer")][InlineData("byreflike")][InlineData("function-pointer")]
    public void Invalid_roots_fail_before_context_or_stream_access(string kind)
    {
        Type type = InvalidType(kind);
        var context = new ProbeContext(factory: () => throw new Exception("factory must not run"));
        using var stream = new SpyStream("<x/>"u8.ToArray());
        Assert.Equal($"'{type}' cannot be used as an XML metadata root.",
            Assert.Throws<NotSupportedException>(() => S.Deserialize(stream, type, context)).Message);
        AssertNoStreamOperation(stream); Assert.Equal(0, context.FactoryCalls + context.Queries); Assert.False(context.OptionsCreated);
    }

    [Fact]
    public void Null_context_precedes_invalid_root_without_stream_access()
    {
        using var stream = new SpyStream("<x/>"u8.ToArray());
        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => S.Deserialize(stream, typeof(void), (XmlSerializerContext)null!)).ParamName);
        AssertNoStreamOperation(stream);
    }

    [Fact]
    public void Generated_record_reads_with_existing_metadata_and_unicode_values()
    {
        var value = new Record { Id = 11, Label = "Ω😀<&\r\n", Count = 17, Numbers = [17] };
        using var stream = new SpyStream(S.SerializeToUtf8Bytes(value, TestContext.Default.Options), maxRead: 1);
        var copy = Assert.IsType<Record>(S.Deserialize(stream, typeof(Record), TestContext.Default));
        Assert.Equal(11, copy.Id); Assert.Equal(17, copy.Count); Assert.Equal(value.Label, copy.Label);
        Assert.Equal(new[] { 17 }, copy.Numbers); AssertOpenReadOnly(stream);
    }

    [Fact]
    public void Supplied_options_are_exact_whole_authority_and_bypass_lazy_factory()
    {
        var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = false, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        var context = new ProbeContext(options, factory: () => throw new Exception("supplied options bypass factory"));
        using var stream = new SpyStream("<Int32>17</Int32>"u8.ToArray());
        Assert.Equal(17, S.Deserialize(stream, typeof(int), context));
        Assert.Same(options, context.Options); Assert.Same(context, options.TypeInfoResolver);
        Assert.True(options.IsReadOnly); Assert.False(options.PropertyNameCaseInsensitive);
        Assert.Equal(0, context.FactoryCalls); AssertOpenReadOnly(stream);
    }

    [Fact]
    public void Generated_options_are_fresh_bound_exact_and_lazy()
    {
        XmlSerializerOptions? created = null;
        var context = new ProbeContext(factory: () => created = new XmlSerializerOptions { PropertyNameCaseInsensitive = true });
        using var stream = new SpyStream("<Int32>17</Int32>"u8.ToArray());
        Assert.Equal(17, S.Deserialize(stream, typeof(int), context));
        Assert.Same(created, context.Options); Assert.Same(context, created!.TypeInfoResolver);
        Assert.True(created.PropertyNameCaseInsensitive); Assert.True(created.IsReadOnly);
        Assert.Equal(1, context.FactoryCalls); AssertOpenReadOnly(stream);
    }

    [Fact]
    public void Supplied_false_case_policy_is_not_merged_with_generated_true_policy()
    {
        var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = false, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        var info = new XmlTypeInfo(typeof(Base), "b", () => new Base(), [
            new XmlPropertyInfo("Value", typeof(int), _ => throw new Exception("read must not get"), (o,v) => ((Base)o).Value = (int)v!)
        ]);
        static XmlSerializerOptions Defaults() => new() { PropertyNameCaseInsensitive = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        var context = new ProbeContext(options, _ => info, Defaults);
        byte[] bytes = "<b><value>17</value></b>"u8.ToArray();
        using var input = new SpyStream(bytes);
        Assert.Contains("Unmapped XML member '{}value'.", Assert.Throws<XmlProcessingException>(() => S.Deserialize(input, typeof(Base), context)).Message);
        Assert.Same(options, context.Options); Assert.False(options.PropertyNameCaseInsensitive); Assert.True(options.IsReadOnly);
        Assert.Equal(0, context.FactoryCalls); AssertOpenReadOnly(input);
        var lazy = new ProbeContext(resolver: _ => info, factory: Defaults); using var accepted = new SpyStream(bytes);
        Assert.Equal(17, Assert.IsType<Base>(S.Deserialize(accepted, typeof(Base), lazy)).Value);
        Assert.True(lazy.Options.PropertyNameCaseInsensitive); Assert.True(lazy.Options.IsReadOnly);
        Assert.Same(lazy, lazy.Options.TypeInfoResolver); Assert.Equal(1, lazy.FactoryCalls); AssertOpenReadOnly(accepted);
    }

    [Fact]
    public void Selected_root_metadata_and_factory_identity_use_cached_options_resolver()
    {
        int resolutions = 0, factories = 0, sets = 0; var trace = new List<string>();
        Func<object> factory = () => { factories++; trace.Add("factory"); return new Base(); };
        var info = new XmlTypeInfo(typeof(Base), "selected", factory, [
            new XmlPropertyInfo("value", typeof(int), _ => throw new Exception("getter must not run on read"),
                (o, v) => { sets++; trace.Add("set"); ((Base)o).Value = (int)v!; }, XmlMemberKind.Element, "", false, 0,
                (_, _) => throw new Exception("read must not run write predicate"))
        ], "", null, null, o => trace.Add("before:" + ((Base)o).Value), o => trace.Add("after:" + ((Base)o).Value));
        var context = new ProbeContext(resolver: t => { resolutions++; Assert.Equal(typeof(Base), t); return info; });
        using var input = new SpyStream("<selected><value>17</value></selected>"u8.ToArray());
        var result = Assert.IsType<Base>(S.Deserialize(input, typeof(Base), context));
        Assert.Equal(17, result.Value); Assert.Equal(1, factories); Assert.Equal(1, sets);
        Assert.Equal(new[] { "factory", "before:0", "set", "after:17" }, trace, StringComparer.Ordinal);
        Assert.Same(info, context.Options.GetTypeInfo(typeof(Base))); Assert.Same(factory, info.CreateObject);
        Assert.Equal(1, resolutions); Assert.Equal(1, context.Queries); AssertOpenReadOnly(input);
    }

    [Fact]
    public void Explicit_custom_root_name_never_falls_back_to_clr_name()
    {
        int queries = 0;
        var info = new XmlTypeInfo(typeof(Base), "custom", () => new Base(), []);
        var context = new ProbeContext(resolver: _ => { queries++; return info; });
        using var wrong = new SpyStream("<Base/>"u8.ToArray());
        Assert.Contains("Expected root", Assert.Throws<XmlProcessingException>(() => S.Deserialize(wrong, typeof(Base), context)).Message);
        Assert.Equal(1, queries); Assert.Equal(1, context.Queries); AssertOpenReadOnly(wrong);
    }

    [Fact]
    public void Actual_context_options_cache_caches_selected_metadata()
    {
        int resolves = 0; var info = new XmlTypeInfo(typeof(Base), "b", () => new Base(), []);
        var context = new ProbeContext(resolver: _ => { resolves++; return info; });
        for (int i = 0; i < 2; i++)
        { using var input = new SpyStream("<b/>"u8.ToArray()); Assert.IsType<Base>(S.Deserialize(input, typeof(Base), context)); }
        Assert.Same(info, context.Options.GetTypeInfo(typeof(Base))); Assert.Equal(1, resolves); Assert.Equal(1, context.Queries);
    }

    [Fact]
    public void Converter_read_gets_actual_options_once_and_skips_metadata_and_write()
    {
        var converter = new IntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var context = new ProbeContext(options, resolver: _ => throw new Exception("converter must not query metadata"));
        using var input = new SpyStream("<Int32>17</Int32>"u8.ToArray());
        Assert.Equal(17, S.Deserialize(input, typeof(int), context));
        Assert.Same(options, converter.Options); Assert.Equal(1, converter.Reads); Assert.Equal(0, converter.Writes);
        Assert.Equal(0, context.Queries); AssertOpenReadOnly(input);
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public void Lazy_factory_fault_is_cached_without_stream_access_on_repeat(bool suppliedOptions)
    {
        var fault = new InvalidOperationException("factory sentinel"); var options = suppliedOptions ? new XmlSerializerOptions() : null;
        var context = new ProbeContext(options, factory: () => throw fault);
        using var input = new SpyStream("<Int32>17</Int32>"u8.ToArray());
        for (int i = 0; i < 2; i++)
        {
            if (suppliedOptions) { Assert.Equal(17, S.Deserialize(input, typeof(int), context)); break; }
            Assert.Same(fault, Assert.Throws<InvalidOperationException>(() => S.Deserialize(input, typeof(int), context)));
        }
        Assert.Equal(suppliedOptions ? 0 : 1, context.FactoryCalls);
        if (!suppliedOptions) AssertNoStreamOperation(input); else AssertOpenReadOnly(input);
    }

    [Fact]
    public void Resolver_fault_is_cached_by_options_not_requeried()
    {
        int calls = 0; var fault = new InvalidOperationException("resolver sentinel");
        var context = new ProbeContext(resolver: _ => { calls++; throw fault; });
        using var input = new SpyStream("<b/>"u8.ToArray());
        Assert.Same(fault, Assert.Throws<InvalidOperationException>(() => S.Deserialize(input, typeof(Base), context)));
        Assert.Same(fault, Assert.Throws<InvalidOperationException>(() => context.Options.GetTypeInfo(typeof(Base))));
        Assert.Equal(1, calls); Assert.Equal(1, context.Queries); AssertOpenReadOnly(input);
    }

    [Fact]
    public void Resolver_miss_and_wrong_type_are_cached_failures()
    {
        var missing = new ProbeContext(resolver: _ => null); using var a = new SpyStream("<b/>"u8.ToArray());
        var miss = Assert.Throws<NotSupportedException>(() => S.Deserialize(a, typeof(Base), missing));
        Assert.Same(miss, Assert.Throws<NotSupportedException>(() => missing.Options.GetTypeInfo(typeof(Base))));
        Assert.Equal(1, missing.Queries); AssertOpenReadOnly(a);
        var wrong = new ProbeContext(resolver: _ => new XmlTypeInfo(typeof(string), "wrong", null, []));
        using var b = new SpyStream("<b/>"u8.ToArray());
        var fault = Assert.Throws<InvalidOperationException>(() => S.Deserialize(b, typeof(Base), wrong));
        Assert.Equal("Resolver returned metadata for a different type.", fault.Message);
        Assert.Same(fault, Assert.Throws<InvalidOperationException>(() => wrong.Options.GetTypeInfo(typeof(Base))));
        Assert.Equal(1, wrong.Queries); AssertOpenReadOnly(b);
    }

    [Theory]
    [InlineData("scalar")][InlineData("nullable")][InlineData("nil")][InlineData("array")]
    [InlineData("list")][InlineData("dictionary")]
    public void Existing_scalar_and_container_shapes_read_with_lazy_context(string shape)
    {
        (object? Value, Type Type) profile = shape switch
        {
            "scalar" => (11, typeof(int)), "nullable" => (17, typeof(int?)), "nil" => (null, typeof(string)),
            "array" => (new[] { 11, 17 }, typeof(int[])), "list" => (new List<int> { 11, 17 }, typeof(IList<int>)),
            _ => (new Dictionary<string, int>(StringComparer.Ordinal) { ["Ω<&"] = 17 }, typeof(Dictionary<string, int>))
        };
        var (value, type) = profile;
        var context = new ProbeContext(); using var input = new SpyStream(S.SerializeToUtf8Bytes(value, type, new XmlSerializerOptions()));
        var copy = S.Deserialize(input, type, context);
        if (shape is "scalar" or "nullable") Assert.Equal(value, copy);
        else if (string.Equals(shape, "nil", StringComparison.Ordinal)) Assert.Null(copy);
        else if (string.Equals(shape, "dictionary", StringComparison.Ordinal)) Assert.Equal(17, Assert.IsType<Dictionary<string, int>>(copy)["Ω<&"]);
        else Assert.Equal(new[] { 11, 17 }, Assert.IsAssignableFrom<IEnumerable<int>>(copy));
        Assert.Equal(0, context.Queries); AssertOpenReadOnly(input);
    }

    [Theory]
    [InlineData("utf8")][InlineData("utf8bom")][InlineData("utf16le")][InlineData("utf16be")][InlineData("latin1")]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Native_encodings_are_detected_without_predecode(string profile)
    {
        Encoding encoding = profile switch { "utf16le" => Encoding.Unicode, "utf16be" => Encoding.BigEndianUnicode,
            "latin1" => Encoding.Latin1, "utf8bom" => new UTF8Encoding(true), _ => new UTF8Encoding(false) };
        string value = profile is "utf16le" or "utf16be" ? "Ω😀" : string.Equals(profile, "latin1", StringComparison.Ordinal) ? "é" : "Ω😀";
        string declaration = string.Equals(profile, "latin1", StringComparison.Ordinal) ? "<?xml version='1.0' encoding='iso-8859-1'?>" : "";
        byte[] bytes = (profile is "utf8bom" or "utf16le" or "utf16be" ? encoding.GetPreamble() : [])
            .Concat(encoding.GetBytes(declaration + $"<String>{value}</String>")).ToArray();
        using var input = new SpyStream(bytes, maxRead: 1);
        // Retain the Latin1 row/value through the genuine historical reader, not a shipping fallback.
        if (string.Equals(profile, "latin1", StringComparison.Ordinal))
        {
            using var historicalInput = new SpyStream(bytes, maxRead: 1);
            using (var historical = HistoricalNativeReaderFactory.CreateReader(historicalInput, new XmlSerializerOptions()))
            {
                Assert.Equal(CoreXmlNodeType.Element, historical.MoveToContent());
                Assert.Equal("String", historical.LocalName); Assert.Empty(historical.NamespaceURI);
                Assert.Equal(value, historical.ReadElementContentAsString());
                Assert.Equal(CoreXmlNodeType.None, historical.MoveToContent());
                Assert.True(historical.EOF);
            }
            AssertOpenReadOnly(historicalInput);
            AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(input, typeof(string), new TestContext(new XmlSerializerOptions()))), ParserErrorCode.UnsupportedEncoding, "The public byte reader supports only UTF-8 and UTF-16 encoding declarations.");
        }
        else Assert.Equal(value, S.Deserialize(input, typeof(string), new TestContext(new XmlSerializerOptions())));
        AssertOpenReadOnly(input);
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public void Malformed_utf8_or_utf16_surrogate_fails_without_closing_stream(bool utf16)
    {
        byte[] bytes = utf16 ? Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("<String>"))
            .Concat(new byte[] { 0x00, 0xd8 }).Concat(Encoding.Unicode.GetBytes("</String>")).ToArray()
            : [60,83,116,114,105,110,103,62,0xc0,0xaf,60,47,83,116,114,105,110,103,62];
        using var input = new SpyStream(bytes, maxRead: 1);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(input, typeof(string), TestContext.Default)); AssertOpenReadOnly(input);
    }

    [Theory]
    [InlineData("<wrong/>")][InlineData("<Int32>17</Int32><Int32>18</Int32>")]
    [InlineData("<Int32>17</Int32><")][InlineData("<Int32>")][InlineData("<Int32>17</Int32>\u0001")]
    public void Full_document_errors_are_rejected(string xml)
    {
        using var input = new SpyStream(Encoding.UTF8.GetBytes(xml), maxRead: 1);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(input, typeof(int), TestContext.Default)); AssertOpenReadOnly(input);
    }

    [Fact]
    public void Dtd_denial_precedes_factory_and_enabled_internal_entity_is_supported()
    {
        int effects = 0; var info = new XmlTypeInfo(typeof(Base), "r", () => { effects++; return new Base(); }, [], "", null, null, _ => effects++, _ => effects++);
        var denied = new ProbeContext(resolver: _ => info);
        using var input = new SpyStream("<!DOCTYPE r [<!ENTITY e 'x'>]><r/>"u8.ToArray(), maxRead: 1);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(input, typeof(Base), denied)); Assert.Equal(0, effects); AssertOpenReadOnly(input);
        var enabledOptions = new XmlSerializerOptions { AllowDtd = true };
        var enabled = new ProbeContext(enabledOptions, resolver: _ => new XmlTypeInfo(typeof(string), "String", null, []));
        using var admitted = new SpyStream("<!DOCTYPE String [<!ENTITY e 'value'>]><String>&e;</String>"u8.ToArray());
        Assert.Equal("value", S.Deserialize(admitted, typeof(string), enabled)); AssertOpenReadOnly(admitted);
    }

    [Theory]
    [InlineData("<!DOCTYPE String SYSTEM 'urn:blocked'><String>x</String>")]
    [InlineData("<!DOCTYPE String [<!ENTITY e SYSTEM 'urn:blocked'>]><String>&e;</String>")]
    // Former native-selected coverage now uses the owned shipping reader.
    public void External_subset_and_entity_are_rejected_with_same_reason(string xml)
    {
        var context = new ProbeContext(new XmlSerializerOptions { AllowDtd = true }); using var input = new SpyStream(Encoding.UTF8.GetBytes(xml));
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(input, typeof(string), context)), ParserErrorCode.ExternalResource, "External XML entities and DTDs are not permitted."); AssertOpenReadOnly(input);
    }

    [Theory]
    [InlineData(true, false)][InlineData(false, false)][InlineData(true, true)][InlineData(false, true)]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Character_quota_uses_xml_characters_not_physical_utf16_bytes(bool documentQuota, bool utf16)
    {
        string xml = documentQuota ? "<String>123456789</String>" : "<!DOCTYPE String [<!ENTITY e '123456789'>]><String>&e;</String>";
        var options = new XmlSerializerOptions { AllowDtd = true };
        if (documentQuota) options.MaxCharactersInDocument = 8; else options.MaxCharactersFromEntities = 2;
        var context = new ProbeContext(options);
        byte[] bytes = utf16 ? Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(xml)).ToArray() : Encoding.UTF8.GetBytes(xml);
        using var bad = new SpyStream(bytes);
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(bad, typeof(string), context)), documentQuota ? ParserErrorCode.DocumentLimit : ParserErrorCode.EntityLimit, documentQuota ? "XML document character limit exceeded." : "XML expanded entity character limit exceeded."); AssertOpenReadOnly(bad);
        var relaxedOptions = new XmlSerializerOptions { AllowDtd = true };
        if (utf16)
        {
            // Retain the historical finite UTF-16 control; do not broaden its quota conditions.
            if (documentQuota) relaxedOptions.MaxCharactersInDocument = xml.Length; else relaxedOptions.MaxCharactersFromEntities = 9;
            Assert.Equal(2 + 2 * xml.Length, bytes.Length); Assert.True(bytes.Length > (documentQuota ? xml.Length : 9));
        }
        using var good = new SpyStream(bytes); Assert.Equal("123456789", S.Deserialize(good, typeof(string), new ProbeContext(relaxedOptions)));
        AssertOpenReadOnly(good);
    }

    [Fact]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Depth_limit_failure_and_existing_relaxed_limit_are_preserved()
    {
        byte[] bytes = S.SerializeToUtf8Bytes(new Record { Children = [new Child { Name = "x" }] }, TestContext.Default.Options);
        using var shallow = new SpyStream(bytes);
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(shallow, typeof(Record), new ProbeContext(new XmlSerializerOptions { MaxDepth = 2 }))), ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.");
        AssertOpenReadOnly(shallow);
        using var deep = new SpyStream(bytes);
        Assert.Equal("x", Assert.Single(Assert.IsType<Record>(S.Deserialize(deep, typeof(Record), new ProbeContext(new XmlSerializerOptions { MaxDepth = 64 }))).Children).Name); AssertOpenReadOnly(deep);
    }

    [Fact]
    public void Borrowed_stream_reads_at_current_offset_nonseekable_short_reads_and_remains_open()
    {
        byte[] doc = "<Int32>17</Int32>"u8.ToArray(); using var input = new MemoryStream("prefix:"u8.ToArray().Concat(doc).ToArray()); input.Position = 7;
        Assert.Equal(17, S.Deserialize(input, typeof(int), TestContext.Default)); Assert.Equal(7 + doc.Length, input.Position); Assert.True(input.CanRead);
        using var shortInput = new SpyStream(doc, maxRead: 1); Assert.Equal(17, S.Deserialize(shortInput, typeof(int), TestContext.Default));
        Assert.True(shortInput.ZeroReads > 0); Assert.Equal(0, shortInput.Writes + shortInput.Seeks); AssertOpenReadOnly(shortInput);
    }

    [Fact]
    // Owned transport faults escape as IOException without wrapping or retry.
    public void Transport_fault_is_not_retried_and_stream_is_not_closed()
    {
        using var input = new SpyStream("<Int32>17</Int32>"u8.ToArray(), maxRead: 1, failAfterReads: true);
        var error = Assert.Throws<IOException>(() => S.Deserialize(input, typeof(int), TestContext.Default));
        Assert.Equal("transport read", error.Message);
        Assert.True(input.TransportFaultRaised); Assert.True(input.Reads > 1); AssertOpenReadOnly(input);
    }

    [Theory]
    [InlineData("<r/>", "Required member 'v' is missing.")]
    [InlineData("<r><v>11</v><v>17</v></r>", "Duplicate member 'v'.")]
    [InlineData("<r><unknown/></r>", "Unmapped XML member '{}unknown'.")]
    public void Model_errors_keep_factory_and_before_effects(string xml, string message)
    {
        int factories = 0, before = 0, after = 0;
        var info = new XmlTypeInfo(typeof(Base), "r", () => { factories++; return new Base(); }, [
            new XmlPropertyInfo("v", typeof(int), _ => throw new Exception("getter must not run"), (o,v) => ((Base)o).Value = (int)v!, XmlMemberKind.Element, "", true)
        ], "", null, null, _ => before++, _ => after++);
        var context = new ProbeContext(new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, _ => info);
        using var input = new SpyStream(Encoding.UTF8.GetBytes(xml), maxRead: 1);
        Assert.Contains(message, Assert.Throws<XmlProcessingException>(() => S.Deserialize(input, typeof(Base), context)).Message);
        Assert.Equal(1, factories); Assert.Equal(1, before); Assert.Equal(0, after); AssertOpenReadOnly(input);
    }

    [Fact]
    public void Completed_callbacks_precede_late_document_error_and_are_not_rolled_back()
    {
        var trace = new List<string>();
        var info = new XmlTypeInfo(typeof(Base), "r", () => { trace.Add("factory"); return new Base(); }, [
            new XmlPropertyInfo("value", typeof(int), _ => throw new Exception("getter must not run"), (o,v) => { trace.Add("set"); ((Base)o).Value = (int)v!; })
        ], "", null, null, _ => trace.Add("before"), _ => trace.Add("after"));
        var context = new ProbeContext(resolver: _ => info);
        using var input = new SpyStream("<r><value>17</value></r><!--ok--><broken"u8.ToArray(), maxRead: 1);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(input, typeof(Base), context));
        Assert.Equal(new[] { "factory", "before", "set", "after" }, trace, StringComparer.Ordinal); AssertOpenReadOnly(input);
    }

    [Fact]
    public void Nil_root_is_supported_without_factory_or_metadata_query()
    {
        var context = new ProbeContext(resolver: _ => throw new Exception("nil must not query metadata"));
        using var input = new SpyStream("<String xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>"u8.ToArray());
        Assert.Null(S.Deserialize(input, typeof(string), context)); Assert.Equal(0, context.Queries); AssertOpenReadOnly(input);
    }

    private static Type InvalidType(string kind) => kind switch
    {
        "void" => typeof(void), "open" => typeof(List<>), "generic parameter" => typeof(List<>).GetGenericArguments()[0],
        "byref" => typeof(int).MakeByRefType(), "pointer" => typeof(int).MakePointerType(),
        "function-pointer" => FunctionPointer(), _ => typeof(Span<int>)
    };

    private static Type FunctionPointer()
    {
        var compilation = CSharpCompilation.Create("RuntimeTypeContextReadStreamFunctionPointer",
            [CSharpSyntaxTree.ParseText("public unsafe class Holder { public delegate*<void> Value; }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        using var image = new MemoryStream(); var emitted = compilation.Emit(image);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        var type = Assembly.Load(image.ToArray()).GetType("Holder")!.GetField("Value")!.FieldType;
        Assert.True(type.IsFunctionPointer); return type;
    }

    private static void AssertNoStreamOperation(SpyStream s)
    {
        Assert.Equal(0, s.Accesses + s.Reads + s.Writes + s.Seeks + s.Flushes + s.Disposals); Assert.False(s.Closed);
    }
    private static void AssertOpenReadOnly(SpyStream s)
    { Assert.True(s.CanRead); Assert.False(s.Closed); Assert.Equal(0, s.Writes + s.Seeks + s.Flushes + s.Disposals); }

    private sealed class Base { public int Value { get; set; } }
    private sealed class ProbeContext : XmlSerializerContext
    {
        private readonly Func<XmlSerializerOptions?> _factory;
        private readonly Func<Type, XmlTypeInfo?> _resolver;
        internal int FactoryCalls, Queries; internal bool OptionsCreated;
        internal ProbeContext(XmlSerializerOptions? options = null, Func<Type, XmlTypeInfo?>? resolver = null,
            Func<XmlSerializerOptions?>? factory = null) : base(options)
        { _resolver = resolver ?? (_ => TestContext.Default.GetTypeInfo(_)); _factory = factory ?? (() => null); }
        protected override XmlSerializerOptions? CreateGeneratedOptions()
        { Interlocked.Increment(ref FactoryCalls); OptionsCreated = true; return _factory(); }
        public override XmlTypeInfo? GetTypeInfo(Type type) { Interlocked.Increment(ref Queries); return _resolver(type); }
    }
    private sealed class IntConverter : XmlConverter<int>
    {
        public int Reads, Writes; public XmlSerializerOptions? Options;
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options)
        { Reads++; Options = options; return XmlConvert.ToInt32(reader.ReadElementContentAsString()); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { Writes++; }
    }
    private sealed class SpyStream(byte[] bytes, int maxRead = int.MaxValue, bool failAfterReads = false) : Stream
    {
        private readonly MemoryStream _inner = new(bytes, writable: false);
        public int Accesses, Reads, Writes, Seeks, Flushes, Disposals, ZeroReads; public bool Closed, TransportFaultRaised;
        public override bool CanRead { get { Accesses++; return !Closed; } }
        public override bool CanWrite { get { Accesses++; return false; } }
        public override bool CanSeek { get { Accesses++; return false; } }
        public override long Length { get { Accesses++; throw new NotSupportedException(); } }
        public override long Position { get { Accesses++; throw new NotSupportedException(); } set { Accesses++; throw new NotSupportedException(); } }
        private void BeforeRead() { Reads++; if (failAfterReads && Reads > 1) { TransportFaultRaised = true; throw new IOException("transport read"); } }
        public override int Read(byte[] buffer, int offset, int count)
        { BeforeRead(); int n = _inner.Read(buffer, offset, Math.Min(maxRead, count)); if (n == 0) ZeroReads++; return n; }
        public override int Read(Span<byte> buffer)
        { BeforeRead(); int n = _inner.Read(buffer[..Math.Min(maxRead, buffer.Length)]); if (n == 0) ZeroReads++; return n; }
        public override void Write(byte[] buffer, int offset, int count) { Writes++; throw new NotSupportedException(); }
        public override void Write(ReadOnlySpan<byte> buffer) { Writes++; throw new NotSupportedException(); }
        public override void Flush() { Flushes++; throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) { Seeks++; throw new NotSupportedException(); }
        public override void SetLength(long value) { Writes++; throw new NotSupportedException(); }
        protected override void Dispose(bool disposing) { Disposals++; Closed = true; if (disposing) _inner.Dispose(); base.Dispose(disposing); }
    }
}
