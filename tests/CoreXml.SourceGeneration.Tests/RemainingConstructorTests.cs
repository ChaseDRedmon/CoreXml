using System.Collections.Concurrent;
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
        v.ShouldNotBeNull(); v.Id.ShouldBe(3); v.Amount.ShouldBe(2); v.Flag.ShouldBeFalse(); v.Name.ShouldBe("A&B");
        NUnit.Framework.Assert.That(v.Trace, Is.EqualTo(new[] { "ctor", "before", "a", "flag", "name", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }
    [Test]
    public void Explicit_subset_metadata_replays_only_present_unbound_members_in_encounter_not_output_order()
    {
        var info = Info(); info.ConstructorParameters.ShouldHaveSingleItem(); info.Properties.Count.ShouldBe(4); info.Properties[0].Name.ShouldBe("label");
        Value(S.Deserialize<RemainingRoot>(Wire, new(), info)); Value(S.Deserialize(Wire, new XmlSerializerOptions(), (XmlTypeInfo)info).ShouldBeOfType<RemainingRoot>());
        Value(S.Deserialize<RemainingRoot>(Wire.AsSpan(), new(), info)); var bytes = Encoding.UTF8.GetBytes(Wire); Value(S.Deserialize<RemainingRoot>(bytes.AsSpan(), new(), info));
        using var input = new MemoryStream(bytes); Value(S.Deserialize<RemainingRoot>(input, new(), info)); input.CanRead.ShouldBeTrue();
        var root = XElement.Parse(S.Serialize(S.Deserialize<RemainingRoot>(Wire, new(), info)!, new(), info));
        root.Name.LocalName.ShouldBe("remaining"); NUnit.Framework.Assert.That(root.Attributes().Select(a => a.Name.LocalName), Is.EqualTo(new[] { "id", "a" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        root.Elements().Select(e => e.Name).ShouldBe(new[] { XName.Get("label", "urn:v"), XName.Get("enabled") }); root.Elements().First().Value.ShouldBe("A&B");
    }
    [Test]
    public void Reflection_preserves_argument_defaults_and_absent_constructor_state_but_present_nil_empty_zero_false_and_text_override()
    {
        var info = new XmlSerializerOptions().GetTypeInfo(typeof(RemainingRoot)); info.ConstructorParameters.ShouldHaveSingleItem(); info.ConstructorParameters[0].Set.ShouldBeNull();
        info.Properties.Where(p => !info.ConstructorParameters.Contains(p)).ShouldAllMatch(p => p.Set.ShouldNotBeNull()); Value(S.Deserialize<RemainingRoot>(Wire));
        var absent = S.Deserialize<RemainingRoot>("<remaining/>")!; absent.Id.ShouldBe(7); absent.Amount.ShouldBe(99); absent.Flag.ShouldBeTrue(); absent.Name.ShouldBe("before"); NUnit.Framework.Assert.That(absent.Trace, Is.EqualTo(new[] { "ctor", "before", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        var present = S.Deserialize<RemainingRoot>("<remaining a='0'><label xmlns='urn:v'/><enabled>false</enabled></remaining>")!; present.Amount.ShouldBe(0); present.Name.ShouldBe(""); present.Flag.ShouldBeFalse();
        S.Deserialize<RemainingRoot>("<remaining><label xmlns='urn:v' xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></remaining>")!.Name.ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<RemainingRoot>("<remaining><enabled xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></remaining>"));
        var text = S.Deserialize<RemainingText>("<RemainingText/>")!; text.Id.ShouldBe(7); text.Text.ShouldBe(""); NUnit.Framework.Assert.That(text.Trace, Is.EqualTo(new[] { "ctor", "before", "text", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }
    [Test]
    public void Subset_definitions_validate_without_probes_and_total_slots_not_just_arguments_are_bounded()
    {
        int creates = 0; var id = new XmlPropertyInfo("id", typeof(int), _ => throw new Exception("get"), null);
        var missing = new XmlPropertyInfo("missing", typeof(int), _ => throw new Exception("get"), null);
        XmlTypeInfo Make(XmlPropertyInfo[] properties, XmlPropertyInfo[] args, object?[] defaults) => new(typeof(RemainingRoot), "r", null, properties, "", null, null, null, null, null, _ => { creates++; return new RemainingRoot(7); }, args, defaults);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Make([id, missing], [id], [0])); ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Make([id], [id, id], [0, 0])); ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Make([id], [missing], [0])); ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Make([id], [id], ["bad"])); creates.ShouldBe(0);
        var assigned = new List<int>(); var members = Enumerable.Range(0, 32).Select(i => new XmlPropertyInfo("P" + i, typeof(int), _ => 0, (_, v) => assigned.Add((int)v!))).ToArray();
        var full = Make(members, [members[0]], [0]); string xml = "<r>" + string.Concat(Enumerable.Range(1, 31).Reverse().Select(i => $"<P{i}>{i}</P{i}>")) + "</r>";
        S.Deserialize(xml, new XmlSerializerOptions(), full).ShouldBeOfType<RemainingRoot>(); assigned.ShouldBe(Enumerable.Range(1, 31).Reverse()); creates.ShouldBe(1);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Make(members.Append(missing).ToArray(), [members[0]], [0])); creates.ShouldBe(1);
    }
    [Test]
    public void Required_security_malformed_duplicate_and_converter_faults_precede_creation_and_remaining_setters()
    {
        int creates = 0; var info = Info(a => { creates++; return new((int)a[0]!); }, required: true); var options = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        foreach (string xml in new[] { "<remaining/>", "<remaining><label xmlns='urn:v'>unfinished", "<remaining><unknown/></remaining>", "<!DOCTYPE remaining><remaining/>", "<remaining><label xmlns='urn:v'>a</label><label xmlns='urn:v'>b</label></remaining>" })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<RemainingRoot>(xml, options, info));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<RemainingRoot>("<remaining a='bad'/>", new(), info)); creates.ShouldBe(0);
        var converter = new TextConverter(); var custom = new XmlSerializerOptions(); custom.Converters.Add(converter);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<RemainingRoot>("<remaining><label xmlns='urn:v'>a</label><label xmlns='urn:v'>b</label></remaining>", custom, info)); converter.Reads.ShouldBe(1); creates.ShouldBe(0);
        converter.Failure = new ApplicationException("converter"); ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize<RemainingRoot>("<remaining><label xmlns='urn:v'>a</label></remaining>", custom, info)).ShouldBeSameAs(converter.Failure); creates.ShouldBe(0);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<RemainingRoot>(Wire, new XmlSerializerOptions { MaxCharactersInDocument = 10 }, info)); creates.ShouldBe(0);
    }
    [Test]
    public void Setter_and_callback_faults_are_terminal_without_rollback_disposal_or_exception_policy_retargeting()
    {
        RemainingRoot? created = null; var info = Info(a => created = new((int)a[0]!)); const string bad = "<remaining a='2'><label xmlns='urn:v'>fail</label><enabled>false</enabled></remaining>";
        ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize<RemainingRoot>(bad, new(), info)).ShouldBeSameAs(RemainingRoot.Failure); created.ShouldNotBeNull(); created.Amount.ShouldBe(2); created.Flag.ShouldBeTrue(); created.Disposed.ShouldBeFalse(); NUnit.Framework.Assert.That(created.Trace, Is.EqualTo(new[] { "ctor", "before", "a", "name" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        var wrapped = ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => S.Deserialize<RemainingRoot>(bad)); wrapped.InnerException.ShouldBeSameAs(RemainingRoot.Failure);
        var owned = new ApplicationException("before"); info = Info(a => created = new((int)a[0]!), before: _ => throw owned);
        ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize<RemainingRoot>(Wire, new(), info)).ShouldBeSameAs(owned); created!.Amount.ShouldBe(99); NUnit.Framework.Assert.That(created.Trace, Is.EqualTo(new[] { "ctor" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); created.Disposed.ShouldBeFalse();
        info = Info(a => created = new((int)a[0]!)); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<RemainingRoot>(Wire + "<!--tail--><remaining/>", new(), info)); Value(created); created!.Disposed.ShouldBeFalse();
    }
    [Test]
    public void Shared_subset_definitions_keep_fresh_retained_argument_vectors_and_operation_local_replay_state()
    {
        var frames = new ConcurrentBag<object?[]>(); var info = Info(a => { frames.Add(a); return new((int)a[0]!); }); var options = new XmlSerializerOptions(); options.MakeReadOnly();
        Parallel.For(0, 16, _ => Value(S.Deserialize<RemainingRoot>(Wire, options, info))); frames.Count.ShouldBe(16); frames.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(16); frames.ShouldAllMatch(a => a.ShouldBe(new object?[] { 3 }));
        var owned = new ApplicationException("creator"); object?[]? retained = null; var fail = Info(a => { retained = a; throw owned; }); ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize<RemainingRoot>(Wire, new(), fail)).ShouldBeSameAs(owned); retained.ShouldBe(new object?[] { 3 });
    }
    [Test]
    public void Remaining_readonly_and_private_init_are_rejected_while_collection_and_nested_plans_work()
    {
        foreach (var type in new[] { typeof(RemainingPrivate), typeof(InitOnlyPrivateRejected), typeof(RemainingReadonly) }) ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<" + type.Name + "/>", type));
        var rc = S.Deserialize<RemainingCollection>("<RemainingCollection><Id>5</Id><Extra><Item>9</Item></Extra></RemainingCollection>")!;
        rc.Id.ShouldBe(5); rc.Extra.ShouldBe(new[] { 9 });
        var parent = S.Deserialize<RemainingParent>("<RemainingParent><Child/></RemainingParent>")!;
        parent.Child.ShouldNotBeNull(); parent.Child.Id.ShouldBe(7);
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
