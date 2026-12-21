using System.ComponentModel;
using System.IO.Pipelines;
using System.Text.Xml.Serialization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using BclXmlArrayAttribute = System.Xml.Serialization.XmlArrayAttribute;
using BclXmlArrayItemAttribute = System.Xml.Serialization.XmlArrayItemAttribute;
using BclXmlEnumAttribute = System.Xml.Serialization.XmlEnumAttribute;
using BclXmlSerializer = System.Xml.Serialization.XmlSerializer;

namespace System.Text.Xml.Tests;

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
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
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

        Assert.Contains("status=\"in-progress\"", xml, StringComparison.Ordinal);
        Assert.Contains("<BclStatus>on-hold</BclStatus>", xml, StringComparison.Ordinal);
        Assert.Contains("<Flags>read-only exec.bin</Flags>", xml, StringComparison.Ordinal);

        // Verify exact wire token parity with BCL System.Xml.Serialization.XmlSerializer for BCL-attributed enum
        using (var sw = new StringWriter())
        {
            new BclXmlSerializer(typeof(P18BclWireStatus)).Serialize(sw, P18BclWireStatus.OnHold);
            Assert.Contains(">on-hold<", sw.ToString(), StringComparison.Ordinal);
        }

        // Sync round-trip
        P18EnumEnvelope? syncBack = useContext
            ? XmlSerializer.Deserialize<P18EnumEnvelope>(xml, P18Part2Context.Default)
            : XmlSerializer.Deserialize<P18EnumEnvelope>(xml);
        Assert.NotNull(syncBack);
        Assert.Equal(P18FhirStatus.InProgress, syncBack.Status);
        Assert.Equal(P18BclWireStatus.OnHold, syncBack.BclStatus);
        Assert.Equal(P18AccessFlags.Read | P18AccessFlags.Execute, syncBack.Flags);

        // Async PipeReader round-trip (exercises UTF-8 enum fast path)
        var pipe = new Pipe();
        if (useContext) await XmlSerializer.SerializeAsync(pipe.Writer, model, P18Part2Context.Default);
        else await XmlSerializer.SerializeAsync(pipe.Writer, model);
        await pipe.Writer.CompleteAsync();
        P18EnumEnvelope? pipeBack = useContext
            ? await XmlSerializer.DeserializeAsync<P18EnumEnvelope>(pipe.Reader, P18Part2Context.Default)
            : await XmlSerializer.DeserializeAsync<P18EnumEnvelope>(pipe.Reader);
        Assert.NotNull(pipeBack);
        Assert.Equal(model.Status, pipeBack.Status);
        Assert.Equal(model.BclStatus, pipeBack.BclStatus);
        Assert.Equal(model.Flags, pipeBack.Flags);

        // Special characters (&), dots (1.0), URNs
        foreach (P18FhirStatus val in new[] { P18FhirStatus.VersionOne, P18FhirStatus.Active, P18FhirStatus.Ampersand, P18FhirStatus.DefaultName })
        {
            var m2 = new P18EnumEnvelope { Status = val, BclStatus = P18BclWireStatus.Completed, Flags = P18AccessFlags.None };
            string x2 = useContext ? XmlSerializer.Serialize(m2, P18Part2Context.Default) : XmlSerializer.Serialize(m2);
            P18EnumEnvelope? b2 = useContext ? XmlSerializer.Deserialize<P18EnumEnvelope>(x2, P18Part2Context.Default) : XmlSerializer.Deserialize<P18EnumEnvelope>(x2);
            Assert.Equal(val, b2!.Status);
        }

        // Unmapped CLR member name is rejected when overridden by [XmlEnum]
        Assert.Throws<InvalidOperationException>(() =>
            XmlSerializer.Deserialize<P18EnumEnvelope>("<P18EnumEnvelope status=\"InProgress\"><BclStatus>on-hold</BclStatus><Flags>none</Flags></P18EnumEnvelope>"));
    }

    [Fact]
    public void XmlEnum_InvalidContracts_FailDeterministicallyAtRuntimeAndSourceGeneration()
    {
        Assert.Throws<InvalidOperationException>(() => XmlSerializer.Serialize(P18DuplicateWireEnum.First));
        Assert.Throws<InvalidOperationException>(() => XmlSerializer.Serialize(P18InvalidCharEnum.Bad));
        Assert.Throws<InvalidOperationException>(() => XmlSerializer.Serialize(P18BadFlagsEnum.HasSpace));
        Assert.Throws<InvalidOperationException>(() => XmlSerializer.Serialize(P18DualAttrEnum.Both));

        // Verify Roslyn source generator emits STXG010 for duplicate & invalid [XmlEnum] wire names
        const string source = """
            using System;
            using System.Text.Xml.Serialization;
            namespace GenDiagTest;
            public enum DupEnum { [XmlEnum("same")] A = 0, [XmlEnum("same")] B = 1 }
            public sealed class Holder { public DupEnum Value { get; set; } }
            [XmlSerializable(typeof(Holder))]
            public partial class BadEnumContext : XmlSerializerContext;
            """;
        var tree = CSharpSyntaxTree.ParseText(source);
        var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(typeof(XmlSerializer).Assembly.Location)
            .Distinct(StringComparer.Ordinal)
            .Select(p => MetadataReference.CreateFromFile(p));
        var compilation = CSharpCompilation.Create("GenDiagTest", [tree], refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var generator = new System.Text.Xml.SourceGeneration.XmlSerializerGenerator();
        var driver = CSharpGeneratorDriver.Create(generator).RunGenerators(compilation);
        var diagnostics = driver.GetRunResult().Diagnostics;
        Assert.Contains(diagnostics, d => string.Equals(d.Id, "STXG010", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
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
        Assert.Equal("<P18DefaultValueDto />", omittedXml);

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
        Assert.Contains("enabled=\"false\"", fullXml, StringComparison.Ordinal);
        Assert.Contains("<Count>0</Count>", fullXml, StringComparison.Ordinal);
        Assert.Contains("<Mode>custom</Mode>", fullXml, StringComparison.Ordinal);
        Assert.Contains("<Status>in-progress</Status>", fullXml, StringComparison.Ordinal);
        Assert.Contains("<Price>0</Price>", fullXml, StringComparison.Ordinal);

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
        Assert.NotNull(defaultOff);
        Assert.Equal(0, defaultOff.Count);
        Assert.Null(defaultOff.Mode);

        static void AssertDefaults(P18DefaultValueDto? dto)
        {
            Assert.NotNull(dto);
            Assert.Equal(42, dto.Count);
            Assert.Equal("standard", dto.Mode);
            Assert.Equal(P18FhirStatus.Active, dto.Status);
            Assert.True(dto.Enabled);
            Assert.Equal(9.95m, dto.Price);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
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
        Assert.Contains("NonNullableOrders", xml, StringComparison.Ordinal);
        Assert.Contains("xmlns=\"urn:orders\"", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("xsi:nil", xml, StringComparison.Ordinal);
        // BclTags is null with BCL [XmlArray] (IsNullable = false default) -> omitted
        Assert.DoesNotContain("BclTags", xml, StringComparison.Ordinal);
        // Jagged 2D matrix uses <Row> and <Cell>
        Assert.Contains("<Matrix><Row><Cell>1</Cell><Cell>2</Cell></Row><Row><Cell>3</Cell></Row></Matrix>", xml, StringComparison.Ordinal);
        // Typed [XmlArrayItem] uses <Dog> and <Cat>
        Assert.Contains("<Dog><GoodBoy>true</GoodBoy><Name>Rex</Name></Dog>", xml, StringComparison.Ordinal);
        Assert.Contains("<Cat><Lives>9</Lives><Name>Mittens</Name></Cat>", xml, StringComparison.Ordinal);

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
        Assert.Throws<XmlProcessingException>(() =>
            useContext
                ? XmlSerializer.Deserialize<P18ArrayCompatDto>(nilContainer, P18Part2Context.Default)
                : XmlSerializer.Deserialize<P18ArrayCompatDto>(nilContainer));

        // Non-nullable item rejects xsi:nil="true" on read
        const string nilItem = "<P18ArrayCompatDto xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><NonNullableOrders xmlns=\"urn:orders\"><Order xsi:nil=\"true\" /></NonNullableOrders></P18ArrayCompatDto>";
        Assert.Throws<XmlProcessingException>(() =>
            useContext
                ? XmlSerializer.Deserialize<P18ArrayCompatDto>(nilItem, P18Part2Context.Default)
                : XmlSerializer.Deserialize<P18ArrayCompatDto>(nilItem));

        // Undeclared derived type in typed [XmlArrayItem] collection is rejected (strict allowlist)
        var badPets = new P18ArrayCompatDto { Pets = [new P18UnregisteredBird { Name = "Tweety", Wingspan = 10 }] };
        Assert.Throws<NotSupportedException>(() =>
            useContext
                ? XmlSerializer.Serialize(badPets, P18Part2Context.Default)
                : XmlSerializer.Serialize(badPets));

        static void AssertArrayDto(P18ArrayCompatDto? actual)
        {
            Assert.NotNull(actual);
            Assert.Equal(["A", "B"], actual.Orders);
            Assert.Null(actual.BclTags);
            Assert.NotNull(actual.Matrix);
            Assert.Equal(2, actual.Matrix.Length);
            Assert.Equal([1, 2], actual.Matrix[0]);
            Assert.Equal([3], actual.Matrix[1]);
            Assert.NotNull(actual.Pets);
            Assert.Equal(2, actual.Pets.Length);
            var dog = Assert.IsType<P18Dog>(actual.Pets[0]);
            Assert.Equal("Rex", dog.Name);
            Assert.True(dog.GoodBoy);
            var cat = Assert.IsType<P18Cat>(actual.Pets[1]);
            Assert.Equal("Mittens", cat.Name);
            Assert.Equal(9, cat.Lives);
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

    [Fact]
    public void ApplyDefaultValuesOnRead_DoesNotBypassXmlRequired()
    {
        var opts = new XmlSerializerOptions { ApplyDefaultValuesOnRead = true };
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RequiredWithDefaultModel>("<RequiredWithDefaultModel />", opts));
    }

    [Fact]
    public async Task TypedArrayItems_NullItem_RoundTrips_SyncAndAsync()
    {
        var model = new P18ArrayCompatDto
        {
            Pets = [new P18Dog { Name = "Rex", GoodBoy = true }, null!, new P18Cat { Name = "Mittens", Lives = 9 }]
        };

        string xml = XmlSerializer.Serialize(model);
        var sync = XmlSerializer.Deserialize<P18ArrayCompatDto>(xml);
        Assert.NotNull(sync?.Pets);
        Assert.Equal(3, sync.Pets.Length);
        Assert.IsType<P18Dog>(sync.Pets[0]);
        Assert.Null(sync.Pets[1]);
        Assert.IsType<P18Cat>(sync.Pets[2]);

        await using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        var asyncRes = await XmlSerializer.DeserializeAsync<P18ArrayCompatDto>(ms);
        Assert.NotNull(asyncRes?.Pets);
        Assert.Equal(3, asyncRes.Pets.Length);
        Assert.IsType<P18Dog>(asyncRes.Pets[0]);
        Assert.Null(asyncRes.Pets[1]);
        Assert.IsType<P18Cat>(asyncRes.Pets[2]);
    }

    [Fact]
    public void L13_NegativeSignedEnumDefaultValue_CompilesAndAppliesOnRead()
    {
        P18SignedNegDefaultDto? parsed = XmlSerializer.Deserialize<P18SignedNegDefaultDto>(
            "<P18SignedNegDefaultDto />",
            P18SignedNegContext.Default);
        Assert.NotNull(parsed);
        Assert.Equal(P18SignedNegEnum.Negative, parsed!.State);
        Assert.Equal(P18SignedNegEnum.MinNeg, parsed.Min);
    }
}
