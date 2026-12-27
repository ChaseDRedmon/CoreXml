using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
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

public sealed class OptionalConstructorTests
{
    private const string Empty = "<optional xmlns='urn:optional'/>";
    private static void Defaults(OptionalRow? row)
    {
        row.ShouldNotBeNull(); row.Count.ShouldBe(7); row.Label.ShouldBe("a&<\r\n\"z"); row.Mode.ShouldBe(OptionalState.Ready); row.Maybe.ShouldBe(17);
        decimal.GetBits(row.Money).ShouldBe(new[] { 0, 0, 0, unchecked((int)0x80020000) });
        BitConverter.DoubleToInt64Bits(row.Number).ShouldBe(long.MinValue); float.IsNaN(row.Single).ShouldBeTrue(); row.Buffer.IsEmpty.ShouldBeTrue(); row.Wide.ShouldBe((Int128)0);
    }
    [Test]
    public void Reflection_default_vectors_are_typed_normalized_and_bit_exact_without_model_probes()
    {
        var info = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(OptionalRow))!;
        info.CreateObjectWithArgs.ShouldNotBeNull(); info.CreateObject.ShouldBeNull(); info.Properties.ShouldAllMatch(p => p.Set.ShouldBeNull());
        info.ConstructorParameterDefaults.Count.ShouldBe(9); info.ConstructorParameterDefaults[2].ShouldBeOfType<OptionalState>().ShouldBe(OptionalState.Ready);
        info.ConstructorParameterDefaults[7].ShouldBeOfType<Memory<byte>>(); info.ConstructorParameterDefaults[8].ShouldBeOfType<Int128>();
        Defaults(S.Deserialize<OptionalRow>(Empty));
        S.Deserialize<OptionalDateTimeRow>("<OptionalDateTimeRow/>")!.Value.Ticks.ShouldBe(638000000000000000);
        S.Deserialize<OptionalDateTimeRow>("<OptionalDateTimeRow/>")!.Value.Kind.ShouldBe(DateTimeKind.Unspecified);
    }
    [Test]
    public void Missing_nil_empty_and_explicit_values_are_distinct_from_declared_defaults()
    {
        const string xml = "<o:optional xmlns:o='urn:optional' n='0'><v:wire xmlns:v='urn:values'></v:wire><Maybe xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/><Mode>None</Mode></o:optional>";
        var row = S.Deserialize<OptionalRow>(xml)!; row.Count.ShouldBe(0); row.Label.ShouldBe(""); row.Maybe.ShouldBeNull(); row.Mode.ShouldBe(OptionalState.None);
        var nil = S.Deserialize<OptionalRow>("<optional xmlns='urn:optional'><wire xmlns='urn:values' xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></optional>")!; nil.Label.ShouldBeNull(); nil.Maybe.ShouldBe(17);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<OptionalRow>("<optional xmlns='urn:optional'><Money xmlns='' xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></optional>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<OptionalRow>("<optional xmlns='urn:optional'><Money xmlns=''/></optional>"));
    }
    [Test]
    public void All_existing_reflection_transports_and_explicit_selected_metadata_use_defaults()
    {
        var options = new XmlSerializerOptions(); var info = options.GetTypeInfo(typeof(OptionalRow)); var bytes = Encoding.UTF8.GetBytes(Empty);
        Defaults(S.Deserialize<OptionalRow>(Empty, options)); Defaults(S.Deserialize<OptionalRow>(Empty.AsSpan(), options)); Defaults(S.Deserialize<OptionalRow>(bytes.AsSpan(), options));
        Defaults(S.Deserialize(Empty, typeof(OptionalRow), options).ShouldBeOfType<OptionalRow>()); Defaults(S.Deserialize(Empty, options, info).ShouldBeOfType<OptionalRow>());
        using var stream = new MemoryStream(bytes); Defaults(S.Deserialize<OptionalRow>(stream, options)); stream.CanRead.ShouldBeTrue();
        var root = XElement.Parse(S.Serialize(S.Deserialize<OptionalRow>(Empty), options)); root.Name.ShouldBe(XName.Get("optional", "urn:optional")); ((string?)root.Attribute("n")).ShouldBe("7"); root.Element(XName.Get("wire", "urn:values"))!.Value.ShouldBe("a&<\r\n\"z");
    }
    [Test]
    public void Required_security_duplicate_and_user_fault_phases_do_not_turn_defaults_into_recovery()
    {
        int before = OptionalRequired.Created;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<OptionalRequired>("<OptionalRequired/>")); OptionalRequired.Created.ShouldBe(before);
        S.Deserialize<OptionalRequired>("<OptionalRequired n='0'/>")!.Count.ShouldBe(0); OptionalRequired.Created.ShouldBe(before + 1);
        foreach (var xml in new[] { "<!DOCTYPE OptionalRequired><OptionalRequired n='1'/>", "<OptionalRequired n='1'><other/></OptionalRequired>", "<OptionalRequired n='1'>" })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<OptionalRequired>(xml, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        OptionalRequired.Created.ShouldBe(before + 1);
        ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(() => S.Deserialize<OptionalFault>("<OptionalFault/>")).ShouldBeSameAs(OptionalFault.Failure);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<OptionalRow>("<optional xmlns='urn:optional'><Money xmlns=''>1</Money><Money xmlns=''>2</Money></optional>"));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize<OptionalAttributeOnly>("<OptionalAttributeOnly/>"));
    }
    [Test]
    public void Empty_text_is_present_even_when_an_optional_text_default_exists()
    {
        S.Deserialize<OptionalTextRow>("<OptionalTextRow/>")!.Value.ShouldBe("");
        S.Deserialize<OptionalNullableText>("<OptionalNullableText/>")!.Value.ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<OptionalNumberText>("<OptionalNumberText/>"));
    }
    [Test]
    public void Cached_optional_metadata_keeps_operation_results_and_argument_vectors_separate()
    {
        var options = new XmlSerializerOptions(); options.MakeReadOnly(); var info = options.GetTypeInfo(typeof(OptionalRow)); var objects = new System.Collections.Concurrent.ConcurrentBag<OptionalRow>();
        Parallel.For(0, 16, _ => { var row = S.Deserialize<OptionalRow>(Empty, options)!; Defaults(row); objects.Add(row); options.GetTypeInfo(typeof(OptionalRow)).ShouldBeSameAs(info); });
        objects.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(16);
        var captured = new List<object?[]>(); var manual = new XmlTypeInfo<OptionalRow>("optional", null, info.Properties, "urn:optional", null, null, null, null, null,
            args => { captured.Add(args); return (OptionalRow)info.CreateObjectWithArgs!(args); }, info.ConstructorParameters, info.ConstructorParameterDefaults);
        Defaults(S.Deserialize<OptionalRow>(Empty, new(), manual)); Defaults(S.Deserialize<OptionalRow>(Empty, new(), manual)); captured[1].ShouldNotBeSameAs(captured[0]); captured[0][0].ShouldBe(7);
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
