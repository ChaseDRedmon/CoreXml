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

// Mutates and asserts static constructor-invocation counters and last-instance state (InitOnlyBase.Created, InitOnlyBase.Last, InitOnlyRequired.Created).
[NonParallelizable]
public sealed class InitOnlyConstructorTests
{
    private const string Wire = "<i:initial xmlns:i='urn:i' a='2' enabled='false' id='3'><v:z xmlns:v='urn:v'>4</v:z><l:label xmlns:l='urn:l'>A&amp;B</l:label><n:name xmlns:n='urn:n'>N</n:name></i:initial>";
    private static void Value(InitOnlyPacket? p)
    {
        p.ShouldNotBeNull(); p.Id.ShouldBe(3); p.Name.ShouldBe("N"); p.Alpha.ShouldBeFalse(); p.Label.ShouldBe("A&B"); p.Zeta.ShouldBe(4); p.Amount.ShouldBe(2);
        NUnit.Framework.Assert.That(p.Trace, Is.EqualTo(new[] { "base:3", "ctor:N", "alpha", "label", "zeta", "before", "amount", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }
    private static XmlTypeInfo<InitOnlyPacket> Info(Func<object?[], InitOnlyPacket> create)
    {
        var p = new XmlSerializerOptions().GetTypeInfo(typeof(InitOnlyPacket));
        return new(p.RootName.Name, null, p.Properties, p.RootName.Namespace, p.OnSerializing, p.OnSerialized, p.OnDeserializing, p.OnDeserialized, p.UnmappedMemberHandling, create, p.ConstructorParameters, p.ConstructorParameterDefaults);
    }
    private static InitOnlyPacket Direct(object?[] a) => new((string?)a[0], (int)a[1]!) { Alpha = (bool)a[2]!, Label = (string?)a[3], Zeta = (int)a[4]! };
    [Test]
    public void Composite_creator_slots_keep_real_constructor_prefix_and_ordinal_initializer_suffix_across_transports()
    {
        int before = InitOnlyBase.Created; var options = new XmlSerializerOptions(); var info = options.GetTypeInfo(typeof(InitOnlyPacket));
        InitOnlyBase.Created.ShouldBe(before); typeof(InitOnlyPacket).GetConstructors().Single(c => c.GetParameters().Length == 2).GetParameters().Length.ShouldBe(2);
        NUnit.Framework.Assert.That(info.ConstructorParameters.Select(p => p.Name), Is.EqualTo(new[] { "name", "id", "enabled", "label", "z" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); info.ConstructorParameterDefaults.ShouldBe(new object?[] { "arg", 7, false, null, 0 }); info.ConstructorParameters.ShouldAllMatch(p => p.Set.ShouldBeNull()); info.Properties.Where(p => p.Set is not null).ShouldHaveSingleItem();
        Value(S.Deserialize<InitOnlyPacket>(Wire, options)); Value(S.Deserialize(Wire, typeof(InitOnlyPacket), options).ShouldBeOfType<InitOnlyPacket>()); Value(S.Deserialize<InitOnlyPacket>(Wire.AsSpan(), options)); var bytes = Encoding.UTF8.GetBytes(Wire); Value(S.Deserialize<InitOnlyPacket>(bytes.AsSpan(), options)); using var stream = new MemoryStream(bytes); Value(S.Deserialize<InitOnlyPacket>(stream, options)); stream.CanRead.ShouldBeTrue(); Value(S.Deserialize(Wire, options, info).ShouldBeOfType<InitOnlyPacket>());
        var xml = XElement.Parse(S.Serialize(S.Deserialize<InitOnlyPacket>(Wire, options)!, options)); xml.Name.ShouldBe(XName.Get("initial", "urn:i")); xml.Elements().Select(e => e.Name).ShouldBe(new[] { XName.Get("name", "urn:n"), XName.Get("z", "urn:v"), XName.Get("label", "urn:l") }); xml.Elements().Last().Value.ShouldBe("A&B");
        var old = S.Deserialize<RemainingInit>("<RemainingInit><Id>3</Id><Extra>2</Extra></RemainingInit>")!; old.Id.ShouldBe(3); old.Extra.ShouldBe(2);
    }
    [Test]
    public void Absent_initializers_use_true_typed_zero_before_callbacks_while_ordinary_absence_retains_callback_state()
    {
        var p = S.Deserialize<InitOnlyPacket>("<initial xmlns='urn:i'/>")!; p.Id.ShouldBe(7); p.Name.ShouldBe("arg"); p.Alpha.ShouldBeFalse(); p.Label.ShouldBeNull(); p.Zeta.ShouldBe(0); p.Amount.ShouldBe(111); NUnit.Framework.Assert.That(p.Trace, Is.EqualTo(new[] { "base:7", "ctor:arg", "alpha", "label", "zeta", "before", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        var z = S.Deserialize<InitOnlyZeros>("<InitOnlyZeros/>")!; z.Flag.ShouldBeFalse(); z.Number.ShouldBe(0); z.Kind.ShouldBe(default); z.OptionalKind.ShouldBeNull(); z.Memory.ShouldBe(default); z.OptionalMemory.ShouldBeNull(); z.Date.ShouldBe(default); z.Money.ShouldBe(0m); BitConverter.DoubleToInt64Bits(z.Double).ShouldBe(0); BitConverter.SingleToInt32Bits(z.Single).ShouldBe(0); z.Half.ShouldBe((Half)0); z.Guid.ShouldBe(Guid.Empty); z.Bytes.ShouldBeNull(); z.Version.ShouldBeNull();
        var present = S.Deserialize<InitOnlyPacket>("<initial xmlns='urn:i' enabled='true'><label xmlns='urn:l'/><z xmlns='urn:v'>0</z></initial>")!; present.Alpha.ShouldBeTrue(); present.Label.ShouldBe(""); present.Zeta.ShouldBe(0);
        S.Deserialize<InitOnlyPacket>("<initial xmlns='urn:i'><label xmlns='urn:l' xmlns:x='http://www.w3.org/2001/XMLSchema-instance' x:nil='true'/></initial>")!.Label.ShouldBeNull();
        S.Deserialize<InitOnlyText>("<InitOnlyText/>")!.Text.ShouldBe(""); S.Deserialize<InitOnlyText>("<InitOnlyText/>")!.Id.ShouldBe(7);
    }
    [Test]
    public void Required_duplicate_converter_security_and_source_faults_precede_constructor_and_initializer_effects()
    {
        int before = InitOnlyRequired.Created; ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<InitOnlyRequired>("<InitOnlyRequired/>")); InitOnlyRequired.Created.ShouldBe(before);
        var required = S.Deserialize<InitOnlyRequired>("<InitOnlyRequired><Value xmlns:x='http://www.w3.org/2001/XMLSchema-instance' x:nil='true'/></InitOnlyRequired>")!; required.Value.ShouldBeNull(); InitOnlyRequired.Created.ShouldBe(before + 1);
        before = InitOnlyBase.Created; foreach (string xml in new[] { "<!DOCTYPE initial><initial xmlns='urn:i'/>", "<initial xmlns='urn:i'><label xmlns='urn:l'>unfinished", "<initial xmlns='urn:i'><label xmlns='urn:l'>a</label><label xmlns='urn:l'>b</label></initial>" }) ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<InitOnlyPacket>(xml)); InitOnlyBase.Created.ShouldBe(before);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<InitOnlyPacket>("<initial xmlns='urn:i'><unknown/></initial>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<InitOnlyPacket>(Wire, new XmlSerializerOptions { MaxCharactersInDocument = 10 }));
        var converter = new InitConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<InitOnlyPacket>("<initial xmlns='urn:i'><label xmlns='urn:l'>a</label><label xmlns='urn:l'>b</label></initial>", options)); converter.Reads.ShouldBe(1); converter.Failure = new ApplicationException("converter"); ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize<InitOnlyPacket>(Wire, options)).ShouldBeSameAs(converter.Failure); InitOnlyBase.Created.ShouldBe(before);
        using var stream = new InitFaultStream(); ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => S.Deserialize<InitOnlyPacket>(stream)).ShouldBeSameAs(stream.Failure); stream.Disposed.ShouldBeFalse(); InitOnlyBase.Created.ShouldBe(before);
    }
    [Test]
    public void Initializer_fault_is_inside_creation_before_hooks_and_remaining_setters_without_rollback_or_exception_retargeting()
    {
        const string bad = "<initial xmlns='urn:i' a='2'><label xmlns='urn:l'>fail</label></initial>";
        var wrapped = ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => S.Deserialize<InitOnlyPacket>(bad)); wrapped.InnerException.ShouldBeSameAs(InitOnlyPacket.InitFailure); var last = InitOnlyBase.Last.ShouldBeOfType<InitOnlyPacket>(); last.Alpha.ShouldBeFalse(); last.Zeta.ShouldBe(99); last.Amount.ShouldBe(99); NUnit.Framework.Assert.That(last.Trace, Is.EqualTo(new[] { "base:7", "ctor:arg", "alpha", "label" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); last.Disposed.ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize<InitOnlyPacket>(bad, new(), Info(Direct))).ShouldBeSameAs(InitOnlyPacket.InitFailure);
        ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize<InitOnlyPacket>("<initial xmlns='urn:i' id='-1'/>")).ShouldBeSameAs(InitOnlyPacket.CtorFailure);
        ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize<InitOnlyPacket>("<initial xmlns='urn:i' id='-2' a='2'/>")).ShouldBeSameAs(InitOnlyPacket.BeforeFailure); last = InitOnlyBase.Last.ShouldBeOfType<InitOnlyPacket>(); last.Zeta.ShouldBe(0); last.Trace.Contains("amount", StringComparer.Ordinal).ShouldBeFalse(); last.Trace.Contains("after", StringComparer.Ordinal).ShouldBeFalse();
        wrapped = ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => S.Deserialize<InitOnlyPacket>("<initial xmlns='urn:i' a='-5'/>")); wrapped.InnerException.ShouldBeSameAs(InitOnlyPacket.AmountFailure); InitOnlyBase.Last!.Trace.Contains("after", StringComparer.Ordinal).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize<InitOnlyPacket>("<initial xmlns='urn:i' id='-3' a='2'/>")).ShouldBeSameAs(InitOnlyPacket.AfterFailure); InitOnlyBase.Last.ShouldBeOfType<InitOnlyPacket>().Amount.ShouldBe(2);
    }
    [Test]
    public void Creator_arrays_can_escape_success_and_failure_and_cached_concurrent_reads_have_independent_state()
    {
        var arrays = new ConcurrentBag<object?[]>(); var info = Info(a => { arrays.Add(a); return Direct(a); }); var options = new XmlSerializerOptions(); options.MakeReadOnly();
        Parallel.For(0, 16, _ => Value(S.Deserialize<InitOnlyPacket>(Wire, options, info))); arrays.Count.ShouldBe(16); arrays.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(16); arrays.ShouldAllMatch(a => a.ShouldBe(new object?[] { "N", 3, false, "A&B", 4 }));
        object?[]? retained = null; var failure = Info(a => { retained = a; return Direct(a); }); ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize<InitOnlyPacket>("<initial xmlns='urn:i'><label xmlns='urn:l'>fail</label></initial>", new(), failure)).ShouldBeSameAs(InitOnlyPacket.InitFailure); retained.ShouldBe(new object?[] { "arg", 7, false, "fail", 0 });
        var cached = new XmlSerializerOptions(); cached.MakeReadOnly(); var definition = cached.GetTypeInfo(typeof(InitOnlyPacket)); var values = new ConcurrentBag<InitOnlyPacket>(); Parallel.For(0, 16, _ => { var p = S.Deserialize<InitOnlyPacket>(Wire, cached)!; Value(p); values.Add(p); cached.GetTypeInfo(typeof(InitOnlyPacket)).ShouldBeSameAs(definition); }); values.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(16); values.Select(p => p.Trace).Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(16);
    }
    [Test]
    public void Init_extension_rejects_invalid_shapes_while_admitting_collection_generic_and_nested_contracts()
    {
        foreach (var t in new[] { typeof(InitOnlyZeroPrivate), typeof(InitOnlyMarkedZero), typeof(InitOnlyPrivateRejected), typeof(InitOnlyCSharpRequired), typeof(RemainingReadonly) }) ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<" + t.Name + "/>", t));
        var rc = S.Deserialize<RemainingCollection>("<RemainingCollection><Id>4</Id><Extra><Item>1</Item><Item>2</Item></Extra></RemainingCollection>")!;
        rc.Id.ShouldBe(4); rc.Extra.ShouldBe(new[] { 1, 2 });
        S.Deserialize<InheritedGenericRejected>("<InheritedGenericRejected><Value>5</Value></InheritedGenericRejected>")!.Value.ShouldBe(5);
        int before = InitOnlyBase.Created;
        var parent = S.Deserialize<InitOnlyParent>("<InitOnlyParent><Child/></InitOnlyParent>")!;
        InitOnlyBase.Created.ShouldBe(before + 1); parent.Child.ShouldNotBeNull(); parent.Child.Id.ShouldBe(7);
        var manual = new XmlTypeInfo<InitOnlyZero>("manual", () => new() { Value = 9 }, []); S.Deserialize<InitOnlyZero>("<manual/>", new(), manual)!.Value.ShouldBe(9);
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
