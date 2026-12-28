using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using CoreXml.Interop.Tests.Fhir;
using CoreXml.Nodes;
using CoreXml.Serialization;
using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;

namespace CoreXml.Fhir.Benchmarks;

public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "--verify", StringComparison.Ordinal))
        {
            VerifyAll();
            return 0;
        }

        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
        return 0;
    }

    private static void VerifyAll()
    {
        var firelySer = new FhirXmlSerializer();
        var firelyDeser = new FhirXmlDeserializer();
        var reflOptions = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };

        (string Name, Resource Firely, object Typed)[] cases =
        [
            ("Patient", FhirBenchFixtures.Patient, FhirBenchFixtures.TypedPatient),
            ("Observation", FhirBenchFixtures.Observation, FhirBenchFixtures.TypedObservation),
            ("Bundle-50", FhirBenchFixtures.Bundle50, FhirBenchFixtures.TypedBundle50),
            ("Bundle-250", FhirBenchFixtures.Bundle250, FhirBenchFixtures.TypedBundle250),
        ];

        foreach ((string name, Resource firely, object typed) in cases)
        {
            byte[] fBytes = firelySer.SerializeToBytes(firely);
            Resource fBase = firelyDeser.DeserializeResource(Encoding.UTF8.GetString(fBytes));

            Resource engineParsed = CoreXmlFirelyXmlEngine.DeserializeResource(fBytes);
            if (!engineParsed.IsExactly(fBase))
                throw new InvalidOperationException($"[verify] {name}: CoreXmlFirelyXmlEngine.Deserialize mismatch.");
            byte[] engineBytes = CoreXmlFirelyXmlEngine.SerializeToUtf8Bytes(engineParsed);
            if (!firelyDeser.DeserializeResource(Encoding.UTF8.GetString(engineBytes)).IsExactly(fBase))
                throw new InvalidOperationException($"[verify] {name}: CoreXmlFirelyXmlEngine.Serialize mismatch.");

            byte[] genBytes = XmlSerializer.SerializeToUtf8Bytes(typed, typed.GetType(), CoreXmlFhirR4Context.Default);
            byte[] reflBytes = XmlSerializer.SerializeToUtf8Bytes(typed, typed.GetType(), reflOptions);
            Resource genAsFirely = firelyDeser.DeserializeResource(Encoding.UTF8.GetString(genBytes));
            Resource reflAsFirely = firelyDeser.DeserializeResource(Encoding.UTF8.GetString(reflBytes));
            if (!genAsFirely.IsExactly(reflAsFirely))
                throw new InvalidOperationException($"[verify] {name}: SourceGen vs Reflection mismatch.");
            object? genBack = XmlSerializer.Deserialize(genBytes, typed.GetType(), CoreXmlFhirR4Context.Default);
            object? reflBack = XmlSerializer.Deserialize(reflBytes, typed.GetType(), reflOptions);
            if (genBack is null || reflBack is null)
                throw new InvalidOperationException($"[verify] {name}: CoreXml typed deserialize returned null.");

            Console.WriteLine($"[PASS] {name}: Firely={fBytes.Length:N0} B, CoreXmlPoco={engineBytes.Length:N0} B, SourceGen={genBytes.Length:N0} B, Reflection={reflBytes.Length:N0} B");
        }
    }
}

internal static class FhirBenchFixtures
{
    public static readonly Patient Patient = CreatePatient(1);
    public static readonly Observation Observation = CreateObservation(1);
    public static readonly Bundle Bundle50 = CreateBundle(50);
    public static readonly Bundle Bundle250 = CreateBundle(250);

    public static readonly FhirR4Patient TypedPatient = CreateTypedPatient(1);
    public static readonly FhirR4Observation TypedObservation = CreateTypedObservation(1);
    public static readonly FhirR4Bundle TypedBundle50 = CreateTypedBundle(50);
    public static readonly FhirR4Bundle TypedBundle250 = CreateTypedBundle(250);

