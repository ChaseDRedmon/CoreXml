using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class OptionalConstructorTests
{
    private const string Empty = "<optional xmlns='urn:optional'/>";
    private static void Defaults(OptionalRow? row)
    {
        Assert.NotNull(row); Assert.Equal(7, row.Count); Assert.Equal("a&<\r\n\"z", row.Label); Assert.Equal(OptionalState.Ready, row.Mode); Assert.Equal(17, row.Maybe);
        Assert.Equal(new[] { 0, 0, 0, unchecked((int)0x80020000) }, decimal.GetBits(row.Money));
        Assert.Equal(long.MinValue, BitConverter.DoubleToInt64Bits(row.Number)); Assert.True(float.IsNaN(row.Single)); Assert.True(row.Buffer.IsEmpty); Assert.Equal((Int128)0, row.Wide);
    }
    [Fact]
    public void Reflection_default_vectors_are_typed_normalized_and_bit_exact_without_model_probes()
    {
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(OptionalRow))!;
        Assert.NotNull(info.CreateObjectWithArgs); Assert.Null(info.CreateObject); Assert.All(info.Properties, p => Assert.Null(p.Set));
        Assert.Equal(9, info.ConstructorParameterDefaults.Count); Assert.Equal(OptionalState.Ready, Assert.IsType<OptionalState>(info.ConstructorParameterDefaults[2]));
        Assert.IsType<Memory<byte>>(info.ConstructorParameterDefaults[7]); Assert.IsType<Int128>(info.ConstructorParameterDefaults[8]);
        Defaults(S.Deserialize<OptionalRow>(Empty));
        Assert.Equal(638000000000000000, S.Deserialize<OptionalDateTimeRow>("<OptionalDateTimeRow/>")!.Value.Ticks);
        Assert.Equal(DateTimeKind.Unspecified, S.Deserialize<OptionalDateTimeRow>("<OptionalDateTimeRow/>")!.Value.Kind);
    }
    [Fact]
    public void Missing_nil_empty_and_explicit_values_are_distinct_from_declared_defaults()
    {
        const string xml = "<o:optional xmlns:o='urn:optional' n='0'><v:wire xmlns:v='urn:values'></v:wire><Maybe xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/><Mode>None</Mode></o:optional>";
        var row = S.Deserialize<OptionalRow>(xml)!; Assert.Equal(0, row.Count); Assert.Equal("", row.Label); Assert.Null(row.Maybe); Assert.Equal(OptionalState.None, row.Mode);
        var nil = S.Deserialize<OptionalRow>("<optional xmlns='urn:optional'><wire xmlns='urn:values' xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></optional>")!; Assert.Null(nil.Label); Assert.Equal(17, nil.Maybe);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<OptionalRow>("<optional xmlns='urn:optional'><Money xmlns='' xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></optional>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        Assert.Throws<FormatException>(() => S.Deserialize<OptionalRow>("<optional xmlns='urn:optional'><Money xmlns=''/></optional>"));
    }
    [Fact]
    public void All_existing_reflection_transports_and_explicit_selected_metadata_use_defaults()
    {
        var options = new XmlSerializerOptions(); var info = options.GetTypeInfo(typeof(OptionalRow)); var bytes = Encoding.UTF8.GetBytes(Empty);
        Defaults(S.Deserialize<OptionalRow>(Empty, options)); Defaults(S.Deserialize<OptionalRow>(Empty.AsSpan(), options)); Defaults(S.Deserialize<OptionalRow>(bytes.AsSpan(), options));
        Defaults(Assert.IsType<OptionalRow>(S.Deserialize(Empty, typeof(OptionalRow), options))); Defaults(Assert.IsType<OptionalRow>(S.Deserialize(Empty, options, info)));
        using var stream = new MemoryStream(bytes); Defaults(S.Deserialize<OptionalRow>(stream, options)); Assert.True(stream.CanRead);
        var root = XElement.Parse(S.Serialize(S.Deserialize<OptionalRow>(Empty), options)); Assert.Equal(XName.Get("optional", "urn:optional"), root.Name); Assert.Equal("7", (string?)root.Attribute("n")); Assert.Equal("a&<\r\n\"z", root.Element(XName.Get("wire", "urn:values"))!.Value);
    }
    [Fact]
    public void Required_security_duplicate_and_user_fault_phases_do_not_turn_defaults_into_recovery()
    {
        int before = OptionalRequired.Created;
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<OptionalRequired>("<OptionalRequired/>")); Assert.Equal(before, OptionalRequired.Created);
        Assert.Equal(0, S.Deserialize<OptionalRequired>("<OptionalRequired n='0'/>")!.Count); Assert.Equal(before + 1, OptionalRequired.Created);
        foreach (var xml in new[] { "<!DOCTYPE OptionalRequired><OptionalRequired n='1'/>", "<OptionalRequired n='1'><other/></OptionalRequired>", "<OptionalRequired n='1'>" })
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<OptionalRequired>(xml, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        Assert.Equal(before + 1, OptionalRequired.Created);
        Assert.Same(OptionalFault.Failure, Assert.Throws<ApplicationException>(() => S.Deserialize<OptionalFault>("<OptionalFault/>")));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<OptionalRow>("<optional xmlns='urn:optional'><Money xmlns=''>1</Money><Money xmlns=''>2</Money></optional>"));
        Assert.Throws<NotSupportedException>(() => S.Deserialize<OptionalAttributeOnly>("<OptionalAttributeOnly/>"));
    }
    [Fact]
    public void Empty_text_is_present_even_when_an_optional_text_default_exists()
    {
        Assert.Equal("", S.Deserialize<OptionalTextRow>("<OptionalTextRow/>")!.Value);
        Assert.Null(S.Deserialize<OptionalNullableText>("<OptionalNullableText/>")!.Value);
        Assert.Throws<FormatException>(() => S.Deserialize<OptionalNumberText>("<OptionalNumberText/>"));
    }
    [Fact]
    public void Cached_optional_metadata_keeps_operation_results_and_argument_vectors_separate()
    {
        var options = new XmlSerializerOptions(); options.MakeReadOnly(); var info = options.GetTypeInfo(typeof(OptionalRow)); var objects = new System.Collections.Concurrent.ConcurrentBag<OptionalRow>();
        Parallel.For(0, 16, _ => { var row = S.Deserialize<OptionalRow>(Empty, options)!; Defaults(row); objects.Add(row); Assert.Same(info, options.GetTypeInfo(typeof(OptionalRow))); });
        Assert.Equal(16, objects.Distinct(ReferenceEqualityComparer.Instance).Count());
        var captured = new List<object?[]>(); var manual = new XmlTypeInfo<OptionalRow>("optional", null, info.Properties, "urn:optional", null, null, null, null, null,
            args => { captured.Add(args); return (OptionalRow)info.CreateObjectWithArgs!(args); }, info.ConstructorParameters, info.ConstructorParameterDefaults);
        Defaults(S.Deserialize<OptionalRow>(Empty, new(), manual)); Defaults(S.Deserialize<OptionalRow>(Empty, new(), manual)); Assert.NotSame(captured[0], captured[1]); Assert.Equal(7, captured[0][0]);
    }
}

