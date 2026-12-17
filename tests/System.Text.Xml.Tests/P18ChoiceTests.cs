using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using BclXmlElement = System.Xml.Serialization.XmlElementAttribute;
using BclXmlChoiceIdentifier = System.Xml.Serialization.XmlChoiceIdentifierAttribute;
using BclXmlIgnore = System.Xml.Serialization.XmlIgnoreAttribute;

namespace System.Text.Xml.Tests;

public sealed class FhirQuantity
{
    [XmlElement("value")]
    public decimal Value { get; set; }

    [XmlElement("unit")]
    public string Unit { get; set; } = string.Empty;
}

[XmlRoot("Observation", Namespace = "http://hl7.org/fhir")]
public sealed class FhirObservationChoice
{
    [XmlElement("id", Namespace = "http://hl7.org/fhir")]
    public string Id { get; set; } = string.Empty;

    [XmlElement("valueString", typeof(string), Namespace = "http://hl7.org/fhir")]
    [XmlElement("valueInteger", typeof(int), Namespace = "http://hl7.org/fhir")]
    [XmlElement("valueBoolean", typeof(bool), Namespace = "http://hl7.org/fhir")]
    [XmlElement("valueQuantity", typeof(FhirQuantity), Namespace = "http://hl7.org/fhir")]
    public object? Value { get; set; }
}

public sealed class CcdaParagraph
{
    [XmlText]
    public string Text { get; set; } = string.Empty;
}

public sealed class CcdaTable
{
    [XmlAttribute("border")]
    public int Border { get; set; }

    [XmlElement("caption")]
    public string Caption { get; set; } = string.Empty;
}

[XmlRoot("Section")]
public sealed class CcdaChoiceSection
{
    [XmlElement("title")]
    public string Title { get; set; } = string.Empty;

    [XmlElement("paragraph", typeof(CcdaParagraph))]
    [XmlElement("table", typeof(CcdaTable))]
    [XmlElement("note", typeof(string))]
    public object[]? Items { get; set; }
}

public enum ContactEndpointKind
{
    Phone,
    Email,
    [XmlEnum("fax-number")]
    Fax
}

[XmlRoot("Contact")]
public sealed class SameTypeScalarChoiceDto
{
    [XmlElement("Phone", typeof(string))]
    [XmlElement("Email", typeof(string))]
    [XmlElement("fax-number", typeof(string))]
    [XmlChoiceIdentifier(nameof(EndpointKind))]
    public string? Endpoint { get; set; }

    public ContactEndpointKind EndpointKind { get; set; }
}

public enum NarrativePartKind
{
    Primary,
    Secondary,
    [XmlEnum("urn:ns:ext:Extra")]
    Extra
}

[XmlRoot("Narrative")]
public sealed class SameTypeCollectionChoiceDto
{
    [XmlElement("Primary", typeof(string))]
    [XmlElement("Secondary", typeof(string))]
    [XmlElement("Extra", typeof(string), Namespace = "urn:ns:ext")]
    [XmlChoiceIdentifier(nameof(PartKinds))]
    public List<string>? Parts { get; set; }

    public List<NarrativePartKind>? PartKinds { get; set; }
}

public enum BclItemChoiceKind
{
    CodeA,
    CodeB
}

public sealed class BclXsdChoiceDto
{
    [BclXmlElement("CodeA", typeof(string))]
    [BclXmlElement("CodeB", typeof(string))]
    [BclXmlChoiceIdentifier("ItemsElementName")]
    public string[]? Items { get; set; }

    [BclXmlIgnore]
    public BclItemChoiceKind[]? ItemsElementName { get; set; }
}

public sealed class RequiredChoiceDto
{
    [XmlRequired]
    [XmlElement("Text", typeof(string))]
    [XmlElement("Number", typeof(int))]
    public object? Payload { get; set; }
}

public sealed class UnlistedChoiceType
{
    public string Secret { get; set; } = "nope";
}

