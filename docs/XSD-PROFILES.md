# XSD suite provenance and bounded semantic controls (#152)

> **Current Status Note:** This document records historical P2/P3 W3C `xsdtests` provenance and `System.Xml.Schema` synthetic semantic controls. For shipping streaming schema validation, use the dedicated companion package **[`System.Text.Xml.Schema`](../src/System.Text.Xml.Schema/README.md)** (added in P19), which provides bounded-memory, NativeAOT-compatible **W3C XSD 1.0** schema compilation and streaming validation over `Utf8XmlReader` (**XSD 1.0 only; no XSD 1.1 support**). Core `XmlSchemaProjection.Export` remains scoped to flat single-namespace write contracts.

This is source provenance, not executed conformance evidence. Machine-readable
URLs, raw byte counts, SHA-256 digests, original test identifiers and selection
metadata are in [schema-suite-provenance.json](../tools/XmlConformance/schema-suite-provenance.json).
No fixtures are vendored or modified. No SDK, build or tests were run.

## Three profiles, not three independent suites

| Profile | Historical anchor | Boundary |
|---|---|---|
| XSD 1.0 First Edition (2001) | Official 16 January 2002 collection | Historical evidence; current tests require edition/errata adjudication. |
| XSD 1.0 Second Edition (2004) | Official 20 June 2007 archive | Historical evidence; current tests require version/status adjudication. |
| XSD 1.1 (2012) | Combined current W3C Git suite | Source-only research profile. System.Xml does not implement XSD 1.1; no .NET XSD 1.1 support is claimed. |

All current selections refer to **one combined repository**,
`https://github.com/w3c/xsdtests`, pinned at
`7bc3365c652a322f3d762021b3879eb92dae7e30`. Only selected files were acquired,
not a complete checkout or dependency closure. Its `suite.xml` still says
`name="TS_2006" releaseDate="2007-06-15" schemaVersion="W3C XML Schema 1.0 2nd edition"`;
this is not the date or edition of every test in the current Git tree.
It explicitly includes later Saxonica, IBM and Oracle XSD 1.1 contributions.
`common/xsts.xsd` is pinned explicitly. The suite's old
`nistMeta/AnnotatedTSSchema.xsd` location returned HTTP 404 at this commit;
no automatic schema-location fallback or validation is implied.

Historical collections overlap: the 2007 suite describes NIST's 2004 contribution
as unchanged, Sun's as updated and extended, and Microsoft's as superseding and
significantly extending its 2004 contribution. The current suite retains historical
contributions and adds later ones. These statements do not prove byte identity
between all 2002/2007/current fixtures. Do not sum corpus sizes across releases
or use profile rows to claim independent edition-specific suites.

## Acquired official archives

URLs are under `https://www.w3.org/XML/2004/xml-schema-test-suite/`:

| Release / relative URL | Original bytes | SHA-256 |
|---|---:|---|
| `xmlschema2002-01-16/xsts-2002-01-16.tar.gz` | 6894439 | `55e5c08db29946a91ea8e70e8f2418d3fd30d8b6777941dfba7f54726ffd9914` |
| `xmlschema2006-11-06/xsts-2007-06-20.tar.gz` | 4367182 | `902176b25e4111cf96b08663107521a4992e8ea67aad6b815592a6a5b4b9ea06` |

The 2002 report says **“This version: 16 January 2002”** and is titled
“XML Schema Test Collection and Results Summary -- 16 January 2002”.
The 2007 archive's suite releaseDate is **2007-06-15**, distinct from its
**2007-06-20** distribution filename. Preserve both, rather than normalizing dates.

The 2002 report's exact license paragraph is:

> This document and the test materials and results it points to are copyright the World Wide Web Consortium and the contributors thereof, respectively. They are hereby made available for public use under the W3C Document Licence.

Its license link is `http://www.w3.org/Consortium/Legal/copyright-documents-19990405`.
The selected NIST description additionally says:

> This test suite was produced by the National Institute of Standards and Technology, an agency of the United States government, and as such is not subject to copyright within the United States of America.

The 2007 suite says:

> The entire contents of this directory and all its sub-directories are © copyright World Wide Web Consortium 2006, 2007, and are made available under the terms of the W3C DOCUMENT NOTICE AND LICENSE, available online at http://www.w3.org/Consortium/Legal/copyright-documents-19990405.html.

The current `00COPYRIGHT` preserves the wording **“Copyright (C) World Wide Web
Consortium 2006, 2007”**, **“W3C DOCUMENT NOTICE AND LICENSE”** and that same
`.html` URL. The manifest retains its complete text. These are recorded notices,
not a new license grant or approval to redistribute contributor material.

