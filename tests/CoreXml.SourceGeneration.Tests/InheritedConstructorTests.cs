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

// Mutates and asserts static constructor-invocation counters and last-instance state (InheritedRootBase.Created, InheritedRootBase.Last).
[NonParallelizable]
public sealed class InheritedConstructorTests
{
    private const string Wire = "<h:hierarchy xmlns:h='urn:h' enabled='false' id='3'><v:amount xmlns:v='urn:v'>2</v:amount><n:name xmlns:n='urn:n'>A&amp;B</n:name></h:hierarchy>";
    private static void Value(InheritedRoot? v)
    {
        v.ShouldNotBeNull(); v.Id.ShouldBe(3); v.Name.ShouldBe("A&B"); v.Amount.ShouldBe(2); v.Flag.ShouldBeFalse();
        NUnit.Framework.Assert.That(v.Trace, Is.EqualTo(new[] { "base:3", "derived:A&B", "before", "flag", "amount", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }
    [Test]
    public void Inherited_scalar_properties_bind_to_derived_constructor_and_existing_transports_without_model_probes()
    {
        int before = InheritedRootBase.Created; var options = new XmlSerializerOptions(); var info = options.GetTypeInfo(typeof(InheritedRoot));
        InheritedRootBase.Created.ShouldBe(before); info.CreateObject.ShouldBeNull(); info.Type.ShouldBe(typeof(InheritedRoot)); info.ConstructorParameters.Count.ShouldBe(2); NUnit.Framework.Assert.That(info.ConstructorParameters.Select(p => p.Name), Is.EqualTo(new[] { "id", "name" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); info.ConstructorParameters.ShouldAllMatch(p => p.Set.ShouldBeNull());
        info.ConstructorParameterDefaults.ShouldBe(new object?[] { 7, "fallback" }); XName.Get(info.RootName.Name, info.RootName.Namespace).ShouldBe(XName.Get("hierarchy", "urn:h"));
        Value(S.Deserialize<InheritedRoot>(Wire, options)); Value(S.Deserialize(Wire, typeof(InheritedRoot), options).ShouldBeOfType<InheritedRoot>()); Value(S.Deserialize<InheritedRoot>(Wire.AsSpan(), options)); var bytes = Encoding.UTF8.GetBytes(Wire); Value(S.Deserialize<InheritedRoot>(bytes.AsSpan(), options)); using var input = new MemoryStream(bytes); Value(S.Deserialize<InheritedRoot>(input, options)); input.CanRead.ShouldBeTrue(); Value(S.Deserialize(Wire, options, info).ShouldBeOfType<InheritedRoot>()); InheritedRootBase.Created.ShouldBe(before + 6);
        var e = XElement.Parse(S.Serialize(S.Deserialize<InheritedRoot>(Wire, options)!, options)); e.Name.ShouldBe(XName.Get("hierarchy", "urn:h")); ((string?)e.Attribute("id")).ShouldBe("3"); ((string?)e.Attribute("enabled")).ShouldBe("false"); e.Elements().Select(x => x.Name).ShouldBe(new[] { XName.Get("name", "urn:n"), XName.Get("amount", "urn:v") }); e.Elements().First().Value.ShouldBe("A&B");
        S.Deserialize<AutoDerived>("<AutoDerived><Value>3</Value></AutoDerived>")!.Value.ShouldBe(3);
        S.Deserialize<InheritedIndexers>("<InheritedIndexers><Id>3</Id></InheritedIndexers>")!.Id.ShouldBe(3);
    }
    [Test]
    public void Inherited_root_mapping_presence_defaults_text_and_declared_only_unmapped_override_remain_distinct()
    {
        var info = new XmlSerializerOptions().GetTypeInfo(typeof(InheritedRoot)); info.UnmappedMemberHandling.ShouldBeNull();
        int before = InheritedRootBase.Created; ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<InheritedRoot>("<hierarchy xmlns='urn:h'/>")); InheritedRootBase.Created.ShouldBe(before);
        var missing = S.Deserialize<InheritedRoot>("<hierarchy xmlns='urn:h' id='0'/>")!; missing.Id.ShouldBe(0); missing.Name.ShouldBe("fallback"); missing.Amount.ShouldBe(99); missing.Flag.ShouldBeTrue(); NUnit.Framework.Assert.That(missing.Trace, Is.EqualTo(new[] { "base:0", "derived:fallback", "before", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        var empty = S.Deserialize<InheritedRoot>("<hierarchy xmlns='urn:h' id='7'><name xmlns='urn:n'/></hierarchy>")!; empty.Name.ShouldBe("");
        S.Deserialize<InheritedRoot>("<hierarchy xmlns='urn:h' id='7'><name xmlns='urn:n' xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></hierarchy>")!.Name.ShouldBeNull();
        S.Deserialize<InheritedRoot>("<hierarchy xmlns='urn:h' id='7'><unknown/></hierarchy>").ShouldNotBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<InheritedRoot>("<hierarchy xmlns='urn:h' id='7'><unknown/></hierarchy>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        S.Deserialize<InheritedText>("<InheritedText/>")!.Text.ShouldBe(""); S.Deserialize<InheritedText>("<InheritedText/>")!.Id.ShouldBe(7);
        S.Deserialize<InheritedRoot>("<hierarchy xmlns='urn:h' xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>").ShouldBeNull();
    }
    [Test]
    public void Overrides_and_hiders_are_rejected_while_generic_and_nested_bases_are_admitted()
    {
        foreach (var type in new[] { typeof(InheritedOverride), typeof(InheritedPublicHide), typeof(InheritedPrivateHide), typeof(InheritedStaticHide), typeof(InheritedIgnoredHide), typeof(InheritedMetadataIndexerHide) })
        {
            var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)!; info.CreateObject.ShouldBeNull(); info.CreateObjectWithArgs.ShouldBeNull(); ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<" + type.Name + "/>", type));
        }
        S.Deserialize<InheritedGenericRejected>("<InheritedGenericRejected><Value>5</Value></InheritedGenericRejected>")!.Value.ShouldBe(5);
        S.Deserialize<InheritedNestedBaseRejected>("<InheritedNestedBaseRejected><Id>6</Id></InheritedNestedBaseRejected>")!.Id.ShouldBe(6);
        int before = InheritedMarkedHide.Zero; ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(InheritedMarkedHide))); InheritedMarkedHide.Zero.ShouldBe(before);
    }
    [Test]
    public void Base_and_derived_constructor_and_inherited_setter_failures_keep_phase_ownership_and_legacy_wrapping()
    {
        int before = InheritedBaseFault.Created; ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize<InheritedBaseFaultLeaf>("<InheritedBaseFaultLeaf/>")).ShouldBeSameAs(InheritedBaseFault.Failure); InheritedBaseFault.Created.ShouldBe(before + 1); InheritedBaseFaultLeaf.AfterBase.ShouldBe(0);
        before = InheritedEscapingBase.Created; ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize<InheritedDerivedFault>("<InheritedDerivedFault/>")).ShouldBeSameAs(InheritedDerivedFault.Failure); InheritedEscapingBase.Created.ShouldBe(before + 1); InheritedEscapingBase.Last.ShouldNotBeNull(); InheritedEscapingBase.Last.Disposed.ShouldBeFalse();
        var wrapped = ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => S.Deserialize<InheritedRoot>("<hierarchy xmlns='urn:h' id='3' enabled='false'><amount xmlns='urn:v'>-1</amount></hierarchy>")); wrapped.InnerException.ShouldBeSameAs(InheritedRootMiddle.Failure); var last = InheritedRootBase.Last.ShouldBeOfType<InheritedRoot>(); last.Flag.ShouldBeFalse(); last.Amount.ShouldBe(99); last.Trace.Contains("after", StringComparer.Ordinal).ShouldBeFalse(); last.Disposed.ShouldBeFalse();
        before = InheritedRootBase.Created; foreach (string xml in new[] { "<!DOCTYPE hierarchy><hierarchy xmlns='urn:h' id='3'/>", "<hierarchy xmlns='urn:h' id='3'><name xmlns='urn:n'>a</name><name xmlns='urn:n'>b</name></hierarchy>", "<hierarchy xmlns='urn:h' id='3'><name xmlns='urn:n'>unfinished" }) ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<InheritedRoot>(xml)); InheritedRootBase.Created.ShouldBe(before);
    }
    [Test]
    public void Legacy_zero_explicit_metadata_and_nested_root_authority_are_not_retargeted()
    {
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(InheritedLegacyZero))!; info.CreateObject.ShouldNotBeNull(); info.CreateObjectWithArgs.ShouldBeNull(); S.Deserialize<InheritedLegacyZero>("<InheritedLegacyZero><Id>9</Id></InheritedLegacyZero>")!.Id.ShouldBe(9);
        S.Deserialize<InheritedLegacyOverride>("<InheritedLegacyOverride><Id>9</Id></InheritedLegacyOverride>")!.Id.ShouldBe(9);
        var manual = new XmlTypeInfo<InheritedGenericRejected>("manual", () => new(8), []); S.Deserialize<InheritedGenericRejected>("<manual/>", new(), manual)!.Value.ShouldBe(8);
        int before = InheritedRootBase.Created; int parent = InheritedParent.Created;
        var nestedParent = S.Deserialize<InheritedParent>("<InheritedParent><Child id='3'/></InheritedParent>")!;
        InheritedParent.Created.ShouldBe(parent + 1); InheritedRootBase.Created.ShouldBe(before + 1);
        nestedParent.Child.ShouldNotBeNull(); nestedParent.Child.Id.ShouldBe(3); nestedParent.Child.Name.ShouldBe("fallback");
    }
    [Test]
    public void Cached_inherited_definitions_keep_concurrent_operation_instances_and_state_separate()
    {
        var options = new XmlSerializerOptions(); options.MakeReadOnly(); var info = options.GetTypeInfo(typeof(InheritedRoot)); var results = new ConcurrentBag<InheritedRoot>();
        Parallel.For(0, 16, _ => { var v = S.Deserialize<InheritedRoot>(Wire, options)!; Value(v); results.Add(v); options.GetTypeInfo(typeof(InheritedRoot)).ShouldBeSameAs(info); }); results.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(16); results.Select(v => v.Trace).Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(16);
    }
}

