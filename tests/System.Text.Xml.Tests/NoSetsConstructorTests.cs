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

public sealed class NoSetsConstructorTests
{
    private const string Wire = "<p:packet xmlns:p='urn:p' id='3'><One>one</One><n:wire xmlns:n='urn:n'>A&amp;B</n:wire><Alpha>false</Alpha><Two>two</Two></p:packet>";
    private const string Minimal = "<p:packet xmlns:p='urn:p'><Alpha>false</Alpha><n:wire xmlns:n='urn:n'/></p:packet>";
    private static XmlSerializerContext[] Contexts() => [new NoSetsDefault(), new NoSetsMetadata()];
    private static void Value(NoSetsPacket? p)
    {
        Assert.NotNull(p); Assert.Equal(3, p.Id); Assert.False(p.Alpha); Assert.Equal(0, p.Beta); Assert.Equal("A&B", p.@event); Assert.Equal("one", p.One); Assert.Equal("two", p.Two);
        Assert.Equal(new[] { "ctor", "alpha", "beta", "event", "before", "one", "two", "after" }, p.Trace, StringComparer.Ordinal);
    }
    [Fact]
    public void Source_required_init_uses_existing_logical_slots_and_all_public_transports_with_ordinary_read_order()
    {
        NoSetsPacket.Phase = null;
        foreach (var c in Contexts())
        {
            int before = NoSetsPacket.Created; var info = c.GetTypeInfo(typeof(NoSetsPacket))!; Assert.Equal(before, NoSetsPacket.Created); Assert.Null(info.CreateObject); Assert.NotNull(info.CreateObjectWithArgs);
            Assert.Equal(new[] { "id", "Alpha", "Beta", "wire" }, info.ConstructorParameters.Select(p => p.Name), StringComparer.Ordinal); Assert.Equal(new object?[] { 7, false, 0, null }, info.ConstructorParameterDefaults); Assert.All(info.ConstructorParameters, p => Assert.Null(p.Set)); Assert.Equal(2, info.Properties.Count(p => p.IsRequired)); Assert.Single(Assert.Single(typeof(NoSetsPacket).GetConstructors()).GetParameters());
            Value(S.Deserialize<NoSetsPacket>(Wire, c)); Value(Assert.IsType<NoSetsPacket>(S.Deserialize(Wire, typeof(NoSetsPacket), c))); Value(S.Deserialize<NoSetsPacket>(Wire.AsSpan(), c)); Value(Assert.IsType<NoSetsPacket>(S.Deserialize(Wire.AsSpan(), typeof(NoSetsPacket), c)));
            byte[] bytes = Encoding.UTF8.GetBytes(Wire); Value(S.Deserialize<NoSetsPacket>(bytes.AsSpan(), c)); Value(Assert.IsType<NoSetsPacket>(S.Deserialize(bytes.AsSpan(), typeof(NoSetsPacket), c))); using var stream = new MemoryStream(bytes); Value(S.Deserialize<NoSetsPacket>(stream, c)); Assert.True(stream.CanRead); Value(Assert.IsType<NoSetsPacket>(S.Deserialize(Wire, new XmlSerializerOptions(), info)));
            Assert.Equal(before + 8, NoSetsPacket.Created); var p = S.Deserialize<NoSetsPacket>(Minimal, c)!; Assert.Equal(7, p.Id); Assert.Equal(0, p.Beta); Assert.Equal("", p.@event); Assert.Equal("before", p.One); Assert.Equal("seed-two", p.Two); Assert.Equal(new[] { "ctor", "alpha", "beta", "event", "before", "after" }, p.Trace, StringComparer.Ordinal);
        }
        Assert.Throws<NotSupportedException>(() => S.Deserialize<NoSetsPacket>(Minimal));
    }
    [Fact]
    public void Required_duplicate_security_converter_and_source_faults_precede_creation_and_preserve_explicit_authority()
    {
        NoSetsPacket.Phase = null;
        foreach (var c in Contexts())
        {
            var info = c.GetTypeInfo(typeof(NoSetsPacket))!; int before = NoSetsPacket.Created;
            foreach (string xml in new[] { "<p:packet xmlns:p='urn:p'/>", "<p:packet xmlns:p='urn:p'><Alpha>false</Alpha></p:packet>", Minimal.Replace("</p:packet>", "<Alpha>true</Alpha></p:packet>"), "<!DOCTYPE packet [<!ENTITY x 'x'>]>" + Minimal }) Assert.Throws<XmlProcessingException>(() => S.Deserialize<NoSetsPacket>(xml, c));
            var options = new XmlSerializerOptions { TypeInfoResolver = c, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }; Assert.Throws<XmlProcessingException>(() => S.Deserialize<NoSetsPacket>(Minimal.Replace("</p:packet>", "<unknown/></p:packet>"), options));
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<NoSetsPacket>(Minimal, new XmlSerializerOptions { TypeInfoResolver = c, MaxCharactersInDocument = 10 }));
            var converter = new NoSetsStringConverter(); options = new XmlSerializerOptions { TypeInfoResolver = c }; options.Converters.Add(converter); Assert.Same(converter.Failure, Assert.Throws<ApplicationException>(() => S.Deserialize<NoSetsPacket>(Minimal, options))); Assert.Equal(1, converter.Reads);
            using var source = new NoSetsSource(); Assert.Same(source.Failure, Assert.Throws<IOException>(() => S.Deserialize<NoSetsPacket>(source, c))); Assert.False(source.Disposed); Assert.Equal(before, NoSetsPacket.Created);
            int creators = 0; var explicitInfo = Copy(info, info.Properties, args => { creators++; return info.CreateObjectWithArgs!(args); }); Assert.Throws<XmlProcessingException>(() => S.Deserialize("<packet xmlns='urn:p'/>", new XmlSerializerOptions(), explicitInfo)); Assert.Equal(0, creators); Value(Assert.IsType<NoSetsPacket>(S.Deserialize(Wire, new XmlSerializerOptions(), explicitInfo))); Assert.Equal(1, creators);
        }
    }
    [Fact]
    public void Whole_required_flag_retains_nil_predicate_attribute_and_Text_write_rules_without_nullable_enforcement()
    {
        NoSetsPacket.Phase = null;
        foreach (var c in Contexts())
        {
            var p = S.Deserialize<NoSetsPacket>(Minimal.Replace("<n:wire xmlns:n='urn:n'/>", "<n:wire xmlns:n='urn:n' xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>"), c)!; Assert.Null(p.@event);
            var info = c.GetTypeInfo(typeof(NoSetsPacket))!; string xml = S.Serialize(p, new XmlSerializerOptions { IgnoreNullValues = true }, info); var element = XDocument.Parse(xml).Root!.Element(XName.Get("wire", "urn:n"))!; Assert.Equal("true", element.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance"))!.Value);
            var members = info.Properties.Select(m => new XmlPropertyInfo(m.Name, m.PropertyType, m.Get, m.Set, m.Kind, m.NamespaceUri, m.IsRequired, m.Order, string.Equals(m.Name, "wire", StringComparison.Ordinal) ? (_, _) => false : null)).ToArray(); var map = info.ConstructorParameters.Select(m => members.Single(n => string.Equals(n.Name, m.Name, StringComparison.Ordinal))).ToArray(); var predicate = new XmlTypeInfo(info.Type, info.RootName.Name, null, members, info.RootName.Namespace, null, null, null, null, null, info.CreateObjectWithArgs!, map, info.ConstructorParameterDefaults); Assert.Throws<XmlProcessingException>(() => S.Serialize(p, new XmlSerializerOptions(), predicate));
            Assert.Equal("", S.Deserialize<NoSetsAttribute>("<NoSetsAttribute value=''/>", c)!.Value); Assert.Throws<XmlProcessingException>(() => S.Deserialize<NoSetsAttribute>("<NoSetsAttribute/>", c));
            var attrInfo = c.GetTypeInfo(typeof(NoSetsAttribute))!; var attribute = (NoSetsAttribute)attrInfo.CreateObjectWithArgs!([0, null]); Assert.Throws<XmlProcessingException>(() => S.Serialize(attribute, new XmlSerializerOptions { IgnoreNullValues = true }, attrInfo));
            Assert.Equal("", S.Deserialize<NoSetsText>("<NoSetsText/>", c)!.Value); Assert.Null(S.Deserialize<NoSetsNullableText>("<NoSetsNullableText/>", c)!.Value); Assert.Equal(0, S.Deserialize<NoSetsNullableText>("<NoSetsNullableText>0</NoSetsNullableText>", c)!.Value);
            var textInfo = c.GetTypeInfo(typeof(NoSetsText))!; Assert.Throws<XmlProcessingException>(() => S.Serialize((NoSetsText)textInfo.CreateObjectWithArgs!([0, null]), new XmlSerializerOptions(), textInfo)); Assert.Null(S.Deserialize<NoSetsNonNullable>("<NoSetsNonNullable><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></NoSetsNonNullable>", c)!.Value);
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<NoSetsExplicit>("<NoSetsExplicit><Value>x</Value></NoSetsExplicit>", c)); Assert.Equal("x", S.Deserialize<NoSetsExplicit>("<NoSetsExplicit id='0'><Value>x</Value></NoSetsExplicit>", c)!.Value);
        }
    }
    [Fact]
    public void Direct_creator_initializer_callback_and_ordinary_faults_keep_identity_partial_effects_and_no_disposal()
    {
        try
        {
            foreach (var c in Contexts()) foreach (string phase in new[] { "ctor", "alpha", "beta", "event", "before", "one", "two", "after" })
            {
                NoSetsPacket.Phase = phase; int before = NoSetsPacket.Created; Assert.Same(NoSetsPacket.Failure, Assert.Throws<ApplicationException>(() => S.Deserialize<NoSetsPacket>(Wire, c))); Assert.Equal(before + 1, NoSetsPacket.Created); var last = NoSetsPacket.Last!; Assert.Equal(phase, last.Trace.Last()); Assert.False(last.Disposed);
                if (string.Equals(phase, "two", StringComparison.Ordinal)) { Assert.Equal("one", last.One); Assert.Equal("seed-two", last.Two); }
                if (phase is "alpha" or "beta" or "event") Assert.DoesNotContain("before", last.Trace, StringComparer.Ordinal);
            }
        }
        finally { NoSetsPacket.Phase = null; }
    }
    [Fact]
    public void Generated_creator_arrays_escape_success_failure_and_concurrent_reads_without_reuse_or_clearing()
    {
        NoSetsPacket.Phase = null;
        foreach (var c in Contexts())
        {
            var info = c.GetTypeInfo(typeof(NoSetsPacket))!; var arrays = new ConcurrentBag<object?[]>(); var wrapped = Copy(info, info.Properties, args => { arrays.Add(args); return info.CreateObjectWithArgs!(args); });
            Value(Assert.IsType<NoSetsPacket>(S.Deserialize(Wire, new XmlSerializerOptions(), wrapped))); NoSetsPacket.Phase = "event"; try { Assert.Same(NoSetsPacket.Failure, Assert.Throws<ApplicationException>(() => S.Deserialize(Wire, new XmlSerializerOptions(), wrapped))); } finally { NoSetsPacket.Phase = null; }
            var options = new XmlSerializerOptions { TypeInfoResolver = c }; Parallel.For(0, 16, _ => Value(Assert.IsType<NoSetsPacket>(S.Deserialize(Wire, options, wrapped)))); Assert.Equal(18, arrays.Count); Assert.Equal(18, arrays.Distinct(ReferenceEqualityComparer.Instance).Count()); Assert.All(arrays, a => Assert.Equal(new object?[] { 3, false, 0, "A&B" }, a));
        }
    }
    [Fact]
    public void Explicit_manual_definition_and_root_converter_do_not_inherit_automatic_required_discovery()
    {
        var id = new XmlPropertyInfo("id", typeof(int), o => ((NoSetsAttribute)o).Id, null, XmlMemberKind.Attribute); var value = new XmlPropertyInfo("value", typeof(string), o => ((NoSetsAttribute)o).Value, null, XmlMemberKind.Attribute);
        var info = new XmlTypeInfo(typeof(NoSetsAttribute), "manual", null, [id, value], "", null, null, null, null, null, args => new NoSetsAttribute((int)args[0]!) { Value = (string?)args[1] }, [id, value], [3, "manual-default"]); Assert.Equal("manual-default", Assert.IsType<NoSetsAttribute>(S.Deserialize("<manual/>", new XmlSerializerOptions(), info)).Value);
        var converter = new NoSetsRootConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter); Assert.Throws<XmlProcessingException>(() => S.Deserialize<NoSetsAttribute>("<anything/>", options)); Assert.Equal(0, converter.Reads); Assert.Same(converter.Failure, Assert.Throws<ApplicationException>(() => S.Deserialize<NoSetsAttribute>("<NoSetsAttribute/>", options))); Assert.Equal(1, converter.Reads);
    }
    private static XmlTypeInfo Copy(XmlTypeInfo i, IEnumerable<XmlPropertyInfo> members, Func<object?[], object> creator) => new(i.Type, i.RootName.Name, null, members, i.RootName.Namespace, i.OnSerializing, i.OnSerialized, i.OnDeserializing, i.OnDeserialized, i.UnmappedMemberHandling, creator, i.ConstructorParameters, i.ConstructorParameterDefaults);
    private sealed class NoSetsStringConverter : XmlConverter<string> { public int Reads; public readonly ApplicationException Failure = new("converter"); public override string Read(global::System.Text.Xml.CoreXmlReader r, XmlSerializerOptions o) { Reads++; throw Failure; } public override void Write(global::System.Text.Xml.CoreXmlWriter w, string v, XmlSerializerOptions o) => w.WriteString(v); }
    private sealed class NoSetsRootConverter : XmlConverter<NoSetsAttribute> { public int Reads; public readonly ApplicationException Failure = new("root converter"); public override NoSetsAttribute Read(global::System.Text.Xml.CoreXmlReader r, XmlSerializerOptions o) { Reads++; throw Failure; } public override void Write(global::System.Text.Xml.CoreXmlWriter w, NoSetsAttribute v, XmlSerializerOptions o) => throw new NotSupportedException(); }
    private sealed class NoSetsSource : Stream
    {
        public readonly IOException Failure = new("source"); public bool Disposed; public override int Read(byte[] b, int o, int n) => throw Failure; public override int Read(Span<byte> b) => throw Failure; protected override void Dispose(bool d) { Disposed = true; base.Dispose(d); } public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false; public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); } public override void Flush() => throw new NotSupportedException(); public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException(); public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int n) => throw new NotSupportedException();
    }
}

