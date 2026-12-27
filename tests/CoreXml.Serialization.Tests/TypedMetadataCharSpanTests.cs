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

public sealed class TypedMetadataCharSpanTests
{
    [Test]
    public void Signature_has_exact_typed_return_required_metadata_last_and_warning_contract()
    {
        var definition = typeof(S).GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => string.Equals(m.Name, nameof(S.Deserialize), StringComparison.Ordinal) && m.IsGenericMethodDefinition &&
            m.GetParameters().Length == 3 && m.GetParameters()[0].ParameterType == typeof(ReadOnlySpan<char>) &&
            m.GetParameters()[2].ParameterType.IsGenericType && m.GetParameters()[2].ParameterType.GetGenericTypeDefinition() == typeof(XmlTypeInfo<>)).ShouldHaveSingleItem();
        definition.GetGenericArguments().ShouldHaveSingleItem().GetGenericParameterConstraints().ShouldBeEmpty();
        var method = definition.MakeGenericMethod(typeof(Model)); var p = method.GetParameters();
        method.ReturnType.ShouldBe(typeof(Model)); NUnit.Framework.Assert.That(p.Select(x => x.Name), Is.EqualTo(new[] { "xml", "options", "typeInfo" }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
        p.Select(x => x.ParameterType).ShouldBe(new[] { typeof(ReadOnlySpan<char>), typeof(XmlSerializerOptions), typeof(XmlTypeInfo<Model>) });
        var n = new NullabilityInfoContext(); n.Create(method.ReturnParameter).ReadState.ShouldBe(NullabilityState.Nullable);
        p.ShouldAllMatch(x => { x.IsOptional.ShouldBeFalse(); x.HasDefaultValue.ShouldBeFalse(); n.Create(x).ReadState.ShouldBe(NullabilityState.NotNull); });
        p[0].GetCustomAttribute<StringSyntaxAttribute>()!.Syntax.ShouldBe("Xml");
        definition.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message.ShouldBe("Nested XML contracts may reflect over members removed by trimming.");
        definition.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message.ShouldBe("XML collection construction and nested contracts may require runtime code generation.");
    }

    [Test]
    public void Metadata_then_options_null_guards_precede_freeze_and_user_effects()
    {
        int calls = 0; var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; throw new Exception("resolver"); }) };
        var info = new XmlTypeInfo<Model>("r", () => { calls++; throw new Exception("factory"); }, []);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize<Model>("<bad".AsSpan(), options, null!)).ParamName.ShouldBe("typeInfo");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize<Model>("<bad".AsSpan(), null!, null!)).ParamName.ShouldBe("typeInfo");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize<Model>("<bad".AsSpan(), null!, info)).ParamName.ShouldBe("options");
        calls.ShouldBe(0); options.IsReadOnly.ShouldBeFalse();
    }

    [Test]
    public void Typed_inference_arrays_slices_and_adapted_factory_preserve_values_and_identity()
    {
        int factories = 0; var derived = new Derived(); var property = Property(); var members = new[] { property };
        var info = new XmlTypeInfo<Model>("chosen", () => { factories++; return derived; }, members);
        var adapted = info.CreateObject; members[0] = new XmlPropertyInfo("wrong", typeof(string), _ => null, null);
        char[] chars = "xx<chosen><v>17</v></chosen>yy".ToCharArray(), before = (char[])chars.Clone();
        Model? sliced = S.Deserialize(chars.AsSpan(2, chars.Length - 4), new XmlSerializerOptions(), info);
        sliced.ShouldBeSameAs(derived); sliced!.Value.ShouldBe(17); chars.ShouldBe(before); factories.ShouldBe(1);
        Model? array = S.Deserialize("<chosen><v>23</v></chosen>".ToCharArray(), new XmlSerializerOptions(), info);
        array.ShouldBeSameAs(derived); array!.Value.ShouldBe(23); factories.ShouldBe(2);
        info.CreateObject.ShouldBeSameAs(adapted); info.Properties.ShouldHaveSingleItem().ShouldBeSameAs(property); info.Type.ShouldBe(typeof(Model));
    }

    [Test]
    public void Scalar_nullable_reference_nil_and_empty_inputs_keep_declared_T_semantics()
    {
        var options = new XmlSerializerOptions(); var integer = new XmlTypeInfo<int>("n", null, []);
        ReadOnlySpan<char> stack = stackalloc char[] { '<', 'n', '>', '1', '7', '<', '/', 'n', '>' };
        int value = S.Deserialize<int>(stack, options, integer); value.ShouldBe(17);
        S.Deserialize<int?>("<n>17</n>".AsSpan(), options, new XmlTypeInfo<int?>("n", null, [])).ShouldBe(17);
        const string nil = "<n xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>";
        S.Deserialize<int?>(nil.AsSpan(), options, new XmlTypeInfo<int?>("n", null, [])).ShouldBeNull();
        S.Deserialize<string>(nil.AsSpan(), options, new XmlTypeInfo<string>("n", null, [])).ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<int>(nil.AsSpan(), options, integer));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<int>(default(ReadOnlySpan<char>), options, integer));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<int>(ReadOnlySpan<char>.Empty, options, integer));
    }

    [Test]
    public void Explicit_typed_root_does_not_replace_cached_success_miss_wrong_type_or_fault()
    {
        var explicitInfo = new XmlTypeInfo<Model>("chosen", () => new Model(), [Property()]);
        foreach (string kind in new[] { "success", "miss", "wrong", "fault" }) {
            int queries = 0; var fault = new FormatException("resolver sentinel"); var cached = new XmlTypeInfo<Model>("cached", () => new Model(), []);
            var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { queries++; return kind switch {
                "success" => cached, "miss" => null, "wrong" => new XmlTypeInfo<string>("s", null, []), _ => throw fault }; }) };
            Exception? first = TestRecord.Exception(() => options.GetTypeInfo(typeof(Model)));
            if (string.Equals(kind, "success", StringComparison.Ordinal)) { first.ShouldBeNull(); options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(cached); }
            else { first.ShouldNotBeNull(); if (string.Equals(kind, "fault", StringComparison.Ordinal)) first.ShouldBeSameAs(fault); }
            Model? result = S.Deserialize<Model>("<chosen><v>17</v></chosen>".AsSpan(), options, explicitInfo);
            result!.Value.ShouldBe(17); queries.ShouldBe(1);
            if (string.Equals(kind, "success", StringComparison.Ordinal)) options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(cached);
            else TestRecord.Exception(() => options.GetTypeInfo(typeof(Model))).ShouldBeSameAs(first);
            queries.ShouldBe(1);
        }
    }

    [Test]
    public void Self_recursion_reuses_typed_root_and_only_reached_other_types_use_actual_options()
    {
        var root = new XmlTypeInfo<Model>("r", () => new Model(), [Property(),
            new XmlPropertyInfo("next", typeof(Model), _ => null, (o,v) => ((Model)o).Next = (Model?)v),
            new XmlPropertyInfo("child", typeof(Child), _ => null, (o,v) => ((Model)o).Other = (Child?)v)]);
        int queries = 0; var child = new XmlTypeInfo<Child>("unused", () => new Child(), [new XmlPropertyInfo("back", typeof(Model), _ => null, (o,v) => ((Child)o).Back = (Model?)v)]);
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(t => { t.ShouldBe(typeof(Child)); queries++; return child; }) };
        S.Deserialize<Model>("<r/>".AsSpan(), options, root).ShouldNotBeNull(); queries.ShouldBe(0);
        Model? result = S.Deserialize<Model>("<r><next><v>11</v></next><child><back><v>17</v></back></child></r>".AsSpan(), options, root);
        result!.Next!.Value.ShouldBe(11); result.Other!.Back!.Value.ShouldBe(17); queries.ShouldBe(1);
        options.GetTypeInfo(typeof(Child)).ShouldBeSameAs(child); queries.ShouldBe(1);
    }

    [Test]
    public void Actual_options_converter_order_consumption_and_metadata_conflicts_are_preserved()
    {
        var first = new IntConverter(); var later = new IntConverter(); var options = new XmlSerializerOptions();
        options.Converters.Add(first); options.Converters.Add(later);
        S.Deserialize<int>("<n>17</n>".AsSpan(), options, new XmlTypeInfo<int>("n", null, [])).ShouldBe(17);
        first.Seen.ShouldBeSameAs(options); first.Reads.ShouldBe(1); later.Reads.ShouldBe(0); options.IsReadOnly.ShouldBeTrue();
        var partial = new XmlSerializerOptions(); partial.Converters.Add(new IntConverter { Consume = false });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<int>("<n>17</n>".AsSpan(), partial, new XmlTypeInfo<int>("n", null, []))).Message.ShouldContain("Converter must consume exactly one complete element.",Shouldly.Case.Sensitive);
        foreach (bool callbacks in new[] { true, false }) {
            int effects = 0; var converter = new ModelConverter(); var policy = new XmlSerializerOptions(); policy.Converters.Add(converter);
            var info = new XmlTypeInfo<Model>("r", () => { effects++; return new Model(); }, [], "", null, null,
                callbacks ? _ => effects++ : null, null, callbacks ? null : XmlUnmappedMemberHandling.Disallow);
            string expected = callbacks ? "Lifecycle callbacks cannot be combined with an opaque converter." : "Unmapped-member handling cannot be combined with an opaque converter.";
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize<Model>("<r/>".AsSpan(), policy, info)).Message.ShouldBe(expected);
            effects.ShouldBe(0); converter.Reads.ShouldBe(0);
        }
    }

    [Test]
    public void Namespace_case_required_and_unmapped_policies_keep_binding_effects()
    {
        int factories = 0, before = 0, after = 0; var model = new Model();
        var info = new XmlTypeInfo<Model>("r", () => { factories++; return model; }, [Property(ns: "urn:r", required: true)], "urn:r", null, null, _ => before++, _ => after++);
        var options = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        S.Deserialize<Model>("<r xmlns='urn:r'><V>17</V></r>".AsSpan(), options, info)!.Value.ShouldBe(17);
        ((factories, before, after)).ShouldBe((1, 1, 1));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Model>("<r xmlns='wrong'/>".AsSpan(), options, info)); ((factories, before, after)).ShouldBe((1, 1, 1));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Model>("<r xmlns='urn:r'/>".AsSpan(), options, info)).Message.ShouldContain("Required member 'v' is missing.",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Model>("<r xmlns='urn:r'><v xmlns=''>23</v></r>".AsSpan(), options, info)).Message.ShouldContain("Unmapped XML member '{}v'.",Shouldly.Case.Sensitive);
        ((factories, before, after)).ShouldBe((3, 3, 1)); model.Value.ShouldBe(17);
    }

    [Test]
    public void Copy_precedes_factory_mutation_and_decoded_text_keeps_unicode_EOL_and_declarations()
    {
        char[] chars = ("<r><v>17</v></r>" + new string(' ', 200_000)).ToCharArray();
        var info = new XmlTypeInfo<Model>("r", () => { Array.Fill(chars, 'x'); return new Model(); }, [Property()]);
        S.Deserialize<Model>(chars.AsSpan(), new XmlSerializerOptions(), info)!.Value.ShouldBe(17); chars.ShouldAllMatch(c => c.ShouldBe('x'));
        var scalar = new XmlTypeInfo<string>("s", null, []);
        S.Deserialize<string>("<s>a\r\nb\ré&#x1F600;</s>".AsSpan(), new XmlSerializerOptions(), scalar).ShouldBe("a\nb\né😀");
        foreach (string xml in new[] { "<?xml version='1.0' encoding='utf-16'?><s>Ω😀</s>", "<?xml version='1.0' encoding='iso-8859-1'?><s>é😀</s>" })
            S.Deserialize<string>(xml.AsSpan(), new XmlSerializerOptions(), scalar).ShouldBe(S.Deserialize<string>(xml, new XmlSerializerOptions(), scalar));
        foreach (string bad in new[] { "\0", "\ud800", "\udc00", "\ufffe", "\u0001" })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(("<s>" + bad + "</s>").AsSpan(), new XmlSerializerOptions(), scalar));
    }

    [Test]
    public void DTD_external_denial_and_UTF16_quotas_have_positive_controls()
    {
        var scalar = new XmlTypeInfo<string>("s", null, []); const string dtd = "<!DOCTYPE s [<!ENTITY e 'ok'>]><s>&e;</s>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(dtd.AsSpan(), new XmlSerializerOptions(), scalar));
        S.Deserialize<string>(dtd.AsSpan(), new XmlSerializerOptions { AllowDtd = true }, scalar).ShouldBe("ok");
        foreach (string xml in new[] { "<!DOCTYPE s SYSTEM 'urn:no'><s/>", "<!DOCTYPE s [<!ENTITY e SYSTEM 'urn:no'>]><s>&e;</s>" })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(xml.AsSpan(), new XmlSerializerOptions { AllowDtd = true }, scalar)).ToString().ShouldContain("External XML entities and DTDs are not permitted.",Shouldly.Case.Sensitive);
        const string text = "<s>😀</s>"; text.Length.ShouldBe(9);
        AssertOwnedFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(text.AsSpan(), new XmlSerializerOptions { MaxCharactersInDocument = 8 }, scalar)), ParserErrorCode.DocumentLimit);
        S.Deserialize<string>(text.AsSpan(), new XmlSerializerOptions { MaxCharactersInDocument = 9 }, scalar).ShouldBe("😀");
        const string entity = "<!DOCTYPE s [<!ENTITY e '😀'>]><s>&e;</s>";
        AssertOwnedFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<string>(entity.AsSpan(), new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 1 }, scalar)), ParserErrorCode.EntityLimit);
        S.Deserialize<string>(entity.AsSpan(), new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }, scalar).ShouldBe("😀");
    }

    [Test]
    public void Depth_is_enforced_in_skipped_and_converter_consumed_nodes()
    {
        const string xml = "<r><missing><deeper/></missing></r>";
        foreach (bool converter in new[] { false, true }) foreach (int depth in new[] { 2, 3 }) {
            var options = new XmlSerializerOptions { MaxDepth = depth }; if (converter) options.Converters.Add(new WalkingConverter());
            Func<object?> read = converter ? () => S.Deserialize<string>(xml.AsSpan(), options, new XmlTypeInfo<string>("r", null, []))
                : () => S.Deserialize<Model>(xml.AsSpan(), options, new XmlTypeInfo<Model>("r", () => new Model(), []));
            if (depth == 2) AssertOwnedFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => read()), ParserErrorCode.ElementNestingLimit);
            else if (converter) read().ShouldBe("converted"); else read().ShouldBeOfType<Model>();
        }
    }

    [Test]
    public void Complete_document_EOF_failure_keeps_independent_string_and_native_controls()
    {
        foreach (string suffix in new[] { "<r/>", "tail", "<" }) {
            string xml = "<r/>" + new string(' ', 200_000) + suffix; int expectedAfter = string.Equals(suffix, "tail", StringComparison.Ordinal) ? 0 : 1;
            foreach (bool span in new[] { true, false }) {
                int factories = 0, before = 0, after = 0;
                var info = new XmlTypeInfo<Model>("r", () => { factories++; return new Model(); }, [], "", null, null, _ => before++, _ => after++);
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { if (span) S.Deserialize<Model>(xml.AsSpan(), new XmlSerializerOptions(), info); else S.Deserialize<Model>(xml, new XmlSerializerOptions(), info); });
                ((factories, before, after)).ShouldBe((1, 1, expectedAfter));
            }
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { CheckCharacters = true, IgnoreWhitespace = false, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            reader.MoveToContent().ShouldBe(XmlNodeType.Element);
            if (string.Equals(suffix, "tail", StringComparison.Ordinal)) ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => reader.ReadStartElement());
            else { reader.ReadStartElement(); reader.NodeType.ShouldBe(XmlNodeType.Whitespace); ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => reader.MoveToContent()); }
        }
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
        public override void Write(global::CoreXml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => throw new Exception("write must not run");
    }
    private sealed class ModelConverter : XmlConverter<Model>
    {
        public int Reads; public override Model Read(CoreXmlReader reader, XmlSerializerOptions options) { Reads++; throw new Exception("read must not run"); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, Model value, XmlSerializerOptions options) => throw new Exception("write must not run");
    }
    private sealed class WalkingConverter : XmlConverter<string>
    {
        public override string Read(CoreXmlReader reader, XmlSerializerOptions options) { while (reader.Read()) { } return "converted"; }
        public override void Write(global::CoreXml.CoreXmlWriter writer, string value, XmlSerializerOptions options) => throw new Exception("write must not run");
    }
}
