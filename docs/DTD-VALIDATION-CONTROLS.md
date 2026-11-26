# Finite DTD validation controls (#4)

Source-only independent oracle: `tools/XmlConformance/DtdValidationOracle.cs`.
Five original, benign fixtures; no vendored XML and no parser-derived expected
results. This is not a validating implementation, execution approval, full W3C
coverage, XML certification, or replacement-backend evidence. Existing oracles
and nonvalidating profiles are unchanged. `Expected` uses catalog TYPE literals:
`valid` means valid with DTD validation; `invalid` means well-formed but invalid,
not malformed XML. A nonvalidating reader may accept the invalid control.

## Original archive and catalog provenance

Inspected archive: `/var/tmp/stx-p3-corpuszip01/original.zip`, 1,574,648 bytes,
SHA-256 `f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
This pins the supplied original W3C corpus archive bytes, not remote authenticity
or a fresh download. ZIP member paths below are exact, case-sensitive names.
Lengths and hashes concern uncompressed raw member bytes (including CRLF), not
XML-normalized text or regenerated output.

| Catalog member | Bytes | SHA-256 |
|---|---:|---|
| `xmlconf/xmlconf.xml` | 3505 | `a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52` |
| `xmlconf/testcases.dtd` | 5834 | `744e7883f048444f77a4b2490281a022c3e50106764d2353109bdfdd8847d2fd` |
| `xmlconf/xmltest/xmltest.xml` | 80073 | `f4b3f9b7a2200f53a35cf4995da12aa851e196fcd517d90d93ff00480ce89102` |
| `xmlconf/oasis/oasis.xml` | 51553 | `9c64aa65bf4a63a19691e9eb0f0536910e8c72c366d72d77113b942574ec7638` |
| `xmlconf/sun/sun-invalid.xml` | 15563 | `4aa482d6450add2c8fc9e8dbf7dae7e479894ca02e9c148540e518f4243ef132` |

Actual catalog resolution was traced in the original member bytes:
`xmlconf.xml` declares `jclark-xmltest SYSTEM "xmltest/xmltest.xml"` and
`nist-oasis SYSTEM "oasis/oasis.xml"`. Their references occur inside TESTCASES
wrappers with `xml:base="xmltest/"` and `xml:base="oasis/"`, respectively.
Resolve TEST URI against those wrappers under `xmlconf/`, not by appending the
wrapper a second time to the external catalog's directory. No overlay is used.
`xmlconf.xml` also declares `sun-invalid SYSTEM "sun/sun-invalid.xml"`,
referenced inside the Sun wrapper with `xml:base="sun/"`. Its two TEST URIs
resolve to `xmlconf/sun/invalid/id08.xml` and `xmlconf/sun/invalid/id09.xml`.
The catalog DTD defaults absent RECOMMENDATION to `XML1.0`, NAMESPACE to `yes`,
and ENTITIES to `none`. All five entries omit VERSION and EDITION: no
edition-specific restriction. Catalog metadata and descriptions were inspected
without executing the subject parser or expanding the complete catalog tree.

| ID | TYPE | SECTIONS | ENTITIES (effective) | URI | OUTPUT |
|---|---|---|---|---|---|
| `valid-sa-078` | valid | `3.3 3.3.1 [52] [54]` | none | `valid/sa/078.xml` | `valid/sa/out/078.xml` |
| `o-p08fail1` | invalid | `2.3 [8]` | none (default) | `p08fail1.xml` | absent |
| `id08` | invalid | `3.3.1` | none (default) | `invalid/id08.xml` | absent |
| `id09` | invalid | `3.3.1` | none (default) | `invalid/id09.xml` | absent |
| `valid-ext-sa-001` | valid | `2.11` | both | `valid/ext-sa/001.xml` | `valid/ext-sa/out/001.xml` |

OUTPUT members are historical canonical-output metadata, **not** dependencies
or validation oracles in this profile. In particular, ENTITIES=both on the last
entry does not mean its input actually references a parameter entity; the
inspected source has just one external general parsed entity.

## Exact input/dependency pins

| Role | ZIP member | Bytes | SHA-256 |
|---|---|---:|---|
| input | `xmlconf/xmltest/valid/sa/078.xml` | 100 | `7c3d10a81827dd1b76f1b03b0b0fcbcfc6a3127bd1786ad0471f76d9db8202d3` |
| input | `xmlconf/oasis/p08fail1.xml` | 187 | `1109ee86b5a0766b850842566d6714b72fc72bd785526fe45440c4cbfb8c3244` |
| input | `xmlconf/xmltest/valid/ext-sa/001.xml` | 93 | `4844b0782236032a6232da17cd6907300b7aa94c7156b440bad41ab971d0024f` |
| input | `xmlconf/sun/invalid/id08.xml` | 211 | `3ab56a1a41817eda6dc7cd277b6c5961a1b46efb23e02281dae4ea1f6d81301a` |
| input | `xmlconf/sun/invalid/id09.xml` | 262 | `dda7506ded4bb02835af6d8ea62a2536dda271f9af9212d3024f6b7f0a4f1c8f` |
| dependency of valid-ext-sa-001 only | `xmlconf/xmltest/valid/ext-sa/001.ent` | 6 | `88e850796c1971e0a772e56fff14bb1bbf38bbca4278129b89eb9b51c0466142` |

### Independent normative rationale

Normative baseline: [XML 1.0 Fifth Edition, 26 November 2008](https://www.w3.org/TR/2008/REC-xml-20081126/).
These ASCII-only fixtures do not depend on changed edition name-character rules.

- **valid-sa-078:** catalog describes CDATA and REQUIRED. The internal subset
  declares `doc` with mixed `(#PCDATA)` content and attribute `a` as CDATA
  #REQUIRED; the sole `doc` supplies `a="v"` and empty content. It satisfies
  section 3.3.2 [VC: Required Attribute](https://www.w3.org/TR/2008/REC-xml-20081126/#RequiredAttr)
  and section 3.2.2 mixed content. No external identifiers or dependencies.
- **o-p08fail1:** catalog says at least one Nmtoken is required. Its internal
  subset declares `doc (A*)`, `A EMPTY`, and `A.att NMTOKENS #IMPLIED`.
  The one empty A element supplies `att=""`. #IMPLIED permits omission, not an
  empty supplied NMTOKENS value. Section 2.3 [8] requires one or more tokens;
  section 3.3.1 [VC: Name Token](https://www.w3.org/TR/2008/REC-xml-20081126/#vc-nmtoken)
  is violated. The document remains well-formed. No external identifiers or
  dependencies. This is an actual validity error, not a missing-DTD control.
- **valid-ext-sa-001:** catalog describes external-entity CRLF normalization.
  The internal subset declares `doc (#PCDATA)` and `e SYSTEM "001.ent"`;
  `doc` references e once. The dependency contains exactly ASCII Data followed
  by CRLF (6 bytes), no declarations, further references or nested dependencies.
  Replacement text is valid character content under section 3.2.2 and meets
  section 4.3.2 parsed-entity content requirements. Section 2.11 normalizes the
  terminal CRLF to LF. Validity alone does not prove that normalization; no
  character-output assertion is implied by Expected=valid.

### Dangling-reference attribution controls

- **id08:** catalog describes “IDREF (matches an ID)”. The internal subset
  declares `root ANY`, `id ID #IMPLIED` and `idref IDREF #IMPLIED`.
  `idref="d36d"` has no matching ID.
- **id09:** catalog describes “IDREF (IDREFS matches an ID)”. The internal
  subset additionally declares `idrefs IDREFS #IMPLIED`. In `idrefs="d36 ee38"`,
  the child `<root id="d36"/>` resolves the forward reference `d36`, but `ee38`
  is missing. Both originals are well-formed and have no external identifiers.

XML 1.0 §3.3.1 [VC: IDREF](https://www.w3.org/TR/2008/REC-xml-20081126/#idref)
requires each IDREF/IDREFS Name to match an ID value on some element.
For each invalid original, matching requires completed validating EOF, exactly
one Error, no warning, fatal/syntax or policy/resource failure, authenticated
complete dependencies, nonvalidating original EOF and a valid derived repair.
No diagnostic message text or localization is used for attribution.
The existing NMTOKENS repair remains `att=""` → `att="token"`.
New single-rule repairs add the missing ID to the **root** only:

- id08: `<root idref="d36d">` → `<root id="d36d" idref="d36d">`.
- id09: `<root idrefs="d36 ee38">` → `<root id="ee38" idrefs="d36 ee38">`.

Each replacement target must occur exactly once. References are neither dropped
nor changed; id09's existing forward `d36` target remains intact. Derived bytes
and their SHA-256 are reported separately, never represented as corpus members.
Third Form is excluded for invalid originals and all derived controls; the two
existing valid-original eligibility pins and all report checks remain unchanged.

The validating tool explicitly selects `ProcessIdentityConstraints` alongside `ReportValidationWarnings`. With only the warning flag, both dangling-reference originals reached EOF **without** a validation error. With identity processing enabled, each produced one error; each unmodified nonvalidating control and separately repaired validating control reached EOF without diagnostics. This changes the tool’s validating profile, not production serializer settings.

## Resolver boundary and verification limits

The only case-specific external literal is `001.ent`: a flat, simple relative
filename beside its input. All four other dependency arrays are empty;
id08/id09 and their controls require zero dependency requests. A future
consumer must hash-check archive and members, authorize only the active case's
listed dependencies, and deny every other resolution. No PUBLIC identifiers,
remote system IDs, absolute paths, subdirectory traversal, recursive entities,
parameter-entity chains, stress payloads or network access are needed. Catalog
resolution is provenance work, not authority for a fixture resolver to read any
catalog member or sibling case. Do not use a permissive filesystem resolver.

A source/pin consistency check (no SDK, extraction or subject-parser run):

```sh
rtk proxy python3 - <<'PY'
import hashlib, pathlib, re, zipfile
archive = pathlib.Path('/var/tmp/stx-p3-corpuszip01/original.zip')
assert archive.stat().st_size == 1574648
assert hashlib.sha256(archive.read_bytes()).hexdigest() == 'f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb'
source = pathlib.Path('tools/XmlConformance/DtdValidationOracle.cs').read_text()
pins = re.findall(r'new DtdFilePin\("([^"]+)",\s*"([0-9a-f]{64})", (\d+)\)', source)
assert len(pins) == 6
with zipfile.ZipFile(archive) as z:
    for name, digest, length in pins:
        assert z.namelist().count(name) == 1
        data = z.read(name)
        assert len(data) == int(length)
        assert hashlib.sha256(data).hexdigest() == digest
print('PASS: archive and six exact member pins')
PY
```

This check establishes byte consistency only. Compilation, validating runtime
behavior, integration and independent review remain coordinator-owned gates.