[XmlRoot("packet", Namespace = "urn:p")]
public sealed class NoSetsPacket : IXmlOnDeserializing, IXmlOnDeserialized, IDisposable
{
    public static int Created; public static string? Phase; public static NoSetsPacket? Last; public static readonly ApplicationException Failure = new("owned phase"); private bool alpha = true; private int beta = 99; private string? text = "seed", one = "seed-one", two = "seed-two";
    public NoSetsPacket(int id = 7) { Id = id; Interlocked.Increment(ref Created); Last = this; Hit("ctor"); }
    [XmlAttribute("id")] public int Id { get; }
    public required bool Alpha { get => alpha; init { Hit("alpha"); alpha = value; } }
    public int Beta { get => beta; init { Hit("beta"); beta = value; } }
    [XmlElement("wire", Namespace = "urn:n"), XmlPropertyOrder(-1)] public required string? @event { get => text; init { Hit("event"); text = value; } }
    public string? One { get => one; set { Hit("one"); one = value; } } public string? Two { get => two; set { Hit("two"); two = value; } }
    [XmlIgnore] public List<string> Trace { get; } = new(); [XmlIgnore] public bool Disposed { get; private set; }
    private void Hit(string phase) { Trace.Add(phase); if (string.Equals(Phase, phase, StringComparison.Ordinal)) throw Failure; } public void OnDeserializing() { Hit("before"); one = "before"; } public void OnDeserialized() => Hit("after"); public void Dispose() => Disposed = true;
}
public sealed class NoSetsAttribute(int id) { [XmlAttribute("id")] public int Id { get; } = id; [XmlAttribute("value")] public required string? Value { get; init; } }
public sealed class NoSetsText(int id) { [XmlAttribute("id")] public int Id { get; } = id; [XmlText] public required string Value { get; init; } }
public sealed class NoSetsNullableText(int id) { [XmlAttribute("id")] public int Id { get; } = id; [XmlText] public required int? Value { get; init; } }
public sealed class NoSetsNonNullable(int id) { public int Id { get; } = id; public required string Value { get; init; } }
public sealed class NoSetsExplicit(int id) { [XmlAttribute("id"), XmlRequired] public int Id { get; } = id; public required string? Value { get; init; } }
[XmlSerializable(typeof(NoSetsPacket)), XmlSerializable(typeof(NoSetsAttribute)), XmlSerializable(typeof(NoSetsText)), XmlSerializable(typeof(NoSetsNullableText)), XmlSerializable(typeof(NoSetsNonNullable)), XmlSerializable(typeof(NoSetsExplicit))] public partial class NoSetsDefault : XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(NoSetsPacket)), XmlSerializable(typeof(NoSetsAttribute)), XmlSerializable(typeof(NoSetsText)), XmlSerializable(typeof(NoSetsNullableText)), XmlSerializable(typeof(NoSetsNonNullable)), XmlSerializable(typeof(NoSetsExplicit))] public partial class NoSetsMetadata : XmlSerializerContext;
