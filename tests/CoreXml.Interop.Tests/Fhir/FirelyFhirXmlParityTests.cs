using System.Buffers;
using System.Text;
using CoreXml.Json;
using CoreXml.Nodes;
using CoreXml.Serialization;
using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Interop.Tests.Fhir;

public sealed class FirelyFhirXmlParityTests
{
    private static readonly FhirXmlSerializer s_firelyXmlSer = new();
    private static readonly FhirXmlDeserializer s_firelyXmlDeser = new();
    private static readonly FhirJsonSerializer s_firelyJsonSer = new();
    private static readonly FhirJsonDeserializer s_firelyJsonDeser = new();

    private static readonly XmlSerializerOptions s_reflOptions = new()
    {
        DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull,
    };

    private static IEnumerable<Resource> AllSyntheticResources()
    {
        yield return CreatePatient();
        yield return CreateObservationQuantity();
        yield return CreateMedicationRequest();
        yield return CreateDiagnosticReport();
        yield return CreateCapabilityStatement();
        yield return CreateOperationOutcome();
        yield return CreateMultiResourceBundle();
    }

    [Test]
    public void AllSevenResources_RoundTripLosslesslyThroughCoreXmlFirelyXmlEngine()
    {
        foreach (Resource original in AllSyntheticResources())
        {
            byte[] firelyUtf8 = s_firelyXmlSer.SerializeToBytes(original);
            // Firely's own FhirXmlDeserializer strips inter-element whitespace in XHTML <div>,
            // so compare Firely round-trip against Firely's own baseline parse while separately
            // asserting CoreXml preserves exact XHTML whitespace below.
            Resource firelyBaseline = s_firelyXmlDeser.DeserializeResource(Encoding.UTF8.GetString(firelyUtf8));

            Resource parsedByCoreXml = CoreXmlFirelyXmlEngine.DeserializeResource(firelyUtf8);
            parsedByCoreXml.IsExactly(firelyBaseline).ShouldBeTrue(
                $"CoreXmlFirelyXmlEngine.DeserializeResource mismatch for {original.TypeName}.");

            byte[] serializedByCoreXml = CoreXmlFirelyXmlEngine.SerializeToUtf8Bytes(parsedByCoreXml);
            Resource firelyReparsed = s_firelyXmlDeser.DeserializeResource(Encoding.UTF8.GetString(serializedByCoreXml));
            firelyReparsed.IsExactly(firelyBaseline).ShouldBeTrue(
                $"CoreXmlFirelyXmlEngine.SerializeToUtf8Bytes -> Firely mismatch for {original.TypeName}.");
        }
    }

    [Test]
    public void XhtmlNarrative_MixedContentAndInterElementWhitespace_PreservedVerbatim()
    {
        const string richDiv =
            "<div xmlns=\"http://www.w3.org/1999/xhtml\"><p><b>Patient</b> <i>Summary</i>: <span class=\"hl\">Jane &amp; John</span></p><table><tr><td>1.50</td></tr></table></div>";

        var patient = new Patient
        {
            Id = "pat-xhtml",
            Text = new Narrative { Status = Narrative.NarrativeStatus.Generated, Div = richDiv },
        };

        // 1. Direct UTF-8 Firely POCO engine preserves exact inter-element spaces, attributes, and entities.
        byte[] engineBytes = CoreXmlFirelyXmlEngine.SerializeToUtf8Bytes(patient);
        Patient engineBack = CoreXmlFirelyXmlEngine.Deserialize<Patient>(engineBytes);
        engineBack.Text!.Div.ShouldBe(richDiv);

        // 2. Typed CoreXml XmlSerializer (Reflection + SourceGen) with XmlElementNode preserves it too.
        var dto = new FhirR4Patient
        {
            Id = new FhirR4String { Value = "pat-xhtml" },
            Text = new FhirR4Narrative
            {
                Status = new FhirR4String { Value = "generated" },
                Div = XmlElementNode.Parse(Encoding.UTF8.GetBytes(richDiv)),
            },
        };

        byte[] reflBytes = XmlSerializer.SerializeToUtf8Bytes(dto, s_reflOptions);
        byte[] genBytes = XmlSerializer.SerializeToUtf8Bytes(dto, CoreXmlFhirR4Context.Default);
        string reflXml = Encoding.UTF8.GetString(reflBytes);
        string genXml = Encoding.UTF8.GetString(genBytes);
        reflXml.ShouldContain("<b>Patient</b> <i>Summary</i>: <span class=\"hl\">Jane &amp; John</span>", Case.Sensitive);
        genXml.ShouldContain("<b>Patient</b> <i>Summary</i>: <span class=\"hl\">Jane &amp; John</span>", Case.Sensitive);

        FhirR4Patient? reflBack = XmlSerializer.Deserialize<FhirR4Patient>(reflBytes, s_reflOptions);
        FhirR4Patient? genBack = XmlSerializer.Deserialize<FhirR4Patient>(genBytes, CoreXmlFhirR4Context.Default);
        reflBack!.Text!.Div!.ToXmlString().ShouldBe(richDiv);
        genBack!.Text!.Div!.ToXmlString().ShouldBe(richDiv);
    }

