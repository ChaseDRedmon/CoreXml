# TEFCA XUA in SOAP 1.2 patient discovery

These synthetic cases cover the wire changes in [#618](https://github.com/ChaseDRedmon/System.Text.Xml/issues/618).
The messages contain no patient data, credentials or trusted keys. They are unsigned and have
fixed example lifetimes. Successful parsing or schema validation confers no identity, permission,
freshness, directory membership, conformance certification or authorization to exchange data.

## What changed

- The timestamp now carries an attribute in the WS-Security utility namespace. The BCL needs
  `Form = Qualified` even when its containing element has that namespace. A default element
  namespace does not qualify a bare `Id`. Reflection and generated binding use the same expanded name.
  This is a wire correction. The old unqualified attribute survives only in the legacy compatibility test.
  [WS-Security section 4](https://docs.oasis-open.org/wss-m/wss/v1.1.1/os/wss-SOAPMessageSecurity-v1.1.1-os.html)
  describes ID references. Resolving a timestamp is only one step in checking a signature.
- Role and purpose carry the expanded HL7 v3 `CE` type. The fixture converter checks the namespace,
  then writes a QName. The [XCPD profile](../xcpd/README.md) from #632 already carries the explicit
  `INT` on the matching score. The older ITI-55 throughput DTO remains a separate workload.
  These two fixed types need no generic nested type activation from #520.
- The TEFCA fixture adds a separate exchange purpose vocabulary, role and home community, an example
  `Organization/clinic-0001` and a patient CX string tied to the query’s `livingSubjectId` and assigning
  authority. QTF-504 requires the patient identifier when known. Using the XACML resource claim
  for this example is a mapping choice. No directory lookup is performed. The NPI is a dummy
  value for the clinician cases only. The IAS example changes the subject and role.
- Carequality keeps its existing NHIN code system. `TREATMENT` and `PAYMENT` map to their own
  labels. Unrecognized codes omit the display name. Tests now look up claims by name and
  send reordered claims through CoreWCF. Missing optional security members are omitted.
  Reflection had previously emitted nil signatures and keys in the new bearer case.
- The single-statement legacy fixture retains its nested text, unqualified ID, pre-change
  subject, authentication and signature shapes, context-wide null handling and fast read/write
  assertions. Both projections support segmented writes. Segmented reads pass for the legacy
  shape and explicitly reject the corrected header’s custom converter with `NotSupportedException`.
  The corrected header passes normal reflection, generated and CoreWCF reads.
  QName comparisons resolve namespaces before disregarding prefix spelling.

## Sources and limits

The [RCE index](https://rce.sequoiaproject.org/tefca-and-rce-resources/) links
[QTF 2.1](https://rce.sequoiaproject.org/wp-content/uploads/2025/12/QTF-2.1-Draft-12.04.25-clean1.pdf)
(effective December 4, 2025, despite the filename) and the
[Exchange Purposes SOP 5.1](https://rce.sequoiaproject.org/wp-content/uploads/2026/07/Exchange-Purposes-SOP-v5.1_7.1.2026_508.pdf)
(effective August 3, 2026). The cases exercise selected QTF-504 and 604 content.
QTF-501 signing rules, assertion reissuance, the optional QTF-505 consent option,
individual access policy enforcement and the full XP hierarchy are outside this fixture.

| XP code under `2.16.840.1.113883.3.7204.1.5.2.1` | Scope exercised |
| --- | --- |
| T-TREAT | Clinician bearer, actual SOAP exchange |
| T-TRTMNT | Clinician holder-of-key structure, actual SOAP exchange |
| T-IAS | Individual bearer, actual SOAP exchange |
| T-PYMNT, T-HCO, T-PH, T-GOVDTRM | Cross-read and display checks only |

[IHE ITI-40](https://profiles.ihe.net/ITI/TF/Volume2/ITI-40.html) defines XUA roles,
purpose and subject confirmation support. [SAML Core section 2.4](https://docs.oasis-open.org/security/saml/v2.0/saml-core-2.0-os.pdf#page=20)
and [SAML Profiles section 3.1](https://docs.oasis-open.org/security/saml/v2.0/saml-profiles-2.0-os.pdf#page=12)
inform the subject, recipient, locality and the optional holder-of-key structure. The latter
contains just a synthetic `ds:KeyName`. No possession proof, signature or encryption occurs.
The audience identifies the fictional service, independent of the loopback HTTP port.

## Evidence and reproduction

At `e318e1b3159cc0a0816b0c491608590177df88ea`, the CoreWCF suite passed 184 tests
plus 19 TEFCA and Carequality integration checks per runtime and configuration. That is 812
executions over .NET 10.0.8 and 11.0.1, Release and Debug, with no failures or skips.
The separate CoreWCF builds and .NET 10 healthcare benchmark preflights also passed.
The initial client qualification error and two wire failures above were corrected before this run.

The service formatter builds each request and the Kestrel endpoint binds it. The
[Release](data/validated-Release.txt) and [Debug](data/validated-Debug.txt) logs
give hashes for 72 envelopes. [18 raw .NET 11 Release captures](data/wire) are included.
The offline checker compiles the pinned OASIS, W3C and HL7 types, checks the header,
timestamp and assertion independently, then checks named claims and values. It also checks
each action against the IHE WSDL, correlates replies, and validates each HL7 body with
`xmllint --nonet`. HL7 datatype schemas inherit their including schema's namespace.
The fixture checks supply additional semantics where schemas allow arbitrary content.
All 144 in-memory mutations were rejected by the checker, covering bare ID, wrong type,
an NHIN OID in the TEFCA claim, and a missing purpose. This checker is for trusted synthetic tests only.

Use a local IHE checkout as in the [XCPD instructions](../xcpd/README.md), Python with
`lxml` (6.2.1 here), `xmllint` and a new schema folder. From this directory run

```bash
mkdir "$schemas"
while read -r digest url; do
    curl -fsSL "$url" -o "$schemas/${url##*/}"
    printf '%s  %s\n' "$digest" "$schemas/${url##*/}" | sha256sum -c -
done < schemas.sha256
python3 -I -B verify.py "$ihe" "$schemas" data/wire
python3 -I -B summary.py | diff - data/medians.txt
```

To check fresh captures, set `STX_XCPD_WIRE_DIR` to a new absolute directory before running
`dotnet test tests/System.Text.Xml.CoreWCF.Tests -c Release --filter FullyQualifiedName~TefcaXuaTests`
from the repository root. Substitute `"$STX_XCPD_WIRE_DIR"/Release/*` for `data/wire` above.
New message IDs and ports will change hashes.

## Loopback allocation and latency

[All medians](data/medians.txt) derive from [18 raw CSVs](data) with three rotating orders.
Each process sends one check, 512 warmups and 1,024 measured requests per purpose.
The 55,296 measured exchanges use one outstanding call, four logical CPUs, workstation GC,
tiered compilation and PGO. The same stock-serialized payload shape is used for every receiver.
Only endpoint and message identity vary within a profile. The benchmark measures the client and
server in one process, including response buffering and comparison. It checks dispatch count,
claims before and after the loop, and every reply after updating its correlation ID. It excludes XML
schema processing, signing, TLS and external exchanges. These workloads are new, with no matching
historical baseline. The stock column is the contemporaneous CoreWCF XmlSerializer comparison.

| .NET 11 case | Stock B/request | Reflection | Generated | Stock req/s | Reflection | Generated |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| T-TREAT | 141,424 | 92,878 | 92,678 | 1,228 | 1,053 | 1,123 |
| T-TRTMNT | 142,364 | 93,054 | 93,067 | 1,161 | 869 | 982 |
| T-IAS | 140,723 | 90,998 | 91,031 | 1,527 | 980 | 1,067 |

Generated binding allocated about 35% less per exchange in each case. Stock had higher
median throughput on both runtimes in these trials. Gen 0 totals were 24 for stock and 15
per System.Text.Xml mode per purpose and runtime across three trials. No Gen 1 or Gen 2
collections occurred during the measured windows. The trials are short and order sensitive.

To rerun on Linux, use `bash measure.sh "$source_root" "$fresh_output" 4-7` with a clean source
checkout, a new external directory, and four available CPUs. Run `python3 -I -B summary.py "$fresh_output"`.
The harness compares loaded-path DLL copies to project builds and records hashes. Its standalone
build disables NuGet audit for timing reproducibility. This is separate from dependency auditing.
