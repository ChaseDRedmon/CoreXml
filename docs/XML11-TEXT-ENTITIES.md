# Bounded XML 1.1 internal text entities (source-only candidate)

`xml11TextEntities:true` is an internal experimental reader selection. It requires
`xml11:true`, `xml11ElementDeclarations:true`, and `allowDtd:false` on both
constructors. Disallowed combinations must throw before reading borrowed sources.
It does not enable full DTD parsing, validation, external resolution, a replacement
backend, XML certification, or serializer XML 1.1 support.

The bounded extension admits internal general entities containing safe text and
numeric character references. Parameter entities, external declarations, markup
replacement text and nested general references remain outside this profile.
Inadmissible declarations must fail before publishing `DocumentType` or `Dtd`,
including when a safe declaration has already been parsed. Syntax failures are
not validity failures; a profile rejection is not a claim that XML is malformed.

## Original corpus evidence

Source: `/var/tmp/stx-p3-corpuszip01/original.zip`, SHA-256
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
Inputs are original `xmlconf/eduni/xml-1.1/NNN.xml` members, **not** `out/`
canonicalized outputs. The archive's `xmlconf/eduni/xml-1.1/xml11.xml`
classifies 035/051 as valid and 037/053 as invalid (not not-well-formed).
The new corpus test pins each original length and SHA-256 before parsing.

| ID | Bytes | SHA-256 | Observed context / expected reader value | Additional selection |
|---|---:|---|---|---|
| rmt-035 | 376 | `bc35339f2c81ef9c9719a99bde53d2d8a21b833570936b7e57a6e62d0fe838d7` | `foo/@bar`: `abc def` | `xml11SimpleAttributes:true` |
| rmt-037 | 442 | `d887c03f6a728f7d44b5666809251353d9c69cf9782d333a93241d4c82d4308b` | `foo/@bar`: `abc\u0085def` | `xml11SimpleAttributes:true` |
| rmt-051 | 333 | `5c00deed8d4bad65ac02dbf30b71b94f14cd888fbb76b6e02b1f10f24e33aa15` | `foo` content: `\r` | `xml11ContentModels:true` |
| rmt-053 | 405 | `c71c1f42216ba60644721c728ec3ac67df3dbc98ea0975606bc427395227a323` | `foo` content: `abc\u0085def` | `xml11ContentModels:true` |

All four declare ISO-8859-1. Stream routes receive the original bytes; TextReader
routes receive their Latin-1 decoding. Neither route rewrites declarations or
replacement text. Only document-element content is collected: prolog and trailing
whitespace cannot contaminate the content oracle. All four must reach EOF in this
nonvalidating profile. In particular 037 and 053 must not become syntax failures
just because their declared NMTOKENS/content validity constraints are unsatisfied.

## Origin and normalization

Physical CR, NEL and CR/NEL normalize to LF before entity-value grammar processing.
Numeric references in entity values instead retain CR and NEL in replacement text.
Expansion in element content preserves those referenced characters. Expansion in
attribute values maps replacement CR to space but preserves NEL; NMTOKENS also
performs its normal space folding. A direct attribute `&#13;` remains CR, unlike
CR obtained by expanding an entity. Numeric quote references become data and must
not terminate the surrounding attribute literal. Tests check both quote kinds.

Text entities do not implicitly select ATTLIST or grouped content-model syntax.
The tests separately require those selections, and preserve the old rejection
when text entities are disabled. Malformed numeric references have syntax-error
assertions separate from the corpus validity cases.

## RestrictedChar correction (2026-11-26, source only)

The final XML 1.1 Second Edition REC (16 August 2006), §§2.1, 4.3.2
and 4.5, distinguishes the physical `document`/`extParsedEnt` restrictions
from internal replacement text matching `content`. Numeric references in admitted
internal general text entities may therefore produce RestrictedChar in content
and explicit attributes. Literal controls in physical input or entity values
remain malformed. No new option or policy label is introduced.

The subset reader proves numeric origin by rejecting literal restricted controls
before admitting each definition. Expansion stamps only that exact definition's
frame, bound to the admitting subset reader/input; record copies and ordinary
manual pushes receive no proof. The permission ends when the frame is popped.
Nested/named, markup, PE/external restrictions and all quotas remain unchanged.
The old `&#1;` profile-negative row is migrated to a positive oracle containing
actual U+0001; historical gate evidence is retained, not relabeled as passing.
New literal-control and unchecked-frame checks are uncompiled and unexecuted.

## Checks and execution boundary

`tests/System.Text.Xml.Tests/CandidateXml11TextEntityTests.cs` adds bounded checks
for the four originals, plain text, origin-dependent CR/NEL, quote handling,
pre-read flag rejection, pre-publication declaration rejection, independent
selection, exact document/expansion quota boundaries and borrowed-source lifetime.
Both Stream and TextReader routes are covered, primarily with buffers 1 and 7.
Quota inputs are fixed small literals, not generated stress cases.

Archive bytes, hashes and corpus classifications were inspected with Python's
standard-library ZIP reader. No SDK, compiler, test or build was run in this
source-authorship task. The original source-authorship epoch preceded integration of the constructor
flag; this correction is authored against the integrated production source. They are uncompiled and unexecuted, not passing evidence.

After production integration and fresh source review, the coordinator must run
the focused tests with `STX_XML5_CORPUS_ROOT` pointing at the original extracted
`xmlconf` tree (so `eduni/xml-1.1/035.xml` resolves), reconcile the four original
pins and actual values, then schedule regression and the separate build under
the repository verification policy. Existing corpus oracles are unchanged.
No publication or readiness approval is implied.
