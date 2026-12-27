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

public sealed class RuntimeTypeContextReadStreamTests
{

    [Test]
    public void Public_signature_and_warning_contract_are_exact()
    {
        var method = typeof(S).GetMethod(nameof(S.Deserialize), BindingFlags.Public | BindingFlags.Static,
            null, [typeof(Stream), typeof(Type), typeof(XmlSerializerContext)], null)!;
        method.IsGenericMethod.ShouldBeFalse(); method.ReturnType.ShouldBe(typeof(object));
        var p = method.GetParameters(); NUnit.Framework.Assert.That(p.Select(x => x.Name), Is.EqualTo(new[] { "xml", "returnType", "context" }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
        p.ShouldAllMatch(x => { x.IsOptional.ShouldBeFalse(); x.HasDefaultValue.ShouldBeFalse(); });
        var n = new NullabilityInfoContext();
        n.Create(p[0]).ReadState.ShouldBe(NullabilityState.NotNull);
        n.Create(p[1]).ReadState.ShouldBe(NullabilityState.NotNull);
        n.Create(p[2]).ReadState.ShouldBe(NullabilityState.NotNull);
        n.Create(method.ReturnParameter).ReadState.ShouldBe(NullabilityState.Nullable);
        method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>().ShouldBeNull();
        method.GetCustomAttribute<RequiresDynamicCodeAttribute>().ShouldBeNull();
    }
    [TestCase(0,"xml")][TestCase(1,"returnType")][TestCase(2,"context")]
    [TestCase(3,"xml")][TestCase(4,"returnType")]
    public void Null_guards_precede_lazy_options_and_all_stream_operations(int which, string parameter)
    {
        var context = new ProbeContext(factory: () => throw new Exception("factory must not run"));
        using var stream = new SpyStream("<Int32>17</Int32>"u8.ToArray());
        var error = ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize(
            which is 0 or 3 ? null! : stream, which is 1 or 3 or 4 ? null! : typeof(int), which >= 2 ? null! : context));
        error.ParamName.ShouldBe(parameter); AssertNoStreamOperation(stream);
        (context.FactoryCalls + context.Queries).ShouldBe(0); context.OptionsCreated.ShouldBeFalse();
    }
    [TestCase("void")][TestCase("open")][TestCase("generic parameter")][TestCase("byref")]
    [TestCase("pointer")][TestCase("byreflike")][TestCase("function-pointer")]
    public void Invalid_roots_fail_before_context_or_stream_access(string kind)
    {
        Type type = InvalidType(kind);
        var context = new ProbeContext(factory: () => throw new Exception("factory must not run"));
        using var stream = new SpyStream("<x/>"u8.ToArray());
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize(stream, type, context)).Message.ShouldBe($"'{type}' cannot be used as an XML metadata root.");
        AssertNoStreamOperation(stream); (context.FactoryCalls + context.Queries).ShouldBe(0); context.OptionsCreated.ShouldBeFalse();
    }

