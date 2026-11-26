# MSXML interoperability: documented profiles and future comparison

Issue [#151](https://github.com/ChaseDRedmon/System.Text.Xml/issues/151),
coordinating #4, #6 and #147–150. Source baseline: `3c2096c63aa2899b8e7a256e881837d3ffc09d1b`.
The [Windows comparator](../tools/MsxmlInterop/windows/) built at `5b92a02` and returned unavailable (exit 3) on Linux before COM activation. **All native MSXML rows remain unrun.**

The [managed controls](../tools/MsxmlInterop/managed/) ran on Linux at `2348490`: all three instances parsed with child order preserved. Only `valid.xml` passed XSD validation; typed binding accepted all three, including quantity zero. Compiling the bad schema failed and left the .NET set with two entries and `IsCompiled=false`; a fresh good set validated the valid instance. Report SHA-256: `8ecf97c0ddec69f1b81295a2794d66c7c4cc6d91e510f7628189e8b1a4b45545`.
No compatibility profile is advertised. MSXML is an implementation family, not
another XML standard. This document neither adds COM dependencies nor supplies
installation/deployment instructions.

## Primary-source observations

The live issue body and its four reference links were read on 2026-11-26 UTC.
Microsoft pages were retrieved using `curl -fLsS` over HTTPS (HTTPS-only protocol
and redirects); all four requests succeeded. The following short excerpts are
source observations, not runtime results. Linked follow-up Microsoft pages were
also retrieved successfully over HTTPS. These are historical documents: their
support tables are not proof of current Windows or Office lifecycle eligibility.

| Source | Short excerpt and consequence |
|---|---|
| [Version and Conformance](https://learn.microsoft.com/en-us/previous-versions/windows/desktop/ms757825(v=vs.85)) | “Only DTD support provided. No support for schemas.” (original MSXML); “Support for XML-Data Reduced (XDR) schemas has been removed.” (6.0). It places XSD at 4.0 and later and inline XSD at Office 5.0. |
| [MSXML Roadmap](https://learn.microsoft.com/en-us/previous-versions/windows/desktop/jj152146(v=vs.85)) | “XML 1.0 (First – fourth Edition)” / “4th Edition”; “XML Schema 1.0 (2nd Edition)”. This is not XML 1.0 Fifth Edition, XML 1.1, or XSD 1.1 certification. |
| [MS-XML](https://learn.microsoft.com/en-us/openspecs/ie_standards/ms-xml/987c45e5-aa50-4bf6-a82a-dec921c71ad5) | “Describes variations from and clarifications to the XML 1.0 (Fourth Edition)”. Published revision 4.3, 2019-01-14; use its clause-specific variations when adjudicating differences, not blanket conformance claims. |
| [SDK Overview](https://learn.microsoft.com/en-us/previous-versions/windows/desktop/ms760399(v=vs.85)) | “All other sections are specific to MSXML 3.0 and 6.0”. Do not silently apply API-page defaults to every historical release. |
| [What's New](https://learn.microsoft.com/en-us/previous-versions/windows/desktop/ms753751(v=vs.85)) | “DTDs and inline schemas, have been turned off by default” (6.0); Office 5.0 “allow for support of inline XSD schemas”. It also records attribute-value normalization changes in 6.0 SP2: service-pack identity matters. |
| [DOM Security](https://learn.microsoft.com/en-us/previous-versions/windows/desktop/ms761392(v=vs.85)) | “Inline schemas are not supported in MSXML 3.0. They are supported but disabled by default in MSXML 6.0.” `UseInlineSchema=false` in 6.0; `ProhibitDTD=false` in 3.0 versus `true` in 6.0. Never inherit the less secure legacy defaults. |
| [Schema cache changes](https://learn.microsoft.com/en-us/previous-versions/windows/desktop/ms764692(v=vs.85)) | “Add Operations Are Atomic”; “XDR schemas can no longer be added to the schema cache.” In 6.0 different imported target namespaces get separate top-level entries; same-namespace schemas merge and conflicting types throw. |
| [Security Overview](https://learn.microsoft.com/en-us/previous-versions/windows/desktop/ms754611(v=vs.85)) | “it is not possible to prevent denial of service attacks when allowing inline schemas” from untrusted sources. Inline experiments must remain trusted, bounded, isolated opt-ins. |

## Release / feature matrix

“Documented” is not “demonstrated here”. XML grammar and namespaces must be
edition-scoped separately from schema validation. The Roadmap's family-level
XML Fourth Edition / Namespaces 1.0 Third Edition summary does not establish
those exact editions for each early binary. Early per-release edition details
remain unassessed, not inferred from a modern family table.

| Release | Grammar / namespaces | DTD | XDR / typed annotations | XSD / inline / cache | Disposition (all unrun) |
|---|---|---|---|---|---|
| 1.x | Historical XML; exact edition/namespace behavior unassessed | Documented original validation mechanism | No schemas in original release; proprietary typing not assessed | No XSD; no inline XSD claim | Historical, documentation-only; unsupported comparison environment |
| 2.x (including 2.5/2.6) | Historical XML; exact editions unassessed | Documented | XDR documented from 2.0; legacy `dt:dt` typing is not XSD | No XSD; cache/API details unassessed | Historical, documentation-only; unsupported comparison environment |
| 3.0 | XML 1.0 / namespaces; pin binary for edition rules | Supported; enabled by default | XDR supported; legacy typed values need separate oracle | No XSD; no inline XSD; legacy schema cache is not an XSD validator | Prioritized legacy comparator; environment unavailable, unrun |
| 4.0 | XML 1.0 / namespaces; no Fifth Edition claim | Supported | XDR retained; old `uuid:` XDR namespace forms removed | XSD 1.0; external cache and schema-location mechanisms; no Office-5 inline-XSD claim | Historical, documentation-only; Microsoft records support ended April 2014 |
| Office 5.0 | XML 1.0 / namespaces; exact host/build required | Supported | XDR retained | XSD 1.0; inline XSD introduced; earlier cache import grouping differs from 6.0 | Historical, documentation-only; no supported authorized Office environment established |
| 6.0 | Roadmap: XML 1.0 Fourth Edition, Namespaces 1.0 Third Edition; record SP/build | Supported but prohibited by default | XDR schema validation/cache support removed; do not equate legacy annotations with XSD typing | XSD 1.0 (not 1.1); inline XSD disabled by default; changed cache merging/import/atomicity | Primary modern Windows comparator; environment unavailable, unrun |

DOM is relevant to expanded names, ordered children, attributes, text and schema
validation errors. SAX is relevant to event order and validation delivery; SAX2
arrived in 3.0, with expanded validation/transformation support in 4.0 onward.
XPath 1.0 and XSLT 1.0 are relevant adjacent probes for 3.0–6.0, not serializer
parity requirements. In 3.0 explicitly select `SelectionLanguage=XPath` rather
than its default XSLPattern; old XSL/XSLPattern were removed in 4.0 onward.
Early 1.x/2.x use of draft XSL is not XSLT 1.0 conformance. SOM arrives in 4.0.

COM activation, registration, threading/deployment, XMLHTTP/ServerXMLHTTP,
Office automation, digital signatures, browser data islands and DSO are outside
this product contract. The comparator may use an already available Windows
MSXML API; the production serializer must not depend on it. XDR implementation
is unsupported and requires a separate consumer-driven product decision.
XML 1.1, XSD 1.1 and complete W3C certification are unsupported claims here.

## Prerequisites and evidence boundary

Future execution requires separate coordinator authorization and an existing,
legitimately licensed, supported Windows environment. Prioritize installed 6.0,
then 3.0 for legacy cases. Record Windows edition/build/support status, CPU and
process architecture, exact MSXML DLL/file/service-pack version and the actual
version-specific object identity. Do not use version-independent aliases or
fallback when a requested version is unavailable. Do not install obsolete
runtimes, change registration, provision Office or enable hosted execution.
1.x–5.x remain documentation-only unless a legitimate supported test environment
is already available and separately approved; 3.0 is the prioritized exception
for a supported Windows legacy comparison, not permission to install it.

Record exact .NET runtime/System.Xml version, managed-library revision and
reflection/generated route separately. System.Xml XSD validation is a distinct
control, not proof that System.Text.Xml performs schema validation. Schema
export/validation remains bounded by [FEATURES](FEATURES.md) and
[NEXT-DESIGN-STAGE](NEXT-DESIGN-STAGE.md). Follow [VERIFICATION](VERIFICATION.md):
source review, regression and separate build are distinct gates; none was run
for this documentation task. Preserve all old oracles and failures.

## Effective settings and resource controls for a future run

Read back settings after assignment; capture unsupported-property failures rather
than pretending a common switch exists on every version. Record both untouched
defaults (in a separate fresh object) and the effective comparison settings.

| Concern | Explicit comparison setting / record |
|---|---|
| DOM input | Synchronous load (`async=false`), memory-supplied trusted bytes/text; preserve whitespace consistently (`preserveWhiteSpace=true`). Record encoding, BOM and any string conversion. |
| DTD / resolution | `ProhibitDTD=true`, `resolveExternals=false`; no network/file resolution. On .NET use `DtdProcessing=Prohibit`, `XmlResolver=null`, including schema-set resolver. No includes/imports or schema-location fetches in the fixtures. |
| Validation | Set document `validateOnParse=true` for schema-validation rows and attach the explicit preloaded cache; separate schema compilation/cache errors from instance load/validation errors. Record cache `validateOnLoad` independently. For System.Xml set `ValidationType=Schema` with explicit compiled `XmlSchemaSet`; do not enable inline-schema or schema-location processing. Consume through EOF and record every validation event. |
| Inline | 6.0 `UseInlineSchema=false` baseline; only a separately authorized trusted inline row sets it true. Do not enable inline processing globally to mimic Office 5.0. Unsupported settings in 3.0 are not failures of XSD compliance. |
| Depth | Proposed finite cap 32; request/read back `MaxElementDepth` where supported. DOM Security lists 3.0 default 0 versus 6.0 default 256 and scopes effective support to 6.0: do not assume equivalent enforcement on 3.0. Enforce a harness guard where unavailable and label that distinction. |
| Size / entities | Proposed raw input cap 16,384 bytes per XML or XSD; MSXML `MaxXMLSize=16` where supported (units: 1,024 characters, not bytes; default 0 is unlimited). .NET `MaxCharactersInDocument=16384`, finite `MaxCharactersFromEntities=1024` even with DTD prohibited. These limits are not equivalent accounting units. Record managed-library effective depth/document/entity limits separately; do not weaken its defaults. |
| Work / output | Required external 5-second per-case deadline, 30-second process deadline and 256-MiB process/job memory cap under an authorized isolated supervisor; record actual enforcement/termination. Bound diagnostics/output; no untrusted XPath/XSLT, script or document-function access. No HTTP timeouts are a CPU/memory quota. |

Missing native quota support must be reported, not silently represented as parser
protection. Use only these tiny benign fixtures; do not generate entity bombs or
resource-exhaustion samples. Quota boundary probes require their own bounded
approval and must distinguish harness rejection from native parser rejection.

## Standalone installed-runtime comparator (source only)

`windows/MsxmlInterop.csproj` is a standalone net10.0 executable, deliberately
not added to the solution or production dependencies. It uses late-bound COM,
not a COM typelib, NuGet dependency or production serializer route. No installation,
registration change, HTTP API, COM file load, inline experiment, arbitrary ProgID
or user-supplied fixture path is exposed. Only `Msxml2.DOMDocument.6.0`,
`Msxml2.XMLSchemaCache.6.0` and `Msxml2.DOMDocument.3.0` are selected.

After a separately authorized SDK gate builds the project, the fixed executable
arguments are `6.0 --authorized-external-containment` or
`3.0 --authorized-external-containment`. Any other arguments reject. On Linux,
the authorized-form invocation reports `unavailable` without COM activation.
This is a proposed control, not an executed Linux result.

**The flag is an operator attestation, not a sandbox.** Before Windows launch,
the coordinator must authorize an existing supported host and an external
supervisor with a 5-second per-case deadline, 30-second process deadline and
256-MiB process/job memory cap, forced termination and bounded output capture.
Do not invoke directly without those controls; the program cannot verify them.
Record supervisor configuration, Windows edition/build/support status, runtime,
architecture, exact candidate and stdout/stderr/exit/timestamps. Redirect JSONL
to a fresh evidence root, never overwrite completed or failed evidence. No
Windows run or network operation is authorized by this documentation.

The five shared files must be in `tools/MsxmlInterop/fixtures/`, with exactly the
names and literal block bytes below: UTF-8 without BOM, LF, terminal newline.
The standard project output layout is required (`bin/<configuration>/net10.0`);
relocation/publishing is not supported. All five SHA-256 pins are checked before
COM activation; input is bounded at 16,384 bytes and depth 32 with a managed
DTD-prohibiting preflight, then passed to `loadXML` as a Unicode string. These
harness checks are not evidence of native quota enforcement.

| Fixture | SHA-256 |
|---|---|
| order.xsd | `f53adf37c2fa6023cb37ff7a520fda7d204cccfaf64f2342c89fb79339c4cdd8` |
| valid.xml | `b13daf90892c6b17a6aa248ec1afe66c30fcbd49b69b7710b5ef14c15d944b20` |
| invalid-order.xml | `e4ece243c6f3178d661577db526f8876a5bcbbb15feb5dc2bf83968fec237450` |
| invalid-value.xml | `a9624afb5d0d35f15487cacc41461a068efff64f15aababdac01a2ef6b642716` |
| bad-schema.xsd | `739d6eb22cb5644569e8d273c636bb774933c68b5126a96df6295cf018f3bd5b` |

JSONL records include UTC stages, version-specific activation identity, loaded
loaded expected-basename DLL path/file/product version/hash (not proof that the activated COM object uses that module, nor binary authentication), defaults from an unloaded fresh DOM,
effective policy readbacks, load returns/parse-error HRESULT and positions,
expanded names and ordered child text, and before/after schema cache snapshots.
Required policy assignment/readback failure stops before `loadXML`; optional
default inspection failures are explicitly `unsupported`, not `unavailable`.
Missing DOM or schema-cache activation is `unavailable` (exit 3), never a fallback to another version.
3.0 only runs grammar controls and labels XSD/inline unsupported; 6.0 runs the
good-cache, valid, sequence-invalid, value-invalid, failed-add/compilation and
preserved-cache revalidation controls. Successful loads require zero parse-error codes; rejected loads require nonzero codes. Grammar and valid-instance controls verify expanded root/child names, literal text and exact child order. Every terminal aggregate reports qualification and exit code.

A false `loadXML` return is only an observed rejection, not a qualified schema-invalid result. COM exceptions are not schema-invalid evidence either. No independently verified sequence, datatype or unresolved-type HRESULT oracle is currently pinned: these negative observations are **inconclusive**, including an exception during bad-schema add/validation. No numeric oracle is inferred from an observed failure. Cache preservation and positive revalidation are separate controls and cannot qualify an unknown error. Thus a 6.0 run cannot currently qualify all implemented controls or exit zero. Exit 0 means the implemented controls were qualified (currently possible only for the 3.0 grammar subset), not compatibility certification. Exit 1 records failure, 2 rejects prerequisites/arguments, 3 reports unavailable activation/host, and 4 reports inconclusive observations after otherwise successful controls. Failure takes precedence over inconclusive. Inline,
System.Xml validation, managed-library comparisons and all other release rows
remain unimplemented/unrun; no old oracle is changed.

`python3 tools/MsxmlInterop/windows/check-source.py` checks literal-document pins
without SDK or COM; it fails if any shared fixture is absent or differs (fixtures arrive at integration). Compilation and actual native behavior still require the
coordinator's separate gates and fresh independent source review.

## Benign fixtures (fixed literal bytes)

`order.xsd` — XSD 1.0, no imports, includes, defaults or external resources:

```xml
<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
           targetNamespace="urn:stx:msxml:order"
           xmlns:o="urn:stx:msxml:order" elementFormDefault="qualified">
  <xs:element name="order">
    <xs:complexType>
      <xs:sequence>
        <xs:element name="code" type="xs:string"/>
        <xs:element name="quantity" type="xs:positiveInteger"/>
      </xs:sequence>
    </xs:complexType>
  </xs:element>
</xs:schema>
```

`valid.xml`:

```xml
<o:order xmlns:o="urn:stx:msxml:order"><o:code>A1</o:code><o:quantity>2</o:quantity></o:order>
```

`invalid-order.xml` — well-formed, wrong sequence:

```xml
<o:order xmlns:o="urn:stx:msxml:order"><o:quantity>2</o:quantity><o:code>A1</o:code></o:order>
```

`invalid-value.xml` — well-formed, wrong datatype value:

```xml
<o:order xmlns:o="urn:stx:msxml:order"><o:code>A1</o:code><o:quantity>0</o:quantity></o:order>
```

`bad-schema.xsd` — well-formed XML but unresolved schema type:

```xml
<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
           targetNamespace="urn:stx:msxml:bad">
  <xs:element name="bad" type="xs:NotARealType"/>
</xs:schema>
```

For an optional trusted inline probe, use a fresh `<probe>` wrapper containing
exactly `order.xsd`'s `xs:schema` element followed by `valid.xml`'s `o:order`.
This tests discovery/validation of the following subtree, not validity of the
undeclared wrapper. Repeat with `invalid-value.xml` as that subtree. No schema
location hints, external resolution or implied wrapper validity are permitted.

## Ordered future procedure and expected outcomes

Use fresh documents for each instance and a known cache snapshot. The managed observations above are separate from the native comparisons below, which remain unrun.
Expectations are hypotheses/oracles for comparison, never recorded passes.

1. **Grammar control:** parse the three instance documents with schema validation
   disabled. All are well-formed; record expanded root name and ordered child
   names/text. Reversed order remains reversed; no sorting or round-trip-only
   oracle. A serializer's binding outcome is separate from grammar acceptance.
2. **Compile/cache control:** add `order.xsd` under `urn:stx:msxml:order` and
   explicitly complete schema validation/compilation before instances. Expect
   success on XSD-capable comparators; 3.0 is unsupported for this row, not a
   failing XSD implementation. Record all namespace/cache entries.
3. **Valid:** validate `valid.xml`. Expect schema-valid, ordered values `A1`, `2`.
   Compare System.Xml's validation result and the managed library's typed values
   using an explicitly defined equivalent object contract; do not call binding
   success schema validity.
4. **Sequence-invalid:** validate `invalid-order.xml`. Expect XSD sequence error,
   despite grammar success. Keep managed-library binding acceptance/rejection as
   its own observation; do not change binding policy to copy the comparator.
5. **Value-invalid:** validate `invalid-value.xml`. Expect positiveInteger error.
   An integer CLR member accepting zero is not equivalent XSD validation.
6. **Failed-schema:** snapshot the good cache, attempt to add `bad-schema.xsd`
   under `urn:stx:msxml:bad`, force compilation/validation, and capture the failure
   stage. Expect unresolved-type rejection. With 6.0 validated atomic additions,
   expect no new bad entry and the original good entry unchanged. Revalidate
   `valid.xml` with a fresh document against the preserved good cache. Do not
   assume .NET schema-set mutation is atomic: record its state, then use a fresh
   known-good set for its control. Failed schema preparation must never be
   reported as a valid instance or silently retried without validation.
7. **Inline opt-in (separate row):** compare the trusted wrapper/subtree pairs
   with inline off and on, using fresh empty caches. Off must not discover the
   embedded schema; on should distinguish the valid and invalid following
   subtrees on a supporting engine. Record undeclared-wrapper diagnostics
   separately. This is not a blanket promise about inline cache persistence;
   3.0 is unsupported, Office 5.0 documentation-only, 6.0 opt-in unrun.

For each case retain fixture bytes/hash, order, start/end UTC, settings/readbacks,
cache state before/after, return values, HRESULT/exception, parse-error fields,
validation events and failure stage. Preserve raw diagnostics privately; report
bounded redacted summaries. Distinguish unavailable, unsupported, harness-limit,
grammar error, schema-compilation error, schema-invalid and binding error.
Record differences against edition/profile clauses before proposing changes.
Never reproduce implementation bugs, weaken secure defaults, infer Fifth Edition
or XSD 1.1 support, or advertise compatibility without matching actual evidence.
