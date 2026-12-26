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

public sealed class InitOnlyConstructorTests
{
    private const string Wire = "<i:initial xmlns:i='urn:i' a='2' enabled='false' id='3'><v:z xmlns:v='urn:v'>4</v:z><l:label xmlns:l='urn:l'>A&amp;B</l:label><n:name xmlns:n='urn:n'>N</n:name></i:initial>";
    private static void Value(InitOnlyPacket? p)
    {
        Assert.NotNull(p); Assert.Equal(3, p.Id); Assert.Equal("N", p.Name); Assert.False(p.Alpha); Assert.Equal("A&B", p.Label); Assert.Equal(4, p.Zeta); Assert.Equal(2, p.Amount);
        Assert.Equal(new[] { "base:3", "ctor:N", "alpha", "label", "zeta", "before", "amount", "after" }, p.Trace, StringComparer.Ordinal);
    }
    private static XmlTypeInfo<InitOnlyPacket> Info(Func<object?[], InitOnlyPacket> create)
    {
        var p = new XmlSerializerOptions().GetTypeInfo(typeof(InitOnlyPacket));
        return new(p.RootName.Name, null, p.Properties, p.RootName.Namespace, p.OnSerializing, p.OnSerialized, p.OnDeserializing, p.OnDeserialized, p.UnmappedMemberHandling, create, p.ConstructorParameters, p.ConstructorParameterDefaults);
    }
    private static InitOnlyPacket Direct(object?[] a) => new((string?)a[0], (int)a[1]!) { Alpha = (bool)a[2]!, Label = (string?)a[3], Zeta = (int)a[4]! };
    [Fact]
    public void Composite_creator_slots_keep_real_constructor_prefix_and_ordinal_initializer_suffix_across_transports()
    {
        int before = InitOnlyBase.Created; var options = new XmlSerializerOptions(); var info = options.GetTypeInfo(typeof(InitOnlyPacket));
        Assert.Equal(before, InitOnlyBase.Created); Assert.Equal(2, typeof(InitOnlyPacket).GetConstructors().Single(c => c.GetParameters().Length == 2).GetParameters().Length);
        Assert.Equal(new[] { "name", "id", "enabled", "label", "z" }, info.ConstructorParameters.Select(p => p.Name), StringComparer.Ordinal); Assert.Equal(new object?[] { "arg", 7, false, null, 0 }, info.ConstructorParameterDefaults); Assert.All(info.ConstructorParameters, p => Assert.Null(p.Set)); Assert.Single(info.Properties, p => p.Set is not null);
        Value(S.Deserialize<InitOnlyPacket>(Wire, options)); Value(Assert.IsType<InitOnlyPacket>(S.Deserialize(Wire, typeof(InitOnlyPacket), options))); Value(S.Deserialize<InitOnlyPacket>(Wire.AsSpan(), options)); var bytes = Encoding.UTF8.GetBytes(Wire); Value(S.Deserialize<InitOnlyPacket>(bytes.AsSpan(), options)); using var stream = new MemoryStream(bytes); Value(S.Deserialize<InitOnlyPacket>(stream, options)); Assert.True(stream.CanRead); Value(Assert.IsType<InitOnlyPacket>(S.Deserialize(Wire, options, info)));
        var xml = XElement.Parse(S.Serialize(S.Deserialize<InitOnlyPacket>(Wire, options)!, options)); Assert.Equal(XName.Get("initial", "urn:i"), xml.Name); Assert.Equal(new[] { XName.Get("name", "urn:n"), XName.Get("z", "urn:v"), XName.Get("label", "urn:l") }, xml.Elements().Select(e => e.Name)); Assert.Equal("A&B", xml.Elements().Last().Value);
        var old = S.Deserialize<RemainingInit>("<RemainingInit><Id>3</Id><Extra>2</Extra></RemainingInit>")!; Assert.Equal(3, old.Id); Assert.Equal(2, old.Extra);
    }
    [Fact]
    public void Absent_initializers_use_true_typed_zero_before_callbacks_while_ordinary_absence_retains_callback_state()
    {
        var p = S.Deserialize<InitOnlyPacket>("<initial xmlns='urn:i'/>")!; Assert.Equal(7, p.Id); Assert.Equal("arg", p.Name); Assert.False(p.Alpha); Assert.Null(p.Label); Assert.Equal(0, p.Zeta); Assert.Equal(111, p.Amount); Assert.Equal(new[] { "base:7", "ctor:arg", "alpha", "label", "zeta", "before", "after" }, p.Trace, StringComparer.Ordinal);
        var z = S.Deserialize<InitOnlyZeros>("<InitOnlyZeros/>")!; Assert.False(z.Flag); Assert.Equal(0, z.Number); Assert.Equal(default, z.Kind); Assert.Null(z.OptionalKind); Assert.Equal(default, z.Memory); Assert.Null(z.OptionalMemory); Assert.Equal(default, z.Date); Assert.Equal(0m, z.Money); Assert.Equal(0, BitConverter.DoubleToInt64Bits(z.Double)); Assert.Equal(0, BitConverter.SingleToInt32Bits(z.Single)); Assert.Equal((Half)0, z.Half); Assert.Equal(Guid.Empty, z.Guid); Assert.Null(z.Bytes); Assert.Null(z.Version);
        var present = S.Deserialize<InitOnlyPacket>("<initial xmlns='urn:i' enabled='true'><label xmlns='urn:l'/><z xmlns='urn:v'>0</z></initial>")!; Assert.True(present.Alpha); Assert.Equal("", present.Label); Assert.Equal(0, present.Zeta);
        Assert.Null(S.Deserialize<InitOnlyPacket>("<initial xmlns='urn:i'><label xmlns='urn:l' xmlns:x='http://www.w3.org/2001/XMLSchema-instance' x:nil='true'/></initial>")!.Label);
        Assert.Equal("", S.Deserialize<InitOnlyText>("<InitOnlyText/>")!.Text); Assert.Equal(7, S.Deserialize<InitOnlyText>("<InitOnlyText/>")!.Id);
    }
    [Fact]
    public void Required_duplicate_converter_security_and_source_faults_precede_constructor_and_initializer_effects()
    {
        int before = InitOnlyRequired.Created; Assert.Throws<XmlProcessingException>(() => S.Deserialize<InitOnlyRequired>("<InitOnlyRequired/>")); Assert.Equal(before, InitOnlyRequired.Created);
        var required = S.Deserialize<InitOnlyRequired>("<InitOnlyRequired><Value xmlns:x='http://www.w3.org/2001/XMLSchema-instance' x:nil='true'/></InitOnlyRequired>")!; Assert.Null(required.Value); Assert.Equal(before + 1, InitOnlyRequired.Created);
        before = InitOnlyBase.Created; foreach (string xml in new[] { "<!DOCTYPE initial><initial xmlns='urn:i'/>", "<initial xmlns='urn:i'><label xmlns='urn:l'>unfinished", "<initial xmlns='urn:i'><label xmlns='urn:l'>a</label><label xmlns='urn:l'>b</label></initial>" }) Assert.Throws<XmlProcessingException>(() => S.Deserialize<InitOnlyPacket>(xml)); Assert.Equal(before, InitOnlyBase.Created);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<InitOnlyPacket>("<initial xmlns='urn:i'><unknown/></initial>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })); Assert.Throws<XmlProcessingException>(() => S.Deserialize<InitOnlyPacket>(Wire, new XmlSerializerOptions { MaxCharactersInDocument = 10 }));
        var converter = new InitConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter); Assert.Throws<XmlProcessingException>(() => S.Deserialize<InitOnlyPacket>("<initial xmlns='urn:i'><label xmlns='urn:l'>a</label><label xmlns='urn:l'>b</label></initial>", options)); Assert.Equal(1, converter.Reads); converter.Failure = new ApplicationException("converter"); Assert.Same(converter.Failure, Assert.Throws<ApplicationException>(() => S.Deserialize<InitOnlyPacket>(Wire, options))); Assert.Equal(before, InitOnlyBase.Created);
        using var stream = new InitFaultStream(); Assert.Same(stream.Failure, Assert.Throws<IOException>(() => S.Deserialize<InitOnlyPacket>(stream))); Assert.False(stream.Disposed); Assert.Equal(before, InitOnlyBase.Created);
    }
    [Fact]
    public void Initializer_fault_is_inside_creation_before_hooks_and_remaining_setters_without_rollback_or_exception_retargeting()
    {
        const string bad = "<initial xmlns='urn:i' a='2'><label xmlns='urn:l'>fail</label></initial>";
        var wrapped = Assert.Throws<TargetInvocationException>(() => S.Deserialize<InitOnlyPacket>(bad)); Assert.Same(InitOnlyPacket.InitFailure, wrapped.InnerException); var last = Assert.IsType<InitOnlyPacket>(InitOnlyBase.Last); Assert.False(last.Alpha); Assert.Equal(99, last.Zeta); Assert.Equal(99, last.Amount); Assert.Equal(new[] { "base:7", "ctor:arg", "alpha", "label" }, last.Trace, StringComparer.Ordinal); Assert.False(last.Disposed);
        Assert.Same(InitOnlyPacket.InitFailure, Assert.Throws<ApplicationException>(() => S.Deserialize<InitOnlyPacket>(bad, new(), Info(Direct))));
        Assert.Same(InitOnlyPacket.CtorFailure, Assert.Throws<ApplicationException>(() => S.Deserialize<InitOnlyPacket>("<initial xmlns='urn:i' id='-1'/>")));
        Assert.Same(InitOnlyPacket.BeforeFailure, Assert.Throws<ApplicationException>(() => S.Deserialize<InitOnlyPacket>("<initial xmlns='urn:i' id='-2' a='2'/>"))); last = Assert.IsType<InitOnlyPacket>(InitOnlyBase.Last); Assert.Equal(0, last.Zeta); Assert.DoesNotContain("amount", last.Trace, StringComparer.Ordinal); Assert.DoesNotContain("after", last.Trace, StringComparer.Ordinal);
        wrapped = Assert.Throws<TargetInvocationException>(() => S.Deserialize<InitOnlyPacket>("<initial xmlns='urn:i' a='-5'/>")); Assert.Same(InitOnlyPacket.AmountFailure, wrapped.InnerException); Assert.DoesNotContain("after", InitOnlyBase.Last!.Trace, StringComparer.Ordinal);
        Assert.Same(InitOnlyPacket.AfterFailure, Assert.Throws<ApplicationException>(() => S.Deserialize<InitOnlyPacket>("<initial xmlns='urn:i' id='-3' a='2'/>"))); Assert.Equal(2, Assert.IsType<InitOnlyPacket>(InitOnlyBase.Last).Amount);
    }
    [Fact]
    public void Creator_arrays_can_escape_success_and_failure_and_cached_concurrent_reads_have_independent_state()
    {
        var arrays = new ConcurrentBag<object?[]>(); var info = Info(a => { arrays.Add(a); return Direct(a); }); var options = new XmlSerializerOptions(); options.MakeReadOnly();
        Parallel.For(0, 16, _ => Value(S.Deserialize<InitOnlyPacket>(Wire, options, info))); Assert.Equal(16, arrays.Count); Assert.Equal(16, arrays.Distinct(ReferenceEqualityComparer.Instance).Count()); Assert.All(arrays, a => Assert.Equal(new object?[] { "N", 3, false, "A&B", 4 }, a));
        object?[]? retained = null; var failure = Info(a => { retained = a; return Direct(a); }); Assert.Same(InitOnlyPacket.InitFailure, Assert.Throws<ApplicationException>(() => S.Deserialize<InitOnlyPacket>("<initial xmlns='urn:i'><label xmlns='urn:l'>fail</label></initial>", new(), failure))); Assert.Equal(new object?[] { "arg", 7, false, "fail", 0 }, retained);
        var cached = new XmlSerializerOptions(); cached.MakeReadOnly(); var definition = cached.GetTypeInfo(typeof(InitOnlyPacket)); var values = new ConcurrentBag<InitOnlyPacket>(); Parallel.For(0, 16, _ => { var p = S.Deserialize<InitOnlyPacket>(Wire, cached)!; Value(p); values.Add(p); Assert.Same(definition, cached.GetTypeInfo(typeof(InitOnlyPacket))); }); Assert.Equal(16, values.Distinct(ReferenceEqualityComparer.Instance).Count()); Assert.Equal(16, values.Select(p => p.Trace).Distinct(ReferenceEqualityComparer.Instance).Count());
    }
    [Fact]
    public void Init_extension_rejects_invalid_shapes_while_admitting_collection_generic_and_nested_contracts()
    {
        foreach (var t in new[] { typeof(InitOnlyZeroPrivate), typeof(InitOnlyMarkedZero), typeof(InitOnlyPrivateRejected), typeof(InitOnlyCSharpRequired), typeof(RemainingReadonly) }) Assert.Throws<NotSupportedException>(() => S.Deserialize("<" + t.Name + "/>", t));
        var rc = S.Deserialize<RemainingCollection>("<RemainingCollection><Id>4</Id><Extra><Item>1</Item><Item>2</Item></Extra></RemainingCollection>")!;
        Assert.Equal(4, rc.Id); Assert.Equal(new[] { 1, 2 }, rc.Extra);
        Assert.Equal(5, S.Deserialize<InheritedGenericRejected>("<InheritedGenericRejected><Value>5</Value></InheritedGenericRejected>")!.Value);
        int before = InitOnlyBase.Created;
        var parent = S.Deserialize<InitOnlyParent>("<InitOnlyParent><Child/></InitOnlyParent>")!;
        Assert.Equal(before + 1, InitOnlyBase.Created); Assert.NotNull(parent.Child); Assert.Equal(7, parent.Child.Id);
        var manual = new XmlTypeInfo<InitOnlyZero>("manual", () => new() { Value = 9 }, []); Assert.Equal(9, S.Deserialize<InitOnlyZero>("<manual/>", new(), manual)!.Value);
    }
    private sealed class InitConverter : XmlConverter<string> { public int Reads; public Exception? Failure; public override string Read(global::CoreXml.CoreXmlReader r, XmlSerializerOptions o) { Reads++; if (Failure is not null) throw Failure; return r.ReadElementContentAsString(); } public override void Write(global::CoreXml.CoreXmlWriter w, string v, XmlSerializerOptions o) => w.WriteString(v); }
    private sealed class InitFaultStream : Stream
    {
        private readonly byte[] data = Encoding.UTF8.GetBytes("<initial xmlns='urn:i'><label xmlns='urn:l'>unfinished"); private int index; public readonly IOException Failure = new("source"); public bool Disposed;
        public override int Read(byte[] b, int o, int n) { if (index == data.Length) throw Failure; int count = Math.Min(n, data.Length - index); data.AsSpan(index, count).CopyTo(b.AsSpan(o)); index += count; return count; }
        public override int Read(Span<byte> b) { if (index == data.Length) throw Failure; int n = Math.Min(b.Length, data.Length - index); data.AsSpan(index, n).CopyTo(b); index += n; return n; }
        protected override void Dispose(bool d) { Disposed = true; base.Dispose(d); } public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false; public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); } public override void Flush() => throw new NotSupportedException(); public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException(); public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int n) => throw new NotSupportedException();
    }
}
[XmlRoot("initial", Namespace = "urn:i")]
public abstract class InitOnlyBase : IDisposable
{
    public static int Created; public static InitOnlyBase? Last; private readonly int id; private int zeta = 99;
    [XmlConstructor] protected InitOnlyBase(int id) { this.id = id; Interlocked.Increment(ref Created); Last = this; Trace.Add("base:" + id); }
    [XmlAttribute("id"), XmlPropertyOrder(5)] public int Id { get => id; set => throw new Exception("bound setter"); }
    [XmlElement("z", Namespace = "urn:v"), XmlPropertyOrder(-10)] public int Zeta { get => zeta; init { Trace.Add("zeta"); zeta = value; } }
    [XmlIgnore] public List<string> Trace { get; } = []; [XmlIgnore] public bool Disposed { get; private set; } public void Dispose() { Disposed = true; GC.SuppressFinalize(this); }
}
public sealed class InitOnlyPacket : InitOnlyBase, IXmlOnDeserializing, IXmlOnDeserialized
{
    private readonly string? name; private bool alpha = true; private string? label = "seed"; private int amount = 99;
    public static readonly ApplicationException InitFailure = new("init"), CtorFailure = new("ctor"), BeforeFailure = new("before"), AfterFailure = new("after"), AmountFailure = new("amount");
    public InitOnlyPacket() : base(-1) => throw new Exception("unselected"); [XmlConstructor] public InitOnlyPacket(string? name = "arg", int id = 7) : base(id) { this.name = name; Trace.Add("ctor:" + name); if (id == -1) throw CtorFailure; }
    [XmlElement("name", Namespace = "urn:n"), XmlPropertyOrder(-20)] public string? Name { get => name; init => throw new Exception("bound init replay"); }
    [XmlAttribute("enabled")] public bool Alpha { get => alpha; init { Trace.Add("alpha"); alpha = value; } }
    [XmlElement("label", Namespace = "urn:l"), XmlPropertyOrder(50)] public string? Label { get => label; init { Trace.Add("label"); if (string.Equals(value, "fail", StringComparison.Ordinal)) throw InitFailure; label = value; } }
    [XmlAttribute("a"), XmlPropertyOrder(20)] public int Amount { get => amount; set { Trace.Add("amount"); if (value == -5) throw AmountFailure; amount = value; } }
    public void OnDeserializing() { Trace.Add("before"); if (Id == -2) throw BeforeFailure; amount = 111; } public void OnDeserialized() { Trace.Add("after"); if (Id == -3) throw AfterFailure; }
}
public enum InitOnlyKind { One = 1 }
public sealed class InitOnlyZeros(int id = 7)
{
    public int Id { get; } = id; public bool Flag { get; init; } = true; public int Number { get; init; } = 23; public InitOnlyKind Kind { get; init; } = InitOnlyKind.One; public InitOnlyKind? OptionalKind { get; init; } = InitOnlyKind.One; public Memory<byte> Memory { get; init; } = new byte[] { 1 }; public Memory<byte>? OptionalMemory { get; init; } = new byte[] { 1 }; public DateTime Date { get; init; } = new(123); public decimal Money { get; init; } = 1m; public double Double { get; init; } = 1d; public float Single { get; init; } = 1f; public Half Half { get; init; } = (Half)1; public Guid Guid { get; init; } = new("11111111-1111-1111-1111-111111111111"); public byte[]? Bytes { get; init; } = [1]; public Version? Version { get; init; } = new(1, 2);
}
public sealed class InitOnlyText(int id = 7) { [XmlAttribute("id")] public int Id { get; } = id; [XmlText] public string Text { get; init; } = "seed"; }
public sealed class InitOnlyRequired(int id = 7) { public static int Created; private readonly int id = Create(id); private static int Create(int id) { Created++; return id; } public int Id => id; [XmlRequired] public string? Value { get; init; } = "seed"; }
public sealed class InitOnlyPrivateRejected(int id) { public int Id { get; } = id; public int Extra { get; private init; } }
public sealed class InitOnlyZero { public int Value { get; init; } }
public sealed class InitOnlyZeroPrivate { public int Value { get; private init; } }
public sealed class InitOnlyMarkedZero { [XmlConstructor] public InitOnlyMarkedZero() { } public int Value { get; init; } }
public sealed class InitOnlyCSharpRequired(int id) { public int Id { get; } = id; public required int Value { get; init; } }
public sealed class InitOnlyParent { public InitOnlyPacket? Child { get; set; } }
