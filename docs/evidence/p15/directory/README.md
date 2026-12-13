# FHIR R4 Directory wire checks

[Issue #621](https://github.com/ChaseDRedmon/System.Text.Xml/issues/621) covers selected
synthetic FHIR resources and SOAP exchanges. The [contracts](../../../../benchmarks/System.Text.Xml.Healthcare.Contracts/Fhir)
belong to the benchmark project. They carry fictional IDs, addresses, phone numbers
and purposes. Do not register them with a directory. Passing these checks does
not establish clinical validity, certification or eligibility for a network.

## What appears on the wire

- The nine [primitive wrappers](../../../../benchmarks/System.Text.Xml.Healthcare.Contracts/Fhir/FhirDirectoryModels.cs)
  can carry an ID and extensions. A missing value omits the attribute. A supplied
  false or zero is still a value. The BCL serializer uses a lexical proxy for
  nullable numeric and Boolean attributes. Leave absent elements null or include
  a real extension such as [data absent reason](https://hl7.org/fhir/R4/extension-data-absent-reason.html).
  Constructing an entirely empty element can still violate [R4 XML](https://hl7.org/fhir/R4/xml.html).
  The contracts cover selected extension choices and finite nesting, a plain
  text XHTML div and selected contact details. The wire checks exercise the
  values used here. They do not make a DTO a general FHIR validator.
- Each [search page](https://hl7.org/fhir/R4/bundle-definitions.html#Bundle.total)
  alternates a matched Organization and an included Endpoint. In the 50-entry
  case, `total` is 25. A reference in the address's `OrgLocation` extension
  points at the contained Location, satisfying [dom-3](https://hl7.org/fhir/R4/domainresource-definitions.html).
  The search fixtures no longer advertise unverified `meta.profile` claims.
- [Directory SOP 1.1](https://rce.sequoiaproject.org/wp-content/uploads/2026/08/SOP-Directory-Requirements-v1.1_508.pdf)
  section 4.1 items 3, 4, 13 and 14 inform the examples. An established record has its
  assigned TEFCAID. A new logical entity without a previous assignment omits
  that identifier. The treatment example uses `T-TREAT` on both Organization
  and Endpoint. It supplies a synthetic NPI with an independently verified
  [check digit](https://www.cms.gov/regulations-and-guidance/administrative-simplification/nationalprovidentstand/downloads/npicheckdigit.pdf).
  A checksum cannot establish assignment or identity. There is no FEIN in
  these fixtures.
- The [RCE service guide](https://rce.sequoiaproject.org/RCEIG/output/)
  constrains the Sequoia profiles. The [connection type](https://hl7.org/fhir/R4/endpoint-definitions.html#Endpoint.connectionType)
  is distinct from the transaction extension. ITI-38 and ITI-39 share `ihe-xca`
  and retain different transaction codes. ITI-55 uses `ihe-xcpd`. Both codes are
  in R4 and [HL7 CodeSystem 2.1.0](https://terminology.hl7.org/5.5.0/CodeSystem-endpoint-connection-type.html),
  where they are deprecated. FHIR REST uses `hl7-fhir-rest`. Only Sequoia's
  separate `https://sequoiaproject.org/fhir/sphd/CodeSystem/EndpointConnectionType`
  supplies `ihe-xcdr`. The Sequoia value set includes both systems.

## Verification results

[Sixty XML bodies](wire.tar.gz) span Debug and Release, .NET 10.0.8 and
11.0.1, stock .NET, reflection and source generation. There are 24 ASP.NET
Core GET and POST response bodies, 12 published nodes, 12 first submissions
and 12 resources with absent primitive values. The last three sets are direct
serializer outputs. The verifier reports each digest and size.
The [external verifier](verify.py) checked the pinned R4 schema, cardinalities
and selected bindings and links on all 60. It rejected 264 mutations. Changes
include an incorrect total, a wrong include mode, invalid connection codes
or systems, a blank attribute, a dangling reference, an incorrect purpose
and a mismatched resource ID.

The [HL7 validator](https://github.com/hapifhir/org.hl7.fhir.core/releases/tag/7.0.10)
also checked all 60 bodies as R4, the 12 published examples against RCE
Participant and 60 Endpoint extracts against RCE Endpoint. The latter are
the first five protocols or transactions from each GET. The 72 additional
checks reuse data from the originals. The initial address with separate
street and suite lines exceeded the Sequoia limit of one line. This caused
600 downstream reference errors. The corrected street and suite share a
line. The Participant example also carries formatted address text and
an administrative contact with a name, phone and email.

The final [diagnostic checks](check.py) found zero errors and zero fatal
issues. Warnings remain for missing optional narratives, the deprecated
codes, Sequoia's HCID and TEFCAID types outside the extensible R4 identifier
list, and Sequoia's XCDR binding. The preferred underlying purpose value
set differs from the RCE-specific binding. The offline run has no terminology
server for media types or general external validation. [The checker](check.py)
requires one OperationOutcome per input and rejects every error and fatal
result, even when the CLI exits successfully. New and absent-value examples
were checked at R4 level only. Neither a positive schema result nor equality
with the BCL serializer constitutes full profile compliance.

The regression passed 860 test executions across the two configurations
and runtimes, followed by four builds and the .NET 10 healthcare preflights
in both configurations. [TefcaSoap12Tests](../../../../tests/System.Text.Xml.CoreWCF.Tests/TefcaSoap12Tests.cs)
checks exactly one response WS-Addressing Action with the expected value
for each of ITI-55, ITI-38, ITI-39 and ITI-80. Separate captures establish
[ITI-38/39/80 schema and action checks](../metadata/README.md) and
[ITI-55 WSDL and HL7 schema checks](../xcpd/README.md).
Those use purpose-built messages. Historical timing fixtures remain separate.
See [remaining network work](coverage.md).

## Reproduce validation

Use Python 3 with lxml 6.2.1, OpenJDK 21 and Linux user/network namespaces.
The [input manifest](standards.sha256) identifies exact files. Use trusted
copies from these publications. Do not substitute a newer snapshot if a
publisher changes a file in place.

| Local name | Publication |
| --- | --- |
| `fhir-all-xsd.zip` | [FHIR R4 schema archive](https://hl7.org/fhir/R4/fhir-all-xsd.zip), including the single-file schema, XHTML and XML imports |
| `CodeSystem-endpoint-connection-type.json` | Same filename under `hl7.fhir.r4.core#4.0.1/package` in the validator cache |
| `endpoint-connection-2.1.0.json` | [HL7 terminology 5.5.0](https://terminology.hl7.org/5.5.0/CodeSystem-endpoint-connection-type.json) |
| `rce.sequoiaproject.org.tgz` | [RCE Directory 1.18.0](https://rce.sequoiaproject.org/RCEIG/output/package.tgz) |
| `sequoiaproject.org.tgz` | [Sequoia 1.19.0](https://sequoiaproject.org/SequoiaProjectHealthcareDirectoryImplementationGuide/output/package.tgz) |
| `us-core.tgz` | [US Core 6.1.0](https://hl7.org/fhir/us/core/STU6.1/package.tgz) |
| `expansions.json` | [US Core expansions](https://hl7.org/fhir/us/core/STU6.1/expansions.json) for the 62-code USPS state list |

[Preparation](prepare.py) pins the [validator JAR](https://github.com/hapifhir/org.hl7.fhir.core/releases/download/7.0.10/validator_cli.jar)
and checks the [package manifests](packages.sha256) in a separate home
under `.fhir/packages`. The package manifest checks cover package metadata,
not every cached byte. RCE declares a development dependency. Use the
specific Sequoia snapshot above, the US Core Organization profile and the
state expansion. The verifier checks the HL7 connection codes directly
against both R4 and 2.1.0. Java uses its own terminology cache. The isolated
CLI may log unsuccessful online update checks before using its local files.

From this evidence directory, set `standards`, `jar` and `validator_home`
to the input directory, validator JAR and populated disposable home.

```bash
set -eu
run=$(mktemp -d)
echo "b9e22321bba1e045517deff5ceace63256c662e19c2e00a064cb3d0af78dc58e  wire.tar.gz" | sha256sum --check
tar -xzf wire.tar.gz -C "$run"
python3 -I -B verify.py "$standards" "$run/wire" > "$run/checked.csv"
echo "e869f418ec7eb8820f937fa4cf7311f821e84bdd7a98a3516fad24292ac29cdf  $run/checked.csv" | sha256sum --check
bash validate.sh "$standards" "$run/wire" "$jar" "$validator_home" "$run/validation"
echo "f579c95cf02d654327f261dc36f23431a19faa5ffdf384ec18f26e75ed9cecd4  $run/validation/issues.csv" | sha256sum --check
cmp "$run/checked.csv" "$run/validation/wire.csv"
```

The digests above cover the retained fixtures. To capture new XML, use the
pinned SDK and both target runtimes. From the repository root set `STX_DIRECTORY_WIRE_DIR` to one
fresh absolute directory for both commands. Run `dotnet test tests/System.Text.Xml.Integration.Tests -c Release`
and repeat for Debug. Run both validators against the new directory and inspect the results separately.
