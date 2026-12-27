using System.Text;
using CoreXml;
using CoreXml.Serialization.Metadata;
using System.Xml.Linq;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class MemberOrderTests
{
    [TestCase(int.MinValue)] [TestCase(-1)] [TestCase(0)] [TestCase(1)] [TestCase(int.MaxValue)]
    public void Order_is_immutable_and_old_constructor_identity_defaults_and_validation_remain(int order)
    {
        var constructors = typeof(XmlPropertyInfo).GetConstructors().OrderBy(c => c.GetParameters().Length).ToArray(); constructors.Length.ShouldBe(6);
        constructors[0].GetParameters().Length.ShouldBe(7); constructors[1].GetParameters().Length.ShouldBe(8);
        var old = constructors[0].GetParameters(); old[4].DefaultValue.ShouldBe(XmlMemberKind.Element); old[5].DefaultValue.ShouldBe(""); old[6].DefaultValue.ShouldBe(false);
        constructors[1].GetParameters().ShouldAllMatch(p => p.IsOptional.ShouldBeFalse()); typeof(XmlPropertyInfo).GetProperty(nameof(XmlPropertyInfo.Order))!.CanWrite.ShouldBeFalse();
        new XmlPropertyInfo("v", typeof(int), _ => 1, null).Order.ShouldBe(0);
        new XmlPropertyInfo("v", typeof(int), _ => 1, null, XmlMemberKind.Element).Order.ShouldBe(0);
        new XmlPropertyInfo("v", typeof(int), _ => 1, null, XmlMemberKind.Element, "").Order.ShouldBe(0);
        new XmlPropertyInfo("v", typeof(int), _ => 1, null, XmlMemberKind.Element, "", false).Order.ShouldBe(0);
        new XmlPropertyInfo("v", typeof(int), _ => 1, null, XmlMemberKind.Element, "", false, order).Order.ShouldBe(order);
    }
    [TestCase("type")] [TestCase("getter")] [TestCase("namespace")] [TestCase("kind")] [TestCase("name")] [TestCase("xmlns")] [TestCase("nil")]
    public void New_constructor_delegates_to_exact_legacy_boundary_checks(string failure)
    {
        Type type = string.Equals(failure, "type", StringComparison.Ordinal) ? null! : typeof(int); Func<object, object?> get = string.Equals(failure, "getter", StringComparison.Ordinal) ? null! : _ => 1;
        string ns = string.Equals(failure, "namespace", StringComparison.Ordinal) ? null! : string.Equals(failure, "nil", StringComparison.Ordinal) ? "http://www.w3.org/2001/XMLSchema-instance" : "";
        string name = string.Equals(failure, "name", StringComparison.Ordinal) ? "bad name" : string.Equals(failure, "xmlns", StringComparison.Ordinal) ? "xmlns" : string.Equals(failure, "nil", StringComparison.Ordinal) ? "nil" : "v";
        var kind = string.Equals(failure, "kind", StringComparison.Ordinal) ? (XmlMemberKind)99 : failure is "xmlns" or "nil" ? XmlMemberKind.Attribute : XmlMemberKind.Element;
        var old = TestRecord.Exception(() => new XmlPropertyInfo(name, type, get, null, kind, ns, false));
        var current = TestRecord.Exception(() => new XmlPropertyInfo(name, type, get, null, kind, ns, false, int.MinValue));
        old.ShouldNotBeNull(); current.ShouldNotBeNull(); current.GetType().ShouldBe(old.GetType()); current.Message.ShouldBe(old.Message);
        if (old is ArgumentException a) current.ShouldBeAssignableTo<ArgumentException>().ParamName.ShouldBe(a.ParamName);
    }
    [TestCase("write-string",false)] [TestCase("write-string",true)]
    [TestCase("write-bytes",false)] [TestCase("write-bytes",true)]
    [TestCase("write-stream",false)] [TestCase("write-stream",true)]
    [TestCase("read-string",false)] [TestCase("read-string",true)]
    [TestCase("read-stream",false)] [TestCase("read-stream",true)]
    [TestCase("read-span",false)] [TestCase("read-span",true)]
    public void All_twelve_metadata_routes_use_one_sorted_definition_with_correct_read_indices(string route, bool typed)
    {
        int factories = 0; var value = new Model(); var info = new XmlTypeInfo<Model>("member", () => { factories++; return new Model(); }, Members());
        NUnit.Framework.Assert.That(info.Properties.Select(p => p.Name), Is.EqualTo(new[] { "first", "low", "zero", "other", "tail", "high" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        info.Properties.Select(p => p.Order).ShouldBe(new[] { int.MinValue, int.MinValue, 0, 0, int.MaxValue, int.MaxValue });
        value.Trace.ShouldBeEmpty(); factories.ShouldBe(0); var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() }; XmlTypeInfo untyped = info;
        string wire = ""; Model? copy = null; const string input = "<member high='2' low='4'><tail>1</tail><other>6</other><zero>5</zero><first>3</first></member>";
        byte[] bytes = Encoding.UTF8.GetBytes(input);
        switch (route) {
            case "write-string": wire = typed ? S.Serialize(value, options, info) : S.Serialize((object)value, options, untyped); break;
            case "write-bytes": wire = Encoding.UTF8.GetString(typed ? S.SerializeToUtf8Bytes(value, options, info) : S.SerializeToUtf8Bytes((object)value, options, untyped)); break;
            case "write-stream":
                using (var output = new MemoryStream()) { if (typed) S.Serialize(output, value, options, info); else S.Serialize(output, (object)value, options, untyped); output.CanWrite.ShouldBeTrue(); wire = Encoding.UTF8.GetString(output.ToArray()); }
                break;
            case "read-string": copy = typed ? S.Deserialize(input, options, info) : (Model?)S.Deserialize(input, options, untyped); break;
            case "read-stream":
                using (var source = new MemoryStream(bytes)) { copy = typed ? S.Deserialize(source, options, info) : (Model?)S.Deserialize(source, options, untyped); source.CanRead.ShouldBeTrue(); }
                break;
            default: copy = typed ? S.Deserialize(bytes.AsSpan(), options, info) : (Model?)S.Deserialize(bytes.AsSpan(), options, untyped); break;
        }
        if (route.StartsWith("write", StringComparison.Ordinal)) {
            wire.ShouldBe("<member low=\"4\" high=\"2\"><first>3</first><zero>5</zero><other>6</other><tail>1</tail></member>");
            NUnit.Framework.Assert.That(value.Trace, Is.EqualTo(new[] { "low", "high", "first", "zero", "other", "tail" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); factories.ShouldBe(0);
        }
        else {
            copy.ShouldNotBeNull(); copy.Trace.ShouldBeEmpty(); copy.Seen.Count.ShouldBe(6); copy.Seen["tail"].ShouldBe(1); copy.Seen["high"].ShouldBe(2); copy.Seen["first"].ShouldBe(3); copy.Seen["low"].ShouldBe(4); copy.Seen["zero"].ShouldBe(5); copy.Seen["other"].ShouldBe(6); factories.ShouldBe(1);
        }
    }

    [Test]
    public void Sorting_owns_storage_preserves_member_identity_and_does_not_modify_supplied_list()
    {
        var members = Members(); var original = members.ToArray(); var list = members.ToList(); var info = new XmlTypeInfo<Model>("member", () => new Model(), list);
        list.ShouldBe(original); info.Properties[0].ShouldBeSameAs(original[2]); info.Properties[2].ShouldBeSameAs(original[4]); info.Properties[3].ShouldBeSameAs(original[5]);
        var arrayInfo = new XmlTypeInfo<Model>("member", () => new Model(), members);
        list.Clear(); members[2] = new XmlPropertyInfo("poison", typeof(int), _ => throw new Exception("poison"), null);
        arrayInfo.Properties[0].ShouldBeSameAs(original[2]); info.Properties[0].Name.ShouldBe("first"); info.Properties.Count.ShouldBe(6);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ((IList<XmlPropertyInfo>)info.Properties).Add(original[0]));
    }
    [TestCase(false)] [TestCase(true)]
    public void Source_is_consumed_once_and_disposed_with_exact_enumeration_failure(bool fail)
    {
        int starts = 0, disposals = 0, yields = 0; var failure = new IOException("enumeration failure");
        IEnumerable<XmlPropertyInfo> Source() { starts++; try { yields++; yield return Members()[0]; if (fail) throw failure; yields++; yield return Members()[2]; } finally { disposals++; } }
        if (fail) ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => new XmlTypeInfo<Model>("m", null, Source())).ShouldBeSameAs(failure);
        else NUnit.Framework.Assert.That(new XmlTypeInfo<Model>("m", null, Source()).Properties.Select(p => p.Name), Is.EqualTo(new[] { "first", "tail" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        starts.ShouldBe(1); disposals.ShouldBe(1); yields.ShouldBe(fail ? 1 : 2);
    }
    [TestCase(false)] [TestCase(true)]
    public void Zero_order_null_and_duplicate_validation_precedence_is_preserved(bool nullFirst)
    {
        var p = new XmlPropertyInfo("v", typeof(int), _ => 1, null);
        XmlPropertyInfo[] members = nullFirst ? [null!, p, p] : [p, p, null!];
        var error = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlTypeInfo<Model>("m", null, members));
        error.ParamName.ShouldBe("properties"); error.Message.ShouldContain(nullFirst ? "Null property metadata." : "Duplicate XML member 'v'.",Shouldly.Case.Sensitive);
    }
    [TestCase("null")] [TestCase("duplicate")] [TestCase("text")] [TestCase("mixed")]
    public void Nonzero_order_cannot_bypass_existing_metadata_validation(string kind)
    {
        var element = new XmlPropertyInfo("v", typeof(int), _ => 1, null, XmlMemberKind.Element, "", false, int.MinValue);
        var text = new XmlPropertyInfo("t", typeof(string), _ => "body", null, XmlMemberKind.Text, "", false, int.MaxValue);
        XmlPropertyInfo[] members = kind switch { "null" => [text, null!, element], "duplicate" => [element, element], "text" => [text, new XmlPropertyInfo("other", typeof(string), _ => "body", null, XmlMemberKind.Text, "", false, int.MinValue)], _ => [text, element] };
        if (string.Equals(kind, "mixed", StringComparison.Ordinal)) ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => new XmlTypeInfo<Model>("m", null, members));
        else { var error = ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlTypeInfo<Model>("m", null, members)); error.ParamName.ShouldBe("properties"); }
    }

    [Test]
    public void Text_index_and_attribute_lookup_follow_the_sorted_snapshot()
    {
        var info = new XmlTypeInfo<TextModel>("text", () => new TextModel(), [
            new XmlPropertyInfo("late", typeof(int), o => ((TextModel)o).Late, (o,v) => ((TextModel)o).Late = (int)v!, XmlMemberKind.Attribute, "", false, int.MaxValue),
            new XmlPropertyInfo("body", typeof(string), o => ((TextModel)o).Text, (o,v) => ((TextModel)o).Text = (string)v!, XmlMemberKind.Text, "", false, int.MinValue),
            new XmlPropertyInfo("early", typeof(int), o => ((TextModel)o).Early, (o,v) => ((TextModel)o).Early = (int)v!, XmlMemberKind.Attribute, "", false, -3)]);
        NUnit.Framework.Assert.That(info.Properties.Select(p => p.Name), Is.EqualTo(new[] { "body", "early", "late" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        var options = new XmlSerializerOptions(); var copy = S.Deserialize("<text late='8' early='6'>hello</text>", options, info)!;
        copy.Text.ShouldBe("hello"); copy.Late.ShouldBe(8); copy.Early.ShouldBe(6);
        S.Serialize(copy, options, info).ShouldBe("<text early=\"6\" late=\"8\">hello</text>");
    }

    [Test]
    public void Ordering_does_not_collapse_namespace_or_member_kind_identity()
    {
        var info = new XmlTypeInfo<Model>("m", () => new Model(), [
            new XmlPropertyInfo("v", typeof(int), _ => 3, (o,v) => ((Model)o).Seen["a"] = (int)v!, XmlMemberKind.Attribute, "urn:a", false, int.MaxValue),
            new XmlPropertyInfo("v", typeof(int), _ => 2, (o,v) => ((Model)o).Seen["b"] = (int)v!, XmlMemberKind.Element, "urn:b", false, 2),
            new XmlPropertyInfo("v", typeof(int), _ => 1, (o,v) => ((Model)o).Seen["c"] = (int)v!, XmlMemberKind.Element, "urn:a", false, -2)]);
        var options = new XmlSerializerOptions(); var xml = S.Serialize(new Model(), options, info); var tree = XElement.Parse(xml);
        NUnit.Framework.Assert.That(tree.Elements().Select(e => e.Name.ToString()), Is.EqualTo(new[] { "{urn:a}v", "{urn:b}v" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        var copy = S.Deserialize(xml, options, info)!; copy.Seen["a"].ShouldBe(3); copy.Seen["b"].ShouldBe(2); copy.Seen["c"].ShouldBe(1);
    }

    [Test]
    public void Immutable_replacement_profiles_keep_shared_source_and_owner_caches_isolated()
    {
        var source = new XmlTypeInfo<Model>("m", () => new Model(), Members()); var reversed = new XmlTypeInfo<Model>("m", () => new Model(), source.Properties.Select(p => new XmlPropertyInfo(p.Name, p.PropertyType, p.Get, p.Set, p.Kind, p.NamespaceUri, p.IsRequired, string.Equals(p.Name, "tail", StringComparison.Ordinal) ? int.MinValue : int.MaxValue)));
        int left = 0, right = 0; var resolver = new FixedResolver(source);
        var a = new XmlSerializerOptions { TypeInfoResolver = resolver.WithAddedModifier(info => { Interlocked.Increment(ref left); return info; }) };
        var b = new XmlSerializerOptions { TypeInfoResolver = resolver.WithAddedModifier(_ => { Interlocked.Increment(ref right); return reversed; }) };
        a.MakeReadOnly(); b.MakeReadOnly();
        Parallel.For(0, 32, n => { var tree = XElement.Parse(S.Serialize(new Model(), n % 2 == 0 ? a : b)); tree.Elements().First().Name.LocalName.ShouldBe(n % 2 == 0 ? "first" : "tail"); });
        left.ShouldBe(1); right.ShouldBe(1); source.Properties[0].Name.ShouldBe("first"); reversed.Properties[0].Name.ShouldBe("tail");
    }

    private static XmlPropertyInfo[] Members() => [
        new("tail", typeof(int), o => ((Model)o).Get("tail", 1), (o,v) => ((Model)o).Seen["tail"] = (int)v!, XmlMemberKind.Element, "", false, int.MaxValue),
        new("high", typeof(int), o => ((Model)o).Get("high", 2), (o,v) => ((Model)o).Seen["high"] = (int)v!, XmlMemberKind.Attribute, "", false, int.MaxValue),
        new("first", typeof(int), o => ((Model)o).Get("first", 3), (o,v) => ((Model)o).Seen["first"] = (int)v!, XmlMemberKind.Element, "", true, int.MinValue),
        new("low", typeof(int), o => ((Model)o).Get("low", 4), (o,v) => ((Model)o).Seen["low"] = (int)v!, XmlMemberKind.Attribute, "", false, int.MinValue),
        new("zero", typeof(int), o => ((Model)o).Get("zero", 5), (o,v) => ((Model)o).Seen["zero"] = (int)v!),
        new("other", typeof(int), o => ((Model)o).Get("other", 6), (o,v) => ((Model)o).Seen["other"] = (int)v!, XmlMemberKind.Element, "", false, 0)];
    public sealed class Model { public List<string> Trace { get; } = []; public Dictionary<string, int> Seen { get; } = new(StringComparer.Ordinal); public int Get(string key, int value) { Trace.Add(key); return value; } }
    public sealed class TextModel { public string Text { get; set; } = ""; public int Early { get; set; } public int Late { get; set; } }
    private sealed class FixedResolver(XmlTypeInfo info) : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type type) => type == info.Type ? info : null; }
}
