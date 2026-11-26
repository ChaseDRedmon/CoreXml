# Finite experimental XML 1.1 element-declaration profile

## Acceptance contract

`CandidateXmlReader(..., xml11: true, xml11ElementDeclarations: true,
allowDtd: false)` admits only the bounded element-declaration profile. It is
nonvalidating: `<!ELEMENT r EMPTY>` does not prohibit text or undeclared children.
This is not general DTD support, XML certification, a shipping backend change,
or serializer support. Ordinary `xml11: true` retains `DtdProhibited`.
The new flag requires XML 1.1 and is incompatible with `allowDtd: true`;
invalid combinations must fail before reading either source kind.

All explicitly selected element-declaration profiles (including attribute, content-model
and text-entity combinations) also admit internal-subset comments and PIs, without a new
flag. They reuse the full shared comment/PI grammar: PITarget is NCName and cannot be
any casing of xml; literal restricted controls are rejected, physical EOLs normalized,
and reference spellings remain literal data. Subset comments are not document nodes.
Subset PIs are not document nodes either; only an explicitly installed internal
`InternalSubsetProcessingInstruction` callback captures them. A callback can observe a completed PI before a later subset error; discarding a failed DTD model does not undo callback effects. Existing document quotas and sticky failures apply. PE, conditional sections and external resources remain gated.
The DTD-free profile and existing matrix Dtd string labels are unchanged.
The decoded XML 1.1 matrix records this selection with `Xml11SubsetMisc: true`. Syntax acceptance of the IBM fixture with an unused entity does not demonstrate expansion of that entity.

`CandidateXml11ElementProfileTests` independently requires:

- Untouched original streams, plus independently Latin-1/strict UTF-8 decoded
  TextReader inputs, each at character buffer sizes 1 and 7.
- A published DocumentType/model and root element before the C1/DEL body failures.
  The shared character lexer reports `MalformedSubset` with “Invalid XML character.” in body text. This is neither a DTD policy exclusion nor a failure to parse the subset.
- Actual body values, not merely successful completion: NEL and LS become LF,
  CR+NEL becomes one LF, CR+LS becomes **two** LFs. Numeric references retain
  their referenced characters, including XML 1.1 restricted characters.
- ANY/EMPTY nonvalidation, borrowed sources after disposal, document quota,
  and ENTITY/ATTLIST/NOTATION/PE/group rejection before `Dtd` publication.
- Invalid flag combinations on both transport kinds with zero source reads.

The source test uses existing `CorpusFact` / `STX_XML5_CORPUS_ROOT` conventions:
set the variable to an absolute original checkout `corpus/w3c-20130923/xmlconf`
root (the directory containing `eduni`). Missing configuration skips only the
corpus Fact; malformed/mismatched configured inputs fail, without fallback.
No source rewriting, declaration changes, DTD stripping, or transcoding on the
Stream route is permitted. TextReader decoding is not stream-decoder evidence.

## Original-byte authentication

Inspected archive: `/var/tmp/stx-p3-corpuszip01/original.zip`, SHA256
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
Archive paths have prefix `xmlconf/eduni/xml-1.1/`; checkout paths have prefix
`eduni/xml-1.1/`. The test authenticates each checkout input against these
archive-derived byte lengths/hashes before parsing. It does not open the archive
at runtime. Catalog `xml11.xml`: 13748 bytes, SHA256
`b37e310e974b07b0084215932dfe591b969035da84787af122a9877a85923d96`.

| ID / file | Bytes | SHA256 | Literal oracle |
|---|---:|---|---|
| rmt-007 / 007.xml | 103 | aad26bfbc3ad3d9c0623172624d23cba4072d859e5192ec8faf61b2fcad1fd88 | empty body |
| rmt-011 / 011.xml | 164 | 15815488e756b37987440eec1da0abab141390ce37c54404810fd49b64c9e5cb | reject literal U+0080 in body |
| rmt-013 / 013.xml | 157 | 6c0d54a77b715270492700edb1ba48a06a3acdcbe22c6a45b746d5d7eccd67e8 | reject literal U+007F in body |
| rmt-023 / 023.xml | 224 | 56496ddc63a8106123601695df8f933aed8ec4e48eece2eb3c901222cee9b6f8 | LF |
| rmt-025 / 025.xml | 206 | 06668b02a09bc95e4c6472bd8524f3e882aede534a675342e1319f535d54940c | LF |
| rmt-027 / 027.xml | 216 | bef0f26d2372d1fbbd6917c747edcbfa05f0eb0fdb461835f63654dd2d6d17da | LF |
| rmt-029 / 029.xml | 197 | c2fd654e6cdd86ef1de32018b753e0c590fbc24e710f3bce1ba7f68908d15c67 | LF LF |
| rmt-043 / 043.xml | 213 | 95d60ea746f92c946bec97082220be8c7bed22839e5fb5c8ea1d15da6280c8c5 | U+000C from numeric reference |
| rmt-045 / 045.xml | 248 | 3fa252363c9c494438f34684725262bb8335a83020ec37e9baf858d69aa386ba | U+008C from numeric reference |

All nine actual declarations say version 1.1. Catalog TYPE is `not-wf` for
011/013, `valid` for the other seven. All selected catalog entries say
VERSION=1.1, RECOMMENDATION=XML1.1 and have no EDITION attribute. Those facts are
asserted separately: catalog VERSION is not proof of an input declaration.
011/013/023/027/043/045 declare ISO-8859-1; the others are UTF-8.
System.Xml is not used as an XML 1.1 oracle. Catalog output files are not parsed
as replacement inputs, and catalog `valid` does not imply validation occurred.

## Whole-directory selection audit

Inspected the 57 numbered inputs and catalog in the archive's XML 1.1 directory
(107 entries including output/support files). Original 043 and 045 are true
XML 1.1 numeric-reference controls with only an ANY element declaration. They
are admissible unchanged; 042/044 are actual XML 1.0 controls despite catalog
VERSION=1.1 and are not fed to this explicit XML 1.1 profile.

001–006/009 involve external subsets/entities or PEs; 008 has version 42.88.
010/012/022/024/026/028/038/040 are XML 1.0 siblings, not XML 1.1 witnesses.
014–021 are name controls already covered by retained tests; 030–037 require
ATTLIST and sometimes entity processing; 039/041 are additional restricted
literal negatives, not required by this selection. 046–053 require grouped
content models, sometimes entities; 054 requires entity processing. 055–057
exercise declaration whitespace and are catalog `error` cases, not successful
normalization controls. No excluded original was rewritten to fit the profile.

## Evidence disposition

`CandidateXml11ElementProfileTests` checks input length, digest and catalog metadata before parser observations. Supply the original corpus through `STX_XML5_CORPUS_ROOT`. This is a nonvalidating experimental reader profile, not a production parser change or a whole-edition matrix result.
