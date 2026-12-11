using System.Reflection;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class ShouldSerializeTests
{
    [Fact]
    public void Predicate_is_an_immutable_nullable_definition_with_required_constructor_arguments()
    {
        var constructors = typeof(XmlPropertyInfo).GetConstructors().OrderBy(c => c.GetParameters().Length).ToArray(); Assert.Equal(new[] { 7, 8, 9, 11, 12, 13 }, constructors.Select(c => c.GetParameters().Length));
        Assert.All(constructors[2].GetParameters(), p => Assert.False(p.IsOptional));
        var property = typeof(XmlPropertyInfo).GetProperty(nameof(XmlPropertyInfo.ShouldSerialize))!; Assert.False(property.CanWrite);
        var nullable = new NullabilityInfoContext().Create(property); Assert.Equal(NullabilityState.Nullable, nullable.ReadState); Assert.Equal(NullabilityState.NotNull, nullable.GenericTypeArguments[0].ReadState); Assert.Equal(NullabilityState.Nullable, nullable.GenericTypeArguments[1].ReadState);
        Func<object, object?, bool> predicate = (_, _) => false;
        var member = new XmlPropertyInfo("v", typeof(string), _ => "value", null, XmlMemberKind.Element, "", false, int.MinValue, predicate);
        Assert.Same(predicate, member.ShouldSerialize); Assert.Equal(int.MinValue, member.Order);
        Assert.Null(new XmlPropertyInfo("v", typeof(int), _ => 1, null).ShouldSerialize);
        Assert.Null(new XmlPropertyInfo("v", typeof(int), _ => 1, null, XmlMemberKind.Element, "", false, 7).ShouldSerialize);
        Assert.Null(new XmlPropertyInfo("v", typeof(int), _ => 1, null, XmlMemberKind.Element, "", false, 7, null).ShouldSerialize);
        Assert.Throws<ArgumentNullException>(() => new XmlPropertyInfo("v", typeof(int), null!, null, XmlMemberKind.Element, "", false, 0, predicate));
    }

    [Theory]
    [InlineData("write-string", false)] [InlineData("write-string", true)]
    [InlineData("write-bytes", false)] [InlineData("write-bytes", true)]
    [InlineData("write-stream", false)] [InlineData("write-stream", true)]
    [InlineData("read-string", false)] [InlineData("read-string", true)]
    [InlineData("read-stream", false)] [InlineData("read-stream", true)]
    [InlineData("read-span", false)] [InlineData("read-span", true)]
    public void All_twelve_routes_use_phase_local_predicates_on_writes_only(string route, bool typed)
    {
        var value = new Model(); var info = new XmlTypeInfo<Model>("pred", () => new Model(), [
            Member("tail", typeof(int), 1, XmlMemberKind.Element, int.MaxValue, true),
            Member("hidden-a", typeof(int), 2, XmlMemberKind.Attribute, int.MinValue, false),
            Member("first", typeof(int), 3, XmlMemberKind.Element, int.MinValue, true, required: true),
            Member("shown", typeof(int), 4, XmlMemberKind.Attribute, int.MaxValue, true),
            Member("hidden-e", typeof(int), 5, XmlMemberKind.Element, 0, false),
            Member("nil", typeof(string), null, XmlMemberKind.Element, 0, true),
            Member("blank", typeof(string), null, XmlMemberKind.Attribute, 0, false)]);
        Assert.Empty(value.Trace); var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() }; XmlTypeInfo untyped = info;
        const string input = "<pred shown='14' hidden-a='12' blank='attr-read'><tail>11</tail><nil>read</nil><hidden-e>15</hidden-e><first>13</first></pred>";
        byte[] bytes = Encoding.UTF8.GetBytes(input); string wire = ""; Model? copy = null;
        switch (route) {
            case "write-string": wire = typed ? S.Serialize(value, options, info) : S.Serialize((object)value, options, untyped); break;
            case "write-bytes": wire = Encoding.UTF8.GetString(typed ? S.SerializeToUtf8Bytes(value, options, info) : S.SerializeToUtf8Bytes((object)value, options, untyped)); break;
            case "write-stream": using (var output = new MemoryStream()) { if (typed) S.Serialize(output, value, options, info); else S.Serialize(output, (object)value, options, untyped); Assert.True(output.CanWrite); wire = Encoding.UTF8.GetString(output.ToArray()); } break;
            case "read-string": copy = typed ? S.Deserialize(input, options, info) : (Model?)S.Deserialize(input, options, untyped); break;
            case "read-stream": using (var source = new MemoryStream(bytes)) { copy = typed ? S.Deserialize(source, options, info) : (Model?)S.Deserialize(source, options, untyped); Assert.True(source.CanRead); } break;
            default: copy = typed ? S.Deserialize(bytes.AsSpan(), options, info) : (Model?)S.Deserialize(bytes.AsSpan(), options, untyped); break;
        }
        if (route.StartsWith("write", StringComparison.Ordinal)) {
            var tree = XElement.Parse(wire); Assert.Equal(new[] { "shown" }, tree.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => a.Name.LocalName), StringComparer.Ordinal); Assert.Equal("4", tree.Attribute("shown")!.Value);
            Assert.Equal(new[] { "first", "nil", "tail" }, tree.Elements().Select(e => e.Name.LocalName), StringComparer.Ordinal); Assert.Equal("3", tree.Element("first")!.Value); Assert.Equal("1", tree.Element("tail")!.Value); Assert.Equal("true", tree.Element("nil")!.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance"))!.Value);
            Assert.Equal(new[] { "get:hidden-a", "predicate:hidden-a", "get:blank", "predicate:blank", "get:shown", "predicate:shown", "get:first", "predicate:first", "get:hidden-e", "predicate:hidden-e", "get:nil", "predicate:nil", "get:tail", "predicate:tail" }, value.Trace, StringComparer.Ordinal);
        }
        else {
            Assert.NotNull(copy); Assert.Empty(copy.Trace); Assert.Equal(7, copy.Seen.Count); Assert.Equal(11, copy.Seen["tail"]); Assert.Equal(12, copy.Seen["hidden-a"]); Assert.Equal(13, copy.Seen["first"]); Assert.Equal(14, copy.Seen["shown"]); Assert.Equal(15, copy.Seen["hidden-e"]); Assert.Equal("read", copy.Seen["nil"]); Assert.Equal("attr-read", copy.Seen["blank"]);
        }
    }

    [Theory]
    [InlineData(XmlMemberKind.Attribute, false, false)] [InlineData(XmlMemberKind.Attribute, false, true)]
    [InlineData(XmlMemberKind.Attribute, true, false)] [InlineData(XmlMemberKind.Attribute, true, true)]
    [InlineData(XmlMemberKind.Element, false, false)] [InlineData(XmlMemberKind.Element, false, true)]
    [InlineData(XmlMemberKind.Element, true, false)] [InlineData(XmlMemberKind.Element, true, true)]
    [InlineData(XmlMemberKind.Text, false, false)] [InlineData(XmlMemberKind.Text, false, true)]
    [InlineData(XmlMemberKind.Text, true, false)] [InlineData(XmlMemberKind.Text, true, true)]
    public void Predicate_order_preserves_required_and_null_policies(XmlMemberKind kind, bool required, bool ignoreNull)
    {
        foreach (object? value in new object?[] { null, "legal" }) foreach (bool? decision in new bool?[] { null, true, false }) {
            int gets = 0, calls = 0; Func<object, object?> get = _ => { gets++; return value; };
            var info = new XmlTypeInfo<Model>("p", null, [new XmlPropertyInfo("v", typeof(string), get, null, kind, "", required, 0, decision is null ? null : (_, v) => { calls++; Assert.Same(value, v); return decision.Value; })]);
            var options = new XmlSerializerOptions { IgnoreNullValues = ignoreNull }; string? wire = null; var error = Xunit.Record.Exception(() => { wire = S.Serialize(new Model(), options, info); });
            Assert.Equal(1, gets); Assert.Equal(decision is null ? 0 : 1, calls);
            if (decision == false) {
                if (required) Assert.Equal("Required member 'v' cannot be suppressed by ShouldSerialize.", Assert.IsType<XmlProcessingException>(error).Message);
                else { Assert.Null(error); Assert.Empty(XElement.Parse(wire!).Attributes()); Assert.Empty(XElement.Parse(wire!).Nodes()); }
            }
            else {
                var legacy = new XmlTypeInfo<Model>("p", null, [new XmlPropertyInfo("v", typeof(string), _ => value, null, kind, "", required, 0)]);
                string? control = null; var controlError = Xunit.Record.Exception(() => { control = S.Serialize(new Model(), new XmlSerializerOptions { IgnoreNullValues = ignoreNull }, legacy); });
                if (controlError is null) { Assert.Null(error); Assert.Equal(control, wire); }
                else { Assert.NotNull(error); Assert.Equal(controlError.GetType(), error.GetType()); Assert.Equal(controlError.Message, error.Message); }
            }
        }
    }

    [Theory]
    [InlineData("string")] [InlineData("bytes")] [InlineData("stream")]
    public void Getter_and_predicate_faults_keep_identity_without_retry_and_later_operations_reevaluate(string route)
    {
        foreach (bool getterFault in new[] { true, false }) {
            int gets = 0, calls = 0; bool fail = true; var failure = new IOException("callback failure");
            var info = new XmlTypeInfo<Model>("p", null, [new XmlPropertyInfo("v", typeof(int), _ => { gets++; if (getterFault && fail) throw failure; return 7; }, null, XmlMemberKind.Element, "", false, 0, (_, _) => { calls++; if (fail) throw failure; return true; })]);
            var options = new XmlSerializerOptions(); using var stream = new MemoryStream();
            void Write() { if (string.Equals(route, "string", StringComparison.Ordinal)) S.Serialize(new Model(), options, info); else if (string.Equals(route, "bytes", StringComparison.Ordinal)) S.SerializeToUtf8Bytes(new Model(), options, info); else S.Serialize(stream, new Model(), options, info); }
            Assert.Same(failure, Assert.Throws<IOException>(Write)); Assert.Equal(1, gets); Assert.Equal(getterFault ? 0 : 1, calls); Assert.True(options.IsReadOnly); Assert.True(stream.CanWrite);
            if (string.Equals(route, "stream", StringComparison.Ordinal)) Assert.NotEmpty(stream.ToArray());
            fail = false; Write(); Assert.Equal(2, gets); Assert.Equal(getterFault ? 1 : 2, calls);
        }
    }

    [Fact]
    public void Captured_values_are_not_refetched_or_deep_frozen_and_public_reentry_is_an_independent_operation()
    {
        int gets = 0, predicates = 0; var value = new Model(); value.Current = "before";
        var options = new XmlSerializerOptions(); var info = new XmlTypeInfo<Model>("p", null, [new XmlPropertyInfo("v", typeof(string), o => { gets++; return ((Model)o).Current; }, null, XmlMemberKind.Element, "", false, 0, (o,v) => { predicates++; Assert.Same(value, o); Assert.Equal("before", v); ((Model)o).Current = "after"; Assert.Equal("<inner>7</inner>", S.Serialize(7, options, new XmlTypeInfo<int>("inner", null, []))); return true; })]);
        Assert.Equal("<p><v>before</v></p>", S.Serialize(value, options, info)); Assert.Equal("after", value.Current); Assert.Equal(1, gets); Assert.Equal(1, predicates);
        var items = new List<int> { 1 }; var list = new XmlTypeInfo<Model>("p", null, [new XmlPropertyInfo("v", typeof(List<int>), _ => items, null, XmlMemberKind.Element, "", false, 0, (_,v) => { Assert.Same(items, v); items.Add(2); return true; })]);
        Assert.Equal("<p><v><Item>1</Item><Item>2</Item></v></p>", S.Serialize(value, options, list));
    }

    [Theory]
    [InlineData("dependency")] [InlineData("cycle")] [InlineData("depth")]
    public void False_optional_predicate_skips_unreached_element_dependencies_not_metadata_validation(string failure)
    {
        var value = new Model(); object child = string.Equals(failure, "cycle", StringComparison.Ordinal) ? value : string.Equals(failure, "depth", StringComparison.Ordinal) ? new Model() : new object(); Type type = string.Equals(failure, "dependency", StringComparison.Ordinal) ? typeof(object) : typeof(Model);
        XmlTypeInfo<Model> Info(bool allow) => new("p", null, [new XmlPropertyInfo("v", type, _ => child, null, XmlMemberKind.Element, "", false, 0, (_, _) => allow)]);
        var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine(), MaxDepth = string.Equals(failure, "depth", StringComparison.Ordinal) ? 1 : 64 };
        Assert.Empty(XElement.Parse(S.Serialize(value, options, Info(false))).Nodes());
        if (string.Equals(failure, "dependency", StringComparison.Ordinal)) Assert.Throws<NotSupportedException>(() => S.Serialize(value, options, Info(true)));
        else Assert.Throws<XmlProcessingException>(() => S.Serialize(value, options, Info(true)));
        Assert.Throws<NotSupportedException>(() => new XmlTypeInfo<Model>("p", null, [new XmlPropertyInfo("v", typeof(object), _ => child, null, XmlMemberKind.Attribute, "", false, 0, (_, _) => false)]));
    }

    [Fact]
    public void Converter_and_nil_roots_are_opaque_but_member_predicates_can_skip_a_converter()
    {
        int gets = 0, predicates = 0; var converter = new ModelConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var info = new XmlTypeInfo<Model>("p", () => new Model(), [new XmlPropertyInfo("v", typeof(string), _ => { gets++; return "value"; }, null, XmlMemberKind.Element, "", true, 0, (_, _) => { predicates++; throw new Exception("opaque predicate"); })]);
        Assert.Equal("<p>opaque</p>", S.Serialize(new Model(), options, info)); Assert.NotNull(S.Deserialize("<p>opaque</p>", options, info));
        Assert.Contains("nil=\"true\"", S.Serialize<Model>(null!, options, info)); Assert.Equal(0, gets); Assert.Equal(0, predicates);
        var outer = new XmlTypeInfo<Outer>("outer", null, [new XmlPropertyInfo("v", typeof(Model), _ => new Model(), null, XmlMemberKind.Element, "", false, 0, (_, _) => false)]);
        int calls = converter.Writes; Assert.Empty(XElement.Parse(S.Serialize(new Outer(), options, outer)).Nodes()); Assert.Equal(calls, converter.Writes);
    }

    [Theory]
    [InlineData("<p/>")] [InlineData("<p><v>1</v><v>2</v></p>")] [InlineData("<p><v>1</v><unknown/></p>")]
    [InlineData("<!DOCTYPE p [<!ENTITY e '1'>]><p><v>&e;</v></p>")] [InlineData("<p><v>1</v></p>trailing")]
    public void False_predicate_is_not_a_read_ignore_or_security_bypass(string xml)
    {
        int calls = 0; var info = new XmlTypeInfo<Model>("p", () => new Model(), [new XmlPropertyInfo("v", typeof(int), _ => 7, (o,v) => ((Model)o).Seen["v"] = v, XmlMemberKind.Element, "", true, 0, (_, _) => { calls++; return false; })]);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, info)); Assert.Equal(0, calls);
    }

    [Fact]
    public void Immutable_replacements_and_owner_caches_do_not_cache_predicate_results()
    {
        int left = 0, right = 0, calls = 0; var source = new XmlTypeInfo<Model>("p", () => new Model(), [new XmlPropertyInfo("v", typeof(int), _ => 7, null)]);
        var resolver = new FixedResolver(source); var a = new XmlSerializerOptions { TypeInfoResolver = resolver.WithAddedModifier(i => { Interlocked.Increment(ref left); return i; }) };
        var b = new XmlSerializerOptions { TypeInfoResolver = resolver.WithAddedModifier(i => { Interlocked.Increment(ref right); return new XmlTypeInfo(i.Type, i.RootName.Name, i.CreateObject, i.Properties.Select(p => new XmlPropertyInfo(p.Name, p.PropertyType, p.Get, p.Set, p.Kind, p.NamespaceUri, p.IsRequired, p.Order, (_, _) => { Interlocked.Increment(ref calls); return false; }))); }) };
        a.MakeReadOnly(); b.MakeReadOnly(); Parallel.For(0, 32, n => { var xml = XElement.Parse(S.Serialize(new Model(), n % 2 == 0 ? a : b)); Assert.Equal(n % 2 == 0 ? 1 : 0, xml.Elements().Count()); });
        Assert.Equal(1, left); Assert.Equal(1, right); Assert.Equal(16, calls); Assert.Null(source.Properties[0].ShouldSerialize);
    }

    private static XmlPropertyInfo Member(string name, Type type, object? value, XmlMemberKind kind, int order, bool decision, bool required = false) => new(name, type,
        o => { ((Model)o).Trace.Add("get:" + name); return value; }, (o,v) => ((Model)o).Seen[name] = v, kind, "", required, order,
        (o,v) => { ((Model)o).Trace.Add("predicate:" + name); Assert.Same(value, v); return decision; });
    public sealed class Model { public string Current { get; set; } = ""; public List<string> Trace { get; } = []; public Dictionary<string, object?> Seen { get; } = new(StringComparer.Ordinal); }
    public sealed class Outer { }
    private sealed class FixedResolver(XmlTypeInfo info) : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type type) => type == info.Type ? info : null; }
    private sealed class ModelConverter : XmlConverter<Model> { public int Writes; public override Model Read(CoreXmlReader reader, XmlSerializerOptions options) { Assert.Equal("opaque", reader.ReadElementContentAsString()); return new Model(); } public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Model value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); } }
}
