using System.Text.Xml;
using System.Text.Xml.Serialization;
using CcdaValidation;

if (args.Length != 2)
{
    throw new ArgumentException("Run validate.py with the built serializer to qualify the input first.");
}

byte[] input = File.ReadAllBytes(args[0]);
var options = new XmlSerializerOptions
{
    DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull,
    UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow,
};
var context = CcdContext.Default;
Console.WriteLine($"Runtime {Environment.Version}");

foreach (bool generated in new[] { false, true })
{
    string mode = generated ? "generated" : "reflection";
    var document = generated
        ? XmlSerializer.Deserialize<ClinicalDocument>(input.AsSpan(), context.Options, context.ClinicalDocument)
        : XmlSerializer.Deserialize<ClinicalDocument>(input.AsSpan(), options);
    if (document is null)
    {
        throw new InvalidDataException($"{mode} returned no ClinicalDocument.");
    }

    // Check the CLR values before writing. The external oracle also checks
    // the wire precision, namespace bindings and every unchanged field.
    if (document.RecordTarget?.PatientRole?.Patient is not
        { MaritalStatusCode: null, RaceCode.NullFlavor: "ASKU", BirthTime.Value: "19920517" })
    {
        throw new InvalidDataException($"{mode} changed PatientRole.Patient absence or birth date.");
    }

    if (document.Component?.StructuredBody?.Components is not { Count: 6 } sections ||
        sections[5].Section?.Entry?.Organizer?.Components is not
        [
            { Observation.Value: { TypeName: "PQ", Value: 170.50m, Unit: "cm" } },
            { Observation.Value: { TypeName: "PQ", Value: 64.20m, Unit: "kg" } },
        ])
    {
        throw new InvalidDataException($"{mode} changed VitalSignsOrganizer.Components or VitalSign.Value.");
    }

    foreach (bool edited in new[] { false, true })
    {
        if (edited)
        {
            document.Title = "Revised synthetic continuity of care";
        }

        byte[] output = generated
            ? XmlSerializer.SerializeToUtf8Bytes(document, context.Options, context.ClinicalDocument)
            : XmlSerializer.SerializeToUtf8Bytes(document, options);
        string name = mode + (edited ? "-edited" : "") + ".xml";
        using var stream = new FileStream(Path.Combine(args[1], name), FileMode.CreateNew, FileAccess.Write);
        stream.Write(output);
        Console.WriteLine(name);
    }
}
