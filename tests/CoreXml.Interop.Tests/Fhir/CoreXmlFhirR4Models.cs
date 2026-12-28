using CoreXml.Nodes;
using CoreXml.Serialization;

namespace CoreXml.Interop.Tests.Fhir;

public static class FhirR4Ns
{
    public const string Fhir = "http://hl7.org/fhir";
    public const string Xhtml = "http://www.w3.org/1999/xhtml";
}

/// <summary>FHIR R4 strict lowercase boolean attribute wrapper (rejects <c>1</c>, <c>0</c>, <c>TRUE</c>).</summary>
public sealed class FhirR4Boolean
{
    [XmlAttribute("id")]
    public string? Id { get; set; }

    [XmlAttribute("value")]
    public string? RawValue
    {
        get => Value is { } v ? (v ? "true" : "false") : null;
        set
        {
            if (value is null)
                Value = null;
            else if (string.Equals(value, "true", StringComparison.Ordinal))
                Value = true;
            else if (string.Equals(value, "false", StringComparison.Ordinal))
                Value = false;
            else
                throw new FormatException("FHIR boolean value must be lowercase 'true' or 'false'.");
        }
    }

    [XmlIgnore]
    public bool? Value { get; set; }

    [XmlElement("extension", Namespace = FhirR4Ns.Fhir, IsUnwrapped = true)]
    public List<FhirR4Extension>? Extensions { get; set; }
}

public sealed class FhirR4String
{
    [XmlAttribute("id")]
    public string? Id { get; set; }

    [XmlAttribute("value")]
    public string? Value { get; set; }

    [XmlElement("extension", Namespace = FhirR4Ns.Fhir, IsUnwrapped = true)]
    public List<FhirR4Extension>? Extensions { get; set; }
}

public sealed class FhirR4Decimal
{
    [XmlAttribute("id")]
    public string? Id { get; set; }

    [XmlAttribute("value")]
    public decimal? Value { get; set; }

    [XmlElement("extension", Namespace = FhirR4Ns.Fhir, IsUnwrapped = true)]
    public List<FhirR4Extension>? Extensions { get; set; }
}

public sealed class FhirR4Integer
{
    [XmlAttribute("id")]
    public string? Id { get; set; }

    [XmlAttribute("value")]
    public int? Value { get; set; }

    [XmlElement("extension", Namespace = FhirR4Ns.Fhir, IsUnwrapped = true)]
    public List<FhirR4Extension>? Extensions { get; set; }
}

public sealed class FhirR4Extension
{
    [XmlAttribute("id")]
    public string? Id { get; set; }

    [XmlAttribute("url")]
    [XmlRequired]
    public string Url { get; set; } = string.Empty;

