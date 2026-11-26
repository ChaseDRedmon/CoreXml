# Edition registry and catalog selection (#147 / #149 / #150)

Source-only contract, based on `eef2e37c28da35377d92a566b64d1294d2d4bfb7`.
This is not a conformance result, processor certification or execution approval.
`EditionProfiles.All` contains exactly these twelve recommendation editions, not
an XML-version × namespace-version × edition cross product. IDs are stable,
case-sensitive registry keys. Recommendation URLs are dated normative editions,
not mutable latest-edition aliases.

| ID | Normative recommendation | Registry status |
|---|---|---|
| XML10-ed1 | https://www.w3.org/TR/1998/REC-xml-19980210 | unverified |
| XML10-ed2 | https://www.w3.org/TR/2000/REC-xml-20001006 | unverified |
| XML10-ed3 | https://www.w3.org/TR/2004/REC-xml-20040204/ | unverified |
| XML10-ed4 | https://www.w3.org/TR/2006/REC-xml-20060816/ | unverified |
| XML10-ed5 | https://www.w3.org/TR/2008/REC-xml-20081126/ | unverified |
| XML11-ed1 | https://www.w3.org/TR/2004/REC-xml11-20040204/ | unsupported |
| XML11-ed2 | https://www.w3.org/TR/2006/REC-xml11-20060816/ | unsupported |
| NS10-ed1 | https://www.w3.org/TR/1999/REC-xml-names-19990114/ | unverified |
| NS10-ed2 | https://www.w3.org/TR/2006/REC-xml-names-20060816/ | unverified |
| NS10-ed3 | https://www.w3.org/TR/2009/REC-xml-names-20091208/ | unverified |
| NS11-ed1 | https://www.w3.org/TR/2004/REC-xml-names11-20040204/ | unsupported |
| NS11-ed2 | https://www.w3.org/TR/2006/REC-xml-names11-20060816/ | unsupported |

Registry status is harness capability/evidence disposition, **not catalog metadata**.
XML/Namespaces 1.1 are intentionally unsupported on the current System.Xml route.
Every XML/Namespaces 1.0 edition remains unverified as a complete edition, including
the editions named by the legacy harness banner. A recommendation's publication or
availability does not establish its implementation. Unsupported rows remain in the
registry and retain applicable cases; their status never turns rejection into a pass.
Execution scheduling must independently refuse unsupported runs and retain their
applicable/not-executed records. `Classify` does not execute or report pass/fail.

## Pinned catalog authority

Inspected local inputs:
`/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/xmlconf/testcases.dtd`,
`xmlconf.xml`, and the component catalogs referenced there, notably
`eduni/xml-1.1/xml11.xml`, `eduni/errata-2e/errata2e.xml`,
`eduni/errata-4e/errata4e.xml`, and the Namespaces catalogs.
The pinned DTD, not directory names or descriptive `PROFILE` text, defines selection:

- `RECOMMENDATION` is a declared recommendation/provenance category. Its allowed
  values are `XML1.0`, `XML1.1`, `NS1.0`, `NS1.1`, `XML1.0-errata2e`,
  `XML1.0-errata3e`, `XML1.0-errata4e`, and `NS1.0-errata1e`.
  Its actual DTD default is `XML1.0`.
- `VERSION` lists **XML versions** to which the test applies. Absent means all
  versions; multiple XML-whitespace-separated tokens mean shared applicability.
  It is not inferred from `RECOMMENDATION`.
- `EDITION` lists **XML editions**, not Namespaces editions. Absent means all
  editions. The DTD says VERSION *should* have a single value when EDITION is
  present; actual catalog entries omit VERSION with `EDITION="1 2 3 4"`.
  Such cases are `unresolved` for matching recommendation-family rows, not
  applicable across versions. No VERSION is invented. Multiple VERSION values
  with EDITION are likewise unresolved: edition numbers need one explicit version.
- Other actual defaults used here are `ENTITIES="none"` and `NAMESPACE="yes"`.
  The attribute name is singular `NAMESPACE`; the prose's `NAMESPACES` spelling
  is not a second attribute. There are no ancestor VERSION/EDITION/RECOMMENDATION
  defaults. `TESTCASES`/`TESTSUITE` PROFILE descriptions are not inherited selectors.
  `xml:base` resolution belongs to the catalog loader, not this classifier.

Examples demonstrating why recommendation and version cannot be conflated:
`rmt-014`, `rmt-016`, and `rmt-019` declare `RECOMMENDATION="XML1.1"` but
`VERSION="1.0" EDITION="1 2 3 4"`; they target XML 1.0 editions 1–4, not XML 1.1.
`rmt-e2e-50` declares `XML1.0-errata2e` with `VERSION="1.1"`.
Errata labels are preserved provenance, not fabricated minimum-edition thresholds.
The suite's descriptive title still says Second Edition despite containing later
edition and XML 1.1 cases; it cannot supply a global edition default.

