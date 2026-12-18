# Finite DTD validation controls (#4)

> **Current Status Note:** The sections below preserve the historical `#4` / P2–P3 source-authorship and `XmlConformance` DTD validation audit specifications. Current shipping `System.Text.Xml` enforces `AllowDtd = false` by default, supports opt-in bounded external DTDs via `XmlSerializerOptions.ExternalDtdResolver` (`IXmlExternalResourceResolver` + `XmlExternalDtdLimits`, P21), and executes automated DTD & W3C conformance tests in `tests/System.Text.Xml.Conformance.Tests` (`318/318`) and `tests/System.Text.Xml.Tests` (`10,349/10,349` `net10.0`, `10,391/10,391` `net11.0` in P29 Gate 1).

Independent fixture oracle: `tools/XmlConformance/DtdValidationOracle.cs`.
Twenty-two previously verified originals plus `valid-sa-069`, `rmt-e2e-24`,
`rmt-e2e-2a`, `rmt-e2e-2b`, E15e/f/g/h and E9a/b in source; no vendored XML or parser-derived expected
results. This is not a validating implementation, execution approval, full W3C
coverage, XML certification, or replacement-backend evidence. Existing oracles
and nonvalidating profiles are unchanged. `Expected` uses catalog TYPE literals:
`valid` means valid with DTD validation; `invalid` means well-formed but invalid,
not malformed XML. A nonvalidating reader may accept the invalid control.

## Production opt-in validator integration (source only)

`XmlSerializerOptions.ValidateInternalDtd(Stream/TextReader)` is a separate
whole-document consumer of the real candidate event facade, not of this oracle
or its catalog expectations. See the historical parser-feasibility design note (`p-dtd-public-validator-api-whole-document-validity-source-only`) for the public result contract and remaining gates.
It requires frozen `AllowDtd=true`, `UseNativeReader=false` before input and
retains strict byte decoding, bounded priming, borrowed input, namespaces,
quotas, failure normalization and unconditional external-resource denial.
The reviewed content/attribute helpers are unchanged. Declaration evidence and
parser-site E15 observations are enabled before parse; actual E13 missing
references yield definitive EntityDeclared invalidity without replacement text.
Missing content suspends helper observations/Finish, including IDREF reconciliation;
missing attribute values retain the attribute helper's incomplete-evidence guard.
The real facade still reads every remaining event to true EOF or throws.

`Valid` requires complete supported declaration/content/attribute evidence and
EOF. `Invalid` retains the first definite rule/message/actual location and may
have incomplete evidence. `Incomplete` means no observed definite violation but
coverage is unavailable (including absent DOCTYPE). An empty declaration set is
not an absent DOCTYPE: the actual root then has no declaration and is invalid.
Parser/syntax/policy/resource/I/O failures are thrown separately, without fallback.
No fabricated URI, fixture IDs, expected-status branch or typed materialization
is used. Ordinary CreateReader/CreateEventReader/serializer behavior is unchanged.

All prior normative oracles, case order, fixture bytes and reports are preserved.
No corpus content access, tests authored/run, build/runtime or network occurred.
Compilation and actual behavior remain unverified; independent source review and
coordinator-authorized regression/build gates remain required. This source change
is neither execution/readiness approval nor general validation certification.

## P-production-DTD-report: separate public validation report (source only)

Explicit dispatch only:

```text
XmlConformance --validate-production-dtd <pinned-archive> <new-report.json>
```

This calls the actual public
`System.Text.Xml.XmlSerializerOptions.ValidateInternalDtd(Stream)` twice per
original, with fresh options and streams: a read-only original-byte MemoryStream,
then the existing nonseekable ShortReadStream capped at three bytes/read.
There is no decoding/re-encoding, derived input, resolver, dependency supply,
System.Xml validation substitution or expected-driven observed verdict.
`AllowDtd=true`, `UseNativeReader=false`, `MaxDepth=128`,
`MaxCharactersInDocument=4194304`, `MaxCharactersFromEntities=1048576`.
The public candidate's existing entity and content-model depth ceilings are
both 64; external resources remain denied. These are finite-profile limits,
not claims about general DTD support or arbitrary parser stack depth.

The existing complete archive snapshot/hash/layout/member authentication runs
unchanged before **any** XML reader: archive pin
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`,
then every selected input and dependency in row order, input first. Dependencies
are authenticated inventory only; their bytes never reach the public validator.
The production-only case limit is 35; the native limit stays 32. Historical32
and Required2 pins, expectations and order are unchanged. Results are ordered:

- 0..31: `historical32`, the complete historical oracle in its existing order.
- 32..33: `required2`, `ibm-valid-P60-ibm60v02.xml`, then
  `ibm-invalid-P60-ibm60i01.xml`; distinct from historical valid-sa-078.
- 34: `e13`, separate `rmt-e3e-13`, input
  `xmlconf/eduni/errata-3e/E13.xml`, 252 bytes, SHA-256
  `40470ff5f2281476ed4521e066d85122e9cc240f1fa916f97bd095644540fa14`
  (the existing EditionMatrix exact original pin). Independent expectation:
  invalid, XML 1.0 Fifth Edition §4.1 VC: Entity Declared, not syntax acceptance.

Seven dependency-bearing historical originals are explicitly `policy-excluded`:
`valid-ext-sa-001`, `valid-not-sa-007`, `valid-not-sa-005`,
`ibm-invalid-P32-ibm32i01.xml`, `ibm-invalid-P32-ibm32i03.xml`,
`ibm-invalid-P32-ibm32i04.xml`, `ibm-invalid-P49-ibm49i01.xml`.
They earn neither normative pass nor implementation fail. Their actual original
inputs are still executed on both transports with no dependency supplied.
Separate `DenialAgreement` requires both actual public XmlExceptions wrapping
the production parser's `ExternalResource` rejection, plus transport agreement.
The reporter inspects the inner exception's nonpublic Code only after matching
its exact production assembly/type (not the separate experimental parser).
Missing code is not policy credit; no message matching or expected/ID-based
policy verdict is used. Denial is not evidence of normative validity/invalidity.

### Exact JSON shape and gate

PascalCase keys are always emitted, including nulls. `s` = string, `b` = boolean,
`n` = integer, `?` = nullable. Arrays retain execution/authentication order.

```text
Report {
  Mode:s = "finite-pinned-production-internal-dtd-validation",
  Stage:s, Failure:s?, FailureClassification:s?, Scope:s, Runtime:s,
  EngineIdentity:Identity, Route:s, Policy:Policy, ArchiveSha256:s,
  Authenticated:b, Limits:Limits, Authentication:Authentication[],
  Results:Result[], Summary:{Passed:n, Failed:n, Excluded:n, DenialAgreed:n, DenialFailed:n}
}
Policy { AllowDtd:b, UseNativeReader:b, ExternalResolution:s,
  SuppliedDependencies:n, SuppliedResolver:b, OrdinaryTransport:s,
  CappedTransport:s, MaximumBytesPerRead:n }
Limits { FileLimit:n, TotalLimit:n, Cases:n, SupportedCases:n, PolicyExcludedCases:n,
  DependencyLimit:n, DocumentLimit:n, EntityLimit:n, DepthLimit:n, OutputLimit:n,
  CandidateEntityDepthLimit:n, CandidateContentModelDepthLimit:n, DiagnosticScope:s,
  ArchiveLimit:n, ArchiveMemberLimit:n, ArchiveExpandedLimit:n }
Authentication { Case:s, Member:s, Bytes:n, Sha256:s }
Pin { Path:s, Sha256:s, Length:n }
Result { Ordinal:n, Cohort:s, Id:s, Expected:s, Rule:s, Input:Pin,
  Dependencies:Pin[], Classification:s, Status:s, Ordinary:Observation,
  Capped:Observation, TransportAgreement:b, Qualified:b,
  ExpectedAgreement:b?, DenialAgreement:b? }
Observation { Status:s, Validation:Verdict?, Exception:Exception? }
Verdict { Validity:s, ReachedEndOfFile:b, IsComplete:b, DocumentTypeName:s?,
  Standalone:b?, Rule:s?, Message:s?, BaseUri:s?, LineNumber:n?, LinePosition:n? }
Exception { Type:s, Message:s, HResult:n, SourceUri:s?, LineNumber:n?,
  LinePosition:n?, ParserCode:s?, Raw:s, Inner:Exception? }
Identity { Engine:s, BuildAssertion:{SourceRevisionId:s, NETCoreSdkVersion:s, Status:s},
  VerifiedSourceBinaryProvenance:b, Runtime:{Framework:s, Version:s},
  Tool:Component, Components:Component[], Limitations:s }
Component { Role:s, Name:s, AssemblyVersion:s, InformationalVersion:s, FileVersion:s,
  SourceRevisionBuildAssertion:s, Sha256:s?, HashStatus:s }
```

`EngineIdentity` reuses `MatrixEngineIdentity.Capture("production")`: tool and
production public-candidate/support assembly identities and bounded on-disk
hashes, not verified source/binary provenance. `Route` names the precise public
validator rather than claiming that CreateReader performed validation.
Archive/member/expanded limits reuse MatrixArchiveVerification. FileLimit is
4194304, TotalLimit 33554432, DependencyLimit 128, OutputLimit 4194304;
Cases/SupportedCases/PolicyExcludedCases are 35/28/7. Authentication retains
all 43 input/dependency observations, without deduplication or reader creation
between rows. Partial authentication on failure is not full qualification.

Observation Status is `returned` or `threw`. A returned Verdict copies every
public result property. Exceptions remain separate, preserving actual type,
message, HResult, location, recursively captured inner exceptions and untruncated
ToString in Raw; no exception is converted to normative invalidity. Transport
agreement compares actual Status, every Verdict property, and recursive exception
fields other than Raw (stack traces are retained but not transport oracles).
This comparison happens before Expected is consulted.

Supported rows require transport agreement, actual returned EOF and a nonempty
observed DOCTYPE name. All but exact authenticated E13 require IsComplete=true.
Valid requires all diagnostic fields null; Invalid requires nonempty actual
Rule/Message, anonymous BaseUri="", and positive actual line/position. E13
instead requires actual Invalid, EntityDeclared, IsComplete=false, true EOF,
nonempty Message and the same actual-location requirements. This explicit
incomplete evidence is preserved, not upgraded to complete. Incomplete verdicts,
other incompleteness, throws or parity failures cannot pass. Only after these
gates does actual Valid/Invalid compare with independent Expected valid/invalid.
Supported Classification is `supported-internal`, Status `pass`/`fail`,
ExpectedAgreement is boolean, DenialAgreement null. Excluded Classification and
Status are `policy-excluded`, Qualified=false, ExpectedAgreement=null and
DenialAgreement boolean. Excluded denial mismatch remains excluded in inventory
but fails the separate denial gate and the command.

Stages are archive-authentication, fixture-authentication, validation, complete.
Authenticated is true only at validation/complete. Failure fields are null on
success; caught harness/authentication failures retain clipped failure text and
harness/policy-resource classification, with any completed results preserved.
Output uses CreateNew, never overwrites, and is bounded before opening output.
Exit 2: invalid invocation or report serialization/write/publication failure.
Exit 1: caught authentication/harness failure, incomplete stage/count, any
supported mismatch/incompleteness/exception, or any denial disagreement.
Exit 0 requires complete stage, no failure, exactly 35 results, 28 passes,
7 exclusions and all seven denial agreements. Successful summary is
Passed=28, Failed=0, Excluded=7, DenialAgreed=7, DenialFailed=0.
No partial report, exclusion or earlier successful row grants readiness.

Without the new flag, native --validate-dtd, paired-originals, Required and E15
mode reports and exit rules are unchanged. No original oracle, golden or pin
migration is authorized. This addition is source-only: no corpus content access,
tests, build, runtime or network verification. A fresh independent verifier owns
tests and coordinator-authorized execution; this source is not gate approval.

## Current C# production DTD audit migration

`CorpusRoundTripTests.Production_internal_DTD_validity_originals` now invokes the
validator and both E13 event routes in-process through `ProductionDtdCorpusAudit`.
It independently binds the 35-case C# oracle to the historical Python oracle and
43 ordered authentication records by frozen hashes, verifies actual original
archive members, exact policy/limits, structured verdicts and exceptions,
ordinary/capped parity, classification/summary flags and the E13 event report's
catalog, snapshot and identity. Run it with the local pinned fixture:

```sh
dotnet test tests/System.Text.Xml.Tests/System.Text.Xml.Tests.csproj -c Release --no-build \
  --filter 'FullyQualifiedName~CorpusRoundTripTests.Production_internal_DTD_validity_originals|FullyQualifiedName~ProductionDtdAuditContractTests'
