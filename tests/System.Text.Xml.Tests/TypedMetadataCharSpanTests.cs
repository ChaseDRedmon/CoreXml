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

public sealed class TypedMetadataCharSpanTests
{
    [Fact]
    public void Signature_has_exact_typed_return_required_metadata_last_and_warning_contract()
    {
        var definition = Assert.Single(typeof(S).GetMethods(BindingFlags.Public | BindingFlags.Static), m => m.Name == nameof(S.Deserialize) && m.IsGenericMethodDefinition &&
            m.GetParameters().Length == 3 && m.GetParameters()[0].ParameterType == typeof(ReadOnlySpan<char>) &&
            m.GetParameters()[2].ParameterType.IsGenericType && m.GetParameters()[2].ParameterType.GetGenericTypeDefinition() == typeof(XmlTypeInfo<>));
        Assert.Empty(Assert.Single(definition.GetGenericArguments()).GetGenericParameterConstraints());
        var method = definition.MakeGenericMethod(typeof(Model)); var p = method.GetParameters();
        Assert.Equal(typeof(Model), method.ReturnType); Assert.Equal(new[] { "xml", "options", "typeInfo" }, p.Select(x => x.Name));
        Assert.Equal(new[] { typeof(ReadOnlySpan<char>), typeof(XmlSerializerOptions), typeof(XmlTypeInfo<Model>) }, p.Select(x => x.ParameterType));
        var n = new NullabilityInfoContext(); Assert.Equal(NullabilityState.Nullable, n.Create(method.ReturnParameter).ReadState);
        Assert.All(p, x => { Assert.False(x.IsOptional); Assert.False(x.HasDefaultValue); Assert.Equal(NullabilityState.NotNull, n.Create(x).ReadState); });
        Assert.Equal("Xml", p[0].GetCustomAttribute<StringSyntaxAttribute>()!.Syntax);
        Assert.Equal("Nested XML contracts may reflect over members removed by trimming.", definition.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message);
        Assert.Equal("XML collection construction and nested contracts may require runtime code generation.", definition.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message);
    }

