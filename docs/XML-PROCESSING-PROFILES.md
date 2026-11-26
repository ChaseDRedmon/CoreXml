# XML processing profiles (additive reporting, #147)

No complete processing profile is advertised. Edition inventory, language
compatibility, selectable processing, applicability and observed behavior are
separate facts. Neither exit 0 nor shared passing cases proves edition support.
The matrix retains its existing selectors, classifications and exit thresholds.

## Normative references, not a Cartesian product

The dated Recommendations are the authority, not an inferred historical runtime
matrix. `EditionProfile.RecommendationUri` identifies each dated edition.
`NormativeXmlReferences` records the Namespaces normative XML bibliography:

| Namespaces Recommendation | Normative XML reference(s) |
|---|---|
| [1.0 First, 1999-01-14](https://www.w3.org/TR/1999/REC-xml-names-19990114/) | XML 1.0, 1998-02-10 (First) |
| [1.0 Second, 2006-08-16](https://www.w3.org/TR/2006/REC-xml-names-20060816/) | XML 1.0 Fourth, 2006-08-16 |
| [1.0 Third, 2009-12-08](https://www.w3.org/TR/2009/REC-xml-names-20091208/) | XML 1.0 rolling Recommendation; no edition specified in bibliography |
| [1.1 First, 2004-02-04](https://www.w3.org/TR/2004/REC-xml-names11-20040204/) | XML 1.0 Third and XML 1.1 First, 2004-02-04 |
| [1.1 Second, 2006-08-16](https://www.w3.org/TR/2006/REC-xml-names11-20060816/) | XML 1.0 Fourth and XML 1.1 Second, 2006-08-16 |

These are references, **not W3C-required edition pairings**. Namespaces 1.0 Third
§3 notes that its NCNameStartChar definition gives correct results against any
XML edition. That language compatibility does not establish historical binary
support. The harness chooses XML 1.0 Fifth / Namespaces 1.0 Third for bounded
syntax observations only; all historical modes remain inventory-only and XML
1.1 / Namespaces 1.1 remain deferred. No Cartesian product is generated.

[XML 1.0 Fifth, 2008-11-26](https://www.w3.org/TR/2008/REC-xml-20081126/)
§5.1 distinguishes validating and nonvalidating processors. Reading an internal
DTD is not validation. Accepting a catalog `invalid` document in this harness is
a syntax observation, not a validity verdict. Namespaces processor
conformance requirements do not turn bounded namespace-aware execution into
complete conformance. Namespace-disabled cases remain excluded, not passes.

## Machine-readable axes and engine boundaries

`ProcessingAxes` names the XML and Namespaces targets, namespace-aware mode,
nonvalidating mode, DTD policy, external-resolution denial, source and transport
limits. Inventory reports identify targets but have no selected engine or run.
Namespace-disabled and validating modes are not implemented by this matrix.

| Engine | Case input and DTD policy | Active parser limits |
|---|---|---|
| production | Original byte Stream, BOM/declaration decoding; internal DTD allowed, external resolution denied | 16 Mi document characters, 1 Mi entity characters, element depth 1024 |
| decoded | Original byte Stream through CandidateXmlReader; internal DTD allowed, no resolver | 16 Mi document characters, 1 Mi entity characters, element/entity/content-model depths 64; buffer 4096 |
| experimental | UTF-8 byte chunks of 4096; token DTD-free policy | depth 64, 16 Mi output characters, document bytes bounded by snapshot file limit |

All use retained local snapshot bytes and existing `FileLimit`, `TotalLimit`,
attribute/report limits and global execution/work reservations. These are not
CPU deadlines or a race-proof filesystem sandbox. Catalog parsing has its own
snapshot resolver; it does not authorize external resolution for case engines.
Unsupported token transports are excluded, not malformed-XML verdicts. Decoded
unresolved references remain unverified. Engine identities remain separately
reported; one engine's observations never certify another.

## Finite DTD validation exception (tool only)

`--validate-dtd` is a separate System.Xml experiment, not an edition-matrix
engine or a production resolver-policy change. It consumes only the three
[exact oracle cases](DTD-VALIDATION-CONTROLS.md), authenticating the original
archive and every input/dependency before creating any XML reader. A per-case
in-memory resolver denies all but the pinned dependency bytes; no network or
filesystem fallback is permitted. Successful cases require the exact served
request set, one request per dependency, with expected byte counts and SHA-256.
A latched resolver rejection or resource-policy failure overrides EOF and
validation events. Syntax, policy/resource and harness failures never establish
invalidity. Warnings are not validity proof and prevent a finite case pass.

The `o-p08fail1` invalid control requires exactly one validation error, original
nonvalidating syntax EOF, and validating success after the sole repair
`att=""` to `att="token"`. The report isolates both control runs and the derived
repair digest; repaired bytes are not authenticated corpus members. This
attributes the error without depending on English diagnostic text. Diagnostics
still retain severity and line/position. Validity does not assert canonical
output or external-entity line-ending normalization.

After a coordinator-authorized SDK gate (not executed during source authorship):

```sh
rtk proxy dotnet run --project tools/XmlConformance --configuration Release -- --validate-dtd /var/tmp/stx-p3-corpuszip01/original.zip /absolute/new-report.json
```

The report destination must not exist. Exit 0 means only these finite controls
matched; it is not certification, general external-resolution support, approval
of another engine, or a complete processing profile. Compilation and runtime
verification remain separate gates; the existing matrix and oracles are unchanged.

## Acceptance and completeness summary

Top-level `ReportAcceptance` summarizes only the selected engine (or inventory);
each row has a separate summary. Counts are recommendation-row observations and
may share a physical execution; `Executions` remains the unique evaluator count.
`Attempted` requires an input hash; `Mismatch` uses execution mismatch;
`Unverified` includes unresolved/indeterminate results; `Excluded` counts policy
exclusions; `NotRun` requires no execution hash. `HarnessErrors` remains explicit.
Counts intentionally overlap (for example, an excluded case can be not run).
They must not be summed as a partition or a pass percentage.

`Acceptance` is mismatch-or-harness-error, not-run, or bounded-observations-only.
`Completeness` is always unverified and `CompleteProfile` is always false.
`ExitCodeIsAcceptance` is false: successful process completion cannot make a
profile green. No acceptance threshold, old oracle, case selection or syntax
outcome is changed. Source review and these fields are not execution evidence;
independent review and coordinator-authorized regression/build gates remain due.
