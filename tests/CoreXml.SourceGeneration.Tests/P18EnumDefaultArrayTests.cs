using System.ComponentModel;
using System.IO.Pipelines;
using CoreXml.Serialization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Text;
using BclXmlArrayAttribute = System.Xml.Serialization.XmlArrayAttribute;
using BclXmlArrayItemAttribute = System.Xml.Serialization.XmlArrayItemAttribute;
using BclXmlEnumAttribute = System.Xml.Serialization.XmlEnumAttribute;
using BclXmlSerializer = System.Xml.Serialization.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public enum P18FhirStatus
{
    [XmlEnum("in-progress")]
    InProgress = 0,
    [XmlEnum("1.0")]
    VersionOne = 1,
    [XmlEnum("urn:hl7-org:v3:active")]
    Active = 2,
    [XmlEnum("a&b")]
    Ampersand = 3,
    DefaultName = 4
}

public enum P18BclWireStatus
{
    [BclXmlEnum("not-started")]
    NotStarted = 0,
    [BclXmlEnum("on-hold")]
    OnHold = 1,
    [BclXmlEnum("completed")]
    Completed = 2
}

[Flags]
public enum P18AccessFlags
{
    [XmlEnum("none")]
    None = 0,
    [XmlEnum("read-only")]
    Read = 1,
    [XmlEnum("write-all")]
    Write = 2,
    [XmlEnum("exec.bin")]
    Execute = 4
}

public enum P18DuplicateWireEnum
{
    [XmlEnum("dup")]
    First = 0,
    [XmlEnum("dup")]
    Second = 1
}

public enum P18InvalidCharEnum
{
    [XmlEnum("bad\u0001char")]
    Bad = 0
}

[Flags]
public enum P18BadFlagsEnum
{
    [XmlEnum("has space")]
    HasSpace = 1
}

public enum P18DualAttrEnum
{
    [XmlEnum("a")]
    [BclXmlEnum("b")]
    Both = 0
}

public enum P18SignedNegEnum
{
    MinNeg = -42,
    Negative = -1,
    Zero = 0,
    Positive = 7
}

public sealed class P18SignedNegDefaultDto
{
    [DefaultValue(P18SignedNegEnum.Negative)]
    [XmlElement("State")]
    public P18SignedNegEnum State { get; set; }

    [DefaultValue(P18SignedNegEnum.MinNeg)]
    [XmlAttribute("min")]
    public P18SignedNegEnum Min { get; set; }
}

[XmlSourceGenerationOptions(ApplyDefaultValuesOnRead = true)]
[XmlSerializable(typeof(P18SignedNegDefaultDto))]
public partial class P18SignedNegContext : XmlSerializerContext;

public sealed class P18EnumEnvelope
{
    [XmlAttribute("status")]
    public P18FhirStatus Status { get; set; }

    public P18BclWireStatus BclStatus { get; set; }

    public P18AccessFlags Flags { get; set; }
}

public sealed class P18DefaultValueDto
{
    [DefaultValue(42)]
    public int Count { get; set; }

    [DefaultValue("standard")]
    public string? Mode { get; set; }

    [DefaultValue(P18FhirStatus.Active)]
    public P18FhirStatus Status { get; set; }

    [DefaultValue(true)]
    [XmlAttribute("enabled")]
    public bool Enabled { get; set; }

    [DefaultValue(typeof(decimal), "9.95")]
    public decimal Price { get; set; }
}

public abstract class P18Animal
{
    public string? Name { get; set; }
}

public sealed class P18Dog : P18Animal
{
    public bool GoodBoy { get; set; }
}

public sealed class P18Cat : P18Animal
{
    public int Lives { get; set; }
}

public sealed class P18UnregisteredBird : P18Animal
{
    public int Wingspan { get; set; }
}

public sealed class P18ArrayCompatDto
{
    [XmlArray("NonNullableOrders", Namespace = "urn:orders", IsNullable = false)]
    [XmlArrayItem("Order", Namespace = "urn:orders", IsNullable = false)]
    public List<string?>? Orders { get; set; }

    [BclXmlArray("BclTags")]
    [BclXmlArrayItem("Tag", IsNullable = false)]
    public string?[]? BclTags { get; set; }

