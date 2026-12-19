# Finite experimental XML 1.1 content-model refinement

> **Current Status Note:** The sections below preserve the historical experimental `CandidateXmlReader` XML 1.1 content-model provenance. Shipping `System.Text.Xml` now supports **XML 1.1 and Namespaces 1.1 (`XmlVersion.Xml11`)** across `Utf8XmlReader`, `Utf8XmlWriter`, `Utf8XmlStreamWriter`, `Dom.XmlDocument`, and `XmlSerializer` (see [FEATURE-GUIDE.md](FEATURE-GUIDE.md#engines-and-editions) and [CONFORMANCE.md](CONFORMANCE.md)).

`CandidateXmlReader(..., xml11: true, xml11ElementDeclarations: true,
xml11ContentModels: true, allowDtd: false)` admits internal grouped children
and mixed ELEMENT declarations. The new internal flag defaults to false and
requires both XML 1.1 flags and `!allowDtd`, before either source is read.
It is independent of `xml11SimpleAttributes`: either refinement can be selected
alone or both together. Existing default and element-only profiles are unchanged.

The grammar includes nested sequence/choice groups, single particles, and
`?`, `*`, `+` occurrences on particles/groups; mixed content includes
`(#PCDATA)`, `(#PCDATA)*`, and `(#PCDATA|name|name)*`. Separators cannot mix
within one group; named mixed content requires `*`. Declaration models retain
normalized grammar tokens and distinguish `DtdContentKind.Children` and `Mixed`.
Depth counts open groups, including the outer group: depth 2 admits `((a))`
and rejects `(((a)))` with `ContentModelNestingLimit`, not a syntax verdict.
Malformed complete models fail with `MalformedSubset`. Failure before the
complete subset publishes neither DocumentType nor a partial `Dtd`.

This is nonvalidating declaration parsing: instance text and unexpected child
nodes remain observable, not checked against the model. Determinism, duplicate
names/declarations, and instance validity are not certification. General and
parameter entities, PE references, notation declarations and external resources
remain excluded; ATTLIST still requires the separate simple-attribute flag.
No resolver, shipping-backend replacement, serializer XML 1.1 support, whole
DTD support, canonical output equality or complete-edition claim is implied.

## Original-input witnesses

Pins independently read from the pinned W3C `original.zip` archive (`corpus/w3c-20130923/original.zip`,
SHA256 `f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`),
under `xmlconf/eduni/xml-1.1/`:

| Input | Bytes | SHA256 |
|---|---:|---|
| 047.xml | 222 | `9e6886b86a851e27f15585c89c2d9b7f8f4930e2d63e37c1d83c0883e812669c` |
| 049.xml | 205 | `3fa42937929757eb49e04642b857f194bf204d232ac94ad0f4f2990ffacbca97` |

Both physically declare XML 1.1 and declare `foo (foo*)`. Original 047 uses
ISO-8859-1 and literal NEL; 049 uses UTF-8 and literal LS. The document-element
text is exactly LF after normalization. Prolog and trailing document whitespace
are not included in this assertion (049 has two trailing LF bytes).
Tests assert Children kind and `(foo*)` model, root name, text and EOF using
untouched-byte Streams and independently decoded TextReaders, buffers 1 and 7.
TextReader results are not byte-decoder evidence. CorpusFact uses the existing
absolute `STX_XML5_CORPUS_ROOT` checkout convention; missing configuration skips
only that fact, while configured missing or changed inputs fail without fallback.

Original 051/053 also declare a general entity and remain policy-excluded,
even with both refinements. Original 046/048 physically declare XML 1.0 and
cannot become XML 1.1 passes merely because their catalog metadata is shared.
No inputs are rewritten or stripped.

## Separate report verification

Preserve separate immutable report paths for all eight attribute/model/text-entity
selections. `Xml11MatrixAuditTests` verifies the current producer reports in-process.
To verify a genuine archived cohort without replaying its XML, supply the absolute
directory containing the eight reports named `xml11-0.json` through `xml11-7.json`
(mask bits 1=attributes, 2=models, 4=text entities):

```sh
STX_XML_TEST_XML11_REPORT_ROOT=/approved/xml11-reports \
  dotnet test tests/System.Text.Xml.Tests/System.Text.Xml.Tests.csproj \
  --filter FullyQualifiedName~Xml11AuditContractTests
```

This replaces the former arbitrary-report Python launcher syntax, not CLI API
compatibility. The archived lane authenticates the same private original archive,
checks the report's own routing generation and emits an audit summary with raw
report identities. It does not execute the historical parser or compare its PE
metadata with current component files.

The verifier requires `DecodedPolicy.Xml11ContentModels=true` only when
selected. The Dtd axis is `element-content-model-declarations` or
`element-content-models-and-simple-attribute-declarations` when combined.
047/049 must be pass with their fixed hashes when selected, policy-excluded
with the same hashes otherwise; inventory-only rows remain unexecuted.
Existing 16 original pins and simple-attribute controls are retained.
`Xml11AuditContractTests` preserves the six former metadata methods and synthetic
self-test controls, including the exact lexical declaration samples. These
metadata samples never enter an XML parser.

The current corpus suite now exercises all eight independent attribute/model/
text-entity selections through `Xml11MatrixAuditTests`. The C# report audit binds
all original catalog identities and selected snapshot members, the 32 explicit
source/refinement controls in `rules/xml11-original-pins.json`, exact optional
policy fields and actual observation dispositions. Historical outcome signatures
are separate regression evidence, not normative source expectations. The Python
verifier, its selftests and its now-unneeded live-table drift guard were retired
after independent actual and archived report parity.
These finite decoded-reader observations do not establish a shipping XML 1.1
profile, full conformance or historical execution authentication.
