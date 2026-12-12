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
serializer outputs. The [inventory](wire.csv) records each digest and size.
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

The final [diagnostic counts](issues.csv) show zero errors and zero fatal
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
[ITI-55 WSDL and HL7 schema checks](https://github.com/ChaseDRedmon/System.Text.Xml/blob/799c49382490230f84629243ec4235ec87901595/docs/evidence/p15/xcpd/README.md).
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
run=$(mktemp -d)
sha256sum --check --quiet results.sha256
tar -xzf wire.tar.gz -C "$run"
python3 -I -B verify.py "$standards" "$run/wire" > "$run/checked.csv"
cmp wire.csv "$run/checked.csv"
bash validate.sh "$standards" "$run/wire" "$jar" "$validator_home" "$run/validation"
cmp issues.csv "$run/validation/issues.csv"
cmp wire.csv "$run/validation/wire.csv"
python3 -I -B summary.py > "$run/summary.csv"
cmp summary.csv "$run/summary.csv"
```

To recapture against `8856577` use SDK 11.0.101 and runtimes 10.0.8 and
11.0.1. From the repository root set `STX_DIRECTORY_WIRE_DIR` to one
fresh absolute directory for both commands. Run `dotnet test tests/System.Text.Xml.Integration.Tests -c Release`
and repeat for Debug. Pass that directory in place of `"$run/wire"`.

## Directory performance

[Raw trials](timings) and [per-field medians](summary.csv) keep the original
`f11b2b4` and corrected `8856577` workloads separate. Each stage has 126
rows with 10,188 measured operations in total. Both include three fresh
trials, two runtimes, three modes and seven workloads. The earlier rows
are the FHIR subset of the full healthcare run. The new rows use the FHIR
suite alone. SDK 11.0.101, CachyOS x64, concurrency one, loopback Kestrel,
TieredPGO, quick JIT except loops and ReadyToRun were enabled. Compare
modes within each stage. Suite order, runtime warmup and scheduling affect
throughput. The larger new model and message size make the two fixture
generations unsuitable for attributing a serializer change.

| Runtime, 5,000 entries | Stock B/req | Reflection B/req | Generated B/req | Stock req/s | Reflection req/s | Generated req/s |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| .NET 10 GET | 291,647 | 12,052,674 | 212,918 | 8.7 | 3.8 | 53.0 |
| .NET 10 POST | 46,933,377 | 51,596,736 | 39,494,056 | 2.1 | 2.3 | 6.8 |
| .NET 11 GET | 273,211 | 11,240,378 | 134,374 | 9.2 | 4.5 | 60.9 |
| .NET 11 POST | 46,926,247 | 50,542,992 | 39,172,200 | 2.1 | 2.6 | 6.9 |

The generated 5,000-entry response grew from 8,631,154 to 13,442,515
bytes. On the corrected fixture, source generation allocated fewer managed
bytes and completed more requests per second than stock in all seven cells
per runtime. Reflection allocated less than stock in two cells per runtime.
The 5,000-entry tests time just ten GET and six POST requests per trial.
Use longer runs for tail latency or capacity planning. Allocations include
the in-process client and server. They exclude setup and warmup. A GET
serializes a prebuilt model. POST reads the same generated request bytes
in each mode and returns a serialized response. The HttpClient sync case
measures GET and deserialization. Its unobserved transfer size, bandwidth
and first-byte latency stay blank. The harness does not isolate RSS here.

To repeat the corrected workload run `bash measure.sh /absolute/new/folder`
from this directory. The published .NET 10 run used the clean source
worktree. The script extracts the same tracked source for both targets.
The .NET 11 copy retargets just the integration harness and benchmark
contracts with runtime async enabled. [The summary tool](summary.py) checks
the full matrix, counts, payload sizes and latency ordering. The recorded
[.NET 10](timings/assemblies-10.sha256) and [.NET 11](timings/assemblies-11.sha256)
hashes identify the measured DLLs. Path-dependent builds can have different
digests. A preliminary run had the same DLL checks but failed its final
clean-worktree check because evidence files were being drafted there.
All corrected numbers above are from the fresh clean repeat.
