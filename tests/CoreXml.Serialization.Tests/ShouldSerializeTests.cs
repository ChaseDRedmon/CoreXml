using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class ShouldSerializeTests
{
    [Test]
    public void Predicate_is_an_immutable_nullable_definition_with_required_constructor_arguments()
    {
        var constructors = typeof(XmlPropertyInfo).GetConstructors().OrderBy(c => c.GetParameters().Length).ToArray(); constructors.Select(c => c.GetParameters().Length).ShouldBe(new[] { 7, 8, 9, 11, 12, 13 });
        constructors[2].GetParameters().ShouldAllMatch(p => p.IsOptional.ShouldBeFalse());
        var property = typeof(XmlPropertyInfo).GetProperty(nameof(XmlPropertyInfo.ShouldSerialize))!; property.CanWrite.ShouldBeFalse();
        var nullable = new NullabilityInfoContext().Create(property); nullable.ReadState.ShouldBe(NullabilityState.Nullable); nullable.GenericTypeArguments[0].ReadState.ShouldBe(NullabilityState.NotNull); nullable.GenericTypeArguments[1].ReadState.ShouldBe(NullabilityState.Nullable);
        Func<object, object?, bool> predicate = (_, _) => false;
        var member = new XmlPropertyInfo("v", typeof(string), _ => "value", null, XmlMemberKind.Element, "", false, int.MinValue, predicate);
        member.ShouldSerialize.ShouldBeSameAs(predicate); member.Order.ShouldBe(int.MinValue);
        new XmlPropertyInfo("v", typeof(int), _ => 1, null).ShouldSerialize.ShouldBeNull();
        new XmlPropertyInfo("v", typeof(int), _ => 1, null, XmlMemberKind.Element, "", false, 7).ShouldSerialize.ShouldBeNull();
        new XmlPropertyInfo("v", typeof(int), _ => 1, null, XmlMemberKind.Element, "", false, 7, null).ShouldSerialize.ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new XmlPropertyInfo("v", typeof(int), null!, null, XmlMemberKind.Element, "", false, 0, predicate));
    }
    [TestCase("write-string",false)] [TestCase("write-string",true)]
    [TestCase("write-bytes",false)] [TestCase("write-bytes",true)]
    [TestCase("write-stream",false)] [TestCase("write-stream",true)]
    [TestCase("read-string",false)] [TestCase("read-string",true)]
    [TestCase("read-stream",false)] [TestCase("read-stream",true)]
    [TestCase("read-span",false)] [TestCase("read-span",true)]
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
        value.Trace.ShouldBeEmpty(); var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() }; XmlTypeInfo untyped = info;
        const string input = "<pred shown='14' hidden-a='12' blank='attr-read'><tail>11</tail><nil>read</nil><hidden-e>15</hidden-e><first>13</first></pred>";
        byte[] bytes = Encoding.UTF8.GetBytes(input); string wire = ""; Model? copy = null;
        switch (route) {
            case "write-string": wire = typed ? S.Serialize(value, options, info) : S.Serialize((object)value, options, untyped); break;
            case "write-bytes": wire = Encoding.UTF8.GetString(typed ? S.SerializeToUtf8Bytes(value, options, info) : S.SerializeToUtf8Bytes((object)value, options, untyped)); break;
            case "write-stream": using (var output = new MemoryStream()) { if (typed) S.Serialize(output, value, options, info); else S.Serialize(output, (object)value, options, untyped); output.CanWrite.ShouldBeTrue(); wire = Encoding.UTF8.GetString(output.ToArray()); } break;
            case "read-string": copy = typed ? S.Deserialize(input, options, info) : (Model?)S.Deserialize(input, options, untyped); break;
            case "read-stream": using (var source = new MemoryStream(bytes)) { copy = typed ? S.Deserialize(source, options, info) : (Model?)S.Deserialize(source, options, untyped); source.CanRead.ShouldBeTrue(); } break;
            default: copy = typed ? S.Deserialize(bytes.AsSpan(), options, info) : (Model?)S.Deserialize(bytes.AsSpan(), options, untyped); break;
        }
        if (route.StartsWith("write", StringComparison.Ordinal)) {
            var tree = XElement.Parse(wire); NUnit.Framework.Assert.That(tree.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => a.Name.LocalName), Is.EqualTo(new[] { "shown" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); tree.Attribute("shown")!.Value.ShouldBe("4");
            NUnit.Framework.Assert.That(tree.Elements().Select(e => e.Name.LocalName), Is.EqualTo(new[] { "first", "nil", "tail" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); tree.Element("first")!.Value.ShouldBe("3"); tree.Element("tail")!.Value.ShouldBe("1"); tree.Element("nil")!.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance"))!.Value.ShouldBe("true");
            NUnit.Framework.Assert.That(value.Trace, Is.EqualTo(new[] { "get:hidden-a", "predicate:hidden-a", "get:blank", "predicate:blank", "get:shown", "predicate:shown", "get:first", "predicate:first", "get:hidden-e", "predicate:hidden-e", "get:nil", "predicate:nil", "get:tail", "predicate:tail" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }
        else {
            copy.ShouldNotBeNull(); copy.Trace.ShouldBeEmpty(); copy.Seen.Count.ShouldBe(7); copy.Seen["tail"].ShouldBe(11); copy.Seen["hidden-a"].ShouldBe(12); copy.Seen["first"].ShouldBe(13); copy.Seen["shown"].ShouldBe(14); copy.Seen["hidden-e"].ShouldBe(15); copy.Seen["nil"].ShouldBe("read"); copy.Seen["blank"].ShouldBe("attr-read");
        }
    }
    [TestCase(XmlMemberKind.Attribute,false,false)] [TestCase(XmlMemberKind.Attribute,false,true)]
    [TestCase(XmlMemberKind.Attribute,true,false)] [TestCase(XmlMemberKind.Attribute,true,true)]
    [TestCase(XmlMemberKind.Element,false,false)] [TestCase(XmlMemberKind.Element,false,true)]
    [TestCase(XmlMemberKind.Element,true,false)] [TestCase(XmlMemberKind.Element,true,true)]
    [TestCase(XmlMemberKind.Text,false,false)] [TestCase(XmlMemberKind.Text,false,true)]
    [TestCase(XmlMemberKind.Text,true,false)] [TestCase(XmlMemberKind.Text,true,true)]
    public void Predicate_order_preserves_required_and_null_policies(XmlMemberKind kind, bool required, bool ignoreNull)
    {
        foreach (object? value in new object?[] { null, "legal" }) foreach (bool? decision in new bool?[] { null, true, false }) {
            int gets = 0, calls = 0; Func<object, object?> get = _ => { gets++; return value; };
            var info = new XmlTypeInfo<Model>("p", null, [new XmlPropertyInfo("v", typeof(string), get, null, kind, "", required, 0, decision is null ? null : (_, v) => { calls++; v.ShouldBeSameAs(value); return decision.Value; })]);
            var options = new XmlSerializerOptions { IgnoreNullValues = ignoreNull }; string? wire = null; var error = TestRecord.Exception(() => { wire = S.Serialize(new Model(), options, info); });
            gets.ShouldBe(1); calls.ShouldBe(decision is null ? 0 : 1);
            if (decision == false) {
                if (required) error.ShouldBeOfType<XmlProcessingException>().Message.ShouldBe("Required member 'v' cannot be suppressed by ShouldSerialize.");
                else { error.ShouldBeNull(); XElement.Parse(wire!).Attributes().ShouldBeEmpty(); XElement.Parse(wire!).Nodes().ShouldBeEmpty(); }
            }
            else {
                var legacy = new XmlTypeInfo<Model>("p", null, [new XmlPropertyInfo("v", typeof(string), _ => value, null, kind, "", required, 0)]);
                string? control = null; var controlError = TestRecord.Exception(() => { control = S.Serialize(new Model(), new XmlSerializerOptions { IgnoreNullValues = ignoreNull }, legacy); });
                if (controlError is null) { error.ShouldBeNull(); wire.ShouldBe(control); }
                else { error.ShouldNotBeNull(); error.GetType().ShouldBe(controlError.GetType()); error.Message.ShouldBe(controlError.Message); }
            }
        }
    }
    [TestCase("string")] [TestCase("bytes")] [TestCase("stream")]
    public void Getter_and_predicate_faults_keep_identity_without_retry_and_later_operations_reevaluate(string route)
    {
        foreach (bool getterFault in new[] { true, false }) {
            int gets = 0, calls = 0; bool fail = true; var failure = new IOException("callback failure");
            var info = new XmlTypeInfo<Model>("p", null, [new XmlPropertyInfo("v", typeof(int), _ => { gets++; if (getterFault && fail) throw failure; return 7; }, null, XmlMemberKind.Element, "", false, 0, (_, _) => { calls++; if (fail) throw failure; return true; })]);
            var options = new XmlSerializerOptions(); using var stream = new MemoryStream();
            void Write() { if (string.Equals(route, "string", StringComparison.Ordinal)) S.Serialize(new Model(), options, info); else if (string.Equals(route, "bytes", StringComparison.Ordinal)) S.SerializeToUtf8Bytes(new Model(), options, info); else S.Serialize(stream, new Model(), options, info); }
            ShouldlyTestExtensions.ShouldThrowExact<IOException>(Write).ShouldBeSameAs(failure); gets.ShouldBe(1); calls.ShouldBe(getterFault ? 0 : 1); options.IsReadOnly.ShouldBeTrue(); stream.CanWrite.ShouldBeTrue();
            if (string.Equals(route, "stream", StringComparison.Ordinal)) stream.ToArray().ShouldNotBeEmpty();
            fail = false; Write(); gets.ShouldBe(2); calls.ShouldBe(getterFault ? 1 : 2);
        }
    }

    [Test]
    public void Captured_values_are_not_refetched_or_deep_frozen_and_public_reentry_is_an_independent_operation()
    {
        int gets = 0, predicates = 0; var value = new Model(); value.Current = "before";
        var options = new XmlSerializerOptions(); var info = new XmlTypeInfo<Model>("p", null, [new XmlPropertyInfo("v", typeof(string), o => { gets++; return ((Model)o).Current; }, null, XmlMemberKind.Element, "", false, 0, (o,v) => { predicates++; o.ShouldBeSameAs(value); v.ShouldBe("before"); ((Model)o).Current = "after"; S.Serialize(7, options, new XmlTypeInfo<int>("inner", null, [])).ShouldBe("<inner>7</inner>"); return true; })]);
        S.Serialize(value, options, info).ShouldBe("<p><v>before</v></p>"); value.Current.ShouldBe("after"); gets.ShouldBe(1); predicates.ShouldBe(1);
        var items = new List<int> { 1 }; var list = new XmlTypeInfo<Model>("p", null, [new XmlPropertyInfo("v", typeof(List<int>), _ => items, null, XmlMemberKind.Element, "", false, 0, (_,v) => { v.ShouldBeSameAs(items); items.Add(2); return true; })]);
        S.Serialize(value, options, list).ShouldBe("<p><v><Item>1</Item><Item>2</Item></v></p>");
    }
    [TestCase("dependency")] [TestCase("cycle")] [TestCase("depth")]
    public void False_optional_predicate_skips_unreached_element_dependencies_not_metadata_validation(string failure)
    {
        var value = new Model(); object child = string.Equals(failure, "cycle", StringComparison.Ordinal) ? value : string.Equals(failure, "depth", StringComparison.Ordinal) ? new Model() : new object(); Type type = string.Equals(failure, "dependency", StringComparison.Ordinal) ? typeof(object) : typeof(Model);
        XmlTypeInfo<Model> Info(bool allow) => new("p", null, [new XmlPropertyInfo("v", type, _ => child, null, XmlMemberKind.Element, "", false, 0, (_, _) => allow)]);
        var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine(), MaxDepth = string.Equals(failure, "depth", StringComparison.Ordinal) ? 1 : 64 };
        XElement.Parse(S.Serialize(value, options, Info(false))).Nodes().ShouldBeEmpty();
        if (string.Equals(failure, "dependency", StringComparison.Ordinal)) ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(value, options, Info(true)));
        else ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(value, options, Info(true)));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => new XmlTypeInfo<Model>("p", null, [new XmlPropertyInfo("v", typeof(object), _ => child, null, XmlMemberKind.Attribute, "", false, 0, (_, _) => false)]));
    }

    [Test]
    public void Converter_and_nil_roots_are_opaque_but_member_predicates_can_skip_a_converter()
    {
        int gets = 0, predicates = 0; var converter = new ModelConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
        var info = new XmlTypeInfo<Model>("p", () => new Model(), [new XmlPropertyInfo("v", typeof(string), _ => { gets++; return "value"; }, null, XmlMemberKind.Element, "", true, 0, (_, _) => { predicates++; throw new Exception("opaque predicate"); })]);
        S.Serialize(new Model(), options, info).ShouldBe("<p>opaque</p>"); S.Deserialize("<p>opaque</p>", options, info).ShouldNotBeNull();
        S.Serialize<Model>(null!, options, info).ShouldContain("nil=\"true\"",Shouldly.Case.Sensitive); gets.ShouldBe(0); predicates.ShouldBe(0);
        var outer = new XmlTypeInfo<Outer>("outer", null, [new XmlPropertyInfo("v", typeof(Model), _ => new Model(), null, XmlMemberKind.Element, "", false, 0, (_, _) => false)]);
        int calls = converter.Writes; XElement.Parse(S.Serialize(new Outer(), options, outer)).Nodes().ShouldBeEmpty(); converter.Writes.ShouldBe(calls);
    }
    [TestCase("<p/>")] [TestCase("<p><v>1</v><v>2</v></p>")] [TestCase("<p><v>1</v><unknown/></p>")]
    [TestCase("<!DOCTYPE p [<!ENTITY e '1'>]><p><v>&e;</v></p>")] [TestCase("<p><v>1</v></p>trailing")]
    public void False_predicate_is_not_a_read_ignore_or_security_bypass(string xml)
    {
        int calls = 0; var info = new XmlTypeInfo<Model>("p", () => new Model(), [new XmlPropertyInfo("v", typeof(int), _ => 7, (o,v) => ((Model)o).Seen["v"] = v, XmlMemberKind.Element, "", true, 0, (_, _) => { calls++; return false; })]);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }, info)); calls.ShouldBe(0);
    }

    [Test]
    public void Immutable_replacements_and_owner_caches_do_not_cache_predicate_results()
    {
        int left = 0, right = 0, calls = 0; var source = new XmlTypeInfo<Model>("p", () => new Model(), [new XmlPropertyInfo("v", typeof(int), _ => 7, null)]);
        var resolver = new FixedResolver(source); var a = new XmlSerializerOptions { TypeInfoResolver = resolver.WithAddedModifier(i => { Interlocked.Increment(ref left); return i; }) };
        var b = new XmlSerializerOptions { TypeInfoResolver = resolver.WithAddedModifier(i => { Interlocked.Increment(ref right); return new XmlTypeInfo(i.Type, i.RootName.Name, i.CreateObject, i.Properties.Select(p => new XmlPropertyInfo(p.Name, p.PropertyType, p.Get, p.Set, p.Kind, p.NamespaceUri, p.IsRequired, p.Order, (_, _) => { Interlocked.Increment(ref calls); return false; }))); }) };
        a.MakeReadOnly(); b.MakeReadOnly(); Parallel.For(0, 32, n => { var xml = XElement.Parse(S.Serialize(new Model(), n % 2 == 0 ? a : b)); xml.Elements().Count().ShouldBe(n % 2 == 0 ? 1 : 0); });
        left.ShouldBe(1); right.ShouldBe(1); calls.ShouldBe(16); source.Properties[0].ShouldSerialize.ShouldBeNull();
    }

    private static XmlPropertyInfo Member(string name, Type type, object? value, XmlMemberKind kind, int order, bool decision, bool required = false) => new(name, type,
        o => { ((Model)o).Trace.Add("get:" + name); return value; }, (o,v) => ((Model)o).Seen[name] = v, kind, "", required, order,
        (o,v) => { ((Model)o).Trace.Add("predicate:" + name); v.ShouldBeSameAs(value); return decision; });
    public sealed class Model { public string Current { get; set; } = ""; public List<string> Trace { get; } = []; public Dictionary<string, object?> Seen { get; } = new(StringComparer.Ordinal); }
    public sealed class Outer { }
    private sealed class FixedResolver(XmlTypeInfo info) : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type type) => type == info.Type ? info : null; }
    private sealed class ModelConverter : XmlConverter<Model> { public int Writes; public override Model Read(CoreXmlReader reader, XmlSerializerOptions options) { reader.ReadElementContentAsString().ShouldBe("opaque"); return new Model(); } public override void Write(global::CoreXml.CoreXmlWriter writer, Model value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); } }
}
