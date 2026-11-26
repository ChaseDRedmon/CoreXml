# Finite experimental XML 1.1 simple-attribute profile

## Contract and limits

`CandidateXmlReader(..., xml11: true, xml11ElementDeclarations: true,
xml11SimpleAttributes: true, allowDtd: false)` opts into simple internal
ATTLIST declarations alongside the existing ANY/EMPTY element profile.
The attribute flag requires both XML 1.1 and the element-declaration flag,
and forbids `allowDtd: true`. Invalid combinations must throw before reading
either Stream or TextReader. The element-only profile still excludes ATTLIST;
ordinary XML 1.1 still prohibits DTD processing.

The finite admitted attribute types are CDATA, ID, IDREF, IDREFS, NMTOKEN and NMTOKENS, with
#IMPLIED, #REQUIRED, literal defaults and #FIXED defaults. This is normalization
and default application, **not validation**. Missing #REQUIRED, a supplied value
unequal to #FIXED, duplicate declarations (first binding wins), and content
contrary to EMPTY are not well-formedness failures. Referenced whitespace can
therefore produce a value that would fail a tokenized-type validity constraint
without failing this nonvalidating reader.

ID/IDREF/IDREFS/NMTOKEN use the existing non-CDATA space-only collapse for
explicit values, literal defaults and #FIXED defaults. No name/token lexical
validity, single-token cardinality, ID uniqueness or IDREF lookup is enforced;
ID defaults are not rejected as validity violations. Referenced non-space
whitespace remains unchanged. Constructor defaults and profile prerequisites
are unchanged; unknown types remain fail-closed policy exclusions.

ENTITY/ENTITIES, enumerations and NOTATION attribute types remain policy exclusions. General/parameter entity declarations, PE references
and notation declarations remain excluded. Predefined and numeric references
are admitted; undeclared general entity references fail rather than being
silently retained. The profile does not authorize external resources, general
DTD processing, grouped element models, a replacement shipping backend,
serializer support, XML certification or whole-edition parity.

## Original input and OUTPUT pins

Archive inspected: `/var/tmp/stx-p3-corpuszip01/original.zip`, SHA256
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
Archive prefix: `xmlconf/eduni/xml-1.1/`; checkout prefix: `eduni/xml-1.1/`.
Pins below were derived directly from the archive, not from candidate output.

| File | Bytes | SHA256 |
|---|---:|---|
| 031.xml | 259 | `8be8a6603f71246873711fb6799c533ad4ddfec47b24c7cf7c416c08df598dd9` |
| 033.xml | 241 | `5192f159b5dd2866b29e2769c58ca32af6b5baee7f9840a8a6de772b3f38eeec` |
| out/031.xml | 46 | `3a3ef2ac0a4829bfb1eb3233247f5cf9e36b501d99e4ddb9c895d1a1d1ed66e1` |
| out/033.xml | 46 | `3a3ef2ac0a4829bfb1eb3233247f5cf9e36b501d99e4ddb9c895d1a1d1ed66e1` |
| xml11.xml | 13748 | `b37e310e974b07b0084215932dfe591b969035da84787af122a9877a85923d96` |

The catalog independently identifies rmt-031 and rmt-033 as TYPE=valid,
VERSION=1.1, RECOMMENDATION=XML1.1, without EDITION, and names the corresponding
OUTPUT files. Both physical input declarations say version 1.1. Original 031
uses ISO-8859-1 with literal NEL; original 033 uses UTF-8 with literal LS.
Both declare `foo` ANY and `bar` NMTOKENS #IMPLIED.

Both original OUTPUT files contain exactly
`<?xml version="1.1"?><foo bar="abc def"></foo>`.
The test authenticates these bytes separately, then asserts the candidate's
observed attribute value is `abc def`. It does **not** serialize candidate
output or compare canonical documents, and does not claim canonical equality
or validation from this value observation. System.Xml is not an XML 1.1 oracle.

## Test witnesses and evidence disposition

`CandidateXml11TokenizedNameTests` checks normalization for ID, IDREF, IDREFS and NMTOKEN without enforcing validity. ENTITY/ENTITIES, enumeration and NOTATION denial tests remain. Of the two newly accepted IBM originals, `ibm05v04` has declarations but no instance attributes: its apparent assignments are character data. `ibm07v01` has 38 actual NMTOKEN attributes. Only these two outcomes changed across the four simple-attribute matrix configurations; no status changed in the other four.

Matrix reports retain the existing `ProcessingAxes.Dtd` label and
`DecodedPolicy.Xml11SimpleAttributes=true`, adding
`DecodedPolicy.Xml11TokenizedNames=true` only when simple attributes are selected.
Older reports without the new field describe the narrower historical profile;
they are not evidence for named-token support. Unselected reports are unchanged.

`tests/System.Text.Xml.Tests/CandidateXml11SimpleAttributeTests.cs` uses the
existing CorpusFact / `STX_XML5_CORPUS_ROOT` convention. Configure an absolute
original checkout `xmlconf` directory containing `eduni`. Missing configuration
skips the corpus Fact only; configured missing/mismatched inputs or outputs
fail without fallback. The runtime test pins checkout files against the
archive-derived lengths/digests; it does not open the archive at runtime.

For both originals it requires DocumentType/model publication, the root,
explicit nondefault `bar="abc def"`, and EOF on untouched-byte real Streams
and independently Latin-1/strict-UTF-8 decoded TextReaders, with buffers 1 and
7. No version rewriting, DTD stripping or Stream transcoding is permitted.
TextReader checks are not byte-decoder evidence.

Synthetic tests cover both source kinds and buffers 1 and 7 for literal
whitespace, NEL/LS, CR+NEL versus CR+LS, numeric-reference preservation and
space-only tokenized collapse in instance values, defaults and #FIXED.
CDATA retains repeated spaces; all admitted tokenized types trim and collapse spaces,
not referenced tab/LF/CR/NEL/LS. Numeric restricted-character references and
predefined references remain distinguishable from forbidden literal controls.
Explicit attributes precede defaults in declaration order, with IsDefault
checked and explicit values taking precedence. Defaulted namespace declarations
must establish the in-scope default/prefix mappings and resolve prefixed
attributes; unprefixed attributes remain in no namespace. Defaulted xml:lang
and xml:space must affect reader context, inherit into descendants, and restore
with namespace scope after child exit (including an empty descendant). End
elements retain their own context. A defaulted attribute colliding with an
explicit attribute by expanded name must fail before publishing the element.
These checks use both source kinds and buffers 1 and 7.

Unused invalid defaults and denied declarations must fail before any
DocumentType publication and with `Dtd` null. General references denied by the
finite default-value profile guard expect `UnsupportedDtdProfile`, not a
claim of malformed XML. A general reference in an explicit attribute likewise reports `UnsupportedDtdProfile`, but after publication of the admitted DTD.
Bad constructor combinations check zero reads on both source kinds.

These checks describe the experimental nonvalidating profile, not general XML 1.1 validity or canonical-output certification.
