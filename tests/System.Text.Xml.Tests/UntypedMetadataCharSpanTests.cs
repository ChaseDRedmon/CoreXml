using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class UntypedMetadataCharSpanTests
{
    [Fact]
    public void Signature_is_exact_non_generic_nrt_and_warning_contract()
    {
        var m = Assert.Single(typeof(S).GetMethods(BindingFlags.Public | BindingFlags.Static), m => m.Name == nameof(S.Deserialize) && !m.IsGenericMethod &&
            m.GetParameters().Select(p => p.ParameterType).SequenceEqual(new[] { typeof(ReadOnlySpan<char>), typeof(XmlSerializerOptions), typeof(XmlTypeInfo) }));
        var p = m.GetParameters(); Assert.Equal(new[] { "xml", "options", "typeInfo" }, p.Select(x => x.Name)); Assert.Equal(typeof(object), m.ReturnType);
        Assert.All(p, x => { Assert.False(x.IsOptional); Assert.False(x.HasDefaultValue); });
        var n = new NullabilityInfoContext(); Assert.All(p, x => Assert.Equal(NullabilityState.NotNull, n.Create(x).ReadState));
        Assert.Equal(NullabilityState.Nullable, n.Create(m.ReturnParameter).ReadState);
        Assert.Equal("Xml", p[0].GetCustomAttribute<StringSyntaxAttribute>()!.Syntax);
        Assert.Equal("Nested XML contracts may reflect over members removed by trimming.", m.GetCustomAttribute<RequiresUnreferencedCodeAttribute>()!.Message);
        Assert.Equal("XML collection construction and nested contracts may require runtime code generation.", m.GetCustomAttribute<RequiresDynamicCodeAttribute>()!.Message);
    }

    [Fact]
    public void Nulls_then_every_invalid_root_fail_before_options_or_metadata_effects()
    {
        int queries = 0, factories = 0;
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { queries++; throw new Exception("resolver"); }) };
        Assert.Equal("typeInfo", Assert.Throws<ArgumentNullException>(() => S.Deserialize("<bad".AsSpan(), options, null!)).ParamName);
        Assert.Equal("options", Assert.Throws<ArgumentNullException>(() => S.Deserialize("<bad".AsSpan(), null!, Info(typeof(Model)))).ParamName);
        Assert.Equal("typeInfo", Assert.Throws<ArgumentNullException>(() => S.Deserialize("<bad".AsSpan(), (XmlSerializerOptions)null!, (XmlTypeInfo)null!)).ParamName);
        foreach (Type t in InvalidTypes()) {
            var info = new XmlTypeInfo(t, "r", () => { factories++; return new Model(); }, []);
            Assert.Equal("options", Assert.Throws<ArgumentNullException>(() => S.Deserialize("<bad".AsSpan(), null!, info)).ParamName);
            Assert.Equal($"'{t}' cannot be used as an XML metadata root.", Assert.Throws<NotSupportedException>(() => S.Deserialize("<bad".AsSpan(), options, info)).Message);
            Assert.False(options.IsReadOnly);
        }
        Assert.Equal(0, queries); Assert.Equal(0, factories); Assert.False(options.IsReadOnly);
    }

    [Fact]
    public void Default_empty_slices_and_declared_metadata_type_are_authoritative()
    {
        var scalar = new XmlTypeInfo(typeof(string), "s", null, []);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(default(ReadOnlySpan<char>), new XmlSerializerOptions(), scalar));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(ReadOnlySpan<char>.Empty, new XmlSerializerOptions(), scalar));
        var model = new Model(); Func<object> factory = () => model; var prop = Property(); var members = new[] { prop };
        var info = new XmlTypeInfo(typeof(Model), "chosen", factory, members); members[0] = new XmlPropertyInfo("bad", typeof(string), _ => null, null);
        char[] input = "xx<chosen><v>17</v></chosen>yy".ToCharArray(), before = (char[])input.Clone(); var opts = new XmlSerializerOptions();
        Assert.Same(model, S.Deserialize(input.AsSpan(2, input.Length - 4), opts, info)); Assert.Equal(17, model.Value); Assert.Equal(before, input);
        Assert.Same(factory, info.CreateObject); Assert.Same(prop, Assert.Single(info.Properties));
        int typedFactories = 0; var derived = new Derived();
        var typed = new XmlTypeInfo<Model>("typed", () => { typedFactories++; return derived; }, [Property()]);
        var adapted = typed.CreateObject;
        Assert.Same(derived, S.Deserialize("<typed><v>23</v></typed>".AsSpan(), new XmlSerializerOptions(), (XmlTypeInfo)typed));
        Assert.Equal(23, derived.Value); Assert.Equal(1, typedFactories); Assert.Same(adapted, typed.CreateObject);
        Assert.Null(S.Deserialize("<s xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/>".AsSpan(), opts, scalar));
    }

    [Fact]
    public void Explicit_info_is_operation_local_does_not_repair_cached_results_and_resolves_only_reached_types()
    {
        var a = new XmlTypeInfo(typeof(Model), "a", () => new Model(), [Property()]);
        var b = new XmlTypeInfo(typeof(Model), "b", () => new Model(), [Property()]); int queries = 0;
        var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(t => { Assert.Equal(typeof(Model), t); queries++; return a; }) };
        Assert.Same(a, options.GetTypeInfo(typeof(Model)));
        Assert.Contains("Expected root '{}b'.", Assert.Throws<XmlProcessingException>(() => S.Deserialize("<a><v>17</v></a>".AsSpan(), options, b)).Message);
        Assert.Equal(17, Assert.IsType<Model>(S.Deserialize("<b><v>17</v></b>".AsSpan(), options, b)).Value);
        Assert.Same(a, options.GetTypeInfo(typeof(Model))); Assert.Equal(1, queries);
        foreach (string kind in new[] { "miss", "wrong", "fault" }) {
            var fault = new FormatException("resolver sentinel"); int calls = 0;
            var o = new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => { calls++; return kind switch { "miss" => null, "wrong" => Info(typeof(string)), _ => throw fault }; }) };
            var first = Xunit.Record.Exception(() => o.GetTypeInfo(typeof(Model))); Assert.NotNull(first);
            if (kind == "miss") Assert.IsType<NotSupportedException>(first);
            else if (kind == "wrong") Assert.Equal("Resolver returned metadata for a different type.", Assert.IsType<InvalidOperationException>(first).Message);
            else Assert.Same(fault, first);
            Assert.IsType<Model>(S.Deserialize("<r/>".AsSpan(), o, Info(typeof(Model))));
            Assert.IsType<Model>(S.Deserialize("<r/>".AsSpan(), o, Info(typeof(Model))));
            Assert.Same(first, Xunit.Record.Exception(() => o.GetTypeInfo(typeof(Model)))); Assert.Equal(1, calls);
        }
        var parent = new XmlTypeInfo(typeof(Model), "r", () => new Model(), [new XmlPropertyInfo("child", typeof(Child), _ => null, (o,v) => ((Model)o).Other = (Child?)v)]);
        int children = 0; var childOptions = new XmlSerializerOptions { TypeInfoResolver = new Resolver(t => { Assert.Equal(typeof(Child), t); children++; return null; }) };
        Assert.IsType<Model>(S.Deserialize("<r/>".AsSpan(), childOptions, parent)); Assert.Equal(0, children);
        Assert.Throws<NotSupportedException>(() => S.Deserialize("<r><child/></r>".AsSpan(), childOptions, parent)); Assert.Equal(1, children);
    }

    [Fact]
    public void Self_recursion_and_return_to_root_reuse_explicit_definition_while_other_types_use_actual_options()
    {
        var root = new XmlTypeInfo(typeof(Model), "r", () => new Model(), [Property(),
            new XmlPropertyInfo("next", typeof(Model), _ => null, (o,v) => ((Model)o).Next = (Model?)v),
            new XmlPropertyInfo("child", typeof(Child), _ => null, (o,v) => ((Model)o).Other = (Child?)v)]);
        var child = new XmlTypeInfo(typeof(Child), "unused", () => new Child(), [new XmlPropertyInfo("back", typeof(Model), _ => null, (o,v) => ((Child)o).Back = (Model?)v)]);
        int queries = 0; var options = new XmlSerializerOptions { TypeInfoResolver = new Resolver(t => { Assert.Equal(typeof(Child), t); queries++; return child; }) };
        var result = Assert.IsType<Model>(S.Deserialize("<r><next><v>11</v></next><child><back><v>17</v></back></child></r>".AsSpan(), options, root));
        Assert.Equal(11, result.Next!.Value); Assert.Equal(17, result.Other!.Back!.Value); Assert.Equal(1, queries);
        Assert.Same(child, options.GetTypeInfo(typeof(Child))); Assert.Equal(1, queries);
    }

    [Fact]
    public void Options_converter_policies_callbacks_and_binding_effects_remain_native()
    {
        var c = new IntConverter(); var later = new IntConverter();
        var opts = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow,
            TypeInfoResolver = new Resolver(_ => throw new Exception("root rediscovery")) };
        opts.Converters.Add(c); opts.Converters.Add(later);
        Assert.Equal(17, S.Deserialize("<Int32>17</Int32>".AsSpan(), opts, new XmlTypeInfo(typeof(int), "Int32", null, [])));
        Assert.Same(opts, c.Seen); Assert.Equal(1, c.Reads); Assert.Equal(0, later.Reads); Assert.True(opts.IsReadOnly);
        var info = new XmlTypeInfo(typeof(Model), "r", () => new Model(), [Property("v", required: true)]);
        Assert.Equal(17, Assert.IsType<Model>(S.Deserialize("<r><v>17</v></r>".AsSpan(), new XmlSerializerOptions { TypeInfoResolver = new Resolver(_ => throw new Exception("root rediscovery")) }, info)).Value);
        foreach (string xml in new[] { "<r/>", "<r><v>11</v><v>17</v></r>", "<r><v>11</v><unknown/></r>" }) {
            int factories = 0, before = 0, after = 0; var model = new Model();
            var binding = new XmlTypeInfo(typeof(Model), "r", () => { factories++; return model; }, [Property(required: true)], "", null, null, _ => before++, _ => after++);
            string message = xml == "<r/>" ? "Required member 'v' is missing." : xml.Contains("unknown", StringComparison.Ordinal) ? "Unmapped XML member '{}unknown'." : "Duplicate member 'v'.";
            Assert.Contains(message, Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml.AsSpan(), new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, binding)).Message);
            Assert.Equal((1, 1, 0), (factories, before, after)); Assert.Equal(xml == "<r/>" ? 0 : 11, model.Value);
        }
        int completed = 0; var empty = new XmlTypeInfo(typeof(Model), "r", () => new Model(), [], "", null, null, null, _ => completed++);
        Assert.IsType<Model>(S.Deserialize("<r/>".AsSpan(), new XmlSerializerOptions(), empty)); Assert.Equal(1, completed);
        var namespaced = new XmlTypeInfo(typeof(Model), "r", () => new Model(), [Property("v", ns: "urn:r")], "urn:r");
        Assert.Equal(19, Assert.IsType<Model>(S.Deserialize("<r xmlns='urn:r'><v>19</v></r>".AsSpan(), new XmlSerializerOptions(), namespaced)).Value);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize("<r xmlns='urn:wrong'/>".AsSpan(), new XmlSerializerOptions(), namespaced));
        var policies = new XmlSerializerOptions { PropertyNameCaseInsensitive = true, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        Assert.Equal(19, Assert.IsType<Model>(S.Deserialize("<r xmlns='urn:r'><V>19</V></r>".AsSpan(), policies, namespaced)).Value);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize("<r xmlns='urn:r'><V>19</V></r>".AsSpan(), new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, namespaced));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize("<r xmlns='urn:r'><v xmlns='wrong'>19</v></r>".AsSpan(), policies, namespaced));
    }

    [Fact]
    public void Incomplete_converters_and_root_policy_conflicts_are_not_suppressed_by_metadata()
    {
        var partial = new XmlSerializerOptions(); partial.Converters.Add(new IntConverter { Consume = false });
        Assert.Contains("Converter must consume exactly one complete element.", Assert.Throws<XmlProcessingException>(() => S.Deserialize("<n>17</n>".AsSpan(), partial, new XmlTypeInfo(typeof(int), "n", null, []))).Message);
        foreach (bool callbacks in new[] { true, false }) {
            int effects = 0; var converter = new ModelConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
            var info = new XmlTypeInfo(typeof(Model), "r", () => { effects++; return new Model(); }, [], "", null, null,
                callbacks ? _ => effects++ : null, null, callbacks ? null : XmlUnmappedMemberHandling.Disallow);
            string message = callbacks ? "Lifecycle callbacks cannot be combined with an opaque converter." : "Unmapped-member handling cannot be combined with an opaque converter.";
            Assert.Equal(message, Assert.Throws<NotSupportedException>(() => S.Deserialize("<r/>".AsSpan(), options, info)).Message);
            Assert.Equal(0, effects); Assert.Equal(0, converter.Reads);
        }
    }

    [Fact]
    public void Copy_precedes_factory_mutation_and_text_security_and_utf16_semantics_hold()
    {
        char[] chars = ("<r><v>17</v></r>" + new string(' ', 200_000)).ToCharArray();
        var info = new XmlTypeInfo(typeof(Model), "r", () => { Array.Fill(chars, 'x'); return new Model(); }, [Property()]);
        Assert.Equal(17, Assert.IsType<Model>(S.Deserialize(chars.AsSpan(), new XmlSerializerOptions(), info)).Value); Assert.All(chars, c => Assert.Equal('x', c));
        var scalar = new XmlTypeInfo(typeof(string), "s", null, []);
        Assert.Equal("a\nb\né😀", S.Deserialize("<s>a\r\nb\ré&#x1F600;</s>".AsSpan(), new XmlSerializerOptions(), scalar));
        foreach (string xml in new[] { "<?xml version='1.0' encoding='utf-16'?><s>Ω😀</s>", "<?xml version='1.0' encoding='iso-8859-1'?><s>é😀</s>" })
            Assert.Equal(S.Deserialize(xml, new XmlSerializerOptions(), scalar), S.Deserialize(xml.AsSpan(), new XmlSerializerOptions(), scalar));
        foreach (string bad in new[] { "\0", "\ud800", "\udc00", "\ufffe", "\u0001" }) Assert.Throws<XmlProcessingException>(() => S.Deserialize(("<s>" + bad + "</s>").AsSpan(), new XmlSerializerOptions(), scalar));
        const string dtd = "<!DOCTYPE s [<!ENTITY e 'ok'>]><s>&e;</s>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(dtd.AsSpan(), new XmlSerializerOptions(), scalar));
        Assert.Equal("ok", S.Deserialize(dtd.AsSpan(), new XmlSerializerOptions { AllowDtd = true }, scalar));
        foreach (string xml in new[] { "<!DOCTYPE s SYSTEM 'urn:no'><s/>", "<!DOCTYPE s [<!ENTITY e SYSTEM 'urn:no'>]><s>&e;</s>" })
            Assert.Contains("External XML entities and DTDs are not permitted.", Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml.AsSpan(), new XmlSerializerOptions { AllowDtd = true }, scalar)).ToString());
    }

    [Fact]
    public void Utf16_document_and_entity_quotas_have_exact_positive_boundaries()
    {
        var scalar = new XmlTypeInfo(typeof(string), "s", null, []); const string xml = "<s>😀</s>"; Assert.Equal(9, xml.Length);
        AssertOwnedFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml.AsSpan(), new XmlSerializerOptions { MaxCharactersInDocument = xml.Length - 1 }, scalar)), ParserErrorCode.DocumentLimit);
        Assert.Equal("😀", S.Deserialize(xml.AsSpan(), new XmlSerializerOptions { MaxCharactersInDocument = xml.Length }, scalar));
        const string entity = "<!DOCTYPE s [<!ENTITY e '😀'>]><s>&e;</s>";
        AssertOwnedFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(entity.AsSpan(), new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 1 }, scalar)), ParserErrorCode.EntityLimit);
        Assert.Equal("😀", S.Deserialize(entity.AsSpan(), new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }, scalar));
    }

    [Fact]
    public void Depth_limits_cover_both_skipped_unknown_nodes_and_converter_consumption()
    {
        const string xml = "<r><missing><deeper/></missing></r>";
        foreach (bool converter in new[] { false, true }) {
            var info = converter ? new XmlTypeInfo(typeof(string), "r", null, []) : Info(typeof(Model));
            foreach (int depth in new[] { 2, 3 }) {
                var options = new XmlSerializerOptions { MaxDepth = depth }; if (converter) options.Converters.Add(new WalkingConverter());
                if (depth == 2) AssertOwnedFailure(Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml.AsSpan(), options, info)), ParserErrorCode.ElementNestingLimit);
                else if (converter) Assert.Equal("converted", S.Deserialize(xml.AsSpan(), options, info));
                else Assert.IsType<Model>(S.Deserialize(xml.AsSpan(), options, info));
            }
        }
    }

    [Fact]
    public void Final_eof_failure_has_independent_string_and_native_reader_controls()
    {
        foreach (string suffix in new[] { "<r/>", "tail", "<" }) {
            string xml = "<r/>" + new string(' ', 200_000) + suffix; int expectedAfter = suffix == "tail" ? 0 : 1;
            foreach (bool span in new[] { true, false }) {
                int factories = 0, before = 0, after = 0;
                var info = new XmlTypeInfo(typeof(Model), "r", () => { factories++; return new Model(); }, [], "", null, null, _ => before++, _ => after++);
                var options = new XmlSerializerOptions();
                Assert.Throws<XmlProcessingException>(() => { if (span) S.Deserialize(xml.AsSpan(), options, info); else S.Deserialize(xml, options, info); });
                Assert.Equal((1, 1, expectedAfter), (factories, before, after)); Assert.True(options.IsReadOnly);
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

    private static XmlTypeInfo Info(Type type, string root = "r") => new(type, root, type == typeof(Model) ? () => new Model() : null, []);
    private static XmlPropertyInfo Property(string name = "v", bool required = false, string ns = "") => new(name, typeof(int), _ => null, (o,v) => ((Model)o).Value = (int)v!, namespaceUri: ns, isRequired: required);
    private static IEnumerable<Type> InvalidTypes() => [typeof(void), typeof(int).MakeByRefType(), typeof(int).MakePointerType(), typeof(Span<int>), FunctionPointer(), typeof(List<>), typeof(List<>).GetGenericArguments()[0]];
    private static Type FunctionPointer()
    {
        var c = CSharpCompilation.Create("UntypedSpanFunctionPointer", [CSharpSyntaxTree.ParseText("public unsafe class Holder { public delegate*<void> Value; }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        using var ms = new MemoryStream(); var emitted = c.Emit(ms); Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var type = Assembly.Load(ms.ToArray()).GetType("Holder")!.GetField("Value")!.FieldType; Assert.True(type.IsFunctionPointer); return type;
    }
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