    [Fact]
    public void Metadata_then_options_null_guards_precede_freeze_and_user_effects()
    {
        int calls = 0; var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; throw new Exception("resolver"); }) };
        var info = new XmlTypeInfo<Model>("r", () => { calls++; throw new Exception("factory"); }, []);
        Assert.Equal("typeInfo", Assert.Throws<ArgumentNullException>(() => S.Deserialize<Model>("<bad".AsSpan(), options, null!)).ParamName);
        Assert.Equal("typeInfo", Assert.Throws<ArgumentNullException>(() => S.Deserialize<Model>("<bad".AsSpan(), null!, null!)).ParamName);
        Assert.Equal("options", Assert.Throws<ArgumentNullException>(() => S.Deserialize<Model>("<bad".AsSpan(), null!, info)).ParamName);
        Assert.Equal(0, calls); Assert.False(options.IsReadOnly);
    }

    [Fact]
    public void Typed_inference_arrays_slices_and_adapted_factory_preserve_values_and_identity()
    {
        int factories = 0; var derived = new Derived(); var property = Property(); var members = new[] { property };
        var info = new XmlTypeInfo<Model>("chosen", () => { factories++; return derived; }, members);
        var adapted = info.CreateObject; members[0] = new XmlPropertyInfo("wrong", typeof(string), _ => null, null);
        char[] chars = "xx<chosen><v>17</v></chosen>yy".ToCharArray(), before = (char[])chars.Clone();
        Model? sliced = S.Deserialize(chars.AsSpan(2, chars.Length - 4), new XmlSerializerOptions(), info);
        Assert.Same(derived, sliced); Assert.Equal(17, sliced!.Value); Assert.Equal(before, chars); Assert.Equal(1, factories);
        Model? array = S.Deserialize("<chosen><v>23</v></chosen>".ToCharArray(), new XmlSerializerOptions(), info);
        Assert.Same(derived, array); Assert.Equal(23, array!.Value); Assert.Equal(2, factories);
        Assert.Same(adapted, info.CreateObject); Assert.Same(property, Assert.Single(info.Properties)); Assert.Equal(typeof(Model), info.Type);
    }

    [Fact]
    public void Scalar_nullable_reference_nil_and_empty_inputs_keep_declared_T_semantics()
    {
        var options = new XmlSerializerOptions(); var integer = new XmlTypeInfo<int>("n", null, []);
        ReadOnlySpan<char> stack = stackalloc char[] { '<', 'n', '>', '1', '7', '<', '/', 'n', '>' };
        int value = S.Deserialize<int>(stack, options, integer); Assert.Equal(17, value);
        Assert.Equal(17, S.Deserialize<int?>("<n>17</n>".AsSpan(), options, new XmlTypeInfo<int?>("n", null, [])));
        const string nil = "<n xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>";
        Assert.Null(S.Deserialize<int?>(nil.AsSpan(), options, new XmlTypeInfo<int?>("n", null, [])));
        Assert.Null(S.Deserialize<string>(nil.AsSpan(), options, new XmlTypeInfo<string>("n", null, [])));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<int>(nil.AsSpan(), options, integer));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<int>(default(ReadOnlySpan<char>), options, integer));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<int>(ReadOnlySpan<char>.Empty, options, integer));
    }

    [Fact]
    public void Explicit_typed_root_does_not_replace_cached_success_miss_wrong_type_or_fault()
    {
        var explicitInfo = new XmlTypeInfo<Model>("chosen", () => new Model(), [Property()]);
        foreach (string kind in new[] { "success", "miss", "wrong", "fault" }) {
            int queries = 0; var fault = new FormatException("resolver sentinel"); var cached = new XmlTypeInfo<Model>("cached", () => new Model(), []);
            var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { queries++; return kind switch {
                "success" => cached, "miss" => null, "wrong" => new XmlTypeInfo<string>("s", null, []), _ => throw fault }; }) };
            Exception? first = Xunit.Record.Exception(() => options.GetTypeInfo(typeof(Model)));
            if (kind == "success") { Assert.Null(first); Assert.Same(cached, options.GetTypeInfo(typeof(Model))); }
            else { Assert.NotNull(first); if (kind == "fault") Assert.Same(fault, first); }
            Model? result = S.Deserialize<Model>("<chosen><v>17</v></chosen>".AsSpan(), options, explicitInfo);
            Assert.Equal(17, result!.Value); Assert.Equal(1, queries);
            if (kind == "success") Assert.Same(cached, options.GetTypeInfo(typeof(Model)));
            else Assert.Same(first, Xunit.Record.Exception(() => options.GetTypeInfo(typeof(Model))));
            Assert.Equal(1, queries);
        }
    }

    [Fact]
    public void Self_recursion_reuses_typed_root_and_only_reached_other_types_use_actual_options()
    {
        var root = new XmlTypeInfo<Model>("r", () => new Model(), [Property(),
            new XmlPropertyInfo("next", typeof(Model), _ => null, (o,v) => ((Model)o).Next = (Model?)v),
            new XmlPropertyInfo("child", typeof(Child), _ => null, (o,v) => ((Model)o).Other = (Child?)v)]);
        int queries = 0; var child = new XmlTypeInfo<Child>("unused", () => new Child(), [new XmlPropertyInfo("back", typeof(Model), _ => null, (o,v) => ((Child)o).Back = (Model?)v)]);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(t => { Assert.Equal(typeof(Child), t); queries++; return child; }) };
        Assert.NotNull(S.Deserialize<Model>("<r/>".AsSpan(), options, root)); Assert.Equal(0, queries);
        Model? result = S.Deserialize<Model>("<r><next><v>11</v></next><child><back><v>17</v></back></child></r>".AsSpan(), options, root);
        Assert.Equal(11, result!.Next!.Value); Assert.Equal(17, result.Other!.Back!.Value); Assert.Equal(1, queries);
        Assert.Same(child, options.GetTypeInfo(typeof(Child))); Assert.Equal(1, queries);
    }

    [Fact]
    public void Actual_options_converter_order_consumption_and_metadata_conflicts_are_preserved()
    {
        var first = new IntConverter(); var later = new IntConverter(); var options = new XmlSerializerOptions();
        options.Converters.Add(first); options.Converters.Add(later);
        Assert.Equal(17, S.Deserialize<int>("<n>17</n>".AsSpan(), options, new XmlTypeInfo<int>("n", null, [])));
        Assert.Same(options, first.Seen); Assert.Equal(1, first.Reads); Assert.Equal(0, later.Reads); Assert.True(options.IsReadOnly);
        var partial = new XmlSerializerOptions(); partial.Converters.Add(new IntConverter { Consume = false });
        Assert.Contains("Converter must consume exactly one complete element.", Assert.Throws<XmlProcessingException>(() => S.Deserialize<int>("<n>17</n>".AsSpan(), partial, new XmlTypeInfo<int>("n", null, []))).Message);
        foreach (bool callbacks in new[] { true, false }) {
            int effects = 0; var converter = new ModelConverter(); var policy = new XmlSerializerOptions(); policy.Converters.Add(converter);
            var info = new XmlTypeInfo<Model>("r", () => { effects++; return new Model(); }, [], "", null, null,
                callbacks ? _ => effects++ : null, null, callbacks ? null : XmlUnmappedMemberHandling.Disallow);
            string expected = callbacks ? "Lifecycle callbacks cannot be combined with an opaque converter." : "Unmapped-member handling cannot be combined with an opaque converter.";
            Assert.Equal(expected, Assert.Throws<NotSupportedException>(() => S.Deserialize<Model>("<r/>".AsSpan(), policy, info)).Message);
            Assert.Equal(0, effects); Assert.Equal(0, converter.Reads);
        }
    }

    [Fact]
    public void Namespace_case_required_and_unmapped_policies_keep_binding_effects()
    {
        int factories = 0, before = 0, after = 0; var model = new Model();
        var info = new XmlTypeInfo<Model>("r", () => { factories++; return model; }, [Property(ns: "urn:r", required: true)], "urn:r", null, null, _ => before++, _ => after++);
        var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        Assert.Equal(17, S.Deserialize<Model>("<r xmlns='urn:r'><V>17</V></r>".AsSpan(), options, info)!.Value);
        Assert.Equal((1, 1, 1), (factories, before, after));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<Model>("<r xmlns='wrong'/>".AsSpan(), options, info)); Assert.Equal((1, 1, 1), (factories, before, after));
        Assert.Contains("Required member 'v' is missing.", Assert.Throws<XmlProcessingException>(() => S.Deserialize<Model>("<r xmlns='urn:r'/>".AsSpan(), options, info)).Message);
        Assert.Contains("Unmapped XML member '{}v'.", Assert.Throws<XmlProcessingException>(() => S.Deserialize<Model>("<r xmlns='urn:r'><v xmlns=''>23</v></r>".AsSpan(), options, info)).Message);
        Assert.Equal((3, 3, 1), (factories, before, after)); Assert.Equal(17, model.Value);
    }

    [Fact]
    public void Copy_precedes_factory_mutation_and_decoded_text_keeps_unicode_EOL_and_declarations()
    {
        char[] chars = ("<r><v>17</v></r>" + new string(' ', 200_000)).ToCharArray();
        var info = new XmlTypeInfo<Model>("r", () => { Array.Fill(chars, 'x'); return new Model(); }, [Property()]);
        Assert.Equal(17, S.Deserialize<Model>(chars.AsSpan(), new XmlSerializerOptions(), info)!.Value); Assert.All(chars, c => Assert.Equal('x', c));
        var scalar = new XmlTypeInfo<string>("s", null, []);
        Assert.Equal("a\nb\né😀", S.Deserialize<string>("<s>a\r\nb\ré&#x1F600;</s>".AsSpan(), new XmlSerializerOptions(), scalar));
        foreach (string xml in new[] { "<?xml version='1.0' encoding='utf-16'?><s>Ω😀</s>", "<?xml version='1.0' encoding='iso-8859-1'?><s>é😀</s>" })
            Assert.Equal(S.Deserialize<string>(xml, new XmlSerializerOptions(), scalar), S.Deserialize<string>(xml.AsSpan(), new XmlSerializerOptions(), scalar));
        foreach (string bad in new[] { "\0", "\ud800", "\udc00", "\ufffe", "\u0001" })
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(("<s>" + bad + "</s>").AsSpan(), new XmlSerializerOptions(), scalar));
    }

    [Fact]
    public void DTD_external_denial_and_UTF16_quotas_have_positive_controls()
    {
        var scalar = new XmlTypeInfo<string>("s", null, []); const string dtd = "<!DOCTYPE s [<!ENTITY e 'ok'>]><s>&e;</s>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(dtd.AsSpan(), new XmlSerializerOptions(), scalar));
        Assert.Equal("ok", S.Deserialize<string>(dtd.AsSpan(), new XmlSerializerOptions { AllowDtd = true }, scalar));
        foreach (string xml in new[] { "<!DOCTYPE s SYSTEM 'urn:no'><s/>", "<!DOCTYPE s [<!ENTITY e SYSTEM 'urn:no'>]><s>&e;</s>" })
            Assert.Contains("External XML entities and DTDs are not permitted.", Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(xml.AsSpan(), new XmlSerializerOptions { AllowDtd = true }, scalar)).ToString());
        const string text = "<s>😀</s>"; Assert.Equal(9, text.Length);
        AssertOwnedFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(text.AsSpan(), new XmlSerializerOptions { MaxCharactersInDocument = 8 }, scalar)), ParserErrorCode.DocumentLimit);
        Assert.Equal("😀", S.Deserialize<string>(text.AsSpan(), new XmlSerializerOptions { MaxCharactersInDocument = 9 }, scalar));
        const string entity = "<!DOCTYPE s [<!ENTITY e '😀'>]><s>&e;</s>";
        AssertOwnedFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize<string>(entity.AsSpan(), new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 1 }, scalar)), ParserErrorCode.EntityLimit);
        Assert.Equal("😀", S.Deserialize<string>(entity.AsSpan(), new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }, scalar));
    }

    [Fact]
    public void Depth_is_enforced_in_skipped_and_converter_consumed_nodes()
    {
        const string xml = "<r><missing><deeper/></missing></r>";
        foreach (bool converter in new[] { false, true }) foreach (int depth in new[] { 2, 3 }) {
            var options = new XmlSerializerOptions { MaxDepth = depth }; if (converter) options.Converters.Add(new WalkingConverter());
            Func<object?> read = converter ? () => S.Deserialize<string>(xml.AsSpan(), options, new XmlTypeInfo<string>("r", null, []))
                : () => S.Deserialize<Model>(xml.AsSpan(), options, new XmlTypeInfo<Model>("r", () => new Model(), []));
            if (depth == 2) AssertOwnedFailure(Assert.Throws<XmlProcessingException>(() => read()), ParserErrorCode.ElementNestingLimit);
            else if (converter) Assert.Equal("converted", read()); else Assert.IsType<Model>(read());
        }
    }

    [Fact]
    public void Complete_document_EOF_failure_keeps_independent_string_and_native_controls()
    {
        foreach (string suffix in new[] { "<r/>", "tail", "<" }) {
            string xml = "<r/>" + new string(' ', 200_000) + suffix; int expectedAfter = suffix == "tail" ? 0 : 1;
            foreach (bool span in new[] { true, false }) {
                int factories = 0, before = 0, after = 0;
                var info = new XmlTypeInfo<Model>("r", () => { factories++; return new Model(); }, [], "", null, null, _ => before++, _ => after++);
                Assert.Throws<XmlProcessingException>(() => { if (span) S.Deserialize<Model>(xml.AsSpan(), new XmlSerializerOptions(), info); else S.Deserialize<Model>(xml, new XmlSerializerOptions(), info); });
                Assert.Equal((1, 1, expectedAfter), (factories, before, after));
            }
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { CheckCharacters = true, IgnoreWhitespace = false, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            Assert.Equal(XmlNodeType.Element, reader.MoveToContent());
            if (suffix == "tail") Assert.Throws<XmlException>(() => reader.ReadStartElement());
            else { reader.ReadStartElement(); Assert.Equal(XmlNodeType.Whitespace, reader.NodeType); Assert.Throws<XmlException>(() => reader.MoveToContent()); }
        }
    }

    // Native exception type/text is retired; these are owned parser reasons.
    private static void AssertOwnedFailure(XmlProcessingException error, ParserErrorCode code)
    {
        var cause = Assert.IsType<ParserFailure>(error.InnerException);
        Assert.Equal(code, cause.Code);
        string expected = code switch {
            ParserErrorCode.DocumentLimit => "XML document character limit exceeded.",
            ParserErrorCode.EntityLimit => "XML expanded entity character limit exceeded.",
            ParserErrorCode.ElementNestingLimit => "XML element nesting limit exceeded.",
            ParserErrorCode.DtdProhibited => "DTD processing is prohibited.",
            ParserErrorCode.ExternalResource => "External XML entities and DTDs are not permitted.",
            ParserErrorCode.UnsupportedEncoding => "The public byte reader supports only UTF-8 and UTF-16 encoding declarations.",
            _ => throw new ArgumentOutOfRangeException(nameof(code))
        };
        Assert.Equal(expected, cause.RawMessage);
        Assert.Equal(new XmlProcessingException(expected, null, cause.LineNumber, cause.LinePosition).Message, error.Message);
    }

    private static XmlPropertyInfo Property(string ns = "", bool required = false) => new("v", typeof(int), _ => null, (o,v) => ((Model)o).Value = (int)v!, namespaceUri: ns, isRequired: required);
    private class Model { public int Value; public Model? Next; public Child? Other; }
    private sealed class Derived : Model { }
    private sealed class Child { public Model? Back; }
    private sealed class Resolver(Func<Type, XmlTypeInfo?> resolve) : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type type) => resolve(type); }
    private sealed class IntConverter : XmlConverter<int>
    {
        public int Reads; public bool Consume = true; public XmlSerializerOptions? Seen;
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Seen = options; return Consume ? XmlConvert.ToInt32(reader.ReadElementContentAsString()) : 0; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => throw new Exception("write must not run");
    }
    private sealed class ModelConverter : XmlConverter<Model>
    {
        public int Reads; public override Model Read(CoreXmlReader reader, XmlSerializerOptions options) { Reads++; throw new Exception("read must not run"); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Model value, XmlSerializerOptions options) => throw new Exception("write must not run");
    }
    private sealed class WalkingConverter : XmlConverter<string>
    {
        public override string Read(CoreXmlReader reader, XmlSerializerOptions options) { while (reader.Read()) { } return "converted"; }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, string value, XmlSerializerOptions options) => throw new Exception("write must not run");
    }
}