```

The live C# auditor requires current v2 routing and actual on-disk assembly
hashes. The offline metadata branch retains unmarked and marked historical
report compatibility, with no current PE assertion for archived identities.
Five grouped C# facts cover the former nine verifier selftests; the integration
fact additionally rechecks metadata-only archived copies of both actual E13
transport reports. The retired Python launcher and its selftests were replaced
by the C# regression (the separate native DTD comparison remains unchanged).
Raw reports and test results replace command/comparison receipts from the old
launcher. The in-process route uses existing producer budgets and the surrounding
test runner rather than individual 60-second subprocess deadlines.

## P-production-DTD-verifier: historical independent offline launcher (retired)

The former `verify-production-dtd-validation.py` launched a trusted, previously
compiled producer. The following contract descriptions and earlier report
references are retained as historical evidence, not runnable instructions for
the retired script. The test-only replacement above preserves finite validator
and event observations without reconstructing or modifying original inputs.

The independent oracle came from the former Python native DTD verifier's
original `PINS`, historical ordered expected-error metadata (zero means valid),
and `NEW_ERRORS`; Required2 expectations/pins came from the former rule index's
`CURATED_PRODUCTIONS`; E13 expectation/hash/member came from `CURATED_NAMED`,
with its independently documented 252-byte length. Nothing expected is imported
from producer C# or inferred from a producer verdict. Ordered historical32,
Required2 valid-then-invalid and E13 yield 35 rows, 28 normative candidates,
seven exact exclusions and all 43 ordered input/dependency authentications.
The launcher hashes the bounded archive snapshot before ZIP parsing, verifies
its exact length/hash and layout, then each selected original/dependency length
and hash. Dependencies remain authentication inventory only.

The exact producer schema above is checked, including nulls, policy, limits,
complete stage, authentication inventory and engine-role/provenance limitations.
JSON duplicate keys and nonfinite numbers reject; booleans cannot replace
integers. The supplied DLL hash must equal the report's on-disk tool hash;
this is not clean-source or loaded-image authentication. Ordinary/capped
Status, every actual verdict field and every recursive exception field except
Raw are compared independently. Raw is neither discarded from the original
report nor used as a transport oracle. Supported qualification requires returned
true EOF and an observed DOCTYPE; ordinary supported verdicts must be complete.
Actual Valid has null diagnostics; actual Invalid has nonempty Rule/Message,
anonymous BaseUri and positive integer line/position. The exact authenticated
E13 alone requires actual Invalid/EntityDeclared, explicitly incomplete evidence,
true EOF, absent standalone and actual diagnostics. Only then is independent
valid/invalid expectation agreement scored. Equal throws, errors, Incomplete,
other incompleteness or exclusions cannot earn normative pass. Separate denial
requires equal actual XmlExceptions with an inner production ParserFailure and
ExternalResource code on both transports, never an ID/message-derived denial.
Producer booleans, statuses and summary counts must match these recomputations.

The launcher issues the production command and two original-only event commands.
Event commands explicitly use the tracked canonical catalog-path overlay, never
an input repair. `OVERLAY` below is the fixed sibling
`tools/XmlConformance/overlays/w3c-20130923-paths.json`, not a caller/report-selected
path; its raw SHA-256 must be
`c541968b9b80dbc2619cfc2daf6bb550b0d0fecfe7e11d9db136fe25f97df53f`
and its correction must match the independent exact expected fields:

```text
HOST DLL --validate-production-dtd ZIP EVIDENCE/production-validation.json
HOST DLL --edition-matrix CORPUS/xmlconf.xml EVIDENCE/e13-ordinary.json --engine production --archive ZIP --overlay OVERLAY --case rmt-e3e-13 --production-event-reader --production-structured-outcomes
HOST DLL --edition-matrix CORPUS/xmlconf.xml EVIDENCE/e13-capped.json --engine production --archive ZIP --overlay OVERLAY --case rmt-e3e-13 --production-event-reader --production-structured-outcomes --production-short-read
```

The event reports must be coherent with the same observed engine components,
original-byte policies, independent manifest/catalog fingerprint, archive and
fully authenticated selected snapshot, plus exact canonical `AppliedOverlay`
(correction and ordered nine IDs). Exactly the XML10-ed5 row must retain the actual
original E13 hash, accepted-to-EOF structured outcome, true EOF/EndOfFile and exactly
one actual content EntityReference named ent2, no attribute context and positive
actual coordinates. E13 remains not applicable to every namespace row, including
NS10-ed3; other XML editions retain applicable, not-executed inventory records.
Both transports must agree; no fixture ID alone supplies an observed event.
Other executions or harness errors reject. This event evidence is nonvalidating
syntax-only, never replacement text or validation credit. The event CLI admits only
the existing exact canonical misc path correction through bounded, manifest-bound
`CatalogOverlay`; it still inventories all paths. No shared extraction, XML,
expected outcomes, metadata fingerprint or applicability is changed. Missing paths
or other inventory failures still fail this gate.

The retained ordinary report at
`/var/tmp/stx-p3-final-0edd78b-normative01/production/e13-ordinary.json` has the
single XML10-ed5 E13 pass/true EOF and NS10-ed3 not-applicable, but lacks the overlay
and has 108 unrelated path harness errors. Its producer exit is 1 and the retained
comparison fails `event unexpected execution/error` after ProductionQualified=true.
These failed artifacts are preserved, not reclassified as successful evidence.

The retired launcher gave each command a 60-second timeout, closed stdin, direct argv (no shell),
exclusive `.stdout`, `.stderr`, and `.command.json` files retaining exact argv,
cwd, UTC start/end, exit code (null if not returned), timeout/error and log paths.
Production JSON is bounded to 4 MiB; each event report to 64 MiB before parsing.
No evidence output is overwritten. Original reports/logs remain untouched;
`comparison.json` is new, comparison-only schema 1, with Mode
`independent-production-dtd-comparison`, Qualified, StartedUtc/EndedUtc, Failure,
Claim, report SHA-256 receipts and recomputed per-row observations (Raw excluded
only from comparison), ProductionQualified/ProducerExitCode and the separate
EventObservation/EventReportSha256 when reached. Failure preserves available
partial comparison evidence without upgrading it to acceptance.

Historical launcher exit 0 required all 28 qualified normative agreements, seven separate
denials, producer exit 0 and both qualified original event reports with exit 0.
Producer exit 1 is accepted only as an accurately reported failing comparison,
never launcher success; other exits, timeout, missing/oversized report or failed
authentication reject. Launcher failure exits 1 (argparse invocation errors exit 2).
This source was not run: Python/runtime/tests/build/corpus-content access remain
deferred to independent source review and coordinator-authorized verification.

## E9 unused ENTITY defaults (source only)

Append `rmt-e2e-9a` (valid) and `rmt-e2e-9b` (invalid) at ordinals 30..31,
within the unchanged 32-case limit; all other budgets and prior oracles remain unchanged.
XML 1.0 Fifth Edition §3.3.2 [Attribute Default Value Syntactically Correct](https://www.w3.org/TR/2008/REC-xml-20081126/#defattrvalid)
explicitly requires only the syntactic constraints of the type for an unused default.
`undeclared` is a valid Name even though no such unparsed entity exists; `7` is not
 a Name. Both originals explicitly supply `foo@bar="declared"`, naming the declared
unparsed entity. The unused default need not name a declared unparsed entity.
The dated local REC input is
`/var/tmp/stx-rule-registry-evidence-20261126T051046Z/xml.html`.

| Form / member under `xmlconf/eduni/errata-2e/` | Bytes | SHA-256 |
|---|---:|---|
| E9a.xml original / paired original | 193 | `9d506f065f8d84998201c4d1e0b0c22e85e0815bdfe352bf8c72bf540b85e7d3` |
| E9b.xml original / syntax / paired original | 184 | `ab2d9ef48f4e3d788cbb07dc48a40bb5824db19b1dc86d0c496148d236c13211` |
| E9b independently derived validating repair (equals E9a bytes) | 193 | `9d506f065f8d84998201c4d1e0b0c22e85e0815bdfe352bf8c72bf540b85e7d3` |

Qualification checks original identity, form hashes/lengths and no dependencies.
The only repair is the unique ordinal replacement `ENTITY "7"` →
`ENTITY "undeclared"`, independently derived from b, not copied from a.
The existing attribute gate requires exactly one actual root `foo@bar=declared`,
`IsDefault=false`, on both validating originals and b's validating repair.
No synthetic attributes or syntax/paired-original attribute requirements are added.
A requires clean validating EOF; b requires exactly one actual validity error plus
clean nonvalidating syntax and clean validating repair, or fails. Paired-original
observations retain original input pins and catalog expectations independently.
No external requests or Third Form are admitted. Native contradictions remain failures
with actual diagnostics; they do not change the REC oracle.

Only explicit native comparison mode (formerly the Python verifier's
`--native-comparison` flag, now `CheckOriginals(..., nativeComparison: true)`) admits the
original E9b row's observed single Error with exact message
`The default value of 'bar' attribute is invalid according to its datatype.` and
integer Line=0, Position=0. This is missing-location comparison evidence, **not**
positive diagnostic-location credit. Raw report text and coordinates are neither
rewritten nor synthesized; paired validating originals must still exactly equal
the legacy validating rows. The strict report oracle and all syntax/repair controls
retain the existing strict positive-location requirement, as do all other original
rows. The current retained native `validation.json` under
`/var/tmp/stx-p3-final-0edd78b-normative01/native/` confirms this exact scalar state;
the task also identifies the same historical `d877620` dtd32 observation. No parser,
original XML, expected errors or native-miss allowances change. This source-only
correction has not been executed; fresh independent review and coordinator-authorized
gates remain required.
Inputs came only from the shared pinned archive documented below; no SDK, tests or
build were run for this source addition.

## In-process native comparison: original, derived and paired report audit

`NativeDtdCorpusAuditTests` now checks the same 32 originals and the opt-in
32 paired nonvalidating observations in C#. It binds the independent 40-member
and 15-catalog pin inventory, the expected validity counts and rule labels,
ordered resolver receipts, observed default attributes and nine independently
pinned Third Form outputs. The two permitted native E15 misses remain failures;
E9b's exact missing-location diagnostic remains comparison-only evidence. Removing
only the paired field and changing the mode must reproduce the ordinary report
exactly. Report-only metadata controls verify that agreement alone cannot replace
independent resolver or output evidence. No corpus bytes are changed.

`NativeDtdDerivedAudit` now also checks the unchanged 18 single repairs, four
compound observations and one omission observation (41 derived observations in
all). Independent source-byte hashes and exact catalog-entry identities bind
the existing controls, including the dependency-only repair and the separate
compound diagnostic cause/position relationship. Strict diagnostic locations,
actual default provenance, rule identity and derived Third Form exclusions are
checked without introducing new parser inputs. Metadata-only mutations exercise
these assertions separately from the original outcome.

`NativeDtdAuditContractTests` retains the six launcher refusal checks, including
a private archive drift that fails authentication before XML processing, existing
report non-overwrite, and invalid paired option arrays. It retains each invocation's
arguments/exit code and reports in the private evidence root rather than separate
subprocess logs/deadlines. The original audit additionally checks strict-positive
synthetic report metadata, the comparison-only E15/E9b dispositions, all paired
rows' metadata/identity refusals and the historical 22/30 pin fingerprint. Local
rule source shapes and independent Required2 cohort identities remain separate.

`NativeDtdMetadataMutations` now groups the remaining metadata-only falsifications
of original and derived witnesses, rule/default/request fields, exact counters,
compound and omission proofs, and Third Form identities. Independent original and
repair hashes, unchanged byte/flag relationships, and authenticated historical
OUTPUT bytes preserve the old byte oracle. Self-consistent inert wrong-byte
markers replace the old alternative output/repair variants; no new XML inputs
are generated. The former native Python verifier and its metadata selftests have
been retired with their duplicate CI invocations. Native comparison never
substitutes for production validation or normative acceptance.

## Separate Required Attribute local-rule cohort (#4/#148; source only)

`XmlConformance --validate-dtd --probe-required-attribute-rule <pinned-archive> <new-report.json>`
selects only the following two unchanged originals, positive then negative. This
secondary option reuses the existing command dispatch without changing the
historical 32-case `Cases` list, default/paired results, E15 mode or their exits.
The separate `RequiredAttributeCases` oracle records the local expectation
independently of catalog TYPE. No repair, mutation, OUTPUT/OUTPUT3 comparison,
external dependency or general validator is introduced.

Normative rule: XML 1.0 Fifth Edition §3.3.2
[VC: Required Attribute](https://www.w3.org/TR/2008/REC-xml-20081126/#RequiredAttr):
an attribute declared #REQUIRED must be specified on every occurrence of its
element type. Both actual internal subsets declare Java ANY, one/two EMPTY,
and one.chapter/two.chapter CDATA #REQUIRED. The original v02 instance supplies
`one chapter="Introduction"` and `two chapter="JavaApplets"`; i01 supplies the
same one.chapter but contains `<two></two>`. Thus v02 has no local violation;
i01 has exactly the missing two.chapter observation. This judgment follows
those declarations and inputs, not a blanket mapping from valid/invalid TYPE.

| ID | Member | Bytes | SHA-256 | Local expectation |
|---|---|---:|---|---|
| `ibm-valid-P60-ibm60v02.xml` | `xmlconf/ibm/valid/P60/ibm60v02.xml` | 477 | `c8f0eaa33995ef9e52d21e71189f11541f39b9689493bdc590488a517b5357e5` | `no-local-violation` |
| `ibm-invalid-P60-ibm60i01.xml` | `xmlconf/ibm/invalid/P60/ibm60i01.xml` | 472 | `49ec141156e8cd5dd11374cb044d90412994bd9af3ffd1792045e60121e667fe` | `missing:two.chapter` |

Selection used only the primary checkout's shared read-only
`corpus/w3c-20130923/original.zip`, SHA-256
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
Catalog provenance is `xmlconf/xmlconf.xml` (3,505 bytes,
`a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52`),
whose IBM XML 1.0 wrapper uses `xml:base="ibm/"` and the ibm-valid/ibm-invalid
entities. `xmlconf/ibm/ibm_oasis_valid.xml` (42,070 bytes,
`821680178f03a3e74ca5488a512c5c758e7a74086637fe85d4b58a9461f5183f`)
and `xmlconf/ibm/ibm_oasis_invalid.xml` (18,805 bytes,
`1ea2a220ad9c1ffdb54bdc95d7857c3f0138d46a9cf1615cd91197f8b036399b`)
give the exact IDs above, TYPE valid/invalid, ENTITIES none, SECTIONS 3.3.2,
URIs `valid/P60/ibm60v02.xml` / `invalid/P60/ibm60i01.xml` and corresponding
`out/` OUTPUT members. Those catalogs and OUTPUTs are not reader dependencies.
Both original byte streams were inspected without extraction or rewriting.

The `finite-pinned-required-attribute-rule` report reuses bounded archive/member
authentication and exclusive CreateNew output. Both originals authenticate before
any reader is created. Each row retains original Id, Expected, Rule and Input,
plus independent LocalRule, NativeValidation and NonvalidatingOriginal evidence.
LocalRule uses the actual candidate `DtdModel` and published element attributes:

- Every element occurrence is checked against actual matching lexical
  `Dtd.Attributes` declarations with `DefaultKind.Required`. Attribute presence
  uses ordinal full `reader.Name`, not LocalName or expanded namespace identity.
  Prefix aliases are not interchangeable in a DTD; an unprefixed attribute cannot
  satisfy a prefixed declaration. There is no namespace rewriting.
- Checks retain element/attribute names, actual element start line/position,
  presence and actual IsDefault (null when absent), plus the first missing
  attribute. No value or default is fabricated. Attribute-value navigation also
  checks unresolved EntityReference evidence before restoring the element cursor.
- Passing requires exception-free read/capture/disposal, successful EOF and
  EndOfFile, HasExternalSubset=false, no unresolved content/attribute reference,
  and the complete finite internal declaration shape. Exactly Java/one/two at
  depths 0/1/1 and the two actual chapter checks are required. PE references,
  entity/notation declarations, external-markup origins, missing declarations,
  mismatched declaration types/defaults or default-supplied required attributes
  make evidence incomplete, never a local pass. Missing declarations are not
  reported as missing-attribute violations; only actual #REQUIRED declarations
  authorize such an observation. Failure cannot be waived by an earlier violation.
- v02 requires both attributes explicitly present and no violation; i01 requires
  explicit one.chapter and absent two.chapter, with that actual first violation.
  Neither decision consults native diagnostics or catalog TYPE. No violation
  establishes only this finite rule agreement, not general XML validity.

The native validating and nonvalidating readers consume the same unchanged
originals with empty dependency allowlists. Their full statuses/diagnostics are
retained; native disagreement does not redefine local expectations. In particular,
i01 has no derived attribution control, so the existing native Validate routine
cannot grant it attributed-invalid pass status; that status is not relabeled.
This Required Attribute mode still requires qualified local agreements for exit zero,
clean native nonvalidating EOF, native validating EOF with schema-validity
classification, and zero requests on both native routes, not native validity
agreement. Syntax, policy/resource, harness or incomplete local evidence fails
closed. Returns are 0 for the complete two-row gate, 1 for missing/failed evidence,
and 2 for usage/report-write failure. No candidate resolver is installed.

This is SOURCE authorship only. No tests, build or XML runtime execution were
performed. Fresh independent exact-candidate review and coordinator-authorized
compilation/execution remain due. At that gate retain revision, command, exit,
report digest, both input pins, actual checks/first violation, EOF/read state and
completeness, native diagnostics/requests, and unchanged historical DTD32 output.
Verify missing/unsupported evidence fails and report reuse cannot overwrite an
existing report. No readiness, general validation, certification or backend claim.

## E15 children-model whitespace controls (source only)

Append `rmt-e2e-15e`, `rmt-e2e-15f`, `rmt-e2e-15g`, then
`rmt-e2e-15h` at ordinals 26..29; preserve all prior 26 oracles.
The authenticated `xmlconf/eduni/errata-2e/errata2e.xml` catalog gives
RECOMMENDATION `XML1.0-errata2e`, SECTIONS `E15`, respective URIs
`E15e.xml` through `E15h.xml`, and TYPE valid, valid, invalid, invalid.
No OUTPUT or canonical comparison is admitted.

Rule: XML 1.0 Fifth Edition §3.2 children model, [VC: Element Valid](https://www.w3.org/TR/2008/REC-xml-20081126/#elementvalid).
The #elementvalid constraint's children clause permits inter-element S:
e's literal-space entity and f's entity literal containing a character reference
produce whitespace replacement text. In contrast, g's direct character reference
and h's entity replacement text containing a character reference do not match S.
This distinction was checked against the local REC
`/var/tmp/stx-rule-registry-evidence-20261126T051046Z/xml.html`.

### Finite candidate children-content observation (#4/#148; source only)

`CandidateXmlReader.EnableChildrenContentObservation()` is internal, opt-in,
XML 1.0 `allowDtd:true` only, and callable only before the first `Read`.
It changes no constructor, parsing/acceptance decision, native report, original,
expectation or existing E15 control. The normative source is XML 1.0 Fifth
Edition **§3 VC: Element Valid**, children clause (`#elementvalid`), with §3.2.1
children models and production [3] S. The dated local REC above has SHA-256
`f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`,
matching the existing XML10-ed5 registry pin.

