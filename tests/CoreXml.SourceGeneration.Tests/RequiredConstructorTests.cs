using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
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

public sealed class RequiredConstructorTests
{
    private const string Wire = "<r:required xmlns:r='urn:r' key='3' enabled='false' amount='2'><label xmlns='urn:l'>A&amp;B</label><name xmlns='urn:n'>N</name></r:required>";
    private static void Value(RequiredPacket? p)
    {
        Assert.NotNull(p); Assert.Equal(3, p.Id); Assert.False(p.Enabled); Assert.Equal("A&B", p.Label); Assert.Equal("N", p.Name); Assert.Equal(2, p.Amount);
        Assert.Equal(new[] { "base:3", "ctor", "enabled", "label", "before", "amount", "name", "after" }, p.Trace, StringComparer.Ordinal);
    }
    private static XmlTypeInfo<RequiredPacket> Info(Func<object?[], RequiredPacket> creator)
    {
        var p = new XmlSerializerOptions().GetTypeInfo(typeof(RequiredPacket));
        return new(p.RootName.Name, null, p.Properties, p.RootName.Namespace, p.OnSerializing, p.OnSerialized, p.OnDeserializing, p.OnDeserialized, p.UnmappedMemberHandling, creator, p.ConstructorParameters, p.ConstructorParameterDefaults);
    }
    private static RequiredPacket Direct(object?[] a) => new((int)a[0]!) { Enabled = (bool)a[1]!, Label = (string?)a[2] };
    [Fact]
    public void Genuine_selected_Sets_root_keeps_CLR_prefix_initializer_slots_and_bound_required_setter_suppression()
    {
        int before = RequiredBase.Created; var options = new XmlSerializerOptions(); var info = options.GetTypeInfo(typeof(RequiredPacket)); Assert.Equal(before, RequiredBase.Created);
        Assert.Equal(new[] { "key", "enabled", "label" }, info.ConstructorParameters.Select(p => p.Name), StringComparer.Ordinal); Assert.Equal(new object?[] { 7, false, null }, info.ConstructorParameterDefaults); Assert.All(info.Properties, p => Assert.False(p.IsRequired)); Assert.All(info.ConstructorParameters, p => Assert.Null(p.Set)); Assert.Single(typeof(RequiredPacket).GetConstructors().Single(c => c.GetParameters().Length == 1).GetParameters());
        Value(S.Deserialize<RequiredPacket>(Wire, options)); Value(Assert.IsType<RequiredPacket>(S.Deserialize(Wire, typeof(RequiredPacket), options))); Value(S.Deserialize<RequiredPacket>(Wire.AsSpan(), options)); byte[] bytes = Encoding.UTF8.GetBytes(Wire); Value(S.Deserialize<RequiredPacket>(bytes.AsSpan(), options)); using var input = new MemoryStream(bytes); Value(S.Deserialize<RequiredPacket>(input, options)); Assert.True(input.CanRead); Value(S.Deserialize<RequiredPacket>(Wire, options, Info(Direct)));
        var xml = XElement.Parse(S.Serialize(S.Deserialize<RequiredPacket>(Wire, options)!, options)); Assert.Equal(XName.Get("required", "urn:r"), xml.Name); Assert.Equal("3", xml.Attribute("key")!.Value); Assert.Equal(new[] { XName.Get("name", "urn:n"), XName.Get("label", "urn:l") }, xml.Elements().Select(e => e.Name)); Assert.Equal("A&B", xml.Elements().Last().Value);
    }
    [Fact]
    public void Keyword_is_not_presence_or_nullability_and_missing_init_differs_from_missing_ordinary_required_setter()
    {
        var p = S.Deserialize<RequiredPacket>("<required xmlns='urn:r'/>")!; Assert.Equal(7, p.Id); Assert.False(p.Enabled); Assert.Null(p.Label); Assert.Equal("callback", p.Name); Assert.Equal(111, p.Amount); Assert.Equal(new[] { "base:7", "ctor", "enabled", "label", "before", "after" }, p.Trace, StringComparer.Ordinal);
        p = S.Deserialize<RequiredPacket>("<required xmlns='urn:r' enabled='true'><label xmlns='urn:l'/><name xmlns='urn:n' xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></required>")!; Assert.True(p.Enabled); Assert.Equal("", p.Label); Assert.Null(p.Name);
        var output = XElement.Parse(S.Serialize(p, new XmlSerializerOptions { IgnoreNullValues = true })); Assert.Empty(output.Elements(XName.Get("name", "urn:n")));
        int before = RequiredExplicit.Created; Assert.Throws<XmlProcessingException>(() => S.Deserialize<RequiredExplicit>("<RequiredExplicit/>")); Assert.Equal(before, RequiredExplicit.Created); var explicitInfo = new XmlSerializerOptions().GetTypeInfo(typeof(RequiredExplicit)); Assert.True(explicitInfo.Properties.Single(m => string.Equals(m.Name, "Value", StringComparison.Ordinal)).IsRequired); Assert.Null(S.Deserialize<RequiredExplicit>("<RequiredExplicit><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></RequiredExplicit>")!.Value);
        Assert.Null(S.Deserialize<RequiredNonNullable>("<RequiredNonNullable><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></RequiredNonNullable>")!.Value);
        var text = S.Deserialize<RequiredText>("<RequiredText/>")!; Assert.Equal("", text.Text); Assert.Equal(7, text.Id);
    }
    [Fact]
    public void Required_duplicate_security_converter_and_source_failures_precede_creator_and_manual_authority_is_retained()
    {
        int before = RequiredBase.Created; foreach (string xml in new[] { "<!DOCTYPE required><required xmlns='urn:r'/>", "<required xmlns='urn:r'><label xmlns='urn:l'>unfinished", "<required xmlns='urn:r'><label xmlns='urn:l'>a</label><label xmlns='urn:l'>b</label></required>" }) Assert.Throws<XmlProcessingException>(() => S.Deserialize<RequiredPacket>(xml));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<RequiredPacket>(Wire, new XmlSerializerOptions { MaxCharactersInDocument = 10 })); Assert.Throws<XmlProcessingException>(() => S.Deserialize<RequiredPacket>("<required xmlns='urn:r'><unknown/></required>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })); Assert.Equal(before, RequiredBase.Created);
        var converter = new RequiredStringConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter); Assert.Throws<XmlProcessingException>(() => S.Deserialize<RequiredPacket>("<required xmlns='urn:r'><label xmlns='urn:l'>a</label><label xmlns='urn:l'>b</label></required>", options)); Assert.Equal(1, converter.Reads); converter.Failure = new ApplicationException("converter"); Assert.Same(converter.Failure, Assert.Throws<ApplicationException>(() => S.Deserialize<RequiredPacket>(Wire, options))); Assert.Equal(before, RequiredBase.Created);
        using var input = new RequiredSource(); Assert.Same(input.Failure, Assert.Throws<IOException>(() => S.Deserialize<RequiredPacket>(input))); Assert.False(input.Disposed); Assert.Equal(before, RequiredBase.Created);
        var manual = new XmlTypeInfo<RequiredNoSets>("manual", () => new(9) { Value = 11 }, []); Assert.Equal(11, S.Deserialize<RequiredNoSets>("<manual/>", new(), manual)!.Value);
    }
    [Fact]
    public void Creation_and_remaining_faults_keep_existing_exception_identity_phases_and_no_rollback_or_disposal()
    {
        var wrapped = Assert.Throws<TargetInvocationException>(() => S.Deserialize<RequiredPacket>("<required xmlns='urn:r' amount='2'><label xmlns='urn:l'>fail</label></required>")); Assert.Same(RequiredPacket.InitFailure, wrapped.InnerException); var last = Assert.IsType<RequiredPacket>(RequiredBase.Last); Assert.Equal(new[] { "base:7", "ctor", "enabled", "label" }, last.Trace, StringComparer.Ordinal); Assert.Equal("ctor", last.Name); Assert.Equal(99, last.Amount); Assert.False(last.Disposed);
        Assert.Same(RequiredPacket.InitFailure, Assert.Throws<ApplicationException>(() => S.Deserialize<RequiredPacket>("<required xmlns='urn:r'><label xmlns='urn:l'>fail</label></required>", new(), Info(Direct))));
        Assert.Same(RequiredPacket.CtorFailure, Assert.Throws<ApplicationException>(() => S.Deserialize<RequiredPacket>("<required xmlns='urn:r' key='-1'/>"))); Assert.Same(RequiredPacket.BeforeFailure, Assert.Throws<ApplicationException>(() => S.Deserialize<RequiredPacket>("<required xmlns='urn:r' key='-2' amount='2'/>"))); Assert.DoesNotContain("amount", RequiredBase.Last!.Trace, StringComparer.Ordinal);
        wrapped = Assert.Throws<TargetInvocationException>(() => S.Deserialize<RequiredPacket>("<required xmlns='urn:r'><name xmlns='urn:n'>failset</name></required>")); Assert.Same(RequiredPacket.SetFailure, wrapped.InnerException); Assert.DoesNotContain("after", RequiredBase.Last!.Trace, StringComparer.Ordinal); Assert.Same(RequiredPacket.AfterFailure, Assert.Throws<ApplicationException>(() => S.Deserialize<RequiredPacket>("<required xmlns='urn:r' key='-3' amount='2'/>"))); Assert.Equal(2, Assert.IsType<RequiredPacket>(RequiredBase.Last).Amount);
    }
    [Fact]
    public void Creator_arrays_escape_success_failure_and_cached_concurrent_reads_have_independent_state()
    {
        var arrays = new ConcurrentBag<object?[]>(); var info = Info(a => { arrays.Add(a); return Direct(a); }); var options = new XmlSerializerOptions(); options.MakeReadOnly(); Parallel.For(0, 16, _ => Value(S.Deserialize<RequiredPacket>(Wire, options, info))); Assert.Equal(16, arrays.Count); Assert.Equal(16, arrays.Distinct(ReferenceEqualityComparer.Instance).Count()); Assert.All(arrays, a => Assert.Equal(new object?[] { 3, false, "A&B" }, a));
        object?[]? retained = null; var failing = Info(a => { retained = a; return Direct(a); }); Assert.Throws<ApplicationException>(() => S.Deserialize<RequiredPacket>("<required xmlns='urn:r'><label xmlns='urn:l'>fail</label></required>", new(), failing)); Assert.Equal(new object?[] { 7, false, "fail" }, retained);
        var cached = new XmlSerializerOptions(); cached.MakeReadOnly(); var definition = cached.GetTypeInfo(typeof(RequiredPacket)); var values = new ConcurrentBag<RequiredPacket>(); Parallel.For(0, 16, _ => { var p = S.Deserialize<RequiredPacket>(Wire, cached)!; Value(p); values.Add(p); Assert.Same(definition, cached.GetTypeInfo(typeof(RequiredPacket))); }); Assert.Equal(16, values.Distinct(ReferenceEqualityComparer.Instance).Count()); Assert.Equal(16, values.Select(p => p.Trace).Distinct(ReferenceEqualityComparer.Instance).Count());
    }
    [Fact]
    public void Sets_marker_rejects_invalid_shapes_while_admitting_collection_generic_and_nested_plans()
    {
        foreach (var type in new[] { typeof(RequiredNoSets), typeof(RequiredZero), typeof(RequiredField), typeof(RequiredIgnored), typeof(RequiredPrivateGet), typeof(RequiredObsolete), typeof(RequiredUnselectedSets) }) Assert.Throws<NotSupportedException>(() => S.Deserialize("<" + type.Name + "/>", type));
        var rc = S.Deserialize<RequiredCollection>("<RequiredCollection><Id>3</Id><Value><Item>8</Item></Value></RequiredCollection>")!;
        Assert.Equal(3, rc.Id); Assert.Equal(new[] { 8 }, rc.Value);
        Assert.Equal(5, S.Deserialize<InheritedGenericRejected>("<InheritedGenericRejected><Value>5</Value></InheritedGenericRejected>")!.Value);
        int before = RequiredBase.Created;
        var parent = S.Deserialize<RequiredParent>("<RequiredParent><Child/></RequiredParent>")!;
        Assert.Equal(before + 1, RequiredBase.Created); Assert.NotNull(parent.Child); Assert.Equal(7, parent.Child.Id);
        Assert.Equal(1, S.Deserialize<RequiredLegacyZero>("<RequiredLegacyZero><Value>1</Value></RequiredLegacyZero>")!.Value);
    }
    private sealed class RequiredStringConverter : XmlConverter<string> { public int Reads; public Exception? Failure; public override string Read(global::CoreXml.CoreXmlReader r, XmlSerializerOptions o) { Reads++; if (Failure is not null) throw Failure; return r.ReadElementContentAsString(); } public override void Write(global::CoreXml.CoreXmlWriter w, string v, XmlSerializerOptions o) => w.WriteString(v); }
    private sealed class RequiredSource : Stream
    {
        public readonly IOException Failure = new("source"); public bool Disposed; public override int Read(byte[] b, int o, int n) => throw Failure; public override int Read(Span<byte> b) => throw Failure; protected override void Dispose(bool d) { Disposed = true; base.Dispose(d); } public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false; public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); } public override void Flush() => throw new NotSupportedException(); public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException(); public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int n) => throw new NotSupportedException();
    }
}
[XmlRoot("required", Namespace = "urn:r")]
public abstract class RequiredBase : IDisposable
{
    private readonly int id; protected RequiredBase(int id) { this.id = id; Interlocked.Increment(ref Created); Last = this; Trace.Add("base:" + id); }
    public static int Created; public static RequiredBase? Last;
    [XmlAttribute("key")] public required int Id { get => id; init => throw new Exception("bound required init replay"); }
    [XmlIgnore] public List<string> Trace { get; } = []; [XmlIgnore] public bool Disposed { get; private set; } public void Dispose() { Disposed = true; GC.SuppressFinalize(this); }
}
public sealed class RequiredPacket : RequiredBase, IXmlOnDeserializing, IXmlOnDeserialized
{
    private bool enabled = true; private string? label = "seed", name = "ctor"; private int amount = 99;
    public static readonly ApplicationException InitFailure = new("init"), CtorFailure = new("ctor"), BeforeFailure = new("before"), SetFailure = new("setter"), AfterFailure = new("after");
    [SetsRequiredMembers] public RequiredPacket() : base(-9) => throw new Exception("unselected");
    [XmlConstructor, SetsRequiredMembers] public RequiredPacket(int id = 7) : base(id) { Trace.Add("ctor"); if (id == -1) throw CtorFailure; }
    [XmlAttribute("enabled")] public required bool Enabled { get => enabled; init { Trace.Add("enabled"); enabled = value; } }
    [XmlElement("label", Namespace = "urn:l"), XmlPropertyOrder(20)] public required string? Label { get => label; init { Trace.Add("label"); if (string.Equals(value, "fail", StringComparison.Ordinal)) throw InitFailure; label = value; } }
    [XmlElement("name", Namespace = "urn:n"), XmlPropertyOrder(-10)] public required string? Name { get => name; set { Trace.Add("name"); if (string.Equals(value, "failset", StringComparison.Ordinal)) throw SetFailure; name = value; } }
    [XmlAttribute("amount")] public int Amount { get => amount; set { Trace.Add("amount"); amount = value; } }
    public void OnDeserializing() { Trace.Add("before"); if (Id == -2) throw BeforeFailure; name = "callback"; amount = 111; } public void OnDeserialized() { Trace.Add("after"); if (Id == -3) throw AfterFailure; }
}
public sealed class RequiredNonNullable { [SetsRequiredMembers] public RequiredNonNullable(int id = 7) { Id = id; Value = "ctor"; } public int Id { get; } public required string Value { get; set; } }
public sealed class RequiredExplicit { public static int Created; [SetsRequiredMembers] public RequiredExplicit(int id = 7) { Id = id; Created++; Value = "ctor"; } public int Id { get; } [XmlRequired] public required string? Value { get; init; } }
public sealed class RequiredText { [SetsRequiredMembers] public RequiredText(int id = 7) { Id = id; Text = "seed"; } [XmlAttribute("id")] public int Id { get; } [XmlRequired, XmlText] public required string Text { get; init; } }
public sealed class RequiredNoSets(int id) { public int Id { get; } = id; public required int Value { get; init; } }
public sealed class RequiredZero { [SetsRequiredMembers] public RequiredZero() { Value = 1; } public required int Value { get; set; } }
public sealed class RequiredLegacyZero { [SetsRequiredMembers] public RequiredLegacyZero() { } public int Value { get; set; } }
public sealed class RequiredField { [SetsRequiredMembers] public RequiredField(int id) => Id = id; public int Id { get; } public required int Value; }
public sealed class RequiredIgnored { [SetsRequiredMembers] public RequiredIgnored(int id) { Id = id; Value = 0; } public int Id { get; } [XmlIgnore] public required int Value { get; init; } }
public sealed class RequiredPrivateGet { [SetsRequiredMembers] public RequiredPrivateGet(int id) { Id = id; Value = 0; } public int Id { get; } public required int Value { private get; set; } }
public sealed class RequiredCollection { [SetsRequiredMembers] public RequiredCollection(int id) { Id = id; Value = []; } public int Id { get; } public required List<int> Value { get; set; } }
public sealed class RequiredObsolete { [XmlConstructor, SetsRequiredMembers, Obsolete("user", true)] public RequiredObsolete(int id) { Id = id; Value = 0; } public int Id { get; } public required int Value { get; set; } }
public sealed class RequiredUnselectedSets { [SetsRequiredMembers] public RequiredUnselectedSets() { Id = 0; Value = 0; } [XmlConstructor] public RequiredUnselectedSets(int id) => Id = id; public int Id { get; } public required int Value { get; init; } }
public sealed class RequiredParent { public RequiredPacket? Child { get; set; } }
