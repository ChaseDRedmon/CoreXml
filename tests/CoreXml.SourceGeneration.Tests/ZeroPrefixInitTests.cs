using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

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
        info.CreateObject.ShouldBeNull(); info.CreateObjectWithArgs.ShouldNotBeNull();
        NUnit.Framework.Assert.That(info.ConstructorParameters.Select(p => p.Name), Is.EqualTo(new[] { "Alpha", "z", "wire_event" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        info.ConstructorParameterDefaults.ShouldBe(new object?[] { false, 0, null });
        info.RequiredConstructorParameters.ShouldBeEmpty();
        info.ConstructorParameters.ShouldAllMatch(p => { info.Properties.Any(q => ReferenceEquals(p, q)).ShouldBeTrue(); p.Set.ShouldBeNull(); });
        info.Properties.Count(p => p.Set is not null).ShouldBe(2);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ((IList<XmlPropertyInfo>)info.ConstructorParameters)[0] = info.Properties[0]);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ((IList<object?>)info.ConstructorParameterDefaults)[0] = true);
    }

    internal static void Packet(ZeroInitPacket p)
    {
        p.Alpha.ShouldBeFalse(); p.Zeta.ShouldBe(4); p.@event.ShouldBe("A&B");
        p.Ordinary.ShouldBe(2); p.Tail.ShouldBe(3);
        NUnit.Framework.Assert.That(p.Trace, Is.EqualTo(new[] { "ctor", "Alpha", "Zeta", "event", "before", "ordinary", "tail", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }

    [Test]
    public void Unmarked_public_zero_selection_and_bounded_init_admission_preserve_legacy_plans()
    {
        S.Deserialize<InitOnlyZero>("<InitOnlyZero><Value>5</Value></InitOnlyZero>")!.Value.ShouldBe(5);
        S.Deserialize<InitOnlyZero>("<InitOnlyZero/>")!.Value.ShouldBe(0);
        S.Deserialize<ZeroInitOverloads>("<ZeroInitOverloads/>")!.Value.ShouldBe(0);
        S.Deserialize<ZeroInitMarkedArgument>("<ZeroInitMarkedArgument/>")!.Value.ShouldBe(7);
        S.Deserialize<ZeroInitMarkedArgument>("<ZeroInitMarkedArgument><Value>8</Value></ZeroInitMarkedArgument>")!.Value.ShouldBe(8);
        foreach (Type t in new[] { typeof(InitOnlyMarkedZero), typeof(InitOnlyZeroPrivate), typeof(ZeroInitGetOnly),
            typeof(ZeroInitPrivateSet), typeof(ZeroInitRequired), typeof(ZeroInitRequiredField), typeof(ZeroInitByRef), typeof(ZeroInitHidden), typeof(ZeroInitAbstract) })
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => new XmlSerializerOptions().GetTypeInfo(t));
        S.Deserialize<ZeroInitCollection>("<ZeroInitCollection><Value>3</Value><Extra><Item>1</Item><Item>2</Item></Extra></ZeroInitCollection>")!.Extra.ShouldBe(new[] { 1, 2 });
        S.Deserialize<ZeroInitDerivedGeneric>("<ZeroInitDerivedGeneric><Value>4</Value></ZeroInitDerivedGeneric>")!.Value.ShouldBe(4);
        S.Deserialize<ZeroInitGeneric<int>>("<ZeroInitGeneric_x0060_1><Value>5</Value></ZeroInitGeneric_x0060_1>")!.Value.ShouldBe(5);
        S.Deserialize<Nested>("<Nested><Value>6</Value></Nested>")!.Value.ShouldBe(6);
        var legacy = new XmlSerializerOptions().GetTypeInfo(typeof(ZeroInitLegacy));
        legacy.CreateObject.ShouldNotBeNull(); legacy.CreateObjectWithArgs.ShouldBeNull(); legacy.ConstructorParameters.ShouldBeEmpty();
        var old = S.Deserialize<ZeroInitLegacy>("<ZeroInitLegacy><Value>3</Value></ZeroInitLegacy>")!;
        NUnit.Framework.Assert.That(old.Trace, Is.EqualTo(new[] { "ctor", "before", "set", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); old.Value.ShouldBe(3);
        S.Deserialize<ZeroInitLegacy>("<ZeroInitLegacy/>")!.Value.ShouldBe(99);
    }

    [Test]
    public void Zero_real_prefix_metadata_defaults_and_lifecycle_use_existing_creator()
    {
        var source = new XmlSerializerOptions().GetTypeInfo(typeof(ZeroInitPacket)); Metadata(source);
        var info = Typed<ZeroInitPacket>(source); var options = new XmlSerializerOptions(); var context = new DefinitionContext(options, info);
        DirectionalIgnoreTests.AssertReadRoutes<ZeroInitPacket>(Wire, options, info, context, Packet);
        var empty = S.Deserialize<ZeroInitPacket>("<zero/>")!;
        empty.Alpha.ShouldBeFalse(); empty.Zeta.ShouldBe(0); empty.@event.ShouldBeNull(); empty.Ordinary.ShouldBe(111); empty.Tail.ShouldBe(99);
        NUnit.Framework.Assert.That(empty.Trace, Is.EqualTo(new[] { "ctor", "Alpha", "Zeta", "event", "before", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        S.Deserialize<ZeroInitText>("<ZeroInitText/>")!.Value.ShouldBe("");
        var zero = S.Deserialize<ZeroInitDefaults>("<ZeroInitDefaults/>")!;
        zero.Kind.ShouldBe(default); zero.Optional.ShouldBeNull(); zero.Money.ShouldBe(0m);
        BitConverter.DoubleToInt64Bits(zero.Number).ShouldBe(0); zero.Memory.ShouldBe(default);
        zero.Bytes.ShouldBeNull(); zero.Id.ShouldBe(Guid.Empty); zero.Version.ShouldBeNull();
        S.Deserialize<ZeroInitPacket>("<zero><wire_event/></zero>")!.@event.ShouldBe("");
        S.Deserialize<ZeroInitPacket>("<zero><wire_event xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></zero>")!.@event.ShouldBeNull();
        var xml = System.Xml.Linq.XElement.Parse(S.Serialize(empty));
        NUnit.Framework.Assert.That(xml.Elements().Select(e => e.Name.LocalName), Is.EqualTo(new[] { "z", "Alpha", "wire_event", "Tail" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }

    [Test]
    public void Required_nullable_and_directional_ignore_respect_actual_options_before_activation()
    {
        using var scope = new ZeroInitObservation();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ZeroInitRequiredXml>("<ZeroInitRequiredXml/>")); scope.Constructors.ShouldBe(0);
        S.Deserialize<ZeroInitRequiredXml>("<ZeroInitRequiredXml><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></ZeroInitRequiredXml>")!.Value.ShouldBeNull();
        scope.Constructors.ShouldBe(1);
        S.Deserialize<ZeroInitNonNullable>("<ZeroInitNonNullable/>", new XmlSerializerOptions { RespectNullableAnnotations = true })!.Value.ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ZeroInitNonNullable>("<ZeroInitNonNullable><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></ZeroInitNonNullable>", new XmlSerializerOptions { RespectNullableAnnotations = true }));
        S.Deserialize<ZeroInitNonNullable>("<ZeroInitNonNullable><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></ZeroInitNonNullable>", new XmlSerializerOptions { RespectNullableAnnotations = false })!.Value.ShouldBeNull();
        S.Deserialize<InitOnlyZero>("<InitOnlyZero/>", new XmlSerializerOptions { RespectRequiredConstructorParameters = true })!.Value.ShouldBe(0);
        foreach (Type t in new[] { typeof(ZeroInitReadIgnored), typeof(ZeroInitReadIgnoredSecond) })
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => new XmlSerializerOptions().GetTypeInfo(t));
        var writeIgnored = S.Deserialize<ZeroInitWriteIgnored>("<ZeroInitWriteIgnored><Value>5</Value></ZeroInitWriteIgnored>")!;
        writeIgnored.Value.ShouldBe(5); S.Serialize(writeIgnored).ShouldBe("<ZeroInitWriteIgnored />");
        int before = scope.Constructors;
        foreach (string bad in new[] { "<!DOCTYPE zero><zero/>", "<zero><Alpha>true</Alpha><Alpha>false</Alpha></zero>", "<zero><wire_event>unfinished", "<zero><Alpha><x/></Alpha></zero>" })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ZeroInitPacket>(bad));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ZeroInitPacket>("<zero><unknown/></zero>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ZeroInitPacket>(Wire, new XmlSerializerOptions { MaxCharactersInDocument = 10 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ZeroInitPacket>("<zero><x><y/></x></zero>", new XmlSerializerOptions { MaxDepth = 1 }));
        scope.Constructors.ShouldBe(before);
        S.Deserialize<ZeroInitPacket>("<zero><z>9</z></zero>")!.Zeta.ShouldBe(0); // wrong namespace is unknown, not a slot occurrence
        S.Deserialize<ZeroInitPacket>("<zero><alpha>true</alpha></zero>", new XmlSerializerOptions { PropertyNameCaseInsensitive = true })!.Alpha.ShouldBeTrue();
        var definition = new XmlSerializerOptions().GetTypeInfo(typeof(ZeroInitPacket));
        var actual = new XmlSerializerOptions { WriteIndented = true, IndentCharacter = '\t', IndentSize = 1, NewLine = "\r\n" };
        string formatted = S.Serialize(new ZeroInitPacket(), actual, definition);
        formatted.ShouldContain("\r\n\t",Shouldly.Case.Sensitive); S.Serialize(new ZeroInitPacket(), new XmlSerializerOptions(), definition).ShouldNotContain("\r\n",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Constructor_initializer_callback_and_setter_faults_retain_prior_effects()
    {
        foreach (string phase in new[] { "ctor", "Alpha", "Zeta", "event", "before", "ordinary", "tail", "after" })
        {
            using var scope = new ZeroInitObservation(phase);
            Exception error = Should.Throw<Exception>(() => S.Deserialize<ZeroInitPacket>(Wire));
            if (phase is "Alpha" or "Zeta" or "event" or "ordinary" or "tail") error.ShouldBeOfType<TargetInvocationException>().InnerException.ShouldBeSameAs(scope.Failure);
            else error.ShouldBeSameAs(scope.Failure);
            var p = scope.Last.ShouldBeOfType<ZeroInitPacket>(); scope.Constructors.ShouldBe(1); p.Disposed.ShouldBeFalse();
            string[] all = ["ctor", "Alpha", "Zeta", "event", "before", "ordinary", "tail", "after"];
            NUnit.Framework.Assert.That(p.Trace, Is.EqualTo(all.Take(Array.IndexOf(all, phase) + 1)).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            p.Ordinary.ShouldBe(phase is "tail" or "after" ? 2 : string.Equals(phase, "ordinary", StringComparison.Ordinal) ? 111 : 99);
            if (string.Equals(phase, "Zeta", StringComparison.Ordinal)) { p.Alpha.ShouldBeFalse(); p.Zeta.ShouldBe(99); }
            if (string.Equals(phase, "after", StringComparison.Ordinal)) p.Tail.ShouldBe(3);
        }
    }

    [Test]
    public void Explicit_metadata_nil_nested_boundaries_and_owned_arguments_remain_authoritative()
    {
        var source = new XmlSerializerOptions().GetTypeInfo(typeof(ZeroInitPacket));
        var arrays = new ConcurrentBag<object?[]>(); var values = new ConcurrentBag<ZeroInitPacket>();
        var info = Typed(source, a => { arrays.Add(a); return (ZeroInitPacket)source.CreateObjectWithArgs!(a); });
        var options = new XmlSerializerOptions(); options.MakeReadOnly();
        Parallel.For(0, 16, _ => { var p = S.Deserialize(Wire, options, info)!; Packet(p); values.Add(p); });
        arrays.Count.ShouldBe(16); arrays.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(16);
        arrays.ShouldAllMatch(a => a.ShouldBe(new object?[] { false, 4, "A&B" }));
        values.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(16);
        values.Select(p => p.Trace).Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(16);
        using var scope = new ZeroInitObservation("event"); object?[]? escaped = null;
        var failing = Typed(source, a => { escaped = a; return (ZeroInitPacket)source.CreateObjectWithArgs!(a); });
        ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => S.Deserialize(Wire, new XmlSerializerOptions(), failing)).InnerException.ShouldBeSameAs(scope.Failure);
        escaped.ShouldBe(new object?[] { false, 4, "A&B" }); arrays.ShouldAllMatch(a => escaped.ShouldNotBeSameAs(a));
        scope.Phase = null; Packet(S.Deserialize(Wire, new XmlSerializerOptions(), info)!); escaped.ShouldBe(new object?[] { false, 4, "A&B" });
        int before = scope.Constructors;
        S.Deserialize<ZeroInitPacket>("<zero xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>", new(), info).ShouldBeNull(); scope.Constructors.ShouldBe(before);
        var nestedParent = S.Deserialize<ZeroInitParent>("<ZeroInitParent><Child/></ZeroInitParent>")!; nestedParent.Child.ShouldNotBeNull(); scope.Constructors.ShouldBe(before + 1);
        var manual = new XmlTypeInfo<InitOnlyMarkedZero>("manual", () => new() { Value = 9 }, []);
        S.Deserialize("<manual/>", new XmlSerializerOptions(), manual)!.Value.ShouldBe(9);
        var replacement = new XmlTypeInfo<ZeroInitPacket>("replacement", () => new() { Zeta = 8 }, []);
        S.Deserialize("<replacement/>", new XmlSerializerOptions(), replacement)!.Zeta.ShouldBe(8);
        var converted = new XmlSerializerOptions(); var converter = new PacketConverter(); converted.Converters.Add(converter);
        S.Deserialize<ZeroInitPacket>("<ZeroInitPacket><opaque/></ZeroInitPacket>", converted).ShouldBeSameAs(converter.Value); converter.Reads.ShouldBe(1);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlTypeInfo<InitOnlyZero>("empty", null, [], "", null, null, null, null, null, _ => new(), [], []));
    }

    [Test]
    public void Hierarchy_zero_roots_retain_old_model_and_base_only_root_only_and_multilevel_init()
    {
        S.Deserialize<ZeroInitDerived>("<ZeroInitDerived><Value>6</Value></ZeroInitDerived>")!.Value.ShouldBe(6);
        S.Deserialize<ZeroInitDerived>("<ZeroInitDerived/>")!.Value.ShouldBe(0);
        S.Deserialize<ZeroHierarchyBaseOnly>("<ZeroHierarchyBaseOnly><Zeta>6</Zeta></ZeroHierarchyBaseOnly>")!.Zeta.ShouldBe(6);
        S.Deserialize<ZeroHierarchyBaseOnly>("<ZeroHierarchyBaseOnly/>")!.Zeta.ShouldBe(0);
        S.Deserialize<ZeroHierarchyRootOnly>("<ZeroHierarchyRootOnly><Value>6</Value></ZeroHierarchyRootOnly>")!.Value.ShouldBe(6);
        S.Deserialize<ZeroHierarchyRootOnly>("<ZeroHierarchyRootOnly/>")!.Value.ShouldBe(0);
        using var scope = new ZeroHierarchyObservation();
        var source = new XmlSerializerOptions().GetTypeInfo(typeof(ZeroHierarchyPacket));
        scope.Last.ShouldBeNull(); source.CreateObject.ShouldBeNull(); source.CreateObjectWithArgs.ShouldNotBeNull();
        NUnit.Framework.Assert.That(source.ConstructorParameters.Select(p => p.Name), Is.EqualTo(new[] { "a", "z" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        source.ConstructorParameterDefaults.ShouldBe(new object?[] { 0, null });
        source.RequiredConstructorParameters.ShouldBeEmpty();
        source.ConstructorParameters.ShouldAllMatch(p => { p.Set.ShouldBeNull(); source.Properties.Any(q => ReferenceEquals(p, q)).ShouldBeTrue(); });
        source.Properties.Count(p => p.Set is not null).ShouldBe(2);
        var info = Typed<ZeroHierarchyPacket>(source); var options = new XmlSerializerOptions();
        DirectionalIgnoreTests.AssertReadRoutes<ZeroHierarchyPacket>(ZeroHierarchyWire, options, info, new DefinitionContext(options, info), p =>
        {
            p.Alpha.ShouldBe(4); p.Zeta.ShouldBe("A&B"); p.Ordinary.ShouldBe(2); p.Tail.ShouldBe(3);
            NUnit.Framework.Assert.That(p.Trace, Is.EqualTo(new[] { "base:31", "middle", "root", "Alpha", "Zeta", "before", "tail", "ordinary", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        });
        var empty = S.Deserialize<ZeroHierarchyPacket>("<ZeroHierarchyPacket/>", new XmlSerializerOptions { RespectRequiredConstructorParameters = true })!;
        empty.Alpha.ShouldBe(0); empty.Zeta.ShouldBeNull(); empty.Ordinary.ShouldBe(111); empty.Tail.ShouldBe(99);
        NUnit.Framework.Assert.That(empty.Trace, Is.EqualTo(new[] { "base:31", "middle", "root", "Alpha", "Zeta", "before", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        var xml = System.Xml.Linq.XElement.Parse(S.Serialize(empty));
        NUnit.Framework.Assert.That(xml.Elements().Select(e => e.Name.LocalName), Is.EqualTo(new[] { "z", "a", "Tail", "Ordinary" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }

    private const string ZeroHierarchyWire = "<ZeroHierarchyPacket><Tail>3</Tail><z xmlns='urn:z'>A&amp;B</z><Ordinary>2</Ordinary><a>4</a></ZeroHierarchyPacket>";

    [Test]
    public void Hierarchy_gather_failures_precede_activation_and_inherited_occurrence_rules_apply()
    {
        using var scope = new ZeroHierarchyObservation();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<ZeroHierarchyPacket>("<ZeroHierarchyPacket><a>bad</a></ZeroHierarchyPacket>"));
        foreach (string bad in new[] { "<!DOCTYPE ZeroHierarchyPacket><ZeroHierarchyPacket/>",
            "<ZeroHierarchyPacket><a>1</a><a>2</a></ZeroHierarchyPacket>", "<ZeroHierarchyPacket><a><x/></a></ZeroHierarchyPacket>", "<ZeroHierarchyPacket><a>unfinished" })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ZeroHierarchyPacket>(bad));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ZeroHierarchyPacket>("<ZeroHierarchyPacket><unknown/></ZeroHierarchyPacket>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        scope.Last.ShouldBeNull();
        S.Deserialize<ZeroHierarchyPacket>("<ZeroHierarchyPacket xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>").ShouldBeNull(); scope.Last.ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ZeroHierarchyRequiredLeaf>("<ZeroHierarchyRequiredLeaf/>"));
        scope.Last.ShouldBeNull();
        S.Deserialize<ZeroHierarchyRequiredLeaf>("<ZeroHierarchyRequiredLeaf><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></ZeroHierarchyRequiredLeaf>")!.Value.ShouldBeNull();
        S.Deserialize<ZeroHierarchyNonNullableLeaf>("<ZeroHierarchyNonNullableLeaf/>", new XmlSerializerOptions { RespectNullableAnnotations = true })!.Value.ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ZeroHierarchyNonNullableLeaf>("<ZeroHierarchyNonNullableLeaf><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></ZeroHierarchyNonNullableLeaf>", new XmlSerializerOptions { RespectNullableAnnotations = true }));
        S.Deserialize<ZeroHierarchyTextLeaf>("<ZeroHierarchyTextLeaf/>")!.Value.ShouldBe("");
        S.Deserialize<ZeroHierarchyPacket>("<ZeroHierarchyPacket><z>wrong namespace</z></ZeroHierarchyPacket>")!.Zeta.ShouldBeNull();
        S.Deserialize<ZeroHierarchyWriteLeaf>("<ZeroHierarchyWriteLeaf><Value>5</Value></ZeroHierarchyWriteLeaf>")!.Value.ShouldBe(5);
        S.Serialize(new ZeroHierarchyWriteLeaf()).ShouldBe("<ZeroHierarchyWriteLeaf />");
    }

    [Test]
    public void Hierarchy_faults_stop_at_exact_phase_without_replay_rollback_or_disposal()
    {
        string[] phases = ["base:31", "middle", "root", "Alpha", "Zeta", "before", "tail", "ordinary", "after"];
        foreach (string phase in phases)
        {
            using var scope = new ZeroHierarchyObservation(phase);
            var error = Should.Throw<Exception>(() => S.Deserialize<ZeroHierarchyPacket>(ZeroHierarchyWire));
            if (phase is "Alpha" or "Zeta" or "tail" or "ordinary") error.ShouldBeOfType<TargetInvocationException>().InnerException.ShouldBeSameAs(scope.Failure);
            else error.ShouldBeSameAs(scope.Failure);
            var p = scope.Last.ShouldBeOfType<ZeroHierarchyPacket>(); p.Disposed.ShouldBeFalse();
            NUnit.Framework.Assert.That(p.Trace, Is.EqualTo(phases.Take(Array.IndexOf(phases, phase) + 1)).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            p.Alpha.ShouldBe(phase is "Zeta" or "before" or "tail" or "ordinary" or "after" ? 4 : 31);
            p.Ordinary.ShouldBe(string.Equals(phase, "after", StringComparison.Ordinal) ? 2 : string.Equals(phase, "ordinary", StringComparison.Ordinal) ? 111 : string.Equals(phase, "tail", StringComparison.Ordinal) ? 111 : 99);
        }
    }

    [Test]
    public void Hierarchy_typed_defaults_conversions_and_owned_vectors_are_operation_local()
    {
        var empty = S.Deserialize<ZeroHierarchyDefaultsLeaf>("<ZeroHierarchyDefaultsLeaf/>")!;
        empty.Money.ShouldBe(0m); empty.When.ShouldBe(default); empty.Optional.ShouldBeNull();
        empty.Memory.ShouldBe(default); BitConverter.DoubleToInt64Bits(empty.Number).ShouldBe(0L);
        var value = S.Deserialize<ZeroHierarchyDefaultsLeaf>("<ZeroHierarchyDefaultsLeaf Optional='One'><Money>12.5</Money><Memory>AQI=</Memory><Number>-2.5</Number><When>2020-01-02T00:00:00</When></ZeroHierarchyDefaultsLeaf>")!;
        value.Optional.ShouldBe(InitOnlyKind.One); value.Money.ShouldBe(12.5m); value.Memory.ToArray().ShouldBe(new byte[] { 1, 2 });
        value.Number.ShouldBe(-2.5); value.When.ShouldBe(new DateTime(2020, 1, 2));
        var source = new XmlSerializerOptions().GetTypeInfo(typeof(ZeroHierarchyPacket));
        var arrays = new ConcurrentBag<object?[]>(); var results = new ConcurrentBag<ZeroHierarchyPacket>();
        var info = Typed(source, a => { arrays.Add(a); return (ZeroHierarchyPacket)source.CreateObjectWithArgs!(a); });
        var options = new XmlSerializerOptions(); options.MakeReadOnly();
        Parallel.For(0, 16, _ => results.Add(S.Deserialize(ZeroHierarchyWire, options, info)!));
        arrays.Count.ShouldBe(16); arrays.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(16);
        arrays.ShouldAllMatch(a => a.ShouldBe(new object?[] { 4, "A&B" }));
        results.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(16);
        results.Select(p => p.Trace).Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(16);
        using var scope = new ZeroHierarchyObservation("Zeta"); object?[]? escaped = null;
        var failing = Typed(source, a => { escaped = a; return (ZeroHierarchyPacket)source.CreateObjectWithArgs!(a); });
        ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => S.Deserialize(ZeroHierarchyWire, new XmlSerializerOptions(), failing)).InnerException.ShouldBeSameAs(scope.Failure);
        escaped.ShouldBe(new object?[] { 4, "A&B" });
        using (new ZeroHierarchyObservation()) S.Deserialize("<ZeroHierarchyPacket/>", new XmlSerializerOptions(), info);
        escaped.ShouldBe(new object?[] { 4, "A&B" });
    }

    [Test]
    public void Hierarchy_exclusions_include_hidden_facts_required_members_and_every_read_ignored_slot()
    {
        foreach (Type type in new[] { typeof(ZeroHierarchyOverride), typeof(ZeroHierarchyPrivateHide),
            typeof(ZeroHierarchyStaticHide), typeof(ZeroHierarchyIgnoredHide), typeof(ZeroHierarchyRequiredPropertyLeaf), typeof(ZeroHierarchyRequiredFieldLeaf),
            typeof(ZeroHierarchyReadLeaf), typeof(ZeroHierarchyReadSecondLeaf), typeof(ZeroHierarchyGetOnlyLeaf), typeof(ZeroHierarchyPrivateInitLeaf),
            typeof(ZeroHierarchyNestedLeaf), typeof(ZeroHierarchyMarkedZero) })
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => new XmlSerializerOptions().GetTypeInfo(type));
        new XmlSerializerOptions().GetTypeInfo(typeof(ZeroHierarchyLimit32)).Properties.Count.ShouldBe(32);
        S.Deserialize<ZeroHierarchyLimit32>("<ZeroHierarchyLimit32/>")!.P00.ShouldBe(0);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => new XmlSerializerOptions().GetTypeInfo(typeof(ZeroHierarchyLimit33)));
        S.Deserialize<ZeroHierarchyMarkedArgument>("<ZeroHierarchyMarkedArgument/>")!.Value.ShouldBe(7);
        S.Deserialize<ZeroHierarchyCollectionLeaf>("<ZeroHierarchyCollectionLeaf><Zeta>2</Zeta><Extra><Item>8</Item></Extra></ZeroHierarchyCollectionLeaf>")!.Extra.ShouldBe(new[] { 8 });
        var hierParent = S.Deserialize<ZeroHierarchyParent>("<ZeroHierarchyParent><Child/></ZeroHierarchyParent>")!;
        hierParent.Child.ShouldNotBeNull(); hierParent.Child.Alpha.ShouldBe(0);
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
