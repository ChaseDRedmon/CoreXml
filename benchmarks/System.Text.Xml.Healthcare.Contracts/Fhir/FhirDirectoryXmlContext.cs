using System.Text.Xml.Serialization;

namespace System.Text.Xml.Healthcare.Contracts.Fhir;

/// <summary>
/// Source-generated <see cref="XmlSerializerContext"/> for Sequoia Project Healthcare Directory
/// FHIR R4 XML resources (<c>Bundle</c>, <c>Organization</c>, <c>Endpoint</c>, <c>Location</c>,
/// Sequoia extensions, and <c>@value</c> primitive wrappers).
/// </summary>
[XmlSourceGenerationOptions(DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull)]
[XmlSerializable(typeof(FhirPrimitiveExtension))]
[XmlSerializable(typeof(FhirExtensionValue))]
[XmlSerializable(typeof(FhirNarrative))]
[XmlSerializable(typeof(FhirPeriod))]
[XmlSerializable(typeof(FhirHumanName))]
[XmlSerializable(typeof(FhirOrganizationContact))]
[XmlSerializable(typeof(FhirEntrySearch))]
[XmlSerializable(typeof(FhirString))]
[XmlSerializable(typeof(FhirId))]
[XmlSerializable(typeof(FhirUri))]
[XmlSerializable(typeof(FhirUrl))]
[XmlSerializable(typeof(FhirCode))]
[XmlSerializable(typeof(FhirInstant))]
[XmlSerializable(typeof(FhirBoolean))]
[XmlSerializable(typeof(FhirDecimal))]
[XmlSerializable(typeof(FhirUnsignedInt))]
[XmlSerializable(typeof(FhirMeta))]
[XmlSerializable(typeof(FhirCoding))]
[XmlSerializable(typeof(FhirCodeableConcept))]
[XmlSerializable(typeof(FhirIdentifier))]
[XmlSerializable(typeof(FhirContactPoint))]
[XmlSerializable(typeof(FhirAddress))]
[XmlSerializable(typeof(FhirReference))]
[XmlSerializable(typeof(FhirPosition))]
[XmlSerializable(typeof(FhirExtension))]
[XmlSerializable(typeof(FhirSubExtension))]
[XmlSerializable(typeof(FhirLocation))]
[XmlSerializable(typeof(FhirEndpoint))]
[XmlSerializable(typeof(FhirContainedResource))]
[XmlSerializable(typeof(FhirOrganization))]
[XmlSerializable(typeof(FhirBundle))]
[XmlSerializable(typeof(FhirBundleLink))]
[XmlSerializable(typeof(FhirBundleEntry))]
[XmlSerializable(typeof(FhirBundleResource))]
public sealed partial class FhirDirectoryXmlContext : XmlSerializerContext;
