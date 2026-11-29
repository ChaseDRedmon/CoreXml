# Matrix engine identity (#147)

EditionMatrix includes `MatrixEngineIdentity.Capture(engine)` as `EngineIdentity`
in its JSON report. A null engine means inventory only;
unknown engine names throw rather than acquiring a production identity.

`BuildAssertion` reads SDK-generated AssemblyMetadata for SourceRevisionId and
NETCoreSdkVersion from the tool assembly. The MSBuild target runs after SDK
source-control initialization. Empty/missing values become `unavailable`.
InformationalVersion is recorded verbatim, never parsed into an authenticated
commit. Properties can be overridden; neither metadata nor a commit-shaped
value proves a clean tree or matching source/binary. No runtime git, SDK command,
environment discovery, directory search or network request is performed.

Components follow the actual EditionMatrix branches:

- production (default): System.Text.Xml public candidate reader assembly plus System.Xml support assembly;
- production with `--production-native-reader`: System.Text.Xml secure wrapper assembly plus System.Xml parser (retained historical native profile);
- production with `--production-decoded-text-reader`: System.Text.Xml public decoded candidate reader assembly plus System.Xml support assembly (observation only);
- experimental: public Utf8XmlReader assembly (not the decoded candidate);
- decoded: CandidateXmlReader assembly, the shipping assembly supplying its owned
  `CoreXmlReader` base (`decoded-owned-reader-base`), and System.Xml support
  assembly (not a claim that the production parser evaluated the document);
- decoded-xml11: the same assemblies, with role `decoded-xml11-experimental`.

Current decoded reports identify the actual base contract in
`DecodedPolicy.ReaderContract = "System.Text.Xml.CoreXmlReader"`. The XML 1.1
verifier requires the corresponding three component roles and Core assembly
identity for marked reports; unmarked archived reports retain the exact previous
two-component contract. Neither contract establishes source-to-binary provenance.

## Archive-required XML 1.1 subset

`--edition-matrix <manifest> <new-report.json> --archive <pinned-archive>
--engine decoded-xml11 (--all-applicable | --case <id>)` selects the original-byte
candidate with `xml11:true`, `xml11ElementDeclarations:true`, `allowDtd:false`.
Only XML11-ed2/NS11-ed2 rows execute. Eligibility requires an applicable
`Classify` result, explicit VERSION=1.1, and XML1.1, NS1.1 or XML1.0-errata2e
provenance. Omitted/shared EDITION is permitted when Classify admits it;
EDITION remains an XML constraint, not a Namespaces edition selector. Unknown
and other cross-version provenance, shared VERSION and NS1.1 VERSION=1.0 are
excluded. Running a shared original under the ed2 processor does not attribute
that original exclusively to ed2.
The reader must also publish a complete validated version=1.1 declaration
before syntax rejection can adjudicate a negative case, using the parser's
Xml11VersionEstablished property. Malformed precommit failures are indeterminate;
absent declarations and valid different versions are outside-profile policy.
UnsupportedXml11Profile is always policy, never syntax.

Baseline-report and authenticated-historical-editions options are rejected.
Other engines retain their serialized row fields and policy/ledger values.
For this engine only, existing profile status, availability, reason, execution
policy and processing combination describe the experimental bounded subset;
no row simultaneously advertises unsupported processing and available execution.
Without refinements, internal ELEMENT declarations are the only enabled DTD slice; unsupported DTD
features, external entities, namespace-disabled profiles, optional errors and
unexecuted rows are not passes. Invalid cases remain syntax-only, not validity
verification. Snapshot archive verification, budgets and source identity apply
unchanged. This is neither complete XML/Namespaces 1.1 support nor certification.

### Explicit text-entity refinement

Add `--xml11-text-entities` only to archive-required decoded-xml11 behavior
selection. Inventory and other engines reject it; baseline/historical comparisons
remain forbidden. It is independent of `--xml11-simple-attributes` and
`--xml11-content-models`: all eight combinations retain their existing profile
identity and nonvalidating status. With the flag, `ProcessingAxes.Dtd` appends
`+bounded-internal-general-text-entities` to the existing declaration label.
`DecodedPolicy.Xml11TextEntities` and
`DecodedPolicy.TextEntityReplacementCharacterLimit` (1024 decoded UTF-16 units)
are emitted only when enabled. With no flag, previous serialized axes and policy
keys are unchanged; outcomes still require coordinator regression confirmation.

