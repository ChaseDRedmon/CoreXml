using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using BclXmlElement = System.Xml.Serialization.XmlElementAttribute;
using BclXmlChoiceIdentifier = System.Xml.Serialization.XmlChoiceIdentifierAttribute;
using BclXmlIgnore = System.Xml.Serialization.XmlIgnoreAttribute;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
    [TestCase(false)]
    [TestCase(true)]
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
                xml.ShouldContain("<valueString>positive</valueString>",Shouldly.Case.Sensitive);
            else if (expected.Value is int)
                xml.ShouldContain("<valueInteger>120</valueInteger>",Shouldly.Case.Sensitive);
            else if (expected.Value is bool)
                xml.ShouldContain("<valueBoolean>true</valueBoolean>",Shouldly.Case.Sensitive);
            else if (expected.Value is FhirQuantity)
                xml.ShouldContain("<valueQuantity>",Shouldly.Case.Sensitive);
            else
                xml.ShouldNotContain("value",Shouldly.Case.Sensitive);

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
            act.ShouldNotBeNull();
            act.Id.ShouldBe(exp.Id);
            if (exp.Value is FhirQuantity eq)
            {
                var aq = act.Value.ShouldBeOfType<FhirQuantity>();
                aq.Value.ShouldBe(eq.Value);
                aq.Unit.ShouldBe(eq.Unit);
            }
            else
            {
                act.Value.ShouldBe(exp.Value);
            }
        }
    }
    [TestCase(false)]
    [TestCase(true)]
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

        xml.ShouldContain("<paragraph>First paragraph</paragraph><note>Inline note</note><table border=\"1\"><caption>Labs</caption></table><paragraph>Second paragraph</paragraph>",Shouldly.Case.Sensitive);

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
            actual.ShouldNotBeNull();
            actual.Title.ShouldBe("Assessment");
            actual.Items.ShouldNotBeNull();
            actual.Items.Length.ShouldBe(4);
            actual.Items[0].ShouldBeOfType<CcdaParagraph>().Text.ShouldBe("First paragraph");
            actual.Items[1].ShouldBeOfType<string>().ShouldBe("Inline note");
            var tbl = actual.Items[2].ShouldBeOfType<CcdaTable>();
            tbl.Border.ShouldBe(1);
            tbl.Caption.ShouldBe("Labs");
            actual.Items[3].ShouldBeOfType<CcdaParagraph>().Text.ShouldBe("Second paragraph");
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task ChoiceIdentifier_SameClrType_ScalarAndCollection_RoundTrip(bool useContext)
    {
        var scalar = new SameTypeScalarChoiceDto { Endpoint = "555-0199", EndpointKind = ContactEndpointKind.Fax };
        string scalarXml = useContext
            ? XmlSerializer.Serialize(scalar, P18ChoiceContext.Default)
            : XmlSerializer.Serialize(scalar);
        scalarXml.ShouldBe("<Contact><fax-number>555-0199</fax-number></Contact>");

        SameTypeScalarChoiceDto? scalarBack = useContext
            ? XmlSerializer.Deserialize<SameTypeScalarChoiceDto>(scalarXml, P18ChoiceContext.Default)
            : XmlSerializer.Deserialize<SameTypeScalarChoiceDto>(scalarXml);
        scalarBack.ShouldNotBeNull();
        scalarBack.Endpoint.ShouldBe("555-0199");
        scalarBack.EndpointKind.ShouldBe(ContactEndpointKind.Fax);

        var col = new SameTypeCollectionChoiceDto
        {
            Parts = ["alpha", "beta", "gamma"],
            PartKinds = [NarrativePartKind.Secondary, NarrativePartKind.Extra, NarrativePartKind.Primary]
        };
        string colXml = useContext
            ? XmlSerializer.Serialize(col, P18ChoiceContext.Default)
            : XmlSerializer.Serialize(col);
        colXml.ShouldContain("<Secondary>alpha</Secondary><Extra xmlns=\"urn:ns:ext\">beta</Extra><Primary>gamma</Primary>",Shouldly.Case.Sensitive);
        colXml.ShouldNotContain("PartKinds",Shouldly.Case.Sensitive);

        await using var ms = new MemoryStream(Encoding.UTF8.GetBytes(colXml));
        SameTypeCollectionChoiceDto? colBack = useContext
            ? await XmlSerializer.DeserializeAsync<SameTypeCollectionChoiceDto>(ms, P18ChoiceContext.Default)
            : await XmlSerializer.DeserializeAsync<SameTypeCollectionChoiceDto>(ms);
        colBack.ShouldNotBeNull();
        colBack.Parts.ShouldBe(["alpha", "beta", "gamma"]);
        colBack.PartKinds.ShouldBe([NarrativePartKind.Secondary, NarrativePartKind.Extra, NarrativePartKind.Primary]);
    }
    [TestCase(false)]
    [TestCase(true)]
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
        xml.ShouldBe("<BclXsdChoiceDto><CodeB>first</CodeB><CodeA>second</CodeA></BclXsdChoiceDto>");

        BclXsdChoiceDto? back = useContext
            ? XmlSerializer.Deserialize<BclXsdChoiceDto>(xml, P18ChoiceContext.Default)
            : XmlSerializer.Deserialize<BclXsdChoiceDto>(xml);
        back.ShouldNotBeNull();
        back.Items.ShouldNotBeNull();
        back.ItemsElementName.ShouldNotBeNull();
        back.Items.ShouldBe(["first", "second"]);
        back.ItemsElementName.ShouldBe([BclItemChoiceKind.CodeB, BclItemChoiceKind.CodeA]);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Choice_SecurityAndValidation_EnforcesAllowlistSingleOccurrenceAndRequired(bool useContext)
    {
        // Unlisted runtime type rejected on write
        var badObs = new FhirObservationChoice { Id = "bad", Value = new UnlistedChoiceType() };
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() =>
            _ = useContext ? XmlSerializer.Serialize(badObs, P18ChoiceContext.Default) : XmlSerializer.Serialize(badObs));

        // Duplicate scalar choice branches rejected on read
        const string dupXml = "<Observation xmlns=\"http://hl7.org/fhir\"><id>1</id><valueString>a</valueString><valueInteger>2</valueInteger></Observation>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            _ = useContext ? XmlSerializer.Deserialize<FhirObservationChoice>(dupXml, P18ChoiceContext.Default) : XmlSerializer.Deserialize<FhirObservationChoice>(dupXml));

        // Unlisted element rejected under Disallow
        var disallowOpts = useContext
            ? new XmlSerializerOptions { TypeInfoResolver = P18ChoiceContext.Default, UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }
            : new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        const string unknownXml = "<Observation xmlns=\"http://hl7.org/fhir\"><id>1</id><valueEvil>x</valueEvil></Observation>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<FhirObservationChoice>(unknownXml, disallowOpts));

        // [XmlRequired] satisfied by any branch, rejected when missing
        string reqXml = useContext
            ? XmlSerializer.Serialize(new RequiredChoiceDto { Payload = 7 }, P18ChoiceContext.Default)
            : XmlSerializer.Serialize(new RequiredChoiceDto { Payload = 7 });
        var reqBack = useContext
            ? XmlSerializer.Deserialize<RequiredChoiceDto>(reqXml, P18ChoiceContext.Default)
            : XmlSerializer.Deserialize<RequiredChoiceDto>(reqXml);
        (reqBack?.Payload).ShouldBe(7);

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            _ = useContext ? XmlSerializer.Deserialize<RequiredChoiceDto>("<RequiredChoiceDto />", P18ChoiceContext.Default)
                       : XmlSerializer.Deserialize<RequiredChoiceDto>("<RequiredChoiceDto />"));

        // Mismatched identifier collection length rejected on write
        var mismatch = new SameTypeCollectionChoiceDto
        {
            Parts = ["a", "b"],
            PartKinds = [NarrativePartKind.Primary]
        };
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            _ = useContext ? XmlSerializer.Serialize(mismatch, P18ChoiceContext.Default) : XmlSerializer.Serialize(mismatch));
    }

    [Test]
    public void AmbiguousChoiceWithoutIdentifier_RejectedInReflection_AndReportsSTXG011InSourceGen()
    {
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            XmlSerializer.Serialize(new AmbiguousChoiceWithoutIdDto { Value = "x" }));

        const string src = """
            using CoreXml.Serialization;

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
        var refs = CoreXml.TestSupport.RoslynTestReferences.Full;
        var compilation = CSharpCompilation.Create("BadChoiceTest", [tree], refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(new CoreXml.SourceGeneration.XmlSerializerGenerator()).RunGenerators(compilation);
        var diagnostics = driver.GetRunResult().Diagnostics;

        var stxg011 = diagnostics.Where(d => string.Equals(d.Id, "CXMLG011", StringComparison.Ordinal)).ShouldHaveSingleItem();
        stxg011.Severity.ShouldBe(DiagnosticSeverity.Error);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void ChoiceEdgeCases_InheritedId_InitOnlyWithPrecedingIgnore_IListAndNil(bool useContext)
    {
        // Inherited [XmlChoiceIdentifier] must be excluded from XML and round-trip cleanly
        var inherited = new InheritedChoiceIdDerived { Endpoint = "555-1234", EndpointKind = ContactEndpointKind.Phone };
        string inheritedXml = useContext
            ? XmlSerializer.Serialize(inherited, P18ChoiceContext.Default)
            : XmlSerializer.Serialize(inherited);
        inheritedXml.ShouldBe("<InheritedContact><Phone>555-1234</Phone></InheritedContact>");
        var inheritedBack = useContext
            ? XmlSerializer.Deserialize<InheritedChoiceIdDerived>(inheritedXml, P18ChoiceContext.Default)
            : XmlSerializer.Deserialize<InheritedChoiceIdDerived>(inheritedXml);
        inheritedBack.ShouldNotBeNull();
        inheritedBack.Endpoint.ShouldBe("555-1234");
        inheritedBack.EndpointKind.ShouldBe(ContactEndpointKind.Phone);

        // init-only [XmlChoiceIdentifier] with preceding [XmlIgnore] property
        var initDto = new InitChoiceIdWithPrecedingIgnoreDto { Endpoint = "a@b.com", Kind = ContactEndpointKind.Email };
        string initXml = useContext
            ? XmlSerializer.Serialize(initDto, P18ChoiceContext.Default)
            : XmlSerializer.Serialize(initDto);
        initXml.ShouldBe("<InitAndIgnoreChoice><Email>a@b.com</Email></InitAndIgnoreChoice>");
        var initBack = useContext
            ? XmlSerializer.Deserialize<InitChoiceIdWithPrecedingIgnoreDto>(initXml, P18ChoiceContext.Default)
            : XmlSerializer.Deserialize<InitChoiceIdWithPrecedingIgnoreDto>(initXml);
        initBack.ShouldNotBeNull();
        initBack.Endpoint.ShouldBe("a@b.com");
        initBack.Kind.ShouldBe(ContactEndpointKind.Email);

        // IList<object> interface collection choice
        var ifaceDto = new InterfaceCollectionChoiceDto { Items = ["hello", 99] };
        string ifaceXml = useContext
            ? XmlSerializer.Serialize(ifaceDto, P18ChoiceContext.Default)
            : XmlSerializer.Serialize(ifaceDto);
        ifaceXml.ShouldBe("<InterfaceChoiceList><Text>hello</Text><Num>99</Num></InterfaceChoiceList>");
        var ifaceBack = useContext
            ? XmlSerializer.Deserialize<InterfaceCollectionChoiceDto>(ifaceXml, P18ChoiceContext.Default)
            : XmlSerializer.Deserialize<InterfaceCollectionChoiceDto>(ifaceXml);
        (ifaceBack?.Items).ShouldNotBeNull();
        ifaceBack.Items.Count.ShouldBe(2);
        ifaceBack.Items[0].ShouldBe("hello");
        ifaceBack.Items[1].ShouldBe(99);

        // xsi:nil on nullable choice branch sets null + identifier; on non-nullable value-type branch throws XmlProcessingException
        const string nilStringXml = "<Contact xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Email xsi:nil=\"true\" /></Contact>";
        var nilContact = useContext
            ? XmlSerializer.Deserialize<SameTypeScalarChoiceDto>(nilStringXml, P18ChoiceContext.Default)
            : XmlSerializer.Deserialize<SameTypeScalarChoiceDto>(nilStringXml);
        nilContact.ShouldNotBeNull();
        nilContact.Endpoint.ShouldBeNull();
        nilContact.EndpointKind.ShouldBe(ContactEndpointKind.Email);

        const string nilIntXml = "<Observation xmlns=\"http://hl7.org/fhir\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><id>1</id><valueInteger xsi:nil=\"true\" /></Observation>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            _ = useContext
                ? XmlSerializer.Deserialize<FhirObservationChoice>(nilIntXml, P18ChoiceContext.Default)
                : XmlSerializer.Deserialize<FhirObservationChoice>(nilIntXml));
    }
}
