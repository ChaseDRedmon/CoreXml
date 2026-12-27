using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using CoreXml;
using CoreXml.Internal.Reader;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using static CoreXml.Tests.OwnedReaderFailureAssertions;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class GenericCharSpanTests
{
    [Test]
    public void Signature_generic_constraints_nullability_defaults_and_warnings_are_exact()
    {
        var method = typeof(S).GetMethods().Where(m => string.Equals(m.Name, nameof(S.Deserialize), StringComparison.Ordinal) && m.IsGenericMethodDefinition &&
            m.GetParameters() is var p && p.Length == 2 && p[0].ParameterType == typeof(ReadOnlySpan<char>) && p[1].ParameterType == typeof(XmlSerializerOptions)).ShouldHaveSingleItem();
        var t = method.GetGenericArguments().ShouldHaveSingleItem(); t.GenericParameterAttributes.ShouldBe(GenericParameterAttributes.None);
        t.GetGenericParameterConstraints().ShouldBeEmpty(); method.ReturnType.ShouldBe(t);
        var p = method.GetParameters(); NUnit.Framework.Assert.That(p.Select(v => v.Name), Is.EqualTo(new[] { "xml", "options" }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
        p[0].IsOptional.ShouldBeFalse(); p[0].HasDefaultValue.ShouldBeFalse(); p[1].IsOptional.ShouldBeTrue(); p[1].HasDefaultValue.ShouldBeTrue(); p[1].DefaultValue.ShouldBeNull();
        p[0].GetCustomAttribute<StringSyntaxAttribute>()!.Syntax.ShouldBe("Xml");
        var n = new NullabilityInfoContext(); n.Create(p[0]).ReadState.ShouldBe(NullabilityState.NotNull);
        n.Create(p[1]).ReadState.ShouldBe(NullabilityState.Nullable); n.Create(method.ReturnParameter).ReadState.ShouldBe(NullabilityState.Nullable);
        method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message.ShouldBe("Nested XML contracts may reflect over members removed by trimming.");
        method.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message.ShouldBe("XML collection construction and nested contracts may require runtime code generation.");
    }

    [Test]
    public void Null_options_share_defaults_and_empty_default_and_selected_slices_use_text_engine()
    {
        S.Deserialize<int>("<Int32>17</Int32>".AsSpan()).ShouldBe(17);
        S.Deserialize<int>("<Int32>17</Int32>".AsSpan(), (XmlSerializerOptions?)null).ShouldBe(17); XmlSerializerOptions.Default.IsReadOnly.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<int>(ReadOnlySpan<char>.Empty));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<int>(default(ReadOnlySpan<char>)));
        char[] chars = "noise<Int32>17</Int32>tail".ToCharArray(), before = (char[])chars.Clone();
        S.Deserialize<int>(chars.AsSpan(5, 17), new XmlSerializerOptions()).ShouldBe(17); chars.ShouldBe(before);
    }

    [Test]
    public void Generic_value_nullable_reference_and_collection_returns_keep_their_declared_types()
    {
        S.Deserialize<int?>("<Int32>17</Int32>".AsSpan()).ShouldBe(17);
        const string nil = "<String xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>";
        S.Deserialize<string>(nil.AsSpan()).ShouldBeNull();
        S.Deserialize<int?>(nil.Replace("String", "Int32", StringComparison.Ordinal).AsSpan()).ShouldBeNull();
        S.Deserialize<int[]>(S.Serialize(new[] { 11, 17 }).AsSpan()).ShouldBe(new[] { 11, 17 });
        S.Deserialize<IList<int>>(S.Serialize<IList<int>>(new List<int> { 11, 17 }).AsSpan()).ShouldBe(new[] { 11, 17 });
        var dictionary = new Dictionary<string, int>(StringComparer.Ordinal) { ["Ω<&"] = 17 };
        S.Deserialize<Dictionary<string, int>>(S.Serialize(dictionary).AsSpan())!["Ω<&"].ShouldBe(17);
    }

    [Test]
    public void Decoded_declarations_unicode_and_literal_vs_reference_line_endings_match_string_input()
    {
        foreach (string xml in new[] { "<String>Ω😀é</String>", "<?xml version='1.0' encoding='utf-16'?><String>Ω😀</String>", "<?xml version='1.0' encoding='iso-8859-1'?><String>é</String>" })
            S.Deserialize<string>(xml.AsSpan()).ShouldBe(S.Deserialize<string>(xml));
        S.Deserialize<string>("<String>a\r\nb\rc&#xD;d</String>".AsSpan()).ShouldBe("a\nb\nc\rd");
        S.Deserialize<string>("<String>&#xE9;&#x1F600;&#xD;&#xA;</String>".AsSpan()).ShouldBe("é😀\r\n");
    }
    [TestCase("nul")][TestCase("high")][TestCase("low")][TestCase("fffe")][TestCase("control")]
    public void Invalid_decoded_xml_characters_are_rejected(string kind)
    {
        string bad = kind switch { "nul" => "\0", "high" => "\ud800", "low" => "\udc00", "fffe" => "\ufffe", _ => "\u0001" };
        string xml = "<String>" + bad + "</String>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(xml)); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(xml.AsSpan()));
    }
    [TestCase(false)][TestCase(true)]
    public void Resolver_or_factory_mutation_after_copy_cannot_change_owned_parser_input(bool inResolver)
    {
        char[] chars = ("<r><v>17</v></r>" + new string(' ', 200_000)).ToCharArray();
        var info = new XmlTypeInfo(typeof(Model), "r", () => { if (!inResolver) chars.AsSpan().Fill('x'); return new Model(); }, [Property()]);
        var options = new XmlSerializerOptions();
        options.TypeInfoResolver = new Resolver(_ => { options.IsReadOnly.ShouldBeTrue(); if (inResolver) chars.AsSpan().Fill('x'); return info; });
        S.Deserialize<Model>(chars, options)!.Value.ShouldBe(17); chars.ShouldAllMatch(c => c.ShouldBe('x'));
    }

    [Test]
    public void Base_definition_factory_identity_owned_members_and_per_options_cache_remain_authoritative()
    {
        var model = new Model(); Func<object> factory = () => model; var property = Property(); var members = new[] { property };
        var info = new XmlTypeInfo(typeof(Model), "selected", factory, members); members[0] = new XmlPropertyInfo("wrong", typeof(string), _ => null, null);
        int queries = 0; var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(t => { t.ShouldBe(typeof(Model)); queries++; return info; }) };
        S.Deserialize<Model>("<selected><v>17</v></selected>".AsSpan(), options).ShouldBeSameAs(model); model.Value.ShouldBe(17);
        S.Deserialize<Model>("<selected><v>11</v></selected>".AsSpan(), options).ShouldBeSameAs(model); model.Value.ShouldBe(11);
        options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(info); info.CreateObject.ShouldBeSameAs(factory); info.Properties.ShouldHaveSingleItem().ShouldBeSameAs(property); queries.ShouldBe(1);
        var other = new XmlTypeInfo(typeof(Model), "other", () => new Model(), [Property()]);
        var separate = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => other) };
        S.Deserialize<Model>("<other><v>23</v></other>".AsSpan(), separate)!.Value.ShouldBe(23); separate.GetTypeInfo(typeof(Model)).ShouldBeSameAs(other);
        var invalid = new XmlTypeInfo(typeof(Model), "r", () => new object(), []);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize<Model>("<r/>".AsSpan(),
            new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => invalid) })).Message.ShouldBe("Contract factory produced a different type.");
    }
    [TestCase("miss")][TestCase("wrong")][TestCase("fault")]
    public void Selected_type_misses_wrong_metadata_and_faults_are_cached_without_fallback(string kind)
    {
        int calls = 0; var fault = new FormatException("resolver sentinel");
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(t => { t.ShouldBe(typeof(Model)); calls++; return kind switch {
            "miss" => null, "wrong" => new XmlTypeInfo(typeof(string), "wrong", null, []), _ => throw fault }; }) };
        var first = TestRecord.Exception(() => S.Deserialize<Model>("<r/>".AsSpan(), options));
        var second = TestRecord.Exception(() => S.Deserialize<Model>("<r/>".AsSpan(), options));
        first.ShouldNotBeNull(); second.ShouldBeSameAs(first); calls.ShouldBe(1); options.IsReadOnly.ShouldBeTrue();
        if (string.Equals(kind, "miss", StringComparison.Ordinal)) first.ShouldBeOfType<NotSupportedException>();
        else if (string.Equals(kind, "wrong", StringComparison.Ordinal)) first.ShouldBeOfType<InvalidOperationException>().Message.ShouldBe("Resolver returned metadata for a different type.");
        else first.ShouldBeSameAs(fault);
    }

    [Test]
    public void Child_contracts_are_resolved_only_when_reached()
    {
        var info = new XmlTypeInfo(typeof(Model), "r", () => new Model(), [new XmlPropertyInfo("child", typeof(Child), _ => null, (_,_) => throw new Exception("unreached setter"))]);
        int children = 0; var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(t => { if (t == typeof(Model)) return info; children++; return null; }) };
        S.Deserialize<Model>("<r/>".AsSpan(), options).ShouldNotBeNull(); children.ShouldBe(0);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize<Model>("<r><child/></r>".AsSpan(), options)); children.ShouldBe(1);
    }

    [Test]
    public void Complete_options_case_and_expanded_namespace_contract_are_not_replaced()
    {
        var property = new XmlPropertyInfo("v", typeof(int), _ => null, (o,v) => ((Model)o).Value = (int)v!, XmlMemberKind.Element, "urn:member");
        var info = new XmlTypeInfo(typeof(Model), "r", () => new Model(), [property], "urn:selected");
        var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow, TypeInfoResolver = new Resolver(_ => info) };
        S.Deserialize<Model>("<r xmlns='urn:selected'><V xmlns='urn:member'>17</V></r>".AsSpan(), options)!.Value.ShouldBe(17);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Model>("<r xmlns='urn:selected'><V xmlns='wrong'>17</V></r>".AsSpan(), options)).Message.ShouldContain("Unmapped XML member",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Model>("<r xmlns='wrong'/>".AsSpan(), options)).Message.ShouldContain("Expected root '{urn:selected}r'.",Shouldly.Case.Sensitive);
        options.PropertyNameCaseInsensitive.ShouldBeTrue(); options.IsReadOnly.ShouldBeTrue();
        var exact = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow, TypeInfoResolver = new Resolver(_ => new XmlTypeInfo(typeof(Model), "r", () => new Model(), [Property()])) };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Model>("<r><V>17</V></r>".AsSpan(), exact)).Message.ShouldContain("Unmapped XML member",Shouldly.Case.Sensitive); exact.PropertyNameCaseInsensitive.ShouldBeFalse();
    }

    [Test]
    public void Converter_precedence_options_identity_consumption_and_finite_parallel_read_use()
    {
        var converter = new IntConverter(); var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => throw new Exception("no metadata query")) }; options.Converters.Add(converter);
        S.Deserialize<int>("<Int32>17</Int32>".AsSpan(), options).ShouldBe(17); converter.Seen.ShouldBeSameAs(options);
        Parallel.For(0, 8, _ => S.Deserialize<int>("<Int32>17</Int32>".AsSpan(), options).ShouldBe(17));
        converter.Reads.ShouldBe(9); converter.Writes.ShouldBe(0); options.IsReadOnly.ShouldBeTrue();
        var partial = new XmlSerializerOptions(); partial.Converters.Add(new IntConverter { Consume = false });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<int>("<Int32>17</Int32>".AsSpan(), partial));
    }

    [Test]
    // Owned failures retain the exact parser reason; legacy method identity is unchanged.
    public void Native_dtd_default_internal_opt_in_and_external_denial_remain_active()
    {
        const string dtd = "<!DOCTYPE String [<!ENTITY e 'ok'>]><String>&e;</String>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(dtd.AsSpan()));
        S.Deserialize<string>(dtd.AsSpan(), new XmlSerializerOptions { AllowDtd = true }).ShouldBe("ok");
        foreach (string external in new[] { "<!DOCTYPE String SYSTEM 'urn:blocked'><String>x</String>", "<!DOCTYPE String [<!ENTITY e SYSTEM 'urn:blocked'>]><String>&e;</String>" })
            AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(external.AsSpan(), new XmlSerializerOptions { AllowDtd = true })), ParserErrorCode.ExternalResource, "External XML entities and DTDs are not permitted.");
    }
    [TestCase(false)][TestCase(true)]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Supplementary_characters_charge_exact_utf16_document_or_entity_units(bool entity)
    {
        string xml = entity ? "<!DOCTYPE String [<!ENTITY e '😀é'>]><String>&e;</String>" : "<String>😀é</String>";
        long exact = entity ? 3 : xml.Length;
        var restricted = new XmlSerializerOptions { AllowDtd = entity }; var relaxed = new XmlSerializerOptions { AllowDtd = entity };
        if (entity) { restricted.MaxCharactersFromEntities = exact - 1; relaxed.MaxCharactersFromEntities = exact; }
        else { restricted.MaxCharactersInDocument = exact - 1; relaxed.MaxCharactersInDocument = exact; }
        AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(xml.AsSpan(), restricted)), entity ? ParserErrorCode.EntityLimit : ParserErrorCode.DocumentLimit, entity ? "XML expanded entity character limit exceeded." : "XML document character limit exceeded.");
        S.Deserialize<string>(xml.AsSpan(), relaxed).ShouldBe("😀é");
    }
    [TestCase(2)][TestCase(8)]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Skipped_content_and_consuming_converter_keep_native_depth_limits(int maxDepth)
    {
        var info = new XmlTypeInfo(typeof(Model), "r", () => new Model(), []);
        var options = new XmlSerializerOptions { MaxDepth = maxDepth, TypeInfoResolver = new Resolver(_ => info) };
        var converted = new XmlSerializerOptions { MaxDepth = maxDepth }; var converter = new StringConverter(); converted.Converters.Add(converter);
        const string objectXml = "<r><unknown><deeper/></unknown></r>", converterXml = "<String><a><b>value</b></a></String>";
        if (maxDepth == 2)
        {
            AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Model>(objectXml.AsSpan(), options)), ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.");
            AssertParserFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(converterXml.AsSpan(), converted)), ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.");
        }
        else { S.Deserialize<Model>(objectXml.AsSpan(), options).ShouldNotBeNull(); S.Deserialize<string>(converterXml.AsSpan(), converted).ShouldBe("converted"); }
        converter.Seen.ShouldBeSameAs(converted); converter.Reads.ShouldBe(1);
    }
    [TestCase("<r/>","Required member 'v' is missing.")]
    [TestCase("<r><v>11</v><v>17</v></r>","Duplicate member 'v'.")]
    [TestCase("<r><unknown/></r>","Unmapped XML member '{}unknown'.")]
    public void Binding_failures_preserve_prior_model_effects(string xml, string message)
    {
        int factories = 0, before = 0, after = 0, setters = 0;
        var info = new XmlTypeInfo(typeof(Model), "r", () => { factories++; return new Model(); },
            [new XmlPropertyInfo("v", typeof(int), _ => null, (o,v) => { setters++; ((Model)o).Value = (int)v!; }, XmlMemberKind.Element, "", true)], "", null, null, _ => before++, _ => after++);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info), UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Model>(xml.AsSpan(), options)).Message.ShouldContain(message,Shouldly.Case.Sensitive);
        factories.ShouldBe(1); before.ShouldBe(1); after.ShouldBe(0); setters.ShouldBe(xml.Contains("<v>", StringComparison.Ordinal) ? 1 : 0);
    }
    [TestCase("<r/>")][TestCase("tail")][TestCase("<")]
    public void Final_eof_failure_does_not_undo_completed_model_binding(string suffix)
    {
        int factories = 0, before = 0, after = 0;
        var info = new XmlTypeInfo(typeof(Model), "r", () => { factories++; return new Model(); }, [], "", null, null, _ => before++, _ => after++);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info) };
        string xml = "<r/>" + new string(' ', 200_000) + suffix;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Model>(xml.AsSpan(), options));
        factories.ShouldBe(1); before.ShouldBe(1); options.IsReadOnly.ShouldBeTrue();
        int stringFactories = 0, stringBefore = 0, stringAfter = 0;
        var stringInfo = new XmlTypeInfo(typeof(Model), "r", () => { stringFactories++; return new Model(); }, [], "", null, null, _ => stringBefore++, _ => stringAfter++);
        var stringOptions = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => stringInfo) };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Model>(xml, stringOptions));
        stringFactories.ShouldBe(1); stringBefore.ShouldBe(1); stringOptions.IsReadOnly.ShouldBeTrue();
        using var native = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { CheckCharacters = true, IgnoreWhitespace = false, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        native.MoveToContent().ShouldBe(XmlNodeType.Element); native.LocalName.ShouldBe("r"); native.IsEmptyElement.ShouldBeTrue();
        // "tail" faults during native advancement before completion; the other suffixes complete binding before final document validation fails.
        if (string.Equals(suffix, "tail", StringComparison.Ordinal))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => native.ReadStartElement()); after.ShouldBe(0); stringAfter.ShouldBe(0);
        }
        else
        {
            native.ReadStartElement(); native.NodeType.ShouldBe(XmlNodeType.Whitespace);
            ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => native.MoveToContent()); after.ShouldBe(1); stringAfter.ShouldBe(1);
        }
    }

    private static XmlPropertyInfo Property() => new("v", typeof(int), _ => throw new Exception("no getters"), (o,v) => ((Model)o).Value = (int)v!);
    private sealed class Model { public int Value; }
    private sealed class Child { }
    private sealed class Resolver(Func<Type, XmlTypeInfo?> resolve) : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type type) => resolve(type); }
    private sealed class IntConverter : XmlConverter<int>
    {
        internal int Reads, Writes; internal bool Consume = true; internal XmlSerializerOptions? Seen;
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) { Interlocked.Increment(ref Reads); Seen = options; return Consume ? XmlConvert.ToInt32(reader.ReadElementContentAsString()) : 0; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { Interlocked.Increment(ref Writes); writer.WriteString(XmlConvert.ToString(value)); }
    }
    private sealed class StringConverter : XmlConverter<string>
    {
        internal int Reads; internal XmlSerializerOptions? Seen;
        public override string Read(CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Seen = options; while (reader.Read()) { } return "converted"; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, string value, XmlSerializerOptions options) => throw new Exception("no writes");
    }
}