    private static Patient CreatePatient(int i) => new()
    {
        Id = $"pat-{i}",
        Active = true,
        Identifier = [new Identifier("http://example.org/mrn", $"MRN-{i:D6}")],
        Name = [new HumanName { Use = HumanName.NameUse.Official, Family = "Synthetic", Given = [$"Patient{i}", "Q"] }],
        Gender = AdministrativeGender.Female,
        BirthDate = "1985-04-12",
        Text = new Narrative
        {
            Status = Narrative.NarrativeStatus.Generated,
            Div = $"<div xmlns=\"http://www.w3.org/1999/xhtml\"><p>Patient <b>Synthetic</b> #{i}</p></div>",
        },
    };

    private static Observation CreateObservation(int i) => new()
    {
        Id = $"obs-{i}",
        Status = ObservationStatus.Final,
        Code = new CodeableConcept("http://loinc.org", "29463-7", "Body Weight"),
        Subject = new ResourceReference($"Patient/pat-{i}"),
        Effective = new FhirDateTime("2025-01-15T09:15:00Z"),
        Value = new Quantity { Value = 72.50m, Unit = "kg", System = "http://unitsofmeasure.org", Code = "kg" },
    };

    private static Bundle CreateBundle(int count)
    {
        var entries = new List<Bundle.EntryComponent>(count);
        for (int i = 0; i < count; i++)
        {
            Resource res = (i & 1) == 0 ? CreatePatient(i) : CreateObservation(i);
            entries.Add(new Bundle.EntryComponent { FullUrl = $"urn:uuid:00000000-0000-4000-8000-{i:x12}", Resource = res });
        }
        return new Bundle { Id = $"bundle-{count}", Type = Bundle.BundleType.Collection, Total = count, Entry = entries };
    }

    private static FhirR4Patient CreateTypedPatient(int i) => new()
    {
        Id = new FhirR4String { Value = $"pat-{i}" },
        Active = new FhirR4Boolean { Value = true },
        Identifier = [new FhirR4Identifier { System = new FhirR4String { Value = "http://example.org/mrn" }, Value = new FhirR4String { Value = $"MRN-{i:D6}" } }],
        Name = [new FhirR4HumanName { Use = new FhirR4String { Value = "official" }, Family = new FhirR4String { Value = "Synthetic" }, Given = [new FhirR4String { Value = $"Patient{i}" }, new FhirR4String { Value = "Q" }] }],
        Gender = new FhirR4String { Value = "female" },
        BirthDate = new FhirR4String { Value = "1985-04-12" },
        Text = new FhirR4Narrative
        {
            Status = new FhirR4String { Value = "generated" },
            Div = XmlElementNode.Parse(Encoding.UTF8.GetBytes($"<div xmlns=\"http://www.w3.org/1999/xhtml\"><p>Patient <b>Synthetic</b> #{i}</p></div>")),
        },
    };

    private static FhirR4Observation CreateTypedObservation(int i) => new()
    {
        Id = new FhirR4String { Value = $"obs-{i}" },
        Status = new FhirR4String { Value = "final" },
        Code = new FhirR4CodeableConcept
        {
            Coding = [new FhirR4Coding { System = new FhirR4String { Value = "http://loinc.org" }, Code = new FhirR4String { Value = "29463-7" }, Display = new FhirR4String { Value = "Body Weight" } }],
            Text = new FhirR4String { Value = "Body Weight" },
        },
        Subject = new FhirR4Reference { Reference = new FhirR4String { Value = $"Patient/pat-{i}" } },
        EffectiveDateTime = new FhirR4String { Value = "2025-01-15T09:15:00Z" },
        ValueQuantity = new FhirR4Quantity
        {
            Value = new FhirR4Decimal { Value = decimal.Parse("72.50", CultureInfo.InvariantCulture) },
            Unit = new FhirR4String { Value = "kg" },
            System = new FhirR4String { Value = "http://unitsofmeasure.org" },
            Code = new FhirR4String { Value = "kg" },
        },
    };

