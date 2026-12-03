# Bounded processor-obligation evidence, 453d668

Issue #4. This ledger identifies **retained positive execution**, not a new
qualification or a complete validating/nonvalidating processor assessment. Both
witnesses identify revision `453d668a43e9bfb4a02110a83d2447814c0f5a92`, tree
`a1498a2635d936215a5e8fe79a15875e2cb94354`, .NET 10.0.8 and Core SHA-256
`8d38404d2b5bc245ad2f69742f6b386f668d1f4788cf6db104670c5e46464578`.
The Core digest concerns package-entry and on-disk assembly bytes, not loaded
images. Dated Fourth and Fifth recommendations are identified in
[registry.json](registry.json). Section numbers and fragment names below refer
to those recommendations independently.

## Retained evidence identities

The two evidence roots are `closure/evidence01` and `encoding/evidence01`
under `/var/tmp/stx-final-processor-requalification01`. Each seal lists 71
files. The historical qualification verified the original executions; this
ledger uses their pinned report and receipt metadata, not new executions.

| Root | File | SHA-256 |
| --- | --- | --- |
| closure | `observations.json` | `e1045a806775967e52fcb6c296e290ff3a087551b9b6adedc409af8329eeb2b4` |
| closure | `receipt.json` | `561c18adb089c1f511a7149e2654de6f50a387b3dfc133174188b829449cffdd` |
| closure | `evidence-sha256.txt` | `3938d7597cc8f24c9563b0ccebdd33249be68d97477f05c0cd6af008a4fef920` |
| encoding | `observations.json` | `1a7ba322b2192e3f651e4f265f31ff72f954eab39e778e5a0cd5106740678f6a` |
| encoding | `receipt.json` | `3afba4386a805517890dbabff3508eb159e1cf5c9cf2861ceef1f8a1195c6d3e` |
| encoding | `evidence-sha256.txt` | `234ce0801fee79d7f66cb2cdfe01cde662ffa452e0990318f0083724b9137251` |

| Witness | Fixture groups | Matched | Byte inputs | Decoded controls | Differences |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| closure | 7 | 120 | 90 | 30 | 0 |
| encoding | 9 | 72 | 56 | 16 | 0 |

SDK, restore, build and witness exit records are zero in both roots. The 192
matches are observations, not 192 independent processor-clause passes. The 46
TextReader controls receive no original-byte decoding credit. Sibling source
coverage and source receipts describe planned expectations; the report arrays
and execution receipts establish the observed counts. Offsets below are
zero-based, inclusive, within each root's `observations` array.

## Closure witness

`stx-processor-positive-v1`: both editions, synchronous `Read`, cap one,
UTF8/UTF16LE/UTF16BE/TextReader; 56 ordinary reader, 56 event reader and eight
ordinary subtree observations. Each ordinary/event fixture covers both editions
and all four transports; the subtree route is additional for `language` only.
The rows record matched literal observations through EOF, including borrowed input
ownership, not exhaustive coverage of all possible values or contexts.

| Fixture ID | Offsets | Bounded relevance |
| --- | --- | --- |
| `language` | 0–23 | §2.12 `#sec-lang-tag`: default, inheritance, empty reset, local override and restoration; includes ordinary subtree |
| `no-language` | 24–39 | §2.12 `#sec-lang-tag`: empty-language control |
| `characters` | 40–55 | §2.2 `#charsets`: representative legal literal characters, not exhaustive range coverage |
| `notation` | 56–71 | §4.7 `#Notations`: notation-only application metadata, definition/value references, not unparsed-entity use |
| `predefined` | 72–87 | §4.6 `#sec-predefined-ent`: declared predefined references |
| `predefined-undeclared` | 88–103 | §4.6 `#sec-predefined-ent`: declaration-free predefined references |
| `included-quote` | 104–119 | §4.4.5 `#inliteral`: included-in-literal behavior |

The last fragment corrects the historical source coverage citation
`#included-in-literal`; the sealed source and report are unchanged.

## Encoding witness

`stx-encoding-processor-positive-v1`: each fixture group has eight observations,
both editions × ordinary (`cap=null`) or one-unit reads × `Read` or recorded
`ReadAsync; sync priming only`. Async evidence is post-priming reading, not
an awaited factory claim. The byte rows use `Stream`; decoded controls use
`TextReader`. Each row is a finite literal contract match, not an exhaustive
encoding, normalization or processor classification.

| Fixture ID | Offsets | Carrier / encoding observation |
| --- | --- | --- |
| `utf8-unmarked` | 0–3, 36–39 | UTF-8, no BOM or declaration |
| `utf8-bom-mixed-declaration` | 4–7, 40–43 | UTF-8 BOM, mixed-case declaration |
| `utf16le-bom-declaration` | 8–11, 44–47 | UTF-16LE BOM, generic UTF-16 declaration |
| `utf16be-bom-declaration` | 12–15, 48–51 | UTF-16BE BOM, generic UTF-16 declaration |
| `utf16le-bom-unannotated` | 16–19, 52–55 | UTF-16LE BOM, no declaration |
| `utf16be-bom-unannotated` | 20–23, 56–59 | UTF-16BE BOM, no declaration |
| `decoded-body` | 24–27, 60–63 | decoded body, no byte credit |
| `dtd-utf8` | 28–31, 64–67 | UTF-8 internal-DTD processing, no BOM or declaration |
| `dtd-decoded` | 32–35, 68–71 | decoded internal-DTD control, no byte credit |

The six encoding-form groups supply 48 byte observations relevant to §4.3.3
(`#charencoding`). Those groups and `decoded-body` also give finite observations
of comments, processing instructions, whitespace and physical line-end
normalization (§§2.5, 2.6, 2.10, 2.11; `#sec-comments`, `#sec-pi`,
`#sec-white-space`, `#sec-line-ends`). The last two groups give finite tokenized
attribute default normalization and internal replacement/default processing
(§3.3.3 `#AVNormalize`, §5.1 `#proc-types`). Their 8 byte and 8 decoded
observations are not extra encoding-form alternatives. §5.1 relevance does
not certify a complete processor class.

## Boundaries and prior decisions

- `/var/tmp/stx-processor-closure01/decision.md`, SHA-256
  `1a308b22a06edc4158356278382f4189d1794703b9edcc455f78b5eb8f3ad942`:
  finite supported positive scope; full processor obligations remain open.
- `/var/tmp/stx-processor-obligations01/decision.md`, SHA-256
  `e7157cb1ad7f51b1b7c83c43292deded462af5a37321bc22614070072b9421c2`:
  historical notification and E13 disposition, not a current claim that all
  notifications are absent. Later delivery work has separate evidence.

Neither witness establishes fatal-error completeness, complete validating or
nonvalidating processor status, unread-PE continuation, external-resource
processing, comprehensive PE provenance, optional encodings, unparsed-entity
use notification, validating whitespace classification, general async-factory
support, trim/AOT qualification or loaded-image attestation. External-resource
denial is unchanged. Keep these witnesses separate from the named VC
[ledger](sealed-validity-453d668.json), the Fourth positive production index,
and existing independent delivery and deployment evidence. In particular,
successful processing is not a validity verdict. No runtime claim is transferred
to later source revisions or rebuilt assemblies by this document.