## Representative original tests

Each row below represents the original schema test plus its positive and negative
instance tests; metadata paths scope identifiers (names alone are not unique).
Full resolved fixture paths and raw hashes are in the manifest.

| Metadata / group | schemaTest (valid) | instanceTest (valid) | instanceTest (invalid) |
|---|---|---|---|
| `sunMeta/ElemDecl.testSet` / `abstract00101m` | `abstract00101m` | `abstract00101m1_p` | `abstract00101m1_n` |
| `saxonMeta/Assert.testSet` / `assert001` | `assert001.xsd` | `assert001.v1.xml` | `assert001.n1.xml` |

Sun fixtures live in `sunData/ElemDecl/abstract/abstract00101m/`; all three
metadata entries say `current status="accepted" date="2005-06-21"`.
No explicit version attribute occurs on that testSet/group; absence must not be
silently converted into universal edition applicability. Saxonica fixtures live
in `saxonData/Assert/`; its testSet and group explicitly select `version="1.1"`.
The manifest retains each original `expected` and `current` attribute set.
These are two positive/negative instance pairs, not observed backend outcomes.

## Acquisition and retained limits

Evidence: `/var/tmp/stx-p3-xsd-acquisition01`. `acquire.py` and `finalize.py`
record acquisition/selection; `pre-read-*.json` captures original archive digests
before tar members are opened. `members-*.json` inventories archive names/types
without extraction. `historical-wording.json` retains complete selected historical
release/license text and member hashes. `final-artifacts.json` retains selected
current source and archive pins. Original archive and selected source bytes remain
outside the repository. No upstream code was executed.

HTTPS-only downloads and redirects were bounded to 90 seconds / 32 MiB per
historical archive, 40 seconds / 8 MiB per current metadata request, and 40 seconds /
1 MiB per selected fixture. Archive inspection checked fewer than 100,000 members;
only selected regular members below 1 MiB were read into memory. No archive
paths were used as filesystem extraction destinations. Raw SHA-256 pins are local
observations after HTTPS acquisition, not independently signed release digests.

The recursive GitHub tree request exceeded its 8 MiB bound (curl exit 63);
its partial `tree.json` is retained but excluded from pins. A bounded nonrecursive
root listing succeeded. The obsolete metadata schema request failed (curl exit 22).
These failures are not hidden or counted as successful artifacts. Selection is
not full dependency resolution, XML-schema validation, execution, certification,
complete corpus coverage, or readiness approval. Independent review and any later
execution gate remain coordinator-owned.


## Selected Second Edition adjudication

The official 2007 archive (SHA-256 `902176b25e4111cf96b08663107521a4992e8ea67aad6b815592a6a5b4b9ea06`)
was hash-checked before reading its regular members in memory. Its
`msMeta/Additional_w3c.xml` and `sunMeta/ElemDecl.testSet` selected forms
have identical test names, kinds, document references, expected attributes and
current status/date attributes to the pinned current forms. This is selected-form
identity, not whole-metadata byte identity: historic MS metadata SHA-256 is
`a81ad6a5813aa30ce1576c46801255f98ff863da700cf8c41b698ec064846b70`;
historic SUN is `ea938998b322aaea3ad073fa6b15c3448c59439a199a75eba6c40cd3ad0e140b`.
All six selected schema/instance files are byte-identical between that archive
and the acquired current pin. This establishes bounded Second Edition source
applicability, not observed backend behavior or applicability of other cases.

- MS `addA003/schemaTest/addA003`: accepted 2006-07-16, expected invalid.
  Actual bytes contain invalid NCName `name='foo test'`, invalid QName
  `ref='foo test'`, and unresolved `type='myType'`. This is a schema-invalid
  witness with multiple faults, not an isolated unresolved-type or instance witness.
- MS `addA005/schemaTest/addA005` and `instanceTest/addA005.v`:
  accepted 2006-07-16, both expected valid. The schema uses an abstract
  substitution-group head, complex-content restriction (maximum x occurrences
  reduced from ten to two, optional y removed), and a member with the derived
  type. The instance selects that member with two unqualified x children.
  These are XSD 1.0 constructs, not 1.1 assertions; its schemaLocation is only
  a hint and is not fetched by this runner.
