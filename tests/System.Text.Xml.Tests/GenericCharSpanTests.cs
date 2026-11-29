using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class GenericCharSpanTests
{
    [Fact]
    public void Signature_generic_constraints_nullability_defaults_and_warnings_are_exact()
    {
        var method = Assert.Single(typeof(S).GetMethods(), m => m.Name == nameof(S.Deserialize) && m.IsGenericMethodDefinition &&
            m.GetParameters() is var p && p.Length == 2 && p[0].ParameterType == typeof(ReadOnlySpan<char>) && p[1].ParameterType == typeof(XmlSerializerOptions));
        var t = Assert.Single(method.GetGenericArguments()); Assert.Equal(GenericParameterAttributes.None, t.GenericParameterAttributes);
        Assert.Empty(t.GetGenericParameterConstraints()); Assert.Equal(t, method.ReturnType);
        var p = method.GetParameters(); Assert.Equal(new[] { "xml", "options" }, p.Select(v => v.Name));
        Assert.False(p[0].IsOptional); Assert.False(p[0].HasDefaultValue); Assert.True(p[1].IsOptional); Assert.True(p[1].HasDefaultValue); Assert.Null(p[1].DefaultValue);
        Assert.Equal("Xml", p[0].GetCustomAttribute<StringSyntaxAttribute>()!.Syntax);
        var n = new NullabilityInfoContext(); Assert.Equal(NullabilityState.NotNull, n.Create(p[0]).ReadState);
        Assert.Equal(NullabilityState.Nullable, n.Create(p[1]).ReadState); Assert.Equal(NullabilityState.Nullable, n.Create(method.ReturnParameter).ReadState);
        Assert.Equal("Nested XML contracts may reflect over members removed by trimming.", method.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message);
        Assert.Equal("XML collection construction and nested contracts may require runtime code generation.", method.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message);
    }

    [Fact]
    public void Null_options_share_defaults_and_empty_default_and_selected_slices_use_text_engine()
    {
        Assert.Equal(17, S.Deserialize<int>("<Int32>17</Int32>".AsSpan()));
        Assert.Equal(17, S.Deserialize<int>("<Int32>17</Int32>".AsSpan(), (XmlSerializerOptions?)null)); Assert.True(XmlSerializerOptions.Default.IsReadOnly);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<int>(ReadOnlySpan<char>.Empty));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<int>(default(ReadOnlySpan<char>)));
        char[] chars = "noise<Int32>17</Int32>tail".ToCharArray(), before = (char[])chars.Clone();
        Assert.Equal(17, S.Deserialize<int>(chars.AsSpan(5, 17), new XmlSerializerOptions())); Assert.Equal(before, chars);
    }

    [Fact]
    public void Generic_value_nullable_reference_and_collection_returns_keep_their_declared_types()
    {
        Assert.Equal(17, S.Deserialize<int?>("<Int32>17</Int32>".AsSpan()));
        const string nil = "<String xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>";
        Assert.Null(S.Deserialize<string>(nil.AsSpan()));
        Assert.Null(S.Deserialize<int?>(nil.Replace("String", "Int32", StringComparison.Ordinal).AsSpan()));
        Assert.Equal(new[] { 11, 17 }, S.Deserialize<int[]>(S.Serialize(new[] { 11, 17 }).AsSpan()));
        Assert.Equal(new[] { 11, 17 }, S.Deserialize<IList<int>>(S.Serialize<IList<int>>(new List<int> { 11, 17 }).AsSpan()));
        var dictionary = new Dictionary<string, int> { ["Ω<&"] = 17 };
        Assert.Equal(17, S.Deserialize<Dictionary<string, int>>(S.Serialize(dictionary).AsSpan())!["Ω<&"]);
    }

    [Fact]
    public void Decoded_declarations_unicode_and_literal_vs_reference_line_endings_match_string_input()
    {
        foreach (string xml in new[] { "<String>Ω😀é</String>", "<?xml version='1.0' encoding='utf-16'?><String>Ω😀</String>", "<?xml version='1.0' encoding='iso-8859-1'?><String>é</String>" })
            Assert.Equal(S.Deserialize<string>(xml), S.Deserialize<string>(xml.AsSpan()));
        Assert.Equal("a\nb\nc\rd", S.Deserialize<string>("<String>a\r\nb\rc&#xD;d</String>".AsSpan()));
        Assert.Equal("é😀\r\n", S.Deserialize<string>("<String>&#xE9;&#x1F600;&#xD;&#xA;</String>".AsSpan()));
    }

    [Theory]
    [InlineData("nul")][InlineData("high")][InlineData("low")][InlineData("fffe")][InlineData("control")]
    public void Invalid_decoded_xml_characters_are_rejected(string kind)
    {
        string bad = kind switch { "nul" => "\0", "high" => "\ud800", "low" => "\udc00", "fffe" => "\ufffe", _ => "\u0001" };
        string xml = "<String>" + bad + "</String>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(xml)); Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(xml.AsSpan()));
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public void Resolver_or_factory_mutation_after_copy_cannot_change_owned_parser_input(bool inResolver)
    {
        char[] chars = ("<r><v>17</v></r>" + new string(' ', 200_000)).ToCharArray();
        var info = new XmlTypeInfo(typeof(Model), "r", () => { if (!inResolver) chars.AsSpan().Fill('x'); return new Model(); }, [Property()]);
        var options = new XmlSerializerOptions();
        options.TypeInfoResolver = new Resolver(_ => { Assert.True(options.IsReadOnly); if (inResolver) chars.AsSpan().Fill('x'); return info; });
        Assert.Equal(17, S.Deserialize<Model>(chars, options)!.Value); Assert.All(chars, c => Assert.Equal('x', c));
    }

    [Fact]
    public void Base_definition_factory_identity_owned_members_and_per_options_cache_remain_authoritative()
    {
        var model = new Model(); Func<object> factory = () => model; var property = Property(); var members = new[] { property };
        var info = new XmlTypeInfo(typeof(Model), "selected", factory, members); members[0] = new XmlPropertyInfo("wrong", typeof(string), _ => null, null);
        int queries = 0; var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(t => { Assert.Equal(typeof(Model), t); queries++; return info; }) };
        Assert.Same(model, S.Deserialize<Model>("<selected><v>17</v></selected>".AsSpan(), options)); Assert.Equal(17, model.Value);
        Assert.Same(model, S.Deserialize<Model>("<selected><v>11</v></selected>".AsSpan(), options)); Assert.Equal(11, model.Value);
        Assert.Same(info, options.GetTypeInfo(typeof(Model))); Assert.Same(factory, info.CreateObject); Assert.Same(property, Assert.Single(info.Properties)); Assert.Equal(1, queries);
        var other = new XmlTypeInfo(typeof(Model), "other", () => new Model(), [Property()]);
        var separate = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => other) };
        Assert.Equal(23, S.Deserialize<Model>("<other><v>23</v></other>".AsSpan(), separate)!.Value); Assert.Same(other, separate.GetTypeInfo(typeof(Model)));
        var invalid = new XmlTypeInfo(typeof(Model), "r", () => new object(), []);
        Assert.Equal("Contract factory produced a different type.", Assert.Throws<InvalidOperationException>(() => S.Deserialize<Model>("<r/>".AsSpan(),
            new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => invalid) })).Message);
    }

    [Theory]
    [InlineData("miss")][InlineData("wrong")][InlineData("fault")]
    public void Selected_type_misses_wrong_metadata_and_faults_are_cached_without_fallback(string kind)
    {
        int calls = 0; var fault = new FormatException("resolver sentinel");
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(t => { Assert.Equal(typeof(Model), t); calls++; return kind switch {
            "miss" => null, "wrong" => new XmlTypeInfo(typeof(string), "wrong", null, []), _ => throw fault }; }) };
        var first = Xunit.Record.Exception(() => S.Deserialize<Model>("<r/>".AsSpan(), options));
        var second = Xunit.Record.Exception(() => S.Deserialize<Model>("<r/>".AsSpan(), options));
        Assert.NotNull(first); Assert.Same(first, second); Assert.Equal(1, calls); Assert.True(options.IsReadOnly);
        if (kind == "miss") Assert.IsType<NotSupportedException>(first);
        else if (kind == "wrong") Assert.Equal("Resolver returned metadata for a different type.", Assert.IsType<InvalidOperationException>(first).Message);
        else Assert.Same(fault, first);
    }

    [Fact]
    public void Child_contracts_are_resolved_only_when_reached()
    {
        var info = new XmlTypeInfo(typeof(Model), "r", () => new Model(), [new XmlPropertyInfo("child", typeof(Child), _ => null, (_,_) => throw new Exception("unreached setter"))]);
        int children = 0; var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(t => { if (t == typeof(Model)) return info; children++; return null; }) };
        Assert.NotNull(S.Deserialize<Model>("<r/>".AsSpan(), options)); Assert.Equal(0, children);
        Assert.Throws<NotSupportedException>(() => S.Deserialize<Model>("<r><child/></r>".AsSpan(), options)); Assert.Equal(1, children);
    }

    [Fact]
    public void Complete_options_case_and_expanded_namespace_contract_are_not_replaced()
    {
        var property = new XmlPropertyInfo("v", typeof(int), _ => null, (o,v) => ((Model)o).Value = (int)v!, XmlMemberKind.Element, "urn:member");
        var info = new XmlTypeInfo(typeof(Model), "r", () => new Model(), [property], "urn:selected");
        var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow, TypeInfoResolver = new Resolver(_ => info) };
        Assert.Equal(17, S.Deserialize<Model>("<r xmlns='urn:selected'><V xmlns='urn:member'>17</V></r>".AsSpan(), options)!.Value);
        Assert.Contains("Unmapped XML member", Assert.Throws<XmlProcessingException>(() => S.Deserialize<Model>("<r xmlns='urn:selected'><V xmlns='wrong'>17</V></r>".AsSpan(), options)).Message);
        Assert.Contains("Expected root '{urn:selected}r'.", Assert.Throws<XmlProcessingException>(() => S.Deserialize<Model>("<r xmlns='wrong'/>".AsSpan(), options)).Message);
        Assert.True(options.PropertyNameCaseInsensitive); Assert.True(options.IsReadOnly);
        var exact = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow, TypeInfoResolver = new Resolver(_ => new XmlTypeInfo(typeof(Model), "r", () => new Model(), [Property()])) };
        Assert.Contains("Unmapped XML member", Assert.Throws<XmlProcessingException>(() => S.Deserialize<Model>("<r><V>17</V></r>".AsSpan(), exact)).Message); Assert.False(exact.PropertyNameCaseInsensitive);
    }

    [Fact]
    public void Converter_precedence_options_identity_consumption_and_finite_parallel_read_use()
    {
        var converter = new IntConverter(); var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => throw new Exception("no metadata query")) }; options.Converters.Add(converter);
        Assert.Equal(17, S.Deserialize<int>("<Int32>17</Int32>".AsSpan(), options)); Assert.Same(options, converter.Seen);
        Parallel.For(0, 8, _ => Assert.Equal(17, S.Deserialize<int>("<Int32>17</Int32>".AsSpan(), options)));
        Assert.Equal(9, converter.Reads); Assert.Equal(0, converter.Writes); Assert.True(options.IsReadOnly);
        var partial = new XmlSerializerOptions(); partial.Converters.Add(new IntConverter { Consume = false });
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<int>("<Int32>17</Int32>".AsSpan(), partial));
    }

    [Fact]
    // Owned failures retain the exact parser reason; legacy method identity is unchanged.
    public void Native_dtd_default_internal_opt_in_and_external_denial_remain_active()
    {
        const string dtd = "<!DOCTYPE String [<!ENTITY e 'ok'>]><String>&e;</String>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(dtd.AsSpan()));
        Assert.Equal("ok", S.Deserialize<string>(dtd.AsSpan(), new XmlSerializerOptions { AllowDtd = true }));
        foreach (string external in new[] { "<!DOCTYPE String SYSTEM 'urn:blocked'><String>x</String>", "<!DOCTYPE String [<!ENTITY e SYSTEM 'urn:blocked'>]><String>&e;</String>" })
            AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(external.AsSpan(), new XmlSerializerOptions { AllowDtd = true })), ParserErrorCode.ExternalResource, "External XML entities and DTDs are not permitted.");
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Supplementary_characters_charge_exact_utf16_document_or_entity_units(bool entity)
    {
        string xml = entity ? "<!DOCTYPE String [<!ENTITY e '😀é'>]><String>&e;</String>" : "<String>😀é</String>";
        long exact = entity ? 3 : xml.Length;
        var restricted = new XmlSerializerOptions { AllowDtd = entity }; var relaxed = new XmlSerializerOptions { AllowDtd = entity };
        if (entity) { restricted.MaxCharactersFromEntities = exact - 1; relaxed.MaxCharactersFromEntities = exact; }
        else { restricted.MaxCharactersInDocument = exact - 1; relaxed.MaxCharactersInDocument = exact; }
        AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(xml.AsSpan(), restricted)), entity ? ParserErrorCode.EntityLimit : ParserErrorCode.DocumentLimit, entity ? "XML expanded entity character limit exceeded." : "XML document character limit exceeded.");
        Assert.Equal("😀é", S.Deserialize<string>(xml.AsSpan(), relaxed));
    }

    [Theory]
    [InlineData(2)][InlineData(8)]
    // Former native-selected coverage now uses the owned shipping reader.
    public void Skipped_content_and_consuming_converter_keep_native_depth_limits(int maxDepth)
    {
        var info = new XmlTypeInfo(typeof(Model), "r", () => new Model(), []);
        var options = new XmlSerializerOptions { MaxDepth = maxDepth, TypeInfoResolver = new Resolver(_ => info) };
        var converted = new XmlSerializerOptions { MaxDepth = maxDepth }; var converter = new StringConverter(); converted.Converters.Add(converter);
        const string objectXml = "<r><unknown><deeper/></unknown></r>", converterXml = "<String><a><b>value</b></a></String>";
        if (maxDepth == 2)
        {
            AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize<Model>(objectXml.AsSpan(), options)), ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.");
            AssertParserFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(converterXml.AsSpan(), converted)), ParserErrorCode.ElementNestingLimit, "XML element nesting limit exceeded.");
        }
        else { Assert.NotNull(S.Deserialize<Model>(objectXml.AsSpan(), options)); Assert.Equal("converted", S.Deserialize<string>(converterXml.AsSpan(), converted)); }
        Assert.Same(converted, converter.Seen); Assert.Equal(1, converter.Reads);
    }

    [Theory]
    [InlineData("<r/>", "Required member 'v' is missing.")]
    [InlineData("<r><v>11</v><v>17</v></r>", "Duplicate member 'v'.")]
    [InlineData("<r><unknown/></r>", "Unmapped XML member '{}unknown'.")]
    public void Binding_failures_preserve_prior_model_effects(string xml, string message)
    {
        int factories = 0, before = 0, after = 0, setters = 0;
        var info = new XmlTypeInfo(typeof(Model), "r", () => { factories++; return new Model(); },
            [new XmlPropertyInfo("v", typeof(int), _ => null, (o,v) => { setters++; ((Model)o).Value = (int)v!; }, XmlMemberKind.Element, "", true)], "", null, null, _ => before++, _ => after++);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info), UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        Assert.Contains(message, Assert.Throws<XmlProcessingException>(() => S.Deserialize<Model>(xml.AsSpan(), options)).Message);
        Assert.Equal(1, factories); Assert.Equal(1, before); Assert.Equal(0, after); Assert.Equal(xml.Contains("<v>", StringComparison.Ordinal) ? 1 : 0, setters);
    }

    [Theory]
    [InlineData("<r/>")][InlineData("tail")][InlineData("<")]
    public void Final_eof_failure_does_not_undo_completed_model_binding(string suffix)
    {
        int factories = 0, before = 0, after = 0;
        var info = new XmlTypeInfo(typeof(Model), "r", () => { factories++; return new Model(); }, [], "", null, null, _ => before++, _ => after++);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => info) };
        string xml = "<r/>" + new string(' ', 200_000) + suffix;
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<Model>(xml.AsSpan(), options));
        Assert.Equal(1, factories); Assert.Equal(1, before); Assert.True(options.IsReadOnly);
        int stringFactories = 0, stringBefore = 0, stringAfter = 0;
        var stringInfo = new XmlTypeInfo(typeof(Model), "r", () => { stringFactories++; return new Model(); }, [], "", null, null, _ => stringBefore++, _ => stringAfter++);
        var stringOptions = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => stringInfo) };
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<Model>(xml, stringOptions));
        Assert.Equal(1, stringFactories); Assert.Equal(1, stringBefore); Assert.True(stringOptions.IsReadOnly);
        using var native = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { CheckCharacters = true, IgnoreWhitespace = false, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        Assert.Equal(XmlNodeType.Element, native.MoveToContent()); Assert.Equal("r", native.LocalName); Assert.True(native.IsEmptyElement);
        // "tail" faults during native advancement before completion; the other suffixes complete binding before final document validation fails.
        if (suffix == "tail")
        {
            Assert.Throws<XmlException>(() => native.ReadStartElement()); Assert.Equal(0, after); Assert.Equal(0, stringAfter);
        }
        else
        {
            native.ReadStartElement(); Assert.Equal(XmlNodeType.Whitespace, native.NodeType);
            Assert.Throws<XmlException>(() => native.MoveToContent()); Assert.Equal(1, after); Assert.Equal(1, stringAfter);
        }
    }

    // Native resource diagnostics are retired; assert the owned normalized failure and actual parser cause.
    private static void AssertParserFailure(XmlProcessingException error, ParserErrorCode code, string rawMessage)
    {
        var failure = Assert.IsType<ParserFailure>(error.InnerException);
        Assert.Equal(code, failure.Code); Assert.Equal(rawMessage, failure.RawMessage);
        Assert.Contains(rawMessage, error.Message);
    }

    private static XmlPropertyInfo Property() => new("v", typeof(int), _ => throw new Exception("no getters"), (o,v) => ((Model)o).Value = (int)v!);
    private sealed class Model { public int Value; }
    private sealed class Child { }
    private sealed class Resolver(Func<Type, XmlTypeInfo?> resolve) : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type type) => resolve(type); }
    private sealed class IntConverter : XmlConverter<int>
    {
        internal int Reads, Writes; internal bool Consume = true; internal XmlSerializerOptions? Seen;
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) { Interlocked.Increment(ref Reads); Seen = options; return Consume ? XmlConvert.ToInt32(reader.ReadElementContentAsString()) : 0; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { Interlocked.Increment(ref Writes); writer.WriteString(XmlConvert.ToString(value)); }
    }
    private sealed class StringConverter : XmlConverter<string>
    {
        internal int Reads; internal XmlSerializerOptions? Seen;
        public override string Read(CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Seen = options; while (reader.Read()) { } return "converted"; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, string value, XmlSerializerOptions options) => throw new Exception("no writes");
    }
}
