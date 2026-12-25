using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using Xunit;
using S = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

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
        Assert.Equal(new[] { "Alpha", "z", "wire_event" }, info.ConstructorParameters.Select(p => p.Name), StringComparer.Ordinal);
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
        Assert.Equal(new[] { "ctor", "Alpha", "Zeta", "event", "before", "ordinary", "tail", "after" }, p.Trace, StringComparer.Ordinal);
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
            typeof(ZeroInitPrivateSet), typeof(ZeroInitRequired), typeof(ZeroInitRequiredField), typeof(ZeroInitByRef), typeof(ZeroInitHidden), typeof(ZeroInitAbstract) })
            Assert.Throws<NotSupportedException>(() => new XmlSerializerOptions().GetTypeInfo(t));
        Assert.Equal(new[] { 1, 2 }, S.Deserialize<ZeroInitCollection>("<ZeroInitCollection><Value>3</Value><Extra><Item>1</Item><Item>2</Item></Extra></ZeroInitCollection>")!.Extra);
        Assert.Equal(4, S.Deserialize<ZeroInitDerivedGeneric>("<ZeroInitDerivedGeneric><Value>4</Value></ZeroInitDerivedGeneric>")!.Value);
        Assert.Equal(5, S.Deserialize<ZeroInitGeneric<int>>("<ZeroInitGeneric_x0060_1><Value>5</Value></ZeroInitGeneric_x0060_1>")!.Value);
        Assert.Equal(6, S.Deserialize<Nested>("<Nested><Value>6</Value></Nested>")!.Value);
        var legacy = new XmlSerializerOptions().GetTypeInfo(typeof(ZeroInitLegacy));
        Assert.NotNull(legacy.CreateObject); Assert.Null(legacy.CreateObjectWithArgs); Assert.Empty(legacy.ConstructorParameters);
        var old = S.Deserialize<ZeroInitLegacy>("<ZeroInitLegacy><Value>3</Value></ZeroInitLegacy>")!;
        Assert.Equal(new[] { "ctor", "before", "set", "after" }, old.Trace, StringComparer.Ordinal); Assert.Equal(3, old.Value);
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
        Assert.Equal(new[] { "ctor", "Alpha", "Zeta", "event", "before", "after" }, empty.Trace, StringComparer.Ordinal);
        Assert.Equal("", S.Deserialize<ZeroInitText>("<ZeroInitText/>")!.Value);
        var zero = S.Deserialize<ZeroInitDefaults>("<ZeroInitDefaults/>")!;
        Assert.Equal(default, zero.Kind); Assert.Null(zero.Optional); Assert.Equal(0m, zero.Money);
        Assert.Equal(0, BitConverter.DoubleToInt64Bits(zero.Number)); Assert.Equal(default, zero.Memory);
        Assert.Null(zero.Bytes); Assert.Equal(Guid.Empty, zero.Id); Assert.Null(zero.Version);
        Assert.Equal("", S.Deserialize<ZeroInitPacket>("<zero><wire_event/></zero>")!.@event);
        Assert.Null(S.Deserialize<ZeroInitPacket>("<zero><wire_event xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></zero>")!.@event);
        var xml = System.Xml.Linq.XElement.Parse(S.Serialize(empty));
        Assert.Equal(new[] { "z", "Alpha", "wire_event", "Tail" }, xml.Elements().Select(e => e.Name.LocalName), StringComparer.Ordinal);
    }

    [Fact]
    public void Required_nullable_and_directional_ignore_respect_actual_options_before_activation()
    {
        using var scope = new ZeroInitObservation();
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ZeroInitRequiredXml>("<ZeroInitRequiredXml/>")); Assert.Equal(0, scope.Constructors);
        Assert.Null(S.Deserialize<ZeroInitRequiredXml>("<ZeroInitRequiredXml><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></ZeroInitRequiredXml>")!.Value);
        Assert.Equal(1, scope.Constructors);
        Assert.Null(S.Deserialize<ZeroInitNonNullable>("<ZeroInitNonNullable/>", new XmlSerializerOptions { RespectNullableAnnotations = true })!.Value);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ZeroInitNonNullable>("<ZeroInitNonNullable><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></ZeroInitNonNullable>", new XmlSerializerOptions { RespectNullableAnnotations = true }));
        Assert.Null(S.Deserialize<ZeroInitNonNullable>("<ZeroInitNonNullable><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></ZeroInitNonNullable>", new XmlSerializerOptions { RespectNullableAnnotations = false })!.Value);
        Assert.Equal(0, S.Deserialize<InitOnlyZero>("<InitOnlyZero/>", new XmlSerializerOptions { RespectRequiredConstructorParameters = true })!.Value);
        foreach (Type t in new[] { typeof(ZeroInitReadIgnored), typeof(ZeroInitReadIgnoredSecond) })
            Assert.Throws<NotSupportedException>(() => new XmlSerializerOptions().GetTypeInfo(t));
        var writeIgnored = S.Deserialize<ZeroInitWriteIgnored>("<ZeroInitWriteIgnored><Value>5</Value></ZeroInitWriteIgnored>")!;
        Assert.Equal(5, writeIgnored.Value); Assert.Equal("<ZeroInitWriteIgnored />", S.Serialize(writeIgnored));
        int before = scope.Constructors;
        foreach (string bad in new[] { "<!DOCTYPE zero><zero/>", "<zero><Alpha>true</Alpha><Alpha>false</Alpha></zero>", "<zero><wire_event>unfinished", "<zero><Alpha><x/></Alpha></zero>" })
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<ZeroInitPacket>(bad));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ZeroInitPacket>("<zero><unknown/></zero>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ZeroInitPacket>(Wire, new XmlSerializerOptions { MaxCharactersInDocument = 10 }));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ZeroInitPacket>("<zero><x><y/></x></zero>", new XmlSerializerOptions { MaxDepth = 1 }));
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
            Assert.Equal(all.Take(Array.IndexOf(all, phase) + 1), p.Trace, StringComparer.Ordinal);
            Assert.Equal(phase is "tail" or "after" ? 2 : string.Equals(phase, "ordinary", StringComparison.Ordinal) ? 111 : 99, p.Ordinary);
            if (string.Equals(phase, "Zeta", StringComparison.Ordinal)) { Assert.False(p.Alpha); Assert.Equal(99, p.Zeta); }
            if (string.Equals(phase, "after", StringComparison.Ordinal)) Assert.Equal(3, p.Tail);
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
        var nestedParent = S.Deserialize<ZeroInitParent>("<ZeroInitParent><Child/></ZeroInitParent>")!; Assert.NotNull(nestedParent.Child); Assert.Equal(before + 1, scope.Constructors);
        var manual = new XmlTypeInfo<InitOnlyMarkedZero>("manual", () => new() { Value = 9 }, []);
        Assert.Equal(9, S.Deserialize("<manual/>", new XmlSerializerOptions(), manual)!.Value);
        var replacement = new XmlTypeInfo<ZeroInitPacket>("replacement", () => new() { Zeta = 8 }, []);
        Assert.Equal(8, S.Deserialize("<replacement/>", new XmlSerializerOptions(), replacement)!.Zeta);
        var converted = new XmlSerializerOptions(); var converter = new PacketConverter(); converted.Converters.Add(converter);
        Assert.Same(converter.Value, S.Deserialize<ZeroInitPacket>("<ZeroInitPacket><opaque/></ZeroInitPacket>", converted)); Assert.Equal(1, converter.Reads);
        Assert.Throws<ArgumentException>(() => new XmlTypeInfo<InitOnlyZero>("empty", null, [], "", null, null, null, null, null, _ => new(), [], []));
    }

    [Fact]
    public void Hierarchy_zero_roots_retain_old_model_and_base_only_root_only_and_multilevel_init()
    {
        Assert.Equal(6, S.Deserialize<ZeroInitDerived>("<ZeroInitDerived><Value>6</Value></ZeroInitDerived>")!.Value);
        Assert.Equal(0, S.Deserialize<ZeroInitDerived>("<ZeroInitDerived/>")!.Value);
        Assert.Equal(6, S.Deserialize<ZeroHierarchyBaseOnly>("<ZeroHierarchyBaseOnly><Zeta>6</Zeta></ZeroHierarchyBaseOnly>")!.Zeta);
        Assert.Equal(0, S.Deserialize<ZeroHierarchyBaseOnly>("<ZeroHierarchyBaseOnly/>")!.Zeta);
        Assert.Equal(6, S.Deserialize<ZeroHierarchyRootOnly>("<ZeroHierarchyRootOnly><Value>6</Value></ZeroHierarchyRootOnly>")!.Value);
        Assert.Equal(0, S.Deserialize<ZeroHierarchyRootOnly>("<ZeroHierarchyRootOnly/>")!.Value);
        using var scope = new ZeroHierarchyObservation();
        var source = new XmlSerializerOptions().GetTypeInfo(typeof(ZeroHierarchyPacket));
        Assert.Null(scope.Last); Assert.Null(source.CreateObject); Assert.NotNull(source.CreateObjectWithArgs);
        Assert.Equal(new[] { "a", "z" }, source.ConstructorParameters.Select(p => p.Name), StringComparer.Ordinal);
        Assert.Equal(new object?[] { 0, null }, source.ConstructorParameterDefaults);
        Assert.Empty(source.RequiredConstructorParameters);
        Assert.All(source.ConstructorParameters, p => { Assert.Null(p.Set); Assert.Contains(source.Properties, q => ReferenceEquals(p, q)); });
        Assert.Equal(2, source.Properties.Count(p => p.Set is not null));
        var info = Typed<ZeroHierarchyPacket>(source); var options = new XmlSerializerOptions();
        DirectionalIgnoreTests.AssertReadRoutes<ZeroHierarchyPacket>(ZeroHierarchyWire, options, info, new DefinitionContext(options, info), p =>
        {
            Assert.Equal(4, p.Alpha); Assert.Equal("A&B", p.Zeta); Assert.Equal(2, p.Ordinary); Assert.Equal(3, p.Tail);
            Assert.Equal(new[] { "base:31", "middle", "root", "Alpha", "Zeta", "before", "tail", "ordinary", "after" }, p.Trace, StringComparer.Ordinal);
        });
        var empty = S.Deserialize<ZeroHierarchyPacket>("<ZeroHierarchyPacket/>", new XmlSerializerOptions { RespectRequiredConstructorParameters = true })!;
        Assert.Equal(0, empty.Alpha); Assert.Null(empty.Zeta); Assert.Equal(111, empty.Ordinary); Assert.Equal(99, empty.Tail);
        Assert.Equal(new[] { "base:31", "middle", "root", "Alpha", "Zeta", "before", "after" }, empty.Trace, StringComparer.Ordinal);
        var xml = System.Xml.Linq.XElement.Parse(S.Serialize(empty));
        Assert.Equal(new[] { "z", "a", "Tail", "Ordinary" }, xml.Elements().Select(e => e.Name.LocalName), StringComparer.Ordinal);
    }

    private const string ZeroHierarchyWire = "<ZeroHierarchyPacket><Tail>3</Tail><z xmlns='urn:z'>A&amp;B</z><Ordinary>2</Ordinary><a>4</a></ZeroHierarchyPacket>";

    [Fact]
    public void Hierarchy_gather_failures_precede_activation_and_inherited_occurrence_rules_apply()
    {
        using var scope = new ZeroHierarchyObservation();
        Assert.Throws<FormatException>(() => S.Deserialize<ZeroHierarchyPacket>("<ZeroHierarchyPacket><a>bad</a></ZeroHierarchyPacket>"));
        foreach (string bad in new[] { "<!DOCTYPE ZeroHierarchyPacket><ZeroHierarchyPacket/>",
            "<ZeroHierarchyPacket><a>1</a><a>2</a></ZeroHierarchyPacket>", "<ZeroHierarchyPacket><a><x/></a></ZeroHierarchyPacket>", "<ZeroHierarchyPacket><a>unfinished" })
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<ZeroHierarchyPacket>(bad));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ZeroHierarchyPacket>("<ZeroHierarchyPacket><unknown/></ZeroHierarchyPacket>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        Assert.Null(scope.Last);
        Assert.Null(S.Deserialize<ZeroHierarchyPacket>("<ZeroHierarchyPacket xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>")); Assert.Null(scope.Last);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ZeroHierarchyRequiredLeaf>("<ZeroHierarchyRequiredLeaf/>"));
        Assert.Null(scope.Last);
        Assert.Null(S.Deserialize<ZeroHierarchyRequiredLeaf>("<ZeroHierarchyRequiredLeaf><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></ZeroHierarchyRequiredLeaf>")!.Value);
        Assert.Null(S.Deserialize<ZeroHierarchyNonNullableLeaf>("<ZeroHierarchyNonNullableLeaf/>", new XmlSerializerOptions { RespectNullableAnnotations = true })!.Value);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ZeroHierarchyNonNullableLeaf>("<ZeroHierarchyNonNullableLeaf><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></ZeroHierarchyNonNullableLeaf>", new XmlSerializerOptions { RespectNullableAnnotations = true }));
        Assert.Equal("", S.Deserialize<ZeroHierarchyTextLeaf>("<ZeroHierarchyTextLeaf/>")!.Value);
        Assert.Null(S.Deserialize<ZeroHierarchyPacket>("<ZeroHierarchyPacket><z>wrong namespace</z></ZeroHierarchyPacket>")!.Zeta);
        Assert.Equal(5, S.Deserialize<ZeroHierarchyWriteLeaf>("<ZeroHierarchyWriteLeaf><Value>5</Value></ZeroHierarchyWriteLeaf>")!.Value);
        Assert.Equal("<ZeroHierarchyWriteLeaf />", S.Serialize(new ZeroHierarchyWriteLeaf()));
    }

    [Fact]
    public void Hierarchy_faults_stop_at_exact_phase_without_replay_rollback_or_disposal()
    {
        string[] phases = ["base:31", "middle", "root", "Alpha", "Zeta", "before", "tail", "ordinary", "after"];
        foreach (string phase in phases)
        {
            using var scope = new ZeroHierarchyObservation(phase);
            var error = Assert.ThrowsAny<Exception>(() => S.Deserialize<ZeroHierarchyPacket>(ZeroHierarchyWire));
            if (phase is "Alpha" or "Zeta" or "tail" or "ordinary") Assert.Same(scope.Failure, Assert.IsType<TargetInvocationException>(error).InnerException);
            else Assert.Same(scope.Failure, error);
            var p = Assert.IsType<ZeroHierarchyPacket>(scope.Last); Assert.False(p.Disposed);
            Assert.Equal(phases.Take(Array.IndexOf(phases, phase) + 1), p.Trace, StringComparer.Ordinal);
            Assert.Equal(phase is "Zeta" or "before" or "tail" or "ordinary" or "after" ? 4 : 31, p.Alpha);
            Assert.Equal(string.Equals(phase, "after", StringComparison.Ordinal) ? 2 : string.Equals(phase, "ordinary", StringComparison.Ordinal) ? 111 : string.Equals(phase, "tail", StringComparison.Ordinal) ? 111 : 99, p.Ordinary);
        }
    }

    [Fact]
    public void Hierarchy_typed_defaults_conversions_and_owned_vectors_are_operation_local()
    {
        var empty = S.Deserialize<ZeroHierarchyDefaultsLeaf>("<ZeroHierarchyDefaultsLeaf/>")!;
        Assert.Equal(0m, empty.Money); Assert.Equal(default, empty.When); Assert.Null(empty.Optional);
        Assert.Equal(default, empty.Memory); Assert.Equal(0L, BitConverter.DoubleToInt64Bits(empty.Number));
        var value = S.Deserialize<ZeroHierarchyDefaultsLeaf>("<ZeroHierarchyDefaultsLeaf Optional='One'><Money>12.5</Money><Memory>AQI=</Memory><Number>-2.5</Number><When>2020-01-02T00:00:00</When></ZeroHierarchyDefaultsLeaf>")!;
        Assert.Equal(InitOnlyKind.One, value.Optional); Assert.Equal(12.5m, value.Money); Assert.Equal(new byte[] { 1, 2 }, value.Memory.ToArray());
        Assert.Equal(-2.5, value.Number); Assert.Equal(new DateTime(2020, 1, 2), value.When);
        var source = new XmlSerializerOptions().GetTypeInfo(typeof(ZeroHierarchyPacket));
        var arrays = new ConcurrentBag<object?[]>(); var results = new ConcurrentBag<ZeroHierarchyPacket>();
        var info = Typed(source, a => { arrays.Add(a); return (ZeroHierarchyPacket)source.CreateObjectWithArgs!(a); });
        var options = new XmlSerializerOptions(); options.MakeReadOnly();
        Parallel.For(0, 16, _ => results.Add(S.Deserialize(ZeroHierarchyWire, options, info)!));
        Assert.Equal(16, arrays.Count); Assert.Equal(16, arrays.Distinct(ReferenceEqualityComparer.Instance).Count());
        Assert.All(arrays, a => Assert.Equal(new object?[] { 4, "A&B" }, a));
        Assert.Equal(16, results.Distinct(ReferenceEqualityComparer.Instance).Count());
        Assert.Equal(16, results.Select(p => p.Trace).Distinct(ReferenceEqualityComparer.Instance).Count());
        using var scope = new ZeroHierarchyObservation("Zeta"); object?[]? escaped = null;
        var failing = Typed(source, a => { escaped = a; return (ZeroHierarchyPacket)source.CreateObjectWithArgs!(a); });
        Assert.Same(scope.Failure, Assert.Throws<TargetInvocationException>(() => S.Deserialize(ZeroHierarchyWire, new XmlSerializerOptions(), failing)).InnerException);
        Assert.Equal(new object?[] { 4, "A&B" }, escaped);
        using (new ZeroHierarchyObservation()) S.Deserialize("<ZeroHierarchyPacket/>", new XmlSerializerOptions(), info);
        Assert.Equal(new object?[] { 4, "A&B" }, escaped);
    }

    [Fact]
    public void Hierarchy_exclusions_include_hidden_facts_required_members_and_every_read_ignored_slot()
    {
        foreach (Type type in new[] { typeof(ZeroHierarchyOverride), typeof(ZeroHierarchyPrivateHide),
            typeof(ZeroHierarchyStaticHide), typeof(ZeroHierarchyIgnoredHide), typeof(ZeroHierarchyRequiredPropertyLeaf), typeof(ZeroHierarchyRequiredFieldLeaf),
            typeof(ZeroHierarchyReadLeaf), typeof(ZeroHierarchyReadSecondLeaf), typeof(ZeroHierarchyGetOnlyLeaf), typeof(ZeroHierarchyPrivateInitLeaf),
            typeof(ZeroHierarchyNestedLeaf), typeof(ZeroHierarchyMarkedZero) })
            Assert.Throws<NotSupportedException>(() => new XmlSerializerOptions().GetTypeInfo(type));
        Assert.Equal(32, new XmlSerializerOptions().GetTypeInfo(typeof(ZeroHierarchyLimit32)).Properties.Count);
        Assert.Equal(0, S.Deserialize<ZeroHierarchyLimit32>("<ZeroHierarchyLimit32/>")!.P00);
        Assert.Throws<NotSupportedException>(() => new XmlSerializerOptions().GetTypeInfo(typeof(ZeroHierarchyLimit33)));
        Assert.Equal(7, S.Deserialize<ZeroHierarchyMarkedArgument>("<ZeroHierarchyMarkedArgument/>")!.Value);
        Assert.Equal(new[] { 8 }, S.Deserialize<ZeroHierarchyCollectionLeaf>("<ZeroHierarchyCollectionLeaf><Zeta>2</Zeta><Extra><Item>8</Item></Extra></ZeroHierarchyCollectionLeaf>")!.Extra);
        var hierParent = S.Deserialize<ZeroHierarchyParent>("<ZeroHierarchyParent><Child/></ZeroHierarchyParent>")!;
        Assert.NotNull(hierParent.Child); Assert.Equal(0, hierParent.Child.Alpha);
    }

    public sealed class Nested { public int Value { get; init; } }
    private sealed class DefinitionContext(XmlSerializerOptions options, XmlTypeInfo info) : XmlSerializerContext(options)
    { public override XmlTypeInfo? GetTypeInfo(Type type) => type == info.Type ? info : null; }
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "Test converter deliberately exposes ZeroInitPacket to assert disposal behavior.")]
    private sealed class PacketConverter : XmlConverter<ZeroInitPacket>
    {
        internal readonly ZeroInitPacket Value = new(); internal int Reads;
        public override ZeroInitPacket Read(global::CoreXml.CoreXmlReader r, XmlSerializerOptions o) { Reads++; r.Skip(); return Value; }
        public override void Write(global::CoreXml.CoreXmlWriter w, ZeroInitPacket v, XmlSerializerOptions o) => throw new NotSupportedException();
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
    internal static void Hit(string phase) { if (Current.Value is { } c && string.Equals(c.Phase, phase, StringComparison.Ordinal)) throw c.Failure; }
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
    public void Dispose() { Disposed = true; GC.SuppressFinalize(this); }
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
public sealed class ZeroInitDerivedGeneric : InheritedGenericBase<int> { public int Value { get; init; } }

internal sealed class ZeroHierarchyObservation : IDisposable
{
    private static readonly AsyncLocal<ZeroHierarchyObservation?> Current = new();
    private readonly ZeroHierarchyObservation? previous = Current.Value;
    internal readonly string? Phase; internal readonly ApplicationException Failure = new("hierarchy fault");
    internal ZeroHierarchyBase? Last;
    internal ZeroHierarchyObservation(string? phase = null) { Phase = phase; Current.Value = this; }
    internal static void Hit(ZeroHierarchyBase value, string phase)
    {
        value.Trace.Add(phase);
        if (Current.Value is { } scope) { scope.Last = value; if (string.Equals(scope.Phase, phase, StringComparison.Ordinal)) throw scope.Failure; }
    }
    public void Dispose() => Current.Value = previous;
}
[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)]
public abstract class ZeroHierarchyBase : IXmlOnDeserializing, IXmlOnDeserialized, IDisposable
{
    private string? zeta = "seed"; private int ordinary = 99;
    protected ZeroHierarchyBase(int seed) => ZeroHierarchyObservation.Hit(this, "base:" + seed);
    [XmlIgnore] public List<string> Trace { get; } = [];
    [XmlIgnore] public bool Disposed { get; private set; }
    [XmlElement("z", Namespace = "urn:z"), XmlPropertyOrder(-20)]
    public string? Zeta { get => zeta; init { ZeroHierarchyObservation.Hit(this, "Zeta"); zeta = value; } }
    public int Ordinary { get => ordinary; set { ZeroHierarchyObservation.Hit(this, "ordinary"); ordinary = value; } }
    public void OnDeserializing() { ZeroHierarchyObservation.Hit(this, "before"); ordinary = 111; }
    public void OnDeserialized() => ZeroHierarchyObservation.Hit(this, "after");
    public void Dispose() { Disposed = true; GC.SuppressFinalize(this); }
}
public abstract class ZeroHierarchyMiddle : ZeroHierarchyBase
{
    private int alpha = 31;
    protected ZeroHierarchyMiddle() : base(31) => ZeroHierarchyObservation.Hit(this, "middle");
    [XmlElement("a"), XmlPropertyOrder(-10)] public int Alpha { get => alpha; init { ZeroHierarchyObservation.Hit(this, "Alpha"); alpha = value; } }
}
public sealed class ZeroHierarchyPacket : ZeroHierarchyMiddle
{
    private int tail = 99;
    public ZeroHierarchyPacket() => ZeroHierarchyObservation.Hit(this, "root");
    public ZeroHierarchyPacket(int unused) => throw new Exception("unselected");
    public int Tail { get => tail; set { ZeroHierarchyObservation.Hit(this, "tail"); tail = value; } }
}
public class ZeroHierarchyOnlyBase { public int Zeta { get; init; } = 99; }
public sealed class ZeroHierarchyBaseOnly : ZeroHierarchyOnlyBase;
public sealed class ZeroHierarchyRootOnly : ZeroInitBase { public int Value { get; init; } = 99; }
public class ZeroHierarchyRequiredBase { [XmlRequired] public string? Value { get; init; } = "seed"; }
public sealed class ZeroHierarchyRequiredLeaf : ZeroHierarchyRequiredBase;
public class ZeroHierarchyNonNullableBase { public string Value { get; init; } = "seed"; }
public sealed class ZeroHierarchyNonNullableLeaf : ZeroHierarchyNonNullableBase;
public class ZeroHierarchyTextBase { [XmlText] public string Value { get; init; } = "seed"; }
public sealed class ZeroHierarchyTextLeaf : ZeroHierarchyTextBase;
public class ZeroHierarchyWriteBase { [XmlIgnore(Condition = XmlIgnoreCondition.WhenWriting)] public int Value { get; init; } }
public sealed class ZeroHierarchyWriteLeaf : ZeroHierarchyWriteBase;
public class ZeroHierarchyVirtualBase { public virtual int Value { get; init; } }
public sealed class ZeroHierarchyOverride : ZeroHierarchyVirtualBase { public override int Value { get; init; } }
public sealed class ZeroHierarchyPrivateHide : ZeroHierarchyOnlyBase { private new int Zeta { get; init; } public int Value { get; init; } }
public sealed class ZeroHierarchyStaticHide : ZeroHierarchyOnlyBase { public static new int Zeta { get; set; } public int Value { get; init; } }
public sealed class ZeroHierarchyIgnoredHide : ZeroHierarchyOnlyBase { [XmlIgnore] public new int Zeta { get; init; } public int Value { get; init; } }
public class ZeroHierarchyKeywordBase { public required int Required { get; init; } }
public sealed class ZeroHierarchyRequiredPropertyLeaf : ZeroHierarchyKeywordBase { [SetsRequiredMembers] public ZeroHierarchyRequiredPropertyLeaf() { } public int Value { get; init; } }
public class ZeroHierarchyKeywordFieldBase { public required int Field; }
public sealed class ZeroHierarchyRequiredFieldLeaf : ZeroHierarchyKeywordFieldBase { [SetsRequiredMembers] public ZeroHierarchyRequiredFieldLeaf() { } public int Value { get; init; } }
public class ZeroHierarchyReadBase { [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)] public int Alpha { get; init; } }
public sealed class ZeroHierarchyReadLeaf : ZeroHierarchyReadBase { public int Zeta { get; init; } }
public class ZeroHierarchyReadSecondBase { public int Alpha { get; init; } [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)] public int Zeta { get; init; } }
public sealed class ZeroHierarchyReadSecondLeaf : ZeroHierarchyReadSecondBase;
public sealed class ZeroHierarchyGetOnlyLeaf : ZeroHierarchyOnlyBase { public int Extra => 1; }
public sealed class ZeroHierarchyPrivateInitLeaf : ZeroHierarchyOnlyBase { public int Extra { get; private init; } }
public sealed class ZeroHierarchyCollectionLeaf : ZeroHierarchyOnlyBase { public List<int> Extra { get; set; } = []; }
public sealed class ZeroHierarchyNestedLeaf : InheritedOuter.Base { public ZeroHierarchyNestedLeaf() : base(0) { } public int Value { get; init; } }
public sealed class ZeroHierarchyMarkedZero : ZeroHierarchyOnlyBase { [XmlConstructor] public ZeroHierarchyMarkedZero() { } }
public sealed class ZeroHierarchyMarkedArgument : ZeroInitBase
{
    public ZeroHierarchyMarkedArgument() => throw new Exception("unselected");
    [XmlConstructor] public ZeroHierarchyMarkedArgument(int value = 7) => Value = value;
    public int Value { get; init; }
}
public sealed class ZeroHierarchyParent { public ZeroHierarchyPacket? Child { get; set; } }
public class ZeroHierarchyDefaultsBase
{
    public decimal Money { get; init; } = 99m;
    public DateTime When { get; init; } = new(2020, 1, 1);
    [XmlAttribute("Optional")] public InitOnlyKind? Optional { get; init; } = InitOnlyKind.One;
    public Memory<byte> Memory { get; init; } = new byte[] { 9 };
}
public sealed class ZeroHierarchyDefaultsLeaf : ZeroHierarchyDefaultsBase { public double Number { get; init; } = 99; }
public class ZeroHierarchyLimitBase
{
    public int P00 { get; init; } = 99;
    public int P01 { get; init; } = 99;
    public int P02 { get; init; } = 99;
    public int P03 { get; init; } = 99;
    public int P04 { get; init; } = 99;
    public int P05 { get; init; } = 99;
    public int P06 { get; init; } = 99;
    public int P07 { get; init; } = 99;
    public int P08 { get; init; } = 99;
    public int P09 { get; init; } = 99;
    public int P10 { get; init; } = 99;
    public int P11 { get; init; } = 99;
    public int P12 { get; init; } = 99;
    public int P13 { get; init; } = 99;
    public int P14 { get; init; } = 99;
    public int P15 { get; init; } = 99;
}
public class ZeroHierarchyLimit32 : ZeroHierarchyLimitBase
{
    public int P16 { get; init; } = 99;
    public int P17 { get; init; } = 99;
    public int P18 { get; init; } = 99;
    public int P19 { get; init; } = 99;
    public int P20 { get; init; } = 99;
    public int P21 { get; init; } = 99;
    public int P22 { get; init; } = 99;
    public int P23 { get; init; } = 99;
    public int P24 { get; init; } = 99;
    public int P25 { get; init; } = 99;
    public int P26 { get; init; } = 99;
    public int P27 { get; init; } = 99;
    public int P28 { get; init; } = 99;
    public int P29 { get; init; } = 99;
    public int P30 { get; init; } = 99;
    public int P31 { get; init; } = 99;
}
public sealed class ZeroHierarchyLimit33 : ZeroHierarchyLimit32 { public int Extra { get; init; } }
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