For the current lexical parent name in existing `Dtd.Elements` whose
`ContentKind` is `Children`, `FirstChildrenContentViolation` retains at most
one record: parent lexical name, parent start location, offending source location
(including entity identity), and kind. It records only:

- `NonWhitespaceLiteral`: a non-S literal character successfully consumed by
  the existing character lexer, including in an existing replacement frame.
- `ReferenceCharacterData`: the existing reference lexer successfully appended
  characters without pushing a replacement frame. Reference-produced whitespace
  is included; literal S read from a pushed replacement frame is not. This keeps
  the documented E15e/f versus E15g/h distinction, without rescanning values.
- `CData`: a completely consumed CDATA section, even empty or all whitespace.

An unresolved content reference sets the finite
`ChildrenContentEvidenceIncomplete` flag, irrespective of parent declaration;
its unknown replacement is neither a synthetic violation nor evidence of
validity. The flag can coexist with a definitive local violation. No reference
list, character payload, extra entity access or external access is introduced.
Opt-out performs no observation allocation, declaration lookup, location capture
or extra lexer/input operation; only disabled observation guards are added.

The record and incomplete flag are raw observations retained across later
failure/close, not qualified results. A later consumer must independently require
successful document EOF before using them as rule evidence; failure, early stop
or close is not EOF. No record never means valid, even at EOF with the incomplete
flag clear: child ordering/cardinality, undeclared elements, EMPTY/mixed/ANY,
other validity constraints and general content-model validation are out of scope.
Normal events, limits, guard and callback behavior remain unchanged. This is
source authorship only, not execution, readiness, certification or backend adoption;
fresh independent review and coordinator-authorized verification remain due.
No new payloads, attack inputs or vulnerability/exploit work are included.

### Separate finite combined-rule adjudication report (source only)

`XmlConformance --probe-children-content-rule <pinned-archive> <new-report.json>`
selects exactly E15e/f/g/h, in that order, from the existing oracle and authenticates
all four unchanged originals before creating any reader. It reuses the bounded
archive snapshot, archive/member pins and `QualifyChildren`; no case selector,
new payload, external dependency, extraction or retrieval is added. The existing
`--validate-dtd` and `--validate-dtd --paired-originals` schemas and exits are unchanged.

The separate `finite-pinned-children-content-rule` report contains original `Id`,
`Expected` (valid/valid/invalid/invalid), `Rule` and `Input` path/hash/length,
plus `LocalRule`, `NativeValidation`, `NonvalidatingOriginal` and `Adjudication`.
Native validation uses the existing original/control path, including the already-defined
g/h repairs; those controls remain labeled derived, never originals. All native statuses,
classifications, validity-error counts and diagnostics are retained without relabeling,
replacing expectations or manufacturing validity errors. Native validity disagreement
does not decide `LocalRule.RuleAgreement` or fail this mode by itself. No additional
repairs are introduced; the original 32-case comparison and expected bytes, default
DTD32 report, paired report, their schemas, expectations and exit rules remain untouched.