## Classification contract

`Classify(EditionProfile, XElement)` returns `(Status, Reason)` and never changes
catalog attributes. It accepts registry rows only (record equality includes URI
and status). Invalid element, unknown recommendation or unsupported selector tokens,
empty declared VERSION/EDITION, and invalid TYPE/ENTITIES/NAMESPACE yield
`harness-error`. VERSION tokens are `1.0`/`1.1`; EDITION tokens are `1`–`5`.
Required ID/URI/SECTIONS and catalog structure remain the loader's responsibility;
this helper does not replace catalog validation or path/resource checks.

Selection order after metadata validation:

1. Separate XML and Namespaces recommendation families. XML rows adjudicate XML
   recommendation cases, including XML errata; Namespaces rows adjudicate NS cases.
   Different family is `not-applicable`, not a parser result.
2. For XML rows, EDITION without exactly one VERSION is `unresolved` before
   edition intersection: there is no cross-version edition assumption. Otherwise
   intersect the selectors with the row. Absent selectors are shared only when
   EDITION does not require version attribution. RECOMMENDATION does not override VERSION.
3. For NS rows, match the declared NS recommendation version (including NS1.0
   errata), except the three verified shared NE13 cases below. Do **not** compare XML EDITION with the NS edition number or invent an
   XML/NS edition pairing. The catalog has no namespace-edition selector: cases
   are shared across the matching namespace recommendation's editions. Their XML
   VERSION/EDITION constraints remain independent execution constraints; an
   applicable result is conditional on a compatible XML processing configuration.
4. Under the existing namespace-aware, internal-DTD-only harness policy,
   `NAMESPACE="no"` and external ENTITIES declarations are `policy-excluded`.
   These are not normative non-applicability or successful parser rejections.
5. Remaining `TYPE="error"` cases are `optional`: the DTD does not require their
   reporting. Others are `applicable`. This includes unsupported registry rows.

A case excluded by a selector is `not-applicable` before processing policy is
considered. A policy-excluded optional case remains policy-excluded. Unknown
metadata is not silently dropped as an irrelevant case. Reasons distinguish these
outcomes; none is a behavioral pass. Actual runtime resource/quota rejections and
missing-input/path errors must be recorded by the execution layer, not inferred here.

### Exact shared namespace errata

The pinned archive `https://www.w3.org/XML/Test/xmlts20130923.zip` (SHA-256
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`),
member `xmlconf/eduni/namespaces/errata-1e/errata1e.xml`, explicitly states:
“These tests are for the erratum to Namespaces in XML 1.0 and 1.1 first edition.
The erratum is the same for both 1.0 and 1.1.” Only `rmt-ns-e1.0-13a`,
`rmt-ns-e1.0-13b`, and `rmt-ns-e1.0-13c` are shared with NS1.1 rows.
The classifier requires the original `RECOMMENDATION=NS1.0-errata1e`,
`SECTIONS=NE13`, `TYPE=not-wf`, corresponding `URI=NE13a.xml`/`NE13b.xml`/
`NE13c.xml`, and absent VERSION/EDITION. It does not rewrite any attributes
or generalize all NS1.0 errata to NS1.1. Archive digest and member metadata
were independently read for this fix; source review is not execution evidence.

## Independent processing and evidence axes

Edition applicability does not choose validating versus nonvalidating processing,
DTD enablement, external entity access, namespace enablement, quotas, reader versus
writer coverage, canonical output or a backend. The present policy is
namespace-aware and nonvalidating with internal DTDs only and bounded resources.
A nonvalidating processor accepts well-formed `invalid` cases; a validating one
has a different expectation. External-entity-dependent negative cases cannot be
counted as passes merely because policy prevents reading their resources.
OUTPUT/OUTPUT3 and canonical comparison remain separate obligations.

For Namespaces rows especially, record the independently chosen XML version/edition
and verify its compatibility before execution; this registry supplies no default
pairing and does not authorize a cross-product claim. Shared cases do not establish
edition-specific rule coverage. Missing rules, unresolved oracle attribution,
unsupported profiles, skipped cases and absent execution evidence remain visible
limits, never inferred successes. Existing legacy selection and old oracles are
unchanged by this new helper; integration is a separate owned change.

## Source handoff evidence

On 2026-11-26, all twelve dated W3C URLs returned HTTP 200 and their document titles
were inspected (the 1998 document required Latin-1 decoding rather than UTF-8).
Pinned DTD and catalog metadata were inspected directly. No SDK, build, test or
processor run was performed for this source handoff. Compilation, integration,
behavioral classification checks and fresh independent review remain coordinator gates.