    [XmlElement("valueCode", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? ValueCode { get; set; }

    [XmlElement("valueString", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? ValueString { get; set; }

    [XmlElement("valueDateTime", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? ValueDateTime { get; set; }

    [XmlElement("valueUri", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? ValueUri { get; set; }

    [XmlElement("valueBoolean", Namespace = FhirR4Ns.Fhir)]
    public FhirR4Boolean? ValueBoolean { get; set; }
}

public sealed class FhirR4Narrative
{
    [XmlElement("status", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Status { get; set; }

    [XmlElement("div", Namespace = FhirR4Ns.Xhtml)]
    public XmlElementNode? Div { get; set; }
}

public sealed class FhirR4Coding
{
    [XmlElement("system", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? System { get; set; }

    [XmlElement("code", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Code { get; set; }

    [XmlElement("display", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Display { get; set; }
}

public sealed class FhirR4CodeableConcept
{
    [XmlElement("coding", Namespace = FhirR4Ns.Fhir, IsUnwrapped = true)]
    public List<FhirR4Coding>? Coding { get; set; }

    [XmlElement("text", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Text { get; set; }
}

public sealed class FhirR4Identifier
{
    [XmlElement("use", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Use { get; set; }

    [XmlElement("system", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? System { get; set; }

    [XmlElement("value", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Value { get; set; }
}

public sealed class FhirR4HumanName
{
    [XmlElement("use", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Use { get; set; }

    [XmlElement("family", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Family { get; set; }

    [XmlElement("given", Namespace = FhirR4Ns.Fhir, IsUnwrapped = true)]
    public List<FhirR4String>? Given { get; set; }
}

public sealed class FhirR4Reference
{
    [XmlElement("reference", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Reference { get; set; }

    [XmlElement("display", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Display { get; set; }
}

public sealed class FhirR4Quantity
{
    [XmlElement("value", Namespace = FhirR4Ns.Fhir)]
    public FhirR4Decimal? Value { get; set; }

    [XmlElement("unit", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Unit { get; set; }

    [XmlElement("system", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? System { get; set; }

    [XmlElement("code", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Code { get; set; }
}

public sealed class FhirR4Meta
{
    [XmlElement("lastUpdated", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? LastUpdated { get; set; }

    [XmlElement("profile", Namespace = FhirR4Ns.Fhir, IsUnwrapped = true)]
    public List<FhirR4String>? Profile { get; set; }
}

public sealed class FhirR4ContainedResource
{
    [XmlElement("Practitioner", Namespace = FhirR4Ns.Fhir)]
    public FhirR4Practitioner? Practitioner { get; set; }
}

[XmlRoot("Practitioner", Namespace = FhirR4Ns.Fhir)]
public sealed class FhirR4Practitioner
{
    [XmlElement("id", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Id { get; set; }

    [XmlElement("active", Namespace = FhirR4Ns.Fhir)]
    public FhirR4Boolean? Active { get; set; }

    [XmlElement("name", Namespace = FhirR4Ns.Fhir, IsUnwrapped = true)]
    public List<FhirR4HumanName>? Name { get; set; }
}

[XmlRoot("Patient", Namespace = FhirR4Ns.Fhir)]
public sealed class FhirR4Patient
{
    [XmlElement("id", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Id { get; set; }

    [XmlElement("meta", Namespace = FhirR4Ns.Fhir)]
    public FhirR4Meta? Meta { get; set; }

    [XmlElement("text", Namespace = FhirR4Ns.Fhir)]
    public FhirR4Narrative? Text { get; set; }

    [XmlElement("contained", Namespace = FhirR4Ns.Fhir, IsUnwrapped = true)]
    public List<FhirR4ContainedResource>? Contained { get; set; }

    [XmlElement("identifier", Namespace = FhirR4Ns.Fhir, IsUnwrapped = true)]
    public List<FhirR4Identifier>? Identifier { get; set; }

    [XmlElement("active", Namespace = FhirR4Ns.Fhir)]
    public FhirR4Boolean? Active { get; set; }

    [XmlElement("name", Namespace = FhirR4Ns.Fhir, IsUnwrapped = true)]
    public List<FhirR4HumanName>? Name { get; set; }

    [XmlElement("gender", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Gender { get; set; }

    [XmlElement("birthDate", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? BirthDate { get; set; }

    [XmlElement("deceasedBoolean", Namespace = FhirR4Ns.Fhir)]
    public FhirR4Boolean? DeceasedBoolean { get; set; }

    [XmlElement("deceasedDateTime", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? DeceasedDateTime { get; set; }

    [XmlElement("generalPractitioner", Namespace = FhirR4Ns.Fhir, IsUnwrapped = true)]
    public List<FhirR4Reference>? GeneralPractitioner { get; set; }
}

[XmlRoot("Observation", Namespace = FhirR4Ns.Fhir)]
public sealed class FhirR4Observation
{
    [XmlElement("id", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Id { get; set; }

    [XmlElement("status", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Status { get; set; }

    [XmlElement("code", Namespace = FhirR4Ns.Fhir)]
    public FhirR4CodeableConcept? Code { get; set; }

    [XmlElement("subject", Namespace = FhirR4Ns.Fhir)]
    public FhirR4Reference? Subject { get; set; }

    [XmlElement("effectiveDateTime", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? EffectiveDateTime { get; set; }

    [XmlElement("valueQuantity", Namespace = FhirR4Ns.Fhir)]
    public FhirR4Quantity? ValueQuantity { get; set; }

    [XmlElement("valueString", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? ValueString { get; set; }

    [XmlElement("valueCodeableConcept", Namespace = FhirR4Ns.Fhir)]
    public FhirR4CodeableConcept? ValueCodeableConcept { get; set; }

    [XmlElement("valueBoolean", Namespace = FhirR4Ns.Fhir)]
    public FhirR4Boolean? ValueBoolean { get; set; }

    [XmlElement("valueDateTime", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? ValueDateTime { get; set; }
}

[XmlRoot("MedicationRequest", Namespace = FhirR4Ns.Fhir)]
public sealed class FhirR4MedicationRequest
{
    [XmlElement("id", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Id { get; set; }

    [XmlElement("status", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Status { get; set; }

    [XmlElement("intent", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Intent { get; set; }

    [XmlElement("medicationCodeableConcept", Namespace = FhirR4Ns.Fhir)]
    public FhirR4CodeableConcept? MedicationCodeableConcept { get; set; }

    [XmlElement("medicationReference", Namespace = FhirR4Ns.Fhir)]
    public FhirR4Reference? MedicationReference { get; set; }

    [XmlElement("subject", Namespace = FhirR4Ns.Fhir)]
    public FhirR4Reference? Subject { get; set; }

    [XmlElement("authoredOn", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? AuthoredOn { get; set; }
}

[XmlRoot("DiagnosticReport", Namespace = FhirR4Ns.Fhir)]
public sealed class FhirR4DiagnosticReport
{
    [XmlElement("id", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Id { get; set; }

    [XmlElement("status", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Status { get; set; }

    [XmlElement("code", Namespace = FhirR4Ns.Fhir)]
    public FhirR4CodeableConcept? Code { get; set; }

    [XmlElement("subject", Namespace = FhirR4Ns.Fhir)]
    public FhirR4Reference? Subject { get; set; }

    [XmlElement("effectiveDateTime", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? EffectiveDateTime { get; set; }

    [XmlElement("issued", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Issued { get; set; }

    [XmlElement("result", Namespace = FhirR4Ns.Fhir, IsUnwrapped = true)]
    public List<FhirR4Reference>? Result { get; set; }

    [XmlElement("conclusion", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Conclusion { get; set; }
}

public sealed class FhirR4CapabilityRest
{
    [XmlElement("mode", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Mode { get; set; }
}

[XmlRoot("CapabilityStatement", Namespace = FhirR4Ns.Fhir)]
public sealed class FhirR4CapabilityStatement
{
    [XmlElement("id", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Id { get; set; }

    [XmlElement("status", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Status { get; set; }

    [XmlElement("date", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Date { get; set; }

    [XmlElement("kind", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Kind { get; set; }

    [XmlElement("fhirVersion", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? FhirVersion { get; set; }

    [XmlElement("format", Namespace = FhirR4Ns.Fhir, IsUnwrapped = true)]
    public List<FhirR4String>? Format { get; set; }

    [XmlElement("rest", Namespace = FhirR4Ns.Fhir, IsUnwrapped = true)]
    public List<FhirR4CapabilityRest>? Rest { get; set; }
}

public sealed class FhirR4OperationOutcomeIssue
{
    [XmlElement("severity", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Severity { get; set; }

    [XmlElement("code", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Code { get; set; }

    [XmlElement("diagnostics", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Diagnostics { get; set; }
}

[XmlRoot("OperationOutcome", Namespace = FhirR4Ns.Fhir)]
public sealed class FhirR4OperationOutcome
{
    [XmlElement("id", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Id { get; set; }

    [XmlElement("issue", Namespace = FhirR4Ns.Fhir, IsUnwrapped = true)]
    public List<FhirR4OperationOutcomeIssue>? Issue { get; set; }
}

public sealed class FhirR4BundleResource
{
    [XmlElement("Patient", Namespace = FhirR4Ns.Fhir)]
    public FhirR4Patient? Patient { get; set; }

    [XmlElement("Observation", Namespace = FhirR4Ns.Fhir)]
    public FhirR4Observation? Observation { get; set; }

    [XmlElement("MedicationRequest", Namespace = FhirR4Ns.Fhir)]
    public FhirR4MedicationRequest? MedicationRequest { get; set; }

    [XmlElement("DiagnosticReport", Namespace = FhirR4Ns.Fhir)]
    public FhirR4DiagnosticReport? DiagnosticReport { get; set; }

    [XmlElement("OperationOutcome", Namespace = FhirR4Ns.Fhir)]
    public FhirR4OperationOutcome? OperationOutcome { get; set; }
}

public sealed class FhirR4BundleEntry
{
    [XmlElement("fullUrl", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? FullUrl { get; set; }

    [XmlElement("resource", Namespace = FhirR4Ns.Fhir)]
    public FhirR4BundleResource? Resource { get; set; }
}

[XmlRoot("Bundle", Namespace = FhirR4Ns.Fhir)]
public sealed class FhirR4Bundle
{
    [XmlElement("id", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Id { get; set; }

    [XmlElement("type", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Type { get; set; }

    [XmlElement("timestamp", Namespace = FhirR4Ns.Fhir)]
    public FhirR4String? Timestamp { get; set; }

    [XmlElement("total", Namespace = FhirR4Ns.Fhir)]
    public FhirR4Integer? Total { get; set; }

    [XmlElement("entry", Namespace = FhirR4Ns.Fhir, IsUnwrapped = true)]
    public List<FhirR4BundleEntry>? Entry { get; set; }
}

[XmlSourceGenerationOptions(DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull)]
[XmlSerializable(typeof(FhirR4Patient))]
[XmlSerializable(typeof(FhirR4Observation))]
[XmlSerializable(typeof(FhirR4MedicationRequest))]
[XmlSerializable(typeof(FhirR4DiagnosticReport))]
[XmlSerializable(typeof(FhirR4CapabilityStatement))]
[XmlSerializable(typeof(FhirR4OperationOutcome))]
[XmlSerializable(typeof(FhirR4Practitioner))]
[XmlSerializable(typeof(FhirR4Bundle))]
public partial class CoreXmlFhirR4Context : XmlSerializerContext;
