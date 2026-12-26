using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Xunit;
using S = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

public sealed class RemainingConstructorTests
{
    private const string Wire = "<remaining a='2' id='3'><enabled>false</enabled><v:label xmlns:v='urn:v'>A&amp;B</v:label></remaining>";
    private static XmlTypeInfo<RemainingRoot> Info(Func<object?[], RemainingRoot>? creator = null, bool required = false, Action<object>? before = null, Action<object>? after = null)
    {
        var id = new XmlPropertyInfo("id", typeof(int), o => ((RemainingRoot)o).Id, (_, _) => throw new Exception("bound setter"), XmlMemberKind.Attribute);
        var amount = new XmlPropertyInfo("a", typeof(int), o => ((RemainingRoot)o).Amount, (o, v) => ((RemainingRoot)o).Amount = (int)v!, XmlMemberKind.Attribute, "", false, 20);
        var name = new XmlPropertyInfo("label", typeof(string), o => ((RemainingRoot)o).Name, (o, v) => ((RemainingRoot)o).Name = (string?)v, XmlMemberKind.Element, "urn:v", required, -10);
        var flag = new XmlPropertyInfo("enabled", typeof(bool), o => ((RemainingRoot)o).Flag, (o, v) => ((RemainingRoot)o).Flag = (bool)v!, XmlMemberKind.Element, "", false, 5);
        return new("remaining", null, [amount, flag, id, name], "", null, null,
            before ?? (o => ((RemainingRoot)o).OnDeserializing()), after ?? (o => ((RemainingRoot)o).OnDeserialized()), null,
            creator ?? (a => new((int)a[0]!)), [id], [7]);
    }
    private static void Value(RemainingRoot? v)
    {
        Assert.NotNull(v); Assert.Equal(3, v.Id); Assert.Equal(2, v.Amount); Assert.False(v.Flag); Assert.Equal("A&B", v.Name);
        Assert.Equal(new[] { "ctor", "before", "a", "flag", "name", "after" }, v.Trace, StringComparer.Ordinal);
    }
    [Fact]
    public void Explicit_subset_metadata_replays_only_present_unbound_members_in_encounter_not_output_order()
    {
        var info = Info(); Assert.Single(info.ConstructorParameters); Assert.Equal(4, info.Properties.Count); Assert.Equal("label", info.Properties[0].Name);
        Value(S.Deserialize<RemainingRoot>(Wire, new(), info)); Value(Assert.IsType<RemainingRoot>(S.Deserialize(Wire, new XmlSerializerOptions(), (XmlTypeInfo)info)));
        Value(S.Deserialize<RemainingRoot>(Wire.AsSpan(), new(), info)); var bytes = Encoding.UTF8.GetBytes(Wire); Value(S.Deserialize<RemainingRoot>(bytes.AsSpan(), new(), info));
        using var input = new MemoryStream(bytes); Value(S.Deserialize<RemainingRoot>(input, new(), info)); Assert.True(input.CanRead);
        var root = XElement.Parse(S.Serialize(S.Deserialize<RemainingRoot>(Wire, new(), info)!, new(), info));
        Assert.Equal("remaining", root.Name.LocalName); Assert.Equal(new[] { "id", "a" }, root.Attributes().Select(a => a.Name.LocalName), StringComparer.Ordinal);
        Assert.Equal(new[] { XName.Get("label", "urn:v"), XName.Get("enabled") }, root.Elements().Select(e => e.Name)); Assert.Equal("A&B", root.Elements().First().Value);
    }
    [Fact]
    public void Reflection_preserves_argument_defaults_and_absent_constructor_state_but_present_nil_empty_zero_false_and_text_override()
    {
        var info = new XmlSerializerOptions().GetTypeInfo(typeof(RemainingRoot)); Assert.Single(info.ConstructorParameters); Assert.Null(info.ConstructorParameters[0].Set);
        Assert.All(info.Properties.Where(p => !info.ConstructorParameters.Contains(p)), p => Assert.NotNull(p.Set)); Value(S.Deserialize<RemainingRoot>(Wire));
        var absent = S.Deserialize<RemainingRoot>("<remaining/>")!; Assert.Equal(7, absent.Id); Assert.Equal(99, absent.Amount); Assert.True(absent.Flag); Assert.Equal("before", absent.Name); Assert.Equal(new[] { "ctor", "before", "after" }, absent.Trace, StringComparer.Ordinal);
        var present = S.Deserialize<RemainingRoot>("<remaining a='0'><label xmlns='urn:v'/><enabled>false</enabled></remaining>")!; Assert.Equal(0, present.Amount); Assert.Equal("", present.Name); Assert.False(present.Flag);
        Assert.Null(S.Deserialize<RemainingRoot>("<remaining><label xmlns='urn:v' xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></remaining>")!.Name);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<RemainingRoot>("<remaining><enabled xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></remaining>"));
        var text = S.Deserialize<RemainingText>("<RemainingText/>")!; Assert.Equal(7, text.Id); Assert.Equal("", text.Text); Assert.Equal(new[] { "ctor", "before", "text", "after" }, text.Trace, StringComparer.Ordinal);
    }
    [Fact]
    public void Subset_definitions_validate_without_probes_and_total_slots_not_just_arguments_are_bounded()
    {
        int creates = 0; var id = new XmlPropertyInfo("id", typeof(int), _ => throw new Exception("get"), null);
        var missing = new XmlPropertyInfo("missing", typeof(int), _ => throw new Exception("get"), null);
        XmlTypeInfo Make(XmlPropertyInfo[] properties, XmlPropertyInfo[] args, object?[] defaults) => new(typeof(RemainingRoot), "r", null, properties, "", null, null, null, null, null, _ => { creates++; return new RemainingRoot(7); }, args, defaults);
        Assert.Throws<ArgumentException>(() => Make([id, missing], [id], [0])); Assert.Throws<ArgumentException>(() => Make([id], [id, id], [0, 0])); Assert.Throws<ArgumentException>(() => Make([id], [missing], [0])); Assert.Throws<ArgumentException>(() => Make([id], [id], ["bad"])); Assert.Equal(0, creates);
        var assigned = new List<int>(); var members = Enumerable.Range(0, 32).Select(i => new XmlPropertyInfo("P" + i, typeof(int), _ => 0, (_, v) => assigned.Add((int)v!))).ToArray();
        var full = Make(members, [members[0]], [0]); string xml = "<r>" + string.Concat(Enumerable.Range(1, 31).Reverse().Select(i => $"<P{i}>{i}</P{i}>")) + "</r>";
        Assert.IsType<RemainingRoot>(S.Deserialize(xml, new XmlSerializerOptions(), full)); Assert.Equal(Enumerable.Range(1, 31).Reverse(), assigned); Assert.Equal(1, creates);
        Assert.Throws<ArgumentException>(() => Make(members.Append(missing).ToArray(), [members[0]], [0])); Assert.Equal(1, creates);
    }
    [Fact]
    public void Required_security_malformed_duplicate_and_converter_faults_precede_creation_and_remaining_setters()
    {
        int creates = 0; var info = Info(a => { creates++; return new((int)a[0]!); }, required: true); var options = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        foreach (string xml in new[] { "<remaining/>", "<remaining><label xmlns='urn:v'>unfinished", "<remaining><unknown/></remaining>", "<!DOCTYPE remaining><remaining/>", "<remaining><label xmlns='urn:v'>a</label><label xmlns='urn:v'>b</label></remaining>" })
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<RemainingRoot>(xml, options, info));
        Assert.Throws<FormatException>(() => S.Deserialize<RemainingRoot>("<remaining a='bad'/>", new(), info)); Assert.Equal(0, creates);
        var converter = new TextConverter(); var custom = new XmlSerializerOptions(); custom.Converters.Add(converter);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<RemainingRoot>("<remaining><label xmlns='urn:v'>a</label><label xmlns='urn:v'>b</label></remaining>", custom, info)); Assert.Equal(1, converter.Reads); Assert.Equal(0, creates);
        converter.Failure = new ApplicationException("converter"); Assert.Same(converter.Failure, Assert.Throws<ApplicationException>(() => S.Deserialize<RemainingRoot>("<remaining><label xmlns='urn:v'>a</label></remaining>", custom, info))); Assert.Equal(0, creates);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<RemainingRoot>(Wire, new XmlSerializerOptions { MaxCharactersInDocument = 10 }, info)); Assert.Equal(0, creates);
    }
    [Fact]
    public void Setter_and_callback_faults_are_terminal_without_rollback_disposal_or_exception_policy_retargeting()
    {
        RemainingRoot? created = null; var info = Info(a => created = new((int)a[0]!)); const string bad = "<remaining a='2'><label xmlns='urn:v'>fail</label><enabled>false</enabled></remaining>";
        Assert.Same(RemainingRoot.Failure, Assert.Throws<ApplicationException>(() => S.Deserialize<RemainingRoot>(bad, new(), info))); Assert.NotNull(created); Assert.Equal(2, created.Amount); Assert.True(created.Flag); Assert.False(created.Disposed); Assert.Equal(new[] { "ctor", "before", "a", "name" }, created.Trace, StringComparer.Ordinal);
        var wrapped = Assert.Throws<TargetInvocationException>(() => S.Deserialize<RemainingRoot>(bad)); Assert.Same(RemainingRoot.Failure, wrapped.InnerException);
        var owned = new ApplicationException("before"); info = Info(a => created = new((int)a[0]!), before: _ => throw owned);
        Assert.Same(owned, Assert.Throws<ApplicationException>(() => S.Deserialize<RemainingRoot>(Wire, new(), info))); Assert.Equal(99, created!.Amount); Assert.Equal(new[] { "ctor" }, created.Trace, StringComparer.Ordinal); Assert.False(created.Disposed);
        info = Info(a => created = new((int)a[0]!)); Assert.Throws<XmlProcessingException>(() => S.Deserialize<RemainingRoot>(Wire + "<!--tail--><remaining/>", new(), info)); Value(created); Assert.False(created!.Disposed);
    }
    [Fact]
    public void Shared_subset_definitions_keep_fresh_retained_argument_vectors_and_operation_local_replay_state()
    {
        var frames = new ConcurrentBag<object?[]>(); var info = Info(a => { frames.Add(a); return new((int)a[0]!); }); var options = new XmlSerializerOptions(); options.MakeReadOnly();
        Parallel.For(0, 16, _ => Value(S.Deserialize<RemainingRoot>(Wire, options, info))); Assert.Equal(16, frames.Count); Assert.Equal(16, frames.Distinct(ReferenceEqualityComparer.Instance).Count()); Assert.All(frames, a => Assert.Equal(new object?[] { 3 }, a));
        var owned = new ApplicationException("creator"); object?[]? retained = null; var fail = Info(a => { retained = a; throw owned; }); Assert.Same(owned, Assert.Throws<ApplicationException>(() => S.Deserialize<RemainingRoot>(Wire, new(), fail))); Assert.Equal(new object?[] { 3 }, retained);
    }
    [Fact]
    public void Remaining_readonly_and_private_init_are_rejected_while_collection_and_nested_plans_work()
    {
        foreach (var type in new[] { typeof(RemainingPrivate), typeof(InitOnlyPrivateRejected), typeof(RemainingReadonly) }) Assert.Throws<NotSupportedException>(() => S.Deserialize("<" + type.Name + "/>", type));
        var rc = S.Deserialize<RemainingCollection>("<RemainingCollection><Id>5</Id><Extra><Item>9</Item></Extra></RemainingCollection>")!;
        Assert.Equal(5, rc.Id); Assert.Equal(new[] { 9 }, rc.Extra);
        var parent = S.Deserialize<RemainingParent>("<RemainingParent><Child/></RemainingParent>")!;
        Assert.NotNull(parent.Child); Assert.Equal(7, parent.Child.Id);
    }
    private sealed class TextConverter : XmlConverter<string>
    {
        public int Reads; public Exception? Failure;
        public override string Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; if (Failure is not null) throw Failure; return reader.ReadElementContentAsString(); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, string value, XmlSerializerOptions options) => writer.WriteString(value);
    }
}