AllowDtd remains false and external resolution remains denied. Only bounded
internal general text entity declarations and direct content/instance-attribute
uses are admitted. Named references in replacements, recursive/nested expansion,
markup, literal restricted controls, predefined redeclarations, parameter/external
entities and named references in defaults are outside this finite profile.
The existing matrix document, aggregate entity-character (1 MiB), entity-depth
(64) and input budgets also apply. The entity-character limit charges included
replacement text, not declaration admission: an unused or losing four-unit
declaration does not exhaust a three-unit expansion budget when only `abc` is
included. Every first, unused and losing declaration independently enforces the
fixed 1024 decoded UTF-16-unit replacement cap before DTD publication; excess is
UnsupportedDtdProfile, not EntityLimit. A per-replacement cap is not a general DTD
permission. The internal ParserInput instrumentation can preload unchecked entity
frames; text-entity mode rejects ReadModel entry inside such a frame. With the
flag off, that instrumentation route is unchanged. Published entity dictionaries
are read-only and the candidate has no public definition-injection API.
Numeric-reference-produced RestrictedChar is admitted in content and explicit
attributes only through frames proven against the subset reader's exact admitted
definition and input. Unchecked/manual frames and record copies acquire no proof.
Physical literals remain malformed. This 2026-11-26 correction follows the final
XML 1.1 Second Edition REC §§2.1, 4.3.2 and 4.5; the existing bounded-text-entity
label and flag-off policy are unchanged. The former `&#1;` rejection oracle now
expects actual U+0001; earlier evidence, including failures, remains historical.
Fresh source review and coordinator execution are still required.
UnsupportedDtdProfile and resource failures are policy exclusions,
not negative-case syntax credit. A percent character produced by `&#37;` is text;
raw `%name;` is a PE reference, whereas a bare literal `%` violates EntityValue
grammar. Denied PE features must not acquire syntax credit merely by selection
of this profile.

Coordinator verification must compare all eight flag combinations on identical
pinned inputs, keeping the old no-flag and single-axis oracles. Check caps at
1024/1025 units, valid text/numeric replacements, content and instance attributes,
losing declarations, denied defaults/PE/external/nested/markup cases, and the
preloaded ParserInput/unchecked-definition boundary. Earlier gate evidence is
retained; the gate01 expectation correction does not replay it or turn failed
checks into passes. Fresh coordinator verification is required for the corrected
candidate; no SDK or corpus execution accompanies this correction.

### Explicit content-model refinement

Add `--xml11-content-models` to the archive-required decoded-xml11 behavior
invocation. Other engines and inventory reject it; archive/baseline/historical
restrictions remain unchanged. It may be combined with simple attributes.
Both candidate constructors append `bool xml11ContentModels = false`; selection
requires xml11 and element declarations with AllowDtd false before source I/O.
The existing iterative EMPTY/ANY/Children/Mixed parser is reused, with bounded
group frames (ContentModelDepth 64 in the matrix). No instance validation,
determinism, duplicate-name or declared-child validity checks are added.

ProcessingAxes.Validation stays `nonvalidating`. Dtd is
`element-content-model-declarations`, or
`element-content-models-and-simple-attribute-declarations` with both flags.
DecodedPolicy.Xml11ContentModels is emitted only when enabled. Without this flag,
existing profile output is unchanged. ContentModelNestingLimit remains a
policy-excluded resource failure, never a negative-case syntax pass.

PE references inside these models are rejected as UnsupportedDtdProfile before
lookup/expansion, not used as corpus WFC passes. ENTITY, external identifiers,
subset PIs/comments and parameter declarations remain excluded. Attribute default
handling is unchanged and requires its separate refinement.

Coordinator gate (not run): compare fresh no-flag, each single-flag and combined
reports on identical pinned inputs. Preserve all old oracles. Exercise nested
choice/sequence/occurrence and mixed models, malformed grammar, PE at every model
token boundary, and depth 64 versus 65. Confirm depth exhaustion is policy, not
syntax; no validity/certification or executed corpus result is claimed here.