    private static FhirR4Bundle CreateTypedBundle(int count)
    {
        var entries = new List<FhirR4BundleEntry>(count);
        for (int i = 0; i < count; i++)
        {
            var res = (i & 1) == 0
                ? new FhirR4BundleResource { Patient = CreateTypedPatient(i) }
                : new FhirR4BundleResource { Observation = CreateTypedObservation(i) };
            entries.Add(new FhirR4BundleEntry { FullUrl = new FhirR4String { Value = $"urn:uuid:00000000-0000-4000-8000-{i:x12}" }, Resource = res });
        }
        return new FhirR4Bundle
        {
            Id = new FhirR4String { Value = $"bundle-{count}" },
            Type = new FhirR4String { Value = "collection" },
            Total = new FhirR4Integer { Value = count },
            Entry = entries,
        };
    }
}

[MemoryDiagnoser]
public class FhirSerializeBenchmarks
{
    private readonly FhirXmlSerializer _firely = new();
    private readonly XmlSerializerOptions _refl = new() { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };

    [Params("Patient", "Bundle-50", "Bundle-250")]
    public string Payload { get; set; } = "Patient";

    private Resource _firelyResource = null!;
    private object _typed = null!;

    [GlobalSetup]
    public void Setup()
    {
        (_firelyResource, _typed) = Payload switch
        {
            "Patient" => ((Resource)FhirBenchFixtures.Patient, (object)FhirBenchFixtures.TypedPatient),
            "Bundle-50" => (FhirBenchFixtures.Bundle50, FhirBenchFixtures.TypedBundle50),
            "Bundle-250" => (FhirBenchFixtures.Bundle250, FhirBenchFixtures.TypedBundle250),
            _ => throw new InvalidOperationException(),
        };
    }

    [Benchmark(Baseline = true)]
    public byte[] Firely_SystemXml() => _firely.SerializeToBytes(_firelyResource);

    [Benchmark]
    public byte[] CoreXml_FirelyPoco_Utf8() => CoreXmlFirelyXmlEngine.SerializeToUtf8Bytes(_firelyResource);

    [Benchmark]
    public byte[] CoreXml_SourceGen() => XmlSerializer.SerializeToUtf8Bytes(_typed, _typed.GetType(), CoreXmlFhirR4Context.Default);

    [Benchmark]
    public byte[] CoreXml_Reflection() => XmlSerializer.SerializeToUtf8Bytes(_typed, _typed.GetType(), _refl);
}

[MemoryDiagnoser]
public class FhirDeserializeBenchmarks
{
    private readonly FhirXmlDeserializer _firely = new();
    private readonly XmlSerializerOptions _refl = new() { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };

    [Params("Patient", "Bundle-50", "Bundle-250")]
    public string Payload { get; set; } = "Patient";

    private string _xmlString = string.Empty;
    private byte[] _xmlUtf8 = [];
    private Type _typedType = typeof(FhirR4Patient);

    [GlobalSetup]
    public void Setup()
    {
        var firelySer = new FhirXmlSerializer();
        Resource res;
        (res, _typedType) = Payload switch
        {
            "Patient" => ((Resource)FhirBenchFixtures.Patient, typeof(FhirR4Patient)),
            "Bundle-50" => (FhirBenchFixtures.Bundle50, typeof(FhirR4Bundle)),
            "Bundle-250" => (FhirBenchFixtures.Bundle250, typeof(FhirR4Bundle)),
            _ => throw new InvalidOperationException(),
        };
        _xmlUtf8 = firelySer.SerializeToBytes(res);
        _xmlString = Encoding.UTF8.GetString(_xmlUtf8);
    }

    [Benchmark(Baseline = true)]
    public Resource Firely_SystemXml() => _firely.DeserializeResource(_xmlString);

    [Benchmark]
    public Resource CoreXml_FirelyPoco_Utf8() => CoreXmlFirelyXmlEngine.DeserializeResource(_xmlUtf8);

    [Benchmark]
    public object? CoreXml_SourceGen() => XmlSerializer.Deserialize(_xmlUtf8, _typedType, CoreXmlFhirR4Context.Default);

    [Benchmark]
    public object? CoreXml_Reflection() => XmlSerializer.Deserialize(_xmlUtf8, _typedType, _refl);
}