    [Test]
    public void Null_context_precedes_invalid_root_without_stream_access()
    {
        using var stream = new SpyStream("<x/>"u8.ToArray());
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize(stream, typeof(void), (XmlSerializerContext)null!)).ParamName.ShouldBe("context");
        AssertNoStreamOperation(stream);
    }

    [Test]
    public void Generated_record_reads_with_existing_metadata_and_unicode_values()
    {
        var value = new Record { Id = 11, Label = "Ω😀<&\r\n", Count = 17, Numbers = [17] };
        using var stream = new SpyStream(S.SerializeToUtf8Bytes(value, TestContext.Default.Options), maxRead: 1);
        var copy = S.Deserialize(stream, typeof(Record), TestContext.Default).ShouldBeOfType<Record>();
        copy.Id.ShouldBe(11); copy.Count.ShouldBe(17); copy.Label.ShouldBe(value.Label);
        copy.Numbers.ShouldBe(new[] { 17 }); AssertOpenReadOnly(stream);
    }

    [Test]
    public void Supplied_options_are_exact_whole_authority_and_bypass_lazy_factory()
    {
        var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = false, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        var context = new ProbeContext(options, factory: () => throw new Exception("supplied options bypass factory"));
        using var stream = new SpyStream("<Int32>17</Int32>"u8.ToArray());
        S.Deserialize(stream, typeof(int), context).ShouldBe(17);
        context.Options.ShouldBeSameAs(options); options.TypeInfoResolver.ShouldBeSameAs(context);
        options.IsReadOnly.ShouldBeTrue(); options.PropertyNameCaseInsensitive.ShouldBeFalse();
        context.FactoryCalls.ShouldBe(0); AssertOpenReadOnly(stream);
    }

    [Test]
    public void Generated_options_are_fresh_bound_exact_and_lazy()
    {
        XmlSerializerOptions? created = null;
        var context = new ProbeContext(factory: () => created = new XmlSerializerOptions { PropertyNameCaseInsensitive = true });
        using var stream = new SpyStream("<Int32>17</Int32>"u8.ToArray());
        S.Deserialize(stream, typeof(int), context).ShouldBe(17);
        context.Options.ShouldBeSameAs(created); created!.TypeInfoResolver.ShouldBeSameAs(context);
        created.PropertyNameCaseInsensitive.ShouldBeTrue(); created.IsReadOnly.ShouldBeTrue();
        context.FactoryCalls.ShouldBe(1); AssertOpenReadOnly(stream);
    }

    [Test]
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
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(input, typeof(Base), context)).Message.ShouldContain("Unmapped XML member '{}value'.",Shouldly.Case.Sensitive);
        context.Options.ShouldBeSameAs(options); options.PropertyNameCaseInsensitive.ShouldBeFalse(); options.IsReadOnly.ShouldBeTrue();
        context.FactoryCalls.ShouldBe(0); AssertOpenReadOnly(input);
        var lazy = new ProbeContext(resolver: _ => info, factory: Defaults); using var accepted = new SpyStream(bytes);
        S.Deserialize(accepted, typeof(Base), lazy).ShouldBeOfType<Base>().Value.ShouldBe(17);
        lazy.Options.PropertyNameCaseInsensitive.ShouldBeTrue(); lazy.Options.IsReadOnly.ShouldBeTrue();
        lazy.Options.TypeInfoResolver.ShouldBeSameAs(lazy); lazy.FactoryCalls.ShouldBe(1); AssertOpenReadOnly(accepted);
    }

    [Test]
    public void Selected_root_metadata_and_factory_identity_use_cached_options_resolver()
    {
        int resolutions = 0, factories = 0, sets = 0; var trace = new List<string>();
        Func<object> factory = () => { factories++; trace.Add("factory"); return new Base(); };
        var info = new XmlTypeInfo(typeof(Base), "selected", factory, [
            new XmlPropertyInfo("value", typeof(int), _ => throw new Exception("getter must not run on read"),
                (o, v) => { sets++; trace.Add("set"); ((Base)o).Value = (int)v!; }, XmlMemberKind.Element, "", false, 0,
                (_, _) => throw new Exception("read must not run write predicate"))
        ], "", null, null, o => trace.Add("before:" + ((Base)o).Value), o => trace.Add("after:" + ((Base)o).Value));
        var context = new ProbeContext(resolver: t => { resolutions++; t.ShouldBe(typeof(Base)); return info; });
        using var input = new SpyStream("<selected><value>17</value></selected>"u8.ToArray());
        var result = S.Deserialize(input, typeof(Base), context).ShouldBeOfType<Base>();
        result.Value.ShouldBe(17); factories.ShouldBe(1); sets.ShouldBe(1);
        NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "factory", "before:0", "set", "after:17" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        context.Options.GetTypeInfo(typeof(Base)).ShouldBeSameAs(info); info.CreateObject.ShouldBeSameAs(factory);
        resolutions.ShouldBe(1); context.Queries.ShouldBe(1); AssertOpenReadOnly(input);
    }

    [Test]
    public void Explicit_custom_root_name_never_falls_back_to_clr_name()
    {
        int queries = 0;
        var info = new XmlTypeInfo(typeof(Base), "custom", () => new Base(), []);
        var context = new ProbeContext(resolver: _ => { queries++; return info; });
        using var wrong = new SpyStream("<Base/>"u8.ToArray());
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(wrong, typeof(Base), context)).Message.ShouldContain("Expected root",Shouldly.Case.Sensitive);
        queries.ShouldBe(1); context.Queries.ShouldBe(1); AssertOpenReadOnly(wrong);
    }

    [Test]
    public void Actual_context_options_cache_caches_selected_metadata()
    {
        int resolves = 0; var info = new XmlTypeInfo(typeof(Base), "b", () => new Base(), []);
        var context = new ProbeContext(resolver: _ => { resolves++; return info; });
        for (int i = 0; i < 2; i++)
        { using var input = new SpyStream("<b/>"u8.ToArray()); S.Deserialize(input, typeof(Base), context).ShouldBeOfType<Base>(); }
        context.Options.GetTypeInfo(typeof(Base)).ShouldBeSameAs(info); resolves.ShouldBe(1); context.Queries.ShouldBe(1);
    }

    [Test]
    public void Converter_read_gets_actual_options_once_and_skips_metadata_and_write()
    {
        var converter = new IntConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var context = new ProbeContext(options, resolver: _ => throw new Exception("converter must not query metadata"));
        using var input = new SpyStream("<Int32>17</Int32>"u8.ToArray());
        S.Deserialize(input, typeof(int), context).ShouldBe(17);
        converter.Options.ShouldBeSameAs(options); converter.Reads.ShouldBe(1); converter.Writes.ShouldBe(0);
        context.Queries.ShouldBe(0); AssertOpenReadOnly(input);
    }
    [TestCase(false)][TestCase(true)]
    public void Lazy_factory_fault_is_cached_without_stream_access_on_repeat(bool suppliedOptions)
    {
        var fault = new InvalidOperationException("factory sentinel"); var options = suppliedOptions ? new XmlSerializerOptions() : null;
        var context = new ProbeContext(options, factory: () => throw fault);
        using var input = new SpyStream("<Int32>17</Int32>"u8.ToArray());
        for (int i = 0; i < 2; i++)
        {
            if (suppliedOptions) { S.Deserialize(input, typeof(int), context).ShouldBe(17); break; }
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize(input, typeof(int), context)).ShouldBeSameAs(fault);
        }
        context.FactoryCalls.ShouldBe(suppliedOptions ? 0 : 1);
        if (!suppliedOptions) AssertNoStreamOperation(input); else AssertOpenReadOnly(input);
    }

    [Test]
    public void Resolver_fault_is_cached_by_options_not_requeried()
    {
        int calls = 0; var fault = new InvalidOperationException("resolver sentinel");
        var context = new ProbeContext(resolver: _ => { calls++; throw fault; });
        using var input = new SpyStream("<b/>"u8.ToArray());
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize(input, typeof(Base), context)).ShouldBeSameAs(fault);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => context.Options.GetTypeInfo(typeof(Base))).ShouldBeSameAs(fault);
        calls.ShouldBe(1); context.Queries.ShouldBe(1); AssertOpenReadOnly(input);
    }

    [Test]
    public void Resolver_miss_and_wrong_type_are_cached_failures()
    {
        var missing = new ProbeContext(resolver: _ => null); using var a = new SpyStream("<b/>"u8.ToArray());
        var miss = ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize(a, typeof(Base), missing));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => missing.Options.GetTypeInfo(typeof(Base))).ShouldBeSameAs(miss);
        missing.Queries.ShouldBe(1); AssertOpenReadOnly(a);
        var wrong = new ProbeContext(resolver: _ => new XmlTypeInfo(typeof(string), "wrong", null, []));
        using var b = new SpyStream("<b/>"u8.ToArray());
        var fault = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize(b, typeof(Base), wrong));
        fault.Message.ShouldBe("Resolver returned metadata for a different type.");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => wrong.Options.GetTypeInfo(typeof(Base))).ShouldBeSameAs(fault);
        wrong.Queries.ShouldBe(1); AssertOpenReadOnly(b);
    }
    [TestCase("scalar")][TestCase("nullable")][TestCase("nil")][TestCase("array")]
    [TestCase("list")][TestCase("dictionary")]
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
        if (shape is "scalar" or "nullable") copy.ShouldBe(value);
        else if (string.Equals(shape, "nil", StringComparison.Ordinal)) copy.ShouldBeNull();
        else if (string.Equals(shape, "dictionary", StringComparison.Ordinal)) copy.ShouldBeOfType<Dictionary<string, int>>()["Ω<&"].ShouldBe(17);
        else copy.ShouldBeAssignableTo<IEnumerable<int>>().ShouldBe(new[] { 11, 17 });
        context.Queries.ShouldBe(0); AssertOpenReadOnly(input);
    }
    [TestCase("utf8")][TestCase("utf8bom")][TestCase("utf16le")][TestCase("utf16be")][TestCase("latin1")]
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
                historical.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
                historical.LocalName.ShouldBe("String"); historical.NamespaceURI.ShouldBeEmpty();
                historical.ReadElementContentAsString().ShouldBe(value);
                historical.MoveToContent().ShouldBe(CoreXmlNodeType.None);
                historical.EOF.ShouldBeTrue();
            }
            AssertOpenReadOnly(historicalInput);
            AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(input, typeof(string), new TestContext(new XmlSerializerOptions()))), ParserErrorCode.UnsupportedEncoding, "The public byte reader supports only UTF-8 and UTF-16 encoding declarations.");
        }
        else S.Deserialize(input, typeof(string), new TestContext(new XmlSerializerOptions())).ShouldBe(value);
        AssertOpenReadOnly(input);
    }
    [TestCase(false)][TestCase(true)]
    public void Malformed_utf8_or_utf16_surrogate_fails_without_closing_stream(bool utf16)
    {
        byte[] bytes = utf16 ? Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("<String>"))
            .Concat(new byte[] { 0x00, 0xd8 }).Concat(Encoding.Unicode.GetBytes("</String>")).ToArray()
            : [60,83,116,114,105,110,103,62,0xc0,0xaf,60,47,83,116,114,105,110,103,62];
        using var input = new SpyStream(bytes, maxRead: 1);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(input, typeof(string), TestContext.Default)); AssertOpenReadOnly(input);
    }
    [TestCase("<wrong/>")][TestCase("<Int32>17</Int32><Int32>18</Int32>")]
    [TestCase("<Int32>17</Int32><")][TestCase("<Int32>")][TestCase("<Int32>17</Int32>\u0001")]
    public void Full_document_errors_are_rejected(string xml)
    {
        using var input = new SpyStream(Encoding.UTF8.GetBytes(xml), maxRead: 1);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(input, typeof(int), TestContext.Default)); AssertOpenReadOnly(input);
    }

    [Test]
    public void Dtd_denial_precedes_factory_and_enabled_internal_entity_is_supported()
    {
        int effects = 0; var info = new XmlTypeInfo(typeof(Base), "r", () => { effects++; return new Base(); }, [], "", null, null, _ => effects++, _ => effects++);
        var denied = new ProbeContext(resolver: _ => info);
        using var input = new SpyStream("<!DOCTYPE r [<!ENTITY e 'x'>]><r/>"u8.ToArray(), maxRead: 1);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(input, typeof(Base), denied)); effects.ShouldBe(0); AssertOpenReadOnly(input);
        var enabledOptions = new XmlSerializerOptions { AllowDtd = true };
        var enabled = new ProbeContext(enabledOptions, resolver: _ => new XmlTypeInfo(typeof(string), "String", null, []));
        using var admitted = new SpyStream("<!DOCTYPE String [<!ENTITY e 'value'>]><String>&e;</String>"u8.ToArray());
        S.Deserialize(admitted, typeof(string), enabled).ShouldBe("value"); AssertOpenReadOnly(admitted);
    }
    [TestCase("<!DOCTYPE String SYSTEM 'urn:blocked'><String>x</String>")]
    [TestCase("<!DOCTYPE String [<!ENTITY e SYSTEM 'urn:blocked'>]><String>&e;</String>")]
    // Former native-selected coverage now uses the owned shipping reader.
    public void External_subset_and_entity_are_rejected_with_same_reason(string xml)
    {
        var context = new ProbeContext(new XmlSerializerOptions { AllowDtd = true }); using var input = new SpyStream(Encoding.UTF8.GetBytes(xml));
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(input, typeof(string), context)), ParserErrorCode.ExternalResource, "External XML entities and DTDs are not permitted."); AssertOpenReadOnly(input);
    }
    [TestCase(true,false)][TestCase(false,false)][TestCase(true,true)][TestCase(false,true)]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Character_quota_uses_xml_characters_not_physical_utf16_bytes(bool documentQuota, bool utf16)
    {
        string xml = documentQuota ? "<String>123456789</String>" : "<!DOCTYPE String [<!ENTITY e '123456789'>]><String>&e;</String>";
        var options = new XmlSerializerOptions { AllowDtd = true };
        if (documentQuota) options.MaxCharactersInDocument = 8; else options.MaxCharactersFromEntities = 2;
        var context = new ProbeContext(options);
        byte[] bytes = utf16 ? Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(xml)).ToArray() : Encoding.UTF8.GetBytes(xml);
        using var bad = new SpyStream(bytes);
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(bad, typeof(string), context)), documentQuota ? ParserErrorCode.DocumentLimit : ParserErrorCode.EntityLimit, documentQuota ? "XML document character limit exceeded." : "XML expanded entity character limit exceeded."); AssertOpenReadOnly(bad);
        var relaxedOptions = new XmlSerializerOptions { AllowDtd = true };
        if (utf16)
        {
            // Retain the historical finite UTF-16 control; do not broaden its quota conditions.
            if (documentQuota) relaxedOptions.MaxCharactersInDocument = xml.Length; else relaxedOptions.MaxCharactersFromEntities = 9;
            bytes.Length.ShouldBe(2 + 2 * xml.Length); (bytes.Length > (documentQuota ? xml.Length : 9)).ShouldBeTrue();
        }
        using var good = new SpyStream(bytes); S.Deserialize(good, typeof(string), new ProbeContext(relaxedOptions)).ShouldBe("123456789");
        AssertOpenReadOnly(good);
    }

    [Test]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Depth_limit_failure_and_existing_relaxed_limit_are_preserved()
    {
        byte[] bytes = S.SerializeToUtf8Bytes(new Record { Children = [new Child { Name = "x" }] }, TestContext.Default.Options);
        using var shallow = new SpyStream(bytes);
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(shallow, typeof(Record), new ProbeContext(new XmlSerializerOptions { MaxDepth = 2 }))), ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.");
        AssertOpenReadOnly(shallow);
        using var deep = new SpyStream(bytes);
        S.Deserialize(deep, typeof(Record), new ProbeContext(new XmlSerializerOptions { MaxDepth = 64 })).ShouldBeOfType<Record>().Children.ShouldHaveSingleItem().Name.ShouldBe("x"); AssertOpenReadOnly(deep);
    }

    [Test]
    public void Borrowed_stream_reads_at_current_offset_nonseekable_short_reads_and_remains_open()
    {
        byte[] doc = "<Int32>17</Int32>"u8.ToArray(); using var input = new MemoryStream("prefix:"u8.ToArray().Concat(doc).ToArray()); input.Position = 7;
        S.Deserialize(input, typeof(int), TestContext.Default).ShouldBe(17); input.Position.ShouldBe(7 + doc.Length); input.CanRead.ShouldBeTrue();
        using var shortInput = new SpyStream(doc, maxRead: 1); S.Deserialize(shortInput, typeof(int), TestContext.Default).ShouldBe(17);
        (shortInput.ZeroReads > 0).ShouldBeTrue(); (shortInput.Writes + shortInput.Seeks).ShouldBe(0); AssertOpenReadOnly(shortInput);
    }

    [Test]
    // Owned transport faults escape as IOException without wrapping or retry.
    public void Transport_fault_is_not_retried_and_stream_is_not_closed()
    {
        using var input = new SpyStream("<Int32>17</Int32>"u8.ToArray(), maxRead: 1, failAfterReads: true);
        var error = ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => S.Deserialize(input, typeof(int), TestContext.Default));
        error.Message.ShouldBe("transport read");
        input.TransportFaultRaised.ShouldBeTrue(); (input.Reads > 1).ShouldBeTrue(); AssertOpenReadOnly(input);
    }
    [TestCase("<r/>","Required member 'v' is missing.")]
    [TestCase("<r><v>11</v><v>17</v></r>","Duplicate member 'v'.")]
    [TestCase("<r><unknown/></r>","Unmapped XML member '{}unknown'.")]
    public void Model_errors_keep_factory_and_before_effects(string xml, string message)
    {
        int factories = 0, before = 0, after = 0;
        var info = new XmlTypeInfo(typeof(Base), "r", () => { factories++; return new Base(); }, [
            new XmlPropertyInfo("v", typeof(int), _ => throw new Exception("getter must not run"), (o,v) => ((Base)o).Value = (int)v!, XmlMemberKind.Element, "", true)
        ], "", null, null, _ => before++, _ => after++);
        var context = new ProbeContext(new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, _ => info);
        using var input = new SpyStream(Encoding.UTF8.GetBytes(xml), maxRead: 1);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(input, typeof(Base), context)).Message.ShouldContain(message,Shouldly.Case.Sensitive);
        factories.ShouldBe(1); before.ShouldBe(1); after.ShouldBe(0); AssertOpenReadOnly(input);
    }

    [Test]
    public void Completed_callbacks_precede_late_document_error_and_are_not_rolled_back()
    {
        var trace = new List<string>();
        var info = new XmlTypeInfo(typeof(Base), "r", () => { trace.Add("factory"); return new Base(); }, [
            new XmlPropertyInfo("value", typeof(int), _ => throw new Exception("getter must not run"), (o,v) => { trace.Add("set"); ((Base)o).Value = (int)v!; })
        ], "", null, null, _ => trace.Add("before"), _ => trace.Add("after"));
        var context = new ProbeContext(resolver: _ => info);
        using var input = new SpyStream("<r><value>17</value></r><!--ok--><broken"u8.ToArray(), maxRead: 1);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(input, typeof(Base), context));
        NUnit.Framework.Assert.That(trace, Is.EqualTo(new[] { "factory", "before", "set", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); AssertOpenReadOnly(input);
    }

    [Test]
    public void Nil_root_is_supported_without_factory_or_metadata_query()
    {
        var context = new ProbeContext(resolver: _ => throw new Exception("nil must not query metadata"));
        using var input = new SpyStream("<String xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>"u8.ToArray());
        S.Deserialize(input, typeof(string), context).ShouldBeNull(); context.Queries.ShouldBe(0); AssertOpenReadOnly(input);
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
        emitted.Success.ShouldBeTrue(string.Join("\n", emitted.Diagnostics));
        var type = Assembly.Load(image.ToArray()).GetType("Holder")!.GetField("Value")!.FieldType;
        type.IsFunctionPointer.ShouldBeTrue(); return type;
    }

    private static void AssertNoStreamOperation(SpyStream s)
    {
        (s.Accesses + s.Reads + s.Writes + s.Seeks + s.Flushes + s.Disposals).ShouldBe(0); s.Closed.ShouldBeFalse();
    }
    private static void AssertOpenReadOnly(SpyStream s)
    { s.CanRead.ShouldBeTrue(); s.Closed.ShouldBeFalse(); (s.Writes + s.Seeks + s.Flushes + s.Disposals).ShouldBe(0); }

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
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { Writes++; }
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