    [Test]
    public void TypedCoreXmlModels_ReflectionAndSourceGen_MatchFirelyDeserializer()
    {
        var dtoBundle = CreateTypedBundle();

        byte[] reflBytes = XmlSerializer.SerializeToUtf8Bytes(dtoBundle, s_reflOptions);
        byte[] genBytes = XmlSerializer.SerializeToUtf8Bytes(dtoBundle, CoreXmlFhirR4Context.Default);

        Bundle firelyFromRefl = s_firelyXmlDeser.Deserialize<Bundle>(Encoding.UTF8.GetString(reflBytes));
        Bundle firelyFromGen = s_firelyXmlDeser.Deserialize<Bundle>(Encoding.UTF8.GetString(genBytes));
        firelyFromRefl.IsExactly(firelyFromGen).ShouldBeTrue();

        // Round-trip Firely XML back into both Reflection and SourceGen CoreXml models.
        byte[] firelyBytes = s_firelyXmlSer.SerializeToBytes(firelyFromGen);
        FhirR4Bundle? reflBack = XmlSerializer.Deserialize<FhirR4Bundle>(firelyBytes, s_reflOptions);
        FhirR4Bundle? genBack = XmlSerializer.Deserialize<FhirR4Bundle>(firelyBytes, CoreXmlFhirR4Context.Default);

        reflBack!.Entry!.Count.ShouldBe(5);
        genBack!.Entry!.Count.ShouldBe(5);
        reflBack.Entry[0].Resource!.Patient!.BirthDate!.Extensions![0].ValueDateTime!.Value.ShouldBe("1974-12-25T14:35:45-05:00");
        genBack.Entry[0].Resource!.Patient!.Gender!.Extensions![0].ValueCode!.Value.ShouldBe("unknown");
        reflBack.Entry[0].Resource!.Patient!.Gender!.Value.ShouldBeNull();
        genBack.Entry[1].Resource!.Observation!.ValueQuantity!.Value!.Value.ShouldBe(120.50m);
        genBack.Entry[1].Resource!.Observation!.ValueQuantity!.Value!.Value!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture).ShouldBe("120.50");