    [XmlArray("Matrix")]
    [XmlArrayItem("Row", NestingLevel = 0)]
    [XmlArrayItem("Cell", NestingLevel = 1)]
    public int[][]? Matrix { get; set; }

    [XmlArray("Pets")]
    [XmlArrayItem("Dog", typeof(P18Dog))]
    [XmlArrayItem("Cat", typeof(P18Cat))]
    public P18Animal[]? Pets { get; set; }
}

[XmlSerializable(typeof(P18EnumEnvelope))]
[XmlSerializable(typeof(P18DefaultValueDto))]
[XmlSerializable(typeof(P18ArrayCompatDto))]
public sealed partial class P18Part2Context : XmlSerializerContext;

[XmlSourceGenerationOptions(
    DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault,
    ApplyDefaultValuesOnRead = true)]
[XmlSerializable(typeof(P18DefaultValueDto))]
public sealed partial class P18DefaultOptionsContext : XmlSerializerContext;

public sealed class P18EnumDefaultArrayTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task XmlEnum_CustomWireNamesAndFlags_RoundTripAndMatchBclParity(bool useContext)
    {
        var model = new P18EnumEnvelope
        {
            Status = P18FhirStatus.InProgress,
            BclStatus = P18BclWireStatus.OnHold,
            Flags = P18AccessFlags.Read | P18AccessFlags.Execute
        };

        string xml = useContext
            ? XmlSerializer.Serialize(model, P18Part2Context.Default)
            : XmlSerializer.Serialize(model);

        xml.ShouldContain("status=\"in-progress\"",Shouldly.Case.Sensitive);
        xml.ShouldContain("<BclStatus>on-hold</BclStatus>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<Flags>read-only exec.bin</Flags>",Shouldly.Case.Sensitive);

        // Verify exact wire token parity with BCL System.Xml.Serialization.XmlSerializer for BCL-attributed enum
        using (var sw = new StringWriter())
        {
            new BclXmlSerializer(typeof(P18BclWireStatus)).Serialize(sw, P18BclWireStatus.OnHold);
            sw.ToString().ShouldContain(">on-hold<",Shouldly.Case.Sensitive);
        }

        // Sync round-trip
        P18EnumEnvelope? syncBack = useContext
            ? XmlSerializer.Deserialize<P18EnumEnvelope>(xml, P18Part2Context.Default)
            : XmlSerializer.Deserialize<P18EnumEnvelope>(xml);
        syncBack.ShouldNotBeNull();
        syncBack.Status.ShouldBe(P18FhirStatus.InProgress);
        syncBack.BclStatus.ShouldBe(P18BclWireStatus.OnHold);
        syncBack.Flags.ShouldBe(P18AccessFlags.Read | P18AccessFlags.Execute);

        // Async PipeReader round-trip (exercises UTF-8 enum fast path)
        var pipe = new Pipe();
        if (useContext) await XmlSerializer.SerializeAsync(pipe.Writer, model, P18Part2Context.Default);
        else await XmlSerializer.SerializeAsync(pipe.Writer, model);
        await pipe.Writer.CompleteAsync();
        P18EnumEnvelope? pipeBack = useContext
            ? await XmlSerializer.DeserializeAsync<P18EnumEnvelope>(pipe.Reader, P18Part2Context.Default)
            : await XmlSerializer.DeserializeAsync<P18EnumEnvelope>(pipe.Reader);
        pipeBack.ShouldNotBeNull();
        pipeBack.Status.ShouldBe(model.Status);
        pipeBack.BclStatus.ShouldBe(model.BclStatus);
        pipeBack.Flags.ShouldBe(model.Flags);

        // Special characters (&), dots (1.0), URNs
        foreach (P18FhirStatus val in new[] { P18FhirStatus.VersionOne, P18FhirStatus.Active, P18FhirStatus.Ampersand, P18FhirStatus.DefaultName })
        {
            var m2 = new P18EnumEnvelope { Status = val, BclStatus = P18BclWireStatus.Completed, Flags = P18AccessFlags.None };
            string x2 = useContext ? XmlSerializer.Serialize(m2, P18Part2Context.Default) : XmlSerializer.Serialize(m2);
            P18EnumEnvelope? b2 = useContext ? XmlSerializer.Deserialize<P18EnumEnvelope>(x2, P18Part2Context.Default) : XmlSerializer.Deserialize<P18EnumEnvelope>(x2);
            b2!.Status.ShouldBe(val);
        }

        // Unmapped CLR member name is rejected when overridden by [XmlEnum]
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            XmlSerializer.Deserialize<P18EnumEnvelope>("<P18EnumEnvelope status=\"InProgress\"><BclStatus>on-hold</BclStatus><Flags>none</Flags></P18EnumEnvelope>"));
    }

    [Test]
    public void XmlEnum_InvalidContracts_FailDeterministicallyAtRuntimeAndSourceGeneration()
    {
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Serialize(P18DuplicateWireEnum.First));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Serialize(P18InvalidCharEnum.Bad));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Serialize(P18BadFlagsEnum.HasSpace));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Serialize(P18DualAttrEnum.Both));

        // Verify Roslyn source generator emits CXMLG010 for duplicate & invalid [XmlEnum] wire names
        const string source = """
            using System;
            using CoreXml.Serialization;
            namespace GenDiagTest;
            public enum DupEnum { [XmlEnum("same")] A = 0, [XmlEnum("same")] B = 1 }
            public sealed class Holder { public DupEnum Value { get; set; } }
            [XmlSerializable(typeof(Holder))]
            public partial class BadEnumContext : XmlSerializerContext;
            """;
        var tree = CSharpSyntaxTree.ParseText(source);
        var refs = CoreXml.TestSupport.RoslynTestReferences.Full;
        var compilation = CSharpCompilation.Create("GenDiagTest", [tree], refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var generator = new CoreXml.SourceGeneration.XmlSerializerGenerator();
        var driver = CSharpGeneratorDriver.Create(generator).RunGenerators(compilation);
        var diagnostics = driver.GetRunResult().Diagnostics;
        diagnostics.Any(d => string.Equals(d.Id, "CXMLG010", StringComparison.Ordinal)).ShouldBeTrue();
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task DefaultValue_WhenWritingDefault_And_ApplyDefaultValuesOnRead_RoundTrip(bool useContext)
    {
        var allDefaults = new P18DefaultValueDto
        {
            Count = 42,
            Mode = "standard",
            Status = P18FhirStatus.Active,
            Enabled = true,
            Price = 9.95m
        };

        var options = new XmlSerializerOptions
        {
            DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault,
            ApplyDefaultValuesOnRead = true
        };

        string omittedXml = useContext
            ? XmlSerializer.Serialize(allDefaults, P18DefaultOptionsContext.Default)
            : XmlSerializer.Serialize(allDefaults, options);

        // Every member matching its [DefaultValue] must be omitted!
        omittedXml.ShouldBe("<P18DefaultValueDto />");

        // Non-default CLR zeros (e.g., Count = 0 when [DefaultValue(42)]) MUST be emitted!
        var nonDefaults = new P18DefaultValueDto
        {
            Count = 0,
            Mode = "custom",
            Status = P18FhirStatus.InProgress,
            Enabled = false,
            Price = 0m
        };
        string fullXml = useContext
            ? XmlSerializer.Serialize(nonDefaults, P18DefaultOptionsContext.Default)
            : XmlSerializer.Serialize(nonDefaults, options);
        fullXml.ShouldContain("enabled=\"false\"",Shouldly.Case.Sensitive);
        fullXml.ShouldContain("<Count>0</Count>",Shouldly.Case.Sensitive);
        fullXml.ShouldContain("<Mode>custom</Mode>",Shouldly.Case.Sensitive);
        fullXml.ShouldContain("<Status>in-progress</Status>",Shouldly.Case.Sensitive);
        fullXml.ShouldContain("<Price>0</Price>",Shouldly.Case.Sensitive);

        // Reading <P18DefaultValueDto /> with ApplyDefaultValuesOnRead = true initializes all [DefaultValue] members
        P18DefaultValueDto? syncHydrated = useContext
            ? XmlSerializer.Deserialize<P18DefaultValueDto>(omittedXml, P18DefaultOptionsContext.Default)
            : XmlSerializer.Deserialize<P18DefaultValueDto>(omittedXml, options);
        AssertDefaults(syncHydrated);

        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(omittedXml));
        P18DefaultValueDto? asyncHydrated = useContext
            ? await XmlSerializer.DeserializeAsync<P18DefaultValueDto>(ms, P18DefaultOptionsContext.Default)
            : await XmlSerializer.DeserializeAsync<P18DefaultValueDto>(ms, options);
        AssertDefaults(asyncHydrated);

        // Without ApplyDefaultValuesOnRead, omitted members remain CLR defaults
        P18DefaultValueDto? defaultOff = XmlSerializer.Deserialize<P18DefaultValueDto>(omittedXml);
        defaultOff.ShouldNotBeNull();
        defaultOff.Count.ShouldBe(0);
        defaultOff.Mode.ShouldBeNull();

        static void AssertDefaults(P18DefaultValueDto? dto)
        {
            dto.ShouldNotBeNull();
            dto.Count.ShouldBe(42);
            dto.Mode.ShouldBe("standard");
            dto.Status.ShouldBe(P18FhirStatus.Active);
            dto.Enabled.ShouldBeTrue();
            dto.Price.ShouldBe(9.95m);
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task XmlArray_And_XmlArrayItem_IsNullable_Jagged_And_Typed_RoundTripSyncAndAsync(bool useContext)
    {
        var dto = new P18ArrayCompatDto
        {
            Orders = ["A", null, "B"],
            BclTags = null, // BCL [XmlArray] defaults IsNullable = false -> omitted
            Matrix = [[1, 2], [3]],
            Pets =
            [
                new P18Dog { Name = "Rex", GoodBoy = true },
                new P18Cat { Name = "Mittens", Lives = 9 }
            ]
        };

        string xml = useContext
            ? XmlSerializer.Serialize(dto, P18Part2Context.Default)
            : XmlSerializer.Serialize(dto);

        // Orders: IsNullable = false on item omits null item ("A", "B" only)
        xml.ShouldContain("NonNullableOrders",Shouldly.Case.Sensitive);
        xml.ShouldContain("xmlns=\"urn:orders\"",Shouldly.Case.Sensitive);
        xml.ShouldNotContain("xsi:nil",Shouldly.Case.Sensitive);
        // BclTags is null with BCL [XmlArray] (IsNullable = false default) -> omitted
        xml.ShouldNotContain("BclTags",Shouldly.Case.Sensitive);
        // Jagged 2D matrix uses <Row> and <Cell>
        xml.ShouldContain("<Matrix><Row><Cell>1</Cell><Cell>2</Cell></Row><Row><Cell>3</Cell></Row></Matrix>",Shouldly.Case.Sensitive);
        // Typed [XmlArrayItem] uses <Dog> and <Cat>
        xml.ShouldContain("<Dog><GoodBoy>true</GoodBoy><Name>Rex</Name></Dog>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<Cat><Lives>9</Lives><Name>Mittens</Name></Cat>",Shouldly.Case.Sensitive);

        // Sync round-trip
        P18ArrayCompatDto? syncBack = useContext
            ? XmlSerializer.Deserialize<P18ArrayCompatDto>(xml, P18Part2Context.Default)
            : XmlSerializer.Deserialize<P18ArrayCompatDto>(xml);
        AssertArrayDto(syncBack);

        // Async Stream round-trip
        using var ms = new MemoryStream();
        if (useContext) await XmlSerializer.SerializeAsync(ms, dto, P18Part2Context.Default);
        else await XmlSerializer.SerializeAsync(ms, dto);
        ms.Position = 0;
        P18ArrayCompatDto? asyncBack = useContext
            ? await XmlSerializer.DeserializeAsync<P18ArrayCompatDto>(ms, P18Part2Context.Default)
            : await XmlSerializer.DeserializeAsync<P18ArrayCompatDto>(ms);
        AssertArrayDto(asyncBack);

        // Non-nullable container rejects xsi:nil="true" on read
        const string nilContainer = "<P18ArrayCompatDto xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><NonNullableOrders xmlns=\"urn:orders\" xsi:nil=\"true\" /></P18ArrayCompatDto>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            _ = useContext
                ? XmlSerializer.Deserialize<P18ArrayCompatDto>(nilContainer, P18Part2Context.Default)
                : XmlSerializer.Deserialize<P18ArrayCompatDto>(nilContainer));

        // Non-nullable item rejects xsi:nil="true" on read
        const string nilItem = "<P18ArrayCompatDto xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><NonNullableOrders xmlns=\"urn:orders\"><Order xsi:nil=\"true\" /></NonNullableOrders></P18ArrayCompatDto>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            _ = useContext
                ? XmlSerializer.Deserialize<P18ArrayCompatDto>(nilItem, P18Part2Context.Default)
                : XmlSerializer.Deserialize<P18ArrayCompatDto>(nilItem));

        // Undeclared derived type in typed [XmlArrayItem] collection is rejected (strict allowlist)
        var badPets = new P18ArrayCompatDto { Pets = [new P18UnregisteredBird { Name = "Tweety", Wingspan = 10 }] };
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() =>
            _ = useContext
                ? XmlSerializer.Serialize(badPets, P18Part2Context.Default)
                : XmlSerializer.Serialize(badPets));

        static void AssertArrayDto(P18ArrayCompatDto? actual)
        {
            actual.ShouldNotBeNull();
            actual.Orders.ShouldBe(["A", "B"]);
            actual.BclTags.ShouldBeNull();
            actual.Matrix.ShouldNotBeNull();
            actual.Matrix.Length.ShouldBe(2);
            actual.Matrix[0].ShouldBe([1, 2]);
            actual.Matrix[1].ShouldBe([3]);
            actual.Pets.ShouldNotBeNull();
            actual.Pets.Length.ShouldBe(2);
            var dog = actual.Pets[0].ShouldBeOfType<P18Dog>();
            dog.Name.ShouldBe("Rex");
            dog.GoodBoy.ShouldBeTrue();
            var cat = actual.Pets[1].ShouldBeOfType<P18Cat>();
            cat.Name.ShouldBe("Mittens");
            cat.Lives.ShouldBe(9);
        }
    }

    public sealed class RequiredWithDefaultModel
    {
        [XmlRequired]
        [DefaultValue("fallback")]
        [XmlElement("Req")]
        public string Req { get; set; } = string.Empty;

        [DefaultValue(42)]
        [XmlElement("Opt")]
        public int Opt { get; set; }
    }

    [Test]
    public void ApplyDefaultValuesOnRead_DoesNotBypassXmlRequired()
    {
        var opts = new XmlSerializerOptions { ApplyDefaultValuesOnRead = true };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RequiredWithDefaultModel>("<RequiredWithDefaultModel />", opts));
    }

    [Test]
    public async Task TypedArrayItems_NullItem_RoundTrips_SyncAndAsync()
    {
        var model = new P18ArrayCompatDto
        {
            Pets = [new P18Dog { Name = "Rex", GoodBoy = true }, null!, new P18Cat { Name = "Mittens", Lives = 9 }]
        };

        string xml = XmlSerializer.Serialize(model);
        var sync = XmlSerializer.Deserialize<P18ArrayCompatDto>(xml);
        (sync?.Pets).ShouldNotBeNull();
        sync.Pets.Length.ShouldBe(3);
        sync.Pets[0].ShouldBeOfType<P18Dog>();
        sync.Pets[1].ShouldBeNull();
        sync.Pets[2].ShouldBeOfType<P18Cat>();

        await using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        var asyncRes = await XmlSerializer.DeserializeAsync<P18ArrayCompatDto>(ms);
        (asyncRes?.Pets).ShouldNotBeNull();
        asyncRes.Pets.Length.ShouldBe(3);
        asyncRes.Pets[0].ShouldBeOfType<P18Dog>();
        asyncRes.Pets[1].ShouldBeNull();
        asyncRes.Pets[2].ShouldBeOfType<P18Cat>();
    }

    [Test]
    public void L13_NegativeSignedEnumDefaultValue_CompilesAndAppliesOnRead()
    {
        P18SignedNegDefaultDto? parsed = XmlSerializer.Deserialize<P18SignedNegDefaultDto>(
            "<P18SignedNegDefaultDto />",
            P18SignedNegContext.Default);
        parsed.ShouldNotBeNull();
        parsed!.State.ShouldBe(P18SignedNegEnum.Negative);
        parsed.Min.ShouldBe(P18SignedNegEnum.MinNeg);
    }
}