`LocalRule` enables the candidate observation before reading. Passing independently
requires exception-free completion including capture/disposal, a successful read loop
ending in both EOF and `ReadState.EndOfFile`, one
actual depth-zero lexical root declared `Children` in the published DTD,
`HasExternalSubset=false`, no unresolved reference event and no incomplete evidence.
The report captures the actual first local violation's parent name, parent/source
locations and kind before disposal, including when a later read fails. E15g/h
require actual `ReferenceCharacterData` under that root; E15e/f require no local
violation. Missing evidence or a different observation fails, never a synthetic
pass. No local observation is **not** general validity, even with successful EOF:
this does not validate child order/cardinality or other validity constraints.

`LocalRule.Qualified` records the expectation-independent completeness predicate
above, separately from local status/agreement. `Adjudication` has `Qualified`,
`Outcome` (`valid`, `invalid` or `unknown`), `NativeOutcome` (the same vocabulary),
`Basis`, `ExpectedAgreement` and `Detail`. Only after deriving the actual combined
outcome does `ExpectedAgreement` compare it with the unchanged original expectation.
Neither Expected, native Status nor local Status supplies the actual outcome.

The narrow combined-rule authority is **only these four authenticated originals**:

- Native observation must reach validating EOF with Stage complete, Classification
  schema-validity, empty Detail, zero resolver requests, only Error diagnostics and
  an actual validity-error count equal to the diagnostic count. Zero errors means
  actual native `valid`; one or more means actual native `invalid`. Warnings,
  syntax, policy/resource, harness failures or incomplete EOF mean native `unknown`.
- Independent nonvalidating original syntax must reach clean complete EOF with
  complete dependencies and no diagnostics, validity errors or resolver requests.
  Existing derived syntax and validating-repair controls, when present, must retain
  passing complete EOF and their respective classifications. Failure withholds
  adjudication, even if a local violation was already observed.
- Complete qualified local evidence with an actual supported violation under the
  observed root establishes combined `invalid` independently of a native missed
  error. Basis is `local-children-content-violation`; raw NativeValidation can still
  have Status fail against Expected invalid while NativeOutcome is valid.
- With no local violation, an actual native validity error establishes `invalid`
  (`native-validity-error`). Only actual successful native validity plus no local
  violation establishes finite `valid`
  (`native-validity-success-and-no-local-violation`). Absence of a local violation
  alone never establishes validity or a general content-model validator.
- Missing qualified local EOF (including later read/disposal failure), incomplete
  evidence, unsupported violation evidence or any required infrastructure failure
  gives Qualified false, Outcome unknown, Basis none and ExpectedAgreement false.
  NativeOutcome still reports the actual native observation independently. No
  synthetic native success, validity error or fallback adjudication is supplied.

The gate returns 0 only for four qualified local agreements **and** four qualified
combined outcomes agreeing with the unchanged expectations; 1 for missing/failed
required evidence, unknown outcomes, disagreements or authentication failure; and
2 for usage/report-write failure. Reports use the existing output byte bound and
exclusive `CreateNew` writer; existing reports are never overwritten. This separate
mode/schema neither reinterprets paired native results nor claims general validation,
certification, backend readiness or external resolver authority.

Deferred acceptance evidence: fresh independent exact-diff review, then only at
the coordinator-authorized gate compile and invoke this mode against the shared
pinned ZIP with a fresh report path. Retain exact revision, command, exit, report
hash, all four identities, raw native results and combined adjudications. Check local
expectations, actual EOF/EndOfFile, Children declaration and completeness fields;
verify combined valid/valid/invalid/invalid is derived from observations, including
native-success-plus-local-violation for a missed error. Retain every native contradiction
as native failure, even if the combined gate succeeds. Verify native infrastructure
failure and incomplete local EOF yield unknown/failing gate, and no-local-violation
alone cannot produce valid. Verify old default/paired report schemas, expectations,
bytes and exits remain unchanged and report reuse rejects without overwriting.
Source authorship is not runtime acceptance. No tests, build or execution were
performed for this source-only adjudication change.

All paths below are under `xmlconf/eduni/errata-2e/`; each original and
nonvalidating original retains its own ID, input metadata and catalog expectation.
All forms have zero dependencies and require zero resolver requests.

| ID | Path / form | Expectation | Bytes | SHA-256 |
|---|---|---|---:|---|
| `rmt-e2e-15e` | `E15e.xml` original / nonvalidating original | valid (syntax clean) | 92 | `05482fd04cd5644212186a938e3fa058f87fbdb98fb1026f7c454b0876820b3b` |
| `rmt-e2e-15f` | `E15f.xml` original / nonvalidating original | valid (syntax clean) | 96 | `2d257b9c68b70e2d0447b6a3890ed034b8036da9f86e7d2cef7f6884d57b0d1e` |
| `rmt-e2e-15g` | `E15g.xml` original / nonvalidating original | invalid (syntax clean) | 70 | `5f3a35757058984efb8d664c9d3a7d13c9fcb998d0f7968a9ea575d46bffafdc` |
| `rmt-e2e-15g` | `E15g.xml` derived validating repair | valid | 66 | `83801d4fe936233e72a6ce4c47452dd8fc9b46fea4399bf1e68c754c7530f52b` |
| `rmt-e2e-15h` | `E15h.xml` original / nonvalidating original | invalid (syntax clean) | 100 | `a6fc844add6b6483a3108fde489e64f1f1475b69764b600a02ae81362cf32003` |
| `rmt-e2e-15h` | `E15h.xml` derived validating repair | valid | 96 | `2d257b9c68b70e2d0447b6a3890ed034b8036da9f86e7d2cef7f6884d57b0d1e` |

Each form independently qualifies ID, exact original input metadata, active
hash/length, expectation, single-file scope and empty dependencies before reader
creation, including paired nonvalidating originals. Derived hashes/lengths also
check before repair invocation. Original e/f must reach validating EOF with zero
errors and warnings. Original g/h must reach validating EOF with exactly one Error
and zero warnings; clean nonvalidating EOF on unchanged originals and clean
validating EOF on repairs are mandatory. Native false acceptance fails closed:
no diagnostics or successful results are synthesized.

The unique ordinal edit for g replaces the sole `&#32;` with a literal space.
For h it replaces the sole `&#38;#32;` with `&#32;` in its entity declaration.
Every other byte remains unchanged. Although h's derived bytes equal original f,
the repair is constructed from authenticated h, never substituted from f.
Existing Controls and paired-original observations are reused; no new output shape,
Third Form, DefaultAttribute or reported runtime diagnostic is added.

Pins were independently checked against the primary shared ZIP
`/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip`:
1,574,648 bytes, SHA-256
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
These are source/byte checks only. No SDK, tests, build or subject-reader execution
was performed; coordinator verification and fresh independent review remain required.

## E2 duplicate enumeration and notation tokens (source only)