### Explicit simple-attribute refinement

Add `--xml11-simple-attributes` only to the archive-required
`--edition-matrix --engine decoded-xml11` behavior invocation above. Inventory,
other engines, missing archive, baseline comparison and historical comparison
are invalid combinations. This is not a new engine or baseline mode: execution,
identity, eligibility, quotas and profile labels are reused. The refinement enables
bounded internal CDATA/ID/IDREF/IDREFS/NMTOKEN/NMTOKENS attribute declarations in addition to ELEMENT;
it does not enable arbitrary DTD processing or external resolution.
`ProcessingAxes.Dtd` becomes `element-and-simple-attribute-declarations` and
`DecodedPolicy.Xml11SimpleAttributes` and `DecodedPolicy.Xml11TokenizedNames`
are true, while AllowDtd remains false. The Dtd label is retained for backward
compatibility. Historical reports lacking Xml11TokenizedNames describe only the
older CDATA/NMTOKENS refinement. Named token types receive normalization only:
no lexical validity, ID uniqueness or IDREF lookup is performed.
Without the flag, the old fields/labels and element-only policy are unchanged;
the retained baseline report remains the comparison oracle.
Matching coordinator regression evidence is required, not inference from source.

At the authorized gate, write two separate new reports using identical pinned
archive, manifest, overlay and all-applicable selection: one without the flag,
one with it. Validate them separately (no matrix baseline-report mode):

```sh
python3 -I tools/XmlConformance/verify-xml11-matrix.py --report /absolute/element-only.json --zip /absolute/original.zip
python3 -I tools/XmlConformance/verify-xml11-matrix.py --simple-attributes --report /absolute/simple-attributes.json --zip /absolute/original.zip
```

The verifier requires rmt-031/rmt-033 to be executed policy exclusions in the
first report and passes in the second, and retains all 16 original pinned
execution oracles. Compare the reports separately for unchanged input identities,
profile labels and other outcomes; do not overwrite retained baseline evidence.
This is syntax/normalization subset evidence, not XML canonical-output equality,
validity, complete conformance or certification. No corpus result is asserted here.

Coordinator behavioral checks (deferred; no SDK used in source authorship):
exercise original-byte UTF8/UTF16 input and validated 1.1 declaration followed by
valid/not-wf content; missing, malformed and 1.0 declarations must not produce
negative-case passes. Assert UnsupportedXml11Profile stays policy; assert NS1.1
VERSION=1.0, XML edition exclusions, unknown/cross-version provenance, external
and namespace-disabled cases are unexecuted. Check omitted/shared editions and
applicable XML1.0-errata2e VERSION=1.1 cases execute without exclusive attribution. Assert missing archive, baseline and historical options fail
closed; compare old engine rows/keys and identity components with old oracles.

Each component and the tool report loaded assembly name, assembly/file/
informational versions and SHA-256 of its assembly-location file where available.
No paths are emitted. Hashing reads at most 128 MiB + one overflow-detection byte
per file with a 64 KiB buffer; oversized, inaccessible and bundled/no-location
files have explicit unavailable statuses and null hashes. There is no hard
wall-clock guarantee for filesystem reads. Hashes observe disk files, not a
verified mapping to the loaded image; replacement races and source custody need
external verification. `VerifiedSourceBinaryProvenance` is always false.
Runtime framework/version are runtime observations, not the build SDK version.

## Coordinator gate checks (not executed here)

After authorized compilation, serialize Capture(null), Capture("production"),
Capture("experimental") and Capture("decoded"); assert zero/two/one/three component
roles respectively and the false verification flag. Check the exact marked and
unmarked decoded component contracts, including rejection of mismatched roles. Assert an unknown engine
throws. Compare available hashes with independently captured binaries and inspect
the generated AssemblyInfo for both metadata keys. Exercise missing metadata,
bundled/no-location, unreadable and oversized-file scenarios before making any
stronger availability claim. Preserve old report oracles. Build metadata alone
must never satisfy exact-source/binary provenance acceptance.