[XmlRoot("remaining")]
public sealed class RemainingRoot : IXmlOnDeserializing, IXmlOnDeserialized, IDisposable
{
    private readonly int id; private int amount = 99; private string? name = "ctor"; private bool flag = true;
    public static readonly ApplicationException Failure = new("owned setter");
    public RemainingRoot() => throw new Exception("unselected zero");
    [XmlConstructor] public RemainingRoot(int id = 7) { this.id = id; Trace.Add("ctor"); }
    [XmlAttribute("id")] public int Id { get => id; set => throw new Exception("bound setter"); }
    [XmlAttribute("a"), XmlPropertyOrder(20)] public int Amount { get => amount; set { Trace.Add("a"); amount = value; } }
    [XmlElement("label", Namespace = "urn:v"), XmlPropertyOrder(-10)] public string? Name { get => name; set { Trace.Add("name"); if (string.Equals(value, "fail", StringComparison.Ordinal)) throw Failure; name = value; } }
    [XmlElement("enabled"), XmlPropertyOrder(5)] public bool Flag { get => flag; set { Trace.Add("flag"); flag = value; } }
    [XmlIgnore] public List<string> Trace { get; } = [];
    [XmlIgnore] public bool Disposed { get; private set; }
    public void OnDeserializing() { Trace.Add("before"); name = "before"; }
    public void OnDeserialized() => Trace.Add("after"); public void Dispose() => Disposed = true;
}
public sealed class RemainingText(int id = 7) : IXmlOnDeserializing, IXmlOnDeserialized
{
    private string text = "ctor"; [XmlAttribute("id")] public int Id { get; } = id;
    [XmlText] public string Text { get => text; set { Trace.Add("text"); text = value; } }
    [XmlIgnore] public List<string> Trace { get; } = ["ctor"];
    public void OnDeserializing() => Trace.Add("before"); public void OnDeserialized() => Trace.Add("after");
}
public sealed class RemainingPrivate(int id) { public int Id { get; } = id; public int Extra { get; private set; } }
public sealed class RemainingInit(int id) { public int Id { get; } = id; public int Extra { get; init; } }
public sealed class RemainingReadonly(int id) { public int Id { get; } = id; public int Extra => Id; }
public sealed class RemainingCollection(int id) { public int Id { get; } = id; public List<int> Extra { get; set; } = []; }
public sealed class RemainingParent { public RemainingRoot? Child { get; set; } }