Append `rmt-e2e-2a` then `rmt-e2e-2b` at ordinals 24 and 25; preserve
all prior 24 checks. The authenticated `xmlconf/eduni/errata-2e/errata2e.xml`
catalog declares TYPE `invalid`, SECTIONS `E2`, RECOMMENDATION
`XML1.0-errata2e`, and respective URIs `E2a.xml` and `E2b.xml`.
XML 1.0 Fifth Edition §3.3.1 [VC: No Duplicate Tokens](https://www.w3.org/TR/2008/REC-xml-20081126/#NoDuplicateTokens)
applies to [59] Enumeration (E2a) and [58] NotationType (E2b).

| Form under `xmlconf/eduni/errata-2e/` | Bytes | SHA-256 |
|---|---:|---|
| original `E2a.xml` / syntax | 84 | `8b7c9dc1fb615accc8e8af901de6714398dd2440fded8ba7e8af13a2004b974f` |
| derived E2a repair | 80 | `8ac1c50298328a403e2c7457fbd18905682fcef7eb9bc657775e74b18c7d27ea` |
| original `E2b.xml` / syntax | 137 | `91a6613350270bd29faac8c40f584dec935bc738bd7fa4017a1f8cec4c821552` |
| derived E2b repair | 133 | `d8a0305709aefde0fafad1ebf4c107abf91d0da0f5a9370ae0b310fa0eadcf0f` |

The sole repair replaces the unique `(one|one)` with `(one)` using the existing
ordinal edit mechanism. All other bytes remain unchanged. Original, nonvalidating
original and validating repair independently qualify exact input metadata, active
bytes/hash/length, expected validity, one-file scope and empty dependencies
before reader creation. Derived pins also check before repair invocation.
Original validation must reach EOF with exactly one Error and no warnings;
nonvalidating original and validating repair must reach clean EOF. All runs
require zero resolver requests. E2b's `SYSTEM "file:///usr/bin/awk"` is an inert
notation identifier, never permission to access that target. Third Form remains
excluded and DefaultAttribute omitted. No extra form or generic promotion is added.

Source-only byte checks used the primary shared
`/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip`
(1,574,648 bytes, SHA-256 `f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`).
No SDK, tests, build or subject-reader execution was performed for this addition;
no native diagnostic text, location or runtime outcome is claimed. Coordinator-owned
verification and fresh independent review remain required.

## E24 greater-than references (source only)

Append `rmt-e2e-24` at ordinal 23. In the authenticated archive,
`xmlconf/eduni/errata-2e/errata2e.xml` declares TEST ID `rmt-e2e-24`,
TYPE `valid`, SECTIONS `E24`, URI `E24.xml`, RECOMMENDATION
`XML1.0-errata2e`, with neither OUTPUT nor OUTPUT3. The original
`xmlconf/eduni/errata-2e/E24.xml` is 96 bytes, SHA-256
`39682dc4e8210578ec916631d05867c0154e256f49718ab1c2ccf543cc718174`.
It declares `foo ANY` and `gt` as `">"`; both `]]&gt;` and `]]&#62;`
are permitted. No repair, dependency, resolver request or generic promotion
of valid catalog entries is authorized.

Producer conventions were checked against `ThirdFormWriter.ObserveCore` and
its declaration call site in `DtdValidationComparison`: ordinary DocumentType
is ignored; only the three existing notation/entity profiles call
`ObserveDeclarations`. E24 has no such declarations and emits no DOCTYPE.
Text escapes `>` as `&gt;`, the XML declaration/comments and outside-root
whitespace are omitted, and UTF-8 has no BOM or trailing newline. Thus the exact
expected bytes are `<foo>You can use ]]&gt; or ]]&gt;</foo>` (39 bytes), SHA-256
`16f7edb164ba2fc480e3fb4874a8facfefe659266865512c767a1eecb7c31c44`.
The sibling `xmlconf/eduni/errata-2e/out/E24.xml` independently has those exact
bytes, but is **not catalog OUTPUT3** and is not promoted to one.

The exact model allowlist requires the ID, valid expectation, input path,
metadata and actual 96-byte hash, one file and no dependencies; only `foo ANY`
is admitted. Passing requires successful validating EOF, zero errors and
warnings, no resolver requests, and the actual producer's completed bytes,
length and SHA-256 matching this oracle. Expected bytes never supply output.
A failed, unsupported or withheld producer fails the original. Optional paired
syntax remains an independent read; ordinary report/exit behavior and all prior
controls remain unchanged. These are source/pin observations, not runtime proof;
SDK execution, tests and independent review remain coordinator-owned.

## Paired original processing (source only)

`--validate-dtd --paired-originals <pinned-archive> <new-report.json>` keeps each
validating result and adds `NonvalidatingOriginal`. A fresh `ValidationType.None`
reader consumes the same authenticated bytes with DTD parsing enabled and its
own case-local resolver. `Expected` remains the original catalog TYPE, even for
an invalid document consumed cleanly to EOF. The observation records input
identity, EOF, diagnostics, classification and the actual dependency requests.
Paired success requires both the existing validating result and clean syntax EOF
with no diagnostics and the exact expected dependency sequence for that reader.
A denied or missing request is not a validity finding. Neither a repair nor a
Third Form output can stand in for the second read.

Without the flag, the runner omits the paired field. No paired outcomes have
yet been measured. At the milestone gate compare legacy and paired validating
rows, including the P49 external-DTD repair, P32 standalone controls and
external-default cases. Compare each original's resolver log independently.

## Original archive and catalog provenance

Inspected archive: `/var/tmp/stx-p3-corpuszip01/original.zip`, 1,574,648 bytes,
SHA-256 `f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
This pins the supplied original W3C corpus archive bytes, not remote authenticity
or a fresh download. ZIP member paths below are exact, case-sensitive names.
Lengths and hashes concern uncompressed raw member bytes (including CRLF), not
XML-normalized text or regenerated output.

| Catalog member | Bytes | SHA-256 |
|---|---:|---|
| `xmlconf/xmlconf.xml` | 3505 | `a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52` |
| `xmlconf/testcases.dtd` | 5834 | `744e7883f048444f77a4b2490281a022c3e50106764d2353109bdfdd8847d2fd` |
| `xmlconf/xmltest/xmltest.xml` | 80073 | `f4b3f9b7a2200f53a35cf4995da12aa851e196fcd517d90d93ff00480ce89102` |
| `xmlconf/oasis/oasis.xml` | 51553 | `9c64aa65bf4a63a19691e9eb0f0536910e8c72c366d72d77113b942574ec7638` |
| `xmlconf/sun/sun-invalid.xml` | 15563 | `4aa482d6450add2c8fc9e8dbf7dae7e479894ca02e9c148540e518f4243ef132` |
| `xmlconf/ibm/ibm_oasis_invalid.xml` | 18805 | `1ea2a220ad9c1ffdb54bdc95d7857c3f0138d46a9cf1615cd91197f8b036399b` |
| `xmlconf/ibm/ibm_oasis_valid.xml` | 42070 | `821680178f03a3e74ca5488a512c5c758e7a74086637fe85d4b58a9461f5183f` |

Actual catalog resolution was traced in the original member bytes:
`xmlconf.xml` declares `jclark-xmltest SYSTEM "xmltest/xmltest.xml"` and
`nist-oasis SYSTEM "oasis/oasis.xml"`. Their references occur inside TESTCASES
wrappers with `xml:base="xmltest/"` and `xml:base="oasis/"`, respectively.
Resolve TEST URI against those wrappers under `xmlconf/`, not by appending the
wrapper a second time to the external catalog's directory. No overlay is used.
`xmlconf.xml` also declares `sun-invalid SYSTEM "sun/sun-invalid.xml"`,
referenced inside the Sun wrapper with `xml:base="sun/"`. The four selected TEST URIs resolve under `xmlconf/sun/invalid/` to `id08.xml`, `id09.xml`, `id05.xml` and `id04.xml`.
The catalog DTD defaults absent RECOMMENDATION to `XML1.0`, NAMESPACE to `yes`,
and ENTITIES to `none`. For the selected Sun invalid entries, absent VERSION and EDITION metadata do not impose an edition-specific restriction. Catalog metadata and descriptions were inspected
without executing the subject parser or expanding the complete catalog tree.

| ID | TYPE | SECTIONS | ENTITIES (effective) | URI | OUTPUT |
|---|---|---|---|---|---|
| `valid-sa-078` | valid | `3.3 3.3.1 [52] [54]` | none | `valid/sa/078.xml` | `valid/sa/out/078.xml` |
| `o-p08fail1` | invalid | `2.3 [8]` | none (default) | `p08fail1.xml` | absent |
| `id08` | invalid | `3.3.1` | none (default) | `invalid/id08.xml` | absent |
| `id09` | invalid | `3.3.1` | none (default) | `invalid/id09.xml` | absent |
| `valid-ext-sa-001` | valid | `2.11` | both | `valid/ext-sa/001.xml` | `valid/ext-sa/out/001.xml` |

The appended IBM entries, in oracle order, are:

| ID | TYPE | SECTIONS | ENTITIES | URI | OUTPUT |
|---|---|---|---|---|---|
| `ibm-invalid-P56-ibm56i01.xml` | invalid | `3.3.1` | none | `invalid/P56/ibm56i01.xml` | `invalid/P56/out/ibm56i01.xml` |
| `ibm-invalid-P56-ibm56i02.xml` | invalid | `3.3.1` | none | `invalid/P56/ibm56i02.xml` | `invalid/P56/out/ibm56i02.xml` |
| `ibm-valid-P56-ibm56v04.xml` | valid | `3.3.1` | none | `valid/P56/ibm56v04.xml` | `valid/P56/out/ibm56v04.xml` |

`xmlconf.xml` declares `ibm-invalid SYSTEM "ibm/ibm_oasis_invalid.xml"`
and `ibm-valid SYSTEM "ibm/ibm_oasis_valid.xml"`; both references occur in
`TESTCASES PROFILE="IBM XML 1.0 Tests" xml:base="ibm/"`. Resolve these URIs
under `xmlconf/ibm/`, not the separate IBM XML 1.1 wrapper. RECOMMENDATION
is defaulted to XML1.0. These IBM attributes are OUTPUT, **not OUTPUT3**;
neither their output members nor catalogs are fixture dependencies.

OUTPUT members are historical canonical-output metadata, **not** dependencies
or validation oracles in this profile. In particular, ENTITIES=both on
valid-ext-sa-001 does not mean its input actually references a parameter entity; the
inspected source has just one external general parsed entity.

## Exact input/dependency pins

| Role | ZIP member | Bytes | SHA-256 |
|---|---|---:|---|
| input | `xmlconf/xmltest/valid/sa/078.xml` | 100 | `7c3d10a81827dd1b76f1b03b0b0fcbcfc6a3127bd1786ad0471f76d9db8202d3` |
| input | `xmlconf/oasis/p08fail1.xml` | 187 | `1109ee86b5a0766b850842566d6714b72fc72bd785526fe45440c4cbfb8c3244` |
| input | `xmlconf/xmltest/valid/ext-sa/001.xml` | 93 | `4844b0782236032a6232da17cd6907300b7aa94c7156b440bad41ab971d0024f` |
| input | `xmlconf/sun/invalid/id08.xml` | 211 | `3ab56a1a41817eda6dc7cd277b6c5961a1b46efb23e02281dae4ea1f6d81301a` |
| input | `xmlconf/sun/invalid/id09.xml` | 262 | `dda7506ded4bb02835af6d8ea62a2536dda271f9af9212d3024f6b7f0a4f1c8f` |
| dependency of valid-ext-sa-001 only | `xmlconf/xmltest/valid/ext-sa/001.ent` | 6 | `88e850796c1971e0a772e56fff14bb1bbf38bbca4278129b89eb9b51c0466142` |
| input | `xmlconf/ibm/invalid/P56/ibm56i01.xml` | 370 | `26aa4b7221163e858604ae1f81168a5090d09e1f8b2b0b79c675d56660690d51` |
| input | `xmlconf/ibm/invalid/P56/ibm56i02.xml` | 459 | `93ba9ec9570ccbe50f1354ca81dffeeafe713555446209fe273cdbfc03d9ba9c` |
| input | `xmlconf/ibm/valid/P56/ibm56v04.xml` | 467 | `19e29d15159b30acc0b2f2f1359e4de53b6ebdfe43972884d8efef888a9eb6f0` |

### Independent normative rationale

Normative baseline: [XML 1.0 Fifth Edition, 26 November 2008](https://www.w3.org/TR/2008/REC-xml-20081126/).
These ASCII-only fixtures do not depend on changed edition name-character rules.

- **valid-sa-078:** catalog describes CDATA and REQUIRED. The internal subset
  declares `doc` with mixed `(#PCDATA)` content and attribute `a` as CDATA
  #REQUIRED; the sole `doc` supplies `a="v"` and empty content. It satisfies
  section 3.3.2 [VC: Required Attribute](https://www.w3.org/TR/2008/REC-xml-20081126/#RequiredAttr)
  and section 3.2.2 mixed content. No external identifiers or dependencies.
- **o-p08fail1:** catalog says at least one Nmtoken is required. Its internal
  subset declares `doc (A*)`, `A EMPTY`, and `A.att NMTOKENS #IMPLIED`.
  The one empty A element supplies `att=""`. #IMPLIED permits omission, not an
  empty supplied NMTOKENS value. Section 2.3 [8] requires one or more tokens;
  section 3.3.1 [VC: Name Token](https://www.w3.org/TR/2008/REC-xml-20081126/#vc-nmtoken)
  is violated. The document remains well-formed. No external identifiers or
  dependencies. This is an actual validity error, not a missing-DTD control.
- **valid-ext-sa-001:** catalog describes external-entity CRLF normalization.
  The internal subset declares `doc (#PCDATA)` and `e SYSTEM "001.ent"`;
  `doc` references e once. The dependency contains exactly ASCII Data followed
  by CRLF (6 bytes), no declarations, further references or nested dependencies.
  Replacement text is valid character content under section 3.2.2 and meets
  section 4.3.2 parsed-entity content requirements. Section 2.11 normalizes the
  terminal CRLF to LF. Validity alone does not prove that normalization; no
  character-output assertion is implied by Expected=valid.

### Dangling-reference attribution controls

- **id08:** catalog describes “IDREF (matches an ID)”. The internal subset
  declares `root ANY`, `id ID #IMPLIED` and `idref IDREF #IMPLIED`.
  `idref="d36d"` has no matching ID.
- **id09:** catalog describes “IDREF (IDREFS matches an ID)”. The internal
  subset additionally declares `idrefs IDREFS #IMPLIED`. In `idrefs="d36 ee38"`,
  the child `<root id="d36"/>` resolves the forward reference `d36`, but `ee38`
  is missing. Both originals are well-formed and have no external identifiers.

XML 1.0 §3.3.1 [VC: IDREF](https://www.w3.org/TR/2008/REC-xml-20081126/#idref)
requires each IDREF/IDREFS Name to match an ID value on some element.
For each invalid original, matching requires completed validating EOF, exactly
one Error, no warning, fatal/syntax or policy/resource failure, authenticated
complete dependencies, nonvalidating original EOF and a valid derived repair.
No diagnostic message text or localization is used for attribution.
The existing NMTOKENS repair remains `att=""` → `att="token"`.
New single-rule repairs add the missing ID to the **root** only:

- id08: `<root idref="d36d">` → `<root id="d36d" idref="d36d">`.
- id09: `<root idrefs="d36 ee38">` → `<root id="ee38" idrefs="d36 ee38">`.

Each replacement target must occur exactly once. References are neither dropped
nor changed; id09's existing forward `d36` target remains intact. Derived bytes
and their SHA-256 are reported separately, never represented as corpus members.
Third Form is excluded for invalid originals and all derived controls; the two
existing valid-original eligibility pins and all report checks remain unchanged.

The validating tool explicitly selects `ProcessIdentityConstraints` alongside `ReportValidationWarnings`. With only the warning flag, both dangling-reference originals reached EOF **without** a validation error. With identity processing enabled, each produced one error; each unmodified nonvalidating control and separately repaired validating control reached EOF without diagnostics. This changes the tool’s validating profile, not production serializer settings.

### ID lexical and uniqueness controls (#4/#148)

XML 1.0 §3.3.1 [VC: ID](https://www.w3.org/TR/2008/REC-xml-20081126/#id)
requires ID values to match Name and to be unique throughout the document.
All three IBM originals use internal subsets, `tokenizer ANY`, and required
ID attributes; the latter two also declare `b EMPTY` with required `attr ID`.
There are no external identifiers or dependencies.

- **ibm56i01:** `UniqueName = "@c999"` violates Name's first-character rule.
  Catalog prose says `@999`; the actual authenticated input says `@c999`.
  The sole repair is `UniqueName = "@c999"` → `UniqueName = "Ac999"`.
- **ibm56i02:** tokenizer's UniqueName and b's attr both contain `Ac999`,
  violating document-wide uniqueness despite being on different elements.
  The sole repair is `<b attr = "Ac999">` → `<b attr = "BC999">`.
- **ibm56v04:** independent original positive with distinct legal Names
  `Ac999` and `BC999`. It is not the repaired negative: its comment and
  explanatory text differ. It must reach validating EOF without diagnostics.

Both negative controls require exactly one validity Error, no warnings,
completed validating EOF, completed clean nonvalidating-original and validating-
repaired controls, and zero resolver requests. No localized diagnostic matching
is used. Each ordinal replacement must have exactly one target; no other bytes
change, including CRLF (and the first input's lack of terminal newline).
Third Form remains excluded for all three IBM originals, including the positive
because it has no authorized finite model, and for every derived control.
Existing eligibility pins, ordinals and controls remain unchanged.

## Ninth original: Sun sa01 (#4/#148)

Appended after all eight unchanged rows: `sa01`, TYPE `valid`, SECTIONS
`2.9 [32]`, URI `valid/sa01.xml`, OUTPUT `valid/out/sa01.xml` and no OUTPUT3.
ENTITIES defaults to `none`. Catalog `xmlconf/sun/sun-valid.xml` is 6,144 bytes,
SHA-256 `b6cc3e8f8d074b866118fa8ec539f125730ae5a6c577c28ae653421e1f2ca819`.
`xmlconf.xml` declares `sun-valid SYSTEM "sun/sun-valid.xml"` and references it
inside the Sun `xml:base="sun/"` wrapper. The resolved input is exactly
`xmlconf/sun/valid/sa01.xml`: 258 raw LF bytes, SHA-256
`777ee7b988f8c61b4732802c9c9537322ea92656bafafb3ec3fb0f9059a2738b`.
Its dependency array is empty and it must make zero resolver requests.

The original declares `standalone='yes'`, internal `root (child)*` and
`child (#PCDATA)`. XML 1.0 §§2.9/2.10/3.2.1/3.2.2 permit the root's optional
whitespace with these internal declarations; child whitespace remains character
data. Exact ID/path/input hash and empty dependencies authorize the finite
Third Form model `{root:false, child:true}`, not a general model inference.
The runner serializes actual validated events and retains its successful EOF,
diagnostic and dependency gates. All eight prior rows, repairs and Third Form
classifications remain unchanged.

Historical Third Form control notes (`ninth-original-sun-sa01-4148`)
record the distinct 156-byte original OUTPUT and independent 142-byte Third
Form expectation, including exact bytes/hashes. Neither catalog nor OUTPUT
is a validation dependency; there is no original OUTPUT3 comparison. The compiled nine-case check produced the expected 142 bytes. The verifier rejects the catalog OUTPUT substitution even when its length and digest are recomputed.

## Tenth original: valid-sa-091

Appended without changing the previous nine objects: `valid-sa-091`, exact
`xmlconf/xmltest/valid/sa/091.xml`, 181 raw bytes, SHA-256
`c0747b2aa09bbb96d70b03bfba6a9585e32b61492a4fa2c858d5d4439f0b3278`.
No dependencies are admitted. The internal subset declares `doc (#PCDATA)`,
notation `n SYSTEM "http://www.w3.org/"`, unparsed general entity
`e SYSTEM "http://www.w3.org/" NDATA n`, and `doc.a ENTITY "e"`.
XML 1.0 §§3.3.1/4.2.2 permit the default because e is an unparsed entity
and its notation is declared. These identifiers are metadata, not fetch authority.

Only exact ID/path/hash, valid-original scope and empty dependencies enable
Third Form. A separate bounded XmlDocument load of the same authenticated bytes
reports XmlNotation/XmlEntity metadata, with null document resolver and a
reject-all reader resolver. This is not the native validating event stream;
that stream still supplies the actual default attribute and body. Missing,
mismatched or extra notation/entity shapes are unsupported, never raw DTD copies.
The existing successful validating EOF/diagnostic/dependency gates still apply.
See historical Third Form control notes (`tenth-original-valid-sa-091`).

Zero resolver requests in the validating report concern its resolver only;
the separate metadata route denies all resolution/retrieval but has no report
counter. Source denial is not observed zero-I/O runtime evidence. No invalid
or derived scope is enabled; no general parser/backend change is made.

## Eleventh original: IBM P54 multiple declarations

Appended after the ten unchanged originals: `ibm-valid-P54-ibm54v01.xml`,
TYPE `valid`, SECTIONS `3.3.1`, ENTITIES `none`, URI
`valid/P54/ibm54v01.xml`, with neither OUTPUT nor OUTPUT3.
Input `xmlconf/ibm/valid/P54/ibm54v01.xml` is 1,857 raw bytes, SHA-256
`dec5604c178f9f1bb6be67d72c6bd3d07cf555e1fa4d0a281cd19aed32472370`.
Dependencies are empty. The IBM XML 1.0 wrapper/catalog resolution above applies.

The internal subset declares root ANY and a through k PCDATA. XML 1.0
§§3.2/3.3.1/3.3.2/4.2.2 govern its attribute types, defaults, unparsed
entities and notations. IDs a1/b1 are unique and referenced by IDREF/IDREFS;
ENTITY/ENTITIES name admitted unparsed entities, and NOTATION names UTF-8.
Actual validating events provide normalized attributes and character data;
no body/default values are synthesized. Successful validating EOF, no diagnostics
and complete empty dependencies remain required before output publication.

Only exact ID/path/hash and empty dependencies authorize this new finite model.
The separate bounded secure DOM metadata route consumes the same authenticated
bytes and admits exactly two notations and two unparsed entities. Literal SYSTEM
identifiers are direct filenames, not fetch authority. No external resolution,
URI rewriting, traversal or self alias is admitted. Declaration output uses
Unicode name order within each class, not source order, with notations first.
ANY has a distinct content model: its whitespace is data even if the validating
reader reports ordinary Whitespace. Mixed/element-only consistency gates and
all previous case models remain unchanged. The compiled eleven-case verifier checks the complete emitted bytes as well as their digest.

## Twelfth and thirteenth originals: external-subset/PE chain

Append order is `valid-not-sa-007`, then `valid-not-sa-005`; the previous eleven
oracle rows are unchanged. Both catalog entries have TYPE valid, ENTITIES both,
no VERSION/EDITION or OUTPUT3. SECTIONS are `3.3 [52]` and `4.1 [69]`, respectively.
URIs are `valid/not-sa/007.xml` and `valid/not-sa/005.xml` under the existing
xmltest wrapper. Exact raw pins under `xmlconf/xmltest/valid/not-sa/`:

| Member | Bytes | SHA-256 |
|---|---:|---|
| `007.xml` | 46 | `8d7dfd7e48e0137737b830e16c37633e1993b770fddbf0259ff8cf2514367511` |
| `007.ent` | 56 | `cf4639ae052de30278cf41f5f15f6e4f1b8f73fec3934061ddeda1ce66bdf851` |
| `005.xml` | 48 | `0b1a5f842a0debc4f027c3e16662a9e19a5bfa053f554ffb73ff3e92fca879a8` |
| `005-1.ent` | 61 | `40fdf576937b66e503d956146747fcac69fc7f50e23ed4af7a3a4169ae908113` |
| `005-2.ent` | 30 | `ed6b0fb3986c93740daaffb2d8a85bb8dfca17b644869d1823991dbcfaf0384b` |

007.xml requests 007.ent, declaring doc PCDATA and its CDATA default a1="v1".
005.xml requests 005-1.ent, declaring doc EMPTY and external parameter entity e;
its expansion requests 005-2.ent, declaring the same default. Neither root XML
contains a1. XML 1.0 §§3.3/3.3.2/4.1 require the expanded declaration/default.
Only these exact dependency paths and hashes, in this order, admit the finite
Third Form models: Mixed for 007, ElementOnly for 005 (EMPTY).

These two results add `DefaultAttribute: { Name, Value, IsDefault }`, captured
by moving the actual validating reader to doc.a1 and restoring its element.
Passing requires Name a1, Value v1, IsDefault true, correct complete request
sequence, validating EOF and clean diagnostics. Missing or nondefault observations
fail and withhold Third Form; defaults are never synthesized. Null observations
are omitted; all prior result rows omit this additive property.

Catalog OUTPUT members `out/007.xml` and `out/005.xml` are authenticated separately
in Python, never resolver dependencies or original OUTPUT3. Both are 19 bytes,
SHA-256 `47a1224f5d7888088f53628f25cccd6256a573b000e4fa78fd89aea6cbe15078`.
See historical Third Form derivation notes (`external-subsetpe-chain-007-then-005`).
Source authorship and Python byte checks are not compilation or runtime acceptance.

## Fourteenth and fifteenth originals: standalone external markup

Append `ibm-invalid-P32-ibm32i01.xml`, then `ibm-invalid-P32-ibm32i03.xml`
at zero-based ordinals 13 and 14, preserving all previous thirteen objects.
The authenticated IBM invalid catalog above has TYPE invalid, SECTIONS `2.9`,
ENTITIES `parameter`, URI `invalid/P32/ibm32i01.xml` / `invalid/P32/ibm32i03.xml`,
and OUTPUT `invalid/P32/out/ibm32i01.xml` / `invalid/P32/out/ibm32i03.xml`.
Neither has OUTPUT3, VERSION or EDITION. The existing IBM XML 1.0 wrapper
resolves these under `xmlconf/ibm/`; catalog ENTITIES is metadata, not proof
of actual parameter-entity references. Each instance requests only its same-
directory external subset, with no entity references or nested dependencies.

| Member under `xmlconf/ibm/invalid/P32/` | Bytes | SHA-256 |
|---|---:|---|
| `ibm32i01.xml` | 434 | `cb07173bc18c649c7ea949f2ec15b96ddcff3175fa90e6004bbb303a6c1fc3b0` |
| `ibm32i01.dtd` | 45 | `64e55647c7ac58ac8a735caa4ccc2eac9f797de71aacfddd33577dbb864d1ce1` |
| `ibm32i03.xml` | 416 | `948502a42d43a8021639d2bb860125ef90a53518e2eeaef5274f0d53e7acf99e` |
| `ibm32i03.dtd` | 40 | `81b43cb8c44ebec3f9a869bdeea2ba26120008837e1c3536e9ecc5818be7cbd9` |

Both raw originals declare `standalone="yes"` and internally declare animal
EMPTY. XML 1.0 §2.9 [VC: Standalone Document Declaration](https://www.w3.org/TR/2008/REC-xml-20081126/#standalone)
forbids these externally declared attributes affecting the standalone document:

- i01's DTD is exactly `<!ATTLIST animal color CDATA #FIXED "yellow">`.
  Its actual `<animal/>` omits color, contrary to catalog/comment prose saying
  specified values. The sole repair is `<animal/>` → `<animal color="yellow"/>`.
- i03's DTD is exactly `<!ATTLIST animal class NMTOKEN #IMPLIED>`.
  Actual class contains three leading spaces, the legal token, a literal tab
  (U+0009), then one trailing space; no character reference occurs despite the
  instance comment. Catalog prose correctly identifies normalization changes.
  The sole repair, with `\t` denoting that literal tab, is
  `class="   NMTOKEN_with_leading_and_trailing_space\t "` →
  `class="NMTOKEN_with_leading_and_trailing_space"`.
  XML 1.0 §3.3.3 tokenized normalization otherwise changes this supplied value.

Existing unique-target repair machinery preserves every other byte, including
standalone=yes, CRLF and terminal whitespace, and reports the derived SHA-256
separately. Each original must reach validating EOF with exactly one Error;
its unmodified nonvalidating syntax control and one-edit validating repair must
reach clean EOF. All three runs must retrieve exactly the same authenticated
original DTD once. Missing retrieval, warnings, policy/resource failures and
fatal/syntax failures cannot establish validity attribution. No diagnostic text
matching, resolver changes or new I/O are introduced. Both originals and all
controls remain Third Form excluded; historical OUTPUT is not a dependency or
canonical comparison oracle.

The strengthened source contract also requires `DefaultAttribute: {Name,Value,IsDefault}`
from the actual validating reader for each original and its validating repair:

| Case | Original | Validating repair |
|---|---|---|
| i01 | `color`, `yellow`, true | `color`, `yellow`, false |
| i03 | `class`, `NMTOKEN_with_leading_and_trailing_space`, false | `class`, `NMTOKEN_with_leading_and_trailing_space`, false |

Exactly one target attribute observation at the depth-zero animal element is
mandatory. Name, Value and IsDefault are captured before restoring the element
cursor, using the same capture path as 005/007 and P60. Expected values only check
actual observations; missing attributes never receive fabricated fallback values.
Attribute evidence is orthogonal to native validity diagnostics: a mismatch fails
as harness evidence without changing the required diagnostic counts or granting
validity credit. In paired mode the validating row retains these checks; neither
its `NonvalidatingOriginal` observation nor the syntax control checks these P32
fields. Third Form exclusion and all prior gates remain intact.

Earlier diagnostic runs did not record these attribute fields. Their values and
the corresponding verifier expectations remain to be checked at the milestone gate.

## Sixteenth original: standalone external element content

Append `ibm-invalid-P32-ibm32i04.xml` at zero-based ordinal 15 without changing
any of the previous fifteen oracle objects. The same authenticated IBM invalid
catalog has TYPE invalid, SECTIONS `2.9`, ENTITIES `parameter`, URI
`invalid/P32/ibm32i04.xml` and OUTPUT `invalid/P32/out/ibm32i04.xml`, with no
OUTPUT3, VERSION or EDITION. The existing IBM XML 1.0 wrapper applies.

| Member under `xmlconf/ibm/invalid/P32/` | Bytes | SHA-256 |
|---|---:|---|
| `ibm32i04.xml` | 493 | `b5abd4e775d8e021478a075a01266184712d6059107b78105c2feeed6fa3fabe` |
| `ibm32i04.dtd` | 83 | `cbe06e79bc8723d5d24fbbb6544b509c6e5191506babae0d31981a759d051654` |

The original declares standalone='yes' and internally defaults animal's
xml:space to preserve. Its sole same-directory external subset declares animal
`(a,b,c)`, a ANY, and b/c EMPTY; it has no nested dependencies. The three direct
XML S groups under animal are a space after a, CRLF after b, and two CRLFs after
c. XML 1.0 §2.9 [VC: Standalone Document Declaration](https://www.w3.org/TR/2008/REC-xml-20081126/#standalone)
forbids this whitespace in externally declared element content when standalone
is yes. xml:space preserve does not waive the constraint. The comment/catalog's
“mixed content” wording does not describe animal's actual element-only model.
Whitespace and text inside a are permitted by ANY and must remain unchanged.

Exactly one contiguous ordinal replacement repairs only the direct whitespace
(`\r\n` below denotes raw CRLF bytes):

```text
</a> <b/>\r\n<c/>\r\n\r\n</animal> -> </a><b/><c/></animal>
```

The target must occur exactly once. All other bytes, including child a's text,
standalone=yes, xml:space declaration and terminal CRLF, are retained. The derived
repair has its own reported hash and is not a corpus original.

Only this original requires exactly **three** validity Errors, clean validating
EOF, no warnings and no syntax, policy/resource or harness failures. All prior
one-error controls remain exactly-one. The unmodified nonvalidating syntax
control and validating repaired control must each reach clean EOF; all three
runs must retrieve the same authenticated original DTD exactly once. The compiled verifier observed three Errors on the original and none on either control. `StandaloneWhitespaceControlTests` isolates the three groups in separately derived inputs: keeping any one group should produce one Error. A differing count fails the check rather than receiving validity credit. Third Form and
DefaultAttribute remain excluded for this original and its derived controls;
OUTPUT is neither a dependency nor a comparison oracle. No production change.

## Seventeenth original: proper group/PE nesting

Append `ibm-invalid-P49-ibm49i01.xml` at zero-based ordinal 16; all sixteen
prior oracle rows and result shapes remain unchanged. XML 1.0 §3.2.1
[VC: Proper Group/PE Nesting](https://www.w3.org/TR/2008/REC-xml-20081126/#vc-PEinGroup)
requires both parentheses of a content-model group to occur in the same PE
replacement text when either occurs there. The original external subset splits
these parentheses across choice1 and choice2. The instance itself is unchanged.

| Member under `xmlconf/ibm/invalid/P49/` | Bytes | SHA-256 |
|---|---:|---|
| `ibm49i01.xml` | 226 | `661c2dbd6832dc4af639b95173619b7e9588bf0e82520f1cc3e8b2dcf8c4aa59` |
| `ibm49i01.dtd` | 241 | `c901bd03f969cde24ceb93e67bea2cc78fba62d21ff6d345d3b818efc4c70f6a` |
| derived DTD (not a corpus member) | 241 | `4315834c2623bb4b216d5ab58854a41d476e4c73995c02607d1a182562b4bd85` |

Only one exact contiguous replacement in the DTD is permitted (`\r\n` denotes
raw CRLF); both `%choice1;%choice2;` references remain unchanged:

```text
<!ENTITY % choice1 "(a|b">\r\n<!ENTITY % choice2 "|c)">
->
<!ENTITY % choice1 "(a|b|c)">\r\n<!ENTITY % choice2 "">
```

The target must occur exactly once. Original archive members authenticate before
reader creation; the derived DTD must independently match the pinned length and
hash before reader creation and again before serving. Only this exact validating
repaired control admits `served-derived-repair-bytes`. Its request receipt and
completion check use the derived digest/length; originals retain
`served-authenticated-bytes`. Case isolation and single-use ordered retrieval
remain enforced. The original DTD pin is never rewritten to describe derived bytes.

`Controls.RepairedMember` is `xmlconf/ibm/invalid/P49/ibm49i01.dtd` only here;
null is omitted on every prior result. `Controls.RepairedSha256` is the derived
DTD digest. Repair text retains `Only {target} -> {replacement}; derived bytes,
not a corpus member`. The original reached validating EOF with one nesting Error and no warnings. The nonvalidating original and validating DTD repair reached clean EOF. Each run retrieved one 241-byte DTD. The original and repaired DTDs have the same length, so the receipt must also match the expected digest and origin label. Third Form stays excluded and DefaultAttribute is omitted for
this original and both controls; no serializer or parser backend change is made.

## Eighteenth original: Sun id05, ID Attribute Default

Append `id05` after P49 at zero-based ordinal 17, preserving the prior seventeen
rows and result shapes. The authenticated `sun-invalid.xml` catalog above gives
TYPE invalid, SECTIONS `3.3.1`, URI `invalid/id05.xml`, and no OUTPUT, OUTPUT3,
VERSION or EDITION. Effective RECOMMENDATION is XML1.0, ENTITIES none and
NAMESPACE yes via testcases.dtd defaults. The `sun-invalid` entity and Sun
`xml:base="sun/"` wrapper resolve exactly `xmlconf/sun/invalid/id05.xml`.
Catalogs are provenance, not resolver dependencies.

| Member | Bytes | SHA-256 |
|---|---:|---|
| `xmlconf/sun/invalid/id05.xml` | 182 | `64fd94120f0f5a1551a6f06ea2bcfdde543c2dcc35ef7383b04e93d5fc36165a` |
| derived input (not a corpus member) | 178 | `a5d61daf084ef3c7443217adbcc6491332bbf47f85d7519eae9cebe9bd0a09f0` |

The original internally declares root ANY and `id2 ID #FIXED "x23"`, then
contains `<root/>`. XML 1.0 Fifth Edition §3.3.1
[VC: ID Attribute Default](https://www.w3.org/TR/2008/REC-xml-20081126/#id-default)
requires an ID attribute's declared default to be #IMPLIED or #REQUIRED.
The sole unique ordinal replacement is `#FIXED "x23"` → `#IMPLIED` inside
the internal declaration. Neither the instance nor the explanatory comment is
changed; all other raw LF bytes remain intact. Original id04 is not admitted as
an isolated witness: it leaves root undeclared.

Passing requires original validating EOF with exactly one Error and zero warnings,
clean nonvalidating EOF on the **unmodified original bytes**, and clean validating
EOF on the pinned repair. Each run requires zero resolver requests. Qualification
independently checks the original pin, exact active bytes/hash/length, expected
scope, single input and empty dependencies before reader creation; the derived
hash/length also checks before its reader is invoked. Missing diagnostics, extra
errors/warnings, failed controls and syntax/policy/harness failures fail closed.
Third Form stays excluded and DefaultAttribute stays omitted for all three runs;
no observed default provenance is claimed or synthesized. In the compiled run the original reached EOF with one Error at line 4, position 21: the ID default must be `#IMPLIED` or `#REQUIRED`. The syntax-only original and validating repair both reached EOF without diagnostics. None of the three runs requested an external resource. These are observations for this fixture, not a production parser change or general validation claim.

## Nineteenth original: Sun id04, compound validity control

Append `id04` after `id05` at ordinal 18. This is not an isolated ID-default
witness: the original also lacks a root element declaration. Its independent
oracle is invalid under XML 1.0 Fifth Edition §3 [Element Valid](https://www.w3.org/TR/2008/REC-xml-20081126/#elementvalid)
and §3.3.1 [ID Attribute Default](https://www.w3.org/TR/2008/REC-xml-20081126/#id-default).
The authenticated archive SHA-256 remains the pin above. No dependencies or
resolver requests are allowed, including in all controls.

| Form | Bytes | SHA-256 |
|---|---:|---|
| original `xmlconf/sun/invalid/id04.xml` / syntax | 150 | `dd0762f3dfc0be4c98368cdd5a5b3ad00b8bbfafe75ebd3238f9bdac9247527d` |
| default-only repair | 153 | `1f2b08009a10393240f09647e3a42ce378b0b43826ab36ce9ad203d775e101f4` |
| root-only repair | 174 | `fdbb1bad54c0cb533fe1d36bd0eaa9b368028f2c6912ee6c46e98cf4cd2aec0f` |
| both repairs | 177 | `f200f5644963565590556836827d0408ee0555201e52ba1b24ca732be5fc6b81` |

Default-only replaces the unique `"x23"` with `#IMPLIED`. Root-only replaces
`<!DOCTYPE root [\n` with `<!DOCTYPE root [\n    <!ELEMENT root ANY>\n`.
Both combines exactly those replacements; no instance or comment bytes change.
All variants authenticate before reader creation. The original metadata pin,
empty dependency set, single input and expected validity are independently checked.

Only id04 adds optional `CompoundControls: {Syntax,DefaultOnly,RootOnly,Both}`;
each value contains `Sha256`, `Bytes`, and `Observation` (the actual Result).
Normal `Controls` remains null. The prior eighteen result schemas are unchanged.
Original syntax-only and both-repaired validating runs must reach clean EOF.
Each single repair must reach validating EOF with exactly one Error and no
warnings, at the remaining defect's source line (root line 11 for default-only,
ID default line 4 for root-only). Only these authenticated partial forms may pass
with Expected invalid without normal Controls. They retain `schema-validity`.
The original must reach EOF with exactly two distinct Errors matching the actual
isolated diagnostic messages and positions, adjusting the ID diagnostic line by
one for the inserted declaration. No localized message literals are assumed.
Missing, merged, relocated or indistinguishable native diagnostics fail closed;
no observations are synthesized. Third Form stays excluded. In the compiled run the original reported the ID-default Error at 3:14 and the undeclared-root Error at 11:2. Each single repair left only the other Error; the combined repair and original syntax-only read reached clean EOF.

## Twentieth original: fixed attribute default

Append `ibm-invalid-P60-ibm60i02.xml` at ordinal 19; preserve the prior nineteen
oracle rows and result schemas. Rule: XML 1.0 Fifth Edition section 3.3.2, VC: Fixed Attribute Default (https://www.w3.org/TR/2008/REC-xml-20081126/#FixedAttr).
The authenticated IBM invalid catalog gives TYPE invalid, ENTITIES none,
SECTIONS `3.3.2`, URI `invalid/P60/ibm60i02.xml` and OUTPUT
`invalid/P60/out/ibm60i02.xml`. OUTPUT gives no Third Form credit.

| Form | Bytes | SHA-256 |
|---|---:|---|
| original `xmlconf/ibm/invalid/P60/ibm60i02.xml` / syntax | 443 | `b97e39541df86a9492bf34816b889dd597549f630f6d860540f6e0a19adb8cb9` |
| matching repair | 446 | `f7f50417d64bd4c474bbf93e40c1db5777e7a0fbb80b8c0de27d6714308be9b1` |
| omitted repair | 423 | `cfc4f8e417b93c554f40906259b595b37f83e6d25d14a02983d45b8d7171e7e1` |

The internal declaration is `one.chapter CDATA #FIXED "Introduction"`.
Replace exactly one full `<one chapter="JavaBeans">` with
`<one chapter="Introduction">` for the matching repair, or `<one>` for omission.
All other raw bytes remain unchanged. Derived pins are separate from archive pins.
Each form independently qualifies its active bytes, length, metadata and empty
dependencies before reader creation. All four runs require EOF, zero warnings,
and zero resolver requests. Original validation requires exactly one Error;
unmodified syntax and both validating repairs require clean diagnostics.

Normal `Controls` contains syntax and matching repair. Only this original adds
`OmittedControl: {Sha256,Bytes,Observation}`. All four actual Results include
`DefaultAttribute: {Name,Value,IsDefault}`, captured from XmlReader at element
one, depth 1, restoring the element afterwards. Exactly one such element and
an actual chapter attribute are mandatory: original/syntax must observe
JavaBeans/false, matching repair Introduction/false, omission Introduction/true.
Expected values only check observations; they never supply attribute results.
Any count, provenance, diagnostic, EOF or resolver mismatch fails closed.
In the compiled run, the original produced one fixed-value Error at line 10, position 6. The three controls reached EOF without diagnostics. Both explicit values were reported with `IsDefault=false`; only the omitted attribute was supplied by the DTD (`IsDefault=true`). None of the four observations compares canonical output.

## Resolver boundary and verification limits

Fetched case-specific external literals are `001.ent`, `007.ent`, `005-1.ent`,
`005-2.ent`, `ibm32i01.dtd`, `ibm32i03.dtd`, `ibm32i04.dtd` and `ibm49i01.dtd`, all flat relative filenames beside their input. The tenth case
also declares inert absolute SYSTEM identifiers. All eleven other dependency arrays
are empty; id08/id09, all three P56 IBM originals, sa01 and their controls require zero
dependency requests. Archive and members must authenticate before reader creation.
Only the active case's listed dependencies can be served from memory. Every
GetEntity call must match the next exact dependency URI before any bytes are
returned: repeat, extra, reversed and cross-case requests reject. Completion also
checks ordered URI/length/digest receipts. This applies to all cases, preserving
001's singleton sequence. ResolveUri's existing allowlist remains unchanged.
This proves served-byte order, not the caller's original relative URI spelling or
base-URI provenance: equivalent absolute URIs may reach the same allowlisted key.
No PUBLIC identifiers, fetchable remote system IDs, absolute paths, traversal,
recursive entities, unbounded PE chains, stress payloads or network access are needed. Catalog
resolution is provenance work, not authority for a fixture resolver to read any
catalog member or sibling case. Do not use a permissive filesystem resolver.

A source/pin consistency check (no SDK, extraction or subject-parser run):

```sh
rtk proxy python3 - <<'PY'
import hashlib, pathlib, re, zipfile
archive = pathlib.Path('/var/tmp/stx-p3-corpuszip01/original.zip')
assert archive.stat().st_size == 1574648
assert hashlib.sha256(archive.read_bytes()).hexdigest() == 'f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb'
source = pathlib.Path('tools/XmlConformance/DtdValidationOracle.cs').read_text()
pins = re.findall(r'new DtdFilePin\("([^"]+)",\s*"([0-9a-f]{64})", (\d+)\)', source)
assert len(pins) == 30
with zipfile.ZipFile(archive) as z:
    for name, digest, length in pins:
        assert z.namelist().count(name) == 1
        data = z.read(name)
        assert len(data) == int(length)
        assert hashlib.sha256(data).hexdigest() == digest
    original = z.read('xmlconf/ibm/invalid/P49/ibm49i01.dtd')
    target = b'<!ENTITY % choice1 "(a|b">\r\n<!ENTITY % choice2 "|c)">'
    replacement = b'<!ENTITY % choice1 "(a|b|c)">\r\n<!ENTITY % choice2 "">'
    assert original.count(target) == 1
    derived = original.replace(target, replacement)
    assert len(derived) == 241
    assert hashlib.sha256(derived).hexdigest() == '4315834c2623bb4b216d5ab58854a41d476e4c73995c02607d1a182562b4bd85'
    assert derived.count(b'%choice1;%choice2;') == original.count(b'%choice1;%choice2;') == 1
    original = z.read('xmlconf/sun/invalid/id05.xml')
    assert original.count(b'#FIXED "x23"') == 1
    derived = original.replace(b'#FIXED "x23"', b'#IMPLIED')
    assert len(derived) == 178
    assert hashlib.sha256(derived).hexdigest() == 'a5d61daf084ef3c7443217adbcc6491332bbf47f85d7519eae9cebe9bd0a09f0'
    assert b'<!ELEMENT root ANY>' in derived and b'<root/>' in derived
    original = z.read('xmlconf/sun/invalid/id04.xml')
    assert original.count(b'"x23"') == original.count(b'<!DOCTYPE root [\n') == 1
    default = original.replace(b'"x23"', b'#IMPLIED')
    root = original.replace(b'<!DOCTYPE root [\n', b'<!DOCTYPE root [\n    <!ELEMENT root ANY>\n')
    both = root.replace(b'"x23"', b'#IMPLIED')
    for data, length, digest in [
        (default, 153, '1f2b08009a10393240f09647e3a42ce378b0b43826ab36ce9ad203d775e101f4'),
        (root, 174, 'fdbb1bad54c0cb533fe1d36bd0eaa9b368028f2c6912ee6c46e98cf4cd2aec0f'),
        (both, 177, 'f200f5644963565590556836827d0408ee0555201e52ba1b24ca732be5fc6b81')]:
        assert len(data) == length and hashlib.sha256(data).hexdigest() == digest
    original = z.read('xmlconf/ibm/invalid/P60/ibm60i02.xml')
    target = b'<one chapter="JavaBeans">'
    assert original.count(target) == 1
    for replacement, length, digest in [
        (b'<one chapter="Introduction">', 446, 'f7f50417d64bd4c474bbf93e40c1db5777e7a0fbb80b8c0de27d6714308be9b1'),
        (b'<one>', 423, 'cfc4f8e417b93c554f40906259b595b37f83e6d25d14a02983d45b8d7171e7e1')]:
        derived = original.replace(target, replacement)
        assert len(derived) == length and hashlib.sha256(derived).hexdigest() == digest
print('PASS: archive, thirty exact member pins, derived DTD, id05, id04 and fixed-attribute pins')
PY
```

This check establishes byte consistency only. Compilation, validating runtime
behavior, integration and independent review remain coordinator-owned gates.

## Twenty-first and twenty-second originals: Notation Attributes

Append `ibm-invalid-P58-ibm58i01.xml` then `ibm-invalid-P58-ibm58i02.xml`
at ordinals 20 and 21. Preserve all twenty earlier oracles and result schemas.
Rule exactly: XML 1.0 Fifth Edition section 3.3.1, VC: Notation Attributes (https://www.w3.org/TR/2008/REC-xml-20081126/#notatn).

The archive above was rehashed locally: 1,574,648 bytes, SHA-256
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
Its authenticated `xmlconf/ibm/ibm_oasis_invalid.xml` catalog supplies TYPE
invalid, ENTITIES none, SECTIONS `3.3.1`, respective URIs
`invalid/P58/ibm58i01.xml` and `invalid/P58/ibm58i02.xml`, and respective
OUTPUT paths `invalid/P58/out/ibm58i01.xml` and `invalid/P58/out/ibm58i02.xml`.
OUTPUT gives no Third Form credit; Third Form remains excluded for all six runs.

| Form under `xmlconf/ibm/invalid/P58/` | Bytes | SHA-256 |
|---|---:|---|
| original `ibm58i01.xml` / syntax | 560 | `0c8573d3eb53d4f55a70744ed0dc96a94776d7898b807c52afc67931be2b615d` |
| derived i01 input (not a corpus member) | 563 | `33b6dc6ed16a3be4f3dbf6d4123de32b61788e70db6718c3be4ab6e2aadd3c80` |
| original `ibm58i02.xml` / syntax | 547 | `33f8c0dc09df4f6119aab7183f73e5fa7103bff0b50b3ea1b03b08a033894c00` |
| derived i02 input (not a corpus member) | 613 | `a10def18e01cc6ad62820f5d3727dd15b26d66e1f91890c1d850d55ec7f12be6` |

In i01 `raw` **is declared**, but is absent from `(base64|uuencode)`.
Require original validating EOF with exactly one Error. Repair only the unique
`<blob content-encoding = "raw">` → `<blob content-encoding = "base64">`.
In i02 the instance `raw` **is listed** in `(base64|uuencode|raw|ascii)`, but
both `raw` and `ascii` are undeclared. Require exactly two distinct native Errors:
one independently identifying `'raw'` without `'ascii'`, the other independently
identifying `'ascii'` without `'raw'`. Count alone is insufficient. Repair only
the unique ` <!ATTLIST blob` →
` <!NOTATION raw SYSTEM "raw">\r\n <!NOTATION ascii SYSTEM "ascii">\r\n <!ATTLIST blob`.
Here `\r\n` denotes raw CRLF bytes. Preserve the instance, list, comments and
all other bytes.

Both cases use standard `Controls` (`Repair`, `RepairedSha256`, `Syntax`,
`Repaired`), not a parallel validator. Each unmodified original must reach clean
nonvalidating EOF; each pinned repair must reach clean validating EOF. No warnings
are allowed. All six runs require zero resolver requests: SYSTEM notation
identifiers are identifiers, not resources to fetch. Original metadata and active
byte pins qualify before reader creation; derived length/hash also qualify before
invoking the repair reader. Native disagreement, merged/missing errors or failed
controls fail closed for coordinator investigation, never synthesized success.
DefaultAttribute remains omitted. In the compiled run, i01 reported that `raw` was not in the notation list at 13:7. For i02 the reader reported undeclared `raw` at 9:60 and undeclared `ascii` at 9:64. Both syntax-only originals and both validating repairs reached clean EOF without a resolver request.
