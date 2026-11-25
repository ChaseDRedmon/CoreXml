using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class ZeroPrefixInitTests
{
    internal const string Wire = "<zero ordinary='2'><z xmlns='urn:z'>4</z><wire_event>A&amp;B</wire_event><Alpha>false</Alpha><Tail>3</Tail></zero>";

    internal static XmlTypeInfo<T> Typed<T>(XmlTypeInfo p, Func<object?[], T>? creator = null) => new(
        p.RootName.Name, null, p.Properties, p.RootName.Namespace, p.OnSerializing, p.OnSerialized,
        p.OnDeserializing, p.OnDeserialized, p.UnmappedMemberHandling,
        creator ?? (a => (T)p.CreateObjectWithArgs!(a)), p.ConstructorParameters,
        p.ConstructorParameterDefaults, p.RequiredConstructorParameters);

    internal static void Metadata(XmlTypeInfo info)
    {
        Assert.Null(info.CreateObject); Assert.NotNull(info.CreateObjectWithArgs);
        Assert.Equal(new[] { "Alpha", "z", "wire_event" }, info.ConstructorParameters.Select(p => p.Name));
        Assert.Equal(new object?[] { false, 0, null }, info.ConstructorParameterDefaults);
        Assert.Empty(info.RequiredConstructorParameters);
        Assert.All(info.ConstructorParameters, p => { Assert.Contains(info.Properties, q => ReferenceEquals(p, q)); Assert.Null(p.Set); });
        Assert.Equal(2, info.Properties.Count(p => p.Set is not null));
        Assert.Throws<NotSupportedException>(() => ((IList<XmlPropertyInfo>)info.ConstructorParameters)[0] = info.Properties[0]);
        Assert.Throws<NotSupportedException>(() => ((IList<object?>)info.ConstructorParameterDefaults)[0] = true);
    }

    internal static void Packet(ZeroInitPacket p)
    {
        Assert.False(p.Alpha); Assert.Equal(4, p.Zeta); Assert.Equal("A&B", p.@event);
        Assert.Equal(2, p.Ordinary); Assert.Equal(3, p.Tail);
        Assert.Equal(new[] { "ctor", "Alpha", "Zeta", "event", "before", "ordinary", "tail", "after" }, p.Trace);
    }

    [Fact]
    public void Unmarked_public_zero_selection_and_bounded_init_admission_preserve_legacy_plans()
    {
        Assert.Equal(5, S.Deserialize<InitOnlyZero>("<InitOnlyZero><Value>5</Value></InitOnlyZero>")!.Value);
        Assert.Equal(0, S.Deserialize<InitOnlyZero>("<InitOnlyZero/>")!.Value);
        Assert.Equal(0, S.Deserialize<ZeroInitOverloads>("<ZeroInitOverloads/>")!.Value);
        Assert.Equal(7, S.Deserialize<ZeroInitMarkedArgument>("<ZeroInitMarkedArgument/>")!.Value);
        Assert.Equal(8, S.Deserialize<ZeroInitMarkedArgument>("<ZeroInitMarkedArgument><Value>8</Value></ZeroInitMarkedArgument>")!.Value);
        foreach (Type t in new[] { typeof(InitOnlyMarkedZero), typeof(InitOnlyZeroPrivate), typeof(ZeroInitGetOnly),
            typeof(ZeroInitPrivateSet), typeof(ZeroInitCollection), typeof(ZeroInitDerived), typeof(ZeroInitGeneric<int>),
            typeof(Nested), typeof(ZeroInitRequired), typeof(ZeroInitRequiredField), typeof(ZeroInitByRef), typeof(ZeroInitHidden), typeof(ZeroInitAbstract) })
            Assert.Throws<NotSupportedException>(() => new XmlSerializerOptions().GetTypeInfo(t));
        var legacy = new XmlSerializerOptions().GetTypeInfo(typeof(ZeroInitLegacy));
        Assert.NotNull(legacy.CreateObject); Assert.Null(legacy.CreateObjectWithArgs); Assert.Empty(legacy.ConstructorParameters);
        var old = S.Deserialize<ZeroInitLegacy>("<ZeroInitLegacy><Value>3</Value></ZeroInitLegacy>")!;
        Assert.Equal(new[] { "ctor", "before", "set", "after" }, old.Trace); Assert.Equal(3, old.Value);
        Assert.Equal(99, S.Deserialize<ZeroInitLegacy>("<ZeroInitLegacy/>")!.Value);
    }

    [Fact]
    public void Zero_real_prefix_metadata_defaults_and_lifecycle_use_existing_creator()
    {
        var source = new XmlSerializerOptions().GetTypeInfo(typeof(ZeroInitPacket)); Metadata(source);
        var info = Typed<ZeroInitPacket>(source); var options = new XmlSerializerOptions(); var context = new DefinitionContext(options, info);
        DirectionalIgnoreTests.AssertReadRoutes<ZeroInitPacket>(Wire, options, info, context, Packet);
        var empty = S.Deserialize<ZeroInitPacket>("<zero/>")!;
        Assert.False(empty.Alpha); Assert.Equal(0, empty.Zeta); Assert.Null(empty.@event); Assert.Equal(111, empty.Ordinary); Assert.Equal(99, empty.Tail);
        Assert.Equal(new[] { "ctor", "Alpha", "Zeta", "event", "before", "after" }, empty.Trace);
        Assert.Equal("", S.Deserialize<ZeroInitText>("<ZeroInitText/>")!.Value);
        var zero = S.Deserialize<ZeroInitDefaults>("<ZeroInitDefaults/>")!;
        Assert.Equal(default, zero.Kind); Assert.Null(zero.Optional); Assert.Equal(0m, zero.Money);
        Assert.Equal(0, BitConverter.DoubleToInt64Bits(zero.Number)); Assert.Equal(default, zero.Memory);
        Assert.Null(zero.Bytes); Assert.Equal(Guid.Empty, zero.Id); Assert.Null(zero.Version);
        Assert.Equal("", S.Deserialize<ZeroInitPacket>("<zero><wire_event/></zero>")!.@event);
        Assert.Null(S.Deserialize<ZeroInitPacket>("<zero><wire_event xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></zero>")!.@event);
        var xml = System.Xml.Linq.XElement.Parse(S.Serialize(empty));
        Assert.Equal(new[] { "z", "Alpha", "wire_event", "Tail" }, xml.Elements().Select(e => e.Name.LocalName));
    }

    [Fact]
    public void Required_nullable_and_directional_ignore_respect_actual_options_before_activation()
    {
        using var scope = new ZeroInitObservation();
        Assert.Throws<XmlException>(() => S.Deserialize<ZeroInitRequiredXml>("<ZeroInitRequiredXml/>")); Assert.Equal(0, scope.Constructors);
        Assert.Null(S.Deserialize<ZeroInitRequiredXml>("<ZeroInitRequiredXml><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></ZeroInitRequiredXml>")!.Value);
        Assert.Equal(1, scope.Constructors);
        Assert.Null(S.Deserialize<ZeroInitNonNullable>("<ZeroInitNonNullable/>", new XmlSerializerOptions { RespectNullableAnnotations = true })!.Value);
        Assert.Throws<XmlException>(() => S.Deserialize<ZeroInitNonNullable>("<ZeroInitNonNullable><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></ZeroInitNonNullable>", new XmlSerializerOptions { RespectNullableAnnotations = true }));
        Assert.Null(S.Deserialize<ZeroInitNonNullable>("<ZeroInitNonNullable><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></ZeroInitNonNullable>", new XmlSerializerOptions { RespectNullableAnnotations = false })!.Value);
        Assert.Equal(0, S.Deserialize<InitOnlyZero>("<InitOnlyZero/>", new XmlSerializerOptions { RespectRequiredConstructorParameters = true })!.Value);
        foreach (Type t in new[] { typeof(ZeroInitReadIgnored), typeof(ZeroInitReadIgnoredSecond) })
            Assert.Throws<NotSupportedException>(() => new XmlSerializerOptions().GetTypeInfo(t));
        var writeIgnored = S.Deserialize<ZeroInitWriteIgnored>("<ZeroInitWriteIgnored><Value>5</Value></ZeroInitWriteIgnored>")!;
        Assert.Equal(5, writeIgnored.Value); Assert.Equal("<ZeroInitWriteIgnored />", S.Serialize(writeIgnored));
        int before = scope.Constructors;
        foreach (string bad in new[] { "<!DOCTYPE zero><zero/>", "<zero><Alpha>true</Alpha><Alpha>false</Alpha></zero>", "<zero><wire_event>unfinished", "<zero><Alpha><x/></Alpha></zero>" })
            Assert.Throws<XmlException>(() => S.Deserialize<ZeroInitPacket>(bad));
        Assert.Throws<XmlException>(() => S.Deserialize<ZeroInitPacket>("<zero><unknown/></zero>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        Assert.Throws<XmlException>(() => S.Deserialize<ZeroInitPacket>(Wire, new XmlSerializerOptions { MaxCharactersInDocument = 10 }));
        Assert.Throws<XmlException>(() => S.Deserialize<ZeroInitPacket>("<zero><x><y/></x></zero>", new XmlSerializerOptions { MaxDepth = 1 }));
        Assert.Equal(before, scope.Constructors);
        Assert.Equal(0, S.Deserialize<ZeroInitPacket>("<zero><z>9</z></zero>")!.Zeta); // wrong namespace is unknown, not a slot occurrence
        Assert.True(S.Deserialize<ZeroInitPacket>("<zero><alpha>true</alpha></zero>", new XmlSerializerOptions { PropertyNameCaseInsensitive = true })!.Alpha);
        var definition = new XmlSerializerOptions().GetTypeInfo(typeof(ZeroInitPacket));
        var actual = new XmlSerializerOptions { WriteIndented = true, IndentCharacter = '\t', IndentSize = 1, NewLine = "\r\n" };
        string formatted = S.Serialize(new ZeroInitPacket(), actual, definition);
        Assert.Contains("\r\n\t", formatted); Assert.DoesNotContain("\r\n", S.Serialize(new ZeroInitPacket(), new XmlSerializerOptions(), definition));
    }

    [Fact]
    public void Constructor_initializer_callback_and_setter_faults_retain_prior_effects()
    {
        foreach (string phase in new[] { "ctor", "Alpha", "Zeta", "event", "before", "ordinary", "tail", "after" })
        {
            using var scope = new ZeroInitObservation(phase);
            Exception error = Assert.ThrowsAny<Exception>(() => S.Deserialize<ZeroInitPacket>(Wire));
            if (phase is "Alpha" or "Zeta" or "event" or "ordinary" or "tail") Assert.Same(scope.Failure, Assert.IsType<TargetInvocationException>(error).InnerException);
            else Assert.Same(scope.Failure, error);
            var p = Assert.IsType<ZeroInitPacket>(scope.Last); Assert.Equal(1, scope.Constructors); Assert.False(p.Disposed);
            string[] all = ["ctor", "Alpha", "Zeta", "event", "before", "ordinary", "tail", "after"];
            Assert.Equal(all.Take(Array.IndexOf(all, phase) + 1), p.Trace);
            Assert.Equal(phase is "tail" or "after" ? 2 : phase == "ordinary" ? 111 : 99, p.Ordinary);
            if (phase == "Zeta") { Assert.False(p.Alpha); Assert.Equal(99, p.Zeta); }
            if (phase == "after") Assert.Equal(3, p.Tail);
        }
    }

    [Fact]
    public void Explicit_metadata_nil_nested_boundaries_and_owned_arguments_remain_authoritative()
    {
        var source = new XmlSerializerOptions().GetTypeInfo(typeof(ZeroInitPacket));
        var arrays = new ConcurrentBag<object?[]>(); var values = new ConcurrentBag<ZeroInitPacket>();
        var info = Typed(source, a => { arrays.Add(a); return (ZeroInitPacket)source.CreateObjectWithArgs!(a); });
        var options = new XmlSerializerOptions(); options.MakeReadOnly();
        Parallel.For(0, 16, _ => { var p = S.Deserialize(Wire, options, info)!; Packet(p); values.Add(p); });
        Assert.Equal(16, arrays.Count); Assert.Equal(16, arrays.Distinct(ReferenceEqualityComparer.Instance).Count());
        Assert.All(arrays, a => Assert.Equal(new object?[] { false, 4, "A&B" }, a));
        Assert.Equal(16, values.Distinct(ReferenceEqualityComparer.Instance).Count());
        Assert.Equal(16, values.Select(p => p.Trace).Distinct(ReferenceEqualityComparer.Instance).Count());
        using var scope = new ZeroInitObservation("event"); object?[]? escaped = null;
        var failing = Typed(source, a => { escaped = a; return (ZeroInitPacket)source.CreateObjectWithArgs!(a); });
        Assert.Same(scope.Failure, Assert.Throws<TargetInvocationException>(() => S.Deserialize(Wire, new XmlSerializerOptions(), failing)).InnerException);
        Assert.Equal(new object?[] { false, 4, "A&B" }, escaped); Assert.All(arrays, a => Assert.NotSame(a, escaped));
        scope.Phase = null; Packet(S.Deserialize(Wire, new XmlSerializerOptions(), info)!); Assert.Equal(new object?[] { false, 4, "A&B" }, escaped);
        int before = scope.Constructors;
        Assert.Null(S.Deserialize<ZeroInitPacket>("<zero xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>", new(), info)); Assert.Equal(before, scope.Constructors);
        Assert.Throws<NotSupportedException>(() => S.Deserialize<ZeroInitParent>("<ZeroInitParent><Child/></ZeroInitParent>")); Assert.Equal(before, scope.Constructors);
        var manual = new XmlTypeInfo<InitOnlyMarkedZero>("manual", () => new() { Value = 9 }, []);
        Assert.Equal(9, S.Deserialize("<manual/>", new XmlSerializerOptions(), manual)!.Value);
        var replacement = new XmlTypeInfo<ZeroInitPacket>("replacement", () => new() { Zeta = 8 }, []);
        Assert.Equal(8, S.Deserialize("<replacement/>", new XmlSerializerOptions(), replacement)!.Zeta);
        var converted = new XmlSerializerOptions(); var converter = new PacketConverter(); converted.Converters.Add(converter);
        Assert.Same(converter.Value, S.Deserialize<ZeroInitPacket>("<ZeroInitPacket><opaque/></ZeroInitPacket>", converted)); Assert.Equal(1, converter.Reads);
        Assert.Throws<ArgumentException>(() => new XmlTypeInfo<InitOnlyZero>("empty", null, [], "", null, null, null, null, null, _ => new(), [], []));
    }

    public sealed class Nested { public int Value { get; init; } }
    private sealed class DefinitionContext(XmlSerializerOptions options, XmlTypeInfo info) : XmlSerializerContext(options)
    { public override XmlTypeInfo? GetTypeInfo(Type type) => type == info.Type ? info : null; }
    private sealed class PacketConverter : XmlConverter<ZeroInitPacket>
    {
        internal readonly ZeroInitPacket Value = new(); internal int Reads;
        public override ZeroInitPacket Read(XmlReader r, XmlSerializerOptions o) { Reads++; r.Skip(); return Value; }
        public override void Write(XmlWriter w, ZeroInitPacket v, XmlSerializerOptions o) => throw new NotSupportedException();
    }
}

internal sealed class ZeroInitObservation : IDisposable
{
    private static readonly AsyncLocal<ZeroInitObservation?> Current = new();
    private readonly ZeroInitObservation? previous = Current.Value;
    internal string? Phase; internal readonly ApplicationException Failure = new("zero-init fault");
    internal int Constructors; internal ZeroInitPacket? Last;
    internal ZeroInitObservation(string? phase = null) { Phase = phase; Current.Value = this; }
    internal static void Constructed(ZeroInitPacket? p = null) { if (Current.Value is { } c) { c.Constructors++; c.Last = p; } }
    internal static void Hit(string phase) { if (Current.Value is { } c && c.Phase == phase) throw c.Failure; }
    public void Dispose() => Current.Value = previous;
}

[XmlRoot("zero")]
public sealed class ZeroInitPacket : IXmlOnDeserializing, IXmlOnDeserialized, IDisposable
{
    private bool alpha = true; private int zeta = 99, ordinary = 99, tail = 99; private string? text = "seed";
    public ZeroInitPacket() { ZeroInitObservation.Constructed(this); Trace.Add("ctor"); ZeroInitObservation.Hit("ctor"); }
    [XmlIgnore] public List<string> Trace { get; } = [];
    [XmlIgnore] public bool Disposed { get; private set; }
    [XmlElement("z", Namespace = "urn:z"), XmlPropertyOrder(-20)] public int Zeta { get => zeta; init { Trace.Add("Zeta"); ZeroInitObservation.Hit("Zeta"); zeta = value; } }
    [XmlPropertyOrder(-10)] public bool Alpha { get => alpha; init { Trace.Add("Alpha"); ZeroInitObservation.Hit("Alpha"); alpha = value; } }
    [XmlElement("wire_event")] public string? @event { get => text; init { Trace.Add("event"); ZeroInitObservation.Hit("event"); text = value; } }
    [XmlAttribute("ordinary")] public int Ordinary { get => ordinary; set { Trace.Add("ordinary"); ZeroInitObservation.Hit("ordinary"); ordinary = value; } }
    public int Tail { get => tail; set { Trace.Add("tail"); ZeroInitObservation.Hit("tail"); tail = value; } }
    public void OnDeserializing() { Trace.Add("before"); ZeroInitObservation.Hit("before"); ordinary = 111; }
    public void OnDeserialized() { Trace.Add("after"); ZeroInitObservation.Hit("after"); }
    public void Dispose() => Disposed = true;
}
public sealed class ZeroInitOverloads { public ZeroInitOverloads() { } public ZeroInitOverloads(int value) => throw new Exception("unselected"); public int Value { get; init; } = 99; }
public sealed class ZeroInitMarkedArgument { public ZeroInitMarkedArgument() => throw new Exception("unselected"); [XmlConstructor] public ZeroInitMarkedArgument(int value = 7) => Value = value; public int Value { get; init; } }
public sealed class ZeroInitLegacy : IXmlOnDeserializing, IXmlOnDeserialized
{
    private int value = 23; public ZeroInitLegacy() => Trace.Add("ctor"); [XmlIgnore] public List<string> Trace { get; } = [];
    public int Value { get => value; set { Trace.Add("set"); this.value = value; } }
    public void OnDeserializing() { Trace.Add("before"); value = 99; } public void OnDeserialized() => Trace.Add("after");
}
public sealed class ZeroInitGetOnly { public int Value { get; init; } public int Extra => 1; }
public sealed class ZeroInitPrivateSet { public int Value { get; init; } public int Extra { get; private set; } }
public sealed class ZeroInitCollection { public int Value { get; init; } public List<int> Extra { get; set; } = []; }
public class ZeroInitBase;
public sealed class ZeroInitDerived : ZeroInitBase { public int Value { get; init; } }
public sealed class ZeroInitGeneric<T> { public int Value { get; init; } }
public sealed class ZeroInitRequired { [SetsRequiredMembers] public ZeroInitRequired() { } public required int Value { get; init; } }
public sealed class ZeroInitRequiredField { [SetsRequiredMembers] public ZeroInitRequiredField() { } public required int Field; public int Value { get; init; } }
public sealed class ZeroInitByRef { private int value; public ref int Extra => ref value; public int Value { get; init; } }
internal sealed class ZeroInitHidden { public int Value { get; init; } }
public abstract class ZeroInitAbstract { public int Value { get; init; } }
public sealed class ZeroInitRequiredXml { public ZeroInitRequiredXml() => ZeroInitObservation.Constructed(); [XmlRequired] public string? Value { get; init; } = "seed"; }
public sealed class ZeroInitNonNullable { public string Value { get; init; } = "seed"; }
public sealed class ZeroInitReadIgnored { [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)] public int Value { get; init; } }
public sealed class ZeroInitReadIgnoredSecond { public int Alpha { get; init; } [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)] public int Zeta { get; init; } }
public sealed class ZeroInitWriteIgnored { [XmlIgnore(Condition = XmlIgnoreCondition.WhenWriting)] public int Value { get; init; } }
public sealed class ZeroInitText { [XmlText] public string Value { get; init; } = "seed"; }
public sealed class ZeroInitParent { public ZeroInitPacket? Child { get; set; } }
public sealed class ZeroInitDefaults
{
    public InitOnlyKind Kind { get; init; } = InitOnlyKind.One; public InitOnlyKind? Optional { get; init; } = InitOnlyKind.One;
    public decimal Money { get; init; } = 1; public double Number { get; init; } = 1; public Memory<byte> Memory { get; init; } = new byte[] { 1 };
    public byte[]? Bytes { get; init; } = [1]; public Guid Id { get; init; } = new("11111111-1111-1111-1111-111111111111"); public Version? Version { get; init; } = new(1, 2);
}
