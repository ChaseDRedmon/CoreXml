using System.Collections.Concurrent;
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

[NonParallelizable]
public sealed class RequiredSetterConstructorTests
{
    private const string Wire = "<p:packet xmlns:p='urn:p' id='3'><One>one</One><n:wire xmlns:n='urn:n'>A&amp;B</n:wire><Alpha>false</Alpha><Two>two</Two></p:packet>";
    private const string Minimal = "<p:packet xmlns:p='urn:p'><Alpha>false</Alpha><n:wire xmlns:n='urn:n'/></p:packet>";
    private static XmlSerializerContext[] Contexts() => [new RequiredSetterDefault(), new RequiredSetterMetadata()];
    private static void Value(RequiredSetterPacket? p)
    {
        p.ShouldNotBeNull(); p.Id.ShouldBe(3); p.Alpha.ShouldBeFalse(); p.Beta.ShouldBe(0); p.@event.ShouldBe("A&B"); p.One.ShouldBe("one"); p.Two.ShouldBe("two");
        NUnit.Framework.Assert.That(p.Trace, Is.EqualTo(new[] { "base", "middle", "ctor", "alpha", "beta", "event", "before", "one", "two", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }
    [Test]
    public void Required_setters_join_optional_init_in_global_Ordinal_slots_without_replay_across_public_transports()
    {
        RequiredSetterPacket.Phase = null;
        foreach (var c in Contexts())
        {
            int before = RequiredSetterPacket.Created; var info = c.GetTypeInfo(typeof(RequiredSetterPacket))!; RequiredSetterPacket.Created.ShouldBe(before); info.CreateObject.ShouldBeNull(); info.CreateObjectWithArgs.ShouldNotBeNull();
            NUnit.Framework.Assert.That(info.ConstructorParameters.Select(p => p.Name), Is.EqualTo(new[] { "id", "Alpha", "Beta", "wire" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); info.ConstructorParameterDefaults.ShouldBe(new object?[] { 7, false, 0, null }); info.ConstructorParameters.Where(p => p.Name is "id" or "Beta").ShouldAllMatch(p => p.Set.ShouldBeNull()); info.ConstructorParameters.Where(p => p.Name is "Alpha" or "wire").ShouldAllMatch(p => p.Set.ShouldNotBeNull()); info.Properties.Count(p => p.IsRequired).ShouldBe(2); typeof(RequiredSetterPacket).GetConstructors().ShouldHaveSingleItem().GetParameters().ShouldHaveSingleItem();
            Value(S.Deserialize<RequiredSetterPacket>(Wire, c)); Value(S.Deserialize(Wire, typeof(RequiredSetterPacket), c).ShouldBeOfType<RequiredSetterPacket>()); Value(S.Deserialize<RequiredSetterPacket>(Wire.AsSpan(), c)); Value(S.Deserialize(Wire.AsSpan(), typeof(RequiredSetterPacket), c).ShouldBeOfType<RequiredSetterPacket>());
            byte[] bytes = Encoding.UTF8.GetBytes(Wire); Value(S.Deserialize<RequiredSetterPacket>(bytes.AsSpan(), c)); Value(S.Deserialize(bytes.AsSpan(), typeof(RequiredSetterPacket), c).ShouldBeOfType<RequiredSetterPacket>()); using var stream = new MemoryStream(bytes); Value(S.Deserialize<RequiredSetterPacket>(stream, c)); stream.CanRead.ShouldBeTrue(); Value(S.Deserialize(Wire, new XmlSerializerOptions(), info).ShouldBeOfType<RequiredSetterPacket>());
            RequiredSetterPacket.Created.ShouldBe(before + 8); var p = S.Deserialize<RequiredSetterPacket>(Minimal, c)!; p.Id.ShouldBe(7); p.Beta.ShouldBe(0); p.@event.ShouldBe(""); p.One.ShouldBe("before"); p.Two.ShouldBe("seed-two"); NUnit.Framework.Assert.That(p.Trace, Is.EqualTo(new[] { "base", "middle", "ctor", "alpha", "beta", "event", "before", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize<RequiredSetterPacket>(Minimal));
    }
    [Test]
    public void Required_duplicate_security_converter_and_source_faults_precede_creation_and_preserve_explicit_authority()
    {
        RequiredSetterPacket.Phase = null;
        foreach (var c in Contexts())
        {
            var info = c.GetTypeInfo(typeof(RequiredSetterPacket))!; int before = RequiredSetterPacket.Created;
            foreach (string xml in new[] { "<p:packet xmlns:p='urn:p'/>", "<p:packet xmlns:p='urn:p'><Alpha>false</Alpha></p:packet>", Minimal.Replace("</p:packet>", "<Alpha>true</Alpha></p:packet>"), "<!DOCTYPE packet [<!ENTITY x 'x'>]>" + Minimal }) ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<RequiredSetterPacket>(xml, c));
            var options = new XmlSerializerOptions { TypeInfoResolver = c, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }; ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<RequiredSetterPacket>(Minimal.Replace("</p:packet>", "<unknown/></p:packet>"), options));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<RequiredSetterPacket>(Minimal, new XmlSerializerOptions { TypeInfoResolver = c, MaxCharactersInDocument = 10 }));
            var converter = new RequiredSetterStringConverter(); options = new XmlSerializerOptions { TypeInfoResolver = c }; options.Converters.Add(converter); ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize<RequiredSetterPacket>(Minimal, options)).ShouldBeSameAs(converter.Failure); converter.Reads.ShouldBe(1);
            using var source = new RequiredSetterSource(); ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => S.Deserialize<RequiredSetterPacket>(source, c)).ShouldBeSameAs(source.Failure); source.Disposed.ShouldBeFalse(); RequiredSetterPacket.Created.ShouldBe(before);
            int creators = 0; var explicitInfo = Copy(info, info.Properties, args => { creators++; return info.CreateObjectWithArgs!(args); }); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<packet xmlns='urn:p'/>", new XmlSerializerOptions(), explicitInfo)); creators.ShouldBe(0); Value(S.Deserialize(Wire, new XmlSerializerOptions(), explicitInfo).ShouldBeOfType<RequiredSetterPacket>()); creators.ShouldBe(1);
        }
    }
    [Test]
    public void Whole_required_flag_retains_nil_predicate_attribute_and_Text_write_rules_without_nullable_enforcement()
    {
        RequiredSetterPacket.Phase = null;
        foreach (var c in Contexts())
        {
            var p = S.Deserialize<RequiredSetterPacket>(Minimal.Replace("<n:wire xmlns:n='urn:n'/>", "<n:wire xmlns:n='urn:n' xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>"), c)!; p.@event.ShouldBeNull();
            var info = c.GetTypeInfo(typeof(RequiredSetterPacket))!; string xml = S.Serialize(p, new XmlSerializerOptions { IgnoreNullValues = true }, info); var element = XDocument.Parse(xml).Root!.Element(XName.Get("wire", "urn:n"))!; element.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance"))!.Value.ShouldBe("true");
            var members = info.Properties.Select(m => new XmlPropertyInfo(m.Name, m.PropertyType, m.Get, m.Set, m.Kind, m.NamespaceUri, m.IsRequired, m.Order, string.Equals(m.Name, "wire", StringComparison.Ordinal) ? (_, _) => false : null)).ToArray(); var map = info.ConstructorParameters.Select(m => members.Single(n => string.Equals(n.Name, m.Name, StringComparison.Ordinal))).ToArray(); var predicate = new XmlTypeInfo(info.Type, info.RootName.Name, null, members, info.RootName.Namespace, null, null, null, null, null, info.CreateObjectWithArgs!, map, info.ConstructorParameterDefaults); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(p, new XmlSerializerOptions(), predicate));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<RequiredSetterPacket>(Minimal.Replace("<Alpha>false</Alpha>", "<Alpha xmlns:i=\'http://www.w3.org/2001/XMLSchema-instance\' i:nil=\'true\'/>"), c));
            S.Deserialize<RequiredSetterAttribute>("<RequiredSetterAttribute value=''/>", c)!.Value.ShouldBe(""); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<RequiredSetterAttribute>("<RequiredSetterAttribute/>", c));
            var attrInfo = c.GetTypeInfo(typeof(RequiredSetterAttribute))!; var attribute = (RequiredSetterAttribute)attrInfo.CreateObjectWithArgs!([0, null]); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(attribute, new XmlSerializerOptions { IgnoreNullValues = true }, attrInfo));
            S.Deserialize<RequiredSetterText>("<RequiredSetterText/>", c)!.Value.ShouldBe(""); S.Deserialize<RequiredSetterNullableText>("<RequiredSetterNullableText/>", c)!.Value.ShouldBeNull(); S.Deserialize<RequiredSetterNullableText>("<RequiredSetterNullableText>0</RequiredSetterNullableText>", c)!.Value.ShouldBe(0);
            var textInfo = c.GetTypeInfo(typeof(RequiredSetterText))!; ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize((RequiredSetterText)textInfo.CreateObjectWithArgs!([0, null]), new XmlSerializerOptions(), textInfo)); S.Deserialize<RequiredSetterNonNullable>("<RequiredSetterNonNullable><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></RequiredSetterNonNullable>", c)!.Value.ShouldBeNull();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<RequiredSetterExplicit>("<RequiredSetterExplicit><Value>x</Value></RequiredSetterExplicit>", c)); S.Deserialize<RequiredSetterExplicit>("<RequiredSetterExplicit id='0'><Value>x</Value></RequiredSetterExplicit>", c)!.Value.ShouldBe("x");
        }
    }
    [Test]
    public void Base_middle_derived_required_set_optional_init_callback_and_ordinary_faults_keep_exact_identity_and_partial_effects()
    {
        try
        {
            foreach (var c in Contexts()) foreach (string phase in new[] { "base", "middle", "ctor", "alpha", "beta", "event", "before", "one", "two", "after" })
            {
                RequiredSetterPacket.Phase = phase; int before = RequiredSetterPacket.Created; ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize<RequiredSetterPacket>(Wire, c)).ShouldBeSameAs(RequiredSetterPacket.Failure); RequiredSetterPacket.Created.ShouldBe(before + 1); var last = RequiredSetterPacket.Last!; last.Trace.Last().ShouldBe(phase); last.Disposed.ShouldBeFalse();
                if (string.Equals(phase, "two", StringComparison.Ordinal)) { last.One.ShouldBe("one"); last.Two.ShouldBe("seed-two"); }
                if (phase is "alpha" or "beta" or "event") last.Trace.Contains("before", StringComparer.Ordinal).ShouldBeFalse();
            }
        }
        finally { RequiredSetterPacket.Phase = null; }
    }
    [Test]
    public void Generated_creator_arrays_escape_success_failure_and_concurrent_reads_without_reuse_or_clearing()
    {
        RequiredSetterPacket.Phase = null;
        foreach (var c in Contexts())
        {
            var info = c.GetTypeInfo(typeof(RequiredSetterPacket))!; var arrays = new ConcurrentBag<object?[]>(); var wrapped = Copy(info, info.Properties, args => { arrays.Add(args); return info.CreateObjectWithArgs!(args); });
            Value(S.Deserialize(Wire, new XmlSerializerOptions(), wrapped).ShouldBeOfType<RequiredSetterPacket>()); RequiredSetterPacket.Phase = "event"; try { ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize(Wire, new XmlSerializerOptions(), wrapped)).ShouldBeSameAs(RequiredSetterPacket.Failure); } finally { RequiredSetterPacket.Phase = null; }
            var options = new XmlSerializerOptions { TypeInfoResolver = c }; Parallel.For(0, 16, _ => Value(S.Deserialize(Wire, options, wrapped).ShouldBeOfType<RequiredSetterPacket>())); arrays.Count.ShouldBe(18); arrays.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(18); arrays.ShouldAllMatch(a => a.ShouldBe(new object?[] { 3, false, 0, "A&B" }));
        }
    }
    [Test]
    public void Explicit_manual_definition_and_root_converter_do_not_inherit_automatic_required_discovery()
    {
        var id = new XmlPropertyInfo("id", typeof(int), o => ((RequiredSetterAttribute)o).Id, null, XmlMemberKind.Attribute); var value = new XmlPropertyInfo("value", typeof(string), o => ((RequiredSetterAttribute)o).Value, null, XmlMemberKind.Attribute);
        var info = new XmlTypeInfo(typeof(RequiredSetterAttribute), "manual", null, [id, value], "", null, null, null, null, null, args => new RequiredSetterAttribute((int)args[0]!) { Value = (string?)args[1] }, [id, value], [3, "manual-default"]); S.Deserialize("<manual/>", new XmlSerializerOptions(), info).ShouldBeOfType<RequiredSetterAttribute>().Value.ShouldBe("manual-default");
        var converter = new RequiredSetterRootConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<RequiredSetterAttribute>("<anything/>", options)); converter.Reads.ShouldBe(0); ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize<RequiredSetterAttribute>("<RequiredSetterAttribute/>", options)).ShouldBeSameAs(converter.Failure); converter.Reads.ShouldBe(1);
    }
    [Test]
    public void Genuine_Sets_optional_ordinary_and_nonkeyword_XmlRequired_setters_keep_post_callback_input_order_and_absence()
    {
        foreach (XmlSerializerContext c in new XmlSerializerContext[] { new RequiredSetterDefault(), new RequiredSetterMetadata() })
        {
            var info = c.GetTypeInfo(typeof(SetterPhaseSets))!; info.ConstructorParameters.ShouldHaveSingleItem(); info.Properties.Single(p => string.Equals(p.Name, "Name", StringComparison.Ordinal)).IsRequired.ShouldBeFalse(); info.Properties.Single(p => string.Equals(p.Name, "Name", StringComparison.Ordinal)).Set.ShouldNotBeNull();
            var p = S.Deserialize<SetterPhaseSets>("<SetterPhaseSets><Plain>2</Plain><Name>x</Name></SetterPhaseSets>", c)!; NUnit.Framework.Assert.That(p.Trace, Is.EqualTo(new[] { "ctor", "before", "plain", "name", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); p.Name.ShouldBe("x");
            var absent = S.Deserialize<SetterPhaseSets>("<SetterPhaseSets/>", c)!; absent.Name.ShouldBe("seed"); absent.Plain.ShouldBe(111); NUnit.Framework.Assert.That(absent.Trace, Is.EqualTo(new[] { "ctor", "before", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            SetterPhaseSets.FailName = true; try { ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize<SetterPhaseSets>("<SetterPhaseSets><Plain>2</Plain><Name>x</Name></SetterPhaseSets>", c)).ShouldBeSameAs(SetterPhaseSets.Failure); NUnit.Framework.Assert.That(SetterPhaseSets.Last!.Trace, Is.EqualTo(new[] { "ctor", "before", "plain", "name" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); SetterPhaseSets.Last.Plain.ShouldBe(2); } finally { SetterPhaseSets.FailName = false; }
            var ordinary = c.GetTypeInfo(typeof(SetterPhaseXmlRequired))!; ordinary.ConstructorParameters.ShouldHaveSingleItem(); ordinary.Properties.Single(p => string.Equals(p.Name, "Name", StringComparison.Ordinal)).IsRequired.ShouldBeTrue();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<SetterPhaseXmlRequired>("<SetterPhaseXmlRequired/>", c)); var q = S.Deserialize<SetterPhaseXmlRequired>("<SetterPhaseXmlRequired><Plain>2</Plain><Name>x</Name></SetterPhaseXmlRequired>", c)!; NUnit.Framework.Assert.That(q.Trace, Is.EqualTo(new[] { "ctor", "before", "plain", "name", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); q.Name.ShouldBe("x");
        }
    }
    private static XmlTypeInfo Copy(XmlTypeInfo i, IEnumerable<XmlPropertyInfo> members, Func<object?[], object> creator) => new(i.Type, i.RootName.Name, null, members, i.RootName.Namespace, i.OnSerializing, i.OnSerialized, i.OnDeserializing, i.OnDeserialized, i.UnmappedMemberHandling, creator, i.ConstructorParameters, i.ConstructorParameterDefaults);
    private sealed class RequiredSetterStringConverter : XmlConverter<string> { public int Reads; public readonly ApplicationException Failure = new("converter"); public override string Read(global::CoreXml.CoreXmlReader r, XmlSerializerOptions o) { Reads++; throw Failure; } public override void Write(global::CoreXml.CoreXmlWriter w, string v, XmlSerializerOptions o) => w.WriteString(v); }
    private sealed class RequiredSetterRootConverter : XmlConverter<RequiredSetterAttribute> { public int Reads; public readonly ApplicationException Failure = new("root converter"); public override RequiredSetterAttribute Read(global::CoreXml.CoreXmlReader r, XmlSerializerOptions o) { Reads++; throw Failure; } public override void Write(global::CoreXml.CoreXmlWriter w, RequiredSetterAttribute v, XmlSerializerOptions o) => throw new NotSupportedException(); }
    private sealed class RequiredSetterSource : Stream
    {
        public readonly IOException Failure = new("source"); public bool Disposed; public override int Read(byte[] b, int o, int n) => throw Failure; public override int Read(Span<byte> b) => throw Failure; protected override void Dispose(bool d) { Disposed = true; base.Dispose(d); } public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false; public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); } public override void Flush() => throw new NotSupportedException(); public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException(); public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int n) => throw new NotSupportedException();
    }
}


[XmlRoot("packet", Namespace = "urn:p")]
public sealed class RequiredSetterPacket : RequiredSetterMiddle, IXmlOnDeserializing, IXmlOnDeserialized, IDisposable
{
    public static int Created; public static string? Phase; public static RequiredSetterPacket? Last; public static readonly ApplicationException Failure = new("owned phase");
    private string? text = "seed", two = "seed-two";
    public RequiredSetterPacket(int id = 7) : base(id) { Hit("ctor"); }
    [XmlElement("wire", Namespace = "urn:n"), XmlPropertyOrder(-1)] public required string? @event { get => text; set { Hit("event"); text = value; } }
    public string? Two { get => two; set { Hit("two"); two = value; } }
    public void OnDeserializing() { Hit("before"); one = "before"; } public void OnDeserialized() => Hit("after"); public void Dispose() => Disposed = true;
}
public abstract class RequiredSetterBase
{
    protected string? one = "seed-one"; private bool alpha = true;
    protected RequiredSetterBase(int id) { Id = id; Interlocked.Increment(ref RequiredSetterPacket.Created); RequiredSetterPacket.Last = (RequiredSetterPacket)this; Hit("base"); }
    [XmlAttribute("id")] public int Id { get; }
    public required bool Alpha { get => alpha; set { Hit("alpha"); alpha = value; } }
    public string? One { get => one; set { Hit("one"); one = value; } }
    [XmlIgnore] public List<string> Trace { get; } = new(); [XmlIgnore] public bool Disposed { get; protected set; }
    protected void Hit(string phase) { Trace.Add(phase); if (string.Equals(RequiredSetterPacket.Phase, phase, StringComparison.Ordinal)) throw RequiredSetterPacket.Failure; }
}
public class RequiredSetterMiddle : RequiredSetterBase
{
    private int beta = 99; protected RequiredSetterMiddle(int id) : base(id) { Hit("middle"); }
    public int Beta { get => beta; init { Hit("beta"); beta = value; } }
}
public abstract class RequiredSetterIdBase(int id) { [XmlAttribute("id")] public int Id { get; } = id; }
public sealed class RequiredSetterAttribute(int id) : RequiredSetterIdBase(id) { [XmlAttribute("value")] public required string? Value { get; set; } }
public sealed class RequiredSetterText(int id) : RequiredSetterIdBase(id) { [XmlText] public required string Value { get; set; } }
public sealed class RequiredSetterNullableText(int id) : RequiredSetterIdBase(id) { [XmlText] public required int? Value { get; set; } }
public sealed class RequiredSetterNonNullable(int id) : RequiredSetterIdBase(id) { public required string Value { get; set; } }
public abstract class RequiredSetterRequiredIdBase(int id) { [XmlAttribute("id"), XmlRequired] public int Id { get; } = id; }
public sealed class RequiredSetterExplicit(int id) : RequiredSetterRequiredIdBase(id) { public required string? Value { get; set; } }
[XmlSerializable(typeof(SetterPhaseSets)), XmlSerializable(typeof(SetterPhaseXmlRequired)), XmlSerializable(typeof(RequiredSetterPacket)), XmlSerializable(typeof(RequiredSetterAttribute)), XmlSerializable(typeof(RequiredSetterText)), XmlSerializable(typeof(RequiredSetterNullableText)), XmlSerializable(typeof(RequiredSetterNonNullable)), XmlSerializable(typeof(RequiredSetterExplicit))] public partial class RequiredSetterDefault : XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(SetterPhaseSets)), XmlSerializable(typeof(SetterPhaseXmlRequired)), XmlSerializable(typeof(RequiredSetterPacket)), XmlSerializable(typeof(RequiredSetterAttribute)), XmlSerializable(typeof(RequiredSetterText)), XmlSerializable(typeof(RequiredSetterNullableText)), XmlSerializable(typeof(RequiredSetterNonNullable)), XmlSerializable(typeof(RequiredSetterExplicit))] public partial class RequiredSetterMetadata : XmlSerializerContext;

public sealed class SetterPhaseSets : IXmlOnDeserializing, IXmlOnDeserialized
{
    public static SetterPhaseSets? Last; public static bool FailName; public static readonly ApplicationException Failure = new("ordinary setter"); private string? name = "seed"; private int plain = 99;
    [System.Diagnostics.CodeAnalysis.SetsRequiredMembers] public SetterPhaseSets(int id = 7) { Id = id; Last = this; Trace.Add("ctor"); } public int Id { get; }
    public required string? Name { get => name; set { Trace.Add("name"); if (FailName) throw Failure; name = value; } }
    public int Plain { get => plain; set { Trace.Add("plain"); plain = value; } } [XmlIgnore] public List<string> Trace { get; } = [];
    public void OnDeserializing() { Trace.Add("before"); plain = 111; } public void OnDeserialized() => Trace.Add("after");
}
public sealed class SetterPhaseXmlRequired : IXmlOnDeserializing, IXmlOnDeserialized
{
    private string? name = "seed"; private int plain = 99; public SetterPhaseXmlRequired(int id = 7) { Id = id; Trace.Add("ctor"); } public int Id { get; }
    [XmlRequired] public string? Name { get => name; set { Trace.Add("name"); name = value; } } public int Plain { get => plain; set { Trace.Add("plain"); plain = value; } }
    [XmlIgnore] public List<string> Trace { get; } = []; public void OnDeserializing() { Trace.Add("before"); plain = 111; } public void OnDeserialized() => Trace.Add("after");
}
