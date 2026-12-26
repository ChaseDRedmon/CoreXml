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

public sealed class InheritedConstructorTests
{
    private const string Wire = "<h:hierarchy xmlns:h='urn:h' enabled='false' id='3'><v:amount xmlns:v='urn:v'>2</v:amount><n:name xmlns:n='urn:n'>A&amp;B</n:name></h:hierarchy>";
    private static void Value(InheritedRoot? v)
    {
        Assert.NotNull(v); Assert.Equal(3, v.Id); Assert.Equal("A&B", v.Name); Assert.Equal(2, v.Amount); Assert.False(v.Flag);
        Assert.Equal(new[] { "base:3", "derived:A&B", "before", "flag", "amount", "after" }, v.Trace, StringComparer.Ordinal);
    }
    [Fact]
    public void Inherited_scalar_properties_bind_to_derived_constructor_and_existing_transports_without_model_probes()
    {
        int before = InheritedRootBase.Created; var options = new XmlSerializerOptions(); var info = options.GetTypeInfo(typeof(InheritedRoot));
        Assert.Equal(before, InheritedRootBase.Created); Assert.Null(info.CreateObject); Assert.Equal(typeof(InheritedRoot), info.Type); Assert.Equal(2, info.ConstructorParameters.Count); Assert.Equal(new[] { "id", "name" }, info.ConstructorParameters.Select(p => p.Name), StringComparer.Ordinal); Assert.All(info.ConstructorParameters, p => Assert.Null(p.Set));
        Assert.Equal(new object?[] { 7, "fallback" }, info.ConstructorParameterDefaults); Assert.Equal(XName.Get("hierarchy", "urn:h"), XName.Get(info.RootName.Name, info.RootName.Namespace));
        Value(S.Deserialize<InheritedRoot>(Wire, options)); Value(Assert.IsType<InheritedRoot>(S.Deserialize(Wire, typeof(InheritedRoot), options))); Value(S.Deserialize<InheritedRoot>(Wire.AsSpan(), options)); var bytes = Encoding.UTF8.GetBytes(Wire); Value(S.Deserialize<InheritedRoot>(bytes.AsSpan(), options)); using var input = new MemoryStream(bytes); Value(S.Deserialize<InheritedRoot>(input, options)); Assert.True(input.CanRead); Value(Assert.IsType<InheritedRoot>(S.Deserialize(Wire, options, info))); Assert.Equal(before + 6, InheritedRootBase.Created);
        var e = XElement.Parse(S.Serialize(S.Deserialize<InheritedRoot>(Wire, options)!, options)); Assert.Equal(XName.Get("hierarchy", "urn:h"), e.Name); Assert.Equal("3", (string?)e.Attribute("id")); Assert.Equal("false", (string?)e.Attribute("enabled")); Assert.Equal(new[] { XName.Get("name", "urn:n"), XName.Get("amount", "urn:v") }, e.Elements().Select(x => x.Name)); Assert.Equal("A&B", e.Elements().First().Value);
        Assert.Equal(3, S.Deserialize<AutoDerived>("<AutoDerived><Value>3</Value></AutoDerived>")!.Value);
        Assert.Equal(3, S.Deserialize<InheritedIndexers>("<InheritedIndexers><Id>3</Id></InheritedIndexers>")!.Id);
    }
    [Fact]
    public void Inherited_root_mapping_presence_defaults_text_and_declared_only_unmapped_override_remain_distinct()
    {
        var info = new XmlSerializerOptions().GetTypeInfo(typeof(InheritedRoot)); Assert.Null(info.UnmappedMemberHandling);
        int before = InheritedRootBase.Created; Assert.Throws<XmlProcessingException>(() => S.Deserialize<InheritedRoot>("<hierarchy xmlns='urn:h'/>")); Assert.Equal(before, InheritedRootBase.Created);
        var missing = S.Deserialize<InheritedRoot>("<hierarchy xmlns='urn:h' id='0'/>")!; Assert.Equal(0, missing.Id); Assert.Equal("fallback", missing.Name); Assert.Equal(99, missing.Amount); Assert.True(missing.Flag); Assert.Equal(new[] { "base:0", "derived:fallback", "before", "after" }, missing.Trace, StringComparer.Ordinal);
        var empty = S.Deserialize<InheritedRoot>("<hierarchy xmlns='urn:h' id='7'><name xmlns='urn:n'/></hierarchy>")!; Assert.Equal("", empty.Name);
        Assert.Null(S.Deserialize<InheritedRoot>("<hierarchy xmlns='urn:h' id='7'><name xmlns='urn:n' xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></hierarchy>")!.Name);
        Assert.NotNull(S.Deserialize<InheritedRoot>("<hierarchy xmlns='urn:h' id='7'><unknown/></hierarchy>"));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<InheritedRoot>("<hierarchy xmlns='urn:h' id='7'><unknown/></hierarchy>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        Assert.Equal("", S.Deserialize<InheritedText>("<InheritedText/>")!.Text); Assert.Equal(7, S.Deserialize<InheritedText>("<InheritedText/>")!.Id);
        Assert.Null(S.Deserialize<InheritedRoot>("<hierarchy xmlns='urn:h' xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>"));
    }
    [Fact]
    public void Overrides_and_hiders_are_rejected_while_generic_and_nested_bases_are_admitted()
    {
        foreach (var type in new[] { typeof(InheritedOverride), typeof(InheritedPublicHide), typeof(InheritedPrivateHide), typeof(InheritedStaticHide), typeof(InheritedIgnoredHide), typeof(InheritedMetadataIndexerHide) })
        {
            var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)!; Assert.Null(info.CreateObject); Assert.Null(info.CreateObjectWithArgs); Assert.Throws<NotSupportedException>(() => S.Deserialize("<" + type.Name + "/>", type));
        }
        Assert.Equal(5, S.Deserialize<InheritedGenericRejected>("<InheritedGenericRejected><Value>5</Value></InheritedGenericRejected>")!.Value);
        Assert.Equal(6, S.Deserialize<InheritedNestedBaseRejected>("<InheritedNestedBaseRejected><Id>6</Id></InheritedNestedBaseRejected>")!.Id);
        int before = InheritedMarkedHide.Zero; Assert.Throws<NotSupportedException>(() => ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(InheritedMarkedHide))); Assert.Equal(before, InheritedMarkedHide.Zero);
    }
    [Fact]
    public void Base_and_derived_constructor_and_inherited_setter_failures_keep_phase_ownership_and_legacy_wrapping()
    {
        int before = InheritedBaseFault.Created; Assert.Same(InheritedBaseFault.Failure, Assert.Throws<ApplicationException>(() => S.Deserialize<InheritedBaseFaultLeaf>("<InheritedBaseFaultLeaf/>"))); Assert.Equal(before + 1, InheritedBaseFault.Created); Assert.Equal(0, InheritedBaseFaultLeaf.AfterBase);
        before = InheritedEscapingBase.Created; Assert.Same(InheritedDerivedFault.Failure, Assert.Throws<ApplicationException>(() => S.Deserialize<InheritedDerivedFault>("<InheritedDerivedFault/>"))); Assert.Equal(before + 1, InheritedEscapingBase.Created); Assert.NotNull(InheritedEscapingBase.Last); Assert.False(InheritedEscapingBase.Last.Disposed);
        var wrapped = Assert.Throws<TargetInvocationException>(() => S.Deserialize<InheritedRoot>("<hierarchy xmlns='urn:h' id='3' enabled='false'><amount xmlns='urn:v'>-1</amount></hierarchy>")); Assert.Same(InheritedRootMiddle.Failure, wrapped.InnerException); var last = Assert.IsType<InheritedRoot>(InheritedRootBase.Last); Assert.False(last.Flag); Assert.Equal(99, last.Amount); Assert.DoesNotContain("after", last.Trace, StringComparer.Ordinal); Assert.False(last.Disposed);
        before = InheritedRootBase.Created; foreach (string xml in new[] { "<!DOCTYPE hierarchy><hierarchy xmlns='urn:h' id='3'/>", "<hierarchy xmlns='urn:h' id='3'><name xmlns='urn:n'>a</name><name xmlns='urn:n'>b</name></hierarchy>", "<hierarchy xmlns='urn:h' id='3'><name xmlns='urn:n'>unfinished" }) Assert.Throws<XmlProcessingException>(() => S.Deserialize<InheritedRoot>(xml)); Assert.Equal(before, InheritedRootBase.Created);
    }
    [Fact]
    public void Legacy_zero_explicit_metadata_and_nested_root_authority_are_not_retargeted()
    {
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(InheritedLegacyZero))!; Assert.NotNull(info.CreateObject); Assert.Null(info.CreateObjectWithArgs); Assert.Equal(9, S.Deserialize<InheritedLegacyZero>("<InheritedLegacyZero><Id>9</Id></InheritedLegacyZero>")!.Id);
        Assert.Equal(9, S.Deserialize<InheritedLegacyOverride>("<InheritedLegacyOverride><Id>9</Id></InheritedLegacyOverride>")!.Id);
        var manual = new XmlTypeInfo<InheritedGenericRejected>("manual", () => new(8), []); Assert.Equal(8, S.Deserialize<InheritedGenericRejected>("<manual/>", new(), manual)!.Value);
        int before = InheritedRootBase.Created; int parent = InheritedParent.Created;
        var nestedParent = S.Deserialize<InheritedParent>("<InheritedParent><Child id='3'/></InheritedParent>")!;
        Assert.Equal(parent + 1, InheritedParent.Created); Assert.Equal(before + 1, InheritedRootBase.Created);
        Assert.NotNull(nestedParent.Child); Assert.Equal(3, nestedParent.Child.Id); Assert.Equal("fallback", nestedParent.Child.Name);
    }
    [Fact]
    public void Cached_inherited_definitions_keep_concurrent_operation_instances_and_state_separate()
    {
        var options = new XmlSerializerOptions(); options.MakeReadOnly(); var info = options.GetTypeInfo(typeof(InheritedRoot)); var results = new ConcurrentBag<InheritedRoot>();
        Parallel.For(0, 16, _ => { var v = S.Deserialize<InheritedRoot>(Wire, options)!; Value(v); results.Add(v); Assert.Same(info, options.GetTypeInfo(typeof(InheritedRoot))); }); Assert.Equal(16, results.Distinct(ReferenceEqualityComparer.Instance).Count()); Assert.Equal(16, results.Select(v => v.Trace).Distinct(ReferenceEqualityComparer.Instance).Count());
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
