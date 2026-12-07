# Finite Third Form controls (#4)

Source-only independent controls: `tests/System.Text.Xml.Tests/ThirdFormControlTests.cs`.
The target is internal `XmlConformance.ThirdFormWriter(IReadOnlyDictionary<string, bool> mixed)`,
`Observe(XmlReader)` at each successful `Read()`, then `Finish(): byte[]` at EOF.
Reflection follows the existing tool-test pattern without widening visibility.
The writer is present at the assigned base; integration and execution are
coordinator-owned. No SDK command was run. These are expectations, not observed
System.Xml results, compilation evidence, or conformance certification.

## Literal controls and boundaries

Each fixture explicitly supplies the writer's mixed-content map: `doc: true`
for both originals; `r: true, e: false` for the mixed-content control;
`r: true` for the escaped text/default-attribute control; and
`r: false, e: false` for both element-only controls (including `xml:space`).
`Render` passes this map to the exact dictionary constructor via reflection.
It does not infer the map from DTD text, reader node classifications or expected
bytes. The fixed fixture maps are independent inputs, not a general DTD parser.

The tests use actual `XmlReader.Create` with `ValidationType.DTD`, DTD parsing,
whitespace reporting, 4,096 document characters and 64 expanded entity characters.
Unexpected validation events fail the positive controls; each must reach positive
`reader.EOF` before `Finish()`. They distinguish:

- Element-only content: inter-element spaces/LF/tab should report `Whitespace`
  and disappear; empty elements expand to start/end pairs.
- Mixed `(#PCDATA|e)*` content: whitespace remains data and becomes decimal
  character references for LF/tab.
- A CDATA default attribute is supplied with `IsDefault`; supplied/default
  attributes sort by lexical name. Both text and attributes escape quote,
  ampersand, less-than, greater-than, tab, LF and CR.
- `xml:space='preserve'` with a valid `(default|preserve)` declaration is legal
  even in element-only content. The expected System.Xml event is
  `SignificantWhitespace`, but Third Form still excludes that DTD element-only
  whitespace. Native significant designation is not evidence of mixed content.

XML 1.0 Fifth Edition sections 2.10, 3.2.1 and 3.3.1 distinguish application
whitespace intent, element content and validity. `xml:space` does not turn an
element-only content model into mixed content. Therefore dropping only
`XmlNodeType.Whitespace` is **not proof of removal of all DTD-ignorable
whitespace**: preserve can change System.Xml's exposed node classification.
The preserve test requires the declared element-only model to win over the
native significant designation, not general Third Form compliance.

XML 1.0 section 3.3.1 VC: Enumeration also constrains the xml:space declaration.
Whether native System.Xml diagnoses `(preserve|other)` has not been established
by execution here. The former test's `Assert.NotEmpty(errors)` was an unverified
parser-feature assumption, not qualification evidence, and is removed. This
unrelated diagnostic is not required for the finite Third Form qualification;
no normative parser pass is claimed.

No arbitrary DTD, supplied filesystem resolver or network resolver is accepted.
Only fixed literals enter the helper. One private resolver serves exactly
`https://third-form.invalid/001.ent` from pinned `Data\r\n` bytes and denies all
other entity requests. That URI is a synthetic base, never fetched. Internal-only
controls use a null resolver. The tests do not exercise general external DTDs,
notations, unparsed entities, parameter entities, namespace ordering, malicious
inputs, quotas at boundaries or general XML edition coverage.

## Original archive inventory (read-only inspection)

