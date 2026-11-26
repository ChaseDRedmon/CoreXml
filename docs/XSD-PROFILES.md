# XSD suite provenance (#152)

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
