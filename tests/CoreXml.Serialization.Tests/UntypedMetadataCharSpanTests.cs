using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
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

public sealed class UntypedMetadataCharSpanTests
{
    [Test]
    public void Signature_is_exact_non_generic_nrt_and_warning_contract()
    {
        var m = typeof(S).GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => string.Equals(m.Name, nameof(S.Deserialize), StringComparison.Ordinal) && !m.IsGenericMethod &&
            m.GetParameters().Select(p => p.ParameterType).SequenceEqual(new[] { typeof(ReadOnlySpan<char>), typeof(XmlSerializerOptions), typeof(XmlTypeInfo) })).ShouldHaveSingleItem();
        var p = m.GetParameters(); NUnit.Framework.Assert.That(p.Select(x => x.Name), Is.EqualTo(new[] { "xml", "options", "typeInfo" }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal)); m.ReturnType.ShouldBe(typeof(object));
        p.ShouldAllMatch(x => { x.IsOptional.ShouldBeFalse(); x.HasDefaultValue.ShouldBeFalse(); });
        var n = new NullabilityInfoContext(); p.ShouldAllMatch(x => n.Create(x).ReadState.ShouldBe(NullabilityState.NotNull));
        n.Create(m.ReturnParameter).ReadState.ShouldBe(NullabilityState.Nullable);
        p[0].GetCustomAttribute<StringSyntaxAttribute>()!.Syntax.ShouldBe("Xml");
        m.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message.ShouldBe("Nested XML contracts may reflect over members removed by trimming.");
        m.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message.ShouldBe("XML collection construction and nested contracts may require runtime code generation.");
    }

    [Test]
    public void Nulls_then_every_invalid_root_fail_before_options_or_metadata_effects()
    {
        int queries = 0, factories = 0;
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { queries++; throw new Exception("resolver"); }) };
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize("<bad".AsSpan(), options, null!)).ParamName.ShouldBe("typeInfo");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize("<bad".AsSpan(), null!, Info(typeof(Model)))).ParamName.ShouldBe("options");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize("<bad".AsSpan(), (XmlSerializerOptions)null!, (XmlTypeInfo)null!)).ParamName.ShouldBe("typeInfo");
        foreach (Type t in InvalidTypes()) {
            var info = new XmlTypeInfo(t, "r", () => { factories++; return new Model(); }, []);
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Deserialize("<bad".AsSpan(), null!, info)).ParamName.ShouldBe("options");
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<bad".AsSpan(), options, info)).Message.ShouldBe($"'{t}' cannot be used as an XML metadata root.");
            options.IsReadOnly.ShouldBeFalse();
        }
        queries.ShouldBe(0); factories.ShouldBe(0); options.IsReadOnly.ShouldBeFalse();
    }

    [Test]
    public void Default_empty_slices_and_declared_metadata_type_are_authoritative()
    {
        var scalar = new XmlTypeInfo(typeof(string), "s", null, []);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(default(ReadOnlySpan<char>), new XmlSerializerOptions(), scalar));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(ReadOnlySpan<char>.Empty, new XmlSerializerOptions(), scalar));
        var model = new Model(); Func<object> factory = () => model; var prop = Property(); var members = new[] { prop };
        var info = new XmlTypeInfo(typeof(Model), "chosen", factory, members); members[0] = new XmlPropertyInfo("bad", typeof(string), _ => null, null);
        char[] input = "xx<chosen><v>17</v></chosen>yy".ToCharArray(), before = (char[])input.Clone(); var opts = new XmlSerializerOptions();
        S.Deserialize(input.AsSpan(2, input.Length - 4), opts, info).ShouldBeSameAs(model); model.Value.ShouldBe(17); input.ShouldBe(before);
        info.CreateObject.ShouldBeSameAs(factory); info.Properties.ShouldHaveSingleItem().ShouldBeSameAs(prop);
        int typedFactories = 0; var derived = new Derived();
        var typed = new XmlTypeInfo<Model>("typed", () => { typedFactories++; return derived; }, [Property()]);
        var adapted = typed.CreateObject;
        S.Deserialize("<typed><v>23</v></typed>".AsSpan(), new XmlSerializerOptions(), (XmlTypeInfo)typed).ShouldBeSameAs(derived);
        derived.Value.ShouldBe(23); typedFactories.ShouldBe(1); typed.CreateObject.ShouldBeSameAs(adapted);
        S.Deserialize("<s xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>".AsSpan(), opts, scalar).ShouldBeNull();
    }

    [Test]
    public void Explicit_info_is_operation_local_does_not_repair_cached_results_and_resolves_only_reached_types()
    {
        var a = new XmlTypeInfo(typeof(Model), "a", () => new Model(), [Property()]);
        var b = new XmlTypeInfo(typeof(Model), "b", () => new Model(), [Property()]); int queries = 0;
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(t => { t.ShouldBe(typeof(Model)); queries++; return a; }) };
        options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(a);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<a><v>17</v></a>".AsSpan(), options, b)).Message.ShouldContain("Expected root '{}b'.",Shouldly.Case.Sensitive);
        S.Deserialize("<b><v>17</v></b>".AsSpan(), options, b).ShouldBeOfType<Model>().Value.ShouldBe(17);
        options.GetTypeInfo(typeof(Model)).ShouldBeSameAs(a); queries.ShouldBe(1);
        foreach (string kind in new[] { "miss", "wrong", "fault" }) {
            var fault = new FormatException("resolver sentinel"); int calls = 0;
            var o = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; return kind switch { "miss" => null, "wrong" => Info(typeof(string)), _ => throw fault }; }) };
            var first = TestRecord.Exception(() => o.GetTypeInfo(typeof(Model))); first.ShouldNotBeNull();
            if (string.Equals(kind, "miss", StringComparison.Ordinal)) first.ShouldBeOfType<NotSupportedException>();
            else if (string.Equals(kind, "wrong", StringComparison.Ordinal)) first.ShouldBeOfType<InvalidOperationException>().Message.ShouldBe("Resolver returned metadata for a different type.");
            else first.ShouldBeSameAs(fault);
            S.Deserialize("<r/>".AsSpan(), o, Info(typeof(Model))).ShouldBeOfType<Model>();
            S.Deserialize("<r/>".AsSpan(), o, Info(typeof(Model))).ShouldBeOfType<Model>();
            TestRecord.Exception(() => o.GetTypeInfo(typeof(Model))).ShouldBeSameAs(first); calls.ShouldBe(1);
        }
        var parent = new XmlTypeInfo(typeof(Model), "r", () => new Model(), [new XmlPropertyInfo("child", typeof(Child), _ => null, (o,v) => ((Model)o).Other = (Child?)v)]);
        int children = 0; var childOptions = new XmlSerializerOptions { TypeInfoResolver = new Resolver(t => { t.ShouldBe(typeof(Child)); children++; return null; }) };
        S.Deserialize("<r/>".AsSpan(), childOptions, parent).ShouldBeOfType<Model>(); children.ShouldBe(0);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<r><child/></r>".AsSpan(), childOptions, parent)); children.ShouldBe(1);
    }

    [Test]
    public void Self_recursion_and_return_to_root_reuse_explicit_definition_while_other_types_use_actual_options()
    {
        var root = new XmlTypeInfo(typeof(Model), "r", () => new Model(), [Property(),
            new XmlPropertyInfo("next", typeof(Model), _ => null, (o,v) => ((Model)o).Next = (Model?)v),
            new XmlPropertyInfo("child", typeof(Child), _ => null, (o,v) => ((Model)o).Other = (Child?)v)]);
        var child = new XmlTypeInfo(typeof(Child), "unused", () => new Child(), [new XmlPropertyInfo("back", typeof(Model), _ => null, (o,v) => ((Child)o).Back = (Model?)v)]);
        int queries = 0; var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(t => { t.ShouldBe(typeof(Child)); queries++; return child; }) };
        var result = S.Deserialize("<r><next><v>11</v></next><child><back><v>17</v></back></child></r>".AsSpan(), options, root).ShouldBeOfType<Model>();
        result.Next!.Value.ShouldBe(11); result.Other!.Back!.Value.ShouldBe(17); queries.ShouldBe(1);
        options.GetTypeInfo(typeof(Child)).ShouldBeSameAs(child); queries.ShouldBe(1);
    }

    [Test]
    public void Options_converter_policies_callbacks_and_binding_effects_remain_native()
    {
        var c = new IntConverter(); var later = new IntConverter();
        var opts = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow,
            TypeInfoResolver = new Resolver(_ => throw new Exception("root rediscovery")) };
        opts.Converters.Add(c); opts.Converters.Add(later);
        S.Deserialize("<Int32>17</Int32>".AsSpan(), opts, new XmlTypeInfo(typeof(int), "Int32", null, [])).ShouldBe(17);
        c.Seen.ShouldBeSameAs(opts); c.Reads.ShouldBe(1); later.Reads.ShouldBe(0); opts.IsReadOnly.ShouldBeTrue();
        var info = new XmlTypeInfo(typeof(Model), "r", () => new Model(), [Property("v", required: true)]);
        S.Deserialize("<r><v>17</v></r>".AsSpan(), new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => throw new Exception("root rediscovery")) }, info).ShouldBeOfType<Model>().Value.ShouldBe(17);
        foreach (string xml in new[] { "<r/>", "<r><v>11</v><v>17</v></r>", "<r><v>11</v><unknown/></r>" }) {
            int factories = 0, before = 0, after = 0; var model = new Model();
            var binding = new XmlTypeInfo(typeof(Model), "r", () => { factories++; return model; }, [Property(required: true)], "", null, null, _ => before++, _ => after++);
            string message = string.Equals(xml, "<r/>", StringComparison.Ordinal) ? "Required member 'v' is missing." : xml.Contains("unknown", StringComparison.Ordinal) ? "Unmapped XML member '{}unknown'." : "Duplicate member 'v'.";
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml.AsSpan(), new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, binding)).Message.ShouldContain(message,Shouldly.Case.Sensitive);
            ((factories, before, after)).ShouldBe((1, 1, 0)); model.Value.ShouldBe(string.Equals(xml, "<r/>", StringComparison.Ordinal) ? 0 : 11);
        }
        int completed = 0; var empty = new XmlTypeInfo(typeof(Model), "r", () => new Model(), [], "", null, null, null, _ => completed++);
        S.Deserialize("<r/>".AsSpan(), new XmlSerializerOptions(), empty).ShouldBeOfType<Model>(); completed.ShouldBe(1);
        var namespaced = new XmlTypeInfo(typeof(Model), "r", () => new Model(), [Property("v", ns: "urn:r")], "urn:r");
        S.Deserialize("<r xmlns='urn:r'><v>19</v></r>".AsSpan(), new XmlSerializerOptions(), namespaced).ShouldBeOfType<Model>().Value.ShouldBe(19);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<r xmlns='urn:wrong'/>".AsSpan(), new XmlSerializerOptions(), namespaced));
        var policies = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        S.Deserialize("<r xmlns='urn:r'><V>19</V></r>".AsSpan(), policies, namespaced).ShouldBeOfType<Model>().Value.ShouldBe(19);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<r xmlns='urn:r'><V>19</V></r>".AsSpan(), new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, namespaced));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<r xmlns='urn:r'><v xmlns='wrong'>19</v></r>".AsSpan(), policies, namespaced));
    }

    [Test]
    public void Incomplete_converters_and_root_policy_conflicts_are_not_suppressed_by_metadata()
    {
        var partial = new XmlSerializerOptions(); partial.Converters.Add(new IntConverter { Consume = false });
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<n>17</n>".AsSpan(), partial, new XmlTypeInfo(typeof(int), "n", null, []))).Message.ShouldContain("Converter must consume exactly one complete element.",Shouldly.Case.Sensitive);
        foreach (bool callbacks in new[] { true, false }) {
            int effects = 0; var converter = new ModelConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
            var info = new XmlTypeInfo(typeof(Model), "r", () => { effects++; return new Model(); }, [], "", null, null,
                callbacks ? _ => effects++ : null, null, callbacks ? null : XmlUnmappedMemberHandling.Disallow);
            string message = callbacks ? "Lifecycle callbacks cannot be combined with an opaque converter." : "Unmapped-member handling cannot be combined with an opaque converter.";
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<r/>".AsSpan(), options, info)).Message.ShouldBe(message);
            effects.ShouldBe(0); converter.Reads.ShouldBe(0);
        }
    }

    [Test]
    public void Copy_precedes_factory_mutation_and_text_security_and_utf16_semantics_hold()
    {
        char[] chars = ("<r><v>17</v></r>" + new string(' ', 200_000)).ToCharArray();
        var info = new XmlTypeInfo(typeof(Model), "r", () => { Array.Fill(chars, 'x'); return new Model(); }, [Property()]);
        S.Deserialize(chars.AsSpan(), new XmlSerializerOptions(), info).ShouldBeOfType<Model>().Value.ShouldBe(17); chars.ShouldAllMatch(c => c.ShouldBe('x'));
        var scalar = new XmlTypeInfo(typeof(string), "s", null, []);
        S.Deserialize("<s>a\r\nb\ré&#x1F600;</s>".AsSpan(), new XmlSerializerOptions(), scalar).ShouldBe("a\nb\né😀");
        foreach (string xml in new[] { "<?xml version='1.0' encoding='utf-16'?><s>Ω😀</s>", "<?xml version='1.0' encoding='iso-8859-1'?><s>é😀</s>" })
            S.Deserialize(xml.AsSpan(), new XmlSerializerOptions(), scalar).ShouldBe(S.Deserialize(xml, new XmlSerializerOptions(), scalar));
        foreach (string bad in new[] { "\0", "\ud800", "\udc00", "\ufffe", "\u0001" }) ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(("<s>" + bad + "</s>").AsSpan(), new XmlSerializerOptions(), scalar));
        const string dtd = "<!DOCTYPE s [<!ENTITY e 'ok'>]><s>&e;</s>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(dtd.AsSpan(), new XmlSerializerOptions(), scalar));
        S.Deserialize(dtd.AsSpan(), new XmlSerializerOptions { AllowDtd = true }, scalar).ShouldBe("ok");
        foreach (string xml in new[] { "<!DOCTYPE s SYSTEM 'urn:no'><s/>", "<!DOCTYPE s [<!ENTITY e SYSTEM 'urn:no'>]><s>&e;</s>" })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml.AsSpan(), new XmlSerializerOptions { AllowDtd = true }, scalar)).ToString().ShouldContain("External XML entities and DTDs are not permitted.",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Utf16_document_and_entity_quotas_have_exact_positive_boundaries()
    {
        var scalar = new XmlTypeInfo(typeof(string), "s", null, []); const string xml = "<s>😀</s>"; xml.Length.ShouldBe(9);
        AssertOwnedFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml.AsSpan(), new XmlSerializerOptions { MaxCharactersInDocument = xml.Length - 1 }, scalar)), ParserErrorCode.DocumentLimit);
        S.Deserialize(xml.AsSpan(), new XmlSerializerOptions { MaxCharactersInDocument = xml.Length }, scalar).ShouldBe("😀");
        const string entity = "<!DOCTYPE s [<!ENTITY e '😀'>]><s>&e;</s>";
        AssertOwnedFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(entity.AsSpan(), new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 1 }, scalar)), ParserErrorCode.EntityLimit);
        S.Deserialize(entity.AsSpan(), new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }, scalar).ShouldBe("😀");
    }

    [Test]
    public void Depth_limits_cover_both_skipped_unknown_nodes_and_converter_consumption()
    {
        const string xml = "<r><missing><deeper/></missing></r>";
        foreach (bool converter in new[] { false, true }) {
            var info = converter ? new XmlTypeInfo(typeof(string), "r", null, []) : Info(typeof(Model));
            foreach (int depth in new[] { 2, 3 }) {
                var options = new XmlSerializerOptions { MaxDepth = depth }; if (converter) options.Converters.Add(new WalkingConverter());
                if (depth == 2) AssertOwnedFailure(ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml.AsSpan(), options, info)), ParserErrorCode.ElementNestingLimit);
                else if (converter) S.Deserialize(xml.AsSpan(), options, info).ShouldBe("converted");
                else S.Deserialize(xml.AsSpan(), options, info).ShouldBeOfType<Model>();
            }
        }
    }

    [Test]
    public void Final_eof_failure_has_independent_string_and_native_reader_controls()
    {
        foreach (string suffix in new[] { "<r/>", "tail", "<" }) {
            string xml = "<r/>" + new string(' ', 200_000) + suffix; int expectedAfter = string.Equals(suffix, "tail", StringComparison.Ordinal) ? 0 : 1;
            foreach (bool span in new[] { true, false }) {
                int factories = 0, before = 0, after = 0;
                var info = new XmlTypeInfo(typeof(Model), "r", () => { factories++; return new Model(); }, [], "", null, null, _ => before++, _ => after++);
                var options = new XmlSerializerOptions();
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { if (span) S.Deserialize(xml.AsSpan(), options, info); else S.Deserialize(xml, options, info); });
                ((factories, before, after)).ShouldBe((1, 1, expectedAfter)); options.IsReadOnly.ShouldBeTrue();
            }
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { CheckCharacters = true, IgnoreWhitespace = false, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            reader.MoveToContent().ShouldBe(XmlNodeType.Element);
            if (string.Equals(suffix, "tail", StringComparison.Ordinal)) ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => reader.ReadStartElement());
            else { reader.ReadStartElement(); reader.NodeType.ShouldBe(XmlNodeType.Whitespace); ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => reader.MoveToContent()); }
        }
    }

    private static XmlTypeInfo Info(Type type, string root = "r") => new(type, root, type == typeof(Model) ? () => new Model() : null, []);
    private static XmlPropertyInfo Property(string name = "v", bool required = false, string ns = "") => new(name, typeof(int), _ => null, (o,v) => ((Model)o).Value = (int)v!, namespaceUri: ns, isRequired: required);
    private static IEnumerable<Type> InvalidTypes() => [typeof(void), typeof(int).MakeByRefType(), typeof(int).MakePointerType(), typeof(Span<int>), FunctionPointer(), typeof(List<>), typeof(List<>).GetGenericArguments()[0]];
    private static Type FunctionPointer()
    {
        var c = CSharpCompilation.Create("UntypedSpanFunctionPointer", [CSharpSyntaxTree.ParseText("public unsafe class Holder { public delegate*<void> Value; }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        using var ms = new MemoryStream(); var emitted = c.Emit(ms); emitted.Success.ShouldBeTrue(string.Join(Environment.NewLine, emitted.Diagnostics));
        var type = Assembly.Load(ms.ToArray()).GetType("Holder")!.GetField("Value")!.FieldType; type.IsFunctionPointer.ShouldBeTrue(); return type;
    }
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