public sealed class AmbiguousChoiceWithoutIdDto
{
    [XmlElement("First", typeof(string))]
    [XmlElement("Second", typeof(string))]
    public string? Value { get; set; }
}

public class InheritedChoiceIdBase
{
    public ContactEndpointKind EndpointKind { get; set; }
}

[XmlRoot("InheritedContact")]
public sealed class InheritedChoiceIdDerived : InheritedChoiceIdBase
{
    [XmlElement("Phone", typeof(string))]
    [XmlElement("Email", typeof(string))]
    [XmlChoiceIdentifier(nameof(EndpointKind))]
    public string? Endpoint { get; set; }
}

[XmlRoot("InitAndIgnoreChoice")]
public sealed class InitChoiceIdWithPrecedingIgnoreDto
{
    [XmlIgnore]
    public string IgnoredFirst { get; set; } = "skip";

    [XmlElement("Phone", typeof(string))]
    [XmlElement("Email", typeof(string))]
    [XmlChoiceIdentifier(nameof(Kind))]
    public string? Endpoint { get; set; }

    public ContactEndpointKind Kind { get; init; }
}

[XmlRoot("InterfaceChoiceList")]
public sealed class InterfaceCollectionChoiceDto
{
    [XmlElement("Text", typeof(string))]
    [XmlElement("Num", typeof(int))]
    public IList<object>? Items { get; set; }
}

[XmlSerializable(typeof(FhirObservationChoice))]
[XmlSerializable(typeof(CcdaChoiceSection))]
[XmlSerializable(typeof(SameTypeScalarChoiceDto))]
[XmlSerializable(typeof(SameTypeCollectionChoiceDto))]
[XmlSerializable(typeof(BclXsdChoiceDto))]
[XmlSerializable(typeof(RequiredChoiceDto))]
[XmlSerializable(typeof(InheritedChoiceIdDerived))]
[XmlSerializable(typeof(InitChoiceIdWithPrecedingIgnoreDto))]
[XmlSerializable(typeof(InterfaceCollectionChoiceDto))]
public partial class P18ChoiceContext : XmlSerializerContext;