Inspected `/var/tmp/stx-p3-corpuszip01/original.zip`: 1,574,648 bytes,
SHA-256 `f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
There are 3,697 ZIP entries. A byte-pattern scan of 3,227 `.xml`/`.dtd` members
found **zero `OUTPUT3` attribute assignments**; no ZIP entry name contains
`output3` (case-insensitive). This is a scoped inventory, not semantic parsing
of every catalog. The two exact original `xmlconf/xmltest/xmltest.xml` TEST
entries have OUTPUT only and no OUTPUT3. That catalog contains no OUTPUT3 text.
`xmlconf/testcases.dtd` defines OUTPUT3 but does not supply fixture expectations.
No extraction, subject-parser execution, or original OUTPUT member read was used
for this derivation. Missing OUTPUT3 is not permission to fall back to OUTPUT.
The existing comparison runner's selection contract is unchanged.

Input pins (raw CRLF bytes) are the same as
[DTD controls](DTD-VALIDATION-CONTROLS.md):

| ID / member under `xmlconf/xmltest/` | Bytes | SHA-256 |
|---|---:|---|
| valid-sa-078: `valid/sa/078.xml` | 100 | `7c3d10a81827dd1b76f1b03b0b0fcbcfc6a3127bd1786ad0471f76d9db8202d3` |
| valid-ext-sa-001: `valid/ext-sa/001.xml` | 93 | `4844b0782236032a6232da17cd6907300b7aa94c7156b440bad41ab971d0024f` |
| dependency: `valid/ext-sa/001.ent` | 6 | `88e850796c1971e0a772e56fff14bb1bbf38bbca4278129b89eb9b51c0466142` |

The tests transcribe these exact originals as bounded literals and assert their
hashes; they do not depend on a local archive at test time.

## Ninth original: Sun sa01 (#4/#148)

The validating runner appends `sa01`, authenticated by exact ID, path
`xmlconf/sun/valid/sa01.xml`, 258 bytes and SHA-256
`777ee7b988f8c61b4732802c9c9537322ea92656bafafb3ec3fb0f9059a2738b`.
It has no dependencies. Its internal declarations are `root (child)*` and
`child (#PCDATA)`, with `standalone='yes'`. The finite model is therefore
`root: false, child: true`, selected independently of reader classifications.
The previous two authenticated models remain `doc: true`; all previous
excluded/derived classifications remain unchanged.

The writer consumes actual validating reader events, not catalog output.
Only root's element-only whitespace is suppressed; the child's LF and four
spaces on each content line survive, with LF escaped as `&#10;`.
Successful validating EOF, no diagnostics and complete authenticated dependency
requests still gate publication as `actual-third-form-utf8`. Unsupported and
withheld behavior is unchanged. No runtime execution is claimed here.

Original `xmlconf/sun/valid/out/sa01.xml` is 156 bytes, SHA-256
`2dcda68d49c95653c74161aa6f51a71e1a24f63b99dfd8aef18665e369607bb4`.
Its exact ASCII/UTF-8 bytes, without BOM or terminal newline, are:

```xml
<root>&#10;    <child>&#10;    The whitespace around this element would be&#10;    invalid as standalone were the DTD external.&#10;    </child>&#10;</root>
```

This is catalog **OUTPUT**, not OUTPUT3: it retains root whitespace. The
Sun catalog entry has no OUTPUT3. It is neither copied into the runner nor
included in validation dependencies. Independently deriving Third Form from
the input declarations and character data instead gives these 142 bytes
(without BOM or terminal newline), SHA-256
`d33762b05aad88ddbaaf484d06deb25975e74f9af19be91fe48b92d7f9049b02`:

```xml
<root><child>&#10;    The whitespace around this element would be&#10;    invalid as standalone were the DTD external.&#10;    </child></root>
```

That literal is an independent expectation for actual-stream serialization,
not original OUTPUT3 or observed runtime evidence. Python hashlib checked
both byte identities; no SDK, tests or parser execution was performed.

## Tenth original: valid-sa-091

Exact original `xmlconf/xmltest/valid/sa/091.xml` is 181 bytes, SHA-256
`c0747b2aa09bbb96d70b03bfba6a9585e32b61492a4fa2c858d5d4439f0b3278`.
Only this valid-original ID/path/hash and empty dependency set admit the new
finite `doc: true` model. Previous nine objects and classifications are unchanged;
invalid originals and all derived controls remain excluded.

Declaration metadata comes from an additional bounded XmlDocument parse of the
same authenticated bytes, not from canned output or raw InternalSubset injection.
The document resolver is null and the reader resolver rejects every resolution
and retrieval. Exactly one XmlNotation n and one XmlEntity e with NotationName n
are required, with absent PUBLIC IDs and SYSTEM IDs restricted to the absolute
ASCII authority-root `http://www.w3.org/`. No external identifier is opened.
This separate route does not replace native validating events for attribute
default `a="e"` or body. Resolver report counters cover only native validation;
metadata source-level denial is not a measured zero-I/O claim or runtime approval.

The singleton names are trivially ordinal-sorted within each declaration class;
notation precedes entity, SYSTEM literals use single quotes, and separators use
LF. Every preamble byte uses the same capped writer as body bytes. Unsupported
metadata produces no published bytes; validation errors/incomplete EOF still
withhold output. There is no general declaration parser/backend change.

Historical `xmlconf/xmltest/valid/sa/out/091.xml` OUTPUT is 78 bytes, SHA-256
`ee16ad8c52f9962cba4e388546d63de7c45c6e79f12aa322b1597544822cb5a9`.
It contains the notation but **no entity**; the original catalog has no OUTPUT3.
It is neither a dependency nor a Third Form oracle. Independently derived Third
Form must include the unparsed entity as well (UTF-8, no BOM/terminal newline):

```xml
<!DOCTYPE doc [
<!NOTATION n SYSTEM 'http://www.w3.org/'>
<!ENTITY e SYSTEM 'http://www.w3.org/' NDATA n>
]>
<doc a="e"></doc>
```

The compiled verifier observed these 126 bytes. The draft’s printed `Unparsed` production omits a separator before `NDATA`; the output uses one space as required by XML 1.0 §4.2.2, production [76] `NDataDecl`. This is an independently derived byte oracle, not an archived OUTPUT3.

## Eleventh original: IBM P54 multiple declarations

Exact admission is ID `ibm-valid-P54-ibm54v01.xml`, path
`xmlconf/ibm/valid/P54/ibm54v01.xml`, 1,857 bytes, SHA-256
`dec5604c178f9f1bb6be67d72c6bd3d07cf555e1fa4d0a281cd19aed32472370`,
valid-original scope and empty dependencies. The original catalog supplies
neither OUTPUT nor OUTPUT3. All ten earlier observations/controls retain their
models and admission criteria; the existing bool dictionary constructor and
one-argument declaration API remain available.

A separate bounded XmlDocument load of the same authenticated bytes supplies
metadata only; actual validating EOF/defaults/attributes/body remain on the
validating event route. Both metadata resolvers deny external access. No raw
InternalSubset is copied. Exactly the original two notations and two unparsed
entities are admitted, including their literal SYSTEM values and NDATA links.
The declarations are sorted independently by the existing Unicode scalar
`CompareNames` comparator, with all notations before all entities:

```xml
<!DOCTYPE root [
<!NOTATION UTF-8 SYSTEM 'UTF-8'>
<!NOTATION gif SYSTEM 'gif'>
<!ENTITY IBMlogo SYSTEM 'IBMlogo.gif' NDATA gif>
<!ENTITY xmltech SYSTEM 'xmltech.gif' NDATA gif>
]>
```

This is a declaration-order illustration, not a literal-output implementation
or an archived oracle. Every byte uses the existing capped writer. Relative
SYSTEM literals must be the four direct ASCII filenames shown above. No decoding, retargeting, resolution
or general relative-URI support is introduced.

Root ANY is a distinct finite `ContentModel.Any`, not mixed or element-only.
XML 1.0 §§2.10/3.2 make its whitespace character data, not ignorable whitespace.
The writer preserves both Whitespace and SignificantWhitespace in ANY, including
the root's LF/indentation as decimal escapes. Children a through k remain
PCDATA/mixed; existing mixed-content inconsistent-event rejection and element-only
whitespace removal are unchanged. No preamble/body literal is special-cased.
Successful validating EOF, diagnostics and dependency gates still withhold
publication on failure. The compiled verifier produced the independently transcribed 758 bytes (SHA-256 `afc9652595b27166c290006baaa61fb1dba1f77db335fa07f1f68d1680609586`). A 660-byte file exists under `valid/P54/out/`, but the catalog assigns neither OUTPUT nor OUTPUT3 for this fixture.

## PUBLIC-only notation: valid-sa-069 (source only)

The original `xmlconf/xmltest/valid/sa/069.xml` is 93 bytes, SHA-256
`66e4c40d6eda52f783783480d85929f3bc145fdb4f059d159c70a707d6b720d2`.
It declares `n` with public identifier `whatever`, no system identifier and no
entities. The pinned `sun/cxml.html` DTD3 reuses the Notations production,
which permits PUBLIC without a system literal. For this input the derived
output should be the following UTF-8 bytes, LF separators, **no trailing LF**:

```xml
<!DOCTYPE doc [
<!NOTATION n PUBLIC 'whatever'>
]>
<doc></doc>
```

The catalog assigns `valid/sa/out/069.xml` as OUTPUT (62 bytes, SHA-256
`c1226c652433e38594c91e99c5a6106a7ac9891dbf613bad47c8a1c7c59ba007`), not
OUTPUT3. Its identical spelling is not a historical Third Form comparison.
The metadata pass must deny external resolution. Runtime output, validating
EOF and the independent verifier gate are pending.

## External subset/PE chain: 007 then 005

Neither original document specifies an attribute on `doc`. In `valid-not-sa-007`, `007.ent` declares `a1 CDATA "v1"` directly. In `valid-not-sa-005`, `005-1.ent` declares `doc EMPTY` and references an external parameter entity; `005-2.ent` supplies the attribute declaration. Both validating readers report `a1="v1"` with `IsDefault=true`. Neither root contains character data. Explicit end tags therefore give the same derived UTF-8 bytes, `<doc a1="v1"></doc>`. Each catalog OUTPUT agrees, but neither is an assigned OUTPUT3. Request receipts distinguish the one- and two-dependency paths; the bytes alone cannot.

## Independently derived expected bytes (NOT original OUTPUT3)

Normative inputs: archived `xmlconf/xmltest/canonxml.html` grammar (UTF-8,
lexically sorted attributes, explicit end tags, decimal escapes), archived
`testcases.dtd` Third Form definition (Second Form plus unparsed entities and
removal of all ignorable whitespace), and
[XML 1.0 Fifth Edition](https://www.w3.org/TR/2008/REC-xml-20081126/), especially
sections 2.11, 3.2.2 and 3.3. Neither original has notation/unparsed-entity
declarations. Prolog/epilog line endings and DOCTYPE do not appear in the output.

- `valid-sa-078`: `doc (#PCDATA)` with required CDATA `a`, supplied as `v`,
  empty content. Result is exactly `<doc a="v"></doc>`.
- `valid-ext-sa-001`: `doc (#PCDATA)` references the sole parsed general entity.
  Its six raw bytes `Data\r\n` normalize to `Data\n` under section 2.11;
  the grammar escapes LF as `&#10;`. Result is `<doc>Data&#10;</doc>`.

Each output below is ASCII/UTF-8 without BOM or terminal newline:

| ID | Bytes | Derived SHA-256 |
|---|---:|---|
| valid-sa-078 | 17 | `7c3555c6e03c044543f3edef4db41e5e322b18ff1b13dcf6037e751cd38ca7f5` |
| valid-ext-sa-001 | 20 | `592375cafd0333dce30d2590ac50ec5c0c5706ae3faff51449e35d0e0488617c` |

Python hashlib independently calculated these literal hashes during source
preparation. This establishes byte consistency, not runtime acceptance or archive
authenticity. `NativeDtdCorpusAuditTests` and `NativeDtdDerivedAudit` replace the
former Python native DTD verifier, checking the original seven and two additional
exact report base64/hash/length tuples, excluding ineligible originals and derived
controls, and requiring report details disclaiming OUTPUT3 comparison.
These are independently derived bytes, never an original OUTPUT3 comparison.
Existing OUTPUT/OUTPUT3 oracles remain untouched. Fresh independent
source review and coordinator-authorized regression/build are still required.