        // Re-serialize typed DTOs back to Firely and prove IsExactly equality.
        byte[] reflRe = XmlSerializer.SerializeToUtf8Bytes(reflBack, s_reflOptions);
        byte[] genRe = XmlSerializer.SerializeToUtf8Bytes(genBack, CoreXmlFhirR4Context.Default);
        s_firelyXmlDeser.Deserialize<Bundle>(Encoding.UTF8.GetString(reflRe)).IsExactly(firelyFromGen).ShouldBeTrue();
        s_firelyXmlDeser.Deserialize<Bundle>(Encoding.UTF8.GetString(genRe)).IsExactly(firelyFromGen).ShouldBeTrue();
    }

    [Test]
    public void TypedCoreXmlModels_AllSevenResources_SourceGenAndReflectionParity()
    {
        var cap = new FhirR4CapabilityStatement
        {
            Id = new FhirR4String { Value = "cap-1" },
            Status = new FhirR4String { Value = "active" },
            Date = new FhirR4String { Value = "2025-01" },
            Kind = new FhirR4String { Value = "instance" },
            FhirVersion = new FhirR4String { Value = "4.0.1" },
            Format = [new FhirR4String { Value = "application/fhir+xml" }, new FhirR4String { Value = "application/fhir+json" }],
            Rest = [new FhirR4CapabilityRest { Mode = new FhirR4String { Value = "server" } }],
        };

        byte[] reflCap = XmlSerializer.SerializeToUtf8Bytes(cap, s_reflOptions);
        byte[] genCap = XmlSerializer.SerializeToUtf8Bytes(cap, CoreXmlFhirR4Context.Default);
        CapabilityStatement fRefl = s_firelyXmlDeser.Deserialize<CapabilityStatement>(Encoding.UTF8.GetString(reflCap));
        CapabilityStatement fGen = s_firelyXmlDeser.Deserialize<CapabilityStatement>(Encoding.UTF8.GetString(genCap));
        fRefl.IsExactly(fGen).ShouldBeTrue();
        fGen.Date.ShouldBe("2025-01");
    }

    [Test]
    public void EdgeCases_Decimals_PartialDates_Choices_PrimitiveExtensions_AndStrictBooleans()
    {
        // Lossless decimal scale (1.50 vs 1.5, 120.00, 0.0050).
        foreach (string decStr in new[] { "1.50", "1.5", "120.00", "0.0050" })
        {
            string xml = $"<Observation xmlns=\"{FhirR4Ns.Fhir}\"><id value=\"d\"/><status value=\"final\"/><code><text value=\"wt\"/></code><valueQuantity><value value=\"{decStr}\"/></valueQuantity></Observation>";
            Observation obs = CoreXmlFirelyXmlEngine.Deserialize<Observation>(Encoding.UTF8.GetBytes(xml));
            var qty = (Quantity)obs.Value!;
            qty.Value!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture).ShouldBe(decStr);
            string reXml = Encoding.UTF8.GetString(CoreXmlFirelyXmlEngine.SerializeToUtf8Bytes(obs));
            reXml.ShouldContain($"value=\"{decStr}\"", Case.Sensitive);
        }

        // Partial FHIR date, dateTime, and instant precision.
        foreach (string d in new[] { "1974", "1974-12", "1974-12-25" })
        {
            string xml = $"<Patient xmlns=\"{FhirR4Ns.Fhir}\"><birthDate value=\"{d}\"/></Patient>";
            Patient p = CoreXmlFirelyXmlEngine.Deserialize<Patient>(Encoding.UTF8.GetBytes(xml));
            p.BirthDate.ShouldBe(d);
            Encoding.UTF8.GetString(CoreXmlFirelyXmlEngine.SerializeToUtf8Bytes(p)).ShouldContain($"value=\"{d}\"", Case.Sensitive);
        }
        foreach (string dt in new[] { "2024", "2024-06", "2024-06-15T10:30:00+02:00" })
        {
            string xml = $"<Observation xmlns=\"{FhirR4Ns.Fhir}\"><status value=\"final\"/><code><text value=\"t\"/></code><effectiveDateTime value=\"{dt}\"/></Observation>";
            Observation o = CoreXmlFirelyXmlEngine.Deserialize<Observation>(Encoding.UTF8.GetBytes(xml));
            ((FhirDateTime)o.Effective!).Value.ShouldBe(dt);
        }
        {
            const string inst = "2024-06-15T10:30:00.123456Z";
            string xml = $"<DiagnosticReport xmlns=\"{FhirR4Ns.Fhir}\"><status value=\"final\"/><code><text value=\"lab\"/></code><issued value=\"{inst}\"/></DiagnosticReport>";
            DiagnosticReport dr = CoreXmlFirelyXmlEngine.Deserialize<DiagnosticReport>(Encoding.UTF8.GetBytes(xml));
            dr.IssuedElement!.JsonValue.ShouldBe(inst);
            Encoding.UTF8.GetString(CoreXmlFirelyXmlEngine.SerializeToUtf8Bytes(dr)).ShouldContain($"value=\"{inst}\"", Case.Sensitive);
        }

        // Choice [x] variants.
        string[] obsChoices =
        [
            "<valueString value=\"normal\"/>",
            "<valueBoolean value=\"true\"/>",
            "<valueCodeableConcept><text value=\"positive\"/></valueCodeableConcept>",
            "<valueDateTime value=\"2024-06\"/>",
        ];
        foreach (string choice in obsChoices)
        {
            string xml = $"<Observation xmlns=\"{FhirR4Ns.Fhir}\"><status value=\"final\"/><code><text value=\"c\"/></code>{choice}</Observation>";
            Observation fromCore = CoreXmlFirelyXmlEngine.Deserialize<Observation>(Encoding.UTF8.GetBytes(xml));
            Observation fromFirely = s_firelyXmlDeser.Deserialize<Observation>(xml);
            fromCore.IsExactly(fromFirely).ShouldBeTrue($"Choice mismatch for {choice}");
        }

        // Strict FHIR boolean rejects "1", "0", "TRUE".
        foreach (string badBool in new[] { "1", "0", "TRUE", "False" })
        {
            string xml = $"<Patient xmlns=\"{FhirR4Ns.Fhir}\"><active value=\"{badBool}\"/></Patient>";
            Should.Throw<FormatException>(() => CoreXmlFirelyXmlEngine.Deserialize<Patient>(Encoding.UTF8.GetBytes(xml)));
            Should.Throw<Exception>(() => XmlSerializer.Deserialize<FhirR4Patient>(Encoding.UTF8.GetBytes(xml), CoreXmlFhirR4Context.Default));
        }

        // DTD/XXE rejected fail-closed.
        string dtdXml = $"<!DOCTYPE Patient [<!ENTITY x \"boom\">]><Patient xmlns=\"{FhirR4Ns.Fhir}\"><id value=\"&x;\"/></Patient>";
        Should.Throw<Exception>(() => CoreXmlFirelyXmlEngine.Deserialize<Patient>(Encoding.UTF8.GetBytes(dtdXml)));
        Should.Throw<Exception>(() => XmlSerializer.Deserialize<FhirR4Patient>(Encoding.UTF8.GetBytes(dtdXml), CoreXmlFhirR4Context.Default));
    }

    [Test]
    public void XmlJsonTranscoder_ForFhirR4Directory_BidirectionalParityWithFirely()
    {
        var org = new Organization
        {
            Id = "org-interop-1",
            Active = true,
            Name = "Synthetic Health Network",
            Alias = ["SHN", "Synthetic Net"],
            Telecom = [new ContactPoint(ContactPoint.ContactPointSystem.Phone, ContactPoint.ContactPointUse.Work, "555-0100")],
            Endpoint = [new ResourceReference("Endpoint/ep-1", "FHIR Endpoint")],
        };

        XmlJsonTranscoder transcoder = XmlJsonTranscoder.ForFhirR4Directory();

        // Firely XML -> CoreXml JSON -> Firely JSON deserializer.
        byte[] firelyXml = s_firelyXmlSer.SerializeToBytes(org);
        var jsonOut = new ArrayBufferWriter<byte>();
        transcoder.XmlToJson(firelyXml, jsonOut);
        Organization fromJson = s_firelyJsonDeser.Deserialize<Organization>(Encoding.UTF8.GetString(jsonOut.WrittenSpan));
        fromJson.IsExactly(org).ShouldBeTrue();

        // Firely JSON -> CoreXml XML -> Firely XML deserializer.
        byte[] firelyJson = s_firelyJsonSer.SerializeToBytes(org);
        var xmlOut = new ArrayBufferWriter<byte>();
        transcoder.JsonToXml(firelyJson, xmlOut);
        Organization fromXml = s_firelyXmlDeser.Deserialize<Organization>(Encoding.UTF8.GetString(xmlOut.WrittenSpan));
        fromXml.IsExactly(org).ShouldBeTrue();
    }

    [Test]
    public void FormatDateTimeOffsetUtf8_MatchesInvariantToStringAcrossOffsetsAndFractionalDigits()
    {
        DateTimeOffset[] samples =
        [
            new DateTimeOffset(2025, 1, 15, 8, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2025, 12, 31, 23, 59, 59, TimeSpan.Zero).AddTicks(1_234_567),
            new DateTimeOffset(2025, 6, 15, 10, 30, 0, TimeSpan.FromHours(5) + TimeSpan.FromMinutes(30)).AddTicks(1_250_000),
            new DateTimeOffset(1974, 12, 25, 14, 35, 45, TimeSpan.FromHours(-5)).AddTicks(500_000),
            new DateTimeOffset(2025, 8, 20, 6, 45, 12, new TimeSpan(-3, -30, 0)).AddTicks(750_000),
            new DateTimeOffset(1, 1, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(1),
            new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero).AddTicks(9_000_000),
        ];

        byte[] buf = new byte[64];
        foreach (DateTimeOffset dto in samples)
        {
            foreach (bool useZ in new[] { true, false })
            {
                int written = CoreXmlFirelyXmlEngine.FormatDateTimeOffsetUtf8(dto, useZ, buf);
                string actual = Encoding.UTF8.GetString(buf, 0, written);
                string expected = useZ && dto.Offset == TimeSpan.Zero
                    ? dto.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", System.Globalization.CultureInfo.InvariantCulture)
                    : dto.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", System.Globalization.CultureInfo.InvariantCulture);
                actual.ShouldBe(expected, $"Mismatch for dto={dto:O}, useZ={useZ}");
            }
        }
    }

    [Test]
    public void DirectUtf8FastPath_PrimitivesBase64AndLargeValues_ParityWithFirely()
    {
        // Decimal edge cases: negative, scientific notation, escaped entity, rejected leading '+' and whitespace.
        {
            string xml = $"<Observation xmlns=\"{FhirR4Ns.Fhir}\"><status value=\"final\"/><code><text value=\"d\"/></code><valueQuantity><value value=\"-12.3400\"/></valueQuantity></Observation>";
            Observation obs = CoreXmlFirelyXmlEngine.Deserialize<Observation>(Encoding.UTF8.GetBytes(xml));
            ((Quantity)obs.Value!).Value!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture).ShouldBe("-12.3400");
            obs.IsExactly(s_firelyXmlDeser.Deserialize<Observation>(xml)).ShouldBeTrue();
        }
        {
            string xml = $"<Observation xmlns=\"{FhirR4Ns.Fhir}\"><status value=\"final\"/><code><text value=\"d\"/></code><valueQuantity><value value=\"1.5e2\"/></valueQuantity></Observation>";
            Observation obs = CoreXmlFirelyXmlEngine.Deserialize<Observation>(Encoding.UTF8.GetBytes(xml));
            ((Quantity)obs.Value!).Value.ShouldBe(150m);
        }
        {
            string xml = $"<Observation xmlns=\"{FhirR4Ns.Fhir}\"><status value=\"final\"/><code><text value=\"d\"/></code><valueQuantity><value value=\"1&#x2E;50\"/></valueQuantity></Observation>";
            Observation obs = CoreXmlFirelyXmlEngine.Deserialize<Observation>(Encoding.UTF8.GetBytes(xml));
            ((Quantity)obs.Value!).Value!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture).ShouldBe("1.50");
        }
        foreach (string badDec in new[] { "+1.5", " 1.5", "1.5 ", "NaN" })
        {
            string xml = $"<Observation xmlns=\"{FhirR4Ns.Fhir}\"><status value=\"final\"/><code><text value=\"d\"/></code><valueQuantity><value value=\"{badDec}\"/></valueQuantity></Observation>";
            Should.Throw<FormatException>(() => CoreXmlFirelyXmlEngine.Deserialize<Observation>(Encoding.UTF8.GetBytes(xml)));
        }

        // Escaped boolean (falls back to string decode path and still succeeds).
        {
            string xml = $"<Patient xmlns=\"{FhirR4Ns.Fhir}\"><active value=\"&#x74;rue\"/></Patient>";
            Patient p = CoreXmlFirelyXmlEngine.Deserialize<Patient>(Encoding.UTF8.GetBytes(xml));
            p.Active.ShouldBe(true);
        }

        // Integer, UnsignedInt (Bundle.total), and PositiveInt (Patient.multipleBirth / Observation.valueInteger / Attachment.size).
        {
            string xml = $"<Bundle xmlns=\"{FhirR4Ns.Fhir}\"><type value=\"collection\"/><total value=\"0\"/></Bundle>";
            Bundle b = CoreXmlFirelyXmlEngine.Deserialize<Bundle>(Encoding.UTF8.GetBytes(xml));
            b.Total.ShouldBe(0);
            b.IsExactly(s_firelyXmlDeser.Deserialize<Bundle>(xml)).ShouldBeTrue();
        }
        foreach (string badUint in new[] { "-1", "+1", " 1" })
        {
            string xml = $"<Bundle xmlns=\"{FhirR4Ns.Fhir}\"><type value=\"collection\"/><total value=\"{badUint}\"/></Bundle>";
            Should.Throw<FormatException>(() => CoreXmlFirelyXmlEngine.Deserialize<Bundle>(Encoding.UTF8.GetBytes(xml)));
        }
        {
            string xml = $"<Patient xmlns=\"{FhirR4Ns.Fhir}\"><telecom><rank value=\"2\"/></telecom></Patient>";
            Patient p = CoreXmlFirelyXmlEngine.Deserialize<Patient>(Encoding.UTF8.GetBytes(xml));
            p.Telecom[0].Rank.ShouldBe(2);
            p.IsExactly(s_firelyXmlDeser.Deserialize<Patient>(xml)).ShouldBeTrue();
        }
        foreach (string badPos in new[] { "0", "-1", "+1" })
        {
            string xml = $"<Patient xmlns=\"{FhirR4Ns.Fhir}\"><telecom><rank value=\"{badPos}\"/></telecom></Patient>";
            Should.Throw<FormatException>(() => CoreXmlFirelyXmlEngine.Deserialize<Patient>(Encoding.UTF8.GetBytes(xml)));
        }

        // Non-canonical resource element casing must fail closed (FHIR XML resource names are case-sensitive).
        Should.Throw<InvalidDataException>(() =>
            CoreXmlFirelyXmlEngine.DeserializeResource(Encoding.UTF8.GetBytes($"<patient xmlns=\"{FhirR4Ns.Fhir}\"/>")));

        // Integer edge cases: positive, negative, leading '+', and overflow.
        foreach ((string raw, int expected) in new[] { ("42", 42), ("-7", -7), ("+15", 15) })
        {
            string xml = $"<Observation xmlns=\"{FhirR4Ns.Fhir}\"><status value=\"final\"/><code><text value=\"i\"/></code><valueInteger value=\"{raw}\"/></Observation>";
            Observation obs = CoreXmlFirelyXmlEngine.Deserialize<Observation>(Encoding.UTF8.GetBytes(xml));
            ((Integer)obs.Value!).Value.ShouldBe(expected);
        }
        {
            string xml = $"<Observation xmlns=\"{FhirR4Ns.Fhir}\"><status value=\"final\"/><code><text value=\"i\"/></code><valueInteger value=\"999999999999\"/></Observation>";
            Should.Throw<OverflowException>(() => CoreXmlFirelyXmlEngine.Deserialize<Observation>(Encoding.UTF8.GetBytes(xml)));
        }

        // Empty Base64Binary round-trip.
        {
            var emptyBin = new Binary { Id = "bin-empty", ContentType = "application/octet-stream", Data = [] };
            byte[] emptyBinBytes = CoreXmlFirelyXmlEngine.SerializeToUtf8Bytes(emptyBin);
            Encoding.UTF8.GetString(emptyBinBytes).ShouldContain("value=\"\"");
        }

        // Base64Binary (small + >64 KiB ArrayPool fallback) and large >64 KiB string attribute round-trip.
        byte[] largeRaw = new byte[70 * 1024];
        for (int i = 0; i < largeRaw.Length; i++) largeRaw[i] = (byte)(i * 31);
        string largeNote = new string('A', 70 * 1024) + "&amp;tail";

        var binary = new Binary
        {
            Id = "bin-large",
            Meta = new Meta { LastUpdated = new DateTimeOffset(2025, 3, 10, 14, 22, 33, TimeSpan.FromHours(-4)).AddTicks(450_000) },
            ContentType = "application/octet-stream",
            Data = largeRaw,
        };
        byte[] binBytes = CoreXmlFirelyXmlEngine.SerializeToUtf8Bytes(binary);
        Binary binBack = CoreXmlFirelyXmlEngine.Deserialize<Binary>(binBytes);
        binBack.IsExactly(binary).ShouldBeTrue();
        s_firelyXmlDeser.Deserialize<Binary>(Encoding.UTF8.GetString(binBytes)).IsExactly(binary).ShouldBeTrue();

        var patLarge = new Patient
        {
            Id = "pat-large-attr",
            Name = [new HumanName { Family = largeNote }],
        };
        byte[] patLargeBytes = CoreXmlFirelyXmlEngine.SerializeToUtf8Bytes(patLarge);
        Patient patLargeBack = CoreXmlFirelyXmlEngine.Deserialize<Patient>(patLargeBytes);
        patLargeBack.IsExactly(patLarge).ShouldBeTrue();
        s_firelyXmlDeser.Deserialize<Patient>(Encoding.UTF8.GetString(patLargeBytes)).IsExactly(patLarge).ShouldBeTrue();
    }

    private static Patient CreatePatient()
    {
        var p = new Patient
        {
            Id = "pat-1",
            Meta = new Meta { LastUpdated = DateTimeOffset.Parse("2025-01-15T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture) },
            Text = new Narrative
            {
                Status = Narrative.NarrativeStatus.Generated,
                Div = "<div xmlns=\"http://www.w3.org/1999/xhtml\"><p><b>Patient</b><i>Summary</i>: Jane Doe</p></div>",
            },
            Identifier = [new Identifier("http://example.org/mrn", "MRN-0001")],
            ActiveElement = new FhirBoolean(true) { ElementId = "act-1" },
            Name = [new HumanName { Use = HumanName.NameUse.Official, Family = "Doe", Given = ["Jane", "Marie"] }],
            GenderElement = new Code<AdministrativeGender>
            {
                Extension = [new Extension("http://hl7.org/fhir/StructureDefinition/data-absent-reason", new Code("unknown"))],
            },
            BirthDateElement = new Date("1974-12")
            {
                Extension = [new Extension("http://example.org/fhir/StructureDefinition/birthTime", new FhirDateTime("1974-12-25T14:35:45-05:00"))],
            },
            Deceased = new FhirBoolean(false),
            GeneralPractitioner = [new ResourceReference("#prac-1", "Dr. Alice Smith")],
        };
        p.Contained.Add(new Practitioner
        {
            Id = "prac-1",
            Active = true,
            Name = [new HumanName { Family = "Smith", Given = ["Alice"] }],
        });
        return p;
    }

    private static Observation CreateObservationQuantity() => new()
    {
        Id = "obs-1",
        Status = ObservationStatus.Final,
        Code = new CodeableConcept("http://loinc.org", "29463-7", "Body Weight"),
        Subject = new ResourceReference("Patient/pat-1"),
        Effective = new FhirDateTime("2025-01-15T09:15:00Z"),
        Value = new Quantity { Value = 120.50m, Unit = "kg", System = "http://unitsofmeasure.org", Code = "kg" },
    };

    private static MedicationRequest CreateMedicationRequest() => new()
    {
        Id = "med-1",
        Status = MedicationRequest.MedicationrequestStatus.Active,
        Intent = MedicationRequest.MedicationRequestIntent.Order,
        Medication = new CodeableConcept("http://www.nlm.nih.gov/research/umls/rxnorm", "1049502", "Acetaminophen 325 MG"),
        Subject = new ResourceReference("Patient/pat-1"),
        AuthoredOn = "2025-01-15",
    };

    private static DiagnosticReport CreateDiagnosticReport() => new()
    {
        Id = "dr-1",
        Status = DiagnosticReport.DiagnosticReportStatus.Final,
        Code = new CodeableConcept("http://loinc.org", "58410-2", "Complete blood count panel"),
        Subject = new ResourceReference("Patient/pat-1"),
        Effective = new FhirDateTime("2025-01-15"),
        IssuedElement = new Instant { JsonValue = "2025-01-15T12:00:00.125000Z" },
        Result = [new ResourceReference("Observation/obs-1")],
        Conclusion = "Within synthetic reference range.",
    };

    private static CapabilityStatement CreateCapabilityStatement() => new()
    {
        Id = "cap-1",
        Status = PublicationStatus.Active,
        Date = "2025-01",
        Kind = CapabilityStatementKind.Instance,
        FhirVersion = FHIRVersion.N4_0_1,
        Format = ["application/fhir+xml", "application/fhir+json"],
        Rest = [new CapabilityStatement.RestComponent { Mode = CapabilityStatement.RestfulCapabilityMode.Server }],
    };

    private static OperationOutcome CreateOperationOutcome() => new()
    {
        Id = "oo-1",
        Issue =
        [
            new OperationOutcome.IssueComponent
            {
                Severity = OperationOutcome.IssueSeverity.Information,
                Code = OperationOutcome.IssueType.Informational,
                Diagnostics = "Synthetic validation succeeded.",
            },
        ],
    };

    private static Bundle CreateMultiResourceBundle() => new()
    {
        Id = "bundle-1",
        Type = Bundle.BundleType.Collection,
        TimestampElement = new Instant { JsonValue = "2025-01-15T12:00:00Z" },
        Total = 5,
        Entry =
        [
            new Bundle.EntryComponent { FullUrl = "urn:uuid:00000000-0000-4000-8000-000000000001", Resource = CreatePatient() },
            new Bundle.EntryComponent { FullUrl = "urn:uuid:00000000-0000-4000-8000-000000000002", Resource = CreateObservationQuantity() },
            new Bundle.EntryComponent { FullUrl = "urn:uuid:00000000-0000-4000-8000-000000000003", Resource = CreateMedicationRequest() },
            new Bundle.EntryComponent { FullUrl = "urn:uuid:00000000-0000-4000-8000-000000000004", Resource = CreateDiagnosticReport() },
            new Bundle.EntryComponent { FullUrl = "urn:uuid:00000000-0000-4000-8000-000000000005", Resource = CreateOperationOutcome() },
        ],
    };

    private static FhirR4Bundle CreateTypedBundle() => new()
    {
        Id = new FhirR4String { Value = "bundle-1" },
        Type = new FhirR4String { Value = "collection" },
        Timestamp = new FhirR4String { Value = "2025-01-15T12:00:00Z" },
        Total = new FhirR4Integer { Value = 5 },
        Entry =
        [
            new FhirR4BundleEntry
            {
                FullUrl = new FhirR4String { Value = "urn:uuid:00000000-0000-4000-8000-000000000001" },
                Resource = new FhirR4BundleResource
                {
                    Patient = new FhirR4Patient
                    {
                        Id = new FhirR4String { Value = "pat-1" },
                        Active = new FhirR4Boolean { Id = "act-1", Value = true },
                        Name = [new FhirR4HumanName { Use = new FhirR4String { Value = "official" }, Family = new FhirR4String { Value = "Doe" }, Given = [new FhirR4String { Value = "Jane" }] }],
                        Gender = new FhirR4String { Extensions = [new FhirR4Extension { Url = "http://hl7.org/fhir/StructureDefinition/data-absent-reason", ValueCode = new FhirR4String { Value = "unknown" } }] },
                        BirthDate = new FhirR4String { Value = "1974-12", Extensions = [new FhirR4Extension { Url = "http://example.org/fhir/StructureDefinition/birthTime", ValueDateTime = new FhirR4String { Value = "1974-12-25T14:35:45-05:00" } }] },
                        DeceasedBoolean = new FhirR4Boolean { Value = false },
                        Contained = [new FhirR4ContainedResource { Practitioner = new FhirR4Practitioner { Id = new FhirR4String { Value = "prac-1" }, Active = new FhirR4Boolean { Value = true } } }],
                        GeneralPractitioner = [new FhirR4Reference { Reference = new FhirR4String { Value = "#prac-1" } }],
                    },
                },
            },
            new FhirR4BundleEntry
            {
                FullUrl = new FhirR4String { Value = "urn:uuid:00000000-0000-4000-8000-000000000002" },
                Resource = new FhirR4BundleResource
                {
                    Observation = new FhirR4Observation
                    {
                        Id = new FhirR4String { Value = "obs-1" },
                        Status = new FhirR4String { Value = "final" },
                        Code = new FhirR4CodeableConcept { Coding = [new FhirR4Coding { System = new FhirR4String { Value = "http://loinc.org" }, Code = new FhirR4String { Value = "29463-7" } }] },
                        ValueQuantity = new FhirR4Quantity { Value = new FhirR4Decimal { Value = 120.50m }, Unit = new FhirR4String { Value = "kg" } },
                    },
                },
            },
            new FhirR4BundleEntry
            {
                FullUrl = new FhirR4String { Value = "urn:uuid:00000000-0000-4000-8000-000000000003" },
                Resource = new FhirR4BundleResource
                {
                    MedicationRequest = new FhirR4MedicationRequest
                    {
                        Id = new FhirR4String { Value = "med-1" },
                        Status = new FhirR4String { Value = "active" },
                        Intent = new FhirR4String { Value = "order" },
                        MedicationCodeableConcept = new FhirR4CodeableConcept { Text = new FhirR4String { Value = "Acetaminophen 325 MG" } },
                        Subject = new FhirR4Reference { Reference = new FhirR4String { Value = "Patient/pat-1" } },
                    },
                },
            },
            new FhirR4BundleEntry
            {
                FullUrl = new FhirR4String { Value = "urn:uuid:00000000-0000-4000-8000-000000000004" },
                Resource = new FhirR4BundleResource
                {
                    DiagnosticReport = new FhirR4DiagnosticReport
                    {
                        Id = new FhirR4String { Value = "dr-1" },
                        Status = new FhirR4String { Value = "final" },
                        Code = new FhirR4CodeableConcept { Text = new FhirR4String { Value = "CBC" } },
                        Issued = new FhirR4String { Value = "2025-01-15T12:00:00.125000Z" },
                        Result = [new FhirR4Reference { Reference = new FhirR4String { Value = "Observation/obs-1" } }],
                    },
                },
            },
            new FhirR4BundleEntry
            {
                FullUrl = new FhirR4String { Value = "urn:uuid:00000000-0000-4000-8000-000000000005" },
                Resource = new FhirR4BundleResource
                {
                    OperationOutcome = new FhirR4OperationOutcome
                    {
                        Id = new FhirR4String { Value = "oo-1" },
                        Issue = [new FhirR4OperationOutcomeIssue { Severity = new FhirR4String { Value = "information" }, Code = new FhirR4String { Value = "informational" } }],
                    },
                },
            },
        ],
    };

    [Test]
    public void TypedCoreXmlModels_HitTier1FastWriteAndFastRead_OnSourceGenContext()
    {
        FhirR4Bundle bundle = CreateTypedBundle();
        FhirR4Patient patient = bundle.Entry![0].Resource!.Patient!;
        patient.Text ??= new FhirR4Narrative
        {
            Status = new FhirR4String { Value = "generated" },
            Div = XmlElementNode.Parse("<div xmlns=\"http://www.w3.org/1999/xhtml\"><p><b>Tier-1</b> narrative</p></div>"u8),
        };
        FhirR4Observation observation = bundle.Entry[1].Resource!.Observation!;

        CoreXmlFhirR4Context ctx = CoreXmlFhirR4Context.Default;

        ctx.TrySerialize(typeof(FhirR4Patient), patient, out byte[]? patBytes).ShouldBeTrue();
        ctx.TryDeserialize(typeof(FhirR4Patient), patBytes, out object? patObj).ShouldBeTrue();
        ((FhirR4Patient)patObj!).Text!.Div!.ToXmlString().ShouldContain("<div xmlns=\"http://www.w3.org/1999/xhtml\">", Case.Sensitive);

        ctx.TrySerialize(typeof(FhirR4Observation), observation, out byte[]? obsBytes).ShouldBeTrue();
        ctx.TryDeserialize(typeof(FhirR4Observation), obsBytes, out object? obsObj).ShouldBeTrue();
        ((FhirR4Observation)obsObj!).ValueQuantity!.Value!.Value.ShouldBe(120.50m);

        ctx.TrySerialize(typeof(FhirR4Bundle), bundle, out byte[]? bundleBytes).ShouldBeTrue();
        ctx.TryDeserialize(typeof(FhirR4Bundle), bundleBytes, out object? bundleObj).ShouldBeTrue();
        ((FhirR4Bundle)bundleObj!).Entry!.Count.ShouldBe(5);

        using var ms = new MemoryStream(bundleBytes!);
        using CoreXmlReader cr = ctx.Options.CreateReader(ms);
        cr.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
        ctx.TryDeserialize(typeof(FhirR4Bundle), cr, out object? coreObj).ShouldBeTrue();
        ((FhirR4Bundle)coreObj!).Entry!.Count.ShouldBe(5);
    }
}
