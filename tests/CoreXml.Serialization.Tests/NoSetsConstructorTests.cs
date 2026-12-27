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
public sealed class NoSetsConstructorTests
{
    private const string Wire = "<p:packet xmlns:p='urn:p' id='3'><One>one</One><n:wire xmlns:n='urn:n'>A&amp;B</n:wire><Alpha>false</Alpha><Two>two</Two></p:packet>";
    private const string Minimal = "<p:packet xmlns:p='urn:p'><Alpha>false</Alpha><n:wire xmlns:n='urn:n'/></p:packet>";
    private static XmlSerializerContext[] Contexts() => [new NoSetsDefault(), new NoSetsMetadata()];
    private static void Value(NoSetsPacket? p)
    {
        p.ShouldNotBeNull(); p.Id.ShouldBe(3); p.Alpha.ShouldBeFalse(); p.Beta.ShouldBe(0); p.@event.ShouldBe("A&B"); p.One.ShouldBe("one"); p.Two.ShouldBe("two");
        NUnit.Framework.Assert.That(p.Trace, Is.EqualTo(new[] { "ctor", "alpha", "beta", "event", "before", "one", "two", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }
    [Test]
    public void Source_required_init_uses_existing_logical_slots_and_all_public_transports_with_ordinary_read_order()
    {
        NoSetsPacket.Phase = null;
        foreach (var c in Contexts())
        {
            int before = NoSetsPacket.Created; var info = c.GetTypeInfo(typeof(NoSetsPacket))!; NoSetsPacket.Created.ShouldBe(before); info.CreateObject.ShouldBeNull(); info.CreateObjectWithArgs.ShouldNotBeNull();
            NUnit.Framework.Assert.That(info.ConstructorParameters.Select(p => p.Name), Is.EqualTo(new[] { "id", "Alpha", "Beta", "wire" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); info.ConstructorParameterDefaults.ShouldBe(new object?[] { 7, false, 0, null }); info.ConstructorParameters.ShouldAllMatch(p => p.Set.ShouldBeNull()); info.Properties.Count(p => p.IsRequired).ShouldBe(2); typeof(NoSetsPacket).GetConstructors().ShouldHaveSingleItem().GetParameters().ShouldHaveSingleItem();
            Value(S.Deserialize<NoSetsPacket>(Wire, c)); Value(S.Deserialize(Wire, typeof(NoSetsPacket), c).ShouldBeOfType<NoSetsPacket>()); Value(S.Deserialize<NoSetsPacket>(Wire.AsSpan(), c)); Value(S.Deserialize(Wire.AsSpan(), typeof(NoSetsPacket), c).ShouldBeOfType<NoSetsPacket>());
            byte[] bytes = Encoding.UTF8.GetBytes(Wire); Value(S.Deserialize<NoSetsPacket>(bytes.AsSpan(), c)); Value(S.Deserialize(bytes.AsSpan(), typeof(NoSetsPacket), c).ShouldBeOfType<NoSetsPacket>()); using var stream = new MemoryStream(bytes); Value(S.Deserialize<NoSetsPacket>(stream, c)); stream.CanRead.ShouldBeTrue(); Value(S.Deserialize(Wire, new XmlSerializerOptions(), info).ShouldBeOfType<NoSetsPacket>());
            NoSetsPacket.Created.ShouldBe(before + 8); var p = S.Deserialize<NoSetsPacket>(Minimal, c)!; p.Id.ShouldBe(7); p.Beta.ShouldBe(0); p.@event.ShouldBe(""); p.One.ShouldBe("before"); p.Two.ShouldBe("seed-two"); NUnit.Framework.Assert.That(p.Trace, Is.EqualTo(new[] { "ctor", "alpha", "beta", "event", "before", "after" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize<NoSetsPacket>(Minimal));
    }
    [Test]
    public void Required_duplicate_security_converter_and_source_faults_precede_creation_and_preserve_explicit_authority()
    {
        NoSetsPacket.Phase = null;
        foreach (var c in Contexts())
        {
            var info = c.GetTypeInfo(typeof(NoSetsPacket))!; int before = NoSetsPacket.Created;
            foreach (string xml in new[] { "<p:packet xmlns:p='urn:p'/>", "<p:packet xmlns:p='urn:p'><Alpha>false</Alpha></p:packet>", Minimal.Replace("</p:packet>", "<Alpha>true</Alpha></p:packet>"), "<!DOCTYPE packet [<!ENTITY x 'x'>]>" + Minimal }) ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<NoSetsPacket>(xml, c));
            var options = new XmlSerializerOptions { TypeInfoResolver = c, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }; ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<NoSetsPacket>(Minimal.Replace("</p:packet>", "<unknown/></p:packet>"), options));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<NoSetsPacket>(Minimal, new XmlSerializerOptions { TypeInfoResolver = c, MaxCharactersInDocument = 10 }));
            var converter = new NoSetsStringConverter(); options = new XmlSerializerOptions { TypeInfoResolver = c }; options.Converters.Add(converter); ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize<NoSetsPacket>(Minimal, options)).ShouldBeSameAs(converter.Failure); converter.Reads.ShouldBe(1);
            using var source = new NoSetsSource(); ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => S.Deserialize<NoSetsPacket>(source, c)).ShouldBeSameAs(source.Failure); source.Disposed.ShouldBeFalse(); NoSetsPacket.Created.ShouldBe(before);
            int creators = 0; var explicitInfo = Copy(info, info.Properties, args => { creators++; return info.CreateObjectWithArgs!(args); }); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize("<packet xmlns='urn:p'/>", new XmlSerializerOptions(), explicitInfo)); creators.ShouldBe(0); Value(S.Deserialize(Wire, new XmlSerializerOptions(), explicitInfo).ShouldBeOfType<NoSetsPacket>()); creators.ShouldBe(1);
        }
    }
    [Test]
    public void Whole_required_flag_retains_nil_predicate_attribute_and_Text_write_rules_without_nullable_enforcement()
    {
        NoSetsPacket.Phase = null;
        foreach (var c in Contexts())
        {
            var p = S.Deserialize<NoSetsPacket>(Minimal.Replace("<n:wire xmlns:n='urn:n'/>", "<n:wire xmlns:n='urn:n' xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>"), c)!; p.@event.ShouldBeNull();
            var info = c.GetTypeInfo(typeof(NoSetsPacket))!; string xml = S.Serialize(p, new XmlSerializerOptions { IgnoreNullValues = true }, info); var element = XDocument.Parse(xml).Root!.Element(XName.Get("wire", "urn:n"))!; element.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance"))!.Value.ShouldBe("true");
            var members = info.Properties.Select(m => new XmlPropertyInfo(m.Name, m.PropertyType, m.Get, m.Set, m.Kind, m.NamespaceUri, m.IsRequired, m.Order, string.Equals(m.Name, "wire", StringComparison.Ordinal) ? (_, _) => false : null)).ToArray(); var map = info.ConstructorParameters.Select(m => members.Single(n => string.Equals(n.Name, m.Name, StringComparison.Ordinal))).ToArray(); var predicate = new XmlTypeInfo(info.Type, info.RootName.Name, null, members, info.RootName.Namespace, null, null, null, null, null, info.CreateObjectWithArgs!, map, info.ConstructorParameterDefaults); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(p, new XmlSerializerOptions(), predicate));
            S.Deserialize<NoSetsAttribute>("<NoSetsAttribute value=''/>", c)!.Value.ShouldBe(""); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<NoSetsAttribute>("<NoSetsAttribute/>", c));
            var attrInfo = c.GetTypeInfo(typeof(NoSetsAttribute))!; var attribute = (NoSetsAttribute)attrInfo.CreateObjectWithArgs!([0, null]); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(attribute, new XmlSerializerOptions { IgnoreNullValues = true }, attrInfo));
            S.Deserialize<NoSetsText>("<NoSetsText/>", c)!.Value.ShouldBe(""); S.Deserialize<NoSetsNullableText>("<NoSetsNullableText/>", c)!.Value.ShouldBeNull(); S.Deserialize<NoSetsNullableText>("<NoSetsNullableText>0</NoSetsNullableText>", c)!.Value.ShouldBe(0);
            var textInfo = c.GetTypeInfo(typeof(NoSetsText))!; ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize((NoSetsText)textInfo.CreateObjectWithArgs!([0, null]), new XmlSerializerOptions(), textInfo)); S.Deserialize<NoSetsNonNullable>("<NoSetsNonNullable><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></NoSetsNonNullable>", c)!.Value.ShouldBeNull();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<NoSetsExplicit>("<NoSetsExplicit><Value>x</Value></NoSetsExplicit>", c)); S.Deserialize<NoSetsExplicit>("<NoSetsExplicit id='0'><Value>x</Value></NoSetsExplicit>", c)!.Value.ShouldBe("x");
        }
    }
    [Test]
    public void Direct_creator_initializer_callback_and_ordinary_faults_keep_identity_partial_effects_and_no_disposal()
    {
        try
        {
            foreach (var c in Contexts()) foreach (string phase in new[] { "ctor", "alpha", "beta", "event", "before", "one", "two", "after" })
            {
                NoSetsPacket.Phase = phase; int before = NoSetsPacket.Created; ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize<NoSetsPacket>(Wire, c)).ShouldBeSameAs(NoSetsPacket.Failure); NoSetsPacket.Created.ShouldBe(before + 1); var last = NoSetsPacket.Last!; last.Trace.Last().ShouldBe(phase); last.Disposed.ShouldBeFalse();
                if (string.Equals(phase, "two", StringComparison.Ordinal)) { last.One.ShouldBe("one"); last.Two.ShouldBe("seed-two"); }
                if (phase is "alpha" or "beta" or "event") last.Trace.Contains("before", StringComparer.Ordinal).ShouldBeFalse();
            }
        }
        finally { NoSetsPacket.Phase = null; }
    }
    [Test]
    public void Generated_creator_arrays_escape_success_failure_and_concurrent_reads_without_reuse_or_clearing()
    {
        NoSetsPacket.Phase = null;
        foreach (var c in Contexts())
        {
            var info = c.GetTypeInfo(typeof(NoSetsPacket))!; var arrays = new ConcurrentBag<object?[]>(); var wrapped = Copy(info, info.Properties, args => { arrays.Add(args); return info.CreateObjectWithArgs!(args); });
            Value(S.Deserialize(Wire, new XmlSerializerOptions(), wrapped).ShouldBeOfType<NoSetsPacket>()); NoSetsPacket.Phase = "event"; try { ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize(Wire, new XmlSerializerOptions(), wrapped)).ShouldBeSameAs(NoSetsPacket.Failure); } finally { NoSetsPacket.Phase = null; }
            var options = new XmlSerializerOptions { TypeInfoResolver = c }; Parallel.For(0, 16, _ => Value(S.Deserialize(Wire, options, wrapped).ShouldBeOfType<NoSetsPacket>())); arrays.Count.ShouldBe(18); arrays.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(18); arrays.ShouldAllMatch(a => a.ShouldBe(new object?[] { 3, false, 0, "A&B" }));
        }
    }
    [Test]
    public void Explicit_manual_definition_and_root_converter_do_not_inherit_automatic_required_discovery()
    {
        var id = new XmlPropertyInfo("id", typeof(int), o => ((NoSetsAttribute)o).Id, null, XmlMemberKind.Attribute); var value = new XmlPropertyInfo("value", typeof(string), o => ((NoSetsAttribute)o).Value, null, XmlMemberKind.Attribute);
        var info = new XmlTypeInfo(typeof(NoSetsAttribute), "manual", null, [id, value], "", null, null, null, null, null, args => new NoSetsAttribute((int)args[0]!) { Value = (string?)args[1] }, [id, value], [3, "manual-default"]); S.Deserialize("<manual/>", new XmlSerializerOptions(), info).ShouldBeOfType<NoSetsAttribute>().Value.ShouldBe("manual-default");
        var converter = new NoSetsRootConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<NoSetsAttribute>("<anything/>", options)); converter.Reads.ShouldBe(0); ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize<NoSetsAttribute>("<NoSetsAttribute/>", options)).ShouldBeSameAs(converter.Failure); converter.Reads.ShouldBe(1);
    }
    private static XmlTypeInfo Copy(XmlTypeInfo i, IEnumerable<XmlPropertyInfo> members, Func<object?[], object> creator) => new(i.Type, i.RootName.Name, null, members, i.RootName.Namespace, i.OnSerializing, i.OnSerialized, i.OnDeserializing, i.OnDeserialized, i.UnmappedMemberHandling, creator, i.ConstructorParameters, i.ConstructorParameterDefaults);
    private sealed class NoSetsStringConverter : XmlConverter<string> { public int Reads; public readonly ApplicationException Failure = new("converter"); public override string Read(global::CoreXml.CoreXmlReader r, XmlSerializerOptions o) { Reads++; throw Failure; } public override void Write(global::CoreXml.CoreXmlWriter w, string v, XmlSerializerOptions o) => w.WriteString(v); }
    private sealed class NoSetsRootConverter : XmlConverter<NoSetsAttribute> { public int Reads; public readonly ApplicationException Failure = new("root converter"); public override NoSetsAttribute Read(global::CoreXml.CoreXmlReader r, XmlSerializerOptions o) { Reads++; throw Failure; } public override void Write(global::CoreXml.CoreXmlWriter w, NoSetsAttribute v, XmlSerializerOptions o) => throw new NotSupportedException(); }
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
