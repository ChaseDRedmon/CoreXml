using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization.Metadata;
using System.Xml.Linq;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class MemberOrderTests
{
    [Theory]
    [InlineData(int.MinValue)] [InlineData(-1)] [InlineData(0)] [InlineData(1)] [InlineData(int.MaxValue)]
    public void Order_is_immutable_and_old_constructor_identity_defaults_and_validation_remain(int order)
    {
        var constructors = typeof(XmlPropertyInfo).GetConstructors().OrderBy(c => c.GetParameters().Length).ToArray(); Assert.Equal(6, constructors.Length);
        Assert.Equal(7, constructors[0].GetParameters().Length); Assert.Equal(8, constructors[1].GetParameters().Length);
        var old = constructors[0].GetParameters(); Assert.Equal(XmlMemberKind.Element, old[4].DefaultValue); Assert.Equal("", old[5].DefaultValue); Assert.Equal(false, old[6].DefaultValue);
        Assert.All(constructors[1].GetParameters(), p => Assert.False(p.IsOptional)); Assert.False(typeof(XmlPropertyInfo).GetProperty(nameof(XmlPropertyInfo.Order))!.CanWrite);
        Assert.Equal(0, new XmlPropertyInfo("v", typeof(int), _ => 1, null).Order);
        Assert.Equal(0, new XmlPropertyInfo("v", typeof(int), _ => 1, null, XmlMemberKind.Element).Order);
        Assert.Equal(0, new XmlPropertyInfo("v", typeof(int), _ => 1, null, XmlMemberKind.Element, "").Order);
        Assert.Equal(0, new XmlPropertyInfo("v", typeof(int), _ => 1, null, XmlMemberKind.Element, "", false).Order);
        Assert.Equal(order, new XmlPropertyInfo("v", typeof(int), _ => 1, null, XmlMemberKind.Element, "", false, order).Order);
    }

    [Theory]
    [InlineData("type")] [InlineData("getter")] [InlineData("namespace")] [InlineData("kind")] [InlineData("name")] [InlineData("xmlns")] [InlineData("nil")]
    public void New_constructor_delegates_to_exact_legacy_boundary_checks(string failure)
    {
        Type type = string.Equals(failure, "type", StringComparison.Ordinal) ? null! : typeof(int); Func<object, object?> get = string.Equals(failure, "getter", StringComparison.Ordinal) ? null! : _ => 1;
        string ns = string.Equals(failure, "namespace", StringComparison.Ordinal) ? null! : string.Equals(failure, "nil", StringComparison.Ordinal) ? "http://www.w3.org/2001/XMLSchema-instance" : "";
        string name = string.Equals(failure, "name", StringComparison.Ordinal) ? "bad name" : string.Equals(failure, "xmlns", StringComparison.Ordinal) ? "xmlns" : string.Equals(failure, "nil", StringComparison.Ordinal) ? "nil" : "v";
        var kind = string.Equals(failure, "kind", StringComparison.Ordinal) ? (XmlMemberKind)99 : failure is "xmlns" or "nil" ? XmlMemberKind.Attribute : XmlMemberKind.Element;
        var old = Xunit.Record.Exception(() => new XmlPropertyInfo(name, type, get, null, kind, ns, false));
        var current = Xunit.Record.Exception(() => new XmlPropertyInfo(name, type, get, null, kind, ns, false, int.MinValue));
        Assert.NotNull(old); Assert.NotNull(current); Assert.Equal(old.GetType(), current.GetType()); Assert.Equal(old.Message, current.Message);
        if (old is ArgumentException a) Assert.Equal(a.ParamName, Assert.IsAssignableFrom<ArgumentException>(current).ParamName);
    }

    [Theory]
    [InlineData("write-string", false)] [InlineData("write-string", true)]
    [InlineData("write-bytes", false)] [InlineData("write-bytes", true)]
    [InlineData("write-stream", false)] [InlineData("write-stream", true)]
    [InlineData("read-string", false)] [InlineData("read-string", true)]
    [InlineData("read-stream", false)] [InlineData("read-stream", true)]
    [InlineData("read-span", false)] [InlineData("read-span", true)]
    public void All_twelve_metadata_routes_use_one_sorted_definition_with_correct_read_indices(string route, bool typed)
    {
        int factories = 0; var value = new Model(); var info = new XmlTypeInfo<Model>("member", () => { factories++; return new Model(); }, Members());
        Assert.Equal(new[] { "first", "low", "zero", "other", "tail", "high" }, info.Properties.Select(p => p.Name), StringComparer.Ordinal);
        Assert.Equal(new[] { int.MinValue, int.MinValue, 0, 0, int.MaxValue, int.MaxValue }, info.Properties.Select(p => p.Order));
        Assert.Empty(value.Trace); Assert.Equal(0, factories); var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() }; XmlTypeInfo untyped = info;
        string wire = ""; Model? copy = null; const string input = "<member high='2' low='4'><tail>1</tail><other>6</other><zero>5</zero><first>3</first></member>";
        byte[] bytes = Encoding.UTF8.GetBytes(input);
        switch (route) {
            case "write-string": wire = typed ? S.Serialize(value, options, info) : S.Serialize((object)value, options, untyped); break;
            case "write-bytes": wire = Encoding.UTF8.GetString(typed ? S.SerializeToUtf8Bytes(value, options, info) : S.SerializeToUtf8Bytes((object)value, options, untyped)); break;
            case "write-stream":
                using (var output = new MemoryStream()) { if (typed) S.Serialize(output, value, options, info); else S.Serialize(output, (object)value, options, untyped); Assert.True(output.CanWrite); wire = Encoding.UTF8.GetString(output.ToArray()); }
                break;
            case "read-string": copy = typed ? S.Deserialize(input, options, info) : (Model?)S.Deserialize(input, options, untyped); break;
            case "read-stream":
                using (var source = new MemoryStream(bytes)) { copy = typed ? S.Deserialize(source, options, info) : (Model?)S.Deserialize(source, options, untyped); Assert.True(source.CanRead); }
                break;
            default: copy = typed ? S.Deserialize(bytes.AsSpan(), options, info) : (Model?)S.Deserialize(bytes.AsSpan(), options, untyped); break;
        }
        if (route.StartsWith("write", StringComparison.Ordinal)) {
            Assert.Equal("<member low=\"4\" high=\"2\"><first>3</first><zero>5</zero><other>6</other><tail>1</tail></member>", wire);
            Assert.Equal(new[] { "low", "high", "first", "zero", "other", "tail" }, value.Trace, StringComparer.Ordinal); Assert.Equal(0, factories);
        }
        else {
            Assert.NotNull(copy); Assert.Empty(copy.Trace); Assert.Equal(6, copy.Seen.Count); Assert.Equal(1, copy.Seen["tail"]); Assert.Equal(2, copy.Seen["high"]); Assert.Equal(3, copy.Seen["first"]); Assert.Equal(4, copy.Seen["low"]); Assert.Equal(5, copy.Seen["zero"]); Assert.Equal(6, copy.Seen["other"]); Assert.Equal(1, factories);
        }
    }

    [Fact]
    public void Sorting_owns_storage_preserves_member_identity_and_does_not_modify_supplied_list()
    {
        var members = Members(); var original = members.ToArray(); var list = members.ToList(); var info = new XmlTypeInfo<Model>("member", () => new Model(), list);
        Assert.Equal(original, list); Assert.Same(original[2], info.Properties[0]); Assert.Same(original[4], info.Properties[2]); Assert.Same(original[5], info.Properties[3]);
        var arrayInfo = new XmlTypeInfo<Model>("member", () => new Model(), members);
        list.Clear(); members[2] = new XmlPropertyInfo("poison", typeof(int), _ => throw new Exception("poison"), null);
        Assert.Same(original[2], arrayInfo.Properties[0]); Assert.Equal("first", info.Properties[0].Name); Assert.Equal(6, info.Properties.Count);
        Assert.Throws<NotSupportedException>(() => ((IList<XmlPropertyInfo>)info.Properties).Add(original[0]));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Source_is_consumed_once_and_disposed_with_exact_enumeration_failure(bool fail)
    {
        int starts = 0, disposals = 0, yields = 0; var failure = new IOException("enumeration failure");
        IEnumerable<XmlPropertyInfo> Source() { starts++; try { yields++; yield return Members()[0]; if (fail) throw failure; yields++; yield return Members()[2]; } finally { disposals++; } }
        if (fail) Assert.Same(failure, Assert.Throws<IOException>(() => new XmlTypeInfo<Model>("m", null, Source())));
        else Assert.Equal(new[] { "first", "tail" }, new XmlTypeInfo<Model>("m", null, Source()).Properties.Select(p => p.Name), StringComparer.Ordinal);
        Assert.Equal(1, starts); Assert.Equal(1, disposals); Assert.Equal(fail ? 1 : 2, yields);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Zero_order_null_and_duplicate_validation_precedence_is_preserved(bool nullFirst)
    {
        var p = new XmlPropertyInfo("v", typeof(int), _ => 1, null);
        XmlPropertyInfo[] members = nullFirst ? [null!, p, p] : [p, p, null!];
        var error = Assert.Throws<ArgumentException>(() => new XmlTypeInfo<Model>("m", null, members));
        Assert.Equal("properties", error.ParamName); Assert.Contains(nullFirst ? "Null property metadata." : "Duplicate XML member 'v'.", error.Message);
    }

    [Theory]
    [InlineData("null")] [InlineData("duplicate")] [InlineData("text")] [InlineData("mixed")]
    public void Nonzero_order_cannot_bypass_existing_metadata_validation(string kind)
    {
        var element = new XmlPropertyInfo("v", typeof(int), _ => 1, null, XmlMemberKind.Element, "", false, int.MinValue);
        var text = new XmlPropertyInfo("t", typeof(string), _ => "body", null, XmlMemberKind.Text, "", false, int.MaxValue);
        XmlPropertyInfo[] members = kind switch { "null" => [text, null!, element], "duplicate" => [element, element], "text" => [text, new XmlPropertyInfo("other", typeof(string), _ => "body", null, XmlMemberKind.Text, "", false, int.MinValue)], _ => [text, element] };
        if (string.Equals(kind, "mixed", StringComparison.Ordinal)) Assert.Throws<NotSupportedException>(() => new XmlTypeInfo<Model>("m", null, members));
        else { var error = Assert.Throws<ArgumentException>(() => new XmlTypeInfo<Model>("m", null, members)); Assert.Equal("properties", error.ParamName); }
    }

    [Fact]
    public void Text_index_and_attribute_lookup_follow_the_sorted_snapshot()
    {
        var info = new XmlTypeInfo<TextModel>("text", () => new TextModel(), [
            new XmlPropertyInfo("late", typeof(int), o => ((TextModel)o).Late, (o,v) => ((TextModel)o).Late = (int)v!, XmlMemberKind.Attribute, "", false, int.MaxValue),
            new XmlPropertyInfo("body", typeof(string), o => ((TextModel)o).Text, (o,v) => ((TextModel)o).Text = (string)v!, XmlMemberKind.Text, "", false, int.MinValue),
            new XmlPropertyInfo("early", typeof(int), o => ((TextModel)o).Early, (o,v) => ((TextModel)o).Early = (int)v!, XmlMemberKind.Attribute, "", false, -3)]);
        Assert.Equal(new[] { "body", "early", "late" }, info.Properties.Select(p => p.Name), StringComparer.Ordinal);
        var options = new XmlSerializerOptions(); var copy = S.Deserialize("<text late='8' early='6'>hello</text>", options, info)!;
        Assert.Equal("hello", copy.Text); Assert.Equal(8, copy.Late); Assert.Equal(6, copy.Early);
        Assert.Equal("<text early=\"6\" late=\"8\">hello</text>", S.Serialize(copy, options, info));
    }

    [Fact]
    public void Ordering_does_not_collapse_namespace_or_member_kind_identity()
    {
        var info = new XmlTypeInfo<Model>("m", () => new Model(), [
            new XmlPropertyInfo("v", typeof(int), _ => 3, (o,v) => ((Model)o).Seen["a"] = (int)v!, XmlMemberKind.Attribute, "urn:a", false, int.MaxValue),
            new XmlPropertyInfo("v", typeof(int), _ => 2, (o,v) => ((Model)o).Seen["b"] = (int)v!, XmlMemberKind.Element, "urn:b", false, 2),
            new XmlPropertyInfo("v", typeof(int), _ => 1, (o,v) => ((Model)o).Seen["c"] = (int)v!, XmlMemberKind.Element, "urn:a", false, -2)]);
        var options = new XmlSerializerOptions(); var xml = S.Serialize(new Model(), options, info); var tree = XElement.Parse(xml);
        Assert.Equal(new[] { "{urn:a}v", "{urn:b}v" }, tree.Elements().Select(e => e.Name.ToString()), StringComparer.Ordinal);
        var copy = S.Deserialize(xml, options, info)!; Assert.Equal(3, copy.Seen["a"]); Assert.Equal(2, copy.Seen["b"]); Assert.Equal(1, copy.Seen["c"]);
    }

    [Fact]
    public void Immutable_replacement_profiles_keep_shared_source_and_owner_caches_isolated()
    {
        var source = new XmlTypeInfo<Model>("m", () => new Model(), Members()); var reversed = new XmlTypeInfo<Model>("m", () => new Model(), source.Properties.Select(p => new XmlPropertyInfo(p.Name, p.PropertyType, p.Get, p.Set, p.Kind, p.NamespaceUri, p.IsRequired, string.Equals(p.Name, "tail", StringComparison.Ordinal) ? int.MinValue : int.MaxValue)));
        int left = 0, right = 0; var resolver = new FixedResolver(source);
        var a = new XmlSerializerOptions { TypeInfoResolver = resolver.WithAddedModifier(info => { Interlocked.Increment(ref left); return info; }) };
        var b = new XmlSerializerOptions { TypeInfoResolver = resolver.WithAddedModifier(_ => { Interlocked.Increment(ref right); return reversed; }) };
        a.MakeReadOnly(); b.MakeReadOnly();
        Parallel.For(0, 32, n => { var tree = XElement.Parse(S.Serialize(new Model(), n % 2 == 0 ? a : b)); Assert.Equal(n % 2 == 0 ? "first" : "tail", tree.Elements().First().Name.LocalName); });
        Assert.Equal(1, left); Assert.Equal(1, right); Assert.Equal("first", source.Properties[0].Name); Assert.Equal("tail", reversed.Properties[0].Name);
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
