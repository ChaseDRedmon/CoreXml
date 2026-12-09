using System.Collections.Concurrent;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class RequiredSetterConstructorTests
{
    private const string Wire = "<p:packet xmlns:p='urn:p' id='3'><One>one</One><n:wire xmlns:n='urn:n'>A&amp;B</n:wire><Alpha>false</Alpha><Two>two</Two></p:packet>";
    private const string Minimal = "<p:packet xmlns:p='urn:p'><Alpha>false</Alpha><n:wire xmlns:n='urn:n'/></p:packet>";
    private static XmlSerializerContext[] Contexts() => [new RequiredSetterDefault(), new RequiredSetterMetadata()];
    private static void Value(RequiredSetterPacket? p)
    {
        Assert.NotNull(p); Assert.Equal(3, p.Id); Assert.False(p.Alpha); Assert.Equal(0, p.Beta); Assert.Equal("A&B", p.@event); Assert.Equal("one", p.One); Assert.Equal("two", p.Two);
        Assert.Equal(new[] { "base", "middle", "ctor", "alpha", "beta", "event", "before", "one", "two", "after" }, p.Trace, StringComparer.Ordinal);
    }
    [Fact]
    public void Required_setters_join_optional_init_in_global_Ordinal_slots_without_replay_across_public_transports()
    {
        RequiredSetterPacket.Phase = null;
        foreach (var c in Contexts())
        {
            int before = RequiredSetterPacket.Created; var info = c.GetTypeInfo(typeof(RequiredSetterPacket))!; Assert.Equal(before, RequiredSetterPacket.Created); Assert.Null(info.CreateObject); Assert.NotNull(info.CreateObjectWithArgs);
            Assert.Equal(new[] { "id", "Alpha", "Beta", "wire" }, info.ConstructorParameters.Select(p => p.Name), StringComparer.Ordinal); Assert.Equal(new object?[] { 7, false, 0, null }, info.ConstructorParameterDefaults); Assert.All(info.ConstructorParameters.Where(p => p.Name is "id" or "Beta"), p => Assert.Null(p.Set)); Assert.All(info.ConstructorParameters.Where(p => p.Name is "Alpha" or "wire"), p => Assert.NotNull(p.Set)); Assert.Equal(2, info.Properties.Count(p => p.IsRequired)); Assert.Single(Assert.Single(typeof(RequiredSetterPacket).GetConstructors()).GetParameters());
            Value(S.Deserialize<RequiredSetterPacket>(Wire, c)); Value(Assert.IsType<RequiredSetterPacket>(S.Deserialize(Wire, typeof(RequiredSetterPacket), c))); Value(S.Deserialize<RequiredSetterPacket>(Wire.AsSpan(), c)); Value(Assert.IsType<RequiredSetterPacket>(S.Deserialize(Wire.AsSpan(), typeof(RequiredSetterPacket), c)));
            byte[] bytes = Encoding.UTF8.GetBytes(Wire); Value(S.Deserialize<RequiredSetterPacket>(bytes.AsSpan(), c)); Value(Assert.IsType<RequiredSetterPacket>(S.Deserialize(bytes.AsSpan(), typeof(RequiredSetterPacket), c))); using var stream = new MemoryStream(bytes); Value(S.Deserialize<RequiredSetterPacket>(stream, c)); Assert.True(stream.CanRead); Value(Assert.IsType<RequiredSetterPacket>(S.Deserialize(Wire, new XmlSerializerOptions(), info)));
            Assert.Equal(before + 8, RequiredSetterPacket.Created); var p = S.Deserialize<RequiredSetterPacket>(Minimal, c)!; Assert.Equal(7, p.Id); Assert.Equal(0, p.Beta); Assert.Equal("", p.@event); Assert.Equal("before", p.One); Assert.Equal("seed-two", p.Two); Assert.Equal(new[] { "base", "middle", "ctor", "alpha", "beta", "event", "before", "after" }, p.Trace, StringComparer.Ordinal);
        }
        Assert.Throws<NotSupportedException>(() => S.Deserialize<RequiredSetterPacket>(Minimal));
    }
    [Fact]
    public void Required_duplicate_security_converter_and_source_faults_precede_creation_and_preserve_explicit_authority()
    {
        RequiredSetterPacket.Phase = null;
        foreach (var c in Contexts())
        {
            var info = c.GetTypeInfo(typeof(RequiredSetterPacket))!; int before = RequiredSetterPacket.Created;
            foreach (string xml in new[] { "<p:packet xmlns:p='urn:p'/>", "<p:packet xmlns:p='urn:p'><Alpha>false</Alpha></p:packet>", Minimal.Replace("</p:packet>", "<Alpha>true</Alpha></p:packet>"), "<!DOCTYPE packet [<!ENTITY x 'x'>]>" + Minimal }) Assert.Throws<XmlProcessingException>(() => S.Deserialize<RequiredSetterPacket>(xml, c));
            var options = new XmlSerializerOptions { TypeInfoResolver = c, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }; Assert.Throws<XmlProcessingException>(() => S.Deserialize<RequiredSetterPacket>(Minimal.Replace("</p:packet>", "<unknown/></p:packet>"), options));
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<RequiredSetterPacket>(Minimal, new XmlSerializerOptions { TypeInfoResolver = c, MaxCharactersInDocument = 10 }));
            var converter = new RequiredSetterStringConverter(); options = new XmlSerializerOptions { TypeInfoResolver = c }; options.Converters.Add(converter); Assert.Same(converter.Failure, Assert.Throws<ApplicationException>(() => S.Deserialize<RequiredSetterPacket>(Minimal, options))); Assert.Equal(1, converter.Reads);
            using var source = new RequiredSetterSource(); Assert.Same(source.Failure, Assert.Throws<IOException>(() => S.Deserialize<RequiredSetterPacket>(source, c))); Assert.False(source.Disposed); Assert.Equal(before, RequiredSetterPacket.Created);
            int creators = 0; var explicitInfo = Copy(info, info.Properties, args => { creators++; return info.CreateObjectWithArgs!(args); }); Assert.Throws<XmlProcessingException>(() => S.Deserialize("<packet xmlns='urn:p'/>", new XmlSerializerOptions(), explicitInfo)); Assert.Equal(0, creators); Value(Assert.IsType<RequiredSetterPacket>(S.Deserialize(Wire, new XmlSerializerOptions(), explicitInfo))); Assert.Equal(1, creators);
        }
    }
    [Fact]
    public void Whole_required_flag_retains_nil_predicate_attribute_and_Text_write_rules_without_nullable_enforcement()
    {
        RequiredSetterPacket.Phase = null;
        foreach (var c in Contexts())
        {
            var p = S.Deserialize<RequiredSetterPacket>(Minimal.Replace("<n:wire xmlns:n='urn:n'/>", "<n:wire xmlns:n='urn:n' xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>"), c)!; Assert.Null(p.@event);
            var info = c.GetTypeInfo(typeof(RequiredSetterPacket))!; string xml = S.Serialize(p, new XmlSerializerOptions { IgnoreNullValues = true }, info); var element = XDocument.Parse(xml).Root!.Element(XName.Get("wire", "urn:n"))!; Assert.Equal("true", element.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance"))!.Value);
            var members = info.Properties.Select(m => new XmlPropertyInfo(m.Name, m.PropertyType, m.Get, m.Set, m.Kind, m.NamespaceUri, m.IsRequired, m.Order, string.Equals(m.Name, "wire", StringComparison.Ordinal) ? (_, _) => false : null)).ToArray(); var map = info.ConstructorParameters.Select(m => members.Single(n => string.Equals(n.Name, m.Name, StringComparison.Ordinal))).ToArray(); var predicate = new XmlTypeInfo(info.Type, info.RootName.Name, null, members, info.RootName.Namespace, null, null, null, null, null, info.CreateObjectWithArgs!, map, info.ConstructorParameterDefaults); Assert.Throws<XmlProcessingException>(() => S.Serialize(p, new XmlSerializerOptions(), predicate));
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<RequiredSetterPacket>(Minimal.Replace("<Alpha>false</Alpha>", "<Alpha xmlns:i=\'http://www.w3.org/2001/XMLSchema-instance\' i:nil=\'true\'/>"), c));
            Assert.Equal("", S.Deserialize<RequiredSetterAttribute>("<RequiredSetterAttribute value=''/>", c)!.Value); Assert.Throws<XmlProcessingException>(() => S.Deserialize<RequiredSetterAttribute>("<RequiredSetterAttribute/>", c));
            var attrInfo = c.GetTypeInfo(typeof(RequiredSetterAttribute))!; var attribute = (RequiredSetterAttribute)attrInfo.CreateObjectWithArgs!([0, null]); Assert.Throws<XmlProcessingException>(() => S.Serialize(attribute, new XmlSerializerOptions { IgnoreNullValues = true }, attrInfo));
            Assert.Equal("", S.Deserialize<RequiredSetterText>("<RequiredSetterText/>", c)!.Value); Assert.Null(S.Deserialize<RequiredSetterNullableText>("<RequiredSetterNullableText/>", c)!.Value); Assert.Equal(0, S.Deserialize<RequiredSetterNullableText>("<RequiredSetterNullableText>0</RequiredSetterNullableText>", c)!.Value);
            var textInfo = c.GetTypeInfo(typeof(RequiredSetterText))!; Assert.Throws<XmlProcessingException>(() => S.Serialize((RequiredSetterText)textInfo.CreateObjectWithArgs!([0, null]), new XmlSerializerOptions(), textInfo)); Assert.Null(S.Deserialize<RequiredSetterNonNullable>("<RequiredSetterNonNullable><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></RequiredSetterNonNullable>", c)!.Value);
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<RequiredSetterExplicit>("<RequiredSetterExplicit><Value>x</Value></RequiredSetterExplicit>", c)); Assert.Equal("x", S.Deserialize<RequiredSetterExplicit>("<RequiredSetterExplicit id='0'><Value>x</Value></RequiredSetterExplicit>", c)!.Value);
        }
    }
    [Fact]
    public void Base_middle_derived_required_set_optional_init_callback_and_ordinary_faults_keep_exact_identity_and_partial_effects()
    {
        try
        {
            foreach (var c in Contexts()) foreach (string phase in new[] { "base", "middle", "ctor", "alpha", "beta", "event", "before", "one", "two", "after" })
            {
                RequiredSetterPacket.Phase = phase; int before = RequiredSetterPacket.Created; Assert.Same(RequiredSetterPacket.Failure, Assert.Throws<ApplicationException>(() => S.Deserialize<RequiredSetterPacket>(Wire, c))); Assert.Equal(before + 1, RequiredSetterPacket.Created); var last = RequiredSetterPacket.Last!; Assert.Equal(phase, last.Trace.Last()); Assert.False(last.Disposed);
                if (string.Equals(phase, "two", StringComparison.Ordinal)) { Assert.Equal("one", last.One); Assert.Equal("seed-two", last.Two); }
                if (phase is "alpha" or "beta" or "event") Assert.DoesNotContain("before", last.Trace, StringComparer.Ordinal);
            }
        }
        finally { RequiredSetterPacket.Phase = null; }
    }
    [Fact]
    public void Generated_creator_arrays_escape_success_failure_and_concurrent_reads_without_reuse_or_clearing()
    {
        RequiredSetterPacket.Phase = null;
        foreach (var c in Contexts())
        {
            var info = c.GetTypeInfo(typeof(RequiredSetterPacket))!; var arrays = new ConcurrentBag<object?[]>(); var wrapped = Copy(info, info.Properties, args => { arrays.Add(args); return info.CreateObjectWithArgs!(args); });
            Value(Assert.IsType<RequiredSetterPacket>(S.Deserialize(Wire, new XmlSerializerOptions(), wrapped))); RequiredSetterPacket.Phase = "event"; try { Assert.Same(RequiredSetterPacket.Failure, Assert.Throws<ApplicationException>(() => S.Deserialize(Wire, new XmlSerializerOptions(), wrapped))); } finally { RequiredSetterPacket.Phase = null; }
            var options = new XmlSerializerOptions { TypeInfoResolver = c }; Parallel.For(0, 16, _ => Value(Assert.IsType<RequiredSetterPacket>(S.Deserialize(Wire, options, wrapped)))); Assert.Equal(18, arrays.Count); Assert.Equal(18, arrays.Distinct(ReferenceEqualityComparer.Instance).Count()); Assert.All(arrays, a => Assert.Equal(new object?[] { 3, false, 0, "A&B" }, a));
        }
    }
    [Fact]
    public void Explicit_manual_definition_and_root_converter_do_not_inherit_automatic_required_discovery()
    {
        var id = new XmlPropertyInfo("id", typeof(int), o => ((RequiredSetterAttribute)o).Id, null, XmlMemberKind.Attribute); var value = new XmlPropertyInfo("value", typeof(string), o => ((RequiredSetterAttribute)o).Value, null, XmlMemberKind.Attribute);
        var info = new XmlTypeInfo(typeof(RequiredSetterAttribute), "manual", null, [id, value], "", null, null, null, null, null, args => new RequiredSetterAttribute((int)args[0]!) { Value = (string?)args[1] }, [id, value], [3, "manual-default"]); Assert.Equal("manual-default", Assert.IsType<RequiredSetterAttribute>(S.Deserialize("<manual/>", new XmlSerializerOptions(), info)).Value);
        var converter = new RequiredSetterRootConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter); Assert.Throws<XmlProcessingException>(() => S.Deserialize<RequiredSetterAttribute>("<anything/>", options)); Assert.Equal(0, converter.Reads); Assert.Same(converter.Failure, Assert.Throws<ApplicationException>(() => S.Deserialize<RequiredSetterAttribute>("<RequiredSetterAttribute/>", options))); Assert.Equal(1, converter.Reads);
    }
    [Fact]
    public void Genuine_Sets_optional_ordinary_and_nonkeyword_XmlRequired_setters_keep_post_callback_input_order_and_absence()
    {
        foreach (XmlSerializerContext c in new XmlSerializerContext[] { new RequiredSetterDefault(), new RequiredSetterMetadata() })
        {
            var info = c.GetTypeInfo(typeof(SetterPhaseSets))!; Assert.Single(info.ConstructorParameters); Assert.False(info.Properties.Single(p => string.Equals(p.Name, "Name", StringComparison.Ordinal)).IsRequired); Assert.NotNull(info.Properties.Single(p => string.Equals(p.Name, "Name", StringComparison.Ordinal)).Set);
            var p = S.Deserialize<SetterPhaseSets>("<SetterPhaseSets><Plain>2</Plain><Name>x</Name></SetterPhaseSets>", c)!; Assert.Equal(new[] { "ctor", "before", "plain", "name", "after" }, p.Trace, StringComparer.Ordinal); Assert.Equal("x", p.Name);
            var absent = S.Deserialize<SetterPhaseSets>("<SetterPhaseSets/>", c)!; Assert.Equal("seed", absent.Name); Assert.Equal(111, absent.Plain); Assert.Equal(new[] { "ctor", "before", "after" }, absent.Trace, StringComparer.Ordinal);
            SetterPhaseSets.FailName = true; try { Assert.Same(SetterPhaseSets.Failure, Assert.Throws<ApplicationException>(() => S.Deserialize<SetterPhaseSets>("<SetterPhaseSets><Plain>2</Plain><Name>x</Name></SetterPhaseSets>", c))); Assert.Equal(new[] { "ctor", "before", "plain", "name" }, SetterPhaseSets.Last!.Trace, StringComparer.Ordinal); Assert.Equal(2, SetterPhaseSets.Last.Plain); } finally { SetterPhaseSets.FailName = false; }
            var ordinary = c.GetTypeInfo(typeof(SetterPhaseXmlRequired))!; Assert.Single(ordinary.ConstructorParameters); Assert.True(ordinary.Properties.Single(p => string.Equals(p.Name, "Name", StringComparison.Ordinal)).IsRequired);
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<SetterPhaseXmlRequired>("<SetterPhaseXmlRequired/>", c)); var q = S.Deserialize<SetterPhaseXmlRequired>("<SetterPhaseXmlRequired><Plain>2</Plain><Name>x</Name></SetterPhaseXmlRequired>", c)!; Assert.Equal(new[] { "ctor", "before", "plain", "name", "after" }, q.Trace, StringComparer.Ordinal); Assert.Equal("x", q.Name);
        }
    }
    private static XmlTypeInfo Copy(XmlTypeInfo i, IEnumerable<XmlPropertyInfo> members, Func<object?[], object> creator) => new(i.Type, i.RootName.Name, null, members, i.RootName.Namespace, i.OnSerializing, i.OnSerialized, i.OnDeserializing, i.OnDeserialized, i.UnmappedMemberHandling, creator, i.ConstructorParameters, i.ConstructorParameterDefaults);
    private sealed class RequiredSetterStringConverter : XmlConverter<string> { public int Reads; public readonly ApplicationException Failure = new("converter"); public override string Read(global::System.Text.Xml.CoreXmlReader r, XmlSerializerOptions o) { Reads++; throw Failure; } public override void Write(global::System.Text.Xml.CoreXmlWriter w, string v, XmlSerializerOptions o) => w.WriteString(v); }
    private sealed class RequiredSetterRootConverter : XmlConverter<RequiredSetterAttribute> { public int Reads; public readonly ApplicationException Failure = new("root converter"); public override RequiredSetterAttribute Read(global::System.Text.Xml.CoreXmlReader r, XmlSerializerOptions o) { Reads++; throw Failure; } public override void Write(global::System.Text.Xml.CoreXmlWriter w, RequiredSetterAttribute v, XmlSerializerOptions o) => throw new NotSupportedException(); }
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