- SUN `abstract00101m/schemaTest/abstract00101m`: accepted 2005-06-21,
  expected valid. An abstract Head and same-type Member1 substitution group
  use a sequence of qualified Ear/Eye children. Instance
  `abstract00101m1_p` is expected valid (Member1); `abstract00101m1_n`
  is expected invalid (direct abstract Head use). Both retain that accepted date.

No include/import/redefine or XSD 1.1 feature appears in these schemas. Unqualified
expected records are admitted here because of the historic Second Edition evidence,
not because missing version/edition attributes imply universal applicability.
First Edition, XSD 1.1, other groups and other edition-sensitive expectations
remain unsupported/unadjudicated.

Fresh evidence: `/var/tmp/stx-p3-xsd-ms01/acquire.py`, `receipts.json`,
`historical-comparison.json`, `finalize.py`, and `source-checks.json`.
The embedded provenance retains four MS URL/size/hash receipts and the selected
historic/current comparisons, without fixture bytes. Each raw HTTPS request was
limited to 1 MiB, 40 seconds (10-second connect timeout), with exclusive fixture
outputs; all four curl exits were zero. No old evidence was written. A finalize
script syntax error was corrected before its successful source comparison; no
SDK, tests or fixture execution occurred. Fresh independent review and authorized
execution remain outstanding.

## Independent synthetic XSD 1.0 semantic controls (next tranche)

`tests/System.Text.Xml.Tests/XsdSemanticControlsTests.cs` adds independent,
hand-written normative controls, **NOT original W3C cases**, copied suite
fixtures, or additional historical edition adjudications. This tranche starts
from `92285080fb31050a258fa4915aabeeff9203c93e` and is separate from frozen
PR #161. The existing provenance records and original-case oracles are unchanged.

Normative basis is W3C XML Schema 1.0 **Second Edition** (28 October 2004):
[Part 1: Structures](https://www.w3.org/TR/2004/REC-xmlschema-1-20041028/)
and [Part 2: Datatypes](https://www.w3.org/TR/2004/REC-xmlschema-2-20041028/).
These links identify rules, not acquired fixture provenance or observed results.

| Synthetic control | Normative rule | Bounded expected observations |
|---|---|---|
| Decimal restriction | Part 2 sections 4.3.7 `maxInclusive`, 4.3.9 `minInclusive`, 4.3.12 `fractionDigits` | Both inclusive endpoints and an interior value pass; just-outside endpoints and excess fractional precision fail. |
| Qualified key/keyref | Part 1 section 3.11, Identity-constraint Satisfied | Schema-bound XPath prefixes select namespace-qualified elements and attributes even with a different instance prefix. Integer `01` and `1` refer to the same key value; dangling references and duplicate typed keys fail. Identity processing is explicitly enabled. |
| Typed default/fixed attributes | Part 1 section 3.2, Attribute Locally Valid and Schema Information Set Contributions; Part 2 section 3.3.17 `int` | For omitted attributes declared as `007`/`009`, the .NET validating reader exposed `7`/`9` and marked both as defaulted. Explicit `008` and value-equal `+009` retained their spelling; fixed `10` failed. The controls separately check reader text, schema type and declaration, default flags, and `ReadContentAsObject()` integer values. Reader spelling is an implementation observation, not an XSD lexical requirement. |
| Preloaded namespace import | Part 1 section 4.2.3, References to schema components across namespaces | The importing schema's unresolved referenced type throws during schema compilation. Explicitly preloading the dependency into the in-memory set allows compilation, then zero passes and negative one fails instance validation. An import alone need not be erroneous; the unresolved type reference is the failure here. |

All schemas and instances are bounded in-memory strings. Both schema and instance
readers prohibit DTDs, set `XmlResolver = null`, and cap document characters;
the schema set also has a null resolver. The import has no `schemaLocation`.
Instance flags explicitly enable identity constraints and warning reporting, not
inline-schema or schema-location processing. No URI retrieval, filesystem schema
lookup, external fetch, resolver fallback or network access is required or enabled.

Compilation is a separate prerequisite: valid schemas must reach `IsCompiled`;
compilation errors throw without an instance-validation event handler. Instance
controls consume the reader to EOF, require no events for success, and require
an error (not merely a warning) for failure. Typed observations use the actual
validating reader with fatal validation errors left throwing. This does not test
serializer projection, and does not repeat its generic structure/type checks.

Status: source-authored controls only; no SDK, test or build execution in this
tranche. Fresh independent review and coordinator-authorized execution remain
required. No XSD 1.1 support, exhaustive XSD 1.0 conformance, W3C certification,
original-suite pass count, First Edition applicability, serializer parity or
replacement-backend readiness is established.