[XmlRoot("hierarchy", Namespace = "urn:h"), XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)]
public abstract class InheritedRootBase : IXmlOnDeserializing, IXmlOnDeserialized, IDisposable
{
    private readonly int id; public static int Created; public static InheritedRootBase? Last;
    [XmlConstructor] protected InheritedRootBase(int id) { this.id = id; Interlocked.Increment(ref Created); Last = this; Trace.Add("base:" + id); }
    [XmlAttribute("id"), XmlRequired, XmlPropertyOrder(5)] public int Id { get => id; set => throw new Exception("bound base setter"); }
    [XmlIgnore] public List<string> Trace { get; } = [];
    [XmlIgnore] public bool Disposed { get; private set; }
    public void OnDeserializing() => Trace.Add("before"); public void OnDeserialized() => Trace.Add("after"); public void Dispose() { Disposed = true; GC.SuppressFinalize(this); }
}
public class InheritedRootMiddle(int id) : InheritedRootBase(id)
{
    private int amount = 99; public static readonly ApplicationException Failure = new("inherited setter");
    [XmlElement("amount", Namespace = "urn:v"), XmlPropertyOrder(20)] public int Amount { get => amount; set { Trace.Add("amount"); if (value == -1) throw Failure; amount = value; } }
}
public sealed class InheritedRoot : InheritedRootMiddle
{
    private bool flag = true; public InheritedRoot() : base(-1) => throw new Exception("unselected zero");
    [XmlConstructor] public InheritedRoot(int id = 7, string? name = "fallback") : base(id) { Name = name; Trace.Add("derived:" + name); }
    [XmlElement("name", Namespace = "urn:n"), XmlPropertyOrder(-10)] public string? Name { get; }
    [XmlAttribute("enabled"), XmlPropertyOrder(0)] public bool Flag { get => flag; set { Trace.Add("flag"); flag = value; } }
}
public abstract class InheritedTextBase(int id) { [XmlAttribute("id")] public int Id { get; } = id; }
public sealed class InheritedText(int id = 7) : InheritedTextBase(id) { [XmlText] public string Text { get; set; } = "ctor"; }
public class InheritedPlainBase(int id) { public int Id { get; } = id; }
public class InheritedVirtualBase(int id) { public virtual int Id { get; } = id; }
public sealed class InheritedOverride(int id) : InheritedVirtualBase(id) { public override int Id => base.Id; }
public sealed class InheritedPublicHide(int id) : InheritedPlainBase(id) { public new int Id => base.Id; }
public sealed class InheritedPrivateHide(int id) : InheritedPlainBase(id) { private new int Id => base.Id; }
public sealed class InheritedStaticHide(int id) : InheritedPlainBase(id) { public static new int Id => 23; }
public sealed class InheritedIgnoredHide(int id) : InheritedPlainBase(id) { [XmlIgnore] public new int Id => base.Id; }
public sealed class InheritedMetadataIndexerHide(int id) : InheritedPlainBase(id) { [System.Runtime.CompilerServices.IndexerName("Id")] public int this[int index] => index; }
public sealed class InheritedIndexers(int id) : InheritedPlainBase(id) { public int this[int index] => index; public int this[string index] => index.Length; }
public class InheritedGenericBase<T> { }
public sealed class InheritedGenericRejected(int value) : InheritedGenericBase<int> { public int Value { get; } = value; }
public static class InheritedOuter { public class Base(int id) { public int Id { get; } = id; } }
public sealed class InheritedNestedBaseRejected(int id) : InheritedOuter.Base(id);
public sealed class InheritedMarkedHide : InheritedPlainBase
{
    public static int Zero; public InheritedMarkedHide() : base(0) => Zero++; [XmlConstructor] public InheritedMarkedHide(int id) : base(id) { } public new int Id => base.Id;
}
public abstract class InheritedBaseFault
{
    public static readonly ApplicationException Failure = new("owned base ctor"); public static int Created;
    protected InheritedBaseFault(int id) { Created++; throw Failure; } public int Id { get; }
}
public sealed class InheritedBaseFaultLeaf : InheritedBaseFault { public static int AfterBase; public InheritedBaseFaultLeaf(int id) : base(id) => AfterBase++; }
public abstract class InheritedEscapingBase : IDisposable
{
    public static int Created; public static InheritedEscapingBase? Last;
    protected InheritedEscapingBase(int id) { Id = id; Created++; Last = this; } public int Id { get; }
    [XmlIgnore] public bool Disposed { get; private set; } public void Dispose() { Disposed = true; GC.SuppressFinalize(this); }
}
public sealed class InheritedDerivedFault : InheritedEscapingBase { public static readonly ApplicationException Failure = new("owned derived ctor"); public InheritedDerivedFault(int id) : base(id) => throw Failure; }
public class InheritedLegacyBase { public int Id { get; set; } }
public sealed class InheritedLegacyZero : InheritedLegacyBase { public InheritedLegacyZero() { } public InheritedLegacyZero(int id) => throw new Exception("unselected"); }
public class InheritedLegacyVirtual { public virtual int Id { get; set; } }
public sealed class InheritedLegacyOverride : InheritedLegacyVirtual { public override int Id { get; set; } }
public sealed class InheritedParent { public static int Created; public InheritedParent() => Created++; public InheritedRoot? Child { get; set; } }