public sealed class P18ChoiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FhirObservation_ScalarChoice_RoundTrips_AllBranches_SyncAndAsync(bool useContext)
    {
        var cases = new FhirObservationChoice[]
        {
            new() { Id = "obs-1", Value = "positive" },
            new() { Id = "obs-2", Value = 120 },
            new() { Id = "obs-3", Value = true },
            new() { Id = "obs-4", Value = new FhirQuantity { Value = 98.6m, Unit = "degF" } },
            new() { Id = "obs-5", Value = null }
        };

        foreach (var expected in cases)
        {
            string xml = useContext
                ? XmlSerializer.Serialize(expected, P18ChoiceContext.Default)
                : XmlSerializer.Serialize(expected);

            if (expected.Value is string)
                Assert.Contains("<valueString>positive</valueString>", xml, StringComparison.Ordinal);
            else if (expected.Value is int)
                Assert.Contains("<valueInteger>120</valueInteger>", xml, StringComparison.Ordinal);
            else if (expected.Value is bool)
                Assert.Contains("<valueBoolean>true</valueBoolean>", xml, StringComparison.Ordinal);
            else if (expected.Value is FhirQuantity)
                Assert.Contains("<valueQuantity>", xml, StringComparison.Ordinal);
            else
                Assert.DoesNotContain("value", xml, StringComparison.Ordinal);

            FhirObservationChoice? syncBack = useContext
                ? XmlSerializer.Deserialize<FhirObservationChoice>(xml, P18ChoiceContext.Default)
                : XmlSerializer.Deserialize<FhirObservationChoice>(xml);
            AssertObservationEqual(expected, syncBack);

            await using var ms = new MemoryStream();
            if (useContext) await XmlSerializer.SerializeAsync(ms, expected, P18ChoiceContext.Default);
            else await XmlSerializer.SerializeAsync(ms, expected);
            ms.Position = 0;

            FhirObservationChoice? streamBack = useContext
                ? await XmlSerializer.DeserializeAsync<FhirObservationChoice>(ms, P18ChoiceContext.Default)
                : await XmlSerializer.DeserializeAsync<FhirObservationChoice>(ms);
            AssertObservationEqual(expected, streamBack);

            var pipe = new Pipe();
            await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(xml));
            await pipe.Writer.CompleteAsync();
            FhirObservationChoice? pipeBack = useContext
                ? await XmlSerializer.DeserializeAsync<FhirObservationChoice>(pipe.Reader, P18ChoiceContext.Default)
                : await XmlSerializer.DeserializeAsync<FhirObservationChoice>(pipe.Reader);
            AssertObservationEqual(expected, pipeBack);
        }

        static void AssertObservationEqual(FhirObservationChoice exp, FhirObservationChoice? act)
        {
            Assert.NotNull(act);
            Assert.Equal(exp.Id, act.Id);
            if (exp.Value is FhirQuantity eq)
            {
                var aq = Assert.IsType<FhirQuantity>(act.Value);
                Assert.Equal(eq.Value, aq.Value);
                Assert.Equal(eq.Unit, aq.Unit);
            }
            else
            {
                Assert.Equal(exp.Value, act.Value);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CcdaSection_HeterogeneousUnwrappedCollection_PreservesDocumentOrder(bool useContext)
    {
        var section = new CcdaChoiceSection
        {
            Title = "Assessment",
            Items =
            [
                new CcdaParagraph { Text = "First paragraph" },
                "Inline note",
                new CcdaTable { Border = 1, Caption = "Labs" },
                new CcdaParagraph { Text = "Second paragraph" }
            ]
        };

        string xml = useContext
            ? XmlSerializer.Serialize(section, P18ChoiceContext.Default)
            : XmlSerializer.Serialize(section);

        Assert.Contains("<paragraph>First paragraph</paragraph><note>Inline note</note><table border=\"1\"><caption>Labs</caption></table><paragraph>Second paragraph</paragraph>", xml, StringComparison.Ordinal);

        CcdaChoiceSection? syncBack = useContext
            ? XmlSerializer.Deserialize<CcdaChoiceSection>(xml, P18ChoiceContext.Default)
            : XmlSerializer.Deserialize<CcdaChoiceSection>(xml);
        AssertSection(syncBack);

        await using var ms = new MemoryStream();
        if (useContext) await XmlSerializer.SerializeAsync(ms, section, P18ChoiceContext.Default);
        else await XmlSerializer.SerializeAsync(ms, section);
        ms.Position = 0;

        CcdaChoiceSection? asyncBack = useContext
            ? await XmlSerializer.DeserializeAsync<CcdaChoiceSection>(ms, P18ChoiceContext.Default)
            : await XmlSerializer.DeserializeAsync<CcdaChoiceSection>(ms);
        AssertSection(asyncBack);

        static void AssertSection(CcdaChoiceSection? actual)
        {
            Assert.NotNull(actual);
            Assert.Equal("Assessment", actual.Title);
            Assert.NotNull(actual.Items);
            Assert.Equal(4, actual.Items.Length);
            Assert.Equal("First paragraph", Assert.IsType<CcdaParagraph>(actual.Items[0]).Text);
            Assert.Equal("Inline note", Assert.IsType<string>(actual.Items[1]));
            var tbl = Assert.IsType<CcdaTable>(actual.Items[2]);
            Assert.Equal(1, tbl.Border);
            Assert.Equal("Labs", tbl.Caption);
            Assert.Equal("Second paragraph", Assert.IsType<CcdaParagraph>(actual.Items[3]).Text);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChoiceIdentifier_SameClrType_ScalarAndCollection_RoundTrip(bool useContext)
    {
        var scalar = new SameTypeScalarChoiceDto { Endpoint = "555-0199", EndpointKind = ContactEndpointKind.Fax };
        string scalarXml = useContext
            ? XmlSerializer.Serialize(scalar, P18ChoiceContext.Default)
            : XmlSerializer.Serialize(scalar);
        Assert.Equal("<Contact><fax-number>555-0199</fax-number></Contact>", scalarXml);

        SameTypeScalarChoiceDto? scalarBack = useContext
            ? XmlSerializer.Deserialize<SameTypeScalarChoiceDto>(scalarXml, P18ChoiceContext.Default)
            : XmlSerializer.Deserialize<SameTypeScalarChoiceDto>(scalarXml);
        Assert.NotNull(scalarBack);
        Assert.Equal("555-0199", scalarBack.Endpoint);
        Assert.Equal(ContactEndpointKind.Fax, scalarBack.EndpointKind);

        var col = new SameTypeCollectionChoiceDto
        {
            Parts = ["alpha", "beta", "gamma"],
            PartKinds = [NarrativePartKind.Secondary, NarrativePartKind.Extra, NarrativePartKind.Primary]
        };
        string colXml = useContext
            ? XmlSerializer.Serialize(col, P18ChoiceContext.Default)
            : XmlSerializer.Serialize(col);
        Assert.Contains("<Secondary>alpha</Secondary><Extra xmlns=\"urn:ns:ext\">beta</Extra><Primary>gamma</Primary>", colXml, StringComparison.Ordinal);
        Assert.DoesNotContain("PartKinds", colXml, StringComparison.Ordinal);

        await using var ms = new MemoryStream(Encoding.UTF8.GetBytes(colXml));
        SameTypeCollectionChoiceDto? colBack = useContext
            ? await XmlSerializer.DeserializeAsync<SameTypeCollectionChoiceDto>(ms, P18ChoiceContext.Default)
            : await XmlSerializer.DeserializeAsync<SameTypeCollectionChoiceDto>(ms);
        Assert.NotNull(colBack);
        Assert.Equal(["alpha", "beta", "gamma"], colBack.Parts);
        Assert.Equal([NarrativePartKind.Secondary, NarrativePartKind.Extra, NarrativePartKind.Primary], colBack.PartKinds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BclXsdChoiceAttributes_RoundTrip_ReflectionAndSourceGen(bool useContext)
    {
        var dto = new BclXsdChoiceDto
        {
            Items = ["first", "second"],
            ItemsElementName = [BclItemChoiceKind.CodeB, BclItemChoiceKind.CodeA]
        };

        string xml = useContext
            ? XmlSerializer.Serialize(dto, P18ChoiceContext.Default)
            : XmlSerializer.Serialize(dto);
        Assert.Equal("<BclXsdChoiceDto><CodeB>first</CodeB><CodeA>second</CodeA></BclXsdChoiceDto>", xml);

        BclXsdChoiceDto? back = useContext
            ? XmlSerializer.Deserialize<BclXsdChoiceDto>(xml, P18ChoiceContext.Default)
            : XmlSerializer.Deserialize<BclXsdChoiceDto>(xml);
        Assert.NotNull(back);
        Assert.NotNull(back.Items);
        Assert.NotNull(back.ItemsElementName);
        Assert.Equal(["first", "second"], back.Items);
        Assert.Equal([BclItemChoiceKind.CodeB, BclItemChoiceKind.CodeA], back.ItemsElementName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Choice_SecurityAndValidation_EnforcesAllowlistSingleOccurrenceAndRequired(bool useContext)
    {
        // Unlisted runtime type rejected on write
        var badObs = new FhirObservationChoice { Id = "bad", Value = new UnlistedChoiceType() };
        Assert.Throws<NotSupportedException>(() =>
            useContext ? XmlSerializer.Serialize(badObs, P18ChoiceContext.Default) : XmlSerializer.Serialize(badObs));

        // Duplicate scalar choice branches rejected on read
        const string dupXml = "<Observation xmlns=\"http://hl7.org/fhir\"><id>1</id><valueString>a</valueString><valueInteger>2</valueInteger></Observation>";
        Assert.Throws<XmlProcessingException>(() =>
            useContext ? XmlSerializer.Deserialize<FhirObservationChoice>(dupXml, P18ChoiceContext.Default) : XmlSerializer.Deserialize<FhirObservationChoice>(dupXml));

        // Unlisted element rejected under Disallow
        var disallowOpts = useContext
            ? new XmlSerializerOptions { TypeInfoResolver = P18ChoiceContext.Default, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }
            : new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        const string unknownXml = "<Observation xmlns=\"http://hl7.org/fhir\"><id>1</id><valueEvil>x</valueEvil></Observation>";
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<FhirObservationChoice>(unknownXml, disallowOpts));

        // [XmlRequired] satisfied by any branch, rejected when missing
        string reqXml = useContext
            ? XmlSerializer.Serialize(new RequiredChoiceDto { Payload = 7 }, P18ChoiceContext.Default)
            : XmlSerializer.Serialize(new RequiredChoiceDto { Payload = 7 });
        var reqBack = useContext
            ? XmlSerializer.Deserialize<RequiredChoiceDto>(reqXml, P18ChoiceContext.Default)
            : XmlSerializer.Deserialize<RequiredChoiceDto>(reqXml);
        Assert.Equal(7, reqBack?.Payload);

        Assert.Throws<XmlProcessingException>(() =>
            useContext ? XmlSerializer.Deserialize<RequiredChoiceDto>("<RequiredChoiceDto />", P18ChoiceContext.Default)
                       : XmlSerializer.Deserialize<RequiredChoiceDto>("<RequiredChoiceDto />"));

        // Mismatched identifier collection length rejected on write
        var mismatch = new SameTypeCollectionChoiceDto
        {
            Parts = ["a", "b"],
            PartKinds = [NarrativePartKind.Primary]
        };
        Assert.Throws<InvalidOperationException>(() =>
            useContext ? XmlSerializer.Serialize(mismatch, P18ChoiceContext.Default) : XmlSerializer.Serialize(mismatch));
    }

    [Fact]
    public void AmbiguousChoiceWithoutIdentifier_RejectedInReflection_AndReportsSTXG011InSourceGen()
    {
        Assert.Throws<InvalidOperationException>(() =>
            XmlSerializer.Serialize(new AmbiguousChoiceWithoutIdDto { Value = "x" }));

        const string src = """
            using System.Text.Xml.Serialization;

            public sealed class BadChoice
            {
                [XmlElement("A", typeof(string))]
                [XmlElement("B", typeof(string))]
                public string? Value { get; set; }
            }

            [XmlSerializable(typeof(BadChoice))]
            public partial class BadChoiceContext : XmlSerializerContext;
            """;

        var tree = CSharpSyntaxTree.ParseText(src);
        var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(typeof(XmlSerializer).Assembly.Location)
            .Distinct(StringComparer.Ordinal)
            .Select(p => MetadataReference.CreateFromFile(p));
        var compilation = CSharpCompilation.Create("BadChoiceTest", [tree], refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(new System.Text.Xml.SourceGeneration.XmlSerializerGenerator()).RunGenerators(compilation);
        var diagnostics = driver.GetRunResult().Diagnostics;

        var stxg011 = Assert.Single(diagnostics, d => string.Equals(d.Id, "STXG011", StringComparison.Ordinal));
        Assert.Equal(DiagnosticSeverity.Error, stxg011.Severity);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChoiceEdgeCases_InheritedId_InitOnlyWithPrecedingIgnore_IListAndNil(bool useContext)
    {
        // Inherited [XmlChoiceIdentifier] must be excluded from XML and round-trip cleanly
        var inherited = new InheritedChoiceIdDerived { Endpoint = "555-1234", EndpointKind = ContactEndpointKind.Phone };
        string inheritedXml = useContext
            ? XmlSerializer.Serialize(inherited, P18ChoiceContext.Default)
            : XmlSerializer.Serialize(inherited);
        Assert.Equal("<InheritedContact><Phone>555-1234</Phone></InheritedContact>", inheritedXml);
        var inheritedBack = useContext
            ? XmlSerializer.Deserialize<InheritedChoiceIdDerived>(inheritedXml, P18ChoiceContext.Default)
            : XmlSerializer.Deserialize<InheritedChoiceIdDerived>(inheritedXml);
        Assert.NotNull(inheritedBack);
        Assert.Equal("555-1234", inheritedBack.Endpoint);
        Assert.Equal(ContactEndpointKind.Phone, inheritedBack.EndpointKind);

        // init-only [XmlChoiceIdentifier] with preceding [XmlIgnore] property
        var initDto = new InitChoiceIdWithPrecedingIgnoreDto { Endpoint = "a@b.com", Kind = ContactEndpointKind.Email };
        string initXml = useContext
            ? XmlSerializer.Serialize(initDto, P18ChoiceContext.Default)
            : XmlSerializer.Serialize(initDto);
        Assert.Equal("<InitAndIgnoreChoice><Email>a@b.com</Email></InitAndIgnoreChoice>", initXml);
        var initBack = useContext
            ? XmlSerializer.Deserialize<InitChoiceIdWithPrecedingIgnoreDto>(initXml, P18ChoiceContext.Default)
            : XmlSerializer.Deserialize<InitChoiceIdWithPrecedingIgnoreDto>(initXml);
        Assert.NotNull(initBack);
        Assert.Equal("a@b.com", initBack.Endpoint);
        Assert.Equal(ContactEndpointKind.Email, initBack.Kind);

        // IList<object> interface collection choice
        var ifaceDto = new InterfaceCollectionChoiceDto { Items = ["hello", 99] };
        string ifaceXml = useContext
            ? XmlSerializer.Serialize(ifaceDto, P18ChoiceContext.Default)
            : XmlSerializer.Serialize(ifaceDto);
        Assert.Equal("<InterfaceChoiceList><Text>hello</Text><Num>99</Num></InterfaceChoiceList>", ifaceXml);
        var ifaceBack = useContext
            ? XmlSerializer.Deserialize<InterfaceCollectionChoiceDto>(ifaceXml, P18ChoiceContext.Default)
            : XmlSerializer.Deserialize<InterfaceCollectionChoiceDto>(ifaceXml);
        Assert.NotNull(ifaceBack?.Items);
        Assert.Equal(2, ifaceBack.Items.Count);
        Assert.Equal("hello", ifaceBack.Items[0]);
        Assert.Equal(99, ifaceBack.Items[1]);

        // xsi:nil on nullable choice branch sets null + identifier; on non-nullable value-type branch throws XmlProcessingException
        const string nilStringXml = "<Contact xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Email xsi:nil=\"true\" /></Contact>";
        var nilContact = useContext
            ? XmlSerializer.Deserialize<SameTypeScalarChoiceDto>(nilStringXml, P18ChoiceContext.Default)
            : XmlSerializer.Deserialize<SameTypeScalarChoiceDto>(nilStringXml);
        Assert.NotNull(nilContact);
        Assert.Null(nilContact.Endpoint);
        Assert.Equal(ContactEndpointKind.Email, nilContact.EndpointKind);

        const string nilIntXml = "<Observation xmlns=\"http://hl7.org/fhir\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><id>1</id><valueInteger xsi:nil=\"true\" /></Observation>";
        Assert.Throws<XmlProcessingException>(() =>
            useContext
                ? XmlSerializer.Deserialize<FhirObservationChoice>(nilIntXml, P18ChoiceContext.Default)
                : XmlSerializer.Deserialize<FhirObservationChoice>(nilIntXml));
    }
}
