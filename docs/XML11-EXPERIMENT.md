# Finite XML 1.1 candidate experiment (#4)

This is a source-only evaluation charter for the experimental
`CandidateXmlReader(Stream/TextReader, ..., allowDtd: false, xml11: true)`.
It is not a production reader selection, backend migration, matrix-row change,
XML certification, complete XML/Namespaces 1.1 support or issue closure.
The constructor API is an integration dependency: it is absent at this test
worktree's base `1116a9e2d271bf8556719a6b1fb9e545f816c78e`.

## Independent finite oracles

`tests/System.Text.Xml.Tests/CandidateXml11ProfileTests.cs` uses original,
in-memory inputs with literal expected values, not native System.Xml XML 1.1
comparisons. Both UTF-8 Stream and TextReader routes run with parser buffers
1 and 7. Stream cases do not establish other encoding support or physical
short-read behavior.

The rules are XML 1.1 Recommendation, second edition (16 August 2006),
[characters §2.2](https://www.w3.org/TR/2006/REC-xml11-20060816/#charsets),
[line endings §2.11](https://www.w3.org/TR/2006/REC-xml11-20060816/#sec-line-ends),
[attribute values §3.3.3](https://www.w3.org/TR/2006/REC-xml11-20060816/#AVNormalize),
and Namespaces in XML 1.1, second edition,
[scope §6](https://www.w3.org/TR/2006/REC-xml-names11-20060816/#scoping).

- Every RestrictedChar scalar is rejected literally in text, attributes,
  CDATA and PI data; decimal and hexadecimal references preserve the scalar
  in text and attributes. NUL, surrogate references, FFFE/FFFF and an
  out-of-range reference are negative witnesses, not an exhaustive Char suite.
- NEL, LS, CR+NEL, CR+LF and CR normalize to LF in text, CDATA and PI data,
  to spaces in literal attribute values, and to markup whitespace.
  CR+LS produces two LFs (separate text witness).
  Numeric references to CR/NEL/LS/LF/TAB are not line-end normalized or
  converted to attribute spaces.
- The opt-in profile requires an initial explicit version=1.1 declaration;
  absent, displaced, 1.0 and unknown declarations are rejected. Declaration
  bootstrap uses ASCII XML whitespace: NEL/LS cannot separate `xml` from
  `version`, surround the version assignment, or precede `encoding` in the
  declaration. These restrictions are not relaxed by body EOL normalization.
  The default mode still accepts numeric `1.x` declarations under XML 1.0 rules:
  it preserves literal NEL/LS and rejects restricted references and prefixed undeclaration.
- A named undeclaration masks the parent mapping: `LookupNamespace` returns null
  and the prefix is absent from local and inherited scope dictionaries. It cannot
  qualify an element or attribute; unknown prefixes fail. The parent mapping
  returns after leaving the undeclaring element. This is a candidate namespace
  manager surface oracle, not a claim that every XML reader exposes identical
  namespace dictionaries.
- Internal/external DTD declarations are policy rejections (`DtdProhibited`),
  including inert HTTPS and file identifiers; no resource should be opened.
  Document and element-depth quota failures are separately asserted, never
  counted as malformed-XML passes. No entity-expansion profile is admitted.
  Successful reader disposal leaves borrowed sources open.

## ORIGINAL corpus selection status

Inspected `/var/tmp/stx-p3-corpuszip01/original.zip`, SHA-256
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`,
and external extraction at
`/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/xmlconf`.
The seven selected files match archive members byte-for-byte. No corpus bytes
are copied, stripped or repaired. `[CorpusFact]` uses the existing optional
`STX_XML5_CORPUS_ROOT` (absolute extracted `xmlconf` directory); missing configured
files or mismatched pins fail. An unconfigured run skips this original selection.

Catalog identities (paths relative to `xmlconf/eduni`, bytes, SHA-256):

| Catalog | Bytes | SHA-256 |
|---|---:|---|
| xml-1.1/xml11.xml | 13748 | b37e310e974b07b0084215932dfe591b969035da84787af122a9877a85923d96 |
| namespaces/1.1/rmt-ns11.xml | 1405 | db8718f72429caf857485107ef08d7d7176ae776e7c9852b1c7ded52d7512827 |
| errata-2e/errata2e.xml | 8543 | e0b9d33d9e7785e905c26f07ebccfc0091d92453528730c25bd9aa58e3c762ee |
| errata-3e/errata3e.xml | 2923 | 200d2a3321cd7addc090be7a8e8fca800fd95627bf1cc7b727f8a9c539544bb4 |
| errata-4e/errata4e.xml | 125204 | 293170b324cbd4786320f34239967644ad22e0ff7048a32438262a24dc2e2990 |

Finite ORIGINAL selection below; all explicitly declare 1.1, are BOM-free
strict UTF-8 with LF line ends and have no DOCTYPE or external dependencies.
Catalog VERSION=1.1; EDITION absent means **all editions**, per `testcases.dtd`,
not an inferred XML 1.0 fifth-edition assignment.

| ID (relative member) | Recommendation/type/section | Bytes | SHA-256 |
|---|---|---:|---|
| rmt-015 (eduni/xml-1.1/015.xml) | XML1.1 invalid 2.3 | 120 | 3fae5be0331768cf55264fc467198f7d1c5cadd06b5870cb45f8ff50eae11959 |
| rmt-017 (eduni/xml-1.1/017.xml) | XML1.1 invalid 2.3 | 133 | 19bb46518b18b007cdf2592eed7a5135b986e807f2df9307c564cba1efcbce25 |
| rmt-018 (eduni/xml-1.1/018.xml) | XML1.1 invalid 2.3 | 98 | 3b33d59d0813128db1e35dd0c64dfa736b89eb6bb8c028ac8c84356c8e9e8e77 |
| rmt-021 (eduni/xml-1.1/021.xml) | XML1.1 not-wf 2.3 | 142 | 12a2593b28a92d72af76f6eea891bbcfdfdfaa8bce6f1a0e7185dbd7d14e9e35 |
| rmt-ns11-005 (eduni/namespaces/1.1/005.xml) | NS1.1 not-wf 5 | 148 | 451b46ee52eac4855449d0e9902338f70a1290201db8a84c6cfaf198e6ce3949 |
| ht-bh-ns11-007 (eduni/namespaces/1.1/007.xml) | NS1.1 not-wf 3 | 44 | f631bcbaee1fa38ae582dc24d4eb7a57600d4f9aeae61e0d68aa772cf579cdc3 |
| ht-bh-ns11-008 (eduni/namespaces/1.1/008.xml) | NS1.1 not-wf 3 | 42 | 2eb7b523be5a0ed53d3746bc8a3b02ae1f212c478ed58df5b5af7ab6c93fac91 |

The three `invalid` documents are accepted **nonvalidating**, with one empty
unqualified element named `egg\u017F`, U+1D032 and U+EFFFF respectively, no
attributes, one declaration and one comment. Other emitted nodes must be LF
whitespace. `rmt-021` uses U+F0000, beyond NameStartChar; the NS1.1 negatives
use an unbound prefix or attempt to unbind reserved `xmlns`/`xml`. They require
`MalformedDocument`, not DTD/quota/encoding failure. Both transports and buffers
1/7 run; no native System.Xml XML1.1 oracle is substituted.

### Missing ORIGINAL character/reference prerequisite

The XML11 catalog has 57 entries: 46 documents have DOCTYPE, 11 do not.
The eligible name cases above exist, but the original body character/reference
and EOL cases have internal DTDs, even when only `<!ELEMENT foo ANY>`.
Examples: rmt-011 has Latin-1 literal U+0080; rmt-023 Latin-1 NEL;
rmt-025 UTF-8 LS; rmt-027 Latin-1 CR+NEL; rmt-029 UTF-8 CR+LS;
rmt-043 `&#x0c;`; rmt-045 `&#x8c;`. Do not strip their harmless subsets.
The precise prerequisite for these originals is an independently accepted
XML1.1 **internal-DTD-enabled** candidate profile (element declaration parsing,
with external resolution still denied), plus Latin-1 Stream support where
specified. Entity cases such as rmt-054 additionally need XML1.1 internal
entity replacement/reference semantics; typed NMTOKENS cases need DTD
attribute normalization. These are not admitted by `allowDtd: false`.

The DTD-free rmt-055/056/057 are catalog TYPE=error, not not-wf body EOL
witnesses: NEL in declaration is respectively raw Latin-1 85 / UTF-8 C2 85,
and LS is E2 80 A8. They are excluded from this selection; synthetic bootstrap
rejections retain exact scope. rmt-020 is catalog VERSION=1.1 but physically
declares 1.0; it is excluded rather than relabeled.

NS1.1 has 8 entries, 3 DTD-free (the selected negatives); its positive unbinding
cases 003/004 retain internal DTDs. Synthetic undeclaration tests therefore use
explicit XML1.1 plus NS1.1 rules, not renamed originals. Errata-2e/3e/4e have
34/13/393 entries and 2/0/10 DTD-free documents respectively. None supplies an
explicit XML1.1 body character/reference witness: errata-2e DTD-free cases are
xml:space and a UTF-16 declaration mismatch; errata-4e's DTD-free name cases
are VERSION=1.0 EDITION=5 (some without any declaration). Directory names and
catalog VERSION alone are not physical document version or decoding oracles.

## Verification boundary

No SDK, build or test execution is authorized for this source assignment.
The tests await integration of the explicit constructor profile, independent
source review, and coordinator-authorized regression followed by a separate
build. Existing corpus tests, matrix rows and old oracles are unchanged.
The remaining ORIGINAL character/reference prerequisite and unrun tests must remain visible in any later receipt;
this document is not execution or readiness evidence.