public enum OptionalState : short { None, Ready = 9 }
[XmlRoot("optional", Namespace = "urn:optional")]
public sealed record OptionalRow(
    [property: XmlAttribute("n")] int Count = 7,
    [property: XmlElement("wire", Namespace = "urn:values")] string? Label = "a&<\r\n\"z",
    OptionalState? Mode = OptionalState.Ready, int? Maybe = 17, decimal Money = -0.00m, double Number = -0.0d,
    float Single = float.NaN, Memory<byte> Buffer = default, Int128 Wide = default);
public sealed record OptionalDateTimeRow([Optional, DateTimeConstant(638000000000000000)] DateTime Value);
public sealed record OptionalTextRow([property: XmlText] string Value = "fallback");
public sealed record OptionalNullableText([property: XmlText] int? Value = 17);
public sealed record OptionalNumberText([property: XmlText] int Value = 7);
public sealed class OptionalRequired { public static int Created; public OptionalRequired(int count = 7) { Count = count; Interlocked.Increment(ref Created); } [XmlAttribute("n"), XmlRequired] public int Count { get; } }
public sealed class OptionalFault { public static readonly ApplicationException Failure = new("owned optional constructor"); public OptionalFault(int value = 7) => throw Failure; public int Value { get; } }
public sealed class AutoOptionalMissing([Optional] int value) { public int Value { get; } = value; }
#pragma warning disable MA0087 // Intentionally tests [DefaultParameterValue] without [Optional].
public sealed class OptionalAttributeOnly([DefaultParameterValue(23)] int value) { public int Value { get; } = value; }
#pragma warning restore MA0087
